using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>One dated trace of a medium from any source, with where the source came from (live log, archived log, Windows.old, shadow copy).</summary>
public sealed record MediumTrace(DateTimeOffset WhenUtc, string Source, string Meaning, string Origin, TimelineEvent Event)
{
    public string Text => $"{LogAnalyzer.Dfir.Language.CaseClock.At(WhenUtc)} · {Source}" + (Meaning.Length > 0 ? $" ({Meaning})" : "") + (Origin.Length > 0 ? $" · {Origin}" : "");
}

/// <summary>
/// E1: where an evidence item came from, as a short Romanian label for the connection history: an archived event log (Archive-*.evtx), the
/// Windows.old folder of a previous installation, or a Volume Shadow Copy. "" = the current system.
/// </summary>
public static class EvidenceOrigin
{
    public static string Label(EvidenceItem e) => Label(e.OriginalPath + " " + e.Notes);

    public static string Label(string pathOrNotes)
    {
        var p = pathOrNotes.Replace('/', '\\');
        string shadow = "";
        var i = p.IndexOf("HarddiskVolumeShadowCopy", StringComparison.OrdinalIgnoreCase);
        if (i >= 0)
        {
            var digits = new string(p[(i + "HarddiskVolumeShadowCopy".Length)..].TakeWhile(char.IsDigit).ToArray());
            shadow = "copie de umbră (VSS) " + digits;
        }
        var parts = new List<string>();
        if (shadow.Length > 0) parts.Add(shadow);
        if (p.Contains(@"\Windows.old\", StringComparison.OrdinalIgnoreCase)) parts.Add("Windows.old (instalare anterioară)");
        if (System.Text.RegularExpressions.Regex.IsMatch(p, @"(^|\\|\s)Archive-[^\\]+\.evtx", System.Text.RegularExpressions.RegexOptions.IgnoreCase, TimeSpan.FromMilliseconds(200)))
            parts.Add("jurnal arhivat");
        return string.Join(", ", parts);
    }

    /// <summary>evidence id → origin label, only for items that are not from the current system.</summary>
    public static Dictionary<string, string> Map(IEnumerable<EvidenceItem> evidence) =>
        evidence.Select(e => (e.EvidenceId, L: Label(e))).Where(x => x.L.Length > 0).ToDictionary(x => x.EvidenceId, x => x.L, StringComparer.Ordinal);
}

public static partial class Wp14Rules
{
    internal const string HistoryRuleId = "MEDIA-HISTORY";

    /// <summary>Every dated trace of a medium from every source, oldest first.</summary>
    public static IReadOnlyList<MediumTrace> History(IReadOnlyList<TimelineEvent> events, string serial, IReadOnlyDictionary<string, string>? origins = null)
    {
        var norm = LogAnalyzer.Dfir.Registers.MediaRegister.NormalizeSerial(serial);
        var m = ObservedUsb(events).FirstOrDefault(o => o.Serial.Equals(norm, StringComparison.OrdinalIgnoreCase));
        return m is null ? [] : Traces(m, origins);
    }

    private static List<MediumTrace> Traces(Observed m, IReadOnlyDictionary<string, string>? origins) =>
        m.Events.Concat(m.Reinstalls).Where(e => T(e) is not null && !LogAnalyzer.Dfir.Devices.NtfsVolumeLog.Is(e))
            .Select(e => new MediumTrace(T(e)!.Value, TraceSource(e), e.TimeSemantics is "recorded" ? "" : LogAnalyzer.Dfir.Language.TimeSources.Ro(e.TimeSemantics), origins?.GetValueOrDefault(e.EvidenceId) ?? "", e))
            .Concat(VolumeTraces(m, origins)).Concat(WitnessTraces(m, origins))
            .GroupBy(t => (t.WhenUtc, t.Source)).Select(g => g.First())
            .OrderBy(t => t.WhenUtc).ToList();

    private static string TraceSource(TimelineEvent e) =>
        LogAnalyzer.Dfir.Devices.DeviceMigration.IsLastPresent(e) ? "registrul SYSTEM (dispozitive copiate la actualizarea Windows)"
        : e.Source == "USB" ? "registrul SYSTEM (USBSTOR / proprietăți dispozitiv)"
        : e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase) ? $"{e.Source["EventLog:".Length..]} {e.EventId}"
        : e.Source == LogAnalyzer.Dfir.Devices.SetupApiLogParser.SourceName ? "jurnalul de instalare a dispozitivelor (setupapi.dev.log)"
        : e.Source;

    /// <summary>
    /// „a fost văzut prima dată pe … (instalarea driverului) și are o conectare dovedită, de 37 de minute, pe …, între orele 09:15 și 09:52” for an installation that stands apart from the
    /// one connection with its removal; the counted moments otherwise. The two together were read as two connections, or as one (tester P3-19).
    /// </summary>
    private static string HistoryStory(Observed m)
    {
        var (count, detail) = Moments(m);
        var apart = InstallsApart(m);
        if (count != "o conectare dovedită" || Connections(m).Where(x => !apart.Contains(x.ConnectUtc)).ToList() is not [{ DisconnectUtc: { } end } one] || apart.Count == 0 || apart[0] >= one.ConnectUtc
            || m.Present.Any(e => T(e) < apart[0] - OneArrival))
            return $"are {count}: {detail}";
        var span = LogAnalyzer.Dfir.Language.PlainStory.When(one.ConnectUtc, end, LogAnalyzer.Dfir.Language.CaseClock.Zone);
        return $"a fost văzut prima dată {PlainMoment(apart[0])} (instalarea driverului) și are {count}, de {PlainPhrases.Duration(end - one.ConnectUtc)}, {char.ToLowerInvariant(span[0])}{span[1..]}";
    }

    /// <summary>One MEDIA-HISTORY finding per medium: the full connection history from every source, earliest evidence first and named.</summary>
    internal static void HistoryFindings(Ctx c, List<Finding> o)
    {
        var origins = c.Input.EvidenceOrigins;
        foreach (var m in ObservedUsb(c.Events).Where(m => m.Serial.Length > 0))
        {
            var traces = Traces(m, origins);
            if (traces.Count == 0) continue;
            var first = traces[0];
            var fromOld = traces.Count(t => t.Origin.Length > 0);
            var sources = traces.Select(t => t.Source).Distinct().ToList();
            var desc = $"Istoricul conectărilor suportului {m.Serial}, din {LogAnalyzer.Dfir.Language.RoText.CountFem(sources.Count, "sursă", "surse")} ({string.Join(", ", sources)}): {LogAnalyzer.Dfir.Language.RoText.Count(traces.Count, "urmă datată", "urme datate")}. " +
                       $"Cea mai veche dovadă: {first.Text}. " +
                       (fromOld > 0 ? $"{fromOld} urme provin din surse istorice (jurnale arhivate, Windows.old sau copii de umbră). " : "Nicio urmă din jurnale arhivate, Windows.old sau copii de umbră (nu au fost aduse sau nu conțin suportul). ") +
                       "Urme: " + string.Join("; ", traces.Take(20).Select(t => t.Text)) + (traces.Count > 20 ? $"; și încă {traces.Count - 20}." : ".");
            o.Add(new Finding
            {
                FindingId = c.NextId(), RuleId = HistoryRuleId,
                Title = $"Istoricul conectărilor suportului {m.Serial}: prima dovadă {LogAnalyzer.Dfir.Language.CaseClock.At(first.WhenUtc)}",
                Severity = Severity.Info, Category = c.FindingCategory, Classification = Classification.Direct, Confidence = Confidence.Medium,
                FirstSeenUtc = first.WhenUtc, LastSeenUtc = traces[^1].WhenUtc, Description = desc,
                PlainWhat = AsDevice(m, $"Stick-ul {PlainPhrases.Q(PlainName(Kind(m)))} {HistoryStory(m)}{LastStayStory(m)} (este posibil să fi fost conectat și mai devreme sau și în alte momente, neînregistrate)"),
                ClassificationReason = "Fiecare urmă vine direct dintr-o sursă (jurnal, registru); cea mai veche nu este neapărat prima conectare: sursele mai vechi pot lipsi.",
                SemanticType = SemanticType.Presence,
                SupportingEvidence = traces.Take(15).Select(t => Ref(t.Event, t.Text)).ToList(),
                AlternativeExplanations =
                [
                    "Cea mai veche urmă găsită nu este neapărat prima conectare: jurnalele mai vechi pot fi suprascrise, șterse sau neaduse.",
                    "Unele urme (instalarea driverului, proprietățile dispozitivului) se reînnoiesc la actualizări sau reinstalări, fără o conectare nouă.",
                    "Istoricul arată prezența suportului pe stație, nu cine l-a folosit și nici ce s-a copiat.",
                    .. VolumeLogLimits(m),
                ],
                MissingEvidence = fromOld > 0 ? [] : ["Jurnalele arhivate (Archive-*.evtx), Windows.old\\Windows\\System32\\winevt și config sau copiile de umbră pot conține conectări mai vechi."],
            });
        }
    }
}
