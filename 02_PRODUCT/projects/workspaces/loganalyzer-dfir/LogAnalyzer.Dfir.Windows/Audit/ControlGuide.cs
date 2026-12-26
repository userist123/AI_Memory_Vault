using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>The period choices of the guided control (WP18 S4), in the user's words.</summary>
public enum ControlPeriodChoice { SinceLastControl, Days30, Days90, Custom }

public static class ControlPeriods
{
    public const int DefaultDays = 90, MaxDays = 3650;

    public static string Label(ControlPeriodChoice c) => c switch
    {
        ControlPeriodChoice.SinceLastControl => "De la ultimul control",
        ControlPeriodChoice.Days30 => "Ultimele 30 de zile",
        ControlPeriodChoice.Days90 => "Ultimele 90 de zile",
        _ => "Interval ales de mine",
    };

    /// <summary>
    /// Days back for a choice. "Since the last control" uses the previous control's collection time (plus one day of overlap so nothing at the
    /// boundary is missed); without a previous control it falls back to 90 days and says so in <paramref name="note"/>.
    /// </summary>
    public static int Days(ControlPeriodChoice choice, PreviousControl? previous, int customDays, DateTimeOffset nowUtc, out string note)
    {
        note = "";
        switch (choice)
        {
            case ControlPeriodChoice.Days30: return 30;
            case ControlPeriodChoice.Days90: return 90;
            case ControlPeriodChoice.Custom:
                if (customDays is < 1 or > MaxDays) { note = $"Intervalul trebuie să fie între 1 și {LogAnalyzer.Dfir.Language.RoText.Count(MaxDays, "zi", "zile")}."; return 0; }
                return customDays;
            default:
                if (previous is null) { note = "Nu există un control anterior pe această stație; se verifică ultimele 90 de zile."; return DefaultDays; }
                var days = (int)Math.Ceiling((nowUtc - previous.CollectedUtc).TotalDays) + 1;
                if (days > MaxDays) { note = $"Ultimul control este mai vechi de {LogAnalyzer.Dfir.Language.RoText.Count(MaxDays, "zi", "zile")}; se verifică {LogAnalyzer.Dfir.Language.RoText.Count(MaxDays, "zi", "zile")}."; return MaxDays; }
                note = $"De la controlul din {ReportClock.Stamp(previous.CollectedUtc)} (cu o zi de suprapunere).";
                return Math.Max(1, days);
        }
    }
}

/// <summary>A control saved earlier in the station's case (Control/CONTROL_&lt;date&gt;/control_report.json), as far as the checks are concerned.</summary>
public sealed record PreviousControl(string Folder, DateTimeOffset CollectedUtc, string Host, IReadOnlyList<ControlCheck> Checks, IReadOnlyList<CorrectiveAction>? Actions = null,
    IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult>? Manual = null)
{
    public string Label => $"{ReportClock.Stamp(CollectedUtc)} · {LogAnalyzer.Dfir.Language.RoText.CountFem(Checks.Count(c => c.Status != ControlStatus.NuSeAplica), "verificare", "verificări")}";
}

