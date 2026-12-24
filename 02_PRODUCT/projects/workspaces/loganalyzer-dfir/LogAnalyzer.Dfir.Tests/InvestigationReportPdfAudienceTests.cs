using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using Xunit.Abstractions;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The report written for a person who is not a specialist (tester T5, points 1, 11, 24 and 30): „Pentru conducere” is short and keeps every fact and number of the full report; the page
/// numbers it prints are the pages where the findings are. Read on the demonstration case, from the produced PDF. Synthetic data only.
/// </summary>
public sealed class InvestigationReportPdfAudienceTests(DemoFixture demo, ITestOutputHelper output) : IClassFixture<DemoFixture>
{
    private static readonly object Gate = new();
    private static readonly Dictionary<ReportAudience, (string Text, IReadOnlyList<PdfPage> Pages)> Written = [];

    /// <summary>What the report printed and the text of each page of the PDF, written once per audience.</summary>
    private (string Text, IReadOnlyList<PdfPage> Pages) Report(ReportAudience audience)
    {
        lock (Gate)
        {
            if (Written.TryGetValue(audience, out var done)) return done;
            var file = Path.Combine(Path.GetTempPath(), "ladfir_audience_" + Guid.NewGuid().ToString("N") + ".pdf");
            var text = "";
            InvestigationReportPdf.TextObserver.Value = t => text = t;
            try
            {
                InvestigationReportPdf.Write(demo.Result, file, DemoStory.Marking, audience: audience);
                var pages = PdfPages.Read(File.ReadAllBytes(file));
                // the maintainers look at the same document: LA_REPORT_OUT names the folder that keeps a copy
                if (Environment.GetEnvironmentVariable("LA_REPORT_OUT") is { Length: > 0 } keep) { Directory.CreateDirectory(keep); File.Copy(file, Path.Combine(keep, $"raport_{audience}.pdf"), true); File.WriteAllText(Path.Combine(keep, $"raport_{audience}.txt"), text); }
                return Written[audience] = (text, pages);
            }
            finally { InvestigationReportPdf.TextObserver.Value = null; File.Delete(file); }
        }
    }

    private static readonly Regex Number = new(@"\bF-\d{4}\b");
    private static string Tight(string s) => Regex.Replace(s, @"\s+", "");

    [Fact]
    public void The_report_for_the_management_has_at_most_six_pages_and_begins_with_the_conclusion_and_the_measures()
    {
        var (text, pages) = Report(ReportAudience.Management);
        output.WriteLine($"{pages.Count} pagini");
        Assert.InRange(pages.Count, 1, 6);
        int at = -1;
        foreach (var heading in new[] { "Concluzie pe scurt", InvestigationReportPdfShort.MeasuresHeading, "Surse lipsă sau incomplete", InvestigationReportText.MistakesHeading, InvestigationReportPdfShort.WhereHeading })
        {
            int next = text.IndexOf("\n" + heading, at + 1, StringComparison.Ordinal);
            if (next < 0) next = Regex.Match(text[(at + 1)..], @"\n\d+\. " + Regex.Escape(heading)) is { Success: true } m ? at + 1 + m.Index : -1;
            Assert.True(next > at, "lipsește sau nu este la locul lui: " + heading);
            at = next;
        }
        // page 1 can be read alone: the conclusion and what to do
        foreach (var whole in new[] { "Concluzie pe scurt", "Ce înseamnă pentru dumneavoastră", "doar ca material de lucru." })
            Assert.True(Tight(pages[0].Text).Contains(Tight(whole), StringComparison.Ordinal), $"nu este pe pagina 1: {whole}\n--- pagina 1\n{pages[0].Text}\n--- pagina 2\n{pages[1].Text}");
    }

    /// <summary>Between midnight and two (three in summer) the day of the case is not that of UTC and every hour of the header is written with both dates.</summary>
    [Fact]
    public void The_first_page_is_as_whole_in_a_report_made_after_midnight()
    {
        var night = LogAnalyzer.Dfir.Case.PreReportCheck.ForCase(demo.Result.Case) with { AtUtc = new DateTimeOffset(2026, 12, 23, 22, 43, 0, TimeSpan.Zero) };
        var file = Path.Combine(Path.GetTempPath(), "ladfir_audience_" + Guid.NewGuid().ToString("N") + ".pdf");
        try
        {
            InvestigationReportPdf.Write(demo.Result, file, DemoStory.Marking, audience: ReportAudience.Management, preCheck: night);
            var pages = PdfPages.Read(File.ReadAllBytes(file));
            Assert.Contains("la 2026-12-24 00:43 (UTC 2026-12-23 22:43): ", pages[0].Text);   // on one line, without the name of the case, which stands two lines above
            Assert.Contains(Tight("doar ca material de lucru."), Tight(pages[0].Text));
        }
        finally { File.Delete(file); }
    }

