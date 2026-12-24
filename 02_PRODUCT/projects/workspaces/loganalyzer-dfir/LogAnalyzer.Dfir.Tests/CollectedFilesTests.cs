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
    public void The_footprint_counts_what_was_brought_and_what_was_collected_also_in_a_case_of_an_earlier_build()
    {
        _ws.CollectFile(Live("a.pf"), "Prefetch", "prefetch", TemporalType.Historical, "PrefetchCollector", "1.0");
        _ws.ImportFile(Live("old.pf"), "Prefetch", "prefetch", TemporalType.Historical, "PrefetchCollector", "1.0");      // what a collector of an earlier build wrote
        var none = AnalysisFootprint.ForCase(_ws);
        Assert.Equal((true, 2, 0, 0), (none.LiveCollection, none.OtherCopies, none.Imported, none.ShadowCopies));
        Assert.DoesNotContain(none.Lines(), l => l.Contains("umbră") || l.Contains("aduse de operator"));

        var brought = _ws.ImportFile(Live("b.pf"), "Import:prefetch", "prefetch", TemporalType.Historical, "Import", "1.0", notes: "Copiat din copia de umbră {CCCC-3}, spune cine a adus fișierul.");
        // a copy that the application derives from another item was brought by nobody
        var derived = Path.Combine(_ws.RawDir("Derived"), "c.pf");
        File.WriteAllText(derived, "c");
        _ws.RegisterStored(derived, derived, "Derived", "prefetch", TemporalType.Historical, "Repair", "1.0", action: "derived", parentEvidenceId: brought.EvidenceId);

        var all = AnalysisFootprint.ForCase(_ws);
        Assert.Equal((2, 1, 0, 0), (all.OtherCopies, all.Imported, all.FromPackages, all.ShadowCopies));
        Assert.Contains("Fișiere aduse de operator și copiate în caz (originalele nu se modifică): 1.", all.Lines());
    }

    /// <summary>The script of a package works on the other station: „aplicația nu a scris nimic” and „registrul … nu a fost deschis” would be untrue there.</summary>
    [Fact]
    public void The_files_of_a_package_of_another_station_are_not_told_as_brought_by_the_operator()
    {
        _ws.ImportFile(Live("manifest.json"), "remote:LAB-PC", "remote-manifest", TemporalType.CurrentSnapshot, RemoteCollection.CollectorName, "1.0");
        _ws.ImportFile(Live("SYSTEM.hive"), "remote:LAB-PC", "system_hive", TemporalType.CurrentSnapshot, RemoteCollection.CollectorName, "1.0");

        var footprint = AnalysisFootprint.ForCase(_ws);
        var text = string.Join("\n", footprint.Lines());
        Assert.Equal((false, 0, 2), (footprint.LiveCollection, footprint.Imported, footprint.FromPackages));
        Assert.Contains("Nicio colectare live pe acest calculator.", text);
        Assert.Contains("Fișiere din pachete colectate pe alte stații cu scriptul aplicației: 2.", text);
        Assert.DoesNotContain("nu a scris nimic", text);
        Assert.DoesNotContain("nu a fost deschis", text);
        Assert.DoesNotContain("aduse de operator", text);
        Assert.Equal("2 elemente de probă au aceeași amprentă SHA-256 ca la colectare.", ReportIntegrity.Unchanged(_ws.LoadEvidence()));
    }

    private sealed class Shadows(string id, bool stays = false) : WindowsSearchIndexCollector.ISnapshot
    {
        public (string Id, string DeviceObject) Create(string volumeRoot) => (id, @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy1");
        public void Delete(string id) { if (stays) throw new InvalidOperationException("Acces refuzat"); }
    }

    private const string ShadowLine = "Copii de umbră ale discului (VSS), pentru fișierele pe care Windows le ține deschise: ", Oldest = " Când spațiul rezervat lor este plin, Windows le șterge singur pe cele mai vechi.";
    private string Shadow => Assert.Single(AnalysisFootprint.ForCase(_ws).Lines(), l => l.StartsWith("Copii de umbră"));

    [Fact]
    public void The_footprint_tells_the_shadow_copies_from_the_log_of_the_case_and_those_that_may_have_stayed()
    {
        var o = new CollectorOutcome();
        ShadowCopyFiles.Create(new Shadows("{AAAA-1}"), @"C:\", "SrumCollector", _ws, o);
        Assert.Equal(ShadowLine + "făcute de aplicație 1. Ștergerea nu este confirmată pentru {AAAA-1}: verificați cu „vssadmin list shadows”." + Oldest, Shadow);      // the application was ended here
        // no file came into the case, yet the application worked on this station
        Assert.Contains("Colectarea de pe acest calculator nu a adus niciun fișier.", AnalysisFootprint.ForCase(_ws).Lines());
        Assert.DoesNotContain(AnalysisFootprint.ForCase(_ws).Lines(), l => l.Contains("nu a scris nimic") || l.Contains("nu a fost deschis"));

        Assert.True(ShadowCopyFiles.Delete(new Shadows("{AAAA-1}"), "{AAAA-1}", "SrumCollector", _ws, o));
        Assert.Empty(o.Errors);
        Assert.Equal(ShadowLine + "făcute de aplicație 1, șterse după copiere." + Oldest, Shadow);

        // esentutl makes its own: only its starts are known, not whether one was made (here it ended with an error). A path cannot add one, and neither can the words of an error
        _ws.RecordCollection(new CollectionAuditRecord("AmcacheCollector", Now, Now, EvidenceStatus.Partial, 0, "s", "d", 1, "", "esentutl.exe", "10",
            "esentutl.exe /y C:\\Windows\\A.hve /vss /d D:\\a && esentutl.exe /y \"C:\\Users\\Public\\copia de umbră {X}, vss\\B\" /vss /d D:\\b", "esentutl /vss: cod 1"));
        const string Tool = " Unealta Windows esentutl, care își face singură copia și o șterge la sfârșit, a fost pornită cel puțin de 2 ori.";
        Assert.Equal(ShadowLine + "făcute de aplicație 1, șterse după copiere." + Tool + Oldest, Shadow);

        ShadowCopyFiles.Create(new Shadows("{BBBB-2}"), @"C:\", "NtfsMetadataCollector", _ws, o);
        Assert.False(ShadowCopyFiles.Delete(new Shadows("{BBBB-2}", stays: true), "{BBBB-2}", "NtfsMetadataCollector", _ws, o));
        Assert.StartsWith("copia de umbră {BBBB-2} nu a putut fi ștearsă (Acces refuzat); ștergeți-o manual (vssadmin delete shadows /shadow={BBBB-2})", Assert.Single(o.Errors));
        Assert.Equal(ShadowLine + "făcute de aplicație 2. Ștergerea nu este confirmată pentru {BBBB-2}: verificați cu „vssadmin list shadows”." + Tool + Oldest, Shadow);
    }

    /// <summary>The shadow copy exists before it can be written in the log: a log that is damaged, or that refuses the line, must not leave it on the station with nobody to delete it.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shadow_copy_is_deleted_also_when_the_log_of_the_case_cannot_be_written(bool refused)
    {
        File.AppendAllText(_ws.AuditChainPath, "{ deteriorat\n");
        if (refused)
        {
            File.Delete(_ws.AppAuditLogPath);
            Directory.CreateDirectory(_ws.AppAuditLogPath);
            Assert.ThrowsAny<Exception>(() => _ws.Audit("test", "x"));
        }
        var o = new CollectorOutcome();

        Assert.Equal("{AAAA-1}", ShadowCopyFiles.Create(new Shadows("{AAAA-1}"), @"C:\", "SrumCollector", _ws, o).Id);
        Assert.True(ShadowCopyFiles.Delete(new Shadows("{AAAA-1}"), "{AAAA-1}", "SrumCollector", _ws, o));
        Assert.Equal(2, o.Commands.Count);
    }
}
