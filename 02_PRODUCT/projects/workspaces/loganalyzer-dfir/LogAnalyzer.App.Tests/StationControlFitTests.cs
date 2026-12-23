using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using LogAnalyzer.UI.Views.Controls;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// „Control stație” on a 1366×768 screen with the text at 100, 115 and 130 %: before a control the tabs are hidden, the page kept exactly the height of the
/// window and its last sections were cut off with nothing to scroll. Every control of the page is now inside what the page host scrolls over.
/// </summary>
public sealed class StationControlFitTests
{
    [Fact]
    public void The_result_area_keeps_a_height_only_while_there_is_a_result()
    {
        var vm = new StationControlViewModel();
        Assert.Equal(0, vm.ResultAreaMinHeight);
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.Result = Result();
        Assert.Equal(440, vm.ResultAreaMinHeight);
        Assert.Contains(nameof(vm.ResultAreaMinHeight), raised);
        raised.Clear();
        vm.Result = null;
        Assert.Equal(0, vm.ResultAreaMinHeight);
        Assert.Contains(nameof(vm.ResultAreaMinHeight), raised);
    }

    /// <summary>A constant minimum on the hidden tabs makes PageFill clear the height of the page after every layout: the page then never scrolls.</summary>
    [Fact]
    public void The_hidden_result_area_does_not_take_the_height_of_the_page_away()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "LogAnalyzer.App", "Views", "StationControlView.xaml"))) dir = dir.Parent;
        var xaml = XDocument.Load(Path.Combine(dir.FullName, "LogAnalyzer.App", "Views", "StationControlView.xaml"));
        var tabs = Assert.Single(xaml.Descendants(), e => e.Name.LocalName == "TabControl");
        Assert.StartsWith("{Binding ResultAreaMinHeight", tabs.Attributes().Single(a => a.Name.LocalName == "PageFill.MinHeight").Value);
        // every other row of the page is as tall as its content, which is what the page adds up
        var rows = xaml.Root!.Elements().Single(e => e.Name.LocalName == "Grid").Elements().Single(e => e.Name.LocalName == "Grid.RowDefinitions").Elements().Select(r => r.Attribute("Height")?.Value).ToList();
        Assert.Equal(["Auto", "Auto", "*", "Auto"], rows);
        Assert.Equal("2", tabs.Attribute("Grid.Row")!.Value);
    }

    private static ControlResultScreen Result() => new("Au fost găsite probleme", "Da, 3 neconformități.", "Mediu.", "Da.", "30 de verificări.", ["Pasul 1", "Pasul 2", "Pasul 3"], "Acoperire: completă.", false);

    // 1366×768 minus the task bar (40), the title bar (30), the header (64), the status bar (32), the window's edges (16) and the 248 px menu
    private const double ViewportW = 1366 - 16 - 248, ViewportH = 768 - 40 - 30 - 64 - 32;

    [Theory]
    [InlineData(1.0, false)] [InlineData(1.15, false)] [InlineData(1.3, false)]
    [InlineData(1.0, true)] [InlineData(1.15, true)] [InlineData(1.3, true)]
    public void Every_control_is_reachable_on_1366x768_at_every_text_size(double scale, bool withResult)
    {
        var problems = Wp18AccessibilityTests.OnSta(() =>
        {
            var found = new List<string>();
            var vm = new StationControlViewModel();
            if (withResult)
            {
                vm.Result = Result();
                vm.SavedReportInfo = "Raportul a fost salvat." + Environment.NewLine + "Unde: …";
                for (int i = 0; i < 30; i++) vm.Checks.Add(new ControlCheck($"C{i:00}", "Zona", $"Verificarea numărul {i}", ControlStatus.Neconform, "Detaliu", [], "Recomandare"));
            }
            var page = new LazyPage { Page = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(StationControlView)) }, DataContext = vm };
            // as in the main window: the content of the page is scaled, the frame around it is not
            var scaled = new Grid { LayoutTransform = new ScaleTransform(scale, scale), Children = { page } };
            var window = new Window { Content = new Border { Width = ViewportW, Height = ViewportH, Child = scaled }, Width = ViewportW, Height = ViewportH, Left = -20000, Top = -20000,
                                      ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None };
            window.Show();
            try
            {
                for (int step = 0; step < (withResult ? 1 : 4); step++)
                {
                    foreach (bool open in new[] { false, true })
                    {
                        for (int pass = 0; pass < 6; pass++) window.UpdateLayout();
                        var view = (StationControlView)page.View!;
                        foreach (var x in All<Expander>(view).Where(x => x.IsVisible && x.TemplatedParent is null)) x.IsExpanded = open;
                        for (int pass = 0; pass < 6; pass++) window.UpdateLayout();
                        var host = page.Host!;
                        string at = $"{scale * 100:0} %, step {step + 1}{(withResult ? ", with a result" : "")}{(open ? ", sections open" : "")}";
                        // the host scrolls over the whole page…
                        if (host.ExtentHeight + 0.5 < view.ActualHeight) found.Add($"{at}: the page is {view.ActualHeight:0} px high, only {host.ExtentHeight:0} can be reached");
                        // …and no control is below or beside the page (what sits in an inner scroll area is reached by scrolling it: the area itself must be inside)
                        foreach (var c in All<Control>(view).Where(c => c.IsVisible && c.ActualHeight > 0 && c is Button or TextBox or ComboBox or CheckBox or Expander or TabControl or ScrollViewer && !Inside<DataGrid>(c, view) && !Inside<TabControl>(c, view) && !Inside<ScrollViewer>(c, view)))
                        {
                            var end = c.TransformToAncestor(view).Transform(new Point(c.ActualWidth, c.ActualHeight));
                            var name = System.Windows.Automation.AutomationProperties.GetName(c) is { Length: > 0 } n ? n : (c as ContentControl)?.Content as string ?? (c as HeaderedContentControl)?.Header as string ?? c.GetType().Name;
                            if (end.Y > view.ActualHeight + 0.5) found.Add($"{at}: „{name}” ends at {end.Y:0} px, the page at {view.ActualHeight:0}");
                            if (end.X > view.ActualWidth + 0.5) found.Add($"{at}: „{name}” ends at {end.X:0} px, the page is {view.ActualWidth:0} wide");
                        }
                    }
                    if (!withResult && step < 3) vm.FlowNextCommand.Execute(null);
                }
            }
            finally { window.Close(); }
            return found;
        });
        Assert.True(problems.Count == 0, string.Join("\n", problems.Distinct().Take(20)));
    }

    private static bool Inside<T>(DependencyObject element, DependencyObject root) where T : DependencyObject
    {
        for (var d = VisualTreeHelper.GetParent(element); d is not null && !ReferenceEquals(d, root); d = VisualTreeHelper.GetParent(d)) if (d is T) return true;
        return false;
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var d in All<T>(c)) yield return d;
        }
    }
}
