using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Verification;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// „Coroborată” means the same thing on the same station (review 2026-12-23, H2): two sources count only when they are from one computer, and two runs of a program at different
/// times or by different accounts prove that it was run there, not when and not by whom.
/// </summary>
public sealed class SameStationTests : IDisposable
{
    private readonly VerificationLab _lab = new();
    public void Dispose() => _lab.Dispose();

    private const string Program = @"C:\Users\ana\AppData\Local\x.exe";
    private const string Security = "EventLog:Security", Sysmon = "EventLog:Microsoft-Windows-Sysmon/Operational";

    /// <summary>A file brought into the case from somewhere else: nothing but its own rows says which computer it is from.</summary>
    private void Import(string key, string type)
    {
        var original = Path.Combine(_lab.Dir, key + ".bin");
        File.WriteAllText(original, "imported-" + key);
        _lab.Ev[key] = _lab.Ws.ImportFile(original, "s", type, TemporalType.Historical, "Import", "1");
    }

    private EvidenceRef Row(string key, string source, string host, string user = "", double minutes = 0, string path = Program)
    {
        var locator = "r=" + _lab.Events.Count;
        _lab.Events.Add(new TimelineEvent
        {
            Time = Timestamp.FromUtc(VerificationLab.T0.AddMinutes(minutes).UtcDateTime, "", "test"), Source = source, EventId = source == Security ? "4688" : source == Sysmon ? "1" : "",
            EvidenceId = _lab.Ev[key].EvidenceId, Locator = locator, Summary = "x", TimeSemantics = "recorded", Host = host, User = user, Path = path,
        });
        return _lab.Ref(key, locator);
    }

    private FindingVerdict Judge(IReadOnlyList<EvidenceRef> refs, string title = "Program pornit din profilul unui utilizator", string description = "d", string rule = "X-RULE", string user = "")
    {
        var times = _lab.Events.Where(e => refs.Any(r => r.EvidenceId == e.EvidenceId && r.Locator == e.Locator)).Select(e => e.Time.Utc!.Value).ToList();
        _lab.Findings.Add(new Finding
        {
            FindingId = "F-1", RuleId = rule, Title = title, Description = description, User = user, Classification = Classification.Direct, Confidence = Confidence.Medium,
            FirstSeenUtc = times.Min(), LastSeenUtc = times.Max(), SemanticType = SemanticType.Execution, SupportingEvidence = refs.ToList(),
        });
        _lab.WriteAll();
        return Assert.Single(_lab.Verify().Findings);
    }

    private static void Is(StandardState expected, FindingVerdict v, params string[] says)
    {
        Assert.True(v.Verdict == expected, v.Verdict + " " + v.Reason);
        Assert.All(says, s => Assert.Contains(s, v.Reason));
    }

    // ---- the station ----

    [Theory]
    [InlineData("PC01", "PC02", StandardState.Supported, "stații cu nume diferite (PC01, PC02)")]
    [InlineData("PC01.a.local", "PC01.b.local", StandardState.Supported, "stații cu nume diferite")]    // one short name in two domains
    [InlineData("PC01", "pc01", StandardState.Verified, "2 surse independente")]
    [InlineData("PC01", "PC01.lab.local", StandardState.Verified, "2 surse independente")]      // one computer, named with and without its domain
    [InlineData("STATIE-CONTABIL", "statie-contabilitate.lab.local", StandardState.Verified, "2 surse independente")]   // the short name Windows cuts at 15 characters
    public void Two_sources_confirm_each_other_only_on_one_station(string first, string second, StandardState expected, string says)
    {
        Import("sec", "evtx"); Import("sys", "evtx");
        Is(expected, Judge([Row("sec", Security, first), Row("sys", Sysmon, second)]), says);
    }

    [Fact]
    public void A_row_that_names_no_station_proves_nothing_in_a_case_with_several()
    {
        Import("sec", "evtx"); Import("bam", "system_hive"); Import("other", "evtx");
        Row("other", Security, "PC02", path: @"C:\Windows\System32\cmd.exe");   // in the case, not cited
        Is(StandardState.Supported, Judge([Row("sec", Security, "PC01"), Row("bam", "BAM", "")]), "mai multe stații (PC01, PC02)", "BAM");
    }

