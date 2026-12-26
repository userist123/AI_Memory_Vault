using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// One mount of an NTFS volume of a removable medium, from the log Ntfs/Operational: the event 4 and the event 303 (or 300, when the end is missing) with the same number of the mount.
/// Either of them can be missing: a station that was switched off writes no dismount, and the log keeps only its last records.
/// </summary>
internal sealed class VolumeStay(string host)
{
    public string Host { get; } = host;
    public TimelineEvent? Mount { get; set; }
    public TimelineEvent? End { get; set; }
    public NtfsVolumeRecord What { get; set; } = null!;
    /// <summary>Reason and program of the dismount; empty when there is none.</summary>
    public string Reason { get; set; } = "";
    public string Program { get; set; } = "";
    /// <summary>First and last summary of the free space (142) while it was mounted.</summary>
    public TimelineEvent? FreeFirst { get; set; }
    public TimelineEvent? FreeLast { get; set; }

    public DateTimeOffset? From => Mount is null ? null : T(Mount);
    public DateTimeOffset? To => End is null ? null : T(End);
    /// <summary>The dismount has an earlier hour than the mount: the clock was set back meanwhile, so no length can be told.</summary>
    public bool ClockWentBack => From is { } from && To is { } to && to < from;
    public bool PulledOut => Reason.Equals(NtfsVolumeLog.PulledOut, StringComparison.OrdinalIgnoreCase);
    /// <summary>Only the beginning of the dismount is in the log: that it ended is not known.</summary>
    public bool OnlyBegun => End?.EventId == "300";
    public IEnumerable<TimelineEvent> Rows => new[] { Mount, End, FreeFirst, FreeLast }.OfType<TimelineEvent>().Distinct();
    /// <summary>True when the volume was mounted at this moment with certainty: both ends are known.</summary>
    public bool Covers(DateTimeOffset at) => From <= at && To > at;
}

/// <summary>
/// The mounts and dismounts of Ntfs/Operational in the history of a removable medium. The worst mistake here is an internal disk told as a stick, so a volume counts only when its disk is
/// on a USB bus or in a card reader and Windows does not start from it, or when the bus says nothing and the serial is that of a medium that another source knows. An internal or a virtual bus is
/// never a stick, whatever the serial says. Everything else stays an ordinary row of the timeline. The log knows only NTFS volumes: that a medium is not in it proves nothing.
/// </summary>
public static partial class Wp14Rules
{
    /// <summary>Mounts kept for one medium (the newest) and media known only from this log; the rest are said by number.</summary>
    internal const int MaxStays = 250, MaxVolumeLogMedia = 100;

    private const string VolumeLogChannel = "Ntfs/Operational 4";

    internal readonly record struct VolumeRow(TimelineEvent Event, NtfsVolumeRecord What);

