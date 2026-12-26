using System.Globalization;
using System.Numerics;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.FileSystem;

/// <summary>
/// What each program used, from the SRUM table „Application Resource Usage”: about once an hour Windows writes, for every program and account, the processor cycles it used and the bytes it read
/// from and wrote to the disk. A timeline row for every hour of every program would bury the rest of the case, so the rows are summed here: one row per program, account and day (UTC).
/// A row does not say which files were read or written, when the program was started, or that a person used it: foreground and background are how Windows splits its own counters.
/// The database is evidence: a counter that is missing or negative is not added, a sum never wraps, a date outside the calendar of SRUM is counted and never placed on the timeline, names are cleaned
/// and cut, and the memory depends on the number of groups (<see cref="MaxGroups"/>), not on the number of rows. Every limit that is reached is said in a gap.
/// </summary>
public sealed class SrumResourceUse
{
    public const string EventSource = "SRUM resurse";
    public const string Provider = "SRUM Application Resource Usage";
    public const string Table = "{D10CA2FE-6FCF-4F6D-848E-B2E99266FA89}";
    /// <summary>Most (program, account, day) groups that get a row. A station keeps 30 to 60 days with a few hundred programs a day.</summary>
    public const int MaxGroups = 50_000;
    private const int MaxPathChars = 1024, MaxNameChars = 256, MaxAccountChars = 200;

    /// <summary>The time of a row whose program used the processor that day. Only such a row says that the program ran (<see cref="Ran"/>).</summary>
    internal const string WorkedTime = "sfârșitul primei ore din zi în care programul a folosit procesorul (contoare SRUM pe oră), nu ora pornirii";
    private const string SeenTime = "sfârșitul primei ore din zi în care programul apare în contoarele SRUM";

    /// <summary>One record of the table, as it is written: about one hour of one program under one account. Null = the column has no value in that record.</summary>
    public readonly record struct Hour(double? OleTime, int? AppId, int? UserId, long? ForegroundCycles, long? BackgroundCycles,
        long? ForegroundRead, long? ForegroundWritten, long? BackgroundRead, long? BackgroundWritten);

    private readonly record struct Key(int? App, int? User, int Day);

    private sealed class Sum
    {
        public DateTime First = DateTime.MaxValue, Last = DateTime.MinValue;
        public DateTime? FirstWorked;
        /// <summary>One bit for each hour of the day: two records of the same hour are one hour.</summary>
        public uint Hours;
        public long Records, ForegroundCycles, BackgroundCycles, ForegroundRead, ForegroundWritten, BackgroundRead, BackgroundWritten;
        /// <summary>Something was left out of the sum, so what Windows counted is at least what is shown.</summary>
        public bool MoreCycles, MoreForegroundRead, MoreForegroundWritten, MoreBackgroundRead, MoreBackgroundWritten;
    }

    private readonly Dictionary<Key, Sum> _days = [];
    private readonly Sum _others = new();
    private readonly int _maxGroups;
    private readonly SrumDates _dates;
    private long _badCounters;
    private bool _anyBytes;

    /// <param name="collectedUtc">When the database was collected (<see cref="SrumDates"/>).</param>
    public SrumResourceUse(DateTimeOffset collectedUtc = default) : this(MaxGroups, collectedUtc) { }

    /// <param name="analysedUtc">When it is read; null = now (<see cref="SrumDates"/>).</param>
    internal SrumResourceUse(int maxGroups, DateTimeOffset collectedUtc, DateTimeOffset? analysedUtc = null)
    {
        _maxGroups = maxGroups;
        _dates = new SrumDates(collectedUtc, analysedUtc);
    }

    /// <summary>Records given to <see cref="Add"/>, with a usable time or not.</summary>
    public long Records { get; private set; }

    /// <summary>Why the table could not be read to its end, in the words of the reader; "" when it was.</summary>
    public string Error { get; set; } = "";

    /// <summary>The id table of the same database: programs as text, accounts as SID.</summary>
    public IReadOnlyDictionary<int, string> Names { get; set; } = new Dictionary<int, string>();

    /// <summary>True for a row that says the program used the processor that day, so it ran. When it was started and by whom is not known from it.</summary>
    public static bool Ran(TimelineEvent e) => e.Source == EventSource && e.TimeSemantics == WorkedTime;

