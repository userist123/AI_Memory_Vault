using System.Globalization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>Which record tells about a deleted file. Each proves something else: the Recycle Bin, whose bin; the audit and Sysmon, the account and the program; the change journal of the disk, only the file and the time.</summary>
public enum DeletionSource { RecycleBin, Audit, Sysmon, Journal }

/// <summary>
/// One deleted file as one record tells it. <paramref name="Account"/> is "" when the record names none; <paramref name="Confirmed"/> is false when the record shows only that the right to delete was used
/// (Security 4663: a move and a rename ask for it too).
/// </summary>
public sealed record DeletedFile(string Path, DateTimeOffset? At, DeletionSource Source, string Account, string Program, bool Confirmed, TimelineEvent Event)
{
    /// <summary>True when the change journal shows that the file was sent to the Recycle Bin, not deleted for good.</summary>
    public bool ToBin { get; init; }
    public string Name => WinPath.GetFileName(Path.TrimEnd('\\'));

    /// <summary>
    /// True for a Prefetch file, by which Windows shows that a program ran. It is no user's file, and Windows deletes such files by itself; but the one of a program that has a finding of its own is
    /// named, never told among the temporary files (tester P3-5).
    /// </summary>
    public bool IsRunTrace => Path.EndsWith(".pf", StringComparison.OrdinalIgnoreCase);
    /// <summary>The program of a Prefetch file, from its name: „PROGRAM.EXE-1A2B0004.pf”.</summary>
    public string TracedProgram => IsRunTrace && Name.LastIndexOf('-') is > 0 and var at ? Name[..at] : "";
}

/// <summary>One command that deletes a user's file; <paramref name="Sure"/> is false when the text does not show that it is one (a folder that the command does not name).</summary>
public sealed record DeletionCommand(CopyCommand Command, bool Sure, string Account, DateTimeOffset? At, string Channel, TimelineEvent Event);

/// <param name="Files">The files of the users, and beside them the Prefetch files (<see cref="DeletedFile.IsRunTrace"/>), which are told apart.</param>
/// <param name="Other">Deleted files of Windows and of the programs, and files that a program replaced when it saved them: counted, not listed.</param>
/// <param name="Unplaced">Deletions of which the change journal keeps only a name that does not show whose the file is.</param>
/// <param name="FromBin">Files that left the Recycle Bin for good; <see cref="DeletedFile.Path"/> is the name before the deletion, "" when the case does not have it.</param>
/// <param name="Restored">Files that were taken back out of the Recycle Bin: not told as deleted.</param>
/// <param name="Lost">Records whose file, account or command the case did not keep: timeline.csv holds no fields.</param>
/// <param name="Read">The sources that have records in the case, in words.</param>
/// <param name="Missing">The sources without any record in the case, with what each would have shown.</param>
public sealed record DeletionReport(IReadOnlyList<DeletedFile> Files, IReadOnlyList<DeletionCommand> Commands, int Other, int Unplaced, IReadOnlyList<DeletedFile> FromBin, int Restored, int Lost, IReadOnlyList<string> Read, IReadOnlyList<(string Source, string Shows, bool Account)> Missing)
{
    /// <summary>What Windows counted by itself (Ntfs 151): it names no file, so it is in no other number here.</summary>
    public WindowsCounts Counted { get; init; } = WindowsCounts.None;
    /// <summary>The accounts that met a tool which deletes beyond recovery; it does not say that a file was deleted.</summary>
    public IReadOnlyList<EraserTrace> Erasers { get; init; } = [];
}

/// <summary>
/// What the evidence of a case says about deleted files („cine mi-a șters fișierele?”): the Recycle Bin, the audit of files (Security 4663 and 4660), Sysmon 23 and 26, the change journal of the
/// disk and the commands that delete. It never ties a file to a person by the time alone. Pure functions over the timeline, live or reopened.
/// </summary>
public static class Deletions
{
    // ---- which file is a user's ----