    /// <summary>
    /// Adds the volumes of the log to the media found so far; called once the other sources were read, because a serial they know decides for a bus that says nothing. Returns who had which letter.
    /// </summary>
    private static LetterLog AddVolumes(Dictionary<string, Observed> map, List<TimelineEvent> rows)
    {
        var read = new List<VolumeRow>(rows.Count);
        var system = new HashSet<string>(StringComparer.OrdinalIgnoreCase);   // the disks that Windows starts from
        foreach (var e in rows)
            if (NtfsVolumeLog.Read(e) is { Shadow: false } r)
            {
                if (r.System) system.UnionWith(DiskNames(e.Host, r));
                read.Add(new(e, r));
            }

        var known = new Dictionary<string, Observed>(StringComparer.OrdinalIgnoreCase);
        foreach (var o in map.Values.Where(o => o.Serial.Length > 0)) known.TryAdd(o.Serial.TrimEnd('.'), o);
        int added = 0, leftOut = 0;
        var refused = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        Observed? MediumOf(VolumeRow v)
        {
            var (e, r) = v;
            if (r.System || system.Overlaps(DiskNames(e.Host, r))) return null;
            if (r.Serial.Length > 0 && known.TryGetValue(r.Serial, out var there))
            {
                if (!NtfsVolumeLog.RemovableBus(r.Bus) && r.Bus is not (null or 0 or 1)) return null;
                if (there.Label.Length == 0) there.Label = r.Model;
                return there;
            }
            if (!NtfsVolumeLog.RemovableBus(r.Bus)) return null;
            var key = r.Serial.Length > 0 ? r.Serial : r.Model.Length > 0 ? "nosn|" + r.Model.ToLowerInvariant() : "";
            if (key.Length == 0) return null;                                    // a disk without serial and without a name cannot be told from another one
            if (map.TryGetValue(key, out var named)) return named;
            if (added >= MaxVolumeLogMedia) { if (refused.Count < 100_000 && refused.Add(key)) leftOut++; return null; }
            added++;
            var o = map[key] = new Observed(key) { Serial = r.Serial, Label = r.Model, VolumeLogBus = r.Bus };
            if (r.Serial.Length > 0) known[r.Serial] = o;
            return o;
        }

        var stays = new Dictionary<Observed, List<VolumeStay>>(ReferenceEqualityComparer.Instance);
        var byNumber = new Dictionary<(string Host, string Stay), VolumeStay>();
        var open = new Dictionary<(string Host, string Disk, string Letter), VolumeStay>();
        var seen = new HashSet<(string, string, string, string, DateTimeOffset?)>();   // two copies of one log give the same record twice
        VolumeStay New(Observed m, VolumeRow v)
        {
            var s = new VolumeStay(v.Event.Host) { What = v.What };
            (stays.TryGetValue(m, out var list) ? list : stays[m] = []).Add(s);
            return s;
        }
        foreach (var v in read.Where(v => v.What.Id is NtfsVolumeLog.Mounted or NtfsVolumeLog.DismountBegun or NtfsVolumeLog.Dismounted)
                     .OrderBy(v => T(v.Event) ?? DateTimeOffset.MaxValue).ThenBy(v => NtfsVolumeLog.RecordNumber(v.Event)))
        {
            var (e, r) = v;
            if (MediumOf(v) is not { } m || !seen.Add((e.Host.ToUpperInvariant(), e.EventId, r.Stay.Length > 0 ? r.Stay : r.Serial + "|" + r.Model + "|" + r.Label, r.Letter, T(e)))) continue;
            var host = e.Host.ToUpperInvariant();
            var number = (host, r.Stay);
            var place = (host, m.Key, r.Letter);
            VolumeStay? stay = r.Stay.Length > 0 ? byNumber.GetValueOrDefault(number) : open.GetValueOrDefault(place);
            if (r.Id == NtfsVolumeLog.Mounted)
            {
                // the end came first in time: the clock was set back between the two
                if (r.Stay.Length == 0 || stay is null or { Mount: not null }) stay = New(m, v);
                stay.Mount = e;
                stay.What = r;
            }
            else
            {
                stay ??= New(m, v);
                if (stay.End is not null && (r.Id == NtfsVolumeLog.DismountBegun || stay.End.EventId == e.EventId)) { if (r.Id == NtfsVolumeLog.DismountBegun) continue; stay = New(m, v); }
                stay.End = e;
                if (r.Reason.Length > 0) stay.Reason = r.Reason;
                if (r.Program.Length > 0) stay.Program = r.Program;
            }
            if (r.Stay.Length > 0) byNumber[number] = stay;
            else if (r.Id == NtfsVolumeLog.Dismounted) open.Remove(place);
            else open[place] = stay;
        }

        foreach (var (m, all) in stays)
        {
            m.StayCount = all.Count;
            m.Stays.AddRange(all.Count > MaxStays ? all.OrderBy(s => s.From ?? s.To).TakeLast(MaxStays) : all.OrderBy(s => s.From ?? s.To));
            m.VolumeMediaLeftOut = leftOut;
        }
        AddFreeSpace(stays.Keys, read, byNumber);
        foreach (var (m, all) in stays)
        {
            // the mounts over the limit are not told one by one, but the first and the last record of all still say how long the medium was there
            if (all.Count > MaxStays && all.SelectMany(s => s.Rows).Where(e => T(e) is not null).OrderBy(T).ToList() is [var oldest, .., var newest]) m.StayEdges.AddRange([oldest, newest]);
            AddArrivals(m);
            // only a dismount is known: no hour at which the medium was certainly there to be cited, so it stays in the timeline alone
            if (m.Events.Count == 0) map.Remove(m.Key);
        }
        return new LetterLog(read, MediumOf);
    }

    /// <summary>The names under which a disk can be met again in the log of one computer: its serial, and its model on the same bus.</summary>
    private static IEnumerable<string> DiskNames(string host, NtfsVolumeRecord r)
    {
        if (r.Serial.Length > 0) yield return $"{host}|s|{r.Serial}";
        else if (r.Model.Length > 0) yield return $"{host}|m|{r.Bus}|{r.Model}";
    }

    /// <summary>
    /// A mount is a connection only when the medium is not known to be connected already: a volume is mounted again after a formatting, a check of the disk or a restart, with nobody touching the
    /// stick. The mounts that are not connections are told as mounts, and the number of connections stays that of the arrivals.
    /// </summary>
    private static void AddArrivals(Observed m)
    {
        var arrivals = m.Events.Where(e => T(e) is not null && !IsInstall(e) && !DeviceMigration.IsLastPresent(e) && !e.TimeSemantics.Contains("removal", StringComparison.OrdinalIgnoreCase)
            && !e.TimeSemantics.Contains("key last written", StringComparison.OrdinalIgnoreCase) && !InChannel(e, "DriverFrameworks-UserMode", 2100, 2102)).Select(e => T(e)!.Value).Order().ToList();
        var removals = RemovalTimes(m);
        int next = 0, gone = 0;
        DateTimeOffset? last = null, removed = null;
        foreach (var s in m.Stays.Where(s => s.From is not null).OrderBy(s => s.From))
        {
            var at = s.From!.Value;
            while (next < arrivals.Count && arrivals[next] <= at + OneArrival) last = Later(last, arrivals[next++]);
            while (gone < removals.Count && removals[gone] < at) removed = removals[gone++];
            // the arrival itself, or a mount of a medium that was already there
            if (last is { } known && (at - known).Duration() > OneArrival && !(removed >= known)) continue;
            m.Events.Add(s.Mount!);
            last = Later(last, at);
            if (!m.Channels.Contains(VolumeLogChannel)) m.Channels.Add(VolumeLogChannel);
        }
    }

