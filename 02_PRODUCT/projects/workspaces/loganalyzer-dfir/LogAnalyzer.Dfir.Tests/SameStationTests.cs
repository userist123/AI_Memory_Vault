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
    private void Import(string key, string type, string notes = "")
    {
        var original = Path.Combine(_lab.Dir, key + ".bin");
        File.WriteAllText(original, "imported-" + key);
        _lab.Ev[key] = _lab.Ws.ImportFile(original, "s", type, TemporalType.Historical, "Import", "1", notes: notes);
    }

    private EvidenceRef Row(string key, string source, string host, string user = "", double? minutes = 0, string path = Program, string? locator = null)
    {
        locator ??= "r=" + _lab.Events.Count;
        _lab.Events.Add(new TimelineEvent
        {
            Time = minutes is { } m ? Timestamp.FromUtc(VerificationLab.T0.AddMinutes(m).UtcDateTime, "", "test") : Timestamp.Unknown(), Source = source, EventId = source == Security ? "4688" : source == Sysmon ? "1" : "",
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

    /// <summary>A record of an event log, with its number.</summary>
    private EvidenceRef Record(string key, long number, string host, double minutes = 0, string source = Security) => Row(key, source, host, minutes: minutes, locator: "EventRecordID=" + number);

    [Theory]
    [InlineData(Security)]
    [InlineData("evtx")]        // a log taken by a remote package
    public void A_station_that_was_renamed_is_one_station(string type)
    {
        Import("sec", type); Import("bam", "system_hive");
        Record("sec", 41, "WIN-SETUP01", -600); Record("sec", 42, "WIN-SETUP01", -599); Record("sec", 43, "PC01", -500);
        Is(StandardState.Verified, Judge([Record("sec", 44, "PC01"), Row("bam", "BAM", "")]), "2 surse independente");
    }

    [Fact]
    public void A_station_renamed_twice_and_joined_to_a_domain_is_one_station()
    {
        Import("sec", Security); Import("bam", "system_hive");
        Record("sec", 1, "WIN-SETUP01", -600); Record("sec", 2, "TEMP01", -590); Record("sec", 3, "PC01", -580); Record("sec", 4, "PC01.lab.local", -570);
        Is(StandardState.Verified, Judge([Record("sec", 5, "PC01.lab.local"), Row("bam", "BAM", "")]), "2 surse independente");
    }

    [Fact]
    public void Two_stations_made_from_one_image_stay_two()
    {
        Import("sec", Security); Import("sys", Sysmon);
        Record("sec", 1, "WIN-SETUP01", -600); Record("sys", 1, "WIN-SETUP01", -600, Sysmon);   // both logs begin with the name of the image
        Is(StandardState.Supported, Judge([Record("sec", 2, "PC01"), Record("sys", 2, "PC02", source: Sysmon)]), "stații cu nume diferite (PC01, PC02)");
    }

    /// <summary>
    /// Review r15a, 2: PC01 and PC02 each have their own log, and a third one names first PC01, then only PC02. Whoever plants it would make one computer of the two, and what happened on one
    /// would „confirm” what happened on the other.
    /// </summary>
    [Theory]
    [InlineData("EventLog:ForwardedEvents", Security, Security, 1, 2, 3)]                       // the records of a collector of events, numbered by it
    [InlineData("EventLog:ForwardedEvents", "EventLog:ForwardedEvents", "EventLog:ForwardedEvents", 1, 2, 3)]
    [InlineData("EventLog:jurnal", Security, Security, 1, 2, 3)]                                // the same file under another name
    [InlineData(Security, Security, Security, 5000, 5001, 9000)]                                // each station has its own counter
    [InlineData(Security, Security, Security, 5000, 5001, 700)]
    [InlineData("evtx", Security, "EventLog:System", 1, 2, 3)]                                  // two channels in one file
    [InlineData("csv", Security, Security, 1, 2, 3)]                                            // a merged table
    [InlineData("csv", "CSV", "CSV", 1, 2, 3)]
    public void A_log_gathered_from_two_stations_does_not_make_them_one(string type, string firstChannel, string secondChannel, long one, long two, long three)
    {
        Import("sec", Security); Import("sys", Sysmon); Import("third", type);
        Record("third", one, "PC01", -60, firstChannel); Record("third", two, "PC01", -50, firstChannel); Record("third", three, "PC02", 5, secondChannel);
        Is(StandardState.Supported, Judge([Record("sec", 10, "PC01"), Record("sys", 20, "PC02", 5, Sysmon)]), "stații cu nume diferite (PC01, PC02)");
    }

    [Theory]
    [InlineData("EventRecordID=2;occurrence=2", 5)]     // a number that repeats: two counters
    [InlineData("r=3", 5)]                              // no number
    [InlineData("EventRecordID=3", -55)]                // the numbers say „after”, the time says „before”
    public void Numbers_and_times_that_do_not_agree_show_no_rename(string locator, double minutes)
    {
        Import("sec", Security); Import("sys", Sysmon); Import("third", Security);
        Record("third", 1, "PC01", -60); Record("third", 2, "PC01", -50); Row("third", Security, "PC02", minutes: minutes, locator: locator);
        Is(StandardState.Supported, Judge([Record("sec", 10, "PC01", -52), Record("sys", 20, "PC02", 5, Sysmon)]), "stații cu nume diferite (PC01, PC02)");
    }

    [Theory]
    [InlineData("WIN-SETUP01", -400)]           // the old name in another log, after the new one appeared
    [InlineData("WIN-SETUP01.lab.local", -500)] // at the same moment, with a domain
    [InlineData("PC01", -650)]                  // the new name in another log, before the old one ended
    [InlineData("WIN-SETUP01", null)]           // at a time that is not known
    public void A_record_of_any_other_source_that_shows_both_computers_at_once_ends_the_rename(string name, int? minutes)
    {
        Import("sec", Security); Import("bam", "system_hive"); Import("other", "powershell_transcript");
        Record("sec", 41, "WIN-SETUP01", -600); Record("sec", 42, "PC01", -500);
        Row("other", "PowerShellTranscript", name, minutes: minutes, path: @"C:\Windows\System32\cmd.exe");
        Is(StandardState.Supported, Judge([Record("sec", 43, "PC01"), Row("bam", "BAM", "")]), "nu se știe de pe ce stație", "WIN-SETUP01");
    }

    [Theory]
    [InlineData("system_hive", "", false)]
    [InlineData("software_hive", "", false)]
    [InlineData("system_hive", "Sursă istorică (copie VSS). Importat de operator din: x", true)]    // an older copy of the same hive
    public void With_the_registry_of_two_computers_in_the_case_two_names_are_two_computers(string type, string notes, bool one)
    {
        Import("sec", Security); Import("bam", type); Import("second", type, notes);
        Record("sec", 41, "WIN-SETUP01", -600); Record("sec", 42, "PC01", -500);
        Is(one ? StandardState.Verified : StandardState.Supported, Judge([Record("sec", 43, "PC01"), Row("bam", "BAM", "")]));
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
