using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Registers;

namespace LogAnalyzer.Dfir.Devices;

/// <summary>
/// One record of the log Ntfs/Operational: an NTFS volume was mounted (4), its dismount began (300) or ended (303), a mount failed (305), or the summary of the free space (142, soon after
/// the mount and then about once an hour). Every text comes from the disk or from the record, so it is cut and its control and bidi characters are shown, never obeyed.
/// </summary>
public sealed record NtfsVolumeRecord
{
    public required int Id { get; init; }
    /// <summary>„E:”; empty when the volume has no letter.</summary>
    public string Letter { get; init; } = "";
    public string Label { get; init; } = "";
    /// <summary>Maker and model, as the disk gives them.</summary>
    public string Model { get; init; } = "";
    /// <summary>The serial fit for comparison; empty when the disk gives none, or one that names nothing (NULL, zeros, characters that no serial has).</summary>
    public string Serial { get; init; } = "";
    /// <summary>STORAGE_BUS_TYPE; null when the record does not say (version 0).</summary>
    public int? Bus { get; init; }
    /// <summary>The number that Windows gives one mount of a volume; empty when missing or zero.</summary>
    public string Stay { get; init; } = "";
    public string DeviceName { get; init; } = "";
    public bool Boot { get; init; }
    /// <summary>File name of the program that asked for the dismount; empty when the record names none.</summary>
    public string Program { get; init; } = "";
    public string Reason { get; init; } = "";

    /// <summary>A shadow copy that Windows mounts for itself.</summary>
    public bool Shadow => DeviceName.StartsWith(@"\Device\HarddiskVolumeShadowCopy", StringComparison.OrdinalIgnoreCase);
    /// <summary>The volume that Windows starts from, or the one that has its letter.</summary>
    public bool System => Boot || Letter == "C:";
}

/// <summary>Reads the records of Ntfs/Operational and says in plain words what each one proves. Shared by the timeline, the explanations and the rules about media.</summary>
public static class NtfsVolumeLog
{
    public const string Channel = "Microsoft-Windows-Ntfs/Operational";
    public const string Provider = "Microsoft-Windows-Ntfs";
    public const int Mounted = 4, FreeSpace = 142, DismountBegun = 300, Dismounted = 303, MountFailed = 305;
    public const string PulledOut = "Surprise removal", Locked = "Explicit lock", Asked = "User request";
    /// <summary>What the log cannot show; said wherever its silence could be taken for a proof.</summary>
    public const string OnlyNtfs = "Jurnalul cunoaște numai volume NTFS: un suport formatat FAT32 sau exFAT, cum sunt cele mai multe stick-uri, nu apare în el.";
    /// <summary>Longest text of a record that is shown.</summary>
    public const int MaxText = 100;
    /// <summary>A USB string holds at most 126 characters: a longer serial does not come from a device.</summary>
    public const int MaxSerial = 126;

    private static readonly Regex LetterForm = new(@"^[A-Za-z]:\\?$", RegexOptions.CultureInvariant);
    // [0-9], not \d: the digits of other scripts are digits for a regular expression and no number for the parser
    private static readonly Regex SizeForm = new(@"\A(-?)([0-9]{1,7})(?:[.,]([0-9]{1,2}))? (bytes|KB|MB|GB|TB)\z", RegexOptions.CultureInvariant);

    public static bool Is(TimelineEvent e) => e.Source.Equals("EventLog:" + Channel, StringComparison.OrdinalIgnoreCase);

