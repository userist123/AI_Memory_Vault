using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The measures of the non-conformities (customer run of 2026-12-22): a few clicks, nothing decided silently, and no way round the gate.</summary>
[Collection("LicenseGate")]
public sealed class ControlMeasuresTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-measures-" + Guid.NewGuid().ToString("N"));
    public ControlMeasuresTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { LicenseGate.Configure(null); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private static readonly DateOnly Today = new(2026, 12, 22);

    private static CorrectiveAction A(string id, string measure = "", string responsible = "", string deadline = "") =>
        new() { CheckId = id, Title = "T " + id, OpenedUtc = new DateTimeOffset(2026, 12, 22, 8, 0, 0, TimeSpan.Zero), Measure = measure, Responsible = responsible, Deadline = deadline };

    private static ControlCheck C(string id, string recommendation) => new(id, "Test", "T " + id, ControlStatus.Neconform, "Detaliu.", [], recommendation);

    [Fact]
    public void Proposals_fill_only_empty_measures_and_stay_marked_until_accepted()
    {
        var rows = new[] { A("P01"), A("P04", "Ce am scris eu"), A("P05") };
        var (filled, remaining) = CorrectiveActions.Propose(rows, [C("P01", "Minimum 14 caractere."), C("P04", "Porniți UAC."), C("P05", "")]);
        Assert.Equal((1, 1), (filled, remaining));
        Assert.Equal(("Minimum 14 caractere.", true), (rows[0].Measure, rows[0].Proposed));
        Assert.Equal(("Ce am scris eu", false), (rows[1].Measure, rows[1].Proposed));
        Assert.Equal("", rows[2].Measure);
        rows[0].Responsible = "Ofițer"; rows[0].Deadline = "01.03.2027";
        Assert.Contains("acceptarea măsurii propuse", Assert.Single(CorrectiveActions.Missing([rows[0]])));
        Assert.Equal("Raportul nu poate fi făcut încă: o neconformitate are măsura doar propusă, neacceptată.", CorrectiveActions.Refusal([rows[0]]));
        rows[0].Measure = rows[0].Measure;            // the same text is not a change
        Assert.True(rows[0].Proposed);
        rows[0].Measure = "Altă măsură";              // changing it makes it the inspector's own
        Assert.False(rows[0].Proposed);
        Assert.Null(CorrectiveActions.Refusal([rows[0]]));
    }

    [Fact]
    public void The_refusal_is_one_sentence_with_the_number()
    {
        var rows = Enumerable.Range(1, 29).Select(i => A($"P{i:00}")).ToList();
        Assert.Equal("Raportul nu poate fi făcut încă: 29 de neconformități nu au măsură, responsabil sau termen.", CorrectiveActions.Refusal(rows));
        Assert.DoesNotContain("\n", StationControlViewModel.CorrectiveActionsGate(rows)!);
    }

    [Fact]
    public void Apply_to_incomplete_never_overwrites_and_apply_to_selected_changes_only_those()
    {
        var rows = new[] { A("P01"), A("P02", responsible: "Ana", deadline: "01.02.2027"), A("P03", responsible: "Dan") };
        var r = CorrectiveActions.Apply(rows, "Ion", "15.01.2027", onlyEmpty: true, Today);
        Assert.Null(r.Error);
        Assert.Equal(2, r.Changed);
        Assert.Equal(("Ion", "15.01.2027"), (rows[0].Responsible, rows[0].Deadline));
        Assert.Equal(("Ana", "01.02.2027"), (rows[1].Responsible, rows[1].Deadline));
        Assert.Equal(("Dan", "15.01.2027"), (rows[2].Responsible, rows[2].Deadline));

        var s = CorrectiveActions.Apply([rows[1]], "Maria", "", onlyEmpty: false, Today);
        Assert.Equal((1, 1), (s.Changed, s.Replaced));
        Assert.Equal(("Maria", "01.02.2027"), (rows[1].Responsible, rows[1].Deadline));
        Assert.Equal("Ion", rows[0].Responsible);
    }

    [Theory]
    [InlineData("21.12.2026", "a trecut")]
    [InlineData("31.02.2027", "nu este o dată")]
    [InlineData("", "Scrieți un responsabil sau un termen")]
    public void A_past_or_unreadable_deadline_is_refused_and_nothing_changes(string deadline, string said)
    {
        var rows = new[] { A("P01") };
        var r = CorrectiveActions.Apply(rows, "", deadline, onlyEmpty: true, Today);
        Assert.Contains(said, r.Error);
        Assert.Equal("", rows[0].Deadline);
    }

    [Fact]
    public void A_typed_deadline_before_the_control_is_missing_and_a_carried_one_is_only_overdue()
    {
        var fresh = A("P01", "m", "Ion", "01.01.2020");
        Assert.True(fresh.NeedsDeadline);
        fresh.CarriedFromUtc = new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Assert.False(fresh.NeedsDeadline);
    }

    [Fact]
    public void Accepting_all_proposals_is_one_audited_act_and_without_the_audit_nothing_is_accepted()
    {
        var vm = new StationControlViewModel();
        vm.CorrectiveActionItems.Add(A("P01"));
        vm.CorrectiveActionItems.Add(A("P02"));
        CorrectiveActions.Propose(vm.CorrectiveActionItems, [C("P01", "r1"), C("P02", "r2")]);
        vm.AuditMeasures = (_, _) => "jurnal indisponibil";
        vm.AcceptProposalsCommand.Execute(null);
        Assert.True(vm.HasProposals);
        Assert.Contains("nu au fost acceptate", vm.MeasuresStatus);
        var audited = new List<(string, string)>();
        vm.AuditMeasures = (ev, d) => { audited.Add((ev, d)); return null; };
        vm.AcceptProposalsCommand.Execute(null);
        Assert.False(vm.HasProposals);
        var one = Assert.Single(audited);
        Assert.Equal(StationControlViewModel.MeasuresAcceptedEvent, one.Item1);
        Assert.Equal("count=2; checks=P01,P02", one.Item2);
    }

    [Fact]
    public void Editing_a_row_updates_the_missing_sentence_and_the_apply_buttons_work_from_the_view_model()
    {
        var vm = new StationControlViewModel();
        var a = A("P01", "m");
        vm.CorrectiveActionItems.Add(a);
        vm.CorrectiveActionItems.Add(A("P02", "m"));
        Assert.True(vm.HasMissingMeasures);
        vm.ResponsibleForAll = "Ion";
        vm.DeadlinePresetCommand.Execute("30");
        vm.ApplyToSelectedCommand.Execute(new List<CorrectiveAction> { a });
        Assert.Equal("Raportul nu poate fi făcut încă: o neconformitate nu are măsură, responsabil sau termen.", vm.CorrectiveActionsMissing);
        vm.ApplyToIncompleteCommand.Execute(null);
        Assert.False(vm.HasMissingMeasures);
        Assert.Equal("", vm.CorrectiveActionsMissing);
    }

    [Fact]
    public void Without_the_licence_right_the_new_buttons_change_nothing()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        const string hw = "0123456789ABCDEF";
        var file = Path.Combine(_dir, "license.lic");
        File.WriteAllText(file, LicenseService.SignV2(key, hw, new DateTime(2020, 1, 1), LicenseFeatures.ModuleId(StationPosture.Internet), "Unitatea X",
            LicenseFeatures.DefaultFor(StationPosture.Internet), "LIC-M"));
        var svc = new LicenseService([Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())], file, () => hw, StationPosture.Internet);
        svc.CheckSaved();
        LicenseGate.Configure(svc);

        var vm = new StationControlViewModel();
        var a = A("P01");
        a.Measure = "propusă"; a.Proposed = true;
        vm.CorrectiveActionItems.Add(a);
        vm.ResponsibleForAll = "Ion";
        var audited = 0;
        vm.AuditMeasures = (_, _) => { audited++; return null; };
        foreach (var run in new Action[] { () => vm.ProposeMeasuresCommand.Execute(null), () => vm.AcceptProposalsCommand.Execute(null),
                     () => vm.ApplyToIncompleteCommand.Execute(null), () => vm.ApplyToSelectedCommand.Execute(new List<CorrectiveAction> { a }), () => vm.PrintWorkListCommand.Execute(null) })
        {
            vm.MeasuresStatus = "";
            run();
            Assert.Contains("Licență expirată", vm.MeasuresStatus);
        }
        Assert.True(a.Proposed);
        Assert.Equal("", a.Responsible);
        Assert.Equal(0, audited);
    }

    [Fact]
    public void A_control_saved_by_an_earlier_version_still_opens_and_is_carried()
    {
        var folder = Path.Combine(_dir, "Control", "CONTROL_20260901_080000"); Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "control_report.json"), """
            {"Facts":{"Host":"LAB-PC","CollectedUtc":"2026-09-01T08:00:00+00:00"},
             "Checks":[{"Id":"P01","Area":"Politici","Title":"T","Status":"Neconform","Detail":"d","Evidence":[],"Recommendation":"r"}],
             "CorrectiveActions":[{"CheckId":"P01","Title":"T","OpenedUtc":"2026-09-01T08:00:00+00:00","Measure":"m","Responsible":"Ion","Deadline":"01.10.2026","State":"Deschisa","Note":""}]}
            """);
        var prev = Assert.Single(ControlArchive.List(_dir, out _));
        var carried = Assert.Single(CorrectiveActions.Plan(prev.Checks, DateTimeOffset.UtcNow, prev));
        Assert.Equal(("m", false, "Ion"), (carried.Measure, carried.Proposed, carried.Responsible));
        Assert.False(carried.IsIncomplete);            // overdue, not incomplete
        Assert.Equal("Deschisă", carried.StateText);
        var json = JsonSerializer.Serialize(carried, new JsonSerializerOptions { Converters = { new JsonStringEnumConverter() } });
        Assert.DoesNotContain("Proposed", json);       // an accepted or typed measure is an ordinary measure
        Assert.DoesNotContain("NeedsMeasure", json);
    }

    [Fact]
    public void The_start_page_has_one_scroll_area()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "LogAnalyzer.App", "Views"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var views = Path.Combine(dir!.FullName, "LogAnalyzer.App", "Views");
        Assert.DoesNotContain("<ScrollViewer", File.ReadAllText(Path.Combine(views, "HomeView.xaml")));   // the page host is the scroll area
        Assert.Contains("MinHeight =", File.ReadAllText(Path.Combine(views, "HomeView.xaml.cs")));        // ... and it must learn the height of the content
    }
}
