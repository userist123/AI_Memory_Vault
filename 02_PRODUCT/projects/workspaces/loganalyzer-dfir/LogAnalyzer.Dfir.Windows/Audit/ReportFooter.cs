using LogAnalyzer.Dfir.Case;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>
/// The footer shared by every case PDF (owner decisions 28 and 30): the marking, the chain head hashes, the "scop provizoriu, neconfirmat" label while the scope is
/// unconfirmed, then one line with what produced the report and the page numbers.
/// </summary>
public static class ReportFooter
{
    /// <summary>Test hook: called with (report kind, footer text) when a footer is composed. Per async flow, so parallel tests do not see each other's reports.</summary>
    public static readonly AsyncLocal<Action<string, string>?> Observer = new();

    /// <summary>
    /// What produced the report (legal research G2/G3, docs/dfir/RESEARCH_2026-10-11_PROBE_VALOARE_JURIDICA.md): the application and its version, the program
    /// file and its SHA-256 when it is one of the editions, the detection lists used (shipped or a signed data pack) and the time zone of the times with its UTC
    /// offset. Every page carries one line of it (<see cref="ShortLine"/>); the investigation report prints it whole once.
    /// </summary>
    public static IReadOnlyList<string> ProvenanceLines => ProvenanceFor(TimeZoneInfo.Local);

    public static IReadOnlyList<string> ProvenanceFor(TimeZoneInfo zone) =>
    [
        $"Generat de {Program.Value}",
        $"Liste de detecție: {LogAnalyzer.Dfir.Analysis.ShippedData.Description}",
        $"Fus orar al stației: {LogAnalyzer.Dfir.Language.RoText.ZoneName(zone, DateTimeOffset.Now)}",
    ];

    /// <summary>The footer's line: application, lists and zone together.</summary>
    public static string ShortLine(TimeZoneInfo zone) => string.Join(" · ", ProvenanceFor(zone).Select((l, i) => i == 0 ? l : char.ToLowerInvariant(l[0]) + l[1..]));

    /// <summary>Longest provenance line the layout is designed for; the test keeps every line under it.</summary>
    public const int MaxLineLength = 120;

    private static readonly string[] Editions = ["LogAnalyzer.Standalone", "LogAnalyzer.Retea", "LogAnalyzer.Internet"];

    /// <summary>"LogAnalyzer 1.0.0", with the program file and its SHA-256 only when <paramref name="processPath"/> is one of the editions (a host such as dotnet says nothing about the application).</summary>
    public static string ProgramText(string? processPath)
    {
        var name = $"LogAnalyzer {LogAnalyzer.Dfir.Model.DfirInfo.ApplicationVersion}";
        var file = Path.GetFileName(processPath ?? "");
        if (!Editions.Contains(Path.GetFileNameWithoutExtension(file), StringComparer.OrdinalIgnoreCase) && !Editions.Contains(file, StringComparer.OrdinalIgnoreCase)) return name;
        try { return $"{name}, {file} SHA-256 {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(processPath!)))[..16]}…"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"{name}, {file} (amprenta programului nu a putut fi citită)"; }
    }

    private static readonly Lazy<string> Program = new(() => ProgramText(Environment.ProcessPath));

    /// <param name="marking">WP18 S5: the marking line of <see cref="LogAnalyzer.Dfir.Reporting.MarkingText.Line"/>, printed first on every page.</param>
    /// <param name="zone">The zone the report's times are in; this computer's when not given.</param>
    public static void Compose(IContainer footer, string kind, string appLine, ReportSeal? seal, string? marking = null, TimeZoneInfo? zone = null)
    {
        var chain = seal ?? new ReportSeal(null, null);
        var lines = chain.Lines().ToList();
        if (!string.IsNullOrWhiteSpace(marking)) lines.Insert(0, marking);
        var provenance = ShortLine(zone ?? TimeZoneInfo.Local);
        // the callers' line starts with the application and its version, which the provenance already says
        var app = $"LogAnalyzer {LogAnalyzer.Dfir.Model.DfirInfo.ApplicationVersion}";
        var rest = appLine.StartsWith(app, StringComparison.Ordinal) ? appLine[app.Length..].TrimStart(' ', '·') : appLine;
        Observer.Value?.Invoke(kind, string.Join("\n", lines.Append(provenance)));
        // At most four lines: the marking; both chain heads; the provisional-scope label; what produced the report, with the page number.
        footer.Column(col =>
        {
            if (!string.IsNullOrWhiteSpace(marking))
            {
                var m = col.Item().AlignCenter().Text(marking).FontSize(7.5f);
                if (marking == LogAnalyzer.Dfir.Reporting.MarkingText.None) m.FontColor("#64748b"); else m.Bold().FontColor("#b91c1c");
            }
            var heads = chain.Anchor is { } a
                ? $"{(a.CustodySeq == 0 ? "Custodie: nicio înregistrare în caz" : $"Custodie, ultima înregistrare nr. {a.CustodySeq}: {a.CustodyHead}")} · audit, ultima înregistrare nr. {a.AuditSeq}: {a.AuditHead}"
                : chain.Lines()[0];
            col.Item().AlignCenter().Text(heads).FontSize(5.2f).FontColor("#64748b");
            if (chain.ScopeNote is { Length: > 0 } note) col.Item().AlignCenter().Text(note).Bold().FontSize(5.8f).FontColor("#b91c1c");
            col.Item().AlignCenter().Text(t =>
            {
                t.DefaultTextStyle(x => x.FontSize(5.5f).FontColor("#64748b"));
                t.Span($"{provenance}{(rest.Length > 0 ? " · " + rest : "")} · pagina ");
                t.CurrentPageNumber();
                t.Span(" / ");
                t.TotalPages();
            });
        });
    }
}
