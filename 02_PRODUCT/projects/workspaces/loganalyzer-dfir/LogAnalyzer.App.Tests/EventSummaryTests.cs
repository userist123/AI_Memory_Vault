using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The short text of a row of „Jurnale Windows” says the fact: every row of the demonstration began with „Date sintetice — Microsoft-Windows-Security-Auditing 46…” and none said which program.</summary>
public sealed class EventSummaryTests
{
    private static ParsedEvent E(int id, string provider, params (string Name, string Value)[] fields) => new()
    {
        EventId = id, ProviderName = provider, MachineName = "LAB-PC", Message = "A new process has been created.\r\n\r\nCreator Subject:\r\n\tAccount Name:\t\tana",
        XmlData = "<Event><EventData>" + string.Concat(fields.Select(f => $"<Data Name=\"{f.Name}\">{System.Net.WebUtility.HtmlEncode(f.Value)}</Data>")) + "</EventData></Event>",
    };
    private const string Security = "Microsoft-Windows-Security-Auditing";
    private static readonly (string, string)[] ByAna = [("SubjectUserName", "ana"), ("SubjectDomainName", "LAB")];

    [Fact]
    public void A_started_program_is_named_with_who_started_it_and_the_command() =>
        Assert.Equal(@"Program pornit: cmd.exe, de contul LAB\ana. Comanda: cmd.exe /c whoami",
            EventSummary.Of(E(4688, Security, [.. ByAna, ("NewProcessName", @"C:\Windows\System32\cmd.exe"), ("CommandLine", "cmd.exe /c whoami")])));

    [Fact]
    public void Without_a_command_line_the_file_is_named() =>
        Assert.Equal(@"Program pornit: x.exe, de contul LAB\ana. Fișierul: C:\Temp\x.exe", EventSummary.Of(E(4688, Security, [.. ByAna, ("NewProcessName", @"C:\Temp\x.exe")])));

    [Theory]
    [InlineData(4624, "10", "10.0.0.5", @"Conectare reușită: LAB\ion (prin Remote Desktop), de la adresa 10.0.0.5")]
    [InlineData(4624, "2", "127.0.0.1", @"Conectare reușită: LAB\ion (la tastatură)")]
    [InlineData(4625, "3", "10.0.0.5", @"Conectare refuzată: LAB\ion (prin rețea), de la adresa 10.0.0.5")]
    public void A_logon_says_who_how_and_from_where(int id, string type, string address, string expected) =>
        Assert.Equal(expected, EventSummary.Of(E(id, Security, ("TargetUserName", "ion"), ("TargetDomainName", "LAB"), ("LogonType", type), ("IpAddress", address))));

    [Theory]
    [InlineData("0x2", "Fișier scris:")]
    [InlineData("0x1", "Fișier citit:")]
    [InlineData("0x80", "Fișier folosit:")]
    [InlineData("0x10000", "Drept de ștergere folosit asupra fișierului")]
    public void A_used_file_is_named_after_the_right_that_was_used(string mask, string start) =>
        Assert.Equal(start + @" D:\Date\plan.docx, de contul LAB\ana, cu programul winword.exe",
            EventSummary.Of(E(4663, Security, [.. ByAna, ("ObjectType", "File"), ("ObjectName", @"D:\Date\plan.docx"), ("AccessMask", mask), ("ProcessName", @"C:\Office\winword.exe")])));

