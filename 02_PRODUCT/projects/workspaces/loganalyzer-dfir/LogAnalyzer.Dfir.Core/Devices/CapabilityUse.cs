using System.Buffers.Binary;
using System.Globalization;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// The last use of the camera and of the microphone, program by program, as the Capability Access Manager of Windows 10 1903 and later writes it in NTUSER.DAT (one account) and in
/// SOFTWARE (the whole computer): <c>ConsentStore\{webcam,microphone}\NonPackaged\&lt;path with # for \&gt;</c> and, beside NonPackaged, one key per Store application, values
/// <c>LastUsedTimeStart</c> and <c>LastUsedTimeStop</c> (REG_QWORD, FILETIME; the stop is 0 while the device is in use). Only the last use of each program is kept.
/// It tells the program, never what was filmed or recorded. Names and values can be written by whoever can write the hive: names are cleaned, the number of keys is limited,
/// a time outside the calendar, before <see cref="MinYear"/> or in the future is kept as a number and never placed on the timeline.
/// </summary>
public static class CapabilityUse
{
    public const string EventSource = "Cameră și microfon";
    /// <summary>A field that only the rows of the history kept by Windows 11 (CapabilityAccessManager.db) have: they do not come from the registry.</summary>
    public const string HistoryField = "Capability";
    public const string UserKey = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";
    public const string MachineKey = @"Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore";
    /// <summary>Most program keys read for one device in one hive; the rest are reported as a gap.</summary>
    public const int MaxPrograms = 2_000;
    /// <summary>Windows writes these values since version 1903 (2019); an earlier year is a wrong clock or a written value.</summary>
    public const int MinYear = 2018;
    public const string DeviceField = "Device", Camera = "cameră", Microphone = "microfon";
    private const string StartValue = "LastUsedTimeStart", StopValue = "LastUsedTimeStop", Unpackaged = "NonPackaged";
    private const int MaxNameChars = 1024;

