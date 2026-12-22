using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A source that is not there is told as absent, missing or refused, as the collector established it.</summary>
public sealed class C3GapTests
{
    [Theory]
    [InlineData(SourceAbsence.NotInConfiguration, "nu există pe această stație")]
    [InlineData(SourceAbsence.Missing, "lipsește, deși ar trebui să existe")]
    [InlineData(SourceAbsence.AccessRefused, "acces refuzat")]
    [InlineData(SourceAbsence.Undetermined, "nu poate stabili")]
    public void The_gap_says_why_the_source_is_not_there(SourceAbsence absence, string said)
    {
        var gap = GapWording.Of("X", EvidenceStatus.NotAvailable, ["x: fișierul nu există"], true, true, absence);
        Assert.Contains(said, gap.Impact);
        if (absence != SourceAbsence.NotInConfiguration) Assert.DoesNotContain("nu există pe această stație", gap.Impact);
    }

    [Theory]
    [InlineData(0, 2, "Client", SourceAbsence.NotInConfiguration)]
    [InlineData(3, 2, "Client", SourceAbsence.Missing)]
    [InlineData(3, 4, "Client", SourceAbsence.Undetermined)]
    [InlineData(3, 2, "Server", SourceAbsence.Undetermined)]
    [InlineData(null, 2, "Client", SourceAbsence.Undetermined)]
    public void Prefetch_should_exist_only_when_the_configuration_says_so(int? enabled, int? sysMain, string type, SourceAbsence expected) =>
        Assert.Equal(expected, PrefetchCollector.PrefetchAbsence(enabled, sysMain, type));

    [Theory]
    [InlineData(false, false, true, SourceAbsence.NotInConfiguration)]
    [InlineData(true, false, true, SourceAbsence.Missing)]
    [InlineData(true, false, false, SourceAbsence.AccessRefused)]
    [InlineData(true, true, true, SourceAbsence.Undetermined)]
    public void A_missing_firewall_log_is_missing_only_when_logging_is_on(bool on, bool rejected, bool elevated, SourceAbsence expected) =>
        Assert.Equal(expected, FirewallLogCollector.FirewallAbsence(on, rejected, elevated));

    [Fact]
    public void A_refused_folder_is_not_told_as_a_folder_that_does_not_exist()
    {
        Assert.Equal(SourceState.Refused, SourceProbe.Folder("x", _ => throw new UnauthorizedAccessException()));
        Assert.Equal(SourceState.NotThere, SourceProbe.Folder("x", _ => throw new DirectoryNotFoundException()));
        Assert.Equal(SourceState.There, SourceProbe.Folder(Path.GetTempPath()));
        var refused = DefenderDetectionHistoryCollector.Unreachable(SourceState.Refused, "x")!;
        Assert.Equal(SourceAbsence.AccessRefused, refused.Absence);
        Assert.DoesNotContain("nu există", refused.Errors[0]);
    }
}
