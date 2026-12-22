using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Motor;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Microsoft.Win32.SafeHandles;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Needs the engine: LA_MOTOR_EXE = the full path of LogAnalyzer.Motor.exe. Only the tests read it; a path that names no file fails them instead of skipping them.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class MotorFactAttribute : FactAttribute
{
    public MotorFactAttribute() => Skip = MotorWindowsTests.WhyNot;
}

[AttributeUsage(AttributeTargets.Method)]
public sealed class MotorTheoryAttribute : TheoryAttribute
{
    public MotorTheoryAttribute() => Skip = MotorWindowsTests.WhyNot;
}

/// <summary>What can be proven only on Windows, with the engine that is shipped: that it runs without rights, that it ends when it must, and that it reads the logs of this Windows as Windows does.</summary>
public sealed class MotorWindowsTests : IDisposable
{
    private static readonly string? Exe = Environment.GetEnvironmentVariable("LA_MOTOR_EXE") is { Length: > 0 } path ? path : null;

    internal static string? WhyNot => !OperatingSystem.IsWindows() ? "The engine runs only on Windows" : Exe is null ? "LA_MOTOR_EXE does not name LogAnalyzer.Motor.exe — ENGINE NOT CHECKED" : null;

    private static readonly Lazy<string> Sha = new(() => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Exe!))));

    private readonly string _dir = Directory.CreateTempSubdirectory("motorwin").FullName;
    public void Dispose()
    {
        try { Directory.Delete(_dir, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }       // the event log service can still hold a log it has just exported
    }

    private static MotorProcess Start(string log, TimeSpan? silence = null, CancellationToken ct = default) => MotorProcess.Start(Exe!, Sha.Value, log, silence ?? MotorProcess.Silence, ct);

    /// <summary>A synthetic log whose records do not fit in the pipe: as long as nobody reads, the engine cannot come to its end.</summary>
    private string LongLog()
    {
        var path = Path.Combine(_dir, "long.evtx");
        var chunk = Enumerable.Range(0, 400).Select(i => new EvtxTestLog.Entry(1, 133170048000000000 + i, 4000, "x", null)).ToList();
        File.WriteAllBytes(path, EvtxTestLog.Write([.. Enumerable.Repeat<IReadOnlyList<EvtxTestLog.Entry>>(chunk, 16)]));
        return path;
    }

    private static int Id(MotorProcess motor) => (int)GetProcessId(motor.Process);
    private static bool Runs(int id) { try { using var p = Process.GetProcessById(id); return !p.HasExited; } catch (ArgumentException) { return false; } }

    // ---- the sandbox ----

    [MotorFact]
    public void The_engine_runs_without_any_right_of_the_application()
    {
        using var motor = Start(LongLog());
        Assert.True(MotorNative.OpenProcessToken(motor.Process.DangerousGetHandle(), MotorNative.TokenQuery, out var token));
        using var _ = token;

        // privileges: a count, then 12 bytes each (LUID, attributes); 23 = SeChangeNotifyPrivilege, which every account has and Windows does not take away
        var privileges = Information(token, 3);
        Assert.All(Enumerable.Range(0, BitConverter.ToInt32(privileges)), i => Assert.Equal(23, BitConverter.ToInt64(privileges, 4 + i * 12)));

        // groups: all that give rights, also those switched off, only deny
        const uint DenyOnly = 0x10, Enabled = 0x4;
        var groups = MotorProcess.Groups(token);
        Assert.Equal("S-1-16-4096", Assert.Single(groups, g => (g.Attributes & MotorNative.GroupIntegrity) != 0).Sid.Value);
        Assert.All(groups.Where(g => (g.Attributes & MotorNative.GroupIntegrity) == 0 && !MotorProcess.IsOrdinaryGroup(g.Sid.Value)), g => Assert.Equal(DenyOnly, g.Attributes & (DenyOnly | Enabled)));
        using var me = WindowsIdentity.GetCurrent();
        if (new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator)) Assert.Contains(groups, g => g.Sid.Value == "S-1-5-32-544");

        // the job
        Assert.True(MotorNative.IsProcessInJob(motor.Process.DangerousGetHandle(), motor.Job.DangerousGetHandle(), out bool inside) && inside);
        Assert.True(MotorNative.QueryInformationJobObject(motor.Job, MotorNative.JobExtendedLimitInformation, out MotorNative.ExtendedLimits limits, Marshal.SizeOf<MotorNative.ExtendedLimits>(), IntPtr.Zero));
        Assert.Equal((0x2708u, 1u, (nuint)MotorProcess.MemoryLimit, (nuint)MotorProcess.MemoryLimit), (limits.LimitFlags, limits.ActiveProcessLimit, limits.ProcessMemoryLimit, limits.JobMemoryLimit));
        Assert.True(MotorNative.QueryInformationJobObject(motor.Job, MotorNative.JobBasicUiRestrictions, out uint desktop, sizeof(uint), IntPtr.Zero));
        Assert.Equal(0xFFu, desktop);

        // PROCESS_MITIGATION_POLICY: 2 dynamic code, 3 handle checks, 4 win32k, 6 extension points, 8 Microsoft signatures, 10 where DLLs come from, 13 child processes
        foreach (var (policy, flags) in new[] { (2, 1u), (3, 1u), (4, 1u), (6, 1u), (8, 1u), (10, 7u), (13, 1u) })
        {
            Assert.True(GetProcessMitigationPolicy(motor.Process, policy, out uint set, sizeof(uint)), $"policy {policy}: Windows error {Marshal.GetLastPInvokeError()}");
            Assert.True((set & flags) == flags, $"policy {policy}: 0x{set:X}");
        }
    }

    [MotorFact]
    public void A_changed_engine_is_not_started()
    {
        var copy = Path.Combine(_dir, MotorIdentity.FileName);
        var bytes = File.ReadAllBytes(Exe!);
        bytes[^1] ^= 1;
        File.WriteAllBytes(copy, bytes);
        Assert.Contains("amprenta SHA-256 diferă", Assert.Throws<MotorException>(() => MotorProcess.Start(copy, Sha.Value, LongLog(), MotorProcess.Silence, default)).Message);
    }

    // ---- the end ----

    [MotorFact]
    public void A_cancelled_reading_leaves_no_process()
    {
        using var stop = new CancellationTokenSource();
        int id;
        using (var motor = Start(LongLog(), ct: stop.Token))
        {
            Assert.IsType<MotorRecord>(motor.Read());
            id = Id(motor);
            Assert.True(Runs(id));                                         // its output does not fit in the pipe
            stop.Cancel();
            Assert.Throws<OperationCanceledException>(() => { while (motor.Read() is not null) { } });
        }
        Assert.False(Runs(id));
    }

    [MotorFact]
    public void An_engine_that_sends_nothing_more_is_stopped()
    {
        int id;
        using (var motor = Start(LongLog(), silence: TimeSpan.FromSeconds(1)))
        {
            id = Id(motor);
            Assert.Equal(0, NtSuspendProcess(motor.Process));
            Assert.Contains("nu a mai trimis nimic", Assert.ThrowsAny<MotorException>(() => { while (motor.Read() is not null) { } }).Message);
        }
        Assert.False(Runs(id));
    }

    [MotorFact]
    public void An_engine_that_is_killed_is_an_interruption_and_never_the_end_of_the_log()
    {
        using var motor = Start(LongLog());
        Assert.IsType<MotorRecord>(motor.Read());
        Kill(motor);
        Assert.ThrowsAny<MotorException>(() => { while (motor.Read() is not null) { } });
    }

    private static void Kill(MotorProcess motor)
    {
        using var p = Process.GetProcessById(Id(motor));
        p.Kill();
        Assert.True(p.WaitForExit(10_000));
    }

    // ---- the reading ----

    [MotorFact]
    public void The_log_of_the_self_test_is_read_as_the_installed_application_reads_it()
    {
        var path = Path.Combine(_dir, "selftest.evtx");
        File.WriteAllBytes(path, MotorSelfTest.LogBytes());
        using var motor = Start(path);
        Assert.StartsWith("3 ", MotorSelfTest.Check(motor));
    }

    /// <summary>The logs of this Windows, exported. The Security log can be read only by an administrator: without the right the test fails and says it.</summary>
    [MotorTheory]
    [InlineData("System")]
    [InlineData("Application")]
    [InlineData("Security")]
    [InlineData("Windows PowerShell")]
    [InlineData("Microsoft-Windows-PowerShell/Operational")]
    public void The_logs_of_this_windows_give_the_same_events_through_both_readers(string name)
    {
        var log = Path.Combine(_dir, name.Replace('/', '-') + ".evtx");
        EventLogSession.GlobalSession.ExportLog(name, PathType.LogName, "*", log);

        var (byWindows, expected) = Parse(new EvtxParser(null), log);
        var (byMotor, actual) = Parse(new EvtxParser((path, ct) => Start(path, ct: ct)), log);
        Same(expected, actual);
        Assert.Equal((byWindows.Records, byWindows.MalformedRecords), (byMotor.Records, byMotor.MalformedRecords));
        Assert.Equal(byWindows.Gaps, byMotor.Gaps);                       // so also no note about an engine that stopped

        // the engine ends in the middle: the rest comes from Windows, nothing twice and nothing lost
        int half = expected.Count / 2;
        var (interrupted, together) = Parse(new EvtxParser((path, ct) => new Ending(Start(path, ct: ct), half)), log);
        Same(expected, together);
        var note = Assert.Single(interrupted.Gaps.Except(byWindows.Gaps));
        Assert.StartsWith("Citirea jurnalului ", note.Artifact);
        Assert.Equal(EvidenceStatus.Success, note.Status);
    }

    /// <summary>The real engine, killed after some records.</summary>
    private sealed class Ending(MotorProcess motor, int records) : IMotorReading
    {
        public MotorFrame? Read()
        {
            if (records-- > 0) return motor.Read();
            motor.Dispose();
            throw new MotorException("oprit de test");
        }
        public void Dispose() => motor.Dispose();
    }

    private static (ParseResult Result, List<TimelineEvent> Events) Parse(EvtxParser parser, string log)
    {
        var sink = new ListSink();
        return (parser.Parse(new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = log, SourceType = "evtx", StoredPath = log }, log, sink, default), sink.Events);
    }

    private static void Same(List<TimelineEvent> expected, List<TimelineEvent> actual)
    {
        foreach (var (a, b) in expected.Zip(actual)) EvtxMotorTests.SameEvent(a, b);
        Assert.Equal(expected.Count, actual.Count);
    }

    // ---- what only these tests ask of Windows ----

    private static byte[] Information(SafeAccessTokenHandle token, int kind)
    {
        MotorNative.GetTokenInformation(token, kind, IntPtr.Zero, 0, out int size);
        var memory = Marshal.AllocHGlobal(size);
        try
        {
            Assert.True(MotorNative.GetTokenInformation(token, kind, memory, size, out _));
            var bytes = new byte[size];
            Marshal.Copy(memory, bytes, 0, size);
            return bytes;
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern uint GetProcessId(SafeProcessHandle process);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern bool GetProcessMitigationPolicy(SafeProcessHandle process, int policy, out uint flags, nint size);

    [DllImport("ntdll.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int NtSuspendProcess(SafeProcessHandle process);
}
