using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The programs used from the taskbar (Explorer\FeatureUsage), from synthetic NTUSER hives.</summary>
public sealed class TaskbarUsageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("bara_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private (List<TimelineEvent> Rows, ParseResult Result) Parse(Action<RegfBuilder.Key> fill)
    {
        var root = new RegfBuilder.Key("ROOT", new DateTime(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc));
        root.Sub("Software");
        fill(root);
        var f = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".dat");
        File.WriteAllBytes(f, RegfBuilder.Build(root, "NTUSER.DAT"));
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "Registry", SourceType = "ntuser_hive", StoredPath = f, OriginalPath = @"C:\Users\user\NTUSER.DAT" };
        var sink = new ListSink();
        var r = new UserHiveParser().Parse(item, f, sink, default);
        return (sink.Events.Where(e => e.Source == TaskbarUsage.EventSource).ToList(), r);
    }

    private static void Count(RegfBuilder.Key root, string feature, string program, object data) => root.Sub(TaskbarUsage.UserKey + "\\" + feature).Value(program, data is int ? RegfBuilder.Dword : RegfBuilder.Binary, data);

    [Fact]
    public void Each_program_has_one_row_with_both_numbers_and_no_time()
    {
        var (rows, r) = Parse(k =>
        {
            Count(k, "AppSwitched", @"C:\Program Files\Apel\apel.exe", 12);
            Count(k, "AppLaunch", @"c:\program files\apel\APEL.exe", 1);
            Count(k, "AppSwitched", @"{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}\cmd.exe", 70);
            Count(k, "AppSwitched", "Microsoft.Windows.Explorer", 2);
            Count(k, "AppSwitched", "*PID00001a2c", 5);                                 // a window without the name of its program
            Count(k, "AppLaunch", @"C:\zero.exe", 0);
            Count(k, "ShowJumpView", @"C:\altceva.exe", 9);                             // not a use of the program
        });
        Assert.Equal(["apel.exe", "cmd.exe", "Microsoft.Windows.Explorer"], rows.Select(e => e.Process));
        Assert.Equal(@"Programul C:\Program Files\Apel\apel.exe, folosit de pe bara de activități în profilul „user”: fereastra lui a fost adusă în față de 12 ori și a fost pornit o dată. Windows ține numai numărul, fără ore.", rows[0].Summary);
        Assert.Contains("de 70 de ori", rows[1].Summary);
        Assert.DoesNotContain("{1AC14E77", rows[1].Path);
        Assert.Equal("", rows[2].Path);
        Assert.All(rows, e => Assert.True(!e.Time.IsKnown && TimeReliability.WritesNoTime(e.Source, e.TimeSemantics, e.Time.Raw)));
        Assert.NotEqual(TaskbarUsage.NoTime, TimeSources.Ro(TaskbarUsage.NoTime));
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == TaskbarUsage.EventSource);
        Assert.Empty(Parse(_ => { }).Rows);                                             // older Windows: nothing is claimed
        Assert.DoesNotContain(Parse(_ => { }).Result.Gaps, g => g.Artifact == TaskbarUsage.EventSource);
    }

    [Fact]
    public void Hostile_values_are_cleaned_counted_and_cut()
    {
        var (rows, r) = Parse(k =>
        {
            Count(k, "AppSwitched", "C:\\x\\a\u001b[31m.exe", unchecked((int)0xFFFFFFFF));
            Count(k, "AppSwitched", @"C:\scurt.exe", new byte[] { 1, 2 });
            for (int i = 0; i < TaskbarUsage.MaxPrograms + 3; i++) Count(k, "AppLaunch", $@"C:\p{i}.exe", 1);
        });
        Assert.Equal(TaskbarUsage.MaxPrograms, rows.Count);
        Assert.All(rows, e => Assert.DoesNotContain(e.Summary + e.Path + e.Process + e.Locator, char.IsControl));
        Assert.Contains("4.294.967.295 de ori", rows[0].Summary);
        Assert.Contains(r.Gaps, g => g.Reason == "1 valoare despre folosirea barei de activități nu are forma cunoscută");
        Assert.Contains(r.Gaps, g => g.Reason.StartsWith("peste 2.000 de programe folosite de pe bara de activități"));
    }
}
