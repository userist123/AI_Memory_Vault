using System.Buffers.Binary;
using System.Globalization;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Registers;
using LogAnalyzer.Dfir.RemoteTools;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// The USB storage devices of the Windows before a big update, as Windows Setup copied them: <c>…\Control\DeviceMigration\Devices\{USBSTOR, USB, SWD\WPDBUSENUM}\&lt;device&gt;\&lt;instance&gt;</c>,
/// under <c>Setup\Upgrade\PnP\CurrentControlSet</c> and under the present control set. The update makes <c>Enum\USBSTOR</c> anew, so these are often the only trace of a stick used before it.
/// <c>LastPresentDate</c> (eight bytes, FILETIME) is written for a device that was not connected then: when it was last present, which can be its removal, so it proves no connection.
/// Only storage devices that have no key in Enum are told; an internal disk (<c>SCSI</c>, <c>STORAGE</c>) is never read here. That a device is only here is not a sign of cleaning.
/// Names and values can be written by whoever can write the hive: names are cleaned, the number of instances is limited, a date that cannot be real is never placed on the timeline.
/// </summary>
public static class DeviceMigration
{
    /// <summary>The „Interface” field of these rows, and the meaning of their time (a reopened case keeps only the second).</summary>
    public const string Interface = "DeviceMigration", Meaning = "USB device last present before the Windows upgrade (DeviceMigration)";
    public const string Channel = "DeviceMigration (SYSTEM)";
    /// <summary>The field that marks the row of a device which has a key now and was copied too: it is told from its key only, and the rules must still know what the list holds.</summary>
    public const string Listed = "DeviceMigrationListed";
    /// <summary>Most instances read from one hive; the rest are reported as a gap.</summary>
    public const int MaxInstances = 20_000;
    private const string Devices = @"Control\DeviceMigration\Devices", InSetup = @"Setup\Upgrade\PnP\CurrentControlSet\" + Devices;
    private const int MaxNameChars = 200;

    public static bool IsLastPresent(TimelineEvent e) => e.TimeSemantics == Meaning;

    /// <summary>When the device was last present before the update, for the sentence about its moments; null when no row says it.</summary>
    public static DateTimeOffset? LastPresent(IEnumerable<TimelineEvent> of) => of.Where(IsLastPresent).Max(e => e.Time.Utc);

    /// <summary>What Setup kept of one device, from up to three keys of it.</summary>
    private sealed class Copy
    {
        public string Device = "", Instance = "", VidPid = "", Name = "", Written = "", Locator = "";
        public DateTimeOffset? At;
        public bool WasConnected, BadDate;
    }

    /// <summary>Marks the fields of a device with a key in Enum when Setup had copied it too.</summary>
    /// <param name="withKey">What <see cref="Read"/> gave.</param>
    public static void Mark(Dictionary<string, string> fields, string instance, IReadOnlySet<string> withKey) { if (withKey.Contains(Serial(instance))) fields[Listed] = "da"; }

