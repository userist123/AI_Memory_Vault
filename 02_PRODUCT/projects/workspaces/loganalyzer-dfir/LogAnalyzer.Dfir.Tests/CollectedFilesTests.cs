using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// What a collector copies itself from this station is collected, not brought. On the first real Windows 11 desktop (2026-12-23) the report of a live collection said that 107 files „au fost aduse ca
/// fișier” and that what had happened to them before was not known: Prefetch, Recent, SetupAPI, PCA, the firewall and the Defender history were registered like a file from a stick.
/// </summary>
public sealed class CollectedFilesTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);
    private readonly string _dir = Directory.CreateTempSubdirectory("la-collected-").FullName;
    private readonly CaseWorkspace _ws;

    public CollectedFilesTests() => _ws = CaseWorkspace.Create(Path.Combine(_dir, "case"), new CaseInfo { CaseId = "C", Name = "n", CreatedAtUtc = DateTimeOffset.UtcNow, Scope = TestScopes.Valid() });

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private string Live(string name, string text = "conținut")
    {
        var path = Path.Combine(_dir, "station", name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    private string ActionOf(EvidenceItem item) => Assert.Single(Json.ReadLines<CustodyEntry>(_ws.CustodyJsonlPath), c => c.EvidenceId == item.EvidenceId).Action;

    [Fact]
    public void A_file_that_the_application_copies_from_the_station_is_acquired_and_one_that_is_added_to_the_case_is_imported()
    {
        var live = Live("setupapi.dev.log");
        File.SetLastWriteTimeUtc(live, new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc));

        var collected = _ws.CollectFile(live, "SetupAPI", "setupapi", TemporalType.Historical, "SetupApiLogCollector", "1.0", notes: "nota");
        var brought = _ws.ImportFile(live, "Import:setupapi", "setupapi", TemporalType.Historical, "Import", "1.0");

        Assert.Equal(("acquired", "imported"), (collected.AcquisitionMethod, brought.AcquisitionMethod));
        Assert.Equal(("acquired", "imported"), (ActionOf(collected), ActionOf(brought)));
        Assert.Equal((live, "nota", brought.Sha256), (collected.OriginalPath, collected.Notes, collected.Sha256));
        var copy = _ws.FullPath(collected.StoredPath);
        Assert.True(File.GetAttributes(copy).HasFlag(FileAttributes.ReadOnly));
        Assert.Equal(File.GetLastWriteTimeUtc(live), File.GetLastWriteTimeUtc(copy));
        Assert.Equal("conținut", File.ReadAllText(live));
    }

    [Fact]
    public void The_lists_of_PCA_and_the_history_of_Defender_are_acquired()
    {
        Live("pca/" + PcaLaunchParser.LaunchFileName);
        Live("Defender/07/11111111-2222-3333-4444-555555555555");
        var o = new CollectorOutcome();
        new ExecutionArtifactsCollector().CollectPca(Path.Combine(_dir, "station", "pca"), expected: false, _ws, o, default);
        DefenderDetectionHistoryCollector.CollectFrom(_ws, Path.Combine(_dir, "station", "Defender"), o, default);

        Assert.Equal(2, o.Evidence.Count);
        Assert.All(o.Evidence, e => Assert.Equal("acquired", e.AcquisitionMethod));
        Assert.Equal("2 elemente de probă au aceeași amprentă SHA-256 ca la colectare.", ReportIntegrity.Unchanged(o.Evidence));
    }

    /// <summary>The Prefetch file of a program that Windows deleted and made again within the journal is collected all the same: nobody has to say from which copy it comes.</summary>
    [Fact]
    public void A_collected_file_is_not_asked_from_which_copy_it_comes()
    {
        EvidenceItem E(string id, string method, string collector) => new()
        {
            EvidenceId = id, CaseId = "C", Source = "Prefetch", SourceType = "prefetch", OriginalName = "A.EXE-1A2B0004.pf", OriginalPath = @"C:\Windows\Prefetch\A.EXE-1A2B0004.pf",
            AcquisitionMethod = method, Collector = collector, AcquiredAtUtc = Now,
        };
        var deleted = new TimelineEvent
        {
            Time = Timestamp.FromUtc(Now.AddDays(-2).UtcDateTime, "", "test"), Source = "USN", EvidenceId = "EV-9", Path = @"…\A.EXE-1A2B0004.pf", Summary = "USN: A.EXE-1A2B0004.pf (în jurnal: File delete | Close)",
        };

        Assert.NotEqual("", ReportIntegrity.DeletedBefore([E("EV-1", "imported", "Import")], [deleted]));
        Assert.Equal("", ReportIntegrity.DeletedBefore([E("EV-1", "acquired", "PrefetchCollector")], [deleted]));
        // a case of an earlier version: the collector wrote „imported” for what it had copied itself
        var old = E("EV-1", "imported", "PrefetchCollector");
        Assert.Equal("", ReportIntegrity.DeletedBefore([old], [deleted]));
        Assert.Equal("1 element de probă are aceeași amprentă SHA-256 ca la colectare.", ReportIntegrity.Unchanged([old]));
    }

    [Fact]
    public void The_footprint_counts_what_was_brought_what_was_collected_and_the_shadow_copies_that_were_made()
    {
        _ws.CollectFile(Live("a.pf"), "Prefetch", "prefetch", TemporalType.Historical, "PrefetchCollector", "1.0");
        var none = AnalysisFootprint.ForCase(_ws);
        Assert.Equal((true, 1, 0, 0), (none.LiveCollection, none.OtherCopies, none.Imported, none.ShadowCopies));
        Assert.DoesNotContain(none.Lines(), l => l.Contains("umbră") || l.Contains("aduse de operator"));

        foreach (var (name, id) in new[] { ("SRUDB.dat", "{AAAA-1}"), ("SRU.log", "{aaaa-1}"), ("Windows.db", "{BBBB-2}") })
            _ws.CollectFile(Live(name), "x", "x", TemporalType.Historical, "C", "1.0", notes: $"Copiat din copia de umbră {id}, făcută pentru această colectare.");
        var brought = _ws.ImportFile(Live("b.pf"), "Import:prefetch", "prefetch", TemporalType.Historical, "Import", "1.0", notes: "Copiat din copia de umbră {CCCC-3}, spune cine a adus fișierul.");
        // a copy that the application derives from another item was brought by nobody
        var derived = Path.Combine(_ws.RawDir("Derived"), "c.pf");
        File.WriteAllText(derived, "c");
        _ws.RegisterStored(derived, derived, "Derived", "prefetch", TemporalType.Historical, "Repair", "1.0", action: "derived", parentEvidenceId: brought.EvidenceId);

        var all = AnalysisFootprint.ForCase(_ws);
        Assert.Equal((4, 1, 2), (all.OtherCopies, all.Imported, all.ShadowCopies));
        Assert.Contains(all.Lines(), l => l.StartsWith("Copii de umbră ale discului (VSS), create de aplicație") && l.Contains(": 2."));
    }
}
