using LogAnalyzer.Dfir.IO;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Case;

/// <summary>
/// F10: what the application wrote or changed on the station it runs on while analysing it ("amprenta analizei pe țintă"). Derived from the case itself
/// (every acquired file is in the evidence index with how it was obtained) plus the fixed list of temporary folders and registry areas the code uses.
/// Paths are generalised (%USERPROFILE%, %LOCALAPPDATA%, %TEMP%, &lt;stație&gt;) so the section can be shared without the examiner's or target's names.
/// </summary>
public sealed record AnalysisFootprint(string CaseFolder, bool LiveCollection, int ExportedLogs, int SavedHives, int OtherCopies, int Imported, int ReportsWritten)
{
    /// <summary>Files of packages that the application's script collected on other stations.</summary>
    public int FromPackages { get; init; }

    /// <summary>The shadow copies (VSS) that the application made on this station to copy files that Windows holds open, from the log of the case, where each is written as soon as it is made.</summary>
    public int ShadowCopies { get; init; }
    /// <summary>Those of which the log does not say that they were deleted.</summary>
    public IReadOnlyList<string> ShadowCopiesLeft { get; init; } = [];
    /// <summary>
    /// The starts of esentutl with /vss, told in the collection record: the tool of Windows makes a shadow copy for one file and deletes it itself. Whether it did is not known here, and a
    /// collection that was stopped leaves no record.
    /// </summary>
    public int ToolRuns { get; init; }

    /// <summary>A collection worked on this station, also when it brought no file.</summary>
    private bool Collected => LiveCollection || ShadowCopies + ToolRuns + ShadowCopiesLeft.Count > 0;

    /// <summary>What a collector writes in the log of the case about a shadow copy: „vss.created”, then „SrumCollector {3F2A…}”.</summary>
    public const string ShadowCreated = "vss.created", ShadowDeleted = "vss.deleted", ShadowLeft = "vss.leftover";

    /// <summary>Temporary working folders the parsers create (and remove) on the machine that runs the analysis.</summary>
    /// Security audit #14: never %TEMP%; inside the case, or the per-user work folder when a file is read outside a case.
    public static readonly string[] TempFolders = [@"<caz>\Work\sqlite_*, srum_*, evtx_repair_* (șterse după citire)", @"<caz>\Derived\evtx_repair (copii reparate păstrate ca probe derivate, cu SHA-256 în custodie)",
                                                   @"%LOCALAPPDATA%\LogAnalyzer\work (doar pentru fișiere citite în afara unui caz; șterse după citire)"];

    /// <summary>Registry areas read during live collection. Read only: nothing is created, changed or deleted.</summary>
    public static readonly string[] RegistryReads =
    [
        @"HKLM\SYSTEM (USBSTOR, MountedDevices, Enum\USB; copie cu reg save în folderul cazului)",
        @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList",
        @"HKLM\SOFTWARE\Microsoft\Windows Portable Devices\Devices",
        @"HKU\<profil>\...\Explorer\MountPoints2, UserAssist, BAM (din copiile hive-urilor)",
    ];

    public static AnalysisFootprint ForCase(CaseWorkspace ws)
    {
        var ev = ws.LoadEvidence();
        var here = ev.Where(e => e.IsCollectedHere()).ToList();
        int logs = here.Count(e => e.SourceType == "evtx");
        int hives = here.Count(e => e.SourceType.EndsWith("_hive", StringComparison.OrdinalIgnoreCase) || e.Source.StartsWith("Registry:", StringComparison.OrdinalIgnoreCase));
        int reports = 0;
        try
        {
            if (File.Exists(ws.CustodyJsonlPath))
                reports = SharedRead.Lines(ws.CustodyJsonlPath).Count(l => l.Contains("\"output.written\"", StringComparison.Ordinal));
        }
        catch (IOException) { }
        // a copy the application derives itself from another item (a repaired log, a hive with its journal applied) was not brought by anybody
        var (made, left) = OwnShadowCopies(ws);
        return new AnalysisFootprint(Generalize(ws.Root), here.Count > 0, logs, hives, here.Count - logs - hives, ev.Count(e => e.IsBrought()), reports)
        {
            FromPackages = ev.Count(e => e.IsFromPackage()), ShadowCopies = made, ShadowCopiesLeft = left, ToolRuns = EsentutlRuns(ws),
        };
    }

