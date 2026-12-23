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
        public string GenerateCsvReport(AdAuditSummary summary, IEnumerable<KerberosAdFinding> findings, IEnumerable<UbaAnomalyItem> ubaAnomalies,
            StandaloneSamSummary? samSummary = null, IEnumerable<StandaloneSamFinding>? samFindings = null, AdReportScope? scope = null)
        {
            var read = scope ?? AdReportScope.CountOnly(summary.TotalAdEventsAnalyzed);
            var kerberos = findings?.ToList() ?? new List<KerberosAdFinding>();
            var logons = ubaAnomalies?.ToList() ?? new List<UbaAnomalyItem>();
            var local = samFindings?.ToList() ?? new List<StandaloneSamFinding>();
            string Count(int n, AdReportScope.Source from = AdReportScope.Source.Security) => read.Evaluated(n, from) ? n.ToString() : "neevaluat";
            string Nothing(string what) => read.SecurityLoaded ? $"Regulile aplicației nu au găsit {what} în evenimentele citite. Aceasta nu dovedește că nu a existat un atac." : AdReportScope.NotLoaded;

            var sb = new StringBuilder();
            sb.AppendLine("=== RAPORT DE AUDIT ACTIVE DIRECTORY ===");
            sb.AppendLine($"Data generării,{EventTimeText.Utc(DateTime.UtcNow)}");
            foreach (var line in read.Lines()) sb.AppendLine($"\"{Escape(line)}\"");
            sb.AppendLine($"Evenimente AD Totale,{summary.TotalAdEventsAnalyzed}");
            sb.AppendLine($"Conturi Create,{Count(summary.UserAccountsCreated)}");
            sb.AppendLine($"Conturi Modificate,{Count(summary.UserAccountsModified)}");
            sb.AppendLine($"Conturi șterse,{Count(summary.UserAccountsDeleted)}");
            sb.AppendLine($"Resetări de parole,{Count(summary.PasswordResets)}");
            sb.AppendLine($"Blocări de conturi,{Count(summary.AccountLockouts)}");
            sb.AppendLine($"Adăugări în grupurile de administratori ai domeniului,{Count(summary.PrivilegedGroupChanges)}");
            sb.AppendLine($"Modificări de politici (GPO),{Count(summary.GpoPolicyChanges)}");
            sb.AppendLine($"Indicii Kerberos/AD,{Count(summary.KerberosAttacksDetected, AdReportScope.Source.Kerberos)}");
            if (samSummary is not null)
            {
                sb.AppendLine($"Conturi locale create,{Count(samSummary.LocalAccountsCreated)}");
                sb.AppendLine($"Conturi locale șterse,{Count(samSummary.LocalAccountsDeleted)}");
                sb.AppendLine($"Modificări ale grupului local Administrators,{Count(samSummary.LocalAdminGroupModifications)}");
                sb.AppendLine($"Modificări ale politicii de audit și ștergeri de jurnal,{Count(samSummary.AuditPolicyTamperingCount)}");
                sb.AppendLine($"Dispozitive de stocare USB văzute în evenimente,{Count(samSummary.UsbStorageEventsCount, AdReportScope.Source.Devices)}");
                sb.AppendLine($"Atribuiri de privilegii sensibile,{Count(samSummary.HighPrivilegeAssignmentsCount)}");
            }
            sb.AppendLine();

            sb.AppendLine("=== INDICII ACTIVE DIRECTORY ȘI KERBEROS ===");
            if (read is { SecurityLoaded: true, KerberosLoaded: false }) sb.AppendLine($"\"{Escape(AdReportScope.NoKerberos)}\"");
            sb.AppendLine("Categorie,Tip Atac,Severitate,Cont țintă,MITRE ID,Sursă IP,Sumar Analiza,Recomandare Containment,Data evenimentului (UTC)");
            foreach (var f in kerberos)
                sb.AppendLine($"\"{Escape(f.Category)}\",\"{Escape(f.AttackType)}\",\"{ExportText.Severity(f.Severity)}\",\"{Escape(f.TargetAccount)}\",\"{f.MitreTechniqueId}\",\"{Escape(f.ClientIp)}\",\"{Escape(f.Description)}\",\"{Escape(f.ContainmentActionRo)}\",\"{EventTimeText.Utc(f.DetectedAt)}\"");
            if (kerberos.Count == 0) sb.AppendLine($"\"{Escape(Nothing("indicii"))}\"");
            sb.AppendLine();

            sb.AppendLine("=== CONECTĂRI DE VERIFICAT ===");
            sb.AppendLine("Utilizator,Tip,Severitate,Stație,Descriere,Data evenimentului (UTC)");
            foreach (var u in logons)
                sb.AppendLine($"\"{Escape(u.Username)}\",\"{Escape(u.AnomalyType)}\",\"{ExportText.Severity(u.Severity)}\",\"{Escape(u.Workstation)}\",\"{Escape(u.Description)}\",\"{EventTimeText.Utc(u.Timestamp)}\"");
            if (logons.Count == 0) sb.AppendLine($"\"{Escape(read.LogonsNotEvaluated is { Length: > 0 } notRead ? notRead : Nothing("conectări de semnalat"))}\"");

            if (samFindings is not null)
            {
                sb.AppendLine();
                sb.AppendLine("=== CONTURI LOCALE, POLITICA DE AUDIT ȘI USB ===");
                sb.AppendLine("Categorie,Tip,Severitate,Cont sau resursă,MITRE ID,Descriere,Recomandare,Data evenimentului (UTC)");
                foreach (var f in local)
                    sb.AppendLine($"\"{Escape(f.Category)}\",\"{Escape(f.FindingType)}\",\"{ExportText.Severity(f.Severity)}\",\"{Escape(f.TargetAccountOrResource)}\",\"{f.MitreTechniqueId}\",\"{Escape(f.Description)}\",\"{Escape(f.RemediationActionRo)}\",\"{EventTimeText.Utc(f.Timestamp)}\"");
                if (local.Count == 0) sb.AppendLine($"\"{Escape(Nothing("constatări"))}\"");
            }

            return sb.ToString();
        }

        private static string Escape(string input)
        {
            // Content of an always-quoted cell: line breaks flattened, hidden characters removed and marked, formulas neutralised (independent review #4).
            if (string.IsNullOrEmpty(input)) return string.Empty;
            var flat = input.Replace("\r", " ").Replace("\n", " ");
            // a spreadsheet set to „;” splits inside the quoted cell: a formula after „;” or a tab is neutralised too
            flat = System.Text.RegularExpressions.Regex.Replace(flat, "([;\t] *)(?=[=+\\-@])", "$1'");
            return LogAnalyzer.Dfir.IO.CsvWriter.NeutraliseFormula(LogAnalyzer.Dfir.Language.ReportText.Clean(flat)).Replace("\"", "\"\"");
        }
    }
}