    [Fact]
    public void A_row_that_names_no_station_is_of_the_only_one_in_the_case()
    {
        Import("sec", "evtx"); Import("bam", "system_hive");
        Row("sec", Security, "PC01", path: @"C:\Windows\System32\cmd.exe");
        Is(StandardState.Verified, Judge([Row("sec", Security, "PC01"), Row("bam", "BAM", "")]), "2 surse independente");
    }

    private void Scope(params string[] systems)
    {
        var s = TestScopes.Valid();
        _lab.Ws.ConfirmScope(new CaseScope
        {
            Purpose = s.Purpose, PeriodFromUtc = s.PeriodFromUtc, PeriodToUtc = s.PeriodToUtc, SystemsInScope = [.. systems], Approver = s.Approver, LegalBasis = s.LegalBasis,
            Network = s.Network, Classification = s.Classification,
        }, "test");
    }

    [Fact]
    public void In_a_case_opened_for_two_stations_two_files_that_name_none_may_be_of_two()
    {
        Scope("PC01", "PC02");
        Import("pf", "prefetch"); Import("bam", "system_hive");   // no log in the case: only its scope says that there are two
        Is(StandardState.Supported, Judge([Row("pf", "Prefetch", ""), Row("bam", "BAM", "")]), "cazul a fost deschis pentru 2 sisteme");
    }

    [Fact]
    public void One_station_written_in_two_ways_in_the_scope_is_one()
    {
        Scope("PC01", "pc01.lab.local");
        Import("sec", "evtx"); Import("bam", "system_hive");
        Is(StandardState.Verified, Judge([Row("sec", Security, "PC01.lab.local"), Row("bam", "BAM", "")]), "2 surse independente");
    }

    [Fact]
    public void What_was_collected_on_the_station_is_of_that_station_whatever_else_was_imported()
    {
        _lab.Evidence("sec"); _lab.Evidence("bam", "system_hive"); Import("other", "evtx");   // the case was opened on AUDITED
        Row("other", Security, "PC02");
        Is(StandardState.Verified, Judge([Row("sec", Security, "AUDITED"), Row("bam", "BAM", "")]), "2 surse independente");
    }

    [Fact]
    public void A_file_collected_here_does_not_confirm_a_log_brought_from_another_station()
    {
        _lab.Evidence("pf", "prefetch"); Import("sec", "evtx");
        Is(StandardState.Supported, Judge([Row("pf", "Prefetch", ""), Row("sec", Security, "PC02")]), "stații cu nume diferite (AUDITED, PC02)");
    }

    [Fact]
    public void One_object_by_the_key_of_the_rule_is_still_one_object_per_station()
    {
        Import("sec", "evtx"); Import("sys", "evtx");
        Is(StandardState.Supported, Judge([Row("sec", Security, "PC01"), Row("sys", Sysmon, "PC02")], rule: "PERSIST-SERVICE-USERPATH"), "stații cu nume diferite (PC01, PC02)");
    }

    [Fact]
    public void A_station_that_was_renamed_is_one_station()
    {
        Import("sec", "evtx"); Import("bam", "system_hive");
        Row("sec", Security, "WIN-SETUP01", minutes: -600); Row("sec", Security, "PC01", minutes: -500);
        Is(StandardState.Verified, Judge([Row("sec", Security, "PC01"), Row("bam", "BAM", "")]), "2 surse independente");
    }

    [Fact]
    public void Two_stations_made_from_one_image_stay_two()
    {
        Import("sec", "evtx"); Import("sys", "evtx");
        Row("sec", Security, "WIN-SETUP01", minutes: -600); Row("sys", Sysmon, "WIN-SETUP01", minutes: -600);   // both logs begin with the name of the image
        Is(StandardState.Supported, Judge([Row("sec", Security, "PC01"), Row("sys", Sysmon, "PC02")]), "stații cu nume diferite (PC01, PC02)");
    }

    [Fact]
    public void A_log_that_gathers_the_records_of_two_stations_is_not_one_station()
    {
        Import("fwd", "evtx"); Import("bam", "system_hive");
        Row("fwd", Security, "PC01", minutes: -60); Row("fwd", Security, "PC02", minutes: -50); Row("fwd", Security, "PC01", minutes: -40);
        Is(StandardState.Supported, Judge([Row("fwd", Security, "PC01"), Row("bam", "BAM", "")]), "mai multe stații (PC01, PC02)");
    }

