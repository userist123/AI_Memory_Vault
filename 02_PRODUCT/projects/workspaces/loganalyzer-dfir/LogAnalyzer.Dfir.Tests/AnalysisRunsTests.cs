using System.Buffers.Binary;
using DiscUtils.Registry;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Master plan 6.16: immutable analysis runs with a manifest, a finding snapshot and a diff that names the likely source of each change.</summary>
public sealed class AnalysisRunsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ladfir_runs_{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (!Directory.Exists(_root)) return;
        foreach (var f in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_root, true);
    }

    private CaseWorkspace NewCase()
    {
        var ws = CaseWorkspace.Create(Path.Combine(_root, "case"), new CaseInfo { CaseId = "CASE-RUN", Name = "runs", CreatedAtUtc = DateTimeOffset.UtcNow, Host = "LAB-WS02", Scope = TestScopes.Valid() });
        var p = Path.Combine(ws.RawDir("s"), "Security.evtx");
        File.WriteAllText(p, "evtx bytes");
        ws.RegisterStored(p, "Security.evtx", "s", "evtx", TemporalType.Historical, "unit", "1");
        return ws;
    }

    private static Finding F(string id, string rule, Severity sev, string locator = "rec 10", string desc = "d") => new()
    {
        FindingId = id, RuleId = rule, Title = rule + " titlu", Severity = sev, Description = desc,
        SupportingEvidence = [new EvidenceRef("EV-000001", locator, "x")],
    };

    private static AnalysisRunManifest M(CaseWorkspace ws, params Finding[] f) => AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, f, [], [], 100, "COMPLETE", "1.0");

    [Fact]
    public void A_run_is_recorded_read_only_with_its_hash_in_the_audit_and_listed_as_intact()
    {
        var ws = NewCase();
        var (m, diff) = AnalysisRuns.Record(ws, M(ws, F("F-0001", "R1", Severity.High)));
        Assert.Null(diff);                                                   // the first run has nothing to compare with
        var path = Path.Combine(ws.Root, "Analysis", "Runs", m.RunId, AnalysisRuns.ManifestName);
        Assert.True(File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly));
        Assert.Contains("analysis.run_recorded", File.ReadAllText(ws.AppAuditLogPath));
        var item = Assert.Single(AnalysisRuns.List(ws));
        Assert.True(item.IntegrityOk, item.Integrity);
        Assert.Equal(1, item.Inputs);
        Assert.Single(m.Inputs, i => i.EvidenceId == "EV-000001" && i.Sha256.Length == 64);
    }

    [Fact]
    public void A_new_run_never_rewrites_an_earlier_one_and_the_same_result_is_an_empty_diff()
    {
        var ws = NewCase();
        var (first, _) = AnalysisRuns.Record(ws, M(ws, F("F-0001", "R1", Severity.High)));
        var firstPath = Path.Combine(ws.Root, "Analysis", "Runs", first.RunId, AnalysisRuns.ManifestName);
        var before = File.ReadAllBytes(firstPath);
        var (second, diff) = AnalysisRuns.Record(ws, M(ws, F("F-0001", "R1", Severity.High)));
        Assert.NotEqual(first.RunId, second.RunId);
        Assert.Equal(before, File.ReadAllBytes(firstPath));
        Assert.NotNull(diff);
        Assert.False(diff!.HasFindingChanges);
        Assert.Equal(1, diff.Unchanged);
        Assert.Equal(2, AnalysisRuns.List(ws).Count(r => r.IntegrityOk));
    }

    [Fact]
    public void A_manifest_edited_after_recording_is_reported_modified_by_the_list_and_by_the_open_time_recheck()
    {
        var ws = NewCase();
        var (m, _) = AnalysisRuns.Record(ws, M(ws, F("F-0001", "R1", Severity.Critical)));
        var path = Path.Combine(ws.Root, "Analysis", "Runs", m.RunId, AnalysisRuns.ManifestName);
        File.SetAttributes(path, FileAttributes.Normal);
        File.WriteAllText(path, File.ReadAllText(path).Replace("CRITICAL", "LOW"));

        Assert.Equal("MODIFICAT după înregistrare", Assert.Single(AnalysisRuns.List(ws)).Integrity);
        var rc = CaseWorkspace.Open(ws.Root).LastRecheck!;
        Assert.Contains(rc.Outputs, o => o.Path.EndsWith(AnalysisRuns.ManifestName, StringComparison.Ordinal) && o.Status == OutputCheckStatus.Modified);
    }

    [Fact]
    public void A_change_with_the_same_inputs_and_tools_is_unexplained_and_needs_review()
    {
        var ws = NewCase();
        var a = M(ws, F("F-0001", "R1", Severity.High), F("F-0002", "R2", Severity.Medium, "rec 20"));
        a.RunId = "A";
        var b = M(ws, F("F-0001", "R1", Severity.Critical), F("F-0003", "R3", Severity.Low, "rec 30"));
        b.RunId = "B";
        var d = AnalysisRuns.Diff(a, b);
        Assert.Equal(ChangeSource.Unexplained, d.Source);
        Assert.True(d.NeedsReview);
        var c = Assert.Single(d.Changed);
        Assert.Equal(new FieldChange("severitate", "High", "Critical"), Assert.Single(c.Fields));
        Assert.Equal("R3", Assert.Single(d.Added).RuleId);
        Assert.Equal("R2", Assert.Single(d.Removed).RuleId);
        Assert.Contains("NEEXPLICATĂ", d.Summary);
    }

    [Fact]
    public void Different_evidence_or_a_different_toolchain_is_named_as_the_source()
    {
        var ws = NewCase();
        var a = M(ws, F("F-0001", "R1", Severity.High));
        var b = M(ws, F("F-0001", "R1", Severity.Critical));
        b.ApplicationVersion = "9.9.9";
        b.Rules = [new RunRule("SIGMA-1", "2", "Sigma", new string('a', 64))];
        var d = AnalysisRuns.Diff(a, b);
        Assert.Equal(ChangeSource.Toolchain, d.Source);
        Assert.False(d.NeedsReview);
        Assert.Contains(d.ToolchainChanges, c => c.StartsWith("aplicația", StringComparison.Ordinal));
        Assert.Contains("regulă nouă SIGMA-1", d.ToolchainChanges);

        b.Inputs = [a.Inputs[0] with { Sha256 = new string('f', 64) }];
        d = AnalysisRuns.Diff(a, b);
        Assert.Equal(ChangeSource.Inputs, d.Source);
        Assert.Contains("amprentă diferită EV-000001 (Security.evtx)", d.InputChanges);
    }

    [Fact]
    public void A_finding_renumbered_by_a_new_run_is_matched_by_its_evidence_not_by_its_number()
    {
        var ws = NewCase();
        var a = M(ws, F("F-0001", "R1", Severity.High, "rec 10"));
        var b = M(ws, F("F-0042", "R1", Severity.High, "rec 10"));
        var d = AnalysisRuns.Diff(a, b);
        Assert.False(d.HasFindingChanges);
        Assert.Equal(1, d.Unchanged);
    }

    [Fact]
    public void Loading_a_run_rejects_paths_outside_the_runs_folder()
    {
        var ws = NewCase();
        Assert.Null(AnalysisRuns.Load(ws, "..\\..\\case.json"));
        Assert.Null(AnalysisRuns.Load(ws, "RUN-x/../../y"));
    }

    /// <summary>End to end: the real pipeline run twice on the same evidence records two runs, and the replay gives the same findings (determinism).</summary>
    [Fact]
    public void Replaying_the_pipeline_on_the_same_evidence_records_a_second_run_with_the_same_findings()
    {
        Directory.CreateDirectory(_root);
        var hive = Path.Combine(_root, "SYSTEM");
        using (var fs = new FileStream(hive, FileMode.Create, FileAccess.ReadWrite))
        using (var h = RegistryHive.Create(fs))
        {
            h.Root.CreateSubKey("Select").SetValue("Current", 1, RegistryValueType.Dword);
            var sid = h.Root.CreateSubKey(@"ControlSet001\Services\bam\State\UserSettings\S-1-5-21-1-2-3-1001");
            var data = new byte[24];
            BinaryPrimitives.WriteInt64LittleEndian(data, new DateTime(2026, 9, 19, 14, 56, 26, DateTimeKind.Utc).ToFileTimeUtc());
            sid.SetValue(@"\Device\HarddiskVolume3\Users\U\Downloads\SETUP.EXE", data, RegistryValueType.Binary);
        }
        var ws = InvestigationPipeline.NewCase(Path.Combine(_root, "cases"), "replay", TestScopes.Valid());
        InvestigationPipeline.Import(ws, [hive]);

        var first = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
        var second = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);

        Assert.NotNull(first.Run);
        Assert.Null(first.RunDiff);
        Assert.NotNull(second.RunDiff);
        Assert.False(second.RunDiff!.HasFindingChanges, second.RunDiff.Summary);
        Assert.Equal(first.Run!.Findings.Count, second.RunDiff.Unchanged);
        Assert.Empty(second.RunDiff.InputChanges);
        Assert.Equal(2, AnalysisRuns.List(ws).Count(r => r.IntegrityOk));
        Assert.Equal(RecheckVerdict.Valid, CaseWorkspace.Open(ws.Root).LastRecheck!.Verdict);   // the rewritten latest outputs and both runs re-check clean
    }

    // ---- review 2026-11-08: regressions (P1-P5, P8) ----

    [Fact]
    public void P2_a_rule_id_loaded_twice_does_not_break_recording_or_the_diff()
    {
        var ws = NewCase();
        var dup = new LogAnalyzer.Dfir.Detection.DetectionRule("IOC:list.csv", "1", default, "t", new string('a', 64), "app");
        var dup2 = dup with { Sha256 = new string('b', 64), Source = "case" };
        AnalysisRuns.Record(ws, AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [], [], [dup, dup2], 1, "COMPLETE", "1.0"));
        var (_, diff) = AnalysisRuns.Record(ws, AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [], [], [dup, dup2], 1, "COMPLETE", "1.0"));
        Assert.NotNull(diff);
        Assert.Empty(diff!.ToolchainChanges);
    }

    [Fact]
    public void P1_findings_sharing_rule_and_evidence_are_each_compared_none_hides_another()
    {
        var ws = NewCase();
        Finding U(string id, string user) { var f = F(id, "R1", Severity.High); return new Finding { FindingId = f.FindingId, RuleId = f.RuleId, Title = f.Title, Severity = f.Severity, Description = f.Description, SupportingEvidence = f.SupportingEvidence, User = user }; }
        var a = M(ws, U("F-0001", "alice"), U("F-0002", "bob"));
        var b = M(ws, U("F-0001", "alice"));
        Assert.Equal(2, a.Findings.Select(x => x.Key).Distinct().Count());
        var d = AnalysisRuns.Diff(a, b);
        Assert.True(d.HasFindingChanges, d.Summary);
        Assert.Equal(1, d.Removed.Count + d.Changed.Count);
    }

    [Fact]
    public void P4_a_forged_audit_line_inserted_before_the_real_one_is_not_trusted()
    {
        var ws = NewCase();
        var (m, _) = AnalysisRuns.Record(ws, M(ws, F("F-0001", "R1", Severity.High)));
        var path = Path.Combine(ws.Root, "Analysis", "Runs", m.RunId, AnalysisRuns.ManifestName);
        File.SetAttributes(path, FileAttributes.Normal);
        File.WriteAllText(path, File.ReadAllText(path).Replace("HIGH", "LOW"));
        var forgedSha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        var lines = File.ReadAllLines(ws.AuditChainPath).ToList();
        lines.Insert(1, $"{{\"timestampUtc\":\"2026-11-08T00:00:00Z\",\"who\":\"x\",\"action\":\"analysis.run_recorded\",\"detail\":\"{m.RunId} manifest_sha256={forgedSha}\",\"seq\":2,\"prevHash\":\"0\",\"hash\":\"0\"}}");
        File.WriteAllLines(ws.AuditChainPath, lines);
        Assert.False(Assert.Single(AnalysisRuns.List(ws)).IntegrityOk);
    }

    [Fact]
    public void P5_a_deleted_run_folder_is_listed_as_missing()
    {
        var ws = NewCase();
        var (m, _) = AnalysisRuns.Record(ws, M(ws, F("F-0001", "R1", Severity.High)));
        var dir = Path.Combine(ws.Root, "Analysis", "Runs", m.RunId);
        foreach (var f in Directory.EnumerateFiles(dir)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(dir, true);
        var item = Assert.Single(AnalysisRuns.List(ws));
        Assert.False(item.IntegrityOk);
        Assert.Contains("LIPSEȘTE", item.Integrity);
    }

    [Fact]
    public void P8_run_ids_are_only_the_run_format()
    {
        Assert.True(AnalysisRuns.IsRunId("RUN-20261108-001500"));
        Assert.True(AnalysisRuns.IsRunId("RUN-20261108-001500-2"));
        Assert.False(AnalysisRuns.IsRunId("C:foo"));
        Assert.False(AnalysisRuns.IsRunId("RUN-1/../x"));
    }

    [Fact]
    public void P6_different_run_settings_are_named_as_the_source()
    {
        var ws = NewCase();
        var a = AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [F("F-0001", "R1", Severity.High)], [], [], 1, "COMPLETE", "1.0", new Dictionary<string, string> { ["registru_medii"] = "nu" });
        var b = AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [F("F-0001", "R1", Severity.Critical)], [], [], 1, "COMPLETE", "1.0", new Dictionary<string, string> { ["registru_medii"] = "da 0123" });
        var d = AnalysisRuns.Diff(a, b);
        Assert.Equal(ChangeSource.Toolchain, d.Source);
        Assert.Contains("setarea registru_medii nu -> da 0123", d.ToolchainChanges);
    }

    [Fact]
    public void P4_round2_a_forged_line_claiming_a_small_seq_anywhere_in_the_audit_is_not_trusted()
    {
        var ws = NewCase();
        var (m, _) = AnalysisRuns.Record(ws, M(ws, F("F-0001", "R1", Severity.High)));
        var path = Path.Combine(ws.Root, "Analysis", "Runs", m.RunId, AnalysisRuns.ManifestName);
        File.SetAttributes(path, FileAttributes.Normal);
        File.WriteAllText(path, File.ReadAllText(path).Replace("HIGH", "LOW"));
        var forgedSha = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        var lines = File.ReadAllLines(ws.AuditChainPath).ToList();
        lines.Insert(3, $"{{\"timestampUtc\":\"2026-11-08T00:00:00Z\",\"who\":\"x\",\"action\":\"analysis.run_recorded\",\"detail\":\"{m.RunId} manifest_sha256={forgedSha}\",\"seq\":1,\"prevHash\":\"0\",\"hash\":\"0\"}}");
        File.WriteAllLines(ws.AuditChainPath, lines);
        Assert.False(Assert.Single(AnalysisRuns.List(ws)).IntegrityOk);
    }

    [Fact]
    public void Collection_settings_never_explain_a_finding_change_of_a_reanalysis()
    {
        var ws = NewCase();
        var a = AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [F("F-0001", "R1", Severity.High)], [], [], 1, "COMPLETE", "1.0", new Dictionary<string, string> { ["colectare"] = "da", ["profil_colectare"] = "FullForensic" });
        var b = AnalysisRuns.Build(ws, DateTimeOffset.UtcNow, [F("F-0001", "R1", Severity.Critical)], [], [], 1, "COMPLETE", "1.0", new Dictionary<string, string> { ["colectare"] = "nu", ["profil_colectare"] = "Standard" });
        var d = AnalysisRuns.Diff(a, b);
        Assert.True(d.NeedsReview, d.Summary);
        Assert.Empty(d.ToolchainChanges);
    }

    // ---- R31-2: a newer version cites other records for the same finding ----

    private static readonly DateTimeOffset Noon = new(2026, 11, 11, 12, 0, 0, TimeSpan.Zero);

    private static Finding Stick(string id, string[] locators, string title = "Suport de stocare amovibil DEMO0001: nu se poate compara cu registrul", string rule = "MEDIA-UNKNOWN", string host = "LAB-WS02", string user = "user",
        double from = 0, double to = 60, string file = "", string desc = "d", bool timed = true) => new()
    {
        FindingId = id, RuleId = rule, Title = title, Severity = Severity.Info, Description = desc, Host = host, User = user, File = file,
        FirstSeenUtc = timed ? Noon.AddMinutes(from) : null, LastSeenUtc = timed ? Noon.AddMinutes(to) : null, SupportingEvidence = [.. locators.Select(l => new EvidenceRef("EV-000001", l, "x"))],
    };

    /// <summary>The same manifest as a version before 1.1 wrote it: without what the finding is about.</summary>
    private static AnalysisRunManifest Older(AnalysisRunManifest m)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(m, LogAnalyzer.Dfir.IO.Json.Options))!;
        foreach (var f in node["findings"]!.AsArray()) Assert.True(f!.AsObject().Remove("about"));
        node["applicationVersion"] = "1.0.0";
        return System.Text.Json.JsonSerializer.Deserialize<AnalysisRunManifest>(node.ToJsonString(), LogAnalyzer.Dfir.IO.Json.Options)!;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_finding_that_cites_other_records_is_told_as_modified_not_as_new_and_gone(bool madeByAnOlderVersion)
    {
        var ws = NewCase();
        const string History = "Istoricul conectărilor suportului DEMO0001: prima dovadă 11 noiembrie 2026, la ora 14:00";
        var before = M(ws, Stick("F-0001", ["rec 1", "rec 2"]), Stick("F-0002", ["rec 1", "rec 2"], History, "MEDIA-HISTORY"), F("F-0003", "R1", Severity.High));
        if (madeByAnOlderVersion) before = Older(before);
        var after = M(ws, F("F-0001", "R1", Severity.High), Stick("F-0002", ["rec 1", "rec 2", "rec 3"], to: 90, desc: "e"), Stick("F-0003", ["rec 2", "rec 3"], History, "MEDIA-HISTORY"), F("F-0004", "R2", Severity.Low, "rec 40"));
        var d = AnalysisRuns.Diff(before, after);
        Assert.Equal(("R2", 0, 2, 1), (Assert.Single(d.Added).RuleId, d.Removed.Count, d.Changed.Count, d.Unchanged));
        Assert.StartsWith("1 noi, 0 dispărute, 2 modificate, 1 neschimbate", d.Summary);
        var stick = d.Changed.Single(c => c.RuleId == "MEDIA-UNKNOWN");
        Assert.Equal(("F-0001", "F-0002"), (stick.BeforeId, stick.AfterId));
        Assert.Contains(new FieldChange("probele citate", "2 înregistrări", "3 înregistrări, nu toate aceleași"), stick.Fields);
        Assert.Contains(stick.Fields, f => f.Field == "ultima apariție");
        Assert.Contains(stick.Fields, f => f.Field == "descriere");
        Assert.DoesNotContain(stick.Fields, f => f.Field == "probe");                       // said once
        // the same number of records, but not the same ones: that is the change
        Assert.Equal([new FieldChange("probele citate", "2 înregistrări", "2 înregistrări, nu toate aceleași")], d.Changed.Single(c => c.RuleId == "MEDIA-HISTORY").Fields);
    }

    public static TheoryData<string> Doubts => new() { "alt moment", "numai unul are oră", "alt utilizator", "altă stație", "alt titlu", "altă regulă", "alt fișier", "două la fel înainte", "două la fel după", "perechea are deja un frate", "găsită deja, cu alt titlu" };

    [Theory]
    [MemberData(nameof(Doubts))]
    public void Two_findings_that_can_be_two_acts_stay_new_and_gone(string doubt)
    {
        var ws = NewCase();
        static Finding Same(string id, params string[] at) => Stick(id, at, file: @"C:\ProgramData\Kit\a.exe");
        var b = Same("F-0001", "rec 1");
        var (before, after) = doubt switch
        {
            "alt moment" => (new[] { b }, new[] { Stick("F-0001", ["rec 2"], file: b.File, from: 61, to: 70) }),
            "numai unul are oră" => ([b], [Stick("F-0001", ["rec 2"], file: b.File, timed: false)]),
            "alt utilizator" => ([b], [Stick("F-0001", ["rec 2"], file: b.File, user: "altul")]),
            "altă stație" => ([b], [Stick("F-0001", ["rec 2"], file: b.File, host: "LAB-WS03")]),
            "alt titlu" => ([b], [Stick("F-0001", ["rec 2"], "Suport de stocare amovibil DEMO0002: nu se poate compara cu registrul", file: b.File)]),
            "altă regulă" => ([b], [Stick("F-0001", ["rec 2"], rule: "MEDIA-REGISTERED", file: b.File)]),
            "alt fișier" => ([b], [Stick("F-0001", ["rec 2"], file: @"C:\ProgramData\Kit\b.exe")]),
            "două la fel înainte" => ([b, Same("F-0002", "rec 5")], [Same("F-0001", "rec 2")]),
            "două la fel după" => ([b], [Same("F-0001", "rec 2"), Same("F-0002", "rec 3")]),
            "găsită deja, cu alt titlu" => ([b], [Stick("F-0001", ["rec 1"], "Alt titlu", file: b.File), Same("F-0002", "rec 2")]),
            _ => (new[] { b, Same("F-0002", "rec 5") }, new[] { b, Same("F-0002", "rec 6") }),       // one of two is found again by its records: which act the other is cannot be known
        };
        var d = AnalysisRuns.Diff(M(ws, before), M(ws, after));
        int again = doubt.Contains("deja", StringComparison.Ordinal) ? 1 : 0;
        int retitled = doubt == "găsită deja, cu alt titlu" ? 1 : 0;       // its new title is the change; the other finding is new
        Assert.Equal((after.Length - again, before.Length - again, retitled, again - retitled), (d.Added.Count, d.Removed.Count, d.Changed.Count, d.Unchanged));
    }

    /// <summary>A run of an older version does not say which file the finding is about: unless the title says it, the two are not taken for one.</summary>
    [Theory]
    [InlineData("Program pornit din folderul unei aplicații", 0)]
    [InlineData("Program pornit din folderul unei aplicații: a.exe", 1)]
    public void Against_an_older_run_the_title_must_name_the_file(string title, int modified)
    {
        var ws = NewCase();
        var d = AnalysisRuns.Diff(Older(M(ws, Stick("F-0001", ["rec 1"], title, file: @"C:\ProgramData\Kit\a.exe"))), M(ws, Stick("F-0001", ["rec 2"], title, file: @"C:\ProgramData\Kit\a.exe")));
        Assert.Equal((1 - modified, 1 - modified, modified), (d.Added.Count, d.Removed.Count, d.Changed.Count));
        // two older runs: neither says it, so nothing tells whether it is one file
        d = AnalysisRuns.Diff(Older(M(ws, Stick("F-0001", ["rec 1"], title))), Older(M(ws, Stick("F-0001", ["rec 2"], title))));
        Assert.Equal((1, 1, 0), (d.Added.Count, d.Removed.Count, d.Changed.Count));
    }

    /// <summary>The file kept with the case says the numbers that the screen says.</summary>
    [Fact]
    public void The_comparison_kept_with_the_case_has_the_same_numbers()
    {
        var ws = NewCase();
        AnalysisRuns.Record(ws, M(ws, Stick("F-0001", ["rec 1"])));
        var (m, diff) = AnalysisRuns.Record(ws, M(ws, Stick("F-0001", ["rec 1", "rec 2"]), F("F-0002", "R2", Severity.Low)));
        using var kept = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(ws.Root, "Analysis", "Runs", m.RunId, AnalysisRuns.DiffName)));
        int Of(string name) => kept.RootElement.GetProperty(name).GetArrayLength();
        Assert.Equal((1, 0, 1, 0), (diff!.Added.Count, diff.Removed.Count, diff.Changed.Count, diff.Unchanged));
        Assert.Equal((1, 0, 1, 0), (Of("added"), Of("removed"), Of("changed"), kept.RootElement.GetProperty("unchanged").GetInt32()));
    }
}
