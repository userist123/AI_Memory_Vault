using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The check and the take-over on real Windows owners, rights and handles. They need an elevated test process (as in CI); anywhere else they return at once.</summary>
public sealed class WindowsDataRootSystemTests : IDisposable
{
    private const string Users = "S-1-5-32-545", Guests = "S-1-5-32-546", Administrators = "S-1-5-32-544", Authenticated = "S-1-5-11";

    private readonly string _parent = Directory.CreateTempSubdirectory("la-win-").FullName;
    private string Root => Path.Combine(_parent, "LogAnalyzer");

    public void Dispose()
    {
        if (!OperatingSystem.IsWindows()) { Directory.Delete(_parent, recursive: true); return; }
        try
        {
            foreach (var file in Directory.EnumerateFiles(@"\\?\" + _parent, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(@"\\?\" + _parent, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }      // after a failed test only: its reason must stay visible
    }

    private static bool Elevated()
    {
        if (!OperatingSystem.IsWindows()) return false;
        using var me = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(me).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>No limit on the length and no change of the name.</summary>
    private string Long(string relative) => @"\\?\" + Path.Combine(Root, relative);

    private void Put(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Long(relative))!);
        File.WriteAllText(Long(relative), text);
    }

    private string Get(string relative) => File.ReadAllText(Long(relative));

    /// <summary>As if that account had made it.</summary>
    [SupportedOSPlatform("windows")]
    private void GiveTo(string sid, string relative) => new WindowsDataRootSystem().Privileged(() =>
    {
        FileSystemSecurity sec = Directory.Exists(Long(relative)) ? new DirectoryInfo(Long(relative)).GetAccessControl(AccessControlSections.Owner) : new FileInfo(Long(relative)).GetAccessControl(AccessControlSections.Owner);
        sec.SetOwner(new SecurityIdentifier(sid));
        if (sec is DirectorySecurity d) new DirectoryInfo(Long(relative)).SetAccessControl(d); else new FileInfo(Long(relative)).SetAccessControl((FileSecurity)sec);
    });

    [SupportedOSPlatform("windows")]
    private (DataRootOutcome Outcome, List<DataRootQuestion> Asked) Start(params bool[] answers)
    {
        var asked = new List<DataRootQuestion>();
        var outcome = DataRootGuard.Run(Root, new WindowsDataRootSystem(), true, q => { asked.Add(q); return asked.Count <= answers.Length && answers[asked.Count - 1]; });
        return (outcome, asked);
    }

    private static string Text((DataRootOutcome Outcome, List<DataRootQuestion> Asked) start) =>
        $"{start.Outcome.Notice}\n{string.Join("\n", start.Asked.Select(q => $"{q.Failure} | {string.Join(", ", q.Refused)} | {string.Join(", ", q.Decision.Foreign.Concat(q.Decision.Links).Select(e => e.Path))}"))}";

    [SupportedOSPlatform("windows")]
    private EntryFacts Facts(string relative) => new WindowsDataRootSystem().Read(relative.Length == 0 ? @"\\?\" + Root : Long(relative));

    [SupportedOSPlatform("windows")]
    private void UsersReadAsInThePreviousVersion()
    {
        var folder = new DirectoryInfo(Root);
        var sec = folder.GetAccessControl();
        sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(Users), FileSystemRights.ReadAndExecute, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit,
            PropagationFlags.None, AccessControlType.Allow));
        folder.SetAccessControl(sec);
    }

    /// <summary>Finding 1: the folder inherited „Users: read” from the data folder, so a standard user could read the accounts and hold them open.</summary>
    [Fact]
    public void An_auth_folder_that_users_can_read_becomes_administrators_only_once_and_the_application_still_writes_in_it()
    {
        if (!Elevated() || !OperatingSystem.IsWindows()) return;
        Assert.True(Start().Outcome.Continue);
        Directory.Delete(Path.Combine(Root, "auth"));
        UsersReadAsInThePreviousVersion();
        Put(@"auth\accounts.json", "conturi"); Put(@"auth\trust\ca.cer", "CA");      // an ordinary folder, as the older versions made it
        Assert.Contains(Facts("auth").AllowAces, a => a.Sid == Users);
        Assert.Contains(Facts(@"auth\accounts.json").AllowAces, a => a.Sid == Users);
        using (File.Open(Path.Combine(Root, "auth", "accounts.json"), FileMode.Open, FileAccess.Read, FileShare.None))      // somebody reads it right now and lets nobody else in
        {
            var first = Start();
            Assert.True(first.Outcome.Continue, Text(first));
            Assert.Empty(first.Asked);
            Assert.Equal("", first.Outcome.Notice);
            Assert.Contains("auth", Assert.Single(first.Outcome.Audit).Detail);
        }
        foreach (var item in new[] { "auth", @"auth\accounts.json", @"auth\trust", @"auth\trust\ca.cer" })
            Assert.True(AuthStoreProtection.OnlyAdministrators(Facts(item).AllowAces), item);
        Assert.True(AuthStoreProtection.CheckDirectory(Path.Combine(Root, "auth")).Protected);
        Assert.DoesNotContain(Facts("").AllowAces, a => a.Sid == Users);                 // nor is the data folder readable any more
        Assert.Equal("conturi", Get(@"auth\accounts.json"));
        Put(@"auth\auth_audit.jsonl", "{}");
        Assert.True(AuthStoreProtection.OnlyAdministrators(Facts(@"auth\auth_audit.jsonl").AllowAces));
        var second = Start();
        Assert.True(second.Outcome.Continue, Text(second));
        Assert.Empty(second.Asked);
        Assert.Single(second.Outcome.Audit);                                               // the record of the first start, not a new one
    }

    /// <summary>Finding 5: what is recorded is what stays, also for an account that opened the file earlier; finding 3: very long paths and names Windows itself would change.</summary>
    [Fact]
    public void Accepted_items_are_replaced_by_new_ones_that_an_old_handle_cannot_reach()
    {
        if (!Elevated() || !OperatingSystem.IsWindows()) return;
        Assert.True(Start().Outcome.Continue);
        var deep = "registers\\" + string.Join('\\', Enumerable.Repeat(new string('a', 100), 4)) + "\\lung.json";
        Put(@"officers\o.json", "ofițer"); Put(@"registers\r.json", "R"); Put(@"registers\citire.json", "RO"); Put(@"registers\punct.", "PUNCT"); Put(deep, "LUNG");
        Directory.CreateDirectory(Long(@"registers\gol"));
        File.SetAttributes(Long(@"registers\citire.json"), FileAttributes.ReadOnly);
        GiveTo(Guests, @"officers\o.json"); GiveTo(Guests, "registers"); GiveTo(Guests, deep);
        using (var old = new FileStream(Path.Combine(Root, "officers", "o.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            var start = Start(true);
            Assert.True(start.Outcome.Continue, Text(start));
            Assert.Single(start.Asked);
            old.Write("ALTCEVA"u8);
            old.Flush(true);
            Assert.Equal("ofițer", Get(@"officers\o.json"));
            Assert.Contains(start.Outcome.Audit, a => a.Event == DataRootGuard.AcceptedEvent && a.Detail.Contains("items_total=2; files_total=5"));
        }
        foreach (var (item, text) in new[] { (@"registers\r.json", "R"), (@"registers\citire.json", "RO"), (@"registers\punct.", "PUNCT"), (deep, "LUNG") }) Assert.Equal(text, Get(item));
        Assert.True(Directory.Exists(Long(@"registers\gol")));
        foreach (var item in new[] { @"officers\o.json", "registers", @"registers\r.json", @"registers\gol", deep })
        {
            var facts = Facts(item);
            Assert.Equal(Administrators, facts.OwnerSid);
            Assert.Empty(AuthStoreProtection.Evaluate(item, facts.OwnerSid, facts.AllowAces));                  // nobody else writes
            Assert.DoesNotContain(facts.AllowAces, a => a.Sid == Users);                                        // the rights of the folder above: others have none
        }
        var next = Start();
        Assert.True(next.Outcome.Continue, Text(next));
        Assert.Empty(next.Asked);
        Assert.Empty(Directory.GetDirectories(_parent, "LogAnalyzer.preluare-*"));       // what the old handle kept from being deleted is gone now
    }

    [Fact]
    public void A_foreign_data_folder_is_replaced_and_the_accounts_in_it_keep_their_rights()
    {
        if (!Elevated() || !OperatingSystem.IsWindows()) return;
        Assert.True(Start().Outcome.Continue);
        Put(@"auth\accounts.json", "conturi"); Put(@"profile\p.json", "P"); Put(@"device_monitor\device_monitor.json", "{}");
        GiveTo(Guests, "");
        var start = Start(true);
        Assert.True(start.Outcome.Continue, Text(start));
        Assert.Equal("", start.Outcome.Notice);
        Assert.Equal(("conturi", "P", "{}"), (Get(@"auth\accounts.json"), Get(@"profile\p.json"), Get(@"device_monitor\device_monitor.json")));
        Assert.Equal(Administrators, Facts("").OwnerSid);
        Assert.True(AuthStoreProtection.OnlyAdministrators(Facts("auth").AllowAces));
        Assert.True(AuthStoreProtection.OnlyAdministrators(Facts(@"auth\accounts.json").AllowAces));
        Assert.DoesNotContain(Facts(@"profile\p.json").AllowAces, a => a.Sid == Users);
        Assert.DoesNotContain(Facts("device_monitor").AllowAces, a => a.Sid == Authenticated);
        Assert.DoesNotContain(Facts("device_monitor").AllowAces, a => a.Sid == Users);
        Assert.Empty(Directory.GetDirectories(_parent, "LogAnalyzer.preluare-*"));
        var next = Start();
        Assert.True(next.Outcome.Continue && next.Asked.Count == 0, Text(next));
    }

    [Fact]
    public void A_file_that_a_program_holds_open_is_named_and_nothing_is_changed()
    {
        if (!Elevated() || !OperatingSystem.IsWindows()) return;
        Assert.True(Start().Outcome.Continue);
        Put(@"officers\o.json", "O");
        GiveTo(Guests, @"officers\o.json");
        FileStream Held(FileAccess access, FileShare share) => new(Path.Combine(Root, "officers", "o.json"), FileMode.Open, access, share);
        using (Held(FileAccess.ReadWrite, FileShare.None))      // it cannot be read
        {
            var start = Start(true);
            Assert.False(start.Outcome.Continue);
            Assert.True(start.Asked.Count == 1, Text(start));
            Assert.Equal("officers/o.json", Assert.Single(start.Asked[0].Refused).Path);
            Assert.Contains("ținut deschis", start.Asked[0].Refused[0].Why);
        }
        using (Held(FileAccess.Read, FileShare.None))      // Windows Server 2025 lets the backup right read past somebody who only reads (measured in CI), older versions may not: it is named either way
        {
            var start = Start(true);
            Assert.False(start.Outcome.Continue);
            var named = Assert.Single(start.Asked.SelectMany(q => q.Refused.Select(r => r.ToString()).Append(q.Failure)), t => t.Length > 0);
            Assert.StartsWith("officers/o.json: ", named);
            Assert.Contains("ținut deschis", named);
        }
        using (Held(FileAccess.Read, FileShare.Read))      // it can be read, not renamed
        {
            var start = Start(true);
            Assert.False(start.Outcome.Continue);
            Assert.Equal(2, start.Asked.Count);
            Assert.StartsWith("officers/o.json: este ținut deschis", start.Asked[1].Failure);
        }
        Assert.Equal(Guests, Facts(@"officers\o.json").OwnerSid);
        Assert.Equal("O", Get(@"officers\o.json"));
        Assert.Empty(Directory.GetDirectories(_parent, "LogAnalyzer.preluare-*"));
    }

    /// <summary>Finding 3: an item without any right for administrators is read with the rights of the check, and does not keep the rest of the folder open to everybody.</summary>
    [Fact]
    public void An_item_that_gives_administrators_no_right_is_listed_and_can_be_taken_over()
    {
        if (!Elevated() || !OperatingSystem.IsWindows()) return;
        Assert.True(Start().Outcome.Continue);
        Put(@"tools\ascuns.json", "ascuns");
        var none = new FileSecurity();
        none.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        new FileInfo(Path.Combine(Root, "tools", "ascuns.json")).SetAccessControl(none);
        GiveTo(Guests, @"tools\ascuns.json");
        Assert.Throws<UnauthorizedAccessException>(() => Get(@"tools\ascuns.json"));
        var start = Start(true);
        Assert.True(start.Outcome.Continue, Text(start));
        Assert.Equal("tools/ascuns.json", Assert.Single(start.Asked.Single().Decision.Foreign).Path);
        Assert.Empty(start.Asked[0].Decision.Failures);
        Assert.Equal("ascuns", Get(@"tools\ascuns.json"));
    }

    [Fact]
    public void A_real_junction_is_refused_never_followed_and_deleted_without_its_target()
    {
        if (!Elevated() || !OperatingSystem.IsWindows()) return;
        Assert.True(Start().Outcome.Continue);
        var target = Directory.CreateDirectory(Path.Combine(_parent, "tinta")).FullName;
        File.WriteAllText(Path.Combine(target, "secret.txt"), "secret");
        using (var make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{Path.Combine(Root, "tools")}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false })!)
            Assert.True(make.WaitForExit(30_000) && make.ExitCode == 0);
        var start = Start(true);
        Assert.False(start.Outcome.Continue);
        Assert.Equal("tools", Assert.Single(start.Asked.Single().Decision.Links).Path);
        var system = new WindowsDataRootSystem();
        var root = system.Resolve(Root);                                                    // the temporary folder may be given by a short name
        Assert.Throws<IOException>(() => system.OpenRead(Path.Combine(root, "tools", "secret.txt")).Dispose());
        Assert.Throws<IOException>(() => system.Apply(root, new("tools", true, false)));
        Assert.Throws<IOException>(() => system.Apply(root, new("tools/secret.txt", false, false)));
        system.Delete(Path.Combine(root, "tools"));
        Assert.False(Directory.Exists(Path.Combine(Root, "tools")));
        Assert.Equal("secret", File.ReadAllText(Path.Combine(target, "secret.txt")));
        Assert.True(Start().Outcome.Continue);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr security);

    [SupportedOSPlatform("windows")]
    private static string Sddl(string path) => new DirectoryInfo(path).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Owner | AccessControlSections.Access);

