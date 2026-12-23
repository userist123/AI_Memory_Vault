using System.IO;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Tester T2: a clerk fills the registers and nothing typed is lost without a word.</summary>
public sealed class RegisterClerkTests : IDisposable
{
    private readonly SessionListeners _listeners = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-clerk-" + Guid.NewGuid().ToString("N"));
    public RegisterClerkTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        _listeners.Dispose();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private UsersRegisterViewModel Users() => new(Path.Combine(_dir, "users.json"));
    private InterventionRegisterViewModel Interventions() => new(Path.Combine(_dir, "interventions.json"));

    private static void Person(UsersRegisterViewModel vm, string validTo = "2099-01-01", string trained = "") =>
        vm.Data.Rows.Add("Ion Popescu", "ion", "", "NATO SECRET", "", validTo, "", "", trained, "");

    private static void Intervention(InterventionRegisterViewModel vm, string date = "2026-03-15") =>
        vm.Data.Rows.Add(date, "", "LAB-PC", "software", "x", "y", "ana", "dan", "", "", "", "");

    [Fact]
    public void An_edit_is_said_on_the_page_and_the_saved_line_goes_away_until_saved_again()
    {
        var vm = Users();
        Assert.Null(vm.UnsavedName);
        Person(vm);
        vm.SaveCommand.Execute(null);
        Assert.StartsWith("Registru salvat", vm.Status);
        Assert.False(vm.HasUnsavedChanges);
        vm.Data.Rows[0]["ClearanceValidTo"] = "2028-01-10";
        Assert.Contains("nesalvate", vm.UnsavedNotice);
        Assert.Equal("", vm.Status);
        Assert.Contains("Registru utilizatori", UnsavedEdits.Sentence(vm, Interventions()));
        vm.Data.Rows[0]["ClearanceValidTo"] = "2099-01-01";   // put back: nothing to lose
        Assert.Null(UnsavedEdits.Sentence(vm));

        var other = Interventions();
        Intervention(other);
        Assert.NotNull(other.UnsavedName);
        other.SaveCommand.Execute(null);
        Assert.Null(other.UnsavedName);
    }

    [Fact]
    public void Loading_again_over_changes_asks_and_a_refusal_keeps_them()
    {
        var vm = Interventions();
        var asked = 0;
        var answer = false;
        vm.Confirm = _ => { asked++; return answer; };
        vm.ReloadCommand.Execute(null);
        Assert.Equal(0, asked);
        Intervention(vm);
        vm.ReloadCommand.Execute(null);
        Assert.Equal(1, asked);
        Assert.Single(vm.Rows());
        answer = true;
        vm.ReloadCommand.Execute(null);
        Assert.Empty(vm.Rows());
        Assert.False(vm.HasUnsavedChanges);
    }

    [Fact]
    public void A_row_is_deleted_after_a_question_that_names_it()
    {
        var vm = Users();
        Person(vm);
        string question = "";
        vm.Confirm = q => { question = q; return false; };
        vm.DeleteRowCommand.Execute(vm.View[0]);
        Assert.Contains("Ion Popescu", question);
        Assert.Single(vm.Rows());
        vm.Confirm = _ => true;
        vm.DeleteRowCommand.Execute(vm.View[0]);
        Assert.Empty(vm.Rows());
        Assert.StartsWith("nedefinit", vm.Definition);
    }

    [Fact]
    public void A_register_with_rows_on_screen_is_not_called_nedefinit()
    {
        var vm = Users();
        Person(vm);
        Assert.StartsWith("definit (1", vm.Definition);
    }

    [Fact]
    public void Romanian_dates_are_accepted_and_stored_in_the_present_form()
    {
        var vm = Users();
        Person(vm, validTo: "15.03.2099");
        vm.SaveCommand.Execute(null);
        Assert.Equal("2099-03-15", RegisterStore.Load<UsersRegister>(vm.RegisterPath).Register!.Rows[0].ClearanceValidTo);
        Assert.Equal("2099-03-15", vm.Rows()[0][5]);
        var other = Interventions();
        Intervention(other, "15.03.2026");
        other.SaveCommand.Execute(null);
        Assert.Equal("2026-03-15", RegisterStore.Load<InterventionRegister>(other.RegisterPath).Register!.Rows[0].Date);
    }

