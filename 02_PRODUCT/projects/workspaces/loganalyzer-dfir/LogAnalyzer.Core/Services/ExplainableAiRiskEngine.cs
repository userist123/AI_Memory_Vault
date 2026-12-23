using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Analysis;

namespace LogAnalyzer.Core.Services
{
    public class ExplainableRiskFactor
    {
        public string Category { get; set; } = string.Empty; // ex: "Execuție Obfuscată", "Persistență", "Credential Access", "Anti-Forensics"
        public string Description { get; set; } = string.Empty;
        public int WeightPoints { get; set; } // puncte de impact (ex: +25)
        public string EvidenceSource { get; set; } = string.Empty; // ex: "EID 4688", "Prefetch", "Registry Run"
        public string MitreTechniqueId { get; set; } = string.Empty;
        public string LegalJustification { get; set; } = string.Empty;
    }

    public class ExplainableRiskAssessment
    {
        public int TotalScore { get; set; } // 0 - 100
        public string Level { get; set; } = "Scăzut";
        public string LevelColor { get; set; } = "#2E6638" /* Registru theme token Success */;
        public List<ExplainableRiskFactor> Factors { get; set; } = new();
        public string MathematicalFormula { get; set; } = string.Empty;
        public string ExecutiveSummaryRo { get; set; } = string.Empty;
    }

