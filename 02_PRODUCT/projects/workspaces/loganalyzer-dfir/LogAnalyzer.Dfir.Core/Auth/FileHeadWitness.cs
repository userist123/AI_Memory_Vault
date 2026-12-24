using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using LogAnalyzer.Dfir.Case;

namespace LogAnalyzer.Dfir.Auth;

/// <summary>
/// Anti-rollback witness of one sealed log, kept in a file OUTSIDE the log's own folder (production: %ProgramFiles%\LogAnalyzer\witness), so a copy of an older
/// auth folder put back over the current one is caught: the witness stays at the newer head (planner #8 item 2, 2026-11-18).
/// The registry would survive a folder restore better, but the Standalone (isolated) edition must not write the registry (Edition guard
/// StandaloneEditionBuildTests: no RegistryKey::SetValue / CreateSubKey); that variant is an owner decision. Whoever also restores this folder, or (as an
/// administrator) deletes the witness, is not caught by it (the paper anchor code and the CD-R copy remain the reference).
/// The folder is Administrators/SYSTEM only (review 2026-11-18: ProgramData lets standard users create files and folders, so a user could pre-create the folder
/// or a ".tmp" and own the witness). A folder found without that protection is moved aside as "untrusted" (kept, not deleted) and recreated protected.
/// File name = first 32 hex chars of SHA-256 of the lower-cased full log path; content = compact JSON {seq,hash,mac}. An unreadable file reads as an invalid witness.
/// The witness of a log that is gone is renamed ("&lt;name&gt;.witness.anterior-…"), never overwritten: with the log and its key deleted it is all that is left of them.
/// </summary>
public sealed class FileHeadWitness : IHeadWitness
{
    private readonly string _dir;
    private readonly string _path;
    private readonly Func<string, bool>? _isProtected;
    private readonly Action<string>? _protect;

