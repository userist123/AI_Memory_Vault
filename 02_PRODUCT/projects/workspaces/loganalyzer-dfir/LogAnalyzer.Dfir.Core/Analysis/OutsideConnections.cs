using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Network;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The allowed outgoing connections of the case to an address outside the station's own networks, as the firewall's log, Sysmon 3 and Security 5156 record them.
/// Each says an address, a port and a time, sometimes the program; none says what was sent, and a connection alone accuses nobody.
/// </summary>
public static class OutsideConnections
{
    public const string FirewallLog = "jurnalul firewall-ului", SysmonLog = "Sysmon 3", SecurityLog = "Security 5156";

    /// <summary>One outside address. <paramref name="Count"/> is the count of the log that saw the most: two logs of one connection are not added up.</summary>
    public sealed record Address(string Ip, int Count, IReadOnlyList<int> Ports, DateTimeOffset? First, DateTimeOffset? Last,
        IReadOnlyList<string> Programs, IReadOnlyList<string> Logs, IReadOnlyList<EvidenceRef> Rows)
    {
        public IReadOnlyList<string> Evidence => Rows.Select(r => r.EvidenceId).Distinct(StringComparer.Ordinal).ToList();
    }

    /// <summary>One allowed connection of the timeline, whatever its direction; the addresses are empty when the row does not keep them (a reopened case).</summary>
    public sealed record Row(string Log, TimelineEvent Event, bool? Outgoing, string Source, string Destination, int? Port, string Program);

