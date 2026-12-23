using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// Legacy compliance matrix over the summaries of the SQLCipher/ParsedEvent path.
    /// It cannot prove conformity or its absence: it only points to findings related to a text. A row is ATENȚIE only when the summaries show something,
    /// and otherwise NEEVALUAT (not assessed). This engine never returns CONFORM or NON-CONFORM. The evidence of a row says what was counted and nothing about a limit: no text
    /// named here has one.
    /// The formal control audit with evidence is the station/domain control audit (ControlStatus), not this matrix.
    /// </summary>
    public class ComplianceAuditEngine
    {
        private const string NoFindingNote = " Absența evenimentelor nu dovedește conformitatea.";
        private const string NotAssessedAction = "Control neevaluat: datele furnizate nu permit un verdict. Folosiți auditul de control cu dovezi (stație / domeniu).";

        public List<ComplianceCheckResult> Evaluate(
            IEnumerable<ParsedEvent> events,
            AdAuditSummary adSummary,
            StandaloneSamSummary samSummary,
            int yaraCount,
            int anomalyCount)
        {
            var results = new List<ComplianceCheckResult>();
            // a figure is stated only when the log that could show it was read; a caller without events (null) gets the figures as given
            var read = events is null ? null : AdReportScope.From(events.ToList(), 0);
            string Said(int n, AdReportScope.Source from = AdReportScope.Source.Security) => read is null || read.Evaluated(n, from) ? n.ToString() : "neevaluat";
            // what the analysis itself counted is a figure only when it had at least one event to look at
            string Analysed(int n) => read is null || n > 0 || read.EventsRead > 0 ? n.ToString() : "neevaluat";

            // 1. HG 585/2002 - Control Acces & Privilegii (TODO owner: articolul exact se adaugă când textele juridice sunt furnizate)
            int domainAdmins = adSummary?.PrivilegedGroupChanges ?? 0, localAdmins = samSummary?.LocalAdminGroupModifications ?? 0;
            int groupPolicies = adSummary?.GpoPolicyChanges ?? 0, audit = samSummary?.AuditPolicyTamperingCount ?? 0;
            bool hg585Finding = domainAdmins + localAdmins + groupPolicies + audit > 0;

            results.Add(new ComplianceCheckResult
            {
                Framework = "HG 585/2002 (România)",
                ArticleOrControl = "Control Acces Privilegii (articol neconfirmat)",
                ControlTitle = "Gestiunea și Auditarea Rolurilor Administrative",
                Status = hg585Finding ? ComplianceStatus.Attention : ComplianceStatus.NotAssessed,
                EvidenceSummary = $"Adăugări în grupurile de administratori ai domeniului: {Said(domainAdmins)}. Schimbări în grupul de administratori al stației: {Said(localAdmins)}. " +
                                  $"Evenimente de modificare a politicilor de domeniu sau de grup: {Said(groupPolicies)}. Schimbări ale auditului sau goliri ale jurnalului Security, de verificat: {Said(audit)}." +
                                  (hg585Finding ? "" : NoFindingNote),
                RequiredAction = hg585Finding ? "Verificați dacă schimbările grupurilor de administratori, ale politicilor și ale auditului au fost cerute și aprobate; dacă nu, anunțați ofițerul de securitate." : NotAssessedAction
            });

            // 2. Directiva NIS2 (UE 2022/2555) - Incident Response & Lanț de Aprovizionare (TODO owner: articolul exact)
            // a word found by a YARA rule in the text of an event is told, but only what the fields of the events show changes the row
            int attacks = adSummary?.KerberosAttacksDetected ?? 0;
            results.Add(new ComplianceCheckResult
            {
                Framework = "Directiva NIS2 (UE 2022/2555)",
                ArticleOrControl = "Securitatea Lanțului & Incident Response (articol neconfirmat)",
                ControlTitle = "Capabilități de Detecție și Răspuns la Atacuri Avansate",
                Status = attacks > 1 ? ComplianceStatus.Attention : ComplianceStatus.NotAssessed,
                EvidenceSummary = $"Indicii de atac asupra Kerberos sau Active Directory: {Said(attacks, AdReportScope.Source.Kerberos)}. Potriviri ale regulilor YARA, care caută numai cuvinte în comenzile și scripturile rulate: {Analysed(yaraCount)}." +
                                  (attacks + yaraCount == 0 ? NoFindingNote : " Sunt detecții de verificat, nu o evaluare a conformității."),
                RequiredAction = attacks + yaraCount > 0 ? "Verificați detecțiile; dacă incidentul se confirmă, evaluați obligațiile de raportare (OUG 155/2024)." : NotAssessedAction
            });

            // 3. ISO/IEC 27042 - Clauza 7.4 (Integritatea Lanțului de Custodie)
            results.Add(new ComplianceCheckResult
            {
                Framework = "ISO/IEC 27042",
                ArticleOrControl = "Integritatea probelor (clauză neconfirmată)",
                ControlTitle = "Păstrarea Integrității Probatorii cu Hash Criptografic SHA-256",
                Status = ComplianceStatus.NotAssessed,
                EvidenceSummary = "Acest modul nu verifică integritatea probelor. Integritatea se verifică în fluxul de investigație (SHA-256 înainte și după parsare) și în lanțul de custodie al cazului.",
                RequiredAction = "Verificați integritatea din „Investigație completă (caz)” sau din „Istoricul probelor”; nu se emite aici o concluzie."
            });

            // 4. GDPR (UE 2016/679) - Art. 32 (Securitatea Prelucrării)
            int usbCount = samSummary?.UsbStorageEventsCount ?? 0;
            results.Add(new ComplianceCheckResult
            {
                Framework = "GDPR (UE 2016/679)",
                ArticleOrControl = "Art. 32 / Securitatea Prelucrării Datelor",
                ControlTitle = "Protecția Împotriva Scurgerilor și Extragerii Neautorizate",
                Status = usbCount > 0 ? ComplianceStatus.Attention : ComplianceStatus.NotAssessed,
                EvidenceSummary = $"Dispozitive de stocare USB văzute în evenimente: {Said(usbCount, AdReportScope.Source.Devices)}. Alte constatări ale analizei evenimentelor: {Analysed(anomalyCount)}.{(usbCount > 0 ? "" : NoFindingNote)}",
                RequiredAction = usbCount > 0 ? "Verificați dacă dispozitivele USB sunt autorizate și dacă transferurile de date sunt trecute în registru." : NotAssessedAction
            });

            // 5. PCI-DSS v4.0 - Cerința 8.3 & 10.2
            results.Add(new ComplianceCheckResult
            {
                Framework = "PCI-DSS v4.0",
                ArticleOrControl = "Jurnalizare și autentificare (cerință neconfirmată)",
                ControlTitle = "Protecția Mecanismelor de Autentificare și Contorizare Blocări",
                Status = ComplianceStatus.NotAssessed,
                EvidenceSummary = $"Blocări de Conturi (EID 4740): {Said(adSummary?.AccountLockouts ?? 0)}, Resetări Parole (EID 4724): {Said(adSummary?.PasswordResets ?? 0)}. Numărătorile nu constituie o evaluare a cerinței.",
                RequiredAction = NotAssessedAction
            });

            return results;
        }

        public List<ComplianceCheckResult> EvaluateCompliance(
            AdAuditSummary adSummary,
            StandaloneSamSummary samSummary,
            IEnumerable<KerberosAdFinding> kerbFindings,
            IEnumerable<StandaloneSamFinding> samFindings,
            IEnumerable<StorageAuditItem> storageItems)
        {
            return Evaluate(null, adSummary, samSummary, 0, (kerbFindings?.Count() ?? 0) + (samFindings?.Count() ?? 0));
        }
    }
}
