using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Tester T14-1: after a restart the rows of the working database were read again but not judged by the rules, and the pages and the session report said 0 alerts, a low risk in green and
/// nothing to group. The thread of the test is the window; the view model is made without its constructor, which needs a WPF dispatcher.
/// </summary>
public sealed class AlertsAfterRestartTests : IDisposable
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private static readonly DateTime T0 = new(2026, 11, 12, 6, 10, 0, DateTimeKind.Utc);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-again-" + Guid.NewGuid().ToString("N"));
    private readonly BlockingCollection<Action> _window = [];
    private readonly SynchronizationContext? _before = SynchronizationContext.Current;
    private readonly List<MainViewModel> _started = [];

    public AlertsAfterRestartTests() => SynchronizationContext.SetSynchronizationContext(new Window(_window));

    public void Dispose()
    {
        SynchronizationContext.SetSynchronizationContext(_before);
        // a page that nobody waited for may still be read: the read keeps the database open, or makes its file again
        foreach (var vm in _started)
            foreach (var reader in new[] { "_pageReader", "_slowWork" }.Select(name => typeof(MainViewModel).GetField(name, Hidden)!.GetValue(vm)).OfType<PageReader>())
                SpinWait.SpinUntil(() => typeof(PageReader).GetField("_running", Hidden)!.GetValue(reader) is null, TimeSpan.FromSeconds(30));
        for (int left = 50; left > 0; left--)
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(_dir, true); return; }
            catch (DirectoryNotFoundException) { return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Thread.Sleep(100); }
        }
    }

    private sealed class Window(BlockingCollection<Action> queue) : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => queue.Add(() => d(state));
    }

    // ───────────── the application, without its window ─────────────

    private static void Set(MainViewModel vm, string field, object? value) => (typeof(MainViewModel).GetField(field, Hidden) ?? throw new MissingFieldException(field)).SetValue(vm, value);
    private static object? Call(MainViewModel vm, string method, params object?[] arguments) => (typeof(MainViewModel).GetMethod(method, Hidden) ?? throw new MissingMethodException(method)).Invoke(vm, arguments);

    /// <summary>What a start of the application makes: the lists and the engines that the initialisers of the view model make, over this database.</summary>
    private MainViewModel Start(IDatabaseService db, IAnalysisEngine? engine = null)
    {
        var vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
        _started.Add(vm);
        foreach (var field in typeof(MainViewModel).GetFields(Hidden))
        {
            var type = field.FieldType;
            if (type == typeof(string)) field.SetValue(vm, "");
            else if (type.IsClass && type.GetConstructor(Type.EmptyTypes) is not null && field.GetValue(vm) is null
                && (type.Name.StartsWith("ObservableCollection`", StringComparison.Ordinal) || type.Name.StartsWith("RangeObservableCollection`", StringComparison.Ordinal) || type.Name.EndsWith("Engine", StringComparison.Ordinal)))
                field.SetValue(vm, Activator.CreateInstance(type));
        }
        Directory.CreateDirectory(_dir);
        Set(vm, "<Investigation>k__BackingField", new InvestigationViewModel());
        Set(vm, "_databaseService", db);
        Set(vm, "_analysisEngine", engine ?? new AnalysisEngine());
        Set(vm, "_provenanceLedger", new ProvenanceLedgerService(Path.Combine(_dir, "registru.ndjson")));
        Set(vm, "_auditService", new AuditLogService(Path.Combine(_dir, "jurnal")));
        Set(vm, "_triageCsvParser", new LogAnalyzer.Infrastructure.Parsers.TriageCsvParser());
        Set(vm, "_workspaceGate", new SemaphoreSlim(1, 1));
        Set(vm, "_toWindow", (Action<Action>)_window.Add);
        Set(vm, "_workspaceSourceLine", MainViewModel.NoCaseSourceLine);
        Set(vm, "_selectedRegistryCategory", "Toate Cheile");
        Call(vm, "SayWhereTheStoredRowsComeFrom");
        Call(vm, "ShowSourceCaptions", false, 0, false);
        return vm;
    }

    private DatabaseService Database()
    {
        var db = new DatabaseService(_dir, Key);
        db.InitializeDatabase();
        return db;
    }

    /// <summary>The window does what was posted to it until <paramref name="done"/>.</summary>
    private void Until(Func<bool> done, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(100), "never came: " + what);
            if (_window.TryTake(out var action, 200)) action();
        }
    }

    private static readonly string Header = "RecordNumber,EventRecordId,TimeCreated,EventId,Level,Provider,Channel,ProcessId,ThreadId,Computer,ChunkNumber,UserId,MapDescription,UserName,RemoteHost,PayloadData1,PayloadData2,PayloadData3,PayloadData4,PayloadData5,PayloadData6,ExecutableInfo,HiddenRecord,SourceFile,Keywords,ExtraDataOffset,Payload";

    /// <summary>The table of the tester, in the format of EvtxECmd: twelve wrong passwords and the logon after them, the backup copies deleted, a hidden PowerShell, a service, a cleared log.</summary>
    private string TableOfTheTester()
    {
        var rows = new List<string>();
        void Row(DateTime at, int id, string provider, string channel, params (string Name, string Value)[] data)
        {
            var payload = System.Text.Json.JsonSerializer.Serialize(new { EventData = new { Data = data.Select(d => new Dictionary<string, string> { ["@Name"] = d.Name, ["#text"] = d.Value }) } });
            string Cell(string text) => "\"" + text.Replace("\"", "\"\"") + "\"";
            rows.Add(string.Join(",", rows.Count + 1, 1000 + rows.Count, at.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture) + ".0000000", id, "LogAlways", provider, channel, 4, 100, "LAB-PC", 1, "", "x", "", "",
                "", "", "", "", "", "", "", "False", "Security.evtx", "", 0, Cell(payload)));
        }
        const string security = "Microsoft-Windows-Security-Auditing";
        for (int i = 0; i < 12; i++)
            Row(T0.AddSeconds(4 * i), 4625, security, "Security", ("TargetUserName", "operator.demo"), ("TargetDomainName", "LAB-PC"), ("Status", "0xc000006d"), ("SubStatus", "0xc000006a"), ("LogonType", "3"), ("IpAddress", "192.0.2.10"), ("WorkstationName", "LAPTOP-X"));
        Row(T0.AddSeconds(90), 4624, security, "Security", ("TargetUserName", "operator.demo"), ("TargetDomainName", "LAB-PC"), ("TargetLogonId", "0x5A1"), ("LogonType", "3"), ("IpAddress", "192.0.2.10"), ("WorkstationName", "LAPTOP-X"));
        void Process(int minute, string program, string command) =>
            Row(T0.AddMinutes(minute), 4688, security, "Security", ("SubjectUserName", "operator.demo"), ("SubjectDomainName", "LAB-PC"), ("NewProcessName", program), ("ParentProcessName", "C:\\Windows\\System32\\cmd.exe"), ("CommandLine", command));
        Process(9, "C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe", "powershell.exe -nop -w hidden -enc SQBFAFgAIAAoAE4AZQB3AC0ATwBiAGoAZQBjAHQAIABOAGUAdAAuAFcAZQBiAEMAbABpAGUAbgB0ACkA");
        Process(10, "C:\\Windows\\System32\\vssadmin.exe", "vssadmin.exe delete shadows /all /quiet");
        Row(T0.AddMinutes(12), 7045, "Service Control Manager", "System", ("ServiceName", "AnyDesk"), ("ImagePath", "\"C:\\Program Files (x86)\\AnyDesk\\AnyDesk.exe\" --service"), ("ServiceType", "user mode service"), ("StartType", "auto start"), ("AccountName", "LocalSystem"));
        Row(T0.AddMinutes(40), 1102, "Microsoft-Windows-Eventlog", "Security", ("SubjectUserName", "operator.demo"), ("SubjectDomainName", "LAB-PC"));
        Directory.CreateDirectory(_dir);
        var file = Path.Combine(_dir, "Security_EvtxECmd.csv");
        File.WriteAllLines(file, rows.Prepend(Header));
        return file;
    }

    /// <summary>The steps of an import that need no window: the rows of the table, the rules, the pages, the analysis.</summary>
    private MainViewModel Import(IDatabaseService db, params string[] files)
    {
        var vm = Start(db);
        db.ClearDatabase();
        db.KeepOrigin(new DataOrigin("", ""));
        var errors = new List<string>();
        foreach (var file in files) Assert.True(Task.Run(() => (Task<int>)Call(vm, "IngestCsvFileAsync", file, errors, new ImportRun((_, _) => { }))!).GetAwaiter().GetResult() > 0, string.Join("; ", errors));
        Assert.Empty(errors);
        Set(vm, "_currentSessionHashes", string.Concat(files.Select(f => $"[SHA-256] ab  |  {Path.GetFileName(f)} (1 octet)\n")));
        Call(vm, "ShowAlertsOfRules", SessionRules.Run(db, new AnalysisEngine()));
        Call(vm, "ReloadDashboardStats");
        _ = vm.RunAiAnalysis();
        Until(() => vm.AiHasEvidence, "the analysis of the import");
        return vm;
    }

    private static string[] Alerts(MainViewModel vm) => [.. vm.DetectedIssues.Select(i => $"{i.Severity} | {i.MitreTechniqueId} | {i.Title} | {i.Explanation}")];
    private static string[] Counters(MainViewModel vm) => [vm.TotalAlertsCount, vm.CriticalAlertsCount, vm.HighAlertsCount, vm.MediumAlertsCount, vm.LowAlertsCount];
    private static IReadOnlyList<string> Scope(MainViewModel vm) => (IReadOnlyList<string>)Call(vm, "SessionScope")!;
    private static string? Refusal(MainViewModel vm) => (string?)Call(vm, "AlertsRefusal");

    // ───────────── the same answer after a restart ─────────────

    [Fact]
    public void A_start_over_the_rows_of_an_import_gives_the_same_alerts_score_and_storyline()
    {
        var after = Import(Database(), TableOfTheTester());
        Assert.True(after.DetectedIssues.Count >= 5, string.Join("\n", Alerts(after)));
        Assert.Contains(after.DetectedIssues, i => i.Severity == "Critical");
        Assert.True(after.AiRiskScore >= 40, after.AiRiskScore.ToString());
        Assert.NotEmpty(after.StorylineNodes);

        var again = Start(Database());
        Assert.True((bool)Call(again, "RunRulesOverStoredRows")!);
        Until(() => again.AiHasEvidence, "the analysis after the start");

        Assert.Equal(Alerts(after), Alerts(again));
        Assert.Equal(Counters(after), Counters(again));
        Assert.Equal((after.AiRiskScore, after.AiRiskLevel, after.AiRiskColor, after.AiExecutiveSummary), (again.AiRiskScore, again.AiRiskLevel, again.AiRiskColor, again.AiExecutiveSummary));
        Assert.Equal(after.StorylineNodes.Select(n => n.Title), again.StorylineNodes.Select(n => n.Title));
        Assert.Equal(after.CurrentStoryline.OverallSummary, again.CurrentStoryline.OverallSummary);
        Assert.Equal(after.LoadedAlertTechniques, again.LoadedAlertTechniques);
        Assert.Equal("Alerte generate din evenimentele încărcate", again.AlertsCaption);

        // the report: the same alerts, and it no longer says that the rules did not run
        Assert.Null(Refusal(again));
        Assert.Equal(again.TotalAlertsCount, ((List<DetectedIssue>)Call(again, "ReportableIssues")!).Count.ToString());
        Assert.Contains("Regulile de alertare au rulat în această sesiune asupra datelor rămase în baza de lucru.", Scope(again));
        Assert.DoesNotContain(Scope(again), l => l.Contains("nu au rulat", StringComparison.Ordinal));
        // nobody asked for this analysis: the status bar gives no summary of it, it says where the result is; the button gives the summary
        Assert.Contains(again.StatusMessage, new[] { MainViewModel.StoredRowsJudged, CollectAllState.Instance.LastActivity });
        var pressed = again.RunAiAnalysis();
        Until(() => pressed.IsCompleted, "the button");
        Assert.StartsWith($"Regulile au fost verificate asupra datelor rămase în baza de lucru: scorul lor de risc este {after.AiRiskScore} din 100. S-au găsit: {after.DetectedIssues.Count} alerte", again.StatusMessage);
    }

    // ───────────── until the rules have ended ─────────────

    [Fact]
    public void Until_the_rules_have_ended_no_page_says_0_alerts_or_a_score()
    {
        Import(Database(), TableOfTheTester());
        var held = new HeldEngine();
        var vm = Start(Database(), held);
        Call(vm, "RunRulesOverStoredRows");
        Call(vm, "ReloadDashboardStats");
        Assert.True(held.Begun.Wait(TimeSpan.FromSeconds(60)));     // on another thread: this one, the window, is free
        Assert.NotEqual(Environment.CurrentManagedThreadId, held.Thread);

        SaysThatTheAlertsAreNotLoaded(vm, MainViewModel.RulesRunning, "Se verifică regulile…");
        Assert.EndsWith("Exportați după ce se termină; nu s-a creat niciun fișier.", Refusal(vm));
        // „Rulează evaluarea de risc” waits for the same run and starts no other
        Assert.True(vm.RunAiAnalysis().IsCompleted);
        Assert.Equal(MainViewModel.RulesRunning, vm.StatusMessage);
        Assert.False(vm.AiHasEvidence);

        // an alert that the analyst adds meanwhile is not lost when the others come
        vm.DetectedIssues.Insert(0, new DetectedIssue { Title = "Alertă adăugată de analist", Severity = "Medium" });
        Call(vm, "ReloadDashboardStats");
        Assert.Equal(["—", "—", "—", "—", "—"], Counters(vm));
        held.Go.Set();
        Until(() => vm.AiHasEvidence || vm.AlertsLoaded, "the alerts");
        Assert.Equal(1, held.Runs);
        Assert.Equal("Alertă adăugată de analist", vm.DetectedIssues[0].Title);
        Assert.Equal((vm.DetectedIssues.Count > 5, vm.DetectedIssues.Count.ToString()), (true, vm.TotalAlertsCount));
    }

    private static void SaysThatTheAlertsAreNotLoaded(MainViewModel vm, string sentence, string few)
    {
        Assert.False(vm.AlertsLoaded);
        Assert.Contains("alertele nu sunt încărcate", sentence, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(["—", "—", "—", "—", "—"], Counters(vm));
        Assert.Null(vm.LoadedAlertTechniques);
        Assert.Equal((few, few, sentence), (vm.AlertsState, vm.AlertsCaption, vm.AlertsEmptyText));
        Assert.Equal((false, 0, "NEDETERMINAT", "alertele nu sunt încărcate", MainViewModel.NeutralRiskColor, sentence),
            (vm.AiHasEvidence, vm.AiRiskScore, vm.AiRiskVerdict, vm.AiRiskVerdictNote, vm.AiRiskColor, vm.AiExecutiveSummary));
        Assert.Equal((few, sentence), (vm.CurrentStoryline.IncidentTitle, vm.CurrentStoryline.OverallSummary));
        Assert.StartsWith(sentence, vm.MitreCoverageText);
        Assert.StartsWith(sentence, Refusal(vm));
        Assert.EndsWith("nu s-a creat niciun fișier.", Refusal(vm), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The rules of the application, which wait before they begin.</summary>
    private sealed class HeldEngine : IAnalysisEngine
    {
        private readonly AnalysisEngine _rules = new();
        public readonly ManualResetEventSlim Begun = new(), Go = new();
        public int Thread, Runs;
        public Exception? Fails;
        public IEnumerable<DetectedIssue> AnalyzeEvents(IEnumerable<ParsedEvent> events)
        {
            Thread = Environment.CurrentManagedThreadId;
            Runs++;
            Begun.Set();
            Go.Wait(TimeSpan.FromSeconds(60));
            return Fails is { } error ? throw error : _rules.AnalyzeEvents(events);
        }
        public IEnumerable<DetectedIssue> AnalyzeRegistry(IEnumerable<RegistryArtifact> artifacts) => _rules.AnalyzeRegistry(artifacts);
    }

    [Fact]
    public void When_the_rules_fail_the_pages_say_it_and_the_button_runs_them_again()
    {
        Import(Database(), TableOfTheTester());
        var held = new HeldEngine { Fails = new InvalidDataException("o regulă nu a putut fi citită") };
        held.Go.Set();
        var vm = Start(Database(), held);
        Call(vm, "RunRulesOverStoredRows");
        Until(() => vm.AlertsState == "Alertele nu sunt încărcate", "the failure");
        Call(vm, "ReloadDashboardStats");
        SaysThatTheAlertsAreNotLoaded(vm, MainViewModel.RulesNotRun("o regulă nu a putut fi citită"), "Alertele nu sunt încărcate");
        Assert.Contains("apăsați „Rulează evaluarea de risc” în pagina „Analiza riscului”", vm.AiExecutiveSummary);
        Assert.Equal(vm.AlertsNotLoaded, vm.StatusMessage);

        Set(vm, "_analysisEngine", new AnalysisEngine());
        _ = vm.RunAiAnalysis();
        Assert.Equal(MainViewModel.RulesRunning, vm.AlertsNotLoaded);
        Until(() => vm.AiHasEvidence, "the analysis after the button");
        Assert.True(vm.DetectedIssues.Count >= 5 && vm.AiRiskScore >= 40);
        Assert.StartsWith($"Regulile au fost verificate asupra datelor rămase în baza de lucru: scorul lor de risc este {vm.AiRiskScore} din 100.", vm.StatusMessage);
        Assert.Equal(vm.DetectedIssues.Count.ToString(), vm.TotalAlertsCount);
    }

    [Fact]
    public void When_the_analysis_after_the_rules_fails_no_page_goes_on_saying_that_the_rules_are_run()
    {
        Import(Database(), TableOfTheTester());
        var vm = Start(Database());
        Set(vm, "_kerberosEngine", null);
        Call(vm, "RunRulesOverStoredRows");
        Until(() => vm.StatusMessage.StartsWith("Analiza nu a putut fi făcută: ", StringComparison.Ordinal), "the failure");
        Assert.Equal((false, "NEDETERMINAT (analiza nu a putut fi făcută)", MainViewModel.NeutralRiskColor, vm.StatusMessage), (vm.AiHasEvidence, vm.AiRiskLevel, vm.AiRiskColor, vm.AiExecutiveSummary));
        Assert.Equal(("Analiza nu a putut fi făcută", vm.StatusMessage), (vm.CurrentStoryline.IncidentTitle, vm.CurrentStoryline.OverallSummary));
        Assert.Equal(vm.DetectedIssues.Count.ToString(), vm.TotalAlertsCount);      // the alerts themselves are there
    }

    // ───────────── other data comes meanwhile ─────────────

    [Fact]
    public void A_run_over_rows_that_were_replaced_gives_nothing()
    {
        Import(Database(), TableOfTheTester());
        var held = new HeldEngine();
        var vm = Start(Database(), held);
        Call(vm, "RunRulesOverStoredRows");
        Assert.True(held.Begun.Wait(TimeSpan.FromSeconds(60)));
        Call(vm, "AlertsAre", MainViewModel.RulesAfterTheFiles, false, false);      // what an import says first
        held.Go.Set();
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 1500) if (_window.TryTake(out var action, 100)) action();
        Assert.Empty(vm.DetectedIssues);
        SaysThatTheAlertsAreNotLoaded(vm, MainViewModel.RulesAfterTheFiles, "Alertele nu sunt încărcate");
        Assert.False((bool)Call(vm, "RulesComeFirst")!);        // and the button does not judge a half of the files
    }

    [Fact]
    public void A_cancelled_run_stops_at_its_next_step()
    {
        var db = Database();
        db.SaveEvents([new ParsedEvent { EventId = 1102, ProviderName = "Microsoft-Windows-Eventlog", MachineName = "LAB-PC", TimeCreated = T0, Message = "The audit log was cleared." }]);
        Assert.Single(SessionRules.Run(db, new AnalysisEngine()).Alerts);
        using var stop = new CancellationTokenSource();
        var held = new HeldEngine();
        var run = Task.Run(() => SessionRules.Run(db, held, stop.Token));
        Assert.True(held.Begun.Wait(TimeSpan.FromSeconds(60)));
        stop.Cancel();
        held.Go.Set();
        Assert.ThrowsAny<OperationCanceledException>(() => run.GetAwaiter().GetResult());
        Assert.ThrowsAny<OperationCanceledException>(() => SessionRules.Run(db, new AnalysisEngine(), stop.Token));
    }

    // ───────────── the rows of a case, an empty database ─────────────

    [Fact]
    public void The_rows_of_a_case_that_is_not_open_have_no_alerts_no_score_and_no_report()
    {
        var db = Database();
        Import(db, TableOfTheTester());
        db.KeepOrigin(new DataOrigin("CAZ-7", ""));
        var vm = Start(Database());
        Assert.False((bool)Call(vm, "RunRulesOverStoredRows")!);
        Call(vm, "ReloadDashboardStats");
        var said = "Alertele cazului CAZ-7 nu sunt încărcate. Deschideți cazul ca să le vedeți.";
        Assert.Equal((said, "Alertele nu sunt încărcate"), (vm.AlertsNotLoaded, vm.AlertsCaption));

        var pressed = vm.RunAiAnalysis();
        Until(() => pressed.IsCompleted, "the button");
        Assert.Equal((false, 0, "NEDETERMINAT", said, said), (vm.AiHasEvidence, vm.AiRiskScore, vm.AiRiskVerdict, vm.AiExecutiveSummary, vm.StatusMessage));
        Assert.Equal(said, vm.CurrentStoryline.OverallSummary);
        Assert.Equal(["—", "—", "—", "—", "—"], Counters(vm));
        Assert.Equal(said + " Nu s-a creat niciun fișier.", Refusal(vm));
    }

    [Fact]
    public void An_empty_database_says_what_it_said_before()
    {
        var vm = Start(Database());
        Call(vm, "RunRulesOverStoredRows");
        Until(() => vm.AiExecutiveSummary == MainViewModel.NoDataSummary, "the analysis of nothing");
        Assert.True(vm.AlertsLoaded);
        Assert.Equal(["0", "0", "0", "0", "0"], Counters(vm));
        Assert.Equal((false, "NEDETERMINAT (nu există date analizate)", MainViewModel.NeutralRiskColor), (vm.AiHasEvidence, vm.AiRiskLevel, vm.AiRiskColor));
        Assert.Equal(MainViewModel.NoAnalysisLine(CollectAllState.Instance.LastActivity, CollectAllState.Instance.HasEarlierControls, 0, vm.SelectedTabIndex == HomeViewModel.HomeTabIndex), vm.StatusMessage);
    }

    // ───────────── a large database ─────────────

    [Fact]
    public void Over_150_000_events_the_window_stays_free_while_the_rules_run()
    {
        var db = Database();
        const string provider = "Microsoft-Windows-Security-Auditing";
        foreach (var part in Enumerable.Range(0, 150_000).Chunk(10_000))
            db.SaveEvents(part.Select(i => new ParsedEvent
            {
                EventId = i % 5 == 0 ? 4625 : i % 5 == 1 ? 4624 : i % 5 == 2 ? 4688 : 5156, ProviderName = provider, MachineName = "LAB-PC", TimeCreated = T0.AddSeconds(i), Message = "x",
                XmlData = $"<Event><EventData><Data Name='TargetUserName'>cont{i % 40}</Data><Data Name='LogonType'>3</Data><Data Name='IpAddress'>192.0.2.{i % 200}</Data><Data Name='NewProcessName'>C:\\Windows\\System32\\cmd.exe</Data><Data Name='CommandLine'>cmd.exe /c dir {i}</Data></EventData></Event>",
            }));
        var vm = Start(Database());
        var clock = Stopwatch.StartNew();
        Call(vm, "RunRulesOverStoredRows");
        var asked = clock.Elapsed;
        long longest = 0;
        while (!vm.AlertsLoaded)
        {
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(100), "the rules never ended");
            if (!_window.TryTake(out var action, 50)) continue;
            var one = Stopwatch.StartNew();
            action();
            longest = Math.Max(longest, one.ElapsedMilliseconds);
        }
        Console.WriteLine($"150.000 de evenimente: cerute în {asked.TotalMilliseconds:0} ms, regulile {clock.ElapsedMilliseconds} ms, cel mai lung lucru al ferestrei {longest} ms, {vm.DetectedIssues.Count} alerte");
        Assert.NotEmpty(vm.DetectedIssues);
        // whoever asks does not wait for the rules: both numbers are a small part of the run, whatever this computer is doing
        Assert.True(asked < TimeSpan.FromSeconds(5), $"{asked}");
        Assert.True(longest < 5000, $"{longest} ms");
    }

    /// <summary>T16-2: the rules read every event, the engines beside them the newest 50.000. A low score of a part of the log is not shown as that of all of it.</summary>
    [Fact]
    public void A_score_of_a_part_of_the_log_says_so_next_to_the_level_and_is_not_green()
    {
        ParsedEvent Row(int i) => new() { EventId = 5156, ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", TimeCreated = T0.AddSeconds(i), Message = "x" };
        Database().SaveEvents(Enumerable.Range(0, 50_000).Select(Row));
        var vm = Start(Database());
        Call(vm, "RunRulesOverStoredRows");
        Until(() => vm.AiHasEvidence, "the score of everything");
        Assert.Equal((5, "SCĂZUT (scor euristic)", ThemeColors.Success), (vm.AiRiskScore, vm.AiRiskLevel, vm.AiRiskColor));
        Assert.DoesNotContain("parțială", vm.AiExecutiveSummary);

        Database().SaveEvents(Enumerable.Range(50_000, 20).Select(Row));
        vm = Start(Database());
        Call(vm, "RunRulesOverStoredRows");
        Until(() => vm.AiHasEvidence, "the score of a part");
        const string read = "alertele sunt din toate evenimentele încărcate, celelalte semne numai din cele mai noi 50.000 din 50.020 de evenimente";
        Assert.Equal((5, "SCĂZUT, din citire parțială", "scor euristic; " + read, MainViewModel.NeutralRiskColor), (vm.AiRiskScore, vm.AiRiskVerdict, vm.AiRiskVerdictNote, vm.AiRiskColor));
        Assert.EndsWith($" Citire parțială: {read}. Din ce evenimente sunt tabelele scrie pe pagina fiecăruia.", vm.AiExecutiveSummary);
        Assert.Contains(vm.ProvenanceEntries, e => e.Details.Contains($"Scor 5/100 (citire parțială: {read})"));
        var pressed = vm.RunAiAnalysis();
        Until(() => pressed.IsCompleted, "the button");
        Assert.Equal($"Regulile au fost verificate asupra datelor rămase în baza de lucru: scorul lor de risc este 5 din 100, din citire parțială: {read}. În datele încărcate nu s-au găsit alerte sau atacuri asupra parolelor de domeniu, iar în cele mai noi evenimente nu s-au găsit " +
                     "folosiri suspecte ale programelor din Windows sau scenarii posibile de atac.", vm.StatusMessage);
    }

    [Fact]
    public void The_words_of_a_partial_reading_are_true_for_a_case_and_for_a_high_score()
    {
        Assert.Equal("", MainViewModel.PartlyRead(120, 120, ofCase: false));
        Assert.Equal("constatările sunt ale cazului, celelalte semne numai din cele mai noi 50.000 din 312.004 evenimente", MainViewModel.PartlyRead(50_000, 312_004, ofCase: true));
        Assert.Equal("celelalte semne numai din cele mai noi 50.000 din 60.000 de evenimente", MainViewModel.PartlyRead(50_000, 60_000, ofCase: false, rulesReadAll: false));
        var high = new ExplainableAiRiskEngine().Evaluate(Enumerable.Range(0, 5).Select(i => new DetectedIssue { Title = "a" + i, Severity = "Critical" }), 0, 0, 0, 0);
        Assert.Equal(("CRITIC, din citire parțială (scor euristic; numai o parte)", high.LevelColor), MainViewModel.LevelOfAPart(high, "numai o parte"));
    }

    // ───────────── the places that cannot be run without a window ─────────────

    private static string Source(params string[] path) => File.ReadAllText(Path.Combine([AppSource.Dir(), .. path]));

    [Fact]
    public void The_import_and_the_start_run_the_same_rules_and_every_replacement_of_the_rows_says_so()
    {
        var main = Source("ViewModels", "MainViewModel.cs");
        Assert.Contains("var found = SessionRules.Run(_databaseService, _analysisEngine);", main);
        Assert.Contains("ShowAlertsOfRules(found);", main);
        Assert.Contains("if (IsLoading || !RunRulesOverStoredRows()) _ = RunAnalysisAsync(announce: false);", main);
        int constructed = main.IndexOf("AlertsAre(RulesRunning, rulesRunning: true);", StringComparison.Ordinal);
        Assert.True(constructed > 0 && constructed < main.IndexOf("Dispatcher?.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,", StringComparison.Ordinal));     // before the first frame, not after it
        int import = main.IndexOf("private async Task ProcessFilesCoreAsync(", StringComparison.Ordinal);
        int said = main.IndexOf("AlertsAre(RulesAfterTheFiles);", import, StringComparison.Ordinal);
        Assert.True(said > 0 && said < main.IndexOf("DetectedIssues.Clear();", import, StringComparison.Ordinal));
        foreach (var (file, from, replaced) in new[]
        {
            ("MainViewModel.CaseWorkspace.cs", "internal async Task LoadCaseIntoWorkspaceAsync(", "alertele lui nu sunt încărcate.\");"),
            ("MainViewModel.CaseWorkspace.cs", "// nothing of the case shown before stays", "AlertsAre(AlertsOfCase(ws.Info.CaseId));"),
            ("MainViewModel.Settings.cs", "public async Task<string> EmptyWorkingDatabaseAsync()", "AlertsAre(\"\");"),
            ("MainViewModel.DamagedDatabase.cs", "private async Task SetDamagedAsideAsync(", "AlertsAre(\"\");"),
            ("MainViewModel.Import.cs", "private void ImportFailed(", "AlertsAre(RulesNotRun("),
        })
        {
            var code = Source("ViewModels", file);
            int at = code.IndexOf(from, StringComparison.Ordinal);
            Assert.True(at > 0 && code.IndexOf(replaced, at, StringComparison.Ordinal) > at, file + ": " + replaced);
        }
    }

    [Theory]
    [InlineData("ExportPdfReport()", "if (AlertsRefusal() is { } notLoaded) { StatusMessage = notLoaded; return; }")]
    [InlineData("ExportStixJson()", "if (AlertsRefusal() is { } notLoaded) { StatusMessage = notLoaded; return; }")]
    [InlineData("ExportMispJson()", "if (AlertsRefusal() is { } notLoaded) { StatusMessage = notLoaded; return; }")]
    [InlineData("ExportCsv()", "if (SelectedTabIndex == 3 && AlertsRefusal() is { } notLoaded) { StatusMessage = notLoaded; return; }")]
    public void No_file_of_the_alerts_is_made_before_they_are_loaded(string export, string refusal)
    {
        var main = Source("ViewModels", "MainViewModel.cs");
        int start = main.IndexOf("private async Task " + export, StringComparison.Ordinal);
        Assert.True(start > 0, export);
        var body = main[start..main.IndexOf("[RelayCommand]", start, StringComparison.Ordinal)];
        int refused = body.IndexOf(refusal, StringComparison.Ordinal);
        Assert.True(refused > 0 && refused < body.IndexOf("await ", StringComparison.Ordinal), export);
    }

    /// <summary>T16-3: the report of the session says of the signs against the domain what their page shows when the export begins.</summary>
    [Fact]
    public void The_report_of_the_session_tells_the_signs_against_the_domain()
    {
        var vm = Start(Database());
        string Told()
        {
            ((IDisposable)Call(vm, "HoldDataForExport")!).Dispose();
            return string.Join("\n", Scope(vm));
        }
        Assert.Contains("(Kerberos) nu au fost căutate", Told());             // nothing was loaded

        vm = Import(Database(), TableOfTheTester());
        Until(() => !(bool)typeof(MainViewModel).GetField("_aiRunning", Hidden)!.GetValue(vm)!, "the end of the analysis");
        Assert.True(vm.SecurityLogRead);
        Assert.Empty(vm.KerberosFindings);
        Assert.DoesNotContain("(Kerberos)", Told());                          // looked for, and none
        vm.KerberosFindings.Add(new KerberosAdFinding { AttackType = "Kerberoasting", Severity = "High" });
        Assert.Contains("\n1 semn de atac asupra parolelor de domeniu (Kerberos), cu severitate ridicată. Nu este în lista alertelor", Told());
        Set(vm, "_aiRunning", true);                                          // the numbers on the page are of the data before
        Assert.Contains("(Kerberos) nu au fost căutate", Told());
        Set(vm, "_aiRunning", false);
    }

    [Fact]
    public void The_page_of_the_alerts_shows_the_state_in_place_of_a_count()
    {
        var page = Source("Views", "AlertsAndRulesView.xaml");
        Assert.Contains("<DataTrigger Binding=\"{Binding AlertsLoaded}\" Value=\"False\"><Setter Property=\"Text\" Value=\"{Binding AlertsState}\"/></DataTrigger>", page);
        Assert.Contains("Text=\"{Binding AlertsEmptyText}\"", page);
        Assert.Contains("SearchAnswer = alertsSearched ? answer : answer with { Note = $\"{answer.Note} {(AlertsLoaded ? AlertsCameLater : AlertsNotLoaded)}\".Trim() };", Source("ViewModels", "MainViewModel.Search.cs"));
    }
}