    private static DateTimeOffset Later(DateTimeOffset? a, DateTimeOffset b) => a > b ? a.Value : b;

    /// <summary>The dismounts by surprise: the device was taken out or lost its link, as the removals that the registry dates.</summary>
    private static IEnumerable<DateTimeOffset> PulledOutTimes(Observed m) => m.Stays.Where(s => s.PulledOut && s.To is not null).Select(s => s.To!.Value);

    /// <summary>The only records of this medium are those of the volume log: its disk can be one in a USB dock, so it is not called a stick.</summary>
    private static bool KnownOnlyFromVolumeLog(Observed m) => m.Stays.Count > 0 && m.Events.All(NtfsVolumeLog.Is);

    private static readonly Regex StickWords = new("„[^”]*”|[Ss]tick-ul|acest stick|anumit stick|legat de stick", RegexOptions.CultureInvariant);

    /// <summary>The same sentence for a device that only the volume log knows; what stands between quotes is a name and stays.</summary>
    private static string AsDevice(Observed m, string sentence)
    {
        if (!KnownOnlyFromVolumeLog(m)) return sentence;
        var (thing, kind) = m.VolumeLogBus == 7 ? ("dispozitivul USB", "dispozitiv USB") : ("suportul de stocare", "suport de stocare");
        return StickWords.Replace(sentence, x => x.Value switch { "Stick-ul" => RoText.Capitalize(thing), "stick-ul" => thing, "acest stick" => "acest " + kind, "anumit stick" => "anumit " + kind, "legat de stick" => "legat de el", _ => x.Value });
    }

    // ---- the letter ----

    /// <summary>The letters that only the volume log gives to this medium, „E:” or „E: și F:”; empty when none.</summary>
    private static string LoggedLetters(Observed m) => PlainPhrases.List(m.Stays.Select(s => s.What.Letter).Where(l => l.Length > 0).Distinct().Order(StringComparer.Ordinal).ToList(), 5, ("literă", "litere"));

    private static string LetterUnknown(Observed m) => LoggedLetters(m) is { Length: > 0 } letters
        ? $"litera ({letters}) o arată numai jurnalul Ntfs/Operational, la orele montării, iar aplicația leagă fișierele de un suport numai după litera din registru"
        : "litera de unitate nu este cunoscută";

    private static string LetterUnknownPlain(Observed m) => LoggedLetters(m) is { Length: > 0 } letters
        ? $"nu s-au căutat fișiere folosite pe el, pentru că litera ({letters}) o arată numai jurnalul volumelor NTFS, la orele montării"
        : "nu se poate spune ce fișiere s-au folosit pe el (nu se știe ce literă a primit)";

    /// <summary>Why a letter cannot be said to have been of a medium at an hour.</summary>
    internal enum LetterDoubt { None, Released, OtherLetter, OtherVolume, OtherMedium }

    /// <summary>
    /// The letter in the registry is only the last one. True when the volume log shows that it was not of this medium at that time (it had been released, had another letter, or another volume had
    /// this one), or when another medium may have taken it meanwhile; what was used on the letter is then given to no medium.
    /// </summary>
    internal static bool LetterDenied(Observed m, string letter, DateTimeOffset at) => m.Letters.Doubt(m, letter, at) != LetterDoubt.None;

    /// <summary>The same, in words that follow a colon; empty when nothing speaks against the letter.</summary>
    internal static string LetterWhy(Observed m, string letter, DateTimeOffset at) => m.Letters.Doubt(m, letter, at) switch
    {
        LetterDoubt.Released => "jurnalul volumelor NTFS arată că eliberarea suportului conectat înainte începuse deja",
        LetterDoubt.OtherLetter => "jurnalul volumelor NTFS arată altă literă pentru suportul conectat înainte",
        LetterDoubt.OtherVolume => $"jurnalul volumelor NTFS arată litera {letter}: la alt volum",
        LetterDoubt.OtherMedium => $"litera {letter}: putea fi atunci a altui suport",
        _ => "",
    };

