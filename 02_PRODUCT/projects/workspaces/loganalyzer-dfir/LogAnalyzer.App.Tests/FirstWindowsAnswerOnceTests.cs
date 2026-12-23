using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// T6-10, tester T6, 22.12.2026: at the first start „Activare reușită” opened behind the activation window, which is always on top; the button was pressed again, and the second answer of a
/// window that was closing ended the application. The windows before the main one cannot be opened by a test without a person, so what is checked is how they are written.
/// </summary>
public sealed class FirstWindowsAnswerOnceTests
{
    [Theory]
    [InlineData("ActivationWindow.xaml.cs")]
    [InlineData("SignInWindow.xaml.cs")]
    public void The_window_answers_once_and_its_message_belongs_to_it_and_holds_it(string file)
    {
        var code = File.ReadAllText(Path.Combine(Root(), "LogAnalyzer.App", "Views", file)).Replace("\r\n", "\n");
        // the answer is given in one place, behind a guard that also falls when the window is closed from outside
        Assert.Single(Regex.Matches(code, @"DialogResult\s*=(?!=)"));
        Assert.Matches(@"private void CloseWith\(bool result\)\s*\{\s*if \(_answered\) return;\s*_answered = true;\s*DialogResult = result;\s*\}", code);
        Assert.Contains("Closed += (_, _) => _answered = true;", code);
        // one message, owned by the window; nothing in the window can be pressed until it is answered
        Assert.Single(Regex.Matches(code, @"MessageBox\.Show\("));
        Assert.Matches(@"page\.IsEnabled = false;\s*try \{ MessageBox\.Show\(this, [^;]+; \}\s*finally \{ page\.IsEnabled = true; \}", code);
    }

    [Fact]
    public void A_second_activation_while_the_first_is_told_or_the_window_closes_does_nothing()
    {
        var code = File.ReadAllText(Path.Combine(Root(), "LogAnalyzer.App", "Views", "ActivationWindow.xaml.cs")).Replace("\r\n", "\n");
        var body = code[code.IndexOf("private void TryActivate(string input)", StringComparison.Ordinal)..];
        var guard = body.IndexOf("if (_answered || Content is UIElement { IsEnabled: false }) return;", StringComparison.Ordinal);
        Assert.InRange(guard, 1, body.IndexOf("ValidateAndSaveKey(", StringComparison.Ordinal));
    }

    private static string Root()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "LogAnalyzer.slnx"))) return d.FullName;
        throw new DirectoryNotFoundException("LogAnalyzer.slnx");
    }
}
