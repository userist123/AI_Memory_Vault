using System;
using System.IO;
using System.Security.Cryptography;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>K1: a valid licence that cannot be written is not "not a licence", and a failed write never loses the old one.</summary>
public sealed class LicenseSaveTests : IDisposable
{
    private const string Hwid = "ABCD1234EFAB5678";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-licsave-" + Guid.NewGuid().ToString("N"));

    public LicenseSaveTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _key.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private LicenseService Service(string path) => new([Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())], path, () => Hwid, StationPosture.Standalone);

    private string Issue(string holder = "Unitatea X") => LicenseService.SignV2(_key, Hwid, DateTime.UtcNow.Date.AddYears(1), "insula", holder);

    [Fact]
    public void A_valid_licence_that_cannot_be_written_says_so_with_the_path_and_not_the_licence()
    {
        var path = Path.Combine(_dir, "license.lic");
        Directory.CreateDirectory(path);   // the target cannot be replaced by a file
        var s = Service(path);
        var licence = Issue();
        Assert.False(s.ValidateAndSaveKey(licence, out var r));
        Assert.Equal(LicenseCheck.SaveFailed, r);
        Assert.Null(s.VerifiedClaims);
        var message = s.ExplainRefusal(r);
        Assert.StartsWith("Licența este validă, dar fișierul nu a putut fi salvat în " + path + ":", message, StringComparison.Ordinal);
        Assert.DoesNotContain(licence, message, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void A_new_licence_replaces_the_old_one_and_leaves_no_temporary_file()
    {
        var path = Path.Combine(_dir, "license.lic");
        var s = Service(path);
        Assert.True(s.ValidateAndSaveKey(Issue("Primul"), out _));
        var second = Issue("Al doilea");
        Assert.True(s.ValidateAndSaveKey(second, out _));
        Assert.Equal(second, File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_refused_licence_keeps_the_old_file()
    {
        var path = Path.Combine(_dir, "license.lic");
        var s = Service(path);
        var good = Issue();
        Assert.True(s.ValidateAndSaveKey(good, out _));
        Assert.False(s.ValidateAndSaveKey("LA2.AAAA.AAAA", out var r));
        Assert.NotEqual(LicenseCheck.SaveFailed, r);
        Assert.Equal(good, File.ReadAllText(path));
    }
}
