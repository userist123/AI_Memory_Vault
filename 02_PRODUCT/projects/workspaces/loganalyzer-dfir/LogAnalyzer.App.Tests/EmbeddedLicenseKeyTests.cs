using System;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Every build carries the public key of the seller, so a package accepts the licences he issues; the private half is never in the repository.</summary>
public class EmbeddedLicenseKeyTests
{
    [Fact]
    public void Every_build_carries_at_least_one_valid_public_key()
    {
        var keys = LicenseService.EmbeddedPublicKeys();
        Assert.NotEmpty(keys);
        Assert.Equal(keys.Count, keys.Distinct().Count());
        foreach (var key in keys)
        {
            var der = Convert.FromBase64String(key);
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(der, out int read);
            Assert.Equal(der.Length, read);
            var curve = ecdsa.ExportParameters(false).Curve.Oid;
            Assert.True(curve.Value == "1.2.840.10045.3.1.7" || curve.FriendlyName == "nistP256", $"{curve.Value} {curve.FriendlyName}");
        }
        Assert.True(new LicenseService(keys).HasTrustedKey);
    }

    [Fact]
    public void The_committed_file_holds_only_comments_and_public_keys()
    {
        var lines = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(Here())!, "..", "LogAnalyzer.Core", "Licensing", LicenseService.PublicKeysResource));
        Assert.All(lines.Where(l => l.Trim().Length > 0 && !l.StartsWith('#')), l => Assert.Equal(91, Convert.FromBase64String(l.Trim()).Length));   // a P-256 SubjectPublicKeyInfo; a private key is longer
        Assert.DoesNotContain(lines, l => l.Contains("PRIVATE", StringComparison.OrdinalIgnoreCase));
    }

    private static string Here([CallerFilePath] string path = "") => path;
}
