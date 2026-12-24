using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;

namespace LogAnalyzer.UI.ViewModels
{
    /// <summary>„Colectare de pe altă stație (cu un suport)” (tester T6-8): the whole way, in numbered steps that stay on the page until the evidence is imported.</summary>
    public partial class InvestigationViewModel
    {
        [ObservableProperty, NotifyPropertyChangedFor(nameof(HasRemoteSteps))] private string _remoteSteps = "";
        public bool HasRemoteSteps => RemoteSteps.Length > 0;
        /// <summary>The station of the package whose steps are shown ("" when none).</summary>
        private string _remotePackageHost = "";

        /// <summary>The steps after the package was written at <paramref name="scriptPath"/>.</summary>
        internal static string RemotePackageSteps(string scriptPath, string host, IReadOnlyList<string> scopeSystems)
        {
            var script = Path.GetFileName(scriptPath);
            var folder = Path.GetDirectoryName(scriptPath) ?? "";
            var name = Path.GetFileName(folder);
            var onStick = name.Length == 0 ? script : Path.Combine(name, script);
            var other = scopeSystems.Count == 0 || scopeSystems.Contains(host, StringComparer.OrdinalIgnoreCase) ? "" :
                $"Scopul cazului acestei stații numește „{string.Join("; ", scopeSystems)}”; pachetul este pentru {host}: autorizarea lui o consemnează separat, cu justificarea, iar scopul stației nu se schimbă.{Environment.NewLine}";
            string[] steps =
            [
                name.Length == 0 ? $"Fișierul „{script}” este salvat în „{folder}”. Copiați-l pe un stick, dacă nu este deja pe el." : $"Copiați pe un stick tot folderul „{folder}” (în el este fișierul „{script}”).",
                $"Duceți stickul la stația {host}. Acolo deschideți meniul Start, scrieți „PowerShell”, apăsați clic dreapta pe „Windows PowerShell” și alegeți „Executare ca administrator”.",
                $"Scrieți comanda de mai jos, punând în loc de E: litera pe care o are stickul pe stația aceea, apoi apăsați Enter:{Environment.NewLine}powershell.exe -ExecutionPolicy RemoteSigned -File \"E:\\{onStick.Replace('/', '\\')}\"{Environment.NewLine}" +
                "(„-ExecutionPolicy RemoteSigned” este nevoie pentru că Windows refuză de obicei scripturile; lasă să pornească un script de pe stick, nu și unul descărcat din Internet, se aplică numai acestei porniri și nu schimbă setările stației.)",
                $"Așteptați să se termine. Lângă script, pe stick, apare folderul „LA_{host}_” urmat de data și ora (UTC).",
                "Aduceți stickul înapoi, apăsați aici „Verifică și importă pachetul…” și alegeți chiar folderul „LA_" + host + "_…” (cel care are în el fișierul manifest.json).",
            ];
            return other + string.Join(Environment.NewLine, steps.Select((s, i) => $"{i + 1}. {s}"));
        }

        /// <summary>Said when the chosen folder is not a package (no manifest.json directly in it): which folder is expected.</summary>
        internal static string? WrongPackageFolder(string chosen, string host)
        {
            if (File.Exists(Path.Combine(chosen, "manifest.json"))) return null;
            var pattern = host.Length == 0 ? "LA_*" : "LA_" + host + "_*";
            var inside = Directory.Exists(chosen)
                ? Directory.EnumerateDirectories(chosen, pattern, new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive })
                    .Where(d => File.Exists(Path.Combine(d, "manifest.json"))).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList()
                : [];
            var expected = host.Length == 0 ? "LA_<stație>_<data și ora>" : $"LA_{host}_<data și ora>";
            return $"Pachetul NU a fost importat: folderul ales nu are în el manifest.json. Alegeți folderul „{expected}”, creat de script lângă el." +
                   (inside.Count > 0 ? " În folderul ales există: " + string.Join(", ", inside) + " – alegeți unul dintre ele." : " Dacă nu există, scriptul nu a ajuns la capăt pe stația aceea.");
        }
    }
}
