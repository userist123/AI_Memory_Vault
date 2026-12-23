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
}