    /// <param name="isProtected">Whether a folder admits only Administrators/SYSTEM (null = no ACL handling: tests on a temp folder).</param>
    /// <param name="protect">Applies the Administrators/SYSTEM-only DACL and owner to a folder.</param>
    public FileHeadWitness(string witnessDir, string logPath, Func<string, bool>? isProtected = null, Action<string>? protect = null)
    {
        _dir = witnessDir;
        var name = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(logPath).ToLowerInvariant())))[..32];
        _path = Path.Combine(witnessDir, name + ".witness");
        _isProtected = isProtected;
        _protect = protect;
    }

    /// <summary>
    /// %ProgramFiles%\LogAnalyzer\witness: outside the auth folder, and in a tree where standard users cannot create anything (review round 2, 2026-11-18: in
    /// ProgramData a standard user could pre-create the folder, hold a file in it and make every check fail -> card sign-in refused). The app runs elevated
    /// (requireAdministrator), so it can create it.
    /// </summary>
    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LogAnalyzer", "witness");

    [SupportedOSPlatform("windows")]
    public static FileHeadWitness ForLog(string logPath) =>
        new(DefaultDir, logPath, d => AuthStoreProtection.CheckDirectory(d).Protected && AuthStoreProtection.OnlyAdministrators(d), AuthStoreProtection.CreateForAdministrators);

    public string FilePath => _path;

    /// <summary>The untrusted folder moved aside by the last check, if any (for the audit / the operator).</summary>
    public string? MovedAside { get; private set; }

    private readonly List<string> _moves = [];

    /// <summary>
    /// Planner #10 item 5: the folders moved aside by this process plus every "&lt;witness&gt;.untrusted-*" folder found next to the witness folder (left by an
    /// earlier start, possibly by a build that did not audit moves). Read-only; an unreadable parent folder gives only the moves of this process.
    /// </summary>
    public IReadOnlyList<string> UntrustedFolders()
    {
        var all = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        lock (_moves) all.UnionWith(_moves);
        try
        {
            var parent = Path.GetDirectoryName(_dir);
            if (parent is not null && Directory.Exists(parent))
                all.UnionWith(Directory.EnumerateDirectories(parent, Path.GetFileName(_dir) + ".untrusted-*"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return [.. all];
    }

    public (long Seq, string Hash, string Mac)? Read()
    {
        EnsureProtectedFolder(create: false);
        return ReadShared(_path) is { } text ? Parse(text) : null;
    }

    /// <summary>The text of a witness file; null when there is no such file.</summary>
    private static string? ReadShared(string path)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var sr = new StreamReader(fs);
                return sr.ReadToEnd();
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return null; }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 32 or 33 && attempt < 200) { Thread.Sleep(Math.Min(5 + attempt, 50)); }
            // anything else (access denied, a holder that never lets go) propagates: the caller reports an unreadable witness, never "absent"
        }
    }

    private static (long Seq, string Hash, string Mac) Parse(string text)
    {
        try
        {
            var o = JsonNode.Parse(text) as JsonObject;
            if (o?["seq"] is { } s && o["hash"] is { } h && o["mac"] is { } m) return (s.GetValue<long>(), h.GetValue<string>(), m.GetValue<string>());
        }
        // a duplicate key throws ArgumentException on lookup (review 2026-11-18): an invalid witness, never a crash of the verification
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidOperationException or FormatException or ArgumentException) { }
        return (-1, "", "");   // present but unreadable: reported as an invalid witness (the MAC cannot match)
    }

    private const string KeptMark = ".anterior-", ChangedMark = ".nevalid-";

    public void KeepAside(bool changedOutside)
    {
        var kept = _path + (changedOutside ? ChangedMark : KeptMark) + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
        for (int attempt = 0; File.Exists(_path); attempt++)
        {
            try { File.Move(_path, kept); return; }
            catch (IOException e) when ((e.HResult & 0xFFFF) is 32 or 33 && attempt < 60) { Thread.Sleep(Math.Min(5 + attempt, 50)); }      // a scanner that holds the file only delays
        }
    }

    public IReadOnlyList<WitnessTrace> Traces()
    {
        if (!Directory.Exists(_dir)) return [];
        var all = new List<WitnessTrace>();
        if (Read() is { } now) all.Add(new(Path.GetFileName(_path), now.Seq, now.Hash, now.Mac, WrittenUtc(_path), Kept: false));
        foreach (var kept in Directory.EnumerateFiles(_dir, Path.GetFileName(_path) + KeptMark + "*").Order(StringComparer.OrdinalIgnoreCase))
        {
            var (seq, hash, mac) = Parse(ReadShared(kept) ?? "");
            all.Add(new(Path.GetFileName(kept), seq, hash, mac, WrittenUtc(kept), Kept: true));
        }
        return all;
    }

    private static DateTimeOffset? WrittenUtc(string path)
    {
        try { return File.Exists(path) ? new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Durable replace: temp file flushed to disk, then moved over the witness (a crash leaves the old or the new witness, never half of one).</summary>
    public void Write(long seq, string hash, string mac)
    {
        EnsureProtectedFolder(create: true);
        var bytes = Encoding.UTF8.GetBytes(new JsonObject { ["seq"] = seq, ["hash"] = hash, ["mac"] = mac }.ToJsonString());
        var tmp = _path + ".tmp";
        using (var t = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.Read))
        {
            t.Write(bytes);
            t.Flush(true);
        }
        File.Move(tmp, _path, overwrite: true);
    }

    /// <summary>
    /// Production only (ACL handling given): a missing folder is created Administrators/SYSTEM-only; an existing folder without that protection was writable by
    /// others, so its content is not trusted: it is moved aside (kept as found) and a protected folder takes its place. Failures propagate (visible as Broken).
    /// </summary>
    private void EnsureProtectedFolder(bool create)
    {
        if (_isProtected is null || _protect is null) { if (create) Directory.CreateDirectory(_dir); return; }
        if (Directory.Exists(_dir))
        {
            // a junction / symbolic link is never trusted (its target could be retargeted later); otherwise the DACL decides
            if (!new DirectoryInfo(_dir).Attributes.HasFlag(FileAttributes.ReparsePoint) && _isProtected(_dir)) return;
            var aside = _dir + ".untrusted-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N")[..8];
            Directory.Move(_dir, aside);
            MovedAside = aside;
            lock (_moves) _moves.Add(aside);   // planner #10 item 5: every move is kept, not only the last one
        }
        else if (!create) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_dir)!);
        _protect(_dir);   // creates the folder WITH its DACL in one step (no window in which an inherited ACE lets others plant a file)
        if (!Directory.Exists(_dir) || !_isProtected(_dir)) throw new UnauthorizedAccessException($"Folderul martorului anti-revenire nu a putut fi restricționat la Administrators și SYSTEM: {_dir}");
    }
}
