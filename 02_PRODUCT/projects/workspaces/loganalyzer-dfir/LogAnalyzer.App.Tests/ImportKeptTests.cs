using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A wrong or damaged file empties nothing, and a table read only in part says so on the pages, in the reports and in the window at the end.</summary>
public sealed class ImportKeptTests : IDisposable
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Head = "Level,Date and Time,Source,Event ID,Task Category\n";
    private const string Good = "Information,2026-04-25 10:00:00,sursa,4624,Logon\n";
    private readonly string _dir = Directory.CreateTempSubdirectory("la-kept-").FullName;
    private readonly MainViewModel _vm = (MainViewModel)RuntimeHelpers.GetUninitializedObject(typeof(MainViewModel));
    private readonly DatabaseService _db;
    private readonly List<string> _asked = [];
    private bool _answer;
    private readonly List<string> _told = [];

    public ImportKeptTests()
    {
        _db = new DatabaseService(_dir, [.. Enumerable.Range(1, 32).Select(i => (byte)i)]);
        _db.InitializeDatabase();
        Set("_databaseService", _db);
        Set("_auditService", new AuditLogService(Path.Combine(_dir, "jurnal")));
        Set("_triageCsvParser", new LogAnalyzer.Infrastructure.Parsers.TriageCsvParser());
        Set("_evidenceIntake", new LogAnalyzer.UI.Services.EvidenceIntakeService(new LogAnalyzer.UI.Services.SecurePathService(),
            new LogAnalyzer.UI.Services.ChainOfCustodyService(Path.Combine(_dir, "custodie.ndjson"))));
        Set("_workspaceCaseId", "");
        Set("_statusMessage", "");
        Set("_folderProblem", "");
        // three files were received and something was read from one: the question names that one only
        Set("_currentSessionHashes", "[SHA-256] ab  |  Security.evtx (10 bytes)\n[SHA-256] cd  |  gol.csv (0 bytes)\n[SHA-256] ef  |  SAM (9 bytes)\n");
        Set("_filesRead", new[] { "Security.evtx" });
        _vm.ImportTold = (text, _) => _told.Add(text);
        _vm.Ask = (question, _) => { _asked.Add(question); return _answer; };
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private void Set(string field, object value) => (typeof(MainViewModel).GetField(field, Hidden) ?? throw new MissingFieldException(field)).SetValue(_vm, value);
    private T Call<T>(string method, params object?[] arguments) => (T)typeof(MainViewModel).GetMethod(method, Hidden)!.Invoke(_vm, arguments)!;

    private string Csv(string name, string content)
    {
        var file = Path.Combine(_dir, name);
        File.WriteAllText(file, content);
        return file;
    }

    [Fact]
    public async Task A_file_that_cannot_be_read_empties_nothing_and_a_readable_one_is_asked_about()
    {
        _db.SaveEvents(Enumerable.Range(1, 120).Select(i => new ParsedEvent { EventId = i, Message = "m" }));
        var wrong = Csv("necunoscut.csv", "alfa,beta\n1,2\n");
        var headerOnly = Csv("gol.csv", Head);

        Assert.False(await Call<Task<bool>>("MayReplaceWhatIsLoadedAsync", new object[] { new[] { wrong, headerOnly, Csv("nota.txt", "x") } }));
        Assert.Empty(_asked);
        Assert.Equal(MainViewModel.NothingLoadedKept, _vm.StatusMessage);
        Assert.Contains("necunoscut.csv (CSV): nu recunosc coloanele", Assert.Single(_told));
        Assert.Equal(120, _db.GetEventsCount(null!, null!, null!));
        Assert.False(_vm.IsLoading);

        var good = new[] { wrong, Csv("bun.csv", Head + Good) };
        Assert.False(await Call<Task<bool>>("MayReplaceWhatIsLoadedAsync", new object[] { good }));
        Assert.StartsWith("Paginile arată acum 120 de evenimente din Security.evtx. După încărcare vor arăta numai fișierele alese.", Assert.Single(_asked));
        _answer = true;
        Assert.True(await Call<Task<bool>>("MayReplaceWhatIsLoadedAsync", new object[] { good }));
        Assert.Equal(120, _db.GetEventsCount(null!, null!, null!));
    }

    [Fact]
    public async Task With_nothing_loaded_nothing_is_asked()
    {
        Assert.True(await Call<Task<bool>>("MayReplaceWhatIsLoadedAsync", new object[] { new[] { Csv("necunoscut.csv", "alfa,beta\n1,2\n") } }));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task A_table_read_in_part_is_named_with_both_numbers_until_other_data_is_loaded()
    {
        var run = new ImportRun((_, _) => { });
        var errors = new List<string>();
        Assert.Equal(2, await Call<Task<int>>("IngestCsvFileAsync", Csv("x.csv", Head + Good + "taiat,1\n" + Good), errors, run));
        var partial = run.Partial(2, 0);
        Assert.StartsWith("Un fișier a fost citit numai în parte: din „x.csv” s-au citit 2 rânduri, 1 rând a fost lăsat deoparte.", partial);

        var line = MainViewModel.ImportSourceLine(partial, "", run.Named([Path.Combine(_dir, "nota.txt")]));
        Assert.Contains("Încărcate: x.csv. 1 fișier de alt tip NU a fost citit de acest import (.txt).", line);
        Assert.Equal(partial, MainViewModel.MissingFromImport(line));
        Assert.Equal("", MainViewModel.MissingFromImport(MainViewModel.ImportSourceLine("", "", run.Named([]))));
        Assert.Equal("", MainViewModel.MissingFromImport(MainViewModel.ImportSourceLine("", "CASE-1", run.Named([]))));
        // the file has no time zone: said with its name
        Assert.StartsWith("x.csv: Fișierul nu spune fusul orar; ora ", Assert.Single(run.Notes));
    }

    /// <summary>T11-6: rows of a table without times got the time at which the file was written and stood in the timeline and as „Ultimul eveniment”.</summary>
    [Fact]
    public async Task A_row_of_a_table_without_times_has_no_time_and_is_not_in_the_timeline()
    {
        var run = new ImportRun((_, _) => { });
        var errors = new List<string>();
        Assert.Equal(1, await Call<Task<int>>("IngestCsvFileAsync", Csv("istoric_usb.csv", "Device,SerialNumber,FriendlyName\nDisk&Ven_Demo,AA0099,Demo Disk\n"), errors, run));
        Assert.Equal(1, await Call<Task<int>>("IngestCsvFileAsync", Csv("x.csv", Head + Good), errors, run));
        Assert.Empty(errors);
        Assert.Equal(["istoric_usb.csv", "x.csv"], run.LoadedFiles);
        var rows = _db.GetEvents(10, 0, null!, null!, null!).ToList();
        Assert.Equal(2, rows.Count);                                   // counted and shown, after the ones with a time
        Assert.NotEqual(default, rows[0].TimeCreated);
        Assert.Equal((20110, default(DateTime)), (rows[1].EventId, rows[1].TimeCreated));
        Assert.EndsWith("Fără oră în fișier: rândul nu apare în cronologie.", rows[1].OfficialDescription);
        Assert.Equal(1, _db.GetTimelineCount(null!));
        Assert.Contains(run.Notes, n => n.StartsWith("istoric_usb.csv: Tabelul nu are o coloană cu ora", StringComparison.Ordinal));
    }

    [Fact]
    public void The_window_at_the_end_stays_short_and_names_the_tables_once()
    {
        var problems = Enumerable.Range(1, 30).Select(i => $"f{i}.csv (CSV): nu recunosc coloanele. Găsite: {new string('a', 400)}. "
            + "Din acest fișier nu este nimic în pagini.").ToList();
        var said = MainViewModel.ImportReportText(problems, ["x.csv: notă"]);
        Assert.Contains("f8.csv", said);
        Assert.DoesNotContain("f9.csv", said);
        Assert.Contains("și încă 22.", said);
        Assert.Contains("x.csv: notă", said);
        Assert.Equal(1, said.Split("Tabelele CSV recunoscute: ").Length - 1);
        Assert.Contains("Tabelele CSV recunoscute: " + LogAnalyzer.Infrastructure.Parsers.CsvImportReport.KnownTableNames + ".", said);
        Assert.Contains("servicii", LogAnalyzer.Infrastructure.Parsers.CsvImportReport.KnownTableNames);
        Assert.DoesNotContain("Tabelele CSV recunoscute", MainViewModel.ImportReportText(["a.csv (CSV): fișierul are numai antetul, niciun rând"], []));
        Assert.DoesNotContain("EVTX", said);
        Assert.True(said.Length < 2600, said.Length.ToString());
    }

    [Fact]
    public void The_percentage_moves_by_the_bytes_of_a_table()
    {
        var file = Csv("mare.csv", "a,b\n" + string.Concat(Enumerable.Repeat("1,\"doua\nrânduri\"\n", 1000)));
        var bytes = ImportRun.BytesPerRow(file);
        Assert.InRange(bytes, 15, 20);
        var (now, shown) = (TimeSpan.Zero, new List<double>());
        var run = new ImportRun((percent, _) => shown.Add(percent), () => now);
        run.Reads([file]);
        run.Opens(file);
        now = TimeSpan.FromSeconds(1);
        run.EndsHere(500, bytesPerRow: bytes);
        Assert.InRange(shown[^1], 35, 40);
    }
}
