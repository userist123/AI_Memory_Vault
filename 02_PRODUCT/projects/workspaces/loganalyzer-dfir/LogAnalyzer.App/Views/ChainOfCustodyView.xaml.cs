using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Data;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.Views
{
    public partial class ChainOfCustodyView : UserControl
    {
        public ChainOfCustodyView()
        {
            InitializeComponent();
        }
    }

    /// <summary>
    /// The names the program writes in the custody log (its parts, its own files), said in words on the page. Only the page changes:
    /// the log and its hash chain keep what was written, and the cell's tooltip shows it.
    /// </summary>
    public sealed class CustodyWords : IValueConverter
    {
        public static CustodyWords Instance { get; } = new();

        /// <summary>Files of the case by their whole path in it, so that no folder is left in front of the words; then what stands inside a longer text.</summary>
        private static readonly (string Written, string Said)[] Names =
        [
            ("Exports/vault_proposals.jsonl", "rezultatele pregătite pentru o bază de cunoștințe"),
            ("Exports/vault_refused.json", "rezultatele care nu pot intra în baza de cunoștințe, cu motivul"),
            ("vault_proposals.jsonl", "rezultatele pregătite pentru o bază de cunoștințe"),
            ("vault_refused.json", "rezultatele care nu pot intra în baza de cunoștințe, cu motivul"),
            ("Analysis/schema_manifest.json", "lista versiunilor de format"),
            ("schema_manifest.json", "lista versiunilor de format"),
            ("Analysis/dependencies.json", "legăturile dintre constatări și probe"),
            ("depends=", "depinde de probele: "),
            ("SQLite Event Store", "evenimentele încărcate în această sesiune"),
        ];

        /// <summary>A change of state is written „ACQUIRED->VERIFIED”; the last one also with who approved it and why.</summary>
        private static readonly Regex StateChange = new("(ACQUIRED|VERIFIED|IN_ANALYSIS|ARCHIVED)->(VERIFIED|IN_ANALYSIS|ARCHIVED|DISPOSED)(?: approvers=(.*?);(.*?) reason=)?", RegexOptions.CultureInvariant);
        private static string State(string code) => code switch
        {
            "ACQUIRED" => "colectată", "VERIFIED" => "verificată", "IN_ANALYSIS" => "în analiză", "ARCHIVED" => "arhivată", _ => "scoasă din uz",
        };

        /// <summary>The parts of the program that write in the chain. The collectors and the parsers have their names in <see cref="SourceNames"/>.</summary>
        internal static readonly IReadOnlyDictionary<string, string> Parts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["InvestigationPipeline"] = "analiza cazului",
            ["Import"] = "aducerea fișierelor în caz",
            ["LogAnalyzer remote package"] = "colectarea de la distanță",
            ["RegfLogReplay"] = "refacerea registrului din jurnalele lui",
            ["Volatility3"] = "Volatility 3 (analiza memoriei)",
            ["StationFactCollector"] = "controlul stației",
            ["ControlReportPdf"] = "raportul controlului (PDF)",
            ["DomainInvestigationViewModel"] = "pagina „Investigație domeniu și e-mail”",
            ["AcquisitionRun"] = "evidența colectării",
            ["AnalysisRuns"] = "evidența analizelor făcute",
            ["DependencyIndex"] = "legăturile dintre constatări și probe",
            ["DetectionEngine"] = "regulile de detectare",
            ["HashSetMatcher"] = "compararea cu listele de amprente",
            ["PeTriage"] = "verificarea fișierelor executabile",
            ["EvidenceGraph"] = "harta legăturilor",
            ["NetworkHeuristics"] = "legăturile dintre rețea și programe",
            ["IdentityReconstruction"] = "conturile și sesiunile",
            ["IdentityGraph"] = "legăturile dintre sesiuni și programe",
            ["AntiForensics"] = "verificările de ascundere a urmelor",
            ["PolicyTimeline"] = "modificările politicilor în timp",
            ["RuleLab"] = "încercarea regulilor",
            ["VaultExport"] = "pregătirea rezultatelor pentru o bază de cunoștințe",
            ["ProcedureProfile"] = "profilul de proceduri al unității",
            ["MediaRegister"] = "registrul suporturilor",
            ["UsersRegister"] = "registrul utilizatorilor",
            ["LocalModel"] = "modelul AI local",
            ["AiClaimValidator"] = "verificarea răspunsurilor AI",
            ["LogAnalyzer.Verification"] = "verificarea independentă a constatărilor",
        };

        /// <summary>The instrument of a line, „name version”: the name in words, the version as it is. Never used on a path: a file may be named like a part of the program.</summary>
        public static string Tool(string written)
        {
            foreach (var (part, words) in Parts)
                if (written == part || written.StartsWith(part + " ", StringComparison.Ordinal)) return words + written[part.Length..];
            var space = written.IndexOf(' ');
            var id = space < 0 ? written : written[..space];
            return SourceNames.Knows(id) ? SourceNames.Of(id) + written[id.Length..] : written;
        }

        public static string Of(string written)
        {
            if (written == "CASE") return "tot cazul";
            foreach (var (name, said) in Names) written = written.Replace(name, said, StringComparison.Ordinal);
            return StateChange.Replace(written, m => $"din „{State(m.Groups[1].Value)}” în „{State(m.Groups[2].Value)}”" +
                (m.Groups[3].Success ? $"; au aprobat {m.Groups[3].Value} și {m.Groups[4].Value}; motivul: " : ""));
        }

        /// <summary>
        /// The action of a line in words: <see cref="CustodyOverview.ActionText"/> says the actions of the chain, the ones it has no words for are said here,
        /// with the two of the session ledger. An action the program does not write stays as it was written, never dropped.
        /// </summary>
        public static string Action(string shown) => shown switch
        {
            "derived" => "refăcută din altă probă",
            "RISK_EVALUATION_COMPLETED" => "analiza riscului terminată",
            "MEDIA_SANITIZED_CERT_PDF" => "raport de suprascriere salvat",
            _ => shown,
        };

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => (value as string ?? "") is var written && parameter is "action" ? Action(written) : parameter is "tool" ? Tool(written) : Of(written);
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
