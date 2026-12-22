using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// E7 slice 3: the user-activity artifacts (ShellBags, RecentDocs, Office MRU, the Open/Save dialog lists, Recycle Bin $I) read against the classified folders of the procedure profile and the
/// removable volumes of the case. The analysis is <see cref="UserActivityAnalysis"/>; this file turns it into findings. These are weak, indirect traces: every
/// finding is DE VERIFICAT (candidate), never NECONFORM from these alone; the severities are provisional and the owner decides later whether any is stronger.
/// </summary>
public static partial class Wp14Rules
{
    internal const string UserActivityClassifiedRuleId = "USER-ACTIVITY-CLASSIFIED";
    internal const string UserActivityRemovableRuleId = "USER-ACTIVITY-REMOVABLE";
    internal const string UserActivityDeletedRuleId = "USER-ACTIVITY-DELETED";

    /// <summary>
    /// The user-activity view of a case timeline: the classified folders of the procedure profile, the drive letters that the case's device facts (the USB history, USBSTOR,
    /// and the station facts <paramref name="factLetters"/>, which also include CD-ROM letters) tie to removable media. The rules, the investigation page and the reports all use this.
    /// </summary>
    public static UserActivityReport UserActivityForCase(IReadOnlyList<TimelineEvent> events, LogAnalyzer.Dfir.Profile.ProcedureProfile? profile, IEnumerable<string>? factLetters = null) =>
        UserActivityForCase(events, profile?.ClassifiedFolders, factLetters);

    /// <summary>The same view from the classified folders themselves (the profile's rows, or the ones saved with a case).</summary>
    public static UserActivityReport UserActivityForCase(IReadOnlyList<TimelineEvent> events, IEnumerable<LogAnalyzer.Dfir.Profile.ClassifiedFolderRow>? classifiedFolders, IEnumerable<string>? factLetters)
    {
        var folders = classifiedFolders?.Where(f => f.Path.Trim().Length > 0).Select(f => new ClassifiedRoot(f.Path.Trim(), null, f.Note)).ToList() ?? [];
        var letters = new List<string>();
        foreach (var m in ObservedUsb(events)) if (m.Letter.Length > 0) letters.Add(m.Letter);
        letters.AddRange(factLetters ?? []);
        return UserActivityAnalysis.Analyze(events, folders, letters);
    }

    private static string Times(IEnumerable<UserActivityItem> items, out DateTimeOffset? first, out DateTimeOffset? last)
    {
        var known = items.Where(i => i.TimeUtc is not null).Select(i => i.TimeUtc!.Value).ToList();
        first = known.Count > 0 ? known.Min() : null;
        last = known.Count > 0 ? known.Max() : null;
        return known.Count == 0 ? "fără oră în sursă" : LogAnalyzer.Dfir.Language.CaseClock.Span(first, last);
    }

    private static string Listing(IEnumerable<UserActivityItem> items, int max = 10)
    {
        var l = items.Take(max + 1).ToList();
        return string.Join("; ", l.Take(max).Select(i => $"{i.SourceLabel}: {i.Path} — {i.TimeText} ({i.TimeMeaning}); {i.Who}")) + (l.Count > max ? "; …" : "");
    }

