using System;
using System.IO;
using System.IO.Compression;
using LogAnalyzer.Core.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A program does not issue official certificates and does not attest authenticity.</summary>
public class DocumentTitleTests
{
    [Fact]
    public void The_overwrite_report_is_not_called_an_official_certificate()
    {
        var text = new SanitizationCertificateGenerator().GenerateTextCertificate(new SanitizationCertificateData());
        Assert.Contains("Raport de suprascriere a datelor", text);
        Assert.Contains("ID raport", text);
        foreach (var claim in new[] { "CERTIFICAT", "OFICIAL", "4-EYES", "TELEMETRIE" }) Assert.DoesNotContain(claim, text);

        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "LogAnalyzer.Core"))) dir = Path.GetDirectoryName(dir);
        var pdf = File.ReadAllText(Path.Combine(dir!, "LogAnalyzer.Core", "Services", "SanitizationPdfCertificateGenerator.cs"));
        Assert.Contains("\"Raport de suprascriere a datelor\"", pdf);
        Assert.DoesNotContain("CERTIFICAT OFICIAL", pdf);
    }
}
