using System.Runtime.Versioning;
using System.Security;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.Dfir.Reporting;

/// <summary>
/// A new signature key of the reports, made inside the application: an ECDSA P-256 pair from the generator of the platform (<see cref="ReportSignature.GenerateKey"/>),
/// kept in two files of one folder. The private key reaches the disk only as <see cref="ReportKeyProtection.ProtectWithPassphrase"/> gives it, never in a temporary file and
/// never in clear; the public key is beside it, to be handed over. Two steps, so that the sealed audit is written between them: <see cref="Prepare"/> touches no disk,
/// <see cref="Write"/> writes new files only.
/// </summary>
public sealed class ReportSignatureKeyFiles
{
    private readonly string _protected;

    private ReportSignatureKeyFiles(string folder, string protectedKey, string publicKey)
    {
        _protected = protectedKey;
        PublicKey = publicKey;
        KeyId = ReportSignature.KeyId(publicKey);
        PrivatePath = Path.Combine(folder, $"cheie-privata-{KeyId}.key");   // the fingerprint in the name: two keys never want the same file
        PublicPath = Path.Combine(folder, $"cheie-publica-{KeyId}.txt");
    }

    public string PrivatePath { get; }
    public string PublicPath { get; }
    public string PublicKey { get; }
    /// <summary>The fingerprint people compare.</summary>
    public string KeyId { get; }
    /// <summary>After <see cref="Write"/>: the file of the private key can be read only by the account that made it. False where the medium keeps no rights (FAT, exFAT).</summary>
    public bool OwnerOnly { get; private set; }

    public static ReportSignatureKeyFiles Prepare(string folder, string password)
    {
        var (privateKey, publicKey) = ReportSignature.GenerateKey();
        return new(Path.GetFullPath(folder.Trim()), ReportKeyProtection.ProtectWithPassphrase(privateKey, password), publicKey);
    }