public static class ControlArchive
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, Converters = { new JsonStringEnumConverter() } };

    private sealed class ReportFile { public FactsPart? Facts { get; set; } public List<ControlCheck>? Checks { get; set; } public List<CorrectiveAction>? CorrectiveActions { get; set; } public List<LogAnalyzer.Dfir.Flow.ManualCheckResult>? ManualChecks { get; set; } }
    private sealed class FactsPart { public string Host { get; set; } = ""; public DateTimeOffset CollectedUtc { get; set; } }

    /// <summary>The saved versions of one control, the newest first.</summary>
    private static List<string> Versions(string folder) =>
        Directory.EnumerateFiles(folder, "control_report*.json")
            .Select(path => (path, version: Path.GetFileNameWithoutExtension(path) is var n && n == "control_report" ? 1
                                  : n.StartsWith("control_report_", StringComparison.Ordinal) && int.TryParse(n["control_report_".Length..], out var v) ? v : 0))
            .Where(x => x.version > 0 && !Unregistered(x.path)).OrderByDescending(x => x.version).Select(x => x.path).ToList();

    /// <summary>A version whose save stopped before its registration ended: its note is still there and it has no manifest.</summary>
    private static bool Unregistered(string json)
    {
        var folder = Path.GetDirectoryName(json)!;
        var suffix = Path.GetFileNameWithoutExtension(json)["control_report".Length..];
        return File.Exists(Path.Combine(folder, ControlReportPdf.PendingName(suffix))) && !File.Exists(Path.Combine(folder, $"report_manifest{suffix}.json"));
    }

    /// <summary>Previous controls of a case, newest first. Unreadable folders are skipped (and listed in <paramref name="problems"/>), never guessed.</summary>
    public static IReadOnlyList<PreviousControl> List(string caseRoot, out IReadOnlyList<string> problems) => List(caseRoot, out problems, out _);

    /// <summary><paramref name="olderUsed"/>: the controls whose newest file is damaged and were read from an older version, one sentence each.</summary>
    public static IReadOnlyList<PreviousControl> List(string caseRoot, out IReadOnlyList<string> problems, out IReadOnlyList<string> olderUsed)
    {
        var list = new List<PreviousControl>(); var bad = new List<string>(); var older = new List<string>();
        var dir = Path.Combine(caseRoot, "Control");
        if (Directory.Exists(dir))
            foreach (var folder in Directory.EnumerateDirectories(dir, "CONTROL_*"))
            {
                // the latest saved version of this control carries its latest measures (ControlReportPdf.SaveToCase numbers them); a damaged one is never "the latest"
                var versions = Versions(folder);
                var left = Directory.EnumerateFiles(folder, "control_report*.json").Where(Unregistered).Select(Path.GetFileName).ToList();
                if (left.Count > 0) older.Add($"{Path.GetFileName(folder)}: {string.Join(", ", left)} nu a fost înregistrat complet în caz și nu este folosit.");
                if (versions.Count == 0) { if (left.Count == 0) bad.Add($"{Path.GetFileName(folder)}: fără control_report.json"); continue; }
                var damaged = new List<string>();
                foreach (var json in versions)
                {
                    try
                    {
                        var r = JsonSerializer.Deserialize<ReportFile>(File.ReadAllText(json), Json);
                        if (r?.Facts is null || r.Checks is null) { damaged.Add($"{Path.GetFileName(json)}: conținut incomplet"); continue; }
                        list.Add(new PreviousControl(folder, r.Facts.CollectedUtc, r.Facts.Host, r.Checks, r.CorrectiveActions, r.ManualChecks));
                        if (damaged.Count > 0) older.Add($"{Path.GetFileName(folder)}: {Path.GetFileName(versions[0])} este deteriorat sau nu poate fi citit; s-a folosit {Path.GetFileName(json)}.");
                        damaged.Clear();
                        break;
                    }
                    catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { damaged.Add($"{Path.GetFileName(json)}: {ErrorText.Of(ex)}"); }
                }
                if (damaged.Count > 0) bad.Add($"{Path.GetFileName(folder)}: {string.Join("; ", damaged)}");
            }
        problems = bad;
        olderUsed = older;
        return list.OrderByDescending(p => p.CollectedUtc).ToList();
    }
}

/// <summary>One check compared between two controls.</summary>
public sealed record CheckChange(string Id, string Title, ControlStatus? Before, ControlStatus After, string Kind)
{
    public string BeforeText => Before is { } b ? ControlReportPdf.StatusText(b) : "—";
    public string AfterText => ControlReportPdf.StatusText(After);
}

