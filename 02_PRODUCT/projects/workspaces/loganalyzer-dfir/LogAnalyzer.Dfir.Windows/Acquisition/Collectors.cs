using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Text.Json;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Containment;
using LogAnalyzer.Dfir.Windows.Native;
using Microsoft.Win32;

namespace LogAnalyzer.Dfir.Windows.Acquisition;

/// <summary>Exports event log channels as raw .evtx with EvtExportLog (the wevtutil engine, in process; never re-rendered). Security needs elevation.</summary>
public sealed class EventLogCollector : ICollector
{
    public static readonly string[] Channels =
    [
        "Security", "System", "Application",
        "Microsoft-Windows-PowerShell/Operational", "Windows PowerShell",
        "Microsoft-Windows-Windows Defender/Operational", "Microsoft-Windows-TaskScheduler/Operational",
        "Microsoft-Windows-TerminalServices-LocalSessionManager/Operational", "Microsoft-Windows-TerminalServices-RemoteConnectionManager/Operational",
        "Microsoft-Windows-Sysmon/Operational", "Microsoft-Windows-Bits-Client/Operational", "Microsoft-Windows-WMI-Activity/Operational",
        "Microsoft-Windows-Windows Firewall With Advanced Security/Firewall", "Microsoft-Windows-Partition/Diagnostic",
        "Microsoft-Windows-WinRM/Operational", "OpenSSH/Operational",
        "Microsoft-Windows-NetworkProfile/Operational", "Microsoft-Windows-WLAN-AutoConfig/Operational", "Microsoft-Windows-DNS-Client/Operational",
        // WP14a: removable media, CD/DVD and network adapters on air-gapped systems. A channel that does not exist on this system is "indisponibil", not a failure.
        "Microsoft-Windows-Kernel-PnP/Configuration", "Microsoft-Windows-DriverFrameworks-UserMode/Operational", "Microsoft-Windows-WPD-MTPClassDriver/Operational", "Microsoft-Windows-WPD-ClassInstaller/Operational", "Microsoft-Windows-Dhcp-Client/Operational",
        "Microsoft-Windows-VHDMP-Operational", "Microsoft-Windows-PrintService/Operational",
        // Owner directive 2026-10-16: the adapter, the lease and the internet capability of a network connection (DHCP-Client/Admin, NCSI 4042, NlaSvc).
        "Microsoft-Windows-Dhcp-Client/Admin", "Microsoft-Windows-NCSI/Operational", "Microsoft-Windows-NlaSvc/Operational",
        // SMB: the server refuses a session setup (SMBServer/Security 551) and the client is refused at a share (SmbClient/Security 31010). Channel names are case-insensitive.
        "Microsoft-Windows-SMBServer/Security", "Microsoft-Windows-SmbClient/Security",
        // Research 2026-12-22, point 6: traces of a storage device that stay after the registry was cleaned (ClassPnP 507 and 512, DeviceSetupManager 112, Ntfs 142 and 145,
        // StorageSpaces 207). A log is overwritten: what is not copied today cannot be read tomorrow.
        "Microsoft-Windows-Storage-ClassPnP/Operational", "Microsoft-Windows-DeviceSetupManager/Admin", "Microsoft-Windows-Ntfs/Operational", "Microsoft-Windows-StorageSpaces-Driver/Operational",
    ];

