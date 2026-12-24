using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// R18C-4: a hive of half a megabyte with 6,000 keys, one in the other, kept the library that looks for deleted keys busy for 98 s, and „Oprește” had no answer meanwhile. Such a hive is not
/// given to the library, the report says that the deleted keys were not looked for and why, and the wait for the library ends when the operator wants it to.
/// </summary>
public sealed class DeletedRegistryLimitsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_dellim_" + Guid.NewGuid().ToString("N"));
    public DeletedRegistryLimitsTests() => Directory.CreateDirectory(_dir);
    public void Dispose() => Directory.Delete(_dir, true);

    private static readonly DateTime LastWrite = new(2026, 9, 19, 14, 55, 1, DateTimeKind.Utc);
    private const string Stor = @"ControlSet001\Enum\USBSTOR\Disk&Ven_Acme&Prod_Stick&Rev_1.00";

    /// <summary>
    /// A hive with <paramref name="levels"/> keys, each inside the one before. Live keys hang together by the lists of subkeys, and here the parent written in each of them says „root”;
    /// deleted ones (free cells) hang together only by that parent.
    /// </summary>
    private string Nested(int levels, bool deleted)
    {
        const int Bin = 0x1000, Root = 0x20;
        var f = new byte[Bin + 0x100 + levels * 0x80 + 0x1000 & ~0xFFF];
        int end = Root;
        int Cell(byte[] payload, bool free)
        {
            int at = end, size = (payload.Length + 4 + 7) & ~7;
            BinaryPrimitives.WriteInt32LittleEndian(f.AsSpan(Bin + at), free ? size : -size);
            payload.CopyTo(f, Bin + at + 4);
            end += size;
            return at;
        }
        byte[] Key(string name, int parent, int flags)
        {
            var nk = new byte[0x4C + name.Length];
            "nk"u8.CopyTo(nk);
            BinaryPrimitives.WriteInt16LittleEndian(nk.AsSpan(2), (short)flags);
            BinaryPrimitives.WriteInt64LittleEndian(nk.AsSpan(4), LastWrite.ToFileTimeUtc());
            BinaryPrimitives.WriteInt32LittleEndian(nk.AsSpan(0x10), parent);
            foreach (var none in new[] { 0x1C, 0x20, 0x28, 0x2C, 0x30 }) BinaryPrimitives.WriteInt32LittleEndian(nk.AsSpan(none), -1);
            BinaryPrimitives.WriteInt16LittleEndian(nk.AsSpan(0x48), (short)name.Length);
            Encoding.ASCII.GetBytes(name).CopyTo(nk, 0x4C);
            return nk;
        }

        int above = Cell(Key("ROOT", 0, 0x2C), false);
        for (int i = 0; i < levels; i++)
        {
            int key = Cell(Key($"K{i:D4}", deleted ? above : Root, 0x20), deleted);
            if (!deleted)
            {
                var list = new byte[12];
                "lf"u8.CopyTo(list);
                list[2] = 1;
                BinaryPrimitives.WriteInt32LittleEndian(list.AsSpan(4), key);
                BinaryPrimitives.WriteInt32LittleEndian(f.AsSpan(Bin + above + 4 + 0x14), 1);
                BinaryPrimitives.WriteInt32LittleEndian(f.AsSpan(Bin + above + 4 + 0x1C), Cell(list, false));
            }
            above = key;
        }
        int bin = f.Length - Bin;
        BinaryPrimitives.WriteInt32LittleEndian(f.AsSpan(Bin + end), bin - end);   // the rest of the bin is one free cell
        "regf"u8.CopyTo(f);
        foreach (var (at, value) in new[] { (4, 1), (8, 1), (0x14, 1), (0x18, 5), (0x20, 1), (0x24, Root), (0x28, bin), (0x2C, 1) }) BinaryPrimitives.WriteInt32LittleEndian(f.AsSpan(at), value);
        "hbin"u8.CopyTo(f.AsSpan(Bin));
        BinaryPrimitives.WriteInt32LittleEndian(f.AsSpan(Bin + 8), bin);
        var path = Path.Combine(_dir, $"hive-{levels}-{deleted}");
        File.WriteAllBytes(path, f);
        return path;
    }

    private static EvidenceItem Item(string path, string type) => new() { EvidenceId = "EV-D", CaseId = "C", Source = type, SourceType = type, StoredPath = path };

    public static TheoryData<EvidenceParserBase, string, string, bool> Parsers()
    {
        var all = new TheoryData<EvidenceParserBase, string, string, bool>();
        foreach (var deleted in new[] { false, true })
        {
            all.Add(new UsbDevicesParser(), "system_hive", "SYSTEM", deleted);
            all.Add(new SoftwareHiveParser(), "software_hive", "SOFTWARE", deleted);
            all.Add(new UserHiveParser(), "ntuser_hive", "NTUSER", deleted);
        }
        return all;
    }

    [Theory]
    [MemberData(nameof(Parsers), DisableDiscoveryEnumeration = true)]
    public void A_hive_deeper_than_Windows_allows_is_not_searched_and_the_report_says_why(EvidenceParserBase parser, string type, string hive, bool deleted)
    {
        var path = Nested(3_000, deleted);
        var clock = Stopwatch.StartNew();
        var r = parser.Parse(Item(path, type), path, new ListSink(), default);

        var gap = Assert.Single(r.Gaps, g => g.Artifact == "Chei șterse din registry");
        Assert.StartsWith($"cheile șterse nu au fost căutate în hive-ul {hive}: are peste 512", gap.Reason);
        Assert.Contains("mai multe decât permite Windows", gap.Reason);
        Assert.Contains("nu înseamnă că nimic nu a fost șters", gap.Impact);
        Assert.NotEqual(EvidenceStatus.Failed, r.Status);   // the live keys of the same hive were read
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(8), $"{clock.Elapsed.TotalSeconds:F1} s");
    }

    [Theory]
    [InlineData(512, false, true)]
    [InlineData(513, false, false)]
    [InlineData(512, true, true)]
    [InlineData(513, true, false)]
    public void The_limit_is_the_one_of_Windows(int levels, bool deleted, bool searched)
    {
        var path = Nested(levels, deleted);
        if (searched) Assert.Empty(DeletedRegistryTraces.Read(path, "SYSTEM"));
        else Assert.Throws<DeletedRegistryTraces.NotLookedForException>(() => DeletedRegistryTraces.Read(path, "SYSTEM"));
    }

    [Fact]
    public void A_deleted_device_is_still_found_in_a_hive_with_as_many_levels_as_Windows_allows()
    {
        var root = new RegfBuilder.Key("ROOT", LastWrite);
        root.Sub(string.Join('\\', Enumerable.Repeat("n", 500)));
        foreach (var s in new[] { "AAA111&0", "BBB222&0" }) root.Sub($@"{Stor}\{s}");
        Assert.Equal("BBB222", Assert.Single(DeletedRegistryTraces.Read(WithoutLast(root, "BBB222&0", "SYSTEM"), "SYSTEM")).Serial);
    }

    /// <summary>P3-25: a deleted key of a user hive says whose profile it was in, as the live keys do, but not as the one who deleted it: the hive does not keep that.</summary>
    [Theory]
    [InlineData(@"C:\Users\operator.demo\NTUSER.DAT", "operator.demo")]
    [InlineData(@"E:\copii\NTUSER.DAT", null)]
    public void A_deleted_key_of_a_user_hive_names_the_profile_and_no_author(string original, string? account)
    {
        const string volume = "{11111111-2222-3333-4444-555555555555}";
        var root = new RegfBuilder.Key("ROOT", LastWrite);
        root.Sub(@"Software\Microsoft\Windows\CurrentVersion\Explorer\MountPoints2\" + volume);
        var path = WithoutLast(root, volume, "NTUSER.DAT");
        var sink = new ListSink();
        new UserHiveParser().Parse(new EvidenceItem { EvidenceId = "EV-D", CaseId = "C", Source = "ntuser_hive", SourceType = "ntuser_hive", StoredPath = path, OriginalPath = original }, path, sink, default);

        var deleted = Assert.Single(sink.Events, e => e.Source == DeletedRegistryTraces.EventSource);
        Assert.Equal(volume, deleted.Fields["VolumeGuid"]);
        Assert.Equal(account, deleted.Fields.GetValueOrDefault("Account"));
        Assert.Equal("", deleted.User);
    }

    /// <summary>
    /// The hive of <paramref name="root"/> after Windows deleted the key <paramref name="leaf"/>, the last one in the list of its parent: its cell is free and the list is one shorter. The rest
    /// of the bin becomes one free cell, as Windows writes it: the library does not accept the zeros the builder leaves there.
    /// </summary>
    private string WithoutLast(RegfBuilder.Key root, string leaf, string name)
    {
        const int Bin = 0x1000;
        var f = RegfBuilder.Build(root, name);
        int key = f.AsSpan().IndexOf(Encoding.ASCII.GetBytes(leaf)) - 0x4C, parent = Bin + 4 + BitConverter.ToInt32(f, key + 0x10), list = Bin + 4 + BitConverter.ToInt32(f, parent + 0x1C);
        BinaryPrimitives.WriteInt32LittleEndian(f.AsSpan(key - 4), -BitConverter.ToInt32(f, key - 4));
        BinaryPrimitives.WriteInt32LittleEndian(f.AsSpan(parent + 0x14), BitConverter.ToInt32(f, parent + 0x14) - 1);
        BinaryPrimitives.WriteInt16LittleEndian(f.AsSpan(list + 2), (short)(BitConverter.ToInt16(f, list + 2) - 1));
        int end = Bin + 0x20;
        while (end < f.Length && BitConverter.ToInt32(f, end) is var size && size != 0) end += Math.Abs(size);
        if (end < f.Length) BinaryPrimitives.WriteInt32LittleEndian(f.AsSpan(end), f.Length - end);
        var path = Path.Combine(_dir, name);
        File.WriteAllBytes(path, f);
        return path;
    }

    [Fact]
    public void A_stopped_analysis_does_not_wait_for_the_library()
    {
        using var stop = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        try
        {
            var clock = Stopwatch.StartNew();
            // the work does not look at the token, as the library does not
            Assert.ThrowsAny<OperationCanceledException>(() => DeletedRegistryTraces.Within(TimeSpan.FromMinutes(1), _ => { stop.Cancel(); return release.Wait(TimeSpan.FromMinutes(1)); }, stop.Token));
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"{clock.Elapsed.TotalSeconds:F1} s");

            Assert.Throws<DeletedRegistryTraces.NotLookedForException>(() => DeletedRegistryTraces.Within(TimeSpan.FromMilliseconds(50), _ => release.Wait(TimeSpan.FromMinutes(1)), default));
        }
        finally { release.Set(); }

        Assert.Equal("stricat", Assert.Throws<InvalidDataException>(() => DeletedRegistryTraces.Within<int>(TimeSpan.FromMinutes(1), _ => throw new InvalidDataException("stricat"), default)).Message);
        var path = Nested(3, false);
        Assert.ThrowsAny<OperationCanceledException>(() => DeletedRegistryTraces.Read(path, "SYSTEM", stop.Token));
        Assert.StartsWith("Oprit de utilizator", new UsbDevicesParser().Parse(Item(path, "system_hive"), path, new ListSink(), stop.Token).Error);
    }
}