    public void Add(Hour h)
    {
        Records++;
        if (_dates.Of(h.OleTime) is not { } at) return;
        var key = new Key(h.AppId, h.UserId, SrumDates.DayOf(at).DayNumber);
        if (!_days.TryGetValue(key, out var g))
        {
            if (_days.Count < _maxGroups) _days.Add(key, g = new Sum());
            else g = _others;
        }
        g.Records++;
        if (at < g.First) g.First = at;
        if (at > g.Last) g.Last = at;
        g.Hours |= 1u << at.Hour;
        if ((h.ForegroundCycles > 0 || h.BackgroundCycles > 0) && !(at >= g.FirstWorked)) g.FirstWorked = at;
        g.MoreCycles |= !AddTo(ref g.ForegroundCycles, h.ForegroundCycles) | !AddTo(ref g.BackgroundCycles, h.BackgroundCycles);
        g.MoreForegroundRead |= !AddTo(ref g.ForegroundRead, h.ForegroundRead);
        g.MoreForegroundWritten |= !AddTo(ref g.ForegroundWritten, h.ForegroundWritten);
        g.MoreBackgroundRead |= !AddTo(ref g.BackgroundRead, h.BackgroundRead);
        g.MoreBackgroundWritten |= !AddTo(ref g.BackgroundWritten, h.BackgroundWritten);
        _anyBytes |= h.ForegroundRead > 0 || h.BackgroundRead > 0 || h.ForegroundWritten > 0 || h.BackgroundWritten > 0;
    }

    /// <summary>False when the sum is less than what was counted: the value is missing or negative (not added), or the sum stopped at the largest number.</summary>
    private bool AddTo(ref long sum, long? value)
    {
        if (value is not { } v || v < 0) { _badCounters++; return false; }
        (sum, bool whole) = Plus(sum, v);
        return whole;
    }

    private static (long Sum, bool Whole) Plus(long a, long b) => b > long.MaxValue - a ? (long.MaxValue, false) : (a + b, true);

    /// <summary>The rows of the timeline and what has to be said about them.</summary>
    public void Emit(EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct = default)
    {
        var programs = new Dictionary<int, (string Name, string Path)>();   // a name can have 32,000 characters: it is cleaned once, not once a day
        foreach (var (key, g) in _days)
        {
            ct.ThrowIfCancellationRequested();
            (string Name, string Path) program = ("", "");
            if (key.App is int app && !programs.TryGetValue(app, out program)) programs[app] = program = ProgramOf(Names.GetValueOrDefault(app, ""));
            sink.Add(Row(item, key, g, program, key.User is int user ? RemoteToolLogText.Sane(Names.GetValueOrDefault(user, ""), MaxAccountChars) : ""));
            result.Records++;
        }
        result.MalformedRecords += (int)Math.Min(_dates.Refused, int.MaxValue - result.MalformedRecords);
        AddGaps(result);
    }

