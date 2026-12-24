using System.Diagnostics;
using System.IO;
using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Infrastructure;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Tester T11-1: with an alert about hundreds of failed logons on the pages, „autentificare esuata” answered with one calming finding, „jurnal golit” with nothing and „stergere” without one
/// event, because the whole text was looked for as it was typed and only in the English text of the events. Over a real working database and the real rules.
/// </summary>
[Collection(HashSetsTests.Serial)]     // one test measures time
public sealed class WordSearchTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-words-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime At = new(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        if (!Directory.Exists(_dir)) return;
        foreach (var file in Directory.EnumerateFiles(_dir)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private DatabaseService Database(IEnumerable<ParsedEvent>? events = null)
    {
        var db = new DatabaseService(_dir, [.. Enumerable.Range(1, 32).Select(i => (byte)i)]);
        db.InitializeDatabase();
        if (events is not null) db.SaveEvents(events);
        return db;
    }

    private static ParsedEvent Security(int id, int minute, string message, params (string Name, string Value)[] fields) => new()
    {
        EventId = id, TimeCreated = At.AddMinutes(minute), Level = "Information", ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", Message = message,
        XmlData = $"<Event><System><EventID>{id}</EventID></System><EventData>{string.Concat(fields.Select(f => $"<Data Name='{f.Name}'>{f.Value}</Data>"))}</EventData></Event>",
    };

    private static ParsedEvent Refused(int minute, string subStatus = "0xc000006a") => Security(4625, minute, "An account failed to log on.\r\n\r\nSubject:\r\n\tLogon ID:\t\t0x0",
        ("TargetUserName", "operator.demo"), ("TargetDomainName", "LAB"), ("LogonType", "3"), ("IpAddress", "192.0.2.10"), ("SubStatus", subStatus));

    private static List<ParsedEvent> Log() =>
    [
        .. Enumerable.Range(0, 40).Select(i => Refused(i)),
        Refused(41, "0xc0000064"),
        Security(4624, 50, "An account was successfully logged on.", ("TargetUserName", "operator.demo"), ("TargetDomainName", "LAB"), ("LogonType", "2")),
        Security(4663, 60, "An attempt was made to access an object.", ("SubjectUserName", "operator.demo"), ("SubjectLogonId", "0x1"), ("ObjectType", "File"), ("ObjectName", @"C:\Contracte\contract.docx"), ("HandleId", "0x9"), ("AccessList", "%%1537"), ("AccessMask", "0x10000")),
        // refused, and it has a „Logon ID”: no logon
        Security(4656, 61, "A handle to an object was requested.\r\nSubject:\r\n\tLogon ID:\t\t0x1\r\nResult: refuzat, failure", ("SubjectUserName", "operator.demo"), ("SubjectLogonId", "0x1"), ("ObjectType", "File"), ("ObjectName", @"C:\Contracte\alt.docx"), ("HandleId", "0xa"), ("AccessMask", "0x1")),
        new ParsedEvent { EventId = 1102, TimeCreated = At.AddMinutes(70), Level = "Information", ProviderName = "Microsoft-Windows-Eventlog", MachineName = "LAB-PC", Message = "The audit log was cleared.", XmlData = "<Event><System><EventID>1102</EventID></System></Event>" },
        new ParsedEvent { EventId = 104, TimeCreated = At.AddMinutes(71), Level = "Information", ProviderName = "Microsoft-Windows-Eventlog", MachineName = "LAB-PC", Message = "The System log file was cleared.", XmlData = "<Event><System><EventID>104</EventID></System></Event>" },
        new ParsedEvent { EventId = 7036, TimeCreated = At.AddMinutes(80), Level = "Information", ProviderName = "Service Control Manager", MachineName = "LAB-PC", Message = "The Print Spooler service entered the running state." },
    ];

    private static SearchAnswer Search(DatabaseService db, string text, IReadOnlyList<DetectedIssue>? alerts = null, InvestigationResult? open = null) =>
        GlobalSearch.Find(new SearchSource(text, open, alerts ?? [], [], () => []), db, CancellationToken.None);

    private static List<int> Events(SearchAnswer answer) =>
        [.. answer.Groups.Where(g => g.Title.StartsWith("Evenimente din jurnalele Windows", StringComparison.Ordinal)).SelectMany(g => g.Hits).Select(h => h.Target).OfType<ParsedEvent>().Select(e => e.EventId).Distinct().Order()];

    [Fact]
    public void What_a_client_types_finds_the_alerts_first_and_the_events_by_the_line_the_table_shows()
    {
        var log = Log();
        var db = Database(log);
        var alerts = new AnalysisEngine().AnalyzeEvents(log).ToList();
        foreach (var a in alerts) output.WriteLine($"{a.Severity} | {a.Title}");
        using var kit = new GapsTestKit();
        var calm = new InvestigationResult { Case = kit.Case(kit.File("a.bin", "alpha")) };
        calm.Findings.Add(new Finding { FindingId = "F-0001", RuleId = "R", Title = "Conectări refuzate la un cont", Description = "O autentificare eșuată apare și când cineva greșește parola.", Severity = Dfir.Model.Severity.Info, Classification = Classification.Candidate });

        foreach (var (text, events) in new (string, int[])[] { ("autentificare esuata", [4625]), ("Autentificări eșuate", [4625]), ("jurnal golit", [104, 1102]), ("golirea jurnalului", [104, 1102]), ("stergere", [4663]), ("parola gresita", [4625]) })
        {
            var answer = Search(db, text, alerts, calm);
            output.WriteLine($"--- {text}: {string.Join(" | ", answer.Groups.Select(g => g.Title))}\n    {answer.Note}");
            foreach (var hit in answer.Groups.SelectMany(g => g.Hits.Take(2))) output.WriteLine("    " + hit);
            Assert.Equal(events, Events(answer));
        }
        var logons = Search(db, "autentificare esuata", alerts, calm);
        Assert.StartsWith("Alerte: ", logons.Groups[0].Title);                                      // never the calming sentence alone, nor first
        Assert.StartsWith("Constatările cazului deschis: 1", logons.Groups[1].Title);
        Assert.StartsWith("Evenimente din jurnalele Windows: 41", logons.Groups[2].Title);
        Assert.StartsWith("Alerte: ", Search(db, "jurnal golit", alerts, calm).Groups[0].Title);
        Assert.StartsWith("Evenimente din jurnalele Windows: 40", Search(db, "parola gresita", [], null).Groups[0].Title);   // the one for an account that does not exist is no wrong password
        var ranks = logons.Groups[0].Hits.Select(h => ((DetectedIssue)h.Target!).SeverityRank).ToList();
        Assert.Equal(ranks.OrderDescending(), ranks);
    }

    [Fact]
    public void Every_word_has_to_be_there_wherever_it_stands_and_the_words_between_them_do_not_count()
    {
        var db = Database([.. Log(), Security(4663, 90, "An attempt was made to access an object.", ("SubjectUserName", "ion.popescu"), ("ObjectType", "File"), ("ObjectName", @"E:\poze\vara.jpg"), ("AccessList", "%%1537"), ("AccessMask", "0x10000"))]);
        Assert.Equal([4663], Events(Search(db, "stergere contract.docx")));
        Assert.Empty(Search(db, "stergere contract.docx spooler").Groups);
        var answer = Search(db, "stergere de pe LAB-PC");
        Assert.Contains("S-a căutat ce are toate cuvintele: „stergere”, „LAB-PC”.", answer.Note);
        Assert.StartsWith("Evenimente din jurnalele Windows: 2", Assert.Single(answer.Groups).Title);
        Assert.Single(Search(db, "4625 operator.demo 0xc0000064").Groups);                            // a number, a name and a field
        Assert.Empty(Search(db, "\"log account\"").Groups);                                          // between quotes: as it is written
        Assert.Single(Search(db, "„account failed”").Groups);
    }

    [Fact]
    public void A_stick_is_found_in_the_case_in_the_registry_and_in_the_timeline()
    {
        var db = Database();
        db.SaveRegistryArtifacts([new() { Category = "Dispozitiv", KeyPath = @"SYSTEM\ControlSet001\Enum\USBSTOR\Disk&Ven_Demo", ValueName = "FriendlyName", ValueData = "Demo Disk", HiveType = "SYSTEM" }]);
        using var kit = new GapsTestKit();
        var open = new InvestigationResult { Case = kit.Case(kit.File("a.bin", "alpha")) };
        open.Timeline.Add(new TimelineEvent { Time = Timestamp.Unknown(), Source = "USB", EvidenceId = "EV-1", Summary = "USB Demo Disk (AA0099): prima instalare" });
        var titles = Search(db, "stick", null, open).Groups.Select(g => g.Title).ToList();
        Assert.Equal(["Stick-uri și discuri USB din caz: 1", "Artefacte de registru: 1", "Cronologia cazului deschis: 1"], titles);
    }

    [Fact]
    public void A_name_a_path_or_a_number_has_no_other_forms()
    {
        foreach (var text in new[] { "usbstor", "parola123", "copy.exe", "whoami" }) Assert.Equal([text], Assert.Single(GlobalSearch.WordsOf(text).Words).All);
        Assert.Contains("refuz", GlobalSearch.WordsOf("eșuate").Words[0].All);
        Assert.Equal("de", Assert.Single(GlobalSearch.WordsOf("de").Words).Typed);                    // alone it is what was asked
    }

    [Fact]
    public void The_pages_of_what_was_found_are_the_same_rows_as_the_count_in_every_order()
    {
        IWordSearch db = Database(Log());
        var words = GlobalSearch.WordsOf("autentificare esuata");
        Assert.Equal(41, db.GetEventsCount(words, "", null, default));
        Assert.Equal(41, db.GetEvents(words, EventOrder.NewestFirst, 100, 0, "", null, default).Count);
        var oldest = db.GetEvents(words, new EventOrder(EventColumn.Time, false), 10, 0, "", null, default);
        Assert.Equal(At, oldest[0].TimeCreated.ToUniversalTime());
        // the filters of the page work together with the words
        Assert.Equal(0, db.GetEventsCount(words, "[FILTER:LEVELS:Critical]", null, default));
        Assert.Equal(41, db.GetEventsCount(words, "[FILTER:LEVELS:Info;EVENTIDS:4625]", null, default));
        Assert.Equal(0, db.GetEventsCount(words, "", [4624], default));
        Assert.Equal(1, db.GetEventsCount(words, "0xc0000064", null, default));
    }

    /// <summary>The largest log the application is meant for, in the worst case: words that are in no event, so the line of every event is made. Nothing is left out, so nothing has to be said.</summary>
    [Fact]
    public void All_150000_events_are_searched_by_words_and_by_their_line_in_a_few_seconds()
    {
        const int count = 150_000;
        var db = Database();
        for (var part = 0; part < 10; part++)
            db.SaveEvents(Enumerable.Range(part * count / 10, count / 10).Select(i => i % 5000 == 0 ? Refused(i / 60) : new ParsedEvent
            {
                EventId = 4688, TimeCreated = At.AddSeconds(i), Level = "Information", ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC-" + i % 40,
                Message = $"A new process has been created. Creator Subject: Account Name: user{i % 60} Logon ID: 0x{i * 7919L:x} Process Command Line: C:\\Windows\\System32\\cmd.exe /c {i}",
                XmlData = $"<Event><System><EventID>4688</EventID><EventRecordID>{i}</EventRecordID></System><EventData><Data Name='SubjectUserName'>user{i % 60}</Data><Data Name='SubjectLogonId'>0x{i * 7919L:x}</Data>"
                    + $"<Data Name='NewProcessName'>C:\\Windows\\System32\\cmd.exe</Data><Data Name='CommandLine'>&quot;C:\\Windows\\System32\\cmd.exe&quot; /c {i}</Data><Data Name='ParentProcessName'>C:\\Windows\\explorer.exe</Data></EventData></Event>",
            }));
        Search(db, "nimic");      // the heads of the blocks are read once
        foreach (var text in new[] { "autentificare esuata", "parola gresita", "jurnal golit stick", "stergere" })
        {
            var watch = Stopwatch.StartNew();
            var answer = Search(db, text);
            output.WriteLine($"{text}: {watch.Elapsed.TotalSeconds:0.00} s; {string.Join(" | ", answer.Groups.Select(g => g.Title))}");
            Assert.Equal(text is "autentificare esuata" or "parola gresita" ? 1 : 0, answer.Groups.Count);
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20), $"{text}: {watch.Elapsed}");      // the machine of the tests is shared; the measured time is above
        }
    }
}