/// <summary>
/// "Compară cu controlul anterior": what got worse, what got better, what is new, what is unchanged. A difference, not two reports.
/// A change to or from NU SE APLICĂ (the two controls ran under different editions) is listed apart, in <see cref="ApplicabilityChanged"/>:
/// it is never an improvement or a regression.
/// </summary>
public sealed record ControlComparison(DateTimeOffset PreviousUtc, IReadOnlyList<CheckChange> Worse, IReadOnlyList<CheckChange> Better, IReadOnlyList<CheckChange> New,
    IReadOnlyList<CheckChange> Removed, int Unchanged, IReadOnlyList<CheckChange> ApplicabilityChanged)
{
    public const string NoLongerApplies = "nu se mai aplică (ediție diferită)", AppliesNow = "se aplică acum (ediție diferită)";

    /// <summary>The controller's answers at the previous control, recalled beside its questions.</summary>
    public IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult> PreviousManual { get; init; } = [];

    /// <summary>Non-conformities that became CONFORM: the only change for the better that is a repair.</summary>
    public IReadOnlyList<CheckChange> Remedied => Better.Where(x => x.Before == ControlStatus.Neconform && x.After == ControlStatus.Conform).ToList();

    public string Summary =>
        $"Față de controlul din {ReportClock.Day(PreviousUtc)}: {N(Worse.Count, "înrăutățită", "înrăutățite")}, {N(Remedied.Count, "remediată", "remediate")}, {(Better.Count == Remedied.Count ? "" : N(Better.Count - Remedied.Count, "altă schimbare fără remediere constatată", "alte schimbări fără remediere constatată") + ", ")}{N(New.Count, "nouă", "noi")}, {N(Removed.Count, "dispărută", "dispărute")}, {N(Unchanged, "neschimbată", "neschimbate")}"
        + (ApplicabilityChanged.Count > 0 ? $", {ApplicabilityChanged.Count} cu aplicabilitate schimbată (ediție diferită)." : ".");

    private static string N(int n, string one, string many) => n == 1 ? "1 " + one : n == 0 ? "0 " + many : LogAnalyzer.Dfir.Language.RoText.Count(n, one, many);

    public const string SectionTitle = "3e. Față de controlul anterior";

    /// <summary>The lines of section 3e (matrix HG 585 row 39): the summary, then what got worse, what is new, what got better, what disappeared.</summary>
    public static List<(string Text, bool Head, string Color)> SectionLines(ControlComparison? c)
    {
        var l = new List<(string, bool, string)>();
        if (c is null) { l.Add(("Nu există un control anterior salvat pentru această stație în caz, deci nu se poate face comparația.", false, "#475569")); return l; }
        l.Add((c.Summary, true, "#0f172a"));
        void Group(string head, IReadOnlyList<CheckChange> items, string color)
        {
            if (items.Count == 0) return;
            l.Add((head, true, color));
            foreach (var x in items) l.Add(($"{x.Id} {x.Title}: {x.BeforeText} → {x.AfterText}", false, color));
        }
        Group("Înrăutățite (noi neconformități sau probleme)", c.Worse, "#b91c1c");
        Group("Verificări noi (nu existau la controlul anterior)", c.New, "#1e293b");
        // by what happened: only NECONFORM → CONFORM is a repair
        List<CheckChange> From(ControlStatus before, Func<ControlStatus, bool> after) => c.Better.Where(x => x.Before == before && after(x.After)).ToList();
        Group("Remediate (erau NECONFORME, acum sunt CONFORME)", c.Remedied, "#15803d");
        Group("Neconstatate ca remediate (nu mai sunt NECONFORME, dar nici CONFORME)", From(ControlStatus.Neconform, a => a != ControlStatus.Conform), "#b45309");
        Group("Verificate acum, nedeterminate la controlul anterior", From(ControlStatus.Nedeterminat, _ => true), "#475569");
        Group("Erau DE VERIFICAT, acum sunt CONFORME", From(ControlStatus.DeVerificat, a => a == ControlStatus.Conform), "#475569");
        Group("Erau DE VERIFICAT, acum nu au putut fi verificate", From(ControlStatus.DeVerificat, a => a == ControlStatus.Nedeterminat), "#b45309");
        Group("Dispărute (nu mai sunt evaluate)", c.Removed, "#475569");
        Group("Aplicabilitate schimbată (ediție diferită)", c.ApplicabilityChanged, "#475569");
        return l;
    }

    // Only for two APPLICABLE statuses; NU SE APLICĂ has no rank (it is neither compliant nor non-compliant).
    private static int Rank(ControlStatus s) => s switch { ControlStatus.Neconform => 3, ControlStatus.DeVerificat => 2, ControlStatus.Nedeterminat => 1, _ => 0 };

    public static ControlComparison Compare(PreviousControl previous, IReadOnlyList<ControlCheck> current)
    {
        var before = previous.Checks.ToDictionary(c => c.Id, c => c);
        var worse = new List<CheckChange>(); var better = new List<CheckChange>(); var @new = new List<CheckChange>(); var applicability = new List<CheckChange>(); int same = 0;
        foreach (var c in current)
        {
            if (!before.TryGetValue(c.Id, out var b)) { @new.Add(new(c.Id, c.Title, null, c.Status, "nouă")); continue; }
            bool wasNa = b.Status == ControlStatus.NuSeAplica, isNa = c.Status == ControlStatus.NuSeAplica;
            if (wasNa != isNa) { applicability.Add(new(c.Id, c.Title, b.Status, c.Status, isNa ? NoLongerApplies : AppliesNow)); continue; }
            // what could not be read last time and waits now for the organisation is verified, not worse: listed under „Verificate acum”
            bool readNow = b.Status == ControlStatus.Nedeterminat && c.Status == ControlStatus.DeVerificat;
            if (readNow) better.Add(new(c.Id, c.Title, b.Status, c.Status, "verificată acum"));
            else if (Rank(c.Status) > Rank(b.Status)) worse.Add(new(c.Id, c.Title, b.Status, c.Status, "înrăutățită"));
            else if (Rank(c.Status) < Rank(b.Status)) better.Add(new(c.Id, c.Title, b.Status, c.Status, "îmbunătățită"));
            else same++;
        }
        var ids = current.Select(c => c.Id).ToHashSet();
        var removed = previous.Checks.Where(c => !ids.Contains(c.Id)).Select(c => new CheckChange(c.Id, c.Title, c.Status, c.Status, "dispărută")).ToList();
        return new ControlComparison(previous.CollectedUtc, worse, better, @new, removed, same, applicability) { PreviousManual = previous.Manual ?? [] };
    }
}

