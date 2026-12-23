using System.Collections.Frozen;

namespace LogAnalyzer.Dfir.Language;

/// <summary>
/// What a source of the timeline is, in the reader's words. The id („EventLog:Security”, „RunKey”, „Artifact:AnyDeskConnectionTrace”) stays in the case files, in the saved views and in the tooltips;
/// a page shows <see cref="Of"/>. Where <see cref="SourceNames"/> names the parser of that source, its name is used, so a source is called the same everywhere. Two sources never share a name.
/// Testers T10-17 and T11-29: „USN”, „MountPoints2”, „EventLog:Security” stood on the page of a case at „Simplu”.
/// </summary>
public static class TimelineSourceNames
{
    private const string Log = "EventLog:", Artifact = "Artifact:", Zeek = "Zeek:", Capture = "PCAP:", Memory = "Memory:";

    private static readonly FrozenDictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        // the parser reads this source and nothing else
        ["USN"] = SourceNames.Of("UsnJournalParser"), ["MFT"] = SourceNames.Of("MftParser"), ["I30"] = SourceNames.Of("I30Parser"), ["Prefetch"] = SourceNames.Of("PrefetchCollector"),
        ["Amcache"] = SourceNames.Of("AmcacheParser"), ["PCA"] = SourceNames.Of("PcaLaunchParser"), ["SRUM"] = SourceNames.Of("SrumNetworkParser"), ["USB"] = SourceNames.Of("UsbDevicesParser"),
        ["SRUM resurse"] = "procesorul și discul folosite de programe (SRUM)",
        ["SetupAPI"] = SourceNames.Of("SetupApiLogParser"), ["LNK"] = SourceNames.Of("LnkParser"), ["JumpList"] = SourceNames.Of("JumpListParser"), ["ShellBags"] = SourceNames.Of("ShellBagsParser"),
        ["RecycleBin"] = SourceNames.Of("RecycleBinInfoParser"), ["HostsFile"] = SourceNames.Of("HostsFileParser"), ["PsReadLineHistory"] = SourceNames.Of("PsReadLineHistoryParser"),
        ["PowerShellTranscript"] = SourceNames.Of("PowerShellTranscriptParser"), ["WindowsSearch"] = SourceNames.Of("WindowsSearchIndexParser"), ["WindowsSearchGather"] = SourceNames.Of("WindowsSearchGatherParser"),
        ["BitLocker"] = SourceNames.Of("BitLockerVolumesParser"), ["auditpol"] = SourceNames.Of("AuditPolicyCsvParser"), ["Conturi locale"] = SourceNames.Of("LocalAccountsParser"),
        ["Service"] = SourceNames.Of("ServicesParser"), ["ScheduledTask"] = SourceNames.Of("ScheduledTaskParser"), ["Firewall:pfirewall.log"] = SourceNames.Of("FirewallLogParser"),
        // one parser, several sources
        ["BAM"] = "programele rulate (BAM)", ["ShimCache"] = "programele văzute de Windows (ShimCache)",
        ["UserAssist"] = "programele pornite de utilizator (UserAssist)", ["FeatureUsage"] = "programele folosite de pe bara de activități", ["MUICache"] = "programele folosite de utilizator (MUICache)",
        ["RecentDocs"] = "documentele recente (RecentDocs)", ["OfficeMRU"] = "documentele recente din Office",
        ["OpenSaveMRU"] = "fișierele alese în „Deschide/Salvează”", ["LastVisitedMRU"] = "folderele alese în „Deschide/Salvează”", ["CIDSizeMRU"] = "programele cu ferestre „Deschide/Salvează”",
        ["BrowserVisit"] = "paginile vizitate în browser", ["BrowserDownload"] = "descărcările din browser",
        ["RunKey"] = "programele pornite automat (cheia Run)", ["Winlogon"] = "setările de intrare în Windows (Winlogon)", ["IFEO"] = "programele legate de pornirea altora (IFEO)",
        ["TaskCache"] = "activitățile planificate din registru (TaskCache)", ["SystemConfig"] = "setările de sistem din registru", ["DeletedRegistryKey"] = "cheile de registru șterse",
        [LogAnalyzer.Dfir.Analysis.WindowsHistoryReader.EventSource] = "instalările Windows notate în registru",
        ["MountedVolume"] = "volumele cunoscute de stație", [Devices.VolumeLabels.EventSource] = "etichetele volumelor văzute de Windows", ["MountPoints2"] = "volumele folosite de un cont (MountPoints2)", ["Ecrane"] = "ecranele legate la stație",
        [Analysis.UserActivityAnalysis.Searches] = "textele căutate în File Explorer (WordWheelQuery)",
        ["PCAP:flow"] = "conexiunile din captura de rețea", ["Cameră și microfon"] = "folosirea camerei și a microfonului", ["Locație și captură de ecran"] = "folosirea locației și a capturii de ecran", ["Legătura cu telefonul"] = "telefoanele legate prin Windows",
        ["Sysinternals"] = "uneltele Sysinternals ale unui cont",
        [RemoteTools.ConnectionsFromHere.EventSource] = "conexiunile pornite de pe stație spre alte calculatoare",
        [Log + "Security"] = "jurnalul Securitate", [Log + "System"] = "jurnalul Sistem", [Log + "Application"] = "jurnalul Aplicație", [Log + "Microsoft-Windows-Sysmon/Operational"] = "jurnalul Sysmon",
        [Log + "OAlerts"] = "jurnalul mesajelor Office",
        [Log + "Microsoft-Windows-Windows Defender/Operational"] = "jurnalul Microsoft Defender", [Log + "Microsoft-Windows-PowerShell/Operational"] = "jurnalul PowerShell",
    }.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);

    /// <summary>The name for the reader; an id that is not known is asked of <see cref="SourceNames"/>, which returns it unchanged when it does not know it either.</summary>
    public static string Of(string? id)
    {
        if (id is null) return "";
        if (Names.TryGetValue(id, out var name)) return name;
        string? Rest(string prefix) => id.Length > prefix.Length && id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? id[prefix.Length..] : null;
        if (Rest(Log) is { } channel) return $"jurnalul Windows „{(channel.StartsWith("Microsoft-Windows-", StringComparison.OrdinalIgnoreCase) ? channel["Microsoft-Windows-".Length..] : channel)}”";
        if (Rest(Artifact) is { } program) return SourceNames.Knows(program + "Parser") ? SourceNames.Of(program + "Parser") : id;
        if (Rest(Zeek) is { } zeek) return $"jurnalul Zeek „{zeek}”";
        if (Rest(Capture) is { } kind) return $"captura de rețea ({kind})";
        if (Rest(Memory) is { } plugin) return $"memoria ({plugin}, din Volatility)";
        return SourceNames.Of(id);
    }

    /// <summary><see cref="Of"/> as the beginning of a line or of a table cell; what has no name stays as it is written.</summary>
    public static string Title(string? id) => Of(id) is var name && name == id ? name : RoText.Capitalize(name);
}
