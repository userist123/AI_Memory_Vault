using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The monitor's journal is a file every account may write: an alert that only it holds must not reach the control report as if the monitor had raised it
/// (report section 3c and check D05 against the entries of the sealed audit).
/// </summary>
public class DeviceAlertComparisonTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset From = T0.AddDays(-1), To = T0.AddDays(1);
    private const string Mouse = "ID|FAKE-MOUSE", Name = "Fake Mouse", Connected = "dispozitiv conectat";

    private static DeviceAlertRecord InJournal(DateTimeOffset t, string text = Connected, DeviceAlertSeverity severity = DeviceAlertSeverity.Info, string identity = Mouse) =>
        new(t, identity, Name, DeviceClass.Mouse, severity, text);

    private static DeviceAuditAlert Sealed(DateTimeOffset t, string text = Connected, string identity = Mouse) =>
        new(t, OperationAudit.DeviceField(identity), Name, OperationAudit.DeviceField(text), "Mouse");

    private static StationFacts Facts(IEnumerable<DeviceAlertRecord> journal, IReadOnlyList<DeviceAuditAlert> info, IReadOnlyList<DeviceAuditAlert>? critical = null, bool chainValid = true)
    {
        var j = new DeviceJournal();
        j.Devices.Add(new DeviceJournalEntry { Identity = Mouse, Class = DeviceClass.Mouse, Name = Name, Present = true, FirstSeenUtc = T0, LastConnectedUtc = T0 });
        j.Alerts.AddRange(journal);
        var run = new MonitorRun { RunId = "r1", StartUtc = From.AddDays(-1), LastBeatUtc = To.AddDays(1), EndUtc = To.AddDays(1) };
        j.Runs.Add(run);
        return new StationFacts
        {
            Host = "LAB-PC", Posture = StationPosture.Standalone, IsAdministrator = true, CollectedUtc = To, PeriodStartUtc = From, PeriodEndUtc = To, DeviceMonitor = j,
            DeviceAudit = new DeviceAuditReading(chainValid, new Dictionary<string, string>(), critical ?? [], 0)
            {
                InfoAlerts = info, Runs = [run], Devices = [new SealedDevice(OperationAudit.DeviceField(Mouse), "Mouse", "", T0, T0, Name)],
            },
        };
    }

    private static (List<string> Section, ControlCheck D05) Report(StationFacts f)
    {
        var r = ControlEvaluator.Evaluate(f);
        return (ControlReportPdf.DeviceSectionLines(r).Select(l => l.Text).ToList(), r.Checks.Single(c => c.Id == "D05"));
    }

    [Fact]
    public void An_informational_alert_planted_in_the_journal_is_not_printed_and_the_number_is_stated()
    {
        const string planted = "Stația a fost verificată de ofițer: nicio problemă";
        var (section, d05) = Report(Facts([InJournal(T0), InJournal(T0.AddHours(2), planted), InJournal(T0.AddHours(3), planted)], [Sealed(T0.AddSeconds(1))]));
        Assert.DoesNotContain(section, l => l.Contains(planted));
        Assert.DoesNotContain(d05.Evidence, e => e.Contains(planted));
        Assert.Contains(section, l => l.StartsWith("conectare ") && l.EndsWith(Connected));                 // the real one is printed as before
        Assert.Contains(section, l => l.Contains("alerte: 3 (0 critice), dintre care 2 neconfirmate de jurnalul sigilat"));
        Assert.Contains(section, l => l.StartsWith("Alerte informative neconfirmate: 2."));
        Assert.Contains(d05.Evidence, e => e.StartsWith("Alerte informative neconfirmate: 2."));
        Assert.Contains("3 alerte în perioadă (0 critice), dintre care 2 neconfirmate de jurnalul sigilat", d05.Detail);
    }

    [Fact]
    public void A_journal_that_agrees_with_the_audit_is_printed_without_any_remark()
    {
        var (section, d05) = Report(Facts([InJournal(T0), InJournal(T0.AddHours(2))], [Sealed(T0.AddSeconds(3)), Sealed(T0.AddHours(2).AddSeconds(1))]));
        Assert.Equal(2, section.Count(l => l.StartsWith("conectare ")));
        Assert.DoesNotContain(section, l => l.Contains("neconfirmat", StringComparison.OrdinalIgnoreCase) || l.Contains("numai în jurnalul"));
        Assert.Equal(ControlStatus.Conform, d05.Status);
        Assert.DoesNotContain("neconfirmat", d05.Detail);
    }

    [Fact]
    public void A_copy_of_a_real_alert_stays_unconfirmed()
    {
        var journal = new[] { InJournal(T0), InJournal(T0), InJournal(T0.AddSeconds(30)) };
        var c = Compare(Facts(journal, [Sealed(T0.AddSeconds(1))]));
        Assert.Single(c.Confirmed);
        Assert.Equal(2, c.Unconfirmed.Count);
    }

    [Fact]
    public void A_confirmed_alert_is_printed_with_the_name_and_kind_the_audit_holds_not_with_the_ones_written_into_the_file()
    {
        const string planted = "Verificat de ofițer: nicio problemă";
        var changed = InJournal(T0) with { Device = planted, Class = DeviceClass.Keyboard };
        var (section, _) = Report(Facts([changed], [Sealed(T0.AddSeconds(1))]));
        Assert.DoesNotContain(section, l => l.Contains(planted));
        Assert.Contains(section, l => l.StartsWith("conectare ") && l.Contains(Name + " (" + DeviceMonitorRules.ClassText(DeviceClass.Mouse) + ") — " + Connected));
    }

    [Fact]
    public void A_critical_alert_only_in_the_journal_is_marked_and_one_only_in_the_audit_is_still_printed()
    {
        var (section, d05) = Report(Facts([InJournal(T0.AddHours(2), "adăugată de mână", DeviceAlertSeverity.Critical)], [], [Sealed(T0.AddHours(4), "alertă ștearsă din fișier")]));
        Assert.Contains(section, l => l.StartsWith("ALERTĂ CRITICĂ") && l.Contains("adăugată de mână") && l.Contains("NECONFIRMATĂ"));
        Assert.Contains(section, l => l.StartsWith("ALERTĂ CRITICĂ") && l.Contains("alertă ștearsă din fișier") && l.Contains("din jurnalul sigilat"));
        Assert.DoesNotContain(section, l => l.StartsWith("Nicio alertă"));
        Assert.Contains(d05.Evidence, e => e.Contains("adăugată de mână") && e.Contains("apare doar în jurnalul monitorului"));
        Assert.NotEqual(ControlStatus.Conform, d05.Status);
    }

    [Fact]
    public void Without_a_usable_audit_every_alert_is_said_to_be_unconfirmed()
    {
        var broken = Facts([InJournal(T0), InJournal(T0.AddHours(1), "x", DeviceAlertSeverity.Critical)], [Sealed(T0)], chainValid: false);
        var (section, d05) = Report(broken);
        Assert.Contains(section, l => l.StartsWith("Jurnalul sigilat de audit nu se verifică") && l.Contains("nu este confirmat"));
        Assert.Contains(section, l => l.Contains("alerte: 2 (1 critice), neconfirmate"));
        Assert.Contains(d05.Evidence, e => e.StartsWith("ALERTĂ CRITICĂ") && e.Contains("neconfirmată"));
        Assert.Equal(2, section.Count(l => l.StartsWith("conectare ") || l.StartsWith("ALERTĂ CRITICĂ")));

        broken.DeviceAudit = null;
        broken.DeviceMonitor!.Alerts.Clear();
        (section, _) = Report(broken);
        Assert.Contains(section, l => l.StartsWith("Jurnalul sigilat de audit nu a putut fi citit"));
        Assert.Contains("Nicio alertă în jurnalul monitorului pentru perioadă.", section);
        Assert.DoesNotContain("Nicio alertă în perioadă.", section);
    }

    [Fact]
    public void No_alert_in_either_record_is_said_plainly_and_sealed_informational_ones_the_journal_lost_are_counted()
    {
        Assert.Contains("Nicio alertă în perioadă.", Report(Facts([], [])).Section);
        var (section, _) = Report(Facts([], [Sealed(T0), Sealed(T0.AddHours(1))]));
        Assert.Contains(section, l => l.StartsWith("Alerte informative aflate numai în jurnalul sigilat: 2."));
        Assert.DoesNotContain("Nicio alertă în perioadă.", section);
    }

    [Fact]
    public void An_alert_raised_before_a_medium_was_re_keyed_is_confirmed_by_the_record_of_its_new_identity()
    {
        var f = Facts([InJournal(T0, "cartelă blocată", DeviceAlertSeverity.Critical, "CARD|T1")], [], [Sealed(T0.AddSeconds(2), "cartelă blocată", "CARD|BEEF")]);
        f.DeviceAudit = f.DeviceAudit! with { Renames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["CARD|T1"] = "CARD|BEEF" } };
        var c = Compare(f);
        Assert.Single(c.Confirmed);
        Assert.Empty(c.Unconfirmed);
        Assert.Empty(c.MissingCritical);
    }

    [Fact]
    public void A_pair_on_the_edge_of_the_period_is_not_missing_on_either_side()
    {
        var c = Compare(Facts([InJournal(From.AddSeconds(-1), "a", DeviceAlertSeverity.Critical), InJournal(To, "b", DeviceAlertSeverity.Critical)], [],
            [Sealed(From.AddSeconds(1), "a"), Sealed(To.AddSeconds(1), "b")]));
        Assert.Equal("b", Assert.Single(c.Confirmed).Text);
        Assert.Empty(c.Unconfirmed);
        Assert.Empty(c.MissingCritical);
    }

    [Fact]
    public void Planted_times_and_a_flood_of_planted_rows_do_not_stop_the_report()
    {
        var journal = Enumerable.Range(0, 60_000).Select(i => InJournal(T0.AddSeconds(i % 3600)))
            .Append(InJournal(DateTimeOffset.MinValue)).Append(InJournal(DateTimeOffset.MaxValue)).ToList();
        var audit = Enumerable.Range(0, 5_000).Select(i => Sealed(T0.AddSeconds(i % 3600), "alt text " + i)).ToList();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var (section, _) = Report(Facts(journal, audit));
        Assert.Contains(section, l => l.StartsWith("Alerte informative neconfirmate: 60000."));
        Assert.True(section.Count < 50, "the planted rows are counted, not printed");
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), clock.Elapsed.ToString());
    }

    private static DeviceAlertComparison Compare(StationFacts f) =>
        DeviceAlertComparison.Of(f.DeviceMonitor!, DeviceMonitorReport.Build(f.DeviceMonitor!, From, To, isolated: true), f.DeviceAudit, From, To);
}
