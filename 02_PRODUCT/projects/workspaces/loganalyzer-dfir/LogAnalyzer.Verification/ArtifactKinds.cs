using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Verification;

/// <summary>A supporting evidence reference resolved against the case: its evidence item, its timeline rows and the artifact kind it represents.</summary>
public sealed record ResolvedRef(EvidenceRef Ref, EvidenceItem? Item, IReadOnlyList<TimelineRow> Rows, string Family, string Kind, bool ResolvedFromRow)
{
    public bool IsResolved => Family != Unresolved;
    public const string Unresolved = "?";
}

/// <summary>
/// What kind of artifact a piece of evidence is, and which kinds a claim needs. Read from the timeline rows and the evidence index only;
/// no parser is called. "Family" is the artifact source (Prefetch, BAM, EventLog:Security…): two records of one family are not independent.
/// </summary>
public static class ArtifactKinds
{
    public const string SecurityLog = "EventLog:Security";

    public static ResolvedRef Resolve(EvidenceRef r, CaseFacts facts)
    {
        facts.Evidence.TryGetValue(r.EvidenceId, out var item);
        var rows = facts.RowsByRef.GetValueOrDefault((r.EvidenceId, r.Locator)) ?? [];
        if (rows.Count > 0)
        {
            var s = rows[0];
            var kind = s.Source.StartsWith("EventLog:", StringComparison.Ordinal) && s.EventId.Length > 0 ? $"{s.Source} {s.EventId}" : s.Source;
            return new ResolvedRef(r, item, rows, s.Source, kind, true);
        }
        if (item is null) return new ResolvedRef(r, null, [], ResolvedRef.Unresolved, ResolvedRef.Unresolved, false);
        var fallback = item.SourceType switch
        {
            "prefetch" => "Prefetch",
            "amcache" => "Amcache",
            "evtx" => "EventLog",
            "live_snapshot" => "Live:" + (r.Locator.IndexOf('[') is var i and > 0 ? r.Locator[..i] : "Snapshot"),
            "" => ResolvedRef.Unresolved,
            var other => other,
        };
        return new ResolvedRef(r, item, [], fallback, fallback, false);
    }

    /// <summary>An artifact that records that something ran. Amcache, ShimCache, LNK and Jump Lists are presence, not execution (AntiOverclaim).</summary>
    public static bool IsExecution(ResolvedRef r)
    {
        if (!r.IsResolved) return false;
        if (r.ResolvedFromRow)
        {
            var row = r.Rows[0];
            if (AntiOverclaim.SemanticForArtifact(row.Source) == SemanticType.Execution) return true;
            if (row.Source == SecurityLog && row.EventId == "4688") return true;
            if (row.Source.Contains("Sysmon", StringComparison.OrdinalIgnoreCase) && row.EventId == "1") return true;
            return false;
        }
        return r.Family is "Prefetch" or "Live:Processes";
    }

    /// <summary>An artifact that records a setting, or a log entry about one. A presence/execution artifact alone does not show configuration.</summary>
    public static bool IsConfiguration(ResolvedRef r)
    {
        if (!r.IsResolved) return false;
        if (r.Family.StartsWith("EventLog", StringComparison.Ordinal)) return true;
        return IsConfigurationView(r.Family) || IsDirectSetting(r);
    }

    /// <summary>A view of the station's configuration state (not a log entry, not a trace of execution).</summary>
    private static bool IsConfigurationView(string family) =>
        AntiOverclaim.SemanticForArtifact(family) == SemanticType.Configuration
        || family is "TaskCache" or "BitLocker" or "HostsFile" or "Live:Services" or "Live:Tasks" or "Live:Autoruns" or "Live:Startup" or "Live:WmiSubscriptions"
            or "task_xml" or "airgap_facts";

    /// <summary>
    /// A setting read directly from its own stored copy, with no timeline row: a hive value (the locator names that hive and the reference quotes what was read,
    /// also for an absent value: the hive was read completely or the audit produces no finding), a JSON saved at collection, or the other stored state snapshots.
    /// Any other source type stays unknown, so the claim stays unproven.
    /// </summary>
    public static bool IsDirectSetting(ResolvedRef r)
    {
        if (!r.IsResolved || r.ResolvedFromRow || r.Item is null) return false;
        var hive = r.Item.SourceType switch
        {
            "software_hive" or "software_subkey_hive" or "software_subkey_absent" or "winlogon_autologon_json" or "windows_version_json" => "SOFTWARE\\",
            "system_hive" => "SYSTEM\\",
            "bitlocker_volumes_json" or "local_accounts_json" or "auditpol_csv" or "hosts_file" or "task_xml" => "",
            _ => null,
        };
        if (hive is null) return false;
        return hive.Length == 0 || r.Ref.Locator.StartsWith(hive, StringComparison.OrdinalIgnoreCase) && r.Ref.Quote.Length > 0;
    }

