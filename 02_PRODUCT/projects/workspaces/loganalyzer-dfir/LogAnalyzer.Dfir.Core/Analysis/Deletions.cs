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
    public string Name => WinPath.GetFileName(Path.TrimEnd('\\'));
}

/// <summary>One command that deletes a user's file; <paramref name="Sure"/> is false when the text does not show that it is one (a folder that the command does not name).</summary>
public sealed record DeletionCommand(CopyCommand Command, bool Sure, string Account, DateTimeOffset? At, string Channel, TimelineEvent Event);

/// <param name="Other">Deleted files of Windows and of the programs, and files that a program replaced when it saved them: counted, not listed.</param>
/// <param name="FromBin">Files that left the Recycle Bin for good.</param>
/// <param name="Lost">Records whose file, account or command the case did not keep: timeline.csv holds no fields.</param>
/// <param name="Read">The sources that have records in the case, in words.</param>
/// <param name="Missing">The sources without any record in the case, with what each would have shown.</param>
public sealed record DeletionReport(IReadOnlyList<DeletedFile> Files, IReadOnlyList<DeletionCommand> Commands, int Other, int FromBin, int Lost, IReadOnlyList<string> Read, IReadOnlyList<(string Source, string Shows, bool Account)> Missing);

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

    private static readonly Regex UserPlace = new(@"(?:^|\\)users\\[^\\]+\\(?!appdata(?:\\|$))[^\\]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    /// <summary>True for a file or a folder that people keep; false for what Windows and the programs write and delete by themselves.</summary>
    public static bool IsUserFile(string path)
    {
        var p = Expand(path);
        return p.Length > 0 && !IsWork(p) && (UserTypes.Contains(TypeOf(WinPath.GetFileName(p.TrimEnd('\\')))) || UserPlace.IsMatch(p));
    }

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
    private static string Reason(TimelineEvent e) =>
        F(e, "Reason") is { Length: > 0 } r ? r : e.Summary.LastIndexOf(" — ", StringComparison.Ordinal) is >= 0 and var at ? e.Summary[at..] : "";

    private static bool Says(string reason, string words, string code) => reason.Contains(words, StringComparison.OrdinalIgnoreCase) || reason.Contains(code, StringComparison.OrdinalIgnoreCase);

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
    private static bool LostItsFields(TimelineEvent e) => e.Fields.Count == 0 || e.Fields.ContainsKey("_xml");

    public static DeletionReport Of(IReadOnlyList<TimelineEvent> timeline)
    {
        var files = new List<DeletedFile>();
        var journal = new List<DeletedFile>();
        var opened = new Dictionary<(string, string, string), (DeletedFile File, int At)>();   // At: the place in „files”, -1 when the file is not in it
        int other = 0, fromBin = 0, lost = 0;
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
                if (!Says(reason, "File delete", "FILE_DELETE")) continue;
                var name = F(e, "FileName") is { Length: > 0 } n ? n : WinPath.GetFileName(e.Path);
                if (name.StartsWith("$R", StringComparison.OrdinalIgnoreCase) && name.Length >= 8) { fromBin++; continue; }
                var path = e.Path.Length > 0 ? e.Path : name;
                if (Says(reason, "File create", "FILE_CREATE") || !IsUserFile(path) || name.StartsWith("$I", StringComparison.OrdinalIgnoreCase)) { other++; continue; }
                journal.Add(new(path, T(e), DeletionSource.Journal, "", "", true, e));
            }
            else if (Ev(e, Sysmon, 23, 26))
            {
                sysmon = true;
                if (F(e, "TargetFilename") is not { Length: > 0 } path) { if (LostItsFields(e)) lost++; continue; }
                if (!IsUserFile(path)) { other++; continue; }
                files.Add(new(path, T(e), DeletionSource.Sysmon, F(e, "User"), WinPath.GetFileName(F(e, "Image")), true, e));
            }
            else if (Ev(e, "Security", 4656, 4660, 4663))
            {
                if (LostItsFields(e)) { audit = true; if (e.EventId != "4656") lost++; continue; }
                var key = (F(e, "HandleId"), F(e, "ProcessId"), F(e, "SubjectLogonId"));
                if (e.EventId == "4660")
                {
                    audit = true;
                    // the record of the deletion has no name: the file is the one opened with the same handle
                    if (!opened.Remove(key, out var was)) other++;
                    else if (was.At >= 0) files[was.At] = was.File with { Confirmed = true };
                    else if (IsUserFile(was.File.Path)) files.Add(was.File with { Confirmed = true });
                    continue;
                }
                if (F(e, "ObjectType") is not ("File" or "") || F(e, "ObjectName") is not { Length: > 0 } path) continue;
                audit = true;
                if (!DeleteRight(e)) continue;
                var row = new DeletedFile(path, T(e), DeletionSource.Audit, Account(e), WinPath.GetFileName(F(e, "ProcessName")), false, e);
                if (e.EventId == "4656") { opened.TryAdd(key, (row, -1)); continue; }   // the right was only asked for
                bool again = opened.TryGetValue(key, out var before) && before.At >= 0 && before.File.Path.Equals(path, StringComparison.OrdinalIgnoreCase);   // several rights of one opening are several records
                if (again) continue;
                opened[key] = (row, IsUserFile(path) ? files.Count : -1);
                if (opened[key].At >= 0) files.Add(row); else other++;
            }
            else if (e.Source == LogAnalyzer.Dfir.Scripting.PsReadLineHistoryParser.EventSource) typed = true;
            else if (e.Source == "PowerShellTranscript") { transcripts = true; if (e.EventId == "Command" && LostItsFields(e)) lost++; }
            else if (Ev(e, "Microsoft-Windows-PowerShell/Operational", 4104)) { if (LostItsFields(e)) lost++; else scripts = true; }
            else if (Ev(e, "Security", 4688) || Ev(e, Sysmon, 1)) { if (LostItsFields(e)) lost++; else if (F(e, "CommandLine").Length > 0) lines = true; }
        }

        // a program that saves a document deletes the old file and gives its name to the new one
        if (journal.Count > 0)
        {
            var names = journal.Select(f => f.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var back = timeline.Where(e => e.Source == "USN" && T(e) is not null && names.Contains(WinPath.GetFileName(e.Path)) && Reason(e) is var r && !Says(r, "File delete", "FILE_DELETE") && (Says(r, "File create", "FILE_CREATE") || Says(r, "Rename: new name", "RENAME_NEW_NAME")))
                .ToLookup(e => WinPath.GetFileName(e.Path), e => T(e)!.Value, StringComparer.OrdinalIgnoreCase);
            other += journal.RemoveAll(f => f.At is { } at && back[f.Name].Any(t => t >= at.AddSeconds(-2) && t <= at.AddMinutes(1)));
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
        return new([.. files, .. journal], Commands(timeline), other, fromBin, lost, read, missing);
    }
}
