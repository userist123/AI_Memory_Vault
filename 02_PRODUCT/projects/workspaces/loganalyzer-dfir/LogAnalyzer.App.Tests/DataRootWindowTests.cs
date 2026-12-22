using System.Windows;
using System.Windows.Controls;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The question about the data folder is now the first window of the application: only the theme is loaded, there is no splash and no main window.</summary>
public sealed class DataRootWindowTests
{
    private static DataRootQuestion Question(string failure, params DataRootProblem[] refused) =>
        new(@"C:\ProgramData\LogAnalyzer", new(DataRootAction.Ask, [.. Enumerable.Range(0, 250).Select(i => new DataRootEntry("tools/fisier" + i, false, false, new EntryFacts("S-1-5-32-546", [])))], [], [], []), failure)
        { Refused = refused };

    [Fact]
    public void It_opens_with_the_theme_alone_and_the_list_and_both_buttons_stay_in_view()
    {
        var problems = Wp18AccessibilityTests.OnSta(() =>
        {
            var found = new List<string>();
            foreach (var (question, allowed) in new[] { (Question(""), true), (Question(string.Join(" ", Enumerable.Repeat("un motiv foarte lung", 60))), true), (Question("", new DataRootProblem("tools/mare.bin", "are 2.048 MB")), false) })
            {
                var w = new DataRootWindow(question, _ => @"LAB-PC\user") { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
                try
                {
                    w.Show();
                    w.UpdateLayout();
                    var content = (FrameworkElement)w.Content;
                    if (w.Items.ActualHeight < 100) found.Add($"the list is {w.Items.ActualHeight:0} px tall");
                    if (w.Items.TextWrapping != TextWrapping.Wrap) found.Add("the reason and what to do are outside of the list");
                    if (!w.Intro.Text.Contains("nu a folosit încă nimic")) found.Add("no introduction");
                    if (w.TakeOverButton.IsEnabled != allowed) found.Add("the take-over button is " + (allowed ? "off" : "on"));
                    foreach (var b in ((Panel)w.TakeOverButton.Parent).Children.OfType<Button>())
                    {
                        var corner = b.TransformToAncestor(content).Transform(new Point(b.ActualWidth, b.ActualHeight));
                        if (corner.X > content.ActualWidth + 0.5 || corner.Y > content.ActualHeight + 0.5) found.Add($"„{b.Content}” is outside of the window");
                    }
                }
                finally { w.Close(); }
            }
            return found;
        });
        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }
}
