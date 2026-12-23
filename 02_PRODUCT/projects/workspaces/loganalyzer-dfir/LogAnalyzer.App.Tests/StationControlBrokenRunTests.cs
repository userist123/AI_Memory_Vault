using System.IO;
using Xunit;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.App.Tests;

/// <summary>T1-9, T1-17, T1-18, T1-21: what the station control page says and offers.</summary>
public class StationControlBrokenRunTests
{
    private static string Read(params string[] path)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "Views"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine([dir!.FullName, "LogAnalyzer.App", .. path]));
    }

    [Fact]
    public void A_failed_run_is_said_in_romanian_with_the_button_that_is_on_the_screen()
    {
        var text = StationControlViewModel.FailedRunMessage(new System.ComponentModel.Win32Exception(5), audited: true);
        Assert.StartsWith("Controlul nu s-a încheiat:", text);
        Assert.Contains("„Pornește controlul”", text);
        Assert.DoesNotContain("Înainte", text);
        Assert.DoesNotContain("Win32Exception", text);
    }

    [Fact]
    public void Since_the_last_control_is_offered_only_when_there_was_one()
    {
        Assert.Equal("De la ultimul control", StationControlViewModel.SinceLastLabel(true));
        Assert.DoesNotContain("De la ultimul control", StationControlViewModel.SinceLastLabel(false));
    }

    [Fact]
    public void The_period_typed_in_the_scope_window_is_offered_at_step_three()
    {
        var vm = new StationControlViewModel();
        var now = new DateTimeOffset(2026, 3, 11, 12, 0, 0, TimeSpan.Zero);
        vm.OfferScopePeriod(new CaseScope { PeriodFromUtc = now.AddDays(-20), PeriodToUtc = now.AddDays(1) }, now);
        Assert.Equal(20, vm.CustomDays);
        Assert.Equal(LogAnalyzer.Dfir.Windows.Audit.ControlPeriodChoice.Custom, vm.PeriodChoice);
        vm.OfferScopePeriod(new CaseScope { PeriodFromUtc = now.AddDays(-200), PeriodToUtc = now.AddDays(-100) }, now);
        Assert.Equal(20, vm.CustomDays);
    }

    [Fact]
    public void The_scope_window_marks_its_required_fields_and_the_page_explains_the_two_home_buttons()
    {
        var scope = Read("Views", "ScopeDialog.xaml");
        foreach (var label in new[] { "Scop *:", "Aprobator *:", "Sisteme în scop *:", "Perioada de la *:", "până la *:", "Motivul *:", "Categoria sistemului *:", "Clasificare *:" })
            Assert.Contains($"Text=\"{label}\"", scope);
        Assert.DoesNotContain("LIVE,", scope);
        var page = Read("Views", "StationControlView.xaml");
        Assert.Contains("se obțin dintr-un control încheiat", page);
        Assert.Contains("OpenSavedReportCommand", page);
    }
}
