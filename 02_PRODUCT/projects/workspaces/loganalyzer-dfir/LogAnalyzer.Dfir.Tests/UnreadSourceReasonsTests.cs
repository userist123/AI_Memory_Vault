using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// A source that failed is never explained by an innocent reason (review R14C-3): „the profile defines no folders”, „they were not given to the control” and „first run” are said only
/// when they are known; otherwise the check says that the source could not be read, and why.
/// </summary>
public sealed class UnreadSourceReasonsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 10, 0, 0, TimeSpan.Zero);
    private static readonly string[] Innocent = ["nu definește", "nu au fost transmise", "prima rulare", "prima pornire", "Completați tabelul", "completați tabelul"];

    private static StationFacts Station() => new() { Host = "LAB-PC", CollectedUtc = Now, PeriodStartUtc = Now.AddDays(-90), PeriodEndUtc = Now, IsAdministrator = true, Posture = StationPosture.Standalone };

    /// <summary>The source fails the way it does in a control: inside the guard of the collector, under the name that the collector gives it.</summary>
    private static StationFacts Failed(string source, Exception ex)
    {
        var f = Station();
        StationFactCollector.Try(f, source, () => throw ex);
        Assert.Equal((source, EvidenceStatus.Failed), (Assert.Single(f.Gaps).Artifact, f.Gaps[0].Status));
        return f;
    }

    private static ControlCheck Check(StationFacts f, string id) => Assert.Single(ControlEvaluator.Evaluate(f).Checks, c => c.Id == id);

    [Theory]
    [InlineData("A10")]
    [InlineData("A15")]
    public void Folder_rules_that_could_not_be_read_are_said_as_such_with_the_reason(string id)
    {
        var f = Failed(ControlEvaluator.FolderRulesSource, new UnauthorizedAccessException());
        var reason = f.Gaps[0].Reason.Trim().TrimEnd('.');
        var c = Check(f, id);
        Assert.Equal((ControlStatus.Nedeterminat, UndeterminedCause.SursaNecitita), (c.Status, c.Cause));
        Assert.Contains($"nu au putut fi citite", c.Detail);
        Assert.Contains($"({reason})", c.Detail);
        Assert.All(Innocent, x => Assert.DoesNotContain(x, c.Detail + c.Recommendation));
    }

    [Fact]
    public void Folders_that_were_not_given_and_folders_that_are_not_defined_are_two_different_reasons()
    {
        var f = Station();
        Assert.Contains("nu au fost transmise controlului", Check(f, "A10").Detail);
        var notGiven = Check(f, "A15");
        Assert.StartsWith("Folderele clasificate din profilul de proceduri nu au fost transmise controlului: ", notGiven.Detail);
        Assert.DoesNotContain("nu definește", notGiven.Detail);

        f = Station();
        f.FolderAudits = [];
        Assert.Contains("nu definește foldere clasificate", Check(f, "A10").Detail);
        var none = Check(f, "A15");
        Assert.StartsWith("Profilul de proceduri nu definește foldere clasificate: ", none.Detail);
        Assert.DoesNotContain("transmise", none.Detail);
        Assert.All(new[] { notGiven, none }, c => Assert.Equal((ControlStatus.Nedeterminat, UndeterminedCause.RegulaInstitutiei), (c.Status, c.Cause)));
    }

    [Fact]
    public void An_analysis_that_failed_is_named_for_whoever_prints_the_section()
    {
        var f = Station();
        f.FolderAudits = [new FolderAuditFact(@"C:\Clasificat", true, 1, "", "")];
        f.Gaps.Add(new EvidenceGap(ControlEvaluator.ClassifiedAnalysisSource, EvidenceStatus.Failed, "un indice din afara listei.", "", "", "Posibil"));
        Assert.Equal("Analiza accesului la fișierele clasificate a eșuat (un indice din afara listei)", ControlEvaluator.WhyNotFollowed(f));
        // a gap that says something else about the same source is not a failure of it
        f.Gaps[0] = f.Gaps[0] with { Status = EvidenceStatus.Partial };
        Assert.Null(ControlEvaluator.Failure(f, ControlEvaluator.ClassifiedAnalysisSource));
    }

    [Fact]
    public void S05_says_that_the_journal_could_not_be_read_and_never_first_run()
    {
        var f = Failed(ControlEvaluator.AppAuditSource, new IOException("fișierul este ținut de alt program"));
        var reason = f.Gaps[0].Reason.Trim().TrimEnd('.');
        var c = Check(f, "S05");
        Assert.Equal((ControlStatus.Nedeterminat, UndeterminedCause.SursaNecitita), (c.Status, c.Cause));
        Assert.StartsWith($"Jurnalul aplicației nu a putut fi citit ({reason}), deci nu se știe ce oră a notat aplicația ultima dată", c.Detail);
        Assert.Contains("Ultima oră înregistrată de aplicație: necitită", c.Evidence);
        Assert.All(Innocent, x => Assert.DoesNotContain(x, c.Detail));

        // the control swallowed the failure (no gap): the programs of the application, read from the same journal, are missing too
        c = Check(Station(), "S05");
        Assert.StartsWith("Jurnalul aplicației nu a fost citit la acest control, deci", c.Detail);
        Assert.All(Innocent, x => Assert.DoesNotContain(x, c.Detail));
    }

    [Fact]
    public void S05_of_a_journal_that_was_read_and_has_no_time_says_exactly_that()
    {
        var f = Station();
        f.CollectorExecs = LogAnalyzer.Dfir.Auth.OperationAudit.CollectorExecs.Empty;
        var c = Check(f, "S05");
        Assert.Equal((ControlStatus.Nedeterminat, UndeterminedCause.Necunoscuta), (c.Status, c.Cause));
        Assert.StartsWith("Jurnalul aplicației a fost citit, dar nu are nicio oră notată înainte de acest control", c.Detail);
        Assert.Contains("Ultima oră înregistrată de aplicație: niciuna", c.Evidence);

        f.LatestAppRecordUtc = Now.AddMinutes(-3);
        Assert.Equal(ControlStatus.Conform, Check(f, "S05").Status);
    }

    [Fact]
    public void A18_never_says_that_there_are_no_archives_when_they_could_not_be_read()
    {
        static StationFacts WithLog(StationFacts f)
        {
            f.StationLevel = "SECRET";
            f.Coverage.Add(new ChannelCoverage("Security", Now.AddMonths(-2), 100, true, ""));
            return f;
        }
        const string none = "Pe stație nu există arhive";
        Assert.Contains(none, Check(WithLog(Station()), "A18").Detail);

        var f = WithLog(Failed(ControlEvaluator.SecurityArchivesSource, new UnauthorizedAccessException()));
        var reason = f.Gaps[0].Reason.Trim().TrimEnd('.');
        var c = Check(f, "A18");
        Assert.Equal(ControlStatus.DeVerificat, c.Status);
        Assert.Contains($"Nu se știe dacă pe stație există arhive Archive-Security-*.evtx: nu au putut fi citite ({reason}).", c.Detail);
        Assert.DoesNotContain(none, c.Detail);

        // the reading stopped after the first archive: the one that was read is counted, the others are not denied
        f.SecurityArchives.Add(new SecurityArchiveFact("Archive-Security-2.evtx", Now.AddMonths(-5), Now.AddMonths(-2).AddSeconds(-5), ""));
        Assert.Contains($"citirea arhivelor s-a oprit înainte de sfârșit ({reason}), deci pot exista și altele", Check(f, "A18").Detail);
    }

    [Theory]
    [InlineData("LogAnalyzer.Dfir.Windows/Audit/StationFacts.cs", ControlEvaluator.SecurityArchivesSource)]
    [InlineData("LogAnalyzer.Dfir.Windows/Audit/StationFacts.cs", ControlEvaluator.FolderRulesSource)]
    [InlineData("LogAnalyzer.App/ViewModels/StationControlViewModel.cs", ControlEvaluator.AppAuditSource)]
    public void The_checks_look_for_the_names_under_which_the_sources_are_read(string file, string source)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, file)))
            {
                Assert.Contains($"Try(facts, \"{source}\"", File.ReadAllText(Path.Combine(d.FullName, file)));
                return;
            }
        Assert.Fail(file + " was not found");
    }
}
