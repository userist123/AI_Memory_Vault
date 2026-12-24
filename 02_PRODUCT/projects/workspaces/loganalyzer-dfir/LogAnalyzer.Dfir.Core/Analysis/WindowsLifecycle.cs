using System.Globalization;
using System.Text.Json;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>How a Windows build stands against its end-of-servicing date, on the COLLECTION date (not today).</summary>
public enum LifecycleState { Past, Near, Current, UnknownBuild, UnknownEdition }

/// <summary><paramref name="EndOfServicing"/> is null for an unknown build or edition; <paramref name="DaysToEnd"/> is negative once the date has passed.</summary>
public sealed record LifecycleResult(LifecycleState State, string Name, string Family, DateOnly? EndOfServicing, int DaysToEnd);

/// <summary>
/// Planner #14 E4: the DATED table Data/windows_lifecycle.json (build, edition family, end-of-servicing date, copied by hand from Microsoft's public lifecycle pages).
/// The table has a date and a source note that every finding prints, because the table can be out of date. A build that is not in it (Insider, Canary, a newer release)
/// gives <see cref="LifecycleState.UnknownBuild"/>, never a verdict; an edition outside the listed families, an LTSC edition on a build without a long-term release, or a server version without a date, gives <see cref="LifecycleState.UnknownEdition"/>.
/// </summary>
public static class WindowsLifecycle
{
    private sealed record Row(int Build, string Name, DateOnly HomePro, DateOnly EnterpriseEducation);
    private sealed record LtscRow(int Build, string Name, DateOnly End, DateOnly IotEnd);
    private sealed record ServerRow(int Build, string Name, DateOnly? End);
    private sealed record Table(string TableDate, string Source, int NearDays, HashSet<string> HomePro, HashSet<string> EnterpriseEducation, IReadOnlyList<Row> Builds, IReadOnlyList<ServerRow> Servers,
        HashSet<string> Ltsc, HashSet<string> IotLtsc, IReadOnlyList<LtscRow> LongTerm);

    private static readonly Lazy<Table> Shipped = new(() => Parse(ShippedData.ReadEmbedded("windows_lifecycle.json")));

    public static string TableDate => Shipped.Value.TableDate;
    public static string Source => Shipped.Value.Source;
    public static int NearDays => Shipped.Value.NearDays;
    public static IReadOnlyCollection<int> KnownBuilds => Shipped.Value.Builds.Select(b => b.Build).ToList();

    private static DateOnly D(JsonElement e, string n) => DateOnly.ParseExact(e.GetProperty(n).GetString() ?? "", "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static Table Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        HashSet<string> Set(string n) => new(r.GetProperty("families").GetProperty(n).EnumerateArray().Select(x => x.GetString() ?? ""), StringComparer.OrdinalIgnoreCase);
        var builds = r.GetProperty("builds").EnumerateArray().Select(b => new Row(b.GetProperty("build").GetInt32(), b.GetProperty("name").GetString() ?? "", D(b, "homePro"), D(b, "enterpriseEducation"))).ToList();
        return new Table(r.GetProperty("tableDate").GetString() ?? "", r.GetProperty("source").GetString() ?? "", r.TryGetProperty("nearDays", out var nd) ? nd.GetInt32() : 60,
            Set("homePro"), Set("enterpriseEducation"), builds,
            r.GetProperty("servers").EnumerateArray().Select(s => new ServerRow(s.GetProperty("build").GetInt32(), s.GetProperty("name").GetString() ?? "",
                (s.GetProperty("end").GetString() ?? "").Length > 0 ? D(s, "end") : null)).ToList(),
            Set("ltsc"), Set("iotLtsc"), r.GetProperty("ltsc").EnumerateArray().Select(l => new LtscRow(l.GetProperty("build").GetInt32(), l.GetProperty("name").GetString() ?? "", D(l, "end"), D(l, "iotEnd"))).ToList());
    }

