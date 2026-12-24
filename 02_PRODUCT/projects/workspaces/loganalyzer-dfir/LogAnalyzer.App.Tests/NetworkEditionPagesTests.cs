using System;
using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.UI.ViewModels;
using Xunit;
using static LogAnalyzer.App.Tests.UiFrameAndSidebarTests;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The pages of the network editions after an import (testers T11 and T12, 23.12.2026): the loaded data is shown whatever the state of the network functions, what is live says so, and a
/// page that is off is found and says why.
/// </summary>
public sealed class NetworkEditionPagesTests
{
    private static readonly StationPosture[] NetworkEditions = [StationPosture.IsolatedNetwork, StationPosture.Internet];

    private static XDocument Dashboard() => Xaml("Views/DashboardView.xaml");

    /// <summary>The conditions under which an element is seen: the Visibility of it and of everything around it.</summary>
    private static List<string> ShownWhen(XElement e) => e.AncestorsAndSelf().Select(a => Attr(a, "Visibility")).Where(v => v.Length > 0).ToList();

    // ---------------------------------------------------------------- T11-2

    [Theory]
    [InlineData("Text", "TotalEventsTile")]
    [InlineData("Text", "TotalAlertsCount")]
    [InlineData("Text", "TotalRegistryTile")]
    [InlineData("Text", "TotalHostsTile")]
    [InlineData("ItemsSource", "IssuesView")]
    [InlineData("Text", "CriticalAlertsCount")]
    [InlineData("ItemsSource", "LoadedAlertTechniques")]
    public void The_dashboard_shows_the_loaded_data_in_every_edition_and_mode(string attribute, string source)
    {
        var element = Dashboard().Descendants().Single(e => Attr(e, attribute) is var b && (b.StartsWith("{Binding " + source + ",") || b == "{Binding " + source + "}"));
        Assert.Empty(ShownWhen(element));
    }

    [Fact]
    public void What_is_live_stands_under_the_loaded_data_with_its_own_words()
    {
        var page = Dashboard();
        XElement Tile(string source) => page.Descendants().Single(e => Attr(e, "Text").StartsWith("{Binding " + source));
        var live = Tile("TotalLiveEventsCaptured").Ancestors().First(a => Attr(a, "Visibility").Contains("NetworkOnly"));
        Assert.Contains(Tile("LiveAlerts.Count"), live.Descendants());
        Assert.Contains(Tile("LiveRemoteTargetHost"), live.Descendants());
        Assert.DoesNotContain(live.Descendants(), e => Attr(e, "Text").Contains("TotalEventsTile"));

        // the state is said also when the network functions are off: the heading is not under the condition of the cards
        var state = live.Elements().First();
        Assert.Contains(state.Descendants(), s => Attr(s, "Property") == "Text" && Attr(s, "Value") == "În timp real: oprit");
        var on = state.Descendants().Single(t => t.Name.LocalName == "DataTrigger");
        Assert.Equal(("{Binding IsLiveMonitoringActive}", "True"), (Attr(on, "Binding"), Attr(on, "Value")));
        Assert.Equal("În timp real: pornit", Attr(on.Elements().Single(), "Value"));
        // and with them off the reason stands there too
        var off = live.Descendants().Single(t => t.Name.LocalName == "DataTrigger" && Attr(t, "Binding") == "{Binding IsAirGappedMode}");
        Assert.Equal("{Binding NetworkOffReason}", Attr(off.Elements().Single(), "Value"));
        Assert.Equal(typeof(string), typeof(MainViewModel).GetProperty("NetworkOffReason")?.PropertyType);

        // the two groups are stacked: in one cell of a grid they would cover each other
        var both = live.Parent!;
        Assert.Equal("StackPanel", both.Name.LocalName);
        Assert.Same(both, Tile("TotalEventsTile").Ancestors().First(a => a.Name.LocalName == "UniformGrid").Parent);
    }

    // ---------------------------------------------------------------- T12-12, T11-28

