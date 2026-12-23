using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Network;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Persistence;

namespace LogAnalyzer.Dfir.Windows.Parsers;

/// <summary>The parsers used by the investigation pipeline. A parser not listed here is not used.</summary>
public static class WindowsParsers
{
    public static ParserRegistry Registry { get; } = new(
        [new EvtxParser(), new PrefetchParser(), new PcaLaunchParser(), new SrumNetworkParser(), new PcapngParser(), new SystemHiveExecutionParser(), new AmcacheParser(),
         new ScheduledTaskParser(), new UserHiveParser(), new SoftwareHiveParser(),
         new ServicesParser(), new BrowserHistoryParser(), new CapabilityHistoryParser(), new PhoneLinkParser(), new LnkParser(),
         new UsbDevicesParser(), new LogAnalyzer.Dfir.Devices.ScreensParser(), new JumpListParser(), new FirefoxHistoryParser(), new UsnJournalParser(), new MftParser(), new I30Parser(), new FirewallLogParser(),
         new ShellBagsParser(), new RecycleBinInfoParser(), new LogAnalyzer.Dfir.Devices.SetupApiLogParser(), new CustomJumpListParser(), new LogAnalyzer.Dfir.Memory.VolatilityJsonParser(), new LogAnalyzer.Dfir.Network.ZeekLogParser(), new DefenderDetectionHistoryParser(), new NotepadTabStateParser(), new LogAnalyzer.Dfir.RemoteTools.AnyDeskConnectionTraceParser(), new LogAnalyzer.Dfir.RemoteTools.AnyDeskTraceParser(), new LogAnalyzer.Dfir.RemoteTools.TeamViewerConnectionsParser(), new LogAnalyzer.Dfir.RemoteTools.TeamViewerLogfileParser(), new LogAnalyzer.Dfir.RemoteTools.RustDeskLogParser(), new WindowsSearchIndexParser(), new WindowsSearchGatherParser(), new LogAnalyzer.Dfir.Scripting.PowerShellTranscriptParser(), new LogAnalyzer.Dfir.Scripting.PsReadLineHistoryParser(), new LogAnalyzer.Dfir.Network.HostsFileParser(), new AuditPolicyCsvParser(), new LocalAccountsParser(), new BitLockerVolumesParser()]);
}
