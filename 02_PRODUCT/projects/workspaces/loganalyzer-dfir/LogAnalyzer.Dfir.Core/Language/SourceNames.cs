using System.Collections.Frozen;

namespace LogAnalyzer.Dfir.Language;

/// <summary>
/// What a collector or a parser reads, in the reader's words. The ids (EventLogCollector, MftParser…) stay in the case files, where tools and older cases need them;
/// a page, a progress line or a report shows <see cref="Of"/>, and the parts for specialists <see cref="WithId"/>.
/// Customer run on Windows, 2026-12-22: the first page of the report listed „EventLogCollector, ArchivedLogsCollector, PrefetchCollector…” as missing sources.
/// </summary>
public static class SourceNames
{
    private static readonly FrozenDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // collectors
        ["LiveStateCollector"] = "starea de acum a stației (procese, conexiuni, servicii)",
        ["NtfsMetadata"] = "evidența fișierelor de pe disc ($MFT și jurnalul USN)",
        ["EventLogCollector"] = "jurnalele Windows",
        ["ArchivedLogsCollector"] = "jurnalele Windows arhivate și Windows.old",
        ["PrefetchCollector"] = "Prefetch (urmele ultimelor porniri de programe)",
        ["ExecutionArtifactsCollector"] = "urmele programelor rulate (hive-ul SYSTEM, Amcache și listele PCA din Windows 11)",
        ["SoftwareHiveCollector"] = "registrul programelor instalate (hive-ul SOFTWARE)",
        ["SoftwareSubkeyHivesCollector"] = "cheile din registrul programelor (SOFTWARE)",
        ["LocalSecurityStateCollector"] = "politica de audit și conturile locale",
        ["BitLockerCollector"] = "criptarea discurilor (BitLocker)",
        ["SrumCollector"] = "consumul de rețea pe programe (SRUM)",
        ["AirGapFactsCollector"] = "rețelele, adaptoarele și dispozitivele stației",
        ["FirewallLogCollector"] = "jurnalul firewall-ului (pfirewall.log)",
        ["RemoteToolLogs"] = "jurnalele programelor de acces de la distanță",
        ["UserHistoryCollector"] = "istoricul browserelor și al PowerShell, fișierul hosts",
        ["CapabilityHistoryCollector"] = "istoricul camerei, al microfonului și al locației",
        ["PhoneLinkCollector"] = "telefoanele legate prin „Legătura cu telefonul”",
        ["UserArtifactsCollector"] = "urmele de lucru ale utilizatorilor (foldere, fișiere, Coșul de reciclare)",
        ["UsnJournalCollector"] = "jurnalele USN ale suporturilor externe",
        ["SetupApiLogCollector"] = "jurnalul instalării dispozitivelor (setupapi)",
        ["RecentItemsCollector"] = "fișierele deschise recent (scurtături și Jump Lists)",
        ["DefenderDetectionHistoryCollector"] = "istoricul detecțiilor Microsoft Defender",
        ["WindowsSearchIndexCollector"] = "indexul Windows Search",
        // parsers
        ["MftParser"] = "evidența fișierelor ($MFT)",
        ["I30Parser"] = "indexurile folderelor ($I30)",
        ["UsnJournalParser"] = "jurnalul USN",
        ["EvtxParser"] = "jurnalele Windows (EVTX)",
        ["SystemHiveExecutionParser"] = "programele rulate (ShimCache și BAM)",
        ["ServicesParser"] = "serviciile și driverele",
        ["UsbDevicesParser"] = "dispozitivele USB din registru",
        ["ScreensParser"] = "ecranele din registru",
        ["CapabilityHistoryParser"] = "folosirile camerei, ale microfonului și ale locației (Windows 11)",
        ["PhoneLinkParser"] = "telefoanele legate prin „Legătura cu telefonul”",
        ["AmcacheParser"] = "Amcache (programele văzute de Windows)",
        ["SoftwareHiveParser"] = "registrul programelor instalate (SOFTWARE)",
        ["UserHiveParser"] = "registrul utilizatorului (NTUSER)",
        ["ShellBagsParser"] = "folderele deschise (ShellBags)",
        ["PrefetchParser"] = "Prefetch",
        ["PcaLaunchParser"] = "programele pornite din interfața Windows (PCA)",
        ["SrumNetworkParser"] = "consumul de rețea pe programe (SRUM)",
        ["AuditPolicyCsvParser"] = "politica de audit",
        ["LocalAccountsParser"] = "conturile locale",
        ["BitLockerVolumesParser"] = "criptarea discurilor (BitLocker)",
        ["HostsFileParser"] = "fișierul hosts",
        ["BrowserHistoryParser"] = "istoricul browserelor (Chrome, Edge, Brave)",
        ["FirefoxHistoryParser"] = "istoricul Firefox",
        ["PsReadLineHistoryParser"] = "istoricul comenzilor PowerShell",
        ["PowerShellTranscriptParser"] = "transcrierile PowerShell",
        ["SetupApiLogParser"] = "jurnalul instalării dispozitivelor (setupapi)",
        ["LnkParser"] = "scurtăturile (LNK)",
        ["JumpListParser"] = "Jump Lists (fișiere recente pe programe)",
        ["CustomJumpListParser"] = "Jump Lists fixate de utilizator",
        ["RecycleBinInfoParser"] = "Coșul de reciclare",
        ["ScheduledTaskParser"] = "activitățile planificate",
        ["FirewallLogParser"] = "jurnalul firewall-ului (pfirewall.log)",
        ["PcapngParser"] = "captura de rețea",
        ["ZeekLogParser"] = "jurnalele Zeek",
        ["DefenderDetectionHistoryParser"] = "istoricul detecțiilor Microsoft Defender",
        ["WindowsSearchGatherParser"] = "jurnalul indexării Windows Search",
        ["WindowsSearchIndexParser"] = "indexul Windows Search",
        ["NotepadTabStateParser"] = "filele nesalvate din Notepad",
        ["TeamViewerConnectionsParser"] = "conexiunile TeamViewer",
        ["TeamViewerLogfileParser"] = "jurnalul TeamViewer",
        ["AnyDeskTraceParser"] = "jurnalul AnyDesk",
        ["AnyDeskConnectionTraceParser"] = "conexiunile AnyDesk",
        ["RustDeskLogParser"] = "jurnalul RustDesk",
        ["VolatilityJsonParser"] = "rezultatele Volatility (memorie)",
        ["DemoSyntheticEventParser"] = "evenimente inventate pentru demonstrație · cititor de probă",
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>True when <paramref name="id"/> is the id of a known collector or parser.</summary>
    public static bool Knows(string? id) => id is not null && Names.ContainsKey(id);

    /// <summary>The name for the reader; an id that is not known (a case written by a newer version, an artifact name such as „$MFT”) is returned unchanged.</summary>
    public static string Of(string? id) => id is null ? "" : Names.TryGetValue(id, out var n) ? n : id;

    /// <summary><see cref="Of"/> as the beginning of a line or of a table cell.</summary>
    public static string Title(string? id) => Knows(id) ? RoText.Capitalize(Of(id)) : Of(id);

    /// <summary>For the parts written for specialists: the name and, in brackets, the id under which the case files keep it.</summary>
    public static string WithId(string? id) => Knows(id) ? $"{Title(id)} [{id}]" : Of(id);
}
