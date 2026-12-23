using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// A file can be named so that a table shows another name than it has: „raport‹U+202E›fdp.exe” is drawn „raportexe.pdf”. The reports take such characters out and name them; the tables and the
/// detail sheet of the investigation write them out where they stand. The rows keep the original.
/// </summary>
public class VisibleTextOnScreensTests
{
    private static string Shown(System.Windows.Data.IValueConverter converter, string? text) => (string)converter.Convert(text!, typeof(string), "", CultureInfo.InvariantCulture);

    [Fact]
    public void A_name_that_turns_the_line_around_is_written_out()
    {
        Assert.Equal(@"C:\Lucru\raport⟨U+202E⟩fdp.exe", Shown(VisibleTextConverter.Instance, "C:\\Lucru\\raport\u202Efdp.exe"));
        Assert.Equal("", Shown(VisibleTextConverter.Instance, null));
    }

    [Fact]
    public void A_summary_loses_its_password_and_its_hidden_characters()
    {
        var shown = Shown(SecretFreeConverter.Instance, "net use \\\\srv\\a /user:ana test-Parola1 \u202Etxt");
        Assert.DoesNotContain("test-Parola1", shown);
        Assert.EndsWith("⟨U+202E⟩txt", shown);
    }

    /// <summary>
    /// The columns filled with names, paths and sentences of the evidence; a new one that is bound without a converter fails here. „Colector”, „Condiție” and „Sarcina” hold the words of
    /// the program or of the examiner.
    /// </summary>
    [Theory]
    [InlineData("InvestigationView.xaml", "OriginalName|DisplayName|NameHistory|User|Path|Who|Detail|Label|OtherLabel|Title|Description|Summary")]
    [InlineData("GenericDetailWindow.xaml", "Value|Summary")]
    public void The_columns_with_text_of_the_evidence_write_hidden_characters_out(string view, string members)
    {
        var xaml = File.ReadAllText(Path.Combine(DesignSweepTests.AppDir(), "Views", view));
        var columns = Regex.Matches(xaml, $@"<DataGridTextColumn (?!Header=""(?:Colector|Condiție|Sarcina)"")[^>]*Binding=""\{{Binding (?<m>{members})(?<rest>[^""]*)""");
        Assert.True(columns.Count >= 2);
        Assert.All(columns, c => Assert.Matches(@"^, Converter=\{x:Static (local|views):(VisibleText|SecretFree)Converter\.Instance\}\}$", c.Groups["rest"].Value));
    }
}