    /// <summary>Folders of Windows and of the programs.</summary>
    private static readonly string[] SystemFolders =
        [@"\windows\", @"\program files\", @"\program files (x86)\", @"\programdata\", @"\appdata\", @"\$extend\", @"\system volume information\", @"\windowsapps\", @"\$windows.~bt\", @"\$windows.~ws\", @"\windows.old\", @"\recovery\", @"\perflogs\"];

    /// <summary>Folders whose content is made to be deleted: temporary files, caches, what a build writes.</summary>
    private static readonly HashSet<string> WorkFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "temp", "tmp", "cache", "caches", ".cache", "inetcache", "inetcookies", "code cache", "gpucache", "temporary internet files", "prefetch", "softwaredistribution",
        "node_modules", "bin", "obj", "dist", "build", "target", ".git", ".svn", ".vs", ".idea", ".gradle", ".nuget", "__pycache__", ".pytest_cache", ".venv", "venv", "testresults", "coverage",
    };

    private static readonly HashSet<string> WorkTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".tmp", ".temp", ".log", ".etl", ".pf", ".cache", ".lock", ".lck", ".db-journal", ".db-wal", ".db-shm", ".sqlite-journal", ".sqlite-wal", ".sqlite-shm", ".ldb", ".crdownload", ".part", ".partial",
        ".dmp", ".chk", ".laccdb", ".blf", ".regtrans-ms", ".automaticdestinations-ms", ".customdestinations-ms", ".mui", ".cat", ".manifest",
    };

    /// <summary>What people make, receive and keep. A record of the change journal seldom has the folder of the file: then the kind of the file is all that says whose it is.</summary>
    private static readonly HashSet<string> UserTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ".doc", ".docx", ".docm", ".dot", ".dotx", ".rtf", ".odt", ".ods", ".odp", ".xls", ".xlsx", ".xlsm", ".xlsb", ".csv", ".ppt", ".pptx", ".pps", ".ppsx", ".pdf", ".txt", ".md", ".one", ".pub", ".vsd", ".vsdx",
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tif", ".tiff", ".heic", ".raw", ".psd", ".ai", ".dwg", ".dxf", ".mp3", ".wav", ".m4a", ".mp4", ".avi", ".mov", ".mkv",
        ".zip", ".rar", ".7z", ".tar", ".gz", ".iso", ".pst", ".eml", ".msg", ".mdb", ".accdb", ".p7m", ".p7s", ".pfx", ".key", ".bak", ".lnk",
    };

    private static readonly Regex MachineName = new(@"^\{?[0-9A-Fa-f]{8}-?(?:[0-9A-Fa-f]{4}-?){2,}[0-9A-Fa-f]*\}?$|^[0-9A-Fa-f]{16,}$", RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    private static readonly Regex Variable = new(@"\$env:(?<v>\w+)|\$\{env:(?<v>\w+)\}|%(?<v>\w+)%|(?<h>^~(?=[\\/]|$)|\$HOME\b)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    /// <summary>The folder that a command names with a variable, so that the place can be judged; a variable that is not a known folder stays as it is.</summary>
    private static string Expand(string path) => Variable.Replace(path.Trim().Trim('"', '\'').Replace('/', '\\'), m => m.Groups["h"].Success ? @"C:\Users\_" : m.Groups["v"].Value.ToUpperInvariant() switch
    {
        "TEMP" or "TMP" => @"C:\Temp",
        "LOCALAPPDATA" => @"C:\Users\_\AppData\Local",
        "APPDATA" => @"C:\Users\_\AppData\Roaming",
        "WINDIR" or "SYSTEMROOT" => @"C:\Windows",
        "PROGRAMDATA" or "ALLUSERSPROFILE" => @"C:\ProgramData",
        "PROGRAMFILES" => @"C:\Program Files",
        "USERPROFILE" or "HOME" => @"C:\Users\_",
        "ONEDRIVE" => @"C:\Users\_\OneDrive",
        "PUBLIC" => @"C:\Users\Public",
        "SYSTEMDRIVE" or "HOMEDRIVE" => "C:",
        "HOMEPATH" => @"\Users\_",
        _ => m.Value,
    });

    private static string TypeOf(string name) => name.LastIndexOf('.') is > 0 and var at ? name[at..].TrimEnd('*', '?') : "";

    private static bool IsWork(string path)
    {
        var p = @"\" + path.TrimEnd('\\') + @"\";
        if (SystemFolders.Any(f => p.Contains(f, StringComparison.OrdinalIgnoreCase))) return true;
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return true;
        var name = parts[^1];
        return parts.Any(WorkFolders.Contains) || WorkTypes.Contains(TypeOf(name)) || name.StartsWith("~$", StringComparison.Ordinal) || name.StartsWith("~WR", StringComparison.OrdinalIgnoreCase) || name.StartsWith("~DF", StringComparison.OrdinalIgnoreCase)
            || MachineName.IsMatch(TypeOf(name) is { Length: > 0 } type ? name[..^type.Length] : name);
    }

    /// <summary>A folder on another drive than the one of Windows.</summary>
    private static readonly Regex OtherDrive = new(@"^[ABD-Z]:\\[^\\]+\\.", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    private static readonly Regex UserPlace = new(@"(?:^|\\)users\\[^\\]+\\(?!appdata(?:\\|$))[^\\]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    /// <summary>True for a file or a folder that people keep, false for what Windows and the programs write and delete by themselves, null when neither the place nor the type shows it.</summary>
    private static bool? Whose(string path)
    {
        var p = Expand(path);
        if (p.Length == 0) return null;
        return IsWork(p) ? false : UserTypes.Contains(TypeOf(WinPath.GetFileName(p.TrimEnd('\\')))) || UserPlace.IsMatch(p) || OtherDrive.IsMatch(p) ? true : null;
    }

    public static bool IsUserFile(string path) => Whose(path) == true;

    /// <summary>True for a file that the answer keeps: a user's, one whose owner is not known, a Prefetch file; false for the other files of Windows and of the programs, which are only counted.</summary>
    private static bool Kept(string path) => Whose(path) != false || path.EndsWith(".pf", StringComparison.OrdinalIgnoreCase);

    // ---- the commands ----

    private static readonly string[] NotFiles = ["hkcu:", "hklm:", "hkcr:", "hku:", "hkey_", "registry::", "env:", "cert:", "variable:", "function:", "alias:", "wsman:"];

    /// <summary>What a command deletes, judged from its text: null when it is ordinary cleaning, not a file, or only a variable; true when the text shows a user's file or folder; false when it does not say where it is.</summary>
    private static bool? Target(string target)
    {
        bool? found = null;
        foreach (var one in target.Split(", ", StringSplitOptions.RemoveEmptyEntries))
        {
            if (one == CopyCommands.RecycleBin || one.Contains("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) return true;
            var p = Expand(one);
            if (NotFiles.Any(x => p.StartsWith(x, StringComparison.OrdinalIgnoreCase)) || IsWork(p)) continue;
            if (p.StartsWith('$') || p.StartsWith('%') || p.StartsWith('@') || p.StartsWith('(')) continue;   // what the variable held is not in the text
            // a whole drive or a folder of another place than Windows and the programs is a place where people keep files
            if (IsUserFile(one) || p.Length >= 2 && p[1] == ':') return true;
            found = false;
        }
        return found;
    }

    /// <summary>The commands of the case that delete a user's file, from the command lines (4688, Sysmon 1), the PowerShell scripts (4104), the transcripts, the typed history and the Run dialog.</summary>
    public static List<DeletionCommand> Commands(IReadOnlyList<TimelineEvent> events)
    {
        var o = new List<DeletionCommand>();
        void Take(TimelineEvent e, string text, string user, string channel)
        {
            if (!CopyCommands.MayDelete(text)) return;
            foreach (var x in CopyCommands.ReadDeletions(text))
                if (x.Kind == CopyKind.Wipe) o.Add(new(x, true, user, T(e), channel, e));
                else if (Target(x.Source) is { } sure) o.Add(new(x, sure, user, T(e), channel, e));
        }
        foreach (var p in ProcessStarts(events)) Take(p.Event, p.CommandLine, p.User, p.Event.EventId == "1" ? "Sysmon 1" : "Security 4688");
        foreach (var e in events)
        {
            if (Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104)) Take(e, F(e, "ScriptBlockText"), e.User, "PowerShell 4104");
            else if (e.EventId == "Command" && e.Source == "PowerShellTranscript") Take(e, F(e, "Command", "RawLine"), e.User, "transcrierea PowerShell");
            else if (e.EventId == "Command" && e.Source == LogAnalyzer.Dfir.Scripting.PsReadLineHistoryParser.EventSource)
                // a reopened case keeps the command in the sentence of the row, „Comandă PowerShell în istoricul PSReadLine: …”
                Take(e, F(e, "RawLine", "Command") is { Length: > 0 } raw ? raw : e.Summary[(e.Summary.IndexOf(": ", StringComparison.Ordinal) + 1)..].Trim(), e.User.Length > 0 ? e.User : F(e, "Profile"), "istoricul comenzilor PowerShell");
            else if (e.Source == "RunMRU") Take(e, F(e, "Command"), e.User.Length > 0 ? e.User : F(e, "Account"), "fereastra Executare (Win+R)");
        }
        return o;
    }

    // ---- the records ----

    /// <summary>The reason as the journal wrote it. A reopened case has it only at the end of the summary, in the words of this version or of the ones before it.</summary>
    internal static string Reason(TimelineEvent e) =>
        F(e, "Reason") is { Length: > 0 } r ? r : e.Summary.LastIndexOf(" — ", StringComparison.Ordinal) is >= 0 and var at ? e.Summary[at..] : "";

    internal static bool Says(string reason, string words, string code) => reason.Contains(words, StringComparison.OrdinalIgnoreCase) || reason.Contains(code, StringComparison.OrdinalIgnoreCase);

    /// <summary>The name of the file in a record of the change journal and, for a rename, the name before it; on a reopened case from the summary, „USN: old → new — …”.</summary>
    private static (string Name, string Old) Names(TimelineEvent e)
    {
        if (F(e, "FileName") is { Length: > 0 } n) return (n, F(e, "OldName"));
        int end = e.Summary.LastIndexOf(" — ", StringComparison.Ordinal);
        if (end < 6 || !e.Summary.StartsWith("USN: ", StringComparison.Ordinal)) return (WinPath.GetFileName(e.Path), "");
        var said = e.Summary[5..end];
        int at = said.LastIndexOf(" → ", StringComparison.Ordinal);
        return at > 0 ? (said[(at + 3)..], said[..at]) : (said, "");
    }

    /// <summary>True for a Security 4663 whose access holds the right to delete (0x10000, %%1537).</summary>
    private static bool DeleteRight(TimelineEvent e)
    {
        var mask = F(e, "AccessMask").Trim();
        if (mask.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && long.TryParse(mask[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var m) && (m & 0x10000) != 0) return true;
        var list = F(e, "AccessList", "Accesses");
        return list.Contains("%%1537", StringComparison.Ordinal) || list.Contains("DELETE", StringComparison.Ordinal);
    }

    private static string Account(TimelineEvent e) =>
        F(e, "SubjectUserName") is not { Length: > 0 } name ? e.User : F(e, "SubjectDomainName") is { Length: > 1 } domain ? $@"{domain}\{name}" : name;

    /// <summary>Records that said more on the day of the analysis than timeline.csv keeps of them.</summary>
    internal static bool LostItsFields(TimelineEvent e) => e.Fields.Count == 0 || e.Fields.ContainsKey("_xml");

    public static DeletionReport Of(IReadOnlyList<TimelineEvent> timeline)
    {
        var files = new List<DeletedFile>();
        var journal = new List<DeletedFile>();
        var opened = new Dictionary<(string, string, string), (DeletedFile File, int At)>();   // At: the place in „files”, -1 when the file is not in it
        var inBin = new Dictionary<string, DeletedFile>(StringComparer.OrdinalIgnoreCase);   // by the name in the bin
        var fromBin = new List<DeletedFile>();
        int other = 0, unplaced = 0, restored = 0, lost = 0;
        bool bin = false, usn = false, audit = false, sysmon = false, typed = false, transcripts = false, scripts = false, lines = false;
        foreach (var e in timeline)
        {
            if (e.Source == "RecycleBin")
            {
                bin = true;
                if (e.Path.Length > 0) files.Add(new(e.Path, T(e), DeletionSource.RecycleBin, F(e, "OwnerSid"), "", true, e));
            }
            else if (e.Source == "USN")
            {
                usn = true;
                var reason = Reason(e);
                bool gone = Says(reason, "File delete", "FILE_DELETE"), renamed = !gone && Says(reason, "Rename: new name", "RENAME_NEW_NAME");
                if (!gone && !renamed) continue;
                var (name, old) = Names(e);
                bool binned = UsnJournalParser.IsInBin(name);
                if (renamed)
                {
                    // Delete on the desktop renames the file into the bin; Restore renames it back
                    if (binned && old.Length > 0 && !UsnJournalParser.IsInBin(old)) { var sent = new DeletedFile(old, T(e), DeletionSource.Journal, "", "", true, e) { ToBin = true }; journal.Add(sent); inBin[name] = sent; }
                    else if (!binned && UsnJournalParser.IsInBin(old)) { restored++; if (inBin.Remove(old, out var back)) journal.Remove(back); }
                    continue;
                }
                if (binned) { fromBin.Add(new(inBin.TryGetValue(name, out var was) ? was.Path : "", T(e), DeletionSource.Journal, "", "", true, e)); continue; }
                var path = e.Path.Length > 0 ? e.Path : name;
                if (Says(reason, "File create", "FILE_CREATE") || name.StartsWith("$I", StringComparison.OrdinalIgnoreCase)) { other++; continue; }
                if (Whose(path) is null) unplaced++;
                else if (!Kept(path)) other++;
                else journal.Add(new(path, T(e), DeletionSource.Journal, "", "", true, e));
            }
            else if (Ev(e, Sysmon, 23, 26))
            {
                sysmon = true;
                if (F(e, "TargetFilename") is not { Length: > 0 } path) { if (LostItsFields(e)) lost++; continue; }
                if (!Kept(path)) { other++; continue; }
                files.Add(new(path, T(e), DeletionSource.Sysmon, F(e, "User"), WinPath.GetFileName(F(e, "Image")), true, e));
            }
            else if (Ev(e, "Security", 4656, 4660, 4663))
            {
                if (LostItsFields(e)) { audit = true; if (e.EventId != "4656") lost++; continue; }
                var key = (F(e, "HandleId"), F(e, "ProcessId"), F(e, "SubjectLogonId"));
                if (e.EventId == "4660")
                {
                    audit = true;
                    // the record of the deletion has no name: the file is the one opened with the same handle; the hour of the deletion is this record's, not the hour the file was opened at
                    if (!opened.Remove(key, out var was)) other++;
                    else if (was.At >= 0) files[was.At] = was.File with { Confirmed = true, At = T(e) ?? was.File.At };
                    else if (Kept(was.File.Path)) files.Add(was.File with { Confirmed = true, At = T(e) ?? was.File.At });
                    else if (was.File.Event.EventId == "4656") other++;   // a 4663 was counted when it was read
                    continue;
                }
                if (F(e, "ObjectType") is not ("File" or "") || F(e, "ObjectName") is not { Length: > 0 } path) continue;
                audit = true;
                // the number of a closed handle is given again to another file: what is known of the first one does not hold for it
                if (opened.TryGetValue(key, out var first) && !first.File.Path.Equals(path, StringComparison.OrdinalIgnoreCase)) opened.Remove(key);
                if (!DeleteRight(e)) continue;
                var row = new DeletedFile(path, T(e), DeletionSource.Audit, Account(e), WinPath.GetFileName(F(e, "ProcessName")), false, e);
                if (e.EventId == "4656") { opened.TryAdd(key, (row, -1)); continue; }   // the right was only asked for
                bool again = opened.TryGetValue(key, out var before) && before.At >= 0 && before.File.Path.Equals(path, StringComparison.OrdinalIgnoreCase);   // several rights of one opening are several records
                if (again) continue;
                opened[key] = (row, Kept(path) ? files.Count : -1);
                if (opened[key].At >= 0) files.Add(row); else other++;
            }
            else if (e.Source == LogAnalyzer.Dfir.Scripting.PsReadLineHistoryParser.EventSource) typed = true;
            else if (e.Source == "PowerShellTranscript") { transcripts = true; if (e.EventId == "Command" && LostItsFields(e)) lost++; }
            else if (Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104)) { if (LostItsFields(e)) lost++; else scripts = true; }
            else if (Ev(e, "Security", 4688) || Ev(e, Sysmon, 1)) { if (LostItsFields(e)) lost++; else if (F(e, "CommandLine").Length > 0) lines = true; }
            else if (WindowsDeletionCounts.Is(e) && LostItsFields(e)) lost++;
        }

        // a record of the bin read before the one that sent the file there
        fromBin = [.. fromBin.Select(f => f.Path.Length == 0 && inBin.TryGetValue(Names(f.Event).Name, out var sent) ? f with { Path = sent.Path } : f)];

        // a program that saves a document deletes the old file and gives its name to the new one
        if (journal.Count > 0)
        {
            var names = journal.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var back = timeline.Where(e => e.Source == "USN" && T(e) is not null && names.Contains(WinPath.GetFileName(e.Path)) && Reason(e) is var r && !Says(r, "File delete", "FILE_DELETE") && (Says(r, "File create", "FILE_CREATE") || Says(r, "Rename: new name", "RENAME_NEW_NAME")))
                .ToLookup(e => WinPath.GetFileName(e.Path), e => T(e)!.Value, StringComparer.OrdinalIgnoreCase);
            other += journal.RemoveAll(f => !f.ToBin && !f.IsRunTrace && f.At is { } at && back[f.Name].Any(t => t >= at.AddSeconds(-2) && t <= at.AddMinutes(1)));
            // told by a record that also names the account: not told a second time without it
            var told = files.Where(f => f.At is not null).ToLookup(f => f.Name, f => f.At!.Value, StringComparer.OrdinalIgnoreCase);
            journal.RemoveAll(f => f.At is { } at && told[f.Name].Any(t => (t - at).Duration() <= TimeSpan.FromSeconds(5)));
        }

        var read = new List<string>();
        var missing = new List<(string, string, bool)>();
        void Say(bool there, string source, string shows, bool account) { if (there) read.Add(source); else missing.Add((source, shows, account)); }
        Say(bin, "Coșul de reciclare", "fișierele șterse obișnuit, cu contul fiecăruia", true);
        Say(audit || sysmon, "auditul fișierelor", "contul și programul care a șters; Windows îl scrie numai dacă a fost pornit pentru folder", true);
        Say(usn, "jurnalul de modificări al discului", "ce s-a șters și când, fără cont", false);
        if (typed || transcripts || scripts || lines) { read.Add("comenzile date" + (typed ? " (istoricul PowerShell)" : "")); }
        else missing.Add(("istoricul comenzilor PowerShell", "comenzile de ștergere scrise de om", false));
        return new([.. files, .. journal], Commands(timeline), other, unplaced, fromBin, restored, lost, read, missing) { Counted = WindowsDeletionCounts.Of(timeline), Erasers = SysinternalsTools.Erasers(timeline) };
    }
}