    /// <summary>One row per device that has no key of its own in Enum. Returns how many there are.</summary>
    /// <param name="withKey">Receives the serials of the copied devices that have a key now, for <see cref="Mark"/>.</param>
    public static int Read(RawRegistry reg, string controlSet, EvidenceItem item, IEventSink sink, ParseResult result, CancellationToken ct, ISet<string>? withKey = null)
    {
        var copies = new Dictionary<string, Copy>(StringComparer.OrdinalIgnoreCase);
        int read = 0, damaged = 0;
        foreach (var root in new[] { InSetup, $@"{controlSet}\{Devices}" })
            foreach (var bus in new[] { "USBSTOR", "USB", "SWD" })
                if (read <= MaxInstances) Collect(reg, $@"{root}\{bus}", bus, copies, ref read, ref damaged, ct);
        if (copies.Count > 0)
            foreach (var serial in InEnum(reg, controlSet, ct))
                if (copies.Remove(serial)) withKey?.Add(serial);

        foreach (var (serial, c) in copies)
        {
            var (vendor, product) = DeviceRules.VendorProduct($@"USBSTOR\{c.Device}\{c.Instance}");
            (vendor, product) = (RemoteToolLogText.Sane(vendor, MaxNameChars), RemoteToolLogText.Sane(product, MaxNameChars));
            var label = $"{vendor} {product}".Trim() is { Length: > 0 } known ? known : c.Name.Length > 0 ? c.Name : "dispozitiv de stocare";
            var when = c.At is { } t ? $"prezent ultima dată la {CaseClock.At(t)}" : c.WasConnected ? "conectat când a început actualizarea (ora nu este notată)" : "fără o dată a ultimei prezențe care să poată fi citită";
            sink.Add(new TimelineEvent
            {
                Time = c.At is { } at ? Timestamp.FromUtc(at.UtcDateTime, c.Written, "FILETIME din registru (UTC)") : Timestamp.Unknown(c.Written), TimeSemantics = Meaning,
                Source = "USB", EvidenceId = item.EvidenceId,
                Summary = $"USB {label} ({serial}): cunoscut dinainte de actualizarea Windows, {when}. Actualizarea reface cheile din Enum, deci lipsa cheii lui de acolo nu arată singură o ștergere.",
                TemporalType = TemporalType.Historical, Classification = Classification.Direct, Confidence = Confidence.Medium, Locator = $@"SYSTEM\{c.Locator}\LastPresentDate",
                Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                {
                    ["Vendor"] = vendor, ["Product"] = product, ["Revision"] = "", ["Serial"] = serial, ["InstanceId"] = $@"USBSTOR\{RemoteToolLogText.Sane(c.Device, MaxNameChars)}\{RemoteToolLogText.Sane(c.Instance, MaxNameChars)}",
                    ["FriendlyName"] = label, ["VidPid"] = c.VidPid, ["DriveLetter"] = "", ["ContainerId"] = "", ["Interface"] = Interface, ["LastPresentDate"] = c.Written,
                },
            });
            result.Records++;
        }

        const string artifact = "dispozitivele copiate la actualizarea Windows";
        int bad = copies.Values.Count(c => c.BadDate && c.At is null);
        if (bad > 0)
            result.Gaps.Add(new EvidenceGap(artifact, EvidenceStatus.Partial, $"{RoText.Count(bad, "dispozitiv de stocare are", "dispozitive de stocare au")} o dată a ultimei prezențe care nu poate fi folosită (nu are 8 octeți sau este în afara calendarului, dinaintea anului 2009 ori din viitor)",
                "Dispozitivele sunt în listă, fără loc pe cronologie", "", "Nu"));
        if (damaged > 0)
        {
            result.MalformedRecords += damaged;
            result.Gaps.Add(new EvidenceGap(artifact, EvidenceStatus.Partial, $"{RoText.Count(damaged, "cheie", "chei")} din DeviceMigration nu {(damaged == 1 ? "a putut fi citită" : "au putut fi citite")} (date corupte)",
                "Pot lipsi stick-uri folosite înaintea actualizării Windows", "Alt exemplar al registrului (copie de umbră, copie de rezervă)", "Posibil, din alt exemplar"));
        }
        if (read > MaxInstances)
            result.Gaps.Add(new EvidenceGap(artifact, EvidenceStatus.Partial, $"peste {RoText.Number(MaxInstances)} de dispozitive copiate la actualizarea Windows; restul nu au fost citite",
                "Pot lipsi stick-uri folosite înaintea actualizării Windows", "Citirea cheii DeviceMigration din registrul copiat, cu altă unealtă", "Posibil"));
        return copies.Count;
    }

