using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A reader shows the title of a PDF instead of the name of its file, and a screen reader chooses its voice from the language (EN 301 549, 10.2.4.2 and 10.3.1.1).</summary>
public sealed class PdfInfoTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("la-pdfinfo-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    /// <summary>The title and the language that another program reads from the properties of the file.</summary>
    internal static (string Title, string Language) Of(byte[] pdf)
    {
        var s = PdfStructure.Parse(pdf, maxSections: 8);
        PdfDict Dictionary(int number) => Assert.IsType<PdfDict>(PdfParser.ObjectAt(pdf, s.Offsets[number], pdf.Length).Value);
        static string Text(PdfValue? value) => value is not PdfString t ? "" : t.Bytes.AsSpan().StartsWith((byte[])[0xFE, 0xFF]) ? Encoding.BigEndianUnicode.GetString(t.Bytes, 2, t.Bytes.Length - 2) : Encoding.Latin1.GetString(t.Bytes);
        return (Text(Dictionary(s.Info)["Title"]), Text(Dictionary(s.Root)["Lang"]));
    }

    [Fact]
    public void A_report_says_its_title_and_its_language()
    {
        var checks = Path.Combine(_root, "verificari.pdf");
        ChecksReportPdf.Write(checks, "Verificări — stația (LAB-PC)", "s", [], ["n"]);
        Assert.Equal(("Verificări — stația (LAB-PC)", "ro-RO"), Of(File.ReadAllBytes(checks)));

        // a text of the evidence can be the title of a detail sheet: a header taller than the page stopped the export
        var sheet = Path.Combine(_root, "fisier.pdf");
        DetailSheetPdf.Write(new DetailSheet { Kind = "Eveniment", Title = new string('a', 5_000) }, sheet);
        Assert.Equal(new string('a', 200) + "…", Of(File.ReadAllBytes(sheet)).Title);
    }

    /// <summary>The next report too: every document of the product is named before it is written.</summary>
    [Fact]
    public void Every_document_of_the_product_is_named()
    {
        var root = Path.GetDirectoryName(Wp6aXamlTests.AppDir())!;
        var made = new[] { "LogAnalyzer.Core", "LogAnalyzer.Dfir.Windows", "LogAnalyzer.App" }
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(root, p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj") && Path.GetFileName(f) != "SelfTest.cs")   // the self-test writes a page for itself, to memory
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .Where(f => f.Text.Contains("Document.Create(")).ToList();
        Assert.InRange(made.Count, 13, 40);
        Assert.Empty(made.Where(f => Regex.Matches(f.Text, @"\.Named\(").Count < Regex.Matches(f.Text, @"\bDocument\.Create\(").Count).Select(f => f.Name));
    }
}
