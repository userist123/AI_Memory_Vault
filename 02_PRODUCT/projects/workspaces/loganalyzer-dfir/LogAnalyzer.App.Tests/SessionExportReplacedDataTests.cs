using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Infrastructure.Parsers;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// No file of the session names one case over the rows of another import. Version 1.0.0, open on the same Windows account, imports into the same database while the pages of this version still
/// show the case; an export is then the first to read what is there (review R13A, H2). Also what a session report says of the integrity of a case and which clock a moment in a sentence has.
/// </summary>
public sealed class SessionExportReplacedDataTests : IDisposable
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string CaseLine = "Paginile avansate arată cazul CAZ-7 („exemplu”): 400 de evenimente din copiile EVTX ale cazului și singura constatare a lui.";
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-replaced-" + Guid.NewGuid().ToString("N"));
    private readonly BlockingCollection<Action> _window = [];
    private readonly MainViewModel _vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
    private readonly DatabaseOfVersion100 _old;
    private readonly DatabaseService _db;

    public SessionExportReplacedDataTests()
    {
        _old = new DatabaseOfVersion100(_dir, Key);
        _db = new DatabaseService(_dir, Key);
        _db.InitializeDatabase();
        Set("_databaseService", _db);
        Set("_workspaceGate", new SemaphoreSlim(1, 1));
        Set("_toWindow", (Action<Action>)_window.Add);
        Set("_mitreMatrixEngine", new MitreMatrixCoverageEngine());
        foreach (var text in new[] { "_searchEventsText", "_searchArtifactsText", "_filterEventId", "_filterTimeframePreset", "_caseRegistryEmptyText", "_ruleCatalogOf", "_statusMessage", "_currentSessionHashes" }) Set(text, "");
        Set("_selectedRegistryCategory", "Toate Cheile");
        foreach (var shown in new[] { "_filterCritical", "_filterHigh", "_filterMedium", "_filterInfo" }) Set(shown, true);
        foreach (var page in new[] { "_evtxCurrentPage", "_evtxTotalPages", "_registryCurrentPage", "_registryTotalPages", "_timelineCurrentPage", "_timelineTotalPages" }) Set(page, 1);
        typeof(MainViewModel).GetField("<Investigation>k__BackingField", Hidden)!.SetValue(_vm, new InvestigationViewModel());
        (_vm.Events, _vm.RegistryArtifacts, _vm.TimelineItems, _vm.DetectedIssues, _vm.MitreTacticColumns) = (new(), new(), new(), new(), new ObservableCollection<MitreTacticColumn>());

        // the case is loaded into the pages: events only, as from .evtx files
        _db.ClearDatabase();
        _db.SaveEvents(Events("caz", 400));
        _db.SaveTimeline(Rows("caz", 400));
        Set("_workspaceCaseId", "CAZ-7");
        Set("_workspaceSourceLine", CaseLine);
        Set("_adEventsAnalyzedCount", 400);
    }

    public void Dispose()
    {
        // a page may still be read in the background: that read holds the file, or makes it anew while the folder is deleted
        for (var tries = 0; Directory.Exists(_dir) && tries < 100; tries++, Thread.Sleep(50))
            try { Directory.Delete(_dir, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void Set(string field, object value) => (typeof(MainViewModel).GetField(field, Hidden) ?? throw new MissingFieldException(field)).SetValue(_vm, value);
    private object? Call(string method, params object?[] arguments) => typeof(MainViewModel).GetMethod(method, Hidden)!.Invoke(_vm, arguments);

    private static List<ParsedEvent> Events(string name, int count) => [.. Enumerable.Range(0, count).Select(i => new ParsedEvent
    {
        EventId = i, TimeCreated = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(i), ProviderName = "p", MachineName = "LAB-PC", Level = "Information", Message = $"{name} {i}",
    })];

    private static List<TimelineItem> Rows(string name, int count) => [.. Events(name, count).Select(e => new TimelineItem { Timestamp = e.TimeCreated, Source = "EVTX", Category = "EID " + e.EventId, UserOrHost = "LAB-PC", Description = e.Message! })];

    /// <summary>What an import of version 1.0.0 does with the file: it empties its tables, hashes the files (<paramref name="whileItHashes"/>), stores its rows.</summary>
    private void TheOlderVersionImports(int count, Action? whileItHashes = null)
    {
        _old.InitializeDatabase();
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(_dir, "LogAnalyzer.db")};Pooling=False"))
        {
            connection.Open();
            foreach (var statement in new[] { $"PRAGMA key = \"x'{Convert.ToHexString(Key).ToLowerInvariant()}'\"", "DELETE FROM Events; DELETE FROM RegistryArtifacts; DELETE FROM Timeline;", "VACUUM;" })
            {
                using var command = connection.CreateCommand();
                command.CommandText = statement;
                command.ExecuteNonQuery();
            }
        }
        whileItHashes?.Invoke();
        _old.SaveEvents(Events("alta", count));
        _old.SaveTimeline(Rows("alta", count));
    }

    private void HandleUntil(Func<bool> done)
    {
        while (!done())
        {
            Assert.True(_window.TryTake(out var action, TimeSpan.FromSeconds(20)), "nothing more reached the window; the status line says: " + _vm.StatusMessage);
            action!();
        }
    }

    private bool ReplacedMeanwhile() => (bool)Call("ReplacedMeanwhile")!;

    [Fact]
    public void A_report_whose_own_reads_found_the_data_of_the_older_version_is_not_written_and_the_pages_say_it()
    {
        using (var held = (IDisposable)Call("HoldDataForExport")!)
        {
            Call("SessionScope");
            Assert.False(ReplacedMeanwhile());                              // the usual case: the file is written
            Assert.Equal(("", CaseLine), (_vm.StatusMessage, _vm.WorkspaceSourceLine));

            TheOlderVersionImports(300, whileItHashes: () => Call("SessionScope"));
            var scope = (IReadOnlyList<string>)Call("SessionScope")!;
            Assert.StartsWith("Sursa datelor: cazul CAZ-7", scope[0]);      // what the file would say of the source ...
            Assert.StartsWith("Volum: 300 de evenimente", scope[1]);           // ... of these rows
            Assert.True(ReplacedMeanwhile());
            Assert.Equal(MainViewModel.NotExported + MainViewModel.OlderVersionNotice, _vm.StatusMessage);
            Assert.StartsWith("Paginile avansate nu mai arată cazul CAZ-7. " + MainViewModel.OlderVersionNotice, _vm.WorkspaceSourceLine);
            Assert.True(ReplacedMeanwhile());                               // asked again by the same export: the same answer
        }
        HandleUntil(() => _vm.TotalEventsCount == 300 && _vm.Events.Count == 100 && _vm.TimelineItems.Count == 100);
        Assert.All(_vm.Events, e => Assert.StartsWith("alta ", e.Message));

        // the next export begins with pages that say whose rows they show
        using var next = (IDisposable)Call("HoldDataForExport")!;
        var now = (IReadOnlyList<string>)Call("SessionScope")!;
        Assert.False(ReplacedMeanwhile());
        Assert.StartsWith("Sursa datelor: Paginile avansate nu mai arată cazul CAZ-7. O versiune mai veche", now[0]);
    }

    [Fact]
    public void A_page_that_heard_it_first_does_not_take_it_from_the_export_that_is_running()
    {
        using var held = (IDisposable)Call("HoldDataForExport")!;           // now the person chooses a name for the file; the window goes on working
        TheOlderVersionImports(300);
        Call("ReloadTimelineFromDb");
        HandleUntil(() => _vm.StatusMessage == MainViewModel.OlderVersionNotice);
        Assert.False(_db.OlderVersionReplacedTheData());                    // the database says it once
        Assert.True(ReplacedMeanwhile());
        Assert.StartsWith(MainViewModel.NotExported, _vm.StatusMessage);
    }

    [Fact]
    public void A_table_whose_rows_were_replaced_while_it_was_written_does_not_get_the_name_that_was_chosen()
    {
        string Written(TableCsv rows)
        {
            using var text = new StringWriter();
            rows.Write(text, "Fără filtre.");
            return text.ToString();
        }
        using var held = (IDisposable)Call("HoldDataForExport")!;
        var table = TableCsv.Events(_db, "", []);
        Assert.Equal(400, table.Count);
        Assert.Contains("caz 399", Written(table));
        Call("StopWhenReplaced");                                           // the usual case: the file gets its name

        TheOlderVersionImports(300);
        Assert.Contains("alta 299", Written(table));                        // what would be in a file made for the table of the case
        Assert.Equal("ReplacedWhileWrittenException", Assert.Throws<TargetInvocationException>(() => Call("StopWhenReplaced")).InnerException!.GetType().Name);
        Assert.True(ReplacedMeanwhile());

        // asked with the last row and before the name; what was written is deleted and the page says why
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.Exports.cs"));
        int at = code.IndexOf("private async Task SaveTableCsvAsync(", StringComparison.Ordinal);
        foreach (var step in new[] { "written = table.Write(", "if (ofThePages) StopWhenReplaced();", "File.Move(unfinished, file, overwrite: true);", "catch { File.Delete(unfinished); throw; }", "catch (ReplacedWhileWrittenException) { ReplacedMeanwhile(); return; }", "Export CSV, tabelul" })
        {
            int next = code.IndexOf(step, at, StringComparison.Ordinal);
            Assert.True(at > 0 && next > at, step);
            at = next;
        }
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(code, "ofThePages: false"));   // the alerts of live monitoring alone: they are in memory and no import replaces them
    }

    [Fact]
    public async Task An_AD_report_is_refused_when_as_many_events_of_another_import_are_there()
    {
        async Task<AdReportScope?> Scope()
        {
            IDisposable? held;
            // the pages read the rows of the older version in the background: until all of them have the layout of this version no export begins, and that is the only reason accepted here
            while ((held = (IDisposable?)Call("HoldDataForExport")) is null)
            {
                Assert.EndsWith(" Exportați după ce se termină; nu s-a creat niciun fișier.", _vm.StatusMessage);
                await Task.Delay(20);
            }
            using (held) return await (Task<AdReportScope?>)Call("AdScope")!;
        }
        Assert.Equal(400, (await Scope())!.EventsRead);
        TheOlderVersionImports(400);                                        // the numbers and findings of the last analysis are still those of the case
        Assert.Null(await Scope());
        Assert.Equal(MainViewModel.NotExported + MainViewModel.OlderVersionNotice, _vm.StatusMessage);
        Assert.Null(await Scope());                                         // said once, and still not the analysed events
        Assert.Equal("Datele din baza de lucru nu mai sunt cele analizate. Rulați din nou analiza, apoi exportați; nu s-a creat niciun fișier.", _vm.StatusMessage);
        Set("_analysisOf", 1);                                              // what the analysis of the new events leaves
        Assert.Equal(400, (await Scope())!.EventsRead);
    }

    [Fact]
    public void Every_export_of_the_session_asks_between_its_last_read_and_its_file()
    {
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.cs"));
        void Asks(string export, string after, string before)
        {
            int start = code.IndexOf("private async Task " + export, StringComparison.Ordinal);
            Assert.True(start > 0, export);
            var body = code[start..code.IndexOf("[RelayCommand]", start, StringComparison.Ordinal)];
            int read = body.LastIndexOf(after, StringComparison.Ordinal), asked = body.LastIndexOf("if (ReplacedMeanwhile()) return;", StringComparison.Ordinal), written = body.IndexOf(before, StringComparison.Ordinal);
            Assert.True(read > 0 && read < asked && asked < written, export);
        }
        foreach (var export in new[] { "ExportPdfReport()", "ExportStixJson()", "ExportMispJson()" }) Asks(export, "await Task.Run(", "ExportAudit.Run(");
        foreach (var export in new[] { "ExportAdAuditReport()", "ExportAdAuditHtmlReport()", "ExportAdAuditPdfReport()" }) Asks(export, "dialog.ShowDialog()", "AdEventsAnalyzedCount");
        Asks("ExportCsv()", "await Task.Run(ScreenTable())", "table.Count == 0");
        Assert.Contains("ofThePages: true", code);
        // the numbers of an analysis belong to the data it began with, and one whose own read found other data is done again
        int analysis = code.IndexOf("private async Task RunAnalysisAsync(", StringComparison.Ordinal);
        int At(string text) => code.IndexOf(text, analysis, StringComparison.Ordinal) is > 0 and var i ? i : throw new Xunit.Sdk.XunitException(text + " is not there");
        Assert.True(At("var analysisOf = Replacements();") < At("var bg = await Task.Run(") && At("var bg = await Task.Run(") < At("SayWhatAnOlderVersionDid();")
            && At("SayWhatAnOlderVersionDid();") < At("if (_analysisRerun || dataSet != _dataSet) return;") && At("if (_analysisRerun || dataSet != _dataSet) return;") < At("_analysisOf = analysisOf;"));
    }

    [Fact]
    public void The_session_report_of_an_open_case_says_of_its_integrity_what_the_screen_says()
    {
        using var kit = new GapsTestKit();
        var ws = kit.Case(kit.File("a.bin", "alpha"));
        _vm.Investigation.ShowLoaded(CaseLoader.OpenAsync(ws.Root).GetAwaiter().GetResult().Case!);
        Assert.StartsWith("Reverificare: valid", _vm.Investigation.IntegrityLine);
        Set("_workspaceCaseId", ws.Info.CaseId);
        var text = SessionReportText.Integrity((string)Call("ReportHashes")!);
        Assert.Contains($"Cazul {ws.Info.CaseId}: {_vm.Investigation.IntegrityLine}", text);
        Assert.DoesNotContain("Neverificat", text);
        Assert.DoesNotContain("nu a fost verificată", text);

        Set("_workspaceCaseId", "ALT-CAZ");                                 // the open case is not the one of the pages: nothing is said of it here
        Assert.Equal("", Call("ReportHashes"));
        Set("_workspaceCaseId", "");
        Set("_workspaceSourceLine", MainViewModel.NoCaseSourceLine);
        Set("_currentSessionHashes", "[SHA-256] ab  |  Security.evtx (10 bytes)");
        Assert.Equal("[SHA-256] ab  |  Security.evtx (10 bytes)", Call("ReportHashes"));
    }

    [Fact]
    public void A_moment_in_a_sentence_is_on_the_clock_of_the_tables_and_names_it()
    {
        var before = TableClock.Instance.Choice;
        try
        {
            var winter = new DateTimeOffset(2026, 12, 23, 1, 2, 3, TimeSpan.Zero);
            TableClock.Instance.Choice = ClockChoice.Romania;
            Assert.Equal("23.12.2026 03:02:03 (ora României)", MainViewModel.MomentOnTheTableClock(winter));
            Assert.Equal("01.07.2026 15:00:00 (ora României)", MainViewModel.MomentOnTheTableClock(new DateTimeOffset(2026, 7, 1, 8, 0, 0, TimeSpan.FromHours(-4))));
            TableClock.Instance.Choice = ClockChoice.Utc;
            Assert.Equal("23.12.2026 01:02:03 (UTC)", MainViewModel.MomentOnTheTableClock(winter));
        }
        finally { TableClock.Instance.Choice = before; }
        // a name of a file aside, no text of the main window takes the clock of the computer
        foreach (var file in Directory.GetFiles(Path.Combine(AppSource.Dir(), "ViewModels"), "MainViewModel*.cs"))
            foreach (var line in File.ReadLines(file).Where(l => l.Contains("DateTime.Now", StringComparison.Ordinal) || l.Contains("ToLocalTime(", StringComparison.Ordinal)))
                Assert.Matches("FileName = .*DateTime\\.Now:yyyyMMdd_HHmmss}", line);
    }
}
