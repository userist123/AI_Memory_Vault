using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Language;

/// <summary>
/// The account name the case's own events give a SID (some blocks, e.g. PowerShell 4104, carry only the SID): 4720/4722/4738 TargetSid, 4624 TargetUserSid,
/// 4688/4672 SubjectUserSid. Used before a plain sentence is told, so a raw SID never reaches the reader.
/// </summary>
public static class AccountResolver
{
    private static readonly Regex SidShape = new(@"^S-1-\d+(?:-\d+)+$", RegexOptions.CultureInvariant);

    public static bool IsSid(string s) => SidShape.IsMatch((s ?? "").Trim());

    private static readonly (string Channel, int[] Ids, string SidKey, string NameKey)[] Sources =
    [
        ("EventLog:Security", [4720, 4722, 4738, 4781], "TargetSid", "TargetUserName"),
        ("EventLog:Security", [4624], "TargetUserSid", "TargetUserName"),
        ("EventLog:Security", [4688, 4672], "SubjectUserSid", "SubjectUserName"),
    ];

    /// <summary>
    /// A resolver over the events: SID → the account's present name, or null when no event names it. Only account SIDs (S-1-5-21-…) are resolved: SYSTEM,
    /// LOCAL / NETWORK SERVICE and the built-in groups are the same on every computer, so another computer's event could name them after its own account
    /// (round-2 review: S-1-5-18 became „LAB-WS01$” on a WS02 finding). The returned delegate's target is an <see cref="AccountNames"/>, which also knows
    /// what the account was called at a given time.
    /// </summary>
    public static Func<string, string?> FromEvents(IEnumerable<TimelineEvent> events)
    {
        var seen = new List<AccountNames.Seen>();
        var renamed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var domains = new List<(string Name, string Domain, string Host)>();
        foreach (var e in events)
        {
            foreach (var (nameKey, domainKey) in new[] { ("TargetUserName", "TargetDomainName"), ("SubjectUserName", "SubjectDomainName") })
                if (e.Fields.TryGetValue(nameKey, out var n) && e.Fields.TryGetValue(domainKey, out var d) && n.Length > 0 && d.Length > 0 && d != "-")
                    domains.Add((n.Trim(), d.Trim(), e.Host));
            if (!int.TryParse(e.EventId, out var id)) continue;
            foreach (var (channel, ids, sidKey, nameKey) in Sources)
            {
                if (!e.Source.Equals(channel, StringComparison.OrdinalIgnoreCase) || !ids.Contains(id)) continue;
                if (!e.Fields.TryGetValue(sidKey, out var sid) || !IsAccountSid(sid)) continue;
                if (id == 4781 && e.Fields.TryGetValue("OldTargetUserName", out var old) && e.Fields.TryGetValue("NewTargetUserName", out var now))
                {
                    renamed.Add(sid.Trim());
                    // the old name held until the rename, the new one from it
                    if (old.Length > 0) seen.Add(new(sid.Trim(), old.Trim(), e.Host, e.Time.Utc?.AddTicks(-1)));
                    if (now.Length > 0) seen.Add(new(sid.Trim(), now.Trim(), e.Host, e.Time.Utc));
                }
                else if (e.Fields.TryGetValue(nameKey, out var name) && name.Length > 0 && name != "-") seen.Add(new(sid.Trim(), name.Trim(), e.Host, e.Time.Utc));
            }
        }
        return new AccountNames(seen, renamed, domains).Resolve;
    }

    /// <summary>An account's own SID (domain or local machine: S-1-5-21-…), not a well-known one shared by every computer.</summary>
    public static bool IsAccountSid(string? s) => s is not null && IsSid(s) && s.Trim().StartsWith("S-1-5-21-", StringComparison.OrdinalIgnoreCase);
}