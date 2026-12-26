using System.Net;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Identity;

/// <summary>
/// How many logons of one account, from one place, of one kind and with one result the logs hold, with the first and the last time. The event says the result: 4624 succeeded; 4625 (the station
/// itself), 4771 (Kerberos, a domain controller) and 4776 with an error (NTLM) failed.
/// </summary>
/// <param name="Sid">Empty when the log gives the account only by name.</param>
/// <param name="Account">Empty when the log does not name the account.</param>
/// <param name="Address">The network address in one spelling („::ffff:10.0.0.1” is 10.0.0.1); empty when the log has none, or only that of the station itself.</param>
/// <param name="Workstation">The name of the computer, only when there is no address. The computer that signs in writes it, so it can be invented.</param>
/// <param name="Local">From the station itself.</param>
/// <param name="Host">The station whose log holds the records; empty when they do not say it.</param>
/// <param name="Known">The case shows an account with this name (it has a SID, it signed in, or another record names it). A refused name that is not known can be a password typed in the wrong box.</param>
public sealed record LogonCount(string EventId, string LogonType, string Sid, string Account, string Address, string Workstation, bool Local, int Count, string FirstUtc, string LastUtc,
    string Host = "", bool Known = false);

/// <summary>
/// Counts the logons while the identities are rebuilt, so all of them are in the numbers, also those over the cap of the sessions. The names come from an attacker: at most <see cref="MaxRows"/>
/// rows are kept for the successful logons and as many for the failed ones (a flood of invented names cannot push out the logons that succeeded); what is over is only counted.
/// </summary>
internal sealed class LogonTally
{
    public const int MaxRows = 10_000;
    /// <summary>MaxHost: a DNS name has at most 255 characters; one cut shorter could no longer be recognised by the mask of the exports.</summary>
    internal const int MaxAccount = 200, MaxPlace = 64, MaxType = 16, MaxHost = 255;

    private readonly record struct Key(string Identity, string EventId, string LogonType, string Address, string Workstation, bool Local, string Host);

    private sealed class Seen
    {
        public int Count;
        public DateTimeOffset? First, Last;

        public void Add(int count, DateTimeOffset? first, DateTimeOffset? last)
        {
            Count += count;
            if (first is { } f && (First is null || f < First)) First = f;
            if (last is { } l && (Last is null || l > Last)) Last = l;
        }
    }

    private readonly Dictionary<Key, Seen> _succeeded = [], _failed = [];
    private int _succeededOver, _failedOver;

    /// <param name="identity">The key of the account in the report; empty when the event names no account.</param>
    public void Add(TimelineEvent e, string identity)
    {
        string F(string field) => e.Fields.GetValueOrDefault(field, "").Trim();
        var (address, workstation, local) = Place(F("IpAddress"), e.EventId == "4776" ? F("Workstation") : F("WorkstationName"), e.Host);
        var key = new Key(identity, e.EventId, e.EventId is "4624" or "4625" ? Short(F("LogonType"), MaxType) : "", address, workstation, local, Short(e.Host.Trim(), MaxHost).ToUpperInvariant());
        bool ok = e.EventId == "4624";
        var rows = ok ? _succeeded : _failed;
        if (!rows.TryGetValue(key, out var seen))
        {
            if (rows.Count >= MaxRows) { if (ok) _succeededOver++; else _failedOver++; return; }
            rows[key] = seen = new Seen();
        }
        var at = Usable(e.Time.Utc);
        seen.Add(1, at, at);
    }

    /// <summary>Writes the rows in the report. <paramref name="account"/> gives the account that a key stands for at the end, when the names seen without a SID have been joined to theirs.</summary>
    /// <param name="known">Whether the case shows an account with this name, without its domain; nobody is known when it is not given.</param>
    public void Into(IdentityReport report, Func<string, IdentityRecord?> account, Func<string, bool>? known = null)
    {
        var rows = new Dictionary<Key, Seen>();
        foreach (var (key, seen) in _succeeded.Concat(_failed))
        {
            var now = key with { Identity = account(key.Identity)?.Key ?? key.Identity };
            if (!rows.TryGetValue(now, out var sum)) rows[now] = sum = new Seen();
            sum.Add(seen.Count, seen.First, seen.Last);
        }
        report.LogonCounts = [.. rows.OrderByDescending(r => r.Value.Count).ThenBy(r => r.Key.Identity, StringComparer.Ordinal).Select(r =>
        {
            var who = account(r.Key.Identity);
            return new LogonCount(r.Key.EventId, r.Key.LogonType, who?.Sid ?? "", Short(who?.DisplayName ?? "", MaxAccount), r.Key.Address, r.Key.Workstation, r.Key.Local, r.Value.Count,
                r.Value.First?.ToString("o") ?? "", r.Value.Last?.ToString("o") ?? "", r.Key.Host,
                who is not null && (who.Sid.Length > 0 || r.Key.EventId == "4624" || who.Names.Count > 0 && known?.Invoke(who.Names[^1].Name) == true));
        })];
        (report.LogonsOver, report.FailedLogonsOver) = (_succeededOver, _failedOver);
    }

    /// <summary>
    /// Where a logon comes from: its address, else the name of the computer. The addresses and the names that mean the station itself are said as such. A name that stands beside the
    /// address of the station itself is kept: this is how a sign-in through a tunnel looks.
    /// </summary>
    internal static (string Address, string Workstation, bool Local) Place(string ip, string workstation, string host)
    {
        var address = Address(ip);
        bool own = IPAddress.TryParse(address, out var a) && IPAddress.IsLoopback(a);
        if (address.Length > 0 && !own) return (address, "", false);
        var name = workstation.Trim().TrimStart('\\');
        if (name is "" or "-") return ("", "", own);
        return NetBios(name) == NetBios(host) ? ("", "", true) : ("", Short(name, MaxPlace).ToUpperInvariant(), false);
    }

    private static string Address(string ip)
    {
        ip = ip.Trim();
        if (ip is "" or "-") return "";
        // only the spellings of IPv6 are rewritten; a text such as „10.1”, which .NET would read as 10.0.0.1, stays as the log has it
        return ip.Contains(':') && IPAddress.TryParse(ip, out var a) ? (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString() : Short(ip, MaxPlace);
    }

    private static string NetBios(string host) => host.Trim().Split('.', 2)[0].ToUpperInvariant() is var h && h.Length > 15 ? h[..15] : h;

    internal static string Short(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    /// <summary>A time a log can have. 1601 is an empty field, 9999 a damaged or planted one: the record counts, but such a time is neither the first nor the last.</summary>
    internal static DateTimeOffset? Usable(DateTimeOffset? t) => t is { UtcDateTime.Year: >= 1980 and < 2100 } ? t : null;
}
