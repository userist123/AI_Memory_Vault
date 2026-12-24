using System.Buffers.Binary;
using System.Text;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.RemoteTools;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using static LogAnalyzer.Dfir.Tests.Synthetic.ShellItemBuilder;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// E7 slice 2: live collection of NTUSER.DAT / UsrClass.dat (VSS copy through a fake esentutl) and $Recycle.Bin\&lt;SID&gt;\$I* on a synthetic volume
/// in a temp folder, then the production pipeline parsing what was collected. Every probe of the slice 2 probe list has a test here; real VSS is not
/// used (the copy delegate and the shadow-copy list are the seams).
/// </summary>
public sealed class UserArtifactsCollectorTests : IDisposable
{
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
    private const string Sid2 = "S-1-5-21-1111111111-2222222222-3333333333-1002";
    private static readonly DateTime T0 = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime T1 = new(2026, 9, 2, 9, 30, 15, DateTimeKind.Utc);
    private static readonly DateTime Deleted = new(2026, 9, 10, 8, 30, 0, DateTimeKind.Utc);
    private const uint End = 0xFFFFFFFF;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ladfir_e7c_" + Guid.NewGuid().ToString("N"));
    private readonly string _vol, _profile;
    private readonly CaseWorkspace _ws;
    private readonly List<(string Src, string Dest)> _copies = [];

    public UserArtifactsCollectorTests()
    {
        Directory.CreateDirectory(_dir);
        _vol = Path.Combine(_dir, "vol");
        _profile = Path.Combine(_vol, "Users", "test");
        _ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "e7-colectare", TestScopes.Valid());
    }

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    // ---- synthetic station ----

    private static byte[] UsrClass()
    {
        var root = new RegfBuilder.Key("ROOT", T0);
        var bag = root.Sub(@"Local Settings\Software\Microsoft\Windows\Shell\BagMRU");
        bag.Value("0", RegfBuilder.Binary, List(Root(ThisPc)));
        bag.Value("MRUListEx", RegfBuilder.Binary, Mru(0, End));
        return RegfBuilder.Build(root, "UsrClass.dat");
    }

    private static byte[] NtUser()
    {
        var root = new RegfBuilder.Key("ROOT", T0);
        var rd = root.Sub(@"Software\Microsoft\Windows\CurrentVersion\Explorer\RecentDocs");
        byte[] recent = [.. Encoding.Unicode.GetBytes("raport.docx"), 0, 0, .. List(FileEntry(0x32, "raport.docx", 100, new DateTime(2026, 8, 20, 10, 0, 2)))];
        rd.Value("0", RegfBuilder.Binary, recent);
        rd.Value("MRUListEx", RegfBuilder.Binary, Mru(0, End));
        return RegfBuilder.Build(root, "NTUSER.DAT");
    }

    private static byte[] InfoV2(string path, long size = 7654321)
    {
        var text = Encoding.Unicode.GetBytes(path + "\0");
        var d = new byte[28 + text.Length];
        BinaryPrimitives.WriteInt64LittleEndian(d, 2);
        BinaryPrimitives.WriteInt64LittleEndian(d.AsSpan(8), size);
        BinaryPrimitives.WriteInt64LittleEndian(d.AsSpan(16), Deleted.ToFileTimeUtc());
        BinaryPrimitives.WriteInt32LittleEndian(d.AsSpan(24), path.Length + 1);
        text.CopyTo(d, 28);
        return d;
    }

    private void Profile(string profileDir, bool usrClass = true)
    {
        Directory.CreateDirectory(profileDir);
        File.WriteAllBytes(Path.Combine(profileDir, "NTUSER.DAT"), NtUser());
        if (!usrClass) return;
        var w = Path.Combine(profileDir, "AppData", "Local", "Microsoft", "Windows");
        Directory.CreateDirectory(w);
        File.WriteAllBytes(Path.Combine(w, "UsrClass.dat"), UsrClass());
    }

    private string RecycleDir(string sid)
    {
        var d = Path.Combine(_vol, "$Recycle.Bin", sid);
        Directory.CreateDirectory(d);
        return d;
    }

    private string Info(string sid, string id, string original, int rLength = -1)
    {
        var d = RecycleDir(sid);
        var p = Path.Combine(d, "$I" + id);
        File.WriteAllBytes(p, InfoV2(original));
        if (rLength >= 0) File.WriteAllBytes(Path.Combine(d, "$R" + id), new byte[rLength]);
        return p;
    }

    private VssCopyResult FakeVss(string src, string dest, string logDir, string label, CancellationToken ct)
    {
        _copies.Add((src, dest));
        File.Copy(src, dest);
        return new VssCopyResult(0, $"esentutl.exe /y {src} /vss /d {dest}");
    }

    private UserArtifactsCollector Collector(IReadOnlyList<UserProfileEntry>? profiles = null, Func<string, string, string, string, CancellationToken, VssCopyResult>? vss = null,
        Func<IReadOnlySet<string>?>? shadows = null, Func<string, byte[]>? readInfo = null, int maxProfiles = UserArtifactsCollector.DefaultMaxProfiles,
        int maxPerSid = UserArtifactsCollector.DefaultMaxInfoPerSid, int maxTotal = UserArtifactsCollector.DefaultMaxInfoTotal, IReadOnlyList<UserArtifactsCollector.RemoteToolFolder>? remoteFolders = null) =>
        // the system folders of the remote tools (ProgramData, Program Files) are never read from the real machine in a test: none unless the test gives them
        new(() => profiles ?? [new UserProfileEntry(Sid, _profile)], () => [_vol + Path.DirectorySeparatorChar], vss ?? FakeVss,
            shadows ?? (() => new HashSet<string>()), readInfo, () => remoteFolders ?? [], maxProfiles, maxPerSid, maxTotal,
            transcriptPolicyDirs: () => []);   // never the transcription policy of the real machine

    private CollectorOutcome Collect(UserArtifactsCollector c, bool elevated = true, CancellationToken ct = default) =>
        c.Collect(new CollectorContext { Case = _ws, IsElevated = elevated }, ct);

    private static bool MakeJunction(string link, string target)
    {
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = System.Diagnostics.Process.Start(psi)!;
        p.WaitForExit(10000);
        return p.ExitCode == 0 && Directory.Exists(link);
    }

    // ---- placement and end to end ----

    [Fact]
    public void Collector_is_in_the_full_profile_only_and_in_the_production_list()
    {
        var c = new UserArtifactsCollector();
        Assert.Equal(CollectionProfile.FullForensic, c.Profiles);
        Assert.True(c.RequiresElevation);
        Assert.Contains(InvestigationPipeline.AllCollectors, x => x is UserArtifactsCollector);
        Assert.DoesNotContain(InvestigationPipeline.AllCollectors.Where(x => (x.Profiles & CollectionProfile.Standard) != 0), x => x is UserArtifactsCollector);
        Assert.Equal(RecycleBinInfoParser.CollectedBy, c.Name);
    }

    [Fact]
    public void Collected_hives_and_info_files_are_parsed_by_the_production_pipeline()
    {
        Profile(_profile);
        Info(Sid, "AB12CD.docx", @"C:\Users\test\Documents\plan.docx", rLength: 5);
        Info(Sid, "EF34GH.txt", @"C:\Users\test\Documents\note.txt");

        var o = Collect(Collector());

        Assert.Equal(EvidenceStatus.Success, o.Status);
        Assert.Empty(o.Errors);
        Assert.Equal(["ntuser_hive", "recycle_info", "recycle_info", "usrclass_hive"], o.Evidence.Select(e => e.SourceType).Order().ToArray());
        Assert.Equal(2, _copies.Count);                                               // the two hives went through the VSS copy, the $I files did not
        foreach (var e in o.Evidence)
        {
            Assert.Contains(Sid, e.Notes);
            Assert.Equal(Hashing.Sha256File(_ws.FullPath(e.StoredPath)), e.Sha256);  // SHA-256 at collection, of the copy
            Assert.Equal(RecycleBinInfoParser.CollectedBy, e.Collector);
        }
        Assert.Contains(o.Commands, c => c.Contains("/vss") && c.Contains("NTUSER.DAT"));
        // $R content is never copied into the case
        Assert.Empty(Directory.EnumerateFiles(_ws.Root, "$R*", SearchOption.AllDirectories));

        var r = new InvestigationPipeline().Run(_ws, CollectionProfile.FullForensic, collect: false);
        string ParserOf(string type) => r.Parsing.Single(p => p.EvidenceId == o.Evidence.Single(e => e.SourceType == type).EvidenceId).Parser;
        Assert.Equal("UserHiveParser", ParserOf("ntuser_hive"));
        Assert.Equal("ShellBagsParser", ParserOf("usrclass_hive"));
        var bins = r.Parsing.Where(p => o.Evidence.Any(e => e.SourceType == "recycle_info" && e.EvidenceId == p.EvidenceId)).ToList();
        Assert.Equal(2, bins.Count);
        Assert.All(bins, p => { Assert.Equal("RecycleBinInfoParser", p.Parser); Assert.Equal(EvidenceStatus.Success, p.Status); });

        var plan = r.Timeline.Single(e => e.Source == "RecycleBin" && e.Path.EndsWith("plan.docx"));
        Assert.Equal("present", plan.Fields["RContent"]);                            // recorded at collection, though $R is not in the case
        Assert.Equal("5", plan.Fields["RSize"]);
        Assert.Equal(Sid, plan.Fields["OwnerSid"]);
        Assert.Contains("la colectare", plan.Summary);
        var note = r.Timeline.Single(e => e.Source == "RecycleBin" && e.Path.EndsWith("note.txt"));
        Assert.Equal("absent", note.Fields["RContent"]);
        Assert.Contains(r.Timeline, e => e.Source == "RecentDocs");
        Assert.Contains(r.Timeline, e => e.EvidenceId == o.Evidence.Single(x => x.SourceType == "usrclass_hive").EvidenceId);
    }

    [Fact]
    public void An_imported_item_does_not_trust_a_collection_note()
    {
        var item = new EvidenceItem { EvidenceId = "E", CaseId = "C", Source = "s", SourceType = "recycle_info", Collector = "Import", AcquisitionMethod = "imported", Notes = RecycleBinInfoParser.RNote("present", 9) };
        Assert.Null(RecycleBinInfoParser.CollectedRState(item));
        var collected = new EvidenceItem { EvidenceId = "E", CaseId = "C", Source = "s", SourceType = "recycle_info", Collector = RecycleBinInfoParser.CollectedBy, AcquisitionMethod = "acquired", Notes = "x. " + RecycleBinInfoParser.RNote("present", 9) };
        Assert.Equal(("present", "9"), RecycleBinInfoParser.CollectedRState(collected));
    }

    // ---- Notepad TabState ----

    private static byte[] NotepadFixture(string id) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Corpus", "NotepadTabState", id + ".bin"));

    private string TabDir(string profile)
    {
        var d = Path.Combine([profile, .. UserArtifactsCollector.NotepadTabStateRelative]);
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void Notepad_tab_files_are_collected_and_parsed_by_the_production_pipeline()
    {
        Profile(_profile);
        var tabs = TabDir(_profile);
        File.WriteAllBytes(Path.Combine(tabs, "0e735e0a-8148-44fb-8cea-7e15f4caa644.bin"), NotepadFixture("0e735e0a-8148-44fb-8cea-7e15f4caa644"));
        File.WriteAllBytes(Path.Combine(tabs, "13aa65cf-6a0d-48a7-8f5c-e6ac4be9bafc.0.bin"), NotepadFixture("13aa65cf-6a0d-48a7-8f5c-e6ac4be9bafc"));
        File.WriteAllText(Path.Combine(tabs, "readme.txt"), "not a tab");                       // only *.bin is taken

        var o = Collect(Collector());

        Assert.Empty(o.Errors);
        var tabEvidence = o.Evidence.Where(e => e.SourceType == NotepadTabStateParser.SourceTypeName).ToList();
        Assert.Equal(2, tabEvidence.Count);
        Assert.All(tabEvidence, e => { Assert.Contains(Sid, e.Notes); Assert.Equal(Hashing.Sha256File(_ws.FullPath(e.StoredPath)), e.Sha256); });
        Assert.Equal(2, _copies.Count);                                                       // direct copy: only the two hives used VSS

        var r = new InvestigationPipeline().Run(_ws, CollectionProfile.FullForensic, collect: false);
        Assert.All(tabEvidence, e => Assert.Equal("NotepadTabStateParser", r.Parsing.Single(p => p.EvidenceId == e.EvidenceId).Parser));
        var events = r.Timeline.Where(e => e.Source == NotepadTabStateParser.EventSource).ToList();
        Assert.Equal(2, events.Count);
        Assert.Contains(events, e => e.Fields["Saved File Path"] == @"C:\LA\np\salvat-test.txt" && e.Fields["Copy Index"] == "0");
        Assert.Contains(events, e => e.Fields["Content"].Contains("fila noua nesalvata"));
    }

    [Fact]
    public void A_missing_TabState_folder_is_not_an_error()
    {
        Profile(_profile);
        var o = Collect(Collector());
        Assert.Empty(o.Errors);
        Assert.DoesNotContain(o.Evidence, e => e.SourceType == NotepadTabStateParser.SourceTypeName);
    }

    [Fact]
    public void Notepad_collection_stops_at_the_file_cap_and_skips_oversize_files()
    {
        Profile(_profile);
        var tabs = TabDir(_profile);
        for (int i = 0; i < UserArtifactsCollector.MaxNotepadFilesPerProfile + 3; i++)
            File.WriteAllBytes(Path.Combine(tabs, $"{Guid.NewGuid()}.bin"), [0x4E, 0x50, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0]);
        File.WriteAllBytes(Path.Combine(tabs, "00000000-0000-0000-0000-000000000000.bin"), new byte[UserArtifactsCollector.MaxNotepadFileBytes + 1]);   // sorts first

        var o = Collect(Collector());

        Assert.Equal(UserArtifactsCollector.MaxNotepadFilesPerProfile, o.Evidence.Count(e => e.SourceType == NotepadTabStateParser.SourceTypeName));
        Assert.Contains(o.Errors, e => e.Contains("00000000-0000-0000-0000-000000000000.bin") && e.Contains("necopiat"));
        Assert.Contains(o.Errors, e => e.Contains("limita de 500"));
    }

    [Fact]
    public void A_TabState_folder_behind_a_junction_is_not_followed()
    {
        Profile(_profile);
        var target = Path.Combine(_dir, "elsewhere");
        Directory.CreateDirectory(target);
        File.WriteAllBytes(Path.Combine(target, "0e735e0a-8148-44fb-8cea-7e15f4caa644.bin"), NotepadFixture("0e735e0a-8148-44fb-8cea-7e15f4caa644"));
        var link = Path.Combine([_profile, .. UserArtifactsCollector.NotepadTabStateRelative]);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        if (!MakeJunction(link, target)) return;                                               // junctions not available here

        var o = Collect(Collector());

        Assert.DoesNotContain(o.Evidence, e => e.SourceType == NotepadTabStateParser.SourceTypeName);
        Assert.Contains(o.Errors, e => e.Contains("Notepad TabState") && e.Contains("reparse point"));
        Directory.Delete(link);
    }

    [Fact]
    public void A_locked_tab_file_is_copied_from_the_snapshot()
    {
        Profile(_profile);
        var tabs = TabDir(_profile);
        var locked = Path.Combine(tabs, "0e735e0a-8148-44fb-8cea-7e15f4caa644.bin");
        File.WriteAllBytes(locked, NotepadFixture("0e735e0a-8148-44fb-8cea-7e15f4caa644"));
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var snapshotCopies = new List<string>();
        VssCopyResult Vss(string src, string dest, string logDir, string label, CancellationToken ct)
        {
            if (!src.EndsWith(".bin", StringComparison.OrdinalIgnoreCase)) { File.Copy(src, dest); return new VssCopyResult(0, "esentutl hive"); }
            snapshotCopies.Add(src);
            File.WriteAllBytes(dest, NotepadFixture("0e735e0a-8148-44fb-8cea-7e15f4caa644"));
            return new VssCopyResult(0, $"esentutl.exe /y {src} /vss /d {dest}");
        }

        var o = Collect(Collector(vss: Vss));

        Assert.Empty(o.Errors);
        Assert.Single(snapshotCopies);
        Assert.Single(o.Evidence, e => e.SourceType == NotepadTabStateParser.SourceTypeName && e.Notes.Contains("copia de umbră"));
    }

    // ---- remote-access tool session logs ----

    private string ToolDir(string tool)
    {
        var d = Path.Combine(_profile, "AppData", "Roaming", tool);
        Directory.CreateDirectory(d);
        return d;
    }

    private static string RtCorpus(string rel) => Path.Combine(AppContext.BaseDirectory, "Corpus", "RemoteToolLogs", rel);

    private UserArtifactsCollector.RemoteToolFolder[] SystemFolders(out string programData, out string programFiles)
    {
        programData = Path.Combine(_vol, "ProgramData", "AnyDesk");
        programFiles = Path.Combine(_vol, "Program Files", "TeamViewer");
        Directory.CreateDirectory(programData);
        Directory.CreateDirectory(programFiles);
        return
        [
            new("ProgramData", "AnyDesk", programData, ["connection_trace.txt", "ad_svc.trace"]),
            new("ProgramFiles", "TeamViewer", programFiles, ["Connections_incoming.txt"]),
        ];
    }

    [Fact]
    public void Remote_tool_session_logs_are_collected_from_profiles_and_system_folders_and_parsed_by_the_production_pipeline()
    {
        Profile(_profile);
        File.Copy(RtCorpus(@"anydesk_TEST\connection_trace.txt"), Path.Combine(ToolDir("AnyDesk"), "connection_trace.txt"));
        File.Copy(RtCorpus(@"anydesk_TEST\ad_svc.trace"), Path.Combine(ToolDir("AnyDesk"), "ad.trace"));
        File.Copy(RtCorpus(@"teamviewer_TEST\Connections_incoming.txt"), Path.Combine(ToolDir("TeamViewer"), "Connections.txt"));
        var system = SystemFolders(out var pd, out var pf);
        File.Copy(RtCorpus(@"anydesk_TEST\connection_trace.txt"), Path.Combine(pd, "connection_trace.txt"));       // same name as the user's: both must be kept
        File.Copy(RtCorpus(@"anydesk_TEST\ad_svc.trace"), Path.Combine(pd, "ad_svc.trace"));
        File.Copy(RtCorpus(@"teamviewer_TEST\Connections_incoming.txt"), Path.Combine(pf, "Connections_incoming.txt"));

        var o = Collect(Collector(remoteFolders: system));

        Assert.Empty(o.Errors);
        var logs = o.Evidence.Where(e => RemoteToolLogFormats.IsKnown(e.SourceType)).ToList();
        Assert.Equal(6, logs.Count);
        Assert.Equal(2, logs.Count(e => e.SourceType == AnyDeskConnectionTraceParser.SourceTypeName));
        Assert.Equal(2, logs.Count(e => e.SourceType == AnyDeskTraceParser.SourceTypeName));
        Assert.Equal(2, logs.Count(e => e.SourceType == TeamViewerConnectionsParser.SourceTypeName));
        Assert.All(logs, e => { Assert.Equal(Hashing.Sha256File(_ws.FullPath(e.StoredPath)), e.Sha256); Assert.Contains("ora locală", e.Notes); });
        Assert.Contains(logs, e => e.Notes.Contains(Sid) && e.Notes.Contains("connection_trace.txt"));
        Assert.Contains(logs, e => e.Notes.Contains("ProgramData") && e.Notes.Contains("ad_svc.trace"));
        // the file name is kept exactly (it names the format), each place in a folder of its own
        Assert.All(logs, e => Assert.NotNull(RemoteToolLogFormats.ByName(Path.GetFileName(_ws.FullPath(e.StoredPath)))));
        Assert.Equal(6, logs.Select(e => _ws.FullPath(e.StoredPath)).Distinct().Count());
        Assert.Equal(2, _copies.Count);                                                    // direct copies: only the two hives used VSS

        var r = new InvestigationPipeline().Run(_ws, CollectionProfile.FullForensic, collect: false);
        Assert.All(logs, e => Assert.Contains(r.Parsing, p => p.EvidenceId == e.EvidenceId && p.Parser is "AnyDeskConnectionTraceParser" or "AnyDeskTraceParser" or "TeamViewerConnectionsParser"));
        Assert.Equal(8, r.Timeline.Count(e => e.Source == AnyDeskConnectionTraceParser.EventSource));       // 4 rows x 2 files
        Assert.Equal(16, r.Timeline.Count(e => e.Source == AnyDeskTraceParser.EventSource));                 // 8 session lines x 2 files
        Assert.Equal(4, r.Timeline.Count(e => e.Source == TeamViewerConnectionsParser.EventSource));
        Assert.Contains(r.Findings, f => f.RuleId == "REMOTE-TOOL-EXECUTED" && f.Title.Contains("AnyDesk") && f.Description.Contains("999000111"));
        Assert.Contains(r.Findings, f => f.RuleId == "REMOTE-TOOL-EXECUTED" && f.Title.Contains("TeamViewer"));
    }

    [Fact]
    public void TeamViewer_main_logs_are_collected_by_pattern_from_the_profile_and_Program_Files_and_the_look_alikes_are_not()
    {
        Profile(_profile);
        var tvUser = ToolDir("TeamViewer");
        var sample = RtCorpus(@"teamviewer_TEST\TeamViewer15_Logfile.log");
        File.Copy(sample, Path.Combine(tvUser, "TeamViewer15_Logfile.log"));
        File.Copy(sample, Path.Combine(tvUser, "TeamViewer15_Logfile_OLD.log"));
        File.Copy(sample, Path.Combine(tvUser, "MyTeamViewer15_Logfile.log"));      // not a TeamViewer name: not collected
        File.Copy(sample, Path.Combine(tvUser, "TeamViewer15_Logfile.txt"));
        var system = SystemFolders(out _, out var pf);
        File.Copy(sample, Path.Combine(pf, "TeamViewer14_Logfile.log"));

        var o = Collect(Collector(remoteFolders: system));

        Assert.Empty(o.Errors);
        var logs = o.Evidence.Where(e => e.SourceType == TeamViewerLogfileParser.SourceTypeName).ToList();
        Assert.Equal(3, logs.Count);
        Assert.Equal(["TeamViewer14_Logfile.log", "TeamViewer15_Logfile.log", "TeamViewer15_Logfile_OLD.log"],
            logs.Select(e => Path.GetFileName(_ws.FullPath(e.StoredPath))).Order(StringComparer.Ordinal).ToArray());
        Assert.All(logs, e => Assert.Equal(Hashing.Sha256File(_ws.FullPath(e.StoredPath)), e.Sha256));
        Assert.Contains(logs, e => e.Notes.Contains("ProgramFiles"));
        Assert.Equal(64L * 1024 * 1024, UserArtifactsCollector.MaxRemoteToolLogBytes("TeamViewer15_Logfile.log"));
    }

    [Fact]
    public void RustDesk_logs_are_collected_per_folder_newest_30_only_with_the_service_profile_and_the_look_alikes_are_not()
    {
        Profile(_profile);
        var sample = RtCorpus(@"rustdesk_TEST\rustdesk_rCURRENT.log");
        var log = Path.Combine(_profile, "AppData", "Roaming", "RustDesk", "log");
        var server = Path.Combine(log, "server");
        var cm = Path.Combine(log, "cm");
        foreach (var d in new[] { log, server, cm }) Directory.CreateDirectory(d);
        File.Copy(sample, Path.Combine(log, "rustdesk_rCURRENT.log"));
        // 40 rotated files, the oldest 11 (January 1-11) are over the limit of 30 per folder together with rCURRENT
        for (int i = 0; i < 40; i++)
            File.Copy(sample, Path.Combine(log, i < 28 ? $"rustdesk_r2026-01-{i + 1:00}_10-00-00.log" : $"rustdesk_r2026-02-{i - 27:00}_10-00-00.log"));
        File.Copy(sample, Path.Combine(server, "RustDesk_rCurrent.log"));            // another capitalisation of the same name
        File.Copy(sample, Path.Combine(server, "rustdesk_rCURRENT.txt"));            // not RustDesk names: not collected
        File.Copy(sample, Path.Combine(server, "myrustdesk_rCURRENT.log"));
        File.Copy(sample, Path.Combine(server, "notes.log"));
        File.WriteAllBytes(Path.Combine(cm, "rustdesk_rCURRENT.log"), []);           // empty: skipped, not an error
        var svc = Path.Combine(_vol, "Windows", "ServiceProfiles", "LocalService", "AppData", "Roaming", "RustDesk", "log");
        Directory.CreateDirectory(svc);
        File.Copy(sample, Path.Combine(svc, "rustdesk_rCURRENT.log"));

        var o = Collect(Collector(remoteFolders: [new("LocalService", "RustDesk", svc, [], "log")]));

        Assert.Empty(o.Errors);
        var logs = o.Evidence.Where(e => e.SourceType == RustDeskLogParser.SourceTypeName).ToList();
        Assert.Equal(32, logs.Count);                                                   // 30 + 1 (server) + 1 (service profile)
        var byDir = logs.GroupBy(e => Path.GetDirectoryName(_ws.FullPath(e.StoredPath))!).ToList();
        Assert.Equal(3, byDir.Count);
        Assert.Equal([1, 1, 30], byDir.Select(g => g.Count()).Order().ToArray());
        var names = logs.Select(e => Path.GetFileName(_ws.FullPath(e.StoredPath))).ToList();
        Assert.Contains("rustdesk_rCURRENT.log", names);
        Assert.Contains("rustdesk_r2026-02-12_10-00-00.log", names);
        Assert.Contains("rustdesk_r2026-01-12_10-00-00.log", names);                    // the 29th newest rotated file
        Assert.DoesNotContain("rustdesk_r2026-01-11_10-00-00.log", names);              // the first one over the limit
        Assert.DoesNotContain("rustdesk_r2026-01-01_10-00-00.log", names);
        Assert.Contains("RustDesk_rCurrent.log", names);
        Assert.DoesNotContain(names, n => n is "rustdesk_rCURRENT.txt" or "myrustdesk_rCURRENT.log" or "notes.log");
        Assert.All(logs, e => Assert.Equal(Hashing.Sha256File(_ws.FullPath(e.StoredPath)), e.Sha256));
        Assert.Contains(logs, e => e.Notes.Contains("LocalService"));
        Assert.Equal(64L * 1024 * 1024, UserArtifactsCollector.MaxRemoteToolLogBytes("rustdesk_rCURRENT.log"));

        // the production pipeline parses them with the RustDesk parser and the sessions reach REMOTE-TOOL-EXECUTED
        var r = new InvestigationPipeline().Run(_ws, CollectionProfile.FullForensic, collect: false);
        Assert.All(logs, e => Assert.Contains(r.Parsing, p => p.EvidenceId == e.EvidenceId && p.Parser == "RustDeskLogParser"));
        Assert.Equal(32 * 6, r.Timeline.Count(e => e.Source == RustDeskLogParser.EventSource));   // 4 sessions + 2 FileRead rows per sample
        Assert.Contains(r.Findings, f => f.RuleId == "REMOTE-TOOL-EXECUTED" && f.Title.Contains("RustDesk"));
    }

    [Fact]
    public void A_RustDesk_cm_log_is_collected_parsed_and_its_transfers_reach_REMOTE_TOOL_EXECUTED()
    {
        Profile(_profile);
        var cm = Path.Combine(_profile, "AppData", "Roaming", "RustDesk", "log", "cm");
        Directory.CreateDirectory(cm);
        File.Copy(RtCorpus(@"rustdesk_TEST\cm\rustdesk_rCURRENT.log"), Path.Combine(cm, "rustdesk_rCURRENT.log"));

        var o = Collect(Collector());

        Assert.Empty(o.Errors);
        var logs = o.Evidence.Where(e => e.SourceType == RustDeskLogParser.SourceTypeName).ToList();
        var one = Assert.Single(logs);
        Assert.Contains(Path.Combine("log", "cm"), _ws.FullPath(one.StoredPath), StringComparison.OrdinalIgnoreCase);
        var r = new InvestigationPipeline().Run(_ws, CollectionProfile.FullForensic, collect: false);
        Assert.Contains(r.Parsing, p => p.EvidenceId == one.EvidenceId && p.Parser == "RustDeskLogParser");
        Assert.Equal(3, r.Timeline.Count(e => e.Source == RustDeskLogParser.EventSource && e.Fields.TryGetValue("Kind", out var k) && k == "FileWrite"));
        var f = Assert.Single(r.Findings, x => x.RuleId == "REMOTE-TOOL-EXECUTED" && x.Title.Contains("RustDesk"));
        Assert.Contains("3 scrise pe stație (primite de la distanță)", f.Description);
    }

    [Fact]
    public void RustDesk_selection_always_takes_rCURRENT_and_the_newest_whatever_the_order_and_the_size_of_the_folder()
    {
        var dir = Path.Combine(_vol, "bigfolder");
        Directory.CreateDirectory(dir);
        // 20,500 rotated files (more than the old enumeration cut of 20,000): in a name-ordered folder rCURRENT and the newest names are read LAST
        for (int i = 0; i < 20_500; i++)
            File.WriteAllBytes(Path.Combine(dir, $"rustdesk_r{2000 + i / 366:0000}-{1 + i % 12:00}-{1 + i % 28:00}_{i % 24:00}-{i % 60:00}-{(i * 7) % 60:00}.log"), []);
        File.WriteAllBytes(Path.Combine(dir, "rustdesk_rCURRENT.log"), []);
        File.WriteAllBytes(Path.Combine(dir, "not_a_rustdesk.log"), []);
        var picked = UserArtifactsCollector.RustDeskLogsOf(dir);
        Assert.Equal(UserArtifactsCollector.MaxRustDeskLogsPerFolder, picked.Count);
        Assert.Equal("rustdesk_rCURRENT.log", picked[0]);
        var rotated = Directory.EnumerateFiles(dir, "rustdesk_r2*.log").Select(Path.GetFileName).OfType<string>().ToList();
        var expected = rotated.OrderByDescending(n => n.Substring(10, 19), StringComparer.Ordinal).Take(UserArtifactsCollector.MaxRustDeskLogsPerFolder - 1).ToList();
        Assert.Equal(expected, picked.Skip(1).ToList());                              // newest first, independent of the enumeration order
        // a folder with a copy of the current file and a few rotated ones: the current ones come first and all are kept
        var small = Path.Combine(_vol, "smallfolder");
        Directory.CreateDirectory(small);
        foreach (var n in new[] { "rustdesk_rCURRENT.log", "RustDesk_rCurrent_1.log", "rustdesk_r2026-01-01_00-00-00.log", "rustdesk_r2026-03-01_00-00-00.log" })
            File.WriteAllBytes(Path.Combine(small, n), [1]);
        Assert.Equal(["rustdesk_rCURRENT.log", "RustDesk_rCurrent_1.log", "rustdesk_r2026-03-01_00-00-00.log", "rustdesk_r2026-01-01_00-00-00.log"], UserArtifactsCollector.RustDeskLogsOf(small));
    }

    [Fact]
    public void A_folder_listed_both_as_a_profile_folder_and_as_a_system_folder_is_read_once()
    {
        // lab 2026-11-16: the LocalService profile is a ProfileList row (S-1-5-19) AND an explicit system folder; the same RustDesk log was copied twice
        Profile(_profile);
        var server = Path.Combine(_profile, "AppData", "Roaming", "RustDesk", "log", "server");
        Directory.CreateDirectory(server);
        File.Copy(RtCorpus(@"rustdesk_TEST\rustdesk_rCURRENT.log"), Path.Combine(server, "rustdesk_rCURRENT.log"));
        var o = Collect(Collector(remoteFolders: [new UserArtifactsCollector.RemoteToolFolder("LocalService", "RustDesk", server + Path.DirectorySeparatorChar, [])]));
        Assert.Single(o.Evidence, e => e.SourceType == RemoteToolLogFormats.RustDeskLog);
    }

    [Fact]
    public void Decoys_named_like_the_current_RustDesk_log_cannot_hide_it()
    {
        // review r2 2026-11-16: 30 decoys "rustdesk_rcurrent!NN.log" sort before "rustdesk_rCURRENT.log" and filled the cap before the name check
        var dir = Path.Combine(_vol, "decoys");
        Directory.CreateDirectory(dir);
        for (int i = 0; i < 40; i++) File.WriteAllBytes(Path.Combine(dir, $"rustdesk_rcurrent!{i:00}.log"), [1]);
        File.WriteAllBytes(Path.Combine(dir, "rustdesk_rCURRENT.log"), [1]);
        File.WriteAllBytes(Path.Combine(dir, "rustdesk_r2026-01-01_00-00-00.log"), [1]);
        var picked = UserArtifactsCollector.RustDeskLogsOf(dir);
        Assert.Equal("rustdesk_rCURRENT.log", picked[0]);
        Assert.Contains("rustdesk_r2026-01-01_00-00-00.log", picked);
        Assert.DoesNotContain(picked, n => n.Contains('!'));
    }

    [Fact]
    public void The_standard_profile_reads_the_session_logs_through_its_own_collector_and_exactly_one_collector_reads_them_per_profile()
    {
        // 2026-11-15: before, only "Completă" read the session logs, so a standard investigation silently had no session evidence
        var c = new RemoteToolLogsCollector();
        Assert.Equal(CollectionProfile.Standard, c.Profiles);
        Assert.True(c.RequiresElevation);
        foreach (var profile in new[] { CollectionProfile.Standard, CollectionProfile.FullForensic })
            Assert.Single(InvestigationPipeline.AllCollectors.Where(x => (x.Profiles & profile) != 0), x => x is RemoteToolLogsCollector or UserArtifactsCollector);
        Assert.DoesNotContain(InvestigationPipeline.AllCollectors.Where(x => (x.Profiles & CollectionProfile.Quick) != 0), x => x is RemoteToolLogsCollector or UserArtifactsCollector);
    }

    [Fact]
    public void The_logs_only_collector_copies_the_session_logs_and_nothing_else_and_needs_administrator_rights()
    {
        Profile(_profile);
        File.Copy(RtCorpus(@"anydesk_TEST\connection_trace.txt"), Path.Combine(ToolDir("AnyDesk"), "connection_trace.txt"));
        File.Copy(RtCorpus(@"anydesk_TEST\ad_svc.trace"), Path.Combine(ToolDir("AnyDesk"), "ad.trace"));
        File.Copy(RtCorpus(@"teamviewer_TEST\Connections_incoming.txt"), Path.Combine(ToolDir("TeamViewer"), "Connections.txt"));
        var system = SystemFolders(out var pd, out var pf);
        File.Copy(RtCorpus(@"anydesk_TEST\connection_trace.txt"), Path.Combine(pd, "connection_trace.txt"));
        File.Copy(RtCorpus(@"anydesk_TEST\ad_svc.trace"), Path.Combine(pd, "ad_svc.trace"));
        File.Copy(RtCorpus(@"teamviewer_TEST\Connections_incoming.txt"), Path.Combine(pf, "Connections_incoming.txt"));
        var rc = new RemoteToolLogsCollector(Collector(remoteFolders: system));

        var denied = rc.Collect(new CollectorContext { Case = _ws, IsElevated = false }, default);
        Assert.Empty(denied.Evidence);
        Assert.Equal(EvidenceStatus.NotAvailable, denied.Status);

        var o = rc.Collect(new CollectorContext { Case = _ws, IsElevated = true }, default);
        Assert.Empty(o.Errors);
        Assert.Equal(EvidenceStatus.Success, o.Status);
        Assert.Equal(6, o.Evidence.Count);
        Assert.All(o.Evidence, e => Assert.True(RemoteToolLogFormats.IsKnown(e.SourceType)));
        Assert.Empty(_copies);                                       // no hive, no shadow copy: only the logs, copied directly
        var r = new InvestigationPipeline().Run(_ws, CollectionProfile.Standard, collect: false);
        Assert.Contains(r.Findings, f => f.RuleId == "REMOTE-TOOL-EXECUTED" && f.Title.Contains("AnyDesk") && f.Description.Contains("999000111"));
    }

    [Fact]
    public void Missing_remote_tool_folders_and_files_are_not_errors_and_an_empty_log_is_skipped_with_a_note()
    {
        Profile(_profile);
        var o = Collect(Collector(remoteFolders: SystemFolders(out _, out _)));
        Assert.Empty(o.Errors);
        Assert.DoesNotContain(o.Evidence, e => RemoteToolLogFormats.IsKnown(e.SourceType));

        File.WriteAllBytes(Path.Combine(ToolDir("AnyDesk"), "connection_trace.txt"), []);
        var o2 = Collect(Collector(remoteFolders: SystemFolders(out _, out _)));
        Assert.Empty(o2.Errors);
        Assert.DoesNotContain(o2.Evidence, e => RemoteToolLogFormats.IsKnown(e.SourceType));
        Assert.Contains(o2.Commands, c => c.Contains("connection_trace.txt") && c.Contains("gol"));
    }

    [Fact]
    public void An_AnyDesk_folder_behind_a_junction_is_not_followed_and_a_directory_named_like_a_log_is_refused()
    {
        Profile(_profile);
        var target = Path.Combine(_dir, "elsewhere");
        Directory.CreateDirectory(target);
        File.Copy(RtCorpus(@"anydesk_TEST\connection_trace.txt"), Path.Combine(target, "connection_trace.txt"));
        var link = Path.Combine(_profile, "AppData", "Roaming", "AnyDesk");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        // a directory that has the name of a log is not a file
        Directory.CreateDirectory(Path.Combine(ToolDir("TeamViewer"), "Connections.txt"));
        if (!MakeJunction(link, target)) return;                                            // junctions not available here

        var o = Collect(Collector());

        Assert.DoesNotContain(o.Evidence, e => RemoteToolLogFormats.IsKnown(e.SourceType));
        Assert.Contains(o.Errors, e => e.Contains("Jurnale AnyDesk") && e.Contains("reparse point"));
        Assert.Contains(o.Errors, e => e.Contains("Jurnale TeamViewer") && e.Contains("este un folder"));
        Directory.Delete(link);
    }

    [Fact]
    public void An_oversize_log_is_not_copied_and_the_error_is_reported()
    {
        Profile(_profile);
        var big = Path.Combine(ToolDir("AnyDesk"), "connection_trace.txt");
        using (var fs = File.Create(big)) fs.SetLength(AnyDeskConnectionTraceParser.MaxFileBytes + 1);
        var o = Collect(Collector());
        Assert.DoesNotContain(o.Evidence, e => RemoteToolLogFormats.IsKnown(e.SourceType));
        Assert.Contains(o.Errors, e => e.Contains("connection_trace.txt") && e.Contains("peste limita") && e.Contains("necopiat"));
        Assert.Empty(Directory.EnumerateFiles(_ws.Root, "connection_trace*", SearchOption.AllDirectories).Where(f => f.Contains("RemoteToolLogs")));
    }

    [Fact]
    public void A_locked_remote_tool_log_is_copied_from_the_snapshot_and_a_failed_snapshot_copy_leaves_nothing()
    {
        Profile(_profile);
        var path = Path.Combine(ToolDir("AnyDesk"), "ad.trace");
        File.Copy(RtCorpus(@"anydesk_TEST\ad_svc.trace"), path);
        using var hold = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var snapshotCopies = new List<string>();
        VssCopyResult Good(string src, string dest, string logDir, string label, CancellationToken ct)
        {
            if (!src.EndsWith(".trace", StringComparison.OrdinalIgnoreCase)) { File.Copy(src, dest); return new VssCopyResult(0, "esentutl hive"); }
            snapshotCopies.Add(src);
            File.Copy(RtCorpus(@"anydesk_TEST\ad_svc.trace"), dest);
            return new VssCopyResult(0, $"esentutl.exe /y {src} /vss /d {dest}");
        }
        var o = Collect(Collector(vss: Good));
        Assert.Empty(o.Errors);
        Assert.Single(snapshotCopies);
        Assert.Single(o.Evidence, e => e.SourceType == AnyDeskTraceParser.SourceTypeName && e.Notes.Contains("copia de umbră"));

        // the snapshot copy fails after writing part of the file: the partial copy is deleted and the error says so
        VssCopyResult Bad(string src, string dest, string logDir, string label, CancellationToken ct)
        {
            if (!src.EndsWith(".trace", StringComparison.OrdinalIgnoreCase)) { File.Copy(src, dest); return new VssCopyResult(0, "esentutl hive"); }
            File.WriteAllText(dest, "partial");
            return new VssCopyResult(5, "esentutl.exe /y " + src + " /vss /d " + dest);
        }
        var ws2 = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases2"), "e7-colectare-2", TestScopes.Valid());
        var c2 = new UserArtifactsCollector(() => [new UserProfileEntry(Sid, _profile)], () => [_vol + Path.DirectorySeparatorChar], Bad, () => new HashSet<string>(), null, () => [], 200, 10_000, 20_000, transcriptPolicyDirs: () => []);
        var o2 = c2.Collect(new CollectorContext { Case = ws2, IsElevated = true }, default);
        Assert.Contains(o2.Errors, e => e.Contains("ad.trace") && e.Contains("copia de umbră a eșuat") && e.Contains("cod 5"));
        Assert.DoesNotContain(o2.Evidence, e => e.SourceType == AnyDeskTraceParser.SourceTypeName);
        Assert.Empty(Directory.EnumerateFiles(ws2.Root, "ad.trace", SearchOption.AllDirectories));
    }

    // ---- gaps ----

    [Fact]
    public void Not_elevated_collects_nothing_and_says_why()
    {
        Profile(_profile);
        var o = Collect(Collector(), elevated: false);
        Assert.Equal(EvidenceStatus.NotAvailable, o.Status);
        Assert.Contains("necesită drepturi de administrator", Assert.Single(o.Errors));
        Assert.Empty(_copies);
    }

    [Fact]
    public void A_failed_vss_copy_is_a_reported_gap_and_leaves_no_partial_file()
    {
        Profile(_profile);
        var o = Collect(Collector(vss: (s, d, l, n, ct) => { File.WriteAllText(d, "partial"); return new VssCopyResult(5, "esentutl.exe /y " + s + " /vss /d " + d); }));
        Assert.Equal(EvidenceStatus.Failed, o.Status);
        Assert.Equal(2, o.Errors.Count(e => e.Contains("copierea din copia de umbră a eșuat") && e.Contains("cod 5")));
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(_ws.Root, "Raw"), "*.dat", SearchOption.AllDirectories));
    }

    [Fact]
    public void Missing_profile_folder_and_missing_hive_are_reported()
    {
        Profile(_profile, usrClass: false);
        var o = Collect(Collector(profiles: [new UserProfileEntry(Sid, _profile), new UserProfileEntry(Sid2, Path.Combine(_vol, "Users", "gone"))]));
        Assert.Equal(EvidenceStatus.Partial, o.Status);
        Assert.Contains(o.Errors, e => e.Contains(Sid2) && e.Contains("folderul profilului lipsește"));
        Assert.Contains(o.Errors, e => e.StartsWith("UsrClass.dat (" + Sid + ")") && e.Contains("hive-ul lipsește"));
        Assert.Single(o.Evidence, e => e.SourceType == "ntuser_hive");
    }

    [Fact]
    public void Service_sids_are_skipped_unless_a_hive_exists()
    {
        var sys = Path.Combine(_vol, "Windows", "system32", "config", "systemprofile");
        Profile(sys, usrClass: false);
        var local = Path.Combine(_vol, "Windows", "ServiceProfiles", "LocalService");
        Directory.CreateDirectory(local);
        var o = Collect(Collector(profiles: [new("S-1-5-18", sys), new("S-1-5-19", local), new("S-1-5-20", Path.Combine(_vol, "nowhere"))]));
        Assert.Single(o.Evidence, e => e.SourceType == "ntuser_hive" && e.Notes.Contains("S-1-5-18"));
        Assert.DoesNotContain(o.Errors, e => e.Contains("S-1-5-19") || e.Contains("S-1-5-20"));
        Assert.Contains(o.Commands, c => c.StartsWith("S-1-5-19") && c.Contains("omis"));
        Assert.Contains(o.Commands, c => c.StartsWith("S-1-5-20") && c.Contains("omis"));
    }

    [Fact]
    public void An_unreadable_profile_list_is_a_gap_and_the_recycle_bin_is_still_collected()
    {
        Info(Sid, "AB12CD.docx", @"C:\Users\test\a.docx");
        var c = new UserArtifactsCollector(() => throw new UnauthorizedAccessException("acces refuzat"), () => [_vol], FakeVss, () => new HashSet<string>(), transcriptPolicyDirs: () => []);
        var o = Collect(c);
        Assert.Contains(o.Errors, e => e.StartsWith("Lista profilurilor (ProfileList) nu a putut fi citită"));
        Assert.Single(o.Evidence, e => e.SourceType == "recycle_info");
    }

    // ---- probe: names that are not SIDs ----

    [Fact]
    public void Profile_keys_and_recycle_folders_that_are_not_sids_are_skipped_with_a_note()
    {
        Profile(_profile);
        Info(Sid, "AB12CD.docx", @"C:\Users\test\a.docx");
        var odd = Path.Combine(_vol, "$Recycle.Bin", "NotASid");
        Directory.CreateDirectory(odd);
        File.WriteAllBytes(Path.Combine(odd, "$IZZZZZZ.txt"), InfoV2(@"C:\x.txt"));
        var o = Collect(Collector(profiles: [new(Sid, _profile), new(Sid + ".bak", _profile)]));
        Assert.Contains(o.Errors, e => e.Contains(Sid + ".bak") && e.Contains("nu este un SID"));
        Assert.Contains(o.Errors, e => e.Contains("NotASid") && e.Contains("nu este un SID"));
        Assert.Single(o.Evidence, e => e.SourceType == "recycle_info");
        Assert.Equal(2, _copies.Count);
    }

    [Theory]
    [InlineData("S-1-5-21-1111111111-2222222222-3333333333-1001", true)]
    [InlineData("S-1-5-18", true)]
    [InlineData("S-1-5-21-1-2-3-1001.bak", false)]
    [InlineData("..", false)]
    [InlineData("S-1-5-21-1\\..\\x", false)]
    [InlineData("desktop.ini", false)]
    [InlineData("", false)]
    public void Sid_check(string name, bool ok) => Assert.Equal(ok, UserArtifactsCollector.IsSid(name));

    // ---- probe: path traversal in names ----

    [Theory]
    [InlineData("$IAB12CD.docx", true)]
    [InlineData("$IAB12CD", true)]
    [InlineData("..", false)]
    [InlineData(".", false)]
    [InlineData("$I..\\..\\x", false)]
    [InlineData("$I../x", false)]
    [InlineData("$IAB:ads", false)]
    [InlineData("$IAB12CD.", false)]
    [InlineData("", false)]
    public void Child_name_check(string name, bool ok) => Assert.Equal(ok, UserArtifactsCollector.IsSafeChildName(name));

    [Theory]
    [InlineData(@"C:\Users\test", "")]
    [InlineData(@"C:\Users\..\Windows", "„..”")]
    [InlineData(@"\\server\share\test", "nu este locală")]
    [InlineData(@"Users\test", "nu este o cale completă")]
    [InlineData(@"%SystemDrive%\Users\test", "nu este o cale completă")]
    [InlineData(@"C:\Users\%USERNAME%", "neexpandată")]
    [InlineData("", "lipsește")]
    public void Profile_path_check(string path, string expected)
    {
        var why = UserArtifactsCollector.UnsafeProfilePath(path);
        if (expected.Length == 0) Assert.Equal("", why);
        else Assert.Contains(expected, why);
    }

    [Fact]
    public void A_profile_path_with_dot_dot_is_refused_before_any_copy()
    {
        Profile(_profile);
        var o = Collect(Collector(profiles: [new(Sid, Path.Combine(_vol, "Users", "x", "..", "test"))]));
        Assert.Contains(o.Errors, e => e.Contains(Sid) && e.Contains("„..”"));
        Assert.Empty(_copies);
    }

    // ---- probe: reparse points are never followed ----

    [Fact]
    public void A_junction_in_the_profile_path_is_not_followed()
    {
        var outside = Path.Combine(_dir, "outside", "victim");
        Profile(outside);
        Directory.CreateDirectory(Path.Combine(_vol, "Users"));
        Assert.True(MakeJunction(_profile, outside), "the junction could not be created");
        var o = Collect(Collector());
        // the junction goes first: a failed check below must not leave it to the cleanup
        Directory.Delete(_profile);
        Assert.Empty(_copies);
        Assert.Empty(o.Evidence);
        // both hives and every other source of this profile say why they were not taken: the link is asked about before the folder behind it is looked at (R19A-1)
        var refused = o.Errors.Where(e => e.Contains("reparse point") && e.Contains("nu este urmată")).ToList();
        Assert.Contains(refused, e => e.StartsWith("NTUSER.DAT (" + Sid + ")"));
        Assert.Contains(refused, e => e.StartsWith("UsrClass.dat (" + Sid + ")"));
        Assert.Equal(refused, o.Errors.Where(e => e.Contains(Sid)));
    }

    [Fact]
    public void A_junction_below_the_profile_on_the_way_to_usrclass_is_not_followed()
    {
        Profile(_profile, usrClass: false);
        var outside = Path.Combine(_dir, "outside", "Local");
        Directory.CreateDirectory(Path.Combine(outside, "Microsoft", "Windows"));
        File.WriteAllBytes(Path.Combine(outside, "Microsoft", "Windows", "UsrClass.dat"), UsrClass());
        Directory.CreateDirectory(Path.Combine(_profile, "AppData"));
        var link = Path.Combine(_profile, "AppData", "Local");
        Assert.True(MakeJunction(link, outside), "the junction could not be created");
        var o = Collect(Collector());
        Assert.Single(_copies);                                                    // NTUSER.DAT only
        Assert.Contains(o.Errors, e => e.StartsWith("UsrClass.dat") && e.Contains("reparse point"));
        Directory.Delete(link);
    }

    [Fact]
    public void Junctions_under_the_recycle_bin_are_not_followed()
    {
        var outside = Path.Combine(_dir, "outside", "bin");
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "$IAAAAAA.txt"), InfoV2(@"C:\secret.txt"));
        RecycleDir(Sid);
        var link = Path.Combine(_vol, "$Recycle.Bin", Sid2);
        Assert.True(MakeJunction(link, outside), "the junction could not be created");
        var inner = Path.Combine(RecycleDir(Sid), "$IBBBBBB");
        Assert.True(MakeJunction(inner, outside), "the junction could not be created");
        var o = Collect(Collector(profiles: []));
        Assert.Empty(o.Evidence);
        Assert.Contains(o.Errors, e => e.Contains(Sid2) && e.Contains("reparse point"));
        Assert.Contains(o.Errors, e => e.Contains("$IBBBBBB") && e.Contains("reparse point"));
        Directory.Delete(link);
        Directory.Delete(inner);
    }

    [Fact]
    public void A_recycle_bin_that_is_a_junction_is_not_followed()
    {
        var outside = Path.Combine(_dir, "outside", "rb");
        Directory.CreateDirectory(Path.Combine(outside, Sid));
        File.WriteAllBytes(Path.Combine(outside, Sid, "$IAAAAAA.txt"), InfoV2(@"C:\secret.txt"));
        Directory.CreateDirectory(_vol);
        var link = Path.Combine(_vol, "$Recycle.Bin");
        Assert.True(MakeJunction(link, outside), "the junction could not be created");
        var o = Collect(Collector(profiles: []));
        Assert.Empty(o.Evidence);
        Assert.Contains(o.Errors, e => e.Contains("$Recycle.Bin este o legătură"));
        Directory.Delete(link);
    }

    // ---- probe: caps ----

    [Fact]
    public void Profile_cap_is_reported()
    {
        Profile(_profile);
        var p2 = Path.Combine(_vol, "Users", "test2");
        Profile(p2);
        var o = Collect(Collector(profiles: [new(Sid, _profile), new(Sid2, p2)], maxProfiles: 1));
        Assert.Equal(2, _copies.Count);
        Assert.Contains(o.Errors, e => e.Contains("Limita profilurilor colectate (1)") && e.Contains("necolectate: 1"));
    }

    [Fact]
    public void Per_sid_and_total_info_caps_are_reported()
    {
        foreach (var id in new[] { "AAAAAA", "BBBBBB", "CCCCCC" }) Info(Sid, id + ".txt", @"C:\Users\test\" + id + ".txt");
        foreach (var id in new[] { "DDDDDD", "EEEEEE" }) Info(Sid2, id + ".txt", @"C:\Users\test2\" + id + ".txt");
        var o = Collect(Collector(profiles: [], maxPerSid: 2, maxTotal: 3));
        Assert.Equal(3, o.Evidence.Count);
        Assert.Equal(2, o.Evidence.Count(e => e.Notes.Contains(Sid)));
        Assert.Contains(o.Errors, e => e.Contains("limita de fișiere $I pentru un SID (2)"));
        Assert.Contains(o.Errors, e => e.Contains("Limita totală de fișiere $I (3)"));
    }

    [Fact]
    public void An_info_file_over_the_parser_input_limit_is_not_copied()
    {
        var d = RecycleDir(Sid);
        File.WriteAllBytes(Path.Combine(d, "$IHUGE00.bin"), new byte[RecycleBinInfoParser.MaxInfoFileBytes + 1]);
        var o = Collect(Collector(profiles: []));
        Assert.Empty(o.Evidence);
        Assert.Contains(o.Errors, e => e.Contains("$IHUGE00.bin") && e.Contains($"peste limita unui $I ({RecycleBinInfoParser.MaxInfoFileBytes} octeți)"));
    }

    [Fact]
    public void Production_caps_are_the_documented_values()
    {
        Assert.Equal(200, UserArtifactsCollector.DefaultMaxProfiles);
        Assert.Equal(10_000, UserArtifactsCollector.DefaultMaxInfoPerSid);
        Assert.Equal(20_000, UserArtifactsCollector.DefaultMaxInfoTotal);
        Assert.Equal(128 * 1024, RecycleBinInfoParser.MaxInfoFileBytes);
    }

    // ---- probe: the snapshot is checked after the collector, also on failure and cancellation ----

    [Fact]
    public void A_shadow_copy_left_after_the_collector_is_reported_and_audited()
    {
        Profile(_profile);
        int calls = 0;
        var o = Collect(Collector(shadows: () => ++calls == 1 ? new HashSet<string> { "{OLD}" } : new HashSet<string> { "{OLD}", "{NEW-LEFT}" }));
        Assert.Equal(2, calls);
        Assert.Contains(o.Errors, e => e.Contains("{NEW-LEFT}") && e.Contains("a rămas o copie de umbră"));
        Assert.DoesNotContain(o.Errors, e => e.Contains("{OLD}"));
        Assert.Contains("vss.leftover", File.ReadAllText(_ws.AppAuditLogPath));
    }

    [Fact]
    public void Cancellation_during_a_vss_copy_still_checks_for_a_leftover_snapshot()
    {
        Profile(_profile);
        int calls = 0;
        using var cts = new CancellationTokenSource();
        var c = Collector(shadows: () => ++calls == 1 ? new HashSet<string>() : new HashSet<string> { "{STUCK}" },
                          vss: (s, d, l, n, ct) => { cts.Cancel(); ct.ThrowIfCancellationRequested(); return new VssCopyResult(0, ""); });
        Assert.Throws<OperationCanceledException>(() => Collect(c, ct: cts.Token));
        Assert.Equal(2, calls);
        Assert.Contains("vss.leftover", File.ReadAllText(_ws.AppAuditLogPath));
    }

    [Fact]
    public void An_unlistable_shadow_list_is_reported_only_when_vss_was_used()
    {
        Info(Sid, "AB12CD.docx", @"C:\Users\test\a.docx");
        var noVss = Collect(Collector(profiles: [], shadows: () => null));
        Assert.DoesNotContain(noVss.Errors, e => e.Contains("copie de umbră"));
        Profile(_profile);
        var withVss = Collect(Collector(shadows: () => null));
        Assert.Contains(withVss.Errors, e => e.Contains("Nu s-a putut verifica dacă după copiere a rămas o copie de umbră"));
    }

    // ---- probe: a file changing during the copy ----

    [Fact]
    public void An_info_file_that_changes_during_the_copy_keeps_the_first_read_and_is_reported()
    {
        var src = Info(Sid, "AB12CD.docx", @"C:\Users\test\a.docx");
        var first = InfoV2(@"C:\Users\test\a.docx");
        int reads = 0;
        var o = Collect(Collector(profiles: [], readInfo: p => ++reads == 1 ? first : InfoV2(@"C:\Users\test\b.docx")));
        var e = Assert.Single(o.Evidence);
        Assert.Equal(Hashing.Sha256(first), e.Sha256, ignoreCase: true);
        Assert.Contains("s-a schimbat în timpul copierii", e.Notes);
        Assert.Contains(o.Errors, x => x.Contains("s-a schimbat în timpul copierii"));
        Assert.Equal(EvidenceStatus.Partial, o.Status);
        Assert.Equal(src, e.OriginalPath);
    }

    [Fact]
    public void An_unchanged_info_file_says_so()
    {
        Info(Sid, "AB12CD.docx", @"C:\Users\test\a.docx");
        var e = Assert.Single(Collect(Collector(profiles: [])).Evidence);
        Assert.Contains("A doua citire a sursei este identică", e.Notes);
    }

    // ---- $R metadata ----

    [Fact]
    public void R_metadata_is_existence_and_size_only()
    {
        var d = RecycleDir(Sid);
        Info(Sid, "AAAAAA.txt", @"C:\a.txt", rLength: 3);
        Info(Sid, "BBBBBB", @"C:\folder");
        Directory.CreateDirectory(Path.Combine(d, "$RBBBBBB"));
        Info(Sid, "CCCCCC.txt", @"C:\c.txt");
        Assert.Equal(RecycleBinInfoParser.RNote("present", 3), UserArtifactsCollector.RNoteFor(new FileInfo(Path.Combine(d, "$IAAAAAA.txt"))));
        Assert.Equal(RecycleBinInfoParser.RNote("present_folder"), UserArtifactsCollector.RNoteFor(new FileInfo(Path.Combine(d, "$IBBBBBB"))));
        Assert.Equal(RecycleBinInfoParser.RNote("absent"), UserArtifactsCollector.RNoteFor(new FileInfo(Path.Combine(d, "$ICCCCCC.txt"))));
        var o = Collect(Collector(profiles: []));
        Assert.Equal(3, o.Evidence.Count);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_ws.Root, "$R*", SearchOption.AllDirectories));
    }
}
