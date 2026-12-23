using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// A command given, or a task made, while a remote session was accepted may be the act of the person at the other end: the record names the account, not who was at the keyboard. The finding
/// says so, with the hour of the session and the number of the finding about it (tester P3-3: nowhere in the report was it said).
/// </summary>
internal static class RemoteSessionLimit
{
    /// <summary>A session whose end is not recorded is taken as possibly open for this long.</summary>
    internal static readonly TimeSpan Reach = TimeSpan.FromHours(12);
    private const string RemoteDesktop = "Remote Desktop";
    private const string Said = "era acceptată o sesiune de la distanță, prin ";

    /// <param name="End">Null when the case does not show the end.</param>
    /// <param name="Account">The local account of the session, when its record names one.</param>
    internal sealed record Session(string Tool, DateTimeOffset At, DateTimeOffset? End, string Host, string Account);

    /// <summary>The accepted incoming sessions: from the own logs of the remote access tools, and the Remote Desktop logons (Security 4624, type 10).</summary>
    internal static List<Session> Of(IReadOnlyList<TimelineEvent> events)
    {
        var found = AcceptedToolSessions(events).Select(s => new Session(s.Tool, s.At, null, s.Host, s.Account)).ToList();
        var logons = events.Where(e => Ev(e, "Security", 4624) && F(e, "LogonType") == "10" && T(e) is not null && !PlainPhrases.IsStationAccount(F(e, "TargetUserName"), e.Host, F(e, "TargetUserSid"))).ToList();
        if (logons.Count == 0) return found;
        var ends = events.Where(e => Ev(e, "Security", 4634, 4647) && T(e) is not null).ToLookup(e => (e.Host.ToLowerInvariant(), F(e, "TargetLogonId", "LogonId").ToLowerInvariant()));
        found.AddRange(logons.Select(e => new Session(RemoteDesktop, T(e)!.Value,
            F(e, "TargetLogonId", "LogonId") is { Length: > 0 } id ? ends[(e.Host.ToLowerInvariant(), id.ToLowerInvariant())].Select(T).Where(t => t >= T(e)).Min() : null, e.Host, F(e, "TargetUserName"))));
        return found;
    }

    /// <summary>Writes the limit on a finding about a command or a task, when the nearest session before it may still have been open and is not of another account or another computer.</summary>
    internal static void Say(Finding f, IReadOnlyList<Session> sessions)
    {
        if ((f.FirstSeenUtc ?? f.LastSeenUtc) is not { } at) return;
        string Name(string account) => PlainPhrases.ShortAccount(account);
        var open = sessions.Where(s => s.At <= at && at - s.At <= Reach && (s.End is null || s.End >= at)
            && (s.Host.Length == 0 || f.Host.Length == 0 || s.Host.Equals(f.Host, StringComparison.OrdinalIgnoreCase))
            && (s.Account.Length == 0 || f.User.Length == 0 || Name(s.Account).Equals(Name(f.User), StringComparison.OrdinalIgnoreCase))).MaxBy(s => s.At);
        if (open is null) return;
        var from = CaseClock.Local(open.At).Date == CaseClock.Local(at).Date ? $"De la {CaseClock.Local(open.At):HH:mm}" : $"Din {CaseClock.At(open.At)}";
        f.Limitations = [.. f.Limitations, $"{from} {Said}{open.Tool}: " + (f.RuleId == "PERSIST-TASK" ? "activitatea putea să o creeze și cel conectat." : "comanda putea să o dea și cel conectat.")];
    }

    internal static bool IsSaid(Finding f) => f.Limitations.Any(l => l.Contains(Said, StringComparison.Ordinal));

    /// <summary>The findings about a command given by somebody (never those about what is configured).</summary>
    internal static bool IsCommandOrTask(Finding f) => f.RuleId is "PERSIST-TASK" or "PS-SUSPICIOUS" or "DISCOVERY-BURST" or "USN-JOURNAL-DELETED" or "VSS-SNAPSHOT-DELETED" || f.RuleId.EndsWith("-COMMAND", StringComparison.Ordinal);

    /// <summary>Puts the number of the finding about the tool beside its name, over the final list.</summary>
    internal static void Number(IReadOnlyList<Finding> found)
    {
        var told = found.Where(f => f.Limitations.Any(l => l.Contains(Said, StringComparison.Ordinal) && !l.Contains(" (F-", StringComparison.Ordinal))).ToList();
        if (told.Count == 0) return;
        foreach (var about in found.Where(f => f.RuleId is "REMOTE-TOOL-EXECUTED" or "RDP-SESSIONS"))
        {
            var tool = about.RuleId == "RDP-SESSIONS" ? RemoteDesktop : about.Title.Split(": ", 2) is [_, var name] ? name.Replace(" (aprobat în profil)", "", StringComparison.Ordinal) : "";
            if (tool.Length == 0) continue;
            foreach (var f in told) f.Limitations = f.Limitations.Select(l => l.Replace($"{Said}{tool}: ", $"{Said}{tool} ({about.FindingId}): ", StringComparison.Ordinal)).ToList();
        }
    }
}
