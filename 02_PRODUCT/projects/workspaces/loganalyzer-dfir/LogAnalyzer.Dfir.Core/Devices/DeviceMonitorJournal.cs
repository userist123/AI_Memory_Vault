using System.Globalization;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>Whether this process runs the monitor: the first instance on the machine does, a second one only shows the journal, and a failure to even ask is its own state.</summary>
public enum MonitorOwnership { Owner, OtherInstance, Failed }

/// <summary>The outcome of <see cref="DeviceJournalStore.TryOwnMonitor"/>; <c>Reason</c> is the exception text when the state is <see cref="MonitorOwnership.Failed"/>.</summary>
public sealed record OwnResult(MonitorOwnership State, string Reason = "");

/// <summary>The result of preparing the journal folder: <c>Trusted</c> is false when the folder or the file belongs to an account other than SYSTEM or Administrators.</summary>
public sealed record JournalFolderState(bool Trusted, string Warning);

/// <summary>
/// Where the device monitor's journal lives and how it is read and written. The journal is machine-wide (%ProgramData%\LogAnalyzer\device_monitor): a per-user
/// folder would give every Windows account its own journal, and the control run by one account would not see what another account's monitor recorded.
/// <para>
/// The folder is created with an explicit ACL: SYSTEM and Administrators only, like the whole data folder (the application always runs elevated; a standard user
/// who could write the file could also make a hard link to it or hold it open). A folder or file that already
/// exists with an owner other than SYSTEM or Administrators is not trusted: the journal is shown with a warning and the sealed audit wins (check D05 compares
/// the registration numbers and the monitor's running windows with it).
/// </para>
/// </summary>
public static class DeviceJournalStore
{
    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "LogAnalyzer", "device_monitor", "device_monitor.json");

    /// <summary>The per-user journal of the first version of the monitor (moved once to <see cref="DefaultPath"/>).</summary>
    public static string LegacyPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LogAnalyzer", "device_monitor.json");

    private static readonly object SaveGate = new();
    private static long _inPlaceSaves;

    /// <summary>How many saves had to rewrite the journal in place in this process (the account cannot create a temporary file in the folder).</summary>
    public static long InPlaceSaves => Interlocked.Read(ref _inPlaceSaves);

    /// <summary>Notes an in-place save (called by <see cref="Save"/>; public so a test can simulate it).</summary>
    public static void NoteInPlaceSave() => Interlocked.Increment(ref _inPlaceSaves);
    private static FileStream? _ownerLock;

    /// <summary>The file whose exclusive opening makes an instance the owner of the monitor, beside the journal.</summary>
    public const string OwnerLockName = "monitor.lock";

    /// <summary>
    /// Only one application instance on the machine runs the monitor (writes the journal, its running windows and the audit entries): the first to ask owns it
    /// for the life of the process; a second instance shows the journal without writing it. Ownership is a file held open without sharing in the journal's folder,
    /// which only Administrators and SYSTEM can open: a name that any process may create first (the named mutex of the earlier versions) let a standard user stop the
    /// monitor. When the file cannot be opened for any other reason the state is <see cref="MonitorOwnership.Failed"/> with the reason: the caller shows „monitor
    /// nepornit” and seals a gap, the monitor never silently runs nowhere.
    /// </summary>
    public static OwnResult TryOwnMonitor()
    {
        lock (SaveGate)
        {
            if (_ownerLock is not null) return new(MonitorOwnership.Owner);
            var result = TryLock(Path.Combine(Path.GetDirectoryName(DefaultPath)!, OwnerLockName), out var held);
            _ownerLock = held;
            return result;
        }
    }

    /// <summary>One attempt to own the lock file: <paramref name="held"/> is open (and keeps the ownership) only when the result is <see cref="MonitorOwnership.Owner"/>.</summary>
    public static OwnResult TryLock(string lockPath, out FileStream? held)
    {
        held = null;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(lockPath)!);
                held = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                return new(MonitorOwnership.Owner);
            }
            catch (IOException ex) when (InUse(ex))
            {
                // a virus scanner or a backup holds a file for a moment; another instance of the application holds it for as long as it runs
                if (attempt == 10) return new(MonitorOwnership.OtherInstance);
                Thread.Sleep(100);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or ArgumentException or NotSupportedException)
            {
                return new(MonitorOwnership.Failed, LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.'));
            }
        }
    }

    /// <summary>ERROR_SHARING_VIOLATION or ERROR_LOCK_VIOLATION; elsewhere (tests) the error of a refused lock.</summary>
    private static bool InUse(IOException ex) => OperatingSystem.IsWindows() ? (ex.HResult & 0xFFFF) is 32 or 33 : ex.HResult == 11;

    private const string UntrustedOwner = "; jurnalul nu este de încredere, contează jurnalul sigilat. Un administrator îl trece pe grupul Administrators (Proprietăți, Securitate, Avansat, Proprietar).";

    /// <summary>The owner as Windows names it; the raw identifier only for an account that no longer exists.</summary>
    [SupportedOSPlatform("windows")]
    private static string OwnerName(SecurityIdentifier? sid)
    {
        if (sid is null) return "proprietar necunoscut";
        try { return "contul " + sid.Translate(typeof(NTAccount)).Value; }
        catch (Exception ex) when (ex is IdentityNotMappedException or System.ComponentModel.Win32Exception) { return "un cont care nu mai există, " + sid.Value; }
    }

    /// <summary>The SIDs whose ownership of the journal folder and file is trusted: SYSTEM, Administrators, TrustedInstaller.</summary>
    public static bool IsTrustedOwnerSid(string sid) =>
        sid is "S-1-5-18" or "S-1-5-32-544" || sid.StartsWith("S-1-5-80-956008885-", StringComparison.Ordinal);

    /// <summary>
    /// Creates the journal folder with its ACL (and an empty journal file) when they do not exist; checks the owner when they
    /// do. Never throws: a problem comes back as an untrusted state with the reason.
    /// </summary>
    public static JournalFolderState EnsureSecure(string path, bool create = true)
    {
        if (!OperatingSystem.IsWindows()) return new(true, "");
        try { return EnsureSecureWindows(path, create); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or PrivilegeNotHeldException or SystemException)
        {
            return new(false, "Folderul jurnalului monitorului nu a putut fi pregătit (" + LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.') + "); jurnalul nu este de încredere, contează jurnalul sigilat.");
        }
    }

    [SupportedOSPlatform("windows")]
    private static JournalFolderState EnsureSecureWindows(string path, bool create)
    {
        var full = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(full)!;
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null);
        var admins = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null);
        string warning = "";
        if (!Directory.Exists(folder))
        {
            if (!create) return new(true, "");
            var sec = new DirectorySecurity();
            sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            sec.AddAccessRule(new FileSystemAccessRule(system, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            sec.AddAccessRule(new FileSystemAccessRule(admins, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            // An elevated process (the folder is then owned by Administrators) needs no rule of its own. A process that is not elevated cannot make Administrators the
            // owner and would lock itself out of the protected folder, so it gets an explicit rule for itself; the folder is then owned by that account, which the
            // owner rule below reports as untrusted (the sealed audit wins).
            using var me = WindowsIdentity.GetCurrent();
            bool elevated = new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);
            if (elevated)
            {
                try { sec.SetOwner(admins); } catch (Exception ex) when (ex is InvalidOperationException or IdentityNotMappedException or UnauthorizedAccessException) { }
            }
            else if (me.User is { } self)
                sec.AddAccessRule(new FileSystemAccessRule(self, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            new DirectoryInfo(folder).Create(sec);
        }
        var ownerSid = new DirectoryInfo(folder).GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
        if (ownerSid is null || !IsTrustedOwnerSid(ownerSid.Value))
            warning = "Folderul jurnalului monitorului aparține altui cont decât SYSTEM sau Administrators (" + OwnerName(ownerSid) + ")" + UntrustedOwner;
        if (!File.Exists(full))
        {
            if (!create) return new(warning.Length == 0, warning);
            try
            {
                File.WriteAllText(full, JsonSerializer.Serialize(new DeviceJournal(), LogAnalyzer.Dfir.IO.Json.Options));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* a non-owner cannot create it: the first save reports the reason */ }
        }
        else
        {
            var fileOwner = new FileInfo(full).GetAccessControl().GetOwner(typeof(SecurityIdentifier)) as SecurityIdentifier;
            if (fileOwner is null || !IsTrustedOwnerSid(fileOwner.Value))
                warning = (warning.Length > 0 ? warning + " " : "") + "Fișierul jurnalului monitorului aparține altui cont decât SYSTEM sau Administrators (" + OwnerName(fileOwner) + ")" + UntrustedOwner;
        }
        return new(warning.Length == 0, warning);
    }

    /// <summary>
    /// Writes the journal crash-safely: a temporary file in the same folder, flushed to disk, then <see cref="File.Replace(string, string, string?)"/> over the
    /// journal (the journal keeps its ACL, so any account the file allows can still save it; a crash leaves the old or the new file, never half of one). An account
    /// that may modify the file but not create one in the folder cannot make the
    /// temporary file; it rewrites the journal in place, flushed, as before. Serialised inside the process. Returns null when written, otherwise the reason (the
    /// caller shows it: a journal that could not be saved is never reported as saved).
    /// </summary>
    public static string? Save(string path, DeviceJournal journal)
    {
        if (journal.UnreadReason.Length > 0) return "jurnalul existent nu a putut fi citit încă, iar peste un jurnal necitit nu se scrie";
        lock (SaveGate)
        {
            try
            {
                var full = Path.GetFullPath(path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                // pending records never go into this file (older versions let every account modify it): they live in PendingSealStore
                var stored = journal.Copy();
                stored.PendingSeals = [];
                var bytes = JsonSerializer.SerializeToUtf8Bytes(stored, LogAnalyzer.Dfir.IO.Json.Options);
                var temp = full + ".tmp-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture);
                bool tempWritten = false;
                try
                {
                    using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
                    {
                        fs.Write(bytes);
                        fs.Flush(true);
                    }
                    tempWritten = true;
                    if (File.Exists(full)) File.Replace(temp, full, null, ignoreMetadataErrors: true);
                    else File.Move(temp, full);
                    return null;
                }
                catch (UnauthorizedAccessException) when (!tempWritten && File.Exists(full))
                {
                    // cannot create a file in the folder: rewrite in place (flushed); the journal is a plain file anyway, the sealed audit is the record
                    NoteInPlaceSave();
                    using var fs = new FileStream(full, FileMode.Open, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough);
                    fs.Write(bytes);
                    fs.SetLength(bytes.Length);
                    fs.Flush(true);
                    return null;
                }
                finally
                {
                    try { if (File.Exists(temp)) File.Delete(temp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
        }
    }

    /// <summary>
    /// The journal at <paramref name="path"/>, READ-ONLY (the control collector uses it: it never renames, moves or writes the journal). A missing file is an empty
    /// journal without a problem; an unreadable or damaged file gives an empty journal and the reason.
    /// </summary>
    public static DeviceJournal Load(string path, out string problem)
    {
        var j = Load(path, out problem, out _);
        // the journal's own pending records are not a record of anything (the file is not sealed): the station's readers get the protected ones
        j.PendingSeals = [];
        if (OperatingSystem.IsWindows() && Path.GetFullPath(path).Equals(Path.GetFullPath(DefaultPath), StringComparison.OrdinalIgnoreCase))
        {
            var (entries, pendingProblem) = PendingSealStore.ForStation().Load();
            j.PendingSeals = [.. entries];
            if (pendingProblem.Length > 0) problem = (problem + " " + pendingProblem).Trim();
        }
        return j;
    }

    /// <summary>Most bytes of a journal that are read (far above the bounds of its lists): a larger file is treated as damaged.</summary>
    public const long MaxJournalBytes = 64 * 1024 * 1024;

    private static bool KnownRadio(RadioObservation r) => r.Kind switch
    {
        "Bluetooth" => r.Text is DeviceMonitorRules.BluetoothOffText or DeviceMonitorRules.BluetoothAbsentText,
        "Wi-Fi" => r.Text == DeviceMonitorRules.WifiOffText,
        _ => false,
    };

    /// <summary>A row the JSON gave a null text field (a hand-edited or damaged file): the rules would throw on it.</summary>
    private static bool HasNullText(DeviceJournalEntry d) =>
        d.Identity is null || d.InstanceId is null || d.SetupClass is null || d.Name is null || d.Manufacturer is null || d.Model is null || d.VidPid is null
        || d.Serial is null || d.RegistrationNumber is null || d.VolumeLetters is null || d.VolumeLabel is null || d.VolumeSerial is null || d.DiskSignature is null
        || d.ConnectedUser is null || d.RegistrationBoundVolumeSerial is null || d.RegistrationBoundDiskSignature is null;

    /// <summary>How often a journal another program holds open is tried again before it is said to be unreadable (100 ms apart, as for the owner lock).</summary>
    private const int ReadAttempts = 10;

    private static DeviceJournal Load(string path, out string problem, out bool damaged)
    {
        for (int attempt = 0; ; attempt++)
        {
            var j = Read(path, out problem, out damaged, out var held);
            // a virus scanner or a backup holds a file for a moment
            if (!held || attempt == ReadAttempts) return j;
            Thread.Sleep(100);
        }
    }

    private static DeviceJournal Read(string path, out string problem, out bool damaged, out bool held)
    {
        held = false;
        problem = "";
        damaged = false;
        try
        {
            if (!File.Exists(path)) return new DeviceJournal();
            if (new FileInfo(path).Length > MaxJournalBytes) throw new InvalidDataException("fișierul depășește " + MaxJournalBytes + " octeți");
            var j = LogAnalyzer.Dfir.IO.Json.Read<DeviceJournal>(path);
            if (j is null) throw new JsonException("fișier gol");
            j.Devices ??= [];
            j.Alerts ??= [];
            j.Runs ??= [];
            j.Radios ??= [];
            j.PendingSeals ??= [];
            // review finding 3 (2026-10-22): a row with a missing (null) text field is damaged: it is left out and reported, the rest of the journal is read; the
            // rules below never see a null (they threw NullReferenceException / ArgumentNullException past this method before)
            int damagedRows = j.Devices.RemoveAll(d => d is null || HasNullText(d));
            damagedRows += j.Alerts.RemoveAll(a => a is null || a.Identity is null || a.Device is null || a.Text is null);
            damagedRows += j.Runs.RemoveAll(r => r is null || r.RunId is null);
            damagedRows += j.Radios.RemoveAll(r => r is null || r.Kind is null || r.Text is null);
            // the report prints the text of a radio: only the application's own sentences are taken from this file
            damagedRows += j.Radios.RemoveAll(r => !KnownRadio(r));
            damagedRows += j.PendingSeals.RemoveAll(p => p is null || p.Event is null || p.Detail is null);
            j.Devices.RemoveAll(d => d.Identity.Length == 0);
            // the stored clone marks are not trusted: recomputed from the rows (older versions marked the nodes of one stick as clones of each other)
            DeviceJournalMerge.RecomputeDuplicateSerials(j);
            // rows of one physical device are folded for the page (display only, recomputed on every reading)
            DeviceJournalMerge.MarkSuperseded(j);
            if (damagedRows > 0)
                problem = $"Jurnalul monitorului de dispozitive este parțial deteriorat: {damagedRows} {(damagedRows == 1 ? "înregistrare cu câmpuri lipsă a fost ignorată" : "înregistrări cu câmpuri lipsă au fost ignorate")} (cauza: câmp null în fișier); restul jurnalului a fost citit.";
            return j;
        }
        catch (Exception ex) when (ex is NullReferenceException or ArgumentNullException)
        {
            // defence in depth: a field the checks above do not know of; the file is treated as damaged, never an exception for the caller
            damaged = true;
            problem = "Jurnalul monitorului de dispozitive este deteriorat (câmp lipsă: " + ex.GetType().Name + ")";
            return new DeviceJournal();
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or NotSupportedException)
        {
            damaged = true;
            problem = "Jurnalul monitorului de dispozitive este deteriorat (" + LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.') + ")";
            return new DeviceJournal();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            held = ex is IOException io && InUse(io);
            problem = "Jurnalul monitorului de dispozitive nu poate fi citit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex);
            return new DeviceJournal { UnreadReason = problem };
        }
    }

    /// <summary>
    /// The journal for the RUNNING monitor (its owner): as <see cref="Load(string, out string)"/>, but a damaged file is first sealed ("device.journal_reset" with
    /// the SHA-256 of the damaged file, through <paramref name="audit"/>) and then set aside (renamed ".deteriorat-" and the time) so its content is kept and not
    /// overwritten by the next save; an empty journal starts. Check D05 shows the reset (DE VERIFICAT) instead of a tampering finding for every lost row.
    /// </summary>
    public static DeviceJournal LoadForMonitor(string path, Func<string, string, string?> audit, out string problem, Func<DeviceAuditReading?>? history = null)
    {
        var j = Load(path, out problem, out var damaged);
        if (j.UnreadReason.Length > 0)
        {
            // what is known without the file: the rows, numbers and first-seen times of the sealed audit (so a known device is neither new nor unnumbered)
            bool rebuilt = false;
            try
            {
                if (history?.Invoke() is { ChainValid: true } known) rebuilt = DeviceJournalRebuild.FromAudit(j, known) > 0;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { problem = problem.TrimEnd('.') + "; jurnalul sigilat nu a putut fi citit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
            problem = problem.TrimEnd('.') + ". Peste el nu se scrie nimic; ce vede monitorul se ține în memorie și se adaugă după prima citire reușită (se reîncearcă)."
                      + (rebuilt ? " Până atunci, dispozitivele deja cunoscute sunt cele din jurnalul sigilat." : "");
            j.UnreadReason = problem;
            return j;
        }
        if (!damaged) return j;
        string sha = "";
        try { using var damagedFile = File.OpenRead(path); sha = Convert.ToHexString(SHA256.HashData(damagedFile)).ToLowerInvariant(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problem += "; amprenta lui nu a putut fi calculată: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.'); }
        var aside = path + ".deteriorat-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
        if (audit(LogAnalyzer.Dfir.Auth.OperationAudit.DeviceJournalReset,
                LogAnalyzer.Dfir.Auth.OperationAudit.DeviceJournalResetDetail(Path.GetFileName(aside), sha, "jurnal deteriorat: nu poate fi citit ca jurnal valid")) is { } refused)
            problem += "; resetarea nu a putut fi trecută în jurnalul de audit (" + refused + ")";
        try
        {
            File.Move(path, aside);
            problem += $"; a fost păstrat ca „{Path.GetFileName(aside)}” (SHA-256 {sha}) și se începe un jurnal nou.";
        }
        catch (Exception mv) when (mv is IOException or UnauthorizedAccessException) { problem += "; nu a putut fi păstrat deoparte: " + LogAnalyzer.Dfir.Language.ErrorText.Of(mv); }
        // the new journal is not empty of what is known: the rows, numbers, first-seen times and alerts are rebuilt from the whole sealed audit (the reset stays sealed)
        try
        {
            if (history?.Invoke() is { ChainValid: true } reading && DeviceJournalRebuild.FromAudit(j, reading) is > 0 and var rebuilt)
                problem += $" {rebuilt} rânduri au fost refăcute din jurnalul sigilat (numere de înregistrare, prima apariție, alerte).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException) { problem = problem.TrimEnd('.') + "; rândurile nu au putut fi refăcute din jurnalul sigilat: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
        return j;
    }

    /// <summary>The reason of the gap sealed for a time in which the running monitor could not read its journal.</summary>
    public const string UnreadGap = "jurnalul monitorului nu a putut fi citit";

    /// <summary>The same, when the monitor was closed before it could read it: what it saw meanwhile is in the sealed audit and not in the journal (check D05 must not call that tampering).</summary>
    public const string UnreadNeverWritten = UnreadGap + " până la închiderea aplicației, deci ce s-a văzut în acest interval nu este scris în el";

    /// <summary>
    /// The reason of the record sealed as soon as the running monitor finds it cannot read its journal. Until a <see cref="UnreadGap"/> record of the same start
    /// says the journal was read, nothing says that what was sealed since is in the file: the application may have been killed before it could write it.
    /// </summary>
    public const string UnreadSince = UnreadGap + ": ce se vede de acum este ținut în memorie și intră în jurnal numai după o citire reușită";

    /// <summary>The start of the reason of the gap sealed when such a journal has been read at last.</summary>
    public const string UnreadRead = UnreadGap + " în acest interval";

    /// <summary>
    /// The times whose sealed records may honestly be missing from the journal file: the sealed <see cref="UnreadNeverWritten"/> gaps, and every
    /// <see cref="UnreadSince"/> record with no <see cref="UnreadRead"/> record of the same start. Each ends at the latest when the next run starts: that one read the
    /// file as it was left. The run is told by the id in the record, never by order: the start of the run that could not read may itself be missing from the audit,
    /// and the next run must not be excused in its place. A record without the id (older versions) belongs only to a run that began with it.
    /// </summary>
    public static IReadOnlyList<UnwrittenTime> Unwritten(IEnumerable<SealedGap> gaps, IEnumerable<MonitorRun> sealedRuns)
    {
        var all = gaps.ToList();
        var runs = sealedRuns.ToList();
        var result = new List<UnwrittenTime>();
        foreach (var g in all)
        {
            bool open = g.Reason.StartsWith(UnreadSince, StringComparison.Ordinal);
            if (!open && !g.Reason.StartsWith(UnreadNeverWritten, StringComparison.Ordinal)) continue;
            if (open && all.Any(r => r.Reason.StartsWith(UnreadRead, StringComparison.Ordinal) && (r.FromUtc - g.FromUtc).Duration() < TimeSpan.FromSeconds(1)
                                     && (r.RunId.Length == 0 || g.RunId.Length == 0 || r.RunId == g.RunId))) continue;
            var next = runs.Where(r => r.StartUtc > g.FromUtc && !UnwrittenTime.Own(g.RunId, g.FromUtc, r)).Select(r => r.StartUtc).DefaultIfEmpty(DateTimeOffset.MaxValue.AddDays(-1)).Min();
            result.Add(new UnwrittenTime(g.FromUtc, open || next < g.ToUtc ? next : g.ToUtc, next, g.RunId));
        }
        return result;
    }

    /// <summary>
    /// Every time in which the running monitor had no journal: the <see cref="Unwritten"/> ones and those after which the file was read at last. The monitor watched and
    /// sealed in them, so a sentence about them never says that it was not running or that it saw nothing.
    /// </summary>
    public static IReadOnlyList<CoverageGap> WithoutJournal(IEnumerable<SealedGap> gaps, IEnumerable<MonitorRun> sealedRuns)
    {
        var all = gaps.ToList();
        var result = new List<CoverageGap>();
        foreach (var g in Unwritten(all, sealedRuns).Select(u => new CoverageGap(u.FromUtc, u.ToUtc))
                     .Concat(all.Where(g => g.Reason.StartsWith(UnreadRead, StringComparison.Ordinal)).Select(g => new CoverageGap(g.FromUtc, g.ToUtc))).OrderBy(g => g.FromUtc))
            if (result.Count > 0 && g.FromUtc <= result[^1].ToUtc) { if (g.ToUtc > result[^1].ToUtc) result[^1] = result[^1] with { ToUtc = g.ToUtc }; }
            else result.Add(g);
        return result;
    }

    /// <summary>One more reading of a journal that could not be read: null while it still cannot be (<paramref name="problem"/> says why); a damaged one is treated as at the start.</summary>
    public static DeviceJournal? ReadAgain(string path, Func<string, string, string?> audit, Func<DeviceAuditReading?>? history, out string problem)
    {
        var j = Load(path, out problem, out var damaged);
        if (j.UnreadReason.Length > 0) return null;
        return damaged ? LoadForMonitor(path, audit, out problem, history) : j;
    }

    /// <summary>
    /// The one-time move of the old per-user journal (<see cref="LegacyPath"/>) to <paramref name="newPath"/>: only when the new journal does not exist yet. The
    /// migration is sealed first (<paramref name="audit"/> writes "device.journal_migrated" with the number of devices and the SHA-256 of the old file); when the
    /// seal cannot be written nothing is moved and the reason is returned. The old file is renamed ".migrat" afterwards. Returns null when nothing had to be done
    /// or the move succeeded.
    /// </summary>
    public static string? MigrateLegacy(string legacyPath, string newPath, Func<string, string, string?> audit)
    {
        try
        {
            if (!File.Exists(legacyPath)) return null;
            if (File.Exists(newPath) && new FileInfo(newPath).Length > 0)
            {
                var current = Load(newPath, out var currentProblem);
                if (current.Devices.Count > 0) return null;
                // held by another program or damaged: nothing is written over it
                if (currentProblem.Length > 0) return "Jurnalul vechi al monitorului nu a fost mutat: " + currentProblem;
            }
            var legacy = Load(legacyPath, out var problem);
            if (problem.Length > 0) return "Jurnalul vechi al monitorului nu a putut fi mutat: " + problem;
            var sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(legacyPath))).ToLowerInvariant();
            if (audit(LogAnalyzer.Dfir.Auth.OperationAudit.DeviceJournalMigrated,
                    LogAnalyzer.Dfir.Auth.OperationAudit.DeviceJournalMigratedDetail(@"%APPDATA%\LogAnalyzer\device_monitor.json", legacy.Devices.Count, sha)) is { } refused)
                return "Jurnalul vechi al monitorului nu a fost mutat: mutarea nu a putut fi trecută în jurnalul de audit (" + refused + ").";
            // every migrated device gets its sealed first-seen record, so check D05 can compare the migrated rows with the audit like any other
            foreach (var d in legacy.Devices.Where(DeviceScope.IsInScope))
                audit(LogAnalyzer.Dfir.Auth.OperationAudit.DeviceFirstSeen,
                    LogAnalyzer.Dfir.Auth.OperationAudit.DeviceFirstSeenDetail(d.Identity, d.Class.ToString(), d.Name, d.Serial, d.FirstSeenUtc, "migrat din jurnalul vechi"));
            if (Save(newPath, legacy) is { } saveError) return "Jurnalul vechi al monitorului nu a putut fi mutat: " + saveError;
            try { File.Move(legacyPath, legacyPath + ".migrat", overwrite: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return "Jurnalul vechi al monitorului nu a putut fi citit: " + LogAnalyzer.Dfir.Language.ErrorText.Of(ex); }
    }
}

/// <summary>What the control report says about the monitor's journal for one period: only the devices in scope (<see cref="DeviceScope"/>).</summary>
public sealed record DeviceMonitorSummary(IReadOnlyList<DeviceJournalEntry> Devices, IReadOnlyList<DeviceAlertRecord> Alerts, IReadOnlyList<DeviceJournalEntry> Offending)
{
    public int Critical => Alerts.Count(a => a.Severity == DeviceAlertSeverity.Critical);
}

/// <summary>The device section of the station control report (check D05 and the report section): pure, from the journal.</summary>
/// <summary>The register state of a device as the sealed audit proves it.</summary>
public enum RegistryState { NotRegistered, Registered, Unconfirmed }

public static class DeviceMonitorReport
{
    public const string NoRegistration = "fără număr de înregistrare";

    /// <summary>
    /// Every in-scope device the monitor saw in the period (present now, connected, disconnected or first seen since <paramref name="fromUtc"/>), the alerts
    /// raised in it, and the devices that break the policy: a storage medium without a registration number, or a class forbidden on an isolated station.
    /// Order: storage media first, then the other classes, by name. When check D05 completed the journal from the sealed audit (<see cref="DeviceJournal.ForControl"/>),
    /// that content is summed up, so the check and the report section count, list and judge the same devices and alerts.
    /// </summary>
    public static DeviceMonitorSummary Build(DeviceJournal journal, DateTimeOffset fromUtc, DateTimeOffset toUtc, bool isolated)
    {
        journal = journal.ForControl ?? journal;
        var devices = InPeriod(journal, fromUtc, toUtc)
            .OrderBy(e => DeviceScope.SortOrder(e.Class)).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        var inScope = new HashSet<string>(devices.Select(d => d.Identity), StringComparer.OrdinalIgnoreCase);
        var alerts = journal.Alerts.Where(a => a.TimeUtc >= fromUtc && a.TimeUtc <= toUtc && (DeviceScope.IsInScope(a.Class) || inScope.Contains(a.Identity))).OrderBy(a => a.TimeUtc).ToList();
        var offending = devices.Where(e => Offends(e, isolated, fromUtc)).ToList();
        return new DeviceMonitorSummary(devices, alerts, offending);
    }

    /// <summary>The in-scope rows of exactly this content that were seen in the period.</summary>
    public static IEnumerable<DeviceJournalEntry> InPeriod(DeviceJournal journal, DateTimeOffset fromUtc, DateTimeOffset toUtc) =>
        journal.Devices.Where(DeviceScope.IsInScope).Where(e => e.FirstSeenUtc <= toUtc &&
            (e.Present || e.FirstSeenUtc >= fromUtc || e.LastConnectedUtc >= fromUtc || e.LastDisconnectedUtc >= fromUtc));

    public static bool Offends(DeviceJournalEntry e, bool isolated, DateTimeOffset? fromUtc = null) =>
        (DeviceMonitorRules.IsStorageMedium(e.Class) && DeviceMonitorRules.EffectiveNumber(e).Trim().Length == 0) || ForbiddenSeen(e, isolated, fromUtc);

    /// <summary>
    /// A class the policy forbids on an isolated station, active in the period. A Wi-Fi, Bluetooth or network adapter that is disabled (problem code 22) is what
    /// the policy asks for and does not count, unless it was seen enabled since <paramref name="fromUtc"/>.
    /// </summary>
    public static bool ForbiddenSeen(DeviceJournalEntry e, bool isolated, DateTimeOffset? fromUtc = null) =>
        isolated && DeviceMonitorRules.ForbiddenOnIsolated(DeviceMonitorRules.DisplayClass(e), e.InstanceId)
        && !(DeviceMonitorRules.IsDisabledRadio(DeviceMonitorRules.DisplayClass(e), e.ConfigManagerErrorCode) && !(e.ActiveSeenUtc is { } a && a >= (fromUtc ?? DateTimeOffset.MinValue)));

    public static string UtcText(DateTimeOffset t) => Utc(t);

    private static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";

    /// <summary>
    /// One device in the controller's words, with the fields of the monitor page in the same order: state, type, name, manufacturer and model, VID/PID, serial, capacity,
    /// letter and label (storage media only), user at connection, first seen, last connection and disconnection, registration number and the register state
    /// („Înregistrat” / „Neînregistrat”). Times are UTC, as everywhere in the report.
    /// </summary>
    public static string Line(DeviceJournalEntry e, DeviceAuditReading? audit = null, IEnumerable<PendingSeal>? pending = null)
    {
        var parts = new List<string>
        {
            "Stare: " + DeviceMonitorRules.StatusText(e.Status).ToLowerInvariant(),
            DeviceMonitorRules.IsStoredBluetoothInput(e) ? DeviceMonitorRules.ClassText(DeviceMonitorRules.DisplayClass(e)) + " — " + DeviceMonitorRules.DisplayDetail(e) : DeviceMonitorRules.ClassText(e.Class),
            e.Name.Length > 0 ? e.Name : "(fără nume)",
        };
        if (e.Manufacturer.Length > 0) parts.Add(e.Manufacturer);
        if (e.Model.Length > 0) parts.Add("model " + e.Model);
        if (e.VidPid.Length > 0) parts.Add("VID/PID " + e.VidPid);
        var serialText = DeviceMonitorRules.SerialText(e.Serial, e.NoUniqueSerial, e.GenericSerial);
        parts.Add(serialText.Length > 0 && serialText == e.Serial && !DeviceMonitorRules.IsGenericSerial(e.Serial) ? "SN " + e.Serial : serialText.Length > 0 ? serialText
            : e.FromSealedAudit ? "serie necunoscută" : DeviceMonitorRules.NoUniqueSerialText);
        if (e.DuplicateSerial) parts.Add(DeviceMonitorRules.DuplicateSerialMark.ToUpperInvariant());
        if (e.UnidentifiableMedium) parts.Add(DeviceMonitorRules.UnidentifiableMediumText);
        if (DeviceMonitorRules.IsStorageMedium(e.Class))
        {
            if (e.CapacityBytes > 0) parts.Add("capacitate " + DeviceText.CapacityRo(e.CapacityBytes));
            if (e.VolumeLetters.Length > 0) parts.Add("litera " + e.VolumeLetters);
            if (e.VolumeLabel.Length > 0) parts.Add("etichetă „" + e.VolumeLabel + "”");
        }
        parts.Add("utilizator la conectare: " + (e.ConnectedUser.Length > 0 ? e.ConnectedUser : e.FromSealedAudit ? "necunoscut" : "—"));
        parts.Add("văzut prima dată " + Utc(e.FirstSeenUtc));
        if (e.LastConnectedUtc is { } lc) parts.Add("ultima conectare " + Utc(lc));
        if (e.LastDisconnectedUtc is { } ld) parts.Add("ultima deconectare " + Utc(ld));
        bool hasNumber = DeviceMonitorRules.EffectiveNumber(e).Trim().Length > 0;
        var state = e.RegistrationMediumMismatch ? RegistryState.NotRegistered : RegistryStateOf(e.Identity, e.RegistrationNumber, audit, pending);
        parts.Add(hasNumber ? "nr. de înregistrare " + e.RegistrationNumber.Trim() : e.RegistrationMediumMismatch ? DeviceMonitorRules.MediumNotRegisteredAlertText : NoRegistration);
        parts.Add("registru: " + RegistryTextOf(state));
        if (e.FromSealedAudit) parts.Add(FromSealedAuditText);
        return string.Join(" · ", parts);
    }

    /// <summary>The mark of a device the monitor's file does not have: what the line says comes from the sealed audit alone.</summary>
    public const string FromSealedAuditText = "cunoscut numai din jurnalul sigilat";

    public const string RegisteredText = "Înregistrat", NotRegisteredText = "Neînregistrat", UnconfirmedText = "Neconfirmat (nesigilat)";

    /// <summary>The words for a register state.</summary>
    public static string RegistryTextOf(RegistryState s) => s switch { RegistryState.Registered => RegisteredText, RegistryState.Unconfirmed => UnconfirmedText, _ => NotRegisteredText };

    /// <summary>
    /// „Registru”, from the SEALED audit and never from the journal alone (the journal is a plain file any user can edit): <c>Registered</c> only when the sealed audit
    /// (chain verified) holds the same number as the journal and no change of it is still waiting to be sealed; <c>NotRegistered</c> when neither the journal nor the
    /// sealed audit has a number; <c>Unconfirmed</c> in every other case (the numbers differ, the number is only pending, or the sealed audit is missing or does not verify).
    /// </summary>
    public static RegistryState RegistryStateOf(string identity, string journalNumber, DeviceAuditReading? audit, IEnumerable<PendingSeal>? pending = null)
    {
        var key = LogAnalyzer.Dfir.Auth.OperationAudit.DeviceField(identity);
        var inJournal = LogAnalyzer.Dfir.Auth.OperationAudit.DeviceField((journalNumber ?? "").Trim());
        bool isPending = (pending ?? []).Any(p => p.Event == LogAnalyzer.Dfir.Auth.OperationAudit.DeviceRegistrationChanged
            && Fields(p.Detail).TryGetValue("identity", out var id) && (audit?.Follow(id) ?? id).Equals(key, StringComparison.OrdinalIgnoreCase));
        if (isPending) return RegistryState.Unconfirmed;
        if (audit is null || !audit.ChainValid) return inJournal.Length == 0 && audit is null ? RegistryState.NotRegistered : RegistryState.Unconfirmed;
        var inAudit = audit.LastRegistration.TryGetValue(key, out var v) ? v : "";
        if (inAudit.Length == 0 && inJournal.Length == 0) return RegistryState.NotRegistered;
        return string.Equals(inJournal, inAudit, StringComparison.Ordinal) ? RegistryState.Registered : RegistryState.Unconfirmed;
    }

    private static Dictionary<string, string> Fields(string detail)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var kv in detail.Split("; "))
            if (kv.IndexOf('=') is var eq and > 0) d[kv[..eq]] = kv[(eq + 1)..];
        return d;
    }

    public static string AlertLine(DeviceAlertRecord a) =>
        $"{(a.Severity == DeviceAlertSeverity.Critical ? "ALERTĂ CRITICĂ" : "conectare")} {Utc(a.TimeUtc)}: {a.Device} ({DeviceMonitorRules.ClassText(a.Class)}) — {a.Text}";
}

/// <summary>
/// Rebuilds the rows of a journal that was reset (damaged, set aside) from the WHOLE sealed audit: a registered medium keeps its registration number, its
/// first-seen time and its alerts, so it does not become „fără număr de înregistrare” and check D05 finds nothing missing. The rows are not connected (the next
/// reading marks what is plugged in); the sealed reset record stays and keeps check D05 at DE VERIFICAT.
/// </summary>
public static class DeviceJournalRebuild
{
    /// <summary>
    /// The journal of the file (<paramref name="disk"/>), read late, taken into the one the monitor has been keeping in memory since <paramref name="sinceUtc"/>
    /// (<paramref name="live"/>, changed in place). The file's rows, numbers, first-seen times and alerts stay; what the monitor saw since then is added. A row the
    /// memory only rebuilt from the sealed audit and never saw is not added: a row missing from the file stays missing.
    /// </summary>
    public static void Absorb(DeviceJournal live, DeviceJournal disk, DateTimeOffset sinceUtc)
    {
        static string K(string identity) => LogAnalyzer.Dfir.Auth.OperationAudit.DeviceField(identity);
        static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) => a is null || b > a ? b : a;
        foreach (var l in live.Devices.Where(e => e.Present || e.FirstSeenUtc >= sinceUtc || e.LastConnectedUtc >= sinceUtc || e.LastDisconnectedUtc >= sinceUtc))
        {
            var d = disk.Devices.FirstOrDefault(x => K(x.Identity).Equals(K(l.Identity), StringComparison.OrdinalIgnoreCase));
            if (d is null) { disk.Devices.Add(l); continue; }
            d.Present = l.Present;
            d.ConfigManagerErrorCode = l.ConfigManagerErrorCode;
            d.ActiveSeenUtc = Later(d.ActiveSeenUtc, l.ActiveSeenUtc);
            if (l.LastConnectedUtc >= sinceUtc) { d.ConnectedUser = l.ConnectedUser; d.InstanceId = l.InstanceId; }
            d.LastConnectedUtc = Later(d.LastConnectedUtc, l.LastConnectedUtc);
            d.LastDisconnectedUtc = Later(d.LastDisconnectedUtc, l.LastDisconnectedUtc);
            if (l.Present) { d.VolumeLetters = l.VolumeLetters; d.VolumeLabel = l.VolumeLabel; d.VolumeSerial = l.VolumeSerial; d.DiskSignature = l.DiskSignature; }
        }
        foreach (var a in live.Alerts.Where(a => a.TimeUtc >= sinceUtc)) DeviceJournalMerge.AddAlert(disk, a);
        foreach (var r in disk.Runs.Where(r => r.EndUtc is null)) r.EndUtc = r.LastBeatUtc < r.StartUtc ? r.StartUtc : r.LastBeatUtc;
        disk.Runs.AddRange(live.Runs.Where(r => r.StartUtc >= sinceUtc));
        foreach (var d in disk.Radios) d.BlindNow = false;
        foreach (var l in live.Radios)
        {
            if (disk.Radios.FirstOrDefault(x => x.Kind == l.Kind) is not { } d) { disk.Radios.Add(l); continue; }
            d.BlindNow = l.BlindNow; d.Text = l.Text;
            d.LastBlindUtc = Later(d.LastBlindUtc, l.LastBlindUtc);
        }
        live.Version = disk.Version;
        live.Devices = disk.Devices; live.Alerts = disk.Alerts; live.Runs = disk.Runs; live.Radios = disk.Radios;
        live.SealingRefused = live.SealingRefused ?? disk.SealingRefused;
        live.UnreadReason = "";
        DeviceJournalMerge.RecomputeDuplicateSerials(live);
        DeviceJournalMerge.MarkSuperseded(live);
    }

    /// <summary>
    /// What check D05 and the report section count, list and judge: the content of the file, completed with what the sealed audit proves and the file does not hold. A device sealed in a time
    /// whose records never reached the file (<see cref="DeviceJournalStore.Unwritten"/>) gets its row from the audit, or its row is brought up to date from it, with
    /// the alerts of that time; a critical alert the file lacks is added whenever it was sealed. When the file cannot be used at all (<see cref="DeviceJournal.Unusable"/>) nothing compares it with the audit, so the kind and the number come from the audit too for
    /// every device the audit knows. The file itself is not changed: only its own content is compared with the audit, so a deleted row stays a finding.
    /// </summary>
    public static DeviceJournal ForControl(DeviceJournal file, DeviceAuditReading audit)
    {
        static string K(string identity) => LogAnalyzer.Dfir.Auth.OperationAudit.DeviceField(identity);
        static DateTimeOffset? Later(DateTimeOffset? a, DateTimeOffset? b) => a is null || b > a ? b : a;
        var j = file.Copy();
        var never = audit.Unwritten();
        bool Lacks(DateTimeOffset t) => file.Unusable || never.Any(u => u.Holds(t));
        if (file.Unusable || never.Count > 0)
        {
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ids.UnionWith(audit.Devices.Where(d => Lacks(d.RecordUtc)).Select(d => d.Identity));
            ids.UnionWith(audit.CriticalAlerts.Concat(audit.InfoAlerts).Where(a => Lacks(a.TimeUtc)).Select(a => a.Identity));
            ids.UnionWith(audit.Presence.Where(p => Lacks(p.TimeUtc)).Select(p => p.Identity));
            ids.UnionWith(audit.States.Where(x => Lacks(x.TimeUtc)).Select(x => x.Identity));
            var rows = new Dictionary<string, DeviceJournalEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in j.Devices) rows.TryAdd(K(d.Identity), d);
            foreach (var (e, lastSign) in SealedRows(audit, ids))
            {
                if (!rows.TryGetValue(e.Identity, out var row)) { j.Devices.Add(e); continue; }
                if (file.Unusable) { row.Class = e.Class; row.RegistrationNumber = e.RegistrationNumber; }
                if (e.FirstSeenUtc < row.FirstSeenUtc) row.FirstSeenUtc = e.FirstSeenUtc;
                if (e.LastConnectedUtc > row.LastConnectedUtc || row.LastConnectedUtc is null && e.ConnectedUser.Length > 0) row.ConnectedUser = e.ConnectedUser;
                row.LastConnectedUtc = Later(row.LastConnectedUtc, e.LastConnectedUtc);
                row.LastDisconnectedUtc = Later(row.LastDisconnectedUtc, e.LastDisconnectedUtc);
                row.ActiveSeenUtc = Later(row.ActiveSeenUtc, e.ActiveSeenUtc);
                if (!Lacks(lastSign)) continue;                       // the file knows what came later
                row.Present = e.Present;
                row.ConfigManagerErrorCode = e.ConfigManagerErrorCode;
                row.RegistrationMediumMismatch |= e.RegistrationMediumMismatch;
            }
        }
        var known = j.Devices.GroupBy(d => K(d.Identity), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Class, StringComparer.OrdinalIgnoreCase);
        var (critical, info) = DeviceAlertComparison.Missing(file, audit);
        foreach (var (a, severity) in critical.Select(a => (a, DeviceAlertSeverity.Critical)).Concat(info.Where(a => Lacks(a.TimeUtc)).Select(a => (a, DeviceAlertSeverity.Info))))
            j.Alerts.Add(new DeviceAlertRecord(a.TimeUtc, a.Identity, a.Device, ClassOf(a.Class, a.Text) ?? known.GetValueOrDefault(a.Identity, DeviceClass.Other), severity, a.Text));
        return j;
    }

    /// <summary>The kind a sealed record names; without one (an old record) an alert about a storage medium still says that it is one.</summary>
    private static DeviceClass? ClassOf(string sealedClass, string alertText = "") =>
        Enum.TryParse<DeviceClass>(sealedClass, ignoreCase: true, out var c) ? c : alertText.Contains("mediu de stocare", StringComparison.OrdinalIgnoreCase) ? DeviceClass.UsbStorage : null;

    /// <summary>
    /// The devices with these identities as the sealed audit alone shows them, with the time of their last sealed sign of presence or disconnection. Connected now = the last sign is a presence
    /// and no later run began (every run seals what is present when it starts); a device a later run did not find is taken as gone when that run began.
    /// </summary>
    private static IEnumerable<(DeviceJournalEntry Row, DateTimeOffset LastSign)> SealedRows(DeviceAuditReading audit, IReadOnlyCollection<string> identities)
    {
        var ic = StringComparer.OrdinalIgnoreCase;
        var firsts = audit.Devices.ToLookup(d => d.Identity, ic);
        var alerts = audit.CriticalAlerts.Concat(audit.InfoAlerts).ToLookup(a => a.Identity, ic);
        var presence = audit.Presence.ToLookup(p => p.Identity, ic);
        var states = audit.States.ToLookup(x => x.Identity, ic);
        var events = audit.Events.ToLookup(x => x.Identity, ic);
        var kinds = DeviceMonitorAuditCheck.SealedKinds(audit);
        foreach (var id in identities)
        {
            var first = firsts[id].OrderBy(d => d.FirstSeenUtc).FirstOrDefault();
            var raised = alerts[id].Where(a => !DeviceMonitorRules.IsVolumeChangedAlert(a.Text)).OrderBy(a => a.TimeUtc).ToList();
            var seen = states[id].OrderBy(x => x.TimeUtc).ToList();
            var there = presence[id].Where(p => p.Present).Select(p => p.TimeUtc).ToList();
            var connects = raised.Count > 0 ? raised.Select(a => a.TimeUtc).ToList() : there;      // present when a run started: a connection only when none was sealed
            var present = connects.Concat(there).Concat(seen.Select(x => x.TimeUtc)).Concat(first is null ? [] : [first.RecordUtc]).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
            var gone = presence[id].Where(p => !p.Present).Select(p => (DateTimeOffset?)p.TimeUtc).Max();
            var cls = (kinds.TryGetValue(id, out var kind) ? ClassOf(kind.Class) : null)
                      ?? raised.Select(a => ClassOf(a.Class, a.Text)).Concat(presence[id].Select(p => ClassOf(p.Class))).Concat(seen.Select(x => ClassOf(x.Class))).LastOrDefault(c => c is not null);
            if (cls is not { } known) continue;                       // a kind this version does not know: its alerts are still listed
            var e = new DeviceJournalEntry
            {
                Identity = id, Class = known, FromSealedAudit = true, Name = first is { Device.Length: > 0 } ? first.Device : raised.LastOrDefault(a => a.Device.Length > 0)?.Device ?? "",
                Serial = first?.Serial ?? "", NoUniqueSerial = first is { Serial.Length: 0 },
                FirstSeenUtc = first?.FirstSeenUtc ?? connects.Concat(seen.Select(x => x.TimeUtc)).Append(gone ?? DateTimeOffset.MaxValue).Min(),
                LastConnectedUtc = connects.Count > 0 ? connects.Max() : null, LastDisconnectedUtc = gone,
                RegistrationNumber = audit.LastRegistration.GetValueOrDefault(id, ""),
            };
            if (seen.Count > 0) e.ConfigManagerErrorCode = seen[^1].Code;
            if (seen.LastOrDefault(x => x.Active) is { } active) e.ActiveSeenUtc = active.TimeUtc;
            if (e.LastConnectedUtc is { } at)
                e.ConnectedUser = events[id].Where(x => x.TimeUtc == at).Select(x => x.Fields.GetValueOrDefault("user", "")).FirstOrDefault(u => u.Length > 0) ?? "";
            // the medium on the row is not the one its number was given to: the last connection says so, and no number was given since
            e.RegistrationMediumMismatch = raised.LastOrDefault() is { } last && last.Text.Contains(DeviceMonitorRules.MediumNotRegisteredAlertText, StringComparison.OrdinalIgnoreCase)
                && !events[id].Any(x => x.Event == LogAnalyzer.Dfir.Auth.OperationAudit.DeviceRegistrationChanged && x.TimeUtc > last.TimeUtc);
            if (gone is null || gone < present)
            {
                var later = audit.Runs.Where(r => r.StartUtc > present).Select(r => (DateTimeOffset?)r.StartUtc).Min();
                e.Present = later is null;
                if (later is not null) e.LastDisconnectedUtc = later;
            }
            yield return (e, gone is { } g && g > present ? g : present);
        }
    }

    /// <summary>Adds a row for every device the audit sealed as first seen (class, name, serial, first-seen, registration number, last connection and disconnection, last state) and every sealed alert; returns the number of rows.</summary>
    public static int FromAudit(DeviceJournal journal, DeviceAuditReading audit)
    {
        static string K(string identity) => LogAnalyzer.Dfir.Auth.OperationAudit.DeviceField(identity);
        int rows = 0;
        foreach (var sd in audit.Devices.OrderBy(d => d.FirstSeenUtc))
        {
            if (!Enum.TryParse<DeviceClass>(sd.Class, ignoreCase: true, out var cls) || journal.Devices.Any(d => K(d.Identity).Equals(sd.Identity, StringComparison.OrdinalIgnoreCase))) continue;
            var e = new DeviceJournalEntry { Identity = sd.Identity, Class = cls, Name = sd.Device, Serial = sd.Serial, FirstSeenUtc = sd.FirstSeenUtc };
            if (audit.LastRegistration.TryGetValue(sd.Identity, out var number)) e.RegistrationNumber = number;
            var connects = audit.InfoAlerts.Concat(audit.CriticalAlerts).Where(a => a.Identity.Equals(sd.Identity, StringComparison.OrdinalIgnoreCase) && !DeviceMonitorRules.IsVolumeChangedAlert(a.Text)).Select(a => a.TimeUtc)
                .Concat(audit.Presence.Where(p => p.Present && p.Identity.Equals(sd.Identity, StringComparison.OrdinalIgnoreCase)).Select(p => p.TimeUtc)).ToList();
            if (connects.Count > 0) e.LastConnectedUtc = connects.Max();
            if (audit.Presence.Where(p => !p.Present && p.Identity.Equals(sd.Identity, StringComparison.OrdinalIgnoreCase)).Select(p => (DateTimeOffset?)p.TimeUtc).Max() is { } gone) e.LastDisconnectedUtc = gone;
            var states = audit.States.Where(x => x.Identity.Equals(sd.Identity, StringComparison.OrdinalIgnoreCase)).OrderBy(x => x.TimeUtc).ToList();
            if (states.Count > 0) e.ConfigManagerErrorCode = states[^1].Code;
            if (states.LastOrDefault(x => x.Active) is { } act) e.ActiveSeenUtc = act.TimeUtc;
            journal.Devices.Add(e);
            rows++;
        }
        foreach (var a in audit.CriticalAlerts.Select(a => (a, DeviceAlertSeverity.Critical)).Concat(audit.InfoAlerts.Select(a => (a, DeviceAlertSeverity.Info))).OrderBy(x => x.a.TimeUtc))
        {
            if (!Enum.TryParse<DeviceClass>(a.a.Class, ignoreCase: true, out var cls) || !journal.Devices.Any(d => K(d.Identity).Equals(a.a.Identity, StringComparison.OrdinalIgnoreCase))) continue;
            DeviceJournalMerge.AddAlert(journal, new DeviceAlertRecord(a.a.TimeUtc, a.a.Identity, a.a.Device, cls, a.Item2, a.a.Text));
        }
        return rows;
    }
}
