namespace LogAnalyzer.Dfir.Tests.Demo;

/// <summary>
/// The invented story of the demonstration: one station, one user, three working days (10–12 November 2026, Romanian winter time = UTC+2).
/// Everything here is made up. Addresses are from the documentation ranges (RFC 5737), names end in .example, device serials start with DEMO.
/// </summary>
internal static class DemoStory
{
    public const string Marking = "DEMONSTRAȚIE – date sintetice";
    public const string Station = "STATIE-DEMO";
    public const string User = "operator.demo";
    public const string Profile = @"C:\Users\operator.demo";
    public const string Sid = "S-1-5-21-1000000001-1000000002-1000000003-1001";

    public const string UnknownStick = "DEMOSTICK9999";
    public const string RegisteredStick = "DEMOSTICK0001";
    public const string UnknownVolumeGuid = "{d3000000-0000-4000-8000-000000009999}";
    public const string RegisteredVolumeGuid = "{d3000000-0000-4000-8000-000000000001}";
    public const uint UnknownVolumeSerial = 0xDE409999;
    public const uint RegisteredVolumeSerial = 0xDE400001;

    public const string Document = @"E:\Situatie_lunara.pdf.exe";
    public const string Program = Profile + @"\AppData\Roaming\SincronizareDemo\sincronizare-demo.exe";
    public const string TaskName = "SincronizareDemo";
    public const string Address = "203.0.113.45";
    public const string Domain = "actualizare.depozit-demo.example";
    public const string RemoteId = "000 000 001";

    public static DateTime Utc(int day, int hour, int minute, int second = 0) => new(2026, 11, day, hour, minute, second, DateTimeKind.Utc);
    /// <summary>Romanian local time of a UTC instant of the story (winter time).</summary>
    public static DateTime Local(DateTime utc) => utc.AddHours(2);

    // day 1: ordinary work
    public static readonly DateTime Logon1 = Utc(10, 6, 2);
    public static readonly DateTime RegisteredArrival = Utc(10, 7, 15);
    public static readonly DateTime RegisteredRemoval = Utc(10, 7, 52);
    public static readonly DateTime OfficeWork = Utc(10, 8, 30);
    public static readonly DateTime Printing = Utc(10, 11, 5);
    public static readonly DateTime Update = Utc(10, 14, 10);
    // day 2: the incident
    public static readonly DateTime Logon2 = Utc(11, 6, 5);
    public static readonly DateTime UnknownArrival = Utc(11, 8, 41);
    public static readonly DateTime DocumentOpened = Utc(11, 8, 43);
    public static readonly DateTime ProgramStarted = Utc(11, 8, 44);
    public static readonly DateTime RunKeyWritten = Utc(11, 8, 45);
    public static readonly DateTime TaskCreated = Utc(11, 8, 46);
    public static readonly DateTime Connection = Utc(11, 8, 50);
    public static readonly DateTime RemoteSession = Utc(11, 9, 5);
    public static readonly DateTime Archive = Utc(11, 9, 20);
    public static readonly DateTime UnknownRemoval = Utc(11, 9, 31);
    // day 3: traces partly deleted
    public static readonly DateTime Logon3 = Utc(12, 6, 10);
    public static readonly DateTime FilesDeleted = Utc(12, 7, 15);
    public static readonly DateTime CaseEnd = Utc(12, 12, 0);
}
