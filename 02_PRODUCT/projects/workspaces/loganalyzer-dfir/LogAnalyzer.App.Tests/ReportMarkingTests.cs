using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The marking proposed on every page: the confirmed scope first, then the level of the station; never a level nobody wrote.</summary>
[Collection(GlobalStateCollection.Name)]
public sealed class ReportMarkingTests : IDisposable
{
    public ReportMarkingTests() => LiveCase.ResetSessionScope();
    public void Dispose() { LiveCase.ResetSessionScope(); ReportMarking.Level = null; }

    private static CaseScope Scope(string marking) => new()
    {
        Purpose = "test", PeriodFromUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), PeriodToUtc = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero),
        SystemsInScope = ["TESTHOST"], Approver = "aprobator-1", LegalBasis = LegalBasis.Incident, Network = NetworkCategory.StandalonePc, Classification = ClassificationLevel.Unclassified,
        Marking = marking,
    };

    [Theory]
    [InlineData("SECRET DE SERVICIU", "SECRET DE SERVICIU")]
    [InlineData(" secret de serviciu ", "SECRET DE SERVICIU")]
    [InlineData("nivelul unității", "nivelul unității")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Without_a_confirmed_scope_the_level_of_the_station_is_proposed(string? level, string proposed)
    {
        ReportMarking.Level = () => level;
        Assert.Equal(proposed, ReportMarking.Proposed);
    }

    [Fact]
    public void The_marking_of_the_confirmed_scope_comes_first()
    {
        ReportMarking.Level = () => "SECRET DE SERVICIU";
        LiveCase.Configure(Scope("SECRET"));
        Assert.Equal("SECRET", ReportMarking.Proposed);
        LiveCase.ResetSessionScope();
        LiveCase.Configure(Scope(" "));
        Assert.Equal("SECRET DE SERVICIU", ReportMarking.Proposed);
    }
}
