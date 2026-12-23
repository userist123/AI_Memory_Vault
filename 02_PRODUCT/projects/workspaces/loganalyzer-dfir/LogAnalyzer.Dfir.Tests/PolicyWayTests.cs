using LogAnalyzer.Dfir.Policy;
using LogAnalyzer.Dfir.Windows.Policy;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The whole way of a policy without Windows: the station is a fake, the two accounts are two named identities.</summary>
public sealed class PolicyWayTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ladfir_way_" + Guid.NewGuid().ToString("N"));
    private readonly FakeSettings _station = new();
    private string _who = @"STATIE\admin1";

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }

    private PolicyWorkbench Bench(ISettingProvider? station = null) => new(_root, [station ?? _station], () => _who);

    private sealed class Denied : ISettingProvider
    {
        public bool Handles(SettingRef s) => true;
        public SettingValue Read(SettingRef s) => throw new UnauthorizedAccessException();   // the English text .NET has for it
        public string? CannotWrite(SettingRef s) => null;
        public void Write(SettingRef s, string value) => throw new NotSupportedException();
        public void Delete(SettingRef s) => throw new NotSupportedException();
    }

    private PolicyDocument Import(PolicyWorkbench bench)
    {
        var src = Path.Combine(_root, "in", "p.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(src)!);
        File.WriteAllText(src, "Computer\nSoftware\\Test\nV\nDWORD:1\n");
        return bench.Open(src).Policy;
    }

    [Fact]
    public void Import_validate_dry_run_approve_refuse_apply_and_undo()
    {
        var bench = Bench();
        var p = Import(bench);
        Assert.Contains("Ciornă", Assert.Throws<PolicyLifecycleException>(() => { bench.Register(p); bench.Approve(p, "x"); }).Message);
        Assert.Contains("„Ciornă”", bench.ApplyRefusal(p));
        bench.Validate(p);
        Assert.Contains("„Validată”", bench.ApplyRefusal(p));
        Assert.Equal(PolicyStatus.Tested, bench.DryRun(p).Record.Status);
        Assert.Contains("„Testată”", bench.ApplyRefusal(p));

        _who = @"STATIE\admin2";
        Assert.Equal(PolicyStatus.Approved, Bench().Approve(p, "ordin 1").Status);
        bench = Bench();
        Assert.Contains("a aprobat această politică", bench.ApplyRefusal(p));
        var plan = bench.Plan(p);
        Assert.Throws<PolicyLifecycleException>(() => bench.Apply(p, plan, plan.Sha256));
        var mine = PolicyNextStep.For(true, bench.Store.Get(p), _who, false, true, plan.ToChange, true, bench.ApplyRefusal(p));
        Assert.False(mine.CanAct);
        Assert.Contains("a aprobat", mine.Text);

        _who = @"STATIE\admin1";
        bench = Bench();
        Assert.Null(bench.ApplyRefusal(p));
        plan = bench.Plan(p);
        var exec = bench.Apply(p, plan, plan.Sha256);
        Assert.Equal(ExecutionStatus.Verified, exec.Status);
        Assert.Equal("Scrisă și confirmată", Assert.Single(exec.Results).OutcomeText);
        Assert.Equal("scrie 1", exec.Results[0].ActionText);
        var rb = bench.Rollback(p, exec.ExecutionId);
        Assert.Equal("Readusă", Assert.Single(rb.Results).OutcomeText);
        Assert.Empty(_station.Values);
        Assert.Equal("Aprobată", bench.Store.Get(p)!.History.First(t => t.To == PolicyStatus.Approved).ToText);
        // the stored files keep their codes and carry none of the words for the screen
        Assert.DoesNotContain("Text\"", File.ReadAllText(Path.Combine(_root, "store.json")));
        Assert.DoesNotContain("OutcomeText", File.ReadAllText(Path.Combine(bench.EvidenceDir, "executions", exec.ExecutionId + ".json")));
    }

    [Fact]
    public void A_dry_run_that_could_not_read_says_how_many_and_what_to_do_in_Romanian()
    {
        var bench = Bench(new Denied());
        var p = Import(bench);
        bench.Register(p);
        bench.Validate(p);
        var ex = Assert.Throws<PolicyLifecycleException>(() => bench.DryRun(p));
        Assert.Contains("„Validată”", ex.Message);
        Assert.DoesNotContain("VALIDATED", ex.Message);

        var plan = bench.Plan(p);
        var row = Assert.Single(plan.Controls);
        Assert.Equal(("Necitită", "niciuna"), (row.StateText, row.ActionText));
        Assert.DoesNotContain("Exception", row.Reason);
        Assert.DoesNotContain("unauthorized", row.Reason, StringComparison.OrdinalIgnoreCase);

        var next = PolicyNextStep.For(true, bench.Store.Get(p), _who, false, true, 0, true, null, plan.Unreadable, plan.Controls.Count);
        Assert.Contains("0 din 1 setare citită", next.Text);
        Assert.Contains("Motiv / impact", next.Text);
        Assert.Contains("administrator Windows", next.Text);
    }
}
