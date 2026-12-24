using System;
using System.IO;
using System.Text;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.UI.Tests;

public sealed class EvidenceIntakeServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "LogAnalyzerEvidence_" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Import_RecordsHashAndVerifiableCustodyEntry()
    {
        Directory.CreateDirectory(_directory);
        var evidencePath = Path.Combine(_directory, "sample.evtx");
        var custodyPath = Path.Combine(_directory, "chain.ndjson");
        File.WriteAllText(evidencePath, "evidence", Encoding.UTF8);

        var custody = new ChainOfCustodyService(custodyPath);
        var service = new EvidenceIntakeService(new SecurePathService(), custody);

        var receipt = service.Import(evidencePath, "investigator");

        Assert.Equal(Path.GetFullPath(evidencePath), receipt.FilePath);
        Assert.Equal(new FileInfo(evidencePath).Length, receipt.Length);
        Assert.Equal(new SecurePathService().ComputeSha256(evidencePath), receipt.Sha256);
        Assert.False(string.IsNullOrWhiteSpace(receipt.AuditHash));
        Assert.True(custody.Verify());
    }

    [Fact]
    public void A_file_that_could_not_be_read_has_a_record_of_its_own_with_the_reason_about_the_content_that_was_received()
    {
        Directory.CreateDirectory(_directory);
        var file = Path.Combine(_directory, "tabel.csv");
        var custodyPath = Path.Combine(_directory, "chain.ndjson");
        File.WriteAllText(file, "alfa,beta", Encoding.UTF8);
        var custody = new ChainOfCustodyService(custodyPath);
        var service = new EvidenceIntakeService(new SecurePathService(), custody);
        Assert.Throws<InvalidOperationException>(() => service.NotRead(file, "investigator", "motiv"));   // nothing is said of a file that was not received
        var receipt = service.Import(file, "investigator");
        File.WriteAllText(file, "altceva", Encoding.UTF8);

        var record = service.NotRead(file, "investigator", "tabel.csv (CSV): nu recunosc coloanele.");

        Assert.Equal(("investigator", "EVIDENCE_NOT_READ"), (record.Actor, record.Action));
        Assert.Equal($"Path={receipt.FilePath};Length={receipt.Length};SHA256={receipt.Sha256};Reason=tabel.csv (CSV): nu recunosc coloanele.", record.Details);
        Assert.Equal(receipt.AuditHash, record.PreviousHash);
        Assert.True(custody.Verify());
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_directory)) Directory.Delete(_directory, true); }
        catch { }
    }
}