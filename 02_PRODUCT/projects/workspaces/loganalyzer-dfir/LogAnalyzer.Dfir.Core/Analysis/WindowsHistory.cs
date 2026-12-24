using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>One installation of Windows: what it was and since when; <paramref name="At"/> is null when the registry has no date that can be used.</summary>
public sealed record WindowsInstall(string Name, DateTimeOffset? At, bool Disputed, string EvidenceId);

/// <summary>The present installation and those before it, for one computer (one folder of hives).</summary>
public sealed record WindowsStation(WindowsInstall? Now, IReadOnlyList<WindowsInstall> Before);

/// <summary>
/// When Windows was installed and updated, from the rows of <see cref="WindowsHistoryReader"/>, for the sentences about traces that are missing. A big update rebuilds Prefetch, the event
/// logs, setupapi.dev.log, the keys of the USB devices and the cache of the scheduled tasks; it leaves SRUM, the change journal and <c>$MFT</c>. So what is missing from before it is not a
/// sign of cleaning. The date is a value of the registry, which can be written: it changes an appreciation only when another trace confirms it (<see cref="WindowsRefresh.SupportedBy"/>).
/// </summary>
public sealed class WindowsHistory
{
    public static readonly WindowsHistory None = new([], null);

    /// <summary>One per computer; empty when no hive gave these facts (an older case).</summary>
    public IReadOnlyList<WindowsStation> Stations { get; }

    /// <summary>The last installation or big update of the only computer of the case; null when it cannot be told: no usable date, values that contradict each other, several computers.</summary>
    public WindowsRefresh? Last { get; }

    private WindowsHistory(IReadOnlyList<WindowsStation> stations, WindowsRefresh? last) => (Stations, Last) = (stations, last);

