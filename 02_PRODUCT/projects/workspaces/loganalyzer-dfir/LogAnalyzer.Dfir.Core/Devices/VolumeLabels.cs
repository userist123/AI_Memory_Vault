using System.Globalization;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// The labels of the volumes that Windows saw, from the SOFTWARE hive. EMDMgmt (the ReadyBoost test) has a key for each volume; its name ends in the label and in the serial of the volume as a
/// decimal number. It is the serial that LNK files write in hexadecimal, so what was opened from a stick is tied to its label by that number, never by the label alone. VolumeInfoCache
/// (Windows Search) keeps the label of a drive letter without a serial: it does not say which medium it was.
/// </summary>
public static class VolumeLabels
{
    public const string EventSource = "Etichete de volum";
    public const string EmdKey = @"Microsoft\Windows NT\CurrentVersion\EMDMgmt", CacheKey = @"Microsoft\Windows Search\VolumeInfoCache";
    /// <summary>Most volumes read from one key; the rest are reported as a gap.</summary>
    public const int MaxVolumes = 2_000;
    private const int MaxName = 128;

    /// <summary>What the name of an EMDMgmt key says. <paramref name="Label"/> is null when the label cannot be told from the name of the disk; <paramref name="Serial"/> is written as in LNK files, „0001E240”.</summary>
    public sealed record Volume(string Disk, string? Label, string Serial, string UsbSerial);

    // the name of the disk ends with the identifier of its interface; after it come the label, which may hold „_” too, and the serial
    private static readonly Regex WithInterface = new(@"^(?<disk>.*?#\{[0-9A-Fa-f-]{36}\})(?<label>.*)$", RegexOptions.CultureInvariant | RegexOptions.Singleline, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);
    private static readonly Regex UsbDisk = new(@"USBSTOR#[^#]+#(?<s>[^#]+?)(?:&\d+)?#", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, LogAnalyzer.Dfir.RegexDefaults.RuleMatchTimeout);

