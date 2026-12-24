using LogAnalyzer.Dfir.Analysis;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Client and server share build numbers: the installation type or the edition decides which Windows it is.</summary>
public class WindowsNameTests
{
    private static readonly DateTimeOffset Collected = new(2026, 12, 22, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(26100, "ServerDatacenter", "Server", "Windows Server 2025")]
    [InlineData(26100, "ServerStandard", "", "Windows Server 2025")]
    [InlineData(26100, "Professional", "Client", "Windows 11 24H2")]
    [InlineData(17763, "ServerStandard", "Server Core", "Windows Server 2019")]
    [InlineData(20348, "ServerDatacenter", "", "Windows Server 2022")]
    [InlineData(14393, "ServerStandard", "", "Windows Server 2016")]
    [InlineData(19045, "ServerRdsh", "Client", "Windows 10 22H2")]
    public void The_name_follows_the_installation_type(int build, string edition, string type, string name) =>
        Assert.Equal(name, WindowsLifecycle.NameOf(build, edition, type));

    [Fact]
    public void A_server_gets_its_own_end_of_support_and_never_the_client_date()
    {
        var s = WindowsLifecycle.Evaluate(26100, "ServerDatacenter", Collected, "Server");
        Assert.Equal((LifecycleState.Current, "Windows Server 2025", new DateOnly(2034, 11, 14)), (s.State, s.Name, s.EndOfServicing!.Value));
        Assert.Equal(LifecycleState.Near, WindowsLifecycle.Evaluate(14393, "ServerStandard", Collected).State);
        var unknown = WindowsLifecycle.Evaluate(25398, "ServerDatacenter", Collected);
        Assert.Equal((LifecycleState.UnknownEdition, (DateOnly?)null), (unknown.State, unknown.EndOfServicing));
    }

    [Theory]
    [InlineData("EnterpriseS", "2029-10-09")]
    [InlineData("IoTEnterpriseS", "2034-10-10")]
    public void Long_term_editions_are_not_given_the_consumer_date(string edition, string end) =>
        Assert.Equal(DateOnly.Parse(end, System.Globalization.CultureInfo.InvariantCulture), WindowsLifecycle.Evaluate(26100, edition, Collected, "Client").EndOfServicing);
}
