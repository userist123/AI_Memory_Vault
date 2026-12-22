using System.IO;
using System.Xml.Linq;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Every input of the application has a name for a screen reader, the keyboard order of the sign-in window follows the reading order, and no style hides the focus.</summary>
public sealed class KeyboardAccessW7Tests
{
    private static string AppDir()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "MainWindow.xaml"))) return Path.Combine(dir.FullName, "LogAnalyzer.App");
        throw new DirectoryNotFoundException("LogAnalyzer.App");
    }

    private static IEnumerable<string> Xamls() => Directory.EnumerateFiles(AppDir(), "*.xaml", SearchOption.AllDirectories)
        .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));

    private static string Attr(XElement e, string name) => e.Attributes().FirstOrDefault(a => a.Name.LocalName == name)?.Value ?? "";

    [Fact]
    public void Every_input_has_a_name()
    {
        var missing = new List<string>();
        foreach (var f in Xamls())
            foreach (var e in XDocument.Load(f).Descendants().Where(e => e.Name.LocalName is "TextBox" or "PasswordBox" or "ComboBox" or "DatePicker" or "CheckBox" or "RadioButton" or "Slider" or "ListBox"))
                if (!e.Ancestors().Any(a => a.Name.LocalName == "ControlTemplate") && Attr(e, "AutomationProperties.Name").Length == 0 && Attr(e, "AutomationProperties.LabeledBy").Length == 0
                    && !(e.Name.LocalName is "CheckBox" or "RadioButton" && Attr(e, "Content").Length > 0))
                    missing.Add($"{Path.GetFileName(f)}: {e.Name.LocalName} {Attr(e, "Name")}{Attr(e, "Text")}{Attr(e, "ItemsSource")}");
        Assert.True(missing.Count == 0, string.Join("\n", missing));
    }

    [Fact]
    public void The_sign_in_window_reaches_the_inputs_before_the_exit_button()
    {
        var names = XDocument.Load(Path.Combine(AppDir(), "Views", "SignInWindow.xaml")).Descendants().Select(e => Attr(e, "Name")).Where(n => n.Length > 0).ToList();
        string[] order = ["NoticeAck", "StoreAck", "CardList", "CardButton", "AccountBox", "PersonBox", "PasswordBox", "ConfirmBox", "PasswordButton", "ExitButton"];
        Assert.Equal(order, names.Where(order.Contains));
    }

    [Fact]
    public void A_style_that_removes_the_focus_rectangle_shows_the_keyboard_focus_another_way()
    {
        foreach (var f in Xamls())
            foreach (var style in XDocument.Load(f).Descendants().Where(e => e.Name.LocalName == "Style"
                         && e.Elements().Any(s => Attr(s, "Property") == "FocusVisualStyle" && Attr(s, "Value") == "{x:Null}")))
                Assert.True(style.Descendants().Any(t => Attr(t, "Property").StartsWith("IsKeyboardFocus", StringComparison.Ordinal))
                            || Attr(style, "BasedOn").Length > 0, $"{Path.GetFileName(f)}: {Attr(style, "Key")}{Attr(style, "TargetType")}");
    }
}
