using Xunit;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>EXEC-DISGUISED-NAME (T1036.007).</summary>
public sealed class Wp14DisguisedNameTests
{
    // the false friends, written first: none of these names hides a program
    [Theory]
    [InlineData("arhiva.tar.gz")]
    [InlineData("setup.x64.exe")]
    [InlineData("vc_redist.x86.exe")]
    [InlineData("python3.11.exe")]
    [InlineData("aplicatie.v2.1.msi")]
    [InlineData("Acrobat.pdf.dll")]
    [InlineData("Microsoft.Photos.exe")]
    [InlineData("convert-pdf.exe")]
    [InlineData("pdf.exe")]
    [InlineData("situatie.pdf")]
    [InlineData("notepad.exe.lnk")]
    [InlineData("raport.pdf - Shortcut.lnk")]
    [InlineData(@"C:\Users\user\AppData\Roaming\Microsoft\Windows\Recent\raport.docx.lnk")]
    [InlineData(@"C:\Users\user\AppData\Roaming\Microsoft\Office\Recent\buget.xlsx.LNK")]
    [InlineData(@"D:\x.pdf.exe\setup.exe")]
    public void False_friends_are_not_flagged(string path) => Assert.Null(Wp14Rules.Disguise(path));

    [Theory]
    [InlineData(@"E:\Situatie_lunara.pdf.exe", "pdf", "exe")]
    [InlineData(@"C:\a\Nota.DOCX.scr", "docx", "scr")]
    [InlineData(@"C:\a\poza.jpg.lnk", "jpg", "lnk")]
    [InlineData(@"C:\a\tabel.xlsx      .exe", "xlsx", "exe")]
    [InlineData(@"C:\a\citeste.txt.js", "txt", "js")]
    [InlineData("C:\\a\\poza\u202Egpj.exe", "", "exe")]
    public void Disguised_names_are_seen(string path, string doc, string run)
    {
        var d = Wp14Rules.Disguise(path);
        Assert.NotNull(d);
        Assert.Equal((doc, run), (d.Value.Doc, d.Value.Run));
    }

    private static List<Finding> Run(params TimelineEvent[] events)
    {
        int n = 0;
        return Wp14Rules.Run(events, () => $"F-{++n:D4}", new Wp14Input()).Where(f => f.RuleId == "EXEC-DISGUISED-NAME").ToList();
    }

    private static TimelineEvent Row(string source, string path) => W11.Row(source, 0, path[(path.LastIndexOf('\\') + 1)..], path);

    [Fact]
    public void A_program_that_ran_is_high_and_says_what_the_name_is()
    {
        var f = Assert.Single(Run(Row("BAM", @"E:\Situatie_lunara.pdf.exe"), Row("Amcache", @"E:\Situatie_lunara.pdf.exe")));
        Assert.Equal((Severity.High, SemanticType.Execution), (f.Severity, f.SemanticType));
        Assert.Equal("Fișierul „Situatie_lunara.pdf.exe” a rulat. Numele se termină în „.pdf.exe”: este un program, nu un document. Windows ascunde de obicei ultima parte a numelui.", f.PlainWhat);
    }

    [Theory]
    [InlineData("Amcache")]
    [InlineData("ShimCache")]
    [InlineData("BrowserDownload")]
    public void A_file_only_present_or_downloaded_is_medium_and_not_said_to_have_run(string source)
    {
        var f = Assert.Single(Run(Row(source, @"C:\a\factura.pdf.exe")));
        Assert.Equal(Severity.Medium, f.Severity);
        Assert.NotEqual(SemanticType.Execution, f.SemanticType);
        Assert.Contains("nu apare că a rulat", f.PlainWhat);
    }

    [Fact]
    public void The_hidden_mark_is_shown_never_copied_into_the_texts()
    {
        var f = Assert.Single(Run(Row("BAM", "C:\\a\\poza\u202Egpj.exe")));
        Assert.DoesNotContain('\u202E', f.Title + f.PlainWhat + f.Description + f.File + f.Process);
        Assert.Contains("U+202E", f.PlainWhat);
    }
}
