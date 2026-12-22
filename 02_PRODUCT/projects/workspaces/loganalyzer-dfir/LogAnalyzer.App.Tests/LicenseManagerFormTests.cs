using System;
using System.IO;
using System.Security.Cryptography;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.LicenseManager;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>License Manager: the key is compared with the compiled ones, a wrong computer date is named, nothing of the previous customer stays.</summary>
public sealed class LicenseManagerFormTests
{
    private static string Key() { using var k = ECDsa.Create(ECCurve.NamedCurves.nistP256); return Convert.ToBase64String(k.ExportSubjectPublicKeyInfo()); }

    [Fact]
    public void The_key_is_named_and_compared_with_the_compiled_keys()
    {
        var key = Key();
        var (trusted, text) = LicenseIssue.KeyNotice(key, [Key(), key]);
        Assert.True(trusted);
        Assert.Contains(ReportSignature.KeyId(key), text);
        Assert.False(LicenseIssue.KeyNotice(key, [Key()]).Trusted);
        Assert.Contains("va refuza licența", LicenseIssue.KeyNotice(key, [Key()]).Text);
        Assert.False(LicenseIssue.KeyNotice(key, []).Trusted);
        Assert.Contains("fără nicio cheie publică", LicenseIssue.KeyNotice(key, []).Text);
    }

    [Fact]
    public void A_computer_date_before_the_last_licence_in_the_register_is_named()
    {
        DateTime[] issued = [new(2026, 3, 1, 0, 0, 0, DateTimeKind.Utc), new(2026, 6, 15, 23, 0, 0, DateTimeKind.Utc)];
        Assert.Null(LicenseIssue.ClockNotice(issued, new DateTime(2026, 6, 15, 1, 0, 0, DateTimeKind.Utc)));
        Assert.Null(LicenseIssue.ClockNotice([], new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        var notice = LicenseIssue.ClockNotice(issued, new DateTime(2026, 6, 14, 0, 0, 0, DateTimeKind.Utc));
        Assert.Contains("2026-06-14", notice);
        Assert.Contains("2026-06-15", notice);
    }

    [Fact]
    public void The_form_drops_the_previous_licence_and_customer()
    {
        var code = File.ReadAllText(LicenseSavedRefusalTests.Source("LogAnalyzer.LicenseManager", "MainWindow.xaml.cs")).Replace("\r\n", "\n");
        Assert.Contains("private void Generate_Click(object sender, RoutedEventArgs e)\n    {\n        ClearIssued();", code);
        Assert.Contains("ClearCustomer();   // another request", code);
        Assert.Contains("ClearCustomer();\n        RefreshLedger();", code);
    }
}
