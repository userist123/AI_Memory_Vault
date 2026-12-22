using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A journal that cannot be read takes away only what needs it: what the sealed audit alone proves stays a finding (check D05).</summary>
public sealed class DeviceMonitorSealedProofTests
{
    private static readonly DateTimeOffset T0 = new(2027, 3, 1, 8, 0, 0, TimeSpan.Zero);
    private const string Unread = "Jurnalul monitorului de dispozitive nu poate fi citit: fișierul este ținut de alt program.";

    private static ControlCheck D05(DeviceAuditAlert? alert, StationPosture posture = StationPosture.Standalone, string problem = Unread, bool chainValid = true, bool noJournal = false)
    {
        var f = new StationFacts
        {
            Host = "LAB-PC", Posture = posture, IsAdministrator = true, CollectedUtc = T0.AddDays(1), PeriodStartUtc = T0.AddDays(-1), PeriodEndUtc = T0.AddDays(1),
            DeviceMonitor = noJournal ? null : new DeviceJournal(), DeviceMonitorProblem = noJournal ? "" : problem,
            DeviceAudit = new DeviceAuditReading(chainValid, new Dictionary<string, string>(), alert is null ? [] : [alert], 0),
        };
        return ControlEvaluator.Evaluate(f).Checks.Single(c => c.Id == "D05");
    }

    private static DeviceAuditAlert Clone => new(T0, "ID|FAKE", "Fake Stick", DeviceMonitorRules.CloneAlertText, "UsbStorage");
    private static DeviceAuditAlert Forbidden => new(T0, "ID|FAKE2", "Fake Modem", "placă: " + DeviceMonitorRules.ForbiddenClassAlertSuffix, "Modem");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_sealed_clone_or_forbidden_alert_stays_NECONFORM_without_the_journal(bool missing)
    {
        foreach (var alert in new[] { Clone, Forbidden })
        {
            var check = D05(alert, noJournal: missing);
            Assert.Equal(ControlStatus.Neconform, check.Status);
            Assert.Contains(check.Evidence, e => e.Contains(alert.Device));
            Assert.Contains(missing ? "lipsește" : "ținut de alt program", check.Detail);
            Assert.DoesNotContain("monitorul nu a rulat", check.Detail);
        }
        Assert.Equal(ControlStatus.DeVerificat, D05(Clone, StationPosture.Internet, noJournal: missing).Status);
    }

    [Fact]
    public void Without_a_sealed_proof_an_unread_journal_stays_NEDETERMINAT()
    {
        Assert.Equal(ControlStatus.Nedeterminat, D05(null).Status);
        Assert.Equal(ControlStatus.Nedeterminat, D05(Clone, chainValid: false).Status);
        Assert.Equal(ControlStatus.Nedeterminat, D05(null, noJournal: true).Status);
    }
}
