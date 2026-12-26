using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// A station that its scope declares isolated, while the evidence shows a download from outside, an accepted remote session, an allowed connection to the outside or the address of a computer that a connection was started to. The sentence sets the
/// evidence beside the declaration; which of the two is wrong is for the person to find out.
/// </summary>
public static class DeclaredIsolation
{
    private static readonly (string Source, string Tool)[] RemoteTools =
    [
        (AnyDeskConnectionTraceParser.EventSource, "AnyDesk"), (AnyDeskTraceParser.EventSource, "AnyDesk"), (RustDeskLogParser.EventSource, "RustDesk"),
        (TeamViewerLogfileParser.EventSource, "TeamViewer"), (TeamViewerConnectionsParser.EventSource, "TeamViewer"),
    ];

    // names that only a network of the inside answers to
    private static readonly string[] InsideSuffixes = [".local", ".lan", ".intern", ".internal", ".intranet", ".corp", ".localdomain", ".home.arpa"];

    /// <summary>„Stația este declarată izolată, dar probele arată …”, with the numbers of the evidence; "" when the scope does not declare it (a provisional scope declares nothing) or nothing contradicts it.</summary>
    public static string Doubt(CaseInfo info, IReadOnlyList<TimelineEvent> timeline)
    {
        if (info.Scope.Provisional || info.Scope.Network is not (NetworkCategory.AirGappedNetwork or NetworkCategory.StandalonePc)) return "";
        var parts = new List<string>();

        void Downloads(IReadOnlyList<TimelineEvent> rows, string one, string many)
        {
            if (rows.Count > 0) parts.Add($"{RoText.CountFem(rows.Count, one, many)} de pe {Names(rows.Select(e => $"„{e.Dns}”"))} ({Evidence(rows.Select(e => e.EvidenceId))})");
        }
        var fromOutside = timeline.Where(e => e.Source == "BrowserDownload" && FromOutside(e.Dns, info.Host)).ToLookup(BroughtAFile);
        Downloads([.. fromOutside[true]], "descărcare", "descărcări");
        // the server outside answered, but no file came: said as what it is
        Downloads([.. fromOutside[false]], "descărcare anulată, întreruptă sau goală", "descărcări anulate, întrerupte sau goale");

        var sessions = timeline.Select(e => (Event: e, RemoteTools.FirstOrDefault(t => t.Source == e.Source).Tool)).Where(x => x.Tool is not null && Accepted(x.Event)).ToList();
        // two logs of one tool write the same session: the log that saw the most is counted
        if (sessions.GroupBy(x => x.Tool).Sum(t => t.GroupBy(x => x.Event.Source).Max(s => s.Count())) is > 0 and var count)
            parts.Add($"{RoText.CountFem(count, "sesiune de la distanță acceptată", "sesiuni de la distanță acceptate")}, cu {Names(sessions.Select(x => x.Tool))} ({Evidence(sessions.Select(x => x.Event.EvidenceId))})");

        var outside = OutsideConnections.Of(timeline);
        if (outside.Count > 0)
            parts.Add($"{RoText.CountFem(outside.Sum(a => a.Count), "conexiune permisă", "conexiuni permise")} către {(outside.Count == 1 ? $"adresa {outside[0].Ip}, din afara rețelei" : RoText.Count(outside.Count, "adresă din afara rețelei", "adrese din afara rețelei"))} ({Evidence(outside.SelectMany(a => a.Evidence))})");

        // a computer without a network has no other computer to reach; in an isolated network only one from outside contradicts the declaration
        var reached = ConnectionsFromHere.StartedTo(timeline)
            .Where(x => info.Scope.Network == NetworkCategory.StandalonePc ? !IsItself(x.Computer, info.Host) : FromOutside(x.Computer, info.Host)).ToList();
        if (reached.Select(x => x.Computer).Distinct(StringComparer.OrdinalIgnoreCase).Count() is > 0 and var computers)
        {
            var accounts = reached.Select(x => x.Row.User).Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            parts.Add($"{(computers == 1 ? "adresa unui calculator" : $"adresele a {RoText.Count(computers, "calculator", "calculatoare")}")} la care s-a pornit o conexiune (nu se știe dacă a reușit): {Names(reached.Select(x => x.Computer))}, " +
                $"{(computers == 1 ? "păstrată" : "păstrate")} în {(accounts.Count == 0 ? "registrul unui cont" : (accounts.Count == 1 ? "profilul " : "profilurile ") + Names(accounts.Select(a => $"„{a}”")))} ({Evidence(reached.Select(x => x.Row.EvidenceId))})");
        }

        if (parts.Count == 0) return "";
        var said = parts.Count == 1 ? parts[0] : string.Join("; ", parts.Take(parts.Count - 1)) + " și " + parts[^1];
        return $"{Declared(info)}, dar probele arată {said}.";
    }

