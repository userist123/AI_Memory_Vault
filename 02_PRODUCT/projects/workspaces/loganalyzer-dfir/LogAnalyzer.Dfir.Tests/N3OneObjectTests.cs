using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Verification;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// „Coroborată” only when independent sources show the same fact about one object (review 2026-12-22, H2). The scenarios go the way of the pipeline:
/// timeline rows → the rules → provenance and contract → the files of the case → the verifier.
/// </summary>
[Collection("MediaRegisterFeature")]
public sealed class N3OneObjectTests : IDisposable
{
    private readonly VerificationLab _lab = new();
    public void Dispose() => _lab.Dispose();

    private const string PowerShellLog = "Microsoft-Windows-PowerShell/Operational", DefenderLog = "Microsoft-Windows-Windows Defender/Operational";

    /// <summary>The row, as if a parser had read it from the evidence of its own source.</summary>
    private TimelineEvent From(string evidence, TimelineEvent e, string path = "")
    {
        if (!_lab.Ev.ContainsKey(evidence)) _lab.Evidence(evidence, e.Source.StartsWith("EventLog:", StringComparison.Ordinal) ? "evtx" : e.Source == "Prefetch" ? "prefetch" : "system_hive");
        var row = new TimelineEvent
        {
            Time = e.Time, Source = e.Source, EventId = e.EventId, Provider = e.Provider, EvidenceId = _lab.Ev[evidence].EvidenceId, Locator = e.Locator, Summary = e.Summary, User = e.User,
            Process = e.Process, Path = path.Length > 0 ? path : e.Path, Service = e.Service, Fields = e.Fields,
        };
        _lab.Events.Add(row);
        return row;
    }

    private (Finding Finding, FindingVerdict Verdict) Judge(string rule, Func<IReadOnlyList<TimelineEvent>, IEnumerable<Finding>>? rules = null)
    {
        var found = (rules ?? (e => Correlation.Run(e)))(_lab.Events);
        var (kept, rejected) = ProvenanceBinder.BindFindings(found, _lab.Ev.Values.ToDictionary(e => e.EvidenceId, StringComparer.Ordinal), _lab.Events);
        Assert.Empty(rejected);
        _lab.Findings.AddRange(FindingContract.Enrich(kept));
        _lab.WriteAll();
        var f = Assert.Single(_lab.Findings, x => x.RuleId == rule);
        return (f, _lab.Verify().Findings.Single(v => v.FindingId == f.FindingId));
    }

    private static void Supported(FindingVerdict v, string why)
    {
        Assert.True(v.Verdict == StandardState.Supported, v.Verdict + " " + v.Reason);
        Assert.Contains(why, v.Reason);
        Assert.DoesNotContain("o singură sursă", v.Reason);   // there are two: they do not show one fact (L1)
    }

    // ---- the two proofs of the review ----

    [Fact]
    public void Two_logs_emptied_by_two_accounts_a_day_apart_do_not_confirm_each_other()
    {
        From("sec", Sec(1102, 0, ("SubjectUserName", "ana"), ("SubjectDomainName", "LAB")));
        From("sys", Sys(104, 23 * 60, "Microsoft-Windows-Eventlog", ("SubjectUserName", "dan"), ("SubjectDomainName", "LAB"), ("Channel", "Application")));
        var (f, v) = Judge("LOG-TAMPER");
        Assert.Equal(2, f.SupportingEvidence.Count);
        Supported(v, "constatarea adună ștergerile de jurnale");
    }

