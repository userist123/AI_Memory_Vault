using System;
using System.IO;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 17, V11: „Acasă” says whose result it shows.</summary>
public class HomeSaleV11Tests
{
    private static string AppDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) d = d.Parent;
        return Path.Combine(d!.FullName, "LogAnalyzer.App");
    }

    private static string Src(params string[] parts) => File.ReadAllText(Path.Combine(AppDir(), Path.Combine(parts)));

    [Fact]
    public void No_page_says_there_are_no_data_while_cases_are_saved_or_data_are_loaded()
    {
        var state = LogAnalyzer.UI.Services.CollectAllState.Instance;
        var list = new System.Collections.ObjectModel.ObservableCollection<int>();
        var (cases, loaded) = (state.HasSavedCases, state.HasLoadedData);
        try
        {
            state.Clear(); state.HasSavedCases = false; state.HasEarlierControls = false;
            state.WatchLoadedData(list);
            Assert.False(state.HasLoadedData);
            list.Add(1);
            Assert.True(state.HasLoadedData);
            list.Clear();
            Assert.False(state.HasLoadedData);
            state.HasSavedCases = true;
            Assert.True(state.OfferHiddenOnHome);
        }
        finally { state.HasSavedCases = cases; state.HasLoadedData = loaded; }
        Assert.Contains("{Binding HasLoadedData}", Src("Views", "Controls", "NoDataPanel.xaml"));
        var home = Src("Views", "HomeView.xaml");
        Assert.True(home.IndexOf("Ce doriți să faceți?", StringComparison.Ordinal) < home.IndexOf("<ctrl:NoDataPanel", StringComparison.Ordinal));
    }

    [Fact]
    public void The_locked_screen_says_whose_session_it_is_and_the_header_can_lock_it()
    {
        Assert.Equal("Sesiunea lui admin.demo (Ofițer Demonstrativ), blocată la 06:14.",
            LogAnalyzer.UI.Services.SessionTexts.LockedHeading("admin.demo", "Ofițer Demonstrativ", new DateTimeOffset(2026, 12, 23, 4, 14, 0, TimeSpan.Zero)));
        Assert.Equal("Ați blocat sesiunea.", LogAnalyzer.UI.Services.SessionTexts.LockedText(LogAnalyzer.Dfir.Auth.AuthService.ManualLockReason));
        Assert.Contains("Jurnalul de audit", LogAnalyzer.UI.Services.SessionTexts.LockedText(LogAnalyzer.Dfir.Auth.AuthService.AuditUnreadableReason));
        var main = Src("MainWindow.xaml");
        Assert.Contains("Header=\"Blochează acum\"", main);
        Assert.Contains("{Binding Auth.SignOutCommand}", main);
        Assert.Contains("PasswordBox.Focus()", Src("Views", "SignInWindow.xaml.cs"));
        Assert.Contains(LogAnalyzer.UI.Services.KeyboardShortcuts.All, k => k is { Key: "L", Modifiers: "Control+Shift" });
    }

    [Fact]
    public void The_scope_dialog_names_the_missing_fields_as_the_screen_does()
    {
        var text = LogAnalyzer.UI.Views.ScopeMissingText.Of(["purpose", "system category (classified/unclassified)"]);
        Assert.Equal("Câmpuri lipsă sau inconsistente: „Scop”, „Clasificare”", text);
        Assert.Equal("", LogAnalyzer.UI.Views.ScopeMissingText.Of([]));
        var xaml = Src("Views", "ScopeDialog.xaml");
        Assert.Contains("Text=\"Scop *:\"", xaml);
        Assert.Contains("Text=\"Clasificare *:\"", xaml);
        Assert.DoesNotContain("Width=\"200\"", xaml);
    }

    [Fact]
    public void Evidence_from_another_station_is_a_first_action_on_a_connected_station_and_recent_cases_differ()
    {
        var p = LogAnalyzer.Core.Services.Edition.RoleProfiles.For(LogAnalyzer.Core.Services.Edition.StationRole.Control,
            new LogAnalyzer.Core.Services.Edition.UnclassifiedEditionProfile(), LogAnalyzer.Core.Services.Connectivity.AppMode.AirGapped);
        Assert.Contains(p.PrimaryIntents, i => i.Key == "analyze_evidence");
        Assert.Equal("check_station", p.PrimaryIntents[0].Key);
        Assert.Contains(p.MoreIntents, i => i.Key == "control_report");
        var view = new LogAnalyzer.Dfir.Case.RecentCaseView(new("/x/users/user/cases/caz-2", "Caz", DateTimeOffset.UnixEpoch, "ACTIVE"), false);
        Assert.Equal("…\\cases\\caz-2", view.PathTail);
        Assert.Equal("", view.StationText);
    }

    [Fact]
    public void The_case_result_stands_under_its_sentence_and_the_control_card_has_its_own_title()
    {
        var xaml = Src("Views", "HomeView.xaml");
        int sentence = xaml.IndexOf("{Binding OpenCaseLine}", StringComparison.Ordinal);
        int result = xaml.IndexOf("{Binding AttentionLabel}", StringComparison.Ordinal);
        int card = xaml.IndexOf("{Binding ControlTitle}", StringComparison.Ordinal);
        int numbers = xaml.IndexOf("{Binding QuickControl.ResultCounts}", StringComparison.Ordinal);
        Assert.True(sentence > 0 && sentence < result && result < card && card < numbers);
        Assert.Equal("Controlul stației LAB-PC, 23.12.2026, 05:54",
            StationControlViewModel.ControlTitleText("LAB-PC", new DateTimeOffset(2026, 12, 23, 3, 54, 0, TimeSpan.Zero)));
    }
}