    /// <summary>One volume with one letter, from the first to the last record that shows them together.</summary>
    private sealed class LetterHold(Observed? medium, NtfsVolumeRecord what, string letter, DateTimeOffset first, bool mounted)
    {
        /// <summary>Null for a disk that is no removable medium: an inner one, a disk image.</summary>
        public Observed? Medium { get; } = medium;
        public NtfsVolumeRecord What { get; } = what;
        public string Letter { get; } = letter;
        public DateTimeOffset First { get; } = first;
        public DateTimeOffset Last { get; set; } = first;
        public DateTimeOffset? Released { get; set; }
        /// <summary>False when the log shows it only after it was mounted: it had the letter before <see cref="First"/>.</summary>
        public bool Mounted { get; } = mounted;
    }

    /// <summary>
    /// Who had which letter, and when, on one computer. Every volume of the log is here, also those of disks that are no media: two volumes cannot have one letter at once, so what shows the letter
    /// on another one ends the hold of the medium, whatever letter the registry gives that other one. The end of a mount is often not in the log.
    /// </summary>
    internal sealed class LetterLog
    {
        /// <summary>Holds looked at for one question, on each side; the log can be forged to have any number of them.</summary>
        private const int MaxBack = 2_000;

        private readonly Dictionary<string, (List<LetterHold> Holds, DateTimeOffset[] Reach)> _of = [];   // by letter, oldest first; Reach: the last record of any hold up to that one
        private readonly Dictionary<Observed, List<LetterHold>> _own = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Observed, List<DateTimeOffset>> _arrivals = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, List<(Observed Medium, DateTimeOffset From, DateTimeOffset To)>> _mayHaveTaken = [];
        private readonly List<DateTimeOffset> _starts = [];   // Windows started: what is still plugged in is mounted again
        private readonly DateTimeOffset _begins = DateTimeOffset.MaxValue;

        /// <summary>The rows of the log, for a second reading with those of one computer only.</summary>
        public IReadOnlyList<VolumeRow> Rows { get; }
        /// <summary>The media of the same sources.</summary>
        public IReadOnlyList<Observed> Media { get; set; } = [];

        public LetterLog(IReadOnlyList<VolumeRow> rows, Func<VolumeRow, Observed?> mediumOf)
        {
            Rows = rows;
            var disks = new Dictionary<(string Host, string Stay), (VolumeRow Row, bool Told)>();   // Told: the row of the mount says the letter
            var holds = new Dictionary<(string Host, string Volume, string Letter), LetterHold>();
            var timed = rows.Where(v => T(v.Event) is not null && v.What.Id != NtfsVolumeLog.MountFailed).OrderBy(v => T(v.Event)).ThenBy(v => NtfsVolumeLog.RecordNumber(v.Event)).ToList();
            if (timed.Count > 0) _begins = T(timed[0].Event)!.Value;
            foreach (var v in timed.Where(v => v.What.Stay.Length > 0 && v.What.Id != NtfsVolumeLog.FreeSpace)) disks.TryAdd((v.Event.Host.ToUpperInvariant(), v.What.Stay), (v, v.What.Letter.Length > 0));
            foreach (var v in timed)
            {
                var (e, r) = v;
                var at = T(e)!.Value;
                bool mount = r.Id == NtfsVolumeLog.Mounted, summary = r.Id == NtfsVolumeLog.FreeSpace;
                if (mount && r.System) _starts.Add(at);
                var host = e.Host.ToUpperInvariant();
                if (r.Letter.Length == 0) continue;
                var disk = (Row: v, Told: true);
                if (summary && (r.Stay.Length == 0 || !disks.TryGetValue((host, r.Stay), out disk))) continue;   // the free space of a volume that no other record names
                if (!summary && r.Stay.Length > 0) disk = disks[(host, r.Stay)];
                var what = disk.Row.What;
                var key = (host, r.Stay.Length > 0 ? r.Stay : $"{r.Serial}|{r.Model}|{r.Bus}", r.Letter);
                // a mount later than its own end was written with a wrong clock: a hold of its own, which does not keep the letter from one to the other
                if (!holds.TryGetValue(key, out var h) || mount && h.Released is not null || r.Stay.Length == 0 && (mount || h.Released is not null))
                {
                    // a disk image is mounted without a letter and gets it a moment later, which no record says
                    bool given = !disk.Told && what.Id == NtfsVolumeLog.Mounted && T(disk.Row.Event) < at;
                    holds[key] = h = new LetterHold(mediumOf(disk.Row), what, r.Letter, given ? T(disk.Row.Event)!.Value : at, mount || what.Id == NtfsVolumeLog.Mounted);
                    if (given) disks[(host, r.Stay)] = (disk.Row, true);
                    (_of.TryGetValue(r.Letter, out var same) ? same : _of[r.Letter] = ([], [])).Holds.Add(h);
                    if (h.Medium is { } m) (_own.TryGetValue(m, out var own) ? own : _own[m] = []).Add(h);
                }
                h.Last = at;
                if (!mount && !summary) h.Released = at;
                else if (at > h.Released + OneArrival) h.Released = null;   // still counted long after the dismount began: it did not end
            }
            foreach (var own in _own.Values) own.Sort((a, b) => a.First.CompareTo(b.First));
            foreach (var letter in _of.Keys.ToList())
            {
                var all = _of[letter].Holds;
                all.Sort((a, b) => a.First.CompareTo(b.First));
                var reach = new DateTimeOffset[all.Count];
                for (int i = 0; i < reach.Length; i++) reach[i] = i > 0 ? Later(reach[i - 1], all[i].Last) : all[i].Last;
                _of[letter] = (all, reach);
            }
        }

