using System;
using System.Collections.Generic;
using System.Linq;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using LogAnalyzer.Core.Models;

namespace LogAnalyzer.Core.Services
{
    /// <summary>What every paper of the program says about itself: the marking the person saw on the page, the station, the unit and who made it.</summary>
    public sealed record AdReportHeader(string Marking, string Station, string Unit, string Author, bool NetworkStation = false)
    {
        public string Line(DateTimeOffset now) =>
            $"Stația: {Said(Station)} | Unitatea: {Said(Unit)} | Întocmit de: {Said(Author)} | Întocmit la: {LogAnalyzer.Dfir.Language.StationClock.Shown(now)}";

        private static string Said(string value) => string.IsNullOrWhiteSpace(value) ? "necompletat" : value.Trim();
    }

    public class AdAuditPdfReportService
    {
        /// <summary>A station without a network that holds classified information (Insula) is not shown card-payment rules, nor GDPR and NIS2 as obligations.</summary>
        public static bool Concerns(string framework, bool insula) =>
            !insula || !(framework.StartsWith("PCI", StringComparison.Ordinal) || framework.StartsWith("GDPR", StringComparison.Ordinal) || framework.Contains("NIS2", StringComparison.Ordinal));

        public void GeneratePdfReport(
            string exportPath,
            AdAuditSummary adSummary,
            StandaloneSamSummary samSummary,
            IEnumerable<KerberosAdFinding> kerbFindings,
            IEnumerable<StandaloneSamFinding> samFindings,
            IEnumerable<UbaAnomalyItem> ubaAnomalies,
            IEnumerable<ComplianceCheckResult> complianceResults,
            IEnumerable<FileServerAuditFinding>? fileFindings = null,
            bool isAirGapped = true,
            AdReportScope? scope = null,
            AdReportHeader? header = null)
        {
            QuestPDF.Settings.License = LicenseType.Community;

            // the edition, not the absence of internet, says what the station is: an isolated network (Arhipelag) is not an isolated station
            bool insula = Edition.StationPostureContext.Current == Edition.StationPosture.Standalone;
            bool networkStation = header?.NetworkStation == true || !insula;

            var kList = kerbFindings?.ToList() ?? new List<KerberosAdFinding>();
            var sList = samFindings?.ToList() ?? new List<StandaloneSamFinding>();
            var uList = ubaAnomalies?.ToList() ?? new List<UbaAnomalyItem>();
            var compList = complianceResults?.Where(c => Concerns(c.Framework, insula)).ToList() ?? new List<ComplianceCheckResult>();
            var fsList = fileFindings?.ToList() ?? new List<FileServerAuditFinding>();
            var read = scope ?? AdReportScope.CountOnly(adSummary?.TotalAdEventsAnalyzed ?? 0);
            int? Card(int n, AdReportScope.Source from = AdReportScope.Source.Security) => read.Evaluated(n, from) ? n : null;
            string Left(int n, AdReportScope.Source from = AdReportScope.Source.Security) => read.Evaluated(n, from) ? n.ToString() : "neevaluate";
            string Nothing(string found) => read.SecurityLoaded ? found + " Aceasta nu dovedește că nu a existat un atac." : AdReportScope.NotLoaded;

            string title = isAirGapped ? (networkStation ? "CONTURI LOCALE ȘI USB" : "AUDITUL STAȚIEI IZOLATE: CONTURI LOCALE ȘI USB") : "AUDIT ACTIVE DIRECTORY";
            var doc = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(30);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontSize(9).FontFamily("Segoe UI").FontColor("#1e293b"));

                    // Header
                    page.Header().Column(col =>
                    {
                        var marking = header?.Marking?.Trim() ?? "";
                        if (marking.Length > 0) col.Item().AlignCenter().Text(marking).Bold().FontSize(11).FontColor("#b91c1c");
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(c =>
                            {
                                c.Item().Text(title)
                                    .Bold().FontSize(15).FontColor("#0f172a");
                                c.Item().Text("LogAnalyzer | Raport din evenimentele analizate")
                                    .FontSize(8.5f).FontColor("#64748b");
                            });

                            row.ConstantItem(150).AlignRight().Container()
                                .Background(isAirGapped ? "#0284c7" : "#0d9488")
                                .PaddingVertical(4).PaddingHorizontal(8).CornerRadius(4)
                                .Text(isAirGapped && !networkStation ? "STAȚIE IZOLATĂ" : "EDIȚIE DE REȚEA")
                                .Bold().FontSize(8.5f).FontColor(Colors.White);
                        });