    public string Name => "EventLogCollector";
    public string Version => "1.0";
    public bool RequiresElevation => false;
    public CollectionProfile Profiles => CollectionProfile.QuickAndUp;

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct)
    {
        var o = new CollectorOutcome { Tool = "EvtExportLog (wevtapi.dll)", ToolVersion = ToolRunner.FileVersion(ToolRunner.System32("wevtapi.dll")), Source = "event logs" };
        var dir = ctx.Case.RawDir("EventLogs");
        var logDir = Path.Combine(ctx.Case.Root, "Logs", "tools");
        int done = 0;
        var absent = new List<string>();
        var off = new List<string>();
        foreach (var ch in Channels)
        {
            ct.ThrowIfCancellationRequested();
            ctx.Progress?.Report(new CollectorProgress(Name, ch, done++ * 100 / Channels.Length));
            if (ch == "Security" && !ctx.IsElevated) { o.Errors.Add("Security: necesită drepturi de administrator"); continue; }
            var dest = Path.Combine(dir, ch.Replace('/', '%') + ".evtx");
            var (status, err) = EventLogExport.Export(ch, dest);
            o.Commands.Add($"EvtExportLog \"{ch}\" -> {Path.GetFileName(dest)}: {status}{(err != 0 ? " (" + err + ")" : "")}");
            if (status == EventLogExportStatus.ChannelNotFound)
            {
                // An absent channel (Sysmon not installed, feature off on this Windows version) is an absent source, not a failure.
                absent.Add(ch);
                continue;
            }
            bool isOff = IsSwitchedOff(ch);
            if (status != EventLogExportStatus.Exported || !File.Exists(dest))
            {
                o.Errors.Add($"{ch}: {(status == EventLogExportStatus.AccessDenied ? "export refuzat" : "export eșuat")} ({EventLogExport.Describe(err)}){(isOff ? "; jurnalul este oprit pe această stație" : "")}");
                continue;
            }
            if (isOff) off.Add(ch);
            o.Evidence.Add(ctx.Case.RegisterStored(dest, ch, "EventLog:" + ch, "evtx", TemporalType.Historical, Name, Version));
        }
        o.Errors.AddRange(StationNotes(absent, off));   // after the failures, which the acquisition record shows first
        o.Status = o.Evidence.Count == 0 ? EvidenceStatus.Failed : o.Errors.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success;
        return o;
    }

    /// <summary>
    /// What the station does not have, said once: one sentence for the logs that do not exist here and one for those that are switched off. With a line for each log, an older
    /// Windows filled the list with logs nobody misses, and the gap (which quotes the first eight lines) left the others out.
    /// </summary>
    internal static IEnumerable<string> StationNotes(IReadOnlyCollection<string> absent, IReadOnlyCollection<string> off)
    {
        if (absent.Count > 0)
            yield return $"{RoText.Count(absent.Count, "jurnal nu există", "jurnale nu există")} pe această stație (versiunea de Windows sau programele instalate nu {(absent.Count == 1 ? "îl" : "le")} au): {string.Join(", ", absent)}";
        if (off.Count > 0)
            yield return $"{RoText.Count(off.Count, "jurnal este oprit", "jurnale sunt oprite")} pe această stație, iar evenimentele din timpul cât un jurnal este oprit nu există: {string.Join(", ", off)}";
    }

    /// <summary>Whether the log is switched off now. A configuration that cannot be read says nothing (false), as in the inventory of the station (airgap_facts).</summary>
    private static bool IsSwitchedOff(string channel)
    {
        try
        {
            using var cfg = new EventLogConfiguration(channel);
            return !cfg.IsEnabled;
        }
        catch (Exception ex) when (ex is EventLogException or UnauthorizedAccessException or InvalidOperationException) { return false; }
    }
}