    [Theory]
    [InlineData(ReportAudience.Management)]
    [InlineData(ReportAudience.Audit)]
    public void The_short_findings_have_no_command_no_registry_key_no_hash_and_no_code_name(ReportAudience audience)
    {
        var text = Report(audience).Text;
        // the evidence annex and the lists of the audit report are its own sections; the findings and what follows them are not
        int from = Regex.Match(text, @"\n\d+\. " + Regex.Escape(InvestigationReportText.MistakesHeading)).Index;
        int to = audience == ReportAudience.Management ? text.Length : Regex.Match(text, @"\n\d+\. Elemente de probă colectate").Index;
        Assert.True(from > 0 && to > from, $"{from} {to}");
        foreach (var part in new[] { text[from..to], audience == ReportAudience.Management ? text : "" })
            foreach (var line in part.Split('\n'))
                Assert.False(Regex.IsMatch(line, @"\$env:|PowerShell:|\breg (?:load|query)|\bHK(?:LM|CU|U)\b|\bMITRE\b|\bT\d{4}(?:\.\d{3})?\b|\bEV-\d+|EventRecordID|\b[0-9A-Fa-f]{32,}\b|Get-FileHash|\bAF\d{2}\b|ControlSet|NTUSER|\bS-1-5-"), line);
    }

    [Theory]
    [InlineData(ReportAudience.Management)]
    [InlineData(ReportAudience.Audit)]
    public void Every_finding_of_the_full_report_has_its_number_in_the_short_one_and_nothing_is_only_in_the_short_one(ReportAudience audience)
    {
        var full = Report(ReportAudience.Everything).Text;
        var brief = Report(audience).Text;
        foreach (var f in demo.Result.Findings) Assert.Contains(f.FindingId, brief);
        Assert.Empty(Number.Matches(brief).Select(m => m.Value).Except(Number.Matches(full).Select(m => m.Value)));
        // the same story, the same time and the same gravity, finding by finding
        var story = new Regex(@"^Ce s-a întâmplat: (?<s>.+)$", RegexOptions.Multiline);
        var told = story.Matches(brief).Select(m => m.Groups["s"].Value).ToList();
        Assert.True(told.Count >= 10, $"{told.Count} cartonașe");
        // a folder named with a variable in the command is told in words; the full report keeps the command
        Assert.Contains("„$env:USERPROFILE\\", full);
        Assert.DoesNotContain("$env:", brief);
        foreach (var s in told) Assert.Contains(s, InvestigationReportPdfShort.FoldersInWords(full));
        foreach (Match card in Regex.Matches(brief, @"^Când: (?<w>.+)\n(?:.+\n)*?Constatarea: (?<id>F-\d{4}) · gravitate (?<g>\p{L}+)", RegexOptions.Multiline))
        {
            var f = demo.Result.Findings.Single(x => x.FindingId == card.Groups["id"].Value);
            Assert.Equal(LogAnalyzer.Dfir.Language.RoLabels.Severity(f.Severity).ToLowerInvariant(), card.Groups["g"].Value);
            // the full report tells the time of a chain at each of its steps: the first and the last of them are the ends of the time printed here
            foreach (var when in f.RuleId == "INCIDENT-CHAIN" ? card.Groups["w"].Value.Split(" – ") : [card.Groups["w"].Value]) Assert.Contains(when, full);
        }
        // the numbers of page 1 are the same
        foreach (var pattern in new[] { @"Reverificarea probelor înainte de raport.*?: (\d+ OK · \d+ modificate · \d+ lipsă)", @"(\d+ CRITICE)", @"(\d+ RIDICATE.*)", @"(\d+ MEDII)", @"([\d.]+ EVENIMENTE)", @"(\d+ SURSE LIPSĂ SAU INCOMPLETE)", @"^(Verificare: .+)$" })
            Assert.Equal(Regex.Match(full, pattern, RegexOptions.Multiline).Groups[1].Value, Regex.Match(brief, pattern, RegexOptions.Multiline).Groups[1].Value);
    }

