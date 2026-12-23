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
    private static readonly Dictionary<ReportAudience, (string Text, IReadOnlyList<string> Pages)> Written = [];

    /// <summary>What the report printed and the text of each page of the PDF, written once per audience.</summary>
    private (string Text, IReadOnlyList<string> Pages) Report(ReportAudience audience)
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
        foreach (var whole in new[] { "Concluzie pe scurt", "Ce înseamnă pentru dumneavoastră", "doar ca material de lucru." }) Assert.Contains(Tight(whole), Tight(pages[0]));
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
                Assert.False(Regex.IsMatch(line, @"PowerShell:|\breg (?:load|query)|\bHK(?:LM|CU|U)\b|\bMITRE\b|\bT\d{4}(?:\.\d{3})?\b|\bEV-\d+|EventRecordID|\b[0-9A-Fa-f]{32,}\b|Get-FileHash|\bAF\d{2}\b|ControlSet|NTUSER|\bS-1-5-"), line);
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
        foreach (var s in told) Assert.Contains(s, full);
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
}

/// <summary>The text of each page of a PDF written by the application (streams compressed with Flate, text as glyph numbers with a ToUnicode map), read without another program.</summary>
internal static class PdfPages
{
    public static IReadOnlyList<string> Read(byte[] pdf)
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
        var pages = new List<string>();
        void Walk(int id)
        {
            var dict = objects[id].Dict;
            if (Regex.Match(dict, @"/Kids\s*\[([^\]]*)\]") is { Success: true } kids) { foreach (Match k in Regex.Matches(kids.Groups[1].Value, @"(\d+) 0 R")) Walk(int.Parse(k.Groups[1].Value)); return; }
            var resources = Regex.Match(dict, @"/Resources (\d+) 0 R") is { Success: true } r ? objects[int.Parse(r.Groups[1].Value)].Dict : dict;
            var fonts = Regex.Matches(resources, @"/(F\d+) (\d+) 0 R").ToDictionary(f => f.Groups[1].Value, f => int.Parse(f.Groups[2].Value));
            var content = Encoding.Latin1.GetString(objects[int.Parse(Regex.Match(dict, @"/Contents (\d+) 0 R").Groups[1].Value)].Stream!);
            var text = new StringBuilder();
            string font = "";
            foreach (Match t in Regex.Matches(content, @"/(?<font>F\d+) [\d.]+ Tf|\[(?<many>(?:[^\]])*)\] ?TJ|<(?<one>[0-9A-Fa-f]+)> ?Tj|(?<line>\bBT\b)"))
            {
                if (t.Groups["font"].Success) font = t.Groups["font"].Value;
                else if (t.Groups["line"].Success) text.Append('\n');
                else
                    foreach (Match hex in Regex.Matches(t.Groups["one"].Success ? "<" + t.Groups["one"].Value + ">" : t.Groups["many"].Value, "<([0-9A-Fa-f]+)>"))
                        foreach (var g in hex.Groups[1].Value.Chunk(4)) text.Append(MapOf(fonts[font]).GetValueOrDefault(Convert.ToInt32(new string(g), 16), "?"));
            }
            pages.Add(text.ToString());
        }
        int root = int.Parse(Regex.Match(raw, @"/Root (\d+) 0 R").Groups[1].Value);
        Walk(int.Parse(Regex.Match(objects[root].Dict, @"/Pages (\d+) 0 R").Groups[1].Value));
        return pages;
    }
}
