using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    public class SessionIndicatorsCountTests
    {
        [Fact]
        public void One_alert_with_one_indicator_is_written_in_the_singular() =>
            Assert.Equal("1 alertă, 1 indicator extras din text (neverificat)", SessionIndicators.Collect([new DetectedIssue { Explanation = "203.0.113.9" }]).Summary);
    }
}
