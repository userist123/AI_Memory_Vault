using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Failed, not read, skipped on purpose and no records are four different things, also when one family holds several of them.</summary>
public sealed class CoverageSkippedEvidenceTests
{
    private const string Pipeline = "-";   // the pipeline writes its own skips with this parser (InvestigationPipeline, three places)
    private const string ReadButEmpty = "sursa a fost citită, dar nu conține", AllFailed = "toate parsările au eșuat";

    private static EvidenceItem Ev(string id, string type = "prefetch") => new() { EvidenceId = id, CaseId = "C", Source = "s", SourceType = type, StoredPath = "Raw/" + id };
    private static ParseResult Pr(string ev, EvidenceStatus s, string error = "", string parser = "PrefetchParser") => new() { EvidenceId = ev, Parser = parser, ParserVersion = "1.0", Status = s, Error = error };
    private static ParseResult Skip(string ev, string reason, string parser = Pipeline) => Pr(ev, EvidenceStatus.SkippedByDesign, reason, parser);

    private static CoverageRow Row(int evidence, params ParseResult[] parsing) => Row("prefetch", Enumerable.Range(1, evidence).Select(i => Ev("E" + i)), parsing, []);
    private static CoverageRow Row(string family, IEnumerable<EvidenceItem> ev, IEnumerable<ParseResult> parsing, IEnumerable<CollectorRun> runs) =>
        CoverageMatrix.Build(new CoverageInputs(ev.ToList(), parsing.ToList(), runs.ToList(), [], WindowsParsers.Registry.Descriptors)).Rows.Single(r => r.FamilyId == family);

    private static void NothingDangles(string reason)
    {
        Assert.DoesNotContain("()", reason);
        Assert.False(reason.TrimEnd().EndsWith(':'), reason);
        Assert.DoesNotContain(": ;", reason);
        Assert.DoesNotContain(": ,", reason);
    }

    [Fact]
    public void The_four_outcomes_of_one_evidence_give_four_reasons()
    {
        var reasons = new[] { Row(1, Pr("E1", EvidenceStatus.Failed, "fișier deteriorat")), Row(1), Row(1, Skip("E1", "înlocuit de copia derivată")), Row(1, Pr("E1", EvidenceStatus.Empty)) }.Select(r => r.Reason).ToList();
        Assert.Equal(4, reasons.Distinct().Count());
        Assert.Contains("fișier deteriorat", reasons[0]);
        Assert.Contains("neparsate", reasons[1]);
        Assert.Equal("1 probă lăsată necitită intenționat: înlocuit de copia derivată", reasons[2]);
        Assert.Contains(ReadButEmpty, reasons[3]);
    }

    [Fact]
    public void Two_failures_with_different_reasons_tell_both()
    {
        Assert.Equal("toate parsările au eșuat (2): pentru 1: antet corupt; pentru 1: acces refuzat",
            Row(2, Pr("E1", EvidenceStatus.Failed, "antet corupt"), Pr("E2", EvidenceStatus.Failed, "acces refuzat")).Reason);
        Assert.Equal("toate parsările au eșuat (2): antet corupt",
            Row(2, Pr("E1", EvidenceStatus.Failed, "antet corupt"), Pr("E2", EvidenceStatus.Failed, "antet corupt")).Reason);
    }

    [Fact]
    public void An_empty_evidence_beside_a_skipped_one_is_not_a_family_read_and_empty()
    {
        var r = Row(2, Pr("E1", EvidenceStatus.Empty), Skip("E2", "motiv A"));
        Assert.DoesNotContain(ReadButEmpty, r.Reason);
        Assert.Equal((CoverageState.Partial, "1 fără înregistrări, 1 necitită intenționat (motiv A)"), (r.State, r.Reason));
    }

    [Fact]
    public void An_empty_evidence_beside_an_unparsed_one_is_not_a_family_read_and_empty()
    {
        var r = Row(2, Pr("E1", EvidenceStatus.Empty));
        Assert.DoesNotContain(ReadButEmpty, r.Reason);
        Assert.Equal((CoverageState.Partial, "1 fără înregistrări, 1 neparsate"), (r.State, r.Reason));
    }

    [Fact]
    public void A_failed_evidence_beside_a_skipped_one_is_not_all_parses_failed_and_keeps_its_error()
    {
        var r = Row(2, Pr("E1", EvidenceStatus.Failed, "fișier deteriorat"), Skip("E2", "motiv A"));
        Assert.DoesNotContain(AllFailed, r.Reason);
        Assert.Contains("1 eșuate (fișier deteriorat)", r.Reason);
        Assert.Contains("1 necitită intenționat (motiv A)", r.Reason);
        Assert.Equal(CoverageState.Unavailable, r.State);   // nothing of the family was read: the words change, the coverage does not become better
    }

    [Fact]
    public void A_failed_evidence_beside_an_unparsed_one_is_not_all_parses_failed()
    {
        var r = Row(2, Pr("E1", EvidenceStatus.Failed));
        Assert.DoesNotContain(AllFailed, r.Reason);
        Assert.Equal((CoverageState.Unavailable, "1 eșuate, 1 neparsate"), (r.State, r.Reason));
    }

