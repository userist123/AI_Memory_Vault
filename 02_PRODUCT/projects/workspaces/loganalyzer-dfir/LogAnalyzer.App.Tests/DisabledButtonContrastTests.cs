using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The text of a disabled button has at least 4.5:1 on its ground (T9-8).</summary>
public class DisabledButtonContrastTests
{
    private static string Theme(string file) => File.ReadAllText(Path.Combine(DesignSweepTests.AppDir(), "Themes", file));

    private static double Luminance(string name)
    {
        var hex = Regex.Match(Theme("Tokens/ColorTokens.xaml"), "x:Key=\"" + name + "\">#([0-9A-Fa-f]{6})<").Groups[1].Value;
        double Channel(int at)
        {
            var c = int.Parse(hex.Substring(at, 2), NumberStyles.HexNumber) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    [Theory]
    [InlineData("Surface1Color")]   // the Fluent buttons and the chips
    [InlineData("Surface3Color")]   // the accent button of the frame
    public void The_muted_ink_is_readable_on_the_ground_of_a_disabled_button(string ground) =>
        Assert.True((Luminance(ground) + 0.05) / (Luminance("TextMutedColor") + 0.05) >= 4.5);

    [Theory]
    [InlineData("Button")]
    [InlineData("AccentButton")]
    [InlineData("ToggleButton")]
    [InlineData("RepeatButton")]
    public void The_fluent_buttons_take_their_disabled_colours_from_us(string kind)
    {
        var theme = Theme("Components/Buttons.xaml");
        Assert.Contains($"x:Key=\"{kind}ForegroundDisabled\" Color=\"{{StaticResource TextMutedColor}}\"", theme);
        Assert.Contains($"x:Key=\"{kind}BackgroundDisabled\" Color=\"{{StaticResource Surface1Color}}\"", theme);
    }
}
