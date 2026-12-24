using System.IO;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Check D05 and report section 3c when the monitor could not read its journal. The operator of an isolated station (administrator, without the sealing key) holds the file open, deletes a
/// row, kills the program, chooses the moment and the period: what the sealed audit proves is judged all the same. „The journal could not be read” takes away only the word „tampering”.
/// </summary>
public sealed class DeviceMonitorUnreadControlTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private const string Stick = "SN|0781:5567|FAKESN0009", StickName = "Fake Stick", Mouse = "SN|046D:C077|FAKEMOUSE", MouseName = "Fake Mouse";
    private const string NoNumber = "mediu de stocare fără număr de înregistrare", Connected = "dispozitiv conectat";
    private const string Held = "Jurnalul monitorului de dispozitive nu poate fi citit: fișierul este ținut de alt program.";

    private static MonitorRun Run(string id, DateTimeOffset start, DateTimeOffset last, bool stopped = false) => new() { RunId = id, StartUtc = start, LastBeatUtc = last, EndUtc = stopped ? last : null };

    /// <summary>The record sealed as soon as run <paramref name="run"/> finds that it cannot read its journal ("" = a record of an older version, without the id).</summary>
    private static SealedGap UnreadSince(DateTimeOffset at, string run = "") => new(at, at, DeviceJournalStore.UnreadSince) { RunId = run };

    /// <summary>The row of the stick in the file, as the run that saw it at <paramref name="seen"/> wrote it.</summary>
    private static DeviceJournalEntry StickRow(DateTimeOffset seen, DateTimeOffset? gone, string number = "") => new()
    {
        Identity = Stick, Class = DeviceClass.UsbStorage, Name = StickName, Serial = "FAKESN0009", FirstSeenUtc = seen, LastConnectedUtc = seen, LastDisconnectedUtc = gone, Present = gone is null,
        RegistrationNumber = number, ConfigManagerErrorCode = 0,
    };

    /// <summary>A journal file that knows the mouse (seen long ago, connected) and the given runs.</summary>
    private static DeviceJournal File_(params MonitorRun[] runs)
    {
        var j = new DeviceJournal { Runs = [.. runs.Select(r => r.Copy())] };
        j.Devices.Add(new DeviceJournalEntry { Identity = Mouse, Class = DeviceClass.Mouse, Name = MouseName, Present = true, FirstSeenUtc = T0.AddDays(-9), LastConnectedUtc = T0.AddDays(-9) });
        return j;
    }

    /// <summary>The sealed audit: the mouse, and a stick connected at <paramref name="stick"/> (null = none), with the records the monitor writes for a connection.</summary>
    private static DeviceAuditReading Audit(MonitorRun[] runs, SealedGap[] gaps, DateTimeOffset? stick = null, string number = "", DateTimeOffset? gone = null)
    {
        var a = new DeviceAuditReading(true, number.Length > 0 ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Stick] = number } : new Dictionary<string, string>(),
            stick is { } c && number.Length == 0 ? [new DeviceAuditAlert(c, Stick, StickName, NoNumber, "UsbStorage")] : [], 0)
        {
            Runs = runs, Gaps = gaps,
            Devices = [new SealedDevice(Mouse, "Mouse", "FAKEMOUSE", T0.AddDays(-9), T0.AddDays(-9), MouseName)],
        };
        if (stick is not { } t) return a;
        return a with
        {
            Devices = [.. a.Devices, new SealedDevice(Stick, "UsbStorage", "FAKESN0009", t, t, StickName)],
            InfoAlerts = number.Length > 0 ? [new DeviceAuditAlert(t, Stick, StickName, Connected, "UsbStorage")] : [],
            States = [new SealedDeviceState(t, Stick, "UsbStorage", 0, true)],
            Presence = gone is { } g ? [new SealedPresence(g, Stick, "UsbStorage", false, "user")] : [],
        };
    }

    private static (ControlCheck D05, List<string> Section) Report(DeviceJournal? journal, DeviceAuditReading audit, DateTimeOffset from, DateTimeOffset to,
        StationPosture posture = StationPosture.Standalone, string problem = "")
    {
        var r = ControlEvaluator.Evaluate(new StationFacts
        {
            Host = "LAB-PC", Posture = posture, IsAdministrator = true, CollectedUtc = to, PeriodStartUtc = from, PeriodEndUtc = to,
            DeviceMonitor = journal, DeviceMonitorProblem = problem, DeviceAudit = audit,
        });
        return (r.Checks.Single(c => c.Id == "D05"), ControlReportPdf.DeviceSectionLines(r).Select(l => l.Text).ToList());
    }

    /// <summary>The stick is named as a violation, and neither the check nor the section says that nothing was seen or that there was no alert.</summary>
    private static void AssertJudged(ControlCheck d, List<string> section)
    {
        Assert.Equal(ControlStatus.Neconform, d.Status);
        Assert.Contains(d.Evidence, e => e.StartsWith("ÎNCALCĂ REGULA") && e.Contains(StickName) && e.Contains("fără număr de înregistrare"));
        Assert.DoesNotContain("nu a văzut niciun", d.Detail);
        Assert.DoesNotContain("0 alerte", d.Detail);
        Assert.Contains(section, l => l.StartsWith("ÎNCALCĂ REGULA") && l.Contains(StickName));
        Assert.DoesNotContain(section, l => l.Contains("văzute în perioadă: 0 ") || l.Contains("încalcă regula: 0 "));
    }

    private static void AssertNoTamperingWord(ControlCheck d)
    {
        Assert.DoesNotContain(d.Evidence, e => e.StartsWith("NECONFORM:"));
        Assert.DoesNotContain("alterare", d.Detail);
    }

    // ---- the review's cases (R12B, HIGH 2) ---------------------------------------------------------------------------------------------------

    /// <summary>a) A stick without a number, connected while the monitor could not read its journal; the control later reads the file normally.</summary>
    [Theory]
    [InlineData("A")]
    [InlineData("")]
    public void A_stick_sealed_while_the_journal_was_unread_stays_a_violation_and_every_sentence_agrees(string id)
    {
        var a = Run("A", T0.AddSeconds(1), T0.AddHours(3));
        var b = Run("B", T0.AddHours(4), T0.AddHours(6));
        var audit = Audit([a, b], [UnreadSince(T0, id)], stick: T0.AddHours(1), gone: T0.AddHours(2));
        audit = audit with { Devices = [.. audit.Devices.Where(x => x.Identity == Stick)] };
        var file = new DeviceJournal { Runs = [b.Copy()] };                                                    // the file has nothing: only the audit knows the stick
        var (d, section) = Report(file, audit, T0.AddMinutes(-30), T0.AddHours(6));
        AssertJudged(d, section);
        AssertNoTamperingWord(d);
        Assert.Contains("o alertă în perioadă (1 critică)", d.Detail);
        Assert.Contains(d.Evidence, e => e.StartsWith("ALERTĂ CRITICĂ") && e.Contains(StickName));
        Assert.Contains(section, l => l.Contains("văzute în perioadă: 1 ") && l.Contains("încalcă regula: 1 ") && l.Contains("alerte: 1 (1 critică)"));
        Assert.Contains(d.Evidence, e => e.Contains(DeviceMonitorReport.FromSealedAuditText) && e.Contains("deconectat"));
        Assert.Equal(ControlStatus.DeVerificat, Report(file, audit, T0.AddMinutes(-30), T0.AddHours(6), StationPosture.Internet).D05.Status);
        Assert.Empty(file.Devices);                                                                             // the monitor's own content is not changed by the check
    }

    /// <summary>a) The same with a registered stick: nothing is broken, but the connection is named.</summary>
    [Fact]
    public void A_registered_stick_sealed_while_the_journal_was_unread_is_named_in_the_check_and_in_the_section()
    {
        var a = Run("A", T0.AddSeconds(1), T0.AddHours(3));
        var b = Run("B", T0.AddHours(4), T0.AddHours(6));
        // known and registered days ago: the file has its row, with the dates of then; run A had no journal, so it saw and sealed the stick as a new one
        var audit = Audit([a, b], [UnreadSince(T0, "A")], stick: T0.AddHours(1), number: "RN-7", gone: T0.AddHours(2));
        audit = audit with { Devices = [.. audit.Devices, new SealedDevice(Stick, "UsbStorage", "FAKESN0009", T0.AddDays(-5), T0.AddDays(-5), StickName)] };
        var file = File_(b);
        file.Devices.Add(StickRow(T0.AddDays(-5), T0.AddDays(-5).AddHours(1), "RN-7"));
        var (d, section) = Report(file, audit, T0.AddMinutes(-30), T0.AddHours(6));
        Assert.Equal(ControlStatus.DeVerificat, d.Status);
        AssertNoTamperingWord(d);
        Assert.Contains(d.Evidence, e => e.Contains(StickName) && e.Contains("RN-7"));
        Assert.Contains(section, l => l.Contains(StickName) && l.Contains("RN-7"));
        Assert.Contains(section, l => l.Contains("văzute în perioadă: 2 ") && l.Contains("încalcă regula: 0 "));
        // its row deleted from the file: the number was given while the journal could be written, so that is still tampering
        var (cut, _) = Report(File_(b), audit, T0.AddMinutes(-30), T0.AddHours(6));
        Assert.Equal(ControlStatus.Neconform, cut.Status);
        Assert.Contains(cut.Evidence, e => e.StartsWith("NECONFORM:") && e.Contains(Stick));
    }

    /// <summary>b) The period begins after the record of the unread journal; the program is killed and is back within two minutes of its last heartbeat.</summary>
    [Theory]
    [InlineData("A")]
    [InlineData("")]
    public void A_period_chosen_after_the_unread_record_and_a_quick_restart_do_not_give_CONFORM(string id)
    {
        var a = Run("A", T0.AddSeconds(1), T0.AddHours(5));
        var b = Run("B", T0.AddHours(5).AddMinutes(1), T0.AddHours(6));
        var (from, to) = (T0.AddHours(2), T0.AddHours(6).AddMinutes(5));
        var (d, section) = Report(File_(b), Audit([a, b], [UnreadSince(T0, id)], stick: T0.AddHours(3)), from, to);
        AssertJudged(d, section);
        AssertNoTamperingWord(d);
        // the same time with nothing connected in it: the journal was not there, so the check is not CONFORM and says which time
        var (empty, none) = Report(File_(b), Audit([a, b], [UnreadSince(T0, id)]), from, to);
        Assert.Equal(ControlStatus.DeVerificat, empty.Status);
        AssertNoTamperingWord(empty);
        Assert.Contains(empty.Evidence, e => e.StartsWith("INTERVAL NEACOPERIT") && e.Contains("nu a avut jurnalul lui"));
        Assert.DoesNotContain(none, l => l.StartsWith("Acoperire: monitorul a rulat pe toată perioada"));
        // the period chosen after the alert too: the stick was still connected in it
        var (after, _) = Report(File_(b), Audit([a, b], [UnreadSince(T0, id)], stick: T0.AddHours(1)), from, to);
        Assert.Equal(ControlStatus.Neconform, after.Status);
        Assert.Contains(after.Evidence, e => e.StartsWith("ÎNCALCĂ REGULA") && e.Contains(StickName));
        // and the period of the next run, which did not find it any more
        var (later, _) = Report(File_(b), Audit([a, b], [UnreadSince(T0, id)], stick: T0.AddHours(1)), b.StartUtc.AddMinutes(1), to);
        Assert.Equal(ControlStatus.Conform, later.Status);
    }

    /// <summary>c) The start record of the unread run was refused and it died before its first heartbeat: the next run did read the file, so a row missing from it is a deleted row.</summary>
    [Theory]
    [InlineData("A")]
    [InlineData("")]
    public void A_row_deleted_from_the_run_after_the_unread_one_is_still_called_tampering(string id)
    {
        var b = Run("B", T0.AddMinutes(10), T0.AddHours(6));
        var (from, to) = (T0.AddMinutes(20), T0.AddHours(6).AddMinutes(5));
        var (d, _) = Report(File_(b), Audit([b], [UnreadSince(T0, id)], stick: T0.AddHours(1), gone: T0.AddHours(2)), from, to);
        Assert.Equal(ControlStatus.Neconform, d.Status);
        Assert.Contains(d.Evidence, e => e.StartsWith("NECONFORM:") && e.Contains(StickName) && e.Contains("rând șters"));
        // the same with nothing left in the file: no sentence says that nothing was seen or that there was no alert
        var alone = Audit([b], [UnreadSince(T0, id)], stick: T0.AddHours(1), gone: T0.AddHours(2));
        var (bare, _) = Report(new DeviceJournal { Runs = [b.Copy()] }, alone with { Devices = [.. alone.Devices.Where(x => x.Identity == Stick)] }, from, to);
        Assert.Equal(ControlStatus.Neconform, bare.Status);
        Assert.DoesNotContain("nu a văzut niciun", bare.Detail);
        Assert.Contains("o alertă în perioadă (1 critică)", bare.Detail);
    }

    /// <summary>The same through a real sealed audit: the records as the running monitor writes them, read back by the reader the control uses.</summary>
    [Fact]
    public void The_records_of_a_real_sealed_audit_name_the_stick_its_user_and_the_violation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p3-" + Guid.NewGuid().ToString("N"));
        try
        {
            var svc = new AuthService(dir);
            var at = DateTimeOffset.UtcNow;
            const string user = @"LAB-PC\user";
            svc.AuditOperation(null, OperationAudit.DeviceMonitorStarted, OperationAudit.DeviceMonitorRunDetail("A", "pornit"));
            svc.AuditOperation(null, OperationAudit.DeviceMonitorGap, OperationAudit.DeviceMonitorGapDetail("A", at, at, DeviceJournalStore.UnreadSince));
            svc.AuditOperation(null, OperationAudit.DeviceFirstSeen, OperationAudit.DeviceFirstSeenDetail(Stick, "UsbStorage", StickName, "FAKESN0009", at, user: user, classifier: DeviceScope.ClassifierVersion));
            svc.AuditOperation(null, OperationAudit.DeviceStateChanged, OperationAudit.DeviceStateChangedDetail(Stick, "UsbStorage", 0, true));
            svc.AuditOperation(null, OperationAudit.DeviceAlertCritical, OperationAudit.DeviceAlertCriticalDetail(Stick, "UsbStorage", StickName, NoNumber) + "; user=" + user + "; popup=da");
            var audit = OperationAudit.ReadDeviceMonitor(svc.AuditPath, svc.VerifyAudit().Status == LogAnalyzer.Dfir.Case.ChainStatus.Valid);
            Assert.True(audit.ChainValid);
            var (d, section) = Report(new DeviceJournal(), audit, at.AddHours(-1), at.AddHours(1));
            AssertJudged(d, section);
            AssertNoTamperingWord(d);
            Assert.Contains(d.Evidence, e => e.StartsWith("ÎNCALCĂ REGULA") && e.Contains("utilizator la conectare: " + user) && e.Contains("FAKESN0009") && e.Contains("conectat"));
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    // ---- the journal held at the time of the control (the older one) ---------------------------------------------------------------------------

    [Fact]
    public void A_sealed_alert_of_a_medium_without_number_is_named_while_the_journal_is_held()
    {
        var a = Run("A", T0, T0.AddHours(6));
        var (d, section) = Report(new DeviceJournal { UnreadReason = Held }, Audit([a], [], stick: T0.AddHours(1)), T0.AddMinutes(-30), T0.AddHours(6), problem: Held);
        AssertJudged(d, section);
        Assert.Contains("ținut de alt program", d.Detail);
        Assert.Contains(d.Evidence, e => e.StartsWith("ALERTĂ CRITICĂ") && e.Contains(StickName) && e.Contains(NoNumber));
        Assert.Equal(ControlStatus.DeVerificat, Report(new DeviceJournal { UnreadReason = Held }, Audit([a], [], stick: T0.AddHours(1)), T0.AddMinutes(-30), T0.AddHours(6), StationPosture.Internet, Held).D05.Status);
        // a registered stick breaks nothing: the check stays undetermined, and the stick is named in both
        var (ok, okSection) = Report(new DeviceJournal { UnreadReason = Held }, Audit([a], [], stick: T0.AddHours(1), number: "RN-7"), T0.AddMinutes(-30), T0.AddHours(6), problem: Held);
        Assert.Equal((ControlStatus.Nedeterminat, UndeterminedCause.SursaNecitita), (ok.Status, ok.Cause));
        Assert.Contains(ok.Evidence, e => e.Contains(StickName) && e.Contains("RN-7"));
        Assert.Contains(okSection, l => l.Contains(StickName) && l.Contains("RN-7"));
        // the file was read but the waiting records were not: nothing compares it with the audit, so the kind and the number written in it do not count
        var forged = new DeviceJournal();
        forged.Devices.Add(StickRow(T0.AddHours(1), null, "RN-FALS"));
        forged.Devices[0].Class = DeviceClass.Mouse;
        var (unsure, unsureSection) = Report(forged, Audit([a], [], stick: T0.AddHours(1)), T0.AddMinutes(-30), T0.AddHours(6), problem: "Înregistrările în așteptare ale monitorului de dispozitive nu au fost citite: disc plin.");
        AssertJudged(unsure, unsureSection);
        Assert.DoesNotContain(unsure.Evidence, e => e.Contains("RN-FALS"));
        // an audit that does not verify proves nothing
        var (broken, _) = Report(new DeviceJournal { UnreadReason = Held }, Audit([a], [], stick: T0.AddHours(1)) with { ChainValid = false }, T0.AddMinutes(-30), T0.AddHours(6), problem: Held);
        Assert.Equal(ControlStatus.Nedeterminat, broken.Status);
        Assert.Empty(broken.Evidence);
    }

    [Fact]
    public void A_journal_that_was_deleted_does_not_make_the_report_say_that_the_monitor_never_ran()
    {
        var a = Run("A", T0, T0.AddHours(6));
        var (d, section) = Report(null, Audit([a], [], stick: T0.AddHours(1)), T0.AddMinutes(-30), T0.AddHours(6));
        AssertJudged(d, section);
        Assert.DoesNotContain(section, l => l.Contains("monitorul nu a rulat pe această stație"));
        var (nothing, _) = Report(null, Audit([a], []), T0.AddMinutes(-30), T0.AddHours(6));
        Assert.Equal(ControlStatus.Nedeterminat, nothing.Status);
        Assert.DoesNotContain("monitorul nu a rulat pe această stație", nothing.Detail);
        // no journal and no sealed record of a monitor: it never ran
        Assert.Contains("monitorul nu a rulat pe această stație", Report(null, Audit([], []) with { Devices = [] }, T0, T0.AddHours(6)).D05.Detail);
        // the same facts judged again give the same answer
        var facts = new StationFacts { Host = "LAB-PC", Posture = StationPosture.Standalone, IsAdministrator = true, CollectedUtc = T0.AddHours(6), PeriodStartUtc = T0, PeriodEndUtc = T0.AddHours(6), DeviceAudit = Audit([a], [], stick: T0.AddHours(1)) };
        var first = ControlEvaluator.Evaluate(facts).Checks.Single(c => c.Id == "D05");
        var second = ControlEvaluator.Evaluate(facts).Checks.Single(c => c.Id == "D05");
        Assert.Equal((first.Status, first.Detail), (second.Status, second.Detail));
        Assert.Equal(first.Evidence, second.Evidence);
    }

    // ---- the normal cases next to them --------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_journal_that_was_read_and_has_no_device_still_says_that_nothing_was_seen()
    {
        var b = Run("B", T0, T0.AddHours(6));
        var (d, section) = Report(new DeviceJournal { Runs = [b.Copy()] }, Audit([b], []) with { Devices = [] }, T0, T0.AddHours(6));
        Assert.Equal(ControlStatus.DeVerificat, d.Status);
        Assert.Contains("nu a văzut niciun mediu", d.Detail);
        Assert.DoesNotContain("fără jurnalul lui", d.Detail);
        Assert.Contains(section, l => l.Contains("văzute în perioadă: 0 "));
        Assert.Contains(section, l => l.StartsWith("Acoperire: monitorul a rulat pe toată perioada"));
    }

    [Theory]
    [InlineData("B")]
    [InlineData("")]
    public void A_journal_unread_for_a_minute_accuses_nobody_and_a_row_deleted_afterwards_is_still_found(string id)
    {
        var b = Run("B", T0, T0.AddHours(6));
        SealedGap[] gaps = [UnreadSince(T0, id), new SealedGap(T0, T0.AddMinutes(1), DeviceJournalStore.UnreadRead + " (ce s-a văzut a fost ținut în memorie și adăugat după citire)") { RunId = id }];
        var (d, _) = Report(File_(b), Audit([b], gaps), T0, T0.AddHours(6));
        Assert.Equal(ControlStatus.DeVerificat, d.Status);
        AssertNoTamperingWord(d);
        Assert.DoesNotContain("a pierdut evenimente", d.Detail);
        Assert.Contains(d.Evidence, e => e.StartsWith("MONITOR FĂRĂ JURNAL"));
        Assert.DoesNotContain(d.Evidence, e => e.StartsWith("INTERVAL PIERDUT"));
        Assert.Equal(ControlStatus.Conform, Report(File_(b), Audit([b], gaps), T0.AddMinutes(5), T0.AddHours(6)).D05.Status);
        var (cut, _) = Report(File_(b), Audit([b], gaps, stick: T0.AddSeconds(30), gone: T0.AddHours(1)), T0, T0.AddHours(6));
        Assert.Contains(cut.Evidence, e => e.StartsWith("NECONFORM:") && e.Contains(StickName));
    }

    [Fact]
    public void Two_runs_in_one_day_that_read_their_journal_are_compared_as_before()
    {
        var a = Run("A", T0, T0.AddHours(2), stopped: true);
        var b = Run("B", T0.AddHours(3), T0.AddHours(6));
        var audit = Audit([a, b], [], stick: T0.AddHours(1), number: "RN-7", gone: T0.AddHours(1).AddMinutes(5));
        var file = File_(a, b);
        file.Devices.Add(StickRow(T0.AddHours(1), T0.AddHours(1).AddMinutes(5), "RN-7"));
        file.Alerts.Add(new DeviceAlertRecord(T0.AddHours(1), Stick, StickName, DeviceClass.UsbStorage, DeviceAlertSeverity.Info, Connected));
        var (d, _) = Report(file, audit, T0, T0.AddHours(6));
        Assert.Equal(ControlStatus.DeVerificat, d.Status);                                                      // the hour between the runs
        AssertNoTamperingWord(d);
        Assert.Contains(d.Evidence, e => e.StartsWith("INTERVAL NEACOPERIT: monitorul nu a rulat"));
        Assert.DoesNotContain(d.Evidence, e => e.StartsWith("MONITOR FĂRĂ JURNAL") || e.Contains(DeviceMonitorReport.FromSealedAuditText));
        var (cut, _) = Report(File_(a, b), audit, T0, T0.AddHours(6));
        Assert.Equal(ControlStatus.Neconform, cut.Status);
        Assert.Contains(cut.Evidence, e => e.StartsWith("NECONFORM:") && e.Contains(StickName));
    }

    [Fact]
    public void A_number_given_later_ends_the_violation_and_leaves_the_alert()
    {
        var a = Run("A", T0, T0.AddHours(3));
        var b = Run("B", T0.AddHours(4), T0.AddHours(6));
        // the next run met the stick again: a new row, sealed as a new device, and the officer gave it a number
        var audit = Audit([a, b], [UnreadSince(T0)], stick: T0.AddHours(1), gone: T0.AddHours(2)) with { LastRegistration = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [Stick] = "RN-9" } };
        audit = audit with { Devices = [.. audit.Devices, new SealedDevice(Stick, "UsbStorage", "FAKESN0009", T0.AddHours(5), T0.AddHours(5), StickName)] };
        var file = File_(b);
        file.Devices.Add(StickRow(T0.AddHours(5), null, "RN-9"));
        var (d, section) = Report(file, audit, T0, T0.AddHours(6));
        Assert.Equal(ControlStatus.DeVerificat, d.Status);
        AssertNoTamperingWord(d);
        Assert.Contains(d.Evidence, e => e.StartsWith("ALERTĂ CRITICĂ") && e.Contains(StickName));
        Assert.Contains(section, l => l.Contains("văzute în perioadă: 2 ") && l.Contains("încalcă regula: 0 ") && l.Contains("alerte: 1 (1 critică)"));
    }

    [Fact]
    public void A_medium_that_is_not_the_one_its_number_was_given_to_stays_a_violation_when_only_the_audit_saw_it()
    {
        var a = Run("A", T0, T0.AddHours(3));
        var b = Run("B", T0.AddHours(4), T0.AddHours(6));
        var audit = Audit([a, b], [UnreadSince(T0)], stick: T0.AddHours(1), number: "RN-7", gone: T0.AddHours(2));
        audit = audit with
        {
            InfoAlerts = [], CriticalAlerts = [new DeviceAuditAlert(T0.AddHours(1), Stick, StickName, DeviceMonitorRules.MediumNotRegisteredAlertText, "UsbStorage")],
            Devices = [.. audit.Devices, new SealedDevice(Stick, "UsbStorage", "FAKESN0009", T0.AddDays(-5), T0.AddDays(-5), StickName)],
        };
        var file = File_(b);
        file.Devices.Add(StickRow(T0.AddDays(-5), T0.AddDays(-5).AddHours(1), "RN-7"));
        var (d, _) = Report(file, audit, T0, T0.AddHours(6));
        Assert.Equal(ControlStatus.Neconform, d.Status);
        AssertNoTamperingWord(d);
        Assert.Contains(d.Evidence, e => e.StartsWith("ÎNCALCĂ REGULA") && e.Contains(StickName));
    }

    // ---- which run the record belongs to -------------------------------------------------------------------------------------------------------

    [Fact]
    public void The_unwritten_time_ends_when_another_run_starts_and_the_run_is_told_by_its_id()
    {
        var a = Run("A", T0.AddMinutes(3), T0.AddHours(1));
        var b = Run("B", T0.AddHours(2), T0.AddHours(3));
        var own = Assert.Single(DeviceJournalStore.Unwritten([UnreadSince(T0, "A")], [a, b]));                 // the start of A was sealed minutes later
        Assert.Equal((T0, b.StartUtc), (own.FromUtc, own.ToUtc));
        Assert.True(own.IsOf(a));
        Assert.False(own.IsOf(b));
        Assert.True(own.Holds(T0.AddMinutes(30)));
        Assert.False(own.Holds(b.StartUtc));
        // the start of A never reached the audit: B is not taken for it
        Assert.Equal(b.StartUtc, Assert.Single(DeviceJournalStore.Unwritten([UnreadSince(T0, "A")], [b])).ToUtc);
        // without the id only a run that began with the record is its own: the strict side
        Assert.Equal(a.StartUtc, Assert.Single(DeviceJournalStore.Unwritten([UnreadSince(T0)], [a, b])).ToUtc);
        Assert.Equal(b.StartUtc, Assert.Single(DeviceJournalStore.Unwritten([UnreadSince(T0)], [Run("A", T0.AddSeconds(5), T0.AddHours(1)), b])).ToUtc);
        // read later by the same run: nothing was left unwritten; the late reading of another run does not count for it
        Assert.Empty(DeviceJournalStore.Unwritten([UnreadSince(T0, "A"), new SealedGap(T0, T0.AddMinutes(5), DeviceJournalStore.UnreadRead) { RunId = "A" }], [a, b]));
        Assert.Single(DeviceJournalStore.Unwritten([UnreadSince(T0, "A"), new SealedGap(T0, T0.AddMinutes(5), DeviceJournalStore.UnreadRead) { RunId = "B" }], [a, b]));
        // the run after it is not excused from the comparison of the runs
        Assert.Empty(DeviceMonitorCoverage.CrossCheck([b.Copy()], [a, b], T0, T0.AddHours(3), [UnreadSince(T0, "A")]));
        Assert.Contains(DeviceMonitorCoverage.CrossCheck([], [a, b], T0, T0.AddHours(3), [UnreadSince(T0, "A")]), x => x.Contains(DeviceMonitorReport.UtcText(b.StartUtc)));
    }

    /// <summary>The start a finished run could not seal is not sealed by a later one: dated then, it would stretch the finished run over the time in between.</summary>
    [Fact]
    public void The_start_of_a_finished_run_is_not_sealed_as_a_start_by_the_next_one()
    {
        var dir = Path.Combine(Path.GetTempPath(), "p3-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            PendingSealStore Store() => new(dir, _ => new StoreAclResult(true, []));
            var id = Guid.NewGuid().ToString("N");
            var writer = Store();
            writer.Load();
            var start = new PendingSeal { Id = id, Event = OperationAudit.DeviceMonitorStarted, Detail = OperationAudit.DeviceMonitorRunDetail("run-A", "pornit") };
            Assert.Null(writer.Save([start]).Problem);
            Assert.Equal(OperationAudit.DeviceMonitorStarted, start.Event);                                    // the run itself still seals it as its start
            var back = Assert.Single(Store().Load().Entries);
            Assert.Equal((id, OperationAudit.DeviceMonitorGap, true), (back.Id, back.Event, back.Restored));
            Assert.Contains("mon=run-A", back.Detail);
            Assert.Contains(PendingSealStore.StartNotSealed, back.Detail);
            Assert.Equal(back.Detail, Assert.Single(Store().Load().Entries).Detail);
            // put into the file by hand: records of a run and a registration number never wait there, so they are not sealed
            var planted = new[] { OperationAudit.DeviceMonitorStarted, OperationAudit.DeviceMonitorHeartbeat, OperationAudit.DeviceMonitorStopped, OperationAudit.DeviceRegistrationChanged };
            File.WriteAllText(Path.Combine(dir, PendingSealStore.FileName), "{\"entries\":[" + string.Join(",", planted.Select(e =>
                "{\"event\":\"" + e + "\",\"detail\":\"mon=run-A; identity=X; new=RN-1\",\"id\":\"" + Guid.NewGuid().ToString("N") + "\"}")) + "]}");
            var (entries, problem) = Store().Load();
            Assert.Empty(entries);
            Assert.Contains("nevalide", problem);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