    /// <summary>
    /// One event per program that used the camera or the microphone. <paramref name="account"/> is the profile of the hive, null for the hive of the computer.
    /// <paramref name="sayMissing"/>: a hive of a person without this evidence is said, once (an older Windows does not keep it).
    /// </summary>
    public static void Read(RawRegistry reg, string hiveLabel, string root, string? account, bool sayMissing, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        if (reg.OpenKey(root) is null)
        {
            if (sayMissing)
                result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.NotAvailable, "registrul contului nu are evidența folosirii camerei și a microfonului (Windows o ține de la Windows 10 1903)",
                    "Nu se știe ce programe au folosit camera sau microfonul în acest profil", "", "Nu"));
            return;
        }
        ReadDevice(reg, hiveLabel, $@"{root}\webcam", Camera, account, item, sink, result, ct);
        ReadDevice(reg, hiveLabel, $@"{root}\microphone", Microphone, account, item, sink, result, ct);
    }

    private static void ReadDevice(RawRegistry reg, string hiveLabel, string keyPath, string device, string? account, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        int read = 0, damaged = 0, badTimes = 0;
        bool capped = false;
        try
        {
            if (reg.OpenKey(keyPath) is not { } deviceKey) return;
            foreach (var (key, name, packaged) in Programs(reg, deviceKey))
            {
                ct.ThrowIfCancellationRequested();
                if (++read > MaxPrograms) { capped = true; break; }
                if (key is null) { damaged++; continue; }
                var (start, startWritten) = TimeOf(key, StartValue);
                if (startWritten is null) continue;                       // permission only: the program never used the device
                if (startWritten.Length == 0) { damaged++; continue; }    // not the known type
                if (!start.IsKnown) badTimes++;
                sink.Add(Event(hiveLabel, key, name, packaged, device, account, item, start, startWritten));
                result.Records++;
            }
        }
        catch (InvalidDataException) { damaged++; }   // the programs already read stay; the other device is still read

        var what = device == Camera ? "camerei" : "microfonului";
        if (damaged > 0)
        {
            result.MalformedRecords += damaged;
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.Count(damaged, "cheie", "chei")} din evidența folosirii {what} nu {(damaged == 1 ? "a putut fi citită" : "au putut fi citite")} (date corupte sau de alt tip)",
                $"Pot lipsi programe care au folosit {(device == Camera ? "camera" : "microfonul")}", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
        }
        if (badTimes > 0)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"{RoText.Count(badTimes, "program are", "programe au")} în evidența folosirii {what} o oră care nu poate fi reală (în afara calendarului, dinaintea anului {MinYear} sau din viitor)",
                "Programele sunt în listă, fără loc pe cronologie; valoarea din registru este păstrată", "", "Nu"));
        if (capped)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"peste {RoText.Number(MaxPrograms)} de programe în evidența folosirii {what}; restul nu au fost citite",
                "Programele de după limită lipsesc din cronologie", "Citirea cheii din registrul copiat, cu altă unealtă", "Posibil"));
    }

    /// <summary>The program keys of one device: Store applications directly under it, classic programs under NonPackaged. A key that cannot be read is null.</summary>
    private static IEnumerable<(RawKey? Key, string Name, bool Packaged)> Programs(RawRegistry reg, RawKey device)
    {
        foreach (var off in reg.ChildOffsets(device))
        {
            var app = Child(reg, device, off);
            if (app is null) { yield return (null, "", true); continue; }
            var name = app.Path[(device.Path.Length + 1)..];
            if (!name.Equals(Unpackaged, StringComparison.OrdinalIgnoreCase)) { yield return (app, name, true); continue; }
            foreach (var inner in reg.ChildOffsets(app))
                yield return Child(reg, app, inner) is { } program ? (program, program.Path[(app.Path.Length + 1)..], false) : (null, "", false);
        }
    }

    private static RawKey? Child(RawRegistry reg, RawKey parent, int offset)
    {
        try { return reg.ReadChild(parent, offset); }
        catch (InvalidDataException) { return null; }
    }

    /// <summary>The time and the number written; null when there is no value or it is 0, "" when the value is not eight bytes.</summary>
    private static (Timestamp Time, string? Written) TimeOf(RawKey key, string valueName)
    {
        if (key.Value(valueName) is not { } v) return (Timestamp.Unknown(), null);
        if (v.Data.Length != 8) return (Timestamp.Unknown(), "");
        long ft = BinaryPrimitives.ReadInt64LittleEndian(v.Data);
        if (ft == 0) return (Timestamp.Unknown(), null);
        var written = ft.ToString(CultureInfo.InvariantCulture);
        var time = Timestamp.FromFileTime(ft, "FILETIME din registru (UTC)");
        return time.Utc is { } utc && utc.Year >= MinYear && utc <= DateTimeOffset.UtcNow + RemoteToolLogText.FutureTolerance ? (time, written) : (Timestamp.Unknown(written), written);
    }

    private static TimelineEvent Event(string hiveLabel, RawKey key, string keyName, bool packaged, string device, string? account, EvidenceItem item, Timestamp start, string startWritten)
    {
        bool camera = device == Camera;
        // the file name is taken from the name as written: the cleaned text may end with the note about the characters that were removed
        var written = !keyName.Any(char.IsLetterOrDigit) ? "(nume necitibil)" : packaged ? keyName : keyName.Replace('#', '\\');
        var path = packaged ? "" : RemoteToolLogText.Sane(written, MaxNameChars);
        var program = RemoteToolLogText.Sane(!packaged && WinPath.GetFileName(written) is { Length: > 0 } n ? n : written);
        var (stop, stopWritten) = TimeOf(key, StopValue);
        bool stopIsZero = stopWritten is null && key.Value(StopValue) is not null;
        var until = stop.Utc is { } end && start.Utc is { } begin
            ? end >= begin ? $"până la {CaseClock.At(end)}" : $"cu o oră de oprire dinaintea pornirii ({CaseClock.At(end)}), deci cel puțin una dintre ore nu este reală"
            : stopIsZero ? "fără oprire notată (la copierea registrului era în folosire sau programul se oprise brusc)" : "fără o oră de oprire care să poată fi citită";
        return new TimelineEvent
        {
            Time = start, TimeSemantics = $"începutul ultimei folosiri a {(camera ? "camerei" : "microfonului")} de către program, notat de Windows",
            Source = EventSource, EvidenceId = item.EvidenceId, Path = path, Process = program,
            Summary = $"{(camera ? "Camera a fost folosită" : "Microfonul a fost folosit")} de {(packaged ? "aplicația " : "")}{program}, {until}; ultima folosire notată de Windows " +
                      (account is null ? "pentru tot calculatorul, fără cont" : $"în profilul „{account}”") + $"{(start.IsKnown ? "" : ", cu o oră imposibilă în registru")}. Arată programul, nu ce s-a {(camera ? "filmat" : "înregistrat")}.",
            TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
            Locator = $@"{hiveLabel}\{key.Path}\{StartValue}",
            Fields =
            {
                [DeviceField] = device, ["Program"] = packaged ? program : path, ["Packaged"] = packaged ? "true" : "false", ["Account"] = account ?? "", ["Hive"] = hiveLabel,
                ["Key"] = key.Path, ["ValueName"] = StartValue, [StartValue] = startWritten, [StopValue] = stopIsZero ? "0" : stopWritten ?? "",
            },
        };
    }
}
