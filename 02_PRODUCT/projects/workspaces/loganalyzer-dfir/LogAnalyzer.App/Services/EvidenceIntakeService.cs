using System;
using System.IO;

namespace LogAnalyzer.UI.Services;

public sealed record EvidenceReceipt(string FilePath, long Length, DateTimeOffset ImportedAt, string Sha256, string AuditHash);

public sealed class EvidenceIntakeService
{
    private readonly SecurePathService _paths;
    private readonly ChainOfCustodyService _custody;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, EvidenceReceipt> _received = new(StringComparer.OrdinalIgnoreCase);

    public EvidenceIntakeService(SecurePathService paths, ChainOfCustodyService custody)
    {
        _paths = paths;
        _custody = custody;
    }

    public EvidenceReceipt Import(string filePath, string actor)
    {
        if (!_paths.IsSafeRegularFile(filePath)) throw new InvalidDataException("nu este un fișier obișnuit: a fost șters între timp sau este o legătură spre alt loc.");
        var fullPath = Path.GetFullPath(filePath);
        var hash = _paths.ComputeSha256(fullPath);
        var info = new FileInfo(fullPath);
        var audit = _custody.Append(actor, "EVIDENCE_IMPORTED", $"Path={fullPath};Length={info.Length};SHA256={hash}");
        return _received[fullPath] = new EvidenceReceipt(fullPath, info.Length, audit.Timestamp, hash, audit.Hash);
    }

    /// <summary>
    /// A record beside the receipt of a file, about the same content (its SHA-256): that no row of it could be read, and why. Without it the chain says only that the file was imported, and
    /// a reader takes its content for examined.
    /// </summary>
    public CustodyEntry NotRead(string filePath, string actor, string reason)
    {
        if (!_received.TryGetValue(Path.GetFullPath(filePath), out var receipt)) throw new InvalidOperationException("fișierul nu a fost primit în această sesiune");
        return _custody.Append(actor, "EVIDENCE_NOT_READ", $"Path={receipt.FilePath};Length={receipt.Length};SHA256={receipt.Sha256};Reason={reason}");
    }
}
