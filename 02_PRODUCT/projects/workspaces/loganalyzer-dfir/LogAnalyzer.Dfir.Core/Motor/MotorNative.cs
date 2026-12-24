using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace LogAnalyzer.Dfir.Motor;

/// <summary>
/// The Windows functions with which the engine is started isolated, with reduced rights: names, values and layouts as documented for x64 (the sizes are
/// checked by MotorHostTests). Nothing is decided here; <see cref="MotorProcess"/> does.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class MotorNative
{
    // CreateProcessAsUserW
    public const uint CreateSuspended = 0x4, DetachedProcess = 0x8, CreateUnicodeEnvironment = 0x400, BelowNormalPriorityClass = 0x4000, ExtendedStartupInfoPresent = 0x80000,
                      CreateBreakawayFromJob = 0x0100_0000, CreateNoWindow = 0x0800_0000;
    public const int StartfUseStdHandles = 0x100;

    // PROC_THREAD_ATTRIBUTE_*: ProcThreadAttributeValue(number, thread: no, input: yes, additive: no)
    public const int AttributeHandleList = 0x0002_0002, AttributeMitigationPolicy = 0x0002_0007, AttributeSecurityCapabilities = 0x0002_0009, AttributeJobList = 0x0002_000D,
                     AttributeChildProcessPolicy = 0x0002_000E;
    public const uint ChildProcessRestricted = 0x1;

    // PROCESS_CREATION_MITIGATION_POLICY_*_ALWAYS_ON: 1 << 4n
    public const ulong StrictHandleChecks = 1UL << 24, Win32kSystemCallDisable = 1UL << 28, ExtensionPointDisable = 1UL << 32, ProhibitDynamicCode = 1UL << 36,
                       BlockNonMicrosoftBinaries = 1UL << 44, ImageLoadNoRemote = 1UL << 52, ImageLoadNoLowLabel = 1UL << 56, ImageLoadPreferSystem32 = 1UL << 60;

    // job
    public const int JobBasicUiRestrictions = 4, JobExtendedLimitInformation = 9;
    public const uint LimitActiveProcess = 0x8, LimitProcessMemory = 0x100, LimitJobMemory = 0x200, LimitDieOnUnhandledException = 0x400, LimitKillOnJobClose = 0x2000;
    public const uint UiLimitAll = 0xFF;                       // handles, clipboard (both ways), system parameters, display settings, global atoms, desktop, exit windows

    // token
    public const uint TokenAssignPrimary = 0x1, TokenDuplicate = 0x2, TokenQuery = 0x8, TokenAdjustDefault = 0x80;
    public const uint DisableMaxPrivilege = 0x1;
    public const int TokenGroups = 2, TokenDefaultDacl = 6, TokenIntegrityLevel = 25, TokenIsAppContainer = 29, TokenCapabilities = 30;
    public const uint GroupIntegrity = 0x20, GenericAll = 0x1000_0000;

    public const uint HandleFlagInherit = 0x1;
    public const uint WaitObject0 = 0, WaitFailed = 0xFFFF_FFFF;
    public const int ErrorFileNotFound = 2, ErrorBrokenPipe = 109, ErrorVirusInfected = 225, ErrorAccessDisabledByPolicy = 1260, ErrorSystemIntegrityPolicyViolation = 4551;
    public const int AlreadyExists = unchecked((int)0x8007_00B7);      // ERROR_ALREADY_EXISTS as an HRESULT

    /// <summary>STARTUPINFOEXW: STARTUPINFOW (104 bytes) and the attribute list.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct StartupInfoEx
    {
        public int Size;
        public IntPtr Reserved, Desktop, Title;
        public int X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        public short ShowWindow, Reserved2Size;
        public IntPtr Reserved2, StdInput, StdOutput, StdError;
        public IntPtr AttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ProcessInformation
    {
        public IntPtr Process, Thread;
        public int ProcessId, ThreadId;
    }

    /// <summary>JOBOBJECT_EXTENDED_LIMIT_INFORMATION: the basic limits (64 bytes), IO_COUNTERS (48) and the memory limits (32).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct ExtendedLimits
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public nuint MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public nuint Affinity;
        public uint PriorityClass, SchedulingClass;
        public ulong ReadOperations, WriteOperations, OtherOperations, ReadBytes, WriteBytes, OtherBytes;
        public nuint ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SidAndAttributes
    {
        public IntPtr Sid;
        public uint Attributes;
    }

    /// <summary>SECURITY_CAPABILITIES: the AppContainer of a new process and what it is allowed beyond nothing.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct SecurityCapabilities
    {
        public IntPtr AppContainerSid, Capabilities;
        public uint CapabilityCount, Reserved;
    }

    /// <summary>The identity that belongs to a name; nothing is registered and nothing is written. The answer is an HRESULT, the identity is freed with FreeSid.</summary>
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);

    /// <summary>Registers the container for the account of the application. The answer is an HRESULT, the identity is freed with FreeSid.</summary>
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int CreateAppContainerProfile(string name, string displayName, string description, IntPtr capabilities, int capabilityCount, out IntPtr sid);

    /// <summary>Removes the registration and its folder. The answer is an HRESULT.</summary>
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern int DeleteAppContainerProfile(string name);

    [DllImport("advapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr FreeSid(IntPtr sid);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern IntPtr GetCurrentProcess();

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool OpenProcessToken(IntPtr process, uint access, out SafeAccessTokenHandle token);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool CreateRestrictedToken(SafeAccessTokenHandle existing, uint flags, int disableCount, IntPtr sidsToDisable, int deleteCount, IntPtr privilegesToDelete,
        int restrictCount, IntPtr sidsToRestrict, out SafeAccessTokenHandle restricted);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool SetTokenInformation(SafeAccessTokenHandle token, int kind, IntPtr information, int length);

    [DllImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool GetTokenInformation(SafeAccessTokenHandle token, int kind, IntPtr information, int length, out int needed);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token, string application, [In, Out] char[] commandLine, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string directory, ref StartupInfoEx startup, out ProcessInformation created);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, nint attribute, IntPtr value, nint size, IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref ExtendedLimits limits, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool SetInformationJobObject(SafeFileHandle job, int kind, ref uint restrictions, int length);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, out ExtendedLimits limits, int length, IntPtr returnLength);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool QueryInformationJobObject(SafeFileHandle job, int kind, out uint restrictions, int length, IntPtr returnLength);

    /// <summary>A null job asks whether the process is in any job.</summary>
    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool IsProcessInJob(IntPtr process, IntPtr job, out bool result);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool TerminateJobObject(SafeFileHandle job, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint ResumeThread(SafeFileHandle thread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern uint WaitForSingleObject(SafeProcessHandle process, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool GetExitCodeProcess(SafeProcessHandle process, out uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, IntPtr attributes, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool SetHandleInformation(SafeFileHandle handle, uint mask, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool PeekNamedPipe(SafeFileHandle pipe, IntPtr buffer, int bufferSize, IntPtr bytesRead, out uint available, IntPtr left);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    public static extern bool ReadFile(SafeFileHandle file, ref byte buffer, int bytes, out int read, IntPtr overlapped);
}
