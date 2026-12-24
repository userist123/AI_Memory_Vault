using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The installations of Windows that the registry remembers (InstallDate, Source OS), the line of the report and the second trace that a date needs.</summary>
public sealed class WindowsHistoryTests : IDisposable
{
    private const int Dword = 4, Qword = 11;
    private const string Now = @"Microsoft\Windows NT\CurrentVersion";
    private static readonly DateTime Update = new(2026, 10, 14, 9, 15, 0, DateTimeKind.Utc), First = new(2023, 3, 2, 10, 1, 0, DateTimeKind.Utc);
    private readonly string _dir = Directory.CreateTempSubdirectory("winhist_").FullName;
    private readonly IDisposable _clock = CaseClock.Use(TimeZoneInfo.Utc);
    public void Dispose()
    {
        _clock.Dispose();
        foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the files of a case are read-only
        Directory.Delete(_dir, true);
    }

    private static byte[] Seconds(DateTime t) => BitConverter.GetBytes((uint)new DateTimeOffset(t).ToUnixTimeSeconds());

    internal static void Install(RegfBuilder.Key k, string product, string release, string build, DateTime? at, bool withTime = true)
    {
        k.Value("ProductName", RegfBuilder.String, product);
        k.Value("DisplayVersion", RegfBuilder.String, release);
        k.Value("CurrentBuild", RegfBuilder.String, build);
        if (at is not { } t) return;
        k.Value("InstallDate", Dword, Seconds(t));
        if (withTime) k.Value("InstallTime", Qword, BitConverter.GetBytes(t.ToFileTimeUtc()));
    }

    private (List<TimelineEvent> Rows, ParseResult Result, EvidenceItem Item) Parse(bool software, Action<RegfBuilder.Key> fill, string id = "EV-1", string folder = @"C:\Windows\System32\config")
    {
        var name = software ? "SOFTWARE" : "SYSTEM";
        var root = new RegfBuilder.Key("ROOT", Update);
        fill(root);
        var f = Path.Combine(_dir, Guid.NewGuid().ToString("N"), name);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllBytes(f, RegfBuilder.Build(root, name));
        var item = new EvidenceItem { EvidenceId = id, CaseId = "C", Source = "Registry", SourceType = software ? "software_hive" : "system_hive", StoredPath = f, OriginalPath = $@"{folder}\{name}" };
        var sink = new ListSink();
        EvidenceParserBase p = software ? new SoftwareHiveParser() : new SystemHiveExecutionParser();
        var r = p.Parse(item, f, sink, default);
        return (sink.Events.Where(e => e.Source == WindowsHistoryReader.EventSource).ToList(), r, item);
    }

    /// <summary>What a reopened case has: the parser fields are not kept.</summary>
    private static TimelineEvent Reopened(TimelineEvent e) => new()
    { Time = e.Time, TimeSemantics = e.TimeSemantics, Source = e.Source, EventId = e.EventId, EvidenceId = e.EvidenceId, Provider = e.Provider, Summary = e.Summary, Locator = e.Locator, Path = e.Path };

    private WindowsHistory Updated(IEnumerable<TimelineEvent>? more = null, IEnumerable<EvidenceItem>? items = null)
    {
        var now = Parse(true, k => Install(k.Sub(Now), "Windows 10 Pro", "25H2", "26200", Update));
        var old = Parse(false, k => Install(k.Sub(@"Setup\Source OS (Updated on 10/7/2026 19:09:57)"), "Windows 10 Pro", "22H2", "19045", First), "EV-2");
        return WindowsHistory.From([.. now.Rows, .. old.Rows, .. more ?? []], [now.Item, old.Item, .. items ?? []]);
    }

