using System.Globalization;
using System.Text;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Core.Services;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Windows.Registers;

/// <summary>What the printout says about the register file: its SHA-256 and whether the register audit chain confirms it (planner #10 item 2).</summary>
public sealed record RegisterIntegrity(string Sha256, string AuditLine);

/// <summary>
/// The shared printed register (planner #10 item 2; ORNISS model, e.g. Anexa 14 for interventions): any <see cref="IRegisterData"/> printed from its title,
/// column headers and rows. Landscape A4, organisation header from the report header profile, the manual marking in the header and on every footer, an optional
/// period on the "Date" column, the SHA-256 of the register file with its audit state, and the signature lines. Long cells wrap; every row is printed.
/// </summary>
public static class RegisterReportPdf
{
    /// <summary>Footer kind observed by <see cref="ReportFooter.Observer"/>.</summary>
    public static string FooterKind(IRegisterData register) => "register-" + register.Kind;

    /// <summary>Tests: receives every printed line (title, period, SHA-256 line, headers, one line per row with the cells joined by " | ") (async-local).</summary>
    public static readonly AsyncLocal<Action<string>?> TextObserver = new();

    /// <summary>The column a period applies to: the one called "Date", when the register has it.</summary>
    public static int DateColumn(IRegisterData register)
    {
        for (int i = 0; i < register.Columns.Count; i++) if (string.Equals(register.Columns[i], "Date", StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }

    /// <summary>SHA-256 of the file and whether the last audit line of this register names the same hash (and the chain verifies). Never throws on a missing file.</summary>
    public static RegisterIntegrity Integrity(string registerPath, IRegisterData register)
    {
        try
        {
            if (!File.Exists(registerPath)) return new("", (register.Cells().Count > 0 ? NotTheFile + ". " : "") + "Registrul nu are încă un fișier salvat; nu există SHA-256 și nici intrare în jurnalul de audit.");
            if (!SameRows(registerPath, register)) return new("", NotTheFile + ": rândurile tipărite diferă de cele din fișierul registrului; nu se dă nicio amprentă SHA-256 pentru ele.");
            var sha = Hashing.Sha256File(registerPath);
            var auditPath = RegisterStore.AuditPathFor(registerPath);
            if (!File.Exists(auditPath)) return new(sha, "Jurnalul de audit al registrelor nu există lângă fișier: potrivirea nu poate fi confirmată.");
            var verification = RegisterStore.VerifyAudit(registerPath);
            var lines = Encoding.UTF8.GetString(LogAnalyzer.Dfir.Case.HashChain.ReadAllShared(auditPath)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
            var last = lines.LastOrDefault(l => l.Contains($"\"{register.Kind}\"", StringComparison.Ordinal));
            var matches = last is not null && last.Contains(sha, StringComparison.OrdinalIgnoreCase);
            var chain = verification.Status == LogAnalyzer.Dfir.Case.ChainStatus.Valid ? "lanțul jurnalului este valid" : "lanțul jurnalului NU este confirmat valid (" + verification.Message + ")";
            return new(sha, (matches ? "SHA-256 coincide cu ultima intrare din jurnalul de audit al registrelor" : "SHA-256 NU coincide cu ultima intrare din jurnalul de audit al registrelor (fișier modificat în afara aplicației sau nesalvat)") + "; " + chain + ".");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new("", "Fișierul registrului nu a putut fi citit pentru SHA-256: " + ErrorText.Of(ex));
        }
    }

    public const string NotTheFile = "Conține rânduri nesalvate: nu este conținutul fișierului";

    /// <summary>The rows to be printed are the rows of the file; a file that cannot be read as this register gives „not the same”.</summary>
    private static bool SameRows(string path, IRegisterData register)
    {
        try
        {
            if (System.Text.Json.JsonSerializer.Deserialize(Encoding.UTF8.GetString(LogAnalyzer.Dfir.Case.HashChain.ReadAllShared(path)).TrimStart('\uFEFF'), register.GetType(), Json.Options) is not IRegisterData file) return false;
            file.SetCells(file.Cells());   // the same stored form as the table (dates, spaces)
            var a = file.Cells().Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
            var b = register.Cells().Where(r => r.Any(c => !string.IsNullOrWhiteSpace(c))).ToList();
            return a.Count == b.Count && a.Zip(b).All(p => p.First.SequenceEqual(p.Second, StringComparer.Ordinal));
        }
        catch (System.Text.Json.JsonException) { return false; }
    }

    public static void Write(string path, IRegisterData register, ReportHeaderProfile header, string marking, string? title = null, Func<string, string>? label = null,
                             DateTime? from = null, DateTime? to = null, RegisterIntegrity? integrity = null)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        label ??= c => c;
        var columns = register.Columns.Select(label).ToList();
        var dateCol = DateColumn(register);
        var rows = register.Cells().Where(r =>
        {
            if (dateCol < 0 || (from is null && to is null) || dateCol >= r.Length || ParseDate(r[dateCol]) is not { } d) return true;   // an unreadable date is kept, never dropped silently
            return (from is null || d >= from) && (to is null || d <= to);
        }).ToList();
        // a clearance that ended is marked on the paper; the stored cells stay as they are
        if (register is UsersRegister)
        {
            int until = register.Columns.ToList().IndexOf("ClearanceValidTo");
            var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(DateTimeOffset.Now, StationClock.Romania).DateTime);
            rows = rows.Select(r => until < r.Length && ParseDate(r[until]) is { } end && DateOnly.FromDateTime(end) < today
                ? r.Select((c, i) => i == until ? c + " (EXPIRATĂ)" : c).ToArray() : r).ToList();
        }
        var printTitle = title ?? register.Title.ToUpperInvariant();
        // a marking longer than one line is printed whole once, above the table; every page carries its beginning, so that the header and the footer leave room for the rows
        var typed = (marking ?? "").Trim();
        var wholeMarking = typed.Length > MarkingOnEveryPage ? $"Marcajul întreg: {typed} ({MarkingText.Note})" : "";
        var markingLine = MarkingText.Line(wholeMarking.Length > 0 ? typed[..MarkingOnEveryPage].TrimEnd() + "…" : typed);
        var period = from is not null || to is not null ? $" · perioada {(from is null ? "…" : from.Value.ToString("yyyy-MM-dd"))} – {(to is null ? "…" : to.Value.ToString("yyyy-MM-dd"))}" : "";
        var shaLine = integrity is null ? "SHA-256 al fișierului registrului: neinclus în această tipăritură." :
            (integrity.Sha256.Length > 0 ? $"SHA-256 al fișierului registrului: {integrity.Sha256}. " : "") + integrity.AuditLine;
        var obs = TextObserver.Value;
        obs?.Invoke(printTitle); obs?.Invoke(period); if (wholeMarking.Length > 0) obs?.Invoke(wholeMarking); obs?.Invoke(shaLine); obs?.Invoke(string.Join(" | ", columns));
        foreach (var r in rows) obs?.Invoke(string.Join(" | ", columns.Select((_, i) => i < r.Length ? r[i] : "")));

        var weights = ColumnWidths(columns, rows);

        Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.Margin(22);
            page.DefaultTextStyle(x => x.FontSize(8).FontFamily("Segoe UI").FontColor("#111827"));
            page.Header().Column(h =>
            {
                h.Item().AlignCenter().Text(markingLine).Bold().FontSize(10).FontColor("#b91c1c");
                if (header.Unit.Length > 0) h.Item().AlignCenter().Text(header.Unit).Bold().FontSize(11);
                if (header.Structure.Length > 0) h.Item().AlignCenter().Text(header.Structure).FontSize(9);
                h.Item().AlignCenter().Text(printTitle).Bold().FontSize(12);
                h.Item().AlignCenter().Text($"Generat {StationClock.Romanian(DateTimeOffset.Now, "yyyy-MM-dd HH:mm")}, ora României, pe {Environment.MachineName} · {LogAnalyzer.Dfir.Language.RoText.Count(rows.Count, "înregistrare", "înregistrări")}{period}").FontSize(7.5f).FontColor("#4b5563");
                foreach (var f in header.ExtraFields.Where(f => f.Label.Length > 0)) h.Item().AlignCenter().Text($"{f.Label}: {f.Value}").FontSize(7.5f);
                h.Item().PaddingTop(4).LineHorizontal(1).LineColor("#111827");
            });
            page.Content().PaddingVertical(6).Column(col =>
            {
                col.Spacing(6);
                if (wholeMarking.Length > 0) col.Item().Text(wholeMarking).Bold().FontColor("#b91c1c");
                col.Item().Text(shaLine).FontSize(7.5f).FontColor("#4b5563");
                void Table(IContainer box, bool withHeader, IEnumerable<string[]> part) => box.Table(t =>
                {
                    t.ColumnsDefinition(cd => { foreach (var w in weights) cd.RelativeColumn(w); });
                    if (withHeader)
                        t.Header(hd => { foreach (var h in columns) hd.Cell().Background("#e5e7eb").Border(0.5f).BorderColor("#6b7280").Padding(3).Text(h).Bold().FontSize(7.5f); });
                    foreach (var r in part)
                        for (int i = 0; i < columns.Count; i++)
                            t.Cell().Border(0.5f).BorderColor("#9ca3af").Padding(3).Text(i < r.Length ? r[i] : "");
                });
                void Signatures(IContainer box) => box.PaddingTop(28).Row(rw =>
                {
                    foreach (var s in new[] { "Întocmit", "Verificat", "Aprobat" })
                        rw.RelativeItem().PaddingHorizontal(10).Column(c =>
                        {
                            c.Item().LineHorizontal(0.7f);
                            c.Item().AlignCenter().Text(s).Bold().FontSize(8);
                            c.Item().AlignCenter().Text("Grad, nume, semnătură, data").FontSize(7).FontColor("#4b5563");
                        });
                });
                if (rows.Count == 0)
                {
                    col.Item().Element(c => Table(c, true, rows));
                    col.Item().Text("Nu există înregistrări" + (period.Length > 0 ? " în perioada aleasă." : ".")).FontColor("#4b5563");
                    col.Item().ShowEntire().Element(Signatures);
                    return;
                }
                // the signatures never stand alone on a page, nor does one row with them: the last rows stay with them (one higher than a page is let to break). Never ShowEntire here: what is
                // higher than a page there stops the whole printout; PreventPageBreak moves it to the next page and lets it go on
                int kept = TailRows(rows, weights);
                if (rows.Count > kept) col.Item().Element(c => Table(c, true, rows.Take(rows.Count - kept)));
                var tail = col.Item();
                if (rows.TakeLast(kept).Sum(r => RowHeight(r, weights)) <= TailRoom) tail = tail.PreventPageBreak();
                tail.Column(k =>
                {
                    k.Item().Element(c => Table(c, rows.Count == kept, rows.Skip(rows.Count - kept)));
                    k.Item().PreventPageBreak().Element(Signatures);
                });
            });
            ReportFooter.Compose(page.Footer(), FooterKind(register), $"LogAnalyzer {DfirInfo.ApplicationVersion}", null, markingLine, StationClock.Romania);
        })).Named(printTitle).GeneratePdf(path);
    }

    /// <summary>The longest marking printed on every page (one line of the header).</summary>
    internal const int MarkingOnEveryPage = 120;

    /// <summary>What the last rows may take of a page (points): A4 landscape without the margins, the header, the footer, the names of the columns and the signatures.</summary>
    private const float TailRoom = 300f;

    /// <summary>
    /// How many of the last rows stay with the signatures: three, fewer when together they would not fit a page. What counts is how high they are printed, not how long their text is: 250
    /// characters in a narrow column take a third of a page.
    /// </summary>
    public static int TailRows(IReadOnlyList<string[]> rows, IReadOnlyList<float>? widths = null)
    {
        widths ??= rows[^1].Select(_ => 1f).ToArray();
        int kept = 1;
        float height = RowHeight(rows[^1], widths);
        while (kept < 3 && kept < rows.Count && (height += RowHeight(rows[^(kept + 1)], widths)) <= TailRoom) kept++;
        return kept;
    }

    /// <summary>About how high a row is printed (points): the lines of its fullest cell, a character of 4.6 pt and a line of 10.7 pt (8 pt text; words do not fill a line to its end).</summary>
    private static float RowHeight(string[] row, IReadOnlyList<float> widths)
    {
        float scale = 798f / widths.Sum();
        int lines = 1;
        for (int i = 0; i < widths.Count && i < row.Length; i++)
        {
            float perLine = Math.Max(1f, (widths[i] * scale - 7f) / 4.6f * 0.8f);
            lines = Math.Max(lines, row[i].Split('\n').Sum(p => Math.Max(1, (int)Math.Ceiling(p.Length / perLine))));
        }
        return lines * 10.7f + 7f;
    }

    /// <summary>
    /// Column widths in points (A4 landscape, 798 pt): first each column gets what its longest word needs, so that no word is broken in the middle, then the rest
    /// is shared by the length of the header and of the content.
    /// </summary>
    internal static float[] ColumnWidths(IReadOnlyList<string> columns, IReadOnlyList<string[]> rows)
    {
        static int Longest(string s) => s.Split([' ', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries).Select(w => w.Length).DefaultIfEmpty(0).Max();
        var need = columns.Select((h, i) => Math.Min(22, Math.Max(Longest(h), rows.Count == 0 ? 0 : rows.Max(r => i < r.Length ? Longest(r[i]) : 0))) * 4.6f + 8f).ToArray();
        var share = columns.Select((h, i) => (float)Math.Clamp(Math.Max(h.Length * 0.6, rows.Count == 0 ? 0 : rows.Max(r => i < r.Length ? Math.Min(r[i].Length, 40) : 0) * 0.8), 5, 30)).ToArray();
        var rest = Math.Max(0f, 798f - need.Sum());
        return need.Select((n, i) => n + rest * share[i] / share.Sum()).ToArray();
    }

    private static DateTime? ParseDate(string? s) =>
        DateTime.TryParseExact((s ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
}
