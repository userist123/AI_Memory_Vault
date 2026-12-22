using LogAnalyzer.Dfir.Language;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public sealed class RulesM2Tests
{
    [Fact]
    public void An_interval_with_one_unknown_end_says_so()
    {
        var t = new DateTimeOffset(2026, 3, 1, 10, 0, 0, TimeSpan.Zero);
        Assert.Contains("necunoscută", CaseClock.Between(null, t));
        Assert.Contains("necunoscută", CaseClock.Between(t, null));
        Assert.StartsWith("la ", CaseClock.Between(t, t));
    }
}
