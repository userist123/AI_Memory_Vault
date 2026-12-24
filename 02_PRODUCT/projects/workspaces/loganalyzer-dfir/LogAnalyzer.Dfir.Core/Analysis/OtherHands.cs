using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// An act told „cineva, folosind contul …” need not be of the one at the keyboard (tester P3-3): a remote session that was accepted before it, or a program from an unusual place that was started
/// under the same account, could have done it too. One limit of the finding names them; it never says that it was so. Runs after the sentences are written, on the findings of an analysis.
/// </summary>
public static class OtherHands
{
    /// <summary>How long a session whose end is not in the logs, or a program that was started, can still explain an act.</summary>
    private static readonly TimeSpan Reach = RemoteSessionLimit.Reach;
    private static readonly HashSet<string> UnusualPlace = new(StringComparer.Ordinal) { "EXEC-FROM-REMOVABLE", "EXEC-USERPATH", "EXEC-USERPATH-CORRELATED", Wp14Rules.DisguisedRuleId };

    /// <param name="Account">The account of a Remote Desktop session; "" for a tool that shows the desktop of whoever is logged on.</param>
    private sealed record Remote(string Tool, string Account, string Host, DateTimeOffset From, DateTimeOffset? To);

    public static void Say(IReadOnlyList<Finding> findings, IReadOnlyList<TimelineEvent> timeline)
    {
        var sessions = Sessions(timeline);
        // seen in an unusual place is not started from it; the last one started before the act is the one named
        var programs = findings.Where(f => UnusualPlace.Contains(f.RuleId) && f.FirstSeenUtc is not null && Name(f).Length > 0 && What(f) is var w && w.Contains("a rulat", StringComparison.Ordinal) && !w.Contains("că a rulat", StringComparison.Ordinal))
            .OrderByDescending(f => f.FirstSeenUtc).ToList();
        if (sessions.Count + programs.Count == 0) return;
        // the remote tool itself and the logon through it are not acts of the one who came through it
        foreach (var f in findings.Where(f => Told(f) && !f.RuleId.StartsWith("REMOTE-", StringComparison.Ordinal)))
            if (Limit(f, sessions, programs) is { Length: > 0 } limit && !f.Limitations.Contains(limit)) f.Limitations = [limit, .. f.Limitations];
    }

    private static string Limit(Finding f, List<Remote> sessions, List<Finding> programs)
    {
        bool Around(DateTimeOffset from, DateTimeOffset? to) => f.FirstSeenUtc is not { } first || first > from && first <= (to ?? from + Reach);
        // a command or a task has been told of the session already, with the number of its finding
        var remote = RemoteSessionLimit.IsSaid(f) ? null : sessions.Where(s => Here(s.Host, f.Host) && (s.Account.Length == 0 || SameAccount(s.Account, f.User)) && Around(s.From, s.To)).OrderBy(s => s.From).LastOrDefault();
        var program = programs.FirstOrDefault(p => p != f && Here(p.Host, f.Host) && !Name(p).Equals(Name(f), StringComparison.OrdinalIgnoreCase) && SameAccount(p.User, f.User) && Around(p.FirstSeenUtc!.Value, null));
        if (remote is null && program is null) return "";
        bool timed = f.FirstSeenUtc is not null;
        var who = new List<string>();
        if (remote is not null) who.Add($"o sesiune de la distanță ({remote.Tool}, {CaseClock.At(remote.From, CaseClock.Zone)}) {(timed ? "fusese acceptată înainte" + (remote.To is null ? " (sfârșitul ei nu este în jurnale)" : "") : "a fost acceptată pe acest calculator")}");
        if (program is not null) who.Add($"programul „{SecretMask.Apply(Name(program))}” ({program.FindingId}) {(timed ? "fusese pornit înainte" : "a fost pornit")}{(f.User.Length > 0 ? " sub același cont" : " pe acest calculator")}");
        return $"Fapta poate să nu fie a omului de la calculator: {string.Join(", iar ", who)}{(timed ? "" : "; ora faptei nu este înregistrată")}. Jurnalele nu arată cine sau ce a făcut-o.";
    }

    /// <summary>A sentence that puts the account in front of the act; a clause with its own subject (Windows, a file, an antivirus) blames no account.</summary>
    private static bool Told(Finding f) => What(f) is { Length: > 0 } what && char.IsLower(what[0]);

    private static string What(Finding f) => f.PlainWhat.Length > 0 ? f.PlainWhat : PlainStory.Fallback(f);

    /// <summary>What another computer of the case shows says nothing about this one; a record without a computer is of the only one.</summary>
    private static bool Here(string one, string other) => one.Length == 0 || other.Length == 0 || one.Equals(other, StringComparison.OrdinalIgnoreCase);

    private static string Name(Finding f) => WinPath.GetFileName((f.Process.Length > 0 ? f.Process : f.File).Trim('"'));

    /// <summary>A record without an account does not tell the accounts apart.</summary>
    private static bool SameAccount(string one, string other)
    {
        static HashSet<string> All(string s) => s.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(PlainPhrases.ShortAccount).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var a = All(one);
        return a.Count == 0 || All(other) is var b && (b.Count == 0 || a.Overlaps(b));
    }

    private static List<Remote> Sessions(IReadOnlyList<TimelineEvent> timeline)
    {
        // the logs of the remote tools: every parser writes the direction and whether the session was accepted; AnyDesk writes the end as a record of its own
        var stations = new RecordStations(timeline);
        var closed = timeline.Where(e => F(e, "Kind") == "SessionEnded" && T(e) is not null).ToLookup(e => F(e, "Tool"));
        var found = timeline.Where(e => F(e, "Direction") == "Incoming" && F(e, "Accepted") == "da" && T(e) is not null).Select(e => new Remote(F(e, "Tool"), "", e.Host, T(e)!.Value,
            DateTimeOffset.TryParse(F(e, "End Time UTC"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var end) ? end : End(closed[F(e, "Tool")], e))).ToList();
        var logoffs = timeline.Where(e => Ev(e, "Security", 4634, 4647) && T(e) is not null).ToLookup(e => F(e, "TargetLogonId"), StringComparer.OrdinalIgnoreCase);
        found.AddRange(timeline.Where(e => Ev(e, "Security", 4624) && F(e, "LogonType") == "10" && T(e) is not null && F(e, "TargetUserName").Length > 0)
            .Select(e => new Remote("Desktop la distanță", PlainPhrases.ShortAccount(F(e, "TargetUserName")), e.Host, T(e)!.Value, F(e, "TargetLogonId") is { Length: > 0 } id ? End(logoffs[id], e) : null)));
        return found;

        // a session is closed on the computer on which it was opened: an end from another one, or from a file that does not say its computer, leaves it possibly open (review R19B, 6)
        DateTimeOffset? End(IEnumerable<TimelineEvent> ends, TimelineEvent start) => ends.Where(e => T(e) >= T(start)
            && (stations.Same(RecordStations.Of(e), RecordStations.Of(start)) || RecordStations.Of(e).Length + RecordStations.Of(start).Length == 0 && e.EvidenceId == start.EvidenceId)).Select(T).Min();
    }
}