        /// <summary>
        /// True when the log shows the letter on this medium since it came, and not its release by then. It is no answer to who else had the letter: that is asked of <see cref="Doubt"/>.
        /// </summary>
        public bool Shows(Observed m, string letter, DateTimeOffset at)
        {
            if (letter.Length == 0 || !_own.TryGetValue(m, out var own)) return false;
            letter = char.ToUpperInvariant(letter[0]) + ":";
            var (_, _, near) = Came(m, at);
            for (int i = UpTo(own, at), n = 0; i >= 0 && n < MaxBack; i--, n++)
                if (own[i].Letter == letter && !(own[i].Released <= at) && own[i].Last >= near) return true;
            return false;
        }

        /// <summary>The arrivals of a medium, its last one by then, and the hour from which a record is of that arrival.</summary>
        private (List<DateTimeOffset> Arrivals, DateTimeOffset Came, DateTimeOffset Near) Came(Observed m, DateTimeOffset at)
        {
            if (!_arrivals.TryGetValue(m, out var arrivals)) _arrivals[m] = arrivals = ConnectionTimes(m);
            var came = arrivals.LastOrDefault(t => t <= at);
            return (arrivals, came, came == default ? came : came - OneArrival);
        }

        /// <param name="letter">„E” or „E:”; empty when the place names no letter, so that only the release of the medium can be seen.</param>
        public LetterDoubt Doubt(Observed m, string letter, DateTimeOffset at)
        {
            letter = letter.Length > 0 ? char.ToUpperInvariant(letter[0]) + ":" : "";
            var (arrivals, came, near) = Came(m, at);

            // what the log shows of the medium itself: with this letter for the last time, released with it, and with another letter since it came
            DateTimeOffset seen = default, freed = default, other = default;
            if (_own.TryGetValue(m, out var own))
                for (int i = UpTo(own, at), n = 0; i >= 0 && n < MaxBack; i--, n++)
                {
                    var h = own[i];
                    if (letter.Length > 0 && h.Letter != letter) { if (h.Last >= near) other = Later(other, h.First); }
                    else if (h.Released <= at) freed = Later(freed, h.Released!.Value);
                    else seen = Later(seen, h.Last < at ? h.Last : at);
                }
            if (freed != default && freed >= came && seen < freed) return LetterDoubt.Released;
            if (letter.Length == 0) return LetterDoubt.None;
            if (other != default && (seen == default || seen < near || other > seen + OneArrival)) return LetterDoubt.OtherLetter;

            var shown = Later(seen, freed);          // the last record that shows the letter on the medium
            var since = Later(shown, came);          // from then on another volume with the letter took it from the medium
            if (_of.TryGetValue(letter, out var on))
            {
                // the log began with the letter on another volume, and still shows it there after the use
                if (on.Holds[0] is { Mounted: false } had && !ReferenceEquals(had.Medium, m) && at >= _begins && at < had.First) return LetterDoubt.OtherVolume;
                bool last = arrivals.Count == 0 || came == arrivals[^1];
                var newest = default(DateTimeOffset);
                for (int i = UpTo(on.Holds, at), n = 0; i >= 0; i--, n++)
                {
                    if (n >= MaxBack) return LetterDoubt.OtherVolume;
                    var o = on.Holds[i];
                    if (!ReferenceEquals(o.Medium, m) && !MayBeItself(m, o, came, at))
                    {
                        if (o.Last > since) return LetterDoubt.OtherVolume;
                        // its end is not in the log. The registry keeps the last letter given, so at its last connection the medium got the letter after this volume; at an earlier one only when
                        // something shows that the volume had left: another one with the letter, or a start of Windows
                        if (o.Released is null && o.Last > shown && (o.Last > near || !last && o.Last >= newest && !_starts.Exists(s => s > o.Last + OneArrival && s <= came))) return LetterDoubt.OtherVolume;
                    }
                    if (newest == default && o.First <= came) newest = o.First;
                    if (i > 0 && on.Reach[i - 1] <= near && on.Reach[i - 1] < newest) break;
                }
            }
            return MayHaveTaken(letter).Exists(x => !ReferenceEquals(x.Medium, m) && x.To > since && x.From <= at) ? LetterDoubt.OtherMedium : LetterDoubt.None;
        }

