using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// Which medium a file trace on a drive letter belongs to. A letter is not a medium: two sticks get the same one, one after the other. A trace is given to a
/// medium only when (a) its volume serial (LNK / Jump List) is the medium's, a different one excluding it; or else (b) it has a time that is not before a
/// connection of that medium and no other medium with the letter connected in between. Anything else stays unattributed, and the report says so.
/// This sentence decides about a person: when in doubt, no medium.
/// </summary>
public static partial class Wp14Rules
{
    /// <summary>When the trace says the file was used. A shortcut's header time is the target's own write time, not a use: the shortcut file's time is taken.
    /// A custom Jump List carries only the target's write time, so it has no time of use.</summary>
    internal static DateTimeOffset? UsedAt(TimelineEvent e)
    {
        if (e.Source == "LNK") return ParseIso(F(e, "LnkFileModifiedUtc")) ?? T(e);
        return e.Source == "JumpList" && F(e, "JumpListKind") == "custom" ? null : T(e);
    }

    /// <summary>The times this medium arrived. A removal is not a connection; the registry key's own write time counts only when nothing better exists.</summary>
    internal static List<DateTimeOffset> ConnectionTimes(Observed m)
    {
        var arrivals = m.Events.Where(e => T(e) is not null && !e.TimeSemantics.Contains("removal", StringComparison.OrdinalIgnoreCase)
            && !InChannel(e, "DriverFrameworks-UserMode", 2100, 2102)).ToList();
        var exact = arrivals.Where(e => !e.TimeSemantics.Contains("key last written", StringComparison.OrdinalIgnoreCase)).ToList();
        return (exact.Count > 0 ? exact : arrivals).Select(e => T(e)!.Value).OrderBy(t => t).ToList();
    }

    /// <summary>Attribution of the traces of one set of events over its media. Built once per letter and reused for every medium that had it.</summary>
    internal sealed class LetterTraces
    {
        private readonly List<(Observed Medium, List<DateTimeOffset> Connections)> _media;
        private readonly string _letter;
        private readonly Dictionary<string, DateTimeOffset> _serialFirstSeen = new(StringComparer.OrdinalIgnoreCase);

        public LetterTraces(IReadOnlyList<Observed> media, IReadOnlyList<TimelineEvent> events, string letter)
        {
            _letter = letter;
            _media = media.Select(m => (m, ConnectionTimes(m))).ToList();
            All = ActivityOn(events, letter);
            foreach (var e in events.Where(e => e.Source is "LNK" or "JumpList"))
                if (F(e, "VolumeSerial").Trim() is { Length: > 0 } s && UsedAt(e) is { } t && (!_serialFirstSeen.TryGetValue(s, out var first) || t < first))
                    _serialFirstSeen[s] = t;
        }

        /// <summary>Every trace on the letter, whichever medium it belongs to.</summary>
        public List<Activity> All { get; }

        public List<Activity> Of(Observed m) => All.Where(a => ReferenceEquals(Owner(a.Event), m)).ToList();

        /// <summary>True when a file was used on the letter and no medium can be named for it.</summary>
        public bool HasUnattributed => All.Any(a => Owner(a.Event) is null && !IsFolderShellFile(WinPath.GetFileName(PathOf(a.Event).TrimEnd('\\'))));

        /// <summary>The medium a trace on this letter belongs to; null when it cannot be told.</summary>
        public Observed? Owner(TimelineEvent e)
        {
            var serial = F(e, "VolumeSerial").Trim();
            if (serial.Length > 0)
            {
                var holders = _media.Where(x => x.Medium.VolumeSerials.Contains(serial)).ToList();
                if (holders.Count > 0) return holders.Count == 1 ? holders[0].Medium : null;
            }
            if (UsedAt(e) is not { } at) return null;
            // the medium with this letter that connected last before the use
            var last = _media.Where(x => x.Medium.Letter == _letter)
                .Select(x => (x.Medium, x.Connections, At: x.Connections.Where(t => t <= at).Select(t => (DateTimeOffset?)t).LastOrDefault()))
                .Where(x => x.At is not null).OrderByDescending(x => x.At).ToList();
            if (last.Count == 0 || (last.Count > 1 && last[0].At == last[1].At)) return null;
            var (medium, connections, _) = last[0];
            if (serial.Length == 0) return medium;
            // the trace names a volume: not a medium with other known volumes, nor one that first connected after that volume was already in use
            if (medium.VolumeSerials.Count > 0) return null;
            return _serialFirstSeen.TryGetValue(serial, out var seen) && seen < connections[0] ? null : medium;
        }
    }

    /// <summary>The traces that belong to this medium (never merely "on its letter").</summary>
    internal static List<Activity> ActivityOfMedium(IReadOnlyList<Observed> media, Observed m, IReadOnlyList<TimelineEvent> events) =>
        m.Letter.Length == 0 ? [] : new LetterTraces(media, events, m.Letter).Of(m);
}