    [Fact]
    public void Every_card_of_the_short_report_says_what_when_how_sure_what_to_do_and_its_number()
    {
        var text = Report(ReportAudience.Management).Text;
        int cards = Regex.Count(text, "(?m)^Ce s-a întâmplat: ");
        foreach (var label in new[] { "Când: ", "Cât de sigur: ", "Ce faceți: ", "Constatarea: F-" }) Assert.Equal(cards, Regex.Count(text, "(?m)^" + label));
    }

    [Fact]
    public void A_measure_is_written_once_and_the_numbers_after_it_are_findings_of_the_case()
    {
        var text = Report(ReportAudience.Management).Text;
        var section = text[text.IndexOf(". " + InvestigationReportPdfShort.MeasuresHeading + "\n", StringComparison.Ordinal)..];
        section = section[..section.IndexOf("\nScop", StringComparison.Ordinal)];
        var measures = Regex.Matches(section, @"(?m)^\d+\) (?<t>.+?)(?: \((?<ids>F-[^()]+)\))?$").Select(m => (Text: m.Groups["t"].Value, Ids: m.Groups["ids"].Value)).ToList();
        output.WriteLine(string.Join("\n", measures));
        Assert.True(measures.Count >= 5, $"{measures.Count} măsuri");
        Assert.Equal(measures.Count, measures.Select(m => m.Text).Distinct(StringComparer.Ordinal).Count());
        var known = demo.Result.Findings.Select(f => f.FindingId).ToHashSet(StringComparer.Ordinal);
        Assert.All(measures.SelectMany(m => m.Ids.Split(", ", StringSplitOptions.RemoveEmptyEntries)), id => Assert.Contains(id, known));
        // each serious finding has something to do about it
        var about = string.Join(" ", measures.Select(m => m.Ids));
        foreach (var f in demo.Result.Findings.Where(f => f.Severity >= Severity.High)) Assert.Contains(f.FindingId, about);
    }

    [Fact]
    public void What_the_short_report_leaves_out_is_said_with_where_it_is()
    {
        var text = Report(ReportAudience.Management).Text;
        Assert.Contains("Acest raport lasă la o parte citatele din probe", text);
        Assert.Contains($"Toate sunt în raportul complet („{ReportAudiences.Label(ReportAudience.Everything)}”", text);
        Assert.DoesNotContain("Listă de verificare", text);
        Assert.DoesNotContain("Legendă coduri", text);
        // every section that the complete report has and the short one has not is named
        foreach (var audience in new[] { ReportAudience.Management, ReportAudience.Audit })
        {
            var left = Report(audience).Text.Split('\n').Single(l => l.StartsWith("Acest raport lasă la o parte ", StringComparison.Ordinal));
            foreach (var section in Enum.GetValues<ReportSection>().Except(ReportAudiences.Always))
                Assert.Equal(!ReportAudiences.Sections(audience).Contains(section), left.Contains(InvestigationReportPdfShort.SectionWords(section), StringComparison.Ordinal));
        }
    }

    [Fact]
    public void The_description_of_an_audience_says_what_its_report_holds()
    {
        // whole findings: quotes and steps of verification, as the description of the legal audience says
        var legal = Report(ReportAudience.Legal).Text;
        Assert.Contains("citatele din probe", ReportAudiences.Description(ReportAudience.Legal));
        Assert.Contains("pașii de verificare", ReportAudiences.Description(ReportAudience.Legal));
        Assert.Contains("Citat: ", legal);
        Assert.Contains("Cum verificați:", legal);
        Assert.Contains(". Note juridice\n", legal);
        Assert.Contains(". Cronologie politici\n", legal);
        Assert.Contains(". Integritatea elementelor de probă", legal);
        Assert.DoesNotContain(". Detecții (reguli", legal);
        Assert.DoesNotContain(". Conturi, sesiuni și căi", legal);
        var audit = Report(ReportAudience.Audit).Text;
        Assert.Contains("constatările pe scurt", ReportAudiences.Description(ReportAudience.Audit));
        Assert.DoesNotContain("Cum verificați:", audit);
        foreach (var promised in new[] { ". Elemente de probă colectate", ". Cronologie politici\n", ". Conturi, sesiuni și căi", ". Integritatea elementelor de probă", ". Anexă: elemente de probă și amprente SHA-256", ". Surse lipsă sau incomplete" }) Assert.Contains(promised, audit);
    }

