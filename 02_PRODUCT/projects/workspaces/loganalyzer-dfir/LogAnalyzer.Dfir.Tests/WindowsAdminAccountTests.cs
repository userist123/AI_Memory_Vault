using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// With „Protecția administratorului” on, Windows 11 itself makes the account admin_&lt;user&gt;: C02 and U07 say it may be that one and how to check, never that it
/// is, and no result changes because of the name (anyone can create an account called so).
/// </summary>
public sealed class WindowsAdminAccountTests
{
    private static LocalAccount Account(string name, int rid) => new(name, "S-1-5-21-1-2-3-" + rid, false, true, true, false, null, true, false, "");

    private static ControlCheck Run(string id, params LocalAccount[] accounts)
    {
        var f = new StationFacts { CollectedUtc = DateTimeOffset.UtcNow, Posture = StationPosture.Standalone,
                                   UsersRegister = new UsersRegister { Rows = [new UserRow { Person = "Ana Pop", Accounts = "ana", Clearance = "SECRET", ClearanceValidTo = "2099-01-01", LastTraining = "2026-12-01", PledgeSigned = "2026-12-01" }] } };
        foreach (var a in accounts) f.Accounts.Add(a);
        return ControlEvaluator.Evaluate(f).Checks.Single(c => c.Id == id);
    }

    [Theory]
    [InlineData("C02", ControlStatus.DeVerificat)]
    [InlineData("U07", ControlStatus.Neconform)]
    public void An_account_named_as_the_one_Windows_makes_gets_the_sentence_and_keeps_its_result(string id, ControlStatus expected)
    {
        var plain = Run(id, Account("ana", 1001), Account("dan", 1002));
        Assert.DoesNotContain("Protecția administratorului", plain.Detail);

        var c = Run(id, Account("ana", 1001), Account("admin_ana", 1002));
        Assert.Equal(expected, c.Status);
        Assert.Equal(plain.Status, c.Status);
        Assert.Contains("admin_ana: poate fi contul creat chiar de Windows 11", c.Detail);
        Assert.Contains("numele singur nu dovedește acest lucru", c.Detail);
        Assert.Contains("Securitate Windows → Protecția contului", c.Detail);

        Assert.Contains("„admin_” urmat de numele utilizatorului", CheckGuides.For(id).Meaning);
        Assert.Contains("Securitate Windows → Protecția contului", CheckGuides.For(id).Meaning);
    }

    [Theory]
    [InlineData("admin_ana", true)]
    [InlineData("ADMIN_Ana", true)]
    [InlineData("admin_", false)]
    [InlineData("administrator", false)]
    [InlineData("ana_admin_", false)]
    public void Only_a_name_that_starts_like_the_one_of_Windows_is_meant(string name, bool expected) => Assert.Equal(expected, ControlEvaluator.MayBeWindowsAdminAccount(name));

    [Fact]
    public void The_size_of_the_Security_log_is_attributed_to_the_Microsoft_baseline()
    {
        var f = new StationFacts { CollectedUtc = DateTimeOffset.UtcNow, Posture = StationPosture.Standalone };
        f.Settings["SecurityLog.MaxSizeMB"] = "20";
        f.Settings["SecurityLog.PolicyMaxSizeKB"] = StationFactCollector.Absent;   // read: no policy sets the size
        var a02 = ControlEvaluator.Evaluate(f).Checks.Single(c => c.Id == "A02");
        foreach (var text in new[] { a02.Recommendation, CheckGuides.For("A02").Meaning })
        {
            Assert.Contains("linia de bază de securitate Microsoft pentru Windows 11", text);
            Assert.Contains("196.608 KB", text);
            Assert.DoesNotContain("CIS", text);
        }
    }
}
