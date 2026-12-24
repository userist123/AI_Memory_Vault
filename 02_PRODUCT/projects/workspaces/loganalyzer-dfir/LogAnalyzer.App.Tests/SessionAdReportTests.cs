using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 6: the AD / station reports say „nothing” only about what was read, in real UTC, with their scope and every finding.</summary>
public sealed class SessionAdReportTests
{
    private static readonly DateTime At = new(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);

    private static string Html(AdReportScope scope, bool isolated) => System.Net.WebUtility.HtmlDecode(new AdAuditHtmlReportService().GenerateHtmlReport(
        new AdAuditSummary { TotalAdEventsAnalyzed = scope.EventsRead }, new StandaloneSamSummary(), [], [], [], [], isolated, scope));

    private static string Csv(AdReportScope scope, IEnumerable<StandaloneSamFinding> local, IEnumerable<KerberosAdFinding>? kerberos = null) =>
        new AdAuditReportService().GenerateCsvReport(new AdAuditSummary { TotalAdEventsAnalyzed = scope.EventsRead }, kerberos ?? [], [],
            new StandaloneSamSummary { UsbStorageEventsCount = local.Count() }, local, scope);

    [Fact]
    public void Nothing_read_is_not_evaluated_never_nothing_found()
    {
        var none = AdReportScope.From([], 0);
        foreach (var text in new[] { Html(none, true), Html(none, false), Csv(none, []) })
        {
            Assert.Contains(AdReportScope.NotLoaded, text);
            Assert.DoesNotContain("nu au găsit", text);
            Assert.DoesNotContain("Nicio conectare", text);
        }
    }

    [Fact]
    public void A_security_log_without_kerberos_says_so_and_the_limit_is_stated()
    {
        var scope = AdReportScope.From([new ParsedEvent { EventId = 4624, ProviderName = "Microsoft-Windows-Security-Auditing", TimeCreated = At.ToLocalTime() }], 60000);
        foreach (var text in new[] { Html(scope, false), Csv(scope, []) })
        {
            Assert.Contains("1 din 60.000", text);
            Assert.Contains("limita de 50.000", text);
            Assert.Contains("2026-03-01 10:00:00 UTC", text);
            Assert.Contains(AdReportScope.NoKerberos, text);
        }
    }

    [Fact]
    public void The_csv_holds_the_local_and_usb_findings_and_real_utc_times()
    {
        var csv = Csv(AdReportScope.CountOnly(5), [new StandaloneSamFinding { FindingType = "Stick USB", Timestamp = At.ToLocalTime() }],
            [new KerberosAdFinding { AttackType = "x", Timestamp = At.ToLocalTime() }]);
        Assert.Contains("Stick USB", csv);
        Assert.Contains("Dispozitive de stocare USB văzute în evenimente,1", csv);
        Assert.Equal(2, csv.Split("2026-03-01 10:00:00 UTC").Length - 1);
    }
}
