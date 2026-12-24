using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public class TimelineCsvMeaningTests
{
    [Fact]
    public void The_file_says_in_romanian_what_the_time_means_and_keeps_the_stored_value()
    {
        var path = Path.Combine(Path.GetTempPath(), "ladfir_tl_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            TimelineCsv.Write(path, [new TimelineEvent { Time = Timestamp.Unknown(), Source = "USB", EvidenceId = "EV-1", Locator = "l", Summary = "s", TimeSemantics = "key last written" }]);
            Assert.Contains("ultima scriere a cheii de registru", File.ReadAllText(path));
            Assert.Equal("key last written", Assert.Single(TimelineCsv.Read(path)).TimeSemantics);
        }
        finally { File.Delete(path); }
    }
}