    [Fact]
    public void The_present_installation_and_the_one_before_the_update_are_rows_and_one_line_of_the_report()
    {
        var (rows, r, item) = Parse(true, k => Install(k.Sub(Now), "Windows 10 Pro", "25H2", "26200", Update));
        var now = Assert.Single(rows);
        Assert.Equal((new DateTimeOffset(Update), "Windows 11 Pro 25H2 (26200)", @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\InstallDate"), (now.Time.Utc!.Value, now.Provider, now.Locator));
        Assert.Contains("a ultimei instalări sau actualizări mari, nu neapărat a primei instalări", now.Summary);
        Assert.Equal("Windows 10 Pro", now.Fields["ProductName"]);      // as written in the registry
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == WindowsHistoryReader.EventSource);

        var (before, r2, sys) = Parse(false, k => Install(k.Sub(@"Setup\Source OS (Updated on 10/7/2026 19:09:57)"), "Windows 10 Pro", "22H2", "19045", First), "EV-2");
        var old = Assert.Single(before);
        Assert.Equal((new DateTimeOffset(First), "Windows 10 Pro 22H2 (19045)"), (old.Time.Utc!.Value, old.Provider));
        Assert.Contains("„Source OS (Updated on 10/7/2026 19:09:57)”; data din numele ei este locală și este doar un text", old.Summary);
        Assert.DoesNotContain(r2.Gaps, g => g.Artifact == WindowsHistoryReader.EventSource);

        const string line = "Windows 11 Pro 25H2 (26200) este pe stație din 2026-10-14 09:15 UTC; înainte a fost Windows 10 Pro 22H2 (19045), din 2023-03-02 10:01 UTC. Datele sunt cele notate în registru.";
        Assert.Equal(line, Assert.Single(WindowsHistory.From([now, old], [item, sys]).Lines()));
        Assert.Equal(line, Assert.Single(WindowsHistory.From([Reopened(now), Reopened(old)], [item, sys]).Lines()));
    }

    private CaseWorkspace Workspace() => CaseWorkspace.Create(Path.Combine(_dir, Guid.NewGuid().ToString("N")), new CaseInfo { CaseId = "CASE-W", Name = "n", CreatedAtUtc = DateTimeOffset.UtcNow, Host = "LAB-PC", Timezone = "UTC", Scope = TestScopes.Valid() });

    [Fact]
    public void A_list_of_evidence_that_cannot_be_read_explains_nothing_and_does_not_stop_the_first_page()
    {
        var ws = Workspace();
        var now = Parse(true, k => Install(k.Sub(Now), "Windows 10 Pro", "25H2", "26200", Update)).Rows;
        Assert.Equal(new DateTimeOffset(Update), WindowsHistory.LastFor(ws, now)!.At);
        foreach (var damaged in new[] { "{ \"evidence_id\": ", "null" })
        {
            File.WriteAllText(ws.EvidenceIndexPath, damaged);
            Assert.ThrowsAny<Exception>(() => ws.LoadEvidence());
            Assert.Null(WindowsHistory.LastFor(ws, now));
        }
    }

    [Fact]
    public void The_report_says_it_where_it_names_the_station_and_an_older_case_says_nothing()
    {
        string Report(params TimelineEvent[] rows)
        {
            var r = new InvestigationResult { Case = Workspace() };
            r.Timeline.AddRange(rows);
            string text = "";
            InvestigationReportPdf.TextObserver.Value = t => text = t;
            try { InvestigationReportPdf.Write(r, Path.Combine(_dir, "r.pdf"), "test"); }
            finally { InvestigationReportPdf.TextObserver.Value = null; }
            return text;
        }
        var now = Parse(true, k => Install(k.Sub(Now), "Windows 10 Pro", "25H2", "26200", Update)).Rows;
        Assert.Contains("Windows 11 Pro 25H2 (26200) este pe stație din 2026-10-14 09:15 UTC. Datele sunt cele notate în registru.", Report([.. now]));
        Assert.DoesNotContain("este pe stație din", Report());
    }

    [Fact]
    public void Without_a_Source_OS_key_Windows_is_told_installed_never_updated()
    {
        var (rows, _, item) = Parse(true, k => Install(k.Sub(Now), "Windows 11 Enterprise", "24H2", "26100", Update));
        var h = WindowsHistory.From(rows, [item]);
        Assert.Equal("Windows 11 Enterprise 24H2 (26100) este pe stație din 2026-10-14 09:15 UTC. Datele sunt cele notate în registru.", Assert.Single(h.Lines()));
        Assert.False(h.Last!.Updated);
        Assert.DoesNotContain("actualizat", h.Last.Unconfirmed);
        var told = h.Last with { SupportedBy = "x" };
        Assert.StartsWith("Windows a fost instalat pe 2026-10-14 09:15 UTC; la o instalare, jurnalele Windows se fac din nou, deci lipsa de dinainte se explică prin instalare, dar nu se vede aici cine a instalat Windows atunci și de ce.", told.Because("jurnalele Windows"));
    }

    public static TheoryData<int, byte[], string> BadDates => new()
    {
        { Dword, BitConverter.GetBytes(0u), "este 0" },
        { Dword, BitConverter.GetBytes(uint.MaxValue), "din viitor" },
        { Dword, Seconds(new DateTime(2008, 12, 31, 0, 0, 0, DateTimeKind.Utc)), "dinaintea anului 2009" },
        { Qword, BitConverter.GetBytes((long)new DateTimeOffset(Update).ToUnixTimeSeconds()), "de alt tip" },
        { Dword, new byte[] { 1, 2 }, "de alt tip" },
    };

    [Theory, MemberData(nameof(BadDates))]
    public void A_date_that_cannot_be_real_is_never_on_the_timeline_and_is_said(int type, byte[] value, string why)
    {
        var (rows, r, item) = Parse(true, k => { var c = k.Sub(Now); Install(c, "Windows 10 Pro", "22H2", "19045", null); c.Value("InstallDate", type, value); });
        Assert.False(Assert.Single(rows).Time.IsKnown);
        Assert.Contains(why, Assert.Single(r.Gaps, g => g.Artifact == WindowsHistoryReader.EventSource).Reason);
        var h = WindowsHistory.From(rows, [item]);
        Assert.Null(h.Last);
        Assert.Equal("Windows 10 Pro 22H2 (19045) este pe stație din o dată care nu poate fi citită din registru. Datele sunt cele notate în registru.", Assert.Single(h.Lines()));
    }

    [Fact]
    public void A_missing_InstallTime_changes_nothing_and_one_that_says_another_hour_makes_the_date_unusable()
    {
        var plain = Parse(true, k => Install(k.Sub(Now), "Windows 10 Pro", "22H2", "19045", Update, withTime: false));
        Assert.NotNull(WindowsHistory.From(plain.Rows, [plain.Item]).Last);
        foreach (var other in new[] { BitConverter.GetBytes(Update.AddDays(-400).ToFileTimeUtc()), BitConverter.GetBytes(long.MaxValue), new byte[] { 1, 2, 3, 4, 5, 6, 7 } })
        {
            var forged = Parse(true, k => { var c = k.Sub(Now); Install(c, "Windows 10 Pro", "22H2", "19045", Update, withTime: false); c.Value("InstallTime", Qword, other); });
            var row = Assert.Single(forged.Rows);
            Assert.Contains("cel puțin una dintre valori nu este cea scrisă de Windows", row.Summary);
            var h = WindowsHistory.From([Reopened(row), .. Tasks(40, Update)], [forged.Item]);
            Assert.Null(h.Last);
            Assert.Contains("dată contrazisă de valoarea scrisă alături în registru", Assert.Single(h.Lines()));
        }
    }

    [Fact]
    public void Hostile_names_of_Source_OS_keys_are_cleaned_cut_and_never_read_as_a_date()
    {
        var (rows, r, _) = Parse(false, k =>
        {
            var setup = k.Sub("Setup");
            for (int i = 0; i < 7; i++) Install(setup.Sub($"Source OS (Updated on {i + 1}/2/2020 10:00:00)"), "Windows 10 Pro", $"1{i}09", "18363", First.AddDays(i));
            Install(setup.Sub("Source OS fara nicio data"), "Windows 10 Pro", "1909", "18363", First.AddDays(20));
            Install(setup.Sub("Source OS " + new string('9', 32_000)), "Windows\u202E 7\u0007", "x", "1", First.AddDays(21));
            Install(setup.Sub("Source OS \u0001\u0007(Updated on 1/1/2020)"), new string('W', 5_000), "2004", "19041", null);
            setup.Sub("Upgrade").Value("InstallDate", Dword, Seconds(First));   // not a Source OS key
        });
        Assert.Equal(10, rows.Count);
        Assert.All(rows, e =>
        {
            Assert.True(e.Summary.Length < 700 && e.Locator.Length < 300 && e.Provider.Length < 300);
            Assert.DoesNotContain(e.Summary + e.Locator + e.Provider, c => char.IsControl(c) || c == '\u202E');
        });
        Assert.Equal(9, rows.Count(e => e.Time.IsKnown));
        Assert.Contains("o instalare anterioară a Windows are în registru o dată care nu poate fi folosită", Assert.Single(r.Gaps, g => g.Artifact == WindowsHistoryReader.EventSource).Reason);
    }

    [Fact]
    public void Too_many_Source_OS_keys_are_cut_and_the_cut_is_said()
    {
        var (rows, r, _) = Parse(false, k => { for (int i = 0; i < WindowsHistoryReader.MaxEarlier + 10; i++) Install(k.Sub($@"Setup\Source OS ({i})"), "Windows 10 Pro", "1909", "18363", First.AddDays(i)); });
        Assert.Equal(WindowsHistoryReader.MaxEarlier, rows.Count);
        Assert.Contains("restul nu au fost citite", Assert.Single(r.Gaps, g => g.Artifact == WindowsHistoryReader.EventSource).Reason);
    }

    [Fact]
    public void An_earlier_installation_of_the_same_second_or_later_makes_the_date_unusable()
    {
        foreach (var t in new[] { Update, Update.AddDays(3) })
        {
            var now = Parse(true, k => Install(k.Sub(Now), "Windows 10 Pro", "25H2", "26200", Update));
            var old = Parse(false, k => Install(k.Sub(@"Setup\Source OS (x)"), "Windows 10 Pro", "22H2", "19045", t), "EV-2");
            var h = WindowsHistory.From([.. now.Rows, .. old.Rows, .. Tasks(40, Update)], [now.Item, old.Item]);
            Assert.Null(h.Last);
            Assert.Contains("înainte a fost Windows 10 Pro 22H2", Assert.Single(h.Lines()));
        }
    }

    [Fact]
    public void The_hives_of_two_computers_keep_their_own_installations_and_explain_nothing()
    {
        var a = Parse(true, k => Install(k.Sub(Now), "Windows 10 Pro", "25H2", "26200", Update), "EV-1", @"E:\statia-1");
        var b = Parse(true, k => Install(k.Sub(Now), "Windows 10 Pro", "22H2", "19045", First), "EV-2", @"E:\statia-2");
        var bOld = Parse(false, k => Install(k.Sub(@"Setup\Source OS (y)"), "Windows 7 Professional", "", "7601", First.AddYears(-5)), "EV-3", @"E:\statia-2");
        var h = WindowsHistory.From([.. a.Rows, .. b.Rows, .. bOld.Rows, .. Tasks(40, Update)], [a.Item, b.Item, bOld.Item]);
        Assert.Null(h.Last);
        Assert.Equal(["Registrul din proba EV-1: Windows 11 Pro 25H2 (26200) este pe stație din 2026-10-14 09:15 UTC. Datele sunt cele notate în registru.",
            "Registrul din proba EV-2: Windows 10 Pro 22H2 (19045) este pe stație din 2023-03-02 10:01 UTC; înainte a fost Windows 7 Professional (7601), din 2018-03-02 10:01 UTC. Datele sunt cele notate în registru."], h.Lines());
        // the files of two computers in one folder: neither is told as what the other was before
        var mixed = WindowsHistory.From([.. a.Rows, .. b.Rows], [a.Item, new EvidenceItem { EvidenceId = "EV-2", CaseId = "C", Source = "Registry", SourceType = "software_hive", OriginalPath = a.Item.OriginalPath }]);
        Assert.Null(mixed.Last);
        Assert.DoesNotContain(mixed.Lines(), l => l.Contains("înainte"));
    }

    [Fact]
    public void A_registry_kept_in_Windows_old_tells_the_installation_before_once()
    {
        var kept = Parse(true, k => Install(k.Sub(Now), "Windows 10 Pro", "22H2", "19045", First), "EV-9", @"C:\Windows.old\Windows\System32\config");
        Assert.Contains("; înainte a fost Windows 10 Pro 22H2 (19045), din 2023-03-02 10:01 UTC.", Assert.Single(Updated(kept.Rows, [kept.Item]).Lines()));
    }

    [Fact]
    public void An_old_case_and_a_hive_without_the_values_say_nothing()
    {
        Assert.Same(WindowsHistory.None, WindowsHistory.From([], []));
        Assert.Empty(WindowsHistory.None.Lines());
        Assert.Null(WindowsHistory.None.Last);
        var (rows, r, _) = Parse(true, k => k.Sub(Now + @"\Winlogon").Value("Shell", RegfBuilder.String, "explorer.exe"));
        Assert.Empty(rows);
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == WindowsHistoryReader.EventSource);
        Assert.Empty(Parse(false, k => k.Sub("Select")).Rows);
    }

