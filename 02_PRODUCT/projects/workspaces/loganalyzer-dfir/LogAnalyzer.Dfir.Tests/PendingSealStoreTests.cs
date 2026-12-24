using LogAnalyzer.Dfir.Auth;
using LogAnalyzer.Dfir.Devices;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The records the device monitor could not seal yet. A file another program held when the monitor started was replaced by the next save although nobody had read it.</summary>
public sealed class PendingSealStoreTests : IDisposable
{
    private const string Prefix = "identity=SN||X; text=";
    private readonly string _dir = Directory.CreateTempSubdirectory("la-pending-store-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch (IOException) { } }

    private string FilePath => Path.Combine(_dir, PendingSealStore.FileName);
    private PendingSealStore Store(Func<bool>? trusted = null) => new(_dir, _ => trusted?.Invoke() ?? true ? StoreAclResult.Ok : new StoreAclResult(false, ["alt cont poate scrie"]));
    private static PendingSeal Record(string text) => new() { Id = Guid.NewGuid().ToString("N"), Event = OperationAudit.DeviceAlertInfo, Detail = Prefix + text };
    private static string[] Texts(IEnumerable<PendingSeal> entries) => [.. entries.Select(e => e.Detail[Prefix.Length..])];
    private string[] OnDisk() => Texts(Store().Load().Entries);

    /// <summary>What a backup or an antivirus does for a moment: the file is open and shared with nobody.</summary>
    private FileStream Held() => new(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

    [Fact]
    public void A_file_that_was_held_at_the_start_is_read_before_it_is_written_and_loses_nothing()
    {
        Assert.Null(Store().Save([Record("vechi")]).Problem);
        var store = Store();
        using (Held()) Assert.Contains("nu au fost citite", store.Load(setAsideDamaged: true).Problem);
        Assert.False(store.Loaded);

        var memory = new List<PendingSeal> { Record("nou") };
        var (problem, kept) = store.Save(memory);
        Assert.Null(problem);
        Assert.Equal(2, kept);
        Assert.True(store.Loaded);
        Assert.Equal(["vechi", "nou"], Texts(memory));             // the monitor gets the older record back, in front of its own
        Assert.True(memory[0].Restored);                           // so it is looked up in the audit before it is sealed
        Assert.False(memory[1].Restored);
        Assert.Equal(["vechi", "nou"], OnDisk());
    }

    [Fact]
    public void While_the_file_is_still_held_a_save_writes_nothing_and_says_so_and_the_next_one_keeps_both()
    {
        Assert.Null(Store().Save([Record("vechi")]).Problem);
        var before = File.ReadAllBytes(FilePath);
        var store = Store();
        var memory = new List<PendingSeal> { Record("nou") };
        using (Held())
        {
            store.Load(setAsideDamaged: true);
            var (problem, kept) = store.Save(memory);
            Assert.Contains("nu a putut fi citit", problem);
            Assert.Equal(0, kept);
            Assert.NotNull(store.Save([]).Problem);                // nothing waits in memory: the unread file is not deleted either
        }
        Assert.Single(memory);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
        Assert.Equal([PendingSealStore.FileName], Directory.GetFileSystemEntries(_dir).Select(Path.GetFileName));

        Assert.Null(store.Save(memory).Problem);
        Assert.Equal(["vechi", "nou"], OnDisk());
    }

    [Fact]
    public void A_save_without_any_load_reads_the_file_first_and_does_not_double_a_record()
    {
        var known = Record("vechi");
        Assert.Null(Store().Save([known]).Problem);
        var memory = new List<PendingSeal> { known, Record("nou") };
        Assert.Null(Store().Save(memory).Problem);
        Assert.Equal(["vechi", "nou"], Texts(memory));
        Assert.Equal(["vechi", "nou"], OnDisk());
    }

    [Fact]
    public void After_a_load_the_file_follows_the_records_in_memory()
    {
        Assert.Null(Store().Save([Record("vechi")]).Problem);
        var store = Store();
        var (entries, problem) = store.Load(setAsideDamaged: true);
        Assert.Equal("", problem);
        Assert.Equal(["vechi"], Texts(entries));
        Assert.Null(store.Save([Record("nou")]).Problem);          // the old one was sealed meanwhile: it does not come back
        Assert.Equal(["nou"], OnDisk());
        Assert.Null(store.Save([]).Problem);
        Assert.False(File.Exists(FilePath));
        Assert.Null(store.Save([Record("alt")]).Problem);          // the file is made again
        Assert.Equal(["alt"], OnDisk());
    }

    [Fact]
    public void A_file_found_damaged_at_the_second_try_is_set_aside_and_the_reason_is_kept_for_the_page()
    {
        File.WriteAllText(FilePath, "nu este json");
        var store = Store();
        using (Held()) store.Load(setAsideDamaged: true);
        var (problem, kept) = store.Save([Record("nou")]);
        Assert.Null(problem);
        Assert.Equal(1, kept);
        Assert.Contains("deteriorat", store.LoadProblem);
        Assert.Contains(Directory.GetFiles(_dir), f => f.Contains(".deteriorat-") && File.ReadAllText(f) == "nu este json");
        Assert.Equal(["nou"], OnDisk());
    }

    [Fact]
    public void A_damaged_file_that_was_only_looked_at_is_not_written_over_but_set_aside_at_the_save()
    {
        File.WriteAllText(FilePath, "nu este json");
        var store = Store();
        Assert.Contains("deteriorat", store.Load().Problem);       // a reader (the control report) sets nothing aside
        Assert.False(store.Loaded);
        Assert.True(File.Exists(FilePath));
        Assert.Null(store.Save([Record("nou")]).Problem);
        Assert.Contains(Directory.GetFiles(_dir), f => f.Contains(".deteriorat-"));
    }

    [Fact]
    public void A_folder_that_is_not_trusted_is_neither_read_nor_written()
    {
        Assert.Null(Store().Save([Record("vechi")]).Problem);
        var before = File.ReadAllBytes(FilePath);
        var store = Store(() => false);
        Assert.Contains("nu este protejat", store.Load(setAsideDamaged: true).Problem);
        var (problem, kept) = store.Save([Record("nou")]);
        Assert.Contains("nu este protejat", problem);
        Assert.Equal(0, kept);
        Assert.Equal(before, File.ReadAllBytes(FilePath));
    }
}
