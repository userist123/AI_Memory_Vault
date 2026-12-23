using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>
    /// What page „Colectare date” says about the collection script (Scripts/AuditCollector.ps1): the real target, what each target type collects, why an
    /// output folder is refused, and what the run wrote according to its manifest. The script has no per-source option, so the page offers none.
    /// </summary>
    public static class CollectionPlan
    {
        public static readonly string Unavailable =
            EditionText.Unavailable("Colectarea prin script") + " Pentru colectare locală folosiți pagina „Investigație completă (caz)”.";

        /// <summary>The script reads this computer for PC and Server and labels the files with its name; only for NAS is the typed name kept.</summary>
        public static bool NameIsTyped(string targetType) => targetType == "NAS";

        public static string HostnameFor(string targetType, string typed, string machine) => NameIsTyped(targetType) ? typed : machine;

        public static string TargetLine(string targetType, string typed, string machine) => NameIsTyped(targetType)
            ? $"Conexiunile de rețea mapate pe acest calculator ({machine}), etichetate „{typed}”"
            : $"Acest calculator: {machine}";

        private const string Common =
            "• conexiunile TCP (active și în ascultare) și cache-ul DNS\n• activitățile planificate active\n• utilizatorii locali și membrii grupului Administrators\n" +
            "• regulile de firewall active pentru trafic de intrare\n• driverele de kernel și starea semnăturii lor\n• starea Windows Defender și excluderile\n" +
            "• istoricul comenzilor PowerShell (PSReadLine) al profilurilor care pot fi citite";

        /// <summary>The sections of AuditCollector.ps1 for one target type.</summary>
        public static string Scope(string targetType) => targetType switch
        {
            "PC" => "• jurnalele Security, System și Application (fișiere .evtx)\n• cheile Run și RunOnce\n• procesele în execuție, cu SHA-256 al executabilului\n" + Common +
                    "\n• istoricul dispozitivelor USB (USBSTOR)\n• sesiunile de utilizator și RDP\n• tabela de rutare\n\n" + NotCollected,
            "Server" => "• jurnalele Security și System (fișiere .evtx)\n• partajările și sesiunile SMB\n" + Common + "\n\n" + NotCollected,
            "NAS" => "• conexiunile de rețea mapate pe acest calculator\n\nAuditul permisiunilor de pe partajarea NAS nu se face: aplicația nu pornește scriptul cu acces la rețea. " +
                     "Manifestul îl trece ca indisponibil.",
            _ => "Tip de țintă necunoscut: colectarea nu pornește.",
        };

        private const string NotCollected =
            "Nu se colectează: jurnalele Sysmon și PowerShell, fișierele de registru (SYSTEM, SOFTWARE, SAM, NTUSER.DAT), conexiunile UDP și memoria RAM.";

        /// <summary>
        /// Why the collection must not write into <paramref name="path"/> (null = it may): only a full local path, not a network share, not inside a Windows
        /// or Program Files folder, and with no junction or symbolic link on the way (it could lead into one).
        /// </summary>
        public static string? FolderRefusal(string? path, IEnumerable<string>? systemFolders = null, Func<string, bool>? isLink = null, Func<string, DriveType>? driveType = null)
        {
            const string Prefix = "Folderul de destinație nu poate fi folosit: ";
            var p = (path ?? "").Trim();
            if (p.Length == 0) return Prefix + "calea este goală.";
            if (p.StartsWith(@"\\", StringComparison.Ordinal) || p.StartsWith("//", StringComparison.Ordinal)) return Prefix + "este o cale de rețea sau de dispozitiv.";
            if (p.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || !Path.IsPathFullyQualified(p)) return Prefix + $"„{p}” nu este o cale completă (cu litera de unitate).";
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
            var root = Path.GetPathRoot(full) ?? "";
            if (root.Length == 3 && root[1] == ':')
            {
                driveType ??= r => new DriveInfo(r).DriveType;
                if (driveType(root) == DriveType.Network) return Prefix + $"unitatea {root} este o unitate de rețea.";
            }
            systemFolders ??= new[] { Environment.SpecialFolder.Windows, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
                .Select(Environment.GetFolderPath);
            foreach (var folder in systemFolders.Where(f => f.Length > 0).Select(Path.TrimEndingDirectorySeparator))
                if (full.Equals(folder, StringComparison.OrdinalIgnoreCase) || full.StartsWith(folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return Prefix + $"este în folderul de sistem „{folder}”.";
            isLink ??= AcquisitionRunVerifier.IsReparsePoint;
            var current = root;
            foreach (var part in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, part);
                if (isLink(current)) return Prefix + $"„{current}” este o legătură (junction sau legătură simbolică) sau nu poate fi verificat.";
            }
            return null;
        }

        private const string ManifestMarker = "Manifest: ";

        /// <summary>The files, sizes, SHA-256 and errors of the run, from the manifest the script names in its last line. Every row is listed.</summary>
        public static string Result(IEnumerable<string> log, string outputDir)
        {
            var line = log.LastOrDefault(l => l.StartsWith("[Collector] Gata:", StringComparison.Ordinal) && l.Contains(ManifestMarker, StringComparison.Ordinal));
            if (line is null) return "Scriptul nu a raportat un manifest, deci nu există o listă de fișiere pentru această rulare. Vedeți jurnalul de mai jos.";
            try
            {
                var manifest = Path.GetFullPath(line[(line.IndexOf(ManifestMarker, StringComparison.Ordinal) + ManifestMarker.Length)..].Trim());
                var chosen = Path.TrimEndingDirectorySeparator(Path.GetFullPath(outputDir)) + Path.DirectorySeparatorChar;
                if (!manifest.StartsWith(chosen, StringComparison.OrdinalIgnoreCase)) return "Manifestul raportat nu este în folderul ales; nu a fost citit.";
                var folder = Path.GetDirectoryName(manifest)!;
                var rows = CsvReader.ReadDicts(manifest).ToList();
                string Value(Dictionary<string, string> r, string key) => r.TryGetValue(key, out var v) ? v : "";
                int Count(string status) => rows.Count(r => Value(r, "Status") == status);
                var text = new StringBuilder();
                text.AppendLine($"Folderul colectării: {folder}");
                text.AppendLine($"Secțiuni reușite: {Count("OK")}; cu eroare: {Count("ERROR")}; indisponibile pe acest sistem: {Count("UNAVAILABLE")}.");
                foreach (var r in rows)
                {
                    var section = Value(r, "Section");
                    var file = Path.GetFileName(Value(r, "File"));
                    switch (Value(r, "Status"))
                    {
                        case "ERROR": text.AppendLine($"EROARE · {section}: {Value(r, "Detail")}"); break;
                        case "UNAVAILABLE": text.AppendLine($"INDISPONIBIL · {section}: {Value(r, "Detail")}"); break;
                        default:
                            if (file.Length == 0) { text.AppendLine($"{section}: fără fișier"); break; }
                            var path = new FileInfo(Path.Combine(folder, file));
                            var size = path.Exists ? path.Length.ToString("N0", CultureInfo.GetCultureInfo("ro-RO")) + " octeți" : "fișierul lipsește";
                            var sha = Value(r, "SHA256") is { Length: 64 } h ? h : "necalculată";
                            text.AppendLine($"{section}: {file} · {size} · SHA-256 {sha}");
                            break;
                    }
                }
                text.AppendLine($"Lista completă: {Path.GetFileName(manifest)}");
                text.Append("Amprentele SHA-256 sunt cele calculate de scriptul de colectare; aplicația nu le-a recalculat.");
                return text.ToString();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return $"Manifestul colectării nu a putut fi citit: {LogAnalyzer.Dfir.Language.ErrorText.Of(ex)}";
            }
        }
    }
}
