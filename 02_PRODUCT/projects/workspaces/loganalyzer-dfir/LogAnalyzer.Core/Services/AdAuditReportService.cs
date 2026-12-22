using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    public class AdAuditReportService
    {
        public string GenerateCsvReport(AdAuditSummary summary, IEnumerable<KerberosAdFinding> findings, IEnumerable<UbaAnomalyItem> ubaAnomalies)
        {
            var sb = new StringBuilder();
            sb.AppendLine("=== RAPORT DE AUDIT ACTIVE DIRECTORY ===");
            sb.AppendLine($"Data generării,{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss} UTC");
            sb.AppendLine($"Evenimente AD Totale,{summary.TotalAdEventsAnalyzed}");
            sb.AppendLine($"Conturi Create,{summary.UserAccountsCreated}");
            sb.AppendLine($"Conturi Modificate,{summary.UserAccountsModified}");
            sb.AppendLine($"Conturi șterse,{summary.UserAccountsDeleted}");
            sb.AppendLine($"Resetări de parole,{summary.PasswordResets}");
            sb.AppendLine($"Blocări de conturi,{summary.AccountLockouts}");
            sb.AppendLine($"Modificări grupuri privilegiate,{summary.PrivilegedGroupChanges}");
            sb.AppendLine($"Modificări de politici (GPO),{summary.GpoPolicyChanges}");
            sb.AppendLine($"Indicii Kerberos/AD,{summary.KerberosAttacksDetected}");
            sb.AppendLine();

            sb.AppendLine("=== INDICII ACTIVE DIRECTORY ȘI KERBEROS ===");
            sb.AppendLine("Categorie,Tip Atac,Severitate,Cont țintă,MITRE ID,Sursă IP,Sumar Analiza,Recomandare Containment,Data evenimentului");

            if (findings != null)
            {
                foreach (var f in findings)
                {
                    sb.AppendLine($"\"{Escape(f.Category)}\",\"{Escape(f.AttackType)}\",\"{f.Severity}\",\"{Escape(f.TargetAccount)}\",\"{f.MitreTechniqueId}\",\"{Escape(f.ClientIp)}\",\"{Escape(f.Description)}\",\"{Escape(f.ContainmentActionRo)}\",\"{f.DetectedAt:yyyy-MM-dd HH:mm:ss}\"");
                }
            }
            sb.AppendLine();

            sb.AppendLine("=== CONECTĂRI DE VERIFICAT ===");
            sb.AppendLine("Utilizator,Tip,Severitate,Stație,Descriere,Data evenimentului");

            if (ubaAnomalies != null)
            {
                foreach (var u in ubaAnomalies)
                {
                    sb.AppendLine($"\"{Escape(u.Username)}\",\"{Escape(u.AnomalyType)}\",\"{u.Severity}\",\"{Escape(u.Workstation)}\",\"{Escape(u.Description)}\",\"{EventTimeText.Utc(u.Timestamp)}\"");
                }
            }

            return sb.ToString();
        }

        private static string Escape(string input)
        {
            // Content of an always-quoted cell: line breaks flattened, hidden characters removed and marked, formulas neutralised (independent review #4).
            if (string.IsNullOrEmpty(input)) return string.Empty;
            var flat = input.Replace("\r", " ").Replace("\n", " ");
            return LogAnalyzer.Dfir.IO.CsvWriter.NeutraliseFormula(LogAnalyzer.Dfir.Language.ReportText.Clean(flat)).Replace("\"", "\"\"");
        }
    }
}
