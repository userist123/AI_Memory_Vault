using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>One clock for a case: the same moment reads the same on every computer that analyses or prints it.</summary>
public sealed class CaseClockTests
{
    private static readonly TimeZoneInfo Bucharest = TimeZoneInfo.FindSystemTimeZoneById("Europe/Bucharest");
    private static readonly DateTimeOffset T = new(2026, 11, 11, 22, 43, 0, TimeSpan.Zero);

    [Fact]
    public void A_time_is_told_in_the_zone_of_the_case_with_utc_in_brackets_and_only_once_in_a_utc_case()
    {
        using (CaseClock.Use(Bucharest)) Assert.Equal("2026-11-12 00:43 (UTC 2026-11-11 22:43)", CaseClock.At(T));
        using (CaseClock.Use(TimeZoneInfo.Utc)) Assert.Equal("2026-11-11 22:43 UTC", CaseClock.At(T));
        Assert.Equal("ora necunoscută", CaseClock.At(null));
    }

    [Fact]
    public void A_span_prints_one_time_when_there_is_only_one()
    {
        using var clock = CaseClock.Use(TimeZoneInfo.Utc);
        Assert.Equal("2026-11-11 22:43 UTC", CaseClock.Span(T, T.AddSeconds(20)));
        Assert.Equal("2026-11-11 22:43 UTC", CaseClock.Span(null, T));
        Assert.Equal("2026-11-11 22:43 UTC – 2026-11-11 23:43 UTC", CaseClock.Span(T, T.AddHours(1)));
        Assert.Equal("ora necunoscută", CaseClock.Span(null, null));
    }

    [Fact]
    public async Task The_clock_holds_in_the_tasks_the_analysis_starts_and_ends_with_it()
    {
        var before = CaseClock.Zone;
        var other = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        using (CaseClock.Use(Bucharest))
        {
            Assert.Equal(Bucharest.Id, await Task.Run(() => CaseClock.Zone.Id));
            using (CaseClock.Use(other)) Assert.Equal(other.Id, CaseClock.Zone.Id);
            Assert.Equal(Bucharest.Id, CaseClock.Zone.Id);
        }
        Assert.Equal(before, CaseClock.Zone);
        // two analyses at the same time do not hear each other's clock
        var both = await Task.WhenAll(Read(Bucharest), Read(other));
        Assert.Equal([Bucharest.Id, other.Id], both);

        static async Task<string> Read(TimeZoneInfo zone)
        {
            using var clock = CaseClock.Use(zone);
            await Task.Delay(20);
            return CaseClock.Zone.Id;
        }
    }

    [Theory]
    [InlineData("Europe/Bucharest", true)]
    [InlineData("", false)]
    [InlineData("  ", false)]
    [InlineData("Nicăieri/Nimic", false)]
    public void A_case_without_a_zone_this_computer_knows_says_so(string id, bool known) =>
        Assert.Equal(known, CaseClock.Of(new CaseInfo { CaseId = "C", Name = "n", Host = "LAB-PC", Timezone = id }).Known);
}
