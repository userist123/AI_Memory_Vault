using System.Globalization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// EXEC-DISGUISED-NAME (T1036.007): a program, script or shortcut whose name carries the ending of a document or picture before its own ending
/// (<c>.pdf.exe</c>), or the right-to-left mark U+202E. Read from the name only. High = a source of execution names it; Medium = it is only present
/// (Amcache, ShimCache) or was downloaded; Low = its download was not finished. A .lnk under „Recent” is how Windows itself names the shortcut to an opened document, so it is never flagged;
/// any other shortcut is judged by what it opens, because „ReadMe.txt.lnk” in the Start menu is also only the shortcut of a document (review R16B, 4).
/// </summary>
public static partial class Wp14Rules
{
    internal const string DisguisedRuleId = "EXEC-DISGUISED-NAME";
    private const char RightToLeft = '\u202E';

    private static readonly Regex DisguisedRx = new(
        @"\.(?<doc>pdf|docx?|docm|xlsx?|xlsm|pptx?|odt|ods|odp|rtf|txt|csv|jpe?g|png|gif|bmp|tiff?|webp|heic)\s*\.(?<run>exe|scr|com|pif|bat|cmd|vbs|vbe|js|jse|wsf|wsh|hta|ps1|msi|lnk|jar|cpl)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    private static readonly Regex RunEndingRx = new(@"\.(?<run>exe|scr|com|pif|bat|cmd|vbs|vbe|js|jse|wsf|wsh|hta|ps1|msi|lnk|jar|cpl)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>The disguise in a file name: the ending shown to the person („.pdf.exe”), or null. <paramref name="path"/> may be a bare name.</summary>
    internal static (string Name, string Doc, string Run, bool Mark)? Disguise(string path)
    {
        var name = WinPath.GetFileName(path).TrimEnd();
        if (name.Length == 0) return null;
        bool mark = name.Contains(RightToLeft);
        var m = DisguisedRx.Match(name);
        var run = m.Success ? m : mark ? RunEndingRx.Match(name) : null;
        if (run is not { Success: true }) return null;
        var ending = run.Groups["run"].Value.ToLowerInvariant();
        if (ending == "lnk" && path.Replace('/', '\\').Contains("\\Recent\\", StringComparison.OrdinalIgnoreCase)) return null;
        return (name, m.Success ? m.Groups["doc"].Value.ToLowerInvariant() : "", ending, mark);
    }

    /// <summary>
    /// "" for a download that the history of the browser calls finished, or says nothing about; otherwise what it is: one that was stopped, or of which nothing was received, left no file to
    /// run (review R16B, 6). Chromium's states are words here, Firefox's are numbers (1 = finished).
    /// </summary>
    internal static string Unfinished(TimelineEvent e) =>
        e.Source == "BrowserDownload" && (F(e, "State") is "cancelled" or "interrupted" or "in_progress" || F(e, "Browser") == "Firefox" && F(e, "State") is not ("" or "1") || F(e, "ReceivedBytes") == "0")
            ? "descărcare începută, neterminată" : "";

    /// <summary>The length at which a Prefetch file cuts the name of the program.</summary>
    internal const int PrefetchNameLength = 29;

    /// <summary>
    /// The path of the program itself among the files its Prefetch file names, or null. A name that fills the place it has there may be cut: it is then compared by its beginning, and only with a
    /// program, because the document that a disguised program opens can begin the same (review R16B, 5).
    /// </summary>
    internal static string? PrefetchProgram(TimelineEvent e)
    {
        var files = F(e, "ReferencedFiles").Split('|');
        return files.FirstOrDefault(r => r.EndsWith("\\" + e.Process, StringComparison.OrdinalIgnoreCase))
               ?? (e.Process.Length < PrefetchNameLength ? null
                   : files.FirstOrDefault(r => WinPath.GetFileName(r) is var n && n.StartsWith(e.Process, StringComparison.OrdinalIgnoreCase) && RunEndingRx.IsMatch(n)));
    }

    private static readonly Regex ImageNameRx = new("^(?:jpe?g|png|gif|bmp|tiff?|webp|heic)$", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>What the shortcut at <paramref name="path"/> opens, from the shortcut files of the case with its name: a program, something else, or "" when no such file says it.</summary>
    private static string TargetOf(string path, ILookup<string, TimelineEvent> shortcuts)
    {
        // UserAssist writes a known folder as {GUID}: then only the name can be compared
        static string Folder(string p) => WinPath.GetFileName(WinPath.GetDirectoryName(p.Replace('/', '\\')) ?? "");
        var folder = Folder(path);
        var targets = shortcuts[WinPath.GetFileName(path)].Where(e => folder.Length == 0 || folder.StartsWith('{') || Folder(F(e, "LnkPath")).Equals(folder, StringComparison.OrdinalIgnoreCase)).Select(e => e.Path).ToList();
        return targets.FirstOrDefault(RunEndingRx.IsMatch) ?? (targets.Contains("") ? "" : targets.FirstOrDefault() ?? "");
    }

    internal static void DisguisedNameFindings(Ctx c, List<Finding> o)
    {
        var shortcuts = c.Events.Where(e => e.Source == "LNK" && F(e, "LnkPath").Length > 0).ToLookup(e => WinPath.GetFileName(F(e, "LnkPath")), StringComparer.OrdinalIgnoreCase);
        var hits = new List<(TimelineEvent Event, string Path, bool Ran, (string Name, string Doc, string Run, bool Mark) What)>();
        foreach (var e in c.Events)
        {
            bool ran = e.Source is "Prefetch" or "BAM" or "UserAssist" || PcaLaunchParser.IsStart(e) || SrumResourceUse.Ran(e)
                       || InChannel(e, "Security", 4688) || InChannel(e, "Sysmon", 1);
            if (!ran && e.Source is not ("Amcache" or "ShimCache" or "BrowserDownload")) continue;
            // Prefetch names the program; its full path is among the files it loaded
            var path = e.Source == "Prefetch" ? PrefetchProgram(e) ?? e.Process : e.Path.Length > 0 ? e.Path : e.Process;
            if (Disguise(path) is not { } what) continue;
            if (what.Run == "lnk" && SrumResourceUse.Ran(e)) continue;   // the counters are of programs; a shortcut has none
            // the shortcut of a document is named like this by Windows and by any installer: it hides nothing (the hidden mark in a name is never of a document)
            if (what.Run == "lnk" && !what.Mark && TargetOf(path, shortcuts) is { Length: > 0 } opens && !RunEndingRx.IsMatch(opens)) continue;
            hits.Add((e, path, ran, what));
        }

        // where it ran from: a letter other than that of Windows, and the stick that had it then (tester P3-11: page 1 did not say that the program came from a stick)
        string RanFrom(IEnumerable<(TimelineEvent Event, string Path)> runs)
        {
            var from = "";
            foreach (var (run, path) in runs)
            {
                if (PathLetter(path) is not { Length: > 0 } letter || letter.Equals("C", StringComparison.OrdinalIgnoreCase)) continue;
                // the letter of a stick is that of the computer on which it was connected, not of another one of the case
                var stick = run.Time.Utc is { } at ? ConnectedAt(c.Sticks.Of(RecordStations.Of(run)), letter, at)?.Medium : null;
                if (from.Length == 0 || stick is not null) from = $" de pe unitatea {letter.ToUpperInvariant()}:" + (stick is null ? "" : $" (stick-ul {PlainPhrases.Q(PlainName(Kind(stick)))})");
                // with several computers, a record that does not name its own (Prefetch) may stand before the one that does
                if (stick is not null || !c.Stations.Several) break;
            }
            return from;
        }

        // the same name on two computers is two files; a record that does not name its computer goes with the only one that is named
        var stations = c.Stations;
        foreach (var g in hits.GroupBy(h => h.What.Name, StringComparer.OrdinalIgnoreCase)
                     .SelectMany(n => n.Select(h => stations.Key(h.Event)).Where(s => s.Length > 0).Distinct().Count() > 1 ? n.GroupBy(h => stations.Key(h.Event)).Select(s => s.ToList()) : [n.ToList()]))
        {
            var all = g.OrderBy(h => h.Event.Time.Utc ?? DateTimeOffset.MaxValue).ToList();
            // SRUM has a row for every day a program worked and never the hour it was started: it speaks only where no other source shows the run
            if (all.Exists(h => h.Ran && !SrumResourceUse.Ran(h.Event))) all.RemoveAll(h => SrumResourceUse.Ran(h.Event));
            var runs = all.Where(h => h.Ran).ToList();
            var hours = runs.Where(h => SrumResourceUse.Ran(h.Event)).Select(h => h.Event.Time.Utc!.Value.UtcDateTime).ToList();
            var days = hours.Select(SrumDates.DayOf).Distinct().ToList();
            // the time of such a row is the end of an hour: the program worked between the start of the first and the end of the last, which may be after midnight
            string Written(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string firstDay = days.Count > 0 ? Written(days[0]) : "", lastDay = days.Count > 0 ? Written(DateOnly.FromDateTime(hours[^1].AddTicks(-1))) : "";
            if (days.Count > 2)
            {
                runs = [runs[0], runs[^1]];   // the first and the last day are enough as evidence
                all.RemoveAll(h => h.Ran && !runs.Contains(h));
            }
            var shown = runs.Count > 0 ? runs : all;
            var first = shown[0];
            var w = first.What;
            var name = MftParser.SafeText(w.Name);
            var target = w.Run == "lnk" ? all.Select(h => TargetOf(h.Path, shortcuts)).FirstOrDefault(RunEndingRx.IsMatch) ?? "" : "";
            // a shortcut opened by the person is not a program that ran, until its own file says that it opens one
            bool opened = w.Run == "lnk" && target.Length == 0 && runs.Count > 0, executed = runs.Count > 0 && !opened;
            bool downloaded = all.Any(h => h.Event.Source == "BrowserDownload" && Unfinished(h.Event).Length == 0);
            var begun = all.All(h => Unfinished(h.Event).Length > 0) ? Unfinished(first.Event) : "";
            var state = days.Count > 0 ? $"a rulat în {(days.Count > 1 ? $"{RoText.Count(days.Count, "zi", "zile")}, între {firstDay} și {lastDay}" : firstDay == lastDay ? $"ziua de {firstDay}" : $"noaptea dintre {firstDay} și {lastDay}")} (UTC), conform contoarelor SRUM ale Windows, care nu spun ora pornirii"
                : executed ? "a rulat" + RanFrom(runs.Select(h => (h.Event, h.Path)))
                : downloaded ? "a fost descărcat din browser; în sursele analizate nu apare că a rulat"
                : begun.Length > 0 ? $"are în istoricul browserului o {begun}; în sursele analizate nu apare că a rulat"
                : "există pe stație; în sursele analizate nu apare că a rulat";
            var kind = target.Length > 0 ? $"este o scurtătură, care pornește programul {PlainPhrases.Q(MftParser.SafeText(WinPath.GetFileName(target)))}" : w.Run == "lnk" ? "este o scurtătură, care poate porni un program" : "este un program";
            var not = ImageNameRx.IsMatch(w.Doc) ? "nu o imagine" : "nu un document";
            var trick = w.Mark
                ? $"Numele conține un semn ascuns (U+202E) care inversează ordinea literelor pe ecran, deci terminația reală, „.{w.Run}”, poate să nu se vadă: {kind}."
                : $"Numele se termină în „.{w.Doc}.{w.Run}”: {kind}, {not}. Windows ascunde de obicei ultima parte a numelui.";
            var times = shown.Where(h => days.Count == 0 && h.Event.Time.Utc is not null).Select(h => h.Event.Time.Utc!.Value).ToList();
            var paths = all.Select(h => MftParser.SafeText(h.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            o.Add(new Finding
            {
                FindingId = c.NextId(), RuleId = DisguisedRuleId, Title = $"Nume care seamănă cu al unui document: {name}",
                PlainWhat = opened
                    ? $"A fost deschisă o scurtătură numită ca {(ImageNameRx.IsMatch(w.Doc) ? "o imagine" : "un document")}: {PlainPhrases.Q(name)}. Probele nu arată ce deschide ea: chiar {(ImageNameRx.IsMatch(w.Doc) ? "imaginea" : "documentul")} sau un program." + (w.Mark ? " " + trick : "")
                    : $"Fișierul {PlainPhrases.Q(name)} {state}. {trick}",
                Severity = executed ? Severity.High : begun.Length > 0 ? Severity.Low : Severity.Medium, Category = "Defense Evasion",
                Classification = Classification.Direct, Confidence = executed && days.Count == 0 ? Confidence.High : Confidence.Medium, MitreTechniqueId = "T1036.007",
                SemanticType = executed ? SemanticType.Execution : opened || downloaded || begun.Length > 0 ? SemanticType.Observation : SemanticType.Presence,
                FirstSeenUtc = times.Count > 0 ? times.Min() : null, LastSeenUtc = times.Count > 0 ? times.Max() : null,
                File = MftParser.SafeText(first.Path), Process = name, User = shown.Select(h => h.Event.User).FirstOrDefault(u => u.Length > 0) ?? "",
                Description = $"{string.Join("; ", paths.Take(5))}{(paths.Count > 5 ? $" și încă {RoText.Count(paths.Count - 5, "cale", "căi")}" : "")}. Surse: {string.Join(", ", all.Select(h => h.Event.Source).Distinct())}." +
                              (target.Length > 0 ? $" Scurtătura pornește {MftParser.SafeText(target)}." : opened ? " Ce verificați: pe stație, în proprietățile scurtăturii, ce deschide (câmpul „Țintă”)." : ""),
                ClassificationReason = days.Count > 0 ? "Contoarele SRUM arată că programul a folosit procesorul în acele zile; nicio altă sursă de execuție citită nu are acest nume." : executed ? "Numele este citit dintr-o sursă de execuție." : opened ? "UserAssist arată că scurtătura a fost deschisă din interfață; fișierul ei nu este printre probe sau nu spune ce deschide."
                    : begun.Length > 0 ? "Istoricul browserului arată o descărcare care nu s-a terminat, deci fișierul nu a ajuns întreg pe stație." : "Numele arată doar că fișierul a fost descărcat sau este prezent, nu că a rulat.",
                SupportingEvidence = shown.Concat(all.Except(shown)).Take(10).Select(h => Ref(h.Event, h.Event.Source)).ToList(),
                AlternativeExplanations = opened && !w.Mark
                    ? ["Windows și programele de instalare numesc așa și scurtătura obișnuită a unui document: „ReadMe.txt.lnk” este scurtătura fișierului „ReadMe.txt”."]
                    : ["Un fișier redenumit din greșeală, cu terminația scrisă de două ori."],
            });
        }
    }
}
