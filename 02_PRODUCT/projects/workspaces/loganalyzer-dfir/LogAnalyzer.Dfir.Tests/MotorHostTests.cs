using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LogAnalyzer.Dfir.Motor;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>What of the host can be proven on any system: which file is accepted as the engine, and the layouts given to Windows. The rest is in MotorWindowsTests.</summary>
public sealed class MotorHostTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("motor").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private (string Path, string Sha) Engine()
    {
        var path = Path.Combine(_dir, MotorIdentity.FileName);
        var bytes = Enumerable.Range(0, 5000).Select(i => (byte)(i * 7)).ToArray();
        File.WriteAllBytes(path, bytes);
        return (path, Convert.ToHexString(SHA256.HashData(bytes)));
    }

    /// <summary>Windows 11 on ARM translates this program while it runs, which is dynamic code (first run there: 0xC0000604). Nothing else is given up, and nothing on x64.</summary>
    [Fact]
    public void Only_dynamic_code_is_allowed_and_only_where_Windows_translates_the_engine()
    {
        ulong x64 = MotorProcess.Mitigations(Architecture.X64);
        Assert.Equal(MotorNative.StrictHandleChecks | MotorNative.Win32kSystemCallDisable | MotorNative.ExtensionPointDisable | MotorNative.ProhibitDynamicCode | MotorNative.BlockNonMicrosoftBinaries
            | MotorNative.ImageLoadNoRemote | MotorNative.ImageLoadNoLowLabel | MotorNative.ImageLoadPreferSystem32, x64);
        Assert.Equal(x64 & ~MotorNative.ProhibitDynamicCode, MotorProcess.Mitigations(Architecture.Arm64));
    }

    [Fact]
    public void Only_the_file_with_the_compiled_fingerprint_is_the_engine()
    {
        var (path, sha) = Engine();
        using (var ok = MotorIdentity.OpenVerified(path, sha.ToLowerInvariant())) Assert.Equal(5000, ok.Length);

        var changed = File.ReadAllBytes(path);
        changed[4321] ^= 1;
        File.WriteAllBytes(path, changed);
        Assert.Contains("amprenta SHA-256 diferă", Assert.Throws<MotorException>(() => MotorIdentity.OpenVerified(path, sha)).Message);
        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }      // a refused file is not kept open
    }

    [Fact]
    public void A_missing_file_a_partial_path_and_a_broken_compiled_value_are_refusals_with_a_reason()
    {
        var (path, sha) = Engine();
        Assert.Contains("lipsește", Assert.Throws<MotorException>(() => MotorIdentity.OpenVerified(path + ".x", sha)).Message);
        Assert.Contains("lipsește", Assert.Throws<MotorException>(() => MotorIdentity.OpenVerified(Path.Combine(_dir, "no", "x.exe"), sha)).Message);
        Assert.Contains("completă", Assert.Throws<MotorException>(() => MotorIdentity.OpenVerified(MotorIdentity.FileName, sha)).Message);
        // an unusable compiled value refuses the file; it is not read as „this build has no engine”
        Assert.Equal("not a hash", MotorIdentity.Fingerprint(" not a hash "));
        Assert.Throws<MotorException>(() => MotorIdentity.OpenVerified(path, "not a hash"));
        Assert.Null(MotorIdentity.Fingerprint(null));
        Assert.Null(MotorIdentity.Fingerprint(" "));
    }

    [Fact]
    public void A_build_without_the_engine_says_so_and_starts_nothing()
    {
        if (MotorIdentity.Sha256 is not null) return;                                               // a build made with LaMotorPath
        Assert.Equal(MotorIdentity.MissingFromBuild, Assert.Throws<MotorException>(() => MotorProcess.Start(Path.Combine(_dir, "x.evtx"), default)).Message);
    }

    /// <summary>The sizes documented for x64: a wrong layout would be refused by Windows, or worse, read as other limits.</summary>
    [Fact]
    public void The_structures_have_the_sizes_windows_expects()
    {
        Assert.Equal(8, IntPtr.Size);
        Assert.Equal(112, Marshal.SizeOf<MotorNative.StartupInfoEx>());                 // STARTUPINFOEXW
        Assert.Equal(80, (int)Marshal.OffsetOf<MotorNative.StartupInfoEx>(nameof(MotorNative.StartupInfoEx.StdInput)));
        Assert.Equal(104, (int)Marshal.OffsetOf<MotorNative.StartupInfoEx>(nameof(MotorNative.StartupInfoEx.AttributeList)));
        Assert.Equal(24, Marshal.SizeOf<MotorNative.ProcessInformation>());             // PROCESS_INFORMATION
        Assert.Equal(144, Marshal.SizeOf<MotorNative.ExtendedLimits>());                // JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        Assert.Equal(16, (int)Marshal.OffsetOf<MotorNative.ExtendedLimits>(nameof(MotorNative.ExtendedLimits.LimitFlags)));
        Assert.Equal(40, (int)Marshal.OffsetOf<MotorNative.ExtendedLimits>(nameof(MotorNative.ExtendedLimits.ActiveProcessLimit)));
        Assert.Equal(112, (int)Marshal.OffsetOf<MotorNative.ExtendedLimits>(nameof(MotorNative.ExtendedLimits.ProcessMemoryLimit)));
        Assert.Equal(16, Marshal.SizeOf<MotorNative.SidAndAttributes>());               // SID_AND_ATTRIBUTES
        Assert.Equal(24, Marshal.SizeOf<MotorNative.SecurityCapabilities>());           // SECURITY_CAPABILITIES
        Assert.Equal(8, (int)Marshal.OffsetOf<MotorNative.SecurityCapabilities>(nameof(MotorNative.SecurityCapabilities.Capabilities)));
        Assert.Equal(16, (int)Marshal.OffsetOf<MotorNative.SecurityCapabilities>(nameof(MotorNative.SecurityCapabilities.CapabilityCount)));
    }

    [Theory]
    [InlineData("S-1-5-32-544")]                     // Administrators
    [InlineData("S-1-5-32-551")]                     // Backup Operators
    [InlineData("S-1-5-32-547")]                     // Power Users
    [InlineData("S-1-5-32-5450")]
    [InlineData("S-1-5-114")]                        // local account that is an administrator
    [InlineData("S-1-5-21-1-2-3-512")]               // Domain Admins
    [InlineData("S-1-5-21-1-2-3-1105")]              // any group of the domain
    public void A_group_that_gives_rights_is_denied_to_the_engine(string sid) => Assert.False(MotorProcess.IsOrdinaryGroup(sid));

    [Theory]
    [InlineData("S-1-1-0")]                          // Everyone
    [InlineData("S-1-5-11")]                         // Authenticated Users
    [InlineData("S-1-5-32-545")]                     // Users
    [InlineData("S-1-5-5-0-123456")]                 // the logon session
    public void The_groups_every_account_has_stay_so_that_the_system_libraries_can_be_read(string sid) => Assert.True(MotorProcess.IsOrdinaryGroup(sid));
}
