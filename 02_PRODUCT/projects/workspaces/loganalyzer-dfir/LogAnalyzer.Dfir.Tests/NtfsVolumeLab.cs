using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Synthetic rows of the log Ntfs/Operational, with the field names that Windows 10 and 11 write.</summary>
internal static class NtfsLab
{
    /// <summary>A stay is one mount of one volume: its number is the same in the events 4, 300, 303 and 142.</summary>
    public static string Stay(int n) => $"{n:x8}-1111-4222-8333-444444444444";

    public static TimelineEvent Row(int id, double minute, params (string K, string V)[] f) => W11.Ev(NtfsVolumeLog.Channel, id, minute, NtfsVolumeLog.Provider, f);

    private static (string, string)[] Disk(string serial, string bus, string letter, string label, int stay, string vendor, string product, string device, bool boot) =>
        [("VolumeCorrelationId", "{" + Stay(stay) + "}"), ("VolumeId", letter), ("VolumeLabel", label), ("DeviceName", device), ("VendorId", vendor), ("ProductId", product), ("DeviceSerialNumber", serial),
         ("BusType", bus), ("IsBootVolume", boot ? "True" : "False")];

    public static TimelineEvent Mount(string serial, double minute, int stay = 1, string bus = "7", string letter = "E:", string label = "DATE", string vendor = "Kingston ", string product = "DataTraveler 3.0 ",
        string device = @"\Device\HarddiskVolume9", bool boot = false) => Row(4, minute, Disk(serial, bus, letter, label, stay, vendor, product, device, boot));

    public static TimelineEvent Dismount(string serial, double minute, int stay = 1, string reason = "Explicit lock", string program = "System", string bus = "7", string letter = "E:", string label = "DATE", int id = 303) =>
        Row(id, minute, [.. Disk(serial, bus, letter, label, stay, "Kingston ", "DataTraveler 3.0 ", @"\Device\HarddiskVolume9", false), ("ProcessName", program), ("DismountReason", reason)]);

    /// <summary>The hourly summary, as version 3 writes it: numbers of clusters and texts.</summary>
    public static TimelineEvent Free(double minute, long lowMb, long highMb, int stay = 1, string letter = "E:", bool numbers = true, string delta = "0 bytes") =>
        Row(142, minute, [("VolumeCorrelationId", "{" + Stay(stay) + "}"), ("VolumeName", letter), ("AvailabeSpaceMinStr", $"{lowMb} MB"), ("AvailabeSpaceMaxStr", $"{highMb} MB"), ("AvailabeSpaceDeltaStr", delta),
            .. numbers ? new (string, string)[] { ("AvailableClustersMin", (lowMb * 256).ToString()), ("AvailableClustersMax", (highMb * 256).ToString()), ("ClusterSize", "4096") } : []]);

    /// <summary>The disk of the station, as this log shows it at every start.</summary>
    public static TimelineEvent Internal(double minute, string bus = "17", string letter = "C:", int stay = 900, string serial = "DEMOINTERN01") =>
        Mount(serial, minute, stay, bus, letter, "Windows", "NVMe", "Disc intern 1TB", @"\Device\HarddiskVolume3", letter == "C:");

    public static List<Finding> Rules(params TimelineEvent[] events) => W14.Go(events, W14.Unclassified());
}
