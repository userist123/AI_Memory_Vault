using System.IO;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Services.Edition;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Owner 2026-10-11: the transfer register is its own page, separate from the storage-media page.</summary>
public sealed class TransferRegisterPageTests
{
    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return Path.Combine(dir.FullName, "LogAnalyzer.App");
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }

    [Fact]
    public void The_transfer_register_is_at_its_main_window_tab_and_has_a_sidebar_entry()
    {
        var xaml = File.ReadAllText(Path.Combine(AppDir(), "MainWindow.xaml"));
        var pages = Regex.Matches(xaml, @"<TabItem><ctrl:LazyPage>.*?</TabItem>", RegexOptions.Singleline);
        Assert.Contains("<views:TransferRegisterView DataContext=\"{Binding Transfer}\"/>", pages[RoleProfiles.TabTransferRegister].Value);
        // 2026-11-05: the Avansat menu is generated from the catalog, so the sidebar entry is a catalog page listed in it
        Assert.Contains(LogAnalyzer.Core.Services.Edition.ModuleCatalog.Menu(LogAnalyzer.Core.Services.Edition.StationPosture.Standalone, LogAnalyzer.Core.Services.Connectivity.AppMode.AirGapped, []).SelectMany(s => s.Pages),
                        p => p.Tab == RoleProfiles.TabTransferRegister);
    }

    [Fact]
    public void The_media_page_no_longer_holds_the_transfer_tab_and_links_to_the_new_page()
    {
        var xaml = File.ReadAllText(Path.Combine(AppDir(), "Views", "MediaCenterView.xaml"));
        Assert.DoesNotContain("TabItem Header=\"Registrul de transferuri\"", xaml);
        Assert.Contains("Deschide registrul de transferuri", xaml);
    }

    [Fact]
    public void The_controller_navigation_lists_the_transfer_register_next_to_the_media_register()
    {
        var nav = RoleProfiles.For(StationRole.Control, new ClassifiedEditionProfile(), LogAnalyzer.Core.Services.Connectivity.AppMode.AirGapped).Navigation.Select(n => n.Tab).ToList();
        Assert.Equal(nav.IndexOf(RoleProfiles.TabMediaRegister) + 1, nav.IndexOf(RoleProfiles.TabTransferRegister));
    }
}