/// <summary>Copies Prefetch files (execution history). Needs elevation.</summary>
public sealed class PrefetchCollector : ICollector
{
    public string Name => "PrefetchCollector";
    public string Version => "1.0";
    public bool RequiresElevation => true;
    public CollectionProfile Profiles => CollectionProfile.QuickAndUp;

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct)
    {
        var src = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Prefetch");
        if (!ctx.IsElevated) return CollectorOutcome.NotAvailable("Prefetch: necesită drepturi de administrator", src, SourceAbsence.AccessRefused);
        string[] files = [];
        var state = SourceProbe.Folder(src);
        if (state == SourceState.Refused) return CollectorOutcome.NotAvailable("Prefetch: folderul nu poate fi citit (acces refuzat).", src, SourceAbsence.AccessRefused);
        if (state == SourceState.There)
        {
            try { files = Directory.GetFiles(src, "*.pf"); }
            catch (UnauthorizedAccessException ex) { return CollectorOutcome.NotAvailable(ErrorText.Of(ex), src, SourceAbsence.AccessRefused); }
            catch (IOException ex) { return CollectorOutcome.NotAvailable(ErrorText.Of(ex), src); }
        }
        if (files.Length == 0)
        {
            var absence = PrefetchAbsence(
                Setting(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\Session Manager\Memory Management\PrefetchParameters", "EnablePrefetcher"),
                Setting(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\SysMain", "Start"),
                Setting(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType") as string);
            var what = state == SourceState.There ? "folderul Prefetch există, dar este gol" : "folderul Prefetch nu există";
            var why = absence switch
            {
                SourceAbsence.NotInConfiguration => $"Prefetch: dezactivat pe acest sistem (EnablePrefetcher = 0); {what}, iar lipsa fișierelor .pf nu dovedește că nu s-a rulat nimic.",
                SourceAbsence.Missing => $"Prefetch: {what}, deși Prefetch este activ pe această stație.",
                _ => $"Prefetch: {what}.",
            };
            return new CollectorOutcome { Status = state == SourceState.There ? EvidenceStatus.Empty : EvidenceStatus.NotAvailable, Source = src, Errors = { why }, Absence = absence };
        }
        var o = new CollectorOutcome { Source = src, Tool = "copy" };
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            try { o.Evidence.Add(ctx.Case.ImportFile(f, "Prefetch", "prefetch", TemporalType.Historical, Name, Version)); }
            catch (IOException ex) { o.Errors.Add($"{Path.GetFileName(f)}: {ErrorText.Of(ex)}"); }
        }
        o.Status = o.Errors.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success;
        return o;
    }

    private static object? Setting(string key, string name)
    {
        try { return Registry.GetValue(key, name, null); }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Whether .pf files should be there. „Should” only when the configuration says so: application prefetch on (EnablePrefetcher 1 or 3), the SysMain
    /// service not disabled and a client Windows (a server does not prefetch applications by default).
    /// </summary>
    internal static SourceAbsence PrefetchAbsence(object? enablePrefetcher, object? sysMainStart, string? installationType) =>
        enablePrefetcher is 0 ? SourceAbsence.NotInConfiguration
        : enablePrefetcher is 1 or 3 && sysMainStart is int and not 4 && "Client".Equals(installationType, StringComparison.OrdinalIgnoreCase) ? SourceAbsence.Missing
        : SourceAbsence.Undetermined;
}

/// <summary>SRUM database (per-application network bytes, ~1h buckets). The live file is locked: copied through a VSS snapshot by esentutl.</summary>
public sealed class SrumCollector : ICollector
{
    public string Name => "SrumCollector";
    public string Version => "1.0";
    public bool RequiresElevation => true;
    public CollectionProfile Profiles => CollectionProfile.StandardAndUp;

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct)
    {
        var src = Path.Combine(Environment.SystemDirectory, "sru", "SRUDB.dat");
        if (!ctx.IsElevated) return CollectorOutcome.NotAvailable("SRUM: necesită drepturi de administrator", src);
        var dir = ctx.Case.RawDir("SRUM");
        var dest = Path.Combine(dir, "SRUDB.dat");
        var run = ToolRunner.Run(ToolRunner.System32("esentutl.exe"), ["/y", src, "/vss", "/d", dest], Path.Combine(ctx.Case.Root, "Logs", "tools"), "esentutl_srum", TimeSpan.FromMinutes(10), ct);
        var o = new CollectorOutcome { Tool = "esentutl.exe", ToolVersion = ToolRunner.FileVersion(ToolRunner.System32("esentutl.exe")), Source = src, ExitCode = run.ExitCode, Commands = { run.CommandLine } };
        if (run.ExitCode != 0 || !File.Exists(dest)) { o.Status = EvidenceStatus.Failed; o.Errors.Add($"esentutl exit {run.ExitCode}"); return o; }
        o.Evidence.Add(ctx.Case.RegisterStored(dest, src, "SRUM", "srum", TemporalType.Historical, Name, Version));
        // Evaluation 2026-11-05: the snapshot copy is sometimes a "dirty shutdown" database (JET -550) and SRUM-network was then lost, which
        // changed the conclusions from one run to the next. The ESE transaction logs, checkpoint and reserve logs are copied right after the
        // database (they are readable with sharing, no second snapshot), so the parser can replay them on its working copy.
        foreach (var aux in SrumAuxiliaryFiles(Path.GetDirectoryName(src)!))
        {
            ct.ThrowIfCancellationRequested();
            var auxDest = Path.Combine(dir, Path.GetFileName(aux));
            try
            {
                using (var from = new FileStream(aux, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var to = new FileStream(auxDest, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    from.CopyTo(to);
                o.Evidence.Add(ctx.Case.RegisterStored(auxDest, aux, "SRUM", SrumLogSourceType, TemporalType.Historical, Name, Version));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                o.Errors.Add($"jurnalul SRUM {Path.GetFileName(aux)} nu a putut fi copiat: {ErrorText.Of(ex).TrimEnd('.')} (o bază „murdară” nu mai poate fi recuperată complet)");
                if (o.Status == EvidenceStatus.Success) o.Status = EvidenceStatus.Partial;
            }
        }
        return o;
    }

    public const string SrumLogSourceType = "srum_log";

    /// <summary>The ESE files beside SRUDB.dat that a recovery needs: SRU.chk, SRU*.log, SRU*.jrs (reserve logs) and SRUDB.jfm.</summary>
    internal static IReadOnlyList<string> SrumAuxiliaryFiles(string sruDir)
    {
        if (!Directory.Exists(sruDir)) return [];
        return Directory.EnumerateFiles(sruDir).Where(f =>
        {
            var n = Path.GetFileName(f);
            return n.Equals("SRU.chk", StringComparison.OrdinalIgnoreCase) || n.Equals("SRUDB.jfm", StringComparison.OrdinalIgnoreCase)
                || n.StartsWith("SRU", StringComparison.OrdinalIgnoreCase) && (n.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || n.EndsWith(".jrs", StringComparison.OrdinalIgnoreCase));
        }).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>
/// Windows Firewall text logs (pfirewall.log and its previous generation .old) of every profile, at the path the policy or the local setting names.
/// When logging is off the source is reported as missing with how to turn it on; nothing is changed on the station.
/// </summary>
public sealed class FirewallLogCollector : ICollector
{
    public string Name => "FirewallLogCollector";
    public string Version => "1.0";
    public bool RequiresElevation => true;
    public CollectionProfile Profiles => CollectionProfile.QuickAndUp;

    /// <summary>Described, not given as a ready command line (the Standalone build holds no text that changes the station's configuration).</summary>
    public const string HowToEnable = LogAnalyzer.Dfir.Analysis.Wp14Rules.HowToEnableFirewallLog;

    /// <summary>No log file was seen: off, missing although logging is on, not visible without rights, or a configured path the application refuses to open.</summary>
    internal static SourceAbsence FirewallAbsence(bool loggingOn, bool pathRejected, bool elevated) =>
        pathRejected ? SourceAbsence.Undetermined : !loggingOn ? SourceAbsence.NotInConfiguration : elevated ? SourceAbsence.Missing : SourceAbsence.AccessRefused;

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct)
    {
        var n = new NetworkEvidenceFacts();
        try { AirGapFactsCollector.ReadFirewallLogging(n); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        { return CollectorOutcome.NotAvailable($"sursă lipsă: setările de jurnalizare ale firewall-ului, de ce lipsește: {ErrorText.Of(ex).TrimEnd('.')}, cum se pornește: rulați ca administrator"); }
        var enabled = n.FirewallLogs.Where(f => f.LogAllowed == true || f.LogDropped == true).ToList();
        // Review of PR #288: a path refused by FirewallLogParser.RejectPath (UNC, device, network or removable drive) is never touched.
        var rejected = n.FirewallLogs.Where(f => f.Rejected.Length > 0).Select(f => $"{f.Profile}: {f.Rejected}").Distinct().ToList();
        var files = n.FirewallLogs.Where(f => f.Rejected.Length == 0).Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase)
                     .SelectMany(p => new[] { p, p + ".old" }).Where(File.Exists).ToList();
        if (files.Count == 0)
        {
            var absence = FirewallAbsence(enabled.Count > 0, rejected.Count > 0, ctx.IsElevated);
            var why = absence switch
            {
                SourceAbsence.NotInConfiguration => $"jurnalizarea firewall-ului este oprită pe toate profilurile (implicit în Windows), {HowToEnable}",
                SourceAbsence.AccessRefused => "jurnalizarea este pornită, dar fără drepturi de administrator nu se poate vedea dacă fișierul există, cum se pornește: rulați colectarea ca administrator",
                SourceAbsence.Missing => $"jurnalizarea este pornită ({string.Join(", ", enabled.Select(f => f.Profile))}), dar fișierul nu există",
                _ => "calea jurnalului din configurație nu este permisă pentru citire",
            };
            return CollectorOutcome.NotAvailable(
                (rejected.Count > 0 ? string.Join("; ", rejected) + "; " : "") + $"sursă lipsă: pfirewall.log, de ce lipsește: {why}",
                n.FirewallLogs.FirstOrDefault()?.Path ?? "", absence);
        }
        if (!ctx.IsElevated) return CollectorOutcome.NotAvailable("sursă lipsă: pfirewall.log, de ce lipsește: folderul LogFiles\\Firewall se citește doar cu drepturi de administrator, cum se pornește: rulați colectarea ca administrator", files[0], SourceAbsence.AccessRefused);
        var o = new CollectorOutcome { Source = string.Join("; ", files), Tool = "copy" };
        o.Errors.AddRange(rejected);
        foreach (var f in files)
        {
            ct.ThrowIfCancellationRequested();
            long size;
            try { size = new FileInfo(f).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { o.Errors.Add($"{Path.GetFileName(f)}: {ErrorText.Of(ex)}"); continue; }
            if (size > LogAnalyzer.Dfir.Network.FirewallLogParser.MaxLogBytes)
            {
                o.Errors.Add($"{Path.GetFileName(f)}: {size / 1_048_576} MB, peste limita de {LogAnalyzer.Dfir.Network.FirewallLogParser.MaxLogBytes / 1_048_576} MB a unui jurnal de firewall (Windows îl limitează la 32 MB): nu a fost copiat");
                continue;
            }
            try { o.Evidence.Add(ctx.Case.ImportFile(f, "Firewall", LogAnalyzer.Dfir.Network.FirewallLogParser.SourceTypeName, TemporalType.Historical, Name, Version)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { o.Errors.Add($"{Path.GetFileName(f)}: {ErrorText.Of(ex)}"); }
        }
        if (enabled.Count < n.FirewallLogs.Count)
            o.Errors.Add($"jurnalizarea firewall-ului nu este pornită pe toate profilurile (pornită: {(enabled.Count > 0 ? string.Join(", ", enabled.Select(f => f.Profile)) : "niciunul")}); {HowToEnable}");
        o.Status = o.Evidence.Count == 0 ? EvidenceStatus.Failed : o.Errors.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success;
        return o;
    }
}

/// <summary>
/// Snapshot of the running state (CURRENT_SNAPSHOT): processes with parent, command line and signature, TCP connections,
/// services, scheduled tasks and autostart entries, permanent WMI event subscriptions and the Startup folders. Read-only.
/// </summary>
public sealed class LiveStateCollector : ICollector
{
    public string Name => "LiveStateCollector";
    public string Version => "1.0";
    public bool RequiresElevation => false;
    public CollectionProfile Profiles => CollectionProfile.QuickAndUp;

    public sealed record ProcessRow(int Pid, int? Ppid, string Name, string Path, string CommandLine, string Signature, bool UserWritable);
    public sealed record ServiceRow(string Name, string DisplayName, string Path, string StartMode, string State, string Account, bool UserWritable);
    public sealed record TaskRow(string Path, string Command, bool UserWritable);
    public sealed record AutorunRow(string Location, string Name, string Value, bool UserWritable);
    public sealed record Snapshot(DateTimeOffset TakenUtc, string Host, List<ProcessRow> Processes, List<TcpConnection> Connections,
                                  List<ServiceRow> Services, List<TaskRow> Tasks, List<AutorunRow> Autoruns, List<string> Errors,
                                  List<WmiSubscriptionRow>? WmiSubscriptions = null, List<StartupRow>? Startup = null);

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct)
    {
        var errors = new List<string>();
        var snap = new Snapshot(DateTimeOffset.UtcNow, Environment.MachineName, [], [], [], [], [], errors, [], []);
        Try(errors, "procese", () =>
        {
            using var s = new ManagementObjectSearcher("SELECT ProcessId, ParentProcessId, Name, ExecutablePath, CommandLine FROM Win32_Process");
            foreach (ManagementObject mo in s.Get())
            {
                var path = mo["ExecutablePath"] as string ?? "";
                bool writable = SuspiciousProcessDetector.IsUserWritableLocation(path);
                // a program started from a share is not opened: Windows would sign in there with the administrator's account (R18C-2)
                string sig = path.Length == 0 ? "" : writable || !path.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows), StringComparison.OrdinalIgnoreCase)
                    ? StationPath.WhyNotOpened(path) is { Length: > 0 } notOpened ? notOpened : Describe(Authenticode.Verify(path)) : "(Windows, neverificat)";
                snap.Processes.Add(new ProcessRow(Convert.ToInt32(mo["ProcessId"]), mo["ParentProcessId"] is uint pp ? (int)pp : null,
                    mo["Name"] as string ?? "", path, mo["CommandLine"] as string ?? "", sig, writable));
            }
        });
        Try(errors, "conexiuni", () => snap.Connections.AddRange(TcpTable.All()));
        Try(errors, "servicii", () =>
        {
            using var s = new ManagementObjectSearcher("SELECT Name, DisplayName, PathName, StartMode, State, StartName FROM Win32_Service");
            foreach (ManagementObject mo in s.Get())
            {
                var p = mo["PathName"] as string ?? "";
                snap.Services.Add(new ServiceRow(mo["Name"] as string ?? "", mo["DisplayName"] as string ?? "", p, mo["StartMode"] as string ?? "",
                    mo["State"] as string ?? "", mo["StartName"] as string ?? "", SuspiciousProcessDetector.IsUserWritableLocation(ExePath(p))));
            }
        });
        Try(errors, "task-uri", () =>
        {
            // users may create folders under Tasks: a link placed there is not followed
            foreach (var f in Directory.EnumerateFiles(Path.Combine(Environment.SystemDirectory, "Tasks"), "*", StationPath.WithoutLinks))
            {
                string xml;
                try { xml = File.ReadAllText(f); } catch (Exception ex) when (ex is UnauthorizedAccessException or IOException) { continue; }
                var cmd = Between(xml, "<Command>", "</Command>") + " " + Between(xml, "<Arguments>", "</Arguments>");
                snap.Tasks.Add(new TaskRow(f, cmd.Trim(), SuspiciousProcessDetector.IsUserWritableLocation(ExePath(Environment.ExpandEnvironmentVariables(cmd.Trim())))));
            }
        });
        Try(errors, "autostart", () =>
        {
            foreach (var (hive, key) in new[] { (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"), (Registry.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce"),
                                                 (Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run"),
                                                 (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run"), (Registry.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\RunOnce") })
            {
                using var k = hive.OpenSubKey(key);
                if (k is null) continue;
                foreach (var n in k.GetValueNames())
                {
                    var v = k.GetValue(n)?.ToString() ?? "";
                    snap.Autoruns.Add(new AutorunRow($@"{hive.Name}\{key}", n, v, SuspiciousProcessDetector.IsUserWritableLocation(ExePath(Environment.ExpandEnvironmentVariables(v)))));
                }
            }
        });

        Try(errors, "abonamente WMI permanente", () => snap.WmiSubscriptions!.AddRange(LiveStatePersistence.ReadWmiSubscriptions()));
        Try(errors, "foldere Startup", () => snap.Startup!.AddRange(LiveStatePersistence.ReadStartupFolders(errors)));

        var dir = ctx.Case.RawDir("LiveState");
        var path = Path.Combine(dir, $"live_state_{snap.TakenUtc:yyyyMMdd_HHmmss}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(snap, new JsonSerializerOptions { WriteIndented = true }));
        var o = new CollectorOutcome { Source = "live system", Tool = "WMI/IPHelper/registry", Status = errors.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success };
        o.Errors.AddRange(errors);
        o.Evidence.Add(ctx.Case.RegisterStored(path, "live system", "LiveState", "live_snapshot", TemporalType.CurrentSnapshot, Name, Version));
        return o;
    }

    internal static string Describe(SignatureInfo s) => s.IsSigned ? (s.IsValid ? $"semnat ({s.Kind}) {s.Signer}" : $"semnătură invalidă: {s.Status}") : "NESEMNAT";

    /// <summary>Executable part of a command line or service ImagePath ("C:\a b\x.exe" -arg, or C:\x.exe -arg).</summary>
    public static string ExePath(string cmd) => LogAnalyzer.Dfir.Analysis.Correlation.CommandExecutable(cmd);

    private static string Between(string s, string a, string b)
    {
        int i = s.IndexOf(a, StringComparison.OrdinalIgnoreCase), j = s.IndexOf(b, StringComparison.OrdinalIgnoreCase);
        return i >= 0 && j > i ? s[(i + a.Length)..j] : "";
    }

    private static void Try(List<string> errors, string what, Action a)
    {
        try { a(); }
        catch (Exception ex) when (ex is ManagementException or System.Runtime.InteropServices.COMException or TypeInitializationException or UnauthorizedAccessException or IOException or System.Security.SecurityException)
        { errors.Add($"{what}: {ErrorText.Of(ex)}"); }
    }
}

/// <summary>Execution artifacts as offline hives: the SYSTEM hive (BAM, ShimCache) via reg save, and Amcache.hve with its
/// transaction logs via a VSS copy (the live files are locked); and the program lists of the Program Compatibility Assistant. Needs elevation.</summary>
public sealed class ExecutionArtifactsCollector : ICollector
{
    public string Name => "ExecutionArtifactsCollector";
    public string Version => "1.0";
    public bool RequiresElevation => true;
    public CollectionProfile Profiles => CollectionProfile.QuickAndUp;

    public CollectorOutcome Collect(CollectorContext ctx, CancellationToken ct)
    {
        if (!ctx.IsElevated) return CollectorOutcome.NotAvailable("SYSTEM/Amcache/PCA: necesită drepturi de administrator", "registry");
        var o = new CollectorOutcome { Source = "registry hives", Tool = "reg.exe / esentutl.exe" };
        var logDir = Path.Combine(ctx.Case.Root, "Logs", "tools");

        var sysDir = ctx.Case.RawDir("Registry");
        var sysDest = Path.Combine(sysDir, "SYSTEM");
        var save = ToolRunner.Run(ToolRunner.System32("reg.exe"), ["save", @"HKLM\SYSTEM", sysDest, "/y"], logDir, "reg_save_system", TimeSpan.FromMinutes(5), ct);
        o.Commands.Add(save.CommandLine);
        if (save.ExitCode == 0 && File.Exists(sysDest))
            o.Evidence.Add(ctx.Case.RegisterStored(sysDest, @"HKLM\SYSTEM", "Registry:SYSTEM", "system_hive", TemporalType.CurrentSnapshot, Name, Version));
        else o.Errors.Add($"reg save SYSTEM: exit {save.ExitCode}");

        var amSrc = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "appcompat", "Programs", "Amcache.hve");
        if (!File.Exists(amSrc)) o.Errors.Add("Amcache.hve nu există pe stație");
        else
        {
            var amDir = ctx.Case.RawDir("Amcache");
            foreach (var suffix in new[] { "", ".LOG1", ".LOG2" })
            {
                var src = amSrc + suffix;
                if (!File.Exists(src)) continue;
                var dest = Path.Combine(amDir, "Amcache.hve" + suffix);
                var run = ToolRunner.Run(ToolRunner.System32("esentutl.exe"), ["/y", src, "/vss", "/d", dest], logDir, "esentutl_amcache" + suffix, TimeSpan.FromMinutes(5), ct);
                o.Commands.Add(run.CommandLine);
                if (run.ExitCode == 0 && File.Exists(dest))
                    o.Evidence.Add(ctx.Case.RegisterStored(dest, src, "Amcache", suffix.Length == 0 ? "amcache" : "amcache_log", TemporalType.Historical, Name, Version));
                else o.Errors.Add($"Amcache{suffix}: esentutl exit {run.ExitCode}");
            }
        }
        CollectPca(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "appcompat", "pca"), KeepsPcaLists(Environment.OSVersion.Version.Build, InstallationType()), ctx.Case, o, ct);
        o.Status = o.Evidence.Count == 0 ? EvidenceStatus.Failed : o.Errors.Count > 0 ? EvidenceStatus.Partial : EvidenceStatus.Success;
        return o;
    }

    /// <summary>The words that mark a list Windows keeps and the station does not have: <see cref="Investigation.GapWording"/> says it was possibly deleted.</summary>
    internal const string PcaDeletedMark = "deși Windows 11 îl ține";

    /// <summary>A larger file is not copied (and that is said): the published samples have tens of kilobytes.</summary>
    internal const long MaxPcaBytes = 64L * 1024 * 1024;

    /// <summary>The first Windows 11 that keeps the lists (22H2).</summary>
    internal static bool KeepsPcaLists(int build, string? installationType) => build >= 22621 && "Client".Equals(installationType, StringComparison.OrdinalIgnoreCase);

    private static string? InstallationType()
    {
        try { return Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType", null) as string; }
        catch (Exception ex) when (ex is System.Security.SecurityException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// PcaAppLaunchDic.txt and PcaGeneralDb0/1.txt, copied byte for byte. Where Windows does not keep them, their absence is written only in the list of commands; where it does,
    /// a missing list of starts is said: it is a file an administrator can delete.
    /// </summary>
    internal void CollectPca(string folder, bool expected, CaseWorkspace ws, CollectorOutcome o, CancellationToken ct)
    {
        if (UserArtifactsCollector.ReparseOnPath(folder) is { Length: > 0 } link)
        {
            o.Errors.Add($"lista programelor pornite (PCA): necopiată, legătura „{link}” pe drumul spre ea nu este urmată");
            return;
        }
        foreach (var name in PcaLaunchParser.FileNames)
        {
            ct.ThrowIfCancellationRequested();
            var src = Path.Combine(folder, name);
            try
            {
                // the attributes, not File.Exists: a file that may not be read is not a file that is not there
                if (File.GetAttributes(src).HasFlag(FileAttributes.ReparsePoint)) { o.Errors.Add($"{name}: necopiat, este o legătură spre alt loc, care nu este urmată"); continue; }
                if (new FileInfo(src).Length > MaxPcaBytes) { o.Errors.Add($"{name}: necopiat, are peste {RoText.Number(MaxPcaBytes / (1024 * 1024))} MB (listele Windows sunt mult mai mici)"); continue; }
                o.Evidence.Add(ws.ImportFile(src, "PCA", PcaLaunchParser.SourceTypeOf(name)!, TemporalType.Historical, Name, Version));
                o.Commands.Add($"copy {src}: copiat");
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                o.Commands.Add($"copy {src}: fișierul nu există{(expected ? "" : " (listele PCA apar de la Windows 11 22H2)")}");
                if (expected && name == PcaLaunchParser.LaunchFileName)
                    o.Errors.Add($"{name} (programele pornite din interfața Windows) nu există pe stație, {PcaDeletedMark} de la versiunea 22H2 (cauze posibile: serviciul de compatibilitate (PcaSvc) oprit sau fișierul șters)");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                o.Errors.Add($"{name}: necopiat ({(ex is UnauthorizedAccessException ? RoText.OsError(5) : RoText.OsError(ex.HResult & 0xFFFF, ErrorText.Of(ex).TrimEnd('.')))})");
            }
        }
    }
}
