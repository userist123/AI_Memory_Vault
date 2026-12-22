using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Verification;
using Xunit;
using static LogAnalyzer.Dfir.Tests.VerificationLab;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The state a finding gets must match what its evidence shows: direct settings are proof, a disputed time is not a contradiction, views of one configuration are one source.</summary>
public sealed class VerificationTruthTests : IDisposable
{
    private readonly VerificationLab _lab = new();
    public void Dispose() => _lab.Dispose();

    private EvidenceRef Direct(string key, string sourceType, string locator, string quote)
    {
        if (!_lab.Ev.ContainsKey(key)) _lab.Evidence(key, sourceType);
        return _lab.Ref(key, locator) with { Quote = quote };
    }

    private FindingVerdict Only()
    {
        _lab.WriteAll();
        return Assert.Single(_lab.Verify().Findings);
    }

    [Theory]
    [InlineData("software_hive", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System\ConsentPromptBehaviorAdmin", "ConsentPromptBehaviorAdmin = 0")]
    [InlineData("system_hive", @"SYSTEM\ControlSet001\Services\RemoteRegistry\Start", "Start = 2")]
    [InlineData("system_hive", @"SYSTEM\ControlSet001\Control\Lsa\RunAsPPL", "RunAsPPL = lipsă")]
    [InlineData("software_subkey_hive", @"SOFTWARE\Microsoft\Windows Defender\Real-Time Protection\DisableRealtimeMonitoring", "DisableRealtimeMonitoring = 1")]
    [InlineData("software_subkey_absent", @"SOFTWARE\Policies\Microsoft\Windows\Installer\AlwaysInstallElevated", "AlwaysInstallElevated = lipsă")]
    [InlineData("winlogon_autologon_json", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon\AutoAdminLogon", "AutoAdminLogon = 1")]
    [InlineData("windows_version_json", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\CurrentBuild", "CurrentBuild = 19045")]
    [InlineData("bitlocker_volumes_json", "BitLocker[0]", "ProtectionStatus=0")]
    [InlineData("hosts_file", "line=3", "10.0.0.1 a.example")]
    public void A_setting_read_from_its_own_stored_copy_is_supported_by_one_source(string type, string locator, string quote)
    {
        var r = Direct("h", type, locator, quote);
        var f = _lab.Add("F-1", "CFG-X", SemanticType.Configuration, T0, T0, r);
        f.Provenance = new FindingProvenance("CFG-X", "1", "LogAnalyzer.Dfir.Analysis.ConfigurationAudit", "1", [], [], [], "1");
        var v = Only();
        Assert.True(v.Verdict == StandardState.Supported, v.Verdict + " " + v.Reason);
    }

    [Theory]
    [InlineData("file", "x", "q")]
    [InlineData("system_hive", @"SOFTWARE\Wrong\Hive", "Start = 2")]
    [InlineData("software_hive", @"SOFTWARE\A\B", "")]
    public void An_unknown_source_stays_unproven_with_a_plain_reason(string type, string locator, string quote)
    {
        _lab.Add("F-1", "CFG-X", SemanticType.Configuration, null, null, Direct("h", type, locator, quote));
        var v = Only();
        Assert.Equal(StandardState.Unproven, v.Verdict);
        Assert.DoesNotContain("IFEO", v.Reason);
        Assert.DoesNotContain("_hive", v.Reason);
        Assert.Contains("ar lămuri", v.Reason);
    }

    [Fact]
    public void A_replaced_hive_is_rejected()
    {
        var r = Direct("h", "software_hive", @"SOFTWARE\A\B", "B = 1");
        _lab.Add("F-1", "CFG-X", SemanticType.Configuration, T0, T0, r);
        _lab.WriteAll();
        _lab.Tamper("h");
        Assert.Equal(StandardState.Rejected, Assert.Single(_lab.Verify().Findings).Verdict);
    }

    private void Timestomp(string rule, params (string Source, string Semantics, DateTimeOffset Time)[] rows)
    {
        _lab.Evidence("mft", "file");
        var refs = new List<EvidenceRef>();
        for (int i = 0; i < rows.Length; i++)
        {
            _lab.Event(rows[i].Source, "mft", "r" + i, rows[i].Time, semantics: rows[i].Semantics);
            refs.Add(_lab.Ref("mft", "r" + i));
        }
        _lab.Add("F-1", rule, SemanticType.Observation, T0, T0.AddMinutes(1), [.. refs]);
    }

    [Fact]
    public void The_disputed_creation_time_of_a_timestomp_finding_is_not_a_contradiction()
    {
        Timestomp("NTFS-TIMESTOMP", ("MFT", "$STANDARD_INFORMATION creare", T0.AddYears(-10)), ("USN", "change journal record (operation closed)", T0.AddHours(1)));
        var v = Only();
        Assert.True(v.Verdict == StandardState.Supported || v.Verdict == StandardState.Verified, v.Verdict + " " + v.Reason);
    }

    [Fact]
    public void A_journal_operation_before_the_claimed_creation_is_still_contradicted()
    {
        Timestomp("NTFS-TIMESTOMP", ("MFT", "$STANDARD_INFORMATION creare", T0.AddYears(-10)), ("USN", "change journal record (operation closed)", T0.AddHours(-3)));
        Assert.Equal(StandardState.Contradicted, Only().Verdict);
    }

    [Fact]
    public void The_same_row_time_still_contradicts_a_rule_that_does_not_dispute_it()
    {
        Timestomp("X-RULE", ("MFT", "$STANDARD_INFORMATION creare", T0.AddYears(-10)));
        Assert.Equal(StandardState.Contradicted, Only().Verdict);
    }

    [Fact]
    public void A_reason_names_at_most_three_violations_and_counts_the_rest()
    {
        Timestomp("X-RULE", [.. Enumerable.Range(1, 20).Select(i => ("MFT", "recorded", T0.AddDays(-i)))]);
        var c = Check(Only(), CheckIds.Temporal);
        Assert.Contains("și încă 17", c.Reason);
        Assert.Equal(20, c.Details.Count);
    }

    [Fact]
    public void Two_views_of_one_configuration_are_one_source_a_log_entry_is_another()
    {
        _lab.Evidence("sys", "system_hive");
        _lab.Evidence("xml", "task_xml");
        _lab.Evidence("sec", "evtx");
        _lab.Event("TaskCache", "sys", "k", T0);
        _lab.Event("task_xml", "xml", "t", T0);
        _lab.Event("EventLog:Security", "sec", "e", T0, eventId: "4698");
        var f = _lab.Add("F-1", "PERSIST-TASK-CONFIG", SemanticType.Configuration, T0, T0, _lab.Ref("sys", "k"), _lab.Ref("xml", "t"));
        Assert.Equal(StandardState.Supported, Only().Verdict);
        f.SupportingEvidence.Add(_lab.Ref("sec", "e"));
        Assert.Equal(StandardState.Verified, Only().Verdict);
    }

    [Fact]
    public void Two_parsers_over_one_hive_are_one_source()
    {
        _lab.Evidence("sys", "system_hive");
        _lab.Event("BAM", "sys", "b", T0);
        _lab.Event("ShimCache", "sys", "s", T0);
        _lab.Add("F-1", "X", SemanticType.Observation, T0, T0, _lab.Ref("sys", "b"), _lab.Ref("sys", "s"));
        Assert.Equal(StandardState.Supported, Only().Verdict);
    }
}
