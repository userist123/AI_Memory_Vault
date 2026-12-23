using System.IO;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.Home;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Tester T10-6 and T10-15 (23.12.2026): a closed case was shown as open, with its five decided findings „de revizuit” and with sources to complete, and „Cazuri recente” named the computer of the
/// analysis as the station of the evidence. „Acasă” says what is, not what was.
/// </summary>
public sealed class HomeSaysWhatIsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ladfir_whatis_{Guid.NewGuid():N}");

    public HomeSaysWhatIsTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    // ---- T10-6: „Ce urmează?” ----

    /// <summary>A case with two critical, three high and one medium finding, no source read and an unconfirmed scope: everything there is to ask for.</summary>
    private static HomeInputs Case(params (Severity S, int N)[] decided) => new()
    {
        CaseOpen = true, CaseName = "Demo", AnalysisState = OperationState.Partial,
        FindingsBySeverity = new Dictionary<Severity, int> { [Severity.Critical] = 2, [Severity.High] = 3, [Severity.Medium] = 1 },
        DecidedBySeverity = decided.Length == 0 ? null : decided.ToDictionary(d => d.S, d => d.N),
        VerificationCounts = new Dictionary<string, int> { [StandardState.Unproven.ToSpec()] = 2 },
        Integrity = RecheckVerdict.Valid, Coverage = CoverageMatrix.Unknown(WindowsParsers.Registry.Descriptors), ScopeNote = "scop provizoriu",
    };

    private static string Asked(HomeInputs i) => string.Join("\n", HomeAggregator.Build(i).NextSteps);

    [Fact]
    public void A_closed_case_is_shown_not_open_and_nothing_is_asked_that_cannot_be_done_in_it()
    {
        var open = HomeAggregator.Build(Case());
        Assert.Equal("Atenție critică în cazul deschis (analiză parțială)", open.AttentionLabel);
        Assert.Contains(open.NextSteps, s => s.StartsWith("Completați sursele", StringComparison.Ordinal));
        Assert.Contains(open.NextSteps, s => s.StartsWith("Confirmați scopul", StringComparison.Ordinal));

        var closed = HomeAggregator.Build(Case() with { Closed = true, ReadOnly = true });
        Assert.Equal("Atenție critică în cazul arătat (analiză parțială)", closed.AttentionLabel);
        Assert.Equal(["Cazul este închis: în el nu mai este nimic de făcut. Păstrați folderul cazului așa cum este."], closed.NextSteps);
        Assert.DoesNotContain("deschis", closed.AttentionLabel + closed.Problem + closed.Seriousness + closed.Trust + closed.Found);
        // not analysed, or stopped: also nothing to run in it
        foreach (var state in new[] { OperationState.NotStarted, OperationState.Failed, OperationState.Cancelled }) Assert.Equal(closed.NextSteps, HomeAggregator.Build(Case() with { Closed = true, AnalysisState = state }).NextSteps);
    }

    [Fact]
    public void What_a_closed_case_cannot_prove_is_still_said()
    {
        var steps = HomeAggregator.Build(Case() with { Closed = true, Integrity = RecheckVerdict.Modified, VerificationCounts = new Dictionary<string, int> { [StandardState.Contradicted.ToSpec()] = 1 } }).NextSteps;
        Assert.Equal(3, steps.Count);
        Assert.StartsWith("Nu folosiți rezultatele ca probă:", steps[0]);
        Assert.EndsWith("într-un caz nou.", steps[0]);
        Assert.Equal("O constatare este contrazisă sau respinsă: nu o prezentați ca fapt.", steps[1]);
        Assert.StartsWith("Cazul este închis:", steps[2]);
    }

    [Fact]
    public void Findings_with_a_decision_are_not_asked_for_again()
    {
        Assert.Contains("Revizuiți constatările de severitate ridicată sau critică (5).", Asked(Case()));
        Assert.Contains("Revizuiți constatările de severitate ridicată sau critică rămase fără decizie (2 din 5).", Asked(Case((Severity.Critical, 2), (Severity.High, 1))));
        Assert.DoesNotContain("Revizuiți", Asked(Case((Severity.Critical, 2), (Severity.High, 3))));   // T10-6: „(5)”, although all five had a decision
    }

    [Fact]
    public void The_same_for_a_case_with_medium_and_low_findings_only()
    {
        static HomeInputs Medium(int decided) => Case() with
        {
            FindingsBySeverity = new Dictionary<Severity, int> { [Severity.Medium] = 2, [Severity.Low] = 1 }, DecidedBySeverity = new Dictionary<Severity, int> { [Severity.Medium] = decided },
        };
        Assert.Contains("Revizuiți cele 3 constatări.", Asked(Medium(0)));
        Assert.Contains("Revizuiți constatările rămase fără decizie (1 din 3).", Asked(Medium(2)));
        Assert.Equal("Posibil: 2 constatări de severitate medie de revizuit.", HomeAggregator.Build(Medium(1)).Problem);
        Assert.Equal("Posibil: 2 constatări de severitate medie.", HomeAggregator.Build(Medium(2)).Problem);
        Assert.Equal("Posibil: 2 constatări de severitate medie.", HomeAggregator.Build(Medium(0) with { Closed = true }).Problem);
    }

    /// <summary>T17-2: „Da: 5 constatări de severitate ridicată sau critică”, although the reviewer had rejected some of them.</summary>
    [Fact]
    public void A_finding_rejected_by_the_reviewer_is_counted_apart_and_is_not_the_problem()
    {
        static HomeSummary Rejected(params (Severity S, int N)[] of) => HomeAggregator.Build(Case(of) with { RejectedBySeverity = of.ToDictionary(d => d.S, d => d.N) });
        var h = Rejected((Severity.Critical, 2));
        Assert.Equal("Da: 3 constatări de severitate ridicată sau critică.", h.Problem);
        Assert.Equal("Severitate maximă: Ridicată.", h.Seriousness);
        Assert.StartsWith("6 constatări (3 ridicate, 1 medie, 2 respinse de revizor ca fals pozitive).", h.Found);
        Assert.Contains("Revizuiți constatările de severitate ridicată sau critică rămase fără decizie (3 din 5).", h.NextSteps);

        h = Rejected((Severity.Critical, 2), (Severity.High, 3));
        Assert.StartsWith("Posibil: ", h.Problem);
        h = Rejected((Severity.Critical, 2), (Severity.High, 3), (Severity.Medium, 1));
        Assert.Equal("Nicio constatare rămasă după revizuire: 6 au fost respinse de revizor ca fals pozitive.", h.Problem);
        Assert.Equal(AttentionLevel.Low, h.Attention);
        Assert.DoesNotContain("observații", h.Problem + h.AttentionLabel + h.Seriousness);
        Assert.DoesNotContain(h.NextSteps, s => s.StartsWith("Revizuiți", StringComparison.Ordinal));
    }

    /// <summary>T16-6: the reader was sent to „Surse lipsă sau incomplete” for families of sources that are not listed there.</summary>
    [Fact]
    public void The_sources_to_complete_are_the_ones_that_the_case_lists()
    {
        Assert.Contains("Completați sursele lipsă sau incomplete: Jurnalul de securitate; SRUM; Prefetch; MFT; și altele (vezi „Surse lipsă sau incomplete” în caz).",
            HomeAggregator.Build(Case() with { MissingSources = ["Jurnalul de securitate", "SRUM", "Prefetch", "MFT", "Registry"] }).NextSteps);
        Assert.Contains("Completați sursele lipsă sau incomplete: SRUM (vezi „Surse lipsă sau incomplete” în caz).", HomeAggregator.Build(Case() with { MissingSources = ["SRUM"] }).NextSteps);
        Assert.DoesNotContain("Completați", Asked(Case() with { MissingSources = [] }));   // the case lists none
        Assert.Contains("Completați", Asked(Case()));
        Assert.DoesNotContain("vezi „Surse lipsă", Asked(Case()));   // the families of the coverage are not in that section: nobody is sent there for them
    }

    // ---- when and by whom ----

    private CaseWorkspace InReview(out CaseWorkflow wf)
    {
        var file = Path.Combine(_root, "in", "nota.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "o probă");
        var ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "caz", GapsTestKit.Scope());
        InvestigationPipeline.Import(ws, [file]);
        ws.Recheck();
        wf = new CaseWorkflow(ws);
        Assert.True(wf.AddParticipant("ana", "ana", CaseRole.Investigator).Ok);
        Assert.True(wf.AddParticipant("ana", "ioana", CaseRole.Approver).Ok);
        foreach (var to in new[] { CaseStage.Triage, CaseStage.Investigation, CaseStage.Review }) Assert.True(wf.Move("ana", to).Ok);
        return ws;
    }

    [Fact]
    public void The_closing_is_read_from_the_audit_until_the_approver_reopens_the_case()
    {
        var ws = InReview(out var wf);
        Assert.Null(CaseClosing.Of(ws.Root));
        var before = DateTimeOffset.UtcNow.AddSeconds(-1);
        Assert.True(wf.Close("ioana", []).Result.Ok);
        var closing = Assert.IsType<CaseClosing>(CaseClosing.Of(ws.Root));
        Assert.Equal("ioana", closing.By);
        Assert.InRange(closing.AtUtc, before, DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Matches(@"^închis la \d\d\.\d\d\.\d{4} \d\d:\d\d .*de ioana$", closing.Words);
        // looking writes nothing: opening the case would
        var chain = File.ReadAllBytes(ws.AuditChainPath);
        Assert.NotNull(CaseClosing.Of(ws.Root));
        Assert.Equal(chain, File.ReadAllBytes(ws.AuditChainPath));

        Assert.False(wf.Move("ioana", CaseStage.Investigation).Ok);   // refused: no reason given
        Assert.NotNull(CaseClosing.Of(ws.Root));
        Assert.True(wf.Move("ioana", CaseStage.Investigation, "probă nouă").Ok);
        Assert.Null(CaseClosing.Of(ws.Root));

        Assert.True(wf.Move("ana", CaseStage.Review).Ok);
        Assert.True(wf.Close("ioana", []).Result.Ok);
        Assert.NotNull(CaseClosing.Of(ws.Root));
    }

    [Fact]
    public void A_folder_without_an_audit_is_not_a_closed_case()
    {
        Assert.Null(CaseClosing.Of(Path.Combine(_root, "nu-este")));
        Directory.CreateDirectory(Path.Combine(_root, "gol", "Logs"));
        File.WriteAllText(Path.Combine(_root, "gol", "Logs", "audit_chain.jsonl"), "{\"action\":\"case.closed\" rupt\n");
        Assert.Null(CaseClosing.Of(Path.Combine(_root, "gol")));
    }

    // ---- T10-15: „Cazuri recente” ----

    private (RecentCases List, string Case) Recent(string host)
    {
        var ws = CaseWorkspace.Create(Path.Combine(_root, "caz-" + host), new CaseInfo { CaseId = "C-1", Name = "Incident", Host = host, CreatedAtUtc = DateTimeOffset.UtcNow, Investigator = "ana", Scope = GapsTestKit.Scope() });
        return (new RecentCases(Path.Combine(_root, "recent.json")), ws.Root);
    }

    [Fact]
    public void The_list_names_the_station_of_the_evidence_and_the_computer_of_the_analysis_apart()
    {
        var (list, root) = Recent("LAB-PC");
        list.Record(root, "Incident", CaseLifecycle.Active, station: "STATIE-DEMO");
        Assert.Equal("stația STATIE-DEMO (analizată pe LAB-PC)", list.Load()[0].StationText);
        list.Record(root, "Incident", CaseLifecycle.Active, station: "LAB-PC");
        Assert.Equal("stația LAB-PC", list.Load()[0].StationText);
        list.Record(root, "Incident", CaseLifecycle.Active, station: "");   // the evidence names no station: the computer of the analysis is not said to be it
        Assert.Equal("analizat pe LAB-PC", list.Load()[0].StationText);
    }

    [Fact]
    public void The_station_stays_when_the_case_is_opened_again_and_comes_later_to_an_entry_of_an_older_version()
    {
        var (list, root) = Recent("LAB-PC");
        var at = new DateTimeOffset(2026, 12, 20, 8, 0, 0, TimeSpan.Zero);
        File.WriteAllText(list.File, $"[{{\"path\":{System.Text.Json.JsonSerializer.Serialize(Path.GetFullPath(root))},\"title\":\"Incident\",\"lastOpenedUtc\":\"2026-12-20T08:00:00+00:00\",\"state\":\"SEALED\"}}]");
        Assert.Equal("analizat pe LAB-PC", Assert.Single(list.Load()).StationText);

        list.NoteStation(root, "STATIE-DEMO");
        var e = Assert.Single(list.Load());
        Assert.Equal((at, "SEALED", "stația STATIE-DEMO (analizată pe LAB-PC)"), (e.Entry.LastOpenedUtc, e.Entry.State, e.StationText));
        list.Record(root, "Incident", CaseLifecycle.Sealed);   // what the loader does, which does not know the station
        Assert.Equal("stația STATIE-DEMO (analizată pe LAB-PC)", Assert.Single(list.Load()).StationText);

        list.NoteStation(Path.Combine(_root, "alt-caz"), "X");   // a case that is not in the list is not added by it
        Assert.Single(list.Load());
    }
}
