using System.Text.Json;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Network;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A note about how a source was read, with nothing missing because of it, is said once and never counted as a missing source.</summary>
public sealed class N3ReadingNotesTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("n3notes").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private const string Said = "motorul rapid s-a oprit după 12 înregistrări: chunk deteriorat; restul jurnalului a fost citit cu cititorul Windows";
    private static EvidenceGap Note(string log = "System") => new($"Citirea jurnalului {log}", EvidenceStatus.Success, Said, "Nicio înregistrare nu lipsește din această cauză", "", "Nu este necesar");
    private static EvidenceGap Lost => new("Application.evtx", EvidenceStatus.Partial, "înregistrări păstrate fără datele evenimentului (XML necitibil): 1 (record 7)", "Regulile nu le-au putut verifica", "Jurnalul original", "Da");

    private static ParseResult Parsed(string id, string reader) =>
        new() { EvidenceId = id, Parser = "EvtxParser", ParserVersion = "1.1", ParserStatus = "VALIDATED", Status = EvidenceStatus.Success, Records = 10, Reader = reader };

    private InvestigationResult Result(params EvidenceGap[] gaps)
    {
        var ws = CaseWorkspace.Create(Path.Combine(_dir, Guid.NewGuid().ToString("N")), new CaseInfo { CaseId = "CASE-N", Name = "n", CreatedAtUtc = DateTimeOffset.UtcNow, Host = "LAB-PC", Scope = TestScopes.Valid() });
        var r = new InvestigationResult { Case = ws };
        r.Gaps.AddRange(gaps);
        r.Parsing.AddRange([Parsed("EV-1", "motorul rapid LogAnalyzer.Motor"), Parsed("EV-2", "motorul rapid LogAnalyzer.Motor"), Parsed("EV-3", "cititorul Windows")]);
        return r;
    }

    private string Report(InvestigationResult r)
    {
        string text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        try { InvestigationReportPdf.Write(r, Path.Combine(_dir, "r.pdf"), "test"); }
        finally { InvestigationReportPdf.TextObserver.Value = null; }
        return text;
    }

    private static int Times(string text, string part) => text.Split(part).Length - 1;

    [Fact]
    public void The_report_counts_what_is_missing_and_says_the_note_once()
    {
        var text = Report(Result(Note(), Lost));
        Assert.Contains("1 SURSE LIPSĂ SAU INCOMPLETE", text);
        Assert.Equal(1, Times(text, Said));
        Assert.Contains(ReadingNotes.Heading, text);
        Assert.Contains("XML necitibil", text);

        var clean = Report(Result(Note()));
        Assert.Contains("0 SURSE LIPSĂ SAU INCOMPLETE", clean);
        Assert.Contains("Nicio sursă lipsă raportată.", clean);
        Assert.Equal(1, Times(clean, Said));

        Assert.DoesNotContain(ReadingNotes.Heading, Report(Result(Lost)));
    }

    [Fact]
    public void The_technical_annex_says_which_reader_read_the_logs()
    {
        var text = Report(Result());
        Assert.Contains("1.1; citit cu motorul rapid LogAnalyzer.Motor (2 fișiere), cititorul Windows (1 fișier)", text);
        Assert.Equal("", ReadingNotes.ReadBy([Parsed("EV-1", ""), Parsed("EV-2", null!)]));   // a case saved before, or a parser with one reader
    }

    [Fact]
    public void Home_does_not_count_a_note_as_a_missing_source()
    {
        // about half of the source families read: the state in which Home says how many sources are missing
        (string Type, string Parser)[] read = [("evtx", "EvtxParser"), ("prefetch", "PrefetchParser"), ("amcache", "AmcacheParser"), ("srum", "SrumNetworkParser"), ("usn_journal", "UsnJournalParser"), ("lnk", "LnkParser"), ("task_xml", "ScheduledTaskParser")];
        var coverage = CoverageMatrix.Build(new CoverageInputs(
            read.Select((x, i) => new EvidenceItem { EvidenceId = "EV-" + i, CaseId = "C", Source = "s", SourceType = x.Type, StoredPath = "Raw/f" + i + (x.Type == "evtx" ? ".evtx" : "") }).ToList(),
            read.Select((x, i) => new ParseResult { EvidenceId = "EV-" + i, Parser = x.Parser, ParserVersion = "1", Status = EvidenceStatus.Success, Records = 1 }).ToList(),
            [], [], Windows.Parsers.WindowsParsers.Registry.Descriptors));
        var r = Result(Note(), Note("Security"), Lost);
        r.State = OperationState.Completed;
        Assert.Contains("1 sursă lipsă sau incompletă", HomeBuilder.Build(r, r.Case, coverage).Problem);
    }

    [Fact]
    public void Many_notes_are_not_a_wall_of_text_and_none_is_lost_in_silence()
    {
        var lines = ReadingNotes.Lines(Enumerable.Range(1, 14).Select(i => Note("Log" + i)).Append(Lost));
        Assert.Equal(ReadingNotes.MaxShown + 1, lines.Count);
        Assert.Contains("Și încă 4 note", lines[^1]);
        Assert.Empty(ReadingNotes.Lines([Lost]));
        Assert.Equal([Lost], ReadingNotes.Missing([Note(), Lost]));
    }

    [Fact]
    public void The_reader_is_kept_with_the_case_and_a_note_is_not_a_new_field_of_a_gap()
    {
        var p = Parsed("EV-1", "cititorul Windows");
        Assert.Equal(p.Reader, JsonSerializer.Deserialize<ParseResult>(JsonSerializer.Serialize(p))!.Reader);
        Assert.Equal("", JsonSerializer.Deserialize<ParseResult>("""{"EvidenceId":"EV-1","Parser":"EvtxParser","ParserVersion":"1.1"}""")!.Reader);
        Assert.DoesNotContain("IsNote", JsonSerializer.Serialize(Note()));
        Assert.Equal(Note(), JsonSerializer.Deserialize<EvidenceGap>(JsonSerializer.Serialize(Note())));
    }

    [Fact]
    public void A_file_where_no_record_could_be_read_is_partial_not_empty()
    {
        var path = Path.Combine(_dir, "pfirewall.log");
        var item = new EvidenceItem { EvidenceId = "EV-FW", CaseId = "C", Source = "Firewall", SourceType = FirewallLogParser.SourceTypeName, StoredPath = path, Timezone = "UTC" };
        ParseResult Read(string lines)
        {
            File.WriteAllText(path, "#Version: 1.5\n#Time Format: UTC\n#Fields: date time action protocol src-ip dst-ip src-port dst-port size\n" + lines);
            return new FirewallLogParser().Parse(item, path, new ListSink(), CancellationToken.None);
        }
        string Coverage(ParseResult r) => CoverageMatrix.Build(new CoverageInputs([item], [r], [], [], Windows.Parsers.WindowsParsers.Registry.Descriptors))
            .Rows.Single(x => x.FamilyId == "firewall_log").Reason;

        var lost = Read("2026-01-01 rupt\n2026-01-02 rupt\n");
        Assert.Equal((EvidenceStatus.Partial, 0, 2), (lost.Status, lost.Records, lost.MalformedRecords));
        Assert.DoesNotContain("nu conține înregistrări", Coverage(lost));   // it held two, and neither could be read
        var none = Read("");
        Assert.Equal((EvidenceStatus.Empty, 0, 0), (none.Status, none.Records, none.MalformedRecords));
        Assert.Contains("nu conține înregistrări", Coverage(none));
        Assert.Equal(EvidenceStatus.Success, Read("2026-01-01 10:00:00 DROP TCP 192.0.2.1 192.0.2.2 1 2 40\n").Status);
    }
}