/// <summary>The sections of the procedure profile, defined or "nedefinit": shown before the control, because an undefined section is never "conform".</summary>
public static class ProfileSummary
{
    public static IReadOnlyList<SectionStatus> Sections(ProcedureProfile? p) =>
        ProfileTables.All.Select(t => new SectionStatus(ProfileTables.Title(t), p is not null && ProfileTables.Cells(p, t).Count > 0, p is null ? 0 : ProfileTables.Cells(p, t).Count)).ToList();

    public static string Line(IReadOnlyList<SectionStatus> sections)
    {
        var undefined = sections.Where(s => !s.Defined).Select(s => s.Section).ToList();
        return undefined.Count == 0 ? "Profilul de proceduri este complet definit."
             : $"Secțiuni nedefinite în profilul de proceduri ({undefined.Count} din {sections.Count}): {string.Join(", ", undefined)}. Verificările care depind de ele nu pot da CONFORM. Se completează pe pagina „Profil de proceduri”, din meniu.";
    }
}

/// <summary>
/// "Sunt probele de încredere?": only what this control really checked (administrator rights, unreadable sources, the span of the Security and System logs
/// against the period, with the same test as A03/A04, the log clears of A05, the undetermined checks and the evidence gaps). It never says "complete":
/// the best case is that the sources read cover the whole period.
/// </summary>
public static class ControlTrust
{
    public const int MaxReasons = 3;

    public static int PeriodDays(StationFacts f) => Math.Max(1, (int)Math.Round((End(f) - f.PeriodStartUtc).TotalDays));

    private static DateTimeOffset End(StationFacts f) => f.PeriodEndUtc != default ? f.PeriodEndUtc : f.CollectedUtc;

    private static string LogName(string channel) => channel == "Security" ? "Securitate" : "Sistem";

    /// <summary>What the Security and System logs do not cover of the period, in plain words; empty = both reach back to its start.</summary>
    public static IReadOnlyList<string> LogCoverage(StationFacts f)
    {
        var lines = new List<string>();
        int total = PeriodDays(f);
        var cut = new List<(string Name, int Days)>();
        foreach (var c in f.Coverage.Where(c => c.Readable && c.Channel is "Security" or "System"))
        {
            if (c.OldestUtc is not { } oldest) lines.Add($"nu se știe ce perioadă acoperă jurnalul {LogName(c.Channel)} (nu conține niciun eveniment)");
            else if (oldest > f.PeriodStartUtc) cut.Add((LogName(c.Channel), Math.Clamp((int)Math.Floor((End(f) - oldest).TotalDays), 0, total - 1)));
        }
        foreach (var g in cut.GroupBy(x => x.Days))
        {
            string what = g.Count() == 1 ? $"jurnalul {g.First().Name} acoperă" : $"jurnalele {string.Join(" și ", g.Select(x => x.Name))} acoperă";
            string days = g.Key == 0 ? "mai puțin de o zi" : g.Key == 1 ? "o zi" : LogAnalyzer.Dfir.Language.RoText.Number(g.Key);
            lines.Add($"{what} {days} din {(total == 1 ? "ziua controlată" : $"cele {LogAnalyzer.Dfir.Language.RoText.Count(total, "zi", "zile")}")}");
        }
        return lines;
    }

    public static string? Clears(StationFacts f)
    {
        int n = ControlEvaluator.LogClears(f).Count;
        return n == 0 ? null : n == 1 ? "jurnalele au fost șterse o dată" : $"jurnalele au fost șterse de {LogAnalyzer.Dfir.Language.RoText.Times(n)}";
    }

