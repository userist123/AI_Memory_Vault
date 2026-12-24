using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>What an event states about itself is read from its named fields, the same on every language of Windows; without its XML, from the English labels.</summary>
    public class EventFactsTests
    {
        public static IEnumerable<object[]> Carriers() =>
        [
            ["XML as Windows writes it"], ["XML with quotation marks"], ["translated message"], ["message only"],
        ];

        private static ParsedEvent As(string carrier, ParsedEvent e) => carrier switch
        {
            "XML with quotation marks" => Quoted(e), "translated message" => Translated(e), "message only" => MessageOnly(e), _ => e,
        };

        [Theory]
        [MemberData(nameof(Carriers))]
        public void A_started_program_has_its_file_its_command_line_its_parent_and_its_account(string carrier)
        {
            var e = As(carrier, Started(@"C:\Windows\System32\notepad.exe", @"""C:\Windows\System32\notepad.exe"" ""C:\Users\user\Documents\contract redline v3.docx"""));
            var p = EventFacts.Process(e)!;
            Assert.Equal(@"C:\Windows\System32\notepad.exe", p.Image);
            Assert.Equal(@"C:\Windows\explorer.exe", p.ParentImage);
            Assert.Equal("notepad.exe", p.Command.Program);
            Assert.Equal([@"C:\Users\user\Documents\contract redline v3.docx"], p.Command.Args);
            Assert.Equal(@"LAB\ana", EventFacts.Actor(e));
        }

        [Fact]
        public void Sysmon_1_gives_the_same_facts_and_the_name_the_program_was_built_with()
        {
            foreach (var e in new[] { SysmonStarted(@"C:\t\x.exe", "x.exe -a", originalName: "CertUtil.exe"), MessageOnly(SysmonStarted(@"C:\t\x.exe", "x.exe -a", originalName: "CertUtil.exe")) })
            {
                var p = EventFacts.Process(e)!;
                Assert.Equal("x.exe", p.Command.Program);
                Assert.True(p.Command.Is("certutil.exe"));
                Assert.Equal(@"LAB\ana", EventFacts.Actor(e));
            }
        }

        [Fact]
        public void The_same_event_number_of_another_program_is_not_a_process_start()
        {
            // 1 is also „the system has returned from a low power state” (Power-Troubleshooter) and many others; 4104, 400, 104 and 6 have other owners too
            var other = SysmonStarted(@"C:\t\x.exe", "x.exe");
            other.ProviderName = "Microsoft-Windows-Power-Troubleshooter";
            Assert.Null(EventFacts.Process(other));
        }

        [Fact]
        public void A_field_that_is_not_in_the_XML_is_missing_and_is_not_looked_for_in_the_message()
        {
            var e = Started(@"C:\Windows\System32\cmd.exe", null);
            e.Message = "Process Command Line: vssadmin delete shadows /all /quiet";
            var p = EventFacts.Process(e)!;
            Assert.Equal("", p.Command.Text);
            Assert.Null(EventRules.Judge(e));
        }

        [Fact]
        public void The_command_line_of_a_PowerShell_engine_is_read_from_its_unnamed_data()
        {
            var p = EventFacts.Process(EngineStarted("powershell.exe -NoProfile -c Get-Date"))!;
            Assert.Equal("powershell.exe", p.Command.Program);
            Assert.Equal("-NoProfile -c Get-Date", p.Command.Rest);
        }

        [Theory]
        [InlineData(@"C:\Windows\System32\a.exe", @"\WINDOWS\SYSTEM32")]
        [InlineData(@"\Device\HarddiskVolume3\Windows\System32\a.exe", @"\WINDOWS\SYSTEM32")]
        [InlineData(@"\SystemRoot\System32\drivers\a.sys", @"\WINDOWS\SYSTEM32\DRIVERS")]
        [InlineData(@"\??\C:\Windows\System32\a.exe", @"\WINDOWS\SYSTEM32")]
        [InlineData(@"%windir%\System32\a.exe", @"\WINDOWS\SYSTEM32")]
        [InlineData(@"system32\DRIVERS\a.sys", @"\WINDOWS\SYSTEM32\DRIVERS")]
        [InlineData("C:/Windows/a.exe", @"\WINDOWS")]
        [InlineData(@"C:\$WINDOWS.~BT\Sources\a.exe", @"\$WINDOWS.~BT\SOURCES")]
        [InlineData("a.exe", "")]
        [InlineData("", "")]
        public void A_folder_is_the_same_however_the_path_is_written(string path, string folder) => Assert.Equal(folder, EventFacts.Folder(path));

        [Fact]
        public void Words_and_programs_are_split_as_Windows_splits_them()
        {
            var c = new CommandFact(@"""C:\Program Files\App\tool.exe"" /out:""C:\My Files\a b.txt"" ""two words"" -x");
            Assert.Equal("tool.exe", c.Program);
            Assert.Equal([@"/out:C:\My Files\a b.txt", "two words", "-x"], c.Args);
            Assert.Equal(@"C:\My Files\a b.txt", c.Option("out"));
            Assert.Equal("tool.exe", new CommandFact(@"C:\Program Files\App\tool.exe -k run").Program);   // a service file without quotation marks
            Assert.Equal("svchost.exe", new CommandFact(@"%SystemRoot%\System32\svchost.exe -k netsvcs").Program);
            Assert.Equal("vssadmin.exe", new CommandFact("vssadmin list shadows").Program);
        }

        [Fact]
        public void The_commands_inside_cmd_are_seen_one_by_one()
        {
            var c = new CommandFact(@"C:\Windows\System32\cmd.exe /d /c ""whoami /priv & start """" /b vss^admin.exe delete shadows | more""");
            Assert.Equal(["whoami.exe", "vssadmin.exe", "more.exe"], c.Nested().Select(n => n.Program));
            Assert.Empty(new CommandFact("notepad.exe /c a & b").Nested());
        }

        [Fact]
        public void Comments_are_not_code_and_a_hash_inside_a_text_is_not_a_comment()
        {
            var code = new ScriptFact("# process injection\r\n$c = '#ff0000' <# vssadmin delete shadows /all #> ; Get-Date # iex\r\n$b = \"C#`\" x\"").Code;
            Assert.DoesNotContain("injection", code);
            Assert.DoesNotContain("vssadmin", code);
            Assert.DoesNotContain("iex", code);
            Assert.Contains("'#ff0000'", code);
            Assert.Contains("C#`\" x", code);
            // the second part of a long script starts inside a comment opened in the first one
            Assert.DoesNotContain("mimikatz", new ScriptFact("about mimikatz #>\r\nGet-Date", continued: true).Code);
        }

        [Fact]
        public void A_name_that_a_script_only_writes_or_compares_is_not_a_started_program()
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "vssadmin" };
            Assert.Empty(new ScriptFact("Write-Host \"vssadmin delete shadows /all\"\r\nif ($p.Name -eq 'vssadmin') { $x = 'vssadmin delete shadows' }").Commands(names));
            foreach (var text in new[]
            {
                "vssadmin delete shadows /all", @"$r = & ""C:\Windows\System32\vssadmin.exe"" delete shadows /all", "if ($a) { vssadmin.exe delete shadows /all }",
                "Start-Process vssadmin.exe -ArgumentList 'delete shadows /all' -WindowStyle Hidden -Wait", "Start-Process -FilePath vssadmin -ArgumentList 'delete','shadows','/all'",
            })
                Assert.Equal(["delete", "shadows", "/all"], Assert.Single(new ScriptFact(text).Commands(names)).Args);
        }

        [Theory]
        [MemberData(nameof(Carriers))]
        public void A_group_change_names_the_group_the_member_and_who_changed_it(string carrier)
        {
            var g = EventFacts.Membership(As(carrier, GroupChanged(4732, "-", "S-1-5-21-1-2-3-1105", "Administrators", "S-1-5-32-544")))!;
            Assert.True(g.Added);
            Assert.True(g.IsAdministrators);
            Assert.Equal("Administrators", g.Group);
            Assert.Equal(@"LAB\admin.lab", g.By);
            if (carrier == "message only") Assert.Equal(@"LAB-PC\ana", g.Member);   // a rendered message shows the name in place of the SID
            else { Assert.Null(g.Member); Assert.Equal("S-1-5-21-1-2-3-1105", g.MemberSid); }
        }

        [Fact]
        public void The_administrators_are_known_by_the_SID_of_the_group_not_by_a_similar_name()
        {
            Assert.False(EventFacts.Membership(GroupChanged(4732, "-", "S-1-5-21-1-2-3-1105", "Hyper-V Administrators", "S-1-5-32-578"))!.IsAdministrators);
            Assert.True(EventFacts.Membership(GroupChanged(4732, "-", "S-1-5-21-1-2-3-1105", "Administratoren", "S-1-5-32-544"))!.IsAdministrators);
            Assert.True(EventFacts.Membership(GroupChanged(4728, "CN=Ana Pop\\, IT,OU=IT,DC=lab,DC=local", "S-1-5-21-1-2-3-1105", "Domain Admins", "S-1-5-21-1-2-3-512", groupDomain: "LAB"))!.IsDomainAdministrators);
            Assert.False(EventFacts.Membership(GroupChanged(4728, "-", "S-1-5-21-1-2-3-1105", "Domain Users", "S-1-5-21-1-2-3-513", groupDomain: "LAB"))!.IsDomainAdministrators);
            Assert.Equal("Ana Pop, IT", EventFacts.Membership(GroupChanged(4728, "CN=Ana Pop\\, IT,OU=IT,DC=lab,DC=local", "S-1-5-21-1-2-3-1105", "x", "S-1-5-21-1-2-3-512"))!.Member);
        }

        [Fact]
        public void A_member_known_only_by_its_SID_gets_the_name_other_events_give_it()
        {
            var name = EventFacts.NamesOfAccounts([AccountCreated("ion"), PrivilegesAssigned("ana")]);
            Assert.Equal("ion", name("S-1-5-21-1-2-3-1105"));
            Assert.Equal("ana", name("S-1-5-21-1-2-3-1104"));
            Assert.Null(name("S-1-5-21-1-2-3-9999"));
            Assert.Null(EventFacts.NamesOfAccounts([AccountCreated("ion"), AccountCreated("altul")])("S-1-5-21-1-2-3-1105"));   // two names for one SID: none is chosen
        }

        [Theory]
        [InlineData("net user ana Parola1! /add -p secret x", "secret")]
        [InlineData("wmic /node:srv /user:ana /password:secret shadowcopy delete", "secret")]
        [InlineData("tool -pw \"secret word\" x", "secret")]
        [InlineData("curl -u ana:testsecret https://example.invalid/a.exe -o a.exe", "secret")]
        [InlineData("curl https://ana:secret@example.invalid/a.exe -o a.exe", "secret")]
        [InlineData("$p = ConvertTo-SecureString 'secret' -AsPlainText -Force", "secret")]
        [InlineData("net user ana secret /add", "secret")]
        [InlineData(@"""C:\Windows\System32\net1.exe"" user ""ana pop"" ""secret word"" /add", "secret")]
        [InlineData(@"cmd /c net use Z: \\srv\date secret /user:LAB\ana", "secret")]
        [InlineData(@"net use \\srv\date secret", "secret")]
        public void A_password_is_never_shown(string text, string password) => Assert.DoesNotContain(password, EventFacts.Shown(text));

        [Theory]
        [InlineData("net user ana")]
        [InlineData("net user ana /active:no")]
        [InlineData("net user ana * /add")]
        [InlineData("net user ana > lista.txt")]
        [InlineData("net user ana 2>nul")]
        [InlineData(@"net use Z: \\srv\date /persistent:yes")]
        [InlineData(@"net use Z: \\srv\date | Out-Null")]
        [InlineData(@"cmd /c ""net user ana"" & whoami")]
        public void What_is_no_password_is_shown_as_it_was_written(string text)
        {
            Assert.Equal(text, EventFacts.Shown(text));
            Assert.Equal(text + " Write-Host gata", EventFacts.Shown(text + "\r\nWrite-Host gata"));   // the next line of a script
        }

        [Fact]
        public void Text_that_would_hide_or_turn_what_is_shown_is_made_visible_and_a_cut_is_marked()
        {
            Assert.Equal("a⟨U+202E⟩b c", EventFacts.Shown("a\u202Eb\r\nc"));
            var cut = EventFacts.Shown(new string('x', 400), 100);
            Assert.EndsWith("…", cut);
            Assert.Equal(101, cut.Length);
        }

        [Fact]
        public void An_empty_label_of_a_message_does_not_take_the_next_line_as_its_value()
        {
            Assert.NotNull(EventFacts.Access(MessageOnly(ProcessOpened(@"C:\Users\Public\a.exe", @"C:\Windows\System32\lsass.exe", "0x1010"))));
            Assert.Null(EventFacts.Access(MessageOnly(ProcessOpened("", @"C:\Windows\System32\lsass.exe", "0x1010"))));
        }

        [Fact]
        public void An_event_without_XML_and_without_message_has_no_facts()
        {
            var empty = new ParsedEvent { EventId = 4688 };
            Assert.Null(EventFacts.Process(empty));
            foreach (var id in new[] { 1, 6, 8, 10, 400, 4104, 4656, 4663, 4697, 4720, 4728, 4732, 4756, 6416, 7045, 20001, 20003, 104, 1102 })
                _ = EventRules.Judge(new ParsedEvent { EventId = id });   // no exception, whatever is missing
        }
    }
}