    /// <summary>The instances lie exactly two levels under the bus; what is nested deeper is not a device.</summary>
    private static void Collect(RawRegistry reg, string path, string bus, Dictionary<string, Copy> copies, ref int read, ref int damaged, CancellationToken ct)
    {
        RawKey? parent;
        try { parent = reg.OpenKey(path); }
        catch (InvalidDataException) { damaged++; return; }
        if (parent is null) return;
        foreach (var (device, deviceName) in Children(reg, parent))
        {
            if (device is null) { damaged++; continue; }
            if (bus == "SWD" && !deviceName.Equals("WPDBUSENUM", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var (key, name) in Children(reg, device))
            {
                ct.ThrowIfCancellationRequested();
                if (++read > MaxInstances) return;
                if (key is null) { damaged++; continue; }
                if (Storage(bus, deviceName, name, key) is not { } id || Serial(id.Instance) is not { Length: > 0 } serial) continue;
                if (!copies.TryGetValue(serial, out var c)) copies[serial] = c = new Copy { Locator = RemoteToolLogText.Sane(key.Path, 500) };
                if (c.Instance.Length == 0 || c.Device.Length == 0 && id.Device.Length > 0) (c.Device, c.Instance) = (id.Device, id.Instance);
                if (bus == "USB" && c.VidPid.Length == 0) c.VidPid = RemoteToolLogText.Sane(deviceName, MaxNameChars);
                if (c.Name.Length == 0 && key.Value("BusDeviceDesc")?.AsText is { Length: > 0 } text) c.Name = RemoteToolLogText.Sane(text, MaxNameChars).Trim();
                c.WasConnected |= key.Value("Present") is { Type: RawValue.RegDword } present && present.AsText == "1";
                var (at, written) = DateOf(key);
                if (written is null) continue;
                if (at is null) c.BadDate = true;
                if (c.At is null || at > c.At) (c.At, c.Written, c.Locator) = (at ?? c.At, at is null && c.At is not null ? c.Written : written, RemoteToolLogText.Sane(key.Path, 500));
            }
        }
    }

    /// <summary>The device and the instance as USBSTOR writes them, for a USB storage device; null for anything else (a mouse, a phone, a volume of an internal disk).</summary>
    private static (string Device, string Instance)? Storage(string bus, string device, string instance, RawKey key)
    {
        switch (bus)
        {
            case "USBSTOR": return (device, instance);
            case "USB":
                bool Says(string value, string what) => key.Value(value)?.AsText.Contains(what, StringComparison.OrdinalIgnoreCase) == true;
                return Says("CompatibleIds", @"USB\Class_08") || Says("MatchingDeviceId", @"USB\Class_08") || Says("DriverInfName", "usbstor.inf") || Says("DriverInfName", "uaspstor.inf") ? ("", instance) : null;
            default:   // „_??_USBSTOR#Disk&Ven_X&Prod_Y&Rev_Z#SERIAL&0#{…}”
                int at = instance.IndexOf("USBSTOR#", StringComparison.OrdinalIgnoreCase);
                return at >= 0 && instance[at..].Split('#') is { Length: >= 3 } parts ? (parts[1], parts[2]) : null;
        }
    }

    private static string Serial(string instance) => RemoteToolLogText.Sane(MediaRegister.NormalizeSerial(instance), MaxNameChars);

    /// <summary>The serials that have a key of their own now: they are told from it.</summary>
    private static IEnumerable<string> InEnum(RawRegistry reg, string controlSet, CancellationToken ct)
    {
        foreach (var device in reg.SubKeys($@"{controlSet}\Enum\USBSTOR"))
            foreach (var name in device.SubkeyNames) { ct.ThrowIfCancellationRequested(); yield return Serial(name); }
        foreach (var device in reg.SubKeys($@"{controlSet}\Enum\USB"))
            foreach (var instance in reg.SubKeys(device.Path))
                if (string.Equals(instance.Value("Service")?.AsText, "UASPStor", StringComparison.OrdinalIgnoreCase)) yield return Serial(instance.Path[(device.Path.Length + 1)..]);
    }

    private static IEnumerable<(RawKey? Key, string Name)> Children(RawRegistry reg, RawKey parent)
    {
        IReadOnlyList<int> offsets;
        try { offsets = reg.ChildOffsets(parent); }
        catch (InvalidDataException) { offsets = [-1]; }
        foreach (var offset in offsets)
        {
            RawKey? key = null;
            try { if (offset >= 0) key = reg.ReadChild(parent, offset); }
            catch (InvalidDataException) { }
            yield return (key, key?.Path[(parent.Path.Length + 1)..] ?? "");
        }
    }

    /// <summary>The date and the number written; the number is null when there is no value.</summary>
    private static (DateTimeOffset? At, string? Written) DateOf(RawKey key)
    {
        if (key.Value("LastPresentDate") is not { } v) return (null, null);
        if (v.Data.Length != 8) return (null, "");
        long ft = BinaryPrimitives.ReadInt64LittleEndian(v.Data);
        var at = Timestamp.FromFileTime(ft, "LastPresentDate").Utc;
        return (at is { Year: >= 2009 } && at <= DateTimeOffset.UtcNow + RemoteToolLogText.FutureTolerance ? at : null, ft.ToString(CultureInfo.InvariantCulture));
    }
}