    [Fact]
    public void Without_any_parser_result_the_skipped_and_the_unparsed_are_both_counted()
    {
        var r = Row(3, Skip("E1", "motiv A"));
        Assert.Equal((CoverageState.Partial, "3 probe prezente: 1 necitită intenționat (motiv A), 2 neparsate"), (r.State, r.Reason));
        Assert.Equal("2 probe prezente: 1 necitită intenționat (motiv A), 1 neparsată", Row(2, Skip("E1", "motiv A")).Reason);
    }

    [Fact]
    public void Every_distinct_skip_reason_is_listed_and_the_same_one_only_once()
    {
        ParseResult ok = Pr("E1", EvidenceStatus.Success);
        foreach (var reason in new[] { Row(2, Skip("E1", "motiv A"), Skip("E2", "motiv B")).Reason, Row(3, ok, Skip("E2", "motiv A"), Skip("E3", "motiv B")).Reason })
        {
            Assert.Contains("motiv A", reason);
            Assert.Contains("motiv B", reason);
        }
        Assert.Equal("2 probe lăsate necitite intenționat: motiv A", Row(2, Skip("E1", "motiv A"), Skip("E2", "motiv A")).Reason);
        // a reason is not lent to an evidence that has none
        Assert.Equal("2 probe lăsate necitite intenționat: pentru 1: motiv B; pentru 1 nu este scris motivul", Row(2, Skip("E1", ""), Skip("E2", "motiv B")).Reason);
    }

    [Fact]
    public void A_skip_without_a_reason_leaves_no_colon_and_no_empty_brackets()
    {
        NothingDangles(Row(1, Skip("E1", "")).Reason);
        NothingDangles(Row(2, Skip("E1", " ")).Reason);
        NothingDangles(Row(2, Pr("E1", EvidenceStatus.Success), Skip("E2", "")).Reason);
        Assert.Equal("1 parsate, 1 necitită intenționat", Row(2, Pr("E1", EvidenceStatus.Success), Skip("E2", "")).Reason);
    }

    [Fact]
    public void A_skip_of_a_parser_that_is_not_of_the_family_does_not_hide_an_unparsed_evidence()
    {
        Assert.Contains("neparsate", Row(1, Skip("E1", "motiv strain", "AltParser")).Reason);
        Assert.Equal("1 parsate, 1 neparsate", Row(2, Pr("E1", EvidenceStatus.Success), Skip("E2", "motiv strain", "AltParser")).Reason);
        // the skips of the pipeline and of the family's own parser keep working
        Assert.Contains("necitită intenționat", Row(1, Skip("E1", "motiv A")).Reason);
        Assert.Contains("necitită intenționat", Row(1, Skip("E1", "motiv A", "PrefetchParser")).Reason);
    }

    [Fact]
    public void A_family_without_evidence_is_not_collected_whatever_was_skipped_elsewhere()
    {
        // a reviewer expected an index out of range here: the row of a family without evidence is returned before the skips are used
        foreach (var parsing in new ParseResult[][] { [], [Skip("E9", "motiv A")] })
        {
            var r = Row("prefetch", [Ev("E9", "hosts_file")], parsing, []);
            Assert.Equal((CoverageState.NotCollected, "sursa nu a fost colectată sau importată în acest caz"), (r.State, r.Reason));
        }
    }

    // ---- collectors ----

    private static CoverageRow Collected(params CollectorRun[] runs) => Row("registry", [], [], runs);
    private static CollectorRun Users(EvidenceStatus s, string errors = "") => new("UserArtifactsCollector", s, 0, errors);
    private static CollectorRun Software(EvidenceStatus s, string errors = "") => new("SoftwareHiveCollector", s, 0, errors);

    [Fact]
    public void Collectors_skipped_on_purpose_are_not_collected_with_every_reason()
    {
        var both = Collected(Users(EvidenceStatus.SkippedByDesign, "motiv A"), Software(EvidenceStatus.SkippedByDesign, "motiv B"));
        Assert.Equal(CoverageState.NotCollected, both.State);
        Assert.Contains("motiv A", both.Reason);
        Assert.Contains("motiv B", both.Reason);
        Assert.Equal("colectarea a fost omisă intenționat: motiv A", Collected(Users(EvidenceStatus.SkippedByDesign, "motiv A"), Software(EvidenceStatus.SkippedByDesign, "motiv A")).Reason);
        Assert.Equal("colectarea a fost omisă intenționat", Collected(Users(EvidenceStatus.SkippedByDesign)).Reason);
        var one = Collected(Users(EvidenceStatus.SkippedByDesign), Software(EvidenceStatus.SkippedByDesign, "motiv B"));
        Assert.Contains("motiv B", one.Reason);
        NothingDangles(one.Reason);
    }

    [Fact]
    public void A_skipped_collector_never_ran_only_the_one_beside_it_did()
    {
        var r = Collected(Users(EvidenceStatus.SkippedByDesign, "motiv A"), Software(EvidenceStatus.Empty));
        Assert.Equal(CoverageState.Unavailable, r.State);
        Assert.StartsWith("colectarea (registrul programelor instalate (hive-ul SOFTWARE)) a rulat", r.Reason);
        Assert.Contains("omisă intenționat: urmele de lucru ale utilizatorilor", r.Reason);
        Assert.Contains("motiv A", r.Reason);
    }
}