    [Fact]
    public void A_new_data_folder_has_exactly_the_described_rights_and_the_rights_of_the_previous_version_are_taken_away()
    {
        if (!Elevated() || !OperatingSystem.IsWindows()) return;
        Assert.True(Start().Outcome.Continue);
        Assert.Equal(DataRootGuard.RootSddl, Sddl(Root).Replace("D:PAI", "D:P"));
        UsersReadAsInThePreviousVersion();
        Put(@"profile\procedure_profile.json", "{}");
        var start = Start();
        Assert.True(start.Outcome.Continue, Text(start));
        Assert.Contains(start.Outcome.Audit, a => a.Event == DataRootGuard.RestrictedEvent);
        foreach (var item in new[] { "", "profile", @"profile\procedure_profile.json" }) Assert.DoesNotContain(Facts(item).AllowAces, a => a.Sid == Users);
    }

    [Fact]
    public void A_hard_linked_journal_is_replaced_and_the_other_name_keeps_the_old_file()
    {
        if (!Elevated() || !OperatingSystem.IsWindows()) return;
        Assert.True(Start().Outcome.Continue);
        Put(@"device_monitor\device_monitor.json", "jurnal");
        var other = Path.Combine(_parent, "alt.json");
        Assert.True(CreateHardLinkW(other, Path.Combine(Root, "device_monitor", "device_monitor.json"), IntPtr.Zero));
        var start = Start();
        Assert.True(start.Outcome.Continue, Text(start));
        Assert.Empty(start.Asked);
        Assert.Contains(start.Outcome.Audit, a => a.Event == DataRootGuard.JournalReplacedEvent);
        Assert.Equal(1, Facts(@"device_monitor\device_monitor.json").HardLinks);
        Assert.Equal("jurnal", Get(@"device_monitor\device_monitor.json"));
        Assert.Equal("jurnal", File.ReadAllText(other));
    }

    [Fact]
    public void The_monitor_lock_is_refused_to_a_second_instance()
    {
        if (!OperatingSystem.IsWindows()) return;
        var path = Path.Combine(_parent, "monitor.lock");
        Assert.Equal(Devices.MonitorOwnership.Owner, Devices.DeviceJournalStore.TryLock(path, out var first).State);
        using (first) Assert.Equal(Devices.MonitorOwnership.OtherInstance, Devices.DeviceJournalStore.TryLock(path, out _).State);
    }
}