    [Fact]
    public void The_pages_printed_in_the_list_and_in_the_references_are_the_pages_where_the_findings_begin()
    {
        var pages = Report(ReportAudience.Everything).Pages.Select(p => Tight(p.Text)).ToList();
        var rows = pages.SelectMany(p => Regex.Matches(p, @"pașii:laconstatarea(F-\d{4}),pagina(\d{1,2}?)(?=\D|$)").Select(m => (Id: m.Groups[1].Value, Page: int.Parse(m.Groups[2].Value)))).ToList();
        Assert.True(rows.Count >= 5, $"{rows.Count} rânduri citite");
        var wrong = rows.Where(r => !pages[r.Page - 1].Contains($"Pentruspecialiști:{r.Id}·", StringComparison.Ordinal))
            .Select(r => $"{r.Id}: scrie pagina {r.Page}, este la {pages.FindIndex(p => p.Contains($"Pentruspecialiști:{r.Id}·", StringComparison.Ordinal)) + 1}").ToList();
        Assert.True(wrong.Count == 0, string.Join("; ", wrong));
    }

    /// <summary>The lines of a page between the running header (one line from page 2 on) and the footer, whose first line is the marking, right above the line of the custody chain.</summary>
    private static List<(double Y, string Text)> Content(PdfPage page)
    {
        var lines = page.Lines.Where(l => l.Text.Trim().Length > 0).ToList();
        int footer = lines.FindIndex(l => Tight(l.Text).StartsWith("Custodie,ultima", StringComparison.Ordinal));
        Assert.True(footer > 2, "subsolul paginii nu a fost găsit");
        return lines.Skip(1).Take(footer - 2).ToList();
    }

    [Theory]
    [InlineData(ReportAudience.Everything)]
    [InlineData(ReportAudience.Legal)]
    [InlineData(ReportAudience.Management)]
    [InlineData(ReportAudience.Audit)]
    public void No_heading_is_alone_at_the_foot_of_a_page_and_no_card_leaves_one_line_on_the_next(ReportAudience audience)
    {
        var (text, pages) = Report(audience);
        var headings = Regex.Matches(text, @"(?m)^\d+\. .+$").Select(m => Tight(m.Value)).ToHashSet(StringComparer.Ordinal);
        Assert.True(headings.Count >= 5, $"{headings.Count} titluri");
        for (int i = 0; i < pages.Count; i++)
        {
            var lines = Content(pages[i]);
            Assert.True(lines.Count > 1, $"pagina {i + 1} nu a fost citită");
            Assert.False(headings.Contains(Tight(lines[^1].Text)), $"pagina {i + 1} se termină cu titlul „{lines[^1].Text}”");
            // the last label of a card is „Ce faceți:”; a page that begins with it, or with the end of its sentence, holds one line of that card
            if (i > 0) Assert.False(Tight(lines[0].Text).StartsWith("Cefaceți:", StringComparison.Ordinal), $"pagina {i + 1} începe cu ultimul rând al unui cartonaș: „{lines[0].Text}”");
            if (i > 0) Assert.False(Tight(Content(pages[i - 1])[^1].Text).StartsWith("Cefaceți:", StringComparison.Ordinal) && char.IsLower(lines[0].Text.TrimStart()[0]), $"pagina {i + 1} începe cu restul unui rând: „{lines[0].Text}”");
        }
    }

    [Fact]
    public void The_list_to_print_does_not_leave_the_page_before_it_half_empty_when_it_fits_there()
    {
        var pages = Report(ReportAudience.Everything).Pages.ToList();
        int list = pages.FindIndex(p => Tight(p.Text).Contains("Listădeverificare(Cumverificați)", StringComparison.Ordinal));
        Assert.True(list > 0);
        Assert.Equal(pages.Count - 1, list);   // whole on the last page
        var rows = Content(pages[list]);
        var first = rows.First(l => Tight(l.Text).Contains("Listădeverificare", StringComparison.Ordinal));
        if (first != rows[0]) return;   // it begins under the end of the annex
        // it has a page of its own: only when the room left under the annex was too small for it
        double height = rows[^1].Y - first.Y, used = Content(pages[list - 1])[^1].Y, bottom = pages.Max(p => Content(p)[^1].Y);
        Assert.True(used + height > bottom, $"lista are {height:0} de puncte, iar pagina {list} se termină la {used:0} din {bottom:0}");
    }