    /// <summary>
    /// Server or client. InstallationType ("Client", "Server", "Server Core") decides; without it the EditionID does ("Server…", except ServerRdsh, which is the
    /// multi-session edition of the client). The build number alone decides nothing: client and server share builds.
    /// </summary>
    public static bool IsServer(string? editionId, string? installationType)
    {
        var type = (installationType ?? "").Trim();
        if (type.Length > 0) return type.StartsWith("Server", StringComparison.OrdinalIgnoreCase);
        var edition = (editionId ?? "").Trim();
        return edition.StartsWith("Server", StringComparison.OrdinalIgnoreCase) && !edition.StartsWith("ServerRdsh", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The one decision of which Windows a build is: "Windows 11 24H2" or "Windows Server 2025"; "" when the table does not know it.</summary>
    public static string NameOf(int build, string? editionId, string? installationType) =>
        IsServer(editionId, installationType)
            ? Shipped.Value.Servers.FirstOrDefault(s => s.Build == build)?.Name ?? ""
            : LongTerm(build, editionId)?.Name ?? (IsLongTerm(editionId) ? "" : Shipped.Value.Builds.FirstOrDefault(b => b.Build == build)?.Name ?? "");

    private static bool IsLongTerm(string? editionId) => Shipped.Value.Ltsc.Contains((editionId ?? "").Trim()) || Shipped.Value.IotLtsc.Contains((editionId ?? "").Trim());

    /// <summary>The long-term release of an LTSC/LTSB edition; null for any other edition, or a build that has none.</summary>
    private static LtscRow? LongTerm(int build, string? editionId) => IsLongTerm(editionId) ? Shipped.Value.LongTerm.FirstOrDefault(l => l.Build == build) : null;

    /// <summary>Looks one build and edition up. <paramref name="collectedUtc"/> is the collection time; the comparison uses its UTC calendar date.</summary>
    public static LifecycleResult Evaluate(int build, string editionId, DateTimeOffset collectedUtc, string? installationType = null)
    {
        var t = Shipped.Value;
        if (IsServer(editionId, installationType))
        {
            var server = t.Servers.FirstOrDefault(s => s.Build == build);
            if (server is null) return new LifecycleResult(LifecycleState.UnknownBuild, "", "Server", null, 0);
            return server.End is { } until ? Dated(server.Name, "Server", until, collectedUtc) : new LifecycleResult(LifecycleState.UnknownEdition, server.Name, "Server", null, 0);
        }
        string edition = (editionId ?? "").Trim();
        if (LongTerm(build, edition) is { } lt)   // its own dates, never those of the ordinary release with the same build
        {
            bool iot = t.IotLtsc.Contains(edition);
            return Dated(lt.Name, iot ? "IoT Enterprise LTSC" : "Enterprise LTSC", iot ? lt.IotEnd : lt.End, collectedUtc);
        }
        var row = t.Builds.FirstOrDefault(b => b.Build == build);
        if (row is null) return new LifecycleResult(LifecycleState.UnknownBuild, "", "", null, 0);
        DateOnly end; string family;
        if (t.HomePro.Contains(edition)) { end = row.HomePro; family = "Home/Pro"; }
        else if (t.EnterpriseEducation.Contains(edition)) { end = row.EnterpriseEducation; family = "Enterprise/Education"; }
        else return new LifecycleResult(LifecycleState.UnknownEdition, row.Name, "", null, 0);
        return Dated(row.Name, family, end, collectedUtc);
    }

    private static LifecycleResult Dated(string name, string family, DateOnly end, DateTimeOffset collectedUtc)
    {
        int days = end.DayNumber - DateOnly.FromDateTime(collectedUtc.UtcDateTime).DayNumber;
        var state = days < 0 ? LifecycleState.Past : days <= Shipped.Value.NearDays ? LifecycleState.Near : LifecycleState.Current;
        return new LifecycleResult(state, name, family, end, days);
    }
}