    [Fact]
    public void A_deletion_right_is_read_from_the_codes_and_from_the_text_of_an_export_and_never_called_a_deletion()
    {
        Assert.StartsWith("Drept de ștergere folosit", EventSummary.Of(E(4663, Security, ("ObjectType", "File"), ("ObjectName", @"D:\a.xlsx"), ("AccessList", "%%1537\r\n\t\t"))));
        var csv = new ParsedEvent
        {
            EventId = 4663, ProviderName = Security,
            Message = "An attempt was made to access an object.\r\n\r\nSubject:\r\n\tAccount Name:\t\tion\r\n\r\nObject:\r\n\tObject Type:\t\tFile\r\n\tObject Name:\t\tD:\\a.xlsx\r\n\r\nAccess Request Information:\r\n\tAccesses:\t\tDELETE\r\n",
        };
        Assert.Equal(@"Drept de ștergere folosit asupra fișierului D:\a.xlsx, de contul ion", EventSummary.Of(csv));
        Assert.DoesNotContain("șters", EventSummary.Of(csv));
        Assert.StartsWith("Fișier sau alt obiect auditat șters, de contul LAB\\ana", EventSummary.Of(E(4660, Security, ByAna)));
        Assert.StartsWith("Cerere de deschidere cu ștergere a fișierului", EventSummary.Of(E(4659, Security, ("ObjectType", "File"), ("ObjectName", @"D:\a.xlsx"))));
        Assert.EndsWith(", cu drept de ștergere", EventSummary.Of(E(5145, Security, ("ShareName", @"\\*\Date"), ("RelativeTargetName", "a.txt"), ("AccessMask", "0x10000"))));
    }

    [Fact]
    public void An_installed_service_is_named_with_its_file() =>
        Assert.Equal(@"Serviciu instalat: Actualizare. Fișierul: C:\Temp\a.exe -k", EventSummary.Of(E(7045, "Service Control Manager", ("ServiceName", "Actualizare"), ("ImagePath", @"C:\Temp\a.exe -k"), ("ServiceType", "user mode service"))));

    [Fact]
    public void A_changed_group_and_a_new_account_say_who_did_it()
    {
        Assert.Equal(@"Cont creat: LAB\nou, de contul LAB\ana", EventSummary.Of(E(4720, Security, [.. ByAna, ("TargetUserName", "nou"), ("TargetDomainName", "LAB")])));
        Assert.Equal(@"Cont adăugat în grupul Administrators: nou, de contul LAB\ana",
            EventSummary.Of(E(4732, Security, [.. ByAna, ("TargetUserName", "Administrators"), ("MemberName", "CN=nou,CN=Users,DC=lab")])));
    }

    /// <summary>1102 is written by „Microsoft-Windows-Eventlog”, not by the provider of the other Security events: it fell to its English text.</summary>
    [Fact]
    public void A_cleared_log_is_named_in_Romanian_whoever_wrote_the_event()
    {
        ParsedEvent Cleared(int id, string provider, string channel = "") => new()
        {
            EventId = id, ProviderName = provider, Message = id == 1102 ? "The audit log was cleared." : "The System log file was cleared.",
            XmlData = "<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Channel>System</Channel></System><UserData><LogFileCleared xmlns='http://manifests.microsoft.com/win/2004/08/windows/eventlog'>" +
                      $"<SubjectUserName>ana</SubjectUserName><SubjectDomainName>LAB</SubjectDomainName>{(channel.Length > 0 ? $"<Channel>{channel}</Channel>" : "")}</LogFileCleared></UserData></Event>",
        };
        Assert.Equal(@"Jurnalul „Security” a fost golit, de contul LAB\ana", EventSummary.Of(Cleared(1102, "Microsoft-Windows-Eventlog")));
        Assert.Equal(@"Jurnalul „Security” a fost golit, de contul LAB\ana", EventSummary.Of(Cleared(1102, Security)));
        Assert.Equal(@"Jurnalul „Application” a fost golit, de contul LAB\ana", EventSummary.Of(Cleared(104, "Microsoft-Windows-Eventlog", "Application")));
        // an exported list keeps only the text
        Assert.Equal("Jurnalul „System” a fost golit", EventSummary.Of(new ParsedEvent { EventId = 104, ProviderName = "Microsoft-Windows-Eventlog", Message = "The System log file was cleared." }));
        Assert.Equal("Jurnalul „Security” a fost golit", EventSummary.Of(new ParsedEvent { EventId = 1102, ProviderName = "Eventlog", Message = "The audit log was cleared." }));
        // the alert names the log as the line of the event does (T16-4)
        foreach (var e in new[]
        {
            Cleared(104, "Microsoft-Windows-Eventlog", "Application"), new ParsedEvent { EventId = 104, ProviderName = "Microsoft-Windows-Eventlog", Message = "The System log file was cleared." },
            new ParsedEvent { EventId = 104, ProviderName = "Microsoft-Windows-Eventlog", Message = "", XmlData = "<Event><EventData><Data Name='Channel'>Setup</Data></EventData></Event>" },
        })
        {
            var log = EventRules.ClearedLog(e);
            Assert.StartsWith($"Jurnalul „{log}” a fost golit", EventSummary.Of(e));
            Assert.Contains($"golire de jurnal ({log})", EventRules.Judge(e)!.Seen);
            Assert.Contains($"a șters jurnalul „{log}”", EventRules.Judge(e)!.Plain);
        }
        var unnamed = new ParsedEvent { EventId = 104, ProviderName = "Microsoft-Windows-Eventlog", Message = "alt text" };
        Assert.Equal(("", "Un jurnal de evenimente a fost golit"), (EventRules.ClearedLog(unnamed), EventSummary.Of(unnamed)));
        Assert.Contains("jurnal nenumit în eveniment", EventRules.Judge(unnamed)!.Seen);
        // 104 of another provider is another event
        Assert.Equal("Task started", EventSummary.Of(new ParsedEvent { EventId = 104, ProviderName = "Microsoft-Windows-TaskScheduler", Message = "Task started" }));
    }

