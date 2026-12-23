using LogAnalyzer.Dfir.Devices;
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

    /// <summary>The devices whose missing keys the installation explains; and those it would explain, but that are not in the list of devices kept at the update, although other sticks are in it.</summary>
    private static (List<(Observed Medium, List<TimelineEvent> Logged)> Rebuilt, List<(Observed Medium, List<TimelineEvent> Logged)> Unlisted) RebuiltByWindows(Ctx c, List<(Observed Medium, List<TimelineEvent> Logged)> missing, List<TimelineEvent> deleted)
    {
        if (c.Input.Windows is not { IsSupported: true } w) return ([], []);
        // Windows Setup copied the USB storage devices that had a key then (DeviceMigration): one that is not among them may have had none already
        var kept = !w.Updated ? [] : c.Events.Where(e => e.Source == "USB" && (DeviceMigration.IsLastPresent(e) || F(e, DeviceMigration.Listed).Length > 0))
            .Select(e => MediaRegister.NormalizeSerial(F(e, "Serial"))).Where(s => s.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var before = OnlyBefore(c, missing, deleted, w).ToLookup(x => kept.Count == 0 || kept.Contains(x.Medium.Serial));
        return ([.. before[true]], [.. before[false]]);
    }

    /// <summary>
    /// The devices of which every trace that has a time is from before the installation: their connections, the mounts and dismounts of their volumes, the records of the storage drivers with their serial, the
    /// files opened from them. A trace at or after it shows that Windows made the key of the device again then, so a key missing now was deleted since: that is never put down to the installation.
    /// </summary>
    private static List<(Observed Medium, List<TimelineEvent> Logged)> OnlyBefore(Ctx c, List<(Observed Medium, List<TimelineEvent> Logged)> missing, List<TimelineEvent> deleted, WindowsRefresh w)
    {
        if (missing.Count == 0) return [];
        var openedSince = c.Events.Where(e => e.Source is "LNK" or "JumpList" && F(e, "VolumeSerial").Length > 0 && UsedAt(e) >= w.Until).Select(e => F(e, "VolumeSerial")).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return missing.Where(x => x.Medium is var m
            && m.Events.Concat(m.Reinstalls).Concat(m.Stays.SelectMany(s => s.Rows)).Concat(m.Witnesses.Values.SelectMany(s => new[] { s.First, s.Last })).All(e => T(e) is not { } t || t < w.Until)
            && !m.VolumeSerials.Overlaps(openedSince)
            && deleted.Where(e => MediaRegister.NormalizeSerial(F(e, "Serial")).Equals(m.Serial, StringComparison.OrdinalIgnoreCase)).All(e => T(e) < w.Until)).ToList();
    }

    /// <summary>What the finding about deleted traces says of the installation: the devices it explains and those it does not, or that its date is not confirmed and so nothing was lowered.</summary>
    private static string WindowsNote(Ctx c, List<(Observed Medium, List<TimelineEvent> Logged)> missing, List<(Observed Medium, List<TimelineEvent> Logged)> rebuilt, List<(Observed Medium, List<TimelineEvent> Logged)> unlisted)
    {
        if (c.Input.Windows is not { } w) return "";
        if (!w.IsSupported) return OnlyBefore(c, missing, [], w).Count > 0 ? w.Unconfirmed : "";
        var notes = new List<string>();
        if (unlisted.Count > 0) notes.Add($"Windows a fost actualizat pe {CaseClock.At(w.At)}, dar lista de dispozitive păstrată atunci, atât cât a putut fi citită, cuprinde alte dispozitive USB de stocare, niciunul cu {(unlisted.Count == 1 ? "seria" : "seriile")} {Serials(unlisted)}. " +
            $"{(unlisted.Count == 1 ? "Cheia lui putea lipsi" : "Cheile lor puteau lipsi")} încă dinainte de actualizare, de aceea lipsa {(unlisted.Count == 1 ? "ei" : "lor")} nu este pusă pe seama actualizării. Ce copiază Windows în acea listă nu este documentat.");
        if (rebuilt.Count > 0) notes.Add($"Alte dispozitive fără cheie, conectate doar înainte de această dată: {Serials(rebuilt)}. {w.Because(DeviceKeys)}");
        return string.Join(" ", notes);
    }

    private static string Serials(List<(Observed Medium, List<TimelineEvent> Logged)> of) =>
        string.Join(", ", of.Take(10).Select(x => x.Medium.Serial)) + (of.Count > 10 ? $" și încă {RoText.Count(of.Count - 10, "dispozitiv", "dispozitive")}" : "");

    /// <summary>No key was deleted as far as the traces show: told for information, without the signal of cleaning.</summary>
    private static Finding RebuiltFinding(Ctx c, List<(Observed Medium, List<TimelineEvent> Logged)> rebuilt)
    {
        var w = c.Input.Windows!;
        bool one = rebuilt.Count == 1;
        var logs = LogsOf(rebuilt.SelectMany(x => x.Logged));
        var times = rebuilt.SelectMany(x => x.Logged.Select(T)).Where(t => t is not null).Select(t => t!.Value).OrderBy(t => t).ToList();
        return new Finding
        {
            FindingId = c.NextId(), RuleId = DeletedTracesRuleId,
            Title = "Dispozitive USB fără cheie în registru" + (w.Updated ? ", conectate doar înainte ca Windows să fie actualizat" : ": lipsa se explică prin instalarea de mai târziu a Windows"),
            PlainWhat = $"Registrul calculatorului nu mai are {(one ? "cheia unui dispozitiv USB pe care Windows l-a văzut conectat" : $"cheile a {RoText.Count(rebuilt.Count, "dispozitiv USB", "dispozitive USB")} pe care Windows le-a văzut conectate")} " +
                        $"doar înainte de {CaseClock.At(w.At)}, când Windows a fost {w.Done} și cheile au fost făcute din nou; lipsa {(one ? "ei" : "lor")} {(w.Updated ? "nu arată o curățare a urmelor" : $"se explică prin instalare, dar {WindowsRefresh.WhoUnknown}")}",
            // an update comes by itself; an installation is somebody's act and takes the older traces away, so a person must look at it, although nothing shows a deletion
            Severity = w.Updated ? Severity.Info : Severity.Low, Category = c.FindingCategory, Classification = Classification.Correlated, Confidence = Confidence.Medium,
            FirstSeenUtc = times[0], LastSeenUtc = times[^1],
            Description = $"Dispozitive din {logs} fără cheie în registru (Enum\\USBSTOR), conectate doar înainte de această dată: {Serials(rebuilt)}. {w.Because(DeviceKeys)}",
            ClassificationReason = $"Corelație între {logs}, registrul fără cheile acestor dispozitive și data la care Windows a fost instalat sau actualizat ultima dată.",
            SemanticType = SemanticType.Observation,
            SupportingEvidence = rebuilt.SelectMany(x => x.Logged.Take(3)).Take(10).Select(e => Ref(e, $"{LogOf(e)} (dispozitiv fără cheie în Registrul Windows)")).ToList(),
            AlternativeExplanations = ["O cheie putea fi ștearsă și înainte de această dată: registrul de acum nu mai poate arăta acest lucru.",
                .. w.Updated ? Array.Empty<string>() : ["O instalare a Windows poate fi o lucrare obișnuită de întreținere sau un mod de a îndepărta urmele: datele din caz nu arată care dintre ele."]],
            MissingEvidence = ["Registrul de dinainte (Windows.old, copii de umbră sau de siguranță), dacă nu a fost adus: acolo se vede dacă dispozitivele aveau cheie."],
        };
    }
}