    private TimelineEvent Row(EvidenceItem item, Key key, Sum g, (string Name, string Path) program, string account)
    {
        var at = g.FirstWorked ?? g.First;
        int hours = BitOperations.PopCount(g.Hours);
        var who = (program.Name.Length > 0 ? "programul " + program.Name : Unnamed("un program", key.App)) + ", " + (account.Length > 0 ? "contul " + account : Unnamed("un cont", key.User));
        return new TimelineEvent
        {
            Time = Timestamp.FromUtc(at, at.ToString("o"), "SRUM OLE date (interval end)"), TimeSemantics = g.FirstWorked is null ? SeenTime : WorkedTime,
            TimeUncertainty = "Rândul adună orele începute într-o zi (UTC): programul a lucrat undeva în orele numărate.",
            Source = EventSource, EvidenceId = item.EvidenceId, Provider = Provider, User = account, Process = program.Name, Path = program.Path,
            Summary = $"SRUM: {who}: prezent {(hours == 1 ? "într-o oră" : $"în {RoText.Count(hours, "oră", "ore")}")}, {Between(g)} (UTC){(g.FirstWorked is not null ? "" : g.MoreCycles ? ", timp de procesor necunoscut" : ", fără timp de procesor")}; {Volumes(g)} (contoarele Windows pe oră, nu momentul rulării)",
            TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
            Locator = $"{Table}/AppId={Id(key.App)}/UserId={Id(key.User)}/ts={g.First:o}",
            Fields =
            {
                ["AppId"] = Id(key.App), ["UserId"] = Id(key.User), ["Day"] = DateOnly.FromDayNumber(key.Day).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["Hours"] = Text(hours), ["Records"] = Text(g.Records), ["FirstHourUtc"] = Utc(g.First), ["LastHourUtc"] = Utc(g.Last),
                ["ForegroundBytesRead"] = Text(g.ForegroundRead), ["ForegroundBytesWritten"] = Text(g.ForegroundWritten),
                ["BackgroundBytesRead"] = Text(g.BackgroundRead), ["BackgroundBytesWritten"] = Text(g.BackgroundWritten),
                ["ForegroundCycleTime"] = Text(g.ForegroundCycles), ["BackgroundCycleTime"] = Text(g.BackgroundCycles),
                ["AtLeast"] = g.MoreCycles || g.MoreForegroundRead || g.MoreForegroundWritten || g.MoreBackgroundRead || g.MoreBackgroundWritten ? "da" : "nu",
            },
        };
    }

    private string Volumes(Sum g)
    {
        // Windows Server 2019 and 2022 write 0 everywhere: „a citit 0 B” would be false there
        if (!_anyBytes) return "volumele citite și scrise pe disc nu se știu, în această bază niciun contor de octeți nu este mai mare decât 0";
        var (read, wholeRead) = Plus(g.ForegroundRead, g.BackgroundRead);
        var (written, wholeWritten) = Plus(g.ForegroundWritten, g.BackgroundWritten);
        var all = Both(read, g.MoreForegroundRead || g.MoreBackgroundRead || !wholeRead, written, g.MoreForegroundWritten || g.MoreBackgroundWritten || !wholeWritten) + " pe disc";
        if (read == 0 && written == 0) return all;
        return all + (g.ForegroundRead == 0 && g.ForegroundWritten == 0 && !g.MoreForegroundRead && !g.MoreForegroundWritten ? ", totul în fundal"
            : ", din care în prim-plan " + Both(g.ForegroundRead, g.MoreForegroundRead, g.ForegroundWritten, g.MoreForegroundWritten));
    }

    private static string Both(long read, bool moreRead, long written, bool moreWritten) => $"a citit {Amount(read, moreRead)} și a scris {Amount(written, moreWritten)}";

    private static string Amount(long bytes, bool more) => !more ? Size(bytes) : bytes == 0 ? "un volum necunoscut" : "cel puțin " + Size(bytes);

    private static string Size(long bytes) => bytes < 1_000_000 ? RoText.Number(bytes) + " B" : DeviceText.Bytes(bytes);

    private static string Unnamed(string what, int? index) => index is int i ? $"{what} fără nume în bază (indicele {i})" : $"{what} neidentificat (înregistrarea nu spune care)";

    private static string Id(int? index) => index is int i ? i.ToString(CultureInfo.InvariantCulture) : "";
    private static string Text(long n) => n.ToString(CultureInfo.InvariantCulture);
    private static string Day(DateTime utc) => utc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    /// <summary>From the start of the first hour to the end of the last one: all that was counted is inside, also when the last hour ended after midnight.</summary>
    private static string Between(Sum g)
    {
        DateTime from = SrumDates.Began(g.First), to = g.Last;
        return $"între {Minute(from)} și {(from.Date == to.Date ? to.ToString("HH:mm", CultureInfo.InvariantCulture) : Minute(to))}";
    }
    private static string Minute(DateTime utc) => utc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
    private static string Utc(DateTime utc) => utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>
    /// The name for the reader, and the path when the text is one. A service host is written „!!svchost.exe!date!checksum![group] [service]”: the name and the group say something, the date and the checksum
    /// of the file do not. A Store application is written with the name of its package, which is left as it is.
    /// </summary>
    public static (string Name, string Path) ProgramOf(string written)
    {
        var s = written.Trim();
        if (s.StartsWith("!!", StringComparison.Ordinal))
        {
            var parts = s[2..].Split('!', 4);
            var name = RemoteToolLogText.Sane(parts.Length == 4 ? parts[0].Trim() + " " + parts[3].Trim() : parts[0], MaxNameChars);
            return (name.Length > 0 ? name : RemoteToolLogText.Sane(s, MaxNameChars), "");
        }
        if (!s.Contains('\\')) return (RemoteToolLogText.Sane(s, MaxNameChars), "");
        // the path stays as it was written, like that of BAM or Amcache (the CSV, HTML and PDF writers clean every text): a rule has to see a hidden mark (U+202E) where it stands in the name. One that is too long is cut
        var clean = RemoteToolLogText.Sane(s, MaxPathChars);
        return (RemoteToolLogText.Sane(WinPath.GetFileName(s), MaxNameChars) is { Length: > 0 } file ? file : clean, s.Length > MaxPathChars ? clean : s);
    }

