using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    public class AdAuditHtmlReportService
    {
        public string GenerateHtmlReport(
            AdAuditSummary adSummary,
            StandaloneSamSummary samSummary,
            IEnumerable<KerberosAdFinding> findings,
            IEnumerable<StandaloneSamFinding> samFindings,
            IEnumerable<UbaAnomalyItem> ubaAnomalies,
            IEnumerable<ComplianceCheckResult> complianceResults,
            bool isAirGapped = true,
            AdReportScope? scope = null,
            AdReportHeader? header = null)
        {
            var read = scope ?? AdReportScope.CountOnly(adSummary.TotalAdEventsAnalyzed);
            string Card(int n, AdReportScope.Source from = AdReportScope.Source.Security) => read.Evaluated(n, from) ? n.ToString() : "neevaluat";
            string Nothing(string found) => read.SecurityLoaded ? found + " Aceasta nu dovedește că nu a existat un atac." : AdReportScope.NotLoaded;
            var kerberos = findings?.ToList() ?? new List<KerberosAdFinding>();
            var logons = ubaAnomalies?.ToList() ?? new List<UbaAnomalyItem>();
            var local = samFindings?.ToList() ?? new List<StandaloneSamFinding>();
            var sb = new StringBuilder();
            IReadOnlyList<T> Rows<T>(IReadOnlyList<T> rows, Func<T, string> severity, Func<T, DateTime> time)
            {
                var shown = ReportRows.Of(rows, severity, time, out var left);
                if (left.Length > 0) sb.AppendLine($"<p class=\"subtitle\">{HtmlText.Encode(left)}</p>");
                return shown;
            }
            sb.AppendLine("<!DOCTYPE html>");
            sb.AppendLine("<html lang=\"ro\">");
            sb.AppendLine("<head>");
            sb.AppendLine("<meta charset=\"utf-8\"/>");
            sb.AppendLine(HtmlText.CspMetaTag);
            sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1.0\"/>");
            
            string title = isAirGapped ? (header?.NetworkStation == true ? "Raport de securitate: conturi locale și USB" : "Raport de securitate al stației izolate") : "Raport de audit Active Directory";
            sb.AppendLine($"<title>{HtmlText.Encode(title)}</title>");
            sb.AppendLine("<style>");
            sb.AppendLine("body { font-family: -apple-system, BlinkMacSystemFont, 'Segoe UI', Roboto, Helvetica, Arial, sans-serif; background-color: #0A0E17; color: #E2E8F0; margin: 0; padding: 32px; line-height: 1.5; }");
            sb.AppendLine(".container { max-width: 1200px; margin: 0 auto; }");
            sb.AppendLine(".header { border-bottom: 2px solid #1E293B; padding-bottom: 20px; margin-bottom: 28px; display: flex; justify-content: space-between; align-items: flex-end; }");
            sb.AppendLine(".title { font-size: 24px; font-weight: 800; color: #38BDF8; margin: 0; }");
            sb.AppendLine(".subtitle { font-size: 13px; color: #94A3B8; margin-top: 6px; }");
            sb.AppendLine(".badge-mode { background: #1E293B; border: 1px solid #38BDF8; color: #38BDF8; padding: 4px 10px; border-radius: 4px; font-size: 11px; font-weight: 700; text-transform: uppercase; }");
            sb.AppendLine(".kpi-grid { display: grid; grid-template-columns: repeat(auto-fit, minmax(180px, 1fr)); gap: 14px; margin-bottom: 32px; }");
            sb.AppendLine(".card { background: #111827; border: 1px solid #1E293B; border-radius: 8px; padding: 16px; }");
            sb.AppendLine(".card-val { font-size: 26px; font-weight: 800; color: #F8FAFC; margin: 4px 0; }");
            sb.AppendLine(".card-lbl { font-size: 10.5px; text-transform: uppercase; font-weight: 700; color: #64748B; }");
            sb.AppendLine("h2 { font-size: 16px; font-weight: 700; border-left: 4px solid #38BDF8; padding-left: 10px; margin-top: 36px; margin-bottom: 14px; color: #F1F5F9; }");
            sb.AppendLine("table { width: 100%; border-collapse: collapse; margin-bottom: 24px; background: #0F172A; border: 1px solid #1E293B; border-radius: 6px; overflow: hidden; font-size: 12px; }");
            sb.AppendLine("th { background: #1E293B; color: #94A3B8; text-align: left; padding: 10px 12px; font-weight: 600; border-bottom: 1px solid #334155; }");
            sb.AppendLine("td { padding: 9px 12px; border-bottom: 1px solid rgba(148,163,184,0.08); color: #E2E8F0; vertical-align: top; }");
            sb.AppendLine(".badge-crit { background: rgba(239,68,68,0.2); color: #EF4444; padding: 2px 6px; border-radius: 4px; font-weight: 700; font-size: 11px; }");
            sb.AppendLine(".badge-warn { background: rgba(245,158,11,0.2); color: #F59E0B; padding: 2px 6px; border-radius: 4px; font-weight: 700; font-size: 11px; }");
            sb.AppendLine(".badge-na { background: rgba(148,163,184,0.2); color: #94A3B8; padding: 2px 6px; border-radius: 4px; font-weight: 700; font-size: 11px; }");
            sb.AppendLine(".badge-ok { background: rgba(16,185,129,0.2); color: #10B981; padding: 2px 6px; border-radius: 4px; font-weight: 700; font-size: 11px; }");
            sb.AppendLine(".empty-row { text-align: center; color: #64748B; font-style: italic; padding: 18px !important; }");
            sb.AppendLine(".footer { margin-top: 48px; border-top: 1px solid #1E293B; padding-top: 16px; font-size: 11px; color: #64748B; text-align: center; }");
            sb.AppendLine("</style>");
            sb.AppendLine("</head>");
            sb.AppendLine("<body>");
            sb.AppendLine("<div class=\"container\">");

            // Header
            sb.AppendLine("<div class=\"header\">");
            sb.AppendLine("<div>");
            sb.AppendLine($"<h1 class=\"title\">{(isAirGapped ? (header?.NetworkStation == true ? "CONTURI LOCALE ȘI USB" : "AUDITUL STAȚIEI IZOLATE: CONTURI LOCALE ȘI USB") : "AUDIT ACTIVE DIRECTORY")}</h1>");
            sb.AppendLine($"<div class=\"subtitle\">LogAnalyzer | Raport din evenimentele analizate</div>");
            if (!string.IsNullOrWhiteSpace(header?.Marking)) sb.AppendLine($"<div style=\"text-align:center;font-weight:bold;\">{HtmlText.Encode(header.Marking.Trim())}</div>");
            sb.AppendLine($"<div class=\"subtitle\">{HtmlText.Encode((header ?? new AdReportHeader("", "", "", "")).Line(DateTimeOffset.UtcNow))}</div>");
            sb.AppendLine("</div>");
            sb.AppendLine($"<div class=\"badge-mode\">{(isAirGapped && header?.NetworkStation != true ? "Stație izolată" : "Ediție de rețea")}</div>");
            sb.AppendLine("</div>");
            foreach (var line in read.Lines()) sb.AppendLine($"<p class=\"subtitle\">{HtmlText.Encode(line)}</p>");
            string Left(int n, AdReportScope.Source from = AdReportScope.Source.Security) => read.Evaluated(n, from) ? n.ToString() : "neevaluate";
            sb.AppendLine("<p class=\"subtitle\">" + HtmlText.Encode(isAirGapped
                ? $"Nu sunt incluse în acest raport: indiciile Kerberos/AD ({Left(kerberos.Count, AdReportScope.Source.Kerberos)}) și conectările de verificat ({Left(logons.Count, AdReportScope.Source.Logons)}); ele apar în exportul CSV."
                : $"Nu sunt incluse în acest raport: constatările despre conturile locale și USB ({Left(local.Count)}); ele apar în exportul CSV.") + "</p>");

            if (isAirGapped)
            {
                // KPI Ribbon Standalone
                sb.AppendLine("<div class=\"kpi-grid\">");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Evenimente citite</div><div class=\"card-val\">{HtmlText.Encode(adSummary.TotalAdEventsAnalyzed)}</div></div>");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Admini Locali SAM</div><div class=\"card-val\" style=\"color:#EF4444;\">{HtmlText.Encode(Card(samSummary.LocalAdminGroupModifications))}</div></div>");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Medii USB în evenimente</div><div class=\"card-val\" style=\"color:#F59E0B;\">{HtmlText.Encode(Card(samSummary.UsbStorageEventsCount, AdReportScope.Source.Devices))}</div></div>");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Alterări Politici Audit</div><div class=\"card-val\" style=\"color:#F59E0B;\">{HtmlText.Encode(Card(samSummary.AuditPolicyTamperingCount))}</div></div>");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Privilegii sensibile atribuite</div><div class=\"card-val\" style=\"color:#38BDF8;\">{HtmlText.Encode(Card(samSummary.HighPrivilegeAssignmentsCount))}</div></div>");
                sb.AppendLine("</div>");

                // 1. Standalone SAM Findings
                sb.AppendLine("<h2>1. Constatări privind conturile locale, politica de audit și USB</h2>");
                var sList = Rows(local, f => f.Severity, f => f.Timestamp);
                sb.AppendLine("<table>");
                sb.AppendLine("<tr><th style=\"width:180px;\">Categorie</th><th style=\"width:220px;\">Tip Detecție</th><th style=\"width:90px;\">Severitate</th><th style=\"width:200px;\">Resursă Țintă</th><th style=\"width:90px;\">MITRE</th><th>Descriere &amp; Acțiune Recomandată</th></tr>");
                if (sList.Count > 0)
                {
                    foreach (var sf in sList)
                    {
                        string badgeClass = sf.Severity == "Critical" || sf.Severity == "High" ? "badge-crit" : "badge-warn";
                        sb.AppendLine($"<tr><td>{HtmlText.Encode(sf.Category)}</td><td><strong>{HtmlText.Encode(sf.FindingType)}</strong></td><td><span class=\"{badgeClass}\">{HtmlText.Encode(ExportText.Severity(sf.Severity))}</span></td><td>{HtmlText.Encode(sf.TargetAccountOrResource)}</td><td>{HtmlText.Encode(sf.MitreTechniqueId)}</td><td>{HtmlText.Encode(sf.Description)}<br/>Ora evenimentului: {EventTimeText.Utc(sf.Timestamp)}<br/><span style=\"color:#38BDF8;\">Măsură: {HtmlText.Encode(sf.RemediationActionRo)}</span></td></tr>");
                    }
                }
                else
                {
                    sb.AppendLine($"<tr><td colspan=\"6\" class=\"empty-row\">{HtmlText.Encode(Nothing("Regulile aplicației nu au găsit constatări în evenimentele citite."))}</td></tr>");
                }
                sb.AppendLine("</table>");
            }
            else
            {
                // KPI Ribbon Network
                sb.AppendLine("<div class=\"kpi-grid\">");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Evenimente Active Directory</div><div class=\"card-val\">{HtmlText.Encode(adSummary.TotalAdEventsAnalyzed)}</div></div>");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Adăugări în grupurile de administratori ai domeniului</div><div class=\"card-val\" style=\"color:#EF4444;\">{HtmlText.Encode(Card(adSummary.PrivilegedGroupChanges))}</div></div>");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Indicii Kerberos / AD</div><div class=\"card-val\" style=\"color:#EF4444;\">{HtmlText.Encode(Card(adSummary.KerberosAttacksDetected, AdReportScope.Source.Kerberos))}</div></div>");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Modificări Politici GPO</div><div class=\"card-val\" style=\"color:#F59E0B;\">{HtmlText.Encode(Card(adSummary.GpoPolicyChanges))}</div></div>");
                sb.AppendLine($"<div class=\"card\"><div class=\"card-lbl\">Conectări de verificat</div><div class=\"card-val\" style=\"color:#38BDF8;\">{HtmlText.Encode(Card(logons.Count, AdReportScope.Source.Logons))}</div></div>");
                sb.AppendLine("</div>");

                // 1. AD Attack Findings
                sb.AppendLine("<h2>1. Indicii Active Directory și Kerberos</h2>");
                var adList = Rows(kerberos, f => f.Severity, f => f.Timestamp);
                sb.AppendLine("<table>");
                sb.AppendLine("<tr><th style=\"width:180px;\">Categorie</th><th style=\"width:200px;\">Tip Atac</th><th style=\"width:90px;\">Severitate</th><th style=\"width:160px;\">Cont Țintă</th><th style=\"width:90px;\">MITRE</th><th>Descriere &amp; Acțiune Recomandată</th></tr>");
                if (adList.Count > 0)
                {
                    foreach (var f in adList)
                    {
                        string badgeClass = f.Severity == "Critical" || f.Severity == "High" ? "badge-crit" : "badge-warn";
                        sb.AppendLine($"<tr><td>{HtmlText.Encode(f.Category)}</td><td><strong>{HtmlText.Encode(f.AttackType)}</strong></td><td><span class=\"{badgeClass}\">{HtmlText.Encode(ExportText.Severity(f.Severity))}</span></td><td>{HtmlText.Encode(f.TargetAccount)}</td><td>{HtmlText.Encode(f.MitreTechniqueId)}</td><td>{HtmlText.Encode(f.Description)}<br/>Ora evenimentului: {EventTimeText.Utc(f.Timestamp)}</td></tr>");
                    }
                }
                else
                {
                    sb.AppendLine($"<tr><td colspan=\"6\" class=\"empty-row\">{HtmlText.Encode(Nothing("Regulile aplicației nu au găsit indicii în evenimentele analizate."))}</td></tr>");
                }
                sb.AppendLine("</table>");
                if (read is { SecurityLoaded: true, KerberosLoaded: false }) sb.AppendLine($"<p class=\"subtitle\">{HtmlText.Encode(AdReportScope.NoKerberos)}</p>");

                // 2. UBA Anomalies
                sb.AppendLine("<h2>2. Conectări de verificat</h2>");
                var ubaList = Rows(logons, u => u.Severity, u => u.Timestamp);
                sb.AppendLine("<table>");
                sb.AppendLine("<tr><th style=\"width:160px;\">Utilizator</th><th style=\"width:220px;\">Tip Anomalie</th><th style=\"width:90px;\">Severitate</th><th>Descriere</th></tr>");
                if (ubaList.Count > 0)
                {
                    foreach (var u in ubaList)
                    {
                        string badgeClass = u.Severity == "Critical" || u.Severity == "High" ? "badge-crit" : "badge-warn";
                        sb.AppendLine($"<tr><td><strong>{HtmlText.Encode(u.Username)}</strong></td><td>{HtmlText.Encode(u.AnomalyType)}</td><td><span class=\"{badgeClass}\">{HtmlText.Encode(ExportText.Severity(u.Severity))}</span></td><td>{HtmlText.Encode(u.Description)}<br/>Ora evenimentului: {EventTimeText.Utc(u.Timestamp)}</td></tr>");
                    }
                }
                else
                {
                    sb.AppendLine($"<tr><td colspan=\"4\" class=\"empty-row\">{HtmlText.Encode(read.LogonsNotEvaluated is { Length: > 0 } notRead ? notRead : Nothing("Nicio conectare de semnalat în evenimentele analizate."))}</td></tr>");
                }
                sb.AppendLine("</table>");
            }

            // 3. Compliance Matrix (Applicable to both, evaluated per environment)
            sb.AppendLine("<h2>" + (isAirGapped ? "2. Matrice orientativă, neatestată, pentru conturile stației (referințe: HG 585/2002, ISO/IEC 27042)" : "3. Matrice orientativă, neatestată (referințe: Directiva NIS2, HG 585/2002, GDPR, PCI-DSS)") + "</h2>");
            if (!read.SecurityLoaded) sb.AppendLine($"<p class=\"subtitle\">{HtmlText.Encode(AdReportScope.NotLoaded)} Rândurile matricei nu se sprijină pe evenimente de securitate.</p>");
            sb.AppendLine("<table>");
            sb.AppendLine("<tr><th style=\"width:180px;\">Cadru Reglementar</th><th style=\"width:150px;\">Articol / domeniu</th><th style=\"width:200px;\">Titlu Control</th><th style=\"width:110px;\">Status</th><th>Evidență Forensică Corelată</th><th style=\"width:240px;\">Acțiune sugerată</th></tr>");
            var cList = complianceResults?.Where(c => AdAuditPdfReportService.Concerns(c.Framework, Edition.StationPostureContext.Current == Edition.StationPosture.Standalone)).ToList() ?? new List<ComplianceCheckResult>();
            if (cList.Count > 0)
            {
                foreach (var cr in cList)
                {
                    string badgeClass = cr.Status == ComplianceStatus.Conform ? "badge-ok" : (cr.Status == ComplianceStatus.NonConform ? "badge-crit" : (cr.Status == ComplianceStatus.NotAssessed ? "badge-na" : "badge-warn"));
                    sb.AppendLine($"<tr><td>{HtmlText.Encode(cr.Framework)}</td><td>{HtmlText.Encode(cr.ArticleOrControl)}</td><td><strong>{HtmlText.Encode(cr.ControlTitle)}</strong></td><td><span class=\"{badgeClass}\">{HtmlText.Encode(cr.Status)}</span></td><td>{HtmlText.Encode(cr.EvidenceSummary)}</td><td>{HtmlText.Encode(cr.RequiredAction)}</td></tr>");
                }
            }
            sb.AppendLine("</table>");

            sb.AppendLine("<div class=\"footer\">LogAnalyzer | Referințe: HG 585/2002, Directiva NIS2, ISO/IEC 27042 (conformitatea nu este atestată de acest raport)</div>");
            sb.AppendLine("</div>");
            sb.AppendLine("</body>");
            sb.AppendLine("</html>");

            return sb.ToString();
        }
    }
}