    // ---- the second trace ----

    internal static IEnumerable<TimelineEvent> Tasks(int count, DateTime at, string evidence = "EV-1", string folder = @"\Microsoft\Windows\") => Enumerable.Range(0, count).Select(i => new TimelineEvent
    {
        Source = "TaskCache", EvidenceId = evidence, Time = Timestamp.FromUtc(at.AddSeconds(i), "", "t"), TimeSemantics = "TaskCache DynamicInfo FILETIME at offset 4: momentul înregistrării în cache",
        Summary = $@"Activitate planificată în cache-ul din registru {folder}A{i}: x.exe", Locator = $@"SOFTWARE\k\Tasks\{{{folder.Length}-{at.Ticks}-{i}}}\Actions[1]",
    });

    [Fact]
    public void A_date_counts_only_when_the_tasks_of_Windows_were_registered_again_that_day()
    {
        Assert.False(Updated().Last!.IsSupported);
        var yes = Updated(Tasks(194, Update.AddMinutes(-20)).Concat(Tasks(32, First))).Last!;
        Assert.Equal("194 de activități planificate ale Windows au fost înregistrate din nou în aceeași zi", yes.SupportedBy);
        Assert.Equal("Windows a fost actualizat pe 2026-10-14 09:15 UTC; o astfel de actualizare reface jurnalele Windows, deci lipsa de dinainte nu arată o curățare. " +
                     "Data este din registru (InstallDate) și o confirmă altă urmă: 194 de activități planificate ale Windows au fost înregistrate din nou în aceeași zi.", yes.Because("jurnalele Windows"));
        Assert.True(yes.Explains(new DateTimeOffset(Update).AddDays(-1)));
        Assert.False(yes.Explains(new DateTimeOffset(Update)));
        Assert.False(yes.Explains(null));

        Assert.False(Updated(Tasks(29, Update)).Last!.IsSupported);                                       // a few tasks: any program or patch does that
        Assert.False(Updated(Tasks(40, Update).Concat(Tasks(60, First))).Last!.IsSupported);             // most of them are older
        Assert.False(Updated(Tasks(40, Update, folder: @"\Altele\")).Last!.IsSupported);                  // not the tasks of Windows
        Assert.False(Updated(Tasks(40, Update, evidence: "EV-7")).Last!.IsSupported);                     // another registry
    }

    /// <summary>Whoever clears the logs and Prefetch and then writes that day in InstallDate: the logs begin that day, a Windows.old folder is made, the tasks keep their own day.</summary>
    [Fact]
    public void A_date_written_by_whoever_cleared_the_logs_is_not_believed()
    {
        var logs = Enumerable.Range(0, 100).Select(i => new TimelineEvent { Summary = "x", Source = "EventLog:System", EvidenceId = "EV-5", EventId = "7036", Time = Timestamp.FromUtc(Update.AddMinutes(i), "", "t"), Locator = $"EventRecordID={i + 1}" });
        var folder = new TimelineEvent { Summary = "x", Source = "USN", EvidenceId = "EV-6", Path = @"C:\Windows.old\gol.txt", Time = Timestamp.FromUtc(Update, "", "t") };
        foreach (var (tasks, why) in new[] { (200, "cele mai multe activități planificate ale Windows au fost înregistrate în alte zile, iar o actualizare sau o instalare le înregistrează din nou"), (0, "nicio altă urmă din caz nu confirmă data") })
        {
            var last = Updated(logs.Append(folder).Concat(Tasks(tasks, First))).Last!;
            Assert.False(last.IsSupported);
            Assert.False(last.Explains(new DateTimeOffset(First)));
            Assert.Contains(why + "; o dată din registru poate fi schimbată", last.Unconfirmed);
        }
    }

    [Fact]
    public void Logs_of_Windows_old_that_stop_at_the_date_also_confirm_it()
    {
        var old = new EvidenceItem { EvidenceId = "EV-8", CaseId = "C", Source = "EventLog:System", SourceType = "evtx", OriginalPath = @"C:\Windows.old\Windows\System32\winevt\Logs\System.evtx" };
        TimelineEvent Log(DateTime t) => new() { Summary = "x", Source = "EventLog:System", EvidenceId = "EV-8", EventId = "7036", Time = Timestamp.FromUtc(t, "", "t"), Locator = "EventRecordID=9" };
        Assert.Equal("jurnalele păstrate în Windows.old se opresc la 2026-10-14 08:00 UTC", Updated([Log(Update.AddMinutes(-75))], [old]).Last!.SupportedBy);
        Assert.False(Updated([Log(Update.AddDays(-9))], [old]).Last!.IsSupported);
        Assert.False(Updated([Log(Update.AddHours(-1)), Log(Update.AddDays(2))], [old]).Last!.IsSupported);   // still written after the date
    }

    // ---- the files of the setup (R27-3) ----

    /// <summary>The change journal and the file table of the volume of Windows, those of another volume and one brought from elsewhere, as the collector and the import name them.</summary>
    private static readonly EvidenceItem[] Volumes =
    [
        new() { EvidenceId = "EV-J", CaseId = "C", Source = "USN:C", SourceType = "usn_journal", OriginalPath = "C: jurnalul USN al volumului de sistem" },
        new() { EvidenceId = "EV-M", CaseId = "C", Source = "NtfsMetadata", SourceType = "ntfs_mft", OriginalPath = @"C:\$MFT" },
        new() { EvidenceId = "EV-N", CaseId = "C", Source = "NtfsMetadata", SourceType = "ntfs_mft", OriginalPath = @"E:\$MFT" },
        new() { EvidenceId = "EV-E", CaseId = "C", Source = "USN:E", SourceType = "usn_journal", OriginalPath = "E: jurnalul USN al volumului de sistem" },
        new() { EvidenceId = "EV-I", CaseId = "C", Source = "Import:usn_journal", SourceType = "usn_journal", OriginalPath = @"D:\probe\jurnal.csv" },
    ];

    /// <summary>Rows as the two parsers write them: the journal has the path without a drive („…\” when the parent is not in it), the file table one that begins at the root.</summary>
    private static IEnumerable<TimelineEvent> Usn(string folder, DateTime at, string reason = "Data extend | File create | Close", string evidence = "EV-J", int count = 40) => Enumerable.Range(0, count).Select(i => new TimelineEvent
    {
        Source = "USN", EvidenceId = evidence, Path = $"{folder}f{i}.dll", Time = Timestamp.FromUtc(at.AddMinutes(-i), "", "t"), TimeSemantics = "change journal record (operation closed)", Locator = $"USN={i}",
        Summary = $"USN: f{i}.dll — operațiune (în jurnal: {reason})", Fields = new Dictionary<string, string> { ["FileName"] = $"f{i}.dll", ["Reason"] = reason },
    });
    private static IEnumerable<TimelineEvent> Mft(string folder, DateTime at, string meaning = "$STANDARD_INFORMATION creare/modificare", string evidence = "EV-M", int count = 40) => Enumerable.Range(0, count).Select(i => new TimelineEvent
    { Source = "MFT", EvidenceId = evidence, Path = $"{folder}f{i}.dll", Time = Timestamp.FromUtc(at.AddMinutes(-i), "", "t"), TimeSemantics = meaning, Locator = $"MFT={i}", Summary = "$MFT: fișier" });

    [Fact]
    public void Many_files_made_by_the_setup_on_the_volume_of_Windows_confirm_the_date_also_in_a_reopened_case()
    {
        foreach (var files in new[] { Usn(@"…\$WINDOWS.~BT\Sources\", Update), Usn(@"…\Windows\Panther\", Update), Mft(@"\$WINDOWS.~BT\Sources\", Update), Mft(@"\Windows\Panther\UnattendGC\", Update) })
            foreach (var rows in new[] { files.ToList(), files.Select(Reopened).ToList() })
            {
                Assert.Equal("cel puțin 20 de fișiere din folderele de instalare ale Windows ($WINDOWS.~BT, Windows\\Panther) au fost create sau scrise în acele zile", Updated(rows, Volumes).Last!.SupportedBy);
                Assert.False(Updated(rows.Take(19), Volumes).Last!.IsSupported);
                Assert.False(Updated(rows.Concat(rows).Take(40).Select(e => rows[0]), Volumes).Last!.IsSupported);   // one file written forty times
            }
    }

    /// <summary>The same through the parser of the journal, whose paths have no drive and whose reasons are only in the summary when the case is opened again.</summary>
    [Fact]
    public void The_rows_that_the_parser_of_the_journal_writes_are_the_ones_that_are_read()
    {
        string? Confirms(string reason, string topFolder)
        {
            var rows = Enumerable.Range(0, 25).Select(i => (Name: $"f{i}.dll", Reason: reason, Id: $"F{i}", Parent: "D2"))
                .Prepend((Name: "Sources", Reason: "File create | Close", Id: "D2", Parent: "D1")).Prepend((Name: topFolder, Reason: "File create | Close", Id: "D1", Parent: "ROOT"));
            var csv = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".csv");
            File.WriteAllLines(csv, [
                "USN Journal ID    : 0x01dc84b0d77fa447", "First USN         : 100", "Next USN          : 90000", "Start USN         : 0", "Min major version : Supported=2, requested=2", "Max major version : Supported=4, requested=4", "",
                "Usn,File name,File name length,Reason #,Reason,Time stamp,File attributes #,File attributes,File ID,Parent file ID,Source info #,Source info,Security ID,Major version,Minor version,Record length",
                .. rows.Select((r, i) => $"{100 + i * 100},\"{r.Name}\",{r.Name.Length * 2},0x00000000,\"{r.Reason}\",\"14-Oct-26 08:30:{i:00}\",0x00000020,\"Archive\",{r.Id},{r.Parent},0x00000000,\"*NONE*\",0,3,0,96")]);
            var sink = new ListSink();
            new LogAnalyzer.Dfir.FileSystem.UsnJournalParser(TimeZoneInfo.Utc).Parse(new EvidenceItem { EvidenceId = "EV-J", CaseId = "C", Source = "USN:C", SourceType = "usn_journal", StoredPath = csv }, csv, sink, default);
            Assert.True(sink.Events.Count(e => e.Path.Contains(topFolder + @"\Sources\f")) == 25);
            var (fresh, reopened) = (Updated(sink.Events, Volumes).Last!.SupportedBy, Updated(sink.Events.Select(Reopened), Volumes).Last!.SupportedBy);
            Assert.Equal(fresh, reopened);
            return fresh;
        }
        Assert.StartsWith("cel puțin 20 de fișiere", Confirms("Data extend | File create | Close", "$WINDOWS.~BT"));
        Assert.Null(Confirms("File delete | Close", "$WINDOWS.~BT"));
        Assert.Null(Confirms("Data extend | File create | Close", "Windows.old"));
    }

    /// <summary>What anybody can bring about on a day of his choice, or what Windows itself writes days after a real update, confirms no date.</summary>
    [Fact]
    public void Deletions_old_times_other_folders_and_other_volumes_confirm_no_date()
    {
        var at = Update;
        foreach (var (why, files) in new Dictionary<string, IEnumerable<TimelineEvent>>
        {
            // ten days after the real update Windows deletes the folders; the date of the registry is then written over with that day
            ["deleted"] = Usn(@"…\Windows.old\Windows\", at, "File delete | Close").Concat(Usn(@"…\$WINDOWS.~BT\Sources\", at, "File delete | Close")).Concat(Usn(@"…\Windows\Panther\", at, "File create | File delete | Close")),
            ["only renamed, or with other rights"] = Usn(@"…\$WINDOWS.~BT\Sources\", at, "Rename: new name | Close").Concat(Usn(@"…\$WINDOWS.~BT\a\", at, "Security change | Close")),
            // the folder that was C:\Windows until then: its files keep the times they had, and the journal shows under the new name what was written before
            ["renamed folder"] = Mft(@"\Windows.old\Windows\", at).Concat(Usn(@"…\Windows.old\Windows\Prefetch\", at)),
            ["deleted records of the file table"] = Mft(@"\$WINDOWS.~BT\Sources\", at, "ultima modificare a înregistrării MFT (înregistrare nefolosită)"),
            ["a creation time that the file table contradicts"] = Mft(@"\$WINDOWS.~BT\Sources\", at, "$STANDARD_INFORMATION creare"),
            ["not in the root"] = Usn(@"…\x\$WINDOWS.~BT\", at).Concat(Mft(@"\x\Windows\Panther\", at)).Concat(Usn(@"D:\x\Windows.old\", at)).Concat(Mft(@"…\$WINDOWS.~BT\", at)),
            ["another volume"] = Usn(@"…\$WINDOWS.~BT\Sources\", at, evidence: "EV-E").Concat(Mft(@"\Windows\Panther\", at, evidence: "EV-N")),
            ["from an unknown computer"] = Usn(@"…\$WINDOWS.~BT\Sources\", at, evidence: "EV-I").Concat(Usn(@"…\$WINDOWS.~BT\Sources\", at, evidence: "EV-lipsă")),
            ["another day"] = Usn(@"…\$WINDOWS.~BT\Sources\", at.AddDays(-9)).Concat(Usn(@"…\$WINDOWS.~BT\Sources\", at.AddDays(9))),
        })
        {
            Assert.False(Updated(files, Volumes).Last!.IsSupported, why);
            Assert.False(Updated(files.Select(Reopened), Volumes).Last!.IsSupported, why + ", reopened");
        }
    }

    /// <summary>The real update was ten days before, and its tasks keep that day: whatever else is seen on the day written in the registry, they contradict it.</summary>
    [Fact]
    public void Tasks_registered_on_another_day_contradict_the_date_whatever_else_supports_it()
    {
        var old = new EvidenceItem { EvidenceId = "EV-8", CaseId = "C", Source = "EventLog:System", SourceType = "evtx", OriginalPath = @"C:\Windows.old\Windows\System32\winevt\Logs\System.evtx" };
        var log = new TimelineEvent { Summary = "x", Source = "EventLog:System", EvidenceId = "EV-8", EventId = "7036", Time = Timestamp.FromUtc(Update.AddHours(-1), "", "t"), Locator = "EventRecordID=9" };
        TimelineEvent[] others = [log, .. Usn(@"…\$WINDOWS.~BT\Sources\", Update)];
        Assert.True(Updated(others, [old, .. Volumes]).Last!.IsSupported);
        var last = Updated([.. Tasks(200, Update.AddDays(-10)), .. others], [old, .. Volumes]).Last!;
        Assert.False(last.IsSupported);
        Assert.False(last.Explains(new DateTimeOffset(First)));
        Assert.Equal("În registru, Windows apare actualizat pe 2026-10-14 09:15 UTC, dar cele mai multe activități planificate ale Windows au fost înregistrate în alte zile, iar o actualizare sau o instalare le înregistrează din nou; o dată din registru poate fi schimbată, " +
                     "de aceea lipsa urmelor de dinainte nu este pusă pe seama ei.", last.Unconfirmed);
        Assert.True(Updated([.. Tasks(29, Update.AddDays(-10)), .. others], [old, .. Volumes]).Last!.IsSupported);   // too few to say anything
    }

    /// <summary>A date written some hours after the real update, on the same day, would explain also what was deleted in those hours.</summary>
    [Fact]
    public void What_is_missing_after_the_trace_that_confirms_the_date_is_not_explained()
    {
        var real = Update.AddHours(-10);
        foreach (var confirming in new[] { Tasks(200, real), Usn(@"…\$WINDOWS.~BT\Sources\", real) })
        {
            var last = Updated(confirming, Volumes).Last!;
            Assert.True(last.IsSupported);
            Assert.True(last.Explains(new DateTimeOffset(real).AddDays(-1)));
            Assert.False(last.Explains(new DateTimeOffset(Update).AddHours(-2)));
        }
    }

    [Fact]
    public void Logs_that_name_two_computers_explain_nothing()
    {
        TimelineEvent Log(string host, int id) => new() { Summary = "x", Source = "EventLog:System", EvidenceId = "EV-" + host, EventId = "7036", Host = host, Time = Timestamp.FromUtc(Update.AddMinutes(id), "", "t"), Locator = $"EventRecordID={id}" };
        Assert.Null(Updated(Tasks(200, Update).Append(Log("LAB-PC1", 1)).Append(Log("LAB-PC2", 2))).Last);
    }
}