                        col.Item().PaddingTop(4).Text((header ?? new AdReportHeader("", "", "", "")).Line(DateTimeOffset.UtcNow)).FontSize(8.5f);
                        col.Item().PaddingTop(8).LineHorizontal(1.5f).LineColor("#0f172a");
                    });

                    // Content
                    page.Content().PaddingVertical(15).Column(col =>
                    {
                        col.Spacing(12);
                        foreach (var line in read.Lines()) col.Item().Text(line);
                        col.Item().Text(isAirGapped
                            ? $"Nu sunt incluse în acest raport: indiciile Kerberos/AD ({Left(kList.Count, AdReportScope.Source.Kerberos)}), conectările de verificat ({Left(uList.Count, AdReportScope.Source.Logons)}) și constatările de server de fișiere ({Left(fsList.Count, AdReportScope.Source.Files)}); primele două apar în exportul CSV."
                            : $"Nu sunt incluse în acest raport: constatările despre conturile locale și USB ({Left(sList.Count)}), care apar în exportul CSV, și constatările de server de fișiere ({Left(fsList.Count, AdReportScope.Source.Files)}).");

                        // 1. KPI Cards Ribbon
                        col.Item().Row(row =>
                        {
                            row.Spacing(6);

                            if (isAirGapped)
                            {
                                AddKpiCard(row, "EVENIMENTE", adSummary?.TotalAdEventsAnalyzed ?? 0, "#0284c7", "Jurnale analizate");
                                AddKpiCard(row, "ADMINI SAM", Card(samSummary?.LocalAdminGroupModifications ?? 0), (samSummary?.LocalAdminGroupModifications ?? 0) > 0 ? "#ef4444" : "#10b981", "Modificări Membri");
                                AddKpiCard(row, "MEDII USB", Card(samSummary?.UsbStorageEventsCount ?? 0, AdReportScope.Source.Devices), (samSummary?.UsbStorageEventsCount ?? 0) > 0 ? "#f59e0b" : read.DevicesLoaded ? "#10b981" : "#64748b", "Medii USB în evenimente");
                                AddKpiCard(row, "ALTERĂRI POLITICI", Card(samSummary?.AuditPolicyTamperingCount ?? 0), (samSummary?.AuditPolicyTamperingCount ?? 0) > 0 ? "#ef4444" : "#10b981", "auditpol / EID 4719");
                                AddKpiCard(row, "DREPTURI SPECIALE", Card(samSummary?.HighPrivilegeAssignmentsCount ?? 0), (samSummary?.HighPrivilegeAssignmentsCount ?? 0) > 0 ? "#8b5cf6" : "#10b981", "Privilegii sensibile");
                            }
                            else
                            {
                                AddKpiCard(row, "EVENIMENTE AD", adSummary?.TotalAdEventsAnalyzed ?? 0, "#0284c7", "Jurnale Domeniu");
                                AddKpiCard(row, "INDICII KERBEROS", Card(adSummary?.KerberosAttacksDetected ?? 0, AdReportScope.Source.Kerberos), (adSummary?.KerberosAttacksDetected ?? 0) > 0 ? "#ef4444" : "#10b981", "Kerberoast / AS-REP");
                                AddKpiCard(row, "ADMINISTRATORI DE DOMENIU", Card(adSummary?.PrivilegedGroupChanges ?? 0), (adSummary?.PrivilegedGroupChanges ?? 0) > 0 ? "#ef4444" : "#10b981", "Adăugări în grupuri");
                                AddKpiCard(row, "ALTERĂRI GPO", Card(adSummary?.GpoPolicyChanges ?? 0), (adSummary?.GpoPolicyChanges ?? 0) > 0 ? "#f59e0b" : "#10b981", "Politici Modificate");
                                AddKpiCard(row, "CONECTĂRI DE VERIFICAT", Card(uList.Count, AdReportScope.Source.Logons), uList.Count > 0 ? "#f97316" : read.OnlyNewest.Length > 0 ? "#64748b" : "#10b981", read.OnlyNewest is { Length: > 0 } newest ? newest : "EID 4624 / 4625");
                            }
                        });

                        // 2. Findings Section
                        if (isAirGapped)
                        {
                            col.Item().Text("1. Constatări privind conturile locale, politica de audit și USB")
                                .Bold().FontSize(11).FontColor("#0f172a");

                            if (sList.Count == 0)
                            {
                                col.Item().Background("#f8fafc").Padding(8).Text(Nothing("Regulile aplicației nu au găsit constatări în evenimentele citite.")).Italic();
                            }
                            else
                            {
                                var shown = ReportRows.Of(sList, f => f.Severity, f => f.Timestamp, out var left);
                                if (left.Length > 0) col.Item().Text(left);
                                col.Item().Table(table =>
                                {
                                    table.ColumnsDefinition(columns =>
                                    {
                                        columns.ConstantColumn(80);
                                        columns.RelativeColumn(3);
                                        columns.ConstantColumn(55);
                                        columns.RelativeColumn(2);
                                        columns.ConstantColumn(60);
                                        columns.RelativeColumn(3);
                                    });

                                    // Header
                                    table.Header(header =>
                                    {
                                        header.Cell().Background("#0f172a").Padding(5).Text("Categorie").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("Tip Detecție").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("Severitate").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("Resursă Țintă").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("MITRE").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("Măsură Recomandată").Bold().FontColor(Colors.White).FontSize(8);
                                    });

                                    int idx = 0;
                                    foreach (var f in shown)
                                    {
                                        string bg = idx++ % 2 == 0 ? "#ffffff" : "#f8fafc";
                                        table.Cell().Background(bg).Padding(4).Text(f.Category).FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text(f.FindingType).Bold().FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text(ExportText.Severity(f.Severity)).Bold().FontColor(GetSeverityColor(f.Severity)).FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text(f.TargetAccountOrResource).FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text(f.MitreTechniqueId).FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text($"{f.RemediationActionRo} (ora evenimentului: {EventTimeText.Utc(f.Timestamp)})").FontSize(7.5f);
                                    }
                                });
                            }
                        }
                        else
                        {
                            col.Item().Text("1. Indicii Active Directory și Kerberos")
                                .Bold().FontSize(11).FontColor("#0f172a");

                            if (kList.Count == 0)
                            {
                                col.Item().Background("#f8fafc").Padding(8).Text(Nothing("Regulile aplicației nu au găsit indicii în evenimentele analizate.")).Italic();
                            }
                            else
                            {
                                var shown = ReportRows.Of(kList, f => f.Severity, f => f.Timestamp, out var left);
                                if (left.Length > 0) col.Item().Text(left);
                                col.Item().Table(table =>
                                {
                                    table.ColumnsDefinition(columns =>
                                    {
                                        columns.ConstantColumn(80);
                                        columns.RelativeColumn(3);
                                        columns.ConstantColumn(55);
                                        columns.RelativeColumn(2);
                                        columns.ConstantColumn(60);
                                        columns.RelativeColumn(3);
                                    });

                                    table.Header(header =>
                                    {
                                        header.Cell().Background("#0f172a").Padding(5).Text("Categorie").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("Tip Atac").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("Severitate").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("Cont Țintă").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("MITRE").Bold().FontColor(Colors.White).FontSize(8);
                                        header.Cell().Background("#0f172a").Padding(5).Text("Descriere & Impact").Bold().FontColor(Colors.White).FontSize(8);
                                    });

                                    int idx = 0;
                                    foreach (var f in shown)
                                    {
                                        string bg = idx++ % 2 == 0 ? "#ffffff" : "#f8fafc";
                                        table.Cell().Background(bg).Padding(4).Text(f.Category).FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text(f.AttackType).Bold().FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text(ExportText.Severity(f.Severity)).Bold().FontColor(GetSeverityColor(f.Severity)).FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text(f.TargetAccount).FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text(f.MitreTechniqueId).FontSize(7.5f);
                                        table.Cell().Background(bg).Padding(4).Text($"{f.Description} (ora evenimentului: {EventTimeText.Utc(f.Timestamp)})").FontSize(7.5f);
                                    }
                                });
                            }
                        }

                        if (!isAirGapped && read is { SecurityLoaded: true, KerberosLoaded: false }) col.Item().Text(AdReportScope.NoKerberos);
                        if (!read.SecurityLoaded) col.Item().Text(AdReportScope.NotLoaded + " Rândurile matricei de mai jos nu se sprijină pe evenimente de securitate.").Bold();

                        // 3. Compliance Matrix
                        col.Item().PaddingTop(4).Text(isAirGapped ? "2. Matrice orientativă, neatestată, pentru conturile stației (referințe: HG 585/2002, ISO/IEC 27042)" : "2. Matrice orientativă, neatestată (referințe: Directiva NIS2, HG 585/2002, GDPR, PCI-DSS)")
                            .Bold().FontSize(11).FontColor("#0f172a");

                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.ConstantColumn(100);
                                columns.ConstantColumn(100);
                                columns.RelativeColumn(3);
                                columns.ConstantColumn(60);
                                columns.RelativeColumn(3);
                            });

                            table.Header(header =>
                            {
                                header.Cell().Background("#0f172a").Padding(5).Text("Cadru Reglementar").Bold().FontColor(Colors.White).FontSize(8);
                                header.Cell().Background("#0f172a").Padding(5).Text("Articol / domeniu").Bold().FontColor(Colors.White).FontSize(8);
                                header.Cell().Background("#0f172a").Padding(5).Text("Titlu Control").Bold().FontColor(Colors.White).FontSize(8);
                                header.Cell().Background("#0f172a").Padding(5).Text("Status").Bold().FontColor(Colors.White).FontSize(8);
                                header.Cell().Background("#0f172a").Padding(5).Text("Evidență & Măsură").Bold().FontColor(Colors.White).FontSize(8);
                            });

                            int idx = 0;
                            foreach (var c in compList)
                            {
                                string bg = idx++ % 2 == 0 ? "#ffffff" : "#f8fafc";
                                string statusColor = c.Status == ComplianceStatus.Conform ? "#10b981" : (c.Status == ComplianceStatus.NonConform ? "#ef4444" : (c.Status == ComplianceStatus.NotAssessed ? "#64748b" : "#f59e0b"));

                                table.Cell().Background(bg).Padding(4).Text(c.Framework).FontSize(7.5f);
                                table.Cell().Background(bg).Padding(4).Text(c.ArticleOrControl).FontSize(7.5f);
                                table.Cell().Background(bg).Padding(4).Text(c.ControlTitle).Bold().FontSize(7.5f);
                                table.Cell().Background(bg).Padding(4).Text(c.Status).Bold().FontColor(statusColor).FontSize(7.5f);
                                table.Cell().Background(bg).Padding(4).Column(cCol =>
                                {
                                    cCol.Item().Text(c.EvidenceSummary).FontSize(7.5f);
                                    cCol.Item().Text(c.RequiredAction).Italic().FontColor("#475569").FontSize(7f);
                                });
                            }
                        });

                        // 4. Chain of Custody SHA-256 Box
                        col.Item().PaddingTop(4).Container()
                            .Background("#f1f5f9").Border(1).BorderColor("#cbd5e1").Padding(8).CornerRadius(4)
                            .Column(cBox =>
                            {
                                cBox.Spacing(2);
                                cBox.Item().Text("INTEGRITATE PROBATORIE & LANȚ DE CUSTODIE (ISO/IEC 27042)")
                                    .Bold().FontSize(8f).FontColor("#334155");
                                cBox.Item().Text("Acest raport nu verifică integritatea probelor. Ea se verifică în fluxul de investigație și în lanțul de custodie al cazului.")
                                    .FontSize(7.5f).FontColor("#64748b");
                            });
                    });

                    // Footer
                    page.Footer().Column(col =>
                    {
                        col.Item().LineHorizontal(0.5f).LineColor("#cbd5e1");
                        col.Item().PaddingTop(4).Row(row =>
                        {
                            row.RelativeItem().Text("LogAnalyzer | Conformitatea nu este atestată automat de acest raport")
                                .FontSize(7.5f).FontColor("#94a3b8");
                            row.ConstantItem(80).AlignRight().DefaultTextStyle(s => s.FontSize(7.5f).FontColor("#94a3b8")).Text(x =>
                            {
                                x.Span("Pagina ");
                                x.CurrentPageNumber();
                                x.Span(" din ");
                                x.TotalPages();
                            });
                        });
                    });
                });
            });

            doc.Named(title).GeneratePdf(exportPath);
        }

        private static void AddKpiCard(RowDescriptor row, string title, int? value, string colorHex, string subtitle)
        {
            row.RelativeItem().Container()
                .Background("#f8fafc")
                .Border(1).BorderColor("#e2e8f0")
                .Padding(6)
                .CornerRadius(4)
                .Column(c =>
                {
                    c.Item().Text(title).Bold().FontSize(7f).FontColor("#64748b");
                    c.Item().Text(value is { } n ? LogAnalyzer.Dfir.Language.RoText.Number(n) : "—").Bold().FontSize(13f).FontColor(colorHex);
                    c.Item().Text(subtitle).FontSize(6.5f).FontColor("#94a3b8");
                });
        }

        private static string GetSeverityColor(string? sev)
        {
            if (string.IsNullOrEmpty(sev)) return "#64748b";
            return sev.ToLowerInvariant() switch
            {
                "critical" or "critic" => "#ef4444",
                "high" or "ridicat" => "#f97316",
                "medium" or "mediu" => "#eab308",
                "low" or "redus" => "#3b82f6",
                _ => "#10b981"
            };
        }
    }
}
