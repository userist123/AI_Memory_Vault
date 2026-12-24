using LogAnalyzer.Dfir.IO;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Who may do what in the data folder: nobody but SYSTEM and Administrators, not even read (whoever may read a file may hold it open).</summary>
public sealed class DataRootRightsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("la-rights-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    private void Put(string relative)
    {
        var full = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, "{}");
    }

    [Fact]
    public void The_one_description_names_only_SYSTEM_and_Administrators_and_the_installer_uses_the_same()
    {
        Assert.Equal("O:BAD:P(A;OICI;FA;;;SY)(A;OICI;FA;;;BA)", DataRootGuard.RootSddl);
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "eng", "install", "LogAnalyzer.Installer.psm1"))) d = d.Parent;
        var module = File.ReadAllText(Path.Combine(d!.FullName, "eng", "install", "LogAnalyzer.Installer.psm1"));
        Assert.Contains($"return '{DataRootGuard.RootSddl}'", module);
        Assert.DoesNotContain("S-1-5-32-545', 'ReadAndExecute'", module);
    }

    /// <summary>The rights of the previous version: Users read everywhere, Authenticated Users list the monitor's folder and change its journal.</summary>
    [Fact]
    public void The_rights_of_the_previous_version_are_tightened_at_the_next_start_without_a_question_and_recorded()
    {
        Put("profile/procedure_profile.json"); Put("registers/people.json"); Put("device_monitor/device_monitor.json");
        var s = new FakeDataRootSystem(_root);
        const string admins = FakeDataRootSystem.Admins;
        var readable = FakeDataRootSystem.Readable;
        foreach (var path in new[] { "", "profile", "profile/procedure_profile.json", "registers", "registers/people.json" }) s.Own(path, readable);
        s.Own("device_monitor", new EntryFacts(admins, [(admins, 0x1F01FF), ("S-1-5-11", 0x1200A9)]));
        s.Own("device_monitor/device_monitor.json", new EntryFacts(admins, [(admins, 0x1F01FF), ("S-1-5-11", 0x1301BF)]));
        var asked = new List<DataRootQuestion>();
        var outcome = DataRootGuard.Run(_root, s, true, q => { asked.Add(q); return false; });
        Assert.True(outcome.Continue, outcome.Notice);
        Assert.Equal("", outcome.Notice);
        Assert.Empty(asked);
        Assert.Equal(["", "device_monitor", "device_monitor/device_monitor.json", "profile", "profile/procedure_profile.json", "registers", "registers/people.json"],
            s.Applied.Select(c => c.Path).Order(StringComparer.Ordinal));
        Assert.Equal(DataRootGuard.RestrictedEvent, Assert.Single(outcome.Audit).Event);
    }

    [Fact]
    public void The_monitor_folder_has_no_rule_of_its_own() => Assert.Equal(DataRootRights.Inherited, DataRootGuard.RightsOf("device_monitor"));
}