    /// <summary>
    /// Writes both files and opens the private key again from the disk with <paramref name="password"/>: a key that does not open is worth nothing. A file that is there is
    /// never written over. When something fails the exception goes on and what this call wrote is removed, so half a pair is never left.
    /// </summary>
    public void Write(string password)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(PrivatePath)!);
        var written = new List<string>();
        try
        {
            WriteNew(PrivatePath, _protected, ownerOnly: true, written);
            using (var key = ReportSignature.LoadPrivateKey(File.ReadAllText(PrivatePath), password))
                if (Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) != PublicKey) throw new CryptographicException("cheia citită înapoi de pe disc nu este cea scrisă");
            WriteNew(PublicPath, PublicKey, ownerOnly: false, written);
            OwnerOnly = OnlyOwnerMayRead(PrivatePath);
        }
        catch
        {
            foreach (var f in written)
                try { File.Delete(f); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // what stays is encrypted with the password
            throw;
        }
    }

    private static void WriteNew(string path, string text, bool ownerOnly, List<string> written)
    {
        using var file = !ownerOnly ? new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
            : OperatingSystem.IsWindows() ? CreateForMe(path)
            : new FileStream(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite });
        written.Add(path);
        file.Write(Encoding.ASCII.GetBytes(text));
        file.Flush(flushToDisk: true);
    }

    [SupportedOSPlatform("windows")]
    private static SecurityIdentifier Me()
    {
        using var id = WindowsIdentity.GetCurrent();
        return id.User ?? throw new UnauthorizedAccessException("Contul Windows de acum nu poate fi determinat.");
    }

    /// <summary>The rights are set when the file is made, so there is no moment in which another account could open it.</summary>
    [SupportedOSPlatform("windows")]
    private static FileStream CreateForMe(string path)
    {
        var rights = new FileSecurity();
        rights.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        rights.AddAccessRule(new FileSystemAccessRule(Me(), FileSystemRights.FullControl, AccessControlType.Allow));
        return new FileInfo(path).Create(FileMode.CreateNew, FileSystemRights.Write | FileSystemRights.ReadAttributes, FileShare.None, 4096, FileOptions.None, rights);
    }

    /// <summary>Read from the file itself: what was asked for is not what a medium without rights kept.</summary>
    private static bool OnlyOwnerMayRead(string path)
    {
        try
        {
            return OperatingSystem.IsWindows() ? OnlyIAmInTheRights(path) : (File.GetUnixFileMode(path) & ~(UnixFileMode.UserRead | UnixFileMode.UserWrite)) == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or SecurityException or IdentityNotMappedException) { return false; }
    }

    [SupportedOSPlatform("windows")]
    private static bool OnlyIAmInTheRights(string path)
    {
        var me = Me();
        var kept = new FileInfo(path).GetAccessControl(AccessControlSections.Access);
        var rules = kept.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToList();
        return kept.AreAccessRulesProtected && rules.Count > 0 && rules.All(r => r.AccessControlType == AccessControlType.Allow && me.Equals(r.IdentityReference));
    }

    // ───────────── the folder ─────────────

    private const string Instead = " Alegeți un folder al dumneavoastră de pe această stație sau de pe un suport înregistrat.";

    /// <summary>Why the key may not be kept in this folder, with what to do instead; null = it may. The folder need not exist yet.</summary>
    /// <param name="ownFolders">The folders of the program and of its data: they are replaced, copied or read by other accounts.</param>
    /// <param name="driveType">The kind of the drive (null = asked from the system).</param>
    /// <param name="synced">Folders that a program copies to the internet by itself (null = those of OneDrive).</param>
    public static string? FolderProblem(string? folder, IEnumerable<string> ownFolders, Func<string, DriveType>? driveType = null, IEnumerable<string>? synced = null)
    {
        const string Network = "Folderul este în rețea: fișierul cheii ar putea fi luat de pe alt calculator." + Instead;
        if (string.IsNullOrWhiteSpace(folder)) return "Alegeți folderul în care se păstrează cheia.";
        folder = folder.Trim();
        if (folder.StartsWith(@"\\", StringComparison.Ordinal) || folder.StartsWith("//", StringComparison.Ordinal)) return Network;
        if (!Path.IsPathFullyQualified(folder)) return "Calea folderului nu este completă." + Instead;
        string full;
        try
        {
            full = Path.GetFullPath(folder);
            if ((driveType ?? KindOfDrive)(Path.GetPathRoot(full)!) == DriveType.Network) return Network;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException or SecurityException or UnauthorizedAccessException)
        {
            return "Calea folderului nu este scrisă corect." + Instead;
        }
        for (var d = full; d is not null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, WorkFolders.CaseMarkerFile))) return "Folderul este al unui caz: cheia ar pleca odată cu arhiva cazului." + Instead;
        if (ownFolders.Any(own => IsIn(full, own))) return "Folderul este al programului: la o reinstalare sau la o copie a datelor cheia s-ar pierde ori ar ajunge la altcineva." + Instead;
        if ((synced ?? OneDriveFolders()).Any(s => IsIn(full, s))) return "Folderul se copiază singur pe internet (OneDrive): cheia ar pleca de pe stație." + Instead;
        return null;
    }

    /// <summary>The folder offered: one of the operator's own, the first in which the key may be kept; "" = none, the person chooses.</summary>
    public static string OfferedFolder(IEnumerable<string> personalFolders, Func<string, string?> problem) =>
        personalFolders.Where(p => p.Length > 0).Select(p => Path.Combine(p, "Cheia de semnare LogAnalyzer")).FirstOrDefault(p => problem(p) is null) ?? "";

    private static DriveType KindOfDrive(string root) => new DriveInfo(root).DriveType;

    private static IEnumerable<string> OneDriveFolders() =>
        new[] { "OneDrive", "OneDriveCommercial", "OneDriveConsumer" }.Select(Environment.GetEnvironmentVariable).OfType<string>().Where(p => p.Length > 0);

    private static bool IsIn(string path, string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;
        var parent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        return path.Equals(parent, StringComparison.OrdinalIgnoreCase) || path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }
}
