using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// An import that did not read everything says so for as long as its rows are there: also after a closed window or a power cut (the database remembers it), also when a file broke off in the
/// middle (what was read stays), and the sentences about the case that is open agree with each other.
/// </summary>
public sealed class ImportCutTests : IDisposable
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly byte[] Key = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-cut-" + Guid.NewGuid().ToString("N"));
    private readonly MainViewModel _vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
    private readonly Log _log = new();

    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private void Set(string field, object value) => (typeof(MainViewModel).GetField(field, Hidden) ?? throw new MissingFieldException(field)).SetValue(_vm, value);
    private object? Call(string method, params object?[] arguments) => typeof(MainViewModel).GetMethod(method, Hidden)!.Invoke(_vm, arguments);
    private static ImportRun Run() => new((_, _) => { });

    private DatabaseService Start()
    {
        var db = new DatabaseService(_dir, Key);
        db.InitializeDatabase();
        Set("_databaseService", db);
        Set("_eventParser", _log);
        Set("_auditService", new AuditLogService(Path.Combine(_dir, "jurnal")));
        Set("_workspaceSourceLine", MainViewModel.NoCaseSourceLine);
        Set("_workspaceCaseId", "");
        return db;
    }

    // ───────────── the reader gives up ─────────────

    [Theory]
    [InlineData(3000)]
    [InlineData(4990)]
    [InlineData(5000)]
    [InlineData(9990)]
    public void What_a_log_gave_before_it_broke_off_is_kept_and_the_number_said_is_the_right_one(int readable)
    {
        var db = Start();
        db.ClearDatabase();
        _log.Events = 20_000;
        _log.At = number => { if (number > readable) throw new InvalidDataException("jurnalul este tăiat la mijloc"); };
        var (run, errors) = (Run(), new List<string>());
        run.Opens("Security.evtx");
        Assert.Equal(readable, Call("IngestEvtxFile", "Security.evtx", errors, default(CancellationToken), run));
        Assert.Equal((readable, readable), (db.GetEventsCount(null!, null!, null!), db.GetTimelineCount(null!)));
        var number = LogAnalyzer.Dfir.Language.RoText.Count(readable, "înregistrare", "înregistrări");
        Assert.Equal($"Security.evtx (EVTX): jurnalul este tăiat la mijloc. S-au păstrat primele {number}; restul fișierului lipsește.", Assert.Single(errors));

        var partial = run.Partial(readable, 0);
        Assert.StartsWith($"Un fișier nu a putut fi citit până la capăt: Security.evtx (s-au păstrat primele {number}). Paginile, alertele și rapoartele arată numai ce s-a citit: ", partial);
        var report = MainViewModel.SessionScopeLines(MainViewModel.ImportSourceLine(partial), "[SHA-256] ab  |  Security.evtx (10 bytes)\n", readable, 0, readable, default, default);
        Assert.Contains("Security.evtx (s-au păstrat primele", report[1]);
    }

    [Fact]
    public void A_log_that_cannot_be_opened_keeps_nothing_and_a_full_disk_is_not_told_as_a_broken_log()
    {
        var db = Start();
        db.ClearDatabase();
        _log.Events = 10;
        _log.At = _ => throw new InvalidDataException("nu este un jurnal");
        var (run, errors) = (Run(), new List<string>());
        Assert.Equal(0, Call("IngestEvtxFile", "a.evtx", errors, default(CancellationToken), run));
        Assert.Equal("a.evtx (EVTX): nu este un jurnal. Nu s-a putut păstra nimic din acest fișier.", Assert.Single(errors));
        Assert.Contains("a.evtx (nu s-a putut păstra nimic din el)", run.Partial(0, 0));

        // the database stops taking rows after the first 5,000: they are there once, and the number is theirs
        _log.Events = 12_000;
        _log.At = number => { if (number == 5_001) Set("_databaseService", new Full()); };
        errors.Clear();
        Assert.Equal(5_000, Call("IngestEvtxFile", "b.evtx", errors, default(CancellationToken), run));
        Assert.Equal((5_000, 5_000), (db.GetEventsCount(null!, null!, null!), db.GetTimelineCount(null!)));
        Assert.Equal("b.evtx (EVTX): nu mai este loc pe discul bazei. S-au păstrat primele 5.000 de înregistrări; restul fișierului lipsește.", Assert.Single(errors));
    }

    [Fact]
    public async Task The_values_of_the_registry_and_the_rows_of_a_CSV_are_kept_the_same_way()
    {
        var db = Start();
        db.ClearDatabase();
        IEnumerable<RegistryArtifact> Values(string _)
        {
            for (int i = 0; i < 700; i++) yield return new RegistryArtifact { KeyPath = "HKLM\\Software\\" + i, ValueName = "v" };
            throw new InvalidDataException("cheia este tăiată");
        }
        var (run, errors) = (Run(), new List<string>());
        run.Opens("export.reg");
        Assert.Equal(700, Call("IngestRegistryFile", "export.reg", "registru .reg", (Func<string, IEnumerable<RegistryArtifact>>)Values, errors, run));
        Assert.Equal(700, db.GetRegistryArtifactsCount(null!));
        Assert.Equal("export.reg (registru .reg): cheia este tăiată. S-au păstrat primele 700 de înregistrări; restul fișierului lipsește.", Assert.Single(errors));

        static async IAsyncEnumerable<int> Rows()
        {
            for (int i = 0; i < 3; i++) { await Task.Yield(); yield return i; }
            throw new IOException("rândul 4 este tăiat");
        }
        var got = new List<int>();
        Exception? broke = null;
        await foreach (var row in MainViewModel.UpToTheBreak(Rows(), ex => broke = ex)) got.Add(row);
        Assert.Equal([0, 1, 2], got);
        Assert.Equal("rândul 4 este tăiat", broke!.Message);
    }

    [Fact]
    public async Task A_CSV_that_gave_no_row_has_a_record_of_its_own_in_the_chain_of_custody_with_the_reason()
    {
        var db = Start();
        db.ClearDatabase();
        var chain = Path.Combine(_dir, "custodie.ndjson");
        var custody = new LogAnalyzer.UI.Services.ChainOfCustodyService(chain);
        var intake = new LogAnalyzer.UI.Services.EvidenceIntakeService(new LogAnalyzer.UI.Services.SecurePathService(), custody);
        Set("_evidenceIntake", intake);
        Set("_triageCsvParser", new LogAnalyzer.Infrastructure.Parsers.TriageCsvParser());
        async Task<(int Rows, List<string> Errors, string? Record)> Import(string name, string content, bool received = true)
        {
            var file = Path.Combine(_dir, name);
            File.WriteAllText(file, content);
            if (received) intake.Import(file, "test");
            var errors = new List<string>();
            var rows = await (Task<int>)Call("IngestCsvFileAsync", file, errors, Run())!;
            var last = File.ReadLines(chain).Last();
            return (rows, errors, last.Contains("EVIDENCE_NOT_READ", StringComparison.Ordinal) ? System.Text.Json.JsonDocument.Parse(last).RootElement.GetProperty("Details").GetString() : null);
        }

        var refused = await Import("necunoscut.csv", "alfa,beta\n1,2\n");
        Assert.Equal(0, refused.Rows);
        Assert.StartsWith("necunoscut.csv (CSV): nu recunosc coloanele", Assert.Single(refused.Errors));
        Assert.EndsWith(" Din acest fișier nu este nimic în pagini.", refused.Errors[0]);
        Assert.Contains("Reason=necunoscut.csv (CSV): nu recunosc coloanele", refused.Record);
        var receipt = File.ReadLines(chain).First(l => l.Contains("EVIDENCE_IMPORTED", StringComparison.Ordinal));
        var sha = System.Text.RegularExpressions.Regex.Match(receipt, "SHA256=([0-9a-f]{64})").Groups[1].Value;
        Assert.Contains("SHA256=" + sha, refused.Record);                  // about the same content that was received

        var read = await Import("evenimente.csv", "Level,Date and Time,Source,Event ID,Task Category\nInformation,2026-04-25 10:00:00,sursa,4624,Logon\n");
        Assert.Equal((1, null), (read.Rows, read.Record));
        Assert.True(custody.Verify());

        // the record cannot be written: the import goes on and says it
        var lost = await Import("altul.csv", "gama,delta\n1,2\n", received: false);
        Assert.Equal((2, null), (lost.Errors.Count, lost.Record));
        Assert.Contains("lanțul de custodie spune numai că fișierul a fost primit", lost.Errors[1]);
    }

    // ───────────── the window is closed, the power goes ─────────────

    [Fact]
    public void An_import_that_was_cut_is_known_to_every_later_start_until_the_data_is_replaced()
    {
        var db = Start();
        Assert.Null(db.Origin);
        db.ClearDatabase();
        Call("KeepOrigin", "", ImportRun.NotEnded(""));
        Call("KeepOrigin", "", ImportRun.NotEnded(Path.Combine("probe", "Security.evtx")));
        db.SaveEvents(Enumerable.Range(1, 2000).Select(i => new ParsedEvent { EventId = i, Message = "m" }));
        // the process ends here; nothing else is written

        for (int start = 0; start < 2; start++)
        {
            db = Start();
            Call("SayWhereTheStoredRowsComeFrom");
            Assert.StartsWith(MainViewModel.NoCaseSourceLine + " Ultimul import nu s-a terminat", _vm.WorkspaceSourceLine);
            Assert.Contains("în timpul citirii fișierului „Security.evtx”; din el și din fișierele care îi urmau lipsesc rânduri.", _vm.WorkspaceSourceLine);
            var report = MainViewModel.SessionScopeLines(_vm.WorkspaceSourceLine, "", 2000, 0, 0, default, default);
            Assert.StartsWith("Sursa datelor: baza de lucru locală", report[0]);
            Assert.StartsWith("Ultimul import nu s-a terminat", report[1]);
            Assert.StartsWith("Ultimul import nu s-a terminat", (string)Call("MissingRows")!);   // said in the exported tables too
            Assert.Equal(2000, db.GetEventsCount(null!, null!, null!));
            Assert.False(db.OlderVersionReplacedTheData());                // what is kept beside the rows is no sign of an older version
        }

        // the next import ends: nothing is missing any more, now and at the next start
        db.ClearDatabase();
        Assert.Null(db.Origin);
        Call("KeepOrigin", "", "");
        db = Start();
        Call("SayWhereTheStoredRowsComeFrom");
        Assert.Equal(MainViewModel.NoCaseSourceLine, _vm.WorkspaceSourceLine);
    }

    [Fact]
    public void A_database_made_before_this_was_kept_takes_it_without_losing_a_row()
    {
        var db = Start();
        db.ClearDatabase();
        db.SaveEvents([new ParsedEvent { EventId = 4624, Message = "m" }]);
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(_dir, "LogAnalyzer.db")};Pooling=False"))
        {
            connection.Open();
            foreach (var sql in new[] { $"PRAGMA key = \"x'{Convert.ToHexString(Key).ToLowerInvariant()}'\"", "DROP TABLE DataOrigin; UPDATE OlderTables SET SchemaVersion = (SELECT schema_version FROM pragma_schema_version)" })
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                command.ExecuteNonQuery();
            }
        }
        db = Start();
        Assert.Null(db.Origin);
        Call("SayWhereTheStoredRowsComeFrom");
        Assert.Equal(MainViewModel.NoCaseSourceLine, _vm.WorkspaceSourceLine);
        db.KeepOrigin(new DataOrigin("CASE-1", "lipsesc rânduri"));
        db = Start();
        Assert.Equal(new DataOrigin("CASE-1", "lipsesc rânduri"), db.Origin);
        Assert.Equal(1, db.GetEventsCount(null!, null!, null!));
        Assert.False(db.OlderVersionReplacedTheData());
    }

    [Fact]
    public void Rows_left_from_a_case_are_not_told_as_loaded_files_at_the_next_start()
    {
        var db = Start();
        db.ClearDatabase();
        db.KeepOrigin(new DataOrigin("CASE-7", ""));
        db = Start();
        Call("SayWhereTheStoredRowsComeFrom");
        Assert.StartsWith("Paginile avansate arată cazul CASE-7 așa cum a rămas în baza de lucru", _vm.WorkspaceSourceLine);
        Assert.Contains("cazul nu este deschis acum", _vm.WorkspaceSourceLine);
        Assert.Null(MainViewModel.MissingFromImport(_vm.WorkspaceSourceLine));
        Assert.StartsWith("Sursa datelor: cazul CASE-7 așa cum a rămas", MainViewModel.SessionScopeLines(_vm.WorkspaceSourceLine, "", 1, 0, 0, default, default)[0]);
        Assert.Equal("", Call("MissingRows"));                              // the whole case is there

        // the window was closed while the case was taken into the pages: the page and every file made of these rows say it
        db.KeepOrigin(new DataOrigin("CASE-7", MainViewModel.CaseNotWhole));
        Start();
        Call("SayWhereTheStoredRowsComeFrom");
        Assert.EndsWith(MainViewModel.CaseNotWhole, _vm.WorkspaceSourceLine);
        Assert.Equal("Datele sunt din cazul CASE-7. Încărcarea lui în paginile avansate nu s-a terminat, deci lipsesc rânduri; cazul însuși nu este atins.", Call("MissingRows"));
    }

    [Fact]
    public void An_emptied_working_database_leaves_no_file_of_the_session_in_the_reports()
    {
        Start();
        const string hashes = "[SHA-256] ab  |  Security.evtx (10 bytes)\n";
        Set("_currentSessionHashes", hashes);
        Set("_workspaceSourceLine", MainViewModel.ImportSourceLine("Un fișier nu a putut fi citit până la capăt: Security.evtx."));
        Assert.Equal(hashes, Call("ReportHashes"));
        Call("PagesShowLoadedFiles");
        Assert.Equal(("", MainViewModel.NoCaseSourceLine), ((string)Call("ReportHashes")!, _vm.WorkspaceSourceLine));
        var report = MainViewModel.SessionScopeLines(_vm.WorkspaceSourceLine, (string)Call("ReportHashes")!, 0, 0, 0, default, default);
        Assert.DoesNotContain(report, line => line.Contains("Security.evtx"));

        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.Settings.cs"));
        var body = code[code.IndexOf("public async Task<string> EmptyWorkingDatabaseAsync()", StringComparison.Ordinal)..];
        Assert.True(body.IndexOf("await Task.Run(_databaseService.ClearDatabase);", StringComparison.Ordinal) is var emptied and > 0
            && body.IndexOf("PagesShowLoadedFiles();", StringComparison.Ordinal) is var said && said > emptied && said < body.IndexOf("ReloadEvtxFromDb();", StringComparison.Ordinal));
    }

    [Fact]
    public void The_import_is_marked_before_its_first_row_and_unmarked_after_the_last()
    {
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.cs"));
        int start = code.IndexOf("private async Task ProcessFilesCoreAsync(", StringComparison.Ordinal);
        int At(string text) => code.IndexOf(text, start, StringComparison.Ordinal) is > 0 and var i ? i : throw new Xunit.Sdk.XunitException(text + " is not there");
        int emptied = At("_databaseService.ClearDatabase();"), marked = At("KeepOrigin(\"\", ImportRun.NotEnded(\"\"));"), first = At("IngestEvtxFile(file, importErrors, run: run);"),
            last = At("await IngestCsvFileAsync(file, importErrors, run);"), ended = At("KeepOrigin(\"\", missing);"), rules = At("LoadingStepTitle = StepRules;");
        Assert.True(emptied < marked && marked < first && first < last && last < ended && ended < rules);
        var workspace = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.CaseWorkspace.cs"));
        Assert.True(workspace.IndexOf("KeepOrigin(ws.Info.CaseId, CaseNotWhole);", StringComparison.Ordinal) is var begun and > 0 && begun < workspace.IndexOf("KeepOrigin(ws.Info.CaseId, notWhole == 0 ? \"\" :", StringComparison.Ordinal));
    }

    [Fact]
    public void Closing_the_window_asks_only_while_something_runs_and_staying_is_the_usual_answer()
    {
        Assert.Null(MainViewModel.LostByClosing(false, false, false, false));
        Assert.Contains("va lipsi din pagini și din rapoarte", MainViewModel.LostByClosing(import: true, true, true, true));
        Assert.StartsWith("Controlul stației nu s-a terminat", MainViewModel.LostByClosing(false, control: true, false, false));
        Assert.StartsWith("Colectarea sau analiza cazului nu s-a terminat", MainViewModel.LostByClosing(false, false, collection: true, false));
        Assert.StartsWith("Colectarea datelor nu s-a terminat", MainViewModel.LostByClosing(false, false, false, script: true));

        var window = System.Xml.Linq.XDocument.Load(Path.Combine(AppSource.Dir(), "Views", "CloseQuestionWindow.xaml"));
        var buttons = window.Descendants().Where(e => e.Name.LocalName == "Button").ToDictionary(b => (string)b.Attribute("Content")!);
        Assert.Equal(["Nu închide", "Închide programul"], buttons.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(("True", "True"), ((string?)buttons["Nu închide"].Attribute("IsDefault"), (string?)buttons["Nu închide"].Attribute("IsCancel")));
        Assert.Null(buttons["Închide programul"].Attribute("IsDefault"));
        // a question inside the event would also be asked when the application itself ends, where the answer does not count, and would keep a locked station from closing it
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "MainWindow.xaml.cs"));
        var body = code[code.IndexOf("private void AskBeforeLosingWork(", StringComparison.Ordinal)..];
        Assert.True(body.IndexOf("Dispatcher.BeginInvoke(", StringComparison.Ordinal) is var posted and > 0 && posted < body.IndexOf("CloseQuestionWindow.Ask(", StringComparison.Ordinal));
        Assert.Contains("Closing += (_, e) => AskBeforeLosingWork(viewModel, e);", code);
    }

    // ───────────── a case is open, a file is there twice ─────────────

    [Fact]
    public void The_sentences_about_an_import_over_an_open_case_agree()
    {
        var line = MainViewModel.ImportSourceLine("lipsește ceva.", "CASE-1");
        Assert.Equal("Paginile avansate arată fișierele încărcate cu „Încarcă jurnale Windows”, nu cazul CASE-1, care rămâne deschis în „Investigație completă”. lipsește ceva.", line);
        Assert.Equal("lipsește ceva.", MainViewModel.MissingFromImport(line));
        Assert.Equal("", MainViewModel.MissingFromImport(MainViewModel.ImportSourceLine("", "CASE-1")));
        Assert.Equal("h", MainViewModel.HashesForReport(line, "h"));       // the report is that of the files, not of the case

        Start();
        Set("_statusMessage", "");
        Set("_folderProblem", "x");
        var asked = new List<string>();
        _vm.Ask = (question, _) => { asked.Add(question); return false; };
        Assert.True((bool)Call("MayReplaceTheCase")!);                     // no case in the pages: nothing to ask
        Assert.Empty(asked);
        Set("_workspaceCaseId", "CASE-1");
        Assert.False((bool)Call("MayReplaceTheCase")!);
        Assert.Contains("După încărcare vor arăta numai fișierele alese, nu cazul.", Assert.Single(asked));
        Assert.Contains("Cazul rămâne deschis și neschimbat", asked[0]);
        Assert.Equal("Nu s-a încărcat nimic: paginile avansate arată în continuare cazul CASE-1.", _vm.StatusMessage);
        Assert.Equal("", typeof(MainViewModel).GetField("_folderProblem", Hidden)!.GetValue(_vm));
        _vm.Ask = (_, _) => true;
        Assert.True((bool)Call("MayReplaceTheCase")!);
    }

    [Fact]
    public void A_file_given_twice_is_read_once_and_said()
    {
        var run = Run();
        Assert.Null(run.CopyOf(Path.Combine("a", "Security.evtx"), "AA", 10));
        Assert.Null(run.CopyOf(Path.Combine("a", "System.evtx"), "BB", 10));
        Assert.Equal("", run.Copies);
        Assert.Equal("Security.evtx", run.CopyOf(Path.Combine("a", "Security - Copy.evtx"), "aa", 10));
        Assert.Equal("Un fișier a fost primit de două ori și citit o singură dată (același SHA-256): „Security - Copy.evtx” este copia lui „Security.evtx”.", run.Copies);
        Assert.Equal(Path.Combine("a", "System.evtx"), run.CopyOf(Path.Combine("b", "System.evtx"), "BB", 10));   // the same name: the folders tell them apart
        Assert.StartsWith("2 fișiere sunt copii ale altora", run.Copies);
        Assert.Null(run.CopyOf("note.log", "AA", 10));                     // this kind is not read, so nothing can be there twice
        Assert.Null(run.CopyOf("jurnal.csv", "AA", 10));                   // read in another way
        Assert.Null(run.CopyOf("gol.evtx", "CC", 0));
        Assert.Null(run.CopyOf("gol2.evtx", "CC", 0));
        Assert.Equal("", run.Partial(5, 0));                               // nothing is missing
    }

    [Fact]
    public void Files_that_were_refused_or_gave_no_row_are_named()
    {
        var run = Run();
        run.Refuses(Path.Combine("a", "blocat.evtx"));
        run.GaveNothing("gol.csv");
        Assert.Equal("Un fișier a fost respins și nu a fost citit: blocat.evtx. Într-un fișier nu s-a recunoscut niciun rând, deci nimic din el nu este în pagini: gol.csv. "
            + "Paginile, alertele și rapoartele arată numai ce s-a citit: 1 eveniment și 0 artefacte de registru.", run.Partial(1, 0));
    }

    [Fact]
    public void The_window_of_the_import_and_its_result_are_told_in_plain_words()
    {
        foreach (var step in new[] { MainViewModel.StepFiles, MainViewModel.StepRead, MainViewModel.StepRules, MainViewModel.StepPages })
        {
            Assert.StartsWith("Pasul ", step);
            Assert.DoesNotMatch("Ingestie|Sigma|MITRE|Dashboard|&", step);
        }
        Assert.Equal("Analiza fișierelor încărcate s-a terminat: scorul lor de risc este 5 din 100. În datele încărcate nu s-au găsit alerte, atacuri asupra parolelor de domeniu, folosiri suspecte ale programelor din Windows sau șiruri suspecte de evenimente.",
            MainViewModel.AnalysisLine(5, 0, 0, 0, 0));
        Assert.Equal("Analiza fișierelor încărcate s-a terminat: scorul lor de risc este 60 din 100. S-au găsit: 3 alerte; 1 semn de atac asupra parolelor de domeniu (Kerberos); 20 de folosiri suspecte ale unor programe din Windows; 2 șiruri suspecte de evenimente.",
            MainViewModel.AnalysisLine(60, 3, 1, 20, 2));
        var code = File.ReadAllText(Path.Combine(AppSource.Dir(), "ViewModels", "MainViewModel.cs"));
        Assert.DoesNotContain("Ingestie", code);
        Assert.DoesNotContain("LOLBAS |", code);
    }

    private sealed class Log : IEventParser
    {
        public int Events { get; set; }
        public Action<int> At { get; set; } = _ => { };
        public IEnumerable<ParsedEvent> ParseEvtxFile(string filePath)
        {
            for (int i = 1; i <= Events; i++) { At(i); yield return new ParsedEvent { EventId = i, ProviderName = "Proba", Message = "m" + i, Level = "Information", MachineName = "LAB-PC" }; }
        }
    }

    /// <summary>A database whose disk is full.</summary>
    private sealed class Full : IDatabaseService
    {
        private static IOException No() => new("nu mai este loc pe discul bazei");
        public void SaveEvents(IEnumerable<ParsedEvent> events) => throw No();
        public void SaveTimeline(IEnumerable<TimelineItem> timelineItems) => throw No();
        public void SaveRegistryArtifacts(IEnumerable<RegistryArtifact> artifacts) => throw No();
        public IEnumerable<ParsedEvent> GetEvents(int limit, int offset, string search, string profileName, List<int> targetEventIds) => throw No();
        public int GetEventsCount(string search, string profileName, List<int> targetEventIds) => throw No();
        public IEnumerable<RegistryArtifact> GetRegistryArtifacts(int limit, int offset, string search) => throw No();
        public int GetRegistryArtifactsCount(string search) => throw No();
        public IEnumerable<TimelineItem> GetTimeline(int limit, int offset, string search) => throw No();
        public int GetTimelineCount(string search) => throw No();
        public int GetUniqueHostsCount() => throw No();
        public void InitializeDatabase() { }
        public string? WhyUnreadable(Exception error) => null;
        public void SetAsideUnreadable() { }
        public void ClearDatabase() { }
    }
}
