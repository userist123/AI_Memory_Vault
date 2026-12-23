using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>No text under 12 px (TypographyTokens), in any XAML of the application (T9-7).</summary>
public class SmallestFontTests
{
    /// <summary>Files still with smaller letters, repaired by their owners: take a name out as its file is done; the list ends empty.</summary>
    private static readonly string[] NotYet =
    [
        "MainWindow.xaml", "Views/AlertDetailWindow.xaml", "Views/AuthView.xaml", "Views/Controls/AnalystNotesDrawer.xaml", "Views/GenericDetailWindow.xaml",
        "Views/KerberosAndLateralMovementView.xaml", "Views/PolicyView.xaml", "Views/SplashWindow.xaml", "Views/TransferRegisterView.xaml",
    ];

    [Fact]
    public void No_hand_written_font_is_smaller_than_12()
    {
        var app = DesignSweepTests.AppDir();
        var tiny = new List<string>();
        foreach (var file in Directory.EnumerateFiles(app, "*.xaml", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(app, file).Replace('\\', '/');
            if (rel.StartsWith("obj/", StringComparison.Ordinal) || rel.StartsWith("bin/", StringComparison.Ordinal) || NotYet.Contains(rel)) continue;
            foreach (Match m in Regex.Matches(File.ReadAllText(file), "(?:FontSize=\"|FontSize\" Value=\"|x:Key=\"FontSize[A-Za-z]*\">)([0-9.]+)[\"<]"))
                if (double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) < 12) tiny.Add($"{rel}: {m.Value}");
        }
        Assert.True(tiny.Count == 0, "Fonts below 12:\n" + string.Join("\n", tiny));
    }
}
