using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// No Reload… method of the main window reads the working database on the thread that called it (a search of 150,000 events froze the window 3.7 s), and no page ever shows the rows
/// of an earlier filter, page or data set. The thread of the test is the window. The view model is made without its constructor (which needs a WPF dispatcher) and gets only what
/// these methods use.
/// </summary>
public sealed class ReloadOffTheWindowTests : IDisposable
{
    private readonly string _journal = Path.Combine(Path.GetTempPath(), "la-reload-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_journal, true); } catch (IOException) { } }

    private readonly BlockingCollection<Action> _window = [];
    private readonly RecordingDatabase _db = new();
    private readonly MainViewModel _vm;

    public ReloadOffTheWindowTests()
    {
        _vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        Set("_databaseService", _db);
        Set("_toWindow", (Action<Action>)_window.Add);
        Set("_mitreMatrixEngine", new MitreMatrixCoverageEngine());
        foreach (var text in new[] { "_searchEventsText", "_searchArtifactsText", "_filterEventId", "_filterTimeframePreset", "_workspaceCaseId", "_caseRegistryEmptyText", "_ruleCatalogOf", "_statusMessage" }) Set(text, "");
        Set("_selectedRegistryCategory", "Toate Cheile");
        foreach (var shown in new[] { "_filterCritical", "_filterHigh", "_filterMedium", "_filterInfo" }) Set(shown, true);
        foreach (var page in new[] { "_evtxCurrentPage", "_evtxTotalPages", "_registryCurrentPage", "_registryTotalPages", "_timelineCurrentPage", "_timelineTotalPages" }) Set(page, 1);
        typeof(MainViewModel).GetField("<Investigation>k__BackingField", Hidden)!.SetValue(_vm, new InvestigationViewModel());
        (_vm.Events, _vm.RegistryArtifacts, _vm.TimelineItems, _vm.DetectedIssues, _vm.MitreTacticColumns) = (new(), new(), new(), new(), new ObservableCollection<MitreTacticColumn>());
    }

    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private void Set(string field, object value) => (typeof(MainViewModel).GetField(field, Hidden) ?? throw new MissingFieldException(field)).SetValue(_vm, value);
    private void Call(string method, params object[] arguments) => typeof(MainViewModel).GetMethod(method, Hidden)!.Invoke(_vm, arguments);

    /// <summary>The window handles what was posted to it until <paramref name="done"/>. A read that waits says so again and again, so there is an end to the waiting as a whole too.</summary>
    private void HandleUntil(Func<bool> done)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(_window.TryTake(out var action, TimeSpan.FromSeconds(20)), "nothing more reached the window");
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"never came; the status line says: {_vm.StatusMessage}");
            action!();
        }
    }

    /// <summary>
    /// A failure to write the sealed audit stays in front of the lines about the work until the process ends (<see cref="AuditHealth"/>, one for the process). Any test that does an
    /// audited operation without the audit being there reports one, so a line that is compared here has it in front or not, by the order of the tests. The failure made here is taken back
    /// at the end of the test.
    /// </summary>
    private static IDisposable? AuditFailed(bool failed) => failed ? new AuditFailure() : null;
    private sealed class AuditFailure : IDisposable
    {
        private readonly (int Failures, string Warning) _before = (AuditHealth.Instance.Failures, AuditHealth.Instance.Warning);
        public AuditFailure() => AuditHealth.Instance.Report("test", "motiv");
        public void Dispose() => (AuditHealth.Instance.Failures, AuditHealth.Instance.Warning) = _before;
    }
    private bool StatusSays(string line) => _vm.StatusMessage == line || (AuditHealth.Instance.HasWarning && _vm.StatusMessage.EndsWith(" · " + line, StringComparison.Ordinal));

    private void HandleWhatComesWithin(int milliseconds)
    {
        while (_window.TryTake(out var action, milliseconds)) action();
    }

    public static IEnumerable<object[]> ReloadMethods() =>
        from m in typeof(MainViewModel).GetMethods(Hidden | BindingFlags.Public)
        where m.Name.StartsWith("Reload", StringComparison.Ordinal) && m.GetParameters().Length == 0
        orderby m.Name
        select new object[] { m.Name };

    [Fact]
    public void The_four_reload_methods_are_the_ones_the_import_and_the_case_call() =>
        Assert.Equal(["ReloadDashboardStats", "ReloadEvtxFromDb", "ReloadRegistryFromDb", "ReloadTimelineFromDb"], ReloadMethods().Select(row => (string)row[0]).Order(StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(ReloadMethods))]
    public void A_reload_never_reads_the_database_on_the_thread_that_called_it(string method)
    {
        Call(method);
        HandleUntil(() => _db.Reads.Count >= 2);
        HandleWhatComesWithin(100);
        Assert.NotEmpty(_db.Reads);
        Assert.All(_db.Reads, read => Assert.True(read.Thread != Environment.CurrentManagedThreadId, $"{method}: {read.Name} ran on the window's thread"));
        Assert.Equal("", _vm.StatusMessage);
    }

    [Fact]
    public void The_pages_show_the_rows_their_count_and_the_page_number()
    {
        _db.Events = 250;
        Call("ReloadEvtxFromDb");
        HandleUntil(() => _vm.Events.Count > 0);
        Assert.Equal((100, 3, 1), (_vm.Events.Count, _vm.EvtxTotalPages, _vm.EvtxCurrentPage));
        Assert.Equal("Rândurile 1-100 din 250", _vm.EvtxRowsText);

        // a page after the last one: the last one is shown, and correcting the number does not start another read
        _db.Reads.Clear();
        _vm.EvtxCurrentPage = 9;
        HandleUntil(() => _vm.EvtxCurrentPage == 3);
        HandleWhatComesWithin(100);
        Assert.Equal(("Rândurile 201-250 din 250", 50), (_vm.EvtxRowsText, _vm.Events.Count));
        Assert.Equal(["events count", "events 200"], _db.Reads.Select(r => r.Name));
    }

    [Fact]
    public void Only_the_newest_search_is_shown_and_the_one_before_is_stopped()
    {
        _db.Block("first");
        Set("_searchEventsText", "first");
        Call("ReloadEvtxFromDb");
        Assert.True(_db.Blocked.Wait(TimeSpan.FromSeconds(20)));
        Set("_searchEventsText", "second");
        Call("ReloadEvtxFromDb");
        HandleUntil(() => _vm.Events.Count > 0);
        HandleWhatComesWithin(100);
        Assert.True(_db.Stopped, "the superseded search ran to its end");
        Assert.All(_vm.Events, e => Assert.Equal("second", e.Message));
    }

    [Fact]
    public void An_import_or_a_case_that_empties_the_lists_is_never_covered_by_rows_of_the_data_before()
    {
        _db.Block("old");
        Set("_searchEventsText", "old");
        Set("_searchArtifactsText", "old");
        Call("ReloadEvtxFromDb");
        Call("ReloadTimelineFromDb");
        Call("ReloadRegistryFromDb");
        Assert.True(_db.Blocked.Wait(TimeSpan.FromSeconds(20)));
        _vm.Events.Clear(); _vm.RegistryArtifacts.Clear(); _vm.DetectedIssues.Clear(); _vm.TimelineItems.Clear();   // what the import and the case do first
        _db.Release();
        HandleWhatComesWithin(300);
        Assert.Empty(_vm.Events);
        Assert.Empty(_vm.TimelineItems);
        Assert.Empty(_vm.RegistryArtifacts);
    }

    [Fact]
    public void The_events_of_an_alert_put_on_the_page_are_not_replaced_by_a_read_that_was_running()
    {
        _db.Block("old");
        Set("_searchEventsText", "old");
        Call("ReloadEvtxFromDb");
        Assert.True(_db.Blocked.Wait(TimeSpan.FromSeconds(20)));
        _vm.Events.Clear();
        _vm.Events.AddRange([new ParsedEvent { EventId = 4625, Message = "of the alert" }]);   // MainViewModel.ShowDetectionEvents
        _db.Release();
        HandleWhatComesWithin(300);
        Assert.Equal("of the alert", Assert.Single(_vm.Events).Message);
    }

    [Fact]
    public void A_search_that_takes_long_says_so_and_keeps_the_rows_until_it_ends()
    {
        Call("ReloadEvtxFromDb");
        HandleUntil(() => _vm.Events.Count > 0);
        var before = _vm.Events.ToList();
        _db.Block("slow");
        Set("_searchEventsText", "slow");
        Call("ReloadEvtxFromDb");
        Assert.NotEqual(MainViewModel.SearchingText, _vm.EvtxRowsText);   // not said at once
        HandleUntil(() => _vm.EvtxRowsText == MainViewModel.SearchingText);
        Assert.Equal(before, _vm.Events);
        _db.Release();
        HandleUntil(() => _vm.EvtxRowsText != MainViewModel.SearchingText);
        Assert.All(_vm.Events, e => Assert.Equal("slow", e.Message));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_first_reads_after_an_update_say_what_they_wait_for_and_how_much_of_it_is_left(bool auditFailed)
    {
        using var audit = AuditFailed(auditFailed);
        // the rows of the earlier version change their layout before a page can show them; the totals of the start page are 0 until then, and the status line says why
        const string events = "Baza de lucru trece la formatul acestei versiuni; rămase: 105.000 de evenimente.", timeline = "Baza de lucru trece la formatul acestei versiuni; rămase: 2 rânduri ale cronologiei.";
        Set("_statusMessage", "linia de dinainte");
        Set("_selectedTabIndex", 1);                                     // the events are in view, so the totals wait for them
        Set("_searchEventsText", "slow");
        _db.Block("slow");
        _db.RowsToTakeOver = (105_000, 0);
        Call("ReloadEvtxFromDb");
        Call("ReloadTimelineFromDb");
        HandleUntil(() => _vm.EvtxRowsText == events && _vm.TimelineRowsText == events);
        _db.RowsToTakeOver = (0, 2);
        HandleUntil(() => _vm.EvtxRowsText == timeline && _vm.TimelineEmptyText == timeline);
        _db.RowsToTakeOver = (0, 0);
        HandleUntil(() => _vm.EvtxRowsText == MainViewModel.SearchingText);
        Assert.Equal("linia de dinainte", _vm.StatusMessage);            // the pages say it themselves

        _db.RowsToTakeOver = (105_000, 0);
        Call("ReloadDashboardStats");
        HandleUntil(() => StatusSays(events + " Totalurile apar după aceea."));
        if (auditFailed) Assert.StartsWith("Jurnalul de audit nu a putut fi scris", _vm.StatusMessage);
        _db.RowsToTakeOver = (1, 0);
        HandleUntil(() => StatusSays("Baza de lucru trece la formatul acestei versiuni; rămase: 1 eveniment. Totalurile apar după aceea."));
        _db.Release();
        HandleUntil(() => _vm.TotalEventsCount == 5);
        Assert.Equal("linia de dinainte", _vm.StatusMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_status_line_about_the_totals_never_covers_what_is_said_there_after_it(bool auditFailed)
    {
        using var audit = AuditFailed(auditFailed);
        Set("_selectedTabIndex", 1);
        _db.Block("slow");
        _db.RowsToTakeOver = (300, 0);
        Set("_searchEventsText", "slow");
        Call("ReloadEvtxFromDb");
        Assert.True(_db.Blocked.Wait(TimeSpan.FromSeconds(20)));
        Call("ReloadDashboardStats");
        HandleUntil(() => StatusSays("Baza de lucru trece la formatul acestei versiuni; rămase: 300 de evenimente. Totalurile apar după aceea."));
        _vm.StatusMessage = "Raport PDF generat";
        var handled = 0;
        HandleUntil(() => handled++ == 4);                                 // the page and the totals each say again, every half second, that they wait
        Assert.Equal("Raport PDF generat", _vm.StatusMessage);
        _db.Release();
        HandleUntil(() => _vm.TotalEventsCount == 5);
        Assert.Equal("Raport PDF generat", _vm.StatusMessage);
    }

    [Fact]
    public void A_database_that_cannot_be_read_keeps_the_sentences_of_the_pages()
    {
        _db.Failure = new InvalidOperationException("motiv");
        Call("ReloadEvtxFromDb");
        HandleUntil(() => _vm.EvtxRowsText == "Evenimentele nu au putut fi citite din baza locală.");
        Assert.Equal("Evenimentele nu au putut fi citite din baza locală: motiv", _vm.StatusMessage);
        Call("ReloadRegistryFromDb");
        HandleUntil(() => _vm.RegistryRowsText == "Artefactele de registru nu au putut fi citite din baza locală.");
        Assert.Equal("Artefactele de registru nu au putut fi citite din baza locală: motiv", _vm.StatusMessage);
        Call("ReloadTimelineFromDb");
        HandleUntil(() => _vm.TimelineRowsText == "Cronologia nu a putut fi citită din baza locală.");
        Assert.Equal("Cronologia nu a putut fi citită din baza locală: motiv", _vm.StatusMessage);
        Call("ReloadDashboardStats");
        HandleUntil(() => _vm.StatusMessage == "Statisticile nu au putut fi calculate: motiv");
    }

    /// <summary>What follows an await comes back to the thread of the window, as in the application.</summary>
    private sealed class WindowContext(BlockingCollection<Action> window) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => window.Add(() => d(state));
    }

    private void ReadyToReplaceTheDatabase()
    {
        SynchronizationContext.SetSynchronizationContext(new WindowContext(_window));   // of this test alone: xUnit puts its own back
        Set("_workspaceGate", new SemaphoreSlim(1, 1));
        Set("_auditService", new AuditLogService(_journal));
        foreach (var line in new[] { "_workspaceSourceLine", "_eventsCaption", "_alertsCaption", "_hostsCaption", "_timelineBadge", "_databaseSize" }) Set(line, "");
        Set("_currentSessionHashes", "00|  Security.evtx");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_damaged_database_is_offered_to_be_set_aside_once_and_only_with_the_agreement_of_the_operator(bool agreed)
    {
        ReadyToReplaceTheDatabase();
        var asked = new List<string>();
        _vm.Ask = (question, _) => { asked.Add(question); return agreed; };
        _db.Unreadable = "fișierul bazei de lucru este deteriorat";
        _db.Failure = new IOException(_db.Unreadable);
        foreach (var page in new[] { "ReloadEvtxFromDb", "ReloadRegistryFromDb", "ReloadTimelineFromDb", "ReloadDashboardStats" }) Call(page);
        HandleUntil(() => asked.Count > 0);
        if (agreed) HandleUntil(() => _vm.StatusMessage.StartsWith("Baza de lucru care nu se mai putea citi a fost pusă deoparte (nu s-a șters nimic)", StringComparison.Ordinal));
        HandleWhatComesWithin(300);
        Assert.Contains("Motiv: fișierul bazei de lucru este deteriorat.", Assert.Single(asked));     // four pages found it: one question
        Assert.Contains("nu se șterge", asked[0]);
        Assert.Contains("nimic nu se schimbă", asked[0]);
        Assert.Equal(agreed ? 1 : 0, _db.SetAside);
        if (agreed)
        {
            HandleUntil(() => _vm.Events.Count > 0);                                                 // the pages read the new one
            Assert.Equal((MainViewModel.NoCaseSourceLine, ""), (_vm.WorkspaceSourceLine, (string)typeof(MainViewModel).GetField("_currentSessionHashes", Hidden)!.GetValue(_vm)!));
            return;
        }
        // "Nu": nothing changes and it is not asked again, until an import or a case puts other data there
        Call("ReloadEvtxFromDb");
        HandleWhatComesWithin(300);
        Assert.Single(asked);
        _vm.RegistryArtifacts.Clear();
        Call("ReloadEvtxFromDb");
        HandleUntil(() => asked.Count == 2);
    }

    [Fact]
    public void A_database_that_cannot_be_set_aside_says_why_and_what_to_do()
    {
        ReadyToReplaceTheDatabase();
        _vm.Ask = (_, _) => true;
        _db.Unreadable = "fișierul bazei de lucru este deteriorat";
        _db.Failure = new IOException(_db.Unreadable);
        _db.InUse = true;
        Call("ReloadTimelineFromDb");
        HandleUntil(() => _vm.StatusMessage.StartsWith("Baza de lucru nu a putut fi înlocuită cu una nouă: fișier folosit.", StringComparison.Ordinal));
        Assert.Contains("Închideți celelalte ferestre ale aplicației", _vm.StatusMessage);
        Assert.Equal(1, ((SemaphoreSlim)typeof(MainViewModel).GetField("_workspaceGate", Hidden)!.GetValue(_vm)!).CurrentCount);
    }

    [Theory]
    [InlineData("", "Paginile avansate arată fișierele încărcate cu „Încarcă jurnale Windows” (niciun caz deschis). O versiune mai veche a aplicației")]
    [InlineData("CAZ-7", "Paginile avansate nu mai arată cazul CAZ-7. O versiune mai veche a aplicației")]
    public void Data_that_an_older_version_replaced_is_never_shown_as_the_data_of_before(string openCase, string sourceLine)
    {
        ReadyToReplaceTheDatabase();
        Set("_workspaceCaseId", openCase);
        Set("_workspaceSourceLine", MainViewModel.NoCaseSourceLine);
        Set("_timelineHosts", 7);                                      // counted in the timeline of the case
        Call("ReloadRegistryFromDb");
        Call("ReloadDashboardStats");
        HandleUntil(() => _vm.RegistryArtifacts.Count > 0 && _vm.TotalHostsCount == 7);
        Assert.Equal(openCase.Length > 0, _vm.RegistrySourceLine.Contains("cazului CAZ-7", StringComparison.Ordinal));
        Assert.Equal(("", MainViewModel.NoCaseSourceLine), (_vm.StatusMessage, _vm.WorkspaceSourceLine));

        _db.ReplacedByAnOlderVersion = true;
        Set("_aiRunning", true);                                       // the analysis at the start writes its own line when it ends
        Call("ReloadEvtxFromDb");
        HandleUntil(() => _vm.StatusMessage.Length > 0);
        Assert.Equal(MainViewModel.OlderVersionNotice, _vm.StatusMessage);
        Assert.StartsWith(sourceLine, _vm.WorkspaceSourceLine);
        Assert.Equal("", typeof(MainViewModel).GetField("_currentSessionHashes", Hidden)!.GetValue(_vm));
        _vm.StatusMessage = "Nicio analiză încă.";
        Set("_aiRunning", false);
        HandleUntil(() => _vm.StatusMessage == MainViewModel.OlderVersionNotice);
        HandleUntil(() => _vm.RegistrySourceLine is "" && _vm.TotalHostsCount == 1);   // the other pages were read again and do not name the case either
    }

    [Fact]
    public void The_tiles_show_a_number_only_when_it_was_counted()
    {
        string[] Tiles() => [_vm.TotalEventsTile, _vm.TotalRegistryTile, _vm.TotalHostsTile];
        var told = new List<string?>();
        _vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        Assert.Equal(["…", "…", "…"], Tiles());                                      // not 0: nobody has looked yet
        _db.Events = 0;
        Call("ReloadDashboardStats");
        Assert.Equal(["…", "…", "…"], Tiles());
        HandleUntil(() => told.Contains("TotalHostsTile"));
        Assert.Equal(["0", "1", "1"], Tiles());                                      // looked for, and none found
        Assert.Contains("TotalEventsTile", told);
        Assert.Contains("TotalRegistryTile", told);
        _db.Events = 12_345;
        Call("ReloadDashboardStats");
        HandleUntil(() => _vm.TotalEventsCount == 12_345);
        Assert.Equal("12.345", _vm.TotalEventsTile);
        _db.Failure = new InvalidOperationException("motiv");
        Call("ReloadDashboardStats");
        HandleUntil(() => _vm.StatusMessage == "Statisticile nu au putut fi calculate: motiv");
        Assert.Equal(["—", "—", "—"], Tiles());                                      // not the numbers of before, and not 0

        var xaml = File.ReadAllText(Path.Combine(AppSource.Dir(), "Views", "DashboardView.xaml"));
        foreach (var tile in new[] { "TotalEventsTile", "TotalRegistryTile", "TotalHostsTile" }) Assert.Contains($"Text=\"{{Binding {tile}}}\"", xaml);
    }

    [Fact]
    public void After_an_import_the_totals_are_there_at_once_for_its_closing_message()
    {
        // ProcessFilesCoreAsync calls ReloadDashboardStats and writes „Import terminat: {TotalEventsCount} evenimente…” in the next statements
        _db.Totals = new DatabaseTotals(150_000, 12, 3);
        Call("ReloadDashboardStats");
        Assert.Equal((150_000, 12, 3), (_vm.TotalEventsCount, _vm.TotalRegistryCount, _vm.TotalHostsCount));
        // what the database holds is read all the same, in the background: another window of the application may have put other data there since
        HandleUntil(() => _vm.TotalEventsCount == 5);
        Assert.Equal((5, 1, 1), (_vm.TotalEventsCount, _vm.TotalRegistryCount, _vm.TotalHostsCount));
    }

    [Fact]
    public void The_analysis_asks_the_questions_of_the_tiles_in_its_background_part()
    {
        // ShowStandaloneTiles used to read up to 5000 events on the window's thread after every analysis
        var parameters = typeof(MainViewModel).GetMethods(Hidden).Single(m => m.Name == "ShowStandaloneTiles").GetParameters();
        Assert.Equal(["eventsWereRead", "securityRead", "deviceSourceRead"], parameters.Select(p => p.Name));
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.cs"));
        var background = code[code.IndexOf("var bg = await Task.Run(() =>", StringComparison.Ordinal)..code.IndexOf("var eventsForAnalysis = bg.Events;", StringComparison.Ordinal)];
        Assert.Contains("SecurityLogLoaded()", background);
        Assert.Contains("DeviceSourceLoaded()", background);
        foreach (var question in new[] { "SecurityLogLoaded()", "DeviceSourceLoaded()", "RuleCatalogCoverage.Read(" }) Assert.DoesNotContain(question, code.Replace(background, ""));
    }

    [Theory]
    [InlineData("SecurityLogLoaded")]
    [InlineData("DeviceSourceLoaded")]
    public void A_question_of_the_tiles_that_the_database_cannot_answer_counts_as_not_read(string question)
    {
        bool Answer() => (bool)typeof(MainViewModel).GetMethod(question, Hidden)!.Invoke(_vm, null)!;
        // a full disk reaches the tiles as an IOException with its own sentence; before that it was the error of SQLite
        foreach (var error in new Exception[] { new Microsoft.Data.Sqlite.SqliteException("disk I/O error", 10), new IOException("nu mai este loc") })
        {
            _db.Failure = error;
            Assert.False(Answer());
        }
    }

    /// <summary>Answers from memory and writes down which thread asked. A search given to <see cref="Block"/> waits until it is stopped or released.</summary>
    private sealed class RecordingDatabase : IDatabaseService
    {
        public ConcurrentQueue<(string Name, int Thread)> Reads { get; } = new();
        public int Events { get; set; } = 5;
        public Exception? Failure { get; set; }
        public DatabaseTotals? Totals { get; set; }
        public ManualResetEventSlim Blocked { get; } = new();
        public bool Stopped { get; private set; }
        private readonly ManualResetEventSlim _go = new();
        private string? _blockOn;

        public void Block(string search) => _blockOn = search;
        public void Release() => _go.Set();

        private T Answer<T>(string name, string? search, CancellationToken stop, Func<T> answer)
        {
            Reads.Enqueue((name, Environment.CurrentManagedThreadId));
            if (Failure is not null) throw Failure;
            if (_blockOn is not null && search == _blockOn && !_go.IsSet)
            {
                Blocked.Set();
                Stopped |= WaitHandle.WaitAny([stop.WaitHandle, _go.WaitHandle], TimeSpan.FromMinutes(2)) == 0;   // longer than the window waits for anything
                stop.ThrowIfCancellationRequested();
            }
            return answer();
        }

        public int GetEventsCount(string search, string profileName, List<int> targetEventIds, CancellationToken stop) => Answer("events count", search, stop, () => Events);
        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds, CancellationToken stop) =>
            Answer("events " + offset, search, stop, () => Enumerable.Range(offset, Math.Clamp(Events - offset, 0, limit)).Select(i => new ParsedEvent { EventId = i, Message = search }).ToList());
        public int GetRegistryArtifactsCount(string search, CancellationToken stop) => Answer("registry count", search, stop, () => 1);
        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search, CancellationToken stop) => Answer("registry " + offset, search, stop, () => new List<RegistryArtifact> { new() });
        public int GetTimelineCount(string search, CancellationToken stop) => Answer("timeline count", search, stop, () => 1);
        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search, CancellationToken stop) => Answer("timeline " + offset, search, stop, () => new List<TimelineItem> { new() });
        public int GetUniqueHostsCount(CancellationToken stop) => Answer("hosts", null, stop, () => 1);
        public DatabaseTotals? KnownTotals => Totals;
        public (long Events, long Timeline) RowsToTakeOver { get; set; }

        public int GetEventsCount(string search, string profileName, List<int> targetEventIds) => GetEventsCount(search, profileName, targetEventIds, default);
        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds) => GetEvents(limit, offset, search, profileName, targetEventIds, default);
        public int GetRegistryArtifactsCount(string search) => GetRegistryArtifactsCount(search, default);
        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search) => GetRegistryArtifacts(limit, offset, search, default);
        public int GetTimelineCount(string search) => GetTimelineCount(search, default);
        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search) => GetTimeline(limit, offset, search, default);
        public int GetUniqueHostsCount() => GetUniqueHostsCount(default);
        public void InitializeDatabase() { }
        public string? Unreadable { get; set; }
        public bool InUse { get; set; }
        public int SetAside { get; private set; }
        public bool ReplacedByAnOlderVersion { get; set; }
        public string? WhyUnreadable(Exception error) => ReferenceEquals(error, Failure) ? Unreadable : null;
        public void SetAsideUnreadable()
        {
            if (InUse) throw new IOException("fișier folosit.");
            SetAside++;
            Failure = null;
        }
        public bool OlderVersionReplacedTheData() => ReplacedByAnOlderVersion && !(ReplacedByAnOlderVersion = false);
        public void ClearDatabase() { }
        public void SaveEvents(IEnumerable<ParsedEvent> events) { }
        public void SaveRegistryArtifacts(IEnumerable<RegistryArtifact> artifacts) { }
        public void SaveTimeline(IEnumerable<TimelineItem> timelineItems) { }
    }
}
