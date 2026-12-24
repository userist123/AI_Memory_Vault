using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tester T1, 22.12.2026: what a buyer reads and presses in the first hour.</summary>
public sealed class FirstHourT1Tests
{
    [Fact]
    public void Only_the_isolated_module_promises_that_it_changes_nothing()
    {
        Assert.Contains("nu modifică setările și jurnalele stației, nu instalează", FirstRunGuideViewModel.ScreensFor(StationPosture.Standalone)[0].Lines[1]);
        foreach (var p in new[] { StationPosture.IsolatedNetwork, StationPosture.Internet })
        {
            var text = string.Join(" ", FirstRunGuideViewModel.ScreensFor(p)[0].Lines);
            Assert.DoesNotContain("Aplicația doar citește", text);
            Assert.Contains("politici", text);
            Assert.Contains("confirmarea", text);
        }
    }

    [Fact]
    public void The_header_never_calls_the_connected_module_isolated()
    {
        Assert.DoesNotContain("izolat", ModuleCatalog.ModeBadge(StationPosture.Internet, airGapped: true));
        Assert.Equal("Mod: conectat", ModuleCatalog.ModeBadge(StationPosture.Internet, airGapped: false));
    }

    [Fact]
    public void A_policy_is_applied_or_rolled_back_only_where_the_edition_has_it()
    {
        var insula = new PolicyViewModel(null, new ClassifiedEditionProfile());
        insula.ApplyPlanCommand.Execute(null);
        Assert.Equal(PolicyViewModel.ApplyNotInThisModule, insula.Status);
        insula.Status = "";
        insula.RollbackLastCommand.Execute(null);
        Assert.Equal(PolicyViewModel.ApplyNotInThisModule, insula.Status);
        foreach (IEditionProfile edition in new IEditionProfile[] { new NetworkEditionProfile(), new UnclassifiedEditionProfile() })
        {
            var vm = new PolicyViewModel(null, edition);
            vm.ApplyPlanCommand.Execute(null);
            Assert.StartsWith("Ca să aplicați", vm.Status);   // the ordinary order of the steps
        }
    }

    [Fact]
    public void A_grey_sign_in_button_has_a_reason_and_a_forgotten_password_has_a_way()
    {
        Assert.Contains("bifați", LogAnalyzer.UI.Views.SignInHelp.NoticeReason(buttonsActive: false));
        Assert.Equal("", LogAnalyzer.UI.Views.SignInHelp.NoticeReason(buttonsActive: true));
        Assert.Contains("administrator Windows", LogAnalyzer.UI.Views.SignInHelp.ForgottenPassword);
    }

    [Fact]
    public void A_jump_enters_the_page_but_takes_nothing_from_the_menu_or_from_a_box()
    {
        var xaml = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "LogAnalyzer.App", "MainWindow.xaml"));
        Assert.Contains("x:Name=\"PageHost\"", xaml);
        var code = System.IO.File.ReadAllText(System.IO.Path.Combine(Root(), "LogAnalyzer.App", "MainWindow.PageFocus.cs"));
        Assert.Contains("!focusInMenu && !focusInVisibleBox", code);
        Assert.Contains("Key.F6", code);
    }

    private static string Root()
    {
        var d = AppContext.BaseDirectory;
        while (!System.IO.File.Exists(System.IO.Path.Combine(d, "LogAnalyzer.slnx"))) d = System.IO.Path.GetDirectoryName(d)!;
        return d;
    }
}
