using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

public static partial class Wp14Rules
{
    /// <summary>
    /// The removable media by the computer on which they were connected (review R19B, 1: a stick connected on one computer was named for a program that ran on another one). In a case with
    /// records of one computer all the media are its own. With several, an event names its computer; a copied registry and setupapi.dev.log do not, so what such a file holds is given to a
    /// computer only when an event of that computer has the arrival of the same medium in the same minute.
    /// </summary>
    internal sealed class StationMedia(IReadOnlyList<TimelineEvent> events, RecordStations stations)
    {
        private readonly Dictionary<string, List<Observed>> _of = [];
        private ILookup<string, TimelineEvent>? _records;
        private List<Observed>? _all;
        private Dictionary<string, string>? _files;

        /// <summary>The media of the whole case.</summary>
        public List<Observed> All => _all ??= ObservedUsb(events);

        /// <summary>The media known to have been connected on this computer; with several computers in the case and no name, none.</summary>
        public List<Observed> Of(StationName host) => !stations.Several ? All : stations.Key(host) is { Length: > 0 } key ? On(key) : [];

        /// <summary>The media as the files show them that nothing ties to one of the computers; none in a case with one computer.</summary>
        public List<Observed> Unplaced => stations.Several ? On("") : [];

        /// <summary>Each computer that had a medium, with its own records; in a case with one computer, the case as it is, without a name.</summary>
        public IEnumerable<(string Host, IReadOnlyList<TimelineEvent> Events, List<Observed> Media)> Each()
        {
            if (!stations.Several) { yield return ("", events, All); yield break; }
            _records ??= events.ToLookup(e => stations.Key(e));
            foreach (var name in stations.Names)
                if (Of(name) is { Count: > 0 } media) yield return (name, [.. _records[stations.Key(name)]], media);
        }

        private List<Observed> On(string key)
        {
            if (!_of.TryGetValue(key, out var media)) _of[key] = media = ObservedUsb([.. All.SelectMany(m => m.Events.Where(e => !Devices.NtfsVolumeLog.Is(e)).Concat(m.Reinstalls)).Concat(All.Take(1).SelectMany(m => m.Letters.Rows).Select(r => r.Event)).Distinct().Where(e => Station(e) == key)]);
            return media;
        }

        private string Station(TimelineEvent e) => stations.Key(e) is { Length: > 0 } named ? named : (_files ??= Files()).GetValueOrDefault(e.EvidenceId, "");

        /// <summary>The computer of each evidence file that does not name it, by the arrivals that the file and the events of one computer both have; a file tied to two computers is of none.</summary>
        private Dictionary<string, string> Files()
        {
            static bool Arrives(TimelineEvent e) => T(e) is not null && !LogAnalyzer.Dfir.Devices.DeviceMigration.IsLastPresent(e) && !e.TimeSemantics.Contains("removal", StringComparison.OrdinalIgnoreCase)
                && !e.TimeSemantics.Contains("key last written", StringComparison.OrdinalIgnoreCase) && !InChannel(e, "DriverFrameworks-UserMode", 2100, 2102);
            var tied = new Dictionary<string, HashSet<string>>();
            foreach (var m in All.Where(m => m.Serial.Length > 0))
            {
                var arrivals = m.Events.Where(Arrives).ToLookup(e => stations.Key(e).Length > 0);
                foreach (var copied in arrivals[false])
                    foreach (var named in arrivals[true].Where(n => (T(n)!.Value - T(copied)!.Value).Duration() <= OneArrival))
                        (tied.TryGetValue(copied.EvidenceId, out var of) ? of : tied[copied.EvidenceId] = []).Add(stations.Key(named));
            }
            return tied.Where(t => t.Value.Count == 1).ToDictionary(t => t.Key, t => t.Value.First());
        }
    }
}
