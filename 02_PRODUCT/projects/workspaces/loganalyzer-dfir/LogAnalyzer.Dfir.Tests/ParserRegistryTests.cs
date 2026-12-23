using System.Text;
using System.Text.Json;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Network;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>P2: parser registry with descriptors, content-based selection and no silently skipped evidence.</summary>
public sealed class ParserRegistryTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_registry_" + Guid.NewGuid().ToString("N"));

    public ParserRegistryTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private static EvidenceItem Item(string type, string stored = "x.bin") =>
        new() { EvidenceId = "EV-1", CaseId = "C", Source = "s", SourceType = type, StoredPath = stored };

    [Fact]
    public void Every_registered_parser_describes_itself_completely()
    {
        var all = WindowsParsers.Registry.Descriptors;
        Assert.Equal(44, all.Count);   // + ScreensParser (screens of the SYSTEM hive), CapabilityHistoryParser (camera and microphone history of Windows 11) and PhoneLinkParser (linked phones), 2026-12-23; + PcaLaunchParser (Windows 11 program lists, 2026-12-22); + BitLockerVolumesParser (planner #14 E8, 2026-11-21); + AuditPolicyCsvParser and LocalAccountsParser (planner #12 B3, 2026-11-20); + PowerShellTranscriptParser (PowerShell_transcript*.txt, transcripts task 2026-11-18); + RustDeskLogParser (RustDesk rustdesk_r*.log, remote-tool task 2026-11-16); + I30Parser (NTFS $I30 INDX, ntfs-i30 task 2026-11-13); + MftParser (NTFS $MFT, ntfs-mft task 2026-11-13); + FirewallLogParser (pfirewall.log, owner directive 2026-10-16); + ShellBagsParser and RecycleBinInfoParser (E7); + SetupApiLogParser (research P2.3); + CustomJumpListParser (P3.1); + VolatilityJsonParser (master plan 6.6); + ZeekLogParser (master plan 6.5); + DefenderDetectionHistoryParser (research gaps 2026-11-09, point 3); + NotepadTabStateParser (research gaps 2026-11-09, point 6); + WindowsSearchIndexParser (research gaps 2026-11-09, point 7); + WindowsSearchGatherParser (Windows-gather.db, same research point); + AnyDeskConnectionTraceParser, AnyDeskTraceParser, TeamViewerConnectionsParser (research gaps 2026-11-09, section C.4: session logs of remote tools); + TeamViewerLogfileParser (TeamViewer<NN>_Logfile.log, incoming sessions)
        Assert.Equal(all.Count, all.Select(d => d.ParserId).Distinct().Count());
        Assert.All(all, d =>
        {
            Assert.False(string.IsNullOrWhiteSpace(d.ParserId));
            Assert.False(string.IsNullOrWhiteSpace(d.Version));
            Assert.False(string.IsNullOrWhiteSpace(d.Artifact));
            Assert.False(string.IsNullOrWhiteSpace(d.SupportedOs));
            Assert.NotEmpty(d.Fingerprints);
            Assert.NotEmpty(d.FormatVersions);
            Assert.NotEmpty(d.Limitations);
            Assert.False(string.IsNullOrWhiteSpace(d.Validation));
        });
        // Maturity is what the tests actually show, not what the parser claims.
        Assert.Equal(ParserMaturity.Validated, all.Single(d => d.ParserId == "EvtxParser").Status);
        Assert.Equal(ParserMaturity.Validated, all.Single(d => d.ParserId == "SystemHiveExecutionParser").Status);
        Assert.DoesNotContain(all, d => d.Status == ParserMaturity.Experimental);
        Assert.Equal(ParserMaturity.Tested, all.Single(d => d.ParserId == "JumpListParser").Status);   // no independent reference yet
    }

    [Fact]
    public void Registry_refuses_duplicate_parser_ids()
    {
        Assert.Throws<ArgumentException>(() => new ParserRegistry([new EvtxParser(), new EvtxParser()]));
    }

    [Theory]
    [InlineData("EventLog:Security", "Security.evtx", "EvtxParser")]
    [InlineData("evtx", "a.evtx", "EvtxParser")]
    [InlineData("prefetch", "SETUP.EXE-1.pf", "PrefetchParser")]
    [InlineData("srum", "SRUDB.dat", "SrumNetworkParser")]
    [InlineData("pcapng", "c.pcapng", "PcapngParser")]
    [InlineData("system_hive", "SYSTEM", "SystemHiveExecutionParser")]
    [InlineData("amcache", "Amcache.hve", "AmcacheParser")]
    [InlineData("task_xml", "orchestratormaintain", "ScheduledTaskParser")]
    [InlineData("ntuser_hive", "NTUSER_user.hiv", "UserHiveParser")]
    [InlineData("software_hive", "SOFTWARE.hiv", "SoftwareHiveParser")]
    [InlineData("system_hive", "SYSTEM", "ServicesParser")]
    [InlineData("system_hive", "SYSTEM", "UsbDevicesParser")]
    [InlineData("system_hive", "SYSTEM", "ScreensParser")]
    [InlineData("chromium_history", "History", "BrowserHistoryParser")]
    [InlineData("lnk", "SETUP.EXE.lnk", "LnkParser")]
    public void Candidates_follow_the_declared_type(string type, string stored, string expected)
    {
        Assert.Contains(WindowsParsers.Registry.Candidates(Item(type, stored)), c => c.Descriptor.ParserId == expected);
    }

    [Fact]
    public void Unknown_type_has_no_candidate()
    {
        Assert.Empty(WindowsParsers.Registry.Candidates(Item("live_snapshot", "live.json")));
        Assert.Empty(WindowsParsers.Registry.Candidates(Item("amcache_log", "Amcache.hve.LOG1")));
    }

    [Fact]
    public void Parser_preflight_rejects_content_it_does_not_read()
    {
        var f = Path.Combine(_dir, "c.pcapng");
        File.WriteAllBytes(f, Encoding.Latin1.GetBytes("ElfFile\0").Concat(new byte[100]).ToArray());
        var pre = new PcapngParser().Preflight(Item("pcapng", f), f);
        Assert.Equal(PreflightStatus.FormatMismatch, pre.Status);
        Assert.Equal("evtx", pre.Fingerprint);
    }

    [Fact]
    public void Pipeline_records_parser_status_writes_inventory_and_reports_unparsed_evidence()
    {
        var hive = Path.Combine(_dir, "SYSTEM");
        using (var fs = new FileStream(hive, FileMode.Create, FileAccess.ReadWrite))
        using (var h = DiscUtils.Registry.RegistryHive.Create(fs))
            h.Root.CreateSubKey("Select").SetValue("Current", 1, DiscUtils.Registry.RegistryValueType.Dword);
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "registry", TestScopes.Valid());
        var ev = Assert.Single(InvestigationPipeline.Import(ws, [hive]));
        var extra = Path.Combine(ws.RawDir("Other"), "notes.txt");
        File.WriteAllText(extra, "free text");
        var other = ws.RegisterStored(extra, extra, "Other", "operator_notes", TemporalType.Unknown, "test", "1");

        var r = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);

        // One SYSTEM hive feeds two parsers, each with its own result.
        Assert.Equal(["ScreensParser", "ServicesParser", "SystemHiveExecutionParser", "UsbDevicesParser"], r.Parsing.Where(p => p.EvidenceId == ev.EvidenceId).Select(p => p.Parser).Order().ToArray());
        Assert.All(r.Parsing.Where(p => p.EvidenceId == ev.EvidenceId), p => Assert.Equal(p.Parser == "ScreensParser" ? "TESTED" : "VALIDATED", p.ParserStatus));   // screens: synthetic hives only
        var skipped = Assert.Single(r.Parsing, p => p.EvidenceId == other.EvidenceId);
        Assert.Equal(EvidenceStatus.SkippedByDesign, skipped.Status);
        Assert.Contains("operator_notes", skipped.Error);

        var inventory = JsonDocument.Parse(File.ReadAllText(Path.Combine(ws.Root, "Analysis", "parsers.json"))).RootElement;
        Assert.Equal(44, inventory.GetArrayLength());   // + ScreensParser, CapabilityHistoryParser, PhoneLinkParser; + PcaLaunchParser; + BitLockerVolumesParser (planner #14 E8); + AuditPolicyCsvParser, LocalAccountsParser, + PowerShellTranscriptParser, RustDeskLogParser, I30Parser, MftParser, FirewallLogParser, ShellBagsParser, RecycleBinInfoParser, SetupApiLogParser, CustomJumpListParser, VolatilityJsonParser, ZeekLogParser, DefenderDetectionHistoryParser, NotepadTabStateParser, WindowsSearchIndexParser, WindowsSearchGatherParser, AnyDeskConnectionTraceParser, AnyDeskTraceParser, TeamViewerConnectionsParser, TeamViewerLogfileParser
        Assert.Contains(inventory.EnumerateArray(), d => d.GetProperty("ParserId").GetString() == "AmcacheParser");
    }
}
