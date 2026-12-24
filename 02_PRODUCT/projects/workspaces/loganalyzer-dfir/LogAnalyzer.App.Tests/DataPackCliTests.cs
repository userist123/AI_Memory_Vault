using System;
using System.IO;
using System.Security.Cryptography;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.KeyGen;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>F10: the data pack signing key is protected like the licence key; signing reads it, and reads an old unencrypted one with a warning.</summary>
public sealed class DataPackCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-dpk-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public DataPackCliTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        _key.Dispose();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private string Plain => Convert.ToBase64String(_key.ExportPkcs8PrivateKey());

    private string[] SignArgs(string keyFile, string outZip)
    {
        var data = Path.Combine(_dir, DataPack.AllowedFiles.First());
        File.WriteAllText(data, "[]");
        return ["datapack-sign", keyFile, "pack", "1", outZip, data];
    }

    [Fact]
    public void Keygen_refuses_to_overwrite_an_existing_key_and_has_no_plain_option()
    {
        var path = Path.Combine(_dir, "pack.key");
        File.WriteAllText(path, "existing");
        var o = new StringWriter();
        Assert.Equal(1, DataPackCli.Keygen(["datapack-keygen", path], o));
        Assert.Contains("nu se suprascrie", o.ToString(), StringComparison.Ordinal);
        Assert.Equal("existing", File.ReadAllText(path));
        Assert.Equal(1, DataPackCli.Keygen(["datapack-keygen", Path.Combine(_dir, "p2.key"), "--plain"], new StringWriter()));
        Assert.False(File.Exists(Path.Combine(_dir, "p2.key")));
    }

    [Fact]
    public void Keygen_writes_nothing_when_the_two_passphrases_differ()
    {
        var path = Path.Combine(_dir, "pack.key");
        Assert.Equal(1, DataPackCli.Keygen(["datapack-keygen", path, "--passphrase"], new StringWriter(), new StringReader("una\nalta\n")));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Sign_reads_a_passphrase_protected_key_without_printing_it()
    {
        var keyFile = Path.Combine(_dir, "pack.key");
        File.WriteAllText(keyFile, ReportKeyProtection.ProtectWithPassphrase(Plain, "parola de test"));
        var zip = Path.Combine(_dir, "pack.zip");
        var o = new StringWriter();
        Assert.Equal(0, DataPackCli.Sign(SignArgs(keyFile, zip), o, new StringReader("parola de test\n")));
        Assert.True(File.Exists(zip));
        Assert.DoesNotContain("parola de test", o.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(Plain, o.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("NECRIPTAT", o.ToString(), StringComparison.Ordinal);
        var wrong = Path.Combine(_dir, "wrong.zip");
        Assert.Equal(1, DataPackCli.Sign(SignArgs(keyFile, wrong), new StringWriter(), new StringReader("gresita\n")));
        Assert.False(File.Exists(wrong));
    }

    [Fact]
    public void Sign_still_reads_an_old_unencrypted_key_and_warns()
    {
        var keyFile = Path.Combine(_dir, "old.key");
        File.WriteAllText(keyFile, Plain);
        var o = new StringWriter();
        Assert.Equal(0, DataPackCli.Sign(SignArgs(keyFile, Path.Combine(_dir, "old.zip")), o));
        Assert.Contains(DataPackCli.UnprotectedKeyWarning, o.ToString(), StringComparison.Ordinal);
    }
}
