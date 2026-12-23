using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// „NEDETECTAT” and „auditul era, cel mai probabil, dezactivat” are said only over records that cover the period of the case (tester P3-4, P3-6). In the case of the tester the System log
/// had two records of one evening and the Security log 11 records out of 991, and the report still said „NEDETECTAT” about the clearing of the logs and about the clock.
/// </summary>
public sealed class LogCoverTests
{
    private const string Tasks = "Microsoft-Windows-TaskScheduler/Operational", Firewall = "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall";
    private static readonly DateTime T0 = new(2026, 11, 10, 16, 0, 0, DateTimeKind.Utc);

    private static TimelineEvent Row(string source, string locator, DateTime utc, string id = "", params (string K, string V)[] f) => new()
    {
        Time = Timestamp.FromUtc(utc, "t", "test"), Source = source, EventId = id, EvidenceId = "EV-" + source, Locator = locator, Summary = "s",
        Fields = f.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase),
    };

    private static TimelineEvent Rec(string log, long number, double hours, string id = "4624", params (string K, string V)[] f) => Row("EventLog:" + log, $"EventRecordID={number}", T0.AddHours(hours), id, f);
    private static DateTimeOffset At(double hours) => new(T0.AddHours(hours));

    private static AntiForensicCheck Af(string id, IEnumerable<TimelineEvent> events, DateTimeOffset[]? serious = null, params EvidenceGap[] gaps) =>
        AntiForensics.Evaluate(events.ToList(), gaps, otherHighFindingTimesUtc: serious).Single(c => c.Id == id);

    /// <summary>As in the case of the tester: System has two records of the first evening; Security has 1001–1010 and 1991.</summary>
    private static List<TimelineEvent> Thin() =>
        [Rec("System", 501, 0, "7036"), Rec("System", 502, 0.05, "7036"), .. Enumerable.Range(0, 10).Select(i => Rec("Security", 1001 + i, 10 + i)), Rec("Security", 1991, 40)];

    private static List<TimelineEvent> Whole() => [.. Enumerable.Range(0, 40).SelectMany(i => new[] { Rec("System", 501 + i, i, "7036"), Rec("Security", 1001 + i, i) })];

    [Theory]
    [InlineData("AF01")]
    [InlineData("AF05")]
    public void Over_a_few_records_nobody_can_say_that_a_log_was_not_cleared_or_the_clock_not_changed(string id)
    {
        var thin = Af(id, Thin(), [At(20), At(39)]);
        Assert.Equal(AntiForensicResult.Undetermined, thin.Result);
        Assert.Contains("System are 2 înregistrări (", thin.Reason);                                   // how many, from when to when
        Assert.Contains("se oprește înaintea unei constatări grave", thin.Reason);

        var whole = Af(id, Whole(), [At(20), At(39)]);
        Assert.Equal(AntiForensicResult.NotDetected, whole.Result);
        Assert.Contains("System are 40 de înregistrări (", whole.Reason);
        Assert.Contains("fără lipsuri în numerotare", whole.Reason);
    }

    [Fact]
    public void The_missing_records_are_counted()
    {
        var af01 = Af("AF01", Thin());
        Assert.Contains("Security are 11 înregistrări (", af01.Reason);
        Assert.Contains("980 de înregistrări lipsesc între prima și ultima", af01.Reason);
        // one single number missing is enough
        Assert.Equal(AntiForensicResult.Undetermined, Af("AF01", Whole().Where(e => e.Locator != "EventRecordID=1020")).Result);
        // and rows without numbers (a CSV made by another program) do not say whether records are missing
        Assert.Contains("numerele înregistrărilor nu sunt în probe", Af("AF01", Whole().Select((e, i) => Row(e.Source, $"L{i}", e.Time.Utc!.Value.UtcDateTime, e.EventId))).Reason);
    }

    [Fact]
    public void The_records_between_an_archived_log_and_the_live_one_are_counted_and_an_older_backup_of_the_same_numbers_is_not()
    {
        TimelineEvent In(string file, long n, double h) => new() { Time = Timestamp.FromUtc(T0.AddHours(h), "t", "test"), Source = "EventLog:Security", EventId = "4624", EvidenceId = file, Locator = $"EventRecordID={n}", Summary = "s" };
        long Missing(params TimelineEvent[] e) => LogCover.MissingIn(LogCover.Files(e));
        Assert.Equal(97, Missing(In("A", 1, 0), In("A", 2, 1), In("B", 100, 2), In("B", 101, 3)));
        Assert.Equal(0, Missing(In("A", 1, 0), In("A", 2, 1), In("B", 3, 2), In("B", 4, 3)));
        Assert.Equal(0, Missing(In("A", 1, 0), In("A", 2, 1), In("B", 2, 1), In("B", 3, 2)));          // the same records in two copies
        Assert.Equal(0, Missing(In("A", 900, 0), In("A", 901, 1), In("B", 1, 2), In("B", 2, 3)));      // cleared in between: the numbers begin again
    }

    [Fact]
    public void A_log_that_begins_after_a_serious_finding_or_stops_long_before_the_others_does_not_cover_the_period()
    {
        List<TimelineEvent> late = [.. Whole(), Rec(Tasks, 1, 30, "200"), Rec(Tasks, 2, 39, "200")];
        var check = Af("AF12", late, [At(20)]);
        Assert.Equal(AntiForensicResult.Undetermined, check.Result);
        Assert.Contains("începe după o constatare gravă", check.Reason);
        Assert.Equal(AntiForensicResult.NotDetected, Af("AF12", late, [At(35)]).Result);
        Assert.Equal(AntiForensicResult.NotDetected, Af("AF12", late, [At(-24 * 400)]).Result);       // older than every journal of the case (a registry key of last year): none could reach it

        List<TimelineEvent> early = [.. Whole(), Rec(Tasks, 1, 0, "200"), Rec(Tasks, 2, 1, "200")];
        check = Af("AF12", early);
        Assert.Equal(AntiForensicResult.Undetermined, check.Result);
        Assert.Contains("se oprește cu peste o zi înaintea altor jurnale din caz", check.Reason);
    }

    [Theory]
    [InlineData("AF12", Tasks, "200")]
    [InlineData("AF16", Firewall, "2097")]
    [InlineData("AF11", "System", "7045")]
    public void Deleted_tasks_services_and_rules_are_denied_only_by_a_log_without_missing_records(string id, string log, string eventId)
    {
        var service = Row("Service", "Services[Good]", T0, "", ("DisplayName", "Good"), ("ImagePath", @"C:\x\good.exe"));
        (string, string)[] f = [("ServiceName", "Good"), ("ImagePath", @"C:\x\good.exe"), ("Action", "2")];
        Assert.Equal(AntiForensicResult.NotDetected, Af(id, [service, Rec(log, 1, 0, eventId, f), Rec(log, 2, 1, eventId, f)]).Result);
        var holes = Af(id, [service, Rec(log, 1, 0, eventId, f), Rec(log, 9, 1, eventId, f)]);
        Assert.Equal(AntiForensicResult.Undetermined, holes.Result);
        Assert.Contains("7 înregistrări lipsesc", holes.Reason);
    }

    [Fact]
    public void A_file_that_was_not_read_is_not_said_to_be_sound()
    {
        var failed = new EvidenceGap("System.evtx", EvidenceStatus.Failed, "fișierul nu a putut fi deschis", "", "", "");
        foreach (var id in new[] { "AF02", "AF03", "AF04" })
        {
            Assert.Equal(AntiForensicResult.NotDetected, Af(id, Whole()).Result);
            var check = Af(id, Whole(), null, failed);
            Assert.Equal(AntiForensicResult.Undetermined, check.Result);
            Assert.Contains("System.evtx", check.Reason);
        }
        // read in part: the numbers of the rest are not known
        Assert.Equal(AntiForensicResult.Undetermined, Af("AF04", Whole(), null, failed with { Status = EvidenceStatus.Partial, Reason = "înregistrări care nu au putut fi citite: 3" }).Result);
        Assert.Contains("fișierul „System.evtx” nu a fost citit întreg", Af("AF01", Whole(), null, failed).Reason);
    }

    [Fact]
    public void The_disk_journal_denies_only_what_it_reaches()
    {
        string made = "0x" + T0.AddDays(-300).ToFileTimeUtc().ToString("x16");
        var usn = Row("USN", "USN=1", T0.AddHours(10), "", ("JournalId", made), ("FileName", "x.txt"), ("Reason", "Close"));
        var on = Row("SystemConfig", "PrefetchParameters", T0, "", ("EnablePrefetcher", "3"));
        Assert.Equal(AntiForensicResult.NotDetected, Af("AF06", [.. Whole(), usn, on], [At(20)]).Result);
        var late = Af("AF06", [.. Whole(), usn, on], [At(5)]);
        Assert.Equal(AntiForensicResult.Undetermined, late.Result);
        Assert.Contains("jurnalul începe după o constatare gravă", late.Reason);
        Assert.Equal(AntiForensicResult.Undetermined, Af("AF06", [.. Whole(), usn]).Result);          // whether Windows still makes .pf files is not known

        Assert.Equal(AntiForensicResult.NotDetected, Af("AF07", [.. Whole(), usn]).Result);
        Assert.Equal(AntiForensicResult.Undetermined, Af("AF07", [usn]).Result);                       // compared with nothing
    }

    [Fact]
    public void Registry_audit_and_program_paths_deny_only_what_they_can_show()
    {
        var other = Af("AF09", [Rec("Security", 1, 0, "4657", ("ObjectName", @"\REGISTRY\MACHINE\SOFTWARE\X"))]);
        Assert.Equal(AntiForensicResult.Undetermined, other.Result);                                   // the keys of the logs may not have been watched
        Assert.Contains("nu se știe însă dacă acele chei erau urmărite", other.Reason);

        var run = new TimelineEvent { Time = Timestamp.FromUtc(T0, "t", "test"), Source = "EventLog:Security", EventId = "4688", EvidenceId = "EV-S", Locator = "EventRecordID=1", Summary = "s", Path = @"C:\Windows\System32\svchost.exe" };
        var list = new TimelineEvent { Time = Timestamp.FromUtc(T0, "t", "test"), Source = "Amcache", EvidenceId = "EV-A", Locator = "a", Summary = "s", Path = @"c:\program files\app\app.exe" };
        var few = Af("AF13", [run]);
        Assert.Equal(AntiForensicResult.Undetermined, few.Result);
        Assert.Contains("(Security 4688)", few.Reason);
        Assert.Contains("Amcache, ShimCache) nu sunt în caz", few.Reason);
        Assert.Equal(AntiForensicResult.NotDetected, Af("AF13", [run, list]).Result);
    }

    [Fact]
    public void Missing_records_are_not_an_audit_policy_that_was_off()
    {
        var gap = Assert.Single(AuditCoverage.Gaps(Thin()), g => g.Artifact.Contains("4688"));
        Assert.Contains("din 991 de înregistrări consecutive lipsesc 980: nu se poate spune dacă auditul era oprit", gap.Reason);
        Assert.DoesNotContain("cel mai probabil", gap.Reason);
        Assert.Contains("subcategoria de audit era, cel mai probabil, dezactivată", Assert.Single(AuditCoverage.Gaps(Whole()), g => g.Artifact.Contains("4688")).Reason);

        // some events of the kind, in few hours: they may be missing too; and no empty „(cele mai frecvente: )”
        List<TimelineEvent> some = [.. Whole(), Rec("Security", 1041, 0, "4688")];
        var partial = Assert.Single(AuditCoverage.Gaps(some), g => g.Artifact.Contains("4688"));
        Assert.EndsWith("auditul nu a fost continuu", partial.Reason);
        Assert.DoesNotContain("cele mai frecvente", partial.Reason);
        partial = Assert.Single(AuditCoverage.Gaps(some.Where(e => e.Locator != "EventRecordID=1020").ToList()), g => g.Artifact.Contains("4688"));
        Assert.EndsWith("sau restul evenimentelor sunt printre înregistrările lipsă (din 41 de înregistrări consecutive lipsește una)", partial.Reason);
    }
}