    [Theory]
    [InlineData(ReportAudience.Everything)]
    [InlineData(ReportAudience.IncidentResponse)]
    [InlineData(ReportAudience.Management)]
    public void The_innocent_explanation_of_a_chain_is_announced_as_one_never_as_a_warning(ReportAudience audience)
    {
        var text = Report(audience).Text;
        var chain = Assert.Single(demo.Result.Findings, f => f.RuleId == "INCIDENT-CHAIN");
        Assert.NotEmpty(chain.AlternativeExplanations);
        Assert.Contains("\nExplicație nevinovată posibilă: " + chain.AlternativeExplanations[0], text);
        Assert.DoesNotContain("Atenție: ", text);
    }

    [Theory]
    [InlineData(ReportAudience.Everything)]
    [InlineData(ReportAudience.Management)]
    [InlineData(ReportAudience.Legal)]
    public void The_section_with_the_traces_of_an_attack_is_not_called_mistakes(ReportAudience audience)
    {
        var text = Report(audience).Text;
        Assert.Matches(@"(?m)^\d+\. Ce trebuie explicat sau îndreptat$", text);
        Assert.Matches(@"De explicat sau de îndreptat: \d+ \(vezi secțiunea „Ce trebuie explicat sau îndreptat”\)", text);
        Assert.DoesNotContain("Greșeli găsite", text);
    }

    [Fact]
    public void The_proposed_file_name_says_the_audience_so_a_second_report_does_not_take_the_place_of_the_first()
    {
        var suffixes = ReportAudiences.All.Select(ReportAudiences.FileSuffix).ToList();
        Assert.Equal(suffixes.Count, suffixes.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal("_conducere", ReportAudiences.FileSuffix(ReportAudience.Management));
        Assert.Equal("", ReportAudiences.FileSuffix(ReportAudience.Everything));
        Assert.All(suffixes, x => Assert.Matches("^(?:_[a-z-]+)?$", x));
        // the page that saves the report builds the name with it
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "LogAnalyzer.App"))) d = d.Parent;
        var line = File.ReadLines(Path.Combine(d!.FullName, "LogAnalyzer.App", "ViewModels", "InvestigationViewModel.cs")).Single(l => l.Contains("FileName = $\"Raport_{_result.Case.Info.CaseId}", StringComparison.Ordinal));
        Assert.Contains("ReportAudiences.FileSuffix((LogAnalyzer.Dfir.Reporting.ReportAudience)Math.Clamp(ReportAudienceIndex", line);
    }
}

/// <summary>One page: its lines in the order they were drawn, each with its height on the page, in points from the top.</summary>
internal sealed record PdfPage(IReadOnlyList<(double Y, string Text)> Lines)
{
    public string Text { get; } = string.Join("\n", Lines.Select(l => l.Text));
}

/// <summary>The text of each page of a PDF written by the application (streams compressed with Flate, text as glyph numbers with a ToUnicode map), read without another program.</summary>
internal static class PdfPages
{
    private static double Last(string numbers) => double.Parse(numbers.Split(' ')[^1], System.Globalization.CultureInfo.InvariantCulture);