    // how FirewallLogParser writes its summary: a reopened case has only this text and the columns of timeline.csv
    private static readonly Regex FirewallText = new(@"^Firewall \S+ \S* (?<src>\S+):\d* → (?<dst>\S+):\d*(?: \((?<path>[A-Za-z]+)\))?$", RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    /// <summary>The row as an allowed connection, or null when it is something else.</summary>
    public static Row? Read(TimelineEvent e)
    {
        string F(string k) => e.Fields.TryGetValue(k, out var v) ? v.Trim() : "";
        static int? Number(string s) => int.TryParse(s, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
        if (e.Source.Equals(FirewallLogParser.SourceName, StringComparison.OrdinalIgnoreCase))
        {
            if (!e.EventId.Equals("ALLOW", StringComparison.OrdinalIgnoreCase)) return null;
            string src = F("src-ip"), dst = F("dst-ip"), path = F("path");
            if (dst.Length == 0 && FirewallText.Match(e.Summary) is { Success: true } m) (src, dst, path) = (m.Groups["src"].Value, m.Groups["dst"].Value, m.Groups["path"].Value);
            return new(FirewallLog, e, path.Equals("SEND", StringComparison.OrdinalIgnoreCase) ? true : path.Equals("RECEIVE", StringComparison.OrdinalIgnoreCase) ? false : null, src, dst, e.RemotePort, "");
        }
        if (Wp11Rules.Ev(e, Wp11Rules.Sysmon, 3))
            return F("DestinationIp").Length == 0 ? Bare(SysmonLog, e)
                : new(SysmonLog, e, F("Initiated") is { Length: > 0 } i ? i.Equals("true", StringComparison.OrdinalIgnoreCase) : null, F("SourceIp"), F("DestinationIp"), Number(F("DestinationPort")), WinPath.GetFileName(F("Image")));
        if (Wp11Rules.Ev(e, "Security", 5156))
            return F("DestAddress").Length == 0 ? Bare(SecurityLog, e) : new(SecurityLog, e, F("Direction") switch { "%%14593" => true, "%%14592" => false, _ => null }, F("SourceAddress"), F("DestAddress"), Number(F("DestPort")), WinPath.GetFileName(F("Application")));
        return null;
    }

    /// <summary>
    /// A connection of a reopened case: only the columns of timeline.csv, as <see cref="Kept"/> wrote them. An outside address without a port does not say which side opened the connection,
    /// so the row is one that keeps no address (<see cref="WithoutAddress"/>): never denied, never told as outgoing.
    /// </summary>
    private static Row Bare(string log, TimelineEvent e) =>
        e.RemotePort is null && IpClassifier.IsExternal(e.RemoteIp) ? new(log, e, null, "", "", null, e.Process)
        : new(log, e, e.RemotePort is > 0, "", e.RemoteIp, e.RemotePort, WinPath.GetFileName(e.Process));

    /// <summary>
    /// What timeline.csv must keep of a connection row, in RemoteIp and RemotePort, since it holds no fields: the other end, with its port when the connection left the network and with port 0
    /// when an outside address did not get there by the station's own act (it came in, or it is a neighbour). Any other row keeps the two columns it has.
    /// </summary>
    public static (string Ip, int? Port) Kept(TimelineEvent e)
    {
        if (e.Fields.Count == 0 || Read(e) is not { Destination.Length: > 0, Log: SysmonLog or SecurityLog } r) return (e.RemoteIp, e.RemotePort);
        if (LeavesTheNetwork(r)) return (r.Destination, r.Port);
        var other = r.Outgoing == false ? r.Source : r.Destination;
        return (other, IpClassifier.IsExternal(other) ? 0 : r.Port);
    }

    /// <summary>The outside addresses, the ones with the most connections first.</summary>
    public static IReadOnlyList<Address> Of(IEnumerable<TimelineEvent> timeline) =>
        timeline.Select(Read).OfType<Row>().Where(LeavesTheNetwork).GroupBy(r => Plain(r.Destination), StringComparer.OrdinalIgnoreCase).Select(g =>
        {
            var rows = g.OrderBy(r => r.Event.Time.Utc ?? DateTimeOffset.MaxValue).ToList();
            var times = rows.Select(r => r.Event.Time.Utc).OfType<DateTimeOffset>().ToList();
            return new Address(g.Key, rows.GroupBy(r => r.Log).Max(l => l.Count()), rows.Select(r => r.Port).OfType<int>().Where(p => p > 0).Distinct().Order().ToList(),
                times.Count > 0 ? times[0] : null, times.Count > 0 ? times[^1] : null,
                rows.Select(r => r.Program).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), rows.Select(r => r.Log).Distinct().ToList(),
                rows.Select(r => new EvidenceRef(r.Event.EvidenceId, r.Event.Locator, r.Event.Summary, r.Event.SourceSha256)).ToList());
        }).OrderByDescending(a => a.Count).ThenBy(a => a.First ?? DateTimeOffset.MaxValue).ThenBy(a => a.Ip, StringComparer.Ordinal).ToList();

    /// <summary>How many connection rows keep no address: Sysmon and Security rows of a reopened case, whose fields timeline.csv does not hold.</summary>
    public static int WithoutAddress(IEnumerable<TimelineEvent> timeline) => timeline.Select(Read).OfType<Row>().Count(r => r.Destination.Length == 0);

    /// <summary>What a reopened case must say instead of denying: how many connections it holds without their address; "" when none.</summary>
    public static string LostText(IReadOnlyList<TimelineEvent> timeline) => WithoutAddress(timeline) is > 0 and var n
        ? $"Cazul păstrează {LostRows(n)}: dacă {(n == 1 ? "conexiunea a ieșit" : "au ieșit conexiuni")} din rețea se află numai analizând din nou cazul."
        : "";

    internal static string LostRows(int n) => LogAnalyzer.Dfir.Language.RoText.CountFem(n, "înregistrare de conexiune fără adresă", "înregistrări de conexiuni fără adresă") + $" ({SysmonLog}, {SecurityLog})";

    private static bool LeavesTheNetwork(Row r) =>
        r.Outgoing != false && IpClassifier.IsExternal(r.Destination) && !SameNetwork(r.Source, r.Destination)
        // a log that writes no direction: outgoing when it starts at an address of the inside
        && (r.Outgoing == true || r.Source.Length > 0 && !IpClassifier.IsExternal(r.Source));

    private static string Plain(string ip) => IPAddress.TryParse(ip, out var a) ? (a.IsIPv4MappedToIPv6 ? a.MapToIPv4() : a).ToString() : ip;

    /// <summary>The neighbours of the station: the same /24 (IPv4) or /64 (IPv6). A building may use public addresses inside.</summary>
    private static bool SameNetwork(string a, string b)
    {
        if (!IPAddress.TryParse(a, out var x) || !IPAddress.TryParse(b, out var y)) return false;
        if (x.IsIPv4MappedToIPv6) x = x.MapToIPv4();
        if (y.IsIPv4MappedToIPv6) y = y.MapToIPv4();
        return x.AddressFamily == y.AddressFamily && x.GetAddressBytes().AsSpan(0, x.AddressFamily == AddressFamily.InterNetwork ? 3 : 8).SequenceEqual(y.GetAddressBytes().AsSpan(0, x.AddressFamily == AddressFamily.InterNetwork ? 3 : 8));
    }
}
