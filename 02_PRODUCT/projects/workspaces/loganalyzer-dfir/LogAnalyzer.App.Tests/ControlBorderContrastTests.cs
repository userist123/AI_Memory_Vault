using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// Tester T12: the edges of buttons and boxes were #D4DAE2 on white, 1.4:1, so on a poor screen a box was not seen as one. The edge of a control that can be used has at least 3:1
/// (WCAG 2.1, 1.4.11) against every ground it can stand on; cards and separators stay pale.
/// </summary>
public class ControlBorderContrastTests
{
    private static readonly XNamespace X = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly XNamespace P = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private static XDocument Theme(string file) => XDocument.Load(Path.Combine(DesignSweepTests.AppDir(), "Themes", file));

    private static string Hex(string token) => Theme("Tokens/ColorTokens.xaml").Root!.Elements(P + "Color").Single(e => (string?)e.Attribute(X + "Key") == token).Value.Trim();

    private static double Luminance(string hex)
    {
        Assert.Matches("^#[0-9A-Fa-f]{6}$", hex);
        double Channel(int at)
        {
            var c = int.Parse(hex.Substring(at, 2), NumberStyles.HexNumber) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    private static double Contrast(string a, string b)
    {
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    [Fact]
    public void The_formula_is_the_one_of_WCAG()
    {
        Assert.Equal(21, Contrast("#000000", "#FFFFFF"), 3);
        Assert.Equal(1, Contrast("#7A8593", "#7A8593"), 3);
        Assert.Equal(1.41, Contrast(Hex("HairlineBorderColor"), Hex("Surface2Color")), 2);   // what the tester measured
    }

    [Theory]
    [InlineData("CanvasColor")]
    [InlineData("WorkspaceColor")]
    [InlineData("Surface1Color")]
    [InlineData("Surface2Color")]
    [InlineData("Surface3Color")]
    [InlineData("ElevatedPanelColor")]
    [InlineData("FrameColor")]
    [InlineData("FrameRaisedColor")]
    [InlineData("FrameActiveColor")]
    public void The_edge_of_a_control_is_seen_on_every_ground(string ground)
    {
        var ratio = Contrast(Hex("ControlBorderColor"), Hex(ground));
        Assert.True(ratio >= 3.0, $"{ground}: {ratio:0.00}:1");
    }

    [Theory]
    [InlineData("CanvasColor")]
    [InlineData("WorkspaceColor")]
    [InlineData("Surface2Color")]
    public void The_edge_of_a_box_with_the_focus_is_seen_too(string ground) => Assert.True(Contrast(Hex("PrimaryAccentColor"), Hex(ground)) >= 3.0);

    /// <summary>The keys from which the Fluent templates take the edge of a control that can be used: a dictionary merged after theirs gives them the token.</summary>
    [Theory]
    [InlineData("Buttons", "ButtonBorderBrush")]
    [InlineData("Buttons", "ButtonBorderBrushPointerOver")]
    [InlineData("Buttons", "ButtonBorderBrushPressed")]
    [InlineData("Buttons", "ControlElevationBorderBrush")]
    [InlineData("Buttons", "ToggleButtonBorderBrushPressed")]
    [InlineData("Buttons", "RepeatButtonBorderBrushPressed")]
    [InlineData("Inputs", "TextControlElevationBorderBrush")]
    [InlineData("Inputs", "TextControlBorderBrush")]
    [InlineData("Inputs", "TextControlBorderBrushPointerOver")]
    [InlineData("Inputs", "ComboBoxBorderBrush")]
    [InlineData("Inputs", "ComboBoxBorderBrushPointerOver")]
    [InlineData("Inputs", "ComboBoxBorderBrushPressed")]
    [InlineData("Inputs", "CheckBoxCheckBackgroundStrokeUnchecked")]
    [InlineData("Inputs", "CheckBoxCheckBackgroundStrokeUncheckedPointerOver")]
    [InlineData("Inputs", "CheckBoxCheckBackgroundStrokeUncheckedPressed")]
    [InlineData("Inputs", "RadioButtonOuterEllipseStroke")]
    [InlineData("Inputs", "RadioButtonOuterEllipseStrokePointerOver")]
    [InlineData("Inputs", "RadioButtonOuterEllipseStrokePressed")]
    public void The_fluent_controls_take_their_edge_from_the_token(string file, string key)
    {
        var brush = Theme($"Components/{file}.xaml").Root!.Elements(P + "SolidColorBrush").Single(e => (string?)e.Attribute(X + "Key") == key);
        Assert.Equal("{StaticResource ControlBorderColor}", (string?)brush.Attribute("Color"));
    }

    [Theory]
    [InlineData("Buttons", "HelpButtonStyle")]
    [InlineData("Buttons", "ChipTabStyle")]
    [InlineData("Buttons", "ActionRowStyle")]
    [InlineData("Frame", "FrameButtonStyle")]
    [InlineData("Frame", "FrameSearchBoxStyle")]
    public void The_controls_with_a_template_of_ours_use_it_too(string file, string style) =>
        Assert.Equal("{StaticResource ControlBorderBrush}", Border(Theme($"Components/{file}.xaml").Root!.Elements(P + "Style").Single(e => (string?)e.Attribute(X + "Key") == style)));

    [Fact]
    public void The_date_field_asks_for_it() =>
        Assert.Equal("{StaticResource ControlBorderBrush}", Border(Theme("Components/Inputs.xaml").Root!.Elements(P + "Style").Single(e => (string?)e.Attribute("TargetType") == "DatePicker")));

    /// <summary>Only controls: a card, a table line or a separator with the strong edge would make every page a grid of boxes.</summary>
    [Fact]
    public void Cards_tables_and_separators_stay_pale()
    {
        foreach (var file in new[] { "Cards", "DataGrids", "Page" })
            Assert.DoesNotContain("ControlBorder", Theme($"Components/{file}.xaml").ToString());
        Assert.Equal("{StaticResource FrameBorderBrush}", Border(Theme("Components/Frame.xaml").Root!.Elements(P + "Style").Single(e => (string?)e.Attribute(X + "Key") == "FrameChipStyle")));
        var table = Theme("Components/DataGrids.xaml").Root!.Elements(P + "Style").Single(e => (string?)e.Attribute("TargetType") == "DataGrid");
        // the Fluent table takes these from a key that now belongs to the controls; ours names them itself
        foreach (var line in new[] { "BorderBrush", "HorizontalGridLinesBrush" }) Assert.Equal("{StaticResource BorderBrush}", Setter(table, line));
        Assert.Equal("Transparent", Setter(table, "VerticalGridLinesBrush"));
    }

    private static string? Border(XElement style) => Setter(style, "BorderBrush");
    private static string? Setter(XElement style, string property) => (string?)style.Elements(P + "Setter").Single(e => (string?)e.Attribute("Property") == property).Attribute("Value");
}