    [Fact]
    public void The_title_of_the_dashboard_shares_its_row_with_nothing_and_the_counters_wrap()
    {
        var page = Dashboard();
        var title = page.Descendants().Single(e => Attr(e, "Style") == "{StaticResource PageTitleStyle}");
        Assert.Equal("StackPanel", title.Parent!.Name.LocalName);
        Assert.Equal("", Attr(title.Parent, "Orientation"));
        var badge = page.Descendants().Single(e => Attr(e, "Text") == "{Binding ProvenanceStatusMessage}");
        Assert.Equal("Wrap", Attr(badge, "TextWrapping"));
        Assert.DoesNotContain(badge.Ancestors(), a => Attr(a, "Orientation") == "Horizontal");   // there a text never wraps
        foreach (var counter in new[] { "CriticalAlertsCount", "HighAlertsCount", "MediumAlertsCount", "LowAlertsCount" })
            Assert.Equal("WrapPanel", page.Descendants().Single(e => Attr(e, "Text").StartsWith("{Binding " + counter)).Parent!.Parent!.Name.LocalName);
    }

    [Fact]
    public void The_alerts_of_the_loaded_data_have_one_name_on_the_dashboard()
    {
        var page = Dashboard();
        Assert.Equal("Alerte corelate", Attr(page.Descendants().Single(e => Attr(e, "ItemsSource") == "{Binding IssuesView}"), "AutomationProperties.Name"));
        Assert.Equal(2, page.Descendants().Count(e => Attr(e, "Text") == "Alerte corelate"));   // the card and the title of the list
        Assert.DoesNotContain("Coada de amenințări", page.ToString());
        Assert.DoesNotContain("Gravitatea", page.ToString());                                    // the table and the filters say „Severitate”
    }

    // ---------------------------------------------------------------- T11-4

    [Fact]
    public void A_page_that_is_off_is_found_by_the_quick_jump_and_says_why_and_who_turns_it_on()
    {
        foreach (var module in NetworkEditions)
        {
            var open = ModuleCatalog.Menu(module, AppMode.AirGapped, [], _ => true).SelectMany(s => s.Pages).Select(p => new NavigationEntry(p.Title, p.Tab, true, "")).ToList();
            var all = MainViewModel.WithOffPages(open, module, AppMode.AirGapped, _ => true);

            var live = Assert.Single(MainViewModel.PaletteFilter(all, "monitorizare timp real"));
            Assert.Equal((11, false, ModuleCatalog.NetworkOffReason(module)), (live.Tab, live.Enabled, live.Reason));
            Assert.Contains("semnată de furnizor", live.Reason);
            Assert.Contains("LogAnalyzer.policy", live.Reason);
            Assert.Contains("repornește", live.Reason);
            Assert.False(Assert.Single(all, p => p.Tab == 15).Enabled);
            // what reads the loaded logs opens: the evidence announced after an import is reached
            Assert.True(MainViewModel.PaletteFilter(all, "kerberos")[0] is { Tab: 8, Enabled: true, Title: "Active Directory" });
            // the pages that open come first, so Enter never lands on one that is off while another matches
            var domain = MainViewModel.PaletteFilter(all, "utilizatori").Select(p => p.Enabled).ToList();
            Assert.Contains(false, domain);
            Assert.Equal(domain.OrderByDescending(e => e), domain);

            // nothing is off with the network functions on; a page the licence does not have is not announced at all
            Assert.Empty(ModuleCatalog.OffPages(module, AppMode.Network, _ => true));
            Assert.DoesNotContain(MainViewModel.WithOffPages(open, module, AppMode.AirGapped, f => f != LicenseFeatures.CollectLan), p => !p.Enabled);
        }
        foreach (var mode in new[] { AppMode.AirGapped, AppMode.Network }) Assert.Empty(ModuleCatalog.OffPages(StationPosture.Standalone, mode, _ => true));
    }

