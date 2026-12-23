using System.IO;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>R19C-2 and T14-6: the plural and the other forms of the words the event tables are written with answered „Nimic găsit”.</summary>
public sealed class SearchFormsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-forms-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (!Directory.Exists(_dir)) return;
        foreach (var file in Directory.EnumerateFiles(_dir)) File.SetAttributes(file, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private const string Removed = "%%8448, %%8450";

    private static ParsedEvent E(int id, params (string Name, string Value)[] fields) => new()
    {
        EventId = id, TimeCreated = new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc).AddSeconds(id), Level = "Information", ProviderName = "Microsoft-Windows-Security-Auditing", MachineName = "LAB-PC", Message = "-",
        XmlData = $"<Event><System><EventID>{id}</EventID></System><EventData>{string.Concat(fields.Select(f => $"<Data Name='{f.Name}'>{f.Value}</Data>"))}</EventData></Event>",
    };

    private static (string, string)[] Who(params (string, string)[] more) => [("SubjectUserName", "ana"), ("TargetUserName", "nou"), .. more];
    private static ParsedEvent File_(int id, string mask) => E(id, Who(("ObjectType", "File"), ("ObjectName", @"D:\a.docx"), ("AccessMask", mask), ("ShareName", "s"), ("RelativeTargetName", "a")));

    private DatabaseService Database(params ParsedEvent[] events)
    {
        var db = new DatabaseService(_dir, [.. Enumerable.Range(1, 32).Select(i => (byte)i)]);
        db.InitializeDatabase();
        db.SaveEvents(events);
        return db;
    }

    private static SearchAnswer Search(DatabaseService db, string text) => GlobalSearch.Find(new SearchSource(text, null, [], [], () => []), db, CancellationToken.None);

    private static List<int> Found(DatabaseService db, string text)
    {
        var (rows, filter) = SearchedRows.Of(db, text);
        return [.. rows.GetEvents(100, 0, filter, null!, []).Select(e => e.EventId).Order()];
    }

    [Fact]
    public void Every_beginning_of_a_sentence_finds_its_event_in_singular_and_plural_with_and_without_diacritics()
    {
        var log = new (int Id, ParsedEvent Event, string Texts)[]
        {
            (1102, new ParsedEvent { EventId = 1102, ProviderName = "Microsoft-Windows-Eventlog", Message = "-", TimeCreated = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), XmlData = "" }, "jurnal golit|jurnale golite|jurnale de evenimente golite"),
            (4688, E(4688, Who(("NewProcessName", @"C:\x.exe"))), "program pornit|programe pornite"),
            (7045, new ParsedEvent { EventId = 7045, ProviderName = "Service Control Manager", Message = "-", TimeCreated = new DateTime(2026, 12, 1, 1, 0, 0, DateTimeKind.Utc), XmlData = "<Event><EventData><Data Name='ServiceName'>x</Data><Data Name='ImagePath'>C:\\x.exe</Data></EventData></Event>" }, "serviciu instalat|servicii instalate"),
            (4624, E(4624, Who(("LogonType", "2"))), "conectare reușită|conectări reușite|autentificare reusita|autentificări reușite|intrare|cine a intrat pe statie"),
            (4625, E(4625, Who(("LogonType", "3"))), "conectare refuzată|conectări refuzate|autentificari esuate"),
            (4656, File_(4656, "0x1"), "acces cerut fișier|accese cerute fișiere"),
            (5145, File_(5145, "0x1"), "acces cerut prin rețea|accese cerute prin rețea"),
            (4663, File_(4663, "0x10000"), "drept de ștergere folosit|drepturi de stergere folosite|fișier șters|fișiere șterse|fisiere sterse"),
            (4660, E(4660, Who()), "obiect auditat șters|obiecte auditate sterse"),
            (4732, E(4732, ("SubjectUserName", "ana"), ("TargetUserName", "Administrators"), ("MemberName", "nou")), "cont adăugat în grup|conturi adaugate in grupuri|administratori"),
            (4720, E(4720, Who()), "cont creat|conturi create|conturi noi"),
            (4722, E(4722, Who()), "cont activat|conturi activate"),
            (4723, E(4723, Who()), "schimbare de parolă cerută|schimbări de parole cerute"),
            (4724, E(4724, Who()), "resetare de parola ceruta|resetări de parole cerute"),
            (4725, E(4725, Who()), "cont dezactivat|conturi dezactivate"),
            (4726, E(4726, Who()), "cont șters|conturi sterse"),
            (4738, E(4738, Who()), "cont modificat|conturi modificate"),
            (4740, E(4740, Who()), "cont blocat|conturi blocate"),
            (4634, E(4634, Who()), "deconectare|deconectări"),
            (4672, E(4672, Who()), "conectare cu drepturi speciale|conectări cu drepturi speciale"),
            (4698, E(4698, Who(("TaskName", "t"))), "activitate planificată creată|activități planificate create|activitati planificate create"),
            (4699, E(4699, Who(("TaskName", "t"))), "activitate planificată ștearsă|activități planificate șterse"),
            (4702, E(4702, Who(("TaskName", "t"))), "activitate planificată modificată|activitati planificate modificate"),
            (4719, E(4719, Who(("CategoryId", "%%8274"), ("SubcategoryGuid", "{0cce921d-69ae-11d9-bed3-505054503030}"), ("AuditPolicyChanges", Removed))), "audit oprit|politica de audit schimbata|politici de audit schimbate"),
        };
        var db = Database([.. log.Select(l => l.Event)]);
        var missed = log.SelectMany(l => l.Texts.Split('|').Where(t => !Found(db, t).Contains(l.Id)).Select(t => $"{l.Id} „{t}”: {EventSummary.Of(l.Event)}")).ToList();
        Assert.True(missed.Count == 0, string.Join(Environment.NewLine, missed));
    }

    [Fact]
    public void A_deleted_account_is_not_answered_with_deleted_files_and_the_absence_is_said()
    {
        var db = Database(File_(4663, "0x10000"), E(4624, Who(("LogonType", "2"))), E(4625, Who(("LogonType", "3"))));
        var answer = Search(db, "cont șters");
        Assert.Empty(Found(db, "cont șters"));
        Assert.StartsWith("Niciun eveniment din jurnalele Windows în care s-a căutat nu spune „cont șters”.", answer.Note);
        Assert.Equal([4624], Found(db, "cine a intrat pe stație"));
    }

    /// <summary>R20B-1: an account and what happened to it are one expression only side by side; „de contul ana” is the one that did it.</summary>
    [Fact]
    public void A_file_deleted_by_an_account_is_found_and_no_false_absence_is_said()
    {
        var db = Database(File_(4663, "0x10000"));
        foreach (var text in new[] { "fișier șters de contul ana", "fisiere sterse de contul ana", "ce fișiere a șters contul ana", "fișier șters contul ana", "șterse din contul ana", "contul ana șters fișier" })
        {
            Assert.Equal([4663], Found(db, text));
            Assert.DoesNotContain("Niciun eveniment", Search(db, text).Note);
        }
        Assert.Equal(["cont "], GlobalSearch.RowWordsOf("cont noiembrie").Words.Select(w => w.Typed).Take(1));
        Assert.Equal(2, GlobalSearch.RowWordsOf("cont noiembrie").Words.Count);
    }

    [Theory]
    [InlineData("cont șters", "cont șters")]
    [InlineData("conturi sterse", "cont șters")]
    [InlineData("contul a fost șters", "cont șters")]
    [InlineData("conturile au fost șterse", "cont șters")]
    [InlineData("ștergerea contului", "cont șters")]
    [InlineData("stergere cont", "cont șters")]
    [InlineData("cine a șters contul", "cont șters")]
    [InlineData("cont nou", "cont creat")]
    [InlineData("conturi noi", "cont creat")]
    [InlineData("noul cont", "cont creat")]
    [InlineData("cont creat", "cont creat")]
    [InlineData("cont blocat", "cont blocat")]
    [InlineData("cont dezactivat", "cont dezactivat")]
    public void An_account_and_what_happened_to_it_side_by_side_are_one_expression(string text, string expression)
    {
        Assert.Equal([expression], GlobalSearch.RowWordsOf(text).Words.Select(w => w.Typed));
        Assert.Equal($" (expresia „{expression}” sau o altă formă a ei)", GlobalSearch.Manner(text));
    }

    [Fact]
    public void Between_quotes_the_words_are_looked_for_as_they_are_written()
    {
        Assert.Equal(["cont șters"], GlobalSearch.RowWordsOf("„cont șters”").Words.Select(w => w.Typed));
        Assert.Equal("", GlobalSearch.Manner("„cont șters”"));
        Assert.Equal(" (toate cuvintele, în orice ordine)", GlobalSearch.Manner("fișier șters de contul ana"));
        Assert.Equal(" (expresia „cont șters” și celelalte cuvinte, în orice ordine)", GlobalSearch.Manner("cont șters ana"));
    }

    [Fact]
    public void The_absence_of_an_expression_is_said_only_when_the_expression_alone_finds_nothing()
    {
        var db = Database(E(4720, Who()), File_(4663, "0x10000"));
        var other = Search(db, "cont creat imprimante");
        Assert.Empty(other.Groups);
        Assert.DoesNotContain("Niciun eveniment", other.Note);
        Assert.Contains("„cont creat” singur: 1", other.Note);
        Assert.StartsWith("Niciun eveniment din jurnalele Windows în care s-a căutat nu spune „cont șters”.", Search(db, "cont șters").Note);
        Assert.Contains("La evenimente și la registru s-a căutat expresia „cont creat”.", Search(db, "cont nou").Note);
    }

    [Fact]
    public void Contract_is_not_an_account_and_a_word_that_has_results_alone_is_named()
    {
        var db = Database(E(4663, ("ObjectType", "File"), ("ObjectName", @"D:\contract.docx"), ("AccessMask", "0x10000")));
        Assert.Empty(Found(db, "cont"));
        Assert.Equal([4663], Found(db, "contract"));
        var answer = Search(db, "fișiere șterse imprimante");
        Assert.Empty(answer.Groups);
        Assert.StartsWith("Nu există rânduri cu toate cuvintele; „fișiere” singur: 1, „șterse” singur: 1.", answer.Note);
    }

    [Fact]
    public void A_changed_audit_policy_says_what_and_who_in_Romanian()
    {
        Assert.Equal(@"Politica de audit a fost schimbată: categoria „Acces la obiecte”, subcategoria „File System”, oprită notarea reușitelor, oprită notarea eșecurilor, de contul ana",
            EventSummary.Of(E(4719, ("SubjectUserName", "ana"), ("CategoryId", "%%8274"), ("SubcategoryGuid", "{0cce921d-69ae-11d9-bed3-505054503030}"), ("AuditPolicyChanges", Removed))));
        Assert.Equal("Politica de audit a fost schimbată", EventSummary.Of(E(4719)));
    }
}