    private static string SourcesOf(IReadOnlyCollection<UserActivityItem> items) =>
        string.Join(", ", items.GroupBy(i => i.Source).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{UserActivityAnalysis.ShortLabel(g.Key)} {g.Count()}"));

    private static Finding UserActivityFinding(Ctx c, string rule, string title, Severity sev, Confidence conf, SemanticType semantic, IReadOnlyList<UserActivityItem> items,
        string description, string reason, string file, Func<bool, string> plain, params string[] missing)
    {
        Times(items, out var first, out var last);
        var who = string.Join(", ", items.Select(i => i.Who).Distinct(StringComparer.OrdinalIgnoreCase).Take(5));
        return new Finding
        {
            PlainWhat = plain(PlainPhrases.KnownActor(who)),
            FindingId = c.NextId(), RuleId = rule, Title = title, Severity = sev, Category = c.FindingCategory, Classification = Classification.Candidate, Confidence = conf,
            FirstSeenUtc = first, LastSeenUtc = last, File = file,
            User = string.Join(", ", items.Select(i => i.Who).Distinct(StringComparer.OrdinalIgnoreCase).Take(5)),
            Description = description, ClassificationReason = reason, SemanticType = semantic,
            SupportingEvidence = items.Select(i => i.Origin).Distinct().Take(20).Select(e => Ref(e, e.Source + ": " + e.Summary)).ToList(),
            MissingEvidence = [.. missing],
        };
    }

    private static bool HasDialog(IEnumerable<UserActivityItem> items) => items.Any(i => UserActivityAnalysis.IsDialogList(i.Source));
    private static bool DialogOnly(IEnumerable<UserActivityItem> items) => items.All(i => UserActivityAnalysis.IsDialogList(i.Source));

    /// <summary>What the traces are and what they show, by the sources present (the wording without dialog rows is the original one, unchanged).</summary>
    private static (string Traces, string Shows) TraceWords(IReadOnlyCollection<UserActivityItem> items) =>
        DialogOnly(items) ? ("alegere într-o fereastră Deschide/Salvează", "un fișier sau un folder a fost ales într-o fereastră a unui program")
        : HasDialog(items) ? ("navigare, de deschidere sau de alegere într-o fereastră Deschide/Salvează", "folderul a fost afișat, un document deschis sau un fișier ales într-o fereastră")
        : ("navigare sau de deschidere", "folderul a fost afișat sau un document deschis");

    internal static void UserActivityFindings(Ctx c, List<Finding> o)
    {
        if (!c.Events.Any(e => UserActivityAnalysis.IsSource(e.Source))) return;
        var report = UserActivityForCase(c.Events, c.Profile, c.Facts?.RemovableLetters);

        // 1. classified folders seen in Explorer / recent documents (one finding per folder)
        foreach (var g in report.Classified.GroupBy(i => i.ClassifiedRoot, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
        {
            var items = g.ToList();
            var when = Times(items, out _, out _);
            // review 2026-11-18: a choice in an Open/Save dialog is neither a folder shown by Explorer nor a document opened; the wording follows the sources present
            var (traces, shows) = TraceWords(items);
            o.Add(UserActivityFinding(c, UserActivityClassifiedRuleId,
                DialogOnly(items) ? $"Activitatea utilizatorului: folderul clasificat {g.Key} apare în listele ferestrei Deschide/Salvează ({items.Count})"
                : HasDialog(items) ? $"Activitatea utilizatorului: folderul clasificat {g.Key} apare în urmele Explorer, ale documentelor recente și ale ferestrei Deschide/Salvează ({items.Count})"
                : $"Activitatea utilizatorului: folderul clasificat {g.Key} apare în urmele Explorer / documentelor recente ({items.Count})",
                Severity.Medium, Confidence.Medium, SemanticType.Presence, items,
                $"{LogAnalyzer.Dfir.Language.RoText.Count(items.Count, "urmă", "urme")} ({SourcesOf(items)}) pentru căi din {g.Key}, în perioada {when}. ShellBags arată că Explorer a afișat folderul (sau un subfolder) în profilul utilizatorului, nu că un fișier a fost citit; " +
                $"Office MRU arată ultima deschidere a unui fișier de către aplicația Office; RecentDocs păstrează doar numele." +
                (HasDialog(items) ? " Listele Deschide/Salvează arată că un fișier sau un folder a fost ales într-o fereastră Deschide/Salvează, nu că a fost citit sau scris." : "") + $" {Listing(items)}",
                HasDialog(items)
                    ? "Urme ale profilului utilizatorului (ShellBags / Office MRU / RecentDocs / Deschide-Salvează) potrivite după cale cu un folder clasificat al profilului de proceduri; slabe și indirecte: arată navigarea, deschiderea sau alegerea într-o fereastră Deschide/Salvează, nu accesul la conținut, și nu spun dacă a fost autorizată. DE VERIFICAT."
                    : "Urme ale profilului utilizatorului (ShellBags / Office MRU / RecentDocs) potrivite după cale cu un folder clasificat al profilului de proceduri; slabe și indirecte: arată navigarea sau deschiderea, nu accesul la conținut, și nu spun dacă a fost autorizată. DE VERIFICAT.",
                g.Key, known => known
                    ? $"are în profil {RoText.CountFem(items.Count, "urmă", "urme")} de {traces} în folderul clasificat {PlainPhrases.Q(g.Key)}; ele arată că {shows}, nu ce s-a făcut cu conținutul"
                    : $"Există pe calculator {RoText.CountFem(items.Count, "urmă", "urme")} de {traces} în folderul clasificat {PlainPhrases.Q(g.Key)}; ele arată că {shows}, nu ce s-a făcut cu conținutul",
                "Auditul accesului la fișiere (4663) pentru aceeași perioadă", "Confirmarea că utilizatorul era autorizat pentru folder", "Conținutul fișierelor deschise"));
        }

        // 2. removable volumes (one finding per drive letter; confirmed by the device facts or only possible)
        var browse = report.Items.Where(i => !i.IsDeletion && i.Drive != DriveMatch.None).ToList();
        foreach (var g in browse.GroupBy(i => (i.DriveLetter, i.Drive)).OrderBy(g => g.Key.DriveLetter, StringComparer.Ordinal).ThenBy(g => g.Key.Drive))
        {
            var items = g.ToList();
            bool confirmed = g.Key.Drive == DriveMatch.Removable;
            var when = Times(items, out _, out _);
            var (rtraces, _) = TraceWords(items);
            var rshows = DialogOnly(items) ? "alegerea unui fișier sau folder într-o fereastră a unui program" : HasDialog(items) ? "afișarea unui folder sau alegerea unui fișier într-o fereastră" : "afișarea unui folder";
            o.Add(UserActivityFinding(c, UserActivityRemovableRuleId,
                confirmed ? (DialogOnly(items) ? $"Activitatea utilizatorului: alegeri în fereastra Deschide/Salvează pe volumul amovibil {g.Key.DriveLetter} ({items.Count})"
                                               : $"Activitatea utilizatorului: urme de navigare sau deschidere pe volumul amovibil {g.Key.DriveLetter} ({items.Count})")
                          : $"Activitatea utilizatorului: urme pe unitatea {g.Key.DriveLetter}, posibil amovibilă ({items.Count})",
                confirmed ? Sev(c, Severity.Medium) : Severity.Low, confirmed ? Confidence.Medium : Confidence.Low, SemanticType.Presence, items,
                (confirmed ? $"Litera {g.Key.DriveLetter} apare în istoricul dispozitivelor din caz ca litera unui suport amovibil; o literă poate fi reutilizată de alt volum, iar urmele nu sunt datate pe volumul exact. "
                           : $"Litera {g.Key.DriveLetter} nu este asociată cu niciun suport amovibil din caz: poate fi un suport, un disc intern, o unitate optică sau una de rețea; incertitudine neînlăturată. ") +
                $"{LogAnalyzer.Dfir.Language.RoText.Count(items.Count, "urmă", "urme")} ({SourcesOf(items)}), în perioada {when}. " +
                (HasDialog(items) ? "ShellBags arată că Explorer a afișat folderul, nu că un fișier a fost citit sau copiat; o listă Deschide/Salvează arată că un fișier a fost ales într-o fereastră a unui program, nu că a fost citit, scris sau copiat. "
                                  : "ShellBags arată că Explorer a afișat folderul, nu că un fișier a fost citit sau copiat. ") + Listing(items),
                confirmed ? "Urme ale profilului utilizatorului pe o cale cu litera unui suport amovibil cunoscut din caz (potrivire după literă, nu după seria volumului); slabe, DE VERIFICAT."
                          : "Urme ale profilului utilizatorului pe o literă de unitate fără suport amovibil cunoscut în caz; potrivire doar după literă, cu incertitudinea declarată; DE VERIFICAT.",
                g.Key.DriveLetter + @"\", known => (known ? "are în profil " : "Există pe calculator ") +
                    $"{RoText.CountFem(items.Count, "urmă", "urme")} de {rtraces} pe unitatea {g.Key.DriveLetter}" +
                    (confirmed ? ", care apare în istoricul calculatorului ca suport amovibil" : ", despre care probele nu spun dacă este un suport amovibil, un disc al calculatorului sau o unitate de rețea") +
                    $"; urmele arată {rshows}, nu citirea sau copierea unui fișier",
                "Seria volumului din urmele LNK / ShellBags (legătura sigură cu un suport)", MediaWording.Pick("Registrul de medii", "Evidența suporturilor ținută de unitate", c.Input.Media), "Conținutul și destinația oricărei copieri"));
        }

        // 3. Recycle Bin records: deleted from a classified folder or from a removable volume (one finding per folder / letter)
        var deleted = report.Deleted;
        var byRoot = deleted.Where(i => i.ClassifiedRoot.Length > 0).GroupBy(i => "F|" + i.ClassifiedRoot, StringComparer.OrdinalIgnoreCase);
        var byDrive = deleted.Where(i => i.ClassifiedRoot.Length == 0).GroupBy(i => "V|" + i.DriveLetter + "|" + i.Drive, StringComparer.OrdinalIgnoreCase);
        foreach (var g in byRoot.Concat(byDrive).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var items = g.OrderByDescending(i => i.TimeUtc ?? DateTimeOffset.MinValue).ToList();
            bool classified = g.Key.StartsWith("F|", StringComparison.Ordinal);
            var first = items[0];
            bool removable = !classified && first.Drive == DriveMatch.Removable;
            var absent = items.Count(i => i.RContent == "absent");
            var when = Times(items, out _, out _);
            var where = classified ? $"din folderul clasificat {first.ClassifiedRoot}" : removable ? $"de pe volumul amovibil {first.DriveLetter}" : $"de pe unitatea {first.DriveLetter}, posibil amovibilă";
            o.Add(UserActivityFinding(c, UserActivityDeletedRuleId,
                $"Coș de reciclare: {items.Count} {(items.Count == 1 ? "element șters" : "elemente șterse")} {where}",
                classified ? Severity.Medium : removable ? Sev(c, Severity.Medium) : Severity.Low, classified ? Confidence.High : removable ? Confidence.Medium : Confidence.Low, SemanticType.Observation, items,
                $"Metadatele Coșului de reciclare ($I) arată {LogAnalyzer.Dfir.Language.RoText.Count(items.Count, "ștergere", "ștergeri")} {where}, în perioada {when}; ora este cea a ștergerii, scrisă la mutarea în Coș. " +
                (absent > 0 ? $"Pentru {absent} dintre ele fișierul $R lipsește: conținut golit sau eliminat (nu înseamnă că elementul nu a existat). " : "") +
                (!classified && !removable ? "Litera unității nu este legată de un suport amovibil din caz; incertitudine neînlăturată. " : "") +
                $"Ștergerea nu dovedește scoaterea de informații și poate fi legitimă (distrugere aprobată). {Listing(items)}",
                classified ? "Înregistrarea Coșului ($I) spune direct calea originală și ora ștergerii; faptul că ștergerea a fost nepermisă se vede doar din documentele organizației. DE VERIFICAT."
                           : "Înregistrarea Coșului ($I) spune direct calea originală și ora ștergerii; legătura cu un suport amovibil este după litera unității. DE VERIFICAT.",
                classified ? first.ClassifiedRoot : first.DriveLetter + @"\", known =>
                {
                    var place = classified ? $"din folderul clasificat {PlainPhrases.Q(first.ClassifiedRoot)}" : removable ? $"de pe suportul amovibil {first.DriveLetter}" : $"de pe unitatea {first.DriveLetter} (probele nu spun dacă este un suport amovibil)";
                    var head = known ? $"a șters {(items.Count == 1 ? "un element" : RoText.Count(items.Count, "element", "elemente"))} {place}"
                                     : items.Count == 1 ? $"A fost șters un element {place}" : $"Au fost șterse {RoText.Count(items.Count, "element", "elemente")} {place}";
                    return head + "; Coșul de reciclare păstrează calea și ora ștergerii, iar o ștergere poate fi legitimă (distrugere aprobată)";
                },
                "Procesul-verbal de distrugere", "Conținutul elementului (dacă $R lipsește, din copii de umbră sau backup)", "Evenimentele de audit ale ștergerii (4660), dacă auditul era pornit"));
        }
    }
}
