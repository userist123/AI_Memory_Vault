using System.Buffers.Binary;
using System.Formats.Asn1;
using System.Security.Cryptography;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Integrity;

/// <summary>What the CMS check found in one PKCS#7 blob of the certificate table: exactly one signer whose signature is correct, and the signed content.</summary>
public sealed record AuthenticodeCms(bool Ok, byte[]? Content = null, string? SignerThumbprint = null, string SignerName = "", string Detail = "");

/// <summary>The CMS part of the check (SignedCms lives in the application project, WPF shared framework).</summary>
public interface IAuthenticodeCmsVerifier
{
    AuthenticodeCms Verify(byte[] pkcs7);
}

/// <summary>
/// Result of the application's own check of the embedded signature: the signer of <see cref="SignerThumbprint"/> signed exactly this file.
/// It says nothing about who that signer is (no certificate chain): the caller compares the thumbprint with the pinned ones.
/// </summary>
public sealed record EmbeddedSignatureResult(bool Ok, string? SignerThumbprint = null, string SignerName = "", string Detail = "");

/// <summary>
/// The application's own reading of an Authenticode signature, independent of the certificate chain installed on the station: the Authenticode
/// digest of the file (everything except the CheckSum field, the Certificate Table directory entry and the certificate table) must equal the
/// digest inside the signed SPC_INDIRECT_DATA. Fail closed: whatever is unexpected is a refusal, never an exception.
/// </summary>
public static class EmbeddedSignature
{
    public const string SpcIndirectDataOid = "1.3.6.1.4.1.311.2.1.4";

    private const int MaxHeaderBytes = 64 * 1024;
    private const int MaxTableBytes = 1024 * 1024;
    private const int MaxSections = 96;

