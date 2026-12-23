using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// Which medium a file trace on a drive letter belongs to. A letter is not a medium: two sticks get the same one, one after the other. A trace is given to a
/// medium only when (a) its volume serial (LNK / Jump List) is the medium's, a different one excluding it; or else (b) it has a time that is not before a
/// connection of that medium, no other medium with the letter connected in between, that medium was not removed in between, and no medium whose letter is
/// not known connected in between. Anything else stays unattributed, and the report says so.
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

    /// <summary>The record has no hour, or one between the two (inclusive).</summary>
    private static bool Between(TimelineEvent e, DateTimeOffset from, DateTimeOffset to) => T(e) is not { } t || t >= from && t <= to;

    /// <summary>The record that gives the hour of a connection, to be cited beside what followed it.</summary>
    private static IEnumerable<TimelineEvent> ArrivalRecord(Observed m, DateTimeOffset connectUtc) => m.Events.Where(e => T(e) == connectUtc).Take(1);

    /// <summary>The shortcuts whose own record has an hour outside those of the finding: named with their file, not cited as if the finding had begun or ended then.</summary>
    private static string OtherHour(IReadOnlyList<TimelineEvent> shortcuts)
    {
        static string Named(IEnumerable<TimelineEvent> of) => PlainPhrases.List(of.Select(e => $"{PlainPhrases.Q(MftParser.SafeText(WinPath.GetFileName(e.Path)))} ({e.EvidenceId})").Distinct().ToList(), 5);
        var known = shortcuts.ToLookup(e => UsedAt(e) is not null);
        return (known[true].Any() ? $" Ora folosirii pentru {Named(known[true])} este luată din scurtătură; în cronologie, rândul ei are ora ultimei modificări a documentului." : "")
            + (known[false].Any() ? $" Pentru {Named(known[false])} ora folosirii nu este cunoscută; în cronologie, rândul are ora ultimei modificări a documentului." : "");
    }

    /// <summary>The times this medium arrived. A removal is not a connection; the registry key's own write time and the last installation of the driver count only when nothing better exists.</summary>
    internal static List<DateTimeOffset> ConnectionTimes(Observed m)
    {
        var arrivals = m.Events.Where(e => T(e) is not null && !DeviceMigration.IsLastPresent(e) && !e.TimeSemantics.Contains("removal", StringComparison.OrdinalIgnoreCase)
            && !InChannel(e, "DriverFrameworks-UserMode", 2100, 2102)).ToList();
        var exact = arrivals.Where(e => !e.TimeSemantics.Contains("key last written", StringComparison.OrdinalIgnoreCase) && !IsLastInstall(e)).ToList();
        return (exact.Count > 0 ? exact : arrivals).Select(e => T(e)!.Value).OrderBy(t => t).ToList();
    }

    /// <summary>Sources that log one arrival within this time of each other (1006, 6416, PnP, the registry) are one connection.</summary>
    private static readonly TimeSpan OneArrival = TimeSpan.FromMinutes(1);

    private static bool IsInstall(TimelineEvent e) => e.TimeSemantics.Contains("first install", StringComparison.OrdinalIgnoreCase) || IsLastInstall(e);

    private static bool IsLastInstall(TimelineEvent e) => UsbDeviceTimes.IsLastInstall(e.TimeSemantics);

    /// <summary>Beside a better trace of the medium, the last installation of its driver is kept apart: an update writes it, so it is only a moment when the medium may have been there.</summary>
    private static void SetReinstallsApart(Observed m)
    {
        if (!m.Events.Any(IsLastInstall) || !m.Events.Any(e => T(e) is not null && !IsLastInstall(e) && !e.TimeSemantics.Contains("key last written", StringComparison.OrdinalIgnoreCase))) return;
        m.Reinstalls.AddRange(m.Events.Where(e => T(e) is not null && IsLastInstall(e)));
        m.Events.RemoveAll(IsLastInstall);
    }

    /// <summary>
    /// The first installations of the driver (0065) that are told on their own and not counted as a connection: there are arrivals with a record of their own (0066,
    /// Partition/Diagnostic 1006) and none at that moment. The installation still opens a stay for the attribution of files.
    /// </summary>
    internal static List<DateTimeOffset> InstallsApart(Observed m)
    {
        var timed = m.Events.Where(e => T(e) is not null && !DeviceMigration.IsLastPresent(e) && !IsInstall(e) && !e.TimeSemantics.Contains("removal", StringComparison.OrdinalIgnoreCase)
            && !e.TimeSemantics.Contains("key last written", StringComparison.OrdinalIgnoreCase) && !InChannel(e, "DriverFrameworks-UserMode", 2100, 2102)).ToList();
        if (!timed.Any(e => e.TimeSemantics.Contains("last arrival", StringComparison.OrdinalIgnoreCase) || Ev(e, "Microsoft-Windows-Partition/Diagnostic", 1006) || NtfsVolumeLog.Is(e))) return [];
        return m.Events.Where(e => T(e) is not null && IsInstall(e)).Select(e => T(e)!.Value)
            .Where(t => timed.All(o => (T(o)!.Value - t).Duration() > OneArrival)).Distinct().OrderBy(t => t).ToList();
    }

    /// <summary>The removals Windows dated (DEVPKEY 0067, and a volume dismounted by surprise). Driver framework operations are not taken: they are also written at an arrival.</summary>
    internal static List<DateTimeOffset> RemovalTimes(Observed m) =>
        m.Events.Where(e => T(e) is not null && e.TimeSemantics.Contains("removal", StringComparison.OrdinalIgnoreCase)).Select(e => T(e)!.Value).Concat(PulledOutTimes(m)).Distinct().OrderBy(t => t).ToList();

    /// <summary>The connections of a medium: one per arrival, closed by the removal recorded between it and the next arrival, when there is one.</summary>
    internal static List<MediumConnection> Connections(Observed m)
    {
        var removals = RemovalTimes(m);
        var starts = new List<DateTimeOffset>();
        foreach (var t in ConnectionTimes(m))
            if (starts.Count == 0 || t - starts[^1] > OneArrival || removals.Any(r => r > starts[^1] && r < t)) starts.Add(t);
        return starts.Select((s, i) => new MediumConnection(s,
            removals.Where(r => r >= s && (i + 1 == starts.Count || r <= starts[i + 1])).Select(r => (DateTimeOffset?)r).FirstOrDefault())).ToList();
    }

    /// <summary>"pe 3 noiembrie 2026, la ora 09:00", on the clock of the case.</summary>
    internal static string PlainMoment(DateTimeOffset t)
    {
        var s = LogAnalyzer.Dfir.Language.PlainStory.When(t, t, LogAnalyzer.Dfir.Language.CaseClock.Zone);
        return char.ToLowerInvariant(s[0]) + s[1..];
    }

    /// <summary>
    /// What is proved about when the medium was connected: how many connections have a time of their own, the first trace (and what it is), the last
    /// connection and the last removal. Never a span read as „connected all that time”. Neither a registry key's write time nor the last installation of the driver proves a connection.
    /// </summary>
    internal static (string Count, string Detail) Moments(Observed m)
    {
        bool Proves(TimelineEvent e) => T(e) is not null && !DeviceMigration.IsLastPresent(e) && !IsLastInstall(e) && !e.TimeSemantics.Contains("removal", StringComparison.OrdinalIgnoreCase)
            && !e.TimeSemantics.Contains("key last written", StringComparison.OrdinalIgnoreCase) && !InChannel(e, "DriverFrameworks-UserMode", 2100, 2102);
        var apartAll = InstallsApart(m);
        var starts = m.Events.Any(Proves) ? Connections(m).Select(c => c.ConnectUtc).Where(t => !apartAll.Contains(t)).ToList() : [];
        var removals = RemovalTimes(m);
        var parts = new List<string>();
        var installs = m.Events.Where(e => T(e) is not null && IsInstall(e)).Select(e => T(e)!.Value).OrderBy(t => t).ToList();
        if (starts.Count > 0)
        {
            // an installation that is not one of the counted connections is said on its own, and is then the first trace
            var apart = apartAll.Select(t => (DateTimeOffset?)t).FirstOrDefault();
            if (apart is { } a) parts.Add($"instalarea driverului, {PlainMoment(a)}");
            var install = installs.Any(t => (t - starts[0]).Duration() <= OneArrival);
            parts.Add($"{(apart < starts[0] ? "" : "prima urmă, ")}{(install ? "instalarea driverului" : "o conectare consemnată")}, {PlainMoment(starts[0])}");
            parts.AddRange(starts.Skip(1).SkipLast(1).Take(4).Select(t => $"conectare {PlainMoment(t)}"));
            if (starts.Count > 6) parts.Add($"și încă {LogAnalyzer.Dfir.Language.RoText.Count(starts.Count - 6, "conectare", "conectări")}");
            if (starts.Count > 1) parts.Add($"ultima conectare {PlainMoment(starts[^1])}");
        }
        else if (m.Events.Where(IsLastInstall).Max(T) is { } again) parts.Add($"ultima instalare a driverului, {PlainMoment(again)}");
        if (removals.Count > 0) parts.Add($"ultima scoatere {PlainMoment(removals[^1])}");
        if (DeviceMigration.LastPresent(m.Events) is { } present) parts.Add($"cunoscut dinainte de actualizarea Windows, prezent ultima dată {PlainMoment(present)}");
        var count = starts.Count switch
        {
            0 => "urme fără o oră de conectare dovedită",
            1 => "o conectare dovedită",
            _ => LogAnalyzer.Dfir.Language.RoText.Count(starts.Count, "conectare dovedită", "conectări dovedite"),
        };
        return (count, parts.Count > 0 ? string.Join("; ", parts) : "sursele nu dau o oră");
    }

    /// <summary>Attribution of the traces of one set of events over its media. Built once per letter and reused for every medium that had it.</summary>
    internal sealed class LetterTraces
    {
        private readonly List<(Observed Medium, List<DateTimeOffset> Connections)> _media;
        private readonly string _letter;
        /// <summary>
        /// When another medium may have taken the letter: the proved arrivals of media whose letter is not known (a registry key's write time proves none), and the moments when the driver of
        /// a medium with this letter, or with none known, was installed again.
        /// </summary>
        private readonly List<(Observed Medium, DateTimeOffset At)> _mayHaveTaken;
        private readonly Dictionary<string, DateTimeOffset> _serialFirstSeen = new(StringComparer.OrdinalIgnoreCase);
        private readonly RecordStations _stations;
        private readonly Dictionary<string, LetterTraces> _ofStation = [];
        private readonly Func<string, LetterTraces> _onStation;

        public LetterTraces(IReadOnlyList<Observed> media, IReadOnlyList<TimelineEvent> events, string letter)
        {
            _letter = letter;
            _stations = new RecordStations(events);
            _onStation = key => new LetterTraces(new StationMedia(events, _stations).Of(key), [.. events.Where(e => _stations.Key(e) == key)], letter);
            _media = media.Select(m => (m, ConnectionTimes(m))).ToList();
            All = ActivityOn(events, letter);
            _mayHaveTaken = media.Where(m => m.Letter.Length == 0)
                .SelectMany(m => ConnectionTimes(m).Where(t => m.Events.Any(e => T(e) == t && !e.TimeSemantics.Contains("key last written", StringComparison.OrdinalIgnoreCase))).Select(t => (Medium: m, At: t)))
                .Concat(media.Where(m => m.Letter.Length == 0 || m.Letter == letter).SelectMany(m => m.Reinstalls.Select(e => (Medium: m, At: T(e)!.Value))))
                .Where(x => !TookOtherLetter(x.Medium, letter, x.At)).ToList();
            foreach (var e in events.Where(e => e.Source is "LNK" or "JumpList"))
                if (F(e, "VolumeSerial").Trim() is { Length: > 0 } s && UsedAt(e) is { } t && (!_serialFirstSeen.TryGetValue(s, out var first) || t < first))
                    _serialFirstSeen[s] = t;
        }

        /// <summary>Every trace on the letter, whichever medium it belongs to.</summary>
        public List<Activity> All { get; }

        public List<Activity> Of(Observed m) => All.Where(a => ReferenceEquals(Owner(a.Event), m)).ToList();

        /// <summary>True when a file was used on the letter and no medium can be named for it.</summary>
        public bool HasUnattributed => Unattributed.Count > 0;

        /// <summary>The traces of files used on the letter for which no medium can be named.</summary>
        public List<Activity> Unattributed => All.Where(a => Owner(a.Event) is null && !IsFolderShellFile(WinPath.GetFileName(PathOf(a.Event).TrimEnd('\\')))).ToList();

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
            if (_stations.Several)
            {
                // a letter is of one computer: only the media connected on that of the trace count, and a trace that does not name its computer is given by its volume alone
                if (_stations.Key(e) is not { Length: > 0 } key) return null;
                if (!_ofStation.TryGetValue(key, out var there)) _ofStation[key] = there = _onStation(key);
                return there.Owner(e) is { } owner ? _media.Select(x => x.Medium).FirstOrDefault(x => x.Key == owner.Key) : null;
            }
            // the medium with this letter that connected last before the use
            var last = _media.Where(x => x.Medium.Letter == _letter)
                .Select(x => (x.Medium, x.Connections, At: x.Connections.Where(t => t <= at).Select(t => (DateTimeOffset?)t).LastOrDefault()))
                .Where(x => x.At is not null).OrderByDescending(x => x.At).ToList();
            if (last.Count == 0 || (last.Count > 1 && last[0].At == last[1].At)) return null;
            var (medium, connections, since) = last[0];
            // removed before the use (the same second included), or another medium may have taken the letter meanwhile
            if (RemovalTimes(medium).Any(r => r > since && r.ToUnixTimeSeconds() <= at.ToUnixTimeSeconds())) return null;
            if (_mayHaveTaken.Any(x => !ReferenceEquals(x.Medium, medium) && x.At > since && x.At <= at)) return null;
            if (LetterDenied(_media.Select(x => x.Medium), medium, _letter, at)) return null;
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
