using System.IO;
using System.Xml.Linq;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// T8-15, what Home offers before and after a control. Read from the profiles and from the page itself, without a window, so it also runs where the tests of the window (<see cref="HomeViewModelTests"/>,
/// <see cref="BeginnerSimplify3_20261023Tests"/>) cannot.
/// </summary>
public sealed class HomeOffersTests
{
    private const string Brought = "analyze_evidence", Report = "control_report";

    private static RoleProfile Control(IEditionProfile edition) => RoleProfiles.For(StationRole.Control, edition, AppMode.AirGapped);
    private static string[] Keys(IEnumerable<IntentAvailability> list) => list.Select(i => i.Key).ToArray();

    private static XDocument Page()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "LogAnalyzer.slnx"))) return XDocument.Load(Path.Combine(d.FullName, "LogAnalyzer.App", "Views", "HomeView.xaml"));
        throw new DirectoryNotFoundException("LogAnalyzer.slnx");
    }

    [Fact]
    public void Before_a_control_Continent_starts_with_the_evidence_of_another_station_and_the_isolated_editions_keep_the_report()
    {
        var continent = Control(new UnclassifiedEditionProfile());
        Assert.Contains(Brought, Keys(continent.PrimaryIntents));
        Assert.DoesNotContain(Report, Keys(continent.PrimaryIntents));
        Assert.Contains(Report, Keys(continent.MoreIntents));
        foreach (var isolated in new[] { Control(new ClassifiedEditionProfile()), Control(new NetworkEditionProfile()) })
        {
            Assert.Contains(Report, Keys(isolated.PrimaryIntents));
            Assert.DoesNotContain(Brought, Keys(isolated.PrimaryIntents));
            Assert.Contains(Brought, Keys(isolated.MoreIntents));
        }
    }

    [Fact]
    public void After_a_control_its_report_is_a_button_in_the_panel_of_the_result_and_is_not_there_before_it()
    {
        var button = Assert.Single(Page().Descendants(), e => e.Name.LocalName == "Button" && (string?)e.Attribute("Command") == "{Binding OpenControlReportCommand}");
        Assert.Equal("Raportul controlului (PDF)", (string?)button.Attribute("AutomationProperties.Name"));
        Assert.Contains(button.Ancestors(), a => ((string?)a.Attribute("Visibility") ?? "").StartsWith("{Binding QuickControl.HasResult,", StringComparison.Ordinal));
    }

    [Fact]
    public void Other_actions_are_never_a_header_over_nothing()
    {
        static string[] LeftInSimplu(RoleProfile p) => Keys(p.MoreIntents.Where(i => !HomeViewModel.HiddenInSimple(i, p.Navigation)));
        Assert.Empty(LeftInSimplu(Control(new UnclassifiedEditionProfile())));   // moved among the big actions: nothing is left here
        Assert.Equal([Brought], LeftInSimplu(Control(new ClassifiedEditionProfile())));
        Assert.Equal([Brought], LeftInSimplu(Control(new NetworkEditionProfile())));
        var section = Assert.Single(Page().Descendants(), e => e.Name.LocalName == "Expander" && (string?)e.Attribute("Header") == "Alte acțiuni");
        Assert.Equal("{Binding HasShownMoreIntents, Converter={StaticResource BoolToVis}}", (string?)section.Attribute("Visibility"));
    }
}
