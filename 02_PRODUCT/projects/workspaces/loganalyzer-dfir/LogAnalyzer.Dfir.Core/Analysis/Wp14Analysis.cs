using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Registers;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>What the WP14a step of a run produced: the findings, the SHA-256 of the register copies in the case, and the report line.</summary>
public sealed record Wp14Result(List<Finding> Findings, string MediaSha256, string UsersSha256, string Line);

/// <summary>
/// The WP14a step of an investigation run: takes the registers (the ones given, or the ones installed on this machine), copies those that are defined into
/// the case with their SHA-256 in custody, runs the media / air-gap rules and says, for each register, whether it was defined. An unreadable register file is
/// reported (audit <c>register.issue</c>) and treated as not defined - never as a clean result.
/// </summary>
public static class Wp14Analysis
{
    public static Wp14Result Run(CaseWorkspace ws, IReadOnlyList<TimelineEvent> timeline, Func<string> nextId, MediaRegister? media, UsersRegister? users, ProcedureProfile? profile,
        string systemZone, Wp14Data? data = null, string? mediaPath = null, string? usersPath = null, AirGapFacts? facts = null, TransferRegister? transfers = null, string srumLeftOut = "")
    {
        transfers = Resolve(ws, transfers, null);
        media = Resolve(ws, media, mediaPath);
        users = Resolve(ws, users, usersPath);
        var mediaSha = media is { IsDefined: true } ? RegisterSnapshot.WriteTo(ws, media) : RegisterSnapshot.WriteTo(ws, new MediaRegister());
        var usersSha = users is { IsDefined: true } ? RegisterSnapshot.WriteTo(ws, users) : RegisterSnapshot.WriteTo(ws, new UsersRegister());
        var evidence = ws.LoadEvidence();
        var findings = Wp14Rules.Run(timeline, nextId, new Wp14Input { Scope = ws.Info.Scope, Media = media, Users = users, Transfers = transfers, StationZone = DeclaredZone(ws.Info.Timezone), Profile = profile, SystemZone = systemZone, Data = data, Facts = facts,
                                                               EvidenceOrigins = EvidenceOrigin.Map(evidence), Windows = WindowsHistory.From(timeline, evidence).Last, CollectedSources = CollectedSources(evidence), SrumLeftOut = srumLeftOut });
        string Part(string title, IRegisterData? r, string sha) => $"{title}: " + (r is { IsDefined: true } ? $"definit ({LogAnalyzer.Dfir.Language.RoText.Count(r.Cells().Count, "rând", "rânduri")}; copie în caz Analysis/{r.Kind}_register.json, SHA-256 {sha})" : "nedefinit (nu există rânduri; observațiile nu se compară cu un registru)");
        var zone = systemZone.Length > 0 ? $" Zona sistemului declarată: {systemZone}." : " Zona sistemului nu este declarată.";
        // the transfer register is copied into the case only when it has rows (the classified-exit findings cite its entries)
        var transfersPart = transfers is { IsDefined: true } ? "; " + Part("Registru transferuri", transfers, RegisterSnapshot.WriteTo(ws, transfers)) : "; Registru transferuri: nedefinit (nicio ieșire a unui fișier clasificat nu poate fi arătată ca aprobată)";
        return new Wp14Result(findings, mediaSha, usersSha, Part("Registru medii", media, mediaSha) + "; " + Part("Registru utilizatori", users, usersSha) + transfersPart + "." + zone);
    }

    /// <summary>The station's time zone as declared in the case; null when not declared or unknown on this machine (then register times are not compared).</summary>
    internal static TimeZoneInfo? DeclaredZone(string id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id.Trim()); }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { return null; }
    }

    /// <summary>The source names the rules compare with: every event-log channel, SRUM, the firewall log and the station facts present in the case.</summary>
    public static IReadOnlyCollection<string> CollectedSources(IEnumerable<EvidenceItem> evidence)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in evidence)
        {
            if (e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase)) set.Add(e.Source);
            if (e.SourceType.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase)) set.Add(e.SourceType);
            if (e.SourceType == "srum") set.Add("SRUM");
            if (e.SourceType == LogAnalyzer.Dfir.Network.FirewallLogParser.SourceTypeName) set.Add(LogAnalyzer.Dfir.Network.FirewallLogParser.SourceName);
            if (e.SourceType == AirGapFacts.SourceType) set.Add("AirGapFacts");
        }
        return set;
    }

    private static T? Resolve<T>(CaseWorkspace ws, T? given, string? path) where T : class, IRegisterData, new()
    {
        if (given is not null) return given;
        var loaded = RegisterStore.Load<T>(path);
        foreach (var i in loaded.Issues.Where(i => i.IsError)) ws.Audit("register.issue", i.ToString());
        return loaded.Register;
    }
}
