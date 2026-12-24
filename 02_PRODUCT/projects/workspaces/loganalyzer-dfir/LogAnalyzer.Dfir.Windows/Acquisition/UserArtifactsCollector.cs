using System.Globalization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.RemoteTools;
using Microsoft.Win32;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Windows.Acquisition;

/// <summary>One row of HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList: the key name (a SID, or not) and its expanded ProfileImagePath.</summary>
public sealed record UserProfileEntry(string KeyName, string ProfilePath);

/// <summary>Result of one VSS copy (esentutl /y src /vss /d dest): its exit code and the exact command line.</summary>
public sealed record VssCopyResult(int ExitCode, string CommandLine);

/// <summary>
/// E7 slice 2: per-user activity artifacts, live, read only, collection Completă (FullForensic) only, administrator only.
/// <list type="bullet">
/// <item>NTUSER.DAT and AppData\Local\Microsoft\Windows\UsrClass.dat of every profile in ProfileList, copied from a VSS snapshot by
/// <c>esentutl /y &lt;src&gt; /vss /d &lt;dest&gt;</c>, the same mechanism as Amcache and SRUM (esentutl makes a non-persistent snapshot and releases it
/// itself). The snapshot does not change during the copy; the copy is hashed (SHA-256) when it is registered.</item>
/// <item><c>$Recycle.Bin\&lt;SID&gt;\$I*</c> of every fixed volume, copied directly (the files are not locked), read twice: when the second read
/// differs the first read is kept and the change is reported. For every $I only the existence and size of its $R are recorded; $R is never opened
/// or copied.</item>
/// </list>
/// Reparse points (junctions, symbolic links) on the way to a hive or inside $Recycle.Bin are never followed; folder names that are not SIDs are skipped
/// with a note; profiles, $I files per SID, $I files in total and the $I size (<see cref="RecycleBinInfoParser.MaxInfoFileBytes"/>) are capped and every
/// cap reached is reported. Shadow copies listed before and after are compared: one that stays after the collector is reported and audited.
/// </summary>
public sealed class UserArtifactsCollector : ICollector
{
    public const int DefaultMaxProfiles = 200;
    public const int DefaultMaxInfoPerSid = 10_000;
    public const int DefaultMaxInfoTotal = 20_000;
    /// <summary>Entries looked at in one SID folder ($I and $R together) before stopping: bounds the work on a folder with millions of entries.</summary>
    public const int MaxEntriesPerSidFolder = 200_000;
    /// <summary>SID folders looked at under one $Recycle.Bin.</summary>
    public const int MaxSidFoldersPerVolume = 1_000;

    private const string ProfileListKey = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList";
    private static readonly string[] ServiceSids = ["S-1-5-18", "S-1-5-19", "S-1-5-20"];
    private static readonly Regex SidRx = new(@"^S-1-\d{1,15}(-\d{1,10}){1,15}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private readonly Func<IReadOnlyList<UserProfileEntry>> _profiles;
    private readonly Func<IReadOnlyList<string>> _fixedVolumes;
    private readonly Func<string, string, string, string, CancellationToken, VssCopyResult> _vssCopy;
    private readonly Func<IReadOnlySet<string>?> _shadowIds;
    private readonly Func<string, byte[]> _readInfo;
    private readonly Func<IReadOnlyList<RemoteToolFolder>> _remoteToolFolders;
    private readonly Func<IReadOnlyList<string>> _transcriptDirs;
    private readonly int _maxProfiles, _maxInfoPerSid, _maxInfoTotal;

    /// <param name="profiles">ProfileList rows (tests); by default read from the registry.</param>
    /// <param name="fixedVolumes">Roots of the fixed volumes (tests); by default the ready fixed drives.</param>
    /// <param name="vssCopy">(source, destination, log folder, label, ct) → result (tests); by default esentutl /vss through <see cref="ToolRunner"/>.</param>
    /// <param name="shadowIds">Ids of the shadow copies that exist now, null when they cannot be listed (tests); by default <see cref="ShadowCopies.List"/>.</param>
    /// <param name="remoteToolFolders">System-level folders of the remote-tool session logs (tests); by default ProgramData\AnyDesk and Program Files\TeamViewer.</param>
    /// <param name="transcriptPolicyDirs">OutputDirectory values of the PowerShell transcription policy, not yet expanded (tests); by default HKLM and the HKCU of the running user.</param>
    /// <param name="readInfo">Reads one $I file (tests); by default a shared read of at most <see cref="RecycleBinInfoParser.MaxInfoFileBytes"/> + 1 bytes.</param>
    public UserArtifactsCollector(Func<IReadOnlyList<UserProfileEntry>>? profiles = null, Func<IReadOnlyList<string>>? fixedVolumes = null,
        Func<string, string, string, string, CancellationToken, VssCopyResult>? vssCopy = null, Func<IReadOnlySet<string>?>? shadowIds = null,
        Func<string, byte[]>? readInfo = null, Func<IReadOnlyList<RemoteToolFolder>>? remoteToolFolders = null, int maxProfiles = DefaultMaxProfiles, int maxInfoPerSid = DefaultMaxInfoPerSid, int maxInfoTotal = DefaultMaxInfoTotal,
        Func<IReadOnlyList<string>>? transcriptPolicyDirs = null)
    {
        _transcriptDirs = transcriptPolicyDirs ?? ReadTranscriptPolicyDirs;
        _profiles = profiles ?? ReadProfileList;
        _fixedVolumes = fixedVolumes ?? FixedVolumeRoots;
        _vssCopy = vssCopy ?? EsentutlVssCopy;
        _shadowIds = shadowIds ?? CurrentShadowIds;
        _readInfo = readInfo ?? ReadInfoFile;
        _remoteToolFolders = remoteToolFolders ?? DefaultRemoteToolFolders;
        _maxProfiles = maxProfiles; _maxInfoPerSid = maxInfoPerSid; _maxInfoTotal = maxInfoTotal;
    }

    public string Name => RecycleBinInfoParser.CollectedBy;
    public string Version => "1.0";
    public bool RequiresElevation => true;
    public CollectionProfile Profiles => CollectionProfile.FullForensic;

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct)
    {
        if (!ctx.IsElevated)
            return CollectorOutcome.NotAvailable("Activitatea utilizatorilor (NTUSER.DAT, UsrClass.dat, Coșul de reciclare $I): necesită drepturi de administrator; nimic nu a fost colectat.", "profiluri și $Recycle.Bin");
        var o = new CollectorOutcome
        {
            Source = "profilurile din ProfileList și $Recycle.Bin de pe volumele fixe",
            Tool = "esentutl.exe /vss (hive-uri), copiere directă ($I)", ToolVersion = ToolRunner.FileVersion(ToolRunner.System32("esentutl.exe")),
        };
        var before = _shadowIds();
        var vssUsed = new System.Runtime.CompilerServices.StrongBox<bool>(false);
        try
        {
            CollectHives(ctx, o, vssUsed, ct);
            CollectRecycleBin(ctx, o, ct);
            CollectRemoteToolLogs(ctx, o, vssUsed, ct, includeTranscripts: true);
        }
        finally
        {
            // also on failure and cancellation: a shadow copy esentutl did not release is reported (and audited, the outcome may be lost on cancellation)
            if (vssUsed.Value) CheckLeftoverShadows(ctx, o, before);
        }
        o.Status = o.Evidence.Count > 0 ? (o.Errors.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success)
                 : o.Errors.Count > 0 ? EvidenceStatus.Failed : EvidenceStatus.Empty;
        return o;
    }

