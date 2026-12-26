using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;

using Ro = LogAnalyzer.Dfir.Language.RoText;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>Open = the measure is still due; Closed = the check came out CONFORM at a later control (the only way an action closes).</summary>
public enum CorrectiveState { Deschisa, Inchisa }

/// <summary>
/// One non-conformity of the "document de constatare" with its measure, the person responsible and the deadline (matrix HG 585 row 38). Measure, responsible and
/// deadline are what the inspector writes; the state is decided by the application from the checks, never typed.
/// </summary>
public sealed class CorrectiveAction : INotifyPropertyChanged
{
    private string _measure = "", _responsible = "", _deadline = "";
    private bool _proposed;
    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(""));

    public string CheckId { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>When the non-conformity was first recorded (the collection time of that control).</summary>
    public DateTimeOffset OpenedUtc { get; set; }
    /// <summary>Typing a different text makes it the inspector's own measure: the "proposed" mark goes.</summary>
    public string Measure
    {
        get => _measure;
        set { if (_measure == (value ?? "")) return; _measure = value ?? ""; _proposed = false; Changed(); }
    }
    /// <summary>The measure was filled by the application from the check's recommendation and the inspector has not accepted or changed it yet.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Proposed { get => _proposed; set { if (_proposed == value) return; _proposed = value; Changed(); } }
    /// <summary>The measure and its mark „propusă” in one announcement: between two the row would look complete and the page would say the report can be made (R19C-3).</summary>
    public void ProposeMeasure(string measure) { _measure = measure; _proposed = true; Changed(); }
    public string Responsible { get => _responsible; set { if (_responsible == (value ?? "")) return; _responsible = value ?? ""; Changed(); } }
    /// <summary>The deadline as typed (yyyy-MM-dd or dd.MM.yyyy); see <see cref="CorrectiveActions.TryDeadline"/>.</summary>
    public string Deadline { get => _deadline; set { if (_deadline == (value ?? "")) return; _deadline = value ?? ""; Changed(); } }
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public CorrectiveState State { get; set; } = CorrectiveState.Deschisa;
    public DateTimeOffset? ClosedUtc { get; set; }
    /// <summary>Why the action is closed, or why it stays open although it was carried over (e.g. the check is NEDETERMINAT now).</summary>
    public string Note { get; set; } = "";
    /// <summary>The previous control it was carried from; null = recorded at this control.</summary>
    public DateTimeOffset? CarriedFromUtc { get; set; }

    /// <summary>The officer who closed it himself (empty = closed by the program, or still open); <see cref="Note"/> holds his reason.</summary>
    public string ClosedBy { get; set; } = "";

    [JsonIgnore] public string StateText => State == CorrectiveState.Inchisa ? "Închisă" : "Deschisă";
    // what the table marks as missing: a proposal that was not accepted is still a missing measure
    [JsonIgnore] public bool NeedsMeasure => State == CorrectiveState.Deschisa && (string.IsNullOrWhiteSpace(Measure) || Proposed);
    [JsonIgnore] public bool NeedsResponsible => State == CorrectiveState.Deschisa && string.IsNullOrWhiteSpace(Responsible);
    [JsonIgnore] public bool NeedsDeadline => State == CorrectiveState.Deschisa && CorrectiveActions.DeadlineProblem(this) is not null;
    [JsonIgnore] public bool IsIncomplete => NeedsMeasure || NeedsResponsible || NeedsDeadline;
}

/// <summary>
/// The register of non-conformities across controls (matrix HG 585 row 38; flow step 5): every NECONFORM check of this control has an action; an action of the
/// previous control is closed only when its check is CONFORM now; with any other result it stays open and says why. Pure functions, no I/O.
/// </summary>
public static class CorrectiveActions
{
    public const string SectionTitle = "3d. Neconformități: măsuri, responsabili și termene";

    private static readonly string[] DateFormats = ["yyyy-MM-dd", "dd.MM.yyyy", "d.M.yyyy"];

