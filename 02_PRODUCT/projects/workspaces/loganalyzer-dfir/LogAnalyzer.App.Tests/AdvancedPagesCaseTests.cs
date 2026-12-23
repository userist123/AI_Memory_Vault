using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The advanced pages with an open case.</summary>
[Collection(GlobalStateCollection.Name)]   // PlainStory.CurrentPersonOf: a users register loaded by another test would tell the stored sentences again
public class AdvancedPagesCaseTests : IDisposable
{
    private readonly Func<string, string?>? _personOf = LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOf;
    public AdvancedPagesCaseTests() { if (_personOf is not null) LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOf = null; }
    public void Dispose() { if (_personOf is not null) LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOf = _personOf; }

    private static string View(string file)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "LogAnalyzer.App"))) d = d.Parent;
        return File.ReadAllText(Path.Combine(d!.FullName, "LogAnalyzer.App", "Views", file));
    }

    [Fact]
    public void The_general_panel_rows_of_a_case_carry_the_plain_sentence_of_the_investigation_page()
    {
        var f = new Finding { FindingId = "F-1", RuleId = "R", Title = "t", Severity = Severity.High, Description = "d", Plain = "Contul X a șters jurnalul." };
        var row = Assert.Single(MainViewModel.IssuesFromFindings([f]));
        Assert.Equal(LogAnalyzer.Dfir.Language.PlainStory.Current(f), row.Plain);
        Assert.NotEqual("", row.Plain);
        Assert.Contains("Contul X a șters jurnalul", row.Happened);     // what the table shows is made of the same sentence
        Assert.Contains("Binding=\"{Binding Happened, Mode=OneWay}\" Width=\"3*\" MinWidth=\"220\"", View("DashboardView.xaml"));
    }

    private static EvidenceItem Item(string id) => new()
    {
        EvidenceId = id, CaseId = "C", OriginalName = id + ".bin", StoredPath = "Evidence/" + id, Sha256 = "aa", Source = "s", SourceType = "file",
    };

    [Fact]
    public void Every_evidence_file_the_yara_test_leaves_out_is_named_with_the_reason()
    {
        const long mb = 1024 * 1024;
        var sizes = new System.Collections.Generic.Dictionary<string, long?> { ["E1"] = 10, ["E2"] = 312 * mb, ["E3"] = null, ["E4"] = 64 * mb };
        var (files, note) = MainViewModel.WorkbenchFiles([Item("E1"), Item("E2"), Item("E3"), Item("E4")], e => sizes[e.EvidenceId]);
        Assert.Equal(["E1", "E4"], files.Select(e => e.EvidenceId));
        Assert.Contains("Nu sunt testate aici (2)", note);
        Assert.Contains("E2.bin: 312 MB, peste limita de 64 MB", note);
        Assert.Contains("peste limita de 256 MB a investigației", note);
        Assert.Contains("E3.bin: fișierul nu se găsește", note);
        Assert.Equal("", MainViewModel.WorkbenchFiles([Item("E1")], _ => 1).Note);
    }

    private static TimelineEvent Ev(string source, string locator) => new()
    {
        Time = new Timestamp(new DateTimeOffset(2026, 11, 11, 8, 46, 0, TimeSpan.Zero), "", ""), Source = source, EvidenceId = "E1", Summary = "pornește automat",
        Locator = locator, TimeSemantics = "key last written",
    };

    [Fact]
    public void The_registry_page_gets_the_records_of_the_case_with_key_time_and_meaning()
    {
        var run = Ev("RunKey", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Demo");
        run.Fields["ValueName"] = "Demo";
        var records = AdvancedCaseData.RegistryRecords([run, Ev("Prefetch", "C:/x.pf"), Ev("USB", @"SYSTEM\ControlSet001\Enum\USBSTOR\x")]).ToList();
        Assert.Equal(2, records.Count);
        Assert.Equal(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", records[0].KeyPath);
        Assert.Equal("Demo", records[0].ValueName);
        Assert.Contains("Persist", records[0].Category);   // the category filter of the page still finds it
        Assert.Equal("2026-11-11 08:46:00 UTC (ultima scriere a cheii) ▸ pornește automat", records[0].ValueData);
        Assert.Equal("Dispozitiv USB", records[1].Category);
    }

    [Fact]
    public void An_empty_registry_page_says_whether_the_hive_was_missing_or_not_readable()
    {
        Assert.Contains("nu a fost colectat sau importat", AdvancedCaseData.NoRegistryText("C1", [Item("E1")], []));
        var hive = new EvidenceItem { EvidenceId = "E2", CaseId = "C", OriginalName = "SYSTEM", StoredPath = "x", Sha256 = "aa", Source = "Registry:SYSTEM", SourceType = "system_hive" };
        Assert.Contains("1 fișier de registru", AdvancedCaseData.NoRegistryText("C1", [hive], []));
    }

    /// <summary>Review R13B: these pages and the timeline of a case showed the summary of an event with the password of its command in it.</summary>
    [Fact]
    public void The_pages_show_the_command_of_an_event_without_its_password()
    {
        const string command = @"C:\Windows\System32\net.exe use Z: \\10.0.0.5\d Wq7TopSecret /user:LAB\user", shown = @"use Z: \\10.0.0.5\d ••• /user:LAB\user";
        var row = new TimelineEvent { Time = Timestamp.Unknown(), Source = "EventLog:Security", EventId = "4688", EvidenceId = "E1", Locator = "EventRecordID=1", Summary = "Proces pornit: " + command };
        var run = new TimelineEvent { Time = Timestamp.Unknown(), Source = "RunKey", EvidenceId = "E1", Locator = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run\Demo", Summary = "Run Demo = " + command };
        var start = new LogAnalyzer.Core.Models.ParsedEvent
        {
            EventId = 4688, ProviderName = "Microsoft-Windows-Security-Auditing", Message = "A new process has been created. Process Command Line: " + command,
            XmlData = $"<Event><EventData><Data Name='SubjectUserName'>ana</Data><Data Name='NewProcessName'>C:\\Windows\\System32\\net.exe</Data><Data Name='CommandLine'>{command}</Data></EventData></Event>",
        };
        var service = new LogAnalyzer.Core.Models.ParsedEvent
        {
            EventId = 7045, ProviderName = "Service Control Manager", Message = "A service was installed in the system. Service File Name: " + command,
            XmlData = $"<Event><System><Provider Name='Service Control Manager'/><EventID>7045</EventID></System><EventData><Data Name='ServiceName'>s</Data><Data Name='ImagePath'>{command}</Data></EventData></Event>",
        };
        foreach (var text in new[]
                 {
                     AdvancedCaseData.TimelineRow(row).Description, AdvancedCaseData.EventRecord(row)!.Message!, Assert.Single(AdvancedCaseData.RegistryRecords([run])).ValueData!,
                     AdvancedCaseData.TimelineText(start), AdvancedCaseData.TimelineText(service),
                     (string)LogAnalyzer.UI.Views.SecretFreeConverter.Instance.Convert(row.Summary, typeof(string), "", System.Globalization.CultureInfo.InvariantCulture),
                 })
        {
            Assert.DoesNotContain("Wq7TopSecret", text);
            Assert.Contains(shown, text);
        }
        Assert.EndsWith(command, row.Summary);       // the row keeps the original: the filter and the rules read it
        var view = View("InvestigationView.xaml");
        Assert.DoesNotContain("Header=\"Rezumat\" Binding=\"{Binding Summary}\"", view);
        Assert.Equal(3, view.Split("{Binding Summary, Converter={x:Static local:SecretFreeConverter.Instance}}").Length);
    }

    [Fact]
    public void A_process_start_gets_a_plain_line_first_and_an_unknown_event_keeps_its_text()
    {
        var start = new LogAnalyzer.Core.Models.ParsedEvent
        {
            EventId = 4688, ProviderName = "Microsoft-Windows-Security-Auditing", Message = "A new process has been created.",
            XmlData = "<Event><EventData><Data Name='SubjectUserName'>ana</Data><Data Name='NewProcessName'>C:\\x\\tool.exe</Data><Data Name='CommandLine'>tool.exe -a</Data></EventData></Event>",
        };
        var text = AdvancedCaseData.TimelineText(start);
        Assert.StartsWith("Contul ana a pornit programul C:", text);
        Assert.Contains("linia de comandă: tool.exe -a", text);
        Assert.EndsWith("A new process has been created.", text);
        var other = new LogAnalyzer.Core.Models.ParsedEvent { EventId = 9999, Message = "raw" };
        Assert.Equal("raw", AdvancedCaseData.TimelineText(other));
    }
}