    /// <summary>
    /// Only the remote-tool session logs (used by <see cref="RemoteToolLogsCollector"/> in the Standard profile): same copy rules, shadow-copy check and
    /// status as in the full run. Profiles skipped for an unsafe path are reported here, because the hive step that reports them does not run.
    /// </summary>
    internal CollectorOutcome CollectRemoteToolLogsOnly(CollectorContext ctx, CancellationToken ct)
    {
        var o = new CollectorOutcome
        {
            Source = "jurnalele de sesiune AnyDesk / TeamViewer din profiluri, ProgramData și Program Files",
            Tool = "copiere directă; esentutl.exe /vss doar pentru un fișier blocat", ToolVersion = ToolRunner.FileVersion(ToolRunner.System32("esentutl.exe")),
        };
        var before = _shadowIds();
        var vssUsed = new System.Runtime.CompilerServices.StrongBox<bool>(false);
        try { CollectRemoteToolLogs(ctx, o, vssUsed, ct, reportUnsafeProfiles: true); }
        finally { if (vssUsed.Value) CheckLeftoverShadows(ctx, o, before); }
        o.Status = o.Evidence.Count > 0 ? (o.Errors.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success)
                 : o.Errors.Count > 0 ? EvidenceStatus.Failed : EvidenceStatus.Empty;
        return o;
    }

    // ---- hives ----

