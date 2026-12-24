using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using S = LogAnalyzer.Dfir.Tests.Demo.DemoStory;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Testers T7-1 and T7-10: a finding stays on the station of its evidence, and one source that throws does not end the investigation.</summary>
public sealed class EvidenceStationAndStepTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_u3_" + Guid.NewGuid().ToString("N"));

    public void Dispose() => DemoFixture.Delete(_dir);

    private (CaseWorkspace Ws, InvestigationResult Result) Imported(Func<string, bool> take)
    {
        var probe = Path.Combine(_dir, "probe");
        DemoEvidence.Write(probe);
        using var nobody = OperatorIdentity.Scope(null, authenticationRequired: true);
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), S.Marking, DemoCase.Scope);
        var files = Directory.GetFiles(probe, "*", SearchOption.AllDirectories).Where(f => take(Path.GetFileName(f))).ToList();
        InvestigationPipeline.Import(ws, files, files.ToDictionary(f => f, _ => DemoCase.Zone));
        return (ws, new InvestigationPipeline().Run(ws, CollectionProfile.Standard, collect: false, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister(), systemZone: DemoCase.Zone));
    }

    [Fact]
    public void Evidence_brought_from_another_station_puts_no_finding_on_this_computer()
    {
        var (_, r) = Imported(_ => true);
        var here = Environment.MachineName;
        Assert.Contains(r.Findings, f => f.RuleId.StartsWith("CFG-", StringComparison.Ordinal));
        Assert.All(r.Findings, f =>
        {
            Assert.NotEqual(here, f.Host, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("calculatorul " + here, f.Plain, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("stația " + here, f.Plain, StringComparison.OrdinalIgnoreCase);
        });
        Assert.All(r.Findings.Where(f => f.RuleId.StartsWith("CFG-", StringComparison.Ordinal)), f => Assert.Equal(S.Station, f.Host));
        Assert.DoesNotContain(r.Graph!.Entities, e => e.Type == "Host" && e.Key.Equals(here, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Evidence_that_names_no_station_is_said_to_be_of_an_unknown_one()
    {
        using var nobody = OperatorIdentity.Scope(null, authenticationRequired: true);
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "n", DemoCase.Scope);
        var file = Path.Combine(_dir, "SOFTWARE");
        File.WriteAllText(file, "x");
        var item = InvestigationPipeline.Import(ws, [file])[0];
        var f = new Finding { FindingId = "F-1", RuleId = "R", Title = "t", Description = "d", Host = Environment.MachineName, SupportingEvidence = [new EvidenceRef(item.EvidenceId, "l", "d")] };
        var placed = new EvidenceStations(ws, []).Place(f);
        Assert.Equal("", placed.Host);
        Assert.Contains(EvidenceStations.UnknownLimitation, placed.Limitations);
    }

    [Fact]
    public void What_was_collected_on_this_station_keeps_its_name()
    {
        using var nobody = OperatorIdentity.Scope(null, authenticationRequired: true);
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "n", DemoCase.Scope);
        var file = Path.Combine(ws.RawDir("Registry"), "SYSTEM");
        File.WriteAllText(file, "x");
        var item = ws.RegisterStored(file, @"HKLM\SYSTEM", "Registry:SYSTEM", "system_hive", TemporalType.CurrentSnapshot, "ExecutionArtifactsCollector", "1.0");
        var stations = new EvidenceStations(ws, []);
        var f = new Finding { FindingId = "F-1", RuleId = "R", Title = "t", Description = "d", Host = Environment.MachineName, SupportingEvidence = [new EvidenceRef(item.EvidenceId, "l", "d")] };
        Assert.Equal(Environment.MachineName, stations.Place(f).Host);
        Assert.Equal(Environment.MachineName, stations.CaseStation);
    }

    [Fact]
    public void The_investigator_of_a_case_is_the_person_signed_in()
    {
        using var signed = OperatorIdentity.Scope(new AuthSession("admin.demo", "Ion Popescu", AuthRole.Administrator, true, default, null, null, DateTimeOffset.UtcNow), authenticationRequired: true);
        Assert.Equal("Ion Popescu", InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "n", DemoCase.Scope).Info.Investigator);
    }

    private sealed class Throwing(string name, Func<Exception> what) : ICollector
    {
        public string Name => name;
        public string Version => "1";
        public bool RequiresElevation => false;
        public CollectionProfile Profiles => CollectionProfile.QuickAndUp;
        public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct) => throw what();
    }

    private sealed class Working : ICollector
    {
        public string Name => "Working";
        public string Version => "1";
        public bool RequiresElevation => false;
        public CollectionProfile Profiles => CollectionProfile.QuickAndUp;
        public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct) => new() { Status = EvidenceStatus.Success };
    }

    [Fact]
    public void A_collector_that_throws_is_a_gap_of_its_source_and_the_investigation_ends()
    {
        using var nobody = OperatorIdentity.Scope(null, authenticationRequired: true);
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "n", DemoCase.Scope);
        ICollector[] collectors =
        [
            new Throwing("Com", () => new System.Runtime.InteropServices.COMException("WMI")),
            new Throwing("Type", () => new TypeInitializationException("X", new PlatformNotSupportedException("x"))),
            new Throwing("Argument", () => new ArgumentException("x")),
            new Throwing("Null", () => new NullReferenceException()),
            new Working(),
        ];
        var r = new InvestigationPipeline { Collectors = collectors }.Run(ws, CollectionProfile.Standard, collect: true, mediaRegister: new MediaRegister(), usersRegister: new UsersRegister());
        Assert.Equal(["Com", "Type", "Argument", "Null", "Working"], r.Collection.Select(c => c.Collector));
        Assert.All(collectors.OfType<Throwing>(), c => Assert.Contains(r.Gaps, g => g.Artifact == c.Name && g.Status == EvidenceStatus.Failed));
        Assert.True(File.Exists(r.FindingsJson));
        Assert.NotEqual(OperationState.Failed, r.State);
    }

    [Fact]
    public void A_failed_optional_step_is_a_named_gap_and_a_necessary_one_names_itself()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "n", DemoCase.Scope);
        var r = new InvestigationResult { Case = ws };
        InvestigationPipeline.Optional(r, ws, "Pasul de probă", "ce lipsește", () => throw new NullReferenceException());
        Assert.Equal(("Pasul de probă", EvidenceStatus.Failed), (Assert.Single(r.Gaps).Artifact, r.Gaps[0].Status));
        Assert.Throws<OperationCanceledException>(() => InvestigationPipeline.Optional(r, ws, "p", "l", () => throw new OperationCanceledException()));
        var ex = Assert.Throws<InvalidOperationException>(() => InvestigationPipeline.Necessary<int>("Corelarea", () => throw new NullReferenceException()));
        Assert.Contains("„Corelarea”", ex.Message);
    }
}
