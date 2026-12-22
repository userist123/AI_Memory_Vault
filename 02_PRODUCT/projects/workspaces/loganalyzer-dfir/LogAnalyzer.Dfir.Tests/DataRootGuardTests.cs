using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Review R3 finding 2: the start-up check of the data folder, with the Windows part faked (owners and rights as data, links as real symbolic links).</summary>
public sealed class DataRootGuardTests : IDisposable
{
    private static readonly EntryFacts Planted = FakeDataRootSystem.Planted, Inherited = FakeDataRootSystem.Inherited, Readable = FakeDataRootSystem.Readable;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "la-root-" + Guid.NewGuid().ToString("N"));

    public DataRootGuardTests() => Directory.CreateDirectory(_root);
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private void Put(string relative, string text = "x")
    {
        var full = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private DataRootOutcome Run(FakeDataRootSystem s, bool answer = false, List<DataRootQuestion>? asked = null, bool elevated = true) =>
        DataRootGuard.Run(_root, s, elevated, q => { asked?.Add(q); return answer; });

    [Fact]
    public void A_missing_data_folder_is_created_only_when_elevated()
    {
        Directory.Delete(_root);
        var s = new FakeDataRootSystem(_root);
        Assert.True(Run(s, elevated: false).Continue);
        Assert.False(Directory.Exists(_root));
        Assert.True(Run(s).Continue);
        Assert.True(Directory.Exists(_root));
    }

    [Fact]
    public void A_new_station_gets_an_auth_folder_for_administrators_only_and_nothing_is_recorded()
    {
        Directory.Delete(_root);
        var s = new FakeDataRootSystem(_root);
        s.Own("auth", Readable);                                   // what a folder made by an ordinary call would get here
        var outcome = Run(s);
        Assert.True(Directory.Exists(Path.Combine(_root, "auth")));
        Assert.True(LogAnalyzer.Dfir.Auth.AuthStoreProtection.OnlyAdministrators(s.Of("auth").AllowAces));
        Assert.Empty(outcome.Audit);
        Assert.Equal("", outcome.Notice);
    }

    /// <summary>The application is started twice on a new station: each start finds the folders missing, the other one makes them first. Nothing went wrong, so nothing is said.</summary>
    [Fact]
    public void A_folder_that_another_start_makes_at_the_same_moment_is_not_a_failed_check()
    {
        Directory.Delete(_root);
        var s = new FakeDataRootSystem(_root);
        s.Before = (_, what) => Directory.CreateDirectory(what["folder nou ".Length..]);
        var outcome = Run(s);
        Assert.True(outcome.Continue);
        Assert.Equal("", outcome.Notice);
        Assert.Empty(outcome.Audit);
        Assert.Equal(2, s.Changes);                                 // the data folder and auth
        Directory.Delete(_root, recursive: true);
        s.Own("", Planted);                                        // somebody else made it: it is judged like any other
        var asked = new List<DataRootQuestion>();
        Assert.False(Run(s, asked: asked).Continue);
        Assert.Equal("", Assert.Single(Assert.Single(asked).Decision.Foreign).Path);
    }

    [Fact]
    public void An_upgraded_station_is_tightened_once_without_a_question()
    {
        Put("profile/p.json"); Put("auth/accounts.json"); Put("device_monitor/device_monitor.json");
        var s = new FakeDataRootSystem(_root);
        s.Own("", Inherited); s.Own("profile", Inherited); s.Own("auth", Inherited); s.Own("device_monitor", Inherited);
        s.Own("auth/accounts.json", Readable);                     // finding 1: a standard user reads the password hash and can hold the file open
        s.Own("device_monitor/device_monitor.json", new EntryFacts(FakeDataRootSystem.Admins, [("S-1-5-11", 0x1301BF)]));
        var asked = new List<DataRootQuestion>();
        var first = Run(s, asked: asked);
        Assert.True(first.Continue);
        Assert.Empty(asked);
        Assert.Equal("", s.Applied[0].Path);                       // the data folder first
        Assert.Equal(["", "auth", "auth/accounts.json", "profile"], s.Applied.Select(c => c.Path).Order(StringComparer.Ordinal));      // the monitor keeps its own rule
        Assert.All(s.Applied, c => Assert.False(c.Inherit));
        var record = Assert.Single(first.Audit);
        Assert.Equal(DataRootGuard.RestrictedEvent, record.Event);
        Assert.Contains("profile", record.Detail);
        Assert.Contains("auth", record.Detail);
        Assert.Contains("folders_total=3; items=4", record.Detail);
        s.Applied.Clear();
        Run(s);
        Assert.Empty(s.Applied);
    }

    /// <summary>The accounts and the audit another account owns are refused at sign-in, with the owner named there: the start neither lists nor changes them.</summary>
    [Fact]
    public void What_another_account_owns_in_the_auth_folder_is_left_to_the_sign_in_check()
    {
        Put("auth/accounts.json"); Put("auth/trust/ca.cer"); Put("auth/auth_audit.jsonl");
        var s = new FakeDataRootSystem(_root);
        s.Own("auth/accounts.json", Planted); s.Own("auth/trust", Planted); s.Own("auth/trust/ca.cer", Readable); s.Own("auth/auth_audit.jsonl", Readable);
        var asked = new List<DataRootQuestion>();
        var outcome = Run(s, asked: asked);
        Assert.True(outcome.Continue);
        Assert.Equal("", outcome.Notice);
        Assert.Empty(asked);
        Assert.Equal("auth/auth_audit.jsonl", Assert.Single(s.Applied).Path);
    }

    [Fact]
    public void An_item_that_cannot_be_read_does_not_keep_the_other_folders_open_and_is_named()
    {
        Put("profile/p.json"); Put("tools/bad/x.json");
        var s = new FakeDataRootSystem(_root);
        s.Own("profile", Inherited);
        s.Unreadable = Path.Combine(_root, "tools", "bad");
        for (int start = 1; start <= 2; start++)
        {
            var outcome = Run(s);
            Assert.True(outcome.Continue);
            Assert.Equal("profile", Assert.Single(s.Applied).Path);                                   // restricted at the first start, although the check was not complete
            Assert.Contains("NU a fost verificată", outcome.Notice);
            Assert.Contains("tools/bad: acces refuzat", outcome.Notice);
            Assert.Contains("tools/bad: acces refuzat", Assert.Single(outcome.Audit, a => a.Event == DataRootGuard.NotVerifiedEvent).Detail);
        }
    }

    /// <summary>A planted name may be thousands of characters long: the reason after it must still be read, and how much was cut is said.</summary>
    [Fact]
    public void A_very_long_name_does_not_push_the_reason_out_of_the_notice_or_the_record()
    {
        var long_ = string.Join('/', Enumerable.Repeat(new string('a', 100), 5)) + "/x.json";
        Put(long_);
        var s = new FakeDataRootSystem(_root) { Unreadable = Path.GetFullPath(Path.Combine(_root, long_)) };
        var outcome = Run(s);
        var said = $"… ({long_.Length} caractere): acces refuzat";
        Assert.Contains(said, outcome.Notice);
        Assert.Contains(said, Assert.Single(outcome.Audit).Detail);
        Assert.DoesNotContain("x.json", outcome.Notice);
    }

    [Fact]
    public void One_folder_that_cannot_be_restricted_does_not_stop_the_others_and_is_named_with_the_reason()
    {
        Put("a/1"); Put("b/1"); Put("c/1");
        var s = new FakeDataRootSystem(_root);
        s.Own("a", Inherited); s.Own("b", Inherited); s.Own("c", Inherited);
        s.Before = (_, what) => { if (what == "drepturi b") throw new IOException("disc protejat"); };
        var outcome = Run(s);
        Assert.True(outcome.Continue);
        Assert.Equal(["a", "c"], s.Applied.Select(c => c.Path).Order());
        Assert.Contains("b: drepturile nu au putut fi restrânse (disc protejat)", outcome.Notice);
        Assert.Contains("items=2", outcome.Audit.Single(a => a.Event == DataRootGuard.RestrictedEvent).Detail);
        Assert.Contains("b: drepturile nu au putut fi restrânse (disc protejat)", outcome.Audit.Single(a => a.Event == DataRootGuard.NotVerifiedEvent).Detail);
    }

    [Fact]
    public void A_file_that_is_gone_before_it_is_read_is_not_a_failed_check()
    {
        Put("profile/p.json"); Put("profile/p.json.tmp");
        var s = new FakeDataRootSystem(_root) { Gone = Path.Combine(_root, "profile", "p.json.tmp") };
        var outcome = Run(s);
        Assert.True(outcome.Continue);
        Assert.Equal("", outcome.Notice);
    }

    [Fact]
    public void Thousands_of_planted_items_are_judged_without_a_noticeable_delay()
    {
        for (int i = 0; i < 3_000; i++) Directory.CreateDirectory(Path.Combine(_root, "tools", "d" + i));
        for (int i = 0; i < 3_000; i++) Put($"auth/f{i}/x");
        var s = new FakeDataRootSystem(_root);
        foreach (var d in Directory.EnumerateDirectories(_root, "*", SearchOption.AllDirectories)) if (Path.GetFileName(d) != "auth") s.Own(Path.GetRelativePath(_root, d), Planted);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var asked = new List<DataRootQuestion>();
        Run(s, asked: asked);
        Assert.Equal(3_001, Assert.Single(asked).Decision.Foreign.Count);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), clock.Elapsed.ToString());
    }

    [Fact]
    public void Planted_content_is_asked_about_and_closing_changes_nothing()
    {
        Put("officers/security_officers.json"); Put("profile/p.json");
        var s = new FakeDataRootSystem(_root);
        s.Own("officers/security_officers.json", Planted);
        var asked = new List<DataRootQuestion>();
        var outcome = Run(s, answer: false, asked);
        Assert.False(outcome.Continue);
        Assert.Empty(s.Applied);
        Assert.Equal(0, s.Changes);
        Assert.Equal("officers/security_officers.json", Assert.Single(Assert.Single(asked).Decision.Foreign).Path);
    }

    [Fact]
    public void Taking_over_restricts_the_root_first_and_records_the_hashes_without_account_names()
    {
        Put("tools/sub/tool.json", "abc"); Put("profile/p.json");
        var s = new FakeDataRootSystem(_root);
        s.Own("", Inherited); s.Own("tools", Planted); s.Own("tools/sub", Planted);
        var outcome = Run(s, answer: true);
        Assert.True(outcome.Continue);
        Assert.Equal("drepturi ", s.Log[0]);                       // the folder above first: nothing in it can be replaced any more
        Assert.Equal(["", "tools"], s.Applied.Select(c => c.Path));
        Assert.True(s.Applied[1].Inherit);
        var record = Assert.Single(outcome.Audit, a => a.Event == DataRootGuard.AcceptedEvent);
        Assert.Contains("files_total=1", record.Detail);
        Assert.Contains("tools/sub/tool.json=ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", record.Detail);
        Assert.DoesNotContain(FakeDataRootSystem.Guests, record.Detail);
    }

    [Fact]
    public void A_take_over_that_fails_is_asked_again_and_the_content_is_not_used()
    {
        Put("profile/p.json");
        var s = new FakeDataRootSystem(_root) { Before = (_, what) => { if (what.StartsWith("redenumire ", StringComparison.Ordinal)) throw new IOException("folosit de alt program"); } };
        s.Own("profile", Planted);
        var failures = new List<string>();
        var outcome = DataRootGuard.Run(_root, s, true, q => { failures.Add(q.Failure); return failures.Count < 2; });
        Assert.False(outcome.Continue);
        Assert.Equal(["", "folosit de alt program"], failures);
    }

    [Fact]
    public void A_link_is_never_taken_over_nor_entered_and_a_hard_link_counts_as_one()
    {
        var target = Directory.CreateTempSubdirectory("la-target-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(target, "system.dll"), "x");
            Directory.CreateSymbolicLink(Path.Combine(_root, "registers"), target);
            Put("profile/hard.json");
            var s = new FakeDataRootSystem(_root);
            s.Own("profile/hard.json", new EntryFacts(FakeDataRootSystem.Admins, [], HardLinks: 2));
            var asked = new List<DataRootQuestion>();
            var outcome = Run(s, answer: true, asked);
            Assert.False(outcome.Continue);
            Assert.False(asked[0].CanTakeOver);
            Assert.Equal(["profile/hard.json", "registers"], asked[0].Decision.Links.Select(l => l.Path).Order());
            Assert.Empty(s.Applied);
            Assert.DoesNotContain(DataRootGuard.Scan(_root, s).Entries, e => e.Path.StartsWith("registers/"));
        }
        finally { Directory.Delete(target, recursive: true); }
    }

    [Fact]
    public void The_journal_file_may_belong_to_anyone_but_a_planted_monitor_folder_may_not()
    {
        Put("device_monitor/device_monitor.json");
        var s = new FakeDataRootSystem(_root);
        s.Own("device_monitor/device_monitor.json", Planted);
        var asked = new List<DataRootQuestion>();
        Assert.True(Run(s, asked: asked).Continue);
        Assert.Empty(asked);
        s.Own("device_monitor", Planted);
        Assert.False(Run(s, asked: asked).Continue);
    }

    [Fact]
    public void A_check_that_fails_is_said_and_recorded_and_does_not_stop_the_start()
    {
        var s = new FakeDataRootSystem(_root) { ReadFails = new UnauthorizedAccessException("acces refuzat") };
        var outcome = Run(s);
        Assert.True(outcome.Continue);
        Assert.Contains("NU a fost verificată", outcome.Notice);
        Assert.Equal(DataRootGuard.NotVerifiedEvent, Assert.Single(outcome.Audit).Event);
    }

    [Theory]
    [InlineData(0x1F01FF, 0x1200A9)]
    [InlineData(0x10000000, 0x1200A9)]
    [InlineData(0x40000000, 0)]
    [InlineData(0x1301BF, 0x1200A9)]
    [InlineData(0x2, 0)]
    public void Another_account_keeps_what_let_it_read_and_nothing_else(int before, int after) =>
        Assert.Equal(after, DataRootGuard.ReadOnlyRights(before));

    private static string AppSource()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "LogAnalyzer.App", "App.xaml.cs"))) d = d.Parent;
        return File.ReadAllText(Path.Combine(d!.FullName, "LogAnalyzer.App", "App.xaml.cs"));
    }

    [Fact]
    public void The_check_runs_before_the_first_write_and_its_records_after_the_audit_opens()
    {
        var src = AppSource();
        int At(string call) => src.IndexOf(call, StringComparison.Ordinal) is > 0 and var i ? i : throw new Xunit.Sdk.XunitException(call + " is not in App.xaml.cs");
        int check = At("DataRootStartup.Run(");
        // everything of the start that reads or writes the data folder, or builds something that does: the signed policy and its high-water mark, the data packs, the services, the
        // sealed audit, the licence time, the clock memory, the accounts
        foreach (var later in new[]
                 {
                     "DataPackTrust.Apply(", "StartupNotices.Initialize(", "EditionComposition.DecideStartup(", "AppComposition.RegisterMeaningExplainers(", "AppComposition.BuildServices(",
                     "BuildServiceProvider(", "StartupDatabase.Open(", "new SplashWindow(", "AppInstallDate.RecordFirstStart(", "new LogAnalyzer.UI.Services.LicenseTimeMemory(",
                     "AuthApp.Initialize();", "ClockMemory.Startup(", "SignInBeforeMainWindow(debugLogPath)", "GetRequiredService<MainWindow>(",
                 })
            Assert.True(check < At(later), later + " runs before the check of the data folder");
        Assert.True(At("DataRootStartup.RecordAudit();") > At("AuthApp.Initialize();"));
        Assert.True(At("this.DispatcherUnhandledException +=") < check, "a failure in the question window is not handled");
        // no window is open yet: the default mode would end the application when the question is closed, also after „preia folderul”
        Assert.InRange(At("ShutdownMode = ShutdownMode.OnExplicitShutdown;"), At("protected override void OnStartup("), check);
        Assert.True(At("ShutdownMode = ShutdownMode.OnMainWindowClose;") is var main && main > check && main < At("new SplashWindow("));
    }

    /// <summary>
    /// Finding 4 (wave 6): the signed policy and the audit were read, and policy.highwater written, before the check. What may stand above the check is this list: none of these calls
    /// touches %ProgramData%\LogAnalyzer (the log is in %LOCALAPPDATA%; the self-test ends the process). Before adding a call to the list, look at what it reads.
    /// </summary>
    [Fact]
    public void Nothing_but_these_calls_runs_before_the_check_of_the_data_folder()
    {
        var src = AppSource();
        int start = src.IndexOf("protected override void OnStartup(", StringComparison.Ordinal), check = src.IndexOf("DataRootStartup.Run(", StringComparison.Ordinal);
        var code = System.Text.RegularExpressions.Regex.Replace(src[start..check], @"//[^\n]*|""(?:\\.|[^""\\])*""", " ");
        var calls = System.Text.RegularExpressions.Regex.Matches(code, @"([A-Za-z_][\w.]*)\s*\(").Select(m => m.Groups[1].Value).Where(c => c is not ("if" or "catch")).ToHashSet();
        Assert.Contains("base.OnStartup", calls);
        Assert.Empty(calls.Except(new[]
        {
            "OnStartup", "LogAnalyzer.Dfir.Windows.Investigation.SelfTest.IsRequested", "LogAnalyzer.Dfir.Windows.Investigation.SelfTest.Execute", "LogAnalyzer.Dfir.Integrity.ReleaseSignature.CheckLine",
            "Environment.Exit", "StartupLog.EnsureDirectory", "StartupLog.PathIn", "StartupLog.Append", "StartupLog.Classify", "StartupLog.Redact", "base.OnStartup",
            "LogAnalyzer.UI.Services.RomanianMessageBox.Install", "Step", "MessageBox.Show", "Shutdown",
        }));
        Assert.DoesNotContain("new ", code);
    }

    [Fact]
    public void On_Windows_a_folder_writable_by_users_is_tightened_and_a_reader_keeps_reading()
    {
        if (!OperatingSystem.IsWindows()) return;   // real ACLs; needs an elevated test process to change the owner
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (!new System.Security.Principal.WindowsPrincipal(me).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)) return;
        var root = Path.Combine(_root, "data");
        var system = new WindowsDataRootSystem();
        system.CreateFolder(root, DataRootRights.Root);
        Assert.Equal(DataRootAction.Ok, DataRootGuard.Decide(DataRootGuard.Scan(root, system)).Action);
        var sub = Directory.CreateDirectory(Path.Combine(root, "profile"));
        var sec = sub.GetAccessControl();
        var users = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.BuiltinUsersSid, null);
        sec.AddAccessRule(new System.Security.AccessControl.FileSystemAccessRule(users, System.Security.AccessControl.FileSystemRights.Modify, System.Security.AccessControl.AccessControlType.Allow));
        sub.SetAccessControl(sec);
        var outcome = DataRootGuard.Run(root, system, true, _ => false);
        Assert.True(outcome.Continue, outcome.Notice);
        Assert.Equal(DataRootGuard.RestrictedEvent, Assert.Single(outcome.Audit).Event);
        Assert.Equal(DataRootAction.Ok, DataRootGuard.Decide(DataRootGuard.Scan(root, system)).Action);
        Assert.Contains(system.Read(sub.FullName).AllowAces, a => a.Sid == users.Value && (a.Rights & 0x1) != 0);
    }

    /// <summary>Review round 2: the structure was read 4 bytes too far, so the number of links of every ordinary file was its record number and the second start was refused.</summary>
    [Fact]
    public void The_file_information_has_the_layout_Windows_writes()
    {
        var t = typeof(WindowsDataRootSystem).GetNestedType("FileInformation", System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(52, System.Runtime.InteropServices.Marshal.SizeOf(t));
        Assert.Equal(new[] { 0, 4, 12, 20, 28, 32, 36, 40, 44, 48 },
            new[] { "FileAttributes", "CreationTime", "LastAccessTime", "LastWriteTime", "VolumeSerialNumber", "FileSizeHigh", "FileSizeLow", "NumberOfLinks", "FileIndexHigh", "FileIndexLow" }
                .Select(f => (int)System.Runtime.InteropServices.Marshal.OffsetOf(t, f)));
    }

    [Fact]
    public void The_basic_information_has_the_layout_Windows_reads()
    {
        var t = typeof(WindowsDataRootSystem).GetNestedType("BasicInformation", System.Reflection.BindingFlags.NonPublic)!;
        Assert.Equal(40, System.Runtime.InteropServices.Marshal.SizeOf(t));
        Assert.Equal(new[] { 0, 8, 16, 24, 32 }, new[] { "CreationTime", "LastAccessTime", "LastWriteTime", "ChangeTime", "FileAttributes" }.Select(f => (int)System.Runtime.InteropServices.Marshal.OffsetOf(t, f)));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    [Fact]
    public void On_Windows_a_second_start_over_the_applications_own_files_asks_nothing_and_a_real_hard_link_is_seen()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (!new System.Security.Principal.WindowsPrincipal(me).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)) return;
        var root = Path.Combine(_root, "data");
        var system = new WindowsDataRootSystem();
        var asked = new List<DataRootQuestion>();
        DataRootOutcome Start() => DataRootGuard.Run(root, system, true, q => { asked.Add(q); return false; });
        Assert.True(Start().Continue);
        foreach (var f in new[] { "auth/accounts.json", "auth/auth_audit.jsonl", "registers/people.json", "profile/profile.json", "device_monitor/device_monitor.json" })
        {
            var full = Path.Combine(root, f);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, "{}");
            Assert.Equal(1, system.Read(full).HardLinks);
        }
        var second = Start();
        Assert.True(second.Continue, string.Join("; ", asked.SelectMany(q => q.Decision.Links.Concat(q.Decision.Foreign)).Select(e => e.Path)));
        Assert.Empty(asked);
        Assert.Equal("", second.Notice);

        Assert.True(CreateHardLinkW(Path.Combine(root, "profile", "copy.json"), Path.Combine(root, "profile", "profile.json"), IntPtr.Zero));
        Assert.Equal(2, system.Read(Path.Combine(root, "profile", "profile.json")).HardLinks);
        Assert.False(Start().Continue);
        Assert.Equal(["profile/copy.json", "profile/profile.json"], Assert.Single(asked).Decision.Links.Select(e => e.Path).Order());
    }

    [Fact]
    public void On_Windows_the_extra_rights_end_with_the_call_so_a_locked_folder_stays_unread_for_the_rest_of_the_application()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (!new System.Security.Principal.WindowsPrincipal(me).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)) return;
        var locked = Directory.CreateDirectory(Path.Combine(_root, "locked"));
        File.WriteAllText(Path.Combine(locked.FullName, "a.txt"), "x");
        void Rights(bool inherited)
        {
            var acl = new System.Security.AccessControl.DirectorySecurity();
            acl.SetAccessRuleProtection(isProtected: !inherited, preserveInheritance: false);
            locked.SetAccessControl(acl);
        }
        Rights(inherited: false);   // no rule at all: nobody may read it, not even administrators
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(locked.FullName));
            string[] seen = [];
            new WindowsDataRootSystem().Privileged(() => seen = Directory.GetFiles(locked.FullName));
            Assert.Single(seen);
            Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(locked.FullName));
        }
        finally { Rights(inherited: true); }   // its owner may always change the rules; now the test folder can be deleted
    }
}
