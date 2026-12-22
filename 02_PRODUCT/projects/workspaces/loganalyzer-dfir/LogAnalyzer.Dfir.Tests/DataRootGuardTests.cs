using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Review R3 finding 2: the start-up check of the data folder, with the Windows part faked (owners and rights as data, links as real symbolic links).</summary>
public sealed class DataRootGuardTests : IDisposable
{
    private const string Admins = "S-1-5-32-544", Users = "S-1-5-32-545", Stranger = "S-1-5-21-1-2-3-1001";
    private const int Full = 0x1F01FF, ReadExecute = 0x1200A9;

    private readonly string _root = Path.Combine(Path.GetTempPath(), "la-root-" + Guid.NewGuid().ToString("N"));

    public DataRootGuardTests() => Directory.CreateDirectory(_root);
    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }

    private void Put(string relative, string text = "x")
    {
        var full = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
    }

    private sealed class FakeSystem(string root) : IDataRootSystem
    {
        public void Privileged(Action work) => work();
        public Dictionary<string, EntryFacts> Facts = new();
        public List<DataRootChange> Applied = [];
        public bool Created;
        public Exception? ReadFails, ApplyFails;

        public EntryFacts Read(string fullPath)
        {
            if (ReadFails is not null) throw ReadFails;
            var rel = Path.GetRelativePath(root, fullPath).Replace('\\', '/');
            return Facts.GetValueOrDefault(rel == "." ? "" : rel, new EntryFacts(Admins, [(Admins, Full), (Users, ReadExecute)]));
        }

        public void CreateRoot(string fullPath) { Created = true; Directory.CreateDirectory(fullPath); }

        public void Apply(string rootPath, DataRootChange change)
        {
            if (ApplyFails is not null) throw ApplyFails;
            Applied.Add(change);
            Facts.Remove(change.Path);
        }
    }

    private static readonly EntryFacts Planted = new(Stranger, [(Stranger, Full)]);
    private static readonly EntryFacts Inherited = new(Admins, [(Admins, Full), (Users, ReadExecute | 0x6)]);

    private DataRootOutcome Run(FakeSystem s, bool answer = false, List<DataRootQuestion>? asked = null, bool elevated = true) =>
        DataRootGuard.Run(_root, s, elevated, q => { asked?.Add(q); return answer; });

    [Fact]
    public void A_missing_data_folder_is_created_only_when_elevated()
    {
        Directory.Delete(_root);
        var s = new FakeSystem(_root);
        Assert.True(Run(s, elevated: false).Continue);
        Assert.False(s.Created);
        Assert.True(Run(s).Continue);
        Assert.True(s.Created);
    }

    [Fact]
    public void An_upgraded_station_is_tightened_once_without_a_question()
    {
        Put("profile/p.json"); Put("auth/accounts.json"); Put("device_monitor/device_monitor.json");
        var s = new FakeSystem(_root);
        s.Facts[""] = Inherited; s.Facts["profile"] = Inherited; s.Facts["auth"] = Inherited; s.Facts["device_monitor"] = Inherited;
        s.Facts["device_monitor/device_monitor.json"] = new EntryFacts(Admins, [("S-1-5-11", 0x1301BF)]);
        var asked = new List<DataRootQuestion>();
        var first = Run(s, asked: asked);
        Assert.True(first.Continue);
        Assert.Empty(asked);
        Assert.Equal(["", "profile"], s.Applied.Select(c => c.Path));      // auth and the monitor keep their own rules
        Assert.All(s.Applied, c => Assert.False(c.TakeOwnership));
        var record = Assert.Single(first.Audit);
        Assert.Equal(DataRootGuard.RestrictedEvent, record.Event);
        Assert.Contains("profile", record.Detail);
        Assert.Empty(Run(s).Audit);
    }

    [Fact]
    public void Planted_content_is_asked_about_and_closing_changes_nothing()
    {
        Put("officers/security_officers.json"); Put("profile/p.json");
        var s = new FakeSystem(_root);
        s.Facts["officers/security_officers.json"] = Planted;
        var asked = new List<DataRootQuestion>();
        var outcome = Run(s, answer: false, asked);
        Assert.False(outcome.Continue);
        Assert.Empty(s.Applied);
        Assert.Equal("officers/security_officers.json", Assert.Single(Assert.Single(asked).Decision.Foreign).Path);
    }

    [Fact]
    public void Taking_over_restricts_the_root_first_and_records_the_hashes_without_account_names()
    {
        Put("tools/sub/tool.json", "abc"); Put("profile/p.json");
        var s = new FakeSystem(_root);
        s.Facts["tools"] = Planted; s.Facts["tools/sub"] = Planted;
        var outcome = Run(s, answer: true);
        Assert.True(outcome.Continue);
        Assert.Equal(["", "tools", "tools/sub"], s.Applied.Select(c => c.Path));
        Assert.True(s.Applied[1].TakeOwnership);
        var record = Assert.Single(outcome.Audit);
        Assert.Equal(DataRootGuard.AcceptedEvent, record.Event);
        Assert.Contains("files_total=1", record.Detail);
        Assert.Contains("tools/sub/tool.json=ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", record.Detail);
        Assert.DoesNotContain(Stranger, record.Detail);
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
            var s = new FakeSystem(_root);
            s.Facts["profile/hard.json"] = new EntryFacts(Admins, [], HardLinks: 2);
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
        var s = new FakeSystem(_root);
        s.Facts["device_monitor/device_monitor.json"] = Planted;
        var asked = new List<DataRootQuestion>();
        Assert.True(Run(s, asked: asked).Continue);
        Assert.Empty(asked);
        s.Facts["device_monitor"] = Planted;
        Assert.False(Run(s, asked: asked).Continue);
    }

    [Fact]
    public void A_check_that_fails_is_said_and_recorded_and_does_not_stop_the_start()
    {
        var s = new FakeSystem(_root) { ReadFails = new UnauthorizedAccessException("acces refuzat") };
        var outcome = Run(s);
        Assert.True(outcome.Continue);
        Assert.Contains("NU a fost verificată", outcome.Notice);
        Assert.Equal(DataRootGuard.NotVerifiedEvent, Assert.Single(outcome.Audit).Event);
    }

    [Fact]
    public void A_take_over_that_fails_is_asked_again_and_the_content_is_not_used()
    {
        Put("profile/p.json");
        var s = new FakeSystem(_root) { ApplyFails = new IOException("folosit de alt program") };
        s.Facts["profile"] = Planted;
        var failures = new List<string>();
        var outcome = DataRootGuard.Run(_root, s, true, q => { failures.Add(q.Failure); return failures.Count < 2; });
        Assert.False(outcome.Continue);
        Assert.Equal(["", "folosit de alt program"], failures);
    }

    [Theory]
    [InlineData(0x1F01FF, 0x1200A9)]
    [InlineData(0x10000000, 0x1200A9)]
    [InlineData(0x40000000, 0)]
    [InlineData(0x1301BF, 0x1200A9)]
    [InlineData(0x2, 0)]
    public void Another_account_keeps_what_let_it_read_and_nothing_else(int before, int after) =>
        Assert.Equal(after, DataRootGuard.ReadOnlyRights(before));

    [Fact]
    public void The_check_runs_before_the_first_write_and_its_records_after_the_audit_opens()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "LogAnalyzer.App", "App.xaml.cs"))) d = d.Parent;
        var src = File.ReadAllText(Path.Combine(d!.FullName, "LogAnalyzer.App", "App.xaml.cs"));
        int check = src.IndexOf("DataRootStartup.Run(", StringComparison.Ordinal), first = src.IndexOf("AppInstallDate.RecordFirstStart(", StringComparison.Ordinal);
        int open = src.IndexOf("AuthApp.Initialize();", StringComparison.Ordinal), record = src.IndexOf("DataRootStartup.RecordAudit();", StringComparison.Ordinal);
        Assert.True(check > 0 && check < first && open > 0 && record > open);
    }

    [Fact]
    public void On_Windows_a_folder_writable_by_users_is_tightened_and_a_reader_keeps_reading()
    {
        if (!OperatingSystem.IsWindows()) return;   // real ACLs; needs an elevated test process to change the owner
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (!new System.Security.Principal.WindowsPrincipal(me).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)) return;
        var root = Path.Combine(_root, "data");
        var system = new WindowsDataRootSystem();
        system.CreateRoot(root);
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