    /// <summary>Why the evidence is partial, the most important reason first; empty = nothing of what is checked limits it.</summary>
    public static IReadOnlyList<string> Reasons(ControlReport r)
    {
        var f = r.Facts;
        var l = new List<string>();
        if (!f.IsAdministrator) l.Add("controlul a rulat FĂRĂ drepturi de administrator");
        if (f.Coverage.Count == 0) l.Add("nu s-a citit nicio sursă");
        else
        {
            var unread = f.Coverage.Where(c => !c.Readable).Select(c => c.Channel).ToList();
            foreach (var log in new[] { "Security", "System" })
                if (f.Coverage.All(c => c.Channel != log)) unread.Add(log);
            if (unread.Count > 0) l.Add($"surse necitite: {string.Join(", ", unread)}");
        }
        l.AddRange(LogCoverage(f));
        if (Clears(f) is { } clears) l.Add(clears);
        int nd = r.Count(ControlStatus.Nedeterminat);
        if (nd > 0) l.Add(LogAnalyzer.Dfir.Language.RoText.CountFem(nd, "verificare nu s-a putut face", "verificări nu s-au putut face"));
        if (f.Gaps.Count > 0) l.Add(LogAnalyzer.Dfir.Language.RoText.CountFem(f.Gaps.Count, "sursă este lipsă sau incompletă", "surse sunt lipsă sau incomplete"));
        return l;
    }

    /// <summary>„Acoperă toată perioada” only of the logs that really reach back to its start; every other readable one is named, with the time it begins.</summary>
    private static string Covered(StationFacts f)
    {
        var period = LogAnalyzer.Dfir.Language.RoText.Count(PeriodDays(f), "zi", "zile");
        var readable = f.Coverage.Where(c => c.Readable).ToList();
        static string Name(ChannelCoverage c) => c.Channel is "Security" or "System" ? LogName(c.Channel) : c.Channel;
        var late = readable.Where(c => c.OldestUtc is null || c.OldestUtc > f.PeriodStartUtc).ToList();
        if (late.Count == 0) return $"Sursele citite acoperă toată perioada controlului ({period}).";
        var full = readable.Except(late).Select(Name).ToList();
        var begin = late.Where(c => c.OldestUtc is not null).Select(c => $"{Name(c)} (de la {ReportClock.Stamp(c.OldestUtc!.Value)})").ToList();
        var empty = late.Where(c => c.OldestUtc is null).Select(Name).ToList();
        var parts = new List<string>();
        if (full.Count > 0) parts.Add($"Acoperă toată perioada controlului ({period}) jurnalele: {string.Join(", ", full)}.");
        if (begin.Count > 0) parts.Add($"Încep mai târziu decât perioada: {string.Join(", ", begin)}.");
        if (empty.Count > 0) parts.Add($"Fără niciun eveniment, deci fără perioadă cunoscută: {string.Join(", ", empty)}.");
        return string.Join(" ", parts);
    }

    public static string Sentence(ControlReport r)
    {
        var reasons = Reasons(r);
        if (reasons.Count == 0) return Covered(r.Facts);
        int more = reasons.Count - MaxReasons;
        return "Probe parțiale: " + string.Join("; ", reasons.Take(MaxReasons))
               + (more > 0 ? $"; și {(more == 1 ? "încă un motiv" : $"încă {LogAnalyzer.Dfir.Language.RoText.Count(more, "motiv", "motive")}")} (vezi raportul)" : "") + ".";
    }

    /// <summary>The same sentence in the printed report: every reason (there is no other report to look into), and where on the paper several unread sources are named.</summary>
    public static string OnPaper(ControlReport r)
    {
        var reasons = Reasons(r);
        if (reasons.Count == 0) return Covered(r.Facts);
        var unread = r.Facts.Coverage.Where(c => !c.Readable).Select(c => c.Channel).ToList();
        var names = "surse necitite: " + string.Join(", ", unread);   // only when the list before the checks names all of them
        return "Probe parțiale: " + string.Join("; ", reasons.Select(x => unread.Count > 1 && x == names
            ? $"{LogAnalyzer.Dfir.Language.RoText.Count(unread.Count, "sursă necitită", "surse necitite")} (numite mai jos, înaintea verificărilor)" : x)) + ".";
    }
}

/// <summary>Why the NEDETERMINAT checks are undetermined, from the cause each check carries (never read back from its text).</summary>
public static class UndeterminedCauses
{
    public static string Phrase(UndeterminedCause c) => c switch
    {
        UndeterminedCause.RegulaInstitutiei => "pentru că regula instituției nu este completată în Profilul de proceduri",
        UndeterminedCause.RegistrulInstitutiei => "pentru că registrul instituției nu este completat",
        UndeterminedCause.CodulAnterior => "pentru că nu s-a introdus codul de ancorare de la controlul anterior (la primul control acest cod nu există)",
        UndeterminedCause.SursaNecitita => "pentru că sursa nu a putut fi citită",
        _ => "din altă cauză, scrisă în dreptul verificării",
    };

