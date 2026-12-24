using System.IO;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T9-5, T9-6, T9-36 and the ended order: the answer of the control comes first and nothing is said twice or silently.</summary>
public sealed class StationControlAnswerFirstTests
{
    private static XDocument View(string name)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(dir!.FullName, "LogAnalyzer.App", "Views", name))) dir = dir.Parent;
        return XDocument.Load(Path.Combine(dir.FullName, "LogAnalyzer.App", "Views", name));
    }

    [Fact]
    public void The_list_is_above_the_summary_the_signature_and_the_registers()
    {
        var all = View("StationControlView.xaml").Descendants().ToList();
        int At(Func<XElement, bool> match) => all.FindIndex(e => match(e));
        int tabs = At(e => e.Name.LocalName == "TabControl");
        Assert.True(At(e => e.Attributes().Any(a => a.Value == "ResultHeadline")) < tabs);
        Assert.True(tabs < At(e => e.Attributes().Any(a => a.Value == "MeasuresSection")));
        var registers = all.Where(e => e.Name.LocalName == "RegisterView").ToList();
        Assert.Equal(3, registers.Count);
        Assert.All(registers, r => { Assert.True(all.IndexOf(r) > tabs); Assert.Equal("True", r.Attribute("Embedded")?.Value); Assert.Null(r.Parent!.Attribute("Height")); });
    }

    [Fact]
    public void Unread_sources_are_counted_in_the_summary_only_when_the_list_names_them_all()
    {
        var facts = new StationFacts { Host = "LAB-PC", CollectedUtc = DateTimeOffset.UtcNow };
        facts.Coverage.Add(new ChannelCoverage("Security", null, 0, false, "refuzat"));
        facts.Coverage.Add(new ChannelCoverage("System", null, 0, false, "refuzat"));
        var report = new ControlReport { Facts = facts };
        var screen = new ControlResultScreen("h", "p", "s", "surse necitite: Security, System.", "f", [], "Surse citite: 0 din 2; necitite: Security, System.", false);
        Assert.Equal(screen, StationControlViewModel.NamedOnce(screen, report));
        facts.Gaps.Add(new LogAnalyzer.Dfir.Model.EvidenceGap("Security", default, "refuzat", "", "", ""));
        facts.Gaps.Add(new LogAnalyzer.Dfir.Model.EvidenceGap("System", default, "refuzat", "", "", ""));
        var once = StationControlViewModel.NamedOnce(screen, report);
        Assert.Equal("Surse citite: 0 din 2; necitite: 2 surse (numite în lista de sub verificări).", once.CoverageLine);
        Assert.DoesNotContain("Security", once.Trust);
    }

    [Fact]
    public void An_order_that_ended_is_said_and_one_that_covers_today_is_not()
    {
        var now = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
        CaseScope Until(int day) => new() { PeriodFromUtc = now.AddDays(-60), PeriodToUtc = new DateTimeOffset(2026, 12, day, 0, 0, 0, TimeSpan.Zero) };
        Assert.Contains("s-a încheiat la 01.12.2026", StationControlViewModel.EndedOrderNote(Until(1), now));
        Assert.Equal("", StationControlViewModel.EndedOrderNote(Until(23), now));
        Assert.Equal("", StationControlViewModel.EndedOrderNote(null, now));
    }
}
