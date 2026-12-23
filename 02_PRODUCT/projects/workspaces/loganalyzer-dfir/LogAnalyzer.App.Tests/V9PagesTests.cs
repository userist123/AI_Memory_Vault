using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 17, V9: what the device, account, transfer and custody pages show. Read from the sources, so they run without a window.</summary>
public class V9PagesTests
{
    private static string Source(string relative, [CallerFilePath] string here = "") =>
        File.ReadAllText(Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(here))!, relative.Replace('/', Path.DirectorySeparatorChar)));

    private static string Media => Source("LogAnalyzer.App/Views/MediaCenterView.xaml");
    private static string Accounts => Source("LogAnalyzer.App/Views/KerberosAndLateralMovementView.xaml");

    [Fact]
    public void A_removed_device_is_grey_and_red_is_only_for_an_alarm()
    {
        var ellipse = Regex.Match(Media, "<Ellipse\\.Style>.*?</Ellipse\\.Style>", RegexOptions.Singleline).Value;
        Assert.Contains("<Setter Property=\"Fill\" Value=\"{StaticResource TextMutedBrush}\"/>", ellipse);
        Assert.Matches("Binding AlertIsCritical\\}\" Value=\"True\"><Setter Property=\"Fill\" Value=\"\\{StaticResource CriticalBrush", ellipse);
        Assert.DoesNotContain("roșu: deconectat", Media);
        var radio = Regex.Match(Media, "<TextBlock Text=\"\\{Binding RadioNotice\\}\"[^>]*>").Value;
        Assert.DoesNotContain("WarningBrush", radio);
    }

    [Theory]
    [InlineData("SamAdminTile")]
    [InlineData("SamUsbTile")]
    [InlineData("SamAuditTile")]
    [InlineData("SamPrivilegeTile")]
    [InlineData("LolbasTile")]
    public void A_box_without_data_is_grey(string tile) =>
        // the title and the value both turn grey when the value is „—”
        Assert.Equal(2, Regex.Matches(Accounts, "DataTrigger Binding=\"\\{Binding " + tile + "\\}\" Value=\"—\"><Setter Property=\"Foreground\" Value=\"\\{StaticResource TextSecondaryBrush").Count);

    [Fact]
    public void Any_error_ends_the_reading_with_a_sentence_and_the_line_keeps_its_place()
    {
        var model = Source("LogAnalyzer.App/ViewModels/MediaCenterViewModel.cs");
        var read = model[model.IndexOf("async Task RefreshCoreAsync", System.StringComparison.Ordinal)..model.IndexOf("void ApplyFilter()", System.StringComparison.Ordinal)];
        Assert.Contains("catch (Exception ex) when (ex is not OutOfMemoryException)", read);
        Assert.Contains("\"Dispozitivele nu au putut fi citite: \" + LogAnalyzer.Dfir.Language.ErrorText.Of(ex)", read);
        Assert.Contains("Binding SelectedTab}\" Value=\"0\"><Setter Property=\"Visibility\" Value=\"Hidden\"/>", Media);
    }

    [Fact]
    public void The_registration_number_and_the_alert_come_right_after_the_name()
    {
        var grid = Media[Media.IndexOf("x:Name=\"DevicesGrid\"", System.StringComparison.Ordinal)..];
        grid = grid[..grid.IndexOf("</DataGrid.Columns>", System.StringComparison.Ordinal)];
        var headers = Regex.Matches(grid, "<DataGrid(?:Text|Template)Column Header=\"([^\"]*)\"").Select(m => m.Groups[1].Value).ToList();
        Assert.Equal(["Stare", "Nume", "Nr. de înregistrare", "Alertă"], headers.Take(4));
        Assert.Equal(["Model", "VID", "PID", ""], headers.TakeLast(4));
    }

    private static string Transfer => Source("LogAnalyzer.App/Views/TransferRegisterView.xaml");

    [Fact]
    public void The_register_button_is_outside_the_part_of_the_form_that_scrolls()
    {
        var button = Transfer.IndexOf("Content=\"Înregistrează transferul\" Command=\"{Binding RegisterCommand}\"", System.StringComparison.Ordinal);
        Assert.InRange(button, 0, Transfer.IndexOf("<ScrollViewer VerticalScrollBarVisibility=\"Auto\">", System.StringComparison.Ordinal));
        Assert.Contains("Binding SelectedTransfer}\" Value=\"{x:Null}\"><Setter Property=\"IsEnabled\" Value=\"False\"/>", Transfer);
    }

    [Fact]
    public void A_list_that_only_shows_is_not_a_tab_stop()
    {
        foreach (var page in new[] { Media, Transfer })
            foreach (Match list in Regex.Matches(page, "<ItemsControl [^.>][^>]*>"))
                Assert.Contains("Focusable=\"False\"", list.Value);
    }

    [Theory]
    [InlineData("HG 585/2002 (România)", true)]
    [InlineData("ISO/IEC 27042", true)]
    [InlineData("Directiva NIS2 (UE 2022/2555)", false)]
    [InlineData("GDPR (UE 2016/679)", false)]
    [InlineData("PCI-DSS v4.0", false)]
    public void Insula_shows_only_the_frameworks_of_a_classified_station(string framework, bool shown)
    {
        Assert.Equal(shown, LogAnalyzer.Core.Services.AdAuditPdfReportService.Concerns(framework, insula: true));
        Assert.True(LogAnalyzer.Core.Services.AdAuditPdfReportService.Concerns(framework, insula: false));
    }

    [Fact]
    public void The_accounts_page_speaks_of_an_isolated_station_only_in_Insula()
    {
        Assert.Contains("<Grid Visibility=\"{x:Static conv:LocalAccountsScope.InsulaOnly}\">", Accounts);
        Assert.DoesNotContain("Header=\"Conformitate stație izolată\"", Accounts);
        foreach (Match m in Regex.Matches(Accounts, "<TextBlock [^>]*(calculator izolat|HG 585)[^>]*>")) Assert.Contains("LocalAccountsScope.InsulaOnly", m.Value);
    }

    [Theory]
    [InlineData("KerberosAndLateralMovementView")]
    [InlineData("MediaCenterView")]
    [InlineData("TransferRegisterView")]
    [InlineData("ChainOfCustodyView")]
    public void Nothing_is_written_under_12_px(string view)
    {
        foreach (Match m in Regex.Matches(Source("LogAnalyzer.App/Views/" + view + ".xaml"), "(FontSize=\"|Property=\"FontSize\" Value=\")([0-9.]+)\""))
            Assert.True(double.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) >= 12, view + ": " + m.Value);
    }

    [Theory]
    [InlineData("CASE", "tot cazul")]
    [InlineData("Exports/vault_proposals.jsonl", "rezultatele pregătite pentru o bază de cunoștințe")]   // T11-29: „memorie” said nothing to an operator
    [InlineData("InvestigationPipeline 1.0.0", "analiza cazului 1.0.0")]
    [InlineData("VaultExport 1.0", "pregătirea rezultatelor pentru o bază de cunoștințe 1.0")]
    [InlineData("DependencyIndex 1.0.0", "legăturile dintre constatări și probe 1.0.0")]
    [InlineData("schema_manifest.json", "lista versiunilor de format")]
    [InlineData("E001", "E001")]
    public void The_custody_page_says_the_programs_own_names_in_words(string written, string said) =>
        Assert.Equal(said, written.Contains(' ') ? LogAnalyzer.UI.Views.CustodyWords.Tool(written) : LogAnalyzer.UI.Views.CustodyWords.Of(written));   // „name version” is the instrument

    [Fact]
    public void Every_table_of_the_device_and_custody_pages_has_a_sentence_for_when_it_is_empty()
    {
        foreach (var count in new[] { "Rows.Count", "ConnectedNow.Count", "LiveFeed.Count", "Devices.Count", "Protections.Count" })
            Assert.Contains("Tag=\"{Binding " + count + "}\" Style=\"{StaticResource EmptyTableHintStyle}\"", Media);
        Assert.Contains("Tag=\"{Binding Investigation.CustodyRows.Count}\"", Source("LogAnalyzer.App/Views/ChainOfCustodyView.xaml"));
    }
}