    private void CollectHives(CollectorContext ctx, CollectorOutcome o, System.Runtime.CompilerServices.StrongBox<bool> vssUsed, CancellationToken ct)
    {
        IReadOnlyList<UserProfileEntry> profiles;
        try { profiles = _profiles(); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        {
            o.Errors.Add("Lista profilurilor (ProfileList) nu a putut fi citită: " + ErrorText.Of(ex).TrimEnd('.') + "; NTUSER.DAT și UsrClass.dat nu au fost colectate.");
            return;
        }
        int taken = 0;
        var logDir = Path.Combine(ctx.Case.Root, "Logs", "tools");
        var ordered = profiles.OrderBy(p => p.KeyName, StringComparer.OrdinalIgnoreCase).ToList();
        for (int i = 0; i < ordered.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var p = ordered[i];
            var sid = p.KeyName;
            if (!IsSid(sid)) { o.Errors.Add($"ProfileList: cheia „{Shorten(sid)}” nu este un SID și a fost omisă (de exemplu copia .bak a unui profil deteriorat)."); continue; }
            if (taken >= _maxProfiles)
            {
                o.Errors.Add($"Limita profilurilor colectate ({_maxProfiles}) a fost atinsă; intrări din ProfileList rămase necolectate: {ordered.Count - i}.");
                break;
            }
            bool service = ServiceSids.Contains(sid, StringComparer.OrdinalIgnoreCase);
            var why = UnsafeProfilePath(p.ProfilePath);
            if (why.Length > 0)
            {
                if (service) o.Commands.Add($"{sid}: profil de serviciu omis ({why})");
                else o.Errors.Add($"Profilul {sid}: {why}; hive-urile lui nu au fost colectate.");
                continue;
            }
            var folder = Probe(p.ProfilePath);
            if (folder.State != ProbeState.Exists)
            {
                if (service) o.Commands.Add($"{sid}: profil de serviciu fără folder, omis");
                else o.Errors.Add(folder.State == ProbeState.Missing
                    ? $"Profilul {sid}: folderul profilului lipsește ({p.ProfilePath}); hive-urile lui nu au fost colectate."
                    : $"Profilul {sid}: folderul profilului nu poate fi citit ({p.ProfilePath}: {folder.Detail}); hive-urile lui nu au fost colectate.");
                continue;
            }
            var ntuser = Path.Combine(p.ProfilePath, "NTUSER.DAT");
            var usrclass = Path.Combine(p.ProfilePath, "AppData", "Local", "Microsoft", "Windows", "UsrClass.dat");
            if (service && Probe(ntuser).State != ProbeState.Exists && Probe(usrclass).State != ProbeState.Exists)
            {
                o.Commands.Add($"{sid}: profil de serviciu fără hive, omis");
                continue;
            }
            taken++;
            CopyHive(ctx, o, sid, p.ProfilePath, ntuser, "NTUSER.DAT", "ntuser_hive", "NTUSER", logDir, vssUsed, ct);
            CopyHive(ctx, o, sid, p.ProfilePath, usrclass, "UsrClass.dat", "usrclass_hive", "UsrClass", logDir, vssUsed, ct);
            CopyNotepadTabs(ctx, o, sid, p.ProfilePath, logDir, vssUsed, ct);
        }
    }

    // ---- Notepad tab state ----

    /// <summary>Folder of the Windows 11 Notepad (Store app) tab files, below a profile.</summary>
    public static readonly string[] NotepadTabStateRelative = ["AppData", "Local", "Packages", "Microsoft.WindowsNotepad_8wekyb3d8bbwe", "LocalState", "TabState"];
    public const int MaxNotepadFilesPerProfile = 500;
    public const long MaxNotepadFileBytes = NotepadTabStateParser.MaxFileBytes;
    /// <summary>Directory entries looked at in one TabState folder before stopping.</summary>
    public const int MaxNotepadEntries = 10_000;

    /// <summary>
    /// Copies the <c>*.bin</c> files of a profile's Notepad TabState folder: a missing folder is normal (Notepad from the Store not used) and gives no error; reparse
    /// points (the folder path, the folder itself, a file) are not followed; at most <see cref="MaxNotepadFilesPerProfile"/> files of at most
    /// <see cref="MaxNotepadFileBytes"/> bytes are taken, every cap reached is reported. The files are small and normally not locked, so they are read directly;
    /// a file that cannot be opened is copied from a VSS snapshot (the same esentutl delegate as the hives).
    /// </summary>
    private void CopyNotepadTabs(CollectorContext ctx, CollectorOutcome o, string sid, string profilePath, string logDir,
                                 System.Runtime.CompilerServices.StrongBox<bool> vssUsed, CancellationToken ct)
    {
        var folder = Path.Combine([profilePath, .. NotepadTabStateRelative]);
        var link = ReparseOnPath(folder, out var unreadable);   // before the first look at the folder: behind a link it can lie on another computer
        if (unreadable.Length > 0) { o.Errors.Add($"Notepad TabState ({sid}): folderul nu poate fi citit ({unreadable})."); return; }
        if (link.Length > 0) { o.Errors.Add($"Notepad TabState ({sid}): calea trece printr-o legătură (reparse point: {link}), care nu este urmată; filele nu au fost colectate."); return; }
        var probe = Probe(folder);
        if (probe.State == ProbeState.Missing) return;
        if (probe.State == ProbeState.Unreadable) { o.Errors.Add($"Notepad TabState ({sid}): folderul nu poate fi citit ({probe.Detail})."); return; }
        if (!probe.IsDirectory) { o.Errors.Add($"Notepad TabState ({sid}): {folder} nu este un folder; omis."); return; }

        string? destDir = null;
        int taken = 0, examined = 0;
        try
        {
            // at most MaxNotepadEntries + 1 entries are read before sorting: a folder flooded with millions of files is never held in memory
            var entries = new DirectoryInfo(folder).EnumerateFileSystemInfos("*.bin").Take(MaxNotepadEntries + 1).ToList();
            foreach (var e in entries.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                if (++examined > MaxNotepadEntries) { o.Errors.Add($"Notepad TabState ({sid}): peste {MaxNotepadEntries} de intrări; restul nu au fost cercetate."); break; }
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) { o.Errors.Add($"Notepad TabState ({sid}): {Shorten(e.Name)} este o legătură (reparse point), nu este urmată."); continue; }
                if (e is not FileInfo fi) continue;
                if (!IsSafeChildName(fi.Name)) { o.Errors.Add($"Notepad TabState ({sid}): numele „{Shorten(fi.Name)}” nu este un nume de fișier permis; omis."); continue; }
                // only tab file names (GUID .bin / .0.bin / .1.bin) are taken, as the import does
                if (!LogAnalyzer.Dfir.FileSystem.NotepadTabStateParser.TryTabFileName(fi.Name, out _, out _)) continue;
                if (taken >= MaxNotepadFilesPerProfile) { o.Errors.Add($"Notepad TabState ({sid}): limita de {MaxNotepadFilesPerProfile} de fișiere a fost atinsă; restul nu au fost colectate."); break; }
                if (fi.Length > MaxNotepadFileBytes) { o.Errors.Add($"Notepad TabState ({sid}): {fi.Name} are {fi.Length} octeți, peste limita de {MaxNotepadFileBytes}; necopiat."); continue; }

                destDir ??= CreateDir(Path.Combine(ctx.Case.RawDir("UserActivity"), "NotepadTabState", sid));
                var dest = Unique(Path.Combine(destDir, CaseWorkspaceSafe(fi.Name)));
                if (!Path.GetFullPath(dest).StartsWith(destDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                { o.Errors.Add($"Notepad TabState ({sid}): numele „{Shorten(fi.Name)}” ar ieși din folderul probei; omis."); continue; }
                string how = "copiat direct";
                try
                {
                    bool tooBig;
                    using (var src = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
                    {
                        // capped copy: a file that grew after the size check is not copied past the limit
                        var buf = new byte[81920]; long total = 0; int n;
                        while ((n = src.Read(buf, 0, (int)Math.Min(buf.Length, MaxNotepadFileBytes + 1 - total))) > 0) { dst.Write(buf, 0, n); total += n; if (total > MaxNotepadFileBytes) break; }
                        tooBig = total > MaxNotepadFileBytes;
                    }
                    if (tooBig) { TryDelete(dest); o.Errors.Add($"Notepad TabState ({sid}): {fi.Name} a crescut peste limita de {MaxNotepadFileBytes} octeți în timpul copierii; necopiat."); continue; }
                }
                catch (UnauthorizedAccessException ex)
                {
                    TryDelete(dest);
                    o.Errors.Add($"Notepad TabState ({sid}): {fi.Name} nu poate fi citit ({ErrorText.Of(ex).TrimEnd('.')}); accesul refuzat nu este ocolit prin copia de umbră.");
                    continue;
                }
                // only a sharing violation (the tab is open in Notepad) falls back to the shadow copy: an access-denied file (deny ACE) is reported,
                // so a user cannot force hundreds of VSS copies
                catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException && (ex.HResult & 0xFFFF) is 32 or 33)
                {
                    TryDelete(dest);
                    vssUsed.Value = true;
                    var run = _vssCopy(fi.FullName, dest, logDir, $"esentutl_notepad_{sid}_{taken}", ct);
                    o.Commands.Add(run.CommandLine);
                    if (run.ExitCode != 0 || !File.Exists(dest))
                    {
                        TryDelete(dest);
                        o.Errors.Add($"Notepad TabState ({sid}): {fi.Name} nu a putut fi citit direct ({ErrorText.Of(ex).TrimEnd('.')}) și copierea din copia de umbră a eșuat (cod {run.ExitCode}).");
                        continue;
                    }
                    if (new FileInfo(dest).Length > MaxNotepadFileBytes) { TryDelete(dest); o.Errors.Add($"Notepad TabState ({sid}): {fi.Name} din copia de umbră depășește limita de {MaxNotepadFileBytes} octeți; necopiat."); continue; }
                    how = "copiat din copia de umbră VSS (citirea directă a eșuat)";
                }
                catch (IOException ex)
                {
                    TryDelete(dest);
                    o.Errors.Add($"Notepad TabState ({sid}): {fi.Name} nu a putut fi copiat ({ErrorText.Of(ex).TrimEnd('.')}).");
                    continue;
                }
                // the entry was checked before the open: a file swapped for a link meanwhile is dropped, never registered
                if (ReparseOnPath(fi.FullName).Length > 0)
                {
                    TryDelete(dest);
                    o.Errors.Add($"Notepad TabState ({sid}): {fi.Name} a devenit o legătură (reparse point) în timpul copierii; copia a fost eliminată.");
                    continue;
                }
                try { File.SetLastWriteTimeUtc(dest, fi.LastWriteTimeUtc); } catch (IOException) { }
                o.Evidence.Add(ctx.Case.RegisterStored(dest, fi.FullName, $"NotepadTabState:{sid}", NotepadTabStateParser.SourceTypeName, TemporalType.Historical, Name, Version,
                    notes: $"Fila Notepad (TabState), profil {sid} ({profilePath}), {how}; SHA-256 calculat la colectare."));
                taken++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { o.Errors.Add($"Notepad TabState ({sid}): folderul nu poate fi citit ({ErrorText.Of(ex).TrimEnd('.')})."); }
    }

    // ---- remote-access tool session logs ----

    /// <summary>A folder of a remote-access tool and the session logs looked for in it. <see cref="Scope"/> names the place in the case ("ProgramData", "ProgramFiles", a SID).</summary>
    public sealed record RemoteToolFolder(string Scope, string Tool, string Folder, IReadOnlyList<string> Files, string Sub = "");

    private static readonly (string Tool, string[] Relative, string[] Files, string Sub)[] RemoteToolProfileFolders =
    [
        ("AnyDesk", ["AppData", "Roaming", "AnyDesk"], ["connection_trace.txt", "ad.trace"], ""),
        ("TeamViewer", ["AppData", "Roaming", "TeamViewer"], ["Connections.txt"], ""),
        // RustDesk: the rotated logs are found by pattern (see WithPatternLogs): the client writes in log, the server side in log/server, the connection manager in log/cm
        ("RustDesk", ["AppData", "Roaming", "RustDesk", "log"], [], "log"),
        ("RustDesk", ["AppData", "Roaming", "RustDesk", "log", "server"], [], Path.Combine("log", "server")),
        ("RustDesk", ["AppData", "Roaming", "RustDesk", "log", "cm"], [], Path.Combine("log", "cm")),
    ];

    public const int MaxRemoteToolFilesTotal = 2_000;

    /// <summary>Size cap of one session log: that of the parser that will read it.</summary>
    public static long MaxRemoteToolLogBytes(string fileName) => RemoteToolLogFormats.ByName(fileName) switch
    {
        RemoteToolLogFormats.AnyDeskTrace => AnyDeskTraceParser.MaxFileBytes,
        RemoteToolLogFormats.AnyDeskConnectionTrace => AnyDeskConnectionTraceParser.MaxFileBytes,
        RemoteToolLogFormats.TeamViewerLogfile => TeamViewerLogfileParser.MaxFileBytes,
        RemoteToolLogFormats.RustDeskLog => RustDeskLogParser.MaxFileBytes,
        RemoteToolLogFormats.PsTranscript => LogAnalyzer.Dfir.Scripting.PowerShellTranscriptParser.MaxFileBytes,
        _ => TeamViewerConnectionsParser.MaxFileBytes,
    };

    // ---- PowerShell transcripts ----

    /// <summary>The tool name of the transcript folders in the work list of <see cref="CollectRemoteToolLogs"/>.</summary>
    internal const string TranscriptTool = "PowerShell";
    private const string TranscriptPolicySubKey = @"Software\Policies\Microsoft\Windows\PowerShell\Transcription";
    /// <summary>Most transcript entries listed per folder, most yyyyMMdd sub-folders of one Documents, most folders and levels walked under the policy directory.</summary>
    public const int MaxTranscriptEntriesPerFolder = 2_000, MaxTranscriptDateFolders = 400, MaxTranscriptPolicyFolders = 2_000, MaxTranscriptPolicyDepth = 8;
    private static readonly Regex DateFolder = new(@"^\d{8}$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

    /// <summary>OutputDirectory of the transcription policy: HKLM, then the HKCU of the running user (other users' hives are not loaded here). Raw values, may hold %VARIABLES%.</summary>
    private static IReadOnlyList<string> ReadTranscriptPolicyDirs()
    {
        var list = new List<string>();
        foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using var key = root.OpenSubKey(TranscriptPolicySubKey);
                if (key?.GetValue("OutputDirectory", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string v && v.Trim().Length > 0) list.Add(v.Trim());
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return list;
    }

    /// <summary>Documents (the root, where Windows PowerShell writes by default) and its yyyyMMdd sub-folders (depth 1) of a profile.</summary>
    internal static IEnumerable<RemoteToolFolder> TranscriptFoldersOfProfile(string scope, string profilePath, CollectorOutcome? o = null)
    {
        var docs = Path.Combine(profilePath, "Documents");
        yield return new(scope, TranscriptTool, docs, [], "Documents");
        if (ReparseOnPath(docs).Length > 0) yield break;   // not listed: behind a link it can lie on another computer; the folder above is refused with its reason when it is collected
        List<string> subs;
        try { subs = Directory.Exists(docs) ? Directory.EnumerateDirectories(docs).Where(d => DateFolder.IsMatch(Path.GetFileName(d))).Take(MaxTranscriptDateFolders + 1).ToList() : []; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { subs = []; }
        if (subs.Count > MaxTranscriptDateFolders)
        {
            o?.Errors.Add($"Transcrieri PowerShell: folderul {Shorten(docs)} are peste {MaxTranscriptDateFolders} de subfoldere cu nume de dată (limita de subfoldere de dată); cele de peste limită nu au fost colectate.");
            subs = subs.Take(MaxTranscriptDateFolders).ToList();
        }
        foreach (var d in subs) yield return new(scope, TranscriptTool, d, [], Path.Combine("Documents", Path.GetFileName(d)));
    }

    /// <summary>
    /// The folders of the policy OutputDirectory values, walked recursively (bounded). A network (UNC) directory is not followed and is reported; a value that is not an absolute
    /// local path is reported too.
    /// </summary>
    private List<RemoteToolFolder> TranscriptPolicyFolders(CollectorOutcome o)
    {
        var result = new List<RemoteToolFolder>();
        IReadOnlyList<string> raw;
        try { raw = _transcriptDirs(); }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        { o.Errors.Add("Transcrieri PowerShell: directorul din politică nu a putut fi citit (" + ErrorText.Of(ex).TrimEnd('.') + ")."); return result; }
        int scopeNo = 0;
        foreach (var value in raw.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            scopeNo++;
            var dir = Environment.ExpandEnvironmentVariables(value);
            if (dir.StartsWith(@"\\", StringComparison.Ordinal) || dir.StartsWith("//", StringComparison.Ordinal))
            {
                o.Errors.Add($"Transcrieri PowerShell: director de transcriere în rețea, necolectat ({Shorten(dir)}).");
                continue;
            }
            if (!Path.IsPathFullyQualified(dir) || dir.Contains('%'))
            {
                o.Errors.Add($"Transcrieri PowerShell: directorul din politică ({Shorten(dir)}) nu este o cale locală completă; necolectat.");
                continue;
            }
            var scope = "PolicyDir" + (scopeNo > 1 ? scopeNo.ToString(CultureInfo.InvariantCulture) : "");
            int before = result.Count;
            bool depthCut = false, childrenCut = false;
            var queue = new Queue<(string Dir, string Rel, int Depth)>();
            queue.Enqueue((dir, "Output", 0));
            while (queue.Count > 0 && result.Count - before < MaxTranscriptPolicyFolders)
            {
                var (d, rel, depth) = queue.Dequeue();
                result.Add(new(scope, TranscriptTool, d, [], rel));
                if (ReparseOnPath(d).Length > 0) continue;   // not listed; the folder just added is refused with its reason when it is collected
                try
                {
                    int seen = 0;
                    foreach (var child in Directory.EnumerateDirectories(d))
                    {
                        if (++seen > MaxTranscriptPolicyFolders) { childrenCut = true; break; }
                        // a link is not walked
                        try { if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0) continue; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                        if (depth >= MaxTranscriptPolicyDepth) { depthCut = true; break; }
                        queue.Enqueue((child, Path.Combine(rel, CaseWorkspaceSafe(Path.GetFileName(child))), depth + 1));
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            if (queue.Count > 0) o.Errors.Add($"Transcrieri PowerShell: directorul {Shorten(dir)} are peste {MaxTranscriptPolicyFolders} de foldere (limita de foldere parcurse); restul nu au fost parcurse.");
            if (depthCut) o.Errors.Add($"Transcrieri PowerShell: directorul {Shorten(dir)} are subfoldere sub nivelul {MaxTranscriptPolicyDepth} (limita de adâncime); acestea nu au fost parcurse.");
            if (childrenCut) o.Errors.Add($"Transcrieri PowerShell: un folder din {Shorten(dir)} are peste {MaxTranscriptPolicyFolders} de subfoldere (limita de foldere parcurse); cele de peste limită nu au fost parcurse.");
        }
        return result;
    }

    /// <summary>Most TeamViewer log files kept per folder (TeamViewer15_Logfile.log, TeamViewer15_Logfile_OLD.log, other versions side by side).</summary>
    public const int MaxTeamViewerLogfilesPerFolder = 16;

    /// <summary>Most RustDesk log files kept per folder: the newest by name / time (the client rotates daily or at 16 MiB and keeps up to 90).</summary>
    public const int MaxRustDeskLogsPerFolder = 30;
    private const int MaxRustDeskFolderEntries = 1_000_000;

    /// <summary>Sort key of a RustDesk log name: "rCURRENT" is the file being written (newest); a rotated file carries its timestamp in the name. Null when the name is not a RustDesk log.</summary>
    internal static string? RustDeskRank(string name)
    {
        if (RemoteToolLogFormats.ByName(name) != RemoteToolLogFormats.RustDeskLog) return null;
        if (name.Length >= 10 + 19 && char.IsAsciiDigit(name[10])) return name.Substring(10, 19);
        return "9999-99-99_99-99-99";
    }

    /// <summary>
    /// The newest <see cref="MaxRustDeskLogsPerFolder"/> RustDesk logs of a folder: the files being written (rCURRENT, found by their own narrow search, so a folder full of rotated
    /// files cannot hide them), then the rotated ones by the time in the name, newest first. The rotated ones are chosen while ALL the entries are read (a bounded sorted set), so the
    /// choice does not depend on the order of the enumeration; only a folder of more than <see cref="MaxRustDeskFolderEntries"/> entries is cut short.
    /// </summary>
    internal static List<string> RustDeskLogsOf(string folder)
    {
        var current = new List<string>();
        var newest = new SortedSet<(string Rank, string Name)>(Comparer<(string Rank, string Name)>.Create((a, b) =>
        {
            int c = string.CompareOrdinal(a.Rank, b.Rank);
            return c != 0 ? c : StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name);
        }));
        try
        {
            // review r2 2026-11-16: the cap was applied BEFORE the name check, so 30 decoys named "rustdesk_rcurrent!NN.log" (sorted before ".") hid the real file;
            // the name is checked first, the cap counts only the real ones
            foreach (var path in Directory.EnumerateFiles(folder, "rustdesk_rcurrent*.log").Take(MaxRustDeskFolderEntries))
            {
                var n = Path.GetFileName(path);
                if (RustDeskRank(n) is not null && current.Count < MaxRustDeskLogsPerFolder) current.Add(n);
            }
            current.Sort(StringComparer.OrdinalIgnoreCase);
            int room = Math.Max(0, MaxRustDeskLogsPerFolder - current.Count);
            if (room > 0)
                foreach (var path in Directory.EnumerateFiles(folder, "rustdesk_r*.log").Take(MaxRustDeskFolderEntries))
                {
                    var n = Path.GetFileName(path);
                    if (RustDeskRank(n) is not { } rank || current.Contains(n, StringComparer.OrdinalIgnoreCase)) continue;
                    if (rank.StartsWith("9999", StringComparison.Ordinal)) continue;     // a current file beyond the ones above (cannot happen: they were all listed)
                    newest.Add((rank, n));
                    if (newest.Count > room) newest.Remove(newest.Min);
                }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the per-file steps report what they cannot read
        return [.. current, .. newest.Reverse().Select(x => x.Name)];
    }

    /// <summary>The fixed names of the folder plus, for TeamViewer, the main logs <c>TeamViewer&lt;NN&gt;_Logfile[_OLD].log</c> found in it (the version number is part of the name).</summary>
    private static IEnumerable<string> WithPatternLogs(RemoteToolFolder w, CollectorOutcome? o = null)
    {
        var names = new List<string>(w.Files);
        if (w.Tool.Equals(TranscriptTool, StringComparison.Ordinal))
        {
            try
            {
                int seen = 0;
                foreach (var path in Directory.EnumerateFiles(w.Folder, "PowerShell_transcript*.txt"))
                {
                    if (++seen > MaxTranscriptEntriesPerFolder)
                    {
                        o?.Errors.Add($"Transcrieri PowerShell: folderul {Shorten(w.Folder)} are peste {MaxTranscriptEntriesPerFolder} de fișiere de transcriere (limita de fișiere pe folder); restul nu au fost colectate.");
                        break;
                    }
                    var n = Path.GetFileName(path);
                    if (RemoteToolLogFormats.ByName(n) == RemoteToolLogFormats.PsTranscript) names.Add(n);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the per-file steps report what they cannot read
            return names;
        }
        if (w.Tool.Equals("RustDesk", StringComparison.Ordinal)) { names.AddRange(RustDeskLogsOf(w.Folder)); return names; }
        if (!w.Tool.Equals("TeamViewer", StringComparison.Ordinal)) return names;
        try
        {
            foreach (var path in Directory.EnumerateFiles(w.Folder, "TeamViewer*_Logfile*.log").Take(256))
            {
                var n = Path.GetFileName(path);
                if (RemoteToolLogFormats.ByName(n) == RemoteToolLogFormats.TeamViewerLogfile && !names.Contains(n, StringComparer.OrdinalIgnoreCase)
                    && names.Count(x => RemoteToolLogFormats.ByName(x) == RemoteToolLogFormats.TeamViewerLogfile) < MaxTeamViewerLogfilesPerFolder) names.Add(n);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // the per-file steps report what they cannot read
        return names;
    }

    private static IReadOnlyList<RemoteToolFolder> DefaultRemoteToolFolders()
    {
        var list = new List<RemoteToolFolder>();
        var pd = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
        var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (pd.Length > 0) list.Add(new("ProgramData", "AnyDesk", Path.Combine(pd, "AnyDesk"), ["connection_trace.txt", "ad_svc.trace"]));
        if (pf.Length > 0) list.Add(new("ProgramFiles", "TeamViewer", Path.Combine(pf, "TeamViewer"), ["Connections_incoming.txt"]));
        if (pf86.Length > 0 && !pf86.Equals(pf, StringComparison.OrdinalIgnoreCase)) list.Add(new("ProgramFilesX86", "TeamViewer", Path.Combine(pf86, "TeamViewer"), ["Connections_incoming.txt"]));
        // the RustDesk service runs as LocalService: its logs are under that service profile, not under a user profile
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (win.Length > 0)
        {
            var svc = Path.Combine(win, "ServiceProfiles", "LocalService", "AppData", "Roaming", "RustDesk", "log");
            list.Add(new("LocalService", "RustDesk", svc, [], "log"));
            list.Add(new("LocalService", "RustDesk", Path.Combine(svc, "server"), [], Path.Combine("log", "server")));
            list.Add(new("LocalService", "RustDesk", Path.Combine(svc, "cm"), [], Path.Combine("log", "cm")));
        }
        return list;
    }

    /// <summary>
    /// Copies the session logs of AnyDesk (connection_trace.txt, ad.trace in every profile's AppData\Roaming\AnyDesk; connection_trace.txt and ad_svc.trace in ProgramData\AnyDesk)
    /// and TeamViewer (Connections.txt per profile; Connections_incoming.txt in Program Files) and RustDesk (the newest 30 rustdesk_r*.log of log, log/server and log/cm per profile and of the LocalService service profile) with the rules of the Notepad tabs: a missing folder or file is normal and no error;
    /// no component of the path may be a reparse point; a file over the parser's size cap, an empty file and a file that grew during the copy are not taken (a partial copy is
    /// deleted); a locked file falls back to the shadow copy only on a sharing violation; every error goes in the step's note.
    /// </summary>
    private void CollectRemoteToolLogs(CollectorContext ctx, CollectorOutcome o, System.Runtime.CompilerServices.StrongBox<bool> vssUsed, CancellationToken ct, bool reportUnsafeProfiles = false, bool includeTranscripts = false)
    {
        var logDir = Path.Combine(ctx.Case.Root, "Logs", "tools");
        var work = new List<RemoteToolFolder>();
        var transcriptWork = new List<RemoteToolFolder>();
        try
        {
            int taken = 0;
            foreach (var p in _profiles().OrderBy(p => p.KeyName, StringComparer.OrdinalIgnoreCase))
            {
                if (!IsSid(p.KeyName)) continue;
                if (UnsafeProfilePath(p.ProfilePath) is { Length: > 0 } why)
                {
                    // reported once, by the hive step; in the logs-only run there is no hive step, so it is reported here
                    if (reportUnsafeProfiles) o.Errors.Add($"Profilul {p.KeyName} nu a fost cercetat pentru jurnalele de sesiune: {why}");
                    continue;
                }
                if (++taken > _maxProfiles) break;
                foreach (var (tool, rel, files, sub) in RemoteToolProfileFolders)
                    work.Add(new(p.KeyName, tool, Path.Combine([p.ProfilePath, .. rel]), files, sub));
                if (includeTranscripts) transcriptWork.AddRange(TranscriptFoldersOfProfile(p.KeyName, p.ProfilePath, o));
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
        { o.Errors.Add("Jurnalele uneltelor de acces de la distanță: lista profilurilor nu a putut fi citită (" + ErrorText.Of(ex).TrimEnd('.') + "); jurnalele din profiluri nu au fost colectate."); }
        work.AddRange(_remoteToolFolders());
        // the transcripts come last: the remote-tool logs are taken first when the file count cap is reached
        if (includeTranscripts) { transcriptWork.InsertRange(0, TranscriptPolicyFolders(o)); work.AddRange(transcriptWork); }
        // lab 2026-11-16: the LocalService profile is also a ProfileList row (S-1-5-19), so its RustDesk folder was listed twice and every file copied twice
        // under two evidence ids; one folder (full path, case-insensitive, without a trailing separator) is read once, by its first listing
        work = work.GroupBy(w => Path.GetFullPath(w.Folder).TrimEnd(Path.DirectorySeparatorChar), StringComparer.OrdinalIgnoreCase).Select(g => g.First()).ToList();

        int copied = 0;
        foreach (var w in work)
        {
            ct.ThrowIfCancellationRequested();
            var label = $"Jurnale {w.Tool} ({w.Scope})";
            var link = ReparseOnPath(w.Folder, out var unreadable);   // before the first look at the folder, as above
            if (unreadable.Length > 0) { o.Errors.Add($"{label}: folderul nu poate fi citit ({unreadable})."); continue; }
            if (link.Length > 0) { o.Errors.Add($"{label}: calea trece printr-o legătură (reparse point: {Shorten(link)}), care nu este urmată; jurnalele nu au fost colectate."); continue; }
            var probe = Probe(w.Folder);
            if (probe.State == ProbeState.Missing) continue;
            if (probe.State == ProbeState.Unreadable) { o.Errors.Add($"{label}: folderul nu poate fi citit ({probe.Detail})."); continue; }
            if (!probe.IsDirectory) { o.Errors.Add($"{label}: {Shorten(w.Folder)} nu este un folder; omis."); continue; }
            foreach (var name in WithPatternLogs(w, o))
            {
                ct.ThrowIfCancellationRequested();
                var srcPath = Path.Combine(w.Folder, name);
                var fp = Probe(srcPath);
                if (fp.State == ProbeState.Missing) continue;
                if (fp.State == ProbeState.Unreadable) { o.Errors.Add($"{label}: {name} nu poate fi citit ({fp.Detail})."); continue; }
                if (fp.IsDirectory) { o.Errors.Add($"{label}: {name} este un folder, nu un fișier; omis."); continue; }
                if (fp.IsReparse) { o.Errors.Add($"{label}: {name} este o legătură (reparse point), nu este urmată."); continue; }
                if (copied >= MaxRemoteToolFilesTotal) { o.Errors.Add($"{label}: limita de {MaxRemoteToolFilesTotal} de fișiere a fost atinsă; restul nu au fost colectate."); return; }
                long cap = MaxRemoteToolLogBytes(name);
                long len;
                try { len = new FileInfo(srcPath).Length; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { o.Errors.Add($"{label}: {name} nu poate fi citit ({ErrorText.Of(ex).TrimEnd('.')})."); continue; }
                if (len == 0) { o.Commands.Add($"{label}: {name} este gol, omis"); continue; }
                if (len > cap) { o.Errors.Add($"{label}: {name} are {len} octeți, peste limita de {cap}; necopiat."); continue; }

                // one folder per place and tool; a second run into the same case gets a new folder, so the file name (which names its format) stays exact
                var baseDir = Path.Combine(ctx.Case.RawDir("UserActivity"), "RemoteToolLogs", CaseWorkspaceSafe(w.Scope), CaseWorkspaceSafe(w.Tool));
                if (w.Sub.Length > 0) baseDir = Path.Combine([baseDir, .. w.Sub.Split(Path.DirectorySeparatorChar).Select(CaseWorkspaceSafe)]);
                var destDir = baseDir;
                for (int i = 1; File.Exists(Path.Combine(destDir, name)); i++) destDir = baseDir + "_" + i;
                CreateDir(destDir);
                var dest = Path.Combine(destDir, name);
                string how = "copiat direct";
                try
                {
                    bool tooBig;
                    using (var src = new FileStream(srcPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var dst = new FileStream(dest, FileMode.CreateNew, FileAccess.Write))
                    {
                        var buf = new byte[81920]; long total = 0; int n;
                        while ((n = src.Read(buf, 0, (int)Math.Min(buf.Length, cap + 1 - total))) > 0) { dst.Write(buf, 0, n); total += n; if (total > cap) break; }
                        tooBig = total > cap;
                    }
                    if (tooBig) { TryDelete(dest); o.Errors.Add($"{label}: {name} a crescut peste limita de {cap} octeți în timpul copierii; necopiat."); continue; }
                }
                catch (UnauthorizedAccessException ex)
                {
                    TryDelete(dest);
                    o.Errors.Add($"{label}: {name} nu poate fi citit ({ErrorText.Of(ex).TrimEnd('.')}); accesul refuzat nu este ocolit prin copia de umbră.");
                    continue;
                }
                catch (IOException ex) when (ex is not FileNotFoundException and not DirectoryNotFoundException && (ex.HResult & 0xFFFF) is 32 or 33)
                {
                    TryDelete(dest);
                    vssUsed.Value = true;
                    var run = _vssCopy(srcPath, dest, logDir, $"esentutl_remotetool_{CaseWorkspaceSafe(w.Scope)}_{copied}", ct);
                    o.Commands.Add(run.CommandLine);
                    if (run.ExitCode != 0 || !File.Exists(dest))
                    {
                        TryDelete(dest);
                        o.Errors.Add($"{label}: {name} nu a putut fi citit direct ({ErrorText.Of(ex).TrimEnd('.')}) și copierea din copia de umbră a eșuat (cod {run.ExitCode}).");
                        continue;
                    }
                    if (new FileInfo(dest).Length > cap) { TryDelete(dest); o.Errors.Add($"{label}: {name} din copia de umbră depășește limita de {cap} octeți; necopiat."); continue; }
                    how = "copiat din copia de umbră VSS (citirea directă a eșuat)";
                }
                catch (IOException ex)
                {
                    TryDelete(dest);
                    o.Errors.Add($"{label}: {name} nu a putut fi copiat ({ErrorText.Of(ex).TrimEnd('.')}).");
                    continue;
                }
                if (ReparseOnPath(srcPath).Length > 0)
                {
                    TryDelete(dest);
                    o.Errors.Add($"{label}: {name} a devenit o legătură (reparse point) în timpul copierii; copia a fost eliminată.");
                    continue;
                }
                try { File.SetLastWriteTimeUtc(dest, new FileInfo(srcPath).LastWriteTimeUtc); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                o.Evidence.Add(ctx.Case.RegisterStored(dest, srcPath, $"RemoteToolLogs:{w.Scope}:{w.Tool}", RemoteToolLogFormats.ByName(name)!, TemporalType.Historical, Name, Version,
                    notes: $"Jurnal de sesiune {w.Tool} ({name}), loc: {w.Scope} ({Shorten(w.Folder)}), {how}; SHA-256 calculat la colectare. Ora din jurnal este ora locală a stației."));
                copied++;
            }
        }
    }

    private void CopyHive(CollectorContext ctx, CollectorOutcome o, string sid, string profilePath, string src, string fileName, string sourceType, string source,
                          string logDir, System.Runtime.CompilerServices.StrongBox<bool> vssUsed, CancellationToken ct)
    {
        var link = ReparseOnPath(src);
        if (link.Length > 0) { o.Errors.Add($"{fileName} ({sid}): calea trece printr-o legătură (reparse point: {link}), care nu este urmată; hive-ul nu a fost colectat."); return; }
        var probe = Probe(src);
        if (probe.State == ProbeState.Missing) { o.Errors.Add($"{fileName} ({sid}): hive-ul lipsește ({src})."); return; }
        if (probe.State == ProbeState.Unreadable) { o.Errors.Add($"{fileName} ({sid}): hive-ul nu poate fi citit ({probe.Detail})."); return; }
        if (probe.IsDirectory) { o.Errors.Add($"{fileName} ({sid}): în locul hive-ului este un folder ({src}); nu a fost colectat."); return; }

        var dir = Path.Combine(ctx.Case.RawDir("UserActivity"), "Hives", sid);
        Directory.CreateDirectory(dir);
        var dest = Unique(Path.Combine(dir, fileName));
        vssUsed.Value = true;   // set before the copy: a cancelled esentutl must still trigger the leftover check
        var run = _vssCopy(src, dest, logDir, $"esentutl_{source.ToLowerInvariant()}_{sid}", ct);
        o.Commands.Add(run.CommandLine);
        if (run.ExitCode != 0 || !File.Exists(dest))
        {
            TryDelete(dest);
            o.Errors.Add($"{fileName} ({sid}): copierea din copia de umbră a eșuat (esentutl /vss, cod {run.ExitCode}); serviciul Volume Shadow Copy poate fi oprit sau indisponibil.");
            return;
        }
        o.Evidence.Add(ctx.Case.RegisterStored(dest, src, $"{source}:{sid}", sourceType, TemporalType.Historical, Name, Version,
            notes: $"Profil {sid} ({profilePath}). Copiat din copia de umbră VSS cu esentutl /vss (copia nu se schimbă în timpul citirii); SHA-256 calculat la colectare. Jurnalele de tranzacții (.LOG1/.LOG2) nu sunt copiate."));
    }

    // ---- Recycle Bin ----

    private void CollectRecycleBin(CollectorContext ctx, CollectorOutcome o, CancellationToken ct)
    {
        IReadOnlyList<string> volumes;
        try { volumes = _fixedVolumes(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            o.Errors.Add("Volumele fixe nu au putut fi listate: " + ErrorText.Of(ex).TrimEnd('.') + "; Coșul de reciclare nu a fost colectat.");
            return;
        }
        int total = 0;
        foreach (var root in volumes)
        {
            ct.ThrowIfCancellationRequested();
            var bin = Path.Combine(root, "$Recycle.Bin");
            var probe = Probe(bin);
            if (probe.State == ProbeState.Missing) { o.Commands.Add($"{root}: fără $Recycle.Bin"); continue; }
            if (probe.State == ProbeState.Unreadable) { o.Errors.Add($"Coșul de reciclare de pe {root} nu poate fi citit ({probe.Detail})."); continue; }
            if (probe.IsReparse) { o.Errors.Add($"{bin} este o legătură (reparse point) și nu este urmată; Coșul acestui volum nu a fost colectat."); continue; }
            if (!probe.IsDirectory) { o.Errors.Add($"{bin} nu este un folder; Coșul acestui volum nu a fost colectat."); continue; }

            List<FileSystemInfo> sids;
            try { sids = new DirectoryInfo(bin).EnumerateFileSystemInfos().Take(MaxSidFoldersPerVolume + 1).ToList(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            { o.Errors.Add($"Coșul de reciclare de pe {root} nu poate fi citit ({ErrorText.Of(ex).TrimEnd('.')})."); continue; }
            if (sids.Count > MaxSidFoldersPerVolume)
            {
                o.Errors.Add($"{bin}: peste {MaxSidFoldersPerVolume} de intrări; restul nu au fost cercetate.");
                sids.RemoveAt(sids.Count - 1);
            }
            foreach (var s in sids.OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                if (s.Attributes.HasFlag(FileAttributes.ReparsePoint)) { o.Errors.Add($"{bin}\\{Shorten(s.Name)}: legătură (reparse point), nu este urmată."); continue; }
                if (s is not DirectoryInfo d) continue;   // desktop.ini and the like
                if (!IsSid(d.Name)) { o.Errors.Add($"{bin}\\{Shorten(d.Name)}: numele folderului nu este un SID; folderul a fost omis."); continue; }
                if (total >= _maxInfoTotal) { o.Errors.Add($"Limita totală de fișiere $I ({_maxInfoTotal}) a fost atinsă; {bin}\\{d.Name} și ce urmează nu au fost colectate."); return; }
                total = CollectSid(ctx, o, root, d, total, ct);
            }
        }
    }

    private int CollectSid(CollectorContext ctx, CollectorOutcome o, string root, DirectoryInfo sidDir, int total, CancellationToken ct)
    {
        var sid = sidDir.Name;
        int perSid = 0, examined = 0;
        string? destDir = null;
        try
        {
            foreach (var e in sidDir.EnumerateFileSystemInfos())
            {
                ct.ThrowIfCancellationRequested();
                if (++examined > MaxEntriesPerSidFolder) { o.Errors.Add($"{sidDir.FullName}: peste {MaxEntriesPerSidFolder} de intrări; restul nu au fost cercetate."); break; }
                if (!e.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase)) continue;
                if (e.Attributes.HasFlag(FileAttributes.ReparsePoint)) { o.Errors.Add($"{sidDir.FullName}\\{Shorten(e.Name)}: legătură (reparse point), nu este urmată."); continue; }
                if (e is DirectoryInfo) { o.Errors.Add($"{sidDir.FullName}\\{Shorten(e.Name)}: un folder cu nume de $I, omis (un $I este întotdeauna un fișier)."); continue; }
                if (!IsSafeChildName(e.Name)) { o.Errors.Add($"{sidDir.FullName}: numele „{Shorten(e.Name)}” nu este un nume de fișier permis; omis."); continue; }
                if (perSid >= _maxInfoPerSid) { o.Errors.Add($"{sidDir.FullName}: limita de fișiere $I pentru un SID ({_maxInfoPerSid}) a fost atinsă; restul nu au fost colectate."); break; }
                if (total >= _maxInfoTotal) { o.Errors.Add($"Limita totală de fișiere $I ({_maxInfoTotal}) a fost atinsă; restul nu au fost colectate."); break; }
                var fi = (FileInfo)e;
                if (fi.Length > RecycleBinInfoParser.MaxInfoFileBytes)
                { o.Errors.Add($"{fi.FullName}: {fi.Length} octeți, peste limita unui $I ({RecycleBinInfoParser.MaxInfoFileBytes} octeți); necopiat."); continue; }

                byte[] first;
                try { first = _readInfo(fi.FullName); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { o.Errors.Add($"{fi.FullName}: nu poate fi citit ({ErrorText.Of(ex).TrimEnd('.')})."); continue; }
                if (first.Length > RecycleBinInfoParser.MaxInfoFileBytes)
                { o.Errors.Add($"{fi.FullName}: a crescut peste limita unui $I ({RecycleBinInfoParser.MaxInfoFileBytes} octeți); necopiat."); continue; }

                destDir ??= CreateDir(Path.Combine(ctx.Case.RawDir("UserActivity"), "RecycleBin", VolumeLabel(root), sid));
                var dest = Unique(Path.Combine(destDir, CaseWorkspaceSafe(e.Name)));
                if (!Path.GetFullPath(dest).StartsWith(destDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                { o.Errors.Add($"{sidDir.FullName}: numele „{Shorten(e.Name)}” ar ieși din folderul probei; omis."); continue; }
                using (var w = new FileStream(dest, FileMode.CreateNew, FileAccess.Write)) w.Write(first);
                try { File.SetLastWriteTimeUtc(dest, fi.LastWriteTimeUtc); } catch (IOException) { }

                byte[]? second = null;
                try { second = _readInfo(fi.FullName); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                // the entry was checked before the open; a $I swapped for a link meanwhile is dropped, never registered
                if (ReparseOnPath(fi.FullName).Length > 0)
                {
                    TryDelete(dest);
                    o.Errors.Add($"{fi.FullName}: a devenit o legătură (reparse point) în timpul copierii; copia a fost eliminată, nu este urmată.");
                    continue;
                }
                bool changed = second is null || !second.AsSpan().SequenceEqual(first);

                var notes = $"Coșul de reciclare, SID {sid}, volumul {root}. {RNoteFor(fi)}. Copiat direct (fișierul nu este blocat); SHA-256 calculat pe copie la colectare."
                          + (changed ? (second is null ? " A doua citire a sursei nu a reușit: nu se poate confirma că $I nu s-a schimbat în timpul copierii."
                                                       : " Fișierul $I s-a schimbat în timpul copierii (a doua citire diferă): s-a păstrat prima citire.") : " A doua citire a sursei este identică.");
                o.Evidence.Add(ctx.Case.RegisterStored(dest, fi.FullName, $"RecycleBin:{sid}", RecycleBinInfoParser.SourceTypeName, TemporalType.Historical, Name, Version, notes: notes));
                if (changed) o.Errors.Add($"{fi.FullName}: " + (second is null ? "a doua citire nu a reușit, schimbarea în timpul copierii nu poate fi exclusă." : "s-a schimbat în timpul copierii; s-a păstrat prima citire."));
                perSid++; total++;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { o.Errors.Add($"{sidDir.FullName}: folderul Coșului nu poate fi citit ({ErrorText.Of(ex).TrimEnd('.')})."); }
        return total;
    }

    /// <summary>Existence and size of the $R next to a $I, from the directory entry only: $R is never opened or copied.</summary>
    public static string RNoteFor(FileInfo info)
    {
        try
        {
            var r = Path.Combine(info.DirectoryName ?? "", "$R" + info.Name[2..]);
            var fi = new FileInfo(r);
            if (fi.Exists) return RecycleBinInfoParser.RNote("present", fi.Attributes.HasFlag(FileAttributes.ReparsePoint) ? null : fi.Length);
            if (Directory.Exists(r)) return RecycleBinInfoParser.RNote("present_folder");
            return RecycleBinInfoParser.RNote("absent");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException)
        { return RecycleBinInfoParser.RNote("not_checked"); }
    }

    // ---- snapshots ----

    private void CheckLeftoverShadows(CollectorContext ctx, CollectorOutcome o, IReadOnlySet<string>? before)
    {
        var after = _shadowIds();
        if (before is null || after is null)
        {
            o.Errors.Add("Nu s-a putut verifica dacă după copiere a rămas o copie de umbră (lista copiilor de umbră nu a putut fi citită).");
            return;
        }
        foreach (var id in after.Except(before, StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal))
        {
            o.Errors.Add($"După colectare a rămas o copie de umbră nouă ({id}); esentutl /vss trebuia să o elimine. Verificați dacă aparține altui program, altfel ștergeți-o.");
            try { ctx.Case.Audit(LogAnalyzer.Dfir.Case.AnalysisFootprint.ShadowLeft, $"{Name} {id}"); } catch (IOException) { }
        }
    }

    // ---- checks ----

    public static bool IsSid(string name) => name.Length <= 184 && SidRx.IsMatch(name);

    /// <summary>A name that can only be one child of the folder: no separators, no "." / "..", no invalid characters, no ADS colon.</summary>
    public static bool IsSafeChildName(string name) =>
        name.Length is > 0 and <= 255 && name is not ("." or "..") && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
        && name.IndexOfAny(['\\', '/', ':']) < 0 && name.Trim(' ', '.').Length == name.Length;

    /// <summary>Why a ProfileImagePath is refused ("" = allowed): it must be a fully qualified local drive path without "..".</summary>
    public static string UnsafeProfilePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "calea profilului lipsește din ProfileList";
        if (path.StartsWith(@"\\", StringComparison.Ordinal)) return $"calea profilului nu este locală ({Shorten(path)})";
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':') return $"calea profilului nu este o cale completă pe un volum local ({Shorten(path)})";
        if (path.Split('\\', '/').Any(s => s == "..")) return $"calea profilului conține „..” ({Shorten(path)})";
        if (path.Contains('%')) return $"calea profilului conține o variabilă neexpandată ({Shorten(path)})";
        return "";
    }

    /// <summary>The first existing component below the volume root that is a reparse point, "" when none.</summary>
    public static string ReparseOnPath(string path) => ReparseOnPath(path, out var unreadable) + (unreadable.Length > 0 ? " (atributele nu pot fi citite)" : "");

    /// <summary>The same, with the two refusals apart: a link, or (when <paramref name="unreadable"/> holds the reason) a component that cannot be asked, so that nobody is told of a link that was not seen.</summary>
    internal static string ReparseOnPath(string path, out string unreadable)
    {
        unreadable = "";
        var root = Path.GetPathRoot(path) ?? "";
        var cur = root;
        foreach (var part in path[root.Length..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
        {
            cur = Path.Combine(cur, part);
            try
            {
                var a = File.GetAttributes(cur);
                if (a.HasFlag(FileAttributes.ReparsePoint)) return cur;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return ""; }
            // fail closed: a component whose attributes cannot be read may be a link, so the path is refused, never followed
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unreadable = ErrorText.Of(ex).TrimEnd('.'); return cur; }
        }
        return "";
    }

    private enum ProbeState { Exists, Missing, Unreadable }
    private readonly record struct ProbeResult(ProbeState State, bool IsDirectory, bool IsReparse, string Detail);

    private static ProbeResult Probe(string path)
    {
        try
        {
            var a = File.GetAttributes(path);
            return new(ProbeState.Exists, a.HasFlag(FileAttributes.Directory), a.HasFlag(FileAttributes.ReparsePoint), "");
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return new(ProbeState.Missing, false, false, ""); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return new(ProbeState.Unreadable, false, false, ErrorText.Of(ex)); }
    }

    private static string Shorten(string s) => s.Length <= 120 ? s : s[..120] + "…";
    private static string CaseWorkspaceSafe(string name) => LogAnalyzer.Dfir.Case.CaseWorkspace.SafeName(name);
    private static string VolumeLabel(string root) => root.Length >= 2 && root[1] == ':' && char.IsAsciiLetter(root[0]) ? root[0].ToString().ToUpperInvariant() : "Vol_" + CaseWorkspaceSafe(root);
    private static string CreateDir(string d) { Directory.CreateDirectory(d); return Path.GetFullPath(d); }

    private static string Unique(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!; var stem = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
        for (int i = 1; ; i++) { var p = Path.Combine(dir, $"{stem}_{i}{ext}"); if (!File.Exists(p)) return p; }
    }

    private static void TryDelete(string p) { try { if (File.Exists(p)) File.Delete(p); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }

    // ---- production defaults ----

    internal static IReadOnlyList<UserProfileEntry> ReadProfileList()
    {
        var list = new List<UserProfileEntry>();
        using var key = Registry.LocalMachine.OpenSubKey(ProfileListKey);
        if (key is null) return list;
        foreach (var name in key.GetSubKeyNames())
        {
            using var k = key.OpenSubKey(name);
            var path = k?.GetValue("ProfileImagePath") as string ?? "";   // REG_EXPAND_SZ is expanded by GetValue
            list.Add(new UserProfileEntry(name, path));
        }
        return list;
    }

    private static IReadOnlyList<string> FixedVolumeRoots() =>
        DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName).ToList();

    private static VssCopyResult EsentutlVssCopy(string src, string dest, string logDir, string label, CancellationToken ct)
    {
        var run = ToolRunner.Run(ToolRunner.System32("esentutl.exe"), ["/y", src, "/vss", "/d", dest], logDir, label, TimeSpan.FromMinutes(10), ct);
        return new VssCopyResult(run.ExitCode, run.CommandLine);
    }

    private static IReadOnlySet<string>? CurrentShadowIds()
    {
        var r = ShadowCopies.List();
        return r.Status switch
        {
            ShadowListStatus.Listed => r.Items.Select(i => i.Id).ToHashSet(StringComparer.OrdinalIgnoreCase),
            ShadowListStatus.None => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            _ => null,
        };
    }

    private static byte[] ReadInfoFile(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var buf = new byte[RecycleBinInfoParser.MaxInfoFileBytes + 1];
        int n = 0, r;
        while (n < buf.Length && (r = fs.Read(buf, n, buf.Length - n)) > 0) n += r;
        return buf.AsSpan(0, n).ToArray();
    }
}
