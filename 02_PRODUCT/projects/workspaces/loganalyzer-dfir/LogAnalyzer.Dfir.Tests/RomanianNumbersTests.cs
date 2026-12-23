using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// <c>{n:N0}</c> writes the separator of the Windows region: „50,000” on an English one, which a Romanian reads as fifty. A number in a text for a reader goes
/// through <see cref="RoText"/>. The first test reads the sources of the libraries; the others look at the texts themselves on a region with a comma.
/// </summary>
public sealed class RomanianNumbersTests
{
    private static readonly string[] Projects = ["LogAnalyzer.Dfir.Core", "LogAnalyzer.Dfir.Windows", "LogAnalyzer.Core", "LogAnalyzer.Infrastructure"];

    /// <summary>Places that stay: file, how many at most, why.</summary>
    private static readonly (string File, int AtMost, string Why)[] Allowed =
    [
        ("LogAnalyzer.Core/Models/EventMatches.cs", 1, "textul întreg este scris prin string.Create cu ro-RO"),
        ("LogAnalyzer.Core/Services/AdAuditPdfReportService.cs", 1, "se schimbă pe altă ramură; rândul iese din listă după unire"),
        ("LogAnalyzer.Core/Services/PdfReportService.cs", 1, "se schimbă pe altă ramură; rândul iese din listă după unire"),
        ("LogAnalyzer.Dfir.Core/Reporting/PdfIncrementalSigner.cs", 9, "operatori PDF, scriși cu cultura invariantă pe același rând"),
    ];

    /// <summary>
    /// A number with groups or decimals whose separators come from the region; with groups also from the invariant culture („1,048,576” on every Windows).
    /// The „N” of a Guid has no digit. „0”, „F0” and „P0” write no separator.
    /// </summary>
    private static readonly Regex Bare = new(
        @":(?:[Nn]\d+|#,#[#0.]*|0\.[#0]+|[FfPp][1-9]\d*)\}|ToString\(\s*""(?:0\.[#0]+|[FfPp][1-9]\d*)""\s*\)" +
        @"|ToString\(\s*""(?:[Nn]\d+|#,#[#0.]*)""\s*(?:\)|,\s*(?:System\.Globalization\.)?CultureInfo\.(?:InvariantCulture|CurrentCulture)\b)", RegexOptions.CultureInvariant);

    [Fact]
    public void No_number_for_a_reader_takes_the_separator_of_the_windows_region()
    {
        var root = Path.GetDirectoryName(Wp6aXamlTests.AppDir())!;
        var wrong = new List<string>();
        foreach (var project in Projects)
        {
            var files = Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories)
                .Select(f => (Full: f, Name: Path.GetRelativePath(root, f).Replace('\\', '/')))
                .Where(f => !f.Name.Split('/').Any(part => part is "bin" or "obj")).ToList();
            Assert.NotEmpty(files);
            foreach (var (full, name) in files)
            {
                var lines = File.ReadAllLines(full).Select(l => l.Trim()).Where(l => !l.StartsWith("//", StringComparison.Ordinal) && Bare.IsMatch(l)).ToList();
                var places = lines.Sum(l => Bare.Matches(l).Count);
                if (places > Allowed.FirstOrDefault(a => a.File == name).AtMost) wrong.Add($"{name}: folosiți RoText.Number sau RoText.Count ({places}): {lines[0]}");
            }
        }
        Assert.True(wrong.Count == 0, string.Join(Environment.NewLine, wrong));
    }

    [Theory]
    [InlineData("$\"{n:N0} octeți\"", true)]
    [InlineData("$\"{size / 1024.0:N1} KB\"", true)]
    [InlineData("$\"{n:#,##0} octeți\"", true)]
    [InlineData("n.ToString(\"N0\")", true)]
    [InlineData("value?.ToString(\"N0\") ?? \"—\"", true)]
    [InlineData("n.ToString(\"N0\", CultureInfo.InvariantCulture)", true)]
    [InlineData("$\"{b / 1e6:0.#} MB\"", true)]
    [InlineData("$\"{share:P1}\"", true)]
    [InlineData("hours?.ToString(\"0.00\") ?? \"necunoscut\"", true)]
    [InlineData("v.ToString(\"0.###\", CultureInfo.InvariantCulture)", false)]
    [InlineData("$\"{share:P0} din {seconds:0} s\"", false)]
    [InlineData("n.ToString(\"N0\", RoCulture)", false)]
    [InlineData("n.ToString(\"N0\", System.Globalization.CultureInfo.GetCultureInfo(\"ro-RO\"))", false)]
    [InlineData("$\"{Guid.NewGuid():N}\"", false)]
    [InlineData("Guid.NewGuid().ToString(\"N\")", false)]
    public void The_search_finds_the_forms_that_follow_the_region_and_only_those(string source, bool found) => Assert.Equal(found, Bare.IsMatch(source));

    [Fact]
    public void A_number_in_a_text_is_the_same_on_a_windows_with_another_region()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;                          // groups with a comma, decimals with a point, as on an English region
            Assert.Equal("1,048,576", 1_048_576.ToString("N0"));
            var refused = Assert.Throws<FormatException>(() => YaraLite.Parse(new string(' ', YaraLite.MaxTextChars + 1), "regula.yar"));
            Assert.Contains("depășește limita de 1.048.576 de caractere.", refused.Message);
            Assert.Equal(("50.000", "465,76", "1,5"), (RoText.Number(50_000), RoText.Number(465.76, "0.##"), RoText.Number(1.5, "0.#")));
            Assert.Equal("1.234,50", RoText.Number(1234.5, "N2"));
            Assert.Equal(("4,5 MB", "4,3 MB"), (DeviceText.Bytes(4_500_000), DeviceText.BinaryBytes(4_500_000)));
        }
        finally { CultureInfo.CurrentCulture = before; }
    }
}