    public static bool TryDeadline(string? text, out DateOnly date) =>
        DateOnly.TryParseExact((text ?? "").Trim(), DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    /// <summary>
    /// The actions of this control: the previous control's open actions (carried with their measure, responsible and deadline) and one new action for every
    /// NECONFORM check that had none. Previous closed actions are history (they are on the previous report) and are not repeated.
    /// </summary>
    public static List<CorrectiveAction> Plan(IReadOnlyList<ControlCheck> current, DateTimeOffset collectedUtc, PreviousControl? previous)
    {
        var now = current.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var list = new List<CorrectiveAction>();
        var carried = new HashSet<string>(StringComparer.Ordinal);
        // An action is closed only at a LATER control, so a check that was NECONFORM in the previous control must have had an open action there. A saved
        // "closed" state (or a missing action) for such a check contradicts the same report: it is carried as open, never trusted to hide the non-conformity.
        var prevNeconform = previous?.Actions is null ? new HashSet<string>(StringComparer.Ordinal)
            : previous.Checks.Where(c => c.Status == ControlStatus.Neconform).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        var previousActions = (previous?.Actions ?? []).ToList();
        var reopened = new HashSet<CorrectiveAction>(ReferenceEqualityComparer.Instance);
        foreach (var id in prevNeconform.Where(id => !previousActions.Any(a => a.CheckId == id && a.State == CorrectiveState.Deschisa)))
        {
            var known = previousActions.FirstOrDefault(a => a.CheckId == id);
            var title = known?.Title ?? previous!.Checks.First(c => c.Id == id).Title;
            var guard = new CorrectiveAction
            {
                CheckId = id, Title = title, OpenedUtc = known?.OpenedUtc ?? previous!.CollectedUtc, Measure = known?.Measure ?? "", Proposed = known?.Proposed ?? false, Responsible = known?.Responsible ?? "",
                Deadline = known?.Deadline ?? "", Note = "Starea salvată nu corespunde verificării NECONFORME din același control; măsura este tratată ca deschisă.",
            };
            previousActions.Insert(0, guard); reopened.Add(guard);
        }
        foreach (var old in previousActions)
        {
            if (old.State != CorrectiveState.Deschisa || !carried.Add(old.CheckId)) continue;
            var a = new CorrectiveAction
            {
                CheckId = old.CheckId, Title = old.Title, OpenedUtc = old.OpenedUtc, Measure = old.Measure, Proposed = old.Proposed, Responsible = old.Responsible, Deadline = old.Deadline,
                CarriedFromUtc = previous!.CollectedUtc,
            };
            if (now.TryGetValue(old.CheckId, out var c) && c.Status == ControlStatus.Conform)
            {
                a.State = CorrectiveState.Inchisa; a.ClosedUtc = collectedUtc;
                a.Note = $"Închisă: verificarea {c.Id} este CONFORMĂ la acest control.";
            }
            else
                a.Note = c is null && LogAnalyzer.Dfir.Flow.ManualChecks.All.Any(q => q.Id == old.CheckId) ? StillOpen(old.CheckId, LogAnalyzer.Dfir.Flow.ManualAnswer.NotAnswered)
                     : c is null ? $"Rămâne deschisă: verificarea {old.CheckId} nu a fost evaluată la acest control, deci remedierea nu se poate constata."
                     : c.Status == ControlStatus.Neconform ? $"Rămâne deschisă: verificarea {c.Id} este tot NECONFORMĂ."
                     : $"Rămâne deschisă: verificarea {c.Id} este {ControlReportPdf.StatusText(c.Status)} la acest control, nu CONFORMĂ, deci remedierea nu se poate constata.";
            if (reopened.Contains(old)) a.Note = old.Note + " " + a.Note;
            list.Add(a);
        }
        foreach (var c in current.Where(c => c.Status == ControlStatus.Neconform && !carried.Contains(c.Id)).GroupBy(c => c.Id).Select(g => g.First()))
            list.Add(new CorrectiveAction { CheckId = c.Id, Title = c.Title, OpenedUtc = collectedUtc });
        return list;
    }

    /// <summary>
    /// The controller's answers in the register: a „NU” is a non-conformity that asks for a measure like a NECONFORM check. „Da” closes one carried from an
    /// earlier control; any other answer leaves a carried one open. A row added at this control goes away when its answer is no longer „NU”; one in which somebody
    /// wrote stays, closed, and opens again with the next „NU”. An accreditation that had expired on the day of the control counts like a „NU”.
    /// </summary>
    public static void SyncManual(IList<CorrectiveAction> items, IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult> manual, DateTimeOffset collectedUtc)
    {
        var day = LogAnalyzer.Dfir.Flow.AccreditationDate.DayOf(collectedUtc);
        foreach (var q in LogAnalyzer.Dfir.Flow.ManualChecks.All)
        {
            var given = manual.FirstOrDefault(m => m.Id == q.Id);
            var answer = LogAnalyzer.Dfir.Flow.ManualChecks.Counted(given, day);
            var until = LogAnalyzer.Dfir.Flow.AccreditationDate.Declared(given);
            var expired = LogAnalyzer.Dfir.Flow.AccreditationDate.Expired(given, day) ? $"creditarea declarată la întrebarea {q.Id} a expirat la {LogAnalyzer.Dfir.Flow.AccreditationDate.Text(until!.Value)}." : "";
            var a = items.FirstOrDefault(x => x.CheckId == q.Id);
            if (a is null)
            {
                if (answer == LogAnalyzer.Dfir.Flow.ManualAnswer.No) items.Add(new CorrectiveAction { CheckId = q.Id, Title = q.Question, OpenedUtc = collectedUtc, Note = expired.Length > 0 ? "A" + expired : "" });
                continue;
            }
            if (a.ClosedBy.Length > 0) continue;   // closed by the officer: his own act
            if (a.CarriedFromUtc is null)
            {
                bool no = answer == LogAnalyzer.Dfir.Flow.ManualAnswer.No, written = (a.Measure + a.Responsible + a.Deadline).Trim().Length > 0;
                if (!no && !written) { items.Remove(a); continue; }
                a.State = no ? CorrectiveState.Deschisa : CorrectiveState.Inchisa;
                a.ClosedUtc = no ? null : collectedUtc;
                a.Note = no ? (a.Note.StartsWith(ReopenedNote, StringComparison.Ordinal) ? a.Note : expired.Length > 0 ? "A" + expired : "")
                    : until is { } valid ? $"Închisă: controlorul a răspuns „Da” la întrebarea {q.Id}, cu acreditarea valabilă până la {LogAnalyzer.Dfir.Flow.AccreditationDate.Text(valid)}."
                    : $"Închisă: controlorul a schimbat răspunsul la întrebarea {q.Id}, care nu mai este NU.";
                continue;
            }
            bool yes = answer == LogAnalyzer.Dfir.Flow.ManualAnswer.Yes;
            a.State = yes ? CorrectiveState.Inchisa : CorrectiveState.Deschisa;
            a.ClosedUtc = yes ? collectedUtc : null;
            a.Note = yes ? $"Închisă: controlorul a răspuns „Da” la întrebarea {q.Id} la acest control." : answer == LogAnalyzer.Dfir.Flow.ManualAnswer.No && a.Note.StartsWith(ReopenedNote, StringComparison.Ordinal) ? a.Note
                : expired.Length > 0 ? "Rămâne deschisă: a" + expired
                : StillOpen(q.Id, answer);
        }
    }

    private const string ReopenedNote = "Redeschisă: ";

    /// <summary>
    /// The answer of a question has just BECOME „NU”: the measure the officer closed for it is due again (review R19C-1). Without a change of the answer his
    /// closing stands. False = he had not closed it, nothing changes.
    /// </summary>
    /// <param name="expired">The answer is „Da”, and the accreditation declared beside it had expired: it counts like a „NU”, and is told as what it is.</param>
    public static bool ReopenForNewNo(CorrectiveAction a, bool expired = false)
    {
        if (a.ClosedBy.Length == 0) return false;
        a.Note = $"{ReopenedNote}{(expired ? $"la întrebarea {a.CheckId} s-a scris o acreditare expirată" : $"răspunsul la întrebarea {a.CheckId} a devenit NU")} după ce ofițerul ({a.ClosedBy}) închisese măsura.";
        a.ClosedBy = ""; a.ClosedUtc = null; a.State = CorrectiveState.Deschisa;
        return true;
    }

    private static string StillOpen(string id, LogAnalyzer.Dfir.Flow.ManualAnswer answer) => answer == LogAnalyzer.Dfir.Flow.ManualAnswer.No
        ? $"Rămâne deschisă: răspunsul la întrebarea {id} este tot NU."
        : answer == LogAnalyzer.Dfir.Flow.ManualAnswer.NotApplicable
        ? $"Rămâne deschisă: la acest control s-a răspuns că întrebarea {id} nu se aplică, nu „Da”. Dacă măsura nu mai are obiect, o poate închide ofițerul, cu motiv."
        : $"Rămâne deschisă: la întrebarea {id} nu s-a răspuns „Da” la acest control.";

    /// <summary>
    /// The officer closes a measure himself, with a reason and his name, when the program cannot: the check is DE VERIFICAT (some checks have no CONFORM
    /// result at all), or it is a question of the controller. Returns the reason of a refusal, in which case nothing changes; null = closed.
    /// </summary>
    public static string? CloseByOfficer(CorrectiveAction a, IReadOnlyList<ControlCheck> current, string reason, string officer, DateTimeOffset whenUtc)
    {
        if (a.State != CorrectiveState.Deschisa) return "Măsura este deja închisă.";
        var check = current.FirstOrDefault(c => c.Id == a.CheckId);
        if (check is null ? !LogAnalyzer.Dfir.Flow.ManualChecks.All.Any(q => q.Id == a.CheckId) : check.Status != ControlStatus.DeVerificat)
            return $"Măsura {a.CheckId} nu poate fi închisă de mână: se închide de mână doar când verificarea ei este DE VERIFICAT.";
        if (string.IsNullOrWhiteSpace(reason)) return "Scrieți motivul închiderii.";
        if (string.IsNullOrWhiteSpace(officer)) return "Scrieți numele ofițerului care închide măsura.";
        a.ClosedBy = officer.Trim();
        a.State = CorrectiveState.Inchisa; a.ClosedUtc = whenUtc;
        a.Note = $"Închisă de ofițer ({a.ClosedBy}), cu motivul: {reason.Trim().TrimEnd('.')}. Programul nu a constatat remedierea.";
        return null;
    }

    /// <summary>
    /// What is missing before the proces-verbal (flow step 5): every OPEN action needs a measure, a responsible person and a valid deadline.
    /// One line per incomplete action, in the inspector's words; an empty list = complete.
    /// </summary>
    public static IReadOnlyList<string> Missing(IEnumerable<CorrectiveAction> actions)
    {
        var l = new List<string>();
        foreach (var a in actions.Where(a => a.State == CorrectiveState.Deschisa))
        {
            var what = new List<string>();
            if (string.IsNullOrWhiteSpace(a.Measure)) what.Add("măsura");
            else if (a.Proposed) what.Add("acceptarea măsurii propuse");
            if (string.IsNullOrWhiteSpace(a.Responsible)) what.Add("responsabilul");
            if (DeadlineProblem(a) is { } problem) what.Add(problem);
            if (what.Count > 0) l.Add($"{a.CheckId} {a.Title}: lipsește {string.Join(", ", what)}.");
        }
        return l;
    }

    /// <summary>
    /// What is wrong with the deadline, or null. A measure recorded at this control cannot be due before it was recorded; one carried from an earlier control
    /// keeps its deadline (it is then shown as overdue).
    /// </summary>
    public static string? DeadlineProblem(CorrectiveAction a)
    {
        if (string.IsNullOrWhiteSpace(a.Deadline)) return "termenul";
        if (!TryDeadline(a.Deadline, out var d)) return "un termen valid (zz.ll.aaaa)";
        return a.CarriedFromUtc is null && d < DateOnly.FromDateTime(LogAnalyzer.Dfir.Language.CaseClock.Local(a.OpenedUtc).DateTime) ? "un termen care nu a trecut" : null;
    }

    /// <summary>The one sentence that stops the report, with the numbers (the table marks the cells); null = complete.</summary>
    public static string? Refusal(IReadOnlyCollection<CorrectiveAction> actions)
    {
        var bad = actions.Where(a => a.IsIncomplete).ToList();
        if (bad.Count == 0) return null;
        bool onlyProposals = bad.All(a => a.Proposed && !a.NeedsResponsible && !a.NeedsDeadline);
        return "Raportul nu poate fi făcut încă: " + (onlyProposals
            ? Ro.CountFem(bad.Count, "neconformitate are măsura doar propusă, neacceptată", "neconformități au măsura doar propusă, neacceptată")
            : Ro.CountFem(bad.Count, "neconformitate nu are", "neconformități nu au") + " măsură, responsabil sau termen") + ".";
    }

    /// <summary>
    /// „Completează măsurile propuse”: only the EMPTY measures of open actions get the recommendation of their own check, marked as a proposal.
    /// A check without a recommendation stays empty. Returns how many were filled and how many measures are still to be written.
    /// </summary>
    public static (int Filled, int Remaining) Propose(IReadOnlyCollection<CorrectiveAction> actions, IReadOnlyList<ControlCheck> checks)
    {
        int filled = 0;
        foreach (var a in actions.Where(a => a.State == CorrectiveState.Deschisa && string.IsNullOrWhiteSpace(a.Measure)))
        {
            var rec = checks.FirstOrDefault(c => c.Id == a.CheckId)?.Recommendation.Trim();
            if (string.IsNullOrEmpty(rec)) continue;
            a.ProposeMeasure(rec); filled++;
        }
        return (filled, actions.Count(a => a.State == CorrectiveState.Deschisa && string.IsNullOrWhiteSpace(a.Measure)));
    }

    /// <summary>
    /// Writes a responsible person and / or a deadline on many rows. With <paramref name="onlyEmpty"/> nothing typed is replaced; without it the rows are
    /// the ones the inspector selected. A deadline that is not a date or has passed is refused and nothing changes.
    /// </summary>
    public static (string? Error, int Changed, int Replaced) Apply(IEnumerable<CorrectiveAction> rows, string responsible, string deadline, bool onlyEmpty, DateOnly today)
    {
        string who = (responsible ?? "").Trim(), when = (deadline ?? "").Trim();
        if (who.Length == 0 && when.Length == 0) return ("Scrieți un responsabil sau un termen înainte de aplicare.", 0, 0);
        if (when.Length > 0)
        {
            if (!TryDeadline(when, out var d)) return ($"Termenul „{when}” nu este o dată de forma zz.ll.aaaa; nu s-a schimbat nimic.", 0, 0);
            if (d < today) return ($"Termenul {d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture)} a trecut deja; alegeți o dată de azi înainte. Nu s-a schimbat nimic.", 0, 0);
            when = d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
        }
        int changed = 0, replaced = 0;
        foreach (var a in rows.Where(a => a.State == CorrectiveState.Deschisa))
        {
            bool touched = false, over = false;
            if (who.Length > 0 && a.Responsible != who && (!onlyEmpty || string.IsNullOrWhiteSpace(a.Responsible)))
            { over |= !string.IsNullOrWhiteSpace(a.Responsible); a.Responsible = who; touched = true; }
            if (when.Length > 0 && a.Deadline != when && (!onlyEmpty || string.IsNullOrWhiteSpace(a.Deadline)))
            { over |= !string.IsNullOrWhiteSpace(a.Deadline); a.Deadline = when; touched = true; }
            if (touched) changed++;
            if (over) replaced++;
        }
        return (null, changed, replaced);
    }

    public static bool IsOverdue(CorrectiveAction a, DateOnly today) =>
        a.State == CorrectiveState.Deschisa && TryDeadline(a.Deadline, out var d) && d < today;

    /// <summary>The lines of section 3d: open actions first (overdue in red), then the ones closed at this control.</summary>
    public static List<(string Text, bool Head, string Color)> SectionLines(IReadOnlyList<CorrectiveAction>? actions, DateOnly today)
    {
        var l = new List<(string, bool, string)>();
        if (actions is null) { l.Add(("Registrul neconformităților nu a fost completat pentru acest raport.", false, "#b45309")); return l; }
        if (actions.Count == 0) { l.Add(("Nicio neconformitate deschisă: nicio verificare NECONFORMĂ la acest control și nicio măsură rămasă deschisă de la controlul anterior.", false, "#475569")); return l; }
        var open = actions.Where(a => a.State == CorrectiveState.Deschisa).ToList();
        var closed = actions.Where(a => a.State == CorrectiveState.Inchisa).ToList();
        int overdue = open.Count(a => IsOverdue(a, today));
        l.Add(($"Deschise: {open.Count}" + (overdue > 0 ? $", dintre care cu termen depășit: {overdue}" : "") + $". Închise la acest control: {closed.Count}. " +
               "Programul închide o măsură doar când verificarea ei iese CONFORMĂ la un control" +
               (closed.Any(a => a.ClosedBy.Length > 0) ? "; cele închise de ofițer sunt scrise cu numele și motivul lui." : "."), true, "#0f172a"));
        foreach (var a in open.OrderByDescending(a => IsOverdue(a, today)).ThenBy(a => a.CheckId, StringComparer.Ordinal))
        {
            bool late = IsOverdue(a, today);
            string V(string s, string missing) => string.IsNullOrWhiteSpace(s) ? missing : s.Trim();
            l.Add(($"{a.CheckId} {a.Title}" + (late ? " — TERMEN DEPĂȘIT" : ""), true, late ? "#b91c1c" : "#0f172a"));
            l.Add(($"Măsura: {V(a.Measure, "nestabilită încă")} · Responsabil: {V(a.Responsible, "nestabilit încă")} · Termen: {(TryDeadline(a.Deadline, out var d) ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : "nestabilit încă")}" +
                   $" · Constatată la {ReportClock.Day(a.OpenedUtc)}" + (a.CarriedFromUtc is { } cf ? $" (preluată de la controlul din {ReportClock.Day(cf)})" : ""),
                   false, late || string.IsNullOrWhiteSpace(a.Measure) || string.IsNullOrWhiteSpace(a.Responsible) || !TryDeadline(a.Deadline, out _) ? "#b91c1c" : "#1e293b"));
            if (a.Note.Length > 0) l.Add((a.Note, false, "#475569"));
        }
        foreach (var a in closed.OrderBy(a => a.CheckId, StringComparer.Ordinal))
            l.Add(($"{a.CheckId} {a.Title} — {(a.ClosedBy.Length > 0 ? "ÎNCHISĂ DE OFIȚER" : "ÎNCHISĂ")}. Măsura: {(string.IsNullOrWhiteSpace(a.Measure) ? "—" : a.Measure.Trim().TrimEnd('.'))}. {a.Note}", false,
                   a.ClosedBy.Length > 0 ? "#475569" : "#15803d"));
        return l;
    }
}