    private static ParsedEvent OfCase(int id, string text) => new() { EventId = id, ProviderName = Security, Message = text, XmlData = AdvancedCaseData.CaseTimelineMarker };

    [Fact]
    public void A_row_of_a_case_timeline_says_the_fact_its_first_fields_hold()
    {
        Assert.Equal(@"Program pornit: cmd.exe, de contul LAB\ana. Fișierul: C:\Windows\cmd.exe (date sintetice)",
            EventSummary.Of(OfCase(4688, $@"Date sintetice — {Security} 4688: SubjectUserName=ana; SubjectDomainName=LAB; NewProcessName=C:\Windows\cmd.exe")));
        // how the account logged on is not among the fields the row kept: nothing is said about it, not that the event lacks it
        Assert.Equal(@"Conectare reușită: LAB\ion", EventSummary.Of(OfCase(4624, $"{Security} 4624: TargetUserName=ion; TargetDomainName=LAB")));
    }

    [Fact]
    public void A_value_that_imitates_a_field_is_not_taken_for_one()
    {
        var text = $@"{Security} 4688: SubjectUserName=ana; NewProcessName=C:\a; SubjectUserName=sef.exe";
        Assert.DoesNotContain("Program pornit", EventSummary.Of(OfCase(4688, text)));
        Assert.Contains("SubjectUserName=ana", EventSummary.Of(OfCase(4688, text)));
    }

    [Fact]
    public void An_event_whose_meaning_is_not_known_keeps_its_own_text_and_one_without_text_shows_its_fields()
    {
        Assert.Equal("Orice text pe două rânduri", EventSummary.Of(new ParsedEvent { EventId = 77, ProviderName = "Altul", Message = "Orice text\r\npe două rânduri" }));
        var bare = E(77, "Altul", ("Cale", @"C:\x"), ("Stare", "0"));
        bare.Message = null;
        Assert.Equal(@"Cale: C:\x; Stare: 0", EventSummary.Of(bare));
        Assert.Equal("Evenimentul nu are un text al lui.", EventSummary.Of(new ParsedEvent { EventId = 77 }));
    }

    [Fact]
    public void A_password_in_a_command_is_hidden_in_the_list_too() =>
        Assert.DoesNotContain("Secret123", EventSummary.Of(E(4688, Security, [.. ByAna, ("NewProcessName", @"C:\Windows\net.exe"), ("CommandLine", "net use \\\\srv\\x /user:ana password:Secret123")])));

    [Fact]
    public void The_pointer_shows_the_fact_and_the_events_own_text()
    {
        var whole = EventSummary.Whole(E(4688, Security, [.. ByAna, ("NewProcessName", @"C:\Windows\cmd.exe")]));
        Assert.StartsWith(@"Program pornit: cmd.exe, de contul LAB\ana", whole);
        Assert.Contains("A new process has been created.", whole);
    }
}