    /// <summary>
    /// The independent sources behind the references. Two references are ONE source when they come from the same evidence item (two parsers over one hive or log),
    /// or when both are views of the configuration state (registry, task definition, TaskCache, live snapshot of the same settings). Returns the families of each source.
    /// </summary>
    public static List<List<string>> Sources(IEnumerable<ResolvedRef> refs) => Groups(refs).Select(g => g.Families).ToList();

    /// <summary><see cref="Sources"/>, each with the references that belong to it.</summary>
    internal static List<(List<string> Families, List<ResolvedRef> Refs)> Groups(IEnumerable<ResolvedRef> refs)
    {
        var groups = new List<(HashSet<string> Keys, List<string> Families, List<ResolvedRef> Refs)>();
        foreach (var r in refs.Where(x => x.IsResolved))
        {
            var keys = new HashSet<string>(StringComparer.Ordinal) { "E:" + r.Ref.EvidenceId, IsConfigurationView(r.Family) || IsDirectSetting(r) ? "configurație" : "F:" + r.Family };
            var families = new List<string> { r.Family };
            var members = new List<ResolvedRef> { r };
            foreach (var g in groups.Where(g => g.Keys.Overlaps(keys)).ToList())
            {
                keys.UnionWith(g.Keys);
                families.InsertRange(0, g.Families);
                members.InsertRange(0, g.Refs);
                groups.Remove(g);
            }
            groups.Add((keys, families.Distinct(StringComparer.Ordinal).ToList(), members));
        }
        return groups.Select(g => (g.Families, g.Refs)).ToList();
    }

    /// <summary>Kinds an execution claim can rest on, for the "missing" list.</summary>
    public static readonly string[] ExecutionKinds = ["Prefetch", "BAM", "UserAssist", "EventLog:Security 4688", "Sysmon 1 (EventLog:Microsoft-Windows-Sysmon/Operational)", "Live:Processes"];

