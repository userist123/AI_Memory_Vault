using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Profile;

namespace LogAnalyzer.Dfir.Analysis;

public static partial class Wp11Rules
{
    /// <summary>
    /// REMOTE-TOOL-LISTED (Low, „de verificat”; Medium for the few tools known from attacks, whether the list itself says it or not): a program whose file name is in the public list LOLRMM (<see cref="RemoteAccessNames"/>) and that the curated catalogue of <see cref="Tools"/>
    /// does not have. The same traces are read, with one lookup for each row, and one finding is made for each tool. A name is all there is to go on, so a run does not raise it, it never
    /// counts in the rule about two tools on one station, and every sentence speaks of the name of the file: the tool is named once, as what the list says. A program the curated catalogue
    /// knows is left to it.
    /// </summary>
    private static void ListedTools(Ctx c, List<Finding> o)
    {
        if (RemoteAccessNames.Gap() is not null) return;   // the investigation says that the list could not be read
        var list = RemoteAccessNames.Default;
        var curated = c.Data.Tools.Tools.SelectMany(t => t.Executables.Concat(t.ConditionalExecutables)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var curatedNames = c.Data.Tools.Tools.SelectMany(t => t.Aliases.Append(t.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string? ToolOf(string path) => list.ToolOf(path) is { } tool && !curatedNames.Contains(tool) && !curated.Contains(WinPath.GetFileName(path.Trim().Trim('"'))) ? tool : null;

        var found = new SortedDictionary<string, List<(ToolHit Hit, string File, bool Ran)>>(StringComparer.OrdinalIgnoreCase);
        void Hit(TimelineEvent e, string kind, bool ran, string path, params string[] names)
        {
            foreach (var name in names)
                if (ToolOf(name) is { } tool)
                {
                    if (!found.TryGetValue(tool, out var hits)) found[tool] = hits = [];
                    hits.Add((new(e, kind, path, Sha256sOf(e).FirstOrDefault() ?? ""), WinPath.GetFileName(name.Trim().Trim('"')).ToLowerInvariant(), ran));
                    return;
                }
        }
        foreach (var e in c.Events)
        {
            if (e.Source is "Prefetch" or "BAM" or "UserAssist" || PcaLaunchParser.IsStart(e)) Hit(e, e.Source, true, ExePath(e), e.Process, e.Path);
            else if (e.Source is "Amcache" or "ShimCache" or "MUICache" or "WindowsSearch") Hit(e, e.Source, false, e.Path, e.Path, e.Process);
            else if (Ev(e, "System", 7045) || Ev(e, "Security", 4697))
            {
                var image = F(e, "ImagePath", "ServiceFileName"); var exe = ToolServiceExe(image);
                if (ToolOf(exe) is null && ToolInnerExe(image, t => ToolOf(t) is not null) is { } inner) exe = inner;
                Hit(e, "serviciu " + e.EventId, false, exe, exe);
            }
        }
        foreach (var p in ProcessStarts(c.Events)) Hit(p.Event, p.Event.EventId == "4688" ? "4688" : "Sysmon 1", true, p.Image.Trim().Trim('"'), p.Image);

        foreach (var (tool, hits) in found)
        {
            var paths = hits.Select(h => h.Hit.Path).Where(p => p.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var files = hits.Select(h => h.File).Distinct(StringComparer.Ordinal).ToList();
            var approved = ApprovedSoftwareMatcher.Match(c.Profile, files.Select(f => WinPath.GetFileNameWithoutExtension(f)).Append(tool), paths, hits.Select(h => h.Hit.Hash).Where(h => h.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase));
            // as for the curated tools: an approval by name alone covers only the copies in Program Files and Windows
            if (approved is not null && approved.PathPattern.Trim().Length == 0 && approved.Sha256.Trim().Length == 0 && !paths.All(ToolStandardLocation)) approved = null;
            // the time of a ShimCache or Windows Search entry is that of the file, not of the trace: used and cited only when there is nothing else
            var cited = hits.Exists(h => h.Hit.Kind is not ("ShimCache" or "WindowsSearch")) ? hits.Where(h => h.Hit.Kind is not ("ShimCache" or "WindowsSearch")).ToList() : hits;
            var times = cited.Select(h => T(h.Hit.Event)).Where(t => t is not null).Order().ToList();
            bool ran = hits.Exists(h => h.Ran);
            var attacks = list.KnownFromAttacks(tool);
            var file = ran ? hits.Find(h => h.Ran).File : files[0];   // a tool can have several files: the one that was started is named
            o.Add(new Finding
            {
                FindingId = c.NextId(), RuleId = "REMOTE-TOOL-LISTED", Title = (attacks ? "Program cu numele unei unelte cunoscute din atacuri (lista publică LOLRMM): " : "Program cu un nume din lista publică LOLRMM a uneltelor de acces de la distanță: ") + file + (approved is not null ? " (aprobat în profil)" : ""),
                Severity = attacks ? Severity.Medium : approved is not null ? Severity.Info : Severity.Low, Category = "Command and Control", MitreTechniqueId = "T1219",
                Classification = Classification.Direct, Confidence = Confidence.Low, SemanticType = ran ? SemanticType.Execution : SemanticType.Presence, Host = OneHost(hits.Select(h => h.Hit.Event)),
                FirstSeenUtc = times.FirstOrDefault(), LastSeenUtc = times.LastOrDefault(), Process = file, File = ToolSafe(paths.FirstOrDefault() ?? ""),
                PlainWhat = $"{(ran ? "A fost pornit" : "Există")} un program cu numele de fișier {PlainPhrases.Q(file)}, nume aflat în lista publică LOLRMM a uneltelor de acces de la distanță{(attacks ? ", la o unealtă cunoscută din atacuri" : "")}; " +
                            (ran ? "de verificat ce program este și dacă este aprobat" : "urmele nu arată că a fost pornit"),
                Description = $"Urme: {string.Join(", ", hits.GroupBy(h => h.Hit.Kind).Select(g => $"{g.Count()} × {g.Key}"))}; {CaseClock.Span(times.FirstOrDefault(), times.LastOrDefault())}." +
                              (paths.Count > 0 ? $" Căi: {Join(paths.Select(ToolSafe), 4)}." : "") +
                              $" De verificat: programul este recunoscut numai după numele fișierului ({Join(files, 3)}), trecut în lista publică LOLRMM din {list.DateText} la unealta {PlainPhrases.Q(tool)}; alt program poate avea același nume. " +
                              (attacks ? (list.ListSaysSo(tool) ? "Descrierea din listă nu arată un produs legitim, ci o unealtă cunoscută din atacuri" : "Unealta cu acest nume este cunoscută mai ales din atacuri, deși lista nu o spune") +
                                         "; numele singur nu arată că este chiar ea. Urmele nu arată o sesiune sau cine s-a conectat."
                                       : "Uneltele din listă sunt de obicei legitime (suport tehnic, administrare), dar le folosesc și atacatorii; lista nu spune că programul este dăunător, iar urmele nu arată o sesiune sau cine s-a conectat.") +
                              (approved is not null ? $" Software aprobat în profil: {ToolSafe(approved.Name)}." : ""),
                ClassificationReason = "Numele fișierului este în lista publică LOLRMM din program și nu este în catalogul propriu al uneltelor de acces de la distanță.",
                SupportingEvidence = cited.GroupBy(h => h.Hit.Kind).Select(g => g.First()).Concat(cited).Distinct().Take(ToolMaxEvidence).Select(h => Ref(h.Hit.Event, $"{h.Hit.Kind} {h.File}")).ToList(),
                AlternativeExplanations = attacks ? ["Un alt program, cu același nume de fișier.", "O copie păstrată pentru analiză."]
                    : ["Suport tehnic sau administrare legitimă; aplicația poate fi aprobată de organizație, dar netrecută în profil.", "Un alt program, cu același nume de fișier."],
                RecommendedNextSteps = attacks ? ["Nu ștergeți nimic: aflați ce program este (semnătura digitală, producătorul) și anunțați un specialist, care să păstreze o copie a fișierului.", "Aflați cine l-a pus pe stație și când."] : [],
            });
        }
    }
}
