using System.IO;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>WP15a: the "Profil de proceduri" screen's view model without a dialog or a window (these tests need Windows to run, like the rest of this project).</summary>
public sealed class ProcedureProfileViewModelTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-ppvm-" + Guid.NewGuid().ToString("N"));
    public ProcedureProfileViewModelTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private ProcedureProfileViewModel New(out ProfileProvider provider)
    {
        provider = new ProfileProvider(Path.Combine(_dir, "procedure_profile.json"));
        return new ProcedureProfileViewModel(provider);
    }

    [Fact]
    public void Without_a_saved_profile_every_section_is_nedefinit_and_there_is_a_table_for_each_part()
    {
        var vm = New(out _);
        Assert.Equal(ProfileTables.All.Count, vm.Tables.Count);
        Assert.All(vm.SectionLines, l => Assert.EndsWith("nedefinit", l));
        Assert.DoesNotContain(vm.SectionLines, l => l.Contains("conform", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Paste_adds_valid_rows_and_lists_invalid_lines_without_dropping_them_silently()
    {
        var vm = New(out _);
        vm.SelectedTable = vm.Tables.Single(t => t.Table == ProfileTable.WorkingHours);
        vm.ImportText("Mon\t08:00\t16:00\nFunday\t08:00\t16:00", "test");
        Assert.Single(vm.SelectedTable.Rows());
        Assert.Contains(vm.Issues, i => i.Contains("linia 2") && i.Contains("Funday"));
        Assert.Contains("1 rând adăugat, 1 rând respins", vm.Status);
    }

    [Fact]
    public void Save_refuses_while_errors_remain_and_saves_and_activates_the_profile_once_fixed()
    {
        var vm = New(out var provider);
        var zones = vm.Tables.Single(t => t.Table == ProfileTable.Zones);
        zones.Data.Rows.Add("", "fără nume");
        vm.SaveCommand.Execute(null);
        Assert.False(File.Exists(provider.Path));
        Assert.Contains(vm.Issues, i => i.Contains("numele zonei"));
        zones.Data.Rows.Clear(); zones.Data.Rows.Add("ROSU", "clasificat");
        vm.SaveCommand.Execute(null);
        Assert.True(File.Exists(provider.Path));
        Assert.Equal(64, vm.Sha256.Length);
        Assert.Equal(["ROSU"], provider.Current!.Zones.Select(z => z.Name));
        Assert.Contains(vm.SectionLines, l => l.StartsWith("Zone și transferuri: definit"));
    }

    /// <summary>V12: a CSV saved by Excel in Windows-1250 is read with its letters, and the status says how.</summary>
    [Fact]
    public void A_csv_in_windows_1250_keeps_its_letters_and_the_encoding_is_said()
    {
        var vm = New(out _);
        vm.SelectedTable = vm.Tables.Single(t => t.Table == ProfileTable.Zones);
        var f = Path.Combine(_dir, "zone.csv");
        File.WriteAllBytes(f, [0x52, 0x4F, 0x53, 0x55, 0x09, 0xEE, 0x6E]);   // ROSU <tab> în
        vm.ImportCsvFile(f);
        Assert.Equal("în", Assert.Single(vm.SelectedTable.Rows())[1]);
        Assert.Contains("citit ca Windows-1250", vm.Status);
    }

    /// <summary>V12 (T9-29): the introduction keeps its place while a person types; the tab says what is in it.</summary>
    [Fact]
    public void Typing_does_not_announce_the_introduction_and_the_tab_state_follows_the_rows()
    {
        var vm = New(out _);
        var zones = vm.Tables.Single(t => t.Table == ProfileTable.Zones);
        var told = new List<string?>();
        vm.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        Assert.Equal("nedefinit", zones.State);
        zones.Data.Rows.Add("ROSU", "");
        Assert.DoesNotContain(nameof(vm.IsEmptyAtLoad), told);
        Assert.Equal("1 rând", zones.State);
    }

    [Fact]
    public void The_simple_help_texts_carry_no_check_codes()
    {
        foreach (var t in new[] { ProcedureProfileViewModel.StationLevelHelpSimple, ProcedureProfileViewModel.BackupLimitsHelpSimple, ProcedureProfileViewModel.TrainingLimitHelpSimple })
            Assert.DoesNotMatch("\\b[ANSU][0-9]{2}\\b", t);
    }

    [Fact]
    public void Json_import_with_a_bad_file_changes_nothing()
    {
        var vm = New(out _);
        vm.ImportJsonText("{ nu e json", "test.json");
        Assert.Contains("a eșuat", vm.Status);
        Assert.All(vm.Tables, t => Assert.Empty(t.Rows()));
    }
}
