using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// The devices without a key in the registry whose keys Windows itself made anew: a big update (or a new installation) rebuilds <c>Enum\USBSTOR</c>, <c>Enum\USB</c> and the portable devices,
/// so a device last connected before it has no key and nobody deleted anything. Only for a date that another trace confirms (<see cref="WindowsRefresh.SupportedBy"/>), only for a device
/// with no trace after it, and never when a deleted key of the device was recovered that is not surely older.
/// </summary>
public static partial class Wp14Rules
{
    private const string DeviceKeys = "cheile dispozitivelor USB din registru";

    private static bool RebuiltByWindows(Ctx c, Observed m, List<TimelineEvent> deleted) => c.Input.Windows is { IsSupported: true } w && OnlyBefore(m, deleted, w);

    /// <summary>Every trace of the device that has a time is from before the installation.</summary>
    private static bool OnlyBefore(Observed m, List<TimelineEvent> deleted, WindowsRefresh w) =>
        m.Events.All(e => T(e) is not { } t || t < w.At)
        && deleted.Where(e => MediaRegister.NormalizeSerial(F(e, "Serial")).Equals(m.Serial, StringComparison.OrdinalIgnoreCase)).All(e => T(e) < w.At);

    /// <summary>What the finding about deleted traces says of the installation: the devices it explains, or that its date is not confirmed and so nothing was lowered.</summary>
    private static string WindowsNote(Ctx c, List<(Observed Medium, List<TimelineEvent> Logged)> missing, List<(Observed Medium, List<TimelineEvent> Logged)> rebuilt) =>
        rebuilt.Count > 0 ? $"Alte dispozitive fără cheie, conectate doar înainte de această dată: {Serials(rebuilt)}. {c.Input.Windows!.Because(DeviceKeys)}"
        : c.Input.Windows is { IsSupported: false } w && missing.Any(x => OnlyBefore(x.Medium, [], w)) ? w.Unconfirmed : "";

    private static string Serials(List<(Observed Medium, List<TimelineEvent> Logged)> of) =>
        string.Join(", ", of.Take(10).Select(x => x.Medium.Serial)) + (of.Count > 10 ? $" și încă {RoText.Count(of.Count - 10, "dispozitiv", "dispozitive")}" : "");

    /// <summary>No key was deleted as far as the traces show: told for information, without the signal of cleaning.</summary>
    private static Finding RebuiltFinding(Ctx c, List<(Observed Medium, List<TimelineEvent> Logged)> rebuilt)
    {
        var w = c.Input.Windows!;
        bool one = rebuilt.Count == 1;
        var times = rebuilt.SelectMany(x => x.Logged.Select(T)).Where(t => t is not null).Select(t => t!.Value).OrderBy(t => t).ToList();
        return new Finding
        {
            FindingId = c.NextId(), RuleId = DeletedTracesRuleId,
            Title = $"Dispozitive USB fără cheie în registru, conectate doar înainte ca Windows să fie {w.Done}",
            PlainWhat = $"Registrul calculatorului nu mai are {(one ? "cheia unui dispozitiv USB pe care Windows l-a văzut conectat" : $"cheile a {RoText.Count(rebuilt.Count, "dispozitiv USB", "dispozitive USB")} pe care Windows le-a văzut conectate")} " +
                        $"doar înainte de {CaseClock.At(w.At)}, când Windows a fost {w.Done} și cheile au fost făcute din nou; lipsa {(one ? "ei" : "lor")} nu arată o curățare a urmelor",
            Severity = Severity.Info, Category = c.FindingCategory, Classification = Classification.Correlated, Confidence = Confidence.Medium,
            FirstSeenUtc = times[0], LastSeenUtc = times[^1],
            Description = $"Dispozitive din jurnalul Partition/Diagnostic 1006 fără cheie în registru (Enum\\USBSTOR), conectate doar înainte de această dată: {Serials(rebuilt)}. {w.Because(DeviceKeys)}",
            ClassificationReason = "Corelație între jurnalul Partition/Diagnostic 1006, registrul fără cheile acestor dispozitive și data la care Windows a fost instalat sau actualizat ultima dată.",
            SemanticType = SemanticType.Observation,
            SupportingEvidence = rebuilt.SelectMany(x => x.Logged.Take(3)).Take(10).Select(e => Ref(e, "Partition/Diagnostic 1006 (dispozitiv fără cheie în Registrul Windows)")).ToList(),
            AlternativeExplanations = ["O cheie putea fi ștearsă și înainte de această dată: registrul de acum nu mai poate arăta acest lucru."],
            MissingEvidence = ["Registrul de dinainte (Windows.old, copii de umbră sau de siguranță), dacă nu a fost adus: acolo se vede dacă dispozitivele aveau cheie."],
        };
    }
}
