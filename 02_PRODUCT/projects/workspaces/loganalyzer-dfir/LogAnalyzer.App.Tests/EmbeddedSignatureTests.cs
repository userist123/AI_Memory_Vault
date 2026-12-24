using System.Buffers.Binary;
using System.Formats.Asn1;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.UI.Services;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The application's own check of the embedded Authenticode signature, on a small synthetic PE signed the way Authenticode signs (the digest of the
/// signed attribute is over the CONTENT of SPC_INDIRECT_DATA, PKCS#7), and on a Microsoft-signed file of the runtime pack when there is one.
/// </summary>
public sealed class EmbeddedSignatureTests
{
    private const string Sha256 = "2.16.840.1.101.3.4.2.1", Sha1 = "1.3.14.3.2.26";
    private const int Opt = 0x58, CheckSumAt = Opt + 64, DirAt = Opt + 112 + 32, CodeAt = 0x200, OverlayAt = 0x400;

    private static readonly X509Certificate2 Publisher = NewCertificate("CN=Editor Test");
    private static readonly X509Certificate2 Stranger = NewCertificate("CN=Altcineva");

    private static X509Certificate2 NewCertificate(string name)
    {
        var key = RSA.Create(2048);
        var request = new CertificateRequest(name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
    }

    /// <summary>A PE32+ image with one section and an overlay (as a single-file bundle has), 8-byte aligned, unsigned.</summary>
    private static byte[] Image(byte seed = 7)
    {
        var f = new byte[0x440];
        void W16(int at, int v) => BinaryPrimitives.WriteUInt16LittleEndian(f.AsSpan(at), (ushort)v);
        void W32(int at, int v) => BinaryPrimitives.WriteUInt32LittleEndian(f.AsSpan(at), (uint)v);
        W16(0, 0x5A4D); W32(0x3C, 0x40); W32(0x40, 0x4550);
        W16(0x44, 0x8664); W16(0x46, 1); W16(0x54, 240);
        W16(Opt, 0x20B); W32(Opt + 60, 0x200); W32(Opt + 108, 16);
        W32(Opt + 240 + 16, 0x200); W32(Opt + 240 + 20, CodeAt);
        for (int i = CodeAt; i < f.Length; i++) f[i] = (byte)(i * 31 + seed);
        return f;
    }

    private static byte[] ExpectedDigest(byte[] image) =>
        SHA256.HashData([.. image[..CheckSumAt], .. image[(CheckSumAt + 4)..DirAt], .. image[(DirAt + 8)..]]);

    private static byte[] Pkcs7(byte[] digest, X509Certificate2[]? signers = null, string digestOid = Sha256, string signerDigestOid = Sha256,
        string contentType = EmbeddedSignature.SpcIndirectDataOid, string? attributeType = null)
    {
        var spc = new AsnWriter(AsnEncodingRules.DER);
        using (spc.PushSequence())
        {
            using (spc.PushSequence()) { spc.WriteObjectIdentifier("1.3.6.1.4.1.311.2.1.15"); using (spc.PushSequence()) { } }
            using (spc.PushSequence())
            {
                using (spc.PushSequence()) { spc.WriteObjectIdentifier(digestOid); spc.WriteNull(); }
                spc.WriteOctetString(digest);
            }
        }
        var content = spc.Encode();
        AsnDecoder.ReadSequence(content, AsnEncodingRules.DER, out var from, out var count, out _);
        var hashName = signerDigestOid == Sha1 ? HashAlgorithmName.SHA1 : HashAlgorithmName.SHA256;
        var messageDigest = hashName == HashAlgorithmName.SHA1 ? SHA1.HashData(content.AsSpan(from, count)) : SHA256.HashData(content.AsSpan(from, count));
        signers ??= [Publisher];

        var infos = signers.Select(certificate =>
        {
            var attributes = new AsnWriter(AsnEncodingRules.DER);
            using (attributes.PushSetOf())
            {
                using (attributes.PushSequence())
                {
                    attributes.WriteObjectIdentifier("1.2.840.113549.1.9.3");
                    using (attributes.PushSetOf()) attributes.WriteObjectIdentifier(attributeType ?? contentType);
                }
                using (attributes.PushSequence())
                {
                    attributes.WriteObjectIdentifier("1.2.840.113549.1.9.4");
                    using (attributes.PushSetOf()) attributes.WriteOctetString(messageDigest);
                }
            }
            var set = attributes.Encode();
            using var key = certificate.GetRSAPrivateKey()!;
            var signature = key.SignData(set, hashName, RSASignaturePadding.Pkcs1);
            set[0] = 0xA0;   // [0] IMPLICIT in SignerInfo; the signature is over the SET OF form
            var info = new AsnWriter(AsnEncodingRules.DER);
            using (info.PushSequence())
            {
                info.WriteInteger(1);
                using (info.PushSequence()) { info.WriteEncodedValue(certificate.IssuerName.RawData); info.WriteInteger(certificate.SerialNumberBytes.Span); }
                using (info.PushSequence()) info.WriteObjectIdentifier(signerDigestOid);
                info.WriteEncodedValue(set);
                using (info.PushSequence()) { info.WriteObjectIdentifier("1.2.840.113549.1.1.1"); info.WriteNull(); }
                info.WriteOctetString(signature);
            }
            return info.Encode();
        }).ToList();

        var w = new AsnWriter(AsnEncodingRules.DER);
        var explicit0 = new Asn1Tag(TagClass.ContextSpecific, 0, true);
        using (w.PushSequence())
        {
            w.WriteObjectIdentifier("1.2.840.113549.1.7.2");
            using (w.PushSequence(explicit0))
            using (w.PushSequence())
            {
                w.WriteInteger(1);
                using (w.PushSetOf()) using (w.PushSequence()) w.WriteObjectIdentifier(signerDigestOid);
                using (w.PushSequence())
                {
                    w.WriteObjectIdentifier(contentType);
                    using (w.PushSequence(explicit0)) w.WriteEncodedValue(content);
                }
                using (w.PushSetOf(explicit0)) foreach (var certificate in signers) w.WriteEncodedValue(certificate.RawData);
                using (w.PushSetOf()) foreach (var info in infos) w.WriteEncodedValue(info);
            }
        }
        return w.Encode();
    }

    private static byte[] Attach(byte[] image, byte[] pkcs7, int revision = 0x200, int type = 2)
    {
        var table = new byte[(8 + pkcs7.Length + 7) / 8 * 8];
        BinaryPrimitives.WriteUInt32LittleEndian(table, (uint)(8 + pkcs7.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(4), (ushort)revision);
        BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(6), (ushort)type);
        pkcs7.CopyTo(table, 8);
        byte[] file = [.. image, .. table];
        SetDirectory(file, image.Length, table.Length);
        return file;
    }

    private static void SetDirectory(byte[] file, int offset, int size)
    {
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(DirAt), (uint)offset);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(DirAt + 4), (uint)size);
    }

    private static byte[] Signed(byte seed = 7)
    {
        var image = Image(seed);
        return Attach(image, Pkcs7(ExpectedDigest(image)));
    }

    private static EmbeddedSignatureResult Check(byte[] file) => EmbeddedSignature.Check(new MemoryStream(file), AuthenticodeCmsVerifier.Instance);

    private static void Refused(byte[] file, string? because = null)
    {
        var r = Check(file);
        Assert.False(r.Ok);
        Assert.Null(r.SignerThumbprint);
        Assert.NotEqual("", r.Detail);
        if (because is not null) Assert.Contains(because, r.Detail);
    }

    [Fact]
    public void A_signed_file_is_accepted_and_names_the_signer()
    {
        var r = Check(Signed());
        Assert.True(r.Ok, r.Detail);
        Assert.Equal(Publisher.Thumbprint, r.SignerThumbprint);
        Assert.Equal("Editor Test", r.SignerName);
    }

    [Fact]
    public void Every_changed_byte_outside_the_certificate_table_is_refused_except_the_checksum_field()
    {
        var good = Signed();
        for (int at = 0; at < Image().Length; at++)
        {
            var file = (byte[])good.Clone();
            file[at] ^= 0x01;
            bool checkSum = at >= CheckSumAt && at < CheckSumAt + 4;
            Assert.True(Check(file).Ok == checkSum, $"byte 0x{at:X}: accepted = {!checkSum}");
        }
    }

    [Fact]
    public void A_changed_certificate_table_is_refused()
    {
        var image = Image();
        var pkcs7 = Pkcs7(ExpectedDigest(image));
        var good = Attach(image, pkcs7);
        foreach (var at in new[] { 0, 4, 6 })   // length, revision, type
        {
            var file = (byte[])good.Clone();
            file[image.Length + at] ^= 0x01;
            Refused(file);
        }
        var signature = (byte[])good.Clone();
        signature[image.Length + 8 + pkcs7.Length - 3] ^= 0x01;   // inside the RSA signature
        Refused(signature);
        Refused(Attach(image, pkcs7, revision: 0x100), "PKCS#7");
        Refused(Attach(image, pkcs7, type: 1), "PKCS#7");
    }

    [Fact]
    public void The_publishers_signature_copied_from_another_file_is_refused()
    {
        var other = Image(seed: 9);
        Refused(Attach(Image(), Pkcs7(ExpectedDigest(other))), "nu corespunde");
    }

    [Fact]
    public void A_signature_by_another_certificate_is_read_but_not_allowed_by_the_decision()
    {
        var image = Image();
        var r = Check(Attach(image, Pkcs7(ExpectedDigest(image), [Stranger])));
        Assert.True(r.Ok, r.Detail);
        var decision = ReleaseSignature.Decide(Publisher.Thumbprint, new(SignatureState.ChainNotInstalled, Embedded: r));
        Assert.Equal(ReleaseSignatureVerdict.Refused, decision.Verdict);
    }

    [Fact]
    public void Two_signers_weak_digests_and_other_kinds_of_content_are_refused()
    {
        var image = Image();
        var digest = ExpectedDigest(image);
        Refused(Attach(image, Pkcs7(digest, [Publisher, Stranger])), "exact un semnatar");
        Refused(Attach(image, Pkcs7(SHA1.HashData(image), digestOid: Sha1)), "neacceptat");
        Refused(Attach(image, Pkcs7(digest, signerDigestOid: Sha1)), "neacceptat");
        Refused(Attach(image, Pkcs7(digest, digestOid: "1.2.840.113549.2.5")), "neacceptat");   // MD5
        Refused(Attach(image, Pkcs7(digest, contentType: "1.2.840.113549.1.7.1")));   // id-data, as a signed SHA256SUMS would be
        Refused(Attach(image, Pkcs7(digest, contentType: "1.3.6.1.4.1.311.10.1")), "nu este o semnătură de executabil");
        Refused(Attach(image, Pkcs7(digest, attributeType: "1.2.840.113549.1.7.1")), "tip de conținut");
        Refused(Attach(image, [0x30, 0x03, 0x02, 0x01, 0x01]));
        Refused(Attach(image, [1, 2, 3, 4]), "deteriorată");
    }

    [Fact]
    public void Appended_or_hidden_data_is_refused()
    {
        var good = Signed();
        Refused([.. good, 0], "după tabelul de certificate");
        Refused([.. good, .. new byte[4096]], "după tabelul de certificate");

        var image = Image();
        var size = good.Length - image.Length;
        byte[] grown = [.. good, .. new byte[64]];
        grown[^1] = 0x90;
        SetDirectory(grown, image.Length, size + 64);
        Refused(grown, "exact o semnătură");
        BinaryPrimitives.WriteUInt32LittleEndian(grown.AsSpan(image.Length), (uint)(size + 64));   // the record claims the extra bytes too
        Refused(grown, "date ascunse");
    }

    [Fact]
    public void Truncated_overlapping_and_unsigned_files_are_refused_without_an_exception()
    {
        var good = Signed();
        for (int length = 0; length < good.Length; length += length < 0x240 ? 1 : 13) Refused(good[..length]);
        var image = Image();
        Refused(image, "nu conține o semnătură");
        foreach (var (offset, size) in new[]
                 {
                     (CodeAt, good.Length - CodeAt), (0x100, good.Length - 0x100), (image.Length + 8, good.Length - image.Length - 8),
                     (image.Length - 4, good.Length - image.Length + 4), (-8, 16), (image.Length, -8), (8, int.MaxValue - 7), (image.Length, 0x7FFFFFF8),
                 })
        {
            var file = (byte[])good.Clone();
            SetDirectory(file, offset, size);
            Refused(file);
        }
        foreach (var (at, value) in new[] { (0x3C, -1), (0x3C, 0x10000), (0x46, 0xFFFF), (0x54, 0xFFFF), (Opt + 60, -1), (Opt + 108, 4), (Opt + 108, -1), (Opt + 240 + 16, -1) })
        {
            var file = (byte[])good.Clone();
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at), value);
            Refused(file);
        }
        Assert.False(EmbeddedSignature.Check(Path.Combine(Path.GetTempPath(), "la_missing_" + Guid.NewGuid().ToString("N")), AuthenticodeCmsVerifier.Instance).Ok);
        Assert.False(EmbeddedSignature.Check(new MemoryStream(good), new Throwing()).Ok);
    }

    private sealed class Throwing : IAuthenticodeCmsVerifier
    {
        public AuthenticodeCms Verify(byte[] pkcs7) => throw new PlatformNotSupportedException();
    }

    [MicrosoftSignedFact]
    public void A_real_Microsoft_signed_file_gives_the_digest_stored_in_its_signature()
    {
        var path = MicrosoftSignedFactAttribute.Find()!;
        var r = EmbeddedSignature.Check(path, AuthenticodeCmsVerifier.Instance);
        Assert.True(r.Ok, r.Detail);
        Assert.NotNull(ReleaseSignature.Normalize(r.SignerThumbprint));
        Assert.NotEqual("", r.SignerName);

        var file = File.ReadAllBytes(path);
        file[file.Length / 2] ^= 0x01;
        Refused(file, "nu corespunde");
    }
}

/// <summary>Skipped when no runtime pack is restored on the machine.</summary>
public sealed class MicrosoftSignedFactAttribute : FactAttribute
{
    public MicrosoftSignedFactAttribute()
    {
        if (Find() is null) Skip = "Nu există un runtime pack cu PresentationCore.dll în folderul de pachete NuGet.";
    }

    public static string? Find()
    {
        var packages = Environment.GetEnvironmentVariable("NUGET_PACKAGES")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        var pack = Path.Combine(packages, "microsoft.windowsdesktop.app.runtime.win-x64");
        return Directory.Exists(pack)
            ? Directory.EnumerateFiles(pack, "PresentationCore.dll", SearchOption.AllDirectories).Order(StringComparer.Ordinal).LastOrDefault()
            : null;
    }
}