    /// <summary>The number of the record in its log, 0 when the row has none; it orders the records of one second.</summary>
    public static long RecordNumber(TimelineEvent e) => e.Locator.StartsWith("EventRecordID=", StringComparison.Ordinal)
        && long.TryParse(e.Locator["EventRecordID=".Length..].Split(';')[0], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    // every rule about media asks for the same rows; a log has tens of thousands of them. Held only while the row itself is
    private static readonly ConditionalWeakTable<TimelineEvent, NtfsVolumeRecord> Known = new();

    /// <summary>The record of a row of the timeline; null when the row is not one of the five events of this log. A row is read once.</summary>
    public static NtfsVolumeRecord? Read(TimelineEvent e)
    {
        if (Known.TryGetValue(e, out var known)) return known;
        if (!Is(e) || !int.TryParse(e.EventId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) || Read(id, name => e.Fields.GetValueOrDefault(name)) is not { } read) return null;
        Known.AddOrUpdate(e, read);
        return read;
    }

    /// <summary>The same, from the fields of an event wherever they are kept.</summary>
    public static NtfsVolumeRecord? Read(int id, Func<string, string?> field)
    {
        if (id is not (Mounted or FreeSpace or DismountBegun or Dismounted or MountFailed)) return null;
        string Raw(string name) => (field(name) ?? "").Trim();
        string letter = new[] { Raw("VolumeId"), Raw("VolumeName") }.FirstOrDefault(v => LetterForm.IsMatch(v)) is { } l ? char.ToUpperInvariant(l[0]) + ":" : "";
        return new NtfsVolumeRecord
        {
            Id = id, Letter = letter, Label = Text(field("VolumeLabel")), Model = Text($"{Text(field("VendorId"))} {Text(field("ProductId"))}"), Serial = SerialOf(field("DeviceSerialNumber")),
            Bus = int.TryParse(Raw("BusType"), NumberStyles.None, CultureInfo.InvariantCulture, out var bus) && bus < 256 ? bus : null,
            Stay = Guid.TryParse(Raw("VolumeCorrelationId"), out var stay) && stay != Guid.Empty ? stay.ToString("D") : "",
            DeviceName = Text(field("DeviceName")), Boot = Raw("IsBootVolume") is "1" or "true" or "True",
            Program = Text(LeafOf(Raw("ProcessName"))), Reason = Text(field("DismountReason")),
        };
    }

    private static string LeafOf(string path) => path[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    /// <summary>A text of the record as it can be shown: without edges, without characters that change how a line reads, cut; „NULL” is no text.</summary>
    public static string Text(string? value)
    {
        var v = (value ?? "").Trim().TrimEnd('\0').Trim();
        if (v.Length == 0 || v.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return "";
        if (v.Length > 4 * MaxText) v = v[..(4 * MaxText)];
        v = MftParser.SafeText(v).Replace('„', '"').Replace('”', '"').Replace('“', '"');   // no quote that would close the one of the sentence, as in ConnectionsFromHere.Shown
        return v.Length > MaxText ? v[..MaxText] + "…" : v;
    }

    /// <summary>The serial in the form of the other sources (MediaRegister.NormalizeSerial), or empty when it cannot tell one device from another.</summary>
    public static string SerialOf(string? written)
    {
        var s = (written ?? "").Trim().TrimEnd('\0').Trim();
        if (s.Length is 0 or > MaxSerial || s.Any(c => c is < ' ' or > '~')) return "";
        s = MediaRegister.NormalizeSerial(s.TrimEnd('.'));
        return s is "NULL" || s.All(c => c is '0' or '.' or '-' or '_' or '&') ? "" : s;
    }

    /// <summary>A bus that serves things a person can plug in: USB, or a reader of SD / MMC cards.</summary>
    public static bool RemovableBus(int? bus) => bus is 7 or 12 or 13;

    /// <summary>The bus in words; empty when it is missing or Windows does not know it.</summary>
    public static string BusText(int? bus) => bus switch
    {
        7 => "USB", 12 => "SD (cititor de carduri sau memorie fixă)", 13 => "MMC (card sau memorie fixă)", 2 or 3 or 11 => "ATA/SATA", 17 => "NVMe", 8 => "RAID", 14 or 15 => "disc virtual",
        16 => "spații de stocare", 9 => "rețea (iSCSI)", 1 or 10 => "SCSI/SAS", 4 => "FireWire", 0 or null => "", _ => $"tipul {bus}",
    };

    // ---- sizes ----

    /// <summary>„-1.2 GB”, „1,2 GB”, „0 bytes”. Three digits after the mark could be thousands or decimals: such a text gives no number.</summary>
    public static long? Bytes(string? text)
    {
        if (text is null || text.Length > 32 || SizeForm.Match(text.Trim()) is not { Success: true } m) return null;
        int unit = m.Groups[4].Value switch { "bytes" => 0, "KB" => 10, "MB" => 20, "GB" => 30, _ => 40 };
        if (unit == 0 && m.Groups[3].Success) return null;
        decimal n = decimal.Parse(m.Groups[2].Value + (m.Groups[3].Success ? "." + m.Groups[3].Value : ""), CultureInfo.InvariantCulture) * (1L << unit);
        return n > long.MaxValue ? null : m.Groups[1].Length > 0 ? -(long)n : (long)n;
    }

    /// <summary>The lowest and the highest free space of a summary (142), in bytes; null when the record does not say them, or says them in a way that is not certain.</summary>
    public static (long Low, long High)? Free(Func<string, string?> field)
    {
        long? Number(string name) => long.TryParse((field(name) ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
        long? low = Number("LowestFreeSpaceInBytes"), high = Number("HighestFreeSpaceInBytes");
        if ((low is null || high is null) && Number("ClusterSize") is { } cluster and > 0 and <= 1 << 26 && Number("AvailableClustersMin") is { } min && Number("AvailableClustersMax") is { } max
            && max <= long.MaxValue / cluster && min <= long.MaxValue / cluster)
            (low, high) = (min * cluster, max * cluster);
        if (low is null || high is null) (low, high) = (Bytes(field("AvailabeSpaceMinStr") ?? field("AvailableSpaceMinStr")), Bytes(field("AvailabeSpaceMaxStr") ?? field("AvailableSpaceMaxStr")));
        return low is { } a and >= 0 && high is { } b && b >= a ? (a, b) : null;
    }

    // ---- words ----

    /// <summary>„E:, eticheta „…””; „un volum fără literă” when it has neither.</summary>
    public static string Volume(NtfsVolumeRecord r) => (r.Letter, r.Label) switch
    {
        ("", "") => "un volum fără literă și fără etichetă în eveniment", ("", _) => $"volumul fără literă cu eticheta „{r.Label}”", (_, "") => $"volumul {r.Letter}", _ => $"volumul {r.Letter} (eticheta „{r.Label}”)",
    };

    private static string Disk(NtfsVolumeRecord r)
    {
        var parts = new List<string>();
        if (r.Model.Length > 0) parts.Add($"discul „{r.Model}”");
        if (r.Serial.Length > 0) parts.Add($"seria {r.Serial}");
        if (BusText(r.Bus) is { Length: > 0 } bus) parts.Add($"legătura {bus}");
        return parts.Count == 0 ? "" : $", pe {(r.Model.Length > 0 ? "" : "un disc cu ")}{string.Join(", ", parts)}";
    }

    /// <summary>How the stay ended, from the reason that Windows writes; empty for a reason that is not known here.</summary>
    public static string ReasonText(string reason) => reason.ToUpperInvariant() switch
    {
        "SURPRISE REMOVAL" => "discul a dispărut fără eliminare în siguranță: a fost scos sau a pierdut legătura cu stația",
        "EXPLICIT LOCK" => "un program a blocat întâi volumul: așa fac eliminarea în siguranță, dar și formatarea și verificarea discului",
        "USER REQUEST" => "demontarea a fost cerută de un program, nu neapărat de o persoană",
        _ => "",
    };

    private static string Asker(NtfsVolumeRecord r) => r.Program.Length == 0 ? "" : r.Program.Equals("System", StringComparison.OrdinalIgnoreCase) ? " de Windows (System)" : $" de programul „{r.Program}”";

    /// <summary>The line of the timeline, short; null when the record is not one of this log's five events.</summary>
    public static string? Summary(int id, Func<string, string?> field) => Read(id, field) is { } r ? Summary(r, field) : null;

    /// <summary>
    /// Nothing of the volume is at hand: a kind of event is explained and not one event, or the row comes from the saved timeline of a reopened case, which does not keep the fields. Then
    /// nothing may be said to be missing from the event (R29-1).
    /// </summary>
    private static bool Bare(NtfsVolumeRecord r, Func<string, string?> field) => r == new NtfsVolumeRecord { Id = r.Id } && Free(field) is null && Text(field("Error")).Length == 0;

    private static string Summary(NtfsVolumeRecord r, Func<string, string?> field)
    {
        if (Bare(r, field)) return Title(r.Id);
        if (r.Shadow) return r.Id == Mounted ? "Windows a montat o copie de umbră a unui volum" : r.Id is DismountBegun or Dismounted ? "Windows a închis o copie de umbră a unui volum" : "Rând despre o copie de umbră a unui volum";
        switch (r.Id)
        {
            case Mounted: return $"Volum NTFS montat: {Volume(r)}{Disk(r)}";
            case DismountBegun: return $"A început demontarea unui volum NTFS{Asker(r)}: {Volume(r)}{Disk(r)}";
            case Dismounted: return $"Volum NTFS demontat{Asker(r)}: {Volume(r)}{Disk(r)}{(r.Reason.Length > 0 ? $"; motivul scris de Windows: „{r.Reason}”" : "")}";
            case MountFailed: return $"Montarea unui volum NTFS nu a reușit: {Volume(r)}{Disk(r)}{(FailureText(field("Error")) is { Length: > 0 } why ? $"; {why}" : "")}";
            default:
                return $"Spațiul liber al volumului NTFS: {Volume(r)}{(Free(field) is { } free ? $", între {DeviceText.BinaryBytes(free.Low)} și {DeviceText.BinaryBytes(free.High)}" : "")}";
        }
    }

    /// <summary>Two codes seen with this event; another code stays as it is written.</summary>
    private static string FailureText(string? code) => Text(code).ToUpperInvariant() switch
    {
        "" => "", "0XC0210000" => "volumul era blocat de BitLocker", "0XC000000E" => "discul nu mai era conectat", var other => $"codul scris de Windows: {other}",
    };

    public static string Title(int id) => id switch
    {
        Mounted => "Volum NTFS montat", DismountBegun => "Demontarea unui volum NTFS a început", Dismounted => "Volum NTFS demontat", MountFailed => "Montarea unui volum NTFS nu a reușit", _ => "Spațiul liber al unui volum NTFS",
    };

    public const string WhatToDo = "Dacă volumul este pe un disc care se conectează și se scoate, comparați modelul și seria cu registrul mediilor de stocare și aflați cine lucra la stație la această oră.";

    /// <summary>What a row of the timeline proves; null when it is not of this log.</summary>
    public static string? Meaning(TimelineEvent row) =>
        Is(row) && int.TryParse(row.EventId, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? Meaning(id, name => row.Fields.GetValueOrDefault(name)) : null;

    /// <summary>What the event proves and what it does not, for a person who opens it.</summary>
    public static string? Meaning(int id, Func<string, string?> field)
    {
        if (Read(id, field) is not { } r) return null;
        if (Bare(r, field)) return OfKind(id);
        var line = Summary(r, field) + ".";
        if (r.Shadow) return $"{line} Este o lucrare a Windows cu propriile copii (puncte de restaurare, copii de rezervă), nu un dispozitiv conectat.";
        return id switch
        {
            Mounted => $"{line} Arată că Windows a putut folosi volumul de la această oră. Un volum se montează și la pornirea stației, și după o formatare, nu numai la conectarea unui disc. " +
                $"Nu arată cine l-a conectat și nici ce fișiere s-au folosit. {OnlyNtfs}",
            DismountBegun => $"{line} Sfârșitul demontării este evenimentul 303, cu același număr de montare.{Because(r)}",
            Dismounted => $"{line}{Because(r)} Nu arată cine a scos discul și nici ce s-a copiat pe el.",
            MountFailed => $"{line} Volumul nu a putut fi folosit la această oră. Nu arată cine a încercat.",
            _ => $"{line} Windows scrie acest rezumat la scurt timp după montare și apoi cam o dată pe oră. Nu arată ce fișiere s-au scris sau s-au șters, cine a făcut-o și nici dacă volumul a fost formatat. {OnlyNtfs}",
        };
    }

    /// <summary>What an event of this kind proves, when nothing of the volume is at hand: true for every event with this number, and silent about the volume.</summary>
    private static string OfKind(int id) => id switch
    {
        Mounted => $"Windows a montat un volum NTFS: din acel moment l-a putut folosi. Un volum se montează și la pornirea stației, și după o formatare, nu numai la conectarea unui disc. " +
            $"Nu arată cine l-a conectat și nici ce fișiere s-au folosit. {OnlyNtfs}",
        DismountBegun => "A început demontarea unui volum NTFS. Sfârșitul demontării este evenimentul 303, cu același număr de montare.",
        Dismounted => "Un volum NTFS a fost demontat. Nu arată cine a făcut-o și nici ce s-a copiat pe el.",
        MountFailed => "Montarea unui volum NTFS nu a reușit: volumul nu a putut fi folosit atunci. Nu arată cine a încercat.",
        _ => $"Windows a notat spațiul liber al unui volum NTFS. Scrie acest rezumat la scurt timp după montare și apoi cam o dată pe oră. Nu arată ce fișiere s-au scris sau s-au șters, " +
            $"cine a făcut-o și nici dacă volumul a fost formatat. {OnlyNtfs}",
    };

    private static string Because(NtfsVolumeRecord r) => ReasonText(r.Reason) is { Length: > 0 } why ? $" Motivul „{r.Reason}” înseamnă că {why}." : "";
}