    [Fact]
    public void Three_ways_to_weaken_the_protection_do_not_confirm_each_other()
    {
        From("def", Ev(DefenderLog, 5007, 0, "Microsoft-Windows-Windows Defender", ("New Value", @"HKLM\SOFTWARE\Microsoft\Windows Defender\Exclusions\Paths\C:\Temp = 0x0")));
        From("sec", Sec(4688, 5, ("NewProcessName", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"), ("CommandLine", @"powershell Add-MpPreference -ExclusionPath C:\Tools"), ("SubjectUserName", "ana")));
        From("ps", Ev(PowerShellLog, 4104, 24 * 60, "Microsoft-Windows-PowerShell", ("ScriptBlockText", "Set-MpPreference -DisableRealtimeMonitoring $true"), ("ScriptBlockId", "a"), ("MessageNumber", "1"), ("MessageTotal", "1")));
        var (f, v) = Judge("DEF-TAMPER");
        Assert.Equal(3, f.SupportingEvidence.Count);
        Supported(v, "constatarea adună opririle protecției Microsoft Defender");
    }

    // ---- one object by the rule's own key ----

    [Fact]
    public void The_same_service_in_the_log_and_in_the_registry_stays_corroborated()
    {
        const string image = @"C:\ProgramData\App\upd.exe";
        From("sys", Sys(7045, 0, "Service Control Manager", ("ServiceName", "Upd"), ("ImagePath", image), ("StartType", "auto start"), ("AccountName", "LocalSystem")));
        From("hive", new TimelineEvent
        {
            Time = Timestamp.FromUtc(T0, "", "test"), Source = "Service", EvidenceId = "x", Locator = @"SYSTEM\Upd", Summary = "t", Service = "Upd", Path = image, User = "LocalSystem",
            Fields = new Dictionary<string, string> { ["ImagePath"] = image, ["ServiceDll"] = "", ["StartMode"] = "Auto" },
        });
        var (f, v) = Judge("PERSIST-SERVICE-USERPATH");
        Assert.Equal(2, f.SupportingEvidence.Count);
        Assert.True(v.Verdict == StandardState.Verified, v.Verdict + " " + v.Reason);
    }

    [Fact]
    public void The_same_serial_in_the_registry_and_in_the_log_stays_corroborated()
    {
        From("hive", W14.Usb("AA001", 0));
        From("log", Ev("Microsoft-Windows-Partition/Diagnostic", 1006, 1, "Microsoft-Windows-Partition", ("Capacity", "32000000000"), ("BusType", "7"), ("Manufacturer", "Kingston"), ("Model", "DT"), ("SerialNumber", "AA001")));
        var (f, v) = Judge("MEDIA-UNKNOWN", e => W14.Go(e));
        Assert.Equal(2, f.SupportingEvidence.Count);
        Assert.True(v.Verdict == StandardState.Verified, v.Verdict + " " + v.Reason);
    }

    [Fact]
    public void A_medium_without_a_serial_is_not_known_to_be_one_object()
    {
        var f = One(W14.Go([W14.Usb("", 0)]), "MEDIA-UNKNOWN");
        Assert.StartsWith("mediu fără serie", f.AirGap!.ObjectName);
        Assert.Null(RuleContracts.OneObjectKey(f));
    }

    // ---- every other rule: the whole path, never the last segment ----

    [Theory]
    [InlineData(@"C:\Users\ana\AppData\Local\x.exe", @"\VOLUME{01d9a0b1c2d3e4f5-1a2b3c4d}\USERS\ANA\APPDATA\LOCAL\X.EXE", StandardState.Verified, "2 surse independente")]
    [InlineData(@"C:\Users\ana\x.exe", @"\??\C:\Users\ana\x.exe", StandardState.Verified, "2 surse independente")]
    [InlineData(@"C:\Windows\System32\svchost.exe", @"C:\Users\ana\AppData\Roaming\svchost.exe", StandardState.Supported, "căi diferite")]
    [InlineData(@"C:\Tools\x.exe", @"E:\Tools\x.exe", StandardState.Supported, "căi diferite")]             // the program on the disk and the one on the stick
    [InlineData(@"C:\Users\ana\x.exe", "", StandardState.Supported, "nu toate probele citate scriu calea completă")]
    [InlineData(@"C:\Users\ana\x.exe", "x.exe", StandardState.Supported, "nu toate probele citate scriu calea completă")]
    [InlineData("", "", StandardState.Supported, "nicio probă citată nu scrie calea completă")]
    public void Two_sources_are_one_object_only_by_the_whole_path(string first, string second, StandardState expected, string says)
    {
        _lab.Evidence("sec", "evtx"); _lab.Evidence("pf", "prefetch");
        _lab.Event("EventLog:Security", "sec", "a", VerificationLab.T0, eventId: "4688", path: first);
        _lab.Event("Prefetch", "pf", "b", VerificationLab.T0, path: second);
        _lab.Add("F-1", "X-RULE", SemanticType.Execution, VerificationLab.T0, VerificationLab.T0, _lab.Ref("sec", "a"), _lab.Ref("pf", "b"));
        _lab.WriteAll();
        var v = Assert.Single(_lab.Verify().Findings);
        Assert.True(v.Verdict == expected, v.Verdict + " " + v.Reason);
        Assert.Contains(says, v.Reason);
    }

    [Fact]
    public void A_file_that_was_there_does_not_confirm_that_it_ran()
    {
        _lab.Evidence("pf", "prefetch"); _lab.Evidence("am", "amcache");
        _lab.Event("Prefetch", "pf", "a", VerificationLab.T0, path: @"C:\Tools\x.exe");
        _lab.Event("Amcache", "am", "b", VerificationLab.T0, path: @"C:\Tools\x.exe");
        _lab.Add("F-1", "X-RULE", SemanticType.Execution, VerificationLab.T0, VerificationLab.T0, _lab.Ref("pf", "a"), _lab.Ref("am", "b"));
        _lab.WriteAll();
        var v = Assert.Single(_lab.Verify().Findings);
        Assert.True(v.Verdict == StandardState.Supported, v.Verdict + " " + v.Reason);
        Assert.Contains("o singură sursă arată că programul a rulat (Prefetch)", v.Reason);
    }

    // ---- the marks ----

    [Fact]
    public void Every_marked_rule_is_a_rule_of_the_catalogue_and_says_in_romanian_what_it_gathers()
    {
        var known = RuleContracts.All.Select(r => r.RuleId).ToHashSet(StringComparer.Ordinal);
        Assert.All(RuleContracts.SeveralActs, m =>
        {
            Assert.Contains(m.Key, known);
            Assert.True(char.IsLower(m.Value[0]) && !m.Value.EndsWith('.') && !m.Value.Contains('ţ') && !m.Value.Contains('ş'), m.Value);
            Assert.Null(RuleContracts.OneObjectKey(new Finding { FindingId = "F", RuleId = m.Key, Title = "t", Description = "d" }));   // a rule is a list or has a key, never both
        });
        foreach (var keyed in new[] { "PERSIST-SERVICE-USERPATH", "PERSIST-SERVICE-CONFIG", "LIVE-SERVICE-USERPATH", "PERSIST-TASK", "PERSIST-TASK-CONFIG", "LIVE-TASK-USERPATH", "MEDIA-HISTORY" })
        {
            Assert.Contains(keyed, known);
            Assert.NotNull(RuleContracts.OneObjectKey(new Finding { FindingId = "F", RuleId = keyed, Title = "t", Description = "d" }));
        }
    }

    // ---- L5: two accounts of one name ----

    private static Finding Tool(params TimelineEvent[] events) => One(Run(events), "REMOTE-TOOL-EXECUTED");
    private static TimelineEvent Start(double minute, string domain, string user) =>
        Sec(4688, minute, ("NewProcessName", @"C:\Users\x\Desktop\AnyDesk.exe"), ("SubjectUserName", user), ("SubjectDomainName", domain));

    private static TimelineEvent Owner(double minute, string user) => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = "BAM", EvidenceId = "EV-2", Locator = "bam=" + minute, Summary = "t", User = user, Process = "AnyDesk.exe", Path = @"C:\Users\x\Desktop\AnyDesk.exe",
    };

    [Fact]
    public void Two_accounts_with_one_name_in_two_domains_are_both_named()
    {
        var f = Tool(Start(1, "PC01", "Administrator"), Start(2, "CORP", "Administrator"), Owner(3, "Administrator"));
        Assert.Equal(@"PC01\Administrator, CORP\Administrator", f.User);
        Assert.Contains(@"din conturile „PC01\Administrator” și „CORP\Administrator”", f.PlainWhat);
    }

    [Fact]
    public void One_account_written_in_three_ways_is_one_account()
    {
        Assert.Equal(@"LAB\ana", Tool(Start(1, "LAB", "ana"), Start(2, "lab.local", "ana"), Owner(3, "Ana")).User);
        var two = Tool(Start(1, "LAB", "ana"), Start(2, "LAB", "bogdan"));
        Assert.Contains("din conturile „ana” și „bogdan”", two.PlainWhat);   // the short names, when they tell the two apart
    }
}