    /// <summary>
    /// What a reopened case can no longer compare with the declaration of its scope: the connections whose address the case did not keep. "" when the scope declares nothing or nothing was lost.
    /// It is a thing that is not known, not a doubt: <see cref="Doubt"/> says only what the evidence shows.
    /// </summary>
    public static string NotKnown(CaseInfo info, IReadOnlyList<TimelineEvent> timeline) =>
        info.Scope.Provisional || info.Scope.Network is not (NetworkCategory.AirGappedNetwork or NetworkCategory.StandalonePc) || OutsideConnections.WithoutAddress(timeline) is not (> 0 and var lost) ? ""
        : $"{Declared(info)}, iar cazul păstrează {OutsideConnections.LostRows(lost)}: dacă ele contrazic declarația se află numai analizând din nou cazul.";

    private static string Declared(CaseInfo info) => info.Scope.SystemsInScope.Count > 1 ? "Stațiile sunt declarate izolate" : "Stația este declarată izolată";

    // how BrowserHistoryParser writes its summary, „(… octeți, cancelled)”: a reopened case has only this text
    private static readonly System.Text.RegularExpressions.Regex DownloadEnd = new(@"\((?<bytes>\d*) octeți, (?<state>[a-z_]+)\)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    /// <summary>False for a download that was cancelled, interrupted or brought no byte. A row that does not say how it ended counts as a download.</summary>
    private static bool BroughtAFile(TimelineEvent e)
    {
        string state = e.Fields.GetValueOrDefault("State", ""), bytes = e.Fields.GetValueOrDefault("ReceivedBytes", "");
        if (state.Length + bytes.Length == 0 && DownloadEnd.Match(e.Summary) is { Success: true } m) (state, bytes) = (m.Groups["state"].Value, m.Groups["bytes"].Value);
        // Firefox writes a number: 1 is a finished download
        return (e.Fields.GetValueOrDefault("Browser", "") == "Firefox" ? state is "" or "1" : state is not ("cancelled" or "interrupted" or "in_progress")) && bytes.Trim() != "0";
    }

    /// <summary>The log says that the session was accepted; a reopened case has only the sentence of the row.</summary>
    private static bool Accepted(TimelineEvent e) =>
        e.Fields.TryGetValue("Accepted", out var a) ? a == "da" : e.Summary.Contains("acceptată", StringComparison.Ordinal) || e.Summary.Contains("sesiune primită", StringComparison.Ordinal);

    /// <summary>A server that is not of the station's own network: not a private address, not a name without a domain, not a name of the station's own domain.</summary>
    private static bool FromOutside(string host, string station)
    {
        var h = host.Trim().TrimEnd('.');
        if (h.Length == 0) return false;
        if (System.Net.IPAddress.TryParse(h.Trim('[', ']'), out _)) return IpClassifier.IsExternal(h.Trim('[', ']'));
        if (!h.Contains('.') || InsideSuffixes.Any(s => h.EndsWith(s, StringComparison.OrdinalIgnoreCase))) return false;
        var domain = station.IndexOf('.') is var at and > 0 ? station[at..] : "";
        return domain.Length < 3 || !h.EndsWith(domain, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsItself(string computer, string station) =>
        computer.Equals("localhost", StringComparison.OrdinalIgnoreCase) || System.Net.IPAddress.TryParse(computer, out var ip) && System.Net.IPAddress.IsLoopback(ip)
        || station.Length > 0 && computer.Split('.')[0].Equals(station.Split('.')[0], StringComparison.OrdinalIgnoreCase) && !System.Net.IPAddress.TryParse(computer, out _);

    private static string Names(IEnumerable<string> names)
    {
        var all = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return string.Join(", ", all.Take(3)) + (all.Count > 3 ? $" și încă {all.Count - 3}" : "");
    }

    private static string Evidence(IEnumerable<string> ids) => Names(ids);
}