        /// <summary>The index of the last hold that began by then.</summary>
        private static int UpTo(List<LetterHold> holds, DateTimeOffset at)
        {
            int low = 0, high = holds.Count;
            while (low < high) { int mid = (low + high) / 2; if (holds[mid].First <= at) low = mid + 1; else high = mid; }
            return low - 1;
        }

        /// <summary>A volume without a serial, mounted in the minute in which the medium came, on a disk of the same name or of none: it is the medium, not another one.</summary>
        private static bool MayBeItself(Observed m, LetterHold o, DateTimeOffset came, DateTimeOffset at) => o.Mounted && !(o.Released <= at) && o.What.Serial.Length == 0
            && (NtfsVolumeLog.RemovableBus(o.What.Bus) || o.What.Bus is null or 0 or 1) && (o.First - came).Duration() <= OneArrival && !OtherModel(m, o.What.Model);

        /// <summary>
        /// When another medium may have taken the letter: the proved arrivals of media whose letter is not known (a registry key's write time proves none); and, for media with this letter or with
        /// none known, the moments when the driver was installed again and the time before an update of Windows at which they were last present.
        /// </summary>
        private List<(Observed Medium, DateTimeOffset From, DateTimeOffset To)> MayHaveTaken(string letter)
        {
            if (_mayHaveTaken.TryGetValue(letter, out var may)) return may;
            _mayHaveTaken[letter] = may = [];
            foreach (var m in Media.Where(m => m.Letter.Length == 0 || m.Letter[0] == letter[0]))
            {
                if (m.Letter.Length == 0)
                {
                    var proved = m.Events.Where(e => !e.TimeSemantics.Contains("key last written", StringComparison.OrdinalIgnoreCase)).Select(T).ToHashSet();
                    may.AddRange(ConnectionTimes(m).Where(t => proved.Contains(t) && !TookOtherLetter(m, letter, t)).Select(t => (m, t, t)));
                }
                may.AddRange(m.Reinstalls.Select(e => T(e)!.Value).Where(t => !TookOtherLetter(m, letter, t)).Select(t => (m, t, t)));
                // connected until then, or for an unknown time before
                if (DeviceMigration.LastPresent(m.Events) is { } present && !(_own.TryGetValue(m, out var own) && UpTo(own, present) is >= 0 and var i && own[i].Letter != letter)) may.Add((m, present - OpenConnection, present));
            }
            return may;
        }

        /// <summary>The log shows which letter the medium got at this arrival, and it is another one: the medium did not take this letter from the one that had it.</summary>
        private bool TookOtherLetter(Observed m, string letter, DateTimeOffset arrival)
        {
            if (!_own.TryGetValue(m, out var own)) return false;
            bool got = false;
            for (int i = UpTo(own, arrival + OneArrival), n = 0; i >= 0 && n < MaxBack && own[i].First >= arrival - OneArrival; i--, n++)
                if (own[i].Letter == letter) return false;
                else got |= own[i].Mounted;
            return got;
        }
    }

    // ---- the history ----

    private static IEnumerable<MediumTrace> VolumeTraces(Observed m, IReadOnlyDictionary<string, string>? origins)
    {
        MediumTrace One(TimelineEvent e, string meaning) => new(T(e)!.Value, TraceSource(e), meaning, origins?.GetValueOrDefault(e.EvidenceId) ?? "", e);
        foreach (var s in m.Stays)
        {
            if (s.From is not null) yield return One(s.Mount!, Mounted(m, s) + (s.End is null ? "; demontarea nu este în jurnal" : ""));
            if (s.To is not null) yield return One(s.End!, Released(s) + (s.Mount is null ? "; montarea nu este în jurnal" : ""));
            if (s.FreeLast is { } last && T(last) is not null && FreeSpaceText(s) is { Length: > 0 } free) yield return One(last, free);
        }
        // of the mounts that are not told one by one, only what makes the first and the last trace of the medium true
        foreach (var e in m.StayEdges.Except(m.Stays.SelectMany(s => s.Rows)))
            yield return One(e, NtfsVolumeLog.Read(e)?.Id switch { NtfsVolumeLog.Mounted => "montat", NtfsVolumeLog.FreeSpace => "era montat (rezumatul spațiului liber)", _ => "demontat" }
                + $"; {(ReferenceEquals(e, m.StayEdges[0]) ? "prima" : "ultima")} înregistrare a lui în acest jurnal");
    }

    /// <summary>„montat ca E:, eticheta „DATE””; a serial that two devices share is said, with the model that this log writes.</summary>
    private static string Mounted(Observed m, VolumeStay s) => $"{PlainMounted(s)}{(OtherModel(m, s) ? $", pe „{s.What.Model}”, care are aceeași serie" : "")}";

