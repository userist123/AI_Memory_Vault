using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The two summaries on the page of a case: „Autentificări pe cont și adresă” („Identități”) and „Câte evenimente din fiecare fel” („Acoperire în timp”).</summary>
public sealed class CaseSummariesTests : IDisposable
{
    private const string Ion = "S-1-5-21-1111111111-2222222222-3333333333-1105", Auditing = "Microsoft-Windows-Security-Auditing";
    private readonly GapsTestKit _kit = new();
    private static int _record;

    public void Dispose() => _kit.Dispose();

    private static TimelineEvent Ev(string id, int minute, params (string K, string V)[] fields)
    {
        var t = new DateTimeOffset(2026, 11, 7, 8, minute, 0, TimeSpan.Zero);
        var e = new TimelineEvent
        {
            Time = new Timestamp(t, t.ToString("o"), "EVTX SystemTime"), Source = "EventLog:Security", EvidenceId = "E-1", EventId = id, Provider = Auditing, Host = "LAB-PC", Summary = id,
            Locator = $"EventRecordID={Interlocked.Increment(ref _record)}",
        };
        foreach (var (k, v) in fields) e.Fields[k] = v;
        return e;
    }

    private static TimelineEvent Logon(int minute) => Ev("4624", minute, ("TargetUserSid", Ion), ("TargetUserName", "ion"), ("TargetDomainName", "LAB"), ("LogonType", "10"), ("IpAddress", "203.0.113.7"), ("TargetLogonId", "0x" + minute));

    private InvestigationResult Result(params TimelineEvent[] events)
    {
        var r = new InvestigationResult { Case = _kit.Case(_kit.File("a.bin", "alpha")), TimelineCsv = "timeline.csv", Identity = IdentityReconstruction.Build(events) };
        r.Timeline.AddRange(events);
        return r;
    }

    private static void Put(InvestigationViewModel vm, InvestigationResult? r) => typeof(InvestigationViewModel).GetField("_result", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(vm, r);

    private static async Task<InvestigationViewModel> Shown(InvestigationResult r, InvestigationViewModel? page = null)
    {
        var vm = page ?? new InvestigationViewModel();
        Put(vm, r);
        vm.FillSummaries();
        await vm.SummariesMade;
        return vm;
    }

    /// <summary>The thread of the page: what the background work sends to it waits here until the test lets it run.</summary>
    private sealed class PageThread : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Do, object? State)> _sent = new();
        private readonly SynchronizationContext? _before = Current;

