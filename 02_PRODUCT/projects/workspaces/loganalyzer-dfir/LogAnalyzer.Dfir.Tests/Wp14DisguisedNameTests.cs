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
        Assert.Equal("Fișierul „Situatie_lunara.pdf.exe” a rulat de pe unitatea E:. Numele se termină în „.pdf.exe”: este un program, nu un document. Windows ascunde de obicei ultima parte a numelui.", f.PlainWhat);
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

    private static TimelineEvent Shortcut(string at, string opens) => W11.Row("LNK", 0, opens[(opens.LastIndexOf('\\') + 1)..], opens, "", ("LnkPath", at));

    /// <summary>Review R16B, 4: UserAssist says that a shortcut was opened, not that a program ran; a manual in the Start menu has such a shortcut.</summary>
    [Theory]
    [InlineData(@"C:\ProgramData\Microsoft\Windows\Start Menu\Programs\Unealta\ReadMe.txt.lnk")]
    [InlineData(@"C:\Users\user\Desktop\Manual de utilizare.pdf.lnk")]
    [InlineData(@"{0139D44E-6AFE-49F2-8690-3DAFCAE6FFB8}\Unealta\ReadMe.txt.lnk")]
    public void A_shortcut_is_judged_by_what_it_opens(string path)
    {
        var name = path[(path.LastIndexOf('\\') + 1)..];
        // what it opens is not known: said so, never High, never „a rulat”
        var unknown = Assert.Single(Run(Row("UserAssist", path)));
        Assert.True(unknown.Severity <= Severity.Medium);
        Assert.NotEqual(SemanticType.Execution, unknown.SemanticType);
        Assert.StartsWith("A fost deschisă o scurtătură numită ca un document: „" + name + "”.", unknown.PlainWhat);
        Assert.DoesNotContain("a rulat", unknown.PlainWhat);
        Assert.Contains("scurtătura obișnuită a unui document", Assert.Single(unknown.AlternativeExplanations));
        // its own file says that it opens the document: nothing is hidden
        Assert.Empty(Run(Row("UserAssist", path), Shortcut(path, @"C:\Program Files\Unealta\" + name[..^4])));
        // its own file says that it opens a program: as a program that ran
        var program = Assert.Single(Run(Row("UserAssist", path), Shortcut(path, @"C:\Windows\System32\cmd.exe")));
        Assert.Equal((Severity.High, SemanticType.Execution), (program.Severity, program.SemanticType));
        Assert.Contains("a rulat. Numele se termină în", program.PlainWhat);
        Assert.Contains("care pornește programul „cmd.exe”", program.PlainWhat);
        // a shortcut file that does not say what it opens leaves the question open, one of another folder says nothing about this one
        Assert.Equal(Severity.Medium, Assert.Single(Run(Row("UserAssist", path), Shortcut(path, ""))).Severity);
    }

    [Fact]
    public void The_shortcut_of_a_document_in_another_folder_does_not_excuse_this_one()
    {
        var f = Assert.Single(Run(Row("UserAssist", @"C:\Users\user\Desktop\Factura.pdf.lnk"), Shortcut(@"C:\Users\user\Documents\Factura.pdf.lnk", @"C:\Acte\Factura.pdf")));
        Assert.Equal(Severity.Medium, f.Severity);
        // the hidden mark is never in the name of a document's shortcut
        Assert.Single(Run(Row("UserAssist", "C:\\Users\\user\\Desktop\\poza\u202Egpj.lnk"), Shortcut("C:\\Users\\user\\Desktop\\poza\u202Egpj.lnk", @"C:\Acte\Factura.pdf")));
    }

    /// <summary>Review R16B, 6: nothing of the file is on the station.</summary>
    [Theory]
    [InlineData("cancelled", "120", "")]
    [InlineData("complete", "0", "")]
    [InlineData("3", "120", "Firefox")]
    public void A_download_that_was_not_finished_is_said_so(string state, string received, string browser)
    {
        TimelineEvent Download(string s, string r) => W11.Row("BrowserDownload", 0, "factura.pdf.exe", @"C:\a\factura.pdf.exe", "", ("State", s), ("ReceivedBytes", r), ("Browser", browser));
        var f = Assert.Single(Run(Download(state, received)));
        Assert.Equal(Severity.Low, f.Severity);
        Assert.Contains("descărcare începută, neterminată", f.PlainWhat);
        Assert.DoesNotContain("a fost descărcat", f.PlainWhat);
        // tried again and finished
        var again = Assert.Single(Run(Download(state, received), Download(browser.Length > 0 ? "1" : "complete", "120")));
        Assert.Equal(Severity.Medium, again.Severity);
        Assert.Contains("a fost descărcat din browser", again.PlainWhat);
    }

    [Fact]
    public void The_hidden_mark_is_shown_never_copied_into_the_texts()
    {
        var f = Assert.Single(Run(Row("BAM", "C:\\a\\poza\u202Egpj.exe")));
        Assert.DoesNotContain('\u202E', f.Title + f.PlainWhat + f.Description + f.File + f.Process);
        Assert.Contains("U+202E", f.PlainWhat);
    }
}