    [Fact]
    public void The_quick_jump_shows_the_reason_under_a_page_that_cannot_be_pressed()
    {
        var item = Xaml("Views/Controls/CommandPalette.xaml").Descendants().Single(e => e.Name.LocalName == "DataTemplate");
        Assert.Equal("{Binding Enabled}", Attr(item.Descendants().Single(e => e.Name.LocalName == "Button"), "IsEnabled"));
        Assert.Equal("{StaticResource EmptyHintStyle}", Attr(item.Descendants().Single(e => Attr(e, "Text") == "{Binding Reason}"), "Style"));   // wraps, and is hidden without a reason
    }

    [Fact]
    public void The_mode_badge_explains_itself_with_the_words_of_the_quick_jump()
    {
        foreach (var module in NetworkEditions)
        {
            Assert.Equal(ModuleCatalog.NetworkOffReason(module), ModuleCatalog.ModeExplanation(module, airGapped: true));
            Assert.DoesNotContain("oprite", ModuleCatalog.ModeExplanation(module, airGapped: false));
        }
        Assert.Contains("nu conține funcții de rețea", ModuleCatalog.ModeExplanation(StationPosture.Standalone, airGapped: true));
        // the rule itself: the path in the text is the one the application reads
        Assert.Contains(@"%ProgramData%\LogAnalyzer", ModuleCatalog.NetworkOffReason(StationPosture.Internet));
        Assert.EndsWith("LogAnalyzer/LogAnalyzer.policy", EditionPolicyVerifier.DefaultPolicyPath.Replace('\\', '/'));
        Assert.Equal(typeof(string), typeof(MainViewModel).GetProperty("ModeExplanation")?.PropertyType);
    }

    /// <summary>The menu, the title and the report buttons of tab 8 follow the edition; the window must show the same page.</summary>
    [Fact]
    public void The_window_shows_in_tab_8_the_page_the_menu_names_and_the_badge_has_the_explanation()
    {
        var window = Xaml("MainWindow.xaml");
        var ad = window.Descendants().Single(e => e.Name.LocalName == "ActiveDirectoryAuditView");
        var local = Assert.Single(ad.Parent!.Elements(), e => e.Name.LocalName == "KerberosAndLateralMovementView");
        Assert.EndsWith("LocalAccountsScope.NetworkOnly}", Attr(ad, "Visibility"));
        Assert.EndsWith("LocalAccountsScope.InsulaOnly}", Attr(local, "Visibility"));
        Assert.Contains(window.Descendants(), e => Attr(e, "ToolTip") == "{Binding ModeExplanation}");
    }

    [Fact]
    public void The_report_buttons_make_the_report_of_the_page_they_are_on()
    {
        foreach (var module in NetworkEditions)
        {
            Assert.False(MainViewModel.LocalAccountsReport(module, 8));
            Assert.True(MainViewModel.LocalAccountsReport(module, RoleProfiles.TabLocalAccounts));
        }
        Assert.True(MainViewModel.LocalAccountsReport(StationPosture.Standalone, 8));
    }

    // ---------------------------------------------------------------- T11-25

    [Theory]
    [InlineData("Views/ActiveDirectoryAuditView.xaml")]
    [InlineData("Views/KerberosAndLateralMovementView.xaml")]
    public void A_long_text_in_a_cell_takes_two_lines_and_an_ellipsis(string view)
    {
        string[] shortOnes = ["MitreTechniqueId", "Timestamp", "LogonText", "LogoffText", "HoursText", "LockedText", "LockCount", "UnlockCount"];
        var columns = Xaml(view).Descendants().Where(e => e.Name.LocalName == "DataGridTextColumn").ToList();
        Assert.True(columns.Count > 25);
        var cut = columns.Where(c => Attr(c, "ElementStyle").Length == 0 && !shortOnes.Any(s => Attr(c, "Binding").Contains(s))).Select(c => Attr(c, "Header")).ToList();
        Assert.True(cut.Count == 0, string.Join(", ", cut));
    }
}
