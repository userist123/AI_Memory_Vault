using System;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace LogAnalyzer.Core.Services
{
    public class SanitizationPdfCertificateGenerator
    {
        public void GeneratePdfCertificate(string exportPath, SanitizationCertificateData data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            QuestPDF.Settings.License = LicenseType.Community;

            var doc = Document.Create(container =>
            {
                container.Page(page =>
                {
                    page.Size(PageSizes.A4);
                    page.Margin(35);
                    page.PageColor(Colors.White);
                    page.DefaultTextStyle(x => x.FontSize(9).FontFamily("Segoe UI").FontColor("#1e293b"));

                    // Header
                    page.Header().Column(col =>
                    {
                        col.Item().Row(row =>
                        {
                            row.RelativeItem().Column(c =>
                            {
                                c.Item().Text("Raport de suprascriere a datelor")
                                    .Bold().FontSize(15).FontColor("#0f172a");
                                c.Item().Text("Referință metodologică: NIST SP 800-88r2 (conformitatea nu este atestată de acest document)")
                                    .Bold().FontSize(8.5f).FontColor("#0284c7");
                            });

                            row.ConstantItem(150).AlignRight().Container()
                                .Background("#0f172a")
                                .PaddingVertical(5).PaddingHorizontal(8).CornerRadius(4)
                                .Column(c =>
                                {
                                    c.Item().Text("ID raport").FontSize(6.5f).FontColor("#94a3b8");
                                    c.Item().Text(data.CertificateId).Bold().FontSize(8.5f).FontColor(Colors.White);
                                });
                        });

                        col.Item().PaddingTop(8).LineHorizontal(1.5f).LineColor("#0f172a");
                    });

                    // Body Content
                    page.Content().PaddingVertical(15).Column(col =>
                    {
                        col.Spacing(12);

                        // Certificate Metadata Summary
                        col.Item().Row(row =>
                        {
                            row.Spacing(6);
                            AddMetaBox(row, "DATA & ORA EMITERII", $"{data.TimestampUtc:yyyy-MM-dd HH:mm:ss} UTC", "#0f172a");
                            AddMetaBox(row, "STAȚIE DE OPERARE", data.SystemHostId, "#0f172a");
                            AddMetaBox(row, "REZULTAT SANITIZARE", data.IsVerifiedZeroized ? "VERIFICAT PRIN CITIRE" : data.ReadBackFoundData ? "EȘUAT: DATE RĂMASE" : "NEVERIFICAT", data.IsVerifiedZeroized ? "#10b981" : "#b91c1c");
                        });

                        // 1. Hardware Identification
                        col.Item().Text("1. Ce s-a suprascris")
                            .Bold().FontSize(11).FontColor("#0f172a");

                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.ConstantColumn(160);
                                columns.RelativeColumn();
                            });

                            AddTableRow(table, "Tip și nume:", $"{data.DeviceVendor} {data.DeviceModel}", true);
                            AddTableRow(table, "Număr de serie declarat:", SanitizationCertificateData.OrUndeclared(data.HardwareSerialNumber), false, isMonospace: true);
                            AddTableRow(table, "Octeți suprascriși:", $"{LogAnalyzer.Dfir.Language.RoText.Count(data.DeviceCapacityBytes, "octet", "octeți")} ({LogAnalyzer.Dfir.Language.RoText.Number(data.DeviceCapacityBytes / (1024.0 * 1024.0 * 1024.0), "F2")} GB)", true);
                        });

                        // 2. Sanitization Protocol
                        col.Item().PaddingTop(4).Text("2. Ce s-a făcut și ce s-a recitit")
                            .Bold().FontSize(11).FontColor("#0f172a");

                        col.Item().Table(table =>
                        {
                            table.ColumnsDefinition(columns =>
                            {
                                columns.ConstantColumn(160);
                                columns.RelativeColumn();
                            });

                            AddTableRow(table, "Metodă Sanitizare Executată:", $"{data.SanitizationMethodName} ({data.TotalPasses} treceri)", true);
                            AddTableRow(table, "Metodă de referință:", data.StandardCompliance, false);
                            AddTableRow(table, "Hash SHA-256 Pre-Sanitizare:", data.PreSanitizationSha256, true, isMonospace: true);
                            AddTableRow(table, "Hash SHA-256 Post-Sanitizare:", data.PostSanitizationSha256, false, isMonospace: true);
                            AddTableRow(table, "Verificare Stare Zeroizare:", data.ZeroizationText, true, textColor: data.IsVerifiedZeroized ? "#10b981" : "#b91c1c");
                        });

                        // 3. Chain of Custody & Dual Sign-off (4-Eyes Principle)
                        col.Item().PaddingTop(4).Text("3. Persoane")
                            .Bold().FontSize(11).FontColor("#0f172a");

                        col.Item().Row(row =>
                        {
                            row.Spacing(12);

                            row.RelativeItem().Container()
                                .Background("#f8fafc").Border(1).BorderColor("#e2e8f0").Padding(10).CornerRadius(4)
                                .Column(c =>
                                {
                                    c.Spacing(4);
                                    c.Item().Text("OPERATOR PRINCIPAL EXECUȚIE").Bold().FontSize(8f).FontColor("#64748b");
                                    c.Item().Text(SanitizationCertificateData.OrUndeclared(data.PrimaryOperator)).Bold().FontSize(9.5f).FontColor("#0f172a");
                                    c.Item().PaddingTop(15).LineHorizontal(0.5f).LineColor("#94a3b8");
                                    c.Item().Text("Semnătură & Ștampilă Operator").FontSize(7f).FontColor("#94a3b8");
                                });

                            row.RelativeItem().Container()
                                .Background("#f8fafc").Border(1).BorderColor("#e2e8f0").Padding(10).CornerRadius(4)
                                .Column(c =>
                                {
                                    c.Spacing(4);
                                    c.Item().Text("MARTOR DECLARAT").Bold().FontSize(8f).FontColor("#64748b");
                                    c.Item().Text(SanitizationCertificateData.OrUndeclared(data.VerifierOperator)).Bold().FontSize(9.5f).FontColor("#0f172a");
                                    c.Item().PaddingTop(15).LineHorizontal(0.5f).LineColor("#94a3b8");
                                    c.Item().Text("Semnătură & Ștampilă Control").FontSize(7f).FontColor("#94a3b8");
                                });
                        });

                        // Tamper-Evident Audit Hash Block
                        col.Item().Container()
                            .Background("#f1f5f9").Border(1).BorderColor("#cbd5e1").Padding(8).CornerRadius(4)
                            .Column(cBox =>
                            {
                                cBox.Spacing(2);
                                cBox.Item().Text("AMPRENTA CÂMPURILOR RAPORTULUI (SHA-256)")
                                    .Bold().FontSize(7.5f).FontColor("#475569");
                                cBox.Item().Text(SanitizationCertificateData.OrUndeclared(data.TamperEvidentAuditHash))
                                    .FontFamily("Consolas").FontSize(7.5f).FontColor("#0f172a");
                            });

                        // Legal Disclaimer
                        col.Item().Background("#f8fafc").Padding(6).Text(
                            "Documentul consemnează suprascrierea fișierului de mai sus și rezultatul verificării prin citire. Nu atestă distrugerea datelor de pe dispozitivul fizic (copii în alte locații, sectoare remapate, SSD cu wear-leveling) și nu este o certificare de conformitate.")
                            .Italic().FontSize(7.5f).FontColor("#64748b");
                    });

                    // Footer
                    page.Footer().Column(col =>
                    {
                        col.Item().LineHorizontal(0.5f).LineColor("#cbd5e1");
                        col.Item().PaddingTop(4).Row(row =>
                        {
                            row.RelativeItem().Text("LogAnalyzer — suprascriere la nivel de fișier (metoda NIST SP 800-88r2 Clear)")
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

            doc.Named("Raport de suprascriere a datelor").GeneratePdf(exportPath);
        }

        private static void AddMetaBox(RowDescriptor row, string label, string value, string valueColor)
        {
            row.RelativeItem().Container()
                .Background("#f8fafc").Border(1).BorderColor("#e2e8f0").Padding(6).CornerRadius(4)
                .Column(c =>
                {
                    c.Item().Text(label).Bold().FontSize(6.5f).FontColor("#64748b");
                    c.Item().Text(value).Bold().FontSize(8.5f).FontColor(valueColor);
                });
        }

        private static void AddTableRow(TableDescriptor table, string label, string value, bool isEven, string textColor = "#1e293b", bool isMonospace = false)
        {
            string bg = isEven ? "#f8fafc" : "#ffffff";
            table.Cell().Background(bg).Padding(4).Text(label).Bold().FontSize(8f).FontColor("#475569");
            var valCell = table.Cell().Background(bg).Padding(4);
            if (isMonospace)
            {
                valCell.Text(value).FontFamily("Consolas").FontSize(7.5f).FontColor(textColor);
            }
            else
            {
                valCell.Text(value).FontSize(8f).FontColor(textColor);
            }
        }
    }
}