        public PageThread() => SetSynchronizationContext(this);
        public override void Post(SendOrPostCallback d, object? state) => _sent.Add((d, state));
        public void RunUntil(Task done)
        {
            while (!done.IsCompleted)
            {
                Assert.True(_sent.TryTake(out var next, TimeSpan.FromMinutes(2)), "nothing came back to the page");
                next.Do(next.State);
            }
        }
        public void Dispose() => SetSynchronizationContext(_before);
    }

    [Fact]
    public async Task The_page_tells_who_signed_in_and_which_events_the_logs_have()
    {
        var vm = await Shown(Result(Logon(1), Logon(2), Ev("4625", 3, ("TargetUserName", "ion"), ("TargetDomainName", "LAB"), ("LogonType", "3"), ("IpAddress", "10.66.0.66")), Ev("4688", 4)));
        Assert.Equal(["LAB\\ion | 203.0.113.7 | De la distanță (Remote Desktop) · tip 10 | reușită | 2", "LAB\\ion | 10.66.0.66 | Din rețea (de exemplu acces la un folder partajat) · tip 3 | eșuată | 1"],
            vm.LogonRows.Select(r => string.Join(" | ", r.Account, r.From, r.Kind, r.Result, r.CountText)));
        Assert.StartsWith("2 înregistrări de autentificare reușită și o înregistrare de autentificare eșuată." + Environment.NewLine + "Se numără înregistrările din jurnale, nu persoanele.", vm.LogonLine);
        Assert.Equal(("4624", "2", "Autentificare reușită pe această stație."), (vm.EventCountRows[0].Kind.EventId, vm.EventCountRows[0].Kind.CountText, vm.EventCountRows[0].Meaning));
        Assert.Equal(["4624", "4625", "4688"], vm.EventCountRows.Select(r => r.Kind.EventId));
        Assert.Equal("4 evenimente dintr-un singur jurnal Windows, de 3 feluri.", vm.EventCountLine);
    }

    [Fact]
    public async Task Without_a_case_or_without_its_files_the_page_says_what_to_do_and_no_zero()
    {
        var vm = new InvestigationViewModel();
        Assert.Equal((InvestigationViewModel.NoCaseText, InvestigationViewModel.NoCaseText), (vm.LogonLine, vm.EventCountLine));
        vm.FillSummaries();
        await vm.SummariesMade;
        Assert.Equal((InvestigationViewModel.NoCaseText, InvestigationViewModel.NoCaseText), (vm.LogonLine, vm.EventCountLine));

        var reopened = new InvestigationResult { Case = _kit.Case(_kit.File("b.bin", "beta")) };   // neither identity.json nor timeline.csv
        await Shown(reopened, vm);
        Assert.Equal("Autentificările nu se pot număra: cazul nu are identitățile reconstituite. Analizați din nou cazul, din „Rulări și diferențe”.", vm.LogonLine);
        Assert.Equal("Evenimentele nu se pot număra: cronologia cazului (Analysis/timeline.csv) lipsește. Analizați din nou cazul, din „Rulări și diferențe”.", vm.EventCountLine);
        Assert.Empty(vm.LogonRows); Assert.Empty(vm.EventCountRows);
        foreach (var command in new[] { vm.ExportLogonsCommand, vm.ExportEventCountsCommand }) command.Execute(null);   // nothing to write: no dialog, and it is said
        Assert.Equal(("Tabelul este gol: nu este nimic de exportat.", "Tabelul este gol: nu este nimic de exportat."), (vm.LogonExportLine, vm.EventCountExportLine));
    }

    [Fact]
    public void The_numbers_of_a_case_that_is_no_longer_on_the_page_are_not_shown()
    {
        var vm = new InvestigationViewModel();
        using var page = new PageThread();
        Put(vm, Result(Logon(1)));
        vm.FillSummaries();
        var first = vm.SummariesMade;
        Put(vm, null);                       // the case was changed while its numbers were made
        page.RunUntil(first);
        Assert.Empty(vm.LogonRows); Assert.Empty(vm.EventCountRows);
    }

    [Fact]
    public void The_page_is_not_held_while_a_large_case_is_counted_and_gets_at_most_five_hundred_rows_and_the_rest()
    {
        var many = new List<TimelineEvent>();
        for (int i = 0; i < 200_000; i++)
            many.Add(new TimelineEvent { Time = new Timestamp(DateTimeOffset.UnixEpoch.AddYears(50).AddSeconds(i), "", "none"), Source = "EventLog:J" + i % 12_000, EvidenceId = "E-1", EventId = "1", Provider = "P", Summary = "" });
        var r = Result([.. many]);
        var vm = new InvestigationViewModel();
        using var page = new PageThread();
        Put(vm, r);
        vm.FillSummaries();
        // work done on the thread of the page would be finished here; the numbers come back later, as one short piece of work
        Assert.False(vm.SummariesMade.IsCompleted);
        Assert.Equal(("Se numără…", "Se numără…", 0), (vm.LogonLine, vm.EventCountLine, vm.EventCountRows.Count));
        page.RunUntil(vm.SummariesMade);
        Assert.Equal(EventCounts.MaxRows + 1, vm.EventCountRows.Count);
        Assert.Equal("altele", vm.EventCountRows[^1].Kind.Log);
    }

    [Theory]
    [InlineData("Security", Auditing, "4624", "Autentificare reușită pe această stație.")]
    [InlineData("Security", "Microsoft-Windows-Eventlog", "1102", "Jurnalul Security a fost ȘTERS.")]
    [InlineData("System", "Service Control Manager", "7045", "Serviciu nou instalat (persistență frecventă; verificați ImagePath).")]
    [InlineData("Microsoft-Windows-Sysmon/Operational", "Microsoft-Windows-Sysmon", "1", "Sysmon: proces creat (cu hash și linie de comandă).")]
    // the same number at another program is another event: no text is better than a false one
    [InlineData("Application", "Alt program", "4624", "")]
    [InlineData("Application", "Alt program", "7045", "")]
    [InlineData("Application", "Alt program", "5156", "")]
    [InlineData("Microsoft-Windows-PowerShell/Operational", "Microsoft-Windows-PowerShell", "1", "")]
    [InlineData("Security", Auditing, "999999", "")]
    [InlineData("Security", Auditing, "", "")]
    [InlineData("Security", Auditing, "-1", "")]
    public void The_meaning_is_that_of_the_program_that_writes_the_event(string channel, string provider, string id, string meaning) => Assert.Equal(meaning, EventInOneSentence.Of(channel, provider, id));

    // ---- the page itself ----

    private static string? Of(XElement e, string attribute) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == attribute)?.Value;

    [Theory]
    [InlineData("Identități", "Autentificări pe cont și adresă", "LogonRows", "LogonLine", "LogonExportLine", "ExportLogonsCommand", typeof(LogonRow))]
    [InlineData("Acoperire în timp", "Câte evenimente din fiecare fel", "EventCountRows", "EventCountLine", "EventCountExportLine", "ExportEventCountsCommand", typeof(EventCountRow))]
    public void The_table_stands_at_the_foot_of_its_section_and_everything_it_binds_exists(string section, string header, string rows, string line, string exported, string command, Type row)
    {
        var page = CaseTableLayoutTests.Page();
        var tab = page.Descendants().Single(e => e.Name.LocalName == "TabItem" && Of(e, "Header") == section);
        var part = tab.Descendants().First(e => e.Name.LocalName == "Expander");   // docked to the bottom first: the lowest of the section
        Assert.Equal((header, "Bottom", header), (Of(part, "Header"), Of(part, "DockPanel.Dock"), Of(part, "AutomationProperties.Name")));
        foreach (var name in new[] { rows, line, exported, command }) Assert.NotNull(typeof(InvestigationViewModel).GetProperty(name));
        Assert.Equal($"{{Binding {command}}}", Of(part.Descendants().Single(e => e.Name.LocalName == "Button"), "Command"));
        Assert.Equal(2, part.Descendants().Count(e => e.Name.LocalName == "TextBlock" && Of(e, "Text") is { } t && (t == $"{{Binding {line}}}" || t == $"{{Binding {exported}}}")));
        Assert.Equal($"{{Binding {rows}.Count}}", part.Descendants().Where(e => e.Name.LocalName == "TextBlock").Select(e => Of(e, "Tag")).Single(t => t is not null));

        var grid = part.Descendants().Single(e => e.Name.LocalName == "DataGrid");
        Assert.Equal($"{{Binding {rows}}}", Of(grid, "ItemsSource"));
        Assert.NotNull(Of(grid, "MaxHeight"));   // a table without a height of its own would draw all its rows at once
        var columns = grid.Descendants().Where(e => e.Name.LocalName == "DataGridTextColumn").ToList();
        foreach (var column in columns)
        {
            var binding = Of(column, "Binding")!;
            var path = binding.Split(' ')[1].TrimEnd('}', ',');
            foreach (var p in new[] { path, Of(column, "SortMemberPath") ?? path })
                Assert.True(p.Split('.').Aggregate((Type?)row, (t, n) => t?.GetProperty(n)?.PropertyType) is not null, p);
            if (binding.StartsWith("{local:TableTime", StringComparison.Ordinal)) Assert.StartsWith("{local:ClockHeader", Of(column, "Header"));
        }
        // 1366 × 768 gives a table of this page 822 units
        Assert.InRange(columns.Sum(c => double.Parse(Of(c, "MinWidth")!, CultureInfo.InvariantCulture)), 1, 822);
    }

    [Fact]
    public void The_summaries_are_made_when_a_result_comes_on_the_page_and_the_files_go_through_the_audit()
    {
        string Source(string name) => File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", name));
        Assert.Contains("FillCoverageTimeline();" + "\n            FillSummaries();", Source("InvestigationViewModel.cs").ReplaceLineEndings("\n"));
        var summaries = Source("InvestigationViewModel.Summaries.cs");
        Assert.Contains("await Task.Run(", summaries);
        Assert.True(summaries.IndexOf("ExportAudit.Run(", StringComparison.Ordinal) > summaries.IndexOf("SaveFileDialog", StringComparison.Ordinal));
    }
}