    public static IReadOnlyList<PdfPage> Read(byte[] pdf)
    {
        var raw = Encoding.Latin1.GetString(pdf);
        var objects = new Dictionary<int, (string Dict, byte[]? Stream)>();
        foreach (Match m in Regex.Matches(raw, @"(?<=^|\n|\r)(\d+) 0 obj\b"))
        {
            int start = m.Index + m.Length, end = raw.IndexOf("endobj", start, StringComparison.Ordinal);
            int stream = raw.IndexOf("stream", start, StringComparison.Ordinal);
            if (stream < 0 || stream > end) { objects[int.Parse(m.Groups[1].Value)] = (raw[start..end], null); continue; }
            var dict = raw[start..stream];
            int data = stream + 6; if (raw[data] == '\r') data++; if (raw[data] == '\n') data++;
            int length = int.Parse(Regex.Match(dict, @"/Length (\d+)").Groups[1].Value);
            if (Regex.Match(dict, @"/Length (\d+) 0 R") is { Success: true } indirect) length = int.Parse(Regex.Match(raw, @"(?<=^|\n|\r)" + indirect.Groups[1].Value + @" 0 obj\s*(\d+)").Groups[1].Value);
            var bytes = pdf[data..(data + length)];
            if (dict.Contains("/FlateDecode", StringComparison.Ordinal) && !dict.Contains("/Image", StringComparison.Ordinal))
            {
                using var z = new System.IO.Compression.ZLibStream(new MemoryStream(bytes), System.IO.Compression.CompressionMode.Decompress);
                using var o = new MemoryStream();
                z.CopyTo(o);
                bytes = o.ToArray();
            }
            objects[int.Parse(m.Groups[1].Value)] = (dict, bytes);
        }
        var maps = new Dictionary<int, Dictionary<int, string>>();
        Dictionary<int, string> MapOf(int font)
        {
            if (maps.TryGetValue(font, out var known)) return known;
            var map = new Dictionary<int, string>();
            if (Regex.Match(objects[font].Dict, @"/ToUnicode (\d+) 0 R") is { Success: true } u)
            {
                var cmap = Encoding.Latin1.GetString(objects[int.Parse(u.Groups[1].Value)].Stream!);
                static string Text(string hex) => string.Concat(hex.Chunk(4).Select(c => (char)Convert.ToInt32(new string(c), 16)));
                foreach (Match block in Regex.Matches(cmap, @"beginbfchar(.*?)endbfchar", RegexOptions.Singleline))
                    foreach (Match e in Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>")) map[Convert.ToInt32(e.Groups[1].Value, 16)] = Text(e.Groups[2].Value);
                foreach (Match block in Regex.Matches(cmap, @"beginbfrange(.*?)endbfrange", RegexOptions.Singleline))
                    foreach (Match e in Regex.Matches(block.Groups[1].Value, @"<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>\s*<([0-9A-Fa-f]+)>"))
                    {
                        int a = Convert.ToInt32(e.Groups[1].Value, 16), b = Convert.ToInt32(e.Groups[2].Value, 16), to = Convert.ToInt32(e.Groups[3].Value, 16);
                        for (int i = a; i <= b; i++) map[i] = ((char)(to + i - a)).ToString();
                    }
            }
            return maps[font] = map;
        }
        var pages = new List<PdfPage>();
        void Walk(int id)
        {
            var dict = objects[id].Dict;
            if (Regex.Match(dict, @"/Kids\s*\[([^\]]*)\]") is { Success: true } kids) { foreach (Match k in Regex.Matches(kids.Groups[1].Value, @"(\d+) 0 R")) Walk(int.Parse(k.Groups[1].Value)); return; }
            var resources = Regex.Match(dict, @"/Resources (\d+) 0 R") is { Success: true } r ? objects[int.Parse(r.Groups[1].Value)].Dict : dict;
            var fonts = Regex.Matches(resources, @"/(F\d+) (\d+) 0 R").ToDictionary(f => f.Groups[1].Value, f => int.Parse(f.Groups[2].Value));
            var content = Encoding.Latin1.GetString(objects[int.Parse(Regex.Match(dict, @"/Contents (\d+) 0 R").Groups[1].Value)].Stream!);
            var lines = new List<(double Y, StringBuilder Text)>();
            string font = "";
            double origin = 0;
            foreach (Match t in Regex.Matches(content, @"/(?<font>F\d+) [\d.]+ Tf|4 0 0 4 (?<cm>[-\d.]+ [-\d.]+) cm|1 0 0 -1 (?<tm>[-\d.]+ [-\d.]+) Tm|\[(?<many>(?:[^\]])*)\] ?TJ|<(?<one>[0-9A-Fa-f]+)> ?Tj"))
            {
                if (t.Groups["font"].Success) font = t.Groups["font"].Value;
                else if (t.Groups["cm"].Success) origin = Last(t.Groups["cm"].Value) / 4;   // the page is drawn at a quarter of its scale
                else if (t.Groups["tm"].Success)
                {
                    // the parts of one line (a bold label and its text) stand at one height
                    double y = origin + Last(t.Groups["tm"].Value);
                    if (lines.Count == 0 || Math.Abs(lines[^1].Y - y) > 0.5) lines.Add((y, new StringBuilder()));
                }
                else
                    foreach (Match hex in Regex.Matches(t.Groups["one"].Success ? "<" + t.Groups["one"].Value + ">" : t.Groups["many"].Value, "<([0-9A-Fa-f]+)>"))
                        foreach (var g in hex.Groups[1].Value.Chunk(4)) lines[^1].Text.Append(MapOf(fonts[font]).GetValueOrDefault(Convert.ToInt32(new string(g), 16), "?"));
            }
            pages.Add(new PdfPage(lines.Select(l => (l.Y, l.Text.ToString())).ToList()));
        }
        int root = int.Parse(Regex.Match(raw, @"/Root (\d+) 0 R").Groups[1].Value);
        Walk(int.Parse(Regex.Match(objects[root].Dict, @"/Pages (\d+) 0 R").Groups[1].Value));
        return pages;
    }
}
