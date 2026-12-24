using LogAnalyzer.UI.Views;
using Xunit;
using static LogAnalyzer.App.Tests.UiFrameAndSidebarTests;

namespace LogAnalyzer.App.Tests;

/// <summary>Appearance findings 10, 11, 16 and 19 (2026-12-22): what the screen says.</summary>
public sealed class UiTextTests
{
    [Theory]
    [InlineData("magazinul de certificate nu poate fi citit: x", "Magazinul de certificate nu poate fi citit: x")]
    [InlineData("șirul nu este bun", "Șirul nu este bun")]
    [InlineData("admin.demo este dezactivat", "admin.demo este dezactivat")]
    [InlineData("Parolă greșită.", "Parolă greșită.")]
    [InlineData("", "")]
    public void A_shown_message_starts_with_a_capital_but_a_name_is_left_as_written(string from, string shown) => Assert.Equal(shown, UiSentence.Start(from));

    [Fact]
    public void A_count_that_was_not_read_is_not_zero()
    {
        Assert.Equal("—", TileText.Count(0, read: false));
        Assert.Equal("—", TileText.Count(7, read: false));
        Assert.Equal("0", TileText.Count(0, read: true));
    }

    [Fact]
    public void The_local_accounts_page_names_no_edition_and_shows_no_number_before_reading()
    {
        var doc = Xaml("Views/KerberosAndLateralMovementView.xaml");
        var texts = doc.Descendants().Select(e => Attr(e, "Text")).ToList();
        Assert.DoesNotContain(texts, t => t.Contains("Ediția Standalone"));
        var badge = doc.Descendants().Single(e => Attr(e, "Text") == "Stație fără rețea").Parent!;
        Assert.Contains("IsAirGappedMode", Attr(badge, "Visibility"));
        foreach (var tile in new[] { "SamEventsTile", "SamAdminTile", "SamUsbTile", "SamAuditTile", "SamPrivilegeTile", "LolbasTile" })
        {
            Assert.Contains("{Binding " + tile + "}", texts);
            Assert.NotNull(typeof(LogAnalyzer.UI.ViewModels.MainViewModel).GetProperty(tile));
        }
        Assert.Equal(6, texts.Count(t => t == "necitit"));
    }

    [Theory]
    [InlineData("Views/GlossaryWindow.xaml")]
    [InlineData("Views/AlertDetailWindow.xaml")]
    [InlineData("Views/GenericDetailWindow.xaml")]
    [InlineData("Views/DeviceHistoryDialog.xaml")]
    [InlineData("Views/AboutWindow.xaml")]
    public void Escape_closes_a_window_that_only_shows_information(string view) =>
        Assert.Contains(Xaml(view).Descendants(), e => e.Name.LocalName == "Button" && Attr(e, "IsCancel") == "True");
}