    public class ExplainableAiRiskEngine
    {
        public ExplainableRiskAssessment Evaluate(
            IEnumerable<DetectedIssue> issues, 
            int highEntropyCount, 
            int masqueradingCount, 
            int offHoursCount, 
            int yaraMatchesCount,
            WorkingHours? workingHours = null)
        {
            var assessment = new ExplainableRiskAssessment();
            var factorList = new List<ExplainableRiskFactor>();
            int rawScore = 5; // Baseline de siguranță

            // 1. Evaluare Euristică: Entropie Shannon mare
            if (highEntropyCount > 0)
            {
                int points = Math.Min(30, highEntropyCount * 10);
                rawScore += points;
                factorList.Add(new ExplainableRiskFactor
                {
                    Category = "Execuție Obfuscată (Entropie Shannon)",
                    Description = $"{LogAnalyzer.Dfir.Language.RoText.Count(highEntropyCount, "comandă sau script", "comenzi sau scripturi")} cu entropie H > 4,8 (poate fi conținut codificat sau comprimat).",
                    WeightPoints = points,
                    EvidenceSource = "Jurnale EVTX (EID 4688 / EID 4104)",
                    MitreTechniqueId = "T1027",
                    LegalJustification = "Indiciu de verificat: și scripturile legitime pot avea entropie mare."
                });
            }

            // 2. Evaluare Euristică: Process Masquerading
            if (masqueradingCount > 0)
            {
                int points = Math.Min(25, masqueradingCount * 12);
                rawScore += points;
                factorList.Add(new ExplainableRiskFactor
                {
                    Category = "Camuflare Procese (Process Masquerading)",
                    Description = $"{masqueradingCount} alerte de proces cu nume de binar de sistem într-un loc neobișnuit.",
                    WeightPoints = points,
                    EvidenceSource = "Process Tree & EVTX",
                    MitreTechniqueId = "T1036.003",
                    LegalJustification = "Indiciu de verificat: calea și semnătura fișierului spun dacă programul este cel legitim."
                });
            }

            // 3. Logări în afara orelor: doar context, 0 puncte. Fără program de lucru definit nu se poate spune că ar fi o abatere;
            //    chiar și cu program definit, rezultatul este o comparație cu profilul, nu o penalizare automată.
            if (offHoursCount > 0)
            {
                factorList.Add(new ExplainableRiskFactor
                {
                    Category = "Context Temporal (Logon Off-Hours)",
                    Description = workingHours is null
                        ? $"{offHoursCount} autentificări interactive/RDP în intervalul nocturn 01:00 - 05:00; neevaluat: programul de lucru nu este definit."
                        : $"{offHoursCount} autentificări interactive/RDP în afara programului de lucru al profilului ({workingHours.Describe()}); comparație cu profilul, nu adaugă puncte.",
                    WeightPoints = 0,
                    EvidenceSource = "EVTX Security (EID 4624 / EID 4625)",
                    MitreTechniqueId = "T1078",
                    LegalJustification = "Ora unei autentificări nu dovedește o abatere (ture, gardă, mentenanță); se interpretează doar față de profilul de procedură al organizației."
                });
            }

            // 4. Semnături YARA / Malware Patterns
            if (yaraMatchesCount > 0)
            {
                int points = Math.Min(35, yaraMatchesCount * 15);
                rawScore += points;
                factorList.Add(new ExplainableRiskFactor
                {
                    Category = "Potriviri de reguli YARA",
                    Description = $"{yaraMatchesCount} potriviri cu reguli de tip YARA; numele regulii este în alertă.",
                    WeightPoints = points,
                    EvidenceSource = "Memorie / Scripturi / Evenimente",
                    MitreTechniqueId = "T1003 / T1505.003",
                    LegalJustification = "O regulă s-a potrivit; aceasta nu dovedește că instrumentul a rulat."
                });
            }

            // 5. Alerte Sigma & Probleme Detectate
            if (issues != null)
            {
                var real = issues.Where(i => !i.IsTestAlert).OrderByDescending(i => i.Severity == "Critical" ? 2 : i.Severity == "High" ? 1 : 0).ToList();
                foreach (var issue in real.Take(5))
                {
                    int p = issue.Severity == "Critical" ? 15 : issue.Severity == "High" ? 10 : 5;
                    rawScore += p;
                    factorList.Add(new ExplainableRiskFactor
                    {
                        Category = "Alertă",
                        Description = issue.Title,
                        WeightPoints = p,
                        EvidenceSource = !string.IsNullOrWhiteSpace(issue.MitreTacticName) ? issue.MitreTacticName : "alertă a aplicației",
                        MitreTechniqueId = issue.MitreTechniqueId ?? "",
                        LegalJustification = issue.Explanation
                    });
                }
                if (real.Count > 5)
                    factorList.Add(new ExplainableRiskFactor
                    {
                        Category = "Alerte neincluse",
                        Description = $"Încă {real.Count - 5} alerte nu intră în scor: se numără cele mai grave 5.",
                        WeightPoints = 0,
                        EvidenceSource = "lista alertelor",
                    });
            }

            assessment.TotalScore = Math.Min(99, rawScore);
            assessment.Factors = factorList;
            assessment.MathematicalFormula = $"Scor Risc = Min(99, Baseline(5) + ∑ Factori Ponderați ({rawScore - 5})) = {assessment.TotalScore}/100";

            if (assessment.TotalScore >= 75)
            {
                assessment.Level = "CRITIC (scor euristic)";
                assessment.LevelColor = "#A3201C" /* Registru theme token Critical */;
                assessment.ExecutiveSummaryRo = $"Scor euristic {assessment.TotalScore}/100 din puncte fixe. Nu este o probabilitate și nu dovedește un incident: verificați factorii din tabel.";
            }
            else if (assessment.TotalScore >= 40)
            {
                assessment.Level = "MODERAT / RIDICAT";
                assessment.LevelColor = "#A84B0C" /* Registru theme token High */;
                assessment.ExecutiveSummaryRo = $"Scor euristic {assessment.TotalScore}/100: există indicii de verificat. Nu este o probabilitate.";
            }
            else
            {
                assessment.Level = "SCĂZUT (scor euristic)";
                assessment.LevelColor = "#2E6638" /* Registru theme token Success */;
                assessment.ExecutiveSummaryRo = $"Scor euristic {assessment.TotalScore}/100: regulile aplicației au găsit puține indicii. Aceasta nu dovedește că sistemul este curat.";
            }

            return assessment;
        }
    }
}
