using System;
using System.IO;
using System.Security.Cryptography;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>K4: the „Despre și licență” window states only what was checked, also without a licence and on an expired one.</summary>
public sealed class AboutViewModelTests : IDisposable
{
    private const string Hwid = "ABCD1234EFAB5678";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-about-" + Guid.NewGuid().ToString("N"));

    public AboutViewModelTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _key.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private LicenseService Service() => new([Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())], Path.Combine(_dir, "license.lic"), () => Hwid, StationPosture.Standalone);

    private LicenseService Started(DateTime expiry)
    {
        File.WriteAllText(Path.Combine(_dir, "license.lic"), LicenseService.SignV2(_key, Hwid, expiry, "insula", "Unitatea X", ["case.local", "registers"]));
        var s = Service();
        s.CheckSaved();
        return s;
    }

    private AboutViewModel Model(LicenseService s, DateTime now, string? banner = null) => new(s, "verificată la pornire: semnat de X", banner, now, _dir, () => Hwid);

    [Fact]
    public void Without_a_licence_nothing_is_invented()
    {
        var vm = new AboutViewModel(Service(), null, null, DateTime.UtcNow, _dir, () => throw new HardwareIdUnavailableException("WMI indisponibil"));
        Assert.Equal("—", vm.Holder);
        Assert.Equal("—", vm.DaysLeft);
        Assert.Empty(vm.Rights);
        Assert.Contains("Nu există o licență verificată", vm.LicenseState, StringComparison.Ordinal);
        Assert.Equal("neverificată în această sesiune", vm.SignatureState);
        Assert.False(vm.CanCopyHardwareId);
        Assert.Equal("WMI indisponibil", vm.HardwareIdNotice);
        Assert.False(vm.HasNotices);
        Assert.Equal(LogAnalyzer.Dfir.Model.DfirInfo.ApplicationVersion, vm.Version);
    }

    [Fact]
    public void The_support_contact_of_the_build_is_shown_only_when_there_is_one()
    {
        var none = Model(Service(), DateTime.UtcNow);
        Assert.False(none.HasSupportContact);      // the test build has no contact: no row, nothing invented
        Assert.Null(none.SupportContact);
        var some = new AboutViewModel(Service(), null, null, DateTime.UtcNow, _dir, () => Hwid, "  suport@exemplu.invalid; tel. 000  ");
        Assert.True(some.HasSupportContact);
        Assert.Equal("suport@exemplu.invalid; tel. 000", some.SupportContact);

        var root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Directory.Build.props"))) root = Path.GetDirectoryName(root.TrimEnd(Path.DirectorySeparatorChar))!;
        var props = File.ReadAllText(Path.Combine(root, "Directory.Build.props"));
        Assert.Contains($"<_Parameter1>{AboutViewModel.SupportContactKey}</_Parameter1>", props);
        Assert.Contains($"$([MSBuild]::Escape($({AboutViewModel.SupportContactKey})))", props);   // the value of the variable is text, never MSBuild syntax
    }

    [Theory]
    [InlineData(31, false)]
    [InlineData(30, true)]
    [InlineData(1, true)]
    [InlineData(0, true)]
    public void The_warning_starts_thirty_days_before_expiry(int daysLeft, bool warns)
    {
        var expiry = DateTime.UtcNow.Date.AddDays(100);
        var vm = Model(Started(expiry), expiry.AddDays(-daysLeft).AddHours(12));
        Assert.Equal(warns, vm.HasWarning);
        Assert.Equal(daysLeft == 0 ? "expiră astăzi" : daysLeft.ToString(), vm.DaysLeft);
        Assert.Equal("Unitatea X", vm.Holder);
        Assert.Equal("Insula", vm.Module);
        Assert.Equal(["Cazuri pe stația locală", "Registre"], vm.Rights);
        Assert.Equal(Hwid, vm.HardwareId);
    }

    [Fact]
    public void An_expired_licence_is_stated_as_expired_and_the_notices_appear_only_when_shipped()
    {
        File.WriteAllText(Path.Combine(_dir, AboutViewModel.NoticesFileName), "x");
        var s = Started(DateTime.UtcNow.Date.AddDays(-3));
        Assert.NotNull(s.ExpiredClaims);
        var vm = Model(s, DateTime.UtcNow, "Licență expirată — mod doar citire");
        Assert.Equal("Licență expirată.", vm.LicenseState);
        Assert.Equal("0", vm.DaysLeft);
        Assert.Equal("Licență expirată — mod doar citire", vm.Warning);
        Assert.True(vm.HasNotices);
        Assert.False(vm.HasGuide);
        Directory.CreateDirectory(Path.Combine(_dir, "docs"));
        File.WriteAllText(Path.Combine(_dir, "docs", "GHID_DE_UTILIZARE.html"), "x");
        Assert.True(Model(s, DateTime.UtcNow).HasGuide);
    }
}
