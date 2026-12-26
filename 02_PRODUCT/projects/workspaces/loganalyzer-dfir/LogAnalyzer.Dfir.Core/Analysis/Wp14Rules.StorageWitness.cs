using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>The first and the last record of one log that writes the serial of a medium, and how many there are.</summary>
internal sealed class StorageWitness(TimelineEvent first)
{
    public TimelineEvent First { get; set; } = first;
    public TimelineEvent Last { get; set; } = first;
    public int Count { get; set; }
}

/// <summary>
/// Two more logs that write the serial of a disk: Storage-ClassPnP 507 and StorageSpaces-Driver 207. Neither says on which bus the disk is, so they never name a medium: one that another source
/// knows by the same serial gets them as traces of its history. They are not connections and are not counted as such.
/// </summary>
public static partial class Wp14Rules
{
    internal const string ClassPnpChannel = "Microsoft-Windows-Storage-ClassPnP/Operational", StorageSpacesChannel = "Microsoft-Windows-StorageSpaces-Driver/Operational";

    private static bool IsStorageWitness(TimelineEvent e) => Ev(e, ClassPnpChannel, 507) || Ev(e, StorageSpacesChannel, 207);

    private static void AddWitnesses(Dictionary<string, Observed> map, List<TimelineEvent> rows)
    {
        var known = new Dictionary<string, Observed>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in map.Values.Where(o => o.Serial.Length > 0)) known.TryAdd(o.Serial.TrimEnd('.'), o);
        foreach (var e in rows)
        {
            if (T(e) is not { } at || NtfsVolumeLog.SerialOf(F(e, e.EventId == "507" ? "SerialNumber" : "DriveSerial")) is not { Length: > 0 } serial || !known.TryGetValue(serial, out var m)) continue;
            if (!m.Witnesses.TryGetValue(e.EventId, out var w)) m.Witnesses[e.EventId] = w = new StorageWitness(e);
            w.Count++;
            if (at < T(w.First)) w.First = e;
            if (at > T(w.Last)) w.Last = e;
        }
    }

    private static IEnumerable<MediumTrace> WitnessTraces(Observed m, IReadOnlyDictionary<string, string>? origins)
    {
        foreach (var (id, w) in m.Witnesses)
            foreach (var e in new[] { w.First, w.Last }.Distinct())
            {
                var model = NtfsVolumeLog.Text(id == "507" ? $"{F(e, "Vendor").Trim()} {F(e, "Model").Trim()}" : $"{F(e, "DriveManufacturer").Trim()} {F(e, "DriveModel").Trim()}");
                var disk = "discul cu această serie" + (model.Length > 0 ? $" („{model}”)" : "");
                var one = w.Count == 1 ? "" : ReferenceEquals(e, w.First) ? $"; primul din {RoText.Count(w.Count, "eveniment", "evenimente")} de acest fel" : $"; ultimul din {RoText.Count(w.Count, "eveniment", "evenimente")} de acest fel";
                yield return new(T(e)!.Value, TraceSource(e), (id == "507" ? $"o cerere a Windows către {disk} nu a reușit: discul era conectat sau tocmai fusese scos" : $"Windows a notat {disk}") + one, origins?.GetValueOrDefault(e.EvidenceId) ?? "", e);
            }
    }
}