    public static string Describe(IEnumerable<ControlCheck> checks)
    {
        var groups = checks.Where(c => c.Status == ControlStatus.Nedeterminat).GroupBy(c => c.Cause)
            .OrderBy(g => Array.IndexOf(Order, g.Key)).ToList();
        if (groups.Count == 1) return (groups[0].Count() == 1 ? "" : "toate ") + Phrase(groups[0].Key);
        return string.Join(", ", groups.Select(g => $"{g.Count()} {Phrase(g.Key)}"));
    }

    private static readonly UndeterminedCause[] Order =
        [UndeterminedCause.RegulaInstitutiei, UndeterminedCause.RegistrulInstitutiei, UndeterminedCause.CodulAnterior, UndeterminedCause.SursaNecitita, UndeterminedCause.Necunoscuta];
}

/// <summary>
/// The single result screen of the guided control (WP18 S4): the five answers, computed from the report. There is no SAFE: with nothing
/// non-compliant it says "nimic neconform găsit în sursele citite" together with what was read and what was not.
/// </summary>
public sealed record ControlResultScreen(string Headline, string Problem, string Seriousness, string Trust, string Found, IReadOnlyList<string> NextSteps, string CoverageLine, bool NothingFound)
{
    public const int MaxNextSteps = 5;

    /// <summary>A step of the screen only: the saved report does not print it.</summary>
    public const string SaveStep = "Salvați raportul pentru procesul-verbal: PDF și JSON rămân în caz, cu amprentă de integritate.";

    /// <summary>How serious the headline is, for its colour: "Critical" (something is not in order), "High" (something is to be cleared up), "" (nothing found).</summary>
    public string Level { get; init; } = "";

    /// <summary>Every step, before the limit, and the questions whose „NU” asks for a measure: what <see cref="WithMeasures"/> counts again from.</summary>
    internal IReadOnlyList<string> AllSteps { get; init; } = [];
    internal IReadOnlyList<string> AskedMeasures { get; init; } = [];

    private const string MeasureStepStart = "Scrieți măsura, responsabilul și termenul pentru ";
    /// <summary>The accreditation the controller declared had expired on the day of the control: one of <see cref="AskedMeasures"/> is not a „NU”.</summary>
    internal bool AccreditationExpired { get; init; }

    private static string MeasureStep(IReadOnlyList<string> ids, bool expired)
    {
        var no = expired ? ids.Where(id => id != LogAnalyzer.Dfir.Flow.AccreditationDate.CheckId).ToList() : ids;
        var parts = new List<string>();
        if (no.Count > 0) parts.Add($"fiecare răspuns NU al controlorului ({string.Join(", ", no)})");
        if (no.Count < ids.Count) parts.Add($"acreditarea expirată ({LogAnalyzer.Dfir.Flow.AccreditationDate.CheckId})");
        return MeasureStepStart + string.Join(" și pentru ", parts) + ".";
    }

    /// <summary>
    /// The steps as they stand now: a measure that has everything, or was closed, is not asked for again; one emptied later is. Counted at every change on the
    /// screen and again when the report is printed. The same object when nothing changes.
    /// </summary>
    public ControlResultScreen WithMeasures(IReadOnlyCollection<CorrectiveAction>? actions)
    {
        if (actions is null || AskedMeasures.Count == 0) return this;
        var due = AskedMeasures.Where(id => actions.FirstOrDefault(a => a.CheckId == id) is not { IsIncomplete: false }).ToList();
        var steps = AllSteps.Where(s => due.Count > 0 || !s.StartsWith(MeasureStepStart, StringComparison.Ordinal))
            .Select(s => s.StartsWith(MeasureStepStart, StringComparison.Ordinal) ? MeasureStep(due, AccreditationExpired) : s).Take(MaxNextSteps);
        // what the page put before the steps (a register that could not be read) stays before them
        var now = NextSteps.Where(s => !AllSteps.Contains(s) && !s.StartsWith(MeasureStepStart, StringComparison.Ordinal)).Concat(steps).ToList();
        return now.SequenceEqual(NextSteps) ? this : this with { NextSteps = now };
    }

