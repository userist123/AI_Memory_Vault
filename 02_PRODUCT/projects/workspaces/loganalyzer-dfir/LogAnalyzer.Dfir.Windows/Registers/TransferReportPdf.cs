using System.Security.Cryptography;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace LogAnalyzer.Dfir.Windows.Registers;

/// <summary>
/// The printable data transfer register (owner request 2026-10-11): organisation header from the report header profile (nothing hard-coded), one row
/// per transfer, the cross-check findings, the manual marking on every page and the three signature lines (operator, four-eyes witness, approval).
/// </summary>
public static class TransferReportPdf
{
    /// <summary>Tests: receives the F2 pre-report line printed on page 1 (async-local).</summary>
    public static readonly AsyncLocal<Action<string>?> PrintedLines = new();

    /// <summary>Tests: receives the integrity line and, per printed transfer, its number with its state and one line per file (async-local).</summary>
    public static readonly AsyncLocal<Action<string>?> TextObserver = new();

    public static void Write(string path, TransferRegister register, IReadOnlyList<TransferFinding> findings, ReportHeaderProfile header, string marking, bool isolated,
                             DateTime? from = null, DateTime? to = null, TransferVerification? verification = null, LogAnalyzer.Dfir.Case.PreReportCheck? preCheck = null,
                             TransferIntegrity? integrity = null, string? station = null)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        // F2: the declared SHA-256 are re-verified on the medium just before the report (null = do it now from the last content verification).
        var pre = preCheck ?? LogAnalyzer.Dfir.Case.PreReportCheck.ForTransfer(verification, register.Rows);
        var integrityLine = integrity is null ? "Potrivirea fișierului registrului cu jurnalul de audit NU a fost verificată în această tipăritură."
            : (integrity.Sha256.Length > 0 ? $"SHA-256 al fișierului registrului: {integrity.Sha256}. " : "") + integrity.Text;
        TextObserver.Value?.Invoke(integrityLine);
        var preLine = TransferReportLine.Of(pre, verification);
        PrintedLines.Value?.Invoke(preLine);
        var rows = register.Rows.Where(r => !TransferRegister.TryDateTime(r.DateTime, out var d) || ((from is null || d >= from) && (to is null || d <= to)))
                                .OrderBy(r => r.DateTime, StringComparer.Ordinal).ToList();
        var generated = $"Generat {LogAnalyzer.Dfir.Language.StationClock.Romanian(DateTimeOffset.UtcNow, "yyyy-MM-dd HH:mm")}, ora României, pe {Environment.MachineName} · {LogAnalyzer.Dfir.Language.RoText.Count(rows.Count, "înregistrare", "înregistrări")}" +
                        (from is not null || to is not null ? $" · perioada {from:yyyy-MM-dd} – {to:yyyy-MM-dd}" : "") +
                        $" · {station ?? (isolated ? "stație izolată (fără rețea)" : "stație conectată")}";
        TextObserver.Value?.Invoke(generated);
        foreach (var r in rows)
        {
            TextObserver.Value?.Invoke($"{r.RegistrationNumber} {register.StateOf(r)} | {(r.Copies.Trim().Length > 0 ? r.Copies.Trim() : "1")} | {r.Notes}");
            foreach (var line in FileLines(r)) TextObserver.Value?.Invoke(line);
        }
        Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(22);
            page.DefaultTextStyle(x => x.FontSize(8).FontFamily("Segoe UI").FontColor("#111827"));
            page.Header().Column(h =>
            {
                h.Item().AlignCenter().Text(LogAnalyzer.Dfir.Reporting.MarkingText.Line(marking)).Bold().FontSize(10).FontColor("#b91c1c");   // planner #10 item 1: always printed
                if (header.Unit.Length > 0) h.Item().AlignCenter().Text(header.Unit).Bold().FontSize(11);
                if (header.Structure.Length > 0) h.Item().AlignCenter().Text(header.Structure).FontSize(9);
                h.Item().AlignCenter().Text("REGISTRUL DE EVIDENȚĂ A TRANSFERURILOR DE DATE PE MEDII DE STOCARE").Bold().FontSize(12);
                h.Item().AlignCenter().Text(generated).FontSize(7.5f).FontColor("#4b5563");
                foreach (var f in header.ExtraFields.Where(f => f.Label.Length > 0)) h.Item().AlignCenter().Text($"{f.Label}: {f.Value}").FontSize(7.5f);
                h.Item().PaddingTop(4).LineHorizontal(1).LineColor("#111827");
            });
            page.Content().PaddingVertical(6).Column(col =>
            {
                col.Spacing(6);
                col.Item().Text(integrityLine).Bold().FontSize(8).FontColor(integrity is { Confirmed: true } ? "#374151" : "#b91c1c");
                col.Item().Text(preLine).Bold().FontSize(8).FontColor(pre.BlocksConfirmed ? "#b91c1c" : pre.Applicable && !pre.Partial && pre.Unverified == 0 ? "#065f46" : "#78350f");

                // the checks stand before the table, so that the signatures close the register itself
                col.Item().Text("Verificări automate").Bold().FontSize(9.5f);
                if (findings.Count == 0 || !LogAnalyzer.Dfir.Registers.MediaRegisterFeature.Enabled)
                {
                    var standing = rows.Count(r => !register.IsVoid(r));
                    col.Item().Text(standing == 0 && rows.Count > 0 ? "Toate înregistrările din perioada aleasă sunt anulate (sau sunt anulări); nu a fost nimic de verificat." : TransferChecks.NoFindingLine(standing));
                }
                foreach (var f in findings) col.Item().Text($"• {f.RegistrationNumber}: {f.Message}").FontColor(f.IsError ? "#b91c1c" : "#92400e");

                if (verification is not null)
                {
                    col.Item().PaddingTop(4).Text("Verificarea transferului după conținut").Bold().FontSize(9.5f);
                    col.Item().Text(verification.SummaryText).FontSize(8);
                    col.Item().Text($"Efectuată la {LogAnalyzer.Dfir.Language.StationClock.Romanian(verification.StartedUtc, "yyyy-MM-dd HH:mm")}, ora României, de {LogAnalyzer.Dfir.Auth.OperatorIdentity.WhoDomainQualified}. Suportul a fost citit doar pentru citire; nu a fost modificat.").FontSize(7).FontColor("#4b5563");
                    foreach (var d in verification.Declared)
                        col.Item().Text($"• [{d.StatusText}] {d.Text}").FontColor(d.IsProblem ? "#b91c1c" : "#111827");
                    if (verification.UnlistedChecked)
                    {
                        col.Item().PaddingTop(2).Text("Fișiere de pe suport care nu apar în niciun transfer declarat").Bold();
                        if (verification.Unlisted.Count == 0) col.Item().Text("Niciunul.");
                        foreach (var u in verification.Unlisted.Take(200)) col.Item().Text($"• {u.RelativePath} · {u.Sha256}").FontColor("#92400e").FontSize(7.5f);
                        if (verification.Unlisted.Count > 200) col.Item().Text($"… și încă {verification.Unlisted.Count - 200}.").FontSize(7.5f);
                    }
                }

                void Signatures(IContainer box) => box.PaddingTop(28).Row(rw =>
                {
                    foreach (var s in new[] { "Operator registru / executant", "Martor / ofițer de securitate (regula celor patru ochi)", "Șef structură — aprobare" })
                        rw.RelativeItem().PaddingHorizontal(10).Column(c =>
                        {
                            c.Item().LineHorizontal(0.7f);
                            c.Item().AlignCenter().Text(s).Bold().FontSize(8);
                            c.Item().AlignCenter().Text("Grad, nume, semnătură").FontSize(7).FontColor("#4b5563");
                        });
                });

                if (rows.Count == 0)
                {
                    col.Item().Text("Nu există transferuri în perioada aleasă.").FontColor("#4b5563");
                    col.Item().Element(Signatures);
                    return;
                }

                // Widths in proportion to the longest word of each column (A4 landscape), so that no word is broken in the middle.
                float[] widths = [62, 52, 68, 48, 82, 82, 90, 98, 34, 82, 74];
                string[] heads = ["Nr. registru", "Data și ora", "Clasificare", "Direcție", "Sursă", "Destinație", "Persoană", "Mediu de stocare", "Copii", "Martor (4 ochi)", "Aprobare"];
                const int TailFiles = 5, KeptWhole = 8;
                var last = rows[^1];
                var lastFiles = FileLines(last);
                var splitLast = lastFiles.Count > KeptWhole;

                void Table(IContainer box, bool withHeader, IEnumerable<(TransferRow Row, List<string> Files, bool Main, bool Notes)> parts)
                    => box.Table(t =>
                    {
                        t.ColumnsDefinition(cd => { foreach (var w in widths) cd.RelativeColumn(w); });
                        if (withHeader)
                            t.Header(hd => { foreach (var h in heads) hd.Cell().Background("#e5e7eb").Border(0.5f).BorderColor("#6b7280").Padding(3).Text(h).Bold().FontSize(7.5f); });
                        foreach (var (r, files, main, notes) in parts)
                        {
                            var state = register.StateOf(r);
                            void C(string value, string sub = "", bool bold = false, string? color = null)
                                => t.Cell().Border(0.5f).BorderColor("#9ca3af").Padding(3).Column(c =>
                                {
                                    var tx = c.Item().Text(value); if (bold) tx.Bold(); if (color is not null) tx.FontColor(color);
                                    if (sub.Length > 0) c.Item().Text(sub).FontSize(6.5f).FontColor("#4b5563");
                                });
                            if (main)
                            {
                                C(r.RegistrationNumber, "", true);
                                C(r.DateTime, r.DateTime.Trim().Length == 10 ? "ora neînregistrată" : "");
                                C(r.Level?.Name ?? (r.Classification.Length > 0 ? r.Classification : "nemarcat"), "", r.Level is not null, r.Level is not null ? "#b91c1c" : null);
                                C(r.DirectionValue is { } d ? TransferRegister.DirectionText(d).ToUpperInvariant() : r.Direction, "", true);
                                C(r.Source, r.SourceStation.Length > 0 ? "Stație: " + r.SourceStation : "");
                                C(r.Destination, r.DestinationStation.Length > 0 ? "Stație: " + r.DestinationStation : "");
                                C(r.Person, r.PersonFunction);
                                C(r.MediumType, string.Join(" · ", new[] { r.MediumSerial.Length > 0 ? "S/N " + r.MediumSerial : "", r.MediumRegistration.Length > 0 ? "Nr. " + r.MediumRegistration : "" }.Where(s => s.Length > 0)));
                                C(r.Copies.Trim().Length > 0 ? r.Copies.Trim() : "1");
                                C(r.Witness);
                                C(r.Approver.Length > 0 ? r.Approver : "—");
                            }
                            t.Cell().ColumnSpan((uint)widths.Length).Border(0.5f).BorderColor("#9ca3af").Padding(3).Column(c =>
                            {
                                if (!main) c.Item().Text($"{r.RegistrationNumber} (continuare)").Bold();
                                if (state.Length > 0 && main) c.Item().Text(state).Bold().FontSize(9).FontColor("#b91c1c");
                                foreach (var line in files) c.Item().Text(line).FontSize(7);
                                if (notes && r.Notes.Length > 0) c.Item().Text("Observații: " + r.Notes).FontSize(7.5f);
                            });
                        }
                    });

                var body = rows.Take(rows.Count - 1).Select(r => (r, FileLines(r), true, true)).ToList();
                if (splitLast) body.Add((last, lastFiles[..^TailFiles], true, false));
                if (body.Count > 0) col.Item().Element(c => Table(c, true, body));
                // the signatures stay with the last row (or the last files of it); a huge text is let to break rather than not fit any page
                var tail = col.Item();
                if (last.Notes.Length + last.Source.Length + last.Destination.Length + last.Content.Length / 8 <= 2000) tail = tail.ShowEntire();
                tail.Column(k =>
                {
                    k.Item().Element(c => Table(c, body.Count == 0, [(last, splitLast ? lastFiles[^TailFiles..] : lastFiles, !splitLast, true)]));
                    k.Item().Element(Signatures);
                });
            });
            ReportFooter.Compose(page.Footer(), "transfers", $"LogAnalyzer {DfirInfo.ApplicationVersion}", null, LogAnalyzer.Dfir.Reporting.MarkingText.Line(marking));
        })).GeneratePdf(path);
    }

    /// <summary>What the head says the station is, by its edition (the posture it was built for).</summary>
    public static string StationKind(LogAnalyzer.Core.Services.Edition.StationPosture posture) => posture switch
    {
        LogAnalyzer.Core.Services.Edition.StationPosture.Standalone => "stație izolată (fără rețea)",
        LogAnalyzer.Core.Services.Edition.StationPosture.IsolatedNetwork => "rețea izolată (fără internet)",
        _ => "stație conectată",
    };

    /// <summary>One line per file with its own SHA-256; when the two lists of a row do not pair up, both are printed as they are and that is said.</summary>
    public static List<string> FileLines(TransferRow r)
    {
        var names = r.Content.Split("; ", StringSplitOptions.RemoveEmptyEntries);
        var hashes = r.Sha256.Split([';', ',', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (names.Length == hashes.Length) return names.Zip(hashes, (n, h) => $"{n} · SHA-256: {h}").ToList();
        return ["Conținut: " + r.Content, "SHA-256 (lista nu corespunde nume cu nume): " + string.Join(" ", hashes)];
    }

    /// <summary>SHA-256 of each file (hex, upper case) for the „Conținut și SHA-256” cell; a folder contributes all its files.</summary>
    public static List<(string Name, string Sha256, long Bytes)> HashFiles(IEnumerable<string> paths)
    {
        var list = new List<(string, string, long)>();
        foreach (var p in paths)
        {
            var files = Directory.Exists(p) ? Directory.EnumerateFiles(p, "*", SearchOption.AllDirectories) : File.Exists(p) ? [p] : [];
            foreach (var f in files)
            {
                using var s = File.OpenRead(f);
                list.Add((Directory.Exists(p) ? Path.GetRelativePath(Path.GetDirectoryName(p.TrimEnd('\\'))!, f) : Path.GetFileName(f), Convert.ToHexString(SHA256.HashData(s)), new FileInfo(f).Length));
            }
        }
        return list;
    }
}
