using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public sealed class AuditPolicyGapTests
{
    [Fact]
    public void The_reason_follows_the_rights_the_application_has()
    {
        var elevated = StationFactCollector.AuditPolicyGap(true);
        Assert.DoesNotContain("fără drepturi", elevated.Reason);
        Assert.Contains("deși aplicația rulează cu drepturi de administrator", elevated.Reason);
        Assert.Equal("nu poate fi citită fără drepturi de administrator", StationFactCollector.AuditPolicyGap(false).Reason);
    }
}
