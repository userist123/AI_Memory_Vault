using System;
using System.IO;
using System.Linq;
using LogAnalyzer.Core.Services;
using LogAnalyzer.LicenseManager;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>K2/K3: reserved rights are marked and not issued by default; the seller's rules refuse what must not be issued; the register is safe CSV.</summary>
public sealed class LicenseIssueTests : IDisposable
{
    private const string Hwid = "ABCD1234EFAB5678";
    private static readonly DateTime Today = new(2026, 12, 22);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-issue-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    [Fact]
    public void Reserved_rights_are_marked_accepted_and_not_issued_by_default()
    {
        Assert.Equal([LicenseFeatures.IntelOnline, LicenseFeatures.UpdateOnline], LicenseFeatures.Reserved);
        foreach (var f in LicenseFeatures.Reserved)
        {
            Assert.True(LicenseFeatures.IsAllowedFor("continent", f));   // compatibility
            Assert.DoesNotContain(f, LicenseFeatures.IssueDefaultFor("continent"));
            Assert.EndsWith("(rezervat, fără funcție în această versiune)", LicenseFeatures.DisplayName(f), StringComparison.Ordinal);
            var choice = LicenseIssue.Choices("continent").Single(c => c.Id == f);
            Assert.True(choice.Allowed);
            Assert.False(choice.ByDefault);
        }
        Assert.All(LicenseFeatures.All, f => Assert.NotEqual(f, LicenseFeatures.DisplayName(f)));
    }

    [Fact]
    public void Expiry_presets_and_a_past_custom_date_is_refused()
    {
        Assert.Equal(Today.AddDays(30), LicenseIssue.Expiry(ExpiryPreset.Trial30Days, null, Today, out _));
        Assert.Equal(Today.AddYears(1), LicenseIssue.Expiry(ExpiryPreset.OneYear, null, Today, out _));
        Assert.Equal(Today.AddYears(2), LicenseIssue.Expiry(ExpiryPreset.TwoYears, null, Today, out _));
        Assert.Equal(Today.AddDays(5), LicenseIssue.Expiry(ExpiryPreset.Custom, Today.AddDays(5), Today, out _));
        Assert.Null(LicenseIssue.Expiry(ExpiryPreset.Custom, Today.AddDays(-1), Today, out var error));
        Assert.Contains("din viitor", error, StringComparison.Ordinal);
        Assert.Null(LicenseIssue.Expiry(ExpiryPreset.Custom, null, Today, out _));
    }

    [Theory]
    [InlineData("XYZ", "H")]
    [InlineData(Hwid, "")]
    [InlineData(Hwid, "   ")]
    [InlineData(Hwid, "A\tB")]
    public void A_bad_hardware_id_or_holder_is_refused(string hw, string holder) =>
        Assert.NotNull(LicenseIssue.Problem(hw, holder, "insula", ["case.local"]));

    [Fact]
    public void A_complete_request_has_no_problem_and_no_right_at_all_has_one()
    {
        Assert.Null(LicenseIssue.Problem(Hwid, "Unitatea X", "insula", ["case.local"]));
        Assert.NotNull(LicenseIssue.Problem(Hwid, "Unitatea X", "insula", []));
    }

    [Fact]
    public void The_register_gets_one_line_per_licence_and_neutralises_formulas_and_line_breaks()
    {
        var path = Path.Combine(_dir, "reg.csv");
        var ledger = new LicenseLedger(path);
        ledger.Append(new IssuedLicense(Today, "=HYPERLINK(\"x\")", Hwid, Today.AddYears(1), "LA2.a.b", "rând unu\nrând doi"));
        ledger.Append(new IssuedLicense(Today, "Unitatea X, Sibiu", Hwid, Today.AddYears(1), "LA2.c.d", ""));
        Assert.Equal(3, File.ReadAllLines(path).Length);
        var rows = ledger.ReadAll().ToList();
        Assert.StartsWith("'=", rows[0].Client, StringComparison.Ordinal);
        Assert.Equal("rând unu rând doi", rows[0].Notes);
        Assert.Equal("Unitatea X, Sibiu", rows[1].Client);
    }
}
