using LogAnalyzer.Dfir.Detection;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

public sealed partial class ThreatIntelPackagesTests
{
    /// <summary>In %TEMP% a process of the same account that is not elevated could swap the verified rules before the engine read them.</summary>
    [Fact]
    public void The_rules_the_engine_reads_are_kept_in_the_store_not_in_the_temporary_folder()
    {
        var (s, _) = Approved();
        using var active = s.LoadActive(Cms, P.Trust(), P.Trusted);      // its lock is given back before the folder is deleted
        Assert.StartsWith(Path.Combine(s.Root, "Snapshot") + Path.DirectorySeparatorChar, active.RulesRoot);
    }

    [Fact]
    public void A_package_file_that_another_program_holds_open_is_said_to_be_unreadable()
    {
        var (s, _) = Approved();
        foreach (var name in new[] { "active.json", "history.jsonl" })
            using (new FileStream(Path.Combine(s.Root, name), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var held = s.LoadActive(Cms, P.Trust(), P.Trusted, Snap);
                Assert.Null(held.RulesRoot);
                Assert.Contains("nu poate fi citit", held.Problem);
            }
    }
}