    /// <summary>Reader-facing name of an evidence family ("Live:Services" → "instantaneu servicii", "EventLog:System" → "jurnalul Sistem").</summary>
    public static string FamilyLabel(string family) => family switch
    {
        "Live:Services" => "instantaneu servicii",
        "Live:Tasks" => "instantaneu activități planificate",
        "Live:Autoruns" => "instantaneu pornire automată",
        "task_xml" => "definiție activitate planificată (XML)",
        "AmcacheParser" => "Amcache",
        "software_hive" or "software_subkey_hive" or "software_subkey_absent" => "registrul SOFTWARE",
        "system_hive" => "registrul SYSTEM",
        "winlogon_autologon_json" or "windows_version_json" => "valorile din registru salvate la colectare",
        "bitlocker_volumes_json" or "BitLocker" => "starea BitLocker",
        "local_accounts_json" or "Conturi locale" => "conturile locale",
        "auditpol_csv" or "auditpol" => "politica de audit",
        "hosts_file" or "HostsFile" => "fișierul hosts",
        "airgap_facts" => "inventarul stației la colectare",
        "ScheduledTask" => "definiția activității planificate",
        "LNK" or "lnk" => "scurtătura LNK",
        "JumpList" or "jumplist_auto" or "jumplist_custom" => "lista Jump List",
        "BrowserDownload" or "BrowserVisit" or "chromium_history" or "firefox_places" => "istoricul browserului",
        "USB" => "registrul dispozitivelor USB",
        "MountedVolume" => "registrul MountedDevices",
        "Ecrane" => "registrul ecranelor",
        "Etichete de volum" => "registrul etichetelor de volum",
        "MountPoints2" => "registrul MountPoints2",
        "UserAssist" => "UserAssist",
        "FeatureUsage" => "FeatureUsage (bara de activități)",
        "RecentDocs" => "lista documentelor recente",
        "Căutări în Explorer" => "căutările din File Explorer",
        "OfficeMRU" => "lista de fișiere recente Office",
        "OpenSaveMRU" or "LastVisitedMRU" or "CIDSizeMRU" => "lista ferestrelor Deschide/Salvează",
        "ShellBags" => "ShellBags",
        "MUICache" => "MUICache",
        "RecycleBin" => "Coșul de reciclare",
        "ShimCache" => "ShimCache",
        "BAM" => "BAM",
        "PCA" => "PCA",
        "Cameră și microfon" => "Cameră și microfon",
        "Locație și captură de ecran" => "Locație și captură de ecran",
        "capability_access_db" => "istoricul camerei și al microfonului",
        "Legătura cu telefonul" or "phone_link_json" => "Legătura cu telefonul",
        "Sysinternals" => "registrul (Sysinternals)",
        "Conexiuni spre alte calculatoare" => "registrul conexiunilor spre alte calculatoare",
        "Prefetch" or "prefetch" => "Prefetch",
        "Amcache" or "amcache" => "Amcache",
        "SRUM" => "SRUM",
        "SRUM resurse" => "SRUM (procesor și disc)",
        "MFT" => "$MFT",
        "USN" => "jurnalul USN",
        "I30" => "indexul folderului ($I30)",
        "PsReadLineHistory" => "istoricul comenzilor PowerShell",
        "PowerShellTranscript" => "transcrierea PowerShell",
        "DeletedRegistryKey" => "o cheie ștearsă din registru",
        "ThreatTrackingStartTime" => "registrul (Defender)",
        "Artifact:AnyDeskConnectionTrace" or "Artifact:AnyDeskTrace" => "jurnalul AnyDesk",
        "Artifact:TeamViewerConnections" or "Artifact:TeamViewerLogfile" => "jurnalul TeamViewer",
        "Artifact:RustDeskLog" => "jurnalul RustDesk",
        "Artifact:DefenderDetectionHistory" => "istoricul detecțiilor Defender",
        "Artifact:NotepadTabState" => "filele Notepad",
        "EventLog" or "evtx" => "jurnalul de evenimente",
        "SetupAPI" or "setupapi_log" => "jurnalul instalării dispozitivelor",
        "Firewall" or "firewall_log" => "jurnalul firewall-ului",
        "WindowsSearch" or "WindowsSearchGather" => "indexul Windows Search",
        var f when f.StartsWith("PCAP", StringComparison.Ordinal) => "captura de rețea",
        var f when f.StartsWith("Zeek:", StringComparison.Ordinal) => "jurnalul Zeek",
        var f when f.StartsWith("Memory:", StringComparison.Ordinal) => "analiza memoriei",
        "Service" => "registrul (servicii)",
        "RunKey" => "registrul (pornire automată)",
        "Winlogon" => "registrul (Winlogon)",
        "IFEO" => "registrul (IFEO)",
        "SystemConfig" => "setări din registru",
        "Instalare Windows" => "registrul (instalarea Windows)",
        "TaskCache" => "registrul (activități planificate)",
        "Live:Startup" => "instantaneu foldere Startup",
        "Live:WmiSubscriptions" => "instantaneu abonamente WMI",
        "Live:Processes" => "instantaneu procese",
        var f when f.StartsWith("EventLog:", StringComparison.Ordinal) => "jurnalul " + (f[9..] switch { "System" => "Sistem", "Application" => "Aplicație", var n => n }),
        _ => "o sursă de alt tip",
    };

    /// <summary>Artifact kinds a claim of this type would expect to find in the case, and whether the case contains them. (label, present)</summary>
    public static IEnumerable<(string Label, bool Present)> Expected(SemanticType t, CaseFacts f)
    {
        bool Src(string source) => f.Timeline?.Any(r => r.Source == source) == true;
        bool Ev(string source, string id) => f.Timeline?.Any(r => r.Source == source && r.EventId == id) == true;
        bool Type(string type) => f.Evidence.Values.Any(e => e.SourceType.Equals(type, StringComparison.OrdinalIgnoreCase));
        bool Sysmon() => f.Timeline?.Any(r => r.Source.Contains("Sysmon", StringComparison.OrdinalIgnoreCase) && r.EventId == "1") == true;
        switch (t)
        {
            case SemanticType.Execution:
            case SemanticType.Presence:
            case SemanticType.Configuration:
                yield return ("Prefetch", Src("Prefetch") || Type("prefetch"));
                yield return ("BAM", Src("BAM"));
                yield return ("EventLog:Security 4688", Ev(SecurityLog, "4688"));
                yield return ("Sysmon 1", Sysmon());
                break;
        }
    }
}