    private static string PlainMounted(VolumeStay s) => $"montat {(s.What.Letter.Length > 0 ? "ca " + s.What.Letter : "fără literă")}{(s.What.Label.Length > 0 ? $", eticheta „{s.What.Label}”" : "")}";

    private static bool OtherModel(Observed m, VolumeStay s) => OtherModel(m, s.What.Model);

    private static bool OtherModel(Observed m, string model)
    {
        static string Bare(string name) => new([.. PlainName(name).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant)]);
        var (known, here) = (Bare(m.Label), Bare(model));
        return known.Length > 0 && here.Length > 0 && !known.Contains(here, StringComparison.Ordinal) && !here.Contains(known, StringComparison.Ordinal);
    }

    private static string Released(VolumeStay s)
    {
        var after = s.ClockWentBack ? "; ceasul stației a fost dat înapoi între timp, deci durata nu se poate spune" : s is { From: { } from, To: { } to } ? $", după {PlainPhrases.Duration(to - from)}" : "";
        var who = s.Program.Length == 0 ? "unui program" : s.Program.Equals("System", StringComparison.OrdinalIgnoreCase) ? "Windows (System)" : $"programului „{s.Program}”";
        if (s.OnlyBegun && !s.PulledOut) return $"demontare începută{(s.Program.Length > 0 ? $" la cererea {who}" : "")}{after}; sfârșitul ei nu este în jurnal";
        return s.Reason.ToUpperInvariant() switch
        {
            "SURPRISE REMOVAL" => "scos fără eliminare în siguranță sau cu legătura pierdută" + after,
            "EXPLICIT LOCK" => $"eliberat la cererea {who}, care a blocat întâi volumul (eliminare în siguranță sau formatare)" + after,
            "USER REQUEST" => $"eliberat la cererea {who}" + after,
            "" => "demontat" + after,
            _ => $"demontat, cu motivul „{s.Reason}”" + after,
        };
    }

    /// <summary>The last mount in the sentence for a person, without names of logs or of programs; empty when the medium has none with an hour.</summary>
    private static string LastStayStory(Observed m)
    {
        if (m.Stays.LastOrDefault(s => s.From is not null) is not { } s) return "";
        var end = s.To is null || s.OnlyBegun && !s.PulledOut ? "; ora la care a fost eliberat nu este în jurnal"
            : s.ClockWentBack ? "; ceasul stației a fost dat înapoi înainte de demontare, deci durata nu se poate spune"
            : (s.PulledOut ? " și scos fără eliminare în siguranță (sau cu legătura pierdută)" : s.Reason is NtfsVolumeLog.Locked or NtfsVolumeLog.Asked ? " și eliberat la cererea unui program" : " și demontat")
              + $" după {PlainPhrases.Duration(s.To!.Value - s.From!.Value)}";
        return $"; volumul lui NTFS a fost {(m.StayCount > 1 ? $"montat {PlainPhrases.Times(m.StayCount)}, ultima dată" : "montat")}{PlainMounted(s)["montat".Length..]}, {PlainMoment(s.From!.Value)}{end}";
    }

    /// <summary>What the history cannot show because of this log; empty when no row of it was used.</summary>
    private static string[] VolumeLogLimits(Observed m) => m.Stays.Count == 0 ? [] :
    [
        "Un volum se montează și la pornirea stației sau după o formatare, fără ca cineva să conecteze suportul. " + NtfsVolumeLog.OnlyNtfs,
        .. m.StayCount > m.Stays.Count ? new[] { $"Jurnalul are {RoText.Count(m.StayCount, "montare", "montări")} ale acestui suport; aici sunt ultimele {RoText.Number(m.Stays.Count)}, celelalte sunt în cronologie." } : [],
        .. m.VolumeMediaLeftOut > 0 ? new[] { $"Jurnalul numește încă {RoText.Count(m.VolumeMediaLeftOut, "dispozitiv", "dispozitive")} pe care nicio altă sursă nu le cunoaște; sunt numai în cronologie." } : [],
    ];

    // ---- a device that the registry no longer knows ----

    /// <summary>The mounts that show a USB disk with an hour. With several computers in the case the registry can be of another one than the log, so nothing is said.</summary>
    private static IEnumerable<TimelineEvent> LoggedMounts(Ctx c, Observed m) => c.Stations.Several ? [] : m.Stays.Where(s => s.What.Bus == 7 && s.From is not null).Select(s => s.Mount!);

    private static string LogOf(TimelineEvent e) => NtfsVolumeLog.Is(e) ? VolumeLogChannel : "Partition/Diagnostic 1006";

    /// <summary>„jurnalul Partition/Diagnostic 1006”, „jurnalul Ntfs/Operational 4” or both.</summary>
    private static string LogsOf(IEnumerable<TimelineEvent> logged) => logged.Select(LogOf).Distinct().Order(StringComparer.Ordinal).ToList() switch
    {
        [var one] => "jurnalul " + one, [_, _] => $"jurnalele Partition/Diagnostic 1006 și {VolumeLogChannel}", _ => "jurnalul Partition/Diagnostic 1006",
    };

    /// <summary>Why a device that the volume log knows can miss from the registry without anybody having cleaned it.</summary>
    private static string[] MissingKeyExplanations(IEnumerable<TimelineEvent> logged) => !logged.Any(NtfsVolumeLog.Is) ? [] :
    [
        "O actualizare mare de Windows reface cheile dispozitivelor: jurnalul poate cunoaște un dispozitiv vechi pe care registrul de acum nu îl mai are.",
        "Registrul poate ține același dispozitiv cu altă serie: o carcasă sau o stație de andocare dă uneori jurnalului seria discului din ea, iar un dispozitiv fără serie proprie primește în registru una făcută de Windows.",
    ];

    // ---- the free space ----

    private static void AddFreeSpace(IEnumerable<Observed> media, List<VolumeRow> read, Dictionary<(string Host, string Stay), VolumeStay> byNumber)
    {
        var lettered = media.SelectMany(m => m.Stays).Where(s => s.What.Letter.Length > 0 && s is { From: not null, To: not null, ClockWentBack: false }).ToLookup(s => (s.Host.ToUpperInvariant(), s.What.Letter));
        foreach (var (e, r) in read)
        {
            if (r.Id != NtfsVolumeLog.FreeSpace || r.System || T(e) is not { } at) continue;
            var host = e.Host.ToUpperInvariant();
            var stay = r.Stay.Length > 0 ? byNumber.GetValueOrDefault((host, r.Stay)) : r.Letter.Length > 0 ? lettered[(host, r.Letter)].FirstOrDefault(s => s.Covers(at)) : null;
            if (stay is null || NtfsVolumeLog.Free(n => e.Fields.GetValueOrDefault(n)) is null) continue;
            if (stay.FreeFirst is null || at < T(stay.FreeFirst)) stay.FreeFirst = e;
            if (stay.FreeLast is null || at > T(stay.FreeLast)) stay.FreeLast = e;
        }
    }

    /// <summary>One sentence for the whole time a volume was mounted: what the first and the last summary of its free space prove, and what they do not say. Empty when nothing changed.</summary>
    private static string FreeSpaceText(VolumeStay s)
    {
        if (s.FreeFirst is not { } first || s.FreeLast is not { } last) return "";
        static (long Low, long High) Of(TimelineEvent e) => NtfsVolumeLog.Free(n => e.Fields.GetValueOrDefault(n))!.Value;
        var (a, b) = (Of(first), Of(last));
        const string Unsaid = "; jurnalul nu arată ce s-a scris sau s-a șters, cine a făcut-o și nici dacă volumul a fost formatat";
        if (ReferenceEquals(first, last) || T(first) == T(last))
            return a.Low == a.High ? "" : $"spațiul liber a variat cu aproximativ {DeviceText.BinaryBytes(a.High - a.Low)} înainte de {CaseClock.At(T(last))}{Unsaid}";
        if (a == b && a.Low == a.High) return "";
        var span = $"între {CaseClock.At(T(first))} și {CaseClock.At(T(last))}";
        // a summary says the least and the most free space since the one before it, not the space at its hour: only two summaries that have no value in common prove a change, and only by the
        // distance between them. The texts of Windows are rounded, so from them no change is measured
        bool exact = Exact(first) && Exact(last);
        if (exact && b.High < a.Low) return $"spațiul liber a scăzut cu cel puțin {AtLeast(a.Low - b.High)} {span}{Unsaid}";
        if (exact && b.Low > a.High) return $"spațiul liber a crescut cu cel puțin {AtLeast(b.Low - a.High)} {span}{Unsaid}";
        return $"spațiul liber a fost {Between(a)} la primul rezumat și {Between(b)} la ultimul ({span}){Unsaid}";

        static bool Exact(TimelineEvent e) => NtfsVolumeLog.Free(n => n.EndsWith("Str", StringComparison.Ordinal) ? null : e.Fields.GetValueOrDefault(n)) is not null;
        static string Between((long Low, long High) of) => (DeviceText.BinaryBytes(of.Low), DeviceText.BinaryBytes(of.High)) is var (low, high) && low == high ? $"de aproximativ {low}" : $"între {low} și {high}";
    }

    /// <summary>A size rounded down to what is shown, so that „cel puțin” stays true.</summary>
    private static string AtLeast(long bytes)
    {
        decimal unit = bytes >= 1L << 40 ? 1L << 40 : bytes >= 1L << 30 ? 1L << 30 : bytes >= 1L << 20 ? 1L << 20 : bytes >= 1L << 10 ? 1L << 10 : 0;
        return DeviceText.BinaryBytes(unit == 0 ? bytes : (long)decimal.Ceiling(decimal.Floor((decimal)bytes * 10 / unit) * unit / 10));
    }
}
