using System.IO;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>A file that is there but cannot be read (locked, damaged) is never shown or saved as an empty one.</summary>
public sealed class UnreadableListsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-unread-" + Guid.NewGuid().ToString("N"));
    public UnreadableListsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private const string Garbage = "{ this is not json";

    [Fact]
    public void A_damaged_profile_is_replaced_only_on_the_second_save_and_a_copy_is_kept()
    {
        var path = Path.Combine(_dir, "procedure_profile.json");
        File.WriteAllText(path, Garbage);
        var vm = new ProcedureProfileViewModel(new ProfileProvider(path));
        Assert.Contains("nu poate fi citit", vm.Status);
        Assert.False(vm.IsEmpty);
        Assert.DoesNotContain(vm.SectionLines, l => l.Contains("nedefinit"));

        vm.SaveCommand.Execute(null);
        Assert.Equal(Garbage, File.ReadAllText(path));

        vm.SaveCommand.Execute(null);
        Assert.NotEqual(Garbage, File.ReadAllText(path));
        Assert.Equal(Garbage, File.ReadAllText(Assert.Single(Directory.GetFiles(_dir, "procedure_profile.json.deteriorat-*"))));
    }

    [Fact]
    public void A_profile_that_could_not_be_read_is_not_written_over_until_it_is_reloaded()
    {
        var path = Path.Combine(_dir, "procedure_profile.json");
        Directory.CreateDirectory(path);   // as good as locked: it is there and cannot be read
        var vm = new ProcedureProfileViewModel(new ProfileProvider(path));
        Directory.Delete(path);
        var real = new ProcedureProfile { SignInNotice = "textul organizației" };
        File.WriteAllText(path, ProfileStore.ToJson(real));

        vm.SaveCommand.Execute(null);
        Assert.Equal(ProfileStore.ToJson(real), File.ReadAllText(path));
        Assert.Contains("Reîncarcă", vm.Status);

        vm.ReloadCommand.Execute(null);
        Assert.Equal("textul organizației", vm.SignInNotice);
    }

    [Fact]
    public void A_damaged_register_is_not_written_over_by_one_save()
    {
        var path = Path.Combine(_dir, "interventions.json");
        File.WriteAllText(path, Garbage);
        var vm = new InterventionRegisterViewModel(path);
        Assert.Contains("nu poate fi citit", vm.Status);
        Assert.DoesNotContain("nu există rânduri", vm.Definition);
        Assert.False(vm.IsEmpty);
        vm.SaveCommand.Execute(null);
        Assert.Equal(Garbage, File.ReadAllText(path));
    }

    [Fact]
    public void A_register_that_became_unreadable_keeps_its_table_and_is_not_saved_empty()
    {
        var path = Path.Combine(_dir, "users.json");
        var register = new UsersRegister();
        register.SetCells([["Persoana Unu", @"LAB\user", "", "", "", "", "", "", "", ""]]);
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(register, LogAnalyzer.Dfir.IO.Json.Options));
        var vm = new UsersRegisterViewModel(path);
        Assert.Single(vm.Rows());
        var good = File.ReadAllText(path);
        File.WriteAllText(path, Garbage);
        vm.ReloadCommand.Execute(null);
        Assert.Single(vm.Rows());
        File.WriteAllText(path, good);
        vm.SaveCommand.Execute(null);
        Assert.Equal(good, File.ReadAllText(path));
    }

    [Fact]
    public void An_unreadable_transfer_register_is_not_reported_as_empty()
    {
        var path = Path.Combine(_dir, "transfers.json");
        File.WriteAllText(path, Garbage);
        var vm = new TransferViewModel(new MediaCenterViewModel(new MediaRegisterViewModel(Path.Combine(_dir, "media.json"))), path);
        Assert.Contains("nu poate fi citit", vm.TransfersEmptyText);
        Assert.Equal("necunoscut", vm.NextNumber);
        Assert.Contains("nu se poate spune", vm.UnregisteredSummary);
        Assert.Equal(Garbage, File.ReadAllText(path));
    }
}
