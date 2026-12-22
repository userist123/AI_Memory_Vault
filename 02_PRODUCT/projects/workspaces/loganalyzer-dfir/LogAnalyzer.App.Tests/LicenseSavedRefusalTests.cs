using System;
using System.IO;
using System.Security.Cryptography;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The activation window at start says why the saved licence is refused, whatever the reason.</summary>
public sealed class LicenseSavedRefusalTests : IDisposable
{
    private const string Hw = "ABCD1234EFAB5678";
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly ECDsa _other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _file = Path.Combine(Path.GetTempPath(), "la-saved-" + Guid.NewGuid().ToString("N") + ".lic");

    public void Dispose() { _key.Dispose(); _other.Dispose(); File.Delete(_file); }

    private LicenseService Service() => new([Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo())], _file, () => Hw, StationPosture.Standalone);

    private static DateTime Later => DateTime.UtcNow.Date.AddYears(1);

    private string? Explain(string licence) { File.WriteAllText(_file, licence); return Service().ExplainSaved(); }

    [Fact]
    public void Every_refusal_of_the_saved_licence_is_explained()
    {
        void Is(string licence, string expected) => Assert.Contains(expected, Explain(licence)!);
        Is(LicenseService.SignV2(_other, Hw, Later, "insula", "H"), "Semnătura");
        Is(LicenseService.SignV2(_key, "0000000000000000", Later, "insula", "H"), "altă stație");
        Is(LicenseService.SignV2(_key, Hw, Later, "continent", "H"), "Licența este pentru modulul");
        Is("LA2.abc", "nu este o licență");
        Is(LicenseService.SignV2(_key, Hw, new DateTime(2020, 1, 2), "insula", "H"), "a expirat la 2020-01-02");
    }

    [Fact]
    public void No_file_and_a_valid_file_give_no_error_text()
    {
        Assert.Null(Service().ExplainSaved());
        Assert.Null(Explain(LicenseService.SignV2(_key, Hw, Later, "insula", "H")));
    }

    [Fact]
    public void The_activation_window_uses_it() =>
        Assert.Contains("_licenseService.ExplainSaved() is { } refusal", File.ReadAllText(Source("LogAnalyzer.App", "Views", "ActivationWindow.xaml.cs")));

    [Fact]
    public void The_licence_is_flushed_to_disk_before_it_replaces_the_old_one()
    {
        var code = File.ReadAllText(Source("LogAnalyzer.Core", "Services", "LicenseService.cs"));
        var write = code.IndexOf("stream.Flush(flushToDisk: true)", StringComparison.Ordinal);
        Assert.True(write > 0 && write < code.IndexOf("File.Move(temp, path, overwrite: true)", StringComparison.Ordinal));
    }

    internal static string Source(params string[] parts)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "LogAnalyzer.slnx"))) d = d.Parent;
        return Path.Combine([d!.FullName, .. parts]);
    }
}
