using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Input;
using System.Xml.Linq;
using LogAnalyzer.UI.Views;
using LogAnalyzer.UI.Views.Controls;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// The frame of the application on a small laptop (1366x768 at 125 %) and with the keyboard (testers T10, T11 and T12). The windows themselves open only on Windows; here the places
/// of the elements are read from the XAML and the rules without a window are called.
/// </summary>
public class SmallScreenAndKeyboardX12Tests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static string PathOf(string file) => Path.Combine(DesignSweepTests.AppDir(), file);
    private static XDocument Xaml(string file) => XDocument.Load(PathOf(file));
    private static string Source(string file) => File.ReadAllText(PathOf(file));
    private static XElement Named(XDocument doc, string name) => doc.Descendants().Single(e => (string?)e.Attribute(X + "Name") == name);
    private static bool Scrolls(XElement e) => e.Ancestors().Any(a => a.Name.LocalName == "ScrollViewer");
    private static string? Setter(XElement style, string property) =>
        (string?)style.Elements().SingleOrDefault(e => e.Name.LocalName == "Setter" && (string?)e.Attribute("Property") == property)?.Attribute("Value");

    // ---------------------------------------------------------------- the sign-in window

    /// <summary>T12-1, T12-2: with a long notice, or on 1366x768 at 125 %, the box that switches on every button was under the edge of the window.</summary>
    [Fact]
    public void The_box_of_the_notice_is_outside_everything_that_scrolls_and_beside_the_buttons_it_enables()
    {
        var doc = Xaml("Views/SignInWindow.xaml");
        var box = Named(doc, "NoticeAck");
        Assert.False(Scrolls(box));
        Assert.True(Scrolls(Named(doc, "NoticeText")));
        Assert.Equal("NoticeScroll", (string?)Named(doc, "NoticeText").Ancestors().First(a => a.Name.LocalName == "ScrollViewer").Attribute(X + "Name"));
        // in the column of the buttons, under the sentence that asks for it and before the other box
        Assert.DoesNotContain(Named(doc, "LeftColumn"), box.Ancestors());
        Assert.Same(Named(doc, "IntroText"), box.ElementsBeforeSelf().Last());
        Assert.Contains(Named(doc, "StorePanel"), box.ElementsAfterSelf());
    }

    [Theory]
    [InlineData(500, 390)]
    [InlineData(300, 190)]
    [InlineData(110, 0)]
    [InlineData(60, 0)]
    public void The_identity_of_the_station_leaves_room_for_the_notice(double column, double identity)
    {
        Assert.Equal(identity, SignInWindow.IdentityHeight(column));
        Assert.Contains("IdentityScroll.MaxHeight = IdentityHeight(e.NewSize.Height)", Source("Views/SignInWindow.xaml.cs"));
    }

    /// <summary>T10-30: the button that had the focus was switched off while the password was checked, and the next letters went nowhere.</summary>
    [Fact]
    public void After_a_refused_password_the_cursor_is_in_the_password_box()
    {
        var code = Source("Views/SignInWindow.xaml.cs");
        var click = code[code.IndexOf("void Password_Click(", StringComparison.Ordinal)..];
        var last = click[click.IndexOf("finally", StringComparison.Ordinal)..];
        last = last[..last.IndexOf("            }", StringComparison.Ordinal)];
        Assert.True(last.IndexOf("PasswordBox.Clear()", StringComparison.Ordinal) < last.IndexOf("if (!_answered) PasswordBox.Focus()", StringComparison.Ordinal), last);
    }

    // ---------------------------------------------------------------- the pages

    /// <summary>T12-8: „Panou” sat, 560 high, in a viewport of 343; its own scroll area took the wheel and the last part of the page could not be reached with it.</summary>
    [Fact]
    public void A_page_that_scrolls_itself_is_as_high_as_the_window_gives_it()
    {
        Assert.Equal(343, LazyPage.PageSize(1126, 343, 0, 0).Height);
        Assert.Contains("ScrollsItself(view) ? 0 : MinPageHeight", Source("Views/Controls/LazyPage.cs"));
        // the pages it is about: the whole page is one scroll area, with a bar when it is needed
        foreach (var page in new[] { "AttackStoryline", "Auth", "Dashboard", "Register", "RiskAnalysis", "Settings" })
        {
            var root = Xaml($"Views/{page}View.xaml").Root!.Elements().First(e => !e.Name.LocalName.Contains('.'));
            Assert.Equal("ScrollViewer", root.Name.LocalName);
            Assert.Equal("Auto", (string?)root.Attribute("VerticalScrollBarVisibility"));
        }
    }

    // ---------------------------------------------------------------- the main window

    /// <summary>T11-20: scrolled to its end, the list „Avansat” moved by the height of the three buttons whenever the page changed. T9-18 stays: hidden, they take nothing from the list.</summary>
    [Fact]
    public void The_list_of_pages_keeps_its_place_when_the_quick_buttons_come_and_go()
    {
        var doc = Xaml("MainWindow.xaml");
        var buttons = Named(doc, "QuickButtons");
        var room = Named(doc, "QuickButtonsRoom");
        Assert.Equal(3, buttons.Elements().Count(e => e.Name.LocalName == "Button"));
        Assert.Equal("{Binding ActualHeight, ElementName=QuickButtons}", (string?)room.Attribute("Height"));
        // at the end of the list, after its last page
        var list = room.Parent!;
        Assert.Same(room, list.Elements().Last());
        Assert.Contains(list.Elements(), e => e.Name.LocalName == "ItemsControl" && (string?)e.Attribute("ItemsSource") == "{Binding AdvancedMenu}");
        Assert.Contains(list.Ancestors(), a => a.Name.LocalName == "Expander");
        Assert.DoesNotContain(buttons.Ancestors(), a => a.Name.LocalName == "Expander");
        // one of the two is there, never both and never none
        Assert.Equal(("True", "Visibility", "Collapsed"), Trigger(room));
        Assert.Equal(("False", "Height", "0"), Trigger(buttons.Parent!));
    }

    private static (string?, string?, string?) Trigger(XElement e)
    {
        var t = e.Elements().Single(c => c.Name.LocalName.EndsWith(".Style", StringComparison.Ordinal)).Descendants().Single(d => d.Name.LocalName == "DataTrigger");
        Assert.Equal("{Binding ShowEventTableButtons}", (string?)t.Attribute("Binding"));
        var s = t.Elements().Single();
        return ((string?)t.Attribute("Value"), (string?)s.Attribute("Property"), (string?)s.Attribute("Value"));
    }

    /// <summary>T12-13: the search box was measured at 440 and shown in less, so its right edge and the end of its hint were cut.</summary>
    [Fact]
    public void The_search_box_is_measured_again_at_the_width_it_gets()
    {
        var code = Source("MainWindow.xaml.cs");
        var decorator = code[code.IndexOf("class NoWidthOfItsOwn", StringComparison.Ordinal)..];
        var arrange = decorator[decorator.IndexOf("ArrangeOverride(Size arrangeSize)", StringComparison.Ordinal)..];
        Assert.True(arrange.IndexOf("Child.Measure(arrangeSize)", StringComparison.Ordinal) < arrange.IndexOf("base.ArrangeOverride(arrangeSize)", StringComparison.Ordinal));
        Assert.Contains("Child.Measure(new Size(_width, constraint.Height))", decorator);   // the same width at the next measure: the layout settles
    }

    /// <summary>T12-20: with the focus on „Schimbă scopul…”, Ctrl+Enter opened that window again and no control started.</summary>
    [Theory]
    [InlineData(Key.Enter, ModifierKeys.Control, true, true)]
    [InlineData(Key.Enter, ModifierKeys.Control, false, false)]   // the KeyBinding of the window does it
    [InlineData(Key.Enter, ModifierKeys.None, true, false)]       // the press of the button
    [InlineData(Key.Enter, ModifierKeys.Control | ModifierKeys.Shift, true, false)]
    [InlineData(Key.Space, ModifierKeys.Control, true, false)]
    public void Ctrl_Enter_on_a_button_starts_the_control(Key key, ModifierKeys modifiers, bool onButton, bool starts) =>
        Assert.Equal(starts, MainWindow.StartsControl(key, modifiers, onButton));

    [Fact]
    public void Ctrl_Enter_never_presses_the_button_that_has_the_focus()
    {
        var code = Source("MainWindow.xaml.cs");
        var handler = code[code.IndexOf("if (!StartsControl(e.Key", StringComparison.Ordinal)..];
        handler = handler[..handler.IndexOf("            };", StringComparison.Ordinal)];
        Assert.True(handler.IndexOf("e.Handled = true", StringComparison.Ordinal) < handler.IndexOf("RunStationControlCommand.CanExecute(null)", StringComparison.Ordinal), handler);
        Assert.Contains("RunStationControlCommand.Execute(null)", handler);
    }

    /// <summary>T12-18: an entry of the menu reached with Tab opened with Space only.</summary>
    [Fact]
    public void Enter_opens_the_page_of_a_menu_entry() =>
        Assert.Equal("True", Setter(Xaml("Themes/Components/Navigation.xaml").Root!.Elements().Single(e => (string?)e.Attribute(X + "Key") == "SidebarTabStyle"), "KeyboardNavigation.AcceptsReturn"));

    // ---------------------------------------------------------------- the scope of the case

    /// <summary>T12-11: „Confirmă scopul” was under the edge of the window, and the answer to a refused confirmation with it.</summary>
    [Fact]
    public void The_buttons_of_the_scope_and_what_is_missing_stay_in_view()
    {
        var doc = Xaml("Views/ScopeDialog.xaml");
        var buttons = doc.Descendants().Where(e => e.Name.LocalName == "Button").ToList();
        Assert.Equal(new[] { "Confirmă scopul", "Mai târziu" }, buttons.Select(b => (string?)b.Attribute("Content")));
        Assert.All(buttons, b => Assert.False(Scrolls(b)));
        Assert.False(Scrolls(Named(doc, "ErrorText")));
        Assert.False(Scrolls(Named(doc, "PeriodWarningText")));
        foreach (var field in new[] { "PurposeBox", "FromPicker", "ToPicker", "MarkingBox" }) Assert.True(Scrolls(Named(doc, field)), field);
    }

    /// <summary>T10-23: the template of the date field draws a border of its own, so the red one never came.</summary>
    [Fact]
    public void A_missing_date_is_framed_and_the_marking_is_the_one_the_reports_would_take()
    {
        var doc = Xaml("Views/ScopeDialog.xaml");
        Assert.Same(Named(doc, "FromFrame"), Named(doc, "FromPicker").Parent);
        Assert.Same(Named(doc, "ToFrame"), Named(doc, "ToPicker").Parent);
        var code = Source("Views/ScopeDialog.xaml.cs");
        Assert.Contains("\"period.from\" => FromFrame", code);
        Assert.Contains("\"period.to\" or \"period (to precedes from)\" => ToFrame", code);
        Assert.Contains("if (_draft is null && string.IsNullOrWhiteSpace(_form.Marking)) _form.Marking = LogAnalyzer.UI.Services.ReportMarking.Proposed;", code);
    }

    // ---------------------------------------------------------------- the glossary, the guide, the notes, Acasă

    /// <summary>T10-18, T12-10: a column as wide as its longest name left the explanations 110 px.</summary>
    [Fact]
    public void The_columns_of_the_glossary_share_the_width_and_wrap()
    {
        var columns = Xaml("Views/GlossaryWindow.xaml").Descendants().Where(e => e.Name.LocalName == "DataGridTextColumn").ToList();
        Assert.True(columns.Count >= 3);
        foreach (var c in columns)
        {
            Assert.EndsWith("*", (string?)c.Attribute("Width"));
            Assert.Contains(c.Descendants(), s => (string?)s.Attribute("Property") == "TextWrapping" && (string?)s.Attribute("Value") == "Wrap");
        }
    }

    /// <summary>T10-20, T11-30, T12-16: three places said „3 ecrane” and the guide had more. No place counts them.</summary>
    [Fact]
    public void No_place_says_how_many_screens_the_guide_has()
    {
        foreach (var file in new[] { "Views/HomeView.xaml", "Views/GlossaryWindow.xaml", "Views/FirstRunGuideWindow.xaml", "ViewModels/FirstRunGuideViewModel.cs" })
            Assert.DoesNotMatch(new Regex("(\\d+|două|trei|patru|cinci|șase) (de )?ecrane", RegexOptions.IgnoreCase), Source(file));
        Assert.Contains("<Run Text=\"Ghid de început\"/>", Source("Views/HomeView.xaml"));
        Assert.Contains("Content=\"Ghid de început\"", Source("Views/GlossaryWindow.xaml"));
    }

    /// <summary>T12-19: „Notițe” opened with the focus still on its button, outside the panel: the letters went nowhere and Escape did not close it.</summary>
    [Fact]
    public void The_notes_open_with_the_cursor_in_the_note()
    {
        Assert.Equal("Notă nouă", (string?)Named(Xaml("Views/Controls/AnalystNotesDrawer.xaml"), "NoteBox").Attribute("AutomationProperties.Name"));
        Assert.Matches(new Regex("IsVisibleChanged \\+= .*?e\\.NewValue is true.*?NoteBox\\.Focus\\(\\)", RegexOptions.Singleline), Source("Views/Controls/AnalystNotesDrawer.xaml.cs"));
    }

    /// <summary>T12-21: the name of a recent case ended against „Deschide”.</summary>
    [Fact]
    public void The_name_of_a_recent_case_keeps_clear_of_its_button()
    {
        var name = Xaml("Views/HomeView.xaml").Descendants().Single(e => e.Name.LocalName == "TextBlock" && (string?)e.Attribute("ToolTip") == "{Binding Entry.Path}");
        Assert.True(double.Parse(((string?)name.Attribute("Margin"))!.Split(',')[2]) >= 8);
    }
}