    public static EmbeddedSignatureResult Check(string path, IAuthenticodeCmsVerifier cms)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1, FileOptions.SequentialScan);
            return Check(file, cms);
        }
        catch (Exception ex) { return new(false, Detail: $"fișierul nu a putut fi citit ({ex.GetType().Name})"); }
    }

    public static EmbeddedSignatureResult Check(Stream file, IAuthenticodeCmsVerifier cms)
    {
        try
        {
            var layout = ReadLayout(file);
            var signed = cms.Verify(layout.Pkcs7);
            if (!signed.Ok || signed.Content is null) return new(false, Detail: signed.Detail.Length > 0 ? signed.Detail : "semnătura CMS nu a putut fi verificată");
            var (algorithm, expected) = ReadIndirectDigest(signed.Content);
            if (!Digest(file, layout, algorithm).AsSpan().SequenceEqual(expected))
                return new(false, Detail: "amprenta din semnătură nu corespunde conținutului fișierului");
            return new(true, signed.SignerThumbprint, signed.SignerName);
        }
        catch (InvalidDataException ex) { return new(false, Detail: ErrorText.Of(ex)); }
        catch (Exception ex) { return new(false, Detail: $"verificarea a eșuat ({ex.GetType().Name})"); }   // never an exception that skips the decision
    }

    /// <summary>Positions the digest skips, and the single PKCS#7 blob of the certificate table.</summary>
    public sealed record Layout(long CheckSumOffset, long DirectoryEntryOffset, long TableOffset, long FileLength, byte[] Pkcs7);

    /// <summary>Parses the PE headers and the certificate table; every offset and length is checked before use.</summary>
    /// <exception cref="InvalidDataException">The file is not a signed PE of the expected shape.</exception>
    public static Layout ReadLayout(Stream file)
    {
        long length = file.Length;
        var head = new byte[(int)Math.Min(length, MaxHeaderBytes)];
        file.Position = 0;
        file.ReadExactly(head);

        Require(head.Length >= 0x40 && U16(head, 0) == 0x5A4D, "nu este un fișier executabil (MZ)");
        long pe = U32(head, 0x3C);
        Require(pe >= 0x40 && pe + 24 <= head.Length && U32(head, (int)pe) == 0x00004550, "antetul PE lipsește");
        int sections = U16(head, (int)pe + 6), optionalSize = U16(head, (int)pe + 20);
        int optional = (int)pe + 24;
        Require(sections <= MaxSections && optionalSize >= 2 && optional + optionalSize <= head.Length, "antet PE incorect");
        int magic = U16(head, optional);
        Require(magic is 0x10B or 0x20B, "tip de antet PE necunoscut");
        int directories = magic == 0x20B ? 112 : 96;
        Require(optionalSize >= directories, "antet opțional PE prea scurt");
        long count = U32(head, optional + directories - 4);
        Require(count is >= 5 and <= 16 && directories + count * 8 <= optionalSize, "fișierul nu are intrarea tabelului de certificate");

        int sectionTable = optional + optionalSize;
        int sectionTableEnd = sectionTable + sections * 40;
        long sizeOfHeaders = U32(head, optional + 60);
        Require(sectionTableEnd <= head.Length && sizeOfHeaders >= sectionTableEnd && sizeOfHeaders <= length, "dimensiunea antetelor PE este incorectă");

        int checkSum = optional + 64;
        int entry = optional + directories + 4 * 8;
        long table = U32(head, entry), size = U32(head, entry + 4);
        Require(table != 0 && size != 0, "fișierul nu conține o semnătură");
        Require(table % 8 == 0 && size % 8 == 0 && size > 8 && size <= MaxTableBytes, "tabelul de certificate are o dimensiune sau o poziție incorectă");
        Require(table >= sizeOfHeaders && table + size <= length, "tabelul de certificate iese din fișier sau se suprapune cu antetele");
        Require(table + size == length, "există date după tabelul de certificate");
        for (int i = 0; i < sections; i++)
        {
            long rawSize = U32(head, sectionTable + i * 40 + 16), raw = U32(head, sectionTable + i * 40 + 20);
            Require(rawSize == 0 || (raw >= sizeOfHeaders && raw + rawSize <= table), "o secțiune a programului se suprapune cu antetele sau cu tabelul de certificate");
        }

        var certificates = new byte[(int)size];
        file.Position = table;
        file.ReadExactly(certificates);
        long entryLength = U32(certificates, 0);
        Require(entryLength > 8 && entryLength <= size, "înregistrarea de certificat are o lungime incorectă");
        Require(U16(certificates, 4) == 0x0200 && U16(certificates, 6) == 0x0002, "tip de semnătură neacceptat (este acceptat numai PKCS#7, revizia 2.0)");
        Require((entryLength + 7) / 8 * 8 == size, "tabelul de certificate trebuie să conțină exact o semnătură");

        var blob = certificates.AsSpan(8, (int)entryLength - 8);
        int consumed;
        try { AsnDecoder.ReadSequence(blob, AsnEncodingRules.DER, out _, out _, out consumed); }
        catch (AsnContentException) { throw new InvalidDataException("semnătura PKCS#7 este deteriorată"); }
        // Only the alignment padding may follow the signature: the table is not covered by the digest, so nothing else may hide in it.
        Require(blob.Length - consumed < 8 && certificates.AsSpan(8 + consumed).IndexOfAnyExcept((byte)0) < 0, "există date ascunse în tabelul de certificate");
        return new(checkSum, entry, table, length, blob[..consumed].ToArray());
    }

    /// <summary>The Authenticode digest of the file, read in blocks.</summary>
    public static byte[] Digest(Stream file, Layout layout, HashAlgorithmName algorithm)
    {
        using var hash = IncrementalHash.CreateHash(algorithm);
        var buffer = new byte[1 << 20];
        foreach (var (from, to) in new[]
                 {
                     (0L, layout.CheckSumOffset), (layout.CheckSumOffset + 4, layout.DirectoryEntryOffset), (layout.DirectoryEntryOffset + 8, layout.TableOffset),
                 })
        {
            file.Position = from;
            for (long left = to - from; left > 0;)
            {
                int n = (int)Math.Min(left, buffer.Length);
                file.ReadExactly(buffer, 0, n);
                hash.AppendData(buffer, 0, n);
                left -= n;
            }
        }
        return hash.GetHashAndReset();
    }

    /// <summary>SpcIndirectDataContent ::= SEQUENCE { data SEQUENCE, messageDigest DigestInfo }; only SHA-256, SHA-384 and SHA-512 are accepted.</summary>
    public static (HashAlgorithmName Algorithm, byte[] Digest) ReadIndirectDigest(byte[] content)
    {
        try
        {
            var outer = new AsnReader(content, AsnEncodingRules.DER);
            var spc = outer.ReadSequence();
            outer.ThrowIfNotEmpty();
            spc.ReadSequence();   // SpcAttributeTypeAndOptionalValue: not needed
            var info = spc.ReadSequence();
            spc.ThrowIfNotEmpty();
            var identifier = info.ReadSequence();
            var oid = identifier.ReadObjectIdentifier();
            if (identifier.HasData) identifier.ReadNull();
            identifier.ThrowIfNotEmpty();
            var digest = info.ReadOctetString();
            info.ThrowIfNotEmpty();
            var (algorithm, size) = oid switch
            {
                "2.16.840.1.101.3.4.2.1" => (HashAlgorithmName.SHA256, 32),
                "2.16.840.1.101.3.4.2.2" => (HashAlgorithmName.SHA384, 48),
                "2.16.840.1.101.3.4.2.3" => (HashAlgorithmName.SHA512, 64),
                _ => throw new InvalidDataException("algoritm de amprentă neacceptat (numai SHA-256, SHA-384 sau SHA-512)"),
            };
            Require(digest.Length == size, "amprenta din semnătură are o lungime incorectă");
            return (algorithm, digest);
        }
        catch (AsnContentException) { throw new InvalidDataException("conținutul semnat este deteriorat"); }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidDataException(message);
    }

    // Callers check the bounds; a mistake there is an exception that Check turns into a refusal.
    private static int U16(byte[] b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at, 2));
    private static long U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at, 4));
}
