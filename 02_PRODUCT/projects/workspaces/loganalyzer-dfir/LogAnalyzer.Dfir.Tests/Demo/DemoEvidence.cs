using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using LogAnalyzer.Dfir.Tests.Synthetic;
using Microsoft.Data.Sqlite;
using S = LogAnalyzer.Dfir.Tests.Demo.DemoStory;

namespace LogAnalyzer.Dfir.Tests.Demo;

/// <summary>
/// Writes the demonstration evidence folder: synthetic files in real formats, byte for byte the same at every run (no clock, no random, no machine
/// name). No working code is in it: the "programs" exist only as names inside the traces.
/// </summary>
internal static class DemoEvidence
{
    /// <summary>Relative path ('/' separated) → bytes of every evidence file.</summary>
    public static IReadOnlyDictionary<string, byte[]> Files()
    {
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["registru-windows/SYSTEM"] = SystemHive(),
            ["registru-windows/SOFTWARE"] = SoftwareHive(),
            // the profile folder says whose registry it is, as on a real disk
            ["Users/" + S.User + "/NTUSER.DAT"] = NtUserHive(),
            ["sarcini-programate/" + S.TaskName] = TaskXml(),
            ["jurnale-text/setupapi.dev.log"] = SetupApiLog(),
            ["jurnale-text/pfirewall.log"] = FirewallLog(),
            ["jurnale-text/hosts"] = Hosts(),
            ["jurnale-text/ConsoleHost_history.txt"] = PsHistory(),
            ["jurnale-text/PowerShell_transcript.STATIE-DEMO.demo0001.20261111112000.txt"] = Transcript(),
            ["jurnale-text/connection_trace.txt"] = AnyDeskTrace(),
            ["jurnale-text/jurnal-usn-volum-C.csv"] = Usn(),
            ["navigare/History"] = BrowserHistory(),
            ["documente-recente/Situatie_lunara.pdf.lnk"] = Lnk(S.Document, @"E:\", S.DocumentOpened, 2, S.UnknownVolumeSerial, "DEMO-USB"),
            ["documente-recente/Raport-activitate.lnk"] = Lnk(@"E:\Raport-activitate.docx", @"E:\", S.OfficeArrival.AddMinutes(4), 2, S.OfficeVolumeSerial, "DEMO-SRV"),
            ["documente-recente/5f7b5f1e01b83767.automaticDestinations-ms"] = JumpList(),
        };
        void Prefetch(string exe, uint hash, string folder, int runs, params DateTime[] times) =>
            files[$"prefetch/{exe}-{hash:X8}.pf"] = DemoEvidence.Prefetch(exe, hash, folder, runs, times);
        Prefetch("WINWORD.EXE", 0x1A2B0001, @"\PROGRAM FILES\MICROSOFT OFFICE\ROOT\OFFICE16", 41, S.Utc(11, 7, 10), S.OfficeWork);
        Prefetch("SPLWOW64.EXE", 0x1A2B0002, @"\WINDOWS", 12, S.Printing);
        Prefetch("TIWORKER.EXE", 0x1A2B0003, @"\WINDOWS\WINSXS\DEMO", 9, S.Update);
        Prefetch("SITUATIE_LUNARA.PDF.EXE", 0x1A2B0004, "", 1, S.DocumentOpened);
        Prefetch("SINCRONIZARE-DEMO.EXE", 0x1A2B0005, @"\USERS\OPERATOR.DEMO\APPDATA\ROAMING\SINCRONIZAREDEMO", 1, S.ProgramStarted);
        Prefetch("ANYDESK.EXE", 0x1A2B0006, @"\USERS\OPERATOR.DEMO\DESKTOP", 1, S.RemoteSession);
        return files;
    }

    /// <summary>Windows writes a shortcut when its file is opened: the shortcut file's own time is the time of use.</summary>
    private static readonly Dictionary<string, DateTime> UsedAt = new()
    {
        ["documente-recente/Situatie_lunara.pdf.lnk"] = S.DocumentOpened,
        ["documente-recente/Raport-activitate.lnk"] = S.OfficeArrival.AddMinutes(4),
    };

    public static void Write(string folder)
    {
        foreach (var (name, bytes) in Files())
        {
            var path = Path.Combine(folder, name.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
            // the import keeps the file time: a fixed one, not the moment of generation
            File.SetLastWriteTimeUtc(path, UsedAt.GetValueOrDefault(name, S.FilesDeleted.AddHours(1)));
        }
    }

    // ---- registry ----

    private static RegfBuilder.Key Key(RegfBuilder.Key root, string path, DateTime? written = null)
    {
        var k = root;
        var parts = path.Split('\\');
        for (int i = 0; i < parts.Length; i++)
        {
            var c = k.Children.Find(x => x.Name.Equals(parts[i], StringComparison.OrdinalIgnoreCase));
            if (c is null) { c = new RegfBuilder.Key(parts[i], i == parts.Length - 1 && written is { } w ? w : k.LastWrite); k.Children.Add(c); }
            k = c;
        }
        return k;
    }

    /// <summary>
    /// The shared writer leaves the rest of its hive bin as zeros; Windows marks it as one free cell, and the library that recovers deleted keys
    /// needs that. The free cell is added here, so the writer's own output (pinned by the corpus tests) does not change.
    /// </summary>
    private static byte[] Hive(RegfBuilder.Key root, string name)
    {
        var file = RegfBuilder.Build(root, name);
        for (int at = 0x1020; at < file.Length;)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at));
            if (size == 0) { BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at), file.Length - at); break; }
            at += Math.Abs(size);
        }
        return file;
    }

    private static byte[] Dword(int v) => BitConverter.GetBytes(v);
    private static byte[] FileTime(DateTime t) => BitConverter.GetBytes(t.ToFileTimeUtc());

    private const string DeviceTimes = "{83da6326-97a6-4088-9453-a1923f573b29}";

    private static byte[] SystemHive()
    {
        var root = new RegfBuilder.Key("ROOT", S.Utc(10, 6, 0));
        Key(root, "Select").Value("Current", RegfBuilder.Dword, Dword(1));
        Key(root, @"ControlSet001\Control\ComputerName\ComputerName").Value("ComputerName", RegfBuilder.String, S.Station);
        void Stick(string serial, string product, string friendly, DateTime first, DateTime arrival, DateTime removal)
        {
            var cls = $"Disk&Ven_Demo&Prod_{product}&Rev_1.00";
            var inst = Key(root, $@"ControlSet001\Enum\USBSTOR\{cls}\{serial}&0", arrival);
            inst.Value("FriendlyName", RegfBuilder.String, friendly);
            foreach (var (id, when) in new[] { ("0064", first), ("0065", first), ("0066", arrival), ("0067", removal) })
                Key(root, $@"ControlSet001\Enum\USBSTOR\{cls}\{serial}&0\Properties\{DeviceTimes}\{id}", when).Value("", RegfBuilder.Binary, FileTime(when));
            Key(root, $@"ControlSet001\Enum\USB\VID_0000&PID_0000\{serial}", arrival).Value("Service", RegfBuilder.String, "USBSTOR");
        }
        Stick(S.OfficeStick, "Stick_Serviciu", "Demo Stick serviciu USB Device", S.Utc(3, 7, 0), S.OfficeArrival, S.OfficeRemoval);
        Stick(S.UnknownStick, "Stick_Necunoscut", "Demo Stick necunoscut USB Device", S.UnknownArrival, S.UnknownArrival, S.UnknownRemoval);
        var mounted = Key(root, "MountedDevices", S.UnknownArrival);
        void Mount(string value, string serial, string product) => mounted.Value(value, RegfBuilder.Binary,
            Encoding.Unicode.GetBytes($"_??_USBSTOR#Disk&Ven_Demo&Prod_{product}&Rev_1.00#{serial}&0#{{53f56307-b6bf-11d0-94f2-00a0c91efb8b}}"));
        Mount(@"\DosDevices\E:", S.UnknownStick, "Stick_Necunoscut");
        Mount(@"\??\Volume" + S.UnknownVolumeGuid, S.UnknownStick, "Stick_Necunoscut");
        Mount(@"\??\Volume" + S.OfficeVolumeGuid, S.OfficeStick, "Stick_Serviciu");
        var spooler = Key(root, @"ControlSet001\Services\Spooler");
        spooler.Value("ImagePath", RegfBuilder.ExpandString, @"%SystemRoot%\System32\spoolsv.exe");
        spooler.Value("Start", RegfBuilder.Dword, Dword(2));
        spooler.Value("Type", RegfBuilder.Dword, Dword(16));
        spooler.Value("ObjectName", RegfBuilder.String, "LocalSystem");
        return Hive(root, "SYSTEM");
    }

    private static byte[] SoftwareHive()
    {
        var root = new RegfBuilder.Key("ROOT", S.Update);
        Key(root, @"Microsoft\Windows\CurrentVersion\Run").Value("SecurityHealth", RegfBuilder.ExpandString, @"%windir%\system32\SecurityHealthSystray.exe");
        var wl = Key(root, @"Microsoft\Windows NT\CurrentVersion\Winlogon");
        wl.Value("Shell", RegfBuilder.String, "explorer.exe");
        wl.Value("Userinit", RegfBuilder.String, @"C:\Windows\system32\userinit.exe,");
        return Hive(root, "SOFTWARE");
    }

    private static byte[] UserAssist(int runs, DateTime last)
    {
        var d = new byte[72];
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(4), runs);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(8), runs);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(12), 60_000);
        BinaryPrimitives.WriteInt64LittleEndian(d.AsSpan(60), last.ToFileTimeUtc());
        return d;
    }

    private static byte[] NtUserHive()
    {
        var root = new RegfBuilder.Key("ROOT", S.Logon1);
        const string explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer";
        var ua = Key(root, explorer + @"\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count", S.ProgramStarted);
        void Ran(string path, int runs, DateTime last) => ua.Value(SyntheticCorpus.Rot13(path), RegfBuilder.Binary, UserAssist(runs, last));
        Ran(@"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE", 41, S.OfficeWork);
        Ran(S.Document, 1, S.DocumentOpened);
        Key(root, @"Software\Microsoft\Windows\CurrentVersion\Run", S.RunKeyWritten).Value("SincronizareDemo", RegfBuilder.String, "\"" + S.Program + "\"");
        Key(root, explorer + @"\MountPoints2\" + S.OfficeVolumeGuid, S.OfficeArrival);
        Key(root, explorer + @"\MountPoints2\" + S.UnknownVolumeGuid, S.UnknownArrival);
        var recent = Key(root, explorer + @"\RecentDocs", S.DocumentOpened);
        static byte[] RecentEntry(string name) => Encoding.Unicode.GetBytes(name + "\0");
        recent.Value("0", RegfBuilder.Binary, RecentEntry("Raport-activitate.docx"));
        recent.Value("1", RegfBuilder.Binary, RecentEntry("Situatie_lunara.pdf.exe"));
        recent.Value("MRUListEx", RegfBuilder.Binary, ShellItemBuilder.Mru(1, 0, 0xFFFFFFFF));
        return Hive(root, "NTUSER.DAT");
    }

    // ---- prefetch (SCCA v30, uncompressed) ----

    private static byte[] Prefetch(string exe, uint hash, string folder, int runs, DateTime[] times)
    {
        var onStick = folder.Length == 0;
        var volume = onStick ? $@"\VOLUME{{01dc0000de400000-{S.UnknownVolumeSerial:x8}}}" : @"\VOLUME{01dc000000000001-de400c00}";
        string[] loaded = [@"\VOLUME{01dc000000000001-de400c00}\WINDOWS\SYSTEM32\NTDLL.DLL", $@"{volume}{folder}\{exe}"];
        var d = new byte[0x800];
        BinaryPrimitives.WriteInt32LittleEndian(d, 30);
        Encoding.ASCII.GetBytes("SCCA").CopyTo(d, 4);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(12), d.Length);
        Encoding.Unicode.GetBytes(exe).CopyTo(d, 16);
        BinaryPrimitives.WriteUInt32LittleEndian(d.AsSpan(76), hash);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(84), 0x130);
        var names = Encoding.Unicode.GetBytes(string.Join("\0", loaded) + "\0");
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(100), 0x200);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(104), names.Length);
        names.CopyTo(d, 0x200);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(108), 0x600);
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(112), 1);
        for (int i = 0; i < times.Length; i++) BinaryPrimitives.WriteInt64LittleEndian(d.AsSpan(128 + 8 * i), times[i].ToFileTimeUtc());
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(0xD0), runs);
        var v = d.AsSpan(0x600);
        BinaryPrimitives.WriteInt32LittleEndian(v, 96);
        BinaryPrimitives.WriteInt32LittleEndian(v[4..], volume.Length);
        BinaryPrimitives.WriteInt64LittleEndian(v[8..], S.Utc(1, 8, 0).ToFileTimeUtc());
        BinaryPrimitives.WriteUInt32LittleEndian(v[16..], onStick ? S.UnknownVolumeSerial : 0xDE400C00);
        Encoding.Unicode.GetBytes(volume).CopyTo(d, 0x600 + 96);
        return d;
    }

    // ---- shortcut and jump list ----

    private static byte[] Lnk(string target, string workDir, DateTime used, int driveType, uint volumeSerial, string volumeLabel)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(0x4C);
        w.Write(new Guid("00021401-0000-0000-C000-000000000046").ToByteArray());
        w.Write(0x2 | 0x10 | 0x80);                       // HasLinkInfo, HasWorkingDir, IsUnicode
        w.Write(0x20);
        // of the file on the stick: made there the day before, opened now, written two days before (the stick reached the station with the file on it)
        w.Write(used.AddDays(-1).ToFileTimeUtc()); w.Write(used.ToFileTimeUtc()); w.Write(used.AddDays(-2).ToFileTimeUtc());
        w.Write(245_760);
        w.Write(0); w.Write(1); w.Write((short)0); w.Write(new byte[10]);
        var label = Encoding.ASCII.GetBytes(volumeLabel + "\0");
        var volume = new byte[16 + label.Length];
        BinaryPrimitives.WriteInt32LittleEndian(volume, volume.Length);
        BinaryPrimitives.WriteInt32LittleEndian(volume.AsSpan(4), driveType);
        BinaryPrimitives.WriteUInt32LittleEndian(volume.AsSpan(8), volumeSerial);
        BinaryPrimitives.WriteInt32LittleEndian(volume.AsSpan(12), 16);
        label.CopyTo(volume, 16);
        var basePath = Encoding.ASCII.GetBytes(target + "\0");
        const int header = 0x1C;
        int baseOffset = header + volume.Length, suffix = baseOffset + basePath.Length;
        w.Write(suffix + 1); w.Write(header); w.Write(1); w.Write(header); w.Write(baseOffset); w.Write(0); w.Write(suffix);
        w.Write(volume); w.Write(basePath); w.Write((byte)0);
        w.Write((ushort)workDir.Length);
        w.Write(Encoding.Unicode.GetBytes(workDir));
        var tracker = new byte[0x60];
        BinaryPrimitives.WriteInt32LittleEndian(tracker, 0x60);
        BinaryPrimitives.WriteUInt32LittleEndian(tracker.AsSpan(4), 0xA0000003);
        BinaryPrimitives.WriteInt32LittleEndian(tracker.AsSpan(8), 0x58);
        Encoding.ASCII.GetBytes("statie-demo").CopyTo(tracker, 16);
        w.Write(tracker);
        w.Write(0);
        return ms.ToArray();
    }

    private static byte[] JumpList()
    {
        var doc = Lnk(S.Document, @"E:\", S.DocumentOpened, 2, S.UnknownVolumeSerial, "DEMO-USB");
        var report = Lnk(@"E:\Raport-activitate.docx", @"E:\", S.OfficeArrival.AddMinutes(4), 2, S.OfficeVolumeSerial, "DEMO-SRV");
        return JumpListParserTests.BuildCfb(
            ("1", report), ("2", doc),
            ("DestList", DestList((2, S.Document, S.DocumentOpened, 1), (1, @"E:\Raport-activitate.docx", S.OfficeArrival.AddMinutes(4), 2))));
    }

    /// <summary>The DestList stream of the jump list; written here (not by the parser tests' helper) because it carries the machine name.</summary>
    private static byte[] DestList(params (int EntryNo, string Path, DateTime Used, int Count)[] entries)
    {
        var ms = new MemoryStream();
        var header = new byte[32];
        BinaryPrimitives.WriteInt32LittleEndian(header, 6);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), entries.Length);
        ms.Write(header);
        foreach (var (no, path, used, count) in entries)
        {
            var e = new byte[130];
            Encoding.ASCII.GetBytes("statie-demo").CopyTo(e, 72);
            BinaryPrimitives.WriteInt32LittleEndian(e.AsSpan(88), no);
            BinaryPrimitives.WriteInt64LittleEndian(e.AsSpan(100), used.ToFileTimeUtc());
            BinaryPrimitives.WriteInt32LittleEndian(e.AsSpan(108), -1);
            BinaryPrimitives.WriteInt32LittleEndian(e.AsSpan(116), count);
            BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(128), (ushort)path.Length);
            ms.Write(e);
            ms.Write(Encoding.Unicode.GetBytes(path));
            ms.Write(new byte[4]);
        }
        return ms.ToArray();
    }

    // ---- text sources ----

    private static byte[] Text(params string[] lines) => new UTF8Encoding(false).GetBytes(string.Join("\r\n", lines) + "\r\n");

    private static string L(DateTime utc, string format) => S.Local(utc).ToString(format, CultureInfo.InvariantCulture);

    private static byte[] TaskXml()
    {
        var xml = string.Join("\r\n",
            "<?xml version=\"1.0\" encoding=\"UTF-16\"?>",
            "<Task version=\"1.4\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">",
            "  <RegistrationInfo>",
            $"    <Date>{L(S.TaskCreated, "yyyy-MM-ddTHH:mm:ss")}+02:00</Date>",
            $"    <Author>{S.Station}\\{S.User}</Author>",
            $"    <URI>\\{S.TaskName}</URI>",
            "  </RegistrationInfo>",
            "  <Triggers><LogonTrigger><Enabled>true</Enabled></LogonTrigger></Triggers>",
            $"  <Principals><Principal id=\"Author\"><UserId>{S.Sid}</UserId><LogonType>InteractiveToken</LogonType></Principal></Principals>",
            "  <Settings><Hidden>true</Hidden><Enabled>true</Enabled></Settings>",
            "  <Actions Context=\"Author\">",
            $"    <Exec><Command>{S.Program}</Command></Exec>",
            "  </Actions>",
            "</Task>");
        return [.. Encoding.Unicode.GetPreamble(), .. Encoding.Unicode.GetBytes(xml)];
    }

    private static byte[] SetupApiLog()
    {
        string[] Section(string id, DateTime utc) =>
        [
            $">>>  [Device Install (Hardware initiated) - {id}]",
            $">>>  Section start {L(utc, "yyyy/MM/dd HH:mm:ss")}.000",
            "     dvi: {Build Driver List}",
            $"<<<  Section end {L(utc.AddSeconds(4), "yyyy/MM/dd HH:mm:ss")}.000",
            "<<<  [Exit status: SUCCESS]",
            "",
        ];
        return Text(["[Device Install Log]", "     OS Version = 10.0.26100", "",
            .. Section($@"USBSTOR\Disk&Ven_Demo&Prod_Stick_Serviciu&Rev_1.00\{S.OfficeStick}&0", S.Utc(3, 7, 0)),
            .. Section($@"USBSTOR\Disk&Ven_Demo&Prod_Stick_Necunoscut&Rev_1.00\{S.UnknownStick}&0", S.UnknownArrival)]);
    }

    private static byte[] FirewallLog()
    {
        string Row(DateTime utc, string action, string dst, int dport, int sport) =>
            $"{L(utc, "yyyy-MM-dd HH:mm:ss")} {action} TCP 192.0.2.10 {dst} {sport} {dport} 0 - 0 0 0 - - - SEND";
        return Text("#Version: 1.5", "#Software: Microsoft Windows Firewall", "#Time Format: Local",
            "#Fields: date time action protocol src-ip dst-ip src-port dst-port size tcpflags tcpsyn tcpack tcpwin icmptype icmpcode info path", "",
            Row(S.Printing, "ALLOW", "192.0.2.20", 9100, 50100),
            Row(S.ProgramStarted.AddSeconds(5), "ALLOW", S.Address, 443, 50207),   // the download of the browser history
            Row(S.Connection, "ALLOW", S.Address, 443, 50211),
            Row(S.Connection.AddMinutes(5), "ALLOW", S.Address, 443, 50212),
            Row(S.Connection.AddMinutes(10), "ALLOW", S.Address, 443, 50213),
            Row(S.Archive.AddMinutes(3), "ALLOW", S.Address, 443, 50240));
    }

    private static byte[] Hosts() => Text("# Copyright (c) Microsoft Corp.", "#", "# localhost name resolution is handled within DNS itself.", "#	127.0.0.1       localhost",
        $"{S.Address}\t{S.Domain}");

    private static byte[] PsHistory() => Text(
        "Get-Printer",
        @"Get-ChildItem E:\",
        @"Get-ChildItem $env:USERPROFILE\Documents\Proiect-Demo",
        @"Compress-Archive -Path $env:USERPROFILE\Documents\Proiect-Demo -DestinationPath E:\copie-demo.zip",
        @"Remove-Item $env:USERPROFILE\Downloads\sincronizare-demo.zip");

    private static byte[] Transcript()
    {
        var at = L(S.Archive, "yyyyMMddHHmmss");
        const string stars = "**********************";
        return Text(stars, "Windows PowerShell transcript start", $"Start time: {at}", $@"Username: {S.Station}\{S.User}", $@"RunAs User: {S.Station}\{S.User}",
            "Configuration Name: ", $"Machine: {S.Station} (Microsoft Windows NT 10.0.26100.0)", @"Host Application: C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe",
            "Process ID: 4412", "PSVersion: 5.1.26100.1591", "PSEdition: Desktop", stars,
            stars, $"Command start time: {at}", stars,
            @"PS>Compress-Archive -Path $env:USERPROFILE\Documents\Proiect-Demo -DestinationPath E:\copie-demo.zip",
            stars, "Windows PowerShell transcript end", $"End time: {L(S.Archive.AddMinutes(1), "yyyyMMddHHmmss")}", stars);
    }

    private static byte[] AnyDeskTrace() => Text($"Incoming    {L(S.RemoteSession, "yyyy-MM-dd, HH:mm")}    User    {S.RemoteId.Replace(" ", "")}    {S.RemoteId.Replace(" ", "")}");

    private static byte[] Usn()
    {
        var rows = new List<string>
        {
            "USN Journal ID    : 0x01dc000000000001", "First USN         : 100", "Next USN          : 90000", "Start USN         : 0",
            "Min major version : Supported=2, requested=2", "Max major version : Supported=4, requested=4", "",
            "Usn,File name,File name length,Reason #,Reason,Time stamp,File attributes #,File attributes,File ID,Parent file ID,Source info #,Source info,Security ID,Major version,Minor version,Record length",
        };
        long usn = 1000;
        void Row(DateTime utc, string name, string reason, string id, string parent = "P0", string attr = "Archive") =>
            rows.Add($"{usn += 100},\"{name}\",{name.Length * 2},0x00000000,\"{reason}\",\"{L(utc, "dd-MMM-yy HH:mm:ss")}\",0x00000020,\"{attr}\",{id},{parent},0x00000000,\"*NONE*\",0,3,0,96");
        Row(S.OfficeWork, "Raport-activitate.docx", "File create | Close", "F1");
        Row(S.Update, "actualizare-windows.cab", "File create | Close", "F2");
        Row(S.ProgramStarted, "sincronizare-demo.exe", "File create | Data extend | Close", "F3");
        Row(S.ProgramStarted.AddSeconds(20), "sincronizare-demo.zip", "File create | Close", "F4");
        Row(S.FilesDeleted, "sincronizare-demo.zip", "File delete | Close", "F4");
        Row(S.FilesDeleted.AddSeconds(10), "SITUATIE_LUNARA.PDF.EXE-1A2B0004.pf", "File delete | Close", "F5");
        Row(S.FilesDeleted.AddSeconds(20), "Situatie_lunara.pdf.lnk", "File delete | Close", "F6");
        return new UTF8Encoding(false).GetBytes(string.Join("\n", rows) + "\n");
    }

    // ---- browser history (SQLite) ----

    private static byte[] BrowserHistory()
    {
        var path = Path.Combine(Path.GetTempPath(), "ladfir_demo_" + Guid.NewGuid().ToString("N"));
        try
        {
            static long Chrome(DateTime utc) => utc.ToFileTimeUtc() / 10;
            using (var c = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"""
                    PRAGMA page_size=4096;
                    CREATE TABLE urls(id INTEGER PRIMARY KEY, url TEXT, title TEXT, visit_count INTEGER, typed_count INTEGER, last_visit_time INTEGER, hidden INTEGER);
                    CREATE TABLE visits(id INTEGER PRIMARY KEY, url INTEGER, visit_time INTEGER, from_visit INTEGER, transition INTEGER, visit_duration INTEGER);
                    CREATE TABLE downloads(id INTEGER PRIMARY KEY, guid TEXT, current_path TEXT, target_path TEXT, start_time INTEGER, received_bytes INTEGER, total_bytes INTEGER,
                        state INTEGER, danger_type INTEGER, interrupt_reason INTEGER, end_time INTEGER, opened INTEGER, referrer TEXT, tab_url TEXT, mime_type TEXT);
                    CREATE TABLE downloads_url_chains(id INTEGER, chain_index INTEGER, url TEXT);
                    INSERT INTO urls VALUES(1,'https://intranet.firma-demo.example/documente','Documente interne (demonstrație)',14,3,{Chrome(S.OfficeWork)},0);
                    INSERT INTO urls VALUES(2,'https://{S.Domain}/instrumente','Instrumente (demonstrație)',1,0,{Chrome(S.ProgramStarted)},0);
                    INSERT INTO visits VALUES(1,1,{Chrome(S.OfficeWork)},0,805306369,4000000);
                    INSERT INTO visits VALUES(2,2,{Chrome(S.ProgramStarted)},0,805306368,2000000);
                    INSERT INTO downloads VALUES(1,'demo-0001','{S.Profile}\Downloads\sincronizare-demo.zip','{S.Profile}\Downloads\sincronizare-demo.zip',{Chrome(S.ProgramStarted)},51200,51200,1,0,0,{Chrome(S.ProgramStarted.AddSeconds(15))},0,'https://{S.Domain}/instrumente','https://{S.Domain}/instrumente','application/zip');
                    INSERT INTO downloads_url_chains VALUES(1,0,'https://{S.Domain}/sincronizare-demo.zip');
                    """;
                cmd.ExecuteNonQuery();
            }
            var file = File.ReadAllBytes(path);
            // SQLite writes its own version in the header (3.39.2 when the file was pinned): with a fixed one, an update of the library does not change the evidence
            System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(file.AsSpan(96), 3_039_002);
            return file;
        }
        finally { File.Delete(path); }
    }
}
