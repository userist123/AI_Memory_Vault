using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.KeyGen;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The signed issue date (iat), the station clock around it and the recorded later date.</summary>
[Collection("LicenseGate")]
public sealed class LicenseIssueDateTests : IDisposable
{
    private const string Hw = "ABCD1234EFAB5678";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-iat-" + Guid.NewGuid().ToString("N"));
    private DateTime _now = Utc(2026, 6, 15, 12);

    public LicenseIssueDateTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        LicenseGate.Configure(null);
        _key.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static DateTime Utc(int y, int m, int d, int h = 0, int min = 0) => new(y, m, d, h, min, 0, DateTimeKind.Utc);
    private string Public => Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
    private string File_ => Path.Combine(_dir, "license.lic");

    private LicenseService Service() => new([Public], File_, () => Hw, StationPosture.Standalone, () => _now);

    private string Issue(DateTime expiry, DateTime issued) => LicenseService.SignV2(_key, Hw, expiry, "insula", "Unitatea X", issuedUtcDate: issued);

    private static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private string Raw(string iat)
    {
        var payload = Encoding.UTF8.GetBytes($"{{\"v\":2,\"id\":\"X1\",\"hw\":\"{Hw}\",\"exp\":\"2027-01-01\",\"product\":\"LogAnalyzer\",\"mod\":\"insula\",\"feat\":[\"control.station\"],\"holder\":\"H\"{iat}}}");
        return "LA2." + B64(payload) + "." + B64(_key.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    [Fact]
    public void A_signed_licence_carries_its_issue_date_today_by_default()
    {
        var before = DateTime.UtcNow.Date;
        Assert.Equal(LicenseCheck.Valid, Service().Check(Hw, LicenseService.SignV2(_key, Hw, before.AddYears(1), "insula", "H"), before, out var c));
        Assert.InRange(c!.IssuedUtcDate!.Value, before, DateTime.UtcNow.Date);
        Assert.Throws<ArgumentException>(() => Issue(Utc(2026, 1, 1), Utc(2026, 1, 2)));
    }

    [Fact]
    public void A_licence_without_iat_is_still_accepted_and_a_bad_iat_is_malformed()
    {
        Assert.Equal(LicenseCheck.Valid, Service().Check(Hw, Raw(""), _now, out var c));
        Assert.Null(c!.IssuedUtcDate);
        Assert.Equal(LicenseCheck.Valid, Service().Check(Hw, Raw(",\"iat\":\"2027-01-01\""), _now, out _));
        foreach (var bad in new[] { ",\"iat\":\"2027-01-02\"", ",\"iat\":\"15.06.2026\"", ",\"iat\":\"2026-6-1\"", ",\"iat\":20260101", ",\"iat\":null", ",\"iat\":\"2026-01-01\",\"iat\":\"2026-01-01\"" })
            Assert.Equal(LicenseCheck.Malformed, Service().Check(Hw, Raw(bad), _now, out _));
    }

    [Theory]
    [InlineData(13, 23, 59, false)]   // more than one day before 15 June 00:00
    [InlineData(14, 0, 0, true)]      // vendor a day ahead / around midnight UTC
    [InlineData(14, 23, 59, true)]
    public void Activation_with_a_clock_more_than_a_day_before_the_issue_date_is_refused(int day, int h, int min, bool accepted)
    {
        _now = Utc(2026, 6, day, h, min);
        var s = Service();
        Assert.Equal(accepted, s.ValidateAndSaveKey(Issue(Utc(2027, 6, 15), Utc(2026, 6, 15)), out var r));
        if (accepted) return;
        Assert.Equal(LicenseCheck.ClockBeforeIssue, r);
        Assert.False(File.Exists(File_));
        var message = s.ExplainRefusal(r);
        Assert.Contains("2026-06-13", message);
        Assert.Contains("2026-06-15", message);
        Assert.Contains("Corectați data", message);
    }

    [Fact]
    public void The_gate_never_measures_earlier_than_the_issue_date()
    {
        File.WriteAllText(File_, Issue(Utc(2027, 6, 15), Utc(2026, 6, 15)));
        _now = Utc(2020, 1, 1);   // dead CMOS battery: the saved licence still starts
        var s = Service();
        Assert.Equal(LicenseCheck.Valid, s.CheckSaved());
        LicenseGate.Configure(s, () => _now);
        Assert.Equal(Utc(2026, 6, 15), LicenseGate.EffectiveUtcNow);
    }

    [Fact]
    public void A_licence_expired_only_by_the_recorded_date_names_both_dates_and_a_way_out()
    {
        var s = Service();
        s.RaiseExpiryFloor(Utc(2030, 1, 1));
        var licence = Issue(Utc(2027, 6, 15), Utc(2026, 6, 15));
        Assert.False(s.ValidateAndSaveKey(licence, out var r));
        Assert.Equal(LicenseCheck.Expired, r);
        var message = s.ExplainRefusal(r);
        Assert.Contains("2026-06-15", message);
        Assert.Contains("2030-01-01", message);
        Assert.Contains("cereți vânzătorului", message);
        File.WriteAllText(File_, licence);
        Assert.Equal(LicenseCheck.Expired, s.CheckSaved());
        Assert.Equal(message, s.FloorExplanation(s.ExpiredClaims));
        // the way out the message names does work
        Assert.True(s.ValidateAndSaveKey(Issue(Utc(2030, 1, 1), Utc(2026, 6, 15)), out _));
        // expired by the station's own date too: no talk of the recorded date
        _now = Utc(2028, 1, 1);
        Assert.False(s.ValidateAndSaveKey(licence, out r));
        Assert.Equal(LicenseService.Explain(LicenseCheck.Expired), s.ExplainRefusal(r));
    }

    [Fact]
    public void The_vendor_path_works_from_a_fresh_key_pair()
    {
        var keyFile = Path.Combine(_dir, "vendor.key");
        var publicFile = Path.Combine(_dir, "vendor.pub");
        var licenceFile = Path.Combine(_dir, "out.lic");
        var log = new StringWriter();
        // the key pair KeyGen generates; its `license-keygen` command only adds the owner-only file (a Windows ACL, exercised by LicenseCliTests)
        var (privateKey, publicKey) = LogAnalyzer.Dfir.Reporting.ReportSignature.GenerateKey();
        File.WriteAllText(keyFile, privateKey);
        File.WriteAllText(publicFile, publicKey);
        var expiry = DateTime.UtcNow.Date.AddYears(1).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(0, LicenseCli.Sign(["license-sign", keyFile, "--hardware-id", Hw, "--expires", expiry, "--module", "insula", "--holder", "Unitatea X", "--out", licenceFile], log));
        var station = new LicenseService([File.ReadAllText(publicFile).Trim()], File_, () => Hw, StationPosture.Standalone);
        Assert.True(station.ValidateAndSaveKey(File.ReadAllText(licenceFile), out var r), r + " " + log);
        Assert.NotNull(station.VerifiedClaims!.IssuedUtcDate);
    }
}
