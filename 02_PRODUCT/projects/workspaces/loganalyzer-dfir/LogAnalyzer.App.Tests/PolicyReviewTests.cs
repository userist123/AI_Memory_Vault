using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LogAnalyzer.Dfir.Policy;
using LogAnalyzer.Dfir.Windows.Policy;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>T6-3, 4, 12: the second person sees what is approved; an undone policy is not „Verificată”.</summary>
public sealed class PolicyReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "la_polrev_" + Guid.NewGuid().ToString("N"));
    private readonly Station _station = new();
    private string _who = @"LAB-PC\admin1";

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private sealed class Station : ISettingProvider
    {
        private readonly Dictionary<string, string> _values = new();
        public bool Handles(SettingRef s) => true;
        public SettingValue Read(SettingRef s) => _values.TryGetValue(s.Display, out var v) ? new(v, s.ValueType) : SettingValue.Absent;
        public string? CannotWrite(SettingRef s) => null;
        public void Write(SettingRef s, string value) => _values[s.Display] = value;
        public void Delete(SettingRef s) => _values.Remove(s.Display);
    }

    private PolicyWorkbench Bench() => new(_root, [_station], () => _who);

    private string Tested()
    {
        var src = Path.Combine(_root, "in", "p.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        File.WriteAllText(src, "Computer\nSystem\\CurrentControlSet\\Control\\Lsa\nLimitBlankPasswordUse\nDWORD:1\n");
        var bench = Bench();
        var opened = bench.Open(src);
        bench.Register(opened.Policy);
        bench.Validate(opened.Policy);
        bench.DryRun(opened.Policy);
        return opened.LibraryPath;
    }

    private async Task<PolicyViewModel> Open(string path)
    {
        var vm = new PolicyViewModel();
        vm.UseWorkbench(Bench());
        vm.OpenLibraryEntryCommand.Execute(new PolicyLibraryItem("x", "1", "x", "x", "—", path));
        await vm.Opening;
        return vm;
    }

    [Fact]
    public async Task The_second_person_sees_the_settings_before_the_approval_button()
    {
        var path = Tested();
        _who = @"LAB-PC\admin2";
        var vm = await Open(path);
        var row = Assert.Single(vm.PlanRows);
        Assert.Equal("(nu există)", row.Current!.Display);
        Assert.True(vm.PlanIsForOpened);
        Assert.True(vm.ShowApprovalReason);
        Assert.Equal(PolicyStepKind.Approve, vm.NextStep.Kind);
        Assert.Contains("Așteaptă aprobare", vm.WaitingLine);
    }

    [Fact]
    public async Task The_registrar_is_not_asked_for_an_approval_reason()
    {
        var vm = await Open(Tested());
        Assert.False(vm.ShowApprovalReason);
        Assert.Equal(PolicyStepKind.WaitForApprover, vm.NextStep.Kind);
    }

    [Fact]
    public async Task Whoever_applies_sees_who_approved_and_the_verdict_is_a_sentence()
    {
        var path = Tested();
        _who = @"LAB-PC\admin2";
        Bench().Approve(Bench().Open(path).Policy, "ordin 7");
        _who = @"LAB-PC\admin1";
        var vm = await Open(path);
        Assert.Contains("admin2", vm.ApprovalLine);
        Assert.Contains("ordin 7", vm.ApprovalLine);
        Assert.False(vm.ShowApprovalReason);
        Assert.False(vm.CanUndo);
        await vm.AssessAgainstPolicyCommand.ExecuteAsync(null);
        Assert.StartsWith("Stația respectă 0 din 1 ", vm.ConformityLine);
        Assert.Contains("(România)", vm.ConformityLine);
        Assert.DoesNotContain("OSCAL", vm.ConformityLine);
    }

    [Fact]
    public async Task An_applied_policy_can_be_undone_from_the_page_until_it_is_undone()
    {
        var path = Tested();
        var p = Bench().Open(path).Policy;
        _who = @"LAB-PC\admin2";
        Bench().Approve(p, "ordin 1");
        _who = @"LAB-PC\admin1";
        var bench = Bench();
        var plan = bench.Plan(p);
        var applied = bench.Apply(p, plan, plan.Sha256);
        Assert.True((await Open(path)).CanUndo);
        Bench().Rollback(p, applied.ExecutionId);
        Assert.False((await Open(path)).CanUndo);
    }

    [Fact]
    public void Without_a_computed_plan_there_is_no_approval_step()
    {
        var record = new PolicyRecord { Id = "p", Version = "1", Sha256 = "a", Author = "x", RegisteredBy = @"LAB-PC\admin1", Status = PolicyStatus.Tested };
        Assert.Equal(PolicyStepKind.ComputePlan, PolicyNextStep.For(true, record, @"LAB-PC\admin2", true, false, 0, true).Kind);
    }

    [Fact]
    public void A_rollback_is_written_in_the_state_and_the_history_and_an_old_store_still_opens()
    {
        var path = Tested();
        var p = Bench().Open(path).Policy;
        _who = @"LAB-PC\admin2";
        Bench().Approve(p, "ordin 1");
        _who = @"LAB-PC\admin1";
        var bench = Bench();
        var plan = bench.Plan(p);
        var applied = bench.Apply(p, plan, plan.Sha256);
        Assert.Equal(PolicyStatus.Verified, bench.Store.Get(p)!.Status);

        var question = PolicyViewModel.RollbackQuestion(p, applied);
        Assert.DoesNotContain(applied.ExecutionId, question);
        Assert.Contains("parolă goală", question);

        bench.Rollback(p, applied.ExecutionId);
        var record = Bench().Store.Get(p)!;   // read again from the file
        Assert.Equal(PolicyStatus.RolledBack, record.Status);
        Assert.Contains("readuse:", record.History[^1].Reason);
        Assert.Contains("neaduse înapoi: niciuna", record.History[^1].Reason);
        Assert.Equal("Anulată pe această stație", PolicyWords.State(record.Status));
        var next = PolicyNextStep.For(true, record, _who, false, false, 0, true);
        Assert.Contains("a fost anulată", next.Text);
        Assert.Equal("Anulată pe această stație", Assert.Single(bench.LibraryEntries().Select(e => PolicyWords.State(e.Status))));

        // the approval stands: it can be applied again
        var again = bench.Plan(p);
        bench.Apply(p, again, again.Sha256);
        Assert.Equal(PolicyStatus.Verified, bench.Store.Get(p)!.Status);
    }
}

/// <summary>T6-20: ordinary settings of the Microsoft baseline have a meaning.</summary>
public sealed class PolicyBaselineMeaningTests
{
    [Theory]
    [InlineData(@"System\CurrentControlSet\Control\Lsa", "LimitBlankPasswordUse")]
    [InlineData(@"System\CurrentControlSet\Services\LanmanServer\Parameters", "RequireSecuritySignature")]
    [InlineData(@"System\CurrentControlSet\Services\LanManWorkstation\Parameters", "RequireSecuritySignature")]
    [InlineData(@"System\CurrentControlSet\Control\Lsa\MSV1_0", "NTLMMinClientSec")]
    [InlineData(@"Software\Policies\Microsoft\Windows\System", "EnableSmartScreen")]
    public void The_setting_is_in_the_catalogue(string key, string name) =>
        Assert.NotNull(PolicySettingCatalogue.Find(new SettingRef("registry", "HKLM", key, name, "REG_DWORD")));
}