    private void AddGaps(ParseResult result)
    {
        const string Lost = "Nu se știe din SRUM în ce zile a lucrat fiecare program și cât a citit și a scris pe disc", Alternative = "Prefetch, BAM și jurnalul Securitate (evenimentul 4688) pentru programele rulate";
        void Gap(string reason, string impact, string alternative, string recoverable) => result.Gaps.Add(new EvidenceGap(Provider, EvidenceStatus.Partial, reason, impact, alternative, recoverable));

        if (Error.Length > 0)
            Gap(Records == 0 ? $"sursă lipsă: tabela {Provider} {Table}, de ce lipsește: {Error}"
                    : $"tabela {Provider} {Table} a fost citită numai în parte ({RoText.Count(Records, "înregistrare", "înregistrări")}): {Error}",
                Records == 0 ? Lost : "Zilele și programele din partea necitită lipsesc, iar volumele celorlalte pot fi mai mici decât cele reale", Alternative, "Posibil");
        else if (Records == 0) Gap($"tabela {Provider} {Table} există, dar nu are nicio înregistrare", Lost, Alternative, "Nu");
        if (_dates.Refused > 0)
            Gap($"{RoText.Count(_dates.Refused, "înregistrare are", "înregistrări au")} o oră care nu poate fi reală și nu {(_dates.Refused == 1 ? "a fost numărată" : "au fost numărate")}: {_dates.Kinds}",
                "Orele și volumele acelor înregistrări lipsesc din totalurile pe zi; dacă ceasul stației a fost greșit, ele pot fi reale, dar din altă zi; dacă era dat înapoi la colectare, datele lor pot fi cele bune", "Fișierul SRUDB.dat din caz, citit cu alt instrument; " + Alternative, "Posibil");
        if (_badCounters > 0)
            Gap($"{RoText.Count(_badCounters, "contor este negativ sau lipsește", "contoare sunt negative sau lipsesc")} din înregistrări și nu {(_badCounters == 1 ? "a fost adunat" : "au fost adunate")}",
                "La programele lor volumul real poate fi mai mare decât cel scris în cronologie", "O copie SRUDB.dat dintr-o copie de umbră din aceeași perioadă", "Posibil");
        if (_days.Count > 0 && !_anyBytes)
            Gap("niciun contor de octeți din bază nu este mai mare decât 0 (așa arată, de exemplu, o bază SRUM de pe Windows Server 2019 sau 2022)",
                "Cât a citit și a scris fiecare program pe disc nu se poate lua din SRUM; nu înseamnă că programele nu au citit sau nu au scris nimic", "Jurnalul USN și $MFT pentru fișierele schimbate", "Nu");
        if (_others.Records > 0)
            Gap($"peste {RoText.Count(_maxGroups, "grupă", "grupe")} de program, cont și zi; {RoText.Count(_others.Records, "înregistrare", "înregistrări")} din {Day(_others.First)} – {Day(_others.Last)} (UTC) " +
                $"{(_others.Records == 1 ? "este adunată" : "sunt adunate")} la „altele”: {Volumes(_others)}", "Programele de la „altele” nu au rând în cronologie", "Fișierul SRUDB.dat din caz, citit cu alt instrument", "Da");
    }
}
