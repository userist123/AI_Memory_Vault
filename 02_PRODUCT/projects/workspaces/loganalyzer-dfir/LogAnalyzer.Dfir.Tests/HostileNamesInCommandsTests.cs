using System.Text;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Presentation;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Domain;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review r15a, 1: a name in the evidence (a service, a Run value, a file, a task, an account) was written by whoever used the examined station, and a manual step is a command that the
/// investigator pastes in PowerShell as administrator, on the computer of the case. The name is one argument of ONE command, or it is not in the command at all.
/// </summary>
public sealed class HostileNamesInCommandsTests
{
    /// <summary>Names that try to end the text they are written in, for each character that PowerShell takes as a quotation mark and for the command prompt.</summary>
    public static readonly string[] Names =
    [
        .. "'‘’‚‛\"“”„".SelectMany(q => new[] { $"x{q}; Write-Host INJECTED; {q}y", $"x{q}{q}; Write-Host INJECTED; {q}", $"{q}", $"a{q}b" }),
        "x”; Write-Host INJECTED; “y", "x’; Write-Host INJECTED; ‘y", "x’'; Write-Host INJECTED; '‘", "x\"”; Write-Host INJECTED; \"“", "x`”; Write-Host INJECTED; `“y", "x`\"; Write-Host INJECTED; `\"y",
        "$(Write-Host INJECTED)", "x$(Write-Host INJECTED)y", "$env:TEMP", "${env:TEMP}", "$x", "x`", "`", "``", "x`$(Write-Host INJECTED)", "`n Write-Host INJECTED",
        "x; Write-Host INJECTED", "x | Write-Host INJECTED", "x & Write-Host INJECTED", "x && calc", "x) ; (Write-Host INJECTED", "x } ; { Write-Host INJECTED", "@(Write-Host INJECTED)", "#x", "x #", "--%", "-Force", "–Force", "/delete", "/v", "x,y", "x>y", "<x", "x^&calc",
        "x\" /delete \"", "Ion Popescu\" /delete \"", "x\\", "a b\\", "\\", "%CMDCMDLINE:~0,1%&calc&", "%PATH%", "100% sigur", "%%", "x\" & calc & \"y",
        "x\rWrite-Host INJECTED", "x\nWrite-Host INJECTED", "x\r\nWrite-Host INJECTED\r\n", "x\0y", "x\u001b; Write-Host INJECTED", "x\u0085Write-Host INJECTED", "x\u2028Write-Host INJECTED", "x\u2029Write-Host INJECTED", "x\ty", "x\u0003y", "x\u007fy",
        "Serviciu cu spații", "ștergere", "x\u00a0y", "x\u200by", "x\u202ey", "Ion Popescu’s", "„Firmă” SRL", "日本", "\ud83d\ude00", "a.b-c_d:e", "Bob's $x",
        new string('W', 70) + "“; Write-Host INJECTED; “", new string('a', 70) + "$(Write-Host INJECTED)", new string('a', 70) + "`", new string('a', 90), new string('a', 90) + "’b",
    ];

    /// <summary>Every kind of step that writes a name of the evidence, as the parsers write its place; „{0}” is the name.</summary>
    public static readonly string[] Places =
    [
        "Services[{0}]", @"Tasks[\{0}]", "WmiSubscriptions[{0}->consumator]", "WmiSubscriptions[filtru->{0}]", @"Startup[C:\ProgramData\Startup\{0}.lnk]", @"Startup[C:\Users\{0}\Startup\a.exe]",
        "LocalAccounts[{0}]", "LocalAdministrators[{0}]", "Autoruns[{0}]", @"SYSTEM\ControlSet001\Services\{0}", @"SYSTEM\ControlSet001\Services\{0}\ImagePath",
        @"NTUSER\Software\Microsoft\Windows\CurrentVersion\Run\{0}", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run\{0}", @"SYSTEM\MountedDevices, valoarea {0}", @"SYSTEM\{0}, valoarea x",
        @"SYSTEM\ControlSet001\Services\bam\State\UserSettings\...\S-1-5-21-1\{0}", @"SOFTWARE\{0}\...\S-1-5-21-1\a.exe", @"Amcache.hve\Root\InventoryApplicationFile\{0}",
        @"UsrClass\Local Settings\Software\Microsoft\Windows\Shell\MuiCache\{0}", @"NTUSER\{0}#deleted", "{0}.pf#run1", "line=7", "EventRecordID=7", "auditpol:{0CCE9215-69AE-11D9-BED3-505054503030}", "{0}",
    ];

