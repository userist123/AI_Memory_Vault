using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// A station that its scope declares isolated, while the evidence shows a download from outside, an accepted remote session or an allowed connection to the outside. The sentence sets the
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

        var downloads = timeline.Where(e => e.Source == "BrowserDownload" && FromOutside(e.Dns, info.Host)).ToList();
        if (downloads.Count > 0)
            parts.Add($"{RoText.CountFem(downloads.Count, "descărcare", "descărcări")} de pe {Names(downloads.Select(e => $"„{e.Dns}”"))} ({Evidence(downloads.Select(e => e.EvidenceId))})");

        var sessions = timeline.Select(e => (Event: e, RemoteTools.FirstOrDefault(t => t.Source == e.Source).Tool)).Where(x => x.Tool is not null && Accepted(x.Event)).ToList();
        // two logs of one tool write the same session: the log that saw the most is counted
        if (sessions.GroupBy(x => x.Tool).Sum(t => t.GroupBy(x => x.Event.Source).Max(s => s.Count())) is > 0 and var count)
            parts.Add($"{RoText.CountFem(count, "sesiune de la distanță acceptată", "sesiuni de la distanță acceptate")}, cu {Names(sessions.Select(x => x.Tool))} ({Evidence(sessions.Select(x => x.Event.EvidenceId))})");

        var outside = OutsideConnections.Of(timeline);
        if (outside.Count > 0)
            parts.Add($"{RoText.CountFem(outside.Sum(a => a.Count), "conexiune permisă", "conexiuni permise")} către {(outside.Count == 1 ? $"adresa {outside[0].Ip}, din afara rețelei" : RoText.Count(outside.Count, "adresă din afara rețelei", "adrese din afara rețelei"))} ({Evidence(outside.SelectMany(a => a.Evidence))})");

        if (parts.Count == 0) return "";
        var said = parts.Count == 1 ? parts[0] : string.Join("; ", parts.Take(parts.Count - 1)) + " și " + parts[^1];
        return $"{(info.Scope.SystemsInScope.Count > 1 ? "Stațiile sunt declarate izolate" : "Stația este declarată izolată")}, dar probele arată {said}.";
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

    private static string Names(IEnumerable<string> names)
    {
        var all = names.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return string.Join(", ", all.Take(3)) + (all.Count > 3 ? $" și încă {all.Count - 3}" : "");
    }

    private static string Evidence(IEnumerable<string> ids) => Names(ids);
}