    /// <summary>A shadow copy that was made and is not told as deleted may still be there: Windows refused to delete it, or the application was ended before that.</summary>
    private static (int Made, IReadOnlyList<string> Left) OwnShadowCopies(CaseWorkspace ws)
    {
        if (!File.Exists(ws.AppAuditLogPath)) return (0, []);
        HashSet<string> made = new(StringComparer.OrdinalIgnoreCase), left = new(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var line in SharedRead.Lines(ws.AppAuditLogPath))
            {
                if (line.Split('\t') is not [_, _, var action, var detail, ..]) continue;     // time, who, action, detail
                var id = detail[(detail.LastIndexOf(' ') + 1)..];
                if (action == ShadowCreated) { made.Add(id); left.Add(id); }
                else if (action == ShadowLeft) left.Add(id);
                else if (action == ShadowDeleted) left.Remove(id);
            }
        }
        catch (IOException) { }
        return (made.Count, [.. left]);
    }

    /// <summary>From the command lines of the collection record. „/” is in no name of a Windows file, so a path cannot add one.</summary>
    private static int EsentutlRuns(CaseWorkspace ws)
    {
        if (!File.Exists(ws.CollectionAuditPath)) return 0;
        try
        {
            var rows = CsvReader.ReadRows(new StringReader(SharedRead.AllText(ws.CollectionAuditPath))).ToList();
            int column = rows.Count == 0 ? -1 : Array.IndexOf(rows[0], "CommandLine");
            return column < 0 ? 0 : rows.Skip(1).Where(r => r.Length > column).Sum(r => r[column].Split(" /vss").Length - 1);
        }
        catch (IOException) { return 0; }
    }

    public IReadOnlyList<string> Lines()
    {
        var l = new List<string>
        {
            // the name is enough: where the case lies on this machine is not part of the report
            $"Folderul cazului (scris pe calculatorul care rulează aplicația): „{CaseFolder.TrimEnd('\\', '/').Split('\\', '/')[^1]}”.",
            LiveCollection
                ? $"Colectare de pe stația analizată: {LogAnalyzer.Dfir.Language.RoText.Count(ExportedLogs, "jurnal exportat", "jurnale exportate")} (.evtx, EvtExportLog: copie, canalul nu este golit sau modificat), " +
                  $"{LogAnalyzer.Dfir.Language.RoText.Count(SavedHives, "copie de registru (hive)", "copii de registru (hive)")} (reg save: copie, registrul nu este modificat), {LogAnalyzer.Dfir.Language.RoText.Count(OtherCopies, "altă copie de fișier", "alte copii de fișiere")} — toate în folderul cazului."
                : Collected ? "Colectarea de pe acest calculator nu a adus niciun fișier."
                : FromPackages > 0 ? "Nicio colectare live pe acest calculator."
                : "Nicio colectare live: probele au fost aduse ca fișiere; pe stația de proveniență aplicația nu a scris nimic.",
            "Foldere de lucru (create la nevoie; niciunul în %TEMP%): " + string.Join("; ", TempFolders) + ".",
            "Registry: doar citire — " + (Collected ? string.Join("; ", RegistryReads) + ". Aplicația" : FromPackages > 0 ? "numai din fișierele de registru din caz. Aplicația"
                : "numai din fișierele de registru aduse în caz; registrul stației de proveniență nu a fost deschis. Aplicația") + " nu creează, nu modifică și nu șterge chei sau valori pe țintă.",
            "Efecte secundare inevitabile: sistemul de operare poate înregistra singur pornirea aplicației și a uneltelor ei (de ex. 4688, Prefetch, jurnalul Application); " +
            "acestea aparțin analizei, nu incidentului, și au ora de după începerea cazului.",
        };
        if (ShadowCopies + ToolRuns + ShadowCopiesLeft.Count > 0)
            l.Add("Copii de umbră ale discului (VSS), pentru fișierele pe care Windows le ține deschise: " +
                  (ShadowCopies > 0 ? $"făcute de aplicație {ShadowCopies}" + (ShadowCopiesLeft.Count == 0 ? ", șterse după copiere" : "") : "niciuna făcută de aplicație") + "." +
                  (ShadowCopiesLeft.Count > 0 ? $" Ștergerea nu este confirmată pentru {string.Join(", ", ShadowCopiesLeft.Take(5))}{(ShadowCopiesLeft.Count > 5 ? $" și încă {ShadowCopiesLeft.Count - 5}" : "")}: verificați cu „vssadmin list shadows”." : "") +
                  (ToolRuns > 0 ? $" Unealta Windows esentutl, care își face singură copia și o șterge la sfârșit, a fost pornită cel puțin {LogAnalyzer.Dfir.Analysis.PlainPhrases.Times(ToolRuns)}." : "") +
                  " Când spațiul rezervat lor este plin, Windows le șterge singur pe cele mai vechi.");
        if (FromPackages > 0) l.Add($"Fișiere din pachete colectate pe alte stații cu scriptul aplicației: {FromPackages}. Ce a făcut scriptul acolo, pas cu pas, este în manifestul pachetului, păstrat în caz.");
        if (Imported > 0) l.Add($"Fișiere aduse de operator și copiate în caz (originalele nu se modifică): {Imported}.");
        if (ReportsWritten > 0) l.Add($"Fișiere scrise în caz de aplicație (analiză și rapoarte, înregistrate în custodie): {ReportsWritten}.");
        return l;
    }

    private static readonly Regex UsersRx = new(@"^[A-Za-z]:\\(?:Users|Documents and Settings)\\[^\\]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>Replaces the profile, temp and application-data roots and the machine name by placeholders.</summary>
    public static string Generalize(string path)
    {
        if (string.IsNullOrEmpty(path)) return path;
        string Sub(string p, Environment.SpecialFolder f, string token)
        {
            var root = Environment.GetFolderPath(f);
            return root.Length > 3 && p.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? token + p[root.Length..] : p;
        }
        var temp = Path.GetTempPath().TrimEnd('\\');
        var s = temp.Length > 3 && path.StartsWith(temp, StringComparison.OrdinalIgnoreCase) ? "%TEMP%" + path[temp.Length..] : path;
        s = Sub(s, Environment.SpecialFolder.LocalApplicationData, "%LOCALAPPDATA%");
        s = Sub(s, Environment.SpecialFolder.ApplicationData, "%APPDATA%");
        s = Sub(s, Environment.SpecialFolder.UserProfile, "%USERPROFILE%");
        s = UsersRx.Replace(s, "%USERPROFILE%");
        var machine = Environment.MachineName;
        if (machine.Length >= 2) s = Regex.Replace(s, Regex.Escape(machine), "<stație>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));
        return s;
    }
}
