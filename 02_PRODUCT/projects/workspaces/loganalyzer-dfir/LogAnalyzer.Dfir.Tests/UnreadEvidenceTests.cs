using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Tester T8-1 and T8-14: four of the five brought files had never been opened and the signed report said „Nu s-a constatat nimic”. A brought file that was not read is a gap with its name,
/// the reason and what to do; what was not brought is said by the result, not only by the assistant. Synthetic files only.
/// </summary>
public sealed class UnreadEvidenceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_unread_" + Guid.NewGuid().ToString("N"));
    private const string Hosts = "# test\r\n127.0.0.1 localhost\r\n10.0.0.5 server-test\r\n";

    public UnreadEvidenceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private string Put(string name, string content) => Put(name, System.Text.Encoding.UTF8.GetBytes(content));

    private string Put(string name, byte[] content)
    {
        var p = Path.Combine(_dir, "adus", name);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllBytes(p, content);
        return p;
    }

    private InvestigationResult Run(params string[] files)
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cazuri"), "caz test", TestScopes.Valid());
        InvestigationPipeline.Import(ws, files);
        return new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
    }

    private string Report(InvestigationResult r, ReportAudience audience)
    {
        string text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        try { InvestigationReportPdf.Write(r, Path.Combine(_dir, $"r{audience}.pdf"), "test", audience: audience); }
        finally { InvestigationReportPdf.TextObserver.Value = null; }
        return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static EvidenceGap? Unread(InvestigationResult r) => r.Gaps.SingleOrDefault(g => g.Artifact == UnreadEvidence.Artifact);

    [Fact]
    public void Brought_files_that_were_not_read_are_one_gap_with_their_number_names_reasons_and_what_to_do()
    {
        const string count = "4 din cele 5 fișiere aduse sunt în caz, dar nu au fost citite";
        var r = Run(Put("securitate.csv", "Level,Date and Time\r\n"), Put("arhiva.zip", "PK"), Put("notite.xyz", "text"), Put("gol.txt", ""), Put("hosts", Hosts));

        var gap = Unread(r)!;
        Assert.Same(gap, r.Gaps[0]);                       // the first thing said about what is missing
        Assert.Equal(EvidenceStatus.Partial, gap.Status);
        Assert.StartsWith(count + ". ", gap.Reason);
        Assert.Contains("„securitate.csv”: investigația citește jurnalele Windows ca .evtx; pentru un export CSV folosiți pagina „Jurnale Windows (EVTX)” → „Încarcă jurnale Windows”.", gap.Reason);
        Assert.Contains("„arhiva.zip”: investigația nu deschide arhive; dezarhivați", gap.Reason);
        Assert.Contains("„notite.xyz”: aplicația nu are un cititor pentru acest tip de fișier", gap.Reason);
        Assert.Contains("„gol.txt”: fără conținut (0 octeți)", gap.Reason);
        Assert.DoesNotContain("hosts", gap.Reason);
        Assert.Equal(count, UnreadEvidence.Sentence(r.Gaps));

        // the run is not a complete one, and nothing that may be in an unread file is called missing from the case
        Assert.Equal(OperationState.Partial, r.State);
        Assert.Contains(count, r.StateReason);
        Assert.DoesNotContain(r.RulesNotCheckable!, u => u.Missing.Contains("lipsește din caz"));
        Assert.DoesNotContain(r.Gaps, g => g.Reason.Contains("lipsește din caz"));

        // a case opened later says the same
        var again = CaseLoader.Open(r.Case.Root, recheck: false).Case!.Result;
        Assert.Equal(gap, Unread(again));
        Assert.Contains("Nu se poate spune că nu s-a întâmplat nimic", UnreadEvidence.Verdict(again.Gaps));
        Assert.Contains("întâi trebuie citite și celelalte fișiere aduse", UnreadEvidence.Meaning(again.Gaps));
    }

    [Fact]
    public void Every_report_says_how_many_brought_files_were_not_read()
    {
        var r = Run(Put("securitate.csv", "Level\r\n"), Put("sistem.csv", "Level\r\n"), Put("hosts", Hosts));
        foreach (var audience in ReportAudiences.All)
            Assert.Contains("2 din cele 3 fișiere aduse", Report(r, audience));
    }

    [Fact]
    public void One_unread_file_and_none_read_are_said_in_their_own_words()
    {
        var one = Run(Put("a.csv", "x"), Put("hosts", Hosts));
        Assert.Equal("1 din cele 2 fișiere aduse este în caz, dar nu a fost citit", UnreadEvidence.Sentence(one.Gaps));
        Assert.StartsWith("1 din cele 2 fișiere aduse nu a fost citit: lipsa unei constatări nu spune nimic despre ce scrie în el", Unread(one)!.Impact);

        var single = Run(Put("a.csv", "x"));
        Assert.Equal("Singurul fișier adus este în caz, dar nu a fost citit", UnreadEvidence.Sentence(single.Gaps));
        Assert.Equal(EvidenceStatus.NotAvailable, Unread(single)!.Status);
        Assert.Contains("fără tot ce s-a adus: singurul fișier adus", single.StateReason);

        var none = Run(Put("a.csv", "x"), Put("b.csv", "x"), Put("c.csv", "x"));
        Assert.StartsWith("Niciunul din cele 3 fișiere aduse nu a fost citit, deși sunt toate în caz. „a.csv”, „b.csv”, „c.csv”: investigația citește", Unread(none)!.Reason);
    }

    [Fact]
    public void When_every_brought_file_was_read_nothing_is_said_about_unread_files()
    {
        var program = new byte[512];
        program[0] = (byte)'M'; program[1] = (byte)'Z'; program[60] = 128; program[128] = (byte)'P'; program[129] = (byte)'E';
        var r = Run(Put("hosts", Hosts), Put("unealta.exe", program));   // a program has no parser: the triage of programs reads it
        Assert.Null(Unread(r));
        Assert.Equal("", UnreadEvidence.Sentence(r.Gaps));
        Assert.Null(UnreadEvidence.Verdict(r.Gaps));
        Assert.Null(UnreadEvidence.Meaning(r.Gaps));
    }

    [Fact]
    public void A_file_whose_reading_failed_and_a_program_that_is_not_one_are_counted()
    {
        var r = Run(Put("Security.evtx", "nu este un jurnal"), Put("unealta.exe", "MZ" + new string('x', 200)), Put("hosts", Hosts));
        var gap = Unread(r)!;
        Assert.StartsWith("2 din cele 3 fișiere aduse sunt în caz, dar nu au fost citite. ", gap.Reason);
        Assert.Contains("„Security.evtx”: citirea a eșuat; motivul este în rândul cu numele fișierului.", gap.Reason);
        Assert.Contains("„unealta.exe”: aplicația nu are un cititor", gap.Reason);
    }

    [Fact]
    public void Many_unread_files_are_counted_and_the_first_named()
    {
        var files = Enumerable.Range(1, 25).Select(i => Put($"f{i:00}.xyz", "x" + i)).Append(Put("hosts", Hosts)).ToArray();
        var gap = Unread(Run(files))!;
        Assert.StartsWith("25 din cele 26 de fișiere aduse sunt în caz, dar nu au fost citite. ", gap.Reason);
        Assert.Contains("„f20.xyz”", gap.Reason);
        Assert.DoesNotContain("„f21.xyz”", gap.Reason);
        Assert.EndsWith("Și încă 5; toate sunt în Analysis/parsing.json.", gap.Reason);
    }

    [Fact]
    public void What_the_assistant_says_is_missing_is_said_by_the_result_too()
    {
        var files = new[] { Put("hosts", Hosts), Put("notite.xyz", "text") };
        var scan = IncomingEvidence.Scan(Path.Combine(_dir, "adus"));
        var r = Run(files);
        var gap = Assert.Single(r.Gaps, g => g.Artifact == IncomingEvidence.NotBroughtArtifact);
        Assert.Equal(EvidenceStatus.NotAvailable, gap.Status);
        Assert.Equal($"Nu sunt printre fișierele aduse: {string.Join("; ", scan.MissingFamilies)}.", gap.Reason);
        foreach (var family in new[] { "Consumul de rețea al programelor (SRUM)", "Metadate Coș de reciclare ($I)", "Captură de rețea", "Jurnale Windows (.evtx)" })
            Assert.Contains(family, gap.Reason);
        Assert.DoesNotContain("fișierul hosts", gap.Reason);   // brought: not missing

        // a log that gave events is not missing, whatever the type of its file
        var log = new TimelineEvent { Time = new Timestamp(DateTimeOffset.UtcNow, "test", "utc"), Source = "EventLog:Security", EvidenceId = "EV-9", Summary = "s" };
        Assert.DoesNotContain("Jurnale Windows", IncomingEvidence.NotBrought(r.Case.LoadEvidence(), [log])!.Reason);

        // evidence the application collected itself is not „brought”: its sources say by themselves what they did not give
        Assert.Null(IncomingEvidence.NotBrought([new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "s", SourceType = "EventLog:Security", StoredPath = "x", AcquisitionMethod = "copied" }], []));
    }

    [Fact]
    public void The_assistant_names_the_files_nothing_reads_and_says_what_happens_with_them()
    {
        Put("hosts", Hosts); Put("securitate.csv", "Level\r\n"); Put("sub/notite.xyz", "text");
        var scan = IncomingEvidence.Scan(Path.Combine(_dir, "adus"));
        Assert.Equal(["notite.xyz", "securitate.csv"], scan.Unread.Select(Path.GetFileName).Order(StringComparer.Ordinal));
        Assert.Contains("2 fișiere nu au un analizor dedicat: se importă oricum", scan.Summary);
        Assert.Contains("Nu vor fi citite: ", scan.Summary);
        Assert.Contains("„securitate.csv”", scan.Summary);
        Assert.Contains("„notite.xyz”", scan.Summary);
        Assert.Contains("ce scrie în ele nu va apărea în rezultat, iar raportul o spune.", scan.Summary);
        Assert.EndsWith("Pentru un export CSV folosiți pagina „Jurnale Windows (EVTX)” → „Încarcă jurnale Windows”.", scan.Summary);

        File.Delete(Path.Combine(_dir, "adus", "securitate.csv"));
        var one = IncomingEvidence.Scan(Path.Combine(_dir, "adus"));
        Assert.Contains("1 fișier nu are un analizor dedicat", one.Summary);
        Assert.EndsWith("Nu va fi citit: „notite.xyz”; ce scrie în el nu va apărea în rezultat, iar raportul o spune.", one.Summary);

        File.Delete(Path.Combine(_dir, "adus", "sub", "notite.xyz"));
        Assert.Equal("", IncomingEvidence.Scan(Path.Combine(_dir, "adus")).UnreadText);
    }
}

/// <summary>The demonstration read everything it brought, and its result says, as step 2 does, which sources it does not have.</summary>
public sealed class UnreadEvidenceDemoTests(DemoFixture demo, Xunit.Abstractions.ITestOutputHelper output) : IClassFixture<DemoFixture>
{
    [Fact]
    public void The_demonstration_says_what_was_not_brought_and_keeps_its_findings()
    {
        output.WriteLine($"surse lipsă: {ReadingNotes.Missing(demo.Result.Gaps).Count}");
        foreach (var g in demo.Result.Gaps) output.WriteLine($"{g.Artifact} | {g.Status} | {g.Reason}");
        Assert.Equal("", UnreadEvidence.Sentence(demo.Result.Gaps));
        var gap = Assert.Single(demo.Result.Gaps, g => g.Artifact == IncomingEvidence.NotBroughtArtifact);
        Assert.Contains("Captură de rețea", gap.Reason);
        Assert.DoesNotContain("Jurnale Windows", gap.Reason);   // its logs gave the events of the case
        Assert.Equal(21, demo.Result.Findings.Count);
    }
}
