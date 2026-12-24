using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Review R19A, finding 2: a line „report.generated” added to the audit by hand counted again as soon as the key was deleted and the primary administrator resealed the audit, and the verifier
/// called the forged report „exact cel generat de aplicație”. Only what was written since the reseal vouches for a report. An honest older report stands before it too, so for those the
/// verifier says that it cannot be confirmed, not that it was modified.
/// </summary>
public sealed class ReportsAfterResealTests : IDisposable
{
    private const string Pw = "Corect-Cal-Baterie-Agrafa-77", Primary = @"STATIE\principal";
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "la-report-reseal-" + Guid.NewGuid().ToString("N"));

    private string AuthDir => Path.Combine(_root, "auth");
    private string KeyPath => Path.Combine(AuthDir, AuthStoreProtection.KeyFileName);

    public void Dispose() { try { Directory.Delete(_root, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    // ---- which hashes the audit vouches for ----

    /// <summary>The key is a real file here, so what is deleted is what a Windows administrator deletes.</summary>
    private AuthService Start() => new(AuthDir, clock: () => Now, security: new AuthStoreSecurity
    {
        CheckAcl = _ => StoreAclResult.Ok,
        ChainKey = _ =>
        {
            if (File.Exists(KeyPath)) return (File.ReadAllBytes(KeyPath), false);
            var key = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(KeyPath, key);
            return (key, true);
        },
        Witness = log => new FileHeadWitness(Path.Combine(_root, "witness"), log),
    }) { Settle = () => { } };

    private static void Generated(AuthService auth, string file, string sha) => auth.AuditOperation(null, OperationAudit.ReportGenerated, OperationAudit.ReportGeneratedDetail(file, sha));

    [Fact]
    public void Only_the_reports_recorded_since_the_last_reseal_are_vouched_for()
    {
        string honest = new('A', 64), forged = new('F', 64), after = new('B', 64);
        Directory.CreateDirectory(AuthDir);
        var auth = Start();
        Assert.True(auth.CreatePrimaryAdmin(Primary, "Ion Popescu", Pw).Ok);
        Generated(auth, "vechi.pdf", honest);
        var never = OfficerFlows.GeneratedReportHashes(auth.AuditPath);
        Assert.Equal([honest], never.ToArray());                     // an audit that was never resealed vouches for all it holds
        Assert.Empty(never.BeforeReseal);

        // what a person without the key can write: a line with a correctly computed chain; then the key is deleted and the audit resealed
        var copy = Path.Combine(_root, "fals.jsonl");
        File.Copy(auth.AuditPath, copy);
        new HashChain(copy).Append(new AuthAuditEntry(OperationAudit.ReportGenerated, Primary, Primary, "", "", "ok", "forged", Now, OperationAudit.ReportGeneratedDetail("fals.pdf", forged), ""));
        File.Copy(copy, auth.AuditPath, overwrite: true);
        File.Delete(KeyPath);
        auth = Start();
        Assert.Throws<InvalidOperationException>(() => OfficerFlows.GeneratedReportHashes(auth.AuditPath));     // broken: vouches for none
        var answer = auth.ResealAudit(auth.SignInWithPassword(Primary, Pw).Session!, Pw);
        Assert.True(answer.Ok, answer.Message);
        Assert.Equal(ChainStatus.Valid, auth.VerifyAudit().Status);
        Generated(auth, "nou.pdf", after);

        var known = OfficerFlows.GeneratedReportHashes(auth.AuditPath);
        Assert.Equal([after], known.ToArray());
        Assert.Equal([honest, forged], known.BeforeReseal.ToArray());
    }

    // ---- what the verifier says of them ----

    /// <summary>A PDF of one empty page, written by hand: the real report needs a library that runs on Windows only. The place of the signature is the real one.</summary>
    private static byte[] OnePageReport()
    {
        var text = new StringBuilder("%PDF-1.7\n");
        var at = new System.Collections.Generic.List<int>();
        foreach (var body in new[] { "<</Type /Catalog /Pages 2 0 R>>", "<</Type /Pages /Kids [3 0 R] /Count 1>>", "<</Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources <<>>>>" })
        {
            at.Add(text.Length);
            text.Append($"{at.Count} 0 obj\n{body}\nendobj\n");
        }
        int xref = text.Length;
        text.Append("xref\n0 4\n0000000000 65535 f \n").Append(string.Concat(at.Select(o => $"{o:D10} 00000 n \n")));
        text.Append($"trailer\n<</Size 4 /Root 1 0 R>>\nstartxref\n{xref}\n%%EOF\n");
        return SignatureField.Reserve(Encoding.ASCII.GetBytes(text.ToString()));
    }

    /// <summary>In place of the card and of the library that checks its signature (Windows only): it knows again the bytes that it signed, and says whose certificate it was.</summary>
    private sealed class Card(X509Certificate2 officer) : ICmsDetachedSigner, ICmsDetachedVerifier
    {
        private static readonly byte[] Signature = [0x30, 0x03, 0x02, 0x01, 0x05];
        private byte[] _signed = [];
        public byte[] Sign(byte[] content) { _signed = content; return Signature; }
        public CmsResult Verify(byte[] cms, byte[] content) => new(cms.AsSpan().SequenceEqual(Signature) && content.AsSpan().SequenceEqual(_signed), officer, "alt conținut");
    }

    [Fact]
    public void A_report_recorded_only_before_the_reseal_is_neither_confirmed_nor_called_modified()
    {
        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest("CN=Test QTSP CA, O=Test", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        caRequest.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
        using var ca = caRequest.CreateSelfSigned(Now.AddDays(-30), Now.AddYears(5));
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Ofiter Test, O=Test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.NonRepudiation, true));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(ca, true, false));
        using var issued = request.Create(ca, Now.AddDays(-10), Now.AddYears(2), RandomNumberGenerator.GetBytes(8));
        using var officer = issued.CopyWithPrivateKey(key);
        var crl = ParsedCrl.Parse(new CertificateRevocationListBuilder().Build(ca, 1, Now.AddDays(7), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1, Now.AddDays(-1)));
        var officers = new OfficerStoreData();
        OfficerRegistry.RegisterFirst(officers, OfficerRegistry.Identity(officer), Now);

        var report = OnePageReport();
        var card = new Card(officer);
        var signed = PdfIncrementalSigner.Sign(report, new SignatureAppearance("Ofiter Test", "Test QTSP CA", Now, "ST-1", "Raport de control"), card);
        string sha = Convert.ToHexString(SHA256.HashData(report)), another = new('C', 64);
        OfficialVerification Verify(string[] since, string[] before) => OfficialReportVerifier.Verify(signed, card, new GeneratedReports(since, before),
            OfficerFlows.Trusted(officers), OfficerFingerprint.Of(officer), new QualifiedSignatureTrust([ca], [crl]));

        // recorded since the reseal: everything holds, as before
        foreach (var before in new string[][] { [], [sha] })
        {
            var good = Verify([sha], before);
            Assert.Equal("OFICIAL", good.VerdictWord);
            Assert.Contains(good.Lines, l => l.Passed == true && l.Text.StartsWith("Raportul original este exact cel generat de aplicație", StringComparison.Ordinal));
        }

        // recorded only before it: never OFICIAL, and nobody is told that the report was changed
        foreach (var since in new string[][] { [], [another] })
        {
            var old = Verify(since, [another, sha]);
            Assert.Equal("VALID, DAR NEOFICIAL", old.VerdictWord);
            Assert.Equal("semnătura este validă, dar nu se poate confirma că aplicația a făcut acest raport: apare în jurnalul de audit doar înainte de ultima resigilare", old.Headline);
            var line = Assert.Single(old.Lines, l => l.Passed is null);
            Assert.StartsWith($"Nu se poate confirma că aplicația a făcut acest raport (SHA-256 {sha})", line.Text);
            Assert.All(old.Lines.Where(l => l != line), l => Assert.True(l.Passed));
            Assert.DoesNotContain("modificat", old.ToPlainText());
            Assert.DoesNotContain("exact cel generat", old.ToPlainText());
            Assert.Equal(sha, old.OriginalSha256);
        }

        // recorded nowhere: refused, as before
        foreach (var unknown in new[] { Verify([another], []), Verify([], [another]) })
        {
            Assert.Equal(OfficialVerdict.Invalid, unknown.Verdict);
            Assert.Contains("partea semnată nu este identică cu niciun raport generat de aplicație", unknown.Lines[^1].Text);
        }
        Assert.Contains("nu există pe această stație amprenta unui raport generat", Verify([], []).Lines[^1].Text);
    }
}
