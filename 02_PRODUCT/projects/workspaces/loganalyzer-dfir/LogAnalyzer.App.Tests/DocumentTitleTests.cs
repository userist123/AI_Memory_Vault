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

    [Fact]
    public void The_case_package_holds_a_hash_list_without_an_authenticity_statement()
    {
        var path = Path.Combine(Path.GetTempPath(), "la-l-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            new DfirCasePackagingService().PackageAndSealCase(path, "C1", "t", "org", "op", [], "{}", "", "");
            using var zip = ZipFile.OpenRead(path);
            using var reader = new StreamReader(zip.GetEntry("SHA256_FILE_LIST.txt")!.Open());
            var text = reader.ReadToEnd();
            Assert.Contains("Listă de fișiere și amprente SHA-256", text);
            foreach (var claim in new[] { "CERTIFICAT", "se atestă", "VERIFICAT" }) Assert.DoesNotContain(claim, text);
        }
        finally { File.Delete(path); }
    }
}
