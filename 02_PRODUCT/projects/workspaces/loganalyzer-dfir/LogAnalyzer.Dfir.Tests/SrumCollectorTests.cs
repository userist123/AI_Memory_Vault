using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The SRUM database and its ESE logs from one shadow copy. On the first real Windows 11 desktop (2026-12-23) SRU.log, SRUtmp.log and SRUDB.jfm were held without sharing: the database copied through
/// esentutl was „murdară”, its logs could not be copied, and the network use of the programs was lost.
/// </summary>
public sealed class SrumCollectorTests : IDisposable
{
    private static readonly string[] Set = ["SRU.chk", "SRU.log", "SRU00001.log", "SRUDB.dat", "SRUDB.jfm"];
    private readonly string _dir = Directory.CreateTempSubdirectory("la-srum-").FullName, _live;
    private readonly CaseWorkspace _ws;

    public SrumCollectorTests()
    {
        _ws = CaseWorkspace.Create(Path.Combine(_dir, "case"), new CaseInfo { CaseId = "C", Name = "n", CreatedAtUtc = DateTimeOffset.UtcNow, Scope = TestScopes.Valid() });
        _live = Directory.CreateDirectory(Path.Combine(_dir, "sru")).FullName;
        foreach (var name in Set) File.WriteAllText(Path.Combine(_live, name), name + " atunci");
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    /// <summary>Freezes the folder as it is when the shadow copy is made; <paramref name="then"/> is what happens on the station right after that.</summary>
    private sealed class Frozen(string root, string dir, Action<string>? then = null) : WindowsSearchIndexCollector.ISnapshot
    {
        public int Made { get; private set; }
        public List<string> Deleted { get; } = [];
        public (string Id, string DeviceObject) Create(string volumeRoot)
        {
            Made++;
            var copy = root + dir[(Path.GetPathRoot(dir)!.Length - 1)..];
            Directory.CreateDirectory(copy);
            foreach (var f in Directory.GetFiles(dir)) File.Copy(f, Path.Combine(copy, Path.GetFileName(f)), overwrite: true);
            then?.Invoke(copy);
            return ("{SNAP-1}", root);
        }
        public void Delete(string id) => Deleted.Add(id);
    }

    private Frozen Shadow(Action<string>? then = null) => new(Path.Combine(_dir, "umbra"), _live, then);
    private CollectorOutcome Collect(WindowsSearchIndexCollector.ISnapshot shadow, CancellationToken ct = default) => new SrumCollector(shadow, _live).Collect(new CollectorContext { Case = _ws, IsElevated = true }, ct);
    private string Stored(EvidenceItem e) => _ws.FullPath(e.StoredPath);

    [Fact]
    public void The_database_and_its_logs_are_the_ones_of_the_same_moment_also_when_Windows_writes_on_and_holds_them()
    {
        var held = new List<FileStream>();
        var shadow = Shadow(_ =>
        {
            foreach (var name in Set) File.WriteAllText(Path.Combine(_live, name), "scris după copia de umbră");
            foreach (var name in Set) held.Add(new FileStream(Path.Combine(_live, name), FileMode.Open, FileAccess.ReadWrite, FileShare.None));
        });
        try
        {
            var o = Collect(shadow);

            Assert.Equal((EvidenceStatus.Success, 0), (o.Status, o.Errors.Count));
            Assert.Equal(["{SNAP-1}"], shadow.Deleted);
            Assert.Equal(Set, o.Evidence.Select(e => e.OriginalName).Order(StringComparer.Ordinal));
            Assert.All(o.Evidence, e =>
            {
                Assert.Equal(e.OriginalName + " atunci", File.ReadAllText(Stored(e)));
                Assert.Equal((Path.Combine(_live, e.OriginalName), "acquired"), (e.OriginalPath, e.AcquisitionMethod));
                Assert.Equal(e.OriginalName == "SRUDB.dat" ? "srum" : SrumCollector.SrumLogSourceType, e.SourceType);
                Assert.StartsWith("Copiat din copia de umbră {SNAP-1}, făcută pentru această colectare; ", e.Notes);
                Assert.Contains(SrumCollector.OneMomentNote, e.Notes);
            });
            var folder = Path.GetDirectoryName(Stored(o.Evidence[0]))!;
            Assert.Equal(Set, Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            // the logs are where the recovery looks for them, with the hashes of the case
            var (logs, problem) = SrumNetworkParser.VerifiedSrumLogs(folder, default);
            Assert.Equal((4, ""), (logs.Count, problem));
        }
        finally { held.ForEach(h => h.Dispose()); }
    }

    [Fact]
    public void A_log_that_cannot_be_copied_is_told_and_the_set_is_not_called_whole()
    {
        var o = Collect(Shadow(copy => { using var f = File.OpenWrite(Path.Combine(copy, "SRU00001.log")); f.SetLength(SrumCollector.MaxLogBytes + 1); }));

        Assert.Equal(EvidenceStatus.Partial, o.Status);
        Assert.StartsWith("jurnalul SRUM SRU00001.log: peste plafonul", Assert.Single(o.Errors));
        Assert.Equal(4, o.Evidence.Count);
        Assert.All(o.Evidence, e => Assert.DoesNotContain(SrumCollector.OneMomentNote, e.Notes));
        Assert.DoesNotContain(o.Evidence, SrumCollector.FromOneMoment);
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(Stored(o.Evidence[0]))!, "SRU00001.log")));
    }

    /// <summary>The recovery takes every log beside the database, so two collections in one case never share a folder.</summary>
    [Fact]
    public void A_second_collection_in_the_same_case_has_a_folder_of_its_own()
    {
        var first = Collect(Shadow());
        File.Delete(Path.Combine(_live, "SRU00001.log"));
        File.WriteAllText(Path.Combine(_live, "SRU00002.log"), "a doua");
        Directory.Delete(Path.Combine(_dir, "umbra"), true);
        var second = Collect(Shadow());

        Assert.Equal(EvidenceStatus.Success, second.Status);
        string A = Path.GetDirectoryName(Stored(first.Evidence[0]))!, B = Path.GetDirectoryName(Stored(second.Evidence[0]))!;
        Assert.NotEqual(A, B);
        Assert.All(second.Evidence, e => Assert.Equal(B, Path.GetDirectoryName(Stored(e))));
        Assert.Contains(SrumNetworkParser.VerifiedSrumLogs(A, default).Logs, l => l.Path.EndsWith("SRU00001.log"));
        Assert.DoesNotContain(SrumNetworkParser.VerifiedSrumLogs(B, default).Logs, l => l.Path.EndsWith("SRU00001.log"));
        Assert.Contains(SrumNetworkParser.VerifiedSrumLogs(B, default).Logs, l => l.Path.EndsWith("SRU00002.log"));
    }

    [Fact]
    public void Without_a_database_or_without_the_rights_no_shadow_copy_is_made()
    {
        var shadow = Shadow();
        var weak = new SrumCollector(shadow, _live).Collect(new CollectorContext { Case = _ws, IsElevated = false }, default);
        Assert.Equal(EvidenceStatus.NotAvailable, weak.Status);
        File.Delete(Path.Combine(_live, "SRUDB.dat"));
        var none = Collect(shadow);

        Assert.Equal((EvidenceStatus.NotAvailable, SourceAbsence.Undetermined), (none.Status, none.Absence));
        Assert.Contains("nu există pe această stație", Assert.Single(none.Errors));
        Assert.Equal((0, 0), (shadow.Made, none.Evidence.Count + weak.Evidence.Count));
    }

    [Fact]
    public void A_stopped_collection_leaves_no_file_in_the_case_and_no_shadow_copy_on_the_station()
    {
        using var stop = new CancellationTokenSource();
        var shadow = Shadow(_ => stop.Cancel());

        Assert.ThrowsAny<OperationCanceledException>(() => Collect(shadow, stop.Token));

        Assert.Equal(["{SNAP-1}"], shadow.Deleted);
        Assert.Empty(_ws.LoadEvidence());
        Assert.Empty(Directory.GetFiles(_ws.RawDir("SRUM"), "*", SearchOption.AllDirectories));
    }

    /// <summary>„Nu lipsește nimic” is said only of what this collector copied: whoever brings a file can write the same words in its notes.</summary>
    [Fact]
    public void Only_the_set_of_one_shadow_copy_is_told_complete_after_its_recovery()
    {
        EvidenceItem Item(string method, string collector, string notes) => new() { EvidenceId = "E", CaseId = "C", Source = "SRUM", SourceType = "srum", AcquisitionMethod = method, Collector = collector, Notes = notes };
        var own = Collect(Shadow()).Evidence.Single(e => e.SourceType == "srum");
        Assert.True(SrumCollector.FromOneMoment(own));
        Assert.False(SrumCollector.FromOneMoment(Item("imported", "Import", own.Notes)));
        Assert.False(SrumCollector.FromOneMoment(Item("imported", SrumCollector.CollectedBy, own.Notes)));
        Assert.False(SrumCollector.FromOneMoment(Item("acquired", SrumCollector.CollectedBy, SrumCollector.MixedMomentNote)));

        var whole = SrumNetworkParser.RecoveryGap("recuperată", own.Notes, oneMoment: true);
        Assert.True(whole.IsNote);
        Assert.Contains("deci nu lipsește nimic", whole.Reason);
        var mixed = SrumNetworkParser.RecoveryGap("recuperată", $"Fără o copie de umbră a întregului set: {SrumCollector.MixedMomentNote}.");
        Assert.Equal((false, EvidenceStatus.Partial, "Probabil"), (mixed.IsNote, mixed.Status, mixed.Recoverability));
        Assert.Contains("în alt moment", mixed.Reason);
        Assert.Equal("Posibil", SrumNetworkParser.RecoveryGap("recuperată", own.Notes).Recoverability);
    }

    /// <summary>
    /// Whoever may write in the folder can put a link under the name of a log: it leads to the live disk or to another computer, and what it names was told as copied from the shadow copy (review R25).
    /// </summary>
    [Fact]
    public void A_link_under_the_name_of_a_log_is_not_followed_and_the_set_is_not_called_whole()
    {
        var other = Path.Combine(_dir, "altceva.txt");
        File.WriteAllText(other, "alt conținut");
        var o = Collect(Shadow(copy => File.CreateSymbolicLink(Path.Combine(copy, "SRU00002.log"), other)));

        Assert.Equal("jurnalul SRUM SRU00002.log: este o legătură (reparse point), nu este urmată", Assert.Single(o.Errors));
        Assert.Equal((EvidenceStatus.Partial, Set.Length), (o.Status, o.Evidence.Count));
        Assert.DoesNotContain(o.Evidence, e => e.OriginalName == "SRU00002.log" || SrumCollector.FromOneMoment(e));
    }

    [Theory, InlineData("folder"), InlineData("SRUDB.dat")]
    public void A_folder_or_a_database_that_is_a_link_is_not_collected(string what)
    {
        var real = Path.Combine(_dir, "altul");
        if (what == "folder") { Directory.Move(_live, real); Directory.CreateSymbolicLink(_live, real); }
        else { File.Move(Path.Combine(_live, what), real); File.CreateSymbolicLink(Path.Combine(_live, what), real); }
        var shadow = Shadow();
        var o = Collect(shadow);

        Assert.Equal((EvidenceStatus.Failed, 0, 0), (o.Status, o.Evidence.Count, shadow.Made));
        Assert.EndsWith(" este o legătură (reparse point), nu este urmată", Assert.Single(o.Errors));
    }

    /// <summary>The collection is stopped and Windows refuses to delete the copy: nobody gets the outcome, the log of the case has it (review R25).</summary>
    [Fact]
    public void A_shadow_copy_that_stays_after_a_stopped_collection_is_in_the_log_of_the_case()
    {
        using var stop = new CancellationTokenSource();
        var shadow = new Staying(Shadow(_ => stop.Cancel()));
        Assert.Throws<OperationCanceledException>(() => Collect(shadow, stop.Token));
        Assert.Contains("vss.leftover\tSrumCollector {SNAP-1}", File.ReadAllText(_ws.AppAuditLogPath));
        Assert.Equal((1, "{SNAP-1}"), (AnalysisFootprint.ForCase(_ws).ShadowCopies, Assert.Single(AnalysisFootprint.ForCase(_ws).ShadowCopiesLeft)));
    }

    private sealed class Staying(Frozen inner) : WindowsSearchIndexCollector.ISnapshot
    {
        public (string Id, string DeviceObject) Create(string volumeRoot) => inner.Create(volumeRoot);
        public void Delete(string id) => throw new UnauthorizedAccessException("Acces refuzat");
    }

    /// <summary>The older way needs esentutl: without a shadow copy the database comes from it, the logs that Windows holds are named and nothing is called of one moment.</summary>
    [SkippableWindowsFact]
    public void Without_a_shadow_copy_the_reason_and_the_older_way_are_told()
    {
        var o = Collect(new Refused());
        Assert.StartsWith("copia de umbră pentru baza SRUM și jurnalele ei nu a putut fi creată (", o.Errors[0]);
        Assert.Contains(o.Commands, c => c.Contains("esentutl"));
        Assert.DoesNotContain(o.Evidence, SrumCollector.FromOneMoment);
        Assert.True(o.Status is EvidenceStatus.Failed or EvidenceStatus.Partial);
    }

    private sealed class Refused : WindowsSearchIndexCollector.ISnapshot
    {
        public (string Id, string DeviceObject) Create(string volumeRoot) => throw new InvalidOperationException("Win32_ShadowCopy.Create a întors 5");
        public void Delete(string id) => throw new InvalidOperationException("nu există");
    }
}
