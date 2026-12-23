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

    private readonly record struct VolumeRow(TimelineEvent Event, NtfsVolumeRecord What);

    /// <summary>Adds the volumes of the log to the media found so far; called once the other sources were read, because a serial they know decides for a bus that says nothing.</summary>
    private static void AddVolumes(Dictionary<string, Observed> map, List<TimelineEvent> rows)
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
        foreach (var m in stays.Keys)
        {
            AddArrivals(m);
            // only a dismount is known: no hour at which the medium was certainly there to be cited, so it stays in the timeline alone
            if (m.Events.Count == 0) map.Remove(m.Key);
        }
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
        var arrivals = m.Events.Where(e => T(e) is not null && !IsInstall(e) && !e.TimeSemantics.Contains("removal", StringComparison.OrdinalIgnoreCase)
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

    /// <summary>
    /// The volume log shows that the letter was not of this medium at that time: it was mounted with another one, it had been released and did not come back, or another medium had the letter.
    /// The letter in the registry is only the last one; a file is then given to no medium.
    /// </summary>
    internal static bool LetterDenied(IEnumerable<Observed> media, Observed m, string letter, DateTimeOffset at)
    {
        bool Has(VolumeStay s) => s.What.Letter.Length > 0 && s.What.Letter[0] == letter[0];
        if (letter.Length == 0) return false;
        if (media.Any(x => !ReferenceEquals(x, m) && x.Stays.Any(s => Has(s) && s.Covers(at)))) return true;
        if (m.Stays.Count == 0 || m.Stays.Any(s => Has(s) && s.Covers(at))) return false;
        if (m.Stays.Any(s => s.What.Letter.Length > 0 && !Has(s) && s.Covers(at))) return true;
        // released before the use, and neither mounted nor connected again until then
        var released = m.Stays.Where(s => Has(s) && s.To <= at).Select(s => s.To!.Value).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        return released > DateTimeOffset.MinValue && !m.Stays.Any(s => Has(s) && s.From >= released && s.From <= at) && !ConnectionTimes(m).Any(t => t > released && t <= at);
    }

    /// <summary>The volume log shows which letter the medium got at this arrival, and it is another one: the medium did not take this letter from the one that had it.</summary>
    private static bool TookOtherLetter(Observed m, string letter, DateTimeOffset arrival)
    {
        var there = m.Stays.Where(s => s.What.Letter.Length > 0 && s.From is { } from && (from - arrival).Duration() <= OneArrival).ToList();
        return there.Count > 0 && letter.Length > 0 && there.All(s => s.What.Letter[0] != letter[0]);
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
    }

    /// <summary>„montat ca E:, eticheta „DATE””; a serial that two devices share is said, with the model that this log writes.</summary>
    private static string Mounted(Observed m, VolumeStay s) => $"{PlainMounted(s)}{(OtherModel(m, s) ? $", pe „{s.What.Model}”, care are aceeași serie" : "")}";

    private static string PlainMounted(VolumeStay s) => $"montat {(s.What.Letter.Length > 0 ? "ca " + s.What.Letter : "fără literă")}{(s.What.Label.Length > 0 ? $", eticheta „{s.What.Label}”" : "")}";

    private static bool OtherModel(Observed m, VolumeStay s)
    {
        static string Bare(string name) => new([.. PlainName(name).Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant)]);
        var (known, here) = (Bare(m.Label), Bare(s.What.Model));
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

    /// <summary>One sentence for the whole time a volume was mounted: how its free space changed between the first and the last summary, and what that does not say. Empty when nothing changed.</summary>
    private static string FreeSpaceText(VolumeStay s)
    {
        if (s.FreeFirst is not { } first || s.FreeLast is not { } last) return "";
        static (long Low, long High) Of(TimelineEvent e) => NtfsVolumeLog.Free(n => e.Fields.GetValueOrDefault(n))!.Value;
        var (a, b) = (Of(first), Of(last));
        const string Unsaid = "; jurnalul nu arată ce s-a scris sau s-a șters, cine a făcut-o și nici dacă volumul a fost formatat";
        if (ReferenceEquals(first, last) || T(first) == T(last))
            return a.Low == a.High ? "" : $"spațiul liber a variat cu aproximativ {DeviceText.BinaryBytes(a.High - a.Low)} înainte de {CaseClock.At(T(last))}{Unsaid}";
        var span = $"între {CaseClock.At(T(first))} și {CaseClock.At(T(last))}";
        if (a == b) return a.Low == a.High ? "" : $"spațiul liber a rămas între {DeviceText.BinaryBytes(a.Low)} și {DeviceText.BinaryBytes(a.High)}, {span}{Unsaid}";
        // the two summaries are of different hours: from the most of the first to the least of the last the space did fall, and the other way round it did grow
        if (b.Low <= a.Low && b.High <= a.High) return $"spațiul liber a scăzut cu aproximativ {DeviceText.BinaryBytes(a.High - b.Low)} {span}{Unsaid}";
        if (b.Low >= a.Low && b.High >= a.High) return $"spațiul liber a crescut cu aproximativ {DeviceText.BinaryBytes(b.High - a.Low)} {span}{Unsaid}";
        return $"spațiul liber a variat între {DeviceText.BinaryBytes(Math.Min(a.Low, b.Low))} și {DeviceText.BinaryBytes(Math.Max(a.High, b.High))}, {span}{Unsaid}";
    }
}