    [Fact]
    public void A_csv_with_the_column_names_of_the_table_is_read_and_a_refusal_names_them()
    {
        var vm = Interventions();
        var header = string.Join(";", new InterventionRegister().Columns.Select(LogAnalyzer.UI.Views.ColumnLabels.For));
        vm.ImportText(header + "\n15.03.2026;;LAB-PC;software;x;y;ana;dan;;;;", "test");
        Assert.Contains("1 rânduri adăugate, 0 respinse", vm.Status);

        var users = Users();
        users.ImportText("ceva\nx", "test");
        Assert.Contains(LogAnalyzer.UI.Views.ColumnLabels.For("Person"), users.Status);
        Assert.Contains(users.Issues, i => i.Contains("coloanele așteptate"));
    }

    [Fact]
    public void Terms_that_passed_are_said_at_save_and_at_open_and_do_not_block_the_save()
    {
        var vm = Users();
        Person(vm, validTo: "2024-01-10", trained: "2023-05-04");
        vm.SaveCommand.Execute(null);
        Assert.True(File.Exists(vm.RegisterPath));
        Assert.Contains(vm.Issues, i => i.Contains("a expirat la 2024-01-10"));
        Assert.Contains(vm.Issues, i => i.Contains("instruire"));
        Assert.Contains("Atenție la termene", vm.Status);
        Assert.Contains(Users().Issues, i => i.Contains("a expirat"));
    }

    [Fact]
    public void A_renewed_clearance_is_not_reported_and_one_near_its_end_is()
    {
        var r = new UsersRegister();
        var today = new DateOnly(2026, 6, 1);
        r.SetCells([["A", "a", "", "NATO SECRET", "", "2025-01-01"], ["A", "a", "", "NATO SECRET", "", "2030-01-01"], ["B", "b", "", "NATO SECRET", "", "2026-07-01"], ["C", "c", "", "NATO SECRET", "", "2026-09-01"]]);
        var found = r.Reminders(today, 365);
        Assert.Single(found);
        Assert.Contains("„B” expiră la 2026-07-01", found[0].Message);
        Assert.False(found[0].IsError);
    }

    [Fact]
    public void Each_register_speaks_about_itself_and_the_users_register_prints()
    {
        var other = Interventions();
        Assert.DoesNotContain("utilizatori", other.EmptyWhat);
        Assert.DoesNotContain("Preia de pe stație", other.SimpleLead + other.EmptyStep);
        Assert.Contains("utilizatori", Users().EmptyWhat);
        Assert.True(Users().CanPrint);
    }

    [Fact]
    public void Salveaza_of_the_profile_names_unsaved_pages_and_tracks_rows()
    {
        var provider = new ProfileProvider(Path.Combine(_dir, "procedure_profile.json"));
        var vm = new ProcedureProfileViewModel(provider, Path.Combine(_dir, "report_header.json"));
        Assert.Null(vm.UnsavedName);
        vm.HeaderUnit = "UM 0000";
        Assert.Contains("antetul unității", vm.UnsavedName);
        var zones = vm.Tables.Single(t => t.Table == ProfileTable.Zones);
        zones.Data.Rows.Add("ROSU", "");
        Assert.Contains("Profil de proceduri", vm.UnsavedName);
        vm.Confirm = _ => true;
        vm.DeleteRowCommand.Execute(zones.View[0]);
        Assert.Equal("", vm.UnsavedNotice);
        var holidays = vm.Tables.Single(t => t.Table == ProfileTable.Holidays);
        holidays.Data.Rows.Add("01.12.2026", "");
        vm.SaveCommand.Execute(null);
        Assert.Equal("2026-12-01", provider.Current!.Holidays[0].Date);
        Assert.Equal("", vm.UnsavedNotice);
        Assert.Contains("Antetul unității a fost salvat", vm.Status);
        Assert.Equal("UM 0000", LogAnalyzer.Dfir.Reporting.ReportHeaderProfile.Load(vm.HeaderPath, out _).Unit);
        Assert.Null(vm.UnsavedName);
    }

    [Fact]
    public void A_profile_csv_with_romanian_column_names_and_dates_is_read()
    {
        var p = new ProcedureProfile();
        var header = string.Join(";", ProfileTables.Columns(ProfileTable.Holidays).Select(LogAnalyzer.UI.Views.ColumnLabels.For));
        var r = ProfileImport.Text(p, ProfileTable.Holidays, header + "\n01.12.2026;x", label: LogAnalyzer.UI.Views.ColumnLabels.For);
        Assert.Equal((1, 0), (r.RowsAccepted, r.RowsRejected));
        Assert.Equal("2026-12-01", p.Holidays[0].Date);
    }
}