    /// <summary>The steps for a name: the stored copy has it too, because a file is kept with the name it had.</summary>
    public static IReadOnlyList<VerificationStep> Steps(string place, string name)
    {
        var stored = "Raw/" + string.Concat(name.Where(c => !char.IsControl(c))) + (place.StartsWith("EventRecordID", StringComparison.Ordinal) ? ".evtx" : ".dat");
        var item = new EvidenceItem { EvidenceId = "E-0001", CaseId = "c", Source = "s", SourceType = "x", StoredPath = stored, Sha256 = "AB", Size = 1 };
        var row = new TimelineEvent { Time = Timestamp.Unknown(), Source = "s", Summary = "x", EvidenceId = "E-0001", Locator = place, EventId = "7" };
        row.Fields["Subcategory"] = name;
        return ManualVerification.For(new EvidenceRef("E-0001", place.Replace("{0}", name), "d", "AB", "citat"), item, "/cazuri/C1", row);
    }

    private const string Harmless = "Nume1";
    private const string Single = "'‘’‚‛", Double = "\"“”„";

    /// <summary>A command as PowerShell reads it: words, where a text in quotation marks is a part of one word whatever it holds, and operators.</summary>
    private static List<string> Words(string command)
    {
        var words = new List<string>();
        StringBuilder? word = null;
        void End() { if (word is not null) words.Add("text " + word); word = null; }
        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            string quotes = Single.Contains(c) ? Single : Double.Contains(c) ? Double : "";
            if (quotes.Length > 0)
            {
                word ??= new StringBuilder();
                for (i++; ; i++)
                {
                    Assert.True(i < command.Length, "textul nu se închide: " + command);
                    if (quotes == Double && command[i] == '`') i++;
                    else if (quotes == Double && command[i] == '$') word.Append("<valoare>");
                    else if (quotes.Contains(command[i])) { if (i + 1 < command.Length && quotes.Contains(command[i + 1])) i++; else break; }
                    word.Append(command[i]);
                }
            }
            else if (char.IsWhiteSpace(c)) End();
            else if (";|&(){},<>`@#$".Contains(c)) { End(); words.Add("semn " + c); }
            else (word ??= new StringBuilder()).Append(c);
        }
        End();
        return words;
    }

    private static bool Sign(string word) => word.StartsWith("semn ", StringComparison.Ordinal);
    private static string InQuery(string name) => name.Replace("\\", "\\\\").Replace("'", "\\'");
    private static string InFile(string name) => string.Concat(name.Where(c => !char.IsControl(c)).Select(c => c is '\u2028' or '\u2029' ? ' ' : c));

    [Fact]
    public void A_name_is_one_argument_of_the_same_command_or_is_not_in_it()
    {
        Assert.True(Names.Distinct().Count() >= 60, Names.Distinct().Count().ToString());
        int written = 0, left = 0;
        foreach (var place in Places)
        {
            var plain = Steps(place, Harmless).Where(s => s.IsCommand).Select(s => Words(s.Action)).ToList();
            var without = Steps(place, "x\u0001y").Where(s => s.IsCommand).Select(s => Words(s.Action.Replace("Raw/xy.", "Raw/Nume1."))).ToList();   // the commands for a name that no command can hold
            foreach (var name in Names)
                foreach (var step in Steps(place, name))
                {
                    Assert.DoesNotContain(step.ToLine(), c => char.IsControl(c) || c is '\u2028' or '\u2029');
                    if (!step.IsCommand) continue;
                    var words = Words(step.Action);
                    bool Same(List<string> of, Func<string, string> write) => words.SequenceEqual(of.Select(w => w.Replace(Harmless, write(name))));
                    // „\” is also the mark between two keys and „,” the one before a value: the name can end in another place, and the operators of the command stay the same
                    if (name.Contains('\\') || name.Contains(',')) { Assert.Contains(plain.Concat(without), p => p.Where(Sign).SequenceEqual(words.Where(Sign))); continue; }
                    if (plain.Any(p => Same(p, n => n) || Same(p, InQuery) || Same(p, InFile))) { written++; continue; }
                    Assert.True(without.Any(p => Same(p, InFile)), $"{place} cu „{name}”: {step.Action}");
                    left++;
                }
        }
        Assert.True(written > 1000 && left > 100, $"{written} {left}");
    }

    /// <summary>„reg query …”, „net user …” are also typed in the command prompt: there only „"” makes a text, „%…%” is replaced even inside it, and the name must stay inside.</summary>
    [Fact]
    public void A_command_for_a_program_stays_one_command_in_the_command_prompt_too()
    {
        int seen = 0;
        foreach (var place in Places)
            foreach (var name in Names)
                foreach (var step in Steps(place, name).Where(s => s.IsCommand && new[] { "reg ", "net ", "sc.exe ", "schtasks ", "auditpol ", "manage-bde " }.Any(p => s.Action.StartsWith(p, StringComparison.Ordinal))))
                {
                    seen++;
                    var parts = step.Action.Split('"');
                    Assert.True(parts.Length % 2 == 1, step.Action);
                    Assert.DoesNotContain(string.Concat(parts.Where((_, i) => i % 2 == 0)), c => "&|<>^()%;".Contains(c));   // outside the text
                    Assert.True(step.Action.Count(c => c == '%') < 2, step.Action);
                    Assert.All(parts.Where((_, i) => i % 2 == 1), t => Assert.False(t.EndsWith('\\'), step.Action));        // „\"” would not end the text for the program
                }
        Assert.True(seen > 500, seen.ToString());
    }

    /// <summary>A command copied from the printed report comes as two lines when the paper was too narrow: the second one can begin with the name, and then only a text in quotation marks runs nothing.</summary>
    [Theory]
    [InlineData(@"C:\Users\Public\evil.exe")]
    [InlineData(@"\\10.0.0.5\x\evil.exe")]
    [InlineData("evil.exe")]
    [InlineData("Stop-Computer")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public void A_value_name_that_could_be_run_from_a_line_of_its_own_is_in_quotation_marks(string name)
    {
        var steps = ManualVerification.For(new EvidenceRef("E-0001", @"SYSTEM\MountedDevices, valoarea " + name, "d"), null);
        Assert.Contains(steps, s => s.IsCommand && s.Action == "reg query \"HKLM\\SYSTEM\\MountedDevices\" /v \"" + name + "\"");
    }

    /// <summary>
    /// Review r17a, 3: QuestPDF breaks a word longer than the line at any character, and the command copied from the paper comes in two lines. Wherever a text in quotation marks is broken, nothing
    /// of the name becomes a command: no new sign outside the texts and no „$(…)” or „${…}” inside „"…"”.
    /// </summary>
    [Fact]
    public void A_command_broken_in_two_by_the_printed_page_still_runs_nothing_of_the_name()
    {
        int tried = 0;
        foreach (var place in Places)
            foreach (var name in Names.Where(n => n.IndexOfAny(['"', '`', '$', '\'', '“', '”', '„', '‘', '’', '‚', '‛']) >= 0))
                foreach (var step in Steps(place, name).Where(s => s.IsCommand && !s.Tool.EndsWith("PowerShell (ca administrator)", StringComparison.Ordinal)))
                {
                    var signs = Words(step.Action).Where(Sign).ToList();
                    for (int at = 1; at < step.Action.Length; at++)
                    {
                        var broken = step.Action.Insert(at, "\n");
                        if (Runs(broken) is not { } now) continue;   // a text that does not close runs nothing: PowerShell asks for its end
                        tried++;
                        Assert.True(now.SequenceEqual(signs), $"{place} cu „{name}”: {broken}");
                    }
                }
        Assert.True(tried > 20_000, tried.ToString());
    }

    /// <summary>The signs outside the texts and every „$(”, „${” that PowerShell would run inside one; null when a text does not close.</summary>
    private static List<string>? Runs(string command)
    {
        var signs = new List<string>();
        for (int i = 0; i < command.Length; i++)
        {
            char c = command[i];
            string quotes = Single.Contains(c) ? Single : Double.Contains(c) ? Double : "";
            if (quotes.Length == 0) { if (";|&(){},<>`@#$".Contains(c)) signs.Add("semn " + c); continue; }
            for (i++; ; i++)
            {
                if (i >= command.Length) return null;
                if (quotes == Double && command[i] == '`') { i++; continue; }
                if (quotes == Double && command[i] == '$' && i + 1 < command.Length && command[i + 1] is '(' or '{') signs.Add("rulat în text");
                if (!quotes.Contains(command[i])) continue;
                if (i + 1 < command.Length && quotes.Contains(command[i + 1])) i++; else break;
            }
        }
        return signs;
    }

    /// <summary>
    /// Review r18a, F6: the command prompt does not wait for the end of a text, so the second line of a broken command runs there („reg query … /v "calc&calc&calc&calc"”). Where a text in quotation marks
    /// can be broken at a space or at such a sign, the step says „Numai în PowerShell” before the command.
    /// </summary>
    [Fact]
    public void A_command_that_the_command_prompt_would_run_from_its_second_line_says_that_it_is_for_PowerShell_only()
    {
        const string Run = @"NTUSER\Software\Microsoft\Windows\CurrentVersion\Run\";
        VerificationStep Query(string locator) => ManualVerification.For(new EvidenceRef("E-0001", locator, "d"), null).First(s => s.IsCommand);
        Assert.StartsWith("Numai în PowerShell: reg query \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v \"calc&calc&calc&calc\" → ", Query(Run + "calc&calc&calc&calc").ToLine());
        Assert.StartsWith("Numai în PowerShell: net user \"ana shutdown -s\" → ", Query("LocalAccounts[ana shutdown -s]").ToLine());
        Assert.StartsWith("PowerShell: reg query \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v OneDrive → ", Query(Run + "OneDrive").ToLine());

        int marked = 0;
        foreach (var place in Places)
            foreach (var name in Names)
                foreach (var step in Steps(place, name).Where(s => s.IsCommand))
                {
                    bool can = System.Text.RegularExpressions.Regex.IsMatch(string.Concat(System.Text.RegularExpressions.Regex.Matches(step.Action, "'[^']*'|\"(?:`.|[^\"`])*\"").Select(m => m.Value)), @"[\s&|<>^]");
                    if (can) marked++;
                    Assert.True(can == step.Tool.StartsWith("Numai în PowerShell", StringComparison.Ordinal), $"{place} cu „{name}”: {step.ToLine()}");
                }
        Assert.True(marked > 500, marked.ToString());

        // a sentence of a finding has no such mark: a name with a sign of the command prompt is not in its command
        Assert.All(Names.Append("x & calc").Where(n => n.IndexOfAny(['&', '|', '<', '>', '^']) >= 0), n => Assert.StartsWith("Get-LocalUser", ManualVerification.NetUser(n)));
        Assert.Contains("rulați numai în PowerShell „reg query \"HKLM\\SYSTEM\\ControlSet001\\Services\\a&calc\" /v ImagePath”", ConfigurationSteps.Registry([@"SYSTEM\ControlSet001\Services\a&calc\ImagePath"]));
        Assert.StartsWith("rulați „reg query \"HKLM\\SYSTEM\\ControlSet001\\Services\\a\" /v ImagePath”", ConfigurationSteps.Registry([@"SYSTEM\ControlSet001\Services\a\ImagePath"]));
    }

    /// <summary>The findings say the same two commands in a sentence, outside a step.</summary>
    [Fact]
    public void The_command_for_an_account_and_the_one_for_a_value_are_those_of_the_steps()
    {
        foreach (var name in Names)
        {
            string First(string place) => Steps(place, name).First(s => s.IsCommand).Action;
            Assert.Equal(First("LocalAccounts[{0}]"), ManualVerification.NetUser(name));
            Assert.Equal(First(@"SYSTEM\ControlSet001\Services\{0}\ImagePath"), ManualVerification.RegQuery(@"HKLM\SYSTEM\ControlSet001\Services\" + name, "ImagePath"));
            if (!name.Contains('\\')) Assert.Equal(First(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run\{0}"), ManualVerification.RegQuery(@"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run", name));
        }
    }

    /// <summary>Review r16a: the same names in the sentences of the configuration findings (the check after the repair, the account rules, the audit policy).</summary>
    [Fact]
    public void The_commands_in_the_configuration_findings_are_those_of_the_steps()
    {
        int n = 0;
        foreach (var name in Names)
        {
            if (!name.Contains('\\'))
                Assert.Contains($"„{ManualVerification.RegQuery(@"HKLM\SYSTEM\ControlSet001\Services\" + name, "ImagePath")}”", ConfigurationSteps.Registry([@"SYSTEM\ControlSet001\Services\" + name + @"\ImagePath"]));
            TimelineEvent Row(string source, string locator, params (string K, string V)[] f)
            {
                var e = new TimelineEvent { Time = Timestamp.FromUtc(new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc), "", "test"), Source = source, Summary = "s", EvidenceId = "E-0001", Locator = locator };
                foreach (var (k, v) in f) e.Fields[k] = v;
                return e;
            }
            var found = LocalSecurityAudit.Evaluate([
                Row(LocalSecurityAudit.AccountsSource, $"LocalAccounts[{name}]", ("Name", name), ("Enabled", "da"), ("PasswordRequired", "nu"), ("PasswordExpires", "nu"), ("Sid", "S-1-5-21-1-2-3-1001")),
                Row(LocalSecurityAudit.AuditSource, "auditpol:{0CCE9215-69AE-11D9-BED3-505054503030}", ("Subcategory", name), ("SubcategoryGuid", "0CCE9215-69AE-11D9-BED3-505054503030"), ("Setting", "?"), ("AuditSuccess", "necunoscut"), ("AuditFailure", "necunoscut")),
            ], "LAB-PC", () => $"F-{++n}");
            var texts = found.Findings.SelectMany(f => f.RecommendedNextSteps.Append(f.Description).Append(f.PlainWhat).Concat(f.Limitations)).Concat(found.Gaps.SelectMany(g => new[] { g.AlternativeSource, g.Reason, g.Impact })).ToList();
            // the advice of the rule has „nume” in the place of the account
            var accounts = texts.Where(t => t.Contains("net user", StringComparison.Ordinal) && !t.Contains("net user \"nume\"", StringComparison.Ordinal) || t.Contains("Get-LocalUser", StringComparison.Ordinal)).ToList();
            Assert.NotEmpty(accounts);
            Assert.All(accounts, t => Assert.Contains(ManualVerification.NetUser(name), t));
            Assert.All(texts.Where(t => t.Contains("/subcategory:", StringComparison.Ordinal) && !t.Contains("/subcategory:\"{", StringComparison.Ordinal)), t => Assert.Contains(ManualVerification.AuditPolicyQuery(name, "0CCE9215-69AE-11D9-BED3-505054503030"), t));
        }
    }

    [Theory]
    [InlineData("Services[x”; Write-Host INJECTED; “y]", "Get-CimInstance Win32_Service -Filter 'Name=''x”; Write-Host INJECTED; “y''' | Format-List *")]
    [InlineData("Services[aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa“; calc; “]", "Get-CimInstance Win32_Service -Filter 'Name=''aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa“; calc; “''' | Format-List *")]
    [InlineData("Services[MSSQL$X]", "Get-CimInstance Win32_Service -Filter 'Name=''MSSQL$X''' | Format-List *")]
    [InlineData(@"NTUSER\Software\Microsoft\Windows\CurrentVersion\Run\‘x", "reg query \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v \"‘x\"")]
    [InlineData(@"Startup[C:\Startup\x’; Write-Host INJECTED; ‘y.exe]", "Get-FileHash -LiteralPath 'C:\\Startup\\x’’; Write-Host INJECTED; ‘‘y.exe' -Algorithm SHA256")]
    public void The_commands_of_the_review_hold_the_name_as_text(string locator, string expected) =>
        Assert.Contains(ManualVerification.For(new EvidenceRef("E-0001", locator, "d"), null), s => s.IsCommand && s.Action == expected);

    [Theory]
    [InlineData("LocalAccounts[Ion Popescu\" /delete \"]", "Get-LocalUser | Format-List Name,Enabled,PasswordRequired,PasswordExpires,SID", "numele contului „Ion Popescu\" /delete \"”")]   // Windows PowerShell gives net.exe three arguments
    [InlineData("Services[x\u001b; calc]", "Get-CimInstance Win32_Service | Format-List Name,PathName,StartMode,State,StartName", "numele serviciului „x ; calc”")]
    [InlineData(@"NTUSER\Software\Microsoft\Windows\CurrentVersion\Run\Upd”; calc; “y", "reg query \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\"", "numele valorii „Upd”; calc; “y”")]   // the text of a program stays in „"…"”, for the command prompt too
    [InlineData(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run\x$(calc)", "reg query \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run\"", "numele valorii „x$(calc)”")]
    [InlineData("Tasks[\\x\" /create]", "schtasks /query /v /fo LIST", "numele activității „\\x\" /create”")]
    [InlineData("SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run\\%CMDCMDLINE:~0,1%&calc&", "reg query \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run\"", "numele valorii „%CMDCMDLINE:~0,1%&calc&”")]
    [InlineData("SYSTEM\\ControlSet001\\Services\\x\" y\\ImagePath", "reg query \"HKLM\\SYSTEM\\ControlSet001\\Services\"", "numele cheii „x\" y\\ImagePath”")]
    public void A_name_that_no_command_can_hold_is_told_in_the_step_and_the_command_lists_all(string locator, string command, string says)
    {
        var steps = ManualVerification.For(new EvidenceRef("E-0001", locator, "d"), null);
        var step = Assert.Single(steps, s => s.IsCommand && s.Action == command);
        Assert.Contains(says + " conține caractere care ar schimba comanda, de aceea lipsește din ea", step.Compare);
        Assert.DoesNotContain(steps, s => s.IsCommand && s.Action.Contains("net user", StringComparison.Ordinal));
    }

    [Fact]
    public void Ordinary_names_keep_the_exact_command()
    {
        string First(string locator) => ManualVerification.For(new EvidenceRef("E-0001", locator, "d"), null).First(s => s.IsCommand).Action;
        Assert.Equal("reg query \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run\" /v SecurityHealth", First(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run\SecurityHealth"));
        Assert.Equal("reg query \"HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Run\" /v \"Some Value\"", First(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Some Value"));
        Assert.Equal("reg query \"HKLM\\SYSTEM\\ControlSet001\\Services\\MSSQL`$SQLEXPRESS\\Parameters\" /v ServiceDll", First(@"SYSTEM\ControlSet001\Services\MSSQL$SQLEXPRESS\Parameters\ServiceDll"));
        Assert.Equal("net user \"ana\"", First("LocalAccounts[ana]"));
        Assert.Equal("net user \"Ștefan Popescu\"", First("LocalAccounts[Ștefan Popescu]"));
        Assert.Equal("schtasks /query /tn \"\\Backup 50%\" /v /fo LIST", First(@"Tasks[\Backup 50%]"));   // one „%” replaces nothing
    }

    [Fact]
    public void The_scripts_for_the_mail_administrator_hold_the_mailbox_as_text()
    {
        const string mailbox = "a@b.ro’; Write-Host INJECTED; ‘x";
        foreach (var script in new[] { MailInvestigation.ExchangeOnlineScript(mailbox, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), @"C:\x"), MailInvestigation.ExchangeOnPremScript(mailbox, DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddDays(1), @"C:\x") })
        {
            var line = Assert.Single(script.Split('\n'), l => l.StartsWith("$mbx = ", StringComparison.Ordinal));
            Assert.StartsWith("$mbx = 'a@b.ro’’; Write-Host INJECTED; ‘‘x'; $start = ", line);
            Assert.Equal("text " + mailbox, Words(line)[3]);
        }
    }

    [Fact]
    public void The_remote_package_still_names_the_station_and_what_it_collects()
    {
        var script = RemoteCollection.PackageScript(new RemoteCollectionRequest(Guid.Empty.ToString(), "C", "LAB-PC", "op", "j", ["evtx:Security"], DateTimeOffset.UnixEpoch), new string('A', 64));
        Assert.Contains("$ExpectedHost = 'LAB-PC'", script);
    }
}
