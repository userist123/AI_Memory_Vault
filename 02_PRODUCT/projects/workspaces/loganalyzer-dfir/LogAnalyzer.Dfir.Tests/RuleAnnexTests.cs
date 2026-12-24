using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Detection;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The customer's annex of detection rules (docs/utilizare/ANEXA_REGULI_DE_DETECTIE.md) is generated from the shipped rule files, so the paper never
/// promises a rule the product does not have. Regenerate with LA_UPDATE_DOCS=1.
/// </summary>
public class RuleAnnexTests
{
    private static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "LogAnalyzer.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("LogAnalyzer.slnx");
    }

    private static string Level(string level) => level switch { "critical" => "critic", "high" => "ridicat", "medium" => "mediu", "low" => "scăzut", _ => level };

    private static string Log(string service, string id) => (service, id) switch
    {
        ("security", "4688") => "Security 4688 (auditul creării proceselor; pentru textul comenzii, și auditul liniei de comandă)",
        ("sysmon", _) => $"Sysmon {id} (numai unde Sysmon este instalat)",
        ("powershell", _) => $"PowerShell {id} (Script Block Logging)",
        ("system", _) => $"System {id}",
        ("windefend", _) => $"Microsoft Defender {id}",
        _ => throw new InvalidOperationException($"jurnal fără text în anexă: {service} {id}"),
    };

    private static string Honest(string joined) => joined.Replace(".; ", "; ");

    internal static string Generate(string rules)
    {
        var sigma = new List<(string Title, string Text)>();
        foreach (var file in Directory.GetFiles(Path.Combine(rules, "sigma"), "*.yml").Order(StringComparer.Ordinal))
        {
            var yaml = File.ReadAllText(file).ReplaceLineEndings("\n");
            var loaded = SigmaLite.Load((Path.GetFileName(file), yaml)).Rules;
            var first = loaded[0];
            var title = Regex.Replace(first.Title, @" \((?:Security|Sysmon|PowerShell|System) \d+\)$", "");
            var looksFor = Regex.Replace(first.Description.Split(" Sursa este ")[0], "^Ce s-a văzut: (.)", m => m.Groups[1].Value.ToUpperInvariant());
            var logs = new List<string>();
            foreach (var doc in Regex.Split(yaml, @"^---$", RegexOptions.Multiline))
            {
                var service = Regex.Match(doc, @"^\s+service: (\w+)", RegexOptions.Multiline).Groups[1].Value;
                var ids = Regex.Match(doc, @"EventID:((?: '\d+')|(?:\n\s+- '\d+')+)").Groups[1].Value;
                logs.AddRange(Regex.Matches(ids, @"\d+").Select(m => Log(service, m.Value)));
            }
            var technique = string.Join(", ", first.Tags.Where(t => t.StartsWith("attack.", StringComparison.Ordinal)).Select(t => t[7..].ToUpperInvariant()));
            var s = new StringBuilder();
            s.AppendLine($"### {title}");
            s.AppendLine();
            s.AppendLine($"- **Ce caută:** {looksFor}");
            s.AppendLine($"- **Jurnal necesar:** {string.Join("; ", logs.Distinct())}");
            s.AppendLine($"- **Tehnica MITRE ATT&CK:** {(technique.Length > 0 ? technique : "fără număr (catalogul aplicației nu are încă tehnica potrivită)")}");
            s.AppendLine($"- **Nivel:** {Level(first.Level)}");
            s.AppendLine($"- **Cauze legitime cunoscute:** {Honest(first.OwnFalsePositives)}");
            s.AppendLine($"- **Starea regulii:** {(RuleStatus.IsMature(first.Status) ? "stabilă" : "experimentală (încercată numai pe date de probă; cel mult încredere medie)")}");
            s.AppendLine($"- **Fișierul regulii:** `sigma/{Path.GetFileName(file)}`");
            sigma.Add((title, s.ToString()));
        }

        var annex = new StringBuilder();
        annex.AppendLine("# Anexă: regulile de detecție livrate cu aplicația");
        annex.AppendLine();
        annex.AppendLine("> Lista de mai jos este generată din regulile livrate cu această versiune.");
        annex.AppendLine();
        // For developers only: the converter of the package drops HTML comments.
        annex.AppendLine("<!-- Nu se editează de mână: se schimbă regula și se regenerează (`LA_UPDATE_DOCS=1 dotnet test --filter RuleAnnexTests`). -->");
        annex.AppendLine();
        annex.AppendLine("## Cum se citesc rezultatele");
        annex.AppendLine();
        annex.AppendLine("- O potrivire arată că un eveniment sau un fișier îndeplinește criteriile regulii. **Nu dovedește** intenția, reușita operației sau compromiterea stației.");
        annex.AppendLine("- Lipsa potrivirilor nu dovedește că stația este curată: dacă jurnalul cerut nu există sau nu este activat, regula nu are ce citi. Un program redenumit sau o comandă scrisă altfel pot scăpa.");
        annex.AppendLine("- Potrivirile de nivel ridicat apar în raport și la „Ce trebuie explicat sau îndreptat”.");
        annex.AppendLine("- Nivelul spune cât de grav ar fi lucrul căutat; încrederea spune cât de mult se poate conta pe regulă. O regulă a cărei stare (câmpul `status`) nu este `stable` sau `test` dă cel mult încredere medie, și raportul spune acest lucru la fiecare potrivire. La fel pentru o regulă proprie care nu declară nicio stare.");
        annex.AppendLine("- **Regulile adăugate la 2026-12-22 (starea „experimental”) au fost testate numai pe evenimente și fișiere sintetice, construite pentru test.** Nu au fost rulate pe un incident real.");
        annex.AppendLine("  Cele trei reguli mai vechi (Defender 1116/1117, serviciu instalat dintr-un folder de utilizator, proiect MSBuild) au validarea descrisă în documentația tehnică de detecție.");
        annex.AppendLine("- Recunoașterea în serie (mai multe comenzi diferite de descoperire), dezactivarea AMSI în scripturi și ștergerea copiilor de umbră sunt acoperite de regulile investigației complete, nu de fișierele de mai jos.");
        annex.AppendLine();
        annex.AppendLine("## Reguli pentru jurnale (Sigma)");
        annex.AppendLine();
        foreach (var (_, text) in sigma.OrderBy(x => x.Title, StringComparer.Ordinal)) annex.AppendLine(text);
        annex.AppendLine("## Reguli pentru fișiere (YARA)");
        annex.AppendLine();
        annex.AppendLine("Se aplică numai fișierelor aduse ca probe fără un cititor dedicat, de cel mult 256 MB.");
        annex.AppendLine();
        foreach (var file in Directory.GetFiles(Path.Combine(rules, "yara"), "*.yar").Order(StringComparer.Ordinal))
            foreach (var r in YaraLite.Parse(File.ReadAllText(file), file).Rules)
            {
                annex.AppendLine($"### {r.Identity.Title}");
                annex.AppendLine();
                annex.AppendLine($"- **Ce caută:** {r.Meta["about"]}");
                annex.AppendLine("- **Jurnal necesar:** niciunul; se citește conținutul fișierului");
                annex.AppendLine($"- **Tehnica MITRE ATT&CK:** {r.Identity.MitreTechniqueId}");
                annex.AppendLine($"- **Nivel:** {Level(r.Identity.Level)}");
                annex.AppendLine($"- **Cauze legitime cunoscute:** {r.Meta["falsepositives"]}");
                annex.AppendLine($"- **Starea regulii:** {(RuleStatus.IsMature(r.Meta.GetValueOrDefault("status", "")) ? "încercată pe date reale" : "experimentală (încercată numai pe date de probă; cel mult încredere medie)")}");
                annex.AppendLine($"- **Fișierul regulii:** `yara/{Path.GetFileName(file)}`, regula `{r.Name}`");
                annex.AppendLine();
            }
        return annex.ToString().ReplaceLineEndings("\n");
    }

    [Fact]
    public void The_annex_is_what_the_shipped_rule_files_say()
    {
        var path = Path.Combine(Root(), "docs", "utilizare", "ANEXA_REGULI_DE_DETECTIE.md");
        var expected = Generate(Path.Combine(AppContext.BaseDirectory, "Rules"));
        if (Environment.GetEnvironmentVariable("LA_UPDATE_DOCS") == "1") File.WriteAllText(path, expected, new UTF8Encoding(false));
        Assert.True(File.Exists(path), "annex missing: run with LA_UPDATE_DOCS=1");
        Assert.True(File.ReadAllText(path).ReplaceLineEndings("\n") == expected, "the annex is out of date: run with LA_UPDATE_DOCS=1");
        // every rule of the product is in it
        foreach (var r in DetectionEngine.Load(Path.Combine(AppContext.BaseDirectory, "Rules")).Rules)
            Assert.Contains(Path.GetFileName(r.Source)!, expected);
    }
}
