using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Core.Services;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>Generic PDF for a list of checks plus optional tables (domain inventory, user investigation, e-mail analysis).</summary>
public static class ChecksReportPdf
{
    /// <param name="EmptyText">Printed under the title of a table with no rows; null leaves an empty table out. Give it only for a source that was read.</param>
    /// <param name="Total">How many rows there are, when the caller passes only the first ones.</param>
    public sealed record Table(string Title, string[] Headers, IReadOnlyList<string[]> Rows, string? EmptyText = null, int? Total = null);

    /// <summary>The most rows one table prints; the title says when there are more.</summary>
    public const int MaxRows = 3000;

    /// <summary>Tests: receives every printed note and table heading (async-local).</summary>
    public static readonly AsyncLocal<Action<string>?> TextObserver = new();

    public static string Heading(Table t)
    {
        var printed = Math.Min(t.Rows.Count, MaxRows);
        var total = Math.Max(t.Total ?? t.Rows.Count, t.Rows.Count);
        return $"{t.Title}: {RoText.Count(total, "rând", "rânduri")}" +
               (printed < total ? $"; sunt tipărite numai primele {RoText.Count(printed, "rând", "rânduri")}" : "");
    }

    /// <summary>Without a case there is no chain to anchor: the footer says so.</summary>
    public static void Write(string path, string title, string subtitle, IReadOnlyList<ControlCheck> checks, IReadOnlyList<string> notes, params Table[] tables) =>
        Write(path, title, subtitle, null, checks, notes, tables);

    /// <param name="seal">Chain head hashes and scope label of the case the report belongs to (decisions 28, 30).</param>
    public static void Write(string path, string title, string subtitle, LogAnalyzer.Dfir.Case.ReportSeal? seal, IReadOnlyList<ControlCheck> checks, IReadOnlyList<string> notes, params Table[] tables) =>
        Write(path, title, subtitle, seal, null, checks, notes, tables);

    /// <param name="marking">The case's classification marking, typed by the operator; printed in the header and every footer. Null/empty prints "fără marcaj introdus".</param>
    public static void Write(string path, string title, string subtitle, LogAnalyzer.Dfir.Case.ReportSeal? seal, string? marking, IReadOnlyList<ControlCheck> checks, IReadOnlyList<string> notes, params Table[] tables) =>
        Write(path, title, subtitle, seal, marking, (ReportHeaderProfile?)null, checks, notes, tables);

    /// <param name="header">The unit's report header. When given, the report carries it and ends with the signature lines.</param>
    public static void Write(string path, string title, string subtitle, LogAnalyzer.Dfir.Case.ReportSeal? seal, string? marking, ReportHeaderProfile? header, IReadOnlyList<ControlCheck> checks, IReadOnlyList<string> notes, params Table[] tables)
    {
        var markingLine = LogAnalyzer.Dfir.Reporting.MarkingText.Line(marking);
        QuestPDF.Settings.License = LicenseType.Community;
        var obs = TextObserver.Value;
        List<string> unit = header is null ? [] :
            [.. new[] { header.Unit, header.Structure }.Concat(header.ExtraFields.Where(f => f.Label.Length > 0).Select(f => $"{f.Label}: {f.Value}")).Where(s => s.Length > 0)];
        foreach (var line in unit.Concat(notes)) obs?.Invoke(line);
        foreach (var t in tables)
        {
            if (t.Rows.Count > 0) obs?.Invoke(Heading(t));
            else if (t.EmptyText is not null) { obs?.Invoke(t.Title); obs?.Invoke(t.EmptyText); }
        }
        if (header is not null) obs?.Invoke(header.SignatureLeft + " | " + header.SignatureRight);
        Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(26);
            page.DefaultTextStyle(x => x.FontSize(8.5f).FontFamily("Segoe UI").FontColor("#1e293b"));
            page.Header().Column(h =>
            {
                h.Item().AlignCenter().Text(markingLine).Bold().FontSize(8).FontColor("#b91c1c");
                foreach (var line in unit) h.Item().AlignCenter().Text(line).FontSize(9);
                h.Item().Text(title).Bold().FontSize(14).FontColor("#0f172a");
                h.Item().Text($"{subtitle} · generat {ReportClock.Stamp(DateTimeOffset.Now)} pe {Environment.MachineName}").FontSize(7.5f).FontColor("#64748b");
                h.Item().PaddingTop(4).LineHorizontal(1).LineColor("#0f172a");
            });
            page.Content().PaddingVertical(8).Column(col =>
            {
                col.Spacing(6);
                foreach (var n in notes) col.Item().Text("• " + n);
                foreach (var c in checks)
                    col.Item().Border(0.5f).BorderColor("#cbd5e1").Padding(5).Column(cc =>
                    {
                        cc.Item().Text($"{ControlReportPdf.StatusText(c.Status)} · {c.Id} · {c.Title}").Bold();
                        cc.Item().Text(c.Detail);
                        foreach (var e in c.Evidence.Take(40)) cc.Item().Text("– " + e).FontSize(7).FontColor("#64748b");
                        if (c.Evidence.Count > 40) cc.Item().Text($"Sunt tipărite primele 40 de probe din {c.Evidence.Count}; restul sunt în dosarul cazului.").FontSize(7).Italic();
                        if (c.Recommendation.Length > 0) cc.Item().Text("Recomandare: " + c.Recommendation).FontSize(7.5f).Italic();
                    });
                foreach (var t in tables)
                {
                    if (t.Rows.Count == 0)
                    {
                        if (t.EmptyText is null) continue;
                        col.Item().Text(t.Title).Bold().FontSize(10.5f);
                        col.Item().Text(t.EmptyText);
                        continue;
                    }
                    col.Item().Text(Heading(t)).Bold().FontSize(10.5f);
                    col.Item().Table(tb =>
                    {
                        tb.ColumnsDefinition(cd => { foreach (var _ in t.Headers) cd.RelativeColumn(); });
                        foreach (var h in t.Headers) tb.Cell().Background("#e2e8f0").Padding(2).Text(h).Bold().FontSize(7.5f);
                        foreach (var row in t.Rows.Take(MaxRows))
                            foreach (var cell in row) tb.Cell().BorderBottom(0.3f).BorderColor("#cbd5e1").Padding(2).Text(cell ?? "").FontSize(7);
                    });
                }
                if (header is not null)
                    col.Item().PaddingTop(28).ShowEntire().Row(rw =>
                    {
                        foreach (var s in new[] { header.SignatureLeft, header.SignatureRight })
                            rw.RelativeItem().PaddingHorizontal(14).Column(c =>
                            {
                                c.Item().LineHorizontal(0.7f);
                                c.Item().AlignCenter().Text(s).Bold();
                                c.Item().AlignCenter().Text("Grad, nume, semnătură, data").FontSize(7).FontColor("#4b5563");
                            });
                    });
            });
            ReportFooter.Compose(page.Footer(), "checks", $"LogAnalyzer {DfirInfo.ApplicationVersion}", seal, markingLine);
        })).Named(title).GeneratePdf(path);
    }
}
