using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.Win32.SafeHandles;

namespace LogAnalyzer.Dfir.Motor;

/// <summary>One log read by the engine. Disposing it before the end stops the engine.</summary>
public interface IMotorReading : IDisposable
{
    /// <summary>
    /// The next record or problem; null = the whole file was read and everything agrees. <see cref="MotorException"/> = the engine stopped, or what it sent
    /// cannot be used: what was given before stays valid, the rest of the log was not read.
    /// </summary>
    MotorFrame? Read();
}

/// <summary>
/// Starts LogAnalyzer.Motor.exe for one log and reads its output. The log may come from a compromised station, so the engine that decodes it gets nothing
/// it could misuse: a token without privileges, with every group of rights deny-only and low integrity; an environment with only what Windows asks for; only the three standard
/// handles (the log, opened here, is its standard input); no dynamic code (<see cref="Mitigations"/>), no child process, no win32k calls, only DLLs signed by Microsoft from System32;
/// a job that ends with this object, with one process and 512 MB. A step that fails means that the engine is not started: it never runs with less.
/// The file is started only from its full path, with the fingerprint compiled into the application, kept open against writing until the process runs.
///
/// On top of that it runs in an AppContainer without capabilities: Windows then gives it no network and only the files that every application of the Store
/// may read (System32, Program Files), so not those of the user. A station can refuse that, for example for a copy of the application in a folder that such a
/// program may not read. Whether it works here is found out once, before any log is given to it, so no log can choose; without it everything above stays, and
/// <see cref="Protection"/> says which of the two it is.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class MotorProcess : IMotorReading
{
    public const ulong MemoryLimit = 512UL * 1024 * 1024;

    /// <summary>An engine that does not send a whole frame for this long is stopped. Counted only while the application waits for it.</summary>
    public static readonly TimeSpan Silence = TimeSpan.FromSeconds(60);

    private const int OutputPipeBytes = 1024 * 1024, ErrorPipeBytes = 4096, MaxErrorText = 300, ReadBuffer = 64 * 1024, MaxAnswer = 4096;
    private const uint ExitWaitMs = 10_000, NotALog = 3;

    /// <summary>While the three handles can be inherited no other engine is started, so that none gets the pipe of another.</summary>
    private static readonly Lock StartGate = new();

    /// <summary>For each engine file of this run: null = it runs isolated, otherwise why not.</summary>
    private static readonly ConcurrentDictionary<string, Lazy<string?>> NotIsolated = new(StringComparer.Ordinal);

    private readonly SafeFileHandle _input, _compared;
    private readonly SafeFileHandle _errors;
    private readonly SafeFileHandle _job;
    private readonly SafeProcessHandle _process;
    private readonly MotorPipe _output;
    private readonly MotorStream _stream;
    private bool _finished;

    /// <summary>Starts the engine of this build on a log.</summary>
    public static MotorProcess Start(string logPath, CancellationToken ct) =>
        Start(MotorIdentity.InstalledPath, MotorIdentity.Sha256 ?? throw new MotorException(MotorIdentity.MissingFromBuild), logPath, Silence, ct);

    /// <summary>For the Windows tests: another file, fingerprint and patience.</summary>
    internal static MotorProcess Start(string exe, string sha256, string logPath, TimeSpan silence, CancellationToken ct) => new(exe, sha256, "evtx", logPath, null, silence, ct);

    internal SafeProcessHandle Process => _process;
    internal SafeFileHandle Job => _job;

    /// <summary>Null = the engine is isolated; otherwise why it only has reduced rights.</summary>
    internal string? WhyNotIsolated { get; }

    /// <summary>What Windows was asked to keep from this engine, for the report of the self-test.</summary>
    public string Protection => WhyNotIsolated is null ? "izolat, fără rețea și fără fișierele utilizatorului" : $"cu drepturi reduse; izolarea nu este posibilă aici: {WhyNotIsolated}";

    /// <summary>
    /// Tried once in a run for an engine file, with nothing from a log: the engine is started isolated on its own file, reads it and says that it is no log
    /// (code 3). A code of anything else, or no start, means that this station does not let it run so.
    /// </summary>
    private static string? Isolation(string exe, string sha256) => NotIsolated.GetOrAdd($"{sha256}|{exe}", _ => new Lazy<string?>(() =>
    {
        try
        {
            uint exit = Ask(exe, sha256, "evtx", isolated: true).Exit;
            return exit == NotALog ? null : $"motorul s-a închis cu codul {Code(exit)}";
        }
        catch (MotorException ex) { return ex.Message; }
    })).Value;

    /// <summary>Runs a program to its end exactly as the engine is run, without a log: its code and the beginning of what it wrote. Also for the Windows tests.</summary>
    internal static (uint Exit, string Output) Ask(string exe, string sha256, string arguments, bool isolated)
    {
        using var program = new MotorProcess(exe, sha256, arguments, null, isolated, TimeSpan.FromMilliseconds(ExitWaitMs), default);
        var said = new byte[MaxAnswer];
        int length = 0;
        while (length < said.Length && program._output.Read(said.AsSpan(length)) is > 0 and var n) length += n;
        return (program.ExitCode(ExitWaitMs) ?? throw new MotorException("nu s-a închis"), System.Text.Encoding.UTF8.GetString(said, 0, length));
    }

    /// <param name="logPath">Null = no log: the program gets its own file as standard input.</param>
    /// <param name="isolated">Null = as this station allows it.</param>
    private MotorProcess(string exe, string sha256, string arguments, string? logPath, bool? isolated, TimeSpan silence, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var open = new Stack<IDisposable>();                       // closed in reverse order when a step fails
        T Own<T>(T resource) where T : IDisposable { open.Push(resource); return resource; }
        try
        {
            using var image = MotorIdentity.OpenVerified(exe, sha256);
            WhyNotIsolated = isolated switch { true => null, false => "nu a fost cerută", null => Isolation(exe, sha256) };
            _input = Own(OpenLog(logPath ?? exe));
            long length = RandomAccess.GetLength(_input);
            using var token = RestrictedToken();
            _job = Own(NewJob());
            Pipe(OutputPipeBytes, out var output, out var outputWrite);
            Own(output);
            using var outputEnd = outputWrite;
            Pipe(ErrorPipeBytes, out _errors, out var errorWrite);
            Own(_errors);
            using var errorEnd = errorWrite;
            _process = Own(StartInJob(new Program(exe, arguments, WhyNotIsolated is null), token, _job, _input, outputWrite, errorWrite));
            _output = Own(new MotorPipe(output, _process, silence, ct));
            _compared = Own(OpenLog(logPath ?? exe));
            _stream = new MotorStream(new BufferedStream(_output, ReadBuffer), length, _compared);
        }
        catch (Exception ex)
        {
            while (open.TryPop(out var resource)) resource.Dispose();
            if (ex is MotorException or OperationCanceledException or OutOfMemoryException) throw;
            // any other error of these steps means the same: the engine does not run, and the caller goes on with the Windows reader
            throw new MotorException($"nu a putut fi pregătit ({LogAnalyzer.Dfir.Language.ErrorText.Of(ex).TrimEnd('.')})", ex);
        }
    }

    public MotorFrame? Read()
    {
        if (_finished) return null;
        _output.WaitAgain();
        MotorFrame? frame;
        try { frame = _stream.Read(); }
        catch (MotorProtocolException ex) when (ExitCode(2_000) is { } code && Meaning(code) is { } why) { throw new MotorException($"{ex.Message}: {why}", ex); }
        if (frame is not null) return frame;
        if (ExitCode(ExitWaitMs) is not { } exit) throw new MotorException("nu s-a închis după cadrul final");
        if (exit != (_stream.Problems == 0 ? 0u : 2u)) throw new MotorProtocolException($"codul de ieșire {Code(exit)} nu se potrivește cu ce a trimis");
        _finished = true;
        return null;
    }

    /// <summary>
    /// What the engine wrote on its error output, at most <see cref="MaxErrorText"/> printable ASCII characters. The engine may have been taken over by the
    /// log it reads: this text is for a technician, it is never put in a report.
    /// </summary>
    public string ErrorText()
    {
        var buffer = new byte[MaxErrorText];
        if (!MotorNative.PeekNamedPipe(_errors, IntPtr.Zero, 0, IntPtr.Zero, out uint available, IntPtr.Zero) || available == 0) return "";
        if (!MotorNative.ReadFile(_errors, ref buffer[0], (int)Math.Min(available, MaxErrorText), out int read, IntPtr.Zero)) return "";
        return new string([.. buffer.Take(read).Where(b => b is >= 0x20 and <= 0x7E).Select(b => (char)b)]);
    }

    /// <summary>Stops the engine if it still runs, and returns only after it ended.</summary>
    public void Dispose()
    {
        if (_job.IsClosed) return;
        MotorNative.TerminateJobObject(_job, 1);                   // closing the job would do the same, but without waiting for the end
        MotorNative.WaitForSingleObject(_process, ExitWaitMs);
        _output.Dispose();
        _errors.Dispose();
        _process.Dispose();
        _job.Dispose();
        _input.Dispose();
        _compared.Dispose();
    }

    private uint? ExitCode(uint waitMs) =>
        MotorNative.WaitForSingleObject(_process, waitMs) == MotorNative.WaitObject0 && MotorNative.GetExitCodeProcess(_process, out uint code) ? code : null;

    private static string Code(uint exit) => exit <= 255 ? exit.ToString(System.Globalization.CultureInfo.InvariantCulture) : $"0x{exit:X8}";

    private static string? Meaning(uint exit) => exit switch
    {
        0 or 2 => null,
        NotALog => "nu recunoaște fișierul ca jurnal EVTX",
        64 => "a refuzat modul în care a fost pornit (cod 64)",
        70 => "a avut o eroare internă (cod 70)",
        _ => $"s-a închis cu codul {Code(exit)}",
    };

    // ---- the start ----

    private readonly record struct Program(string Exe, string Arguments, bool Isolated);

    private static void Check(bool ok, string step)
    {
        if (ok) return;
        int error = Marshal.GetLastPInvokeError();
        throw new MotorException($"{step} (eroare Windows {error})");
    }

    /// <summary>The log as the application opens it today; a file that cannot be opened is the same problem for the Windows reader, which then says it.</summary>
    private static SafeFileHandle OpenLog(string path)
    {
        try { return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { throw new MotorException("jurnalul nu a putut fi deschis", ex); }
    }

    private static void Pipe(int bytes, out SafeFileHandle read, out SafeFileHandle write) =>
        Check(MotorNative.CreatePipe(out read, out write, IntPtr.Zero, bytes), "canalul către motor nu a putut fi creat");

    /// <summary>
    /// The groups every ordinary account has; they give access to the DLLs of System32 and nothing more. Every other group of the own token (Administrators,
    /// the other groups of Windows with rights, the groups of the domain) becomes deny-only.
    /// </summary>
    internal static bool IsOrdinaryGroup(string sid) =>
        sid is "S-1-1-0" or "S-1-2-0" or "S-1-2-1" or "S-1-5-2" or "S-1-5-3" or "S-1-5-4" or "S-1-5-6" or "S-1-5-11" or "S-1-5-14" or "S-1-5-15" or "S-1-5-32-545"
        || sid.StartsWith("S-1-5-5-", StringComparison.Ordinal);                // the logon session

    private const string RightsStep = "drepturile motorului nu au putut fi restrânse";

    /// <summary>Every group of a token, also one that is switched off there: WindowsIdentity leaves those out, and a program can switch the groups of its own token on.</summary>
    internal static List<(SecurityIdentifier Sid, uint Attributes)> Groups(SafeAccessTokenHandle token)
    {
        MotorNative.GetTokenInformation(token, MotorNative.TokenGroups, IntPtr.Zero, 0, out int size);      // only asks how large the answer is
        Check(size > 0, RightsStep);
        using var memory = new NativeMemory();
        var groups = memory.Take(size);                            // TOKEN_GROUPS: a count, then the entries
        Check(MotorNative.GetTokenInformation(token, MotorNative.TokenGroups, groups, size, out _), RightsStep);
        return [.. Enumerable.Range(0, Marshal.ReadInt32(groups)).Select(i => Marshal.PtrToStructure<MotorNative.SidAndAttributes>(groups + IntPtr.Size + i * Marshal.SizeOf<MotorNative.SidAndAttributes>()))
            .Select(g => (new SecurityIdentifier(g.Sid), g.Attributes))];
    }

    /// <summary>The own token without privileges, with only the ordinary groups, at low integrity.</summary>
    private static SafeAccessTokenHandle RestrictedToken()
    {
        const string step = RightsStep;
        Check(MotorNative.OpenProcessToken(MotorNative.GetCurrentProcess(), MotorNative.TokenQuery | MotorNative.TokenDuplicate | MotorNative.TokenAssignPrimary | MotorNative.TokenAdjustDefault,
                                           out var own), step);
        using var _ = own;
        using var me = new WindowsIdentity(own.DangerousGetHandle());
        var user = me.User ?? throw new MotorException(step);
        var denied = Groups(own).Where(g => (g.Attributes & MotorNative.GroupIntegrity) == 0 && !IsOrdinaryGroup(g.Sid.Value)).Select(g => g.Sid).ToList();
        SafeAccessTokenHandle? token = null;
        using var memory = new NativeMemory();
        try
        {
            int entry = Marshal.SizeOf<MotorNative.SidAndAttributes>();
            var sids = memory.Take(Math.Max(1, denied.Count) * entry);
            for (int i = 0; i < denied.Count; i++)
                Marshal.StructureToPtr(new MotorNative.SidAndAttributes { Sid = memory.Copy(Bytes(denied[i])) }, sids + i * entry, false);
            Check(MotorNative.CreateRestrictedToken(own, MotorNative.DisableMaxPrivilege, denied.Count, sids, 0, IntPtr.Zero, 0, IntPtr.Zero, out token), step);

            // Objects the engine creates: the account, SYSTEM and the administrators (the default of an elevated token would leave out the engine itself).
            var acl = new RawAcl(GenericAcl.AclRevision, 3);
            foreach (var who in new[] { user, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null) })
                acl.InsertAce(acl.Count, new CommonAce(AceFlags.None, AceQualifier.AccessAllowed, (int)MotorNative.GenericAll, who, false, null));
            var aclBytes = new byte[acl.BinaryLength];
            acl.GetBinaryForm(aclBytes, 0);
            var defaultDacl = memory.Take(IntPtr.Size);
            Marshal.WriteIntPtr(defaultDacl, memory.Copy(aclBytes));
            Check(MotorNative.SetTokenInformation(token, MotorNative.TokenDefaultDacl, defaultDacl, IntPtr.Size), step);

            var low = Bytes(new SecurityIdentifier(WellKnownSidType.WinLowLabelSid, null));
            var label = memory.Take(entry);
            Marshal.StructureToPtr(new MotorNative.SidAndAttributes { Sid = memory.Copy(low), Attributes = MotorNative.GroupIntegrity }, label, false);
            Check(MotorNative.SetTokenInformation(token, MotorNative.TokenIntegrityLevel, label, entry + low.Length), step);
            return token;
        }
        catch { token?.Dispose(); throw; }
    }

    private static byte[] Bytes(SecurityIdentifier sid)
    {
        var b = new byte[sid.BinaryLength];
        sid.GetBinaryForm(b, 0);
        return b;
    }

    /// <summary>A job that ends its process when it is closed: one process, 512 MB, no access to the desktop, no way out of the job.</summary>
    private static SafeFileHandle NewJob()
    {
        const string step = "limitele motorului nu au putut fi puse";
        var job = MotorNative.CreateJobObjectW(IntPtr.Zero, null);
        try
        {
            Check(!job.IsInvalid, step);
            var limits = new MotorNative.ExtendedLimits
            {
                LimitFlags = MotorNative.LimitKillOnJobClose | MotorNative.LimitActiveProcess | MotorNative.LimitProcessMemory | MotorNative.LimitJobMemory | MotorNative.LimitDieOnUnhandledException,
                ActiveProcessLimit = 1, ProcessMemoryLimit = (nuint)MemoryLimit, JobMemoryLimit = (nuint)MemoryLimit,
            };
            Check(MotorNative.SetInformationJobObject(job, MotorNative.JobExtendedLimitInformation, ref limits, Marshal.SizeOf<MotorNative.ExtendedLimits>()), step);
            uint ui = MotorNative.UiLimitAll;
            Check(MotorNative.SetInformationJobObject(job, MotorNative.JobBasicUiRestrictions, ref ui, sizeof(uint)), step);
            return job;
        }
        catch { job.Dispose(); throw; }
    }

    /// <summary>
    /// Creates the engine suspended and already inside the job (PROC_THREAD_ATTRIBUTE_JOB_LIST), makes sure that it is there, and only then lets it run.
    /// A job with desktop limits cannot be nested, so when the application itself runs inside a job, the engine is created outside that one, if it allows it.
    /// </summary>
    private static SafeProcessHandle StartInJob(Program program, SafeAccessTokenHandle token, SafeFileHandle job, SafeFileHandle input, SafeFileHandle output, SafeFileHandle error)
    {
        SafeProcessHandle? process = null;
        lock (StartGate)
        {
            SafeFileHandle[] standard = [input, output, error];
            try
            {
                foreach (var h in standard)
                    Check(MotorNative.SetHandleInformation(h, MotorNative.HandleFlagInherit, MotorNative.HandleFlagInherit), "canalele motorului nu au putut fi pregătite");
                SafeFileHandle thread;
                try { process = Create(program, token, job, standard, 0, out thread); }
                catch (MotorException first) when (MotorNative.IsProcessInJob(MotorNative.GetCurrentProcess(), IntPtr.Zero, out bool nested) && nested)
                {
                    try { process = Create(program, token, job, standard, MotorNative.CreateBreakawayFromJob, out thread); }
                    catch (MotorException second) { throw new MotorException($"{first.Message}; aplicația rulează într-un job Windows", second); }
                }
                using (thread)
                {
                    Check(MotorNative.IsProcessInJob(process.DangerousGetHandle(), job.DangerousGetHandle(), out bool inside), "limitele motorului nu au putut fi verificate");
                    if (!inside) throw new MotorException("limitele motorului nu au fost puse");
                    Check(MotorNative.ResumeThread(thread) != uint.MaxValue, "motorul nu a putut fi lăsat să ruleze");
                }
                return process;
            }
            catch
            {
                MotorNative.TerminateJobObject(job, 1);            // a process that was created and must not run
                process?.Dispose();
                throw;
            }
            finally { foreach (var h in standard) MotorNative.SetHandleInformation(h, MotorNative.HandleFlagInherit, 0); }
        }
    }

    private const string IsolationStep = "izolarea motorului nu a putut fi pregătită", ContainerName = "LogAnalyzer.Motor";
    private static bool _forgetContainerAtExit;

    /// <summary>The AppContainer of the engine: an identity that Windows computes from the name.</summary>
    private static SecurityIdentifier Container()
    {
        int result = MotorNative.DeriveAppContainerSidFromAppContainerName(ContainerName, out var sid);
        if (result != 0 || sid == IntPtr.Zero) throw new MotorException($"{IsolationStep} (eroare Windows 0x{result:X8})");
        try { return new SecurityIdentifier(sid); }
        finally { MotorNative.FreeSid(sid); }
    }

    /// <summary>
    /// Windows starts a program in an AppContainer only while the container is registered for the account of the application: a registry entry and an empty folder
    /// under %LOCALAPPDATA%\Packages. It is registered only when a start finds that it is missing (registering it again can disturb the start of another copy of the
    /// application) and it is removed when the application ends, so nothing stays on the station.
    /// </summary>
    private static void RegisterContainer()
    {
        int result = MotorNative.CreateAppContainerProfile(ContainerName, ContainerName, "Motorul de citire a jurnalelor din LogAnalyzer", IntPtr.Zero, 0, out var sid);
        if (sid != IntPtr.Zero) MotorNative.FreeSid(sid);
        if (result != 0 && result != MotorNative.AlreadyExists) throw new MotorException($"{IsolationStep} (eroare Windows 0x{result:X8})");
    }

    /// <summary>The answer of <see cref="ForgetContainer"/> when it removed nothing, because the folder of the container leads elsewhere.</summary>
    internal const int ContainerLeftInPlace = -1;

    private static string ContainerFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", ContainerName);

    /// <summary>
    /// Removes the registration and its folder; 0 = there is none any more. Another copy of the application that still runs registers it again when it needs it.
    /// The folder is in the profile of the person, where programs without administrator rights write too, and so does the engine, while the application removes it with administrator rights.
    /// Windows does not say what its removal does with a link found there: then nothing is removed and the registration stays. A link put there after this look is not seen.
    /// </summary>
    internal static int ForgetContainer() => LeadsElsewhere(ContainerFolder) ? ContainerLeftInPlace : MotorNative.DeleteAppContainerProfile(ContainerName);

    /// <summary>Whether this folder, the one that holds it, or anything in it is a link to another place. Links are seen and not followed; what cannot be looked at counts as one.</summary>
    internal static bool LeadsElsewhere(string folder)
    {
        static bool IsLink(FileAttributes a) => a.HasFlag(FileAttributes.ReparsePoint);
        try
        {
            if (IsLink(File.GetAttributes(Path.GetDirectoryName(folder)!)) || IsLink(File.GetAttributes(folder))) return true;
            var all = new EnumerationOptions { AttributesToSkip = 0, IgnoreInaccessible = false };
            var open = new Stack<DirectoryInfo>([new DirectoryInfo(folder)]);
            while (open.TryPop(out var at))
                foreach (var entry in at.EnumerateFileSystemInfos("*", all))
                {
                    if (IsLink(entry.Attributes)) return true;
                    if (entry is DirectoryInfo inner) open.Push(inner);
                }
            return false;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { return false; }          // no folder: only the registration is left to remove
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return true; }
    }

    /// <summary>
    /// The protections Windows is asked for. On a computer whose processor is not x64 (Windows 11 on ARM) Windows translates this x64 program while it runs, and that is dynamic code: with it
    /// forbidden the engine ends before its first instruction (0xC0000604, first run there on 2026-12-23). Only that one is left out, and only there.
    /// </summary>
    internal static ulong Mitigations(Architecture processor) =>
        MotorNative.StrictHandleChecks | MotorNative.Win32kSystemCallDisable | MotorNative.ExtensionPointDisable | MotorNative.BlockNonMicrosoftBinaries
        | MotorNative.ImageLoadNoRemote | MotorNative.ImageLoadNoLowLabel | MotorNative.ImageLoadPreferSystem32
        | (processor == Architecture.X64 ? MotorNative.ProhibitDynamicCode : 0);

    private static SafeProcessHandle Create(Program program, SafeAccessTokenHandle token, SafeFileHandle job, SafeFileHandle[] standard, uint extraFlags, out SafeFileHandle thread)
    {
        int attributes = program.Isolated ? 5 : 4;
        const string step = IsolationStep;
        using var memory = new NativeMemory();
        nint size = 0;
        MotorNative.InitializeProcThreadAttributeList(IntPtr.Zero, attributes, 0, ref size);      // only asks how large the list is
        Check(size > 0, step);
        var list = memory.Take((int)size);
        Check(MotorNative.InitializeProcThreadAttributeList(list, attributes, 0, ref size), step);
        try
        {
            var handles = memory.Take(3 * IntPtr.Size);
            for (int i = 0; i < 3; i++) Marshal.WriteIntPtr(handles, i * IntPtr.Size, standard[i].DangerousGetHandle());
            Check(MotorNative.UpdateProcThreadAttribute(list, 0, MotorNative.AttributeHandleList, handles, 3 * IntPtr.Size, IntPtr.Zero, IntPtr.Zero), step);
            var jobs = memory.Take(IntPtr.Size);
            Marshal.WriteIntPtr(jobs, job.DangerousGetHandle());
            Check(MotorNative.UpdateProcThreadAttribute(list, 0, MotorNative.AttributeJobList, jobs, IntPtr.Size, IntPtr.Zero, IntPtr.Zero), step);
            var policy = memory.Take(sizeof(ulong));
            Marshal.WriteInt64(policy, unchecked((long)Mitigations(RuntimeInformation.OSArchitecture)));
            Check(MotorNative.UpdateProcThreadAttribute(list, 0, MotorNative.AttributeMitigationPolicy, policy, sizeof(ulong), IntPtr.Zero, IntPtr.Zero), step);
            var children = memory.Take(sizeof(uint));
            Marshal.WriteInt32(children, (int)MotorNative.ChildProcessRestricted);
            Check(MotorNative.UpdateProcThreadAttribute(list, 0, MotorNative.AttributeChildProcessPolicy, children, sizeof(uint), IntPtr.Zero, IntPtr.Zero), step);
            if (program.Isolated)
            {
                int bytes = Marshal.SizeOf<MotorNative.SecurityCapabilities>();
                var container = memory.Take(bytes);
                Marshal.StructureToPtr(new MotorNative.SecurityCapabilities { AppContainerSid = memory.Copy(Bytes(Container())) }, container, false);      // no capability at all
                Check(MotorNative.UpdateProcThreadAttribute(list, 0, MotorNative.AttributeSecurityCapabilities, container, bytes, IntPtr.Zero, IntPtr.Zero), step);
            }

            var startup = new MotorNative.StartupInfoEx
            {
                Size = Marshal.SizeOf<MotorNative.StartupInfoEx>(), Flags = MotorNative.StartfUseStdHandles, AttributeList = list,
                StdInput = standard[0].DangerousGetHandle(), StdOutput = standard[1].DangerousGetHandle(), StdError = standard[2].DangerousGetHandle(),
            };
            var system = Environment.SystemDirectory;
            // Windows itself needs SystemRoot, and LOCALAPPDATA for an AppContainer, where it finds the folder of the container. The engine reads no variable, and nothing
            // else of the application's environment reaches it. The block is in the order of the names and ends with an empty string.
            var root = Path.GetDirectoryName(system);
            var environment = memory.Own(Marshal.StringToHGlobalUni((program.Isolated ? $"LOCALAPPDATA={Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)}\0" : "")
                                                                    + $"SystemRoot={root}\0"));
            // Without a console at all (CREATE_NO_WINDOW alone starts a conhost.exe, a second process, which the job and the child process policy refuse).
            uint flags = MotorNative.CreateSuspended | MotorNative.CreateNoWindow | MotorNative.DetachedProcess | MotorNative.CreateUnicodeEnvironment
                       | MotorNative.ExtendedStartupInfoPresent | MotorNative.BelowNormalPriorityClass | extraFlags;
            MotorNative.ProcessInformation created = default;
            int Start() => MotorNative.CreateProcessAsUserW(token, program.Exe, $"\"{program.Exe}\" {program.Arguments}\0".ToCharArray(), IntPtr.Zero, IntPtr.Zero, true, flags, environment, system, ref startup, out created)
                ? 0 : Marshal.GetLastPInvokeError();
            int error = Start();
            if (program.Isolated)
            {
                if (error == MotorNative.ErrorFileNotFound)        // the program is there, it is held open: what Windows does not find is the container
                {
                    RegisterContainer();
                    error = Start();
                }
                if (!_forgetContainerAtExit)
                {
                    _forgetContainerAtExit = true;
                    AppDomain.CurrentDomain.ProcessExit += (_, _) => ForgetContainer();
                }
            }
            if (error != 0) throw new MotorException(Refusal(error));
            thread = new SafeFileHandle(created.Thread, ownsHandle: true);
            return new SafeProcessHandle(created.Process, ownsHandle: true);
        }
        finally { MotorNative.DeleteProcThreadAttributeList(list); }
    }

    private static string Refusal(int error) => error switch
    {
        MotorNative.ErrorAccessDisabledByPolicy or MotorNative.ErrorSystemIntegrityPolicyViolation => $"o politică a stației nu permite pornirea lui (eroare Windows {error})",
        MotorNative.ErrorVirusInfected => $"programul antivirus al stației i-a oprit pornirea (eroare Windows {error})",
        _ => $"Windows a refuzat pornirea lui (eroare Windows {error})",
    };

    /// <summary>Unmanaged memory freed together.</summary>
    private sealed class NativeMemory : IDisposable
    {
        private readonly List<IntPtr> _blocks = [];
        public IntPtr Own(IntPtr block) { _blocks.Add(block); return block; }
        public IntPtr Take(int bytes) => Own(Marshal.AllocHGlobal(bytes));
        public IntPtr Copy(byte[] bytes)
        {
            var block = Take(bytes.Length);
            Marshal.Copy(bytes, 0, block, bytes.Length);
            return block;
        }
        public void Dispose() { foreach (var b in _blocks) Marshal.FreeHGlobal(b); _blocks.Clear(); }
    }

    /// <summary>
    /// The output of the engine. A read never blocks inside Windows: it looks whether something came, and otherwise whether the engine ended, whether the
    /// person stopped the reading and how long nothing came. So it ends also when another program holds the write end of the pipe by accident.
    /// </summary>
    private sealed class MotorPipe(SafeFileHandle pipe, SafeProcessHandle process, TimeSpan silence, CancellationToken ct) : Stream
    {
        private bool _ended;
        private long _waiting = Stopwatch.GetTimestamp();

        /// <summary>The next frame has its own time. Inside a frame the time goes on, so a byte sent now and then does not keep the reading alive.</summary>
        public void WaitAgain() => _waiting = Stopwatch.GetTimestamp();

        public override int Read(Span<byte> buffer)
        {
            if (buffer.IsEmpty) return 0;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (!MotorNative.PeekNamedPipe(pipe, IntPtr.Zero, 0, IntPtr.Zero, out uint available, IntPtr.Zero))
                {
                    if (Marshal.GetLastPInvokeError() == MotorNative.ErrorBrokenPipe) return 0;           // closed and empty
                    Check(false, "canalul motorului nu mai poate fi citit");
                }
                if (available > 0)
                {
                    Check(MotorNative.ReadFile(pipe, ref MemoryMarshal.GetReference(buffer), (int)Math.Min(buffer.Length, available), out int read, IntPtr.Zero), "canalul motorului nu mai poate fi citit");
                    return read;
                }
                if (_ended) return 0;
                if (Stopwatch.GetElapsedTime(_waiting) > silence) throw new MotorException($"nu a mai trimis nimic întreg timp de {Language.RoText.Count((long)silence.TotalSeconds, "secundă", "secunde")}");
                uint state = MotorNative.WaitForSingleObject(process, 1);
                Check(state != MotorNative.WaitFailed, "starea motorului nu poate fi citită");
                _ended = state == MotorNative.WaitObject0;                                              // one more look: what was written before the end
            }
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        protected override void Dispose(bool disposing) { if (disposing) pipe.Dispose(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
