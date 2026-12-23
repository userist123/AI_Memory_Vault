using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// EXEC-DISGUISED-NAME (T1036.007): a program, script or shortcut whose name carries the ending of a document or picture before its own ending
/// (<c>.pdf.exe</c>), or the right-to-left mark U+202E. Read from the name only. High = a source of execution names it; Medium = it is only present
/// (Amcache, ShimCache) or was downloaded. A .lnk under „Recent” is how Windows itself names the shortcut to an opened document, so it is never flagged.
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

    internal static void DisguisedNameFindings(Ctx c, List<Finding> o)
    {
        var hits = new List<(TimelineEvent Event, string Path, bool Ran, (string Name, string Doc, string Run, bool Mark) What)>();
        foreach (var e in c.Events)
        {
            bool ran = e.Source is "Prefetch" or "BAM" or "UserAssist" || PcaLaunchParser.IsStart(e)
                       || InChannel(e, "Security", 4688) || InChannel(e, "Sysmon", 1);
            if (!ran && e.Source is not ("Amcache" or "ShimCache" or "BrowserDownload")) continue;
            // Prefetch names the program; its full path is among the files it loaded
            var path = e.Source == "Prefetch"
                ? F(e, "ReferencedFiles").Split('|').FirstOrDefault(r => r.EndsWith("\\" + e.Process, StringComparison.OrdinalIgnoreCase)) ?? e.Process
                : e.Path.Length > 0 ? e.Path : e.Process;
            if (Disguise(path) is { } what) hits.Add((e, path, ran, what));
        }

        foreach (var g in hits.GroupBy(h => h.What.Name, StringComparer.OrdinalIgnoreCase))
        {
            var all = g.OrderBy(h => h.Event.Time.Utc ?? DateTimeOffset.MaxValue).ToList();
            var runs = all.Where(h => h.Ran).ToList();
            var shown = runs.Count > 0 ? runs : all;
            var first = shown[0];
            var w = first.What;
            var name = MftParser.SafeText(w.Name);
            bool downloaded = all.Any(h => h.Event.Source == "BrowserDownload");
            var state = runs.Count > 0 ? "a rulat"
                : downloaded ? "a fost descărcat din browser; în sursele analizate nu apare că a rulat"
                : "există pe stație; în sursele analizate nu apare că a rulat";
            var kind = w.Run == "lnk" ? "este o scurtătură, care poate porni un program" : "este un program";
            var not = w.Doc is "jpg" or "jpeg" or "png" or "gif" or "bmp" or "tif" or "tiff" or "webp" or "heic" ? "nu o imagine" : "nu un document";
            var trick = w.Mark
                ? $"Numele conține un semn ascuns (U+202E) care inversează ordinea literelor pe ecran, deci terminația reală, „.{w.Run}”, poate să nu se vadă: {kind}."
                : $"Numele se termină în „.{w.Doc}.{w.Run}”: {kind}, {not}. Windows ascunde de obicei ultima parte a numelui.";
            var times = shown.Where(h => h.Event.Time.Utc is not null).Select(h => h.Event.Time.Utc!.Value).ToList();
            var paths = all.Select(h => MftParser.SafeText(h.Path)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            o.Add(new Finding
            {
                FindingId = c.NextId(), RuleId = DisguisedRuleId, Title = $"Nume care seamănă cu al unui document: {name}",
                PlainWhat = $"Fișierul {PlainPhrases.Q(name)} {state}. {trick}",
                Severity = runs.Count > 0 ? Severity.High : Severity.Medium, Category = "Defense Evasion",
                Classification = Classification.Direct, Confidence = runs.Count > 0 ? Confidence.High : Confidence.Medium, MitreTechniqueId = "T1036.007",
                SemanticType = runs.Count > 0 ? SemanticType.Execution : downloaded ? SemanticType.Observation : SemanticType.Presence,
                FirstSeenUtc = times.Count > 0 ? times.Min() : null, LastSeenUtc = times.Count > 0 ? times.Max() : null,
                File = MftParser.SafeText(first.Path), Process = name, User = shown.Select(h => h.Event.User).FirstOrDefault(u => u.Length > 0) ?? "",
                Description = $"{string.Join("; ", paths.Take(5))}{(paths.Count > 5 ? $" și încă {RoText.Count(paths.Count - 5, "cale", "căi")}" : "")}. Surse: {string.Join(", ", all.Select(h => h.Event.Source).Distinct())}.",
                ClassificationReason = runs.Count > 0 ? "Numele este citit dintr-o sursă de execuție." : "Numele arată doar că fișierul a fost descărcat sau este prezent, nu că a rulat.",
                SupportingEvidence = shown.Concat(all.Except(shown)).Take(10).Select(h => Ref(h.Event, h.Event.Source)).ToList(),
                AlternativeExplanations = ["Un fișier redenumit din greșeală, cu terminația scrisă de două ori."],
            });
        }
    }
}
