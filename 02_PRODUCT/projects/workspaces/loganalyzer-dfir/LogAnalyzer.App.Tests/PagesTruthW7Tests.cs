using System.IO;
using System.Linq;
using System.Xml.Linq;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 7: the pages say what the engines know and nothing else (event table pages, timeline note, the hidden collection page, the detail window).</summary>
public sealed class PagesTruthW7Tests
{
    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return Path.Combine(dir.FullName, "LogAnalyzer.App");
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }

    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(new[] { AppDir() }.Concat(parts).ToArray()));

    [Theory]
    [InlineData(1, "EventExplorerView.xaml", "{Binding Events}", "TableCsv.Events(")]
    [InlineData(2, "RegistryForensicsView.xaml", "{Binding RegistryArtifacts}", "TableCsv.Registry(")]
    [InlineData(3, "AlertsAndRulesView.xaml", "{Binding IssuesView}", "TableCsv.Alerts(")]
    [InlineData(4, "IncidentTimelineView.xaml", "{Binding TimelineItems}", "TableCsv.Timeline(")]
    public void Every_event_table_page_offers_the_export_of_its_own_table(int tab, string view, string items, string export)
    {
        Assert.True(MainViewModel.IsEventTablePage(tab));
        Assert.Contains(items, Src("Views", view));
        var code = Src("ViewModels", "MainViewModel.Exports.cs");
        var at = code.IndexOf($"case {tab}:", code.IndexOf("ScreenTable()", StringComparison.Ordinal), StringComparison.Ordinal);
        var next = code.IndexOf("return (", at, StringComparison.Ordinal);
        Assert.StartsWith("return (" + export, code[next..]);
    }

    [Fact]
    public void The_timeline_note_names_only_the_filters_the_timeline_follows()
    {
        Assert.Equal("", MainViewModel.TimelineNote("", null, null, false));
        var ids = MainViewModel.TimelineNote("", null, null, true);
        Assert.Contains("nu se aplică cronologiei", ids);
        Assert.DoesNotContain("aplicate cronologiei", ids);
        var both = MainViewModel.TimelineNote("cmd", ["Critic"], "ultima zi", true);
        Assert.Contains("aplicate cronologiei: căutare „cmd”; severități Critic; perioada: ultima zi.", both);
        Assert.Contains("nu se aplică cronologiei", both);
        Assert.Contains("severități niciuna", MainViewModel.TimelineNote("", [], null, false));
    }

    [Fact]
    public void The_isolated_edition_has_no_collection_page_and_its_two_actions_are_on_the_evidence_history()
    {
        foreach (var mode in new[] { AppMode.AirGapped, AppMode.Network })
            Assert.DoesNotContain(ModuleCatalog.Menu(StationPosture.Standalone, mode, []).SelectMany(s => s.Pages), p => p.Tab == 12);
        Assert.False(ModuleCatalog.CanOpenTab(12, StationPosture.Standalone, _ => true));
        foreach (var p in new[] { StationPosture.IsolatedNetwork, StationPosture.Internet }) Assert.True(ModuleCatalog.CanOpenTab(12, p, _ => true));

        var custody = Src("Views", "ChainOfCustodyView.xaml");
        var collection = Src("Views", "DataCollectionView.xaml");
        foreach (var command in new[] { "{Binding SanitizeMediaAndGenerateCertPdfCommand}", "{Binding SealDfirCaseBundleCommand}" })
        {
            Assert.Contains(command, custody);
            Assert.DoesNotContain(command, collection);
        }
    }

    [Fact]
    public void A_start_page_the_edition_does_not_have_opens_Home_with_a_sentence()
    {
        var said = MainViewModel.HiddenPageNotice(12, StationPosture.Standalone);
        Assert.Contains("„Colectare date”", said);
        Assert.Contains("„Acasă”", said);
        Assert.Null(MainViewModel.HiddenPageNotice(12, StationPosture.Internet));
        Assert.Null(MainViewModel.HiddenPageNotice(9, StationPosture.Standalone));
        Assert.Null(MainViewModel.HiddenPageNotice(99, StationPosture.Standalone));
        Assert.Contains("{Binding PageNotice}", Src("MainWindow.xaml"));
    }

    [Fact]
    public void The_detail_window_labels_the_time_as_UTC_and_shows_what_was_searched()
    {
        var xaml = XDocument.Parse(Src("Views", "GenericDetailWindow.xaml"));
        Assert.Contains(xaml.Descendants(), e => (string?)e.Attribute("Header") == "{views:ClockHeader Ora}");
        Assert.DoesNotContain(xaml.Descendants(), e => (string?)e.Attribute("Header") == "Ora");
        Assert.Contains("RelatedScopeText.Text = _sheet.RelatedScope", Src("Views", "GenericDetailWindow.xaml.cs"));
    }

    [Theory]
    [InlineData("ActiveDirectoryAuditView.xaml", "SamEventsTile", "AdGroupTile", "AdKerberosTile", "AdPolicyTile", "AdLogonsTile")]
    [InlineData("KerberosAndLateralMovementView.xaml", "SamAdminTile", "SamAuditTile", "SamPrivilegeTile")]
    public void The_account_tiles_are_not_zero_before_the_Security_log_was_read(string view, params string[] tiles)
    {
        var xaml = Src("Views", view);
        foreach (var tile in tiles) Assert.Contains("{Binding " + tile + "}", xaml);
        Assert.Contains("{Binding SecurityLogRead}", xaml);
        Assert.DoesNotContain("FallbackValue=0", xaml);
        var code = Src("ViewModels", "MainViewModel.StandaloneTiles.cs");
        foreach (var tile in new[] { "SamAdminTile", "SamAuditTile", "SamPrivilegeTile", "AdGroupTile", "AdKerberosTile", "AdPolicyTile", "AdLogonsTile" })
            Assert.Matches(tile + @" => TileText\.Count\([^;]*SecurityLogRead\);", code);
        Assert.Contains(4624, MainViewModel.SecurityLogEventIds);
    }

    [Fact]
    public void The_alert_title_has_room_two_lines_and_a_tooltip()
    {
        var xaml = Src("Views", "AlertsAndRulesView.xaml");
        Assert.Contains("Header=\"Titlul alertei\" Binding=\"{Binding Title}\" Width=\"3*\" MinWidth=\"200\" ElementStyle=\"{StaticResource TwoLineCellTextStyle}\"", xaml);
    }

    [Theory]
    [InlineData("GlossaryWindow")]
    [InlineData("FirstRunGuideWindow")]
    public void The_full_guide_is_offered_from_the_help_windows_only_where_it_is_installed(string window)
    {
        Assert.Contains("Content=\"Ghidul complet\"", Src("Views", window + ".xaml"));
        var code = Src("Views", window + ".xaml.cs");
        Assert.Contains("FullGuideButton.Visibility = LogAnalyzer.UI.Services.ProductGuide.Exists", code);
        Assert.Contains("ProductGuide.Open()", code);
    }

    [Fact]
    public void The_stopped_live_monitoring_names_the_button_the_page_really_has()
    {
        Assert.Contains("Content=\"Pornește fluxul\"", Src("Views", "LiveSocView.xaml"));
        Assert.Contains("\"Monitorizare oprită. Apăsați „Pornește fluxul”.\"", Src("ViewModels", "MainViewModel.cs"));
    }
}