    /// <param name="manual">The controller's answers: a „NU” is a deviation like a NECONFORM check, so the headline cannot say that nothing was found.</param>
    public static ControlResultScreen Build(ControlReport r, IReadOnlyList<SectionStatus> profile, ControlComparison? comparison = null,
        IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult>? manual = null)
    {
        var f = r.Facts;
        var day = LogAnalyzer.Dfir.Flow.AccreditationDate.DayOf(f.CollectedUtc);
        var said = LogAnalyzer.Dfir.Flow.ManualChecks.Deviations(manual ?? [], day);
        bool expired = LogAnalyzer.Dfir.Flow.AccreditationDate.ExpiredIn(manual, day) is not null;
        int no = said.Count;
        string deviations = LogAnalyzer.Dfir.Language.RoText.CountFem(no, "abatere constatată", "abateri constatate") + " de controlor", which = string.Join(", ", said.Select(d => d.Check.Id));
        int nc = r.Count(ControlStatus.Neconform), dv = r.Count(ControlStatus.DeVerificat), nd = r.Count(ControlStatus.Nedeterminat), ok = r.Count(ControlStatus.Conform);
        var unreadable = f.Coverage.Where(c => !c.Readable).Select(c => c.Channel).ToList();
        var readable = f.Coverage.Count(c => c.Readable);
        var coverage = f.Coverage.Count == 0 ? "Acoperire: nicio sursă citită."
            : $"Surse citite: {readable} din {f.Coverage.Count}" + (unreadable.Count == 0 ? "." : $"; necitite: {string.Join(", ", unreadable)}.")
              + (f.Gaps.Count == 0 ? "" : $" Surse lipsă sau incomplete: {f.Gaps.Count}.");
        // NU SE APLICĂ rows are not counted anywhere: only the checks that apply to the posture decide the headline
        int applicable = r.Applicable;
        bool allUndetermined = applicable > 0 && nd == applicable;
        bool nothing = nc == 0 && no == 0 && dv == 0 && !allUndetermined && applicable > 0;

        string headline = nc > 0 ? $"ATENȚIE — {LogAnalyzer.Dfir.Language.RoText.CountFem(nc, "verificare NECONFORMĂ", "verificări NECONFORME")}" + (no > 0 ? " și " + deviations : "")
            : no > 0 ? "ATENȚIE — " + deviations
            : dv > 0 ? $"DE LĂMURIT — {LogAnalyzer.Dfir.Language.RoText.CountFem(dv, "verificare cere", "verificări cer")} confirmarea organizației"
            : allUndetermined ? "NEDETERMINAT — nicio verificare aplicabilă nu a putut fi făcută"
            : applicable == 0 ? "NICIO VERIFICARE EVALUATĂ — nicio verificare nu se aplică acestei ediții"
            : "NIMIC NECONFORM GĂSIT în sursele citite";
        string problem = nc > 0 ? $"Da. {LogAnalyzer.Dfir.Language.RoText.Capitalize(LogAnalyzer.Dfir.Language.RoText.CountFem(nc, "verificare este NECONFORMĂ", "verificări sunt NECONFORME"))}" + (dv > 0 ? (dv == 1 ? " și una este DE VERIFICAT." : $" și {LogAnalyzer.Dfir.Language.RoText.Number(dv)} sunt DE VERIFICAT.") : ".")
                + (no > 0 ? $" {LogAnalyzer.Dfir.Language.RoText.Capitalize(deviations)}: {which}." : "")
            : no > 0 ? $"Da. {LogAnalyzer.Dfir.Language.RoText.Capitalize(deviations)}: {which}. Aplicația nu a găsit singură nicio neconformitate"
                + (dv > 0 ? $"; {LogAnalyzer.Dfir.Language.RoText.CountFem(dv, "verificare este", "verificări sunt")} DE VERIFICAT." : ".")
            : dv > 0 ? $"De lămurit. {LogAnalyzer.Dfir.Language.RoText.Capitalize(LogAnalyzer.Dfir.Language.RoText.CountFem(dv, "verificare arată", "verificări arată"))} fapte pe care numai organizația le poate confirma ca autorizate (DE VERIFICAT)."
            : allUndetermined ? $"Nu se știe. Nicio verificare aplicabilă nu a putut fi făcută (NEDETERMINAT), deci nu se poate spune nici că totul este în ordine. {coverage}"
            : applicable == 0 ? $"Nu se știe. Nicio verificare nu a fost evaluată. {coverage}"
            : $"Nimic neconform găsit în sursele citite. {coverage}";
        var areas = r.Checks.Where(c => c.Status == ControlStatus.Neconform).Select(c => c.Area).Distinct().ToList();
        string causes = UndeterminedCauses.Describe(r.Checks);
        string seriousness = nc == 0 && no > 0 ? (!expired ? "Un răspuns NU al controlorului este" : no == 1 ? "O acreditare expirată este" : "O acreditare expirată, ca și un răspuns NU al controlorului, este")
                + " o regulă nerespectată, de remediat sau de justificat în scris. Aplicația nu îi dă o notă de gravitate."
                + (nd > 0 ? $" {LogAnalyzer.Dfir.Language.RoText.Capitalize(LogAnalyzer.Dfir.Language.RoText.CountFem(nd, "verificare este NEDETERMINATĂ", "verificări sunt NEDETERMINATE"))}: {causes}." : "")
            : nc > 0 ? $"Neconformitățile privesc: {string.Join(", ", areas)}. Aplicația nu le dă o notă de gravitate: fiecare este o regulă nerespectată, de remediat sau de justificat în scris." + (nd > 0 ? $" {LogAnalyzer.Dfir.Language.RoText.Capitalize(LogAnalyzer.Dfir.Language.RoText.CountFem(nd, "verificare este NEDETERMINATĂ", "verificări sunt NEDETERMINATE"))}: {causes}." : "")
            : nd > 0 ? $"{LogAnalyzer.Dfir.Language.RoText.Capitalize(LogAnalyzer.Dfir.Language.RoText.CountFem(nd, "verificare NEDETERMINATĂ", "verificări NEDETERMINATE"))}: {causes}, deci nu se poate spune nici că totul este în ordine."
            : ok > 0 ? $"{LogAnalyzer.Dfir.Language.RoText.Capitalize(LogAnalyzer.Dfir.Language.RoText.CountFem(ok, "verificare CONFORMĂ", "verificări CONFORME"))}, {dv} DE VERIFICAT." : "Nu există verificări evaluate.";
        string trust = ControlTrust.Sentence(r);
        var top = r.Checks.Where(c => c.Status == ControlStatus.Neconform).Take(3).Select(c => ControlConclusion.Finding(c).TrimEnd('.')).ToList();
        // plain counts, no score (docs/dfir/RESEARCH_2026-10-11_UX_NESPECIALISTI.md R9); what could not be checked is never counted as „în regulă”
        string found = $"{LogAnalyzer.Dfir.Language.RoText.CountFem(nc + no, "problemă", "probleme")}{(no == 0 ? "" : nc == 0 ? (no == 1 ? " (constatată de controlor)" : " (constatate de controlor)") : $" ({no} de la controlor)")} · {dv} de lămurit cu organizația · {(nd == 1 ? "1 nu s-a putut verifica" : $"{nd} nu s-au putut verifica")} · {ok} în regulă" + (top.Count > 0 ? $". De exemplu: {string.Join("; ", top)}." : ".")
            + (comparison is null ? "" : " " + comparison.Summary);

        var steps = new List<string>();
        if (!f.IsAdministrator) steps.Add("Reporniți aplicația ca administrator și rulați controlul din nou, ca jurnalul de securitate să poată fi citit.");
        if (nc > 0) steps.Add("Deschideți fiecare verificare NECONFORMĂ și citiți dovezile ei înainte de a o trece în procesul-verbal.");
        if (no > 0) steps.Add(MeasureStep(said.Select(d => d.Check.Id).ToList(), expired));
        if (dv > 0) steps.Add("Confirmați cu organizația faptele DE VERIFICAT (cine a autorizat, pe ce bază).");
        var undefined = profile.Where(s => !s.Defined).Select(s => s.Section).ToList();
        if (undefined.Count > 0) steps.Add($"Completați profilul de proceduri ({string.Join(", ", undefined.Take(3))}{(undefined.Count > 3 ? "…" : "")}): fără el, verificările respective nu pot da CONFORM.");
        if (comparison is { Worse.Count: > 0 }) steps.Add((comparison.Worse.Count == 1 ? "Priviți întâi verificarea înrăutățită față de controlul anterior: " : $"Priviți întâi cele {LogAnalyzer.Dfir.Language.RoText.Count(comparison.Worse.Count, "verificare înrăutățită", "verificări înrăutățite")} față de controlul anterior: ")
            + string.Join("; ", comparison.Worse.Select(x => $"{x.Id} {x.Title}")) + ".");
        steps.Add(SaveStep);
        return new ControlResultScreen(headline, problem, seriousness, trust, found, steps.Take(MaxNextSteps).ToList(), coverage, nothing)
            { Level = nc + no > 0 ? "Critical" : dv + nd > 0 ? "High" : "", AllSteps = steps, AskedMeasures = said.Select(d => d.Check.Id).ToList(), AccreditationExpired = expired };
    }
}
