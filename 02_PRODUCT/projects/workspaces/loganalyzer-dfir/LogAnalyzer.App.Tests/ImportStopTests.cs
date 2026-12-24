using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// „Oprește importul”: what was read stays, whole (each event with its row in the timeline), the rest is not read, and the pages and the reports say it for as long as this data is there.
/// Also what the exports read: away from the window's thread, one export at a time, and never while an import or a case changes the data.
/// </summary>
public sealed class ImportStopTests
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private readonly MainViewModel _vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
    private readonly Store _db = new();
    private readonly Log _log = new();

    public ImportStopTests()
    {
        Set("_databaseService", _db);
        Set("_eventParser", _log);
        Set("_workspaceGate", new SemaphoreSlim(1, 1));
        Set("_statusMessage", "");
        Set("_currentSessionHashes", "");
        Set("_workspaceSourceLine", MainViewModel.NoCaseSourceLine);
    }

    private void Set(string field, object value) => (typeof(MainViewModel).GetField(field, Hidden) ?? throw new MissingFieldException(field)).SetValue(_vm, value);
    private object? Call(string method, params object?[] arguments) => typeof(MainViewModel).GetMethod(method, Hidden)!.Invoke(_vm, arguments);
    private int Ingest(string file, List<string> errors, CancellationToken ct, ImportRun? run) => (int)Call("IngestEvtxFile", file, errors, ct, run)!;

    private static ImportRun Run(List<string>? shown = null) => new((percent, line) => shown?.Add($"{percent:0.0} {line}"));

    [Fact]
    public void What_was_read_before_the_stop_is_kept_whole_and_the_rest_is_not_read()
    {
        var run = Run();
        var errors = new List<string>();
        _log.Events = 12_000;
        _log.At = number => { if (number == 7_000) run.Stop(); };         // while the event 7,000 is read
        run.Opens("Security.evtx");
        Assert.Equal(6_999, Ingest("Security.evtx", errors, default, run));
        Assert.Equal((6_999, 6_999), (_db.Events.Count, _db.Timeline.Count));
        Assert.Equal(Enumerable.Range(1, 6_999), _db.Events.Select(e => e.EventId));
        Assert.True(_log.Closed);
        Assert.Empty(errors);
        Assert.True(run.LeavesOut(Path.Combine("dosar", "System.evtx")));
        Assert.True(run.LeavesOut("valori.reg"));
        Assert.Equal("Importul a fost oprit de operator în timpul citirii fișierului „Security.evtx”; restul lui nu a fost citit. 2 fișiere nu au fost citite deloc: System.evtx; valori.reg. "
            + "Paginile, alertele și rapoartele arată numai ce s-a citit până atunci: 6.999 de evenimente și 0 artefacte de registru.", run.Partial(6_999, 0));
    }

    [Fact]
    public void A_stop_that_comes_when_everything_was_read_leaves_nothing_out_and_says_nothing()
    {
        var run = Run();
        _log.Events = 5_000;
        run.Opens("Security.evtx");
        Assert.Equal(5_000, Ingest("Security.evtx", [], default, run));
        run.Stop();
        Assert.False(run.IsPartial);
        Assert.Equal("", run.Partial(5_000, 0));
    }

    [Fact]
    public void A_stop_before_the_first_file_names_the_files_it_left()
    {
        var run = Run();
        Assert.False(run.LeavesOut("a.evtx"));
        run.Stop();
        Assert.True(run.LeavesOut("b.evtx"));
        Assert.Equal("Importul a fost oprit de operator. Un fișier nu a fost citit deloc: b.evtx. Paginile, alertele și rapoartele arată numai ce s-a citit până atunci: 0 evenimente și 0 artefacte de registru.", run.Partial(0, 0));
        for (int i = 0; i < 12; i++) run.LeavesOut($"f{i}.csv");
        Assert.Contains(" 13 fișiere nu au fost citite deloc: b.evtx; f0.csv; ", run.Partial(0, 0));
        Assert.Contains("f8.csv; și încă 3. Paginile", run.Partial(0, 0));
    }

    [Fact]
    public void A_case_that_is_replaced_by_another_still_drops_what_was_not_saved()
    {
        using var cts = new CancellationTokenSource();
        _log.Events = 12_000;
        _log.At = number => { if (number == 7_000) cts.Cancel(); };
        var error = Assert.Throws<TargetInvocationException>(() => Ingest("Security.evtx", [], cts.Token, null));
        Assert.IsType<OperationCanceledException>(error.InnerException);
        Assert.Equal((5_000, 5_000), (_db.Events.Count, _db.Timeline.Count));
    }

    [Fact]
    public void The_percentage_follows_the_size_of_the_files_and_the_records_read()
    {
        var folder = Directory.CreateTempSubdirectory("import");
        try
        {
            var (large, small) = (Path.Combine(folder.FullName, "mare.evtx"), Path.Combine(folder.FullName, "mic.evtx"));
            File.WriteAllBytes(large, new byte[9000]);
            File.WriteAllBytes(small, new byte[1000]);
            var shown = new List<string>();
            var now = TimeSpan.Zero;
            var run = new ImportRun((percent, line) => shown.Add($"{percent.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} {line}"), () => now);
            run.Reads([large, small]);
            run.Opens(large);
            Assert.False(run.EndsHere(10, 1000));                          // not at every record: only a few times a second
            now += TimeSpan.FromSeconds(1);
            Assert.False(run.EndsHere(500, 1000));
            now += TimeSpan.FromSeconds(1);
            Assert.False(run.EndsHere(1200, 1000));                        // more than the file announced is not more than all of it
            now += TimeSpan.FromSeconds(1);
            Assert.False(run.EndsHere(1300));                              // a file that announces nothing has no percentage of its own
            run.Opens(small);
            Assert.Equal(["15.00 Se citește mare.evtx", "35.25 Se citește mare.evtx: 500 din circa 1.000 de evenimente (50%)", "55.50 Se citește mare.evtx: 1.200 din circa 1.000 de evenimente (100%)",
                "15.00 Se citește mare.evtx: 1.300 de evenimente", "55.50 Se citește mic.evtx"], shown);
        }
        finally { folder.Delete(true); }
    }

    [Fact]
    public void The_reports_say_what_the_import_left_out_and_keep_naming_the_files()
    {
        var partial = "Importul a fost oprit de operator.";
        var line = MainViewModel.ImportSourceLine(partial);
        Assert.StartsWith(MainViewModel.NoCaseSourceLine, line);
        Assert.Equal(partial, MainViewModel.MissingFromImport(line));
        Assert.Equal("", MainViewModel.MissingFromImport(MainViewModel.ImportSourceLine("")));
        Assert.Null(MainViewModel.MissingFromImport("Paginile avansate arată cazul CASE-1"));

        const string hashes = "[SHA-256] ab  |  a.evtx (10 bytes)\n";
        var at = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);
        var said = MainViewModel.SessionScopeLines(line, hashes, 5, 0, 5, at, at);
        Assert.Contains("1 fișier primit în această sesiune", said[0]);
        Assert.Equal(partial, said[1]);
        Assert.DoesNotContain(partial, MainViewModel.SessionScopeLines(MainViewModel.NoCaseSourceLine, hashes, 5, 0, 5, at, at));
        Assert.Equal(hashes, MainViewModel.HashesForReport(line, hashes));

        Assert.Contains(partial, (AdReportScope.CountOnly(3) with { Missing = partial }).Lines());
        Assert.Equal(AdReportScope.CountOnly(3).Lines().Count + 1, (AdReportScope.CountOnly(3) with { Missing = partial }).Lines().Count);
    }

    [Fact]
    public async Task The_AD_report_reads_the_database_away_from_the_window_and_says_what_is_missing()
    {
        int window = 0;
        _db.SaveEvents(Enumerable.Range(1, 30).Select(i => new ParsedEvent { EventId = i, Message = "m" }));
        Set("_adEventsAnalyzedCount", 30);
        Set("_workspaceSourceLine", MainViewModel.ImportSourceLine("Importul a fost oprit de operator."));
        // the window's thread is one of its own that waits here: a thread of the pool would take the read itself once this method lets it go
        var scope = await Task.Factory.StartNew(() =>
        {
            window = Environment.CurrentManagedThreadId;
            return ((Task<AdReportScope?>)Call("AdScope")!).GetAwaiter().GetResult();
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.Equal((30, 30, "Importul a fost oprit de operator."), (scope!.EventsRead, scope.EventsInStore, scope.Missing));
        Assert.NotEmpty(_db.Readers);
        Assert.DoesNotContain(window, _db.Readers);

        // the numbers of the report are those of the last analysis: not while another one runs, and not of other events
        Set("_aiRunning", true);
        Assert.Null(await (Task<AdReportScope?>)Call("AdScope")!);
        Assert.Equal("Analiza evenimentelor este în curs. Exportați după terminarea ei; nu s-a creat niciun fișier.", _vm.StatusMessage);
        Set("_aiRunning", false);
        Set("_adEventsAnalyzedCount", 29);
        Assert.Null(await (Task<AdReportScope?>)Call("AdScope")!);
        Assert.StartsWith("Datele din baza de lucru nu mai sunt cele analizate.", _vm.StatusMessage);
    }

    [Fact]
    public void One_export_holds_the_data_and_the_others_say_so()
    {
        var gate = (SemaphoreSlim)typeof(MainViewModel).GetField("_workspaceGate", Hidden)!.GetValue(_vm)!;
        var held = (IDisposable)Call("HoldDataForExport")!;
        Assert.Equal(0, gate.CurrentCount);                                 // an import or a case that comes now waits until the file is written
        Assert.Null(Call("HoldDataForExport"));
        Assert.Equal("Un alt export este în curs. Reluați după ce se termină; nu s-a creat niciun fișier.", _vm.StatusMessage);
        held.Dispose();
        Assert.Equal(1, gate.CurrentCount);
        Assert.Null(Call("LoadingRefusal"));
        gate.Wait();                                                        // an import works
        Assert.Null(Call("HoldDataForExport"));
        Assert.Equal("Încărcarea datelor nu s-a terminat. Exportați după terminare; nu s-a creat niciun fișier.", _vm.StatusMessage);
        Assert.Equal(0, gate.CurrentCount);
    }

    [Fact]
    public async Task No_export_begins_while_the_rows_of_an_older_version_change_their_layout()
    {
        // the read would hold the export for a minute or more; and what the pages show so far is not everything
        _db.RowsToTakeOver = (105_000, 0);
        Assert.Null(Call("HoldDataForExport"));
        Assert.Equal("Baza de lucru trece la formatul acestei versiuni; rămase: 105.000 de evenimente. Exportați după ce se termină; nu s-a creat niciun fișier.", _vm.StatusMessage);
        _db.RowsToTakeOver = (0, 2);
        Assert.Null(Call("HoldDataForExport"));
        Assert.Equal("Baza de lucru trece la formatul acestei versiuni; rămase: 2 rânduri ale cronologiei. Exportați după ce se termină; nu s-a creat niciun fișier.", _vm.StatusMessage);
        Assert.Equal(1, ((SemaphoreSlim)typeof(MainViewModel).GetField("_workspaceGate", Hidden)!.GetValue(_vm)!).CurrentCount);

        // an export that began just before that waits for the rows, away from the window's thread, and the status line says it until the export ends
        _db.RowsToTakeOver = (0, 0);
        using var window = new System.Collections.Concurrent.BlockingCollection<Action>();
        Set("_toWindow", (Action<Action>)window.Add);
        _vm.StatusMessage = "linia de dinainte";
        var held = (IDisposable)Call("HoldDataForExport")!;
        Assert.False(window.TryTake(out _, 700));
        _db.RowsToTakeOver = (300, 0);
        Assert.True(window.TryTake(out var said, 20_000));
        said!();
        Assert.Equal("Baza de lucru trece la formatul acestei versiuni; rămase: 300 de evenimente. Exportul se face după aceea.", _vm.StatusMessage);
        held.Dispose();
        _vm.StatusMessage = "Raport PDF generat cu succes!";
        while (window.TryTake(out var late, 1500)) late();
        Assert.Equal("Raport PDF generat cu succes!", _vm.StatusMessage);
        await Task.CompletedTask;
    }

    [Theory]
    [InlineData(1, "Evenimente (jurnale Windows)")]
    [InlineData(2, "Artefacte de registru")]
    [InlineData(4, "Cronologie")]
    public async Task The_table_of_the_screen_is_read_for_its_export_away_from_the_window(int tab, string title)
    {
        _db.Events.AddRange(Enumerable.Range(0, 12).Select(i => new ParsedEvent { EventId = i }));
        foreach (var text in new[] { "_searchEventsText", "_searchArtifactsText", "_filterEventId", "_filterTimeframePreset" }) Set(text, "");
        Set("_selectedRegistryCategory", "Toate Cheile");
        Set("_selectedTabIndex", tab);
        var read = Call("ScreenTable");
        Assert.Empty(_db.Readers);                                         // only what the screen holds is taken here
        Set("_selectedTabIndex", 3);                                       // the operator goes to another page: the table stays the one that was asked for
        var (table, filters) = await Task.Run((Func<(TableCsv? Table, string Filters)>)read!);
        Assert.Equal((title, tab == 1 ? 12 : 0), (table!.Title, table.Count));
        Assert.StartsWith("Filtre: niveluri niciunul.", tab == 2 ? "Filtre: niveluri niciunul." : filters);
        Assert.NotEmpty(_db.Readers);
    }

    [Fact]
    public void Imports_and_exports_have_no_read_of_the_database_left_on_the_window_thread()
    {
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.cs"));
        string Body(string signature)
        {
            int start = code.IndexOf(signature, StringComparison.Ordinal);
            Assert.True(start > 0, signature);
            return code[start..code.IndexOf("[RelayCommand]", start, StringComparison.Ordinal)];
        }
        foreach (var export in new[] { "ExportPdfReport()", "ExportStixJson()", "ExportMispJson()" })
        {
            var body = Body("private async Task " + export);
            Assert.True(body.IndexOf("HoldDataForExport()", StringComparison.Ordinal) < body.IndexOf("new SaveFileDialog", StringComparison.Ordinal));
            foreach (var line in body.Split('\n').Where(l => l.Contains("_databaseService.") || l.Contains("SessionScope"))) Assert.Contains("await Task.Run(", line);
        }
        foreach (var export in new[] { "ExportAdAuditReport()", "ExportAdAuditHtmlReport()", "ExportAdAuditPdfReport()" })
        {
            var body = Body("private async Task " + export);
            Assert.True(body.IndexOf("HoldDataForExport()", StringComparison.Ordinal) is var held and > 0 && held < body.IndexOf("await AdScope()", StringComparison.Ordinal));
            Assert.DoesNotContain("_databaseService.", body);
        }
        var table = Body("private async Task ExportCsv()");
        Assert.Contains("HoldDataForExport()", table);
        Assert.DoesNotContain("LoadingRefusal()", table);
        Assert.Contains("await Task.Run(ScreenTable())", table);
        var exports = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.Exports.cs"));
        Assert.Contains("await Task.Run(() => LogAnalyzer.UI.Services.ExportAudit.Run(", exports);
        // a case that could not be loaded: emptying the database of a large log takes seconds
        foreach (var line in File.ReadAllLines(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.CaseWorkspace.cs")).Where(l => l.Contains("ClearDatabase")).Skip(1)) Assert.Contains("await Task.Run(_databaseService.ClearDatabase);", line);
        // the import: before its background part it asks nothing of the database
        var import = code[code.IndexOf("private async Task ProcessFilesCoreAsync(", StringComparison.Ordinal)..code.IndexOf("EvtxCurrentPage = 1;", code.IndexOf("private async Task ProcessFilesCoreAsync(", StringComparison.Ordinal), StringComparison.Ordinal)];
        Assert.DoesNotContain("_databaseService.", import[..import.IndexOf("await Task.Run(async () =>", StringComparison.Ordinal)]);
        Assert.Contains("_databaseService.ClearDatabase();", import);
        Assert.Contains("Command=\"{Binding StopImportCommand}\"", File.ReadAllText(Path.Combine(AppSource.Dir(), "MainWindow.xaml")));
    }

    [Fact]
    public void The_button_can_be_pressed_once_and_only_while_files_are_read()
    {
        Assert.False(_vm.CanStopImport);
        var run = Run();
        Set("_import", run);
        Assert.True(_vm.CanStopImport);
        _vm.StopImportCommand.Execute(null);
        Assert.True(run.StopAsked);
        Assert.False(_vm.CanStopImport);
        Assert.Equal("Se oprește importul; ce s-a citit până acum se păstrează.", _vm.LoadingSubDetail);
    }

    [Fact]
    public void The_files_of_a_folder_are_those_in_it_and_in_its_folders()
    {
        var folder = Directory.CreateTempSubdirectory("import");
        try
        {
            Directory.CreateDirectory(Path.Combine(folder.FullName, "sub"));
            File.WriteAllText(Path.Combine(folder.FullName, "a.evtx"), "");
            File.WriteAllText(Path.Combine(folder.FullName, "sub", "b.evtx"), "");
            Assert.Equal(["a.evtx", "b.evtx"], MainViewModel.FilesOf(folder.FullName, out var problem).Select(Path.GetFileName).Order());
            Assert.Equal("", problem);
            Assert.ThrowsAny<IOException>(() => MainViewModel.FilesOf(Path.Combine(folder.FullName, "nu este"), out _));
        }
        finally { folder.Delete(true); }
    }

    /// <summary>A log whose events are numbered from 1.</summary>
    private sealed class Log : IEventParser
    {
        public int Events { get; set; }
        public Action<int> At { get; set; } = _ => { };
        public bool Closed { get; private set; }

        public IEnumerable<ParsedEvent> ParseEvtxFile(string filePath)
        {
            try
            {
                for (int i = 1; i <= Events; i++) { At(i); yield return new ParsedEvent { EventId = i, ProviderName = "Proba", Message = "m" + i, Level = "Information", MachineName = "LAB-PC" }; }
            }
            finally { Closed = true; }
        }
    }

    private sealed class Store : IDatabaseService
    {
        public List<ParsedEvent> Events { get; } = [];
        public List<TimelineItem> Timeline { get; } = [];
        public List<int> Readers { get; } = [];
        private T Read<T>(T answer) { Readers.Add(Environment.CurrentManagedThreadId); return answer; }

        public void SaveEvents(IEnumerable<ParsedEvent> events) => Events.AddRange(events);
        public void SaveTimeline(IEnumerable<TimelineItem> timelineItems) => Timeline.AddRange(timelineItems);
        public void SaveRegistryArtifacts(IEnumerable<RegistryArtifact> artifacts) { }
        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds) => Read(Events.Skip(offset).Take(limit).ToList());
        public int GetEventsCount(string search, string profileName, List<int> targetEventIds) => Read(Events.Count);
        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search) => Read(new List<RegistryArtifact>());
        public int GetRegistryArtifactsCount(string search) => Read(0);
        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search) => Read(Timeline.Skip(offset).Take(limit).ToList());
        public int GetTimelineCount(string search) => Read(Timeline.Count);
        public int GetUniqueHostsCount() => Read(1);
        public (long Events, long Timeline) RowsToTakeOver { get; set; }
        public void InitializeDatabase() { }
        public string? WhyUnreadable(Exception error) => null;
        public void SetAsideUnreadable() { }
        public void ClearDatabase() { }
    }
}