    public static WindowsHistory From(IReadOnlyList<TimelineEvent> events, IEnumerable<EvidenceItem> evidence)
    {
        var rows = events.Where(e => e.Source == WindowsHistoryReader.EventSource).ToList();
        if (rows.Count == 0) return None;
        var items = evidence.GroupBy(e => e.EvidenceId, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        string Label(string id) => items.GetValueOrDefault(id) is { } i ? EvidenceOrigin.Label(i) : "";
        string Folder(string id) => items.GetValueOrDefault(id) is { } i ? WinPath.GetDirectoryName(i.OriginalPath) ?? "" : "";
        static WindowsInstall Of(TimelineEvent e) => new(e.Provider, e.Time.Utc, e.TimeSemantics == WindowsHistoryReader.Disputed, e.EvidenceId);
        static bool IsNow(TimelineEvent e) => e.Locator.StartsWith(WindowsHistoryReader.CurrentHive + @"\", StringComparison.Ordinal);

        var stations = new List<WindowsStation>();
        // the hives of one computer lie in one folder; two different present installations in it are two computers whose files were put together
        foreach (var folder in rows.Where(e => Label(e.EvidenceId).Length == 0).GroupBy(e => Folder(e.EvidenceId), StringComparer.OrdinalIgnoreCase))
        {
            var now = folder.Where(IsNow).Select(Of).DistinctBy(i => (i.Name, i.At)).ToList();
            var before = Ordered(folder.Where(e => !IsNow(e)).Select(Of));
            if (now.Count <= 1) stations.Add(new(now.FirstOrDefault(), before));
            else stations.AddRange(now.Select(n => new WindowsStation(n, [])));
        }
        // an older copy of the registry (Windows.old, a shadow copy) is of the same computer when there is only one: it may remember an installation that the present hives do not
        if (stations.Count == 1 && stations[0] is { Now: { At: { } since } } only)
            stations[0] = only with { Before = Ordered(only.Before.Concat(rows.Where(e => Label(e.EvidenceId).Length > 0).Select(Of).Where(i => i.At is { } t && t < since))) };
        // the journal and the file table of the volume of Windows, as the collector names them; one brought from elsewhere, or of another volume, tells nothing of this Windows
        bool OfWindowsVolume(string id) => items.GetValueOrDefault(id) is { } i && (i.Source == "USN:C" || i.Source == "NtfsMetadata" && i.OriginalPath.StartsWith(@"C:\", StringComparison.OrdinalIgnoreCase));
        return new(stations, LastOf(stations, events, Label, OfWindowsVolume));
    }

    /// <summary><see cref="Last"/> of a case that is shown; null, so that nothing is lowered, when its list of evidence cannot be read: then nothing tells which hive is of the present Windows.</summary>
    public static WindowsRefresh? LastFor(CaseWorkspace ws, IReadOnlyList<TimelineEvent> events)
    {
        try { return From(events, ws.LoadEvidence()).Last; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { return null; }
    }

    /// <summary>The newest first, each once; those without a date at the end.</summary>
    private static List<WindowsInstall> Ordered(IEnumerable<WindowsInstall> of) => of.DistinctBy(i => (i.Name, i.At)).OrderByDescending(i => i.At ?? DateTimeOffset.MinValue).ToList();

    private static WindowsRefresh? LastOf(List<WindowsStation> stations, IReadOnlyList<TimelineEvent> events, Func<string, string> label, Func<string, bool> ofWindowsVolume)
    {
        if (stations is not [{ Now: { At: { } at, Disputed: false } now } station]) return null;
        // an installation „before” that is not older than the present one: the values do not agree with each other, so nothing is built on them
        if (station.Before.Any(b => b.At >= at) || new RecordStations(events).Several) return null;
        var (by, until, contradicted) = WindowsRefresh.Support(events, now.EvidenceId, at, label, ofWindowsVolume);
        return new(at, station.Before.Count > 0, by) { Until = until, Contradicted = contradicted };
    }

    /// <summary>
    /// Findings from before the last update say that the traces missing beside them were rebuilt by it, so that nobody takes their absence for a cleaning.
    /// Not those about erased traces: what they show was seen, and the update changes nothing of it.
    /// </summary>
    public void Say(IReadOnlyList<Finding> findings)
    {
        if (Last is not { IsSupported: true } w) return;
        var limit = w.BesideAnAct;
        foreach (var f in findings.Where(f => w.Explains(f.LastSeenUtc ?? f.FirstSeenUtc) && !AboutErasedTraces(f) && !f.Limitations.Contains(limit))) f.Limitations = [.. f.Limitations, limit];
    }

    /// <summary>A Defender detection that is only older than the log (low) is not one of them: there the log is the one that begins later.</summary>
    private static bool AboutErasedTraces(Finding f) => !(f.RuleId == "DEF-HISTORY-ONLY" && f.Severity == Severity.Low) && (f.MitreTechniqueId.StartsWith("T1070", StringComparison.Ordinal) || f.Category == "Defense Evasion"
        || f.RuleId == Wp14Rules.DeletedTracesRuleId || f.RuleId.StartsWith("LOG-", StringComparison.Ordinal) || f.RuleId.StartsWith("USN-JOURNAL", StringComparison.Ordinal));

    /// <summary>„Windows 11 Pro 25H2 (26200) este pe stație din …; înainte a fost …”, one line per computer, for the place where the report describes the station.</summary>
    public IReadOnlyList<string> Lines(TimeZoneInfo? zone = null)
    {
        const int maxStations = 5, maxBefore = 3;
        var known = Stations.Where(s => s.Now is not null).ToList();
        string Told(WindowsInstall i, string since) => i.Name + (i.At is { } t ? $"{since}{CaseClock.At(t, zone)}{(i.Disputed ? " (dată contrazisă de valoarea scrisă alături în registru)" : "")}" : $"{since.TrimEnd()} o dată care nu poate fi citită din registru");
        var lines = known.Take(maxStations).Select(s =>
        {
            var before = string.Join(", ", s.Before.Take(maxBefore).Select(b => Told(b, ", din ")));
            if (s.Before.Count > maxBefore) before += $" și încă {RoText.CountFem(s.Before.Count - maxBefore, "instalare", "instalări")}";
            return (known.Count > 1 ? $"Registrul din proba {s.Now!.EvidenceId}: " : "") + Told(s.Now!, " este pe stație din ") +
                   (s.Before.Count == 0 ? "" : $"; înainte {(s.Before.Count == 1 ? "a fost" : "au fost")} {before}") + ". Datele sunt cele notate în registru.";
        }).ToList();
        if (known.Count > maxStations) lines.Add($"Registrul arată Windows instalat și pe {RoText.Count(known.Count - maxStations, "altă stație", "alte stații")}.");
        return lines;
    }
}

/// <summary>The last installation (or big update) of Windows and what other trace of those days confirms it; <paramref name="SupportedBy"/> is null when nothing does.</summary>
public sealed record WindowsRefresh(DateTimeOffset At, bool Updated, string? SupportedBy)
{
    public bool IsSupported => SupportedBy is not null;

    /// <summary>The moment that the confirming trace itself shows, never after <see cref="At"/>: a date written in the registry some hours after a real update would explain also what was deleted in those hours.</summary>
    internal DateTimeOffset Until { get; init; } = At;

    /// <summary>Most of the tasks of Windows were registered on other days: the date is contradicted, not only without a second trace.</summary>
    internal bool Contradicted { get; init; }

    /// <summary>A trace from before the installation, whose absence it explains. Nothing is explained by a date that no other trace confirms, and nothing that happened after it.</summary>
    public bool Explains(DateTimeOffset? trace) => IsSupported && trace < Until;

    /// <summary>
    /// A deletion that can be of Windows itself: in the Windows.old folder of the root, in the weeks in which Windows removes it. It does so ten days after the update (the first versions of Windows 10 after thirty), when the
    /// computer is on and nobody works at it; before that only somebody's order removes the folder.
    /// </summary>
    internal bool CanRemove(TimelineEvent e) => IsSupported && e.Time.Utc is { } t && t >= At + TimeSpan.FromDays(9) && t <= At + TimeSpan.FromDays(35) && InRoot(e, "Windows.old");

    /// <summary>„actualizat” only when the registry keeps the installation before this one, else „instalat” (a new computer, an image).</summary>
    public string Done => Updated ? "actualizat" : "instalat";

    /// <summary>
    /// A log whose oldest record is <paramref name="start"/> begins with the installation. The new Windows writes in its logs from its first start; the setup that follows, with its restarts, needs up to two hours on a
    /// slow disk, and the date of the registry and the trace that confirms it are written in that time. No more is allowed: a log emptied by hand the next day begins with record 1 too.
    /// </summary>
    public bool Begins(DateTimeOffset? start) => start >= Until - SetupTime && start <= Until + SetupTime;

    /// <summary>In the days of the date: near enough to tell that nothing confirms it. It explains nothing.</summary>
    internal bool Near(DateTimeOffset? start) => start >= At - SameDay && start <= At + 2 * SameDay;

    /// <summary>
    /// Why a log begins after the start of the period, as far as the installation explains it; "" when it does not: the period begins after it, or the log has records from before it. Only what is missing from before
    /// the installation is explained. A log that does not begin with record 1 lost its beginning since then; one that begins later with record 1 was emptied, or nothing was written in it until then: they look the same.
    /// </summary>
    internal string StartOf(DateTimeOffset oldest, DateTimeOffset periodFrom, long firstRecord)
    {
        if (!IsSupported || Until <= periodFrom || oldest < Until - SetupTime) return "";
        if (Begins(oldest) && firstRecord == 1) return Because("jurnalele Windows").TrimEnd('.');
        var (before, act) = Updated ? ("actualizării", "actualizarea") : ("instalării", "instalarea");
        return $"Windows a fost {Done} pe {CaseClock.At(At)}, iar atunci jurnalele încep din nou, ceea ce explică doar lipsa de dinaintea {before}; " + (firstRecord > 1
            ? "cea de după ea arată că jurnalul a fost suprascris (circular) sau golit"
            : $"de atunci până la prima înregistrare păstrată jurnalul nu are nimic, iar {act} nu explică acest gol: jurnalul a fost golit ori în acel timp nu s-a scris nimic în el");
    }

    /// <summary>
    /// „Windows a fost actualizat pe …; o astfel de actualizare reface …, deci lipsa de dinainte nu arată o curățare.”, with where the date comes from. An update comes by itself. An installation is an act of a person
    /// that takes the older traces away: what is missing is explained by it, and nobody is told that it shows no cleaning.
    /// </summary>
    /// <param name="what">What the update rebuilds, with the article: „jurnalele Windows”.</param>
    public string Because(string what) => Updated
        ? $"Windows a fost actualizat pe {CaseClock.At(At)}; o astfel de actualizare reface {what}, deci lipsa de dinainte nu arată o curățare. {Origin}"
        : $"Windows a fost instalat pe {CaseClock.At(At)}; la o instalare, {what} se fac din nou, deci lipsa de dinainte se explică prin instalare, dar {WhoUnknown}. {Origin}";

    /// <summary>What is always said beside an installation.</summary>
    internal const string WhoUnknown = "nu se vede aici cine a instalat Windows atunci și de ce";

    /// <summary>The short form, beside a log that begins with it.</summary>
    internal string LogsAnew => $"Windows a fost {Done} pe {CaseClock.At(At)}, iar atunci jurnalele încep din nou: lipsa de dinainte {(Updated ? "nu arată o curățare" : $"se explică prin instalare, dar {WhoUnknown}")}";

    /// <summary>Said beside what happened before the installation, which can be on the same day.</summary>
    internal string BesideAnAct =>
        $"Lipsa altor urme din acea zi {(Updated ? "nu arată o curățare" : $"se explică prin instalarea Windows, dar {WhoUnknown}")}: mai târziu, pe {CaseClock.At(At)}, Windows a fost {Done}, iar atunci jurnalele, fișierele Prefetch, setupapi.dev.log, cheile dispozitivelor USB și evidența activităților planificate se fac din nou. {Origin}";

    /// <summary>For a date that nothing else confirms: it is told, and nothing is built on it.</summary>
    public string Unconfirmed => $"În registru, Windows apare {Done} pe {CaseClock.At(At)}, dar " +
        (Contradicted ? "cele mai multe activități planificate ale Windows au fost înregistrate în alte zile, iar o actualizare sau o instalare le înregistrează din nou" : "nicio altă urmă din caz nu confirmă data") +
        "; o dată din registru poate fi schimbată, de aceea lipsa urmelor de dinainte nu este pusă pe seama ei.";

    private string Origin => $"Data este din registru (InstallDate) și o confirmă altă urmă: {SupportedBy}.";

    private static readonly TimeSpan SetupTime = TimeSpan.FromHours(2), SameDay = TimeSpan.FromDays(1), SetupDays = TimeSpan.FromDays(3);
    private const int MinTasks = 30, MinSetupFiles = 20;

    /// <summary>
    /// Another trace of the same days, left by Windows itself, and the moment that it shows. (1) The cache of the scheduled tasks is built again by the update: most of the tasks that come with Windows were
    /// registered again within a day of the date. When most of them were registered on other days they contradict the date, and nothing else confirms it. (2) The logs kept in Windows.old stop there.
    /// (3) The change journal or the file table of the volume of Windows has many files that were made in the setup folders in those days.
    /// The beginning of the present logs is not taken: whoever clears them makes exactly that. A folder with the right name is not taken either: many files are needed.
    /// </summary>
    internal static (string? By, DateTimeOffset Until, bool Contradicted) Support(IReadOnlyList<TimelineEvent> events, string softwareHive, DateTimeOffset at, Func<string, string> label, Func<string, bool> ofWindowsVolume)
    {
        DateTimeOffset NotAfter(DateTimeOffset seen) => seen < at ? seen : at;
        var tasks = events.Where(e => e.Source == "TaskCache" && e.EvidenceId == softwareHive && e.Time.Utc is not null && e.TimeSemantics.StartsWith("TaskCache DynamicInfo", StringComparison.Ordinal)
                && e.Summary.Contains(@" \Microsoft\Windows\", StringComparison.OrdinalIgnoreCase))
            .GroupBy(e => e.Locator.Split(@"\Actions[")[0], StringComparer.OrdinalIgnoreCase).Select(g => g.First().Time.Utc!.Value).ToList();
        var again = tasks.Where(t => (t - at).Duration() <= SameDay).Order().ToList();
        if (tasks.Count >= MinTasks && again.Count * 2 < tasks.Count) return (null, at, true);
        if (again.Count >= MinTasks) return ($"{RoText.Count(again.Count, "activitate planificată", "activități planificate")} ale Windows au fost înregistrate din nou în aceeași zi", NotAfter(again[again.Count / 2]), false);

        var oldLogs = events.Where(e => e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase) && e.Time.Utc is not null && label(e.EvidenceId).Contains("Windows.old", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Time.Utc!.Value).DefaultIfEmpty(DateTimeOffset.MinValue).Max();
        if (oldLogs <= at && at - oldLogs <= SetupDays) return ($"jurnalele păstrate în Windows.old se opresc la {CaseClock.At(oldLogs)}", NotAfter(oldLogs.AddTicks(1)), false);

        var setup = events.Where(e => IsMade(e) && e.Time.Utc is { } t && t >= at - SetupDays && t <= at + SameDay && InRoot(e, "$WINDOWS.~BT", @"Windows\Panther") && ofWindowsVolume(e.EvidenceId))
            .GroupBy(e => e.Path, StringComparer.OrdinalIgnoreCase).Select(g => g.Min(e => e.Time.Utc!.Value)).ToList();
        return setup.Count >= MinSetupFiles
            ? ($"cel puțin {MinSetupFiles} de fișiere din folderele de instalare ale Windows ($WINDOWS.~BT, Windows\\Panther) au fost create sau scrise în acele zile", NotAfter(setup.Max()), false)
            : (null, at, false);
    }

    /// <summary>
    /// A row that shows a file being made: a creation in the change journal, a record in use of the file table. A deletion is what Windows does to these folders days after the update. A creation time that the
    /// file table itself contradicts („$STANDARD_INFORMATION creare”) is not taken.
    /// </summary>
    private static bool IsMade(TimelineEvent e) =>
        e.Source == "USN" ? Deletions.Reason(e) is var why && Deletions.Says(why, "File create", "FILE_CREATE") && !Deletions.Says(why, "File delete", "FILE_DELETE")
        : e.Source == "MFT" && e.TimeSemantics == "$STANDARD_INFORMATION creare/modificare";

    /// <summary>
    /// A file inside one of these folders of the root of its volume, not in „D:\x\Windows.old”. The change journal writes „…\” before a folder whose parent it does not know, which for a folder of the root is the
    /// normal case; in the file table „…\” is a file whose folder is lost. Windows.old is not among the folders of the setup: it is the old folder with another name, so its files keep the times they had, and
    /// the journal shows under the new name what was written before.
    /// </summary>
    internal static bool InRoot(TimelineEvent e, params string[] folders)
    {
        int root = e.Path.IndexOf('\\');
        return root >= 0 && (e.Path[..root] is "" or "C:" || e.Source == "USN" && e.Path[..root] == "…")
            && folders.Any(f => e.Path.AsSpan(root + 1).StartsWith(f + @"\", StringComparison.OrdinalIgnoreCase));
    }
}