    [Fact]
    public void The_computer_named_by_a_jump_list_is_where_the_file_was_not_the_station_of_the_record()
    {
        Import("sec", "evtx"); Import("bam", "system_hive"); Import("jl", "jumplist_auto");
        Row("jl", "JumpList", "SRV-FISIERE", path: @"\\SRV-FISIERE\date\plan.docx");
        Is(StandardState.Verified, Judge([Row("sec", Security, "PC01"), Row("bam", "BAM", "")]), "2 surse independente");
    }

    // ---- the time and the account ----

    private const string OnlyTheRun = "coroborat este că programul a fost rulat pe stație";

    private (EvidenceRef, EvidenceRef) Runs(double apart, string firstUser = "", string secondUser = "")
    {
        _lab.Evidence("sec"); _lab.Evidence("sys");
        return (Row("sec", Security, "AUDITED", firstUser), Row("sys", Sysmon, "AUDITED", secondUser, apart));
    }

    [Fact]
    public void Two_runs_at_different_times_prove_the_run_and_not_the_time()
    {
        var (a, b) = Runs(24 * 60, @"LAB\ana", "ana");
        var v = Judge([a, b]);
        Is(StandardState.Verified, v, OnlyTheRun, "diferă, deci ora nu este coroborată");
        Assert.DoesNotContain("conturile", v.Reason);
    }

    [Fact]
    public void Two_runs_by_different_accounts_prove_the_run_and_not_the_person()
    {
        var (a, b) = Runs(0, @"LAB\ana", @"LAB\dan");
        var v = Judge([a, b]);
        Is(StandardState.Verified, v, OnlyTheRun, "conturile (ana, dan) diferă, deci contul nu este coroborat");
        Assert.DoesNotContain("orele", v.Reason);
    }

    [Fact]
    public void Different_times_and_accounts_are_both_said()
    {
        var (a, b) = Runs(24 * 60, "ana", "dan");
        Is(StandardState.Verified, Judge([a, b]), OnlyTheRun, "conturile (ana, dan) diferă, deci ora și contul nu sunt coroborate");
    }

    [Theory]
    [InlineData("Program pornit la 10:05", "d")]
    [InlineData("t", "A rulat între 2026-12-20 10:05:00 și 2026-12-21 10:05:00.")]
    [InlineData("t", "A rulat pe 20.12.2026.")]
    [InlineData("t", "A rulat pe 20 decembrie 2026.")]
    public void A_finding_that_tells_the_time_is_not_corroborated_by_runs_at_other_times(string title, string description)
    {
        var (a, b) = Runs(24 * 60);
        Is(StandardState.Supported, Judge([a, b], title, description), "arată ore diferite", OnlyTheRun);
    }

    [Theory]
    [InlineData("Contul dan a pornit un program", "d")]
    [InlineData("t", @"Pornit de LAB\ana.")]
    public void A_finding_that_names_the_account_is_not_corroborated_by_runs_of_other_accounts(string title, string description)
    {
        var (a, b) = Runs(0, @"LAB\ana", @"LAB\dan");
        Is(StandardState.Supported, Judge([a, b], title, description), "arată conturi diferite (ana, dan)", OnlyTheRun);
    }

    [Theory]
    [InlineData(@"LAB\ana", "ANA", 1)]                                  // one account, written with and without its domain; the clock of two sources is never exact
    [InlineData(@"LAB\ana", "ana@lab.local", 4)]
    [InlineData(@"LAB\ana", "S-1-5-21-1-2-3-1001", 0)]                  // a name and an identifier cannot be compared: nothing shows that they differ
    [InlineData("-", "ana", 0)]
    public void Sources_that_agree_on_the_time_and_the_account_corroborate_the_whole_finding(string first, string second, double apart)
    {
        var (a, b) = Runs(apart, first, second);
        var v = Judge([a, b], "Contul ana a pornit un program la 10:05", $"A rulat {Program}.");
        Is(StandardState.Verified, v, "2 surse independente");
        Assert.DoesNotContain("diferă", v.Reason);
    }

    [Fact]
    public void A_folder_or_a_version_in_the_text_is_neither_an_account_nor_a_time()
    {
        var (a, b) = Runs(24 * 60, "ana", "dan");
        Is(StandardState.Verified, Judge([a, b], "Program pornit din profil", $"A rulat {Program}, versiunea 10.0.19041.1, de la 192.168.1.20."), OnlyTheRun);
    }
}