    /// <summary>Null when the name does not end in „_” and a number of 32 bits.</summary>
    public static Volume? Parse(string name)
    {
        int last = name.LastIndexOf('_');
        if (last < 0 || !uint.TryParse(name.AsSpan(last + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var serial)) return null;
        var rest = name[..last];
        var m = WithInterface.Match(rest);
        return new(m.Success ? m.Groups["disk"].Value : rest, m.Success ? m.Groups["label"].Value : null, serial.ToString("X8", CultureInfo.InvariantCulture),
            UsbDisk.Match(rest) is { Success: true } usb ? usb.Groups["s"].Value : "");
    }

    /// <summary>Reads both keys of a SOFTWARE hive; a key that is missing says nothing.</summary>
    public static void Read(RawRegistry reg, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct)
    {
        Each(reg, EmdKey, result, ct, (key, name) =>
        {
            if (Parse(name) is not { } v) return false;
            var label = v.Label is null ? null : ConnectionsFromHere.Shown(v.Label, MaxName);
            var usb = ConnectionsFromHere.Shown(v.UsbSerial, MaxName);
            sink.Add(Event(item, key, EmdKey, name, "EMDMgmt",
                (label is null ? $"Volum văzut de Windows, cu seria {v.Serial}; eticheta nu se poate despărți sigur de numele discului: „{ConnectionsFromHere.Shown(v.Disk, MaxName)}”"
                    : $"Volum văzut de Windows {(label.Length == 0 ? "fără etichetă" : $"cu eticheta „{label}”")}, cu seria {v.Serial}") +
                (v.UsbSerial.Length > 0 ? $"; este al dispozitivului USB cu seria {usb}" : "; registrul nu spune că este de pe un suport amovibil") + " (EMDMgmt). Seria este cea pe care o poartă și scurtăturile spre fișierele de pe volum.",
                new() { ["VolumeLabel"] = label ?? "", ["VolumeSerial"] = v.Serial, ["Serial"] = usb }));
            return true;
        });
        Each(reg, CacheKey, result, ct, (key, name) =>
        {
            var letter = name.TrimEnd(':');
            if (letter.Length != 1 || !char.IsAsciiLetter(letter[0]) || key.Value("VolumeLabel") is not { Type: RawValue.RegSz or RawValue.RegExpandSz } value) return false;
            letter = char.ToUpperInvariant(letter[0]) + ":";
            var label = ConnectionsFromHere.Shown(value.AsText.Trim(), MaxName);
            if (label.Length == 0) return true;   // a volume without a label
            var kind = key.Value("DriveType") is { Type: RawValue.RegDword } t ? t.AsText switch { "2" => "suport amovibil", "3" => "disc fix", "4" => "unitate de rețea", "5" => "unitate optică", "6" => "disc în memorie", _ => "fel necunoscut" } : "fel nespus";
            sink.Add(Event(item, key, CacheKey, name, "VolumeInfoCache",
                $"Windows Search ține minte pentru unitatea {letter} eticheta „{label}” ({kind}). Seria volumului nu este păstrată aici, deci nu se știe ce suport a fost.",
                new() { ["VolumeLabel"] = label, ["Letter"] = letter, ["DriveType"] = kind }));
            return true;
        });
    }

    /// <summary>
    /// The labels of the volumes of one medium, tied by a serial, never by the label or the letter: that of the USB device, when the row names one, else that of the volume, which a copy of the
    /// volume on another device has too. "" when there is none.
    /// </summary>
    public static string Of(IEnumerable<TimelineEvent> timeline, IReadOnlySet<string> volumeSerials, Func<string, bool> isTheDevice)
    {
        static string F(TimelineEvent e, string key) => e.Fields.GetValueOrDefault(key, "");
        var said = timeline.Where(e => e.Source == EventSource && F(e, "VolumeLabel").Length > 0 && F(e, "VolumeSerial") is { Length: > 0 } serial &&
                (F(e, "Serial") is { Length: > 0 } usb ? isTheDevice(usb) : volumeSerials.Contains(serial)))
            .Select(e => $"„{F(e, "VolumeLabel")}” (seria volumului {F(e, "VolumeSerial")}, {e.EvidenceId})").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return said.Count == 0 ? "" : $" {(said.Count == 1 ? "Eticheta volumului" : "Etichetele volumelor")}, din registru (EMDMgmt), după serie: {string.Join(", ", said.Take(3))}{(said.Count > 3 ? $" și încă {said.Count - 3}" : "")}.";
    }

    private static TimelineEvent Event(EvidenceItem item, RawKey key, string parent, string name, string place, string said, Dictionary<string, string> fields) => new()
    {
        Time = Timestamp.FromUtc(key.LastWriteUtc, key.LastWriteUtc.ToString("o", CultureInfo.InvariantCulture), "registry key LastWriteTime"), TimeSemantics = "key last written",
        Source = EventSource, Provider = place, EvidenceId = item.EvidenceId, Summary = said,
        TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium,
        Locator = $@"SOFTWARE\{parent}\{ConnectionsFromHere.Shown(name, 1024)}", Fields = new(fields, StringComparer.OrdinalIgnoreCase),
    };

    /// <summary>Gives each subkey to <paramref name="read"/>, which says whether it has the known form; what is damaged, unknown or over the limit is a gap.</summary>
    private static void Each(RawRegistry reg, string path, ParseResult result, CancellationToken ct, Func<RawKey, string, bool> read)
    {
        int n = 0, unread = 0;
        bool capped = false, whole = true;
        try
        {
            if (reg.OpenKey(path) is not { } parent) return;
            foreach (var offset in reg.ChildOffsets(parent))
            {
                ct.ThrowIfCancellationRequested();
                if (++n > MaxVolumes) { capped = true; break; }
                try
                {
                    var key = reg.ReadChild(parent, offset);
                    if (read(key, key.Path[(parent.Path.Length + 1)..])) result.Records++; else unread++;
                }
                catch (InvalidDataException) { unread++; }
            }
        }
        catch (InvalidDataException) { whole = false; }
        var leaf = path[(path.LastIndexOf('\\') + 1)..];
        if (unread > 0 || !whole)
        {
            result.MalformedRecords += Math.Max(unread, 1);
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, whole ? $"{RoText.Count(unread, "volum", "volume")} din {leaf} nu {(unread == 1 ? "a putut fi citit" : "au putut fi citite")} (date corupte sau nume de altă formă)" : $"cheia {leaf} nu a putut fi citită, cu tot ce este în ea (date corupte)",
                "Pot lipsi etichete de volume văzute de Windows", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
        }
        if (capped)
            result.Gaps.Add(new EvidenceGap(EventSource, EvidenceStatus.Partial, $"peste {RoText.Number(MaxVolumes)} de volume în {leaf}; restul nu au fost citite", "Etichetele de după limită lipsesc din cronologie", "Citirea cheii din registrul copiat, cu altă unealtă", "Posibil"));
    }
}
