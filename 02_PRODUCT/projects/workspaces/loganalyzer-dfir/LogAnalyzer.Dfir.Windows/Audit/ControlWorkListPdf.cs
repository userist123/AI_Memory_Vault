using System.Globalization;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Core.Services;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>
/// „Lista neconformităților pentru stabilirea măsurilor (document de lucru)”: what is printed BEFORE the measures are agreed. It is not the report: it says so
/// at the top and the bottom of every page, has no signature field, is not saved with the reports and is never searched for by anything that looks for one.
/// </summary>
public static class ControlWorkListPdf
{
    public const string Banner = "DOCUMENT DE LUCRU — nu este raportul pentru procesul-verbal";
    public const string Title = "Lista neconformităților pentru stabilirea măsurilor (document de lucru)";
    /// <summary>Not a CONTROL_* folder: previous controls and the report consumers never look here.</summary>
    public const string Folder = "Documente_de_lucru";

    /// <summary>Tests: receives every text printed, in order (async-local).</summary>
    public static readonly AsyncLocal<Action<string>?> TextObserver = new();

    public static string PathFor(string caseRoot, string host, DateTimeOffset now)
    {
        var safe = string.Concat((host ?? "").Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var stem = Path.Combine(caseRoot, "Control", Folder, $"Lista_de_lucru_neconformitati_{safe}_{now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture)}");
        var path = stem + ".pdf";
        for (int n = 2; File.Exists(path); n++) path = $"{stem}_{n}.pdf";   // a list already printed is never overwritten
        return path;
    }

    /// <summary>The evidence in one sentence: the first sentence of what the check found; the rest stays in the control.</summary>
    public static string FirstSentence(string detail)
    {
        var t = (detail ?? "").Trim();
        for (int i = 0; i + 2 < t.Length; i++)
            if (t[i] == '.' && t[i + 1] == ' ' && char.IsUpper(t[i + 2])) return t[..(i + 1)] + " (…)";
        return t;
    }

    public static void Write(string path, ControlReport r, IReadOnlyList<CorrectiveAction> actions, string marking, ReportSeal? seal)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var markingLine = LogAnalyzer.Dfir.Reporting.MarkingText.Line(marking);
        var f = r.Facts;
        var checks = r.Checks.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var open = actions.Where(a => a.State == CorrectiveState.Deschisa).ToList();
        string Say(string s) { TextObserver.Value?.Invoke(s); return s; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(26);
            page.DefaultTextStyle(x => x.FontSize(8.5f).FontFamily("Segoe UI").FontColor("#1e293b"));
            page.Header().Column(h =>
            {
                h.Item().AlignCenter().Text(markingLine).Bold().FontSize(8).FontColor("#b91c1c");
                h.Item().AlignCenter().Text(Say(Banner)).Bold().FontSize(11).FontColor("#b91c1c");
                h.Item().Text(Say(Title)).Bold().FontSize(13).FontColor("#0f172a");
                h.Item().Text(Say($"Stația {f.Host} · control din {ReportClock.Stamp(f.CollectedUtc)} · " +
                                  LogAnalyzer.Dfir.Language.RoText.CountFem(open.Count, "neconformitate deschisă", "neconformități deschise"))).FontSize(8).FontColor("#64748b");
                h.Item().PaddingVertical(4).LineHorizontal(1).LineColor("#0f172a");
            });
            page.Content().Table(t =>
            {
                t.ColumnsDefinition(c => { c.RelativeColumn(2.6f); c.RelativeColumn(2.6f); c.RelativeColumn(1.3f); c.RelativeColumn(1.1f); });
                t.Header(h =>
                {
                    foreach (var head in new[] { "Neconformitatea și ce s-a găsit", "Măsura", "Responsabil", "Termen" })
                        h.Cell().Background("#e2e8f0").Border(0.5f).BorderColor("#64748b").Padding(3).Text(head).Bold().FontSize(8);
                });
                foreach (var a in open)
                {
                    checks.TryGetValue(a.CheckId, out var check);
                    // one row is never split between two pages
                    IContainer Cell() => t.Cell().Border(0.5f).BorderColor("#94a3b8").ShowEntire().Padding(4).MinHeight(36);
                    Cell().Column(c =>
                    {
                        c.Item().Text(Say($"{a.CheckId} · {a.Title}")).Bold();
                        c.Item().Text(Say(check is null ? a.Note : FirstSentence(check.Detail))).FontSize(7.5f);
                    });
                    var proposal = check?.Recommendation.Trim() ?? "";
                    Cell().Column(c =>
                    {
                        if (!string.IsNullOrWhiteSpace(a.Measure) && !a.Proposed) c.Item().Text(Say(a.Measure.Trim()));
                        else if (a.Proposed || proposal.Length > 0)
                        {
                            c.Item().Text(Say("Propunerea aplicației, neacceptată:")).Italic().FontSize(7).FontColor("#b45309");
                            c.Item().Text(Say(a.Proposed ? a.Measure.Trim() : proposal)).Italic();
                        }
                    });
                    Cell().Text(Say(a.Responsible.Trim()));
                    Cell().Text(Say(a.Deadline.Trim()));
                }
            });
            page.Footer().Column(c =>
            {
                c.Item().AlignCenter().Text(Say(Banner)).Bold().FontSize(9).FontColor("#b91c1c");
                ReportFooter.Compose(c.Item(), "control-worklist", $"LogAnalyzer {DfirInfo.ApplicationVersion} · {f.Host}", seal, markingLine);
            });
        })).Named(Title).GeneratePdf(path);
    }
}
