using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Microsoft.Data.Sqlite;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The history of the camera, the microphone, the location and the capture of the screen (CapabilityAccessManager.db of Windows 11), from synthetic databases.</summary>
public sealed class CapabilityHistoryTests : IDisposable
{
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-1001", Name = CapabilityHistoryParser.DatabaseFileName;
    private static readonly DateTime T0 = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Directory.CreateTempSubdirectory("istoric_camera_").FullName;
    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the evidence of a case is read-only
        Directory.Delete(_dir, true);
    }

    private static long Ft(DateTime t) => t.ToFileTimeUtc();

    private static void Do(SqliteConnection c, string sql) { using var k = c.CreateCommand(); k.CommandText = sql; k.ExecuteNonQuery(); }

    /// <summary>The form of 24H2 (AppName, ServiceName); without them, the one of 22H2.</summary>
    private static string Schema(bool names = true) => string.Concat(new[] { "Capabilities", "PackageFamilyNames", "BinaryFullPaths", "Users", "FileIDs", "ProgramIDs" }.Concat(names ? ["AppNames", "ServiceNames"] : [])
            .Select(t => $"CREATE TABLE {t} (ID INTEGER PRIMARY KEY, StringValue TEXT);"))
        + $"CREATE TABLE PackagedUsageHistory (ID INTEGER PRIMARY KEY AUTOINCREMENT, LastUsedTimeStart INTEGER, LastUsedTimeStop INTEGER, Capability INTEGER, PackageFamilyName INTEGER, UserSid INTEGER, AccessBlocked INTEGER{(names ? ", AppName INTEGER" : "")});"
        + $"CREATE TABLE NonPackagedUsageHistory (ID INTEGER PRIMARY KEY AUTOINCREMENT, LastUsedTimeStart INTEGER, LastUsedTimeStop INTEGER, Capability INTEGER, BinaryFullPath INTEGER, FileID INTEGER, ProgramID INTEGER, UserSid INTEGER, AccessBlocked INTEGER{(names ? ", AppName INTEGER, ServiceName INTEGER" : "")});"
        + "INSERT INTO Capabilities VALUES (1, 'webcam'), (2, 'microphone'), (3, 'location'), (4, 'graphicsCaptureProgrammatic'), (5, 'contacts');"
        + $"INSERT INTO Users VALUES (1, '{Sid}'), (2, 'S-1-5-18');"
        + @"INSERT INTO BinaryFullPaths VALUES (1, 'C:\Users\popescu\AppData\Local\Apel\apel.exe'), (2, 'C:\Windows\System32\svchost.exe');"
        + "INSERT INTO PackageFamilyNames VALUES (1, 'Vendor.Camera_8wekyb3d8bbwe');" + (names ? "INSERT INTO ServiceNames VALUES (1, 'lfsvc');" : "");

    private static string Use(object start, object stop, int capability = 1, int program = 1, int user = 1, object? blocked = null) =>
        $"INSERT INTO NonPackagedUsageHistory (LastUsedTimeStart, LastUsedTimeStop, Capability, BinaryFullPath, UserSid, AccessBlocked) VALUES ({start}, {stop}, {capability}, {program}, {user}, {blocked ?? 0});";

    private string Database(string sql, string folder = "")
    {
        var f = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, folder.Length > 0 ? folder : Guid.NewGuid().ToString("N"))).FullName, Name);
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = f, Pooling = false }.ToString());
        c.Open();
        Do(c, sql);
        return f;
    }

    /// <summary>A copy taken while Windows still writes: the last rows are only in the -wal.</summary>
    private string Pair(string inDatabase, string onlyInWal)
    {
        var live = Database(inDatabase);
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = live, Pooling = false }.ToString());
        c.Open();
        Do(c, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;");
        Do(c, onlyInWal);
        var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, Guid.NewGuid().ToString("N"))).FullName, Name);
        foreach (var side in new[] { "", "-wal" })
            using (var from = new FileStream(live + side, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var to = File.Create(copy + side)) from.CopyTo(to);
        return copy;
    }

    private static (List<TimelineEvent> Rows, ParseResult Result) Parse(string file, int maxRows = CapabilityHistoryParser.MaxRowsPerTable, string notes = "")
    {
        var item = new EvidenceItem { EvidenceId = "EV-C", CaseId = "C", Source = "s", SourceType = CapabilityHistoryParser.SourceTypeName, StoredPath = file, OriginalPath = @"C:\ProgramData\x\" + Name, Notes = notes };
        var sink = new ListSink();
        using (CaseClock.Use(TimeZoneInfo.Utc)) return (sink.Events, new CapabilityHistoryParser(maxRows).Parse(item, file, sink, default));
    }

    // ---- the rows ----

    [Fact]
    public void Each_use_is_a_row_with_the_program_the_account_and_how_long()
    {
        var (rows, r) = Parse(Database(Schema()
            + Use(Ft(T0), Ft(T0.AddMinutes(25)))
            + Use(Ft(T0.AddHours(1)), Ft(T0.AddHours(1).AddSeconds(45)), capability: 2)   // under a minute is not „1 minut”
            + Use(Ft(T0.AddHours(2)), Ft(T0.AddHours(2).AddMinutes(1)), capability: 3, program: 2, user: 2) + "UPDATE NonPackagedUsageHistory SET ServiceName = 1 WHERE BinaryFullPath = 2;"
            + Use(Ft(T0.AddHours(3)), Ft(T0.AddHours(3).AddMinutes(2)), capability: 4)
            + Use(Ft(T0), Ft(T0), capability: 5)                                      // contacts: not read
            + $"INSERT INTO PackagedUsageHistory (LastUsedTimeStart, LastUsedTimeStop, Capability, PackageFamilyName, UserSid, AccessBlocked) VALUES ({Ft(T0.AddDays(1))}, {Ft(T0.AddDays(1).AddMinutes(90))}, 1, 1, 1, 0);"), notes: CapabilityHistoryParser.NoWalNote);
        Assert.Equal((5, EvidenceStatus.Success), (rows.Count, r.Status));
        Assert.Empty(r.Gaps);
        TimelineEvent Of(string capability, string process) => rows.Single(e => e.Fields["Capability"] == capability && e.Process == process);
        var call = Of("webcam", "apel.exe");
        Assert.Equal($"Camera a fost folosită de apel.exe, contul {Sid}, de la 2026-11-20 08:00 UTC până la 2026-11-20 08:25 UTC (25 de minute). Arată programul, nu ce s-a filmat.", call.Summary);
        Assert.Equal((new DateTimeOffset(T0), CapabilityUse.EventSource, CapabilityUse.Camera, @"C:\Users\popescu\AppData\Local\Apel\apel.exe", "NonPackagedUsageHistory.rowid=1"),
            (call.Time.Utc!.Value, call.Source, call.Fields[CapabilityUse.DeviceField], call.Path, call.Locator));
        Assert.Contains("Microfonul a fost folosit de apel.exe", Of("microphone", "apel.exe").Summary);
        Assert.Contains("(sub un minut). Arată programul, nu ce s-a înregistrat.", Of("microphone", "apel.exe").Summary);
        var where = Of("location", "svchost.exe");
        Assert.Contains("Locația stației a fost folosită de svchost.exe (serviciul lfsvc), un cont al sistemului (S-1-5-18), de la", where.Summary);
        Assert.Contains("(1 minut). Arată programul, nu locul.", where.Summary);
        Assert.Contains("Dreptul de a captura ecranul a fost folosit de apel.exe", Of("graphicsCaptureProgrammatic", "apel.exe").Summary);
        Assert.All(rows.Where(e => e.Source == CapabilityHistoryParser.OtherSource), e => Assert.False(e.Fields.ContainsKey(CapabilityUse.DeviceField)));
        Assert.Contains("Camera a fost folosită de aplicația Vendor.Camera_8wekyb3d8bbwe, contul", Of("webcam", "Vendor.Camera_8wekyb3d8bbwe").Summary);
        Assert.Contains("(90 de minute)", Of("webcam", "Vendor.Camera_8wekyb3d8bbwe").Summary);
    }

    [Fact]
    public void The_form_of_the_first_windows_11_is_read_and_an_empty_history_is_empty()
    {
        Assert.Equal("apel.exe", Assert.Single(Parse(Database(Schema(names: false) + Use(Ft(T0), Ft(T0.AddMinutes(2))))).Rows).Process);
        var (none, r) = Parse(Database(Schema()), notes: CapabilityHistoryParser.NoWalNote);
        Assert.Empty(none);
        Assert.Equal(EvidenceStatus.Empty, r.Status);
        Assert.Empty(r.Gaps);
    }

    [Fact]
    public void A_refused_request_is_not_a_use()
    {
        var row = Assert.Single(Parse(Database(Schema() + Use(0, Ft(T0), blocked: 1))).Rows);
        Assert.Equal($"Windows a refuzat o cerere: apel.exe a cerut camera, contul {Sid}, 2026-11-20 08:00 UTC. Un refuz nu este o folosire.", row.Summary);
        Assert.False(row.Fields.ContainsKey(CapabilityUse.DeviceField));
        Assert.Contains("fără o oră care să poată fi citită", Assert.Single(Parse(Database(Schema() + Use(0, 0, blocked: 1))).Rows).Summary);
    }

    [Fact]
    public void Times_that_make_no_sense_are_said_as_unknown()
    {
        var (rows, r) = Parse(Database(Schema()
            + Use(Ft(T0), 0) + Use(Ft(T0), Ft(T0.AddHours(-1))) + Use(-5, Ft(T0)) + Use(long.MaxValue, 0) + Use(Ft(T0), -5) + Use("'ieri'", "x'00'") + Use(0, 0) + Use(Ft(DateTime.UtcNow.AddYears(5)), 0)
            + Use(Ft(new DateTime(1999, 1, 1, 0, 0, 0, DateTimeKind.Utc)), 0)));
        string Of(int id) => rows.Single(e => e.Locator == "NonPackagedUsageHistory.rowid=" + id).Summary;
        Assert.Equal(9, rows.Count);
        Assert.Contains("fără oprire notată (era în folosire la copierea bazei sau programul se oprise brusc)", Of(1));
        Assert.Contains("cu o oră de oprire dinaintea pornirii (2026-11-20 07:00 UTC), deci cel puțin una dintre ore nu este reală", Of(2));
        Assert.Contains("până la 2026-11-20 08:00 UTC, fără o oră de pornire care să poată fi citită", Of(3));
        Assert.Contains("fără o oră de oprire care să poată fi citită", Of(5));
        foreach (var i in new[] { 4, 6, 7, 8, 9 }) Assert.Contains("fără ore care să poată fi citite", Of(i));
        Assert.Equal(4, rows.Count(e => e.Time.IsKnown));
        Assert.StartsWith("6 folosiri au în bază o oră care nu poate fi reală", Assert.Single(r.Gaps, g => g.Artifact == Name).Reason);
    }

    [Fact]
    public void Texts_of_a_hostile_database_are_cut_and_cleaned()
    {
        var evil = "INSERT INTO BinaryFullPaths VALUES (7, 'C:\\x\\' || char(8238) || 'gpj' || char(27) || '[31m' || char(10) || '.exe'), (8, 'C:\\' || replace(hex(zeroblob(524288)), '0', 'a') || '.exe'), (9, x'ff00ff');";
        var (rows, _) = Parse(Database(Schema() + evil + Use(Ft(T0), Ft(T0), program: 7) + Use(Ft(T0), Ft(T0), program: 8) + Use(Ft(T0), Ft(T0), program: 9) + Use(Ft(T0), Ft(T0), program: 99, user: 99)));
        Assert.Equal(4, rows.Count);
        Assert.All(rows, e => Assert.DoesNotContain(e.Summary + e.Path + e.Process, c => char.IsControl(c) || c == '\u202E'));
        Assert.All(rows, e => Assert.True(e.Summary.Length < 5_000, e.Summary.Length.ToString()));
        Assert.StartsWith("Camera a fost folosită de un program al cărui nume nu este în bază, contul nu este scris în bază, de la", rows.Single(e => e.Locator.EndsWith("=4")).Summary);
    }

    // ---- databases that are not what they seem ----

    [Fact]
    public void Another_form_of_the_database_is_a_gap_with_its_reason()
    {
        var other = Parse(Database("CREATE TABLE altceva (a);"));
        Assert.Equal(EvidenceStatus.Failed, other.Result.Status);
        Assert.Contains(other.Result.Gaps, g => g.Reason.Contains("tabela „Capabilities” lipsește: baza nu are forma cunoscută"));
        var column = Parse(Database(Schema() + Use(Ft(T0), Ft(T0)) + "ALTER TABLE PackagedUsageHistory RENAME COLUMN UserSid TO Cont;"));
        Assert.Single(column.Rows);                                                     // the other table is read
        Assert.Equal(EvidenceStatus.Partial, column.Result.Status);
        Assert.Contains(column.Result.Gaps, g => g.Artifact == "PackagedUsageHistory" && g.Reason.Contains("nu are coloana UserSid"));
        var text = Path.Combine(_dir, "text", Name);
        Directory.CreateDirectory(Path.GetDirectoryName(text)!);
        File.WriteAllText(text, "nu este o bază de date");
        Assert.Equal((0, EvidenceStatus.Failed), (Parse(text).Rows.Count, Parse(text).Result.Status));
    }

    [Fact]
    public void A_view_in_the_place_of_a_table_is_refused_and_no_trigger_runs()
    {
        var view = Parse(Database(Schema() + "DROP TABLE NonPackagedUsageHistory; CREATE VIEW NonPackagedUsageHistory AS SELECT 1 AS ID, 1 AS LastUsedTimeStart, 1 AS LastUsedTimeStop, 1 AS Capability, 1 AS BinaryFullPath, 1 AS UserSid, 0 AS AccessBlocked;"));
        Assert.Empty(view.Rows);
        Assert.Contains(view.Result.Gaps, g => g.Reason.Contains("este o vedere (VIEW), nu o tabelă reală"));
        var names = Parse(Database(Schema() + Use(Ft(T0), Ft(T0)) + "DROP TABLE Users; CREATE VIEW Users AS SELECT 1 AS ID, 'S-1-5-21-9-9-9-500' AS StringValue;"));
        Assert.Contains("contul nu este scris în bază", Assert.Single(names.Rows).Summary);   // a name is not taken from a view
        var file = Database(Schema() + Use(Ft(T0), Ft(T0)) + "CREATE TRIGGER t AFTER UPDATE ON NonPackagedUsageHistory BEGIN DELETE FROM Users; END;");
        var before = File.ReadAllBytes(file);
        Assert.Contains(Sid, Assert.Single(Parse(file).Rows).Summary);
        Assert.Equal(before, File.ReadAllBytes(file));                                  // the evidence is never opened, only its copy
        Assert.False(File.Exists(file + "-wal"));
    }

    [Fact]
    public void A_million_rows_and_two_gigabytes_stay_within_the_limits()
    {
        var million = Database(Schema() + $"INSERT INTO NonPackagedUsageHistory (LastUsedTimeStart, LastUsedTimeStop, Capability, BinaryFullPath, UserSid, AccessBlocked) WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM n WHERE x < 1000000) SELECT {Ft(T0)}, {Ft(T0)}, 1, 1, 1, 0 FROM n;");
        var (rows, r) = Parse(million, maxRows: 1_000);
        Assert.Equal(1_000, rows.Count);
        Assert.Equal("NonPackagedUsageHistory.rowid=1000000", rows[^1].Locator);        // the last ones, in their order
        Assert.Contains(r.Gaps, g => g.Reason.Contains("fișierul are 1.000.000 de folosiri, peste limita pentru un fișier"));
        var huge = Database(Schema());
        using (var f = new FileStream(huge, FileMode.Open, FileAccess.Write)) f.SetLength(2L * 1024 * 1024 * 1024);
        var big = Parse(huge);
        Assert.Empty(big.Rows);
        Assert.NotEqual(EvidenceStatus.Success, big.Result.Status);
        Assert.NotEmpty(big.Result.Error);
    }

    // ---- the -wal ----

    [Fact]
    public void The_rows_that_are_only_in_the_wal_are_read_and_its_absence_is_said()
    {
        var pair = Pair(Schema() + Use(Ft(T0), Ft(T0)), Use(Ft(T0.AddDays(1)), Ft(T0.AddDays(1))));
        var both = Parse(pair);
        Assert.Equal(2, both.Rows.Count);
        Assert.Empty(both.Result.Gaps);
        File.Delete(pair + "-wal");
        var alone = Parse(pair);
        Assert.Single(alone.Rows);
        Assert.Contains(alone.Result.Gaps, g => g.Artifact == Name + "-wal" && g.Reason.Contains("baza a fost adusă fără fișierul -wal de lângă ea"));
        Assert.DoesNotContain(Parse(pair, notes: CapabilityHistoryParser.NoWalNote).Result.Gaps, g => g.Artifact == Name + "-wal");
    }

    [Fact]
    public void A_wal_of_another_database_is_not_applied_and_that_is_said()
    {
        var mine = Database(Schema() + Use(Ft(T0), Ft(T0.AddMinutes(3))));
        var other = Pair("CREATE TABLE a (x); CREATE TABLE b (x);", "INSERT INTO a VALUES (randomblob(3000)); INSERT INTO b VALUES (randomblob(3000)); CREATE TABLE c (x);");
        File.Copy(other + "-wal", mine + "-wal");
        var (rows, r) = Parse(mine);
        Assert.Contains("(3 minute)", Assert.Single(rows).Summary);
        Assert.Equal(EvidenceStatus.Partial, r.Status);
        Assert.Contains(r.Gaps, g => g.Artifact == Name + "-wal" && g.Reason == "fișierul nu se potrivește cu baza și nu a fost aplicat");
        File.WriteAllBytes(mine + "-wal", new byte[5000]);                              // zeros: SQLite finds nothing in it
        Assert.Single(Parse(mine).Rows);
    }

    private const int Frame = 24 + 4096;

    /// <summary>SQLite leaves out, without a word, a -wal whose header or whose frames are damaged: the last uses would be missing from a history that is read as whole (R30-5).</summary>
    [Theory]
    [InlineData("antet", 1)]
    [InlineData("suma antetului", 1)]
    [InlineData("mărimea paginii", 1)]
    [InlineData("tăiat la 1.000 de octeți", 1)]
    [InlineData("numai o parte din antet", 1)]
    [InlineData("sarea primului cadru", 1)]
    [InlineData("conținutul primului cadru", 1)]
    [InlineData("conținutul ultimului cadru", 3)]     // what is before it is applied
    [InlineData("ultimul cadru tăiat", 3)]
    [InlineData("zerouri după ultimul cadru", 4)]
    [InlineData("zerouri în locul ultimului cadru", 3)]
    public void A_damaged_wal_is_said(string what, int rows)
    {
        var pair = Pair(Schema() + Use(Ft(T0), Ft(T0)), string.Concat(Enumerable.Range(1, 3).Select(i => Use(Ft(T0.AddDays(i)), Ft(T0.AddDays(i))))));
        Assert.Equal(4, Parse(pair).Rows.Count);
        var wal = File.ReadAllBytes(pair + "-wal");
        Assert.Equal((0, true), ((wal.Length - 32) % Frame, wal.Length > 32 + 2 * Frame));
        switch (what)
        {
            case "antet": wal[0] ^= 0xFF; break;
            case "suma antetului": wal[25] ^= 1; break;
            case "mărimea paginii": wal[10] = 0x20; break;
            case "tăiat la 1.000 de octeți": wal = wal[..1000]; break;
            case "numai o parte din antet": wal = wal[..20]; break;
            case "sarea primului cadru": wal[32 + 9] ^= 1; break;
            case "conținutul primului cadru": wal[32 + 24 + 100] ^= 1; break;
            case "conținutul ultimului cadru": wal[^100] ^= 1; break;
            case "zerouri după ultimul cadru": wal = [.. wal, .. new byte[2 * Frame]]; break;   // whole frames that were never written, as after a power cut
            case "zerouri în locul ultimului cadru": wal.AsSpan(wal.Length - Frame).Clear(); break;
            default: wal = wal[..^100]; break;
        }
        File.WriteAllBytes(pair + "-wal", wal);
        var (read, r) = Parse(pair);
        Assert.Equal((rows, EvidenceStatus.Partial), (read.Count, r.Status));
        var gap = Assert.Single(r.Gaps, g => g.Artifact == Name + "-wal");
        Assert.Contains(rows > 1 ? "date care nu se leagă de cele dinainte: resturile unei scrieri abandonate, o copie făcută în timpul scrierii sau o deteriorare; bazei i s-a aplicat numai partea dinainte" : "deteriorat", gap.Reason);
        Assert.Contains("Ultimele înregistrări", gap.Impact);
        Assert.Equal(wal, File.ReadAllBytes(pair + "-wal"));                            // the evidence stays as it was
    }

    [Fact]
    public void An_empty_wal_and_the_frames_of_an_earlier_round_are_normal()
    {
        var closed = Database(Schema() + Use(Ft(T0), Ft(T0)));
        File.WriteAllBytes(closed + "-wal", []);
        var (rows, r) = Parse(closed);
        Assert.Equal((1, EvidenceStatus.Success, 0), (rows.Count, r.Status, r.Gaps.Count));

        // written, moved into the database, then begun again from the start of the file: the old frames stay behind the new ones
        var live = Database(Schema());
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = live, Pooling = false }.ToString());
        c.Open();
        Do(c, "PRAGMA journal_mode=WAL; PRAGMA wal_autocheckpoint=0;" + string.Concat(Enumerable.Range(1, 6).Select(i => Use(Ft(T0.AddDays(i)), Ft(T0.AddDays(i))))));
        Do(c, "PRAGMA wal_checkpoint(RESTART);");
        Do(c, Use(Ft(T0), Ft(T0)));
        var copy = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "reluat")).FullName, Name);
        foreach (var side in new[] { "", "-wal" })
            using (var from = new FileStream(live + side, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var to = File.Create(copy + side)) from.CopyTo(to);
        var wal = File.ReadAllBytes(copy + "-wal");
        Assert.False(wal.AsSpan(16, 8).SequenceEqual(wal.AsSpan(wal.Length - Frame + 8, 8)));   // the last frame is of the earlier round
        (rows, r) = Parse(copy);
        Assert.Equal((7, 0), (rows.Count, r.Gaps.Count));
    }

    [Theory]
    [InlineData("'x'")]
    [InlineData("x'01'")]
    [InlineData("0.5")]
    [InlineData("7")]
    public void A_value_of_the_refusal_that_cannot_be_read_is_not_a_refusal(string value)
    {
        var rows = Parse(Database(Schema() + Use(Ft(T0), Ft(T0.AddMinutes(3)), blocked: value))).Rows;
        var row = Assert.Single(rows);
        Assert.Equal($"Camera a fost folosită sau numai cerută de apel.exe, contul {Sid}, de la 2026-11-20 08:00 UTC până la 2026-11-20 08:03 UTC (3 minute); valoarea care spune dacă Windows a refuzat cererea (AccessBlocked) nu poate fi citită. "
            + "Arată programul, nu ce s-a filmat.", row.Summary);
        var facts = new AirGapFacts { EvidenceId = "EV-FACTS", CollectedUtc = T0, Hardware = [new() { Name = "Integrated Camera", PnpClass = "Camera", InstanceId = @"USB\VID_1\C", Enabled = true }] };
        var f = Assert.Single(Wp14Rules.Run(rows, () => "F-1", new Wp14Input { Scope = TestScopes.Valid(), Facts = facts }), f => f.RuleId == "AIRGAP-COVERT-HARDWARE");
        Assert.Contains("camera a fost folosită sau numai cerută de apel.exe", f.Description);   // it does not leave the rule about cameras
    }

    // ---- the rule and the masked report ----

    [Fact]
    public void The_rule_about_cameras_takes_the_history_in_one_finding()
    {
        var facts = new AirGapFacts { EvidenceId = "EV-FACTS", CollectedUtc = T0, Hardware = [new() { Name = "Integrated Camera", PnpClass = "Camera", InstanceId = @"USB\VID_1\C", Enabled = true }] };
        var rows = Parse(Database(Schema() + Use(Ft(T0), Ft(T0.AddMinutes(3))) + Use(Ft(T0.AddHours(1)), Ft(T0.AddHours(1))) + Use(0, Ft(T0.AddHours(9)), program: 2, blocked: 1))).Rows;
        var f = Assert.Single(Wp14Rules.Run(rows, () => "F-1", new Wp14Input { Scope = TestScopes.Valid(), Facts = facts }), f => f.RuleId == "AIRGAP-COVERT-HARDWARE");
        Assert.Contains("Separat, urmele copiate în caz arată ultima folosire notată de Windows: camera a fost folosită de apel.exe (", f.Description);
        Assert.DoesNotContain("svchost.exe", f.Description);                            // a refused request is not the last use
        Assert.Equal("NonPackagedUsageHistory.rowid=2", f.SupportingEvidence[^1].Locator);
    }

    [Fact]
    public void The_masked_report_hides_the_account_and_the_folder_of_a_person()
    {
        var rows = Parse(Database(Schema() + Use(Ft(T0), Ft(T0.AddMinutes(3))))).Rows;
        var masked = PiiMasker.FromTimeline(rows);
        Assert.DoesNotContain("2222222222", masked.Mask(rows[0].Summary));
        Assert.DoesNotContain("popescu", masked.Mask(rows[0].Path));
        Assert.Contains("(3 minute)", masked.Mask(rows[0].Summary));
    }

    // ---- collection and import ----

    private CaseWorkspace Case() => InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "camera", TestScopes.Valid());

    [Fact]
    public void The_collector_copies_the_database_with_its_wal_and_the_pipeline_reads_both()
    {
        var live = Pair(Schema() + Use(Ft(T0), Ft(T0)), Use(Ft(T0.AddDays(1)), Ft(T0.AddDays(1).AddMinutes(4))));
        var ws = Case();
        var o = new CapabilityHistoryCollector(live, shadowIds: () => new HashSet<string>()).Collect(new CollectorContext { Case = ws, IsElevated = true }, default);
        Assert.Equal((EvidenceStatus.Success, 2, 0), (o.Status, o.Evidence.Count, o.Errors.Count));
        Assert.All(o.Evidence, e => Assert.Equal("CapabilityHistoryCollector", e.Collector));
        var db = o.Evidence.Single(e => e.SourceType == CapabilityHistoryParser.SourceTypeName);
        Assert.Equal(Path.Combine(ws.Root, db.StoredPath) + "-wal", Path.Combine(ws.Root, o.Evidence.Single(e => e.SourceType == CapabilityHistoryParser.WalSourceType).StoredPath));
        var r = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
        Assert.Equal(2, r.Timeline.Count(e => e.Source == CapabilityUse.EventSource));
        Assert.Contains(r.Parsing, p => p.Status == EvidenceStatus.SkippedByDesign && p.Error.Contains("însoțitor (-wal) al istoricului camerei"));
    }

    [Fact]
    public void What_is_not_on_the_station_or_cannot_be_copied_is_said()
    {
        CollectorOutcome Go(string path, int build = 26100) => new CapabilityHistoryCollector(path, build, (_, _, _, _, _) => new VssCopyResult(1, "esentutl"), () => new HashSet<string>())
            .Collect(new CollectorContext { Case = Case(), IsElevated = false }, default);
        var none = Path.Combine(_dir, "lipsa", Name);
        var missing = Go(none);
        Assert.Equal((EvidenceStatus.NotAvailable, SourceAbsence.Undetermined), (missing.Status, missing.Absence));
        Assert.Contains("lipsește; Windows îl ține de la Windows 11 22H2", Assert.Single(missing.Errors));
        var old = Go(none, 19045);
        Assert.Equal((EvidenceStatus.Empty, 0), (old.Status, old.Errors.Count));        // Windows 10 does not keep it
        var large = Database(Schema());
        using (var f = new FileStream(large, FileMode.Open, FileAccess.Write)) f.SetLength(CapabilityHistoryParser.MaxFileBytes + 1);
        Assert.Contains("peste limita de", Assert.Single(Go(large).Errors));
        File.WriteAllBytes(large, []);
        Assert.Equal(EvidenceStatus.Failed, Go(large).Status);
        Assert.Contains("este gol", Assert.Single(Go(large).Errors));
        // no -wal on the station: the note says it, and the parser does not ask for one
        var closed = Go(Database(Schema()));
        Assert.Contains(CapabilityHistoryParser.NoWalNote, Assert.Single(closed.Evidence).Notes);
        Assert.Contains(InvestigationPipeline.AllCollectors, c => c is CapabilityHistoryCollector);
    }

    /// <summary>Customer run on Windows Server 2025, 24 December: Windows refuses the file to the administrators too, so the source was never read on a running station.</summary>
    [Fact]
    public void What_Windows_keeps_for_its_service_is_read_with_the_backup_right_of_the_administrator()
    {
        var live = Pair(Schema() + Use(Ft(T0), Ft(T0)), Use(Ft(T0.AddDays(1)), Ft(T0.AddDays(1).AddMinutes(4))));
        var backup = new List<string>();
        CollectorOutcome Go(Func<string, Stream> refused) => new CapabilityHistoryCollector(live, 26100, (_, _, _, _, _) => throw new InvalidOperationException("no shadow copy for a refusal"), () => new HashSet<string>(),
            path => throw new UnauthorizedAccessException($"Access to the path '{path}' is denied."), refused).Collect(new CollectorContext { Case = Case(), IsElevated = true }, default);
        var o = Go(path => { backup.Add(Path.GetFileName(path)); return File.OpenRead(path); });
        Assert.Equal((EvidenceStatus.Success, 2, 0), (o.Status, o.Evidence.Count, o.Errors.Count));
        Assert.Equal([Name + "-wal", Name], backup);
        Assert.All(o.Evidence, e => Assert.Contains("SeBackupPrivilege", e.Notes));

        // without the right (not started as an administrator) the person is told what to do
        var not = Go(path => throw new UnauthorizedAccessException());
        Assert.Equal((EvidenceStatus.Failed, 0, 2), (not.Status, not.Evidence.Count, not.Errors.Count));
        Assert.All(not.Errors, e => Assert.Contains("porniți aplicația cu „Executare ca administrator”", e));
    }

    /// <summary>A file like the one of Windows: only SYSTEM is on its list. Runs only as an administrator of a Windows (the build machine).</summary>
    [Fact]
    public void On_Windows_the_backup_right_opens_a_file_that_refuses_the_administrators()
    {
        if (!OperatingSystem.IsWindows() || !new System.Security.Principal.WindowsPrincipal(System.Security.Principal.WindowsIdentity.GetCurrent()).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator)) return;
        var path = Path.Combine(_dir, "pastrat.db");
        File.WriteAllText(path, "conținut");
        void Rights(bool inherited)
        {
            var acl = new System.Security.AccessControl.FileSecurity();
            acl.SetAccessRuleProtection(isProtected: !inherited, preserveInheritance: false);
            if (!inherited) acl.AddAccessRule(new(new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.LocalSystemSid, null), System.Security.AccessControl.FileSystemRights.FullControl, System.Security.AccessControl.AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(acl);
        }
        Rights(inherited: false);
        try
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.OpenRead(path).Dispose());
            using (var s = new StreamReader(LogAnalyzer.Dfir.IO.WindowsDataRootSystem.OpenForBackup(path))) Assert.Equal("conținut", s.ReadToEnd());
            // the right was only used for that one opening
            Assert.Throws<UnauthorizedAccessException>(() => File.OpenRead(path).Dispose());
        }
        finally { Rights(inherited: true); }   // rights that were read and not changed would not be written back (DataRootGuardTests does the same)
    }

    [Fact]
    public void An_imported_database_takes_the_wal_beside_it_once()
    {
        var pair = Pair(Schema() + Use(Ft(T0), Ft(T0)), Use(Ft(T0.AddDays(1)), Ft(T0.AddDays(1))));
        var ws = Case();
        var items = InvestigationPipeline.Import(ws, [pair, pair + "-wal"]);
        Assert.Equal([CapabilityHistoryParser.SourceTypeName, CapabilityHistoryParser.WalSourceType], items.Select(i => i.SourceType));
        Assert.Equal(2, new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false).Timeline.Count(e => e.Source == CapabilityUse.EventSource));
        var other = Path.Combine(Directory.CreateDirectory(Path.Combine(_dir, "nu")).FullName, Name);
        File.WriteAllText(other, "nu este o bază de date");
        Assert.Equal("file", InvestigationPipeline.ImportType(other));   // the name without a database
    }
}
