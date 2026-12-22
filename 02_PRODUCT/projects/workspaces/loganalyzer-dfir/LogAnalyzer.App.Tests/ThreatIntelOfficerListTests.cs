using System;
using System.IO;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A damaged officer list is not an empty one: the package is refused for that reason, not as signed by an unregistered publisher.</summary>
public class ThreatIntelOfficerListTests
{
    [Fact]
    public void A_damaged_officer_list_is_refused_with_the_reason_and_an_absent_one_is_empty()
    {
        var path = Path.Combine(Path.GetTempPath(), "officers_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            Assert.Empty(ThreatIntelFlows.PublishersOf(new OfficerStore(path)));
            File.WriteAllText(path, "{ nu este json");
            var ex = Assert.Throws<IOException>(() => ThreatIntelFlows.PublishersOf(new OfficerStore(path)));
            Assert.Contains("lista ofițerilor de securitate nu a putut fi citită", ex.Message);
        }
        finally { File.Delete(path); }
    }
}
