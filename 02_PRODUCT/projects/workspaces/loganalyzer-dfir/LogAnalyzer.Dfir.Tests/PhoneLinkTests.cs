using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The phones linked through „Legătura cu telefonul”: only the presence and the dates of the files, from synthetic profiles.</summary>
public sealed class PhoneLinkTests : IDisposable
{
    private const string Sid = "S-1-5-21-1111111111-2222222222-3333333333-100", Package = @"AppData/Local/Packages/Microsoft.YourPhone_8wekyb3d8bbwe";
    private static readonly DateTime T0 = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Directory.CreateTempSubdirectory("telefon_").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the evidence of a case is read-only
        Directory.Delete(_dir, true);
    }

    private UserProfileEntry Profile(string name, int n) => new(Sid + n, Directory.CreateDirectory(Path.Combine(_dir, "Users", name)).FullName);

    private void Phone(string user, string device, DateTime written, params string[] files)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "Users", user, Package, "LocalCache", "Indexed", device, "System", "Database")).FullName;
        foreach (var name in files)
        {
            var f = Path.Combine(folder, name);
            File.WriteAllText(f, "CONTINUT-SECRET");
            File.SetCreationTimeUtc(f, written); File.SetLastWriteTimeUtc(f, written);
        }
    }

    /// <summary>The profiles, read as the collector reads them. A path without a drive letter is refused by the gate of the profile paths, so on another system the folders are read past it.</summary>
    private static List<PhoneLinkProfile> Read(params UserProfileEntry[] profiles) => OperatingSystem.IsWindows()
        ? PhoneLinkCollector.Read(profiles)
        : [.. profiles.Where(p => UserArtifactsCollector.IsSid(p.KeyName)).Select(p => PhoneLinkCollector.ReadProfile(Path.GetFileName(p.ProfilePath), p))];

    private (List<TimelineEvent> Rows, ParseResult Result) Parse(string json)
    {
        var f = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(f, json);
        var item = new EvidenceItem { EvidenceId = "EV-T", CaseId = "C", Source = "s", SourceType = PhoneLinkCollector.SourceType, StoredPath = f, OriginalPath = f };
        var sink = new ListSink();
        using (CaseClock.Use(TimeZoneInfo.Utc)) return (sink.Events, new PhoneLinkParser().Parse(item, f, sink, default));
    }

    [Fact]
    public void Only_a_folder_with_the_database_of_a_phone_means_a_linked_phone()
    {
        var one = Profile("popescu", 1); var two = Profile("ionescu", 2); var none = Profile("fara", 3); var never = Profile("nou", 4);
        Phone("popescu", "0a1b", T0, "phone.db", "photos.db");
        Phone("ionescu", "0a1b", T0.AddDays(1), "phone.db");
        Phone("ionescu", "2c3d", T0.AddDays(5), "photos.db");
        Directory.CreateDirectory(Path.Combine(_dir, "Users", "fara", Package, "Settings"));      // every Windows 11 has this folder
        Phone("fara", "4e5f", T0, "settings.db");                                                 // a folder without the files of a phone
        var found = Read(one, two, none, never, new("nu-este-un-sid", one.ProfilePath));
        Assert.Equal([("popescu", 1), ("ionescu", 2), ("fara", 0), ("nou", 0)], found.Select(p => (p.Account, p.Phones)));
        Assert.All(found, p => Assert.Equal("", p.Unread));

        var json = PhoneLinkCollector.ToJson(found, DateTimeOffset.UtcNow);
        Assert.DoesNotContain("CONTINUT-SECRET", json);
        var (rows, r) = Parse(json);
        Assert.Equal((2, 0), (rows.Count, r.Gaps.Count));
        Assert.Equal("În profilul „ionescu” sunt fișierele a 2 telefoane legate prin aplicația Windows „Legătura cu telefonul” (cea mai veche dată a lor: 2026-11-21 08:00 UTC; ultima scriere: 2026-11-25 08:00 UTC). "
            + "Arată că un telefon este sau a fost legat aici; mesajele, contactele și pozele nu au fost deschise.", rows[1].Summary);
        Assert.Contains("sunt fișierele unui telefon legat prin", rows[0].Summary);
        Assert.Equal(new DateTimeOffset(T0.AddDays(5)), rows[1].Time.Utc);
        Assert.DoesNotContain("ionescu", PiiMasker.FromTimeline([new TimelineEvent { Time = rows[1].Time, Source = rows[1].Source, EvidenceId = "EV-T", Summary = rows[1].Summary }]).Mask(rows[1].Summary));
    }

    [Fact]
    public void A_profile_that_cannot_be_read_is_said_and_is_not_no_phone()
    {
        var gap = Assert.Single(Parse(PhoneLinkCollector.ToJson([new("ionescu", Sid + 2, 0, "acces refuzat", null, null)], DateTimeOffset.UtcNow)).Result.Gaps);
        Assert.Equal(("profilul „ionescu” nu a putut fi citit (acces refuzat)", "Nu se știe dacă acolo a fost legat un telefon", EvidenceStatus.Partial), (gap.Reason, gap.Impact, gap.Status));
        // a path that is not on this computer is never asked
        var far = Assert.Single(PhoneLinkCollector.Read([new(Sid + 5, @"\\server\profil")]));
        Assert.Contains("nu este locală", far.Unread);
        Assert.Equal(0, far.Phones);
    }

    [Fact]
    public void The_control_of_the_station_tells_a_linked_phone_beside_its_result()
    {
        PhoneLinkProfile P(string account, int phones, string unread = "") => new(account, Sid + 1, phones, unread, null, null);
        Assert.Equal("un telefon este sau a fost legat prin aplicația Windows „Legătura cu telefonul”, în profilul „ionescu”, profilul „popescu”; 1 profil nu a putut fi citit, deci nu se știe dacă acolo a fost legat un telefon",
            PhoneLinkCollector.InWords([P("ionescu", 1), P("popescu", 2), P("fara", 0), P("altul", 0, "acces refuzat")]));
        Assert.Equal("în profilurile citite nu sunt fișierele unui telefon legat prin aplicația Windows „Legătura cu telefonul”", PhoneLinkCollector.InWords([P("fara", 0)]));
        Assert.Equal("1 profil nu a putut fi citit, deci nu se știe dacă acolo a fost legat un telefon", PhoneLinkCollector.InWords([P("altul", 0, "acces refuzat")]));
        Assert.Equal("", PhoneLinkCollector.InWords([]));                               // no profile list: nothing is claimed
        var f = new StationFacts { Host = "LAB-PC", CollectedUtc = T0, PeriodStartUtc = T0.AddDays(-90), PeriodEndUtc = T0, IsAdministrator = true, Posture = LogAnalyzer.Core.Services.Edition.StationPosture.Standalone };
        f.Settings["Net.AdapterCount"] = "1";
        ControlCheck N05() => ControlEvaluator.Evaluate(f).Checks.Single(c => c.Id == "N05");
        var before = N05();
        f.Settings["Phone.Linked"] = PhoneLinkCollector.InWords([P("ionescu", 1)]);
        var after = N05();
        Assert.Equal(before.Status, after.Status);
        Assert.Equal("separat, nu este un adaptor și nu schimbă rezultatul: un telefon este sau a fost legat prin aplicația Windows „Legătura cu telefonul”, în profilul „ionescu”", after.Evidence[^1]);
    }

    [Fact]
    public void More_profiles_and_more_phones_than_the_limits_are_cut()
    {
        for (int i = 0; i < PhoneLinkCollector.MaxPhones + 5; i++) Phone("popescu", $"t{i:000}", T0, "phone.db");
        Assert.Equal(PhoneLinkCollector.MaxPhones, Assert.Single(Read(Profile("popescu", 1))).Phones);
        var empty = Profile("nou", 2);
        var many = PhoneLinkCollector.Read(Enumerable.Range(0, PhoneLinkCollector.MaxProfiles + 5).Select(i => new UserProfileEntry(Sid + i, empty.ProfilePath)));
        Assert.Equal(PhoneLinkCollector.MaxProfiles + 1, many.Count);
        var gaps = Parse(PhoneLinkCollector.ToJson(many, DateTimeOffset.UtcNow)).Result.Gaps;
        Assert.Contains("limita de 200 de profiluri a fost atinsă", gaps[^1].Reason);
        Assert.Equal(OperatingSystem.IsWindows() ? 1 : PhoneLinkCollector.MaxProfiles + 1, gaps.Count);   // elsewhere each path (no drive letter) is refused and said too
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("[]")]
    [InlineData("{\"schema\":\"la.phonelink/1\"}")]
    [InlineData("{\"schema\":\"altceva\",\"profiles\":[]}")]
    [InlineData("nu este json")]
    public void Another_file_is_refused(string json)
    {
        var (rows, r) = Parse(json);
        Assert.Empty(rows);
        Assert.Equal(EvidenceStatus.Failed, r.Status);
    }

    [Fact]
    public void Hostile_values_are_cleaned_or_counted_as_unreadable()
    {
        var (rows, r) = Parse("{\"schema\":\"la.phonelink/1\",\"profiles\":[7,{\"account\":\"a\\u202eb\\u001b\\n" + new string('x', 5000) + "\",\"sid\":5,\"phones\":3,\"firstUtc\":\"ieri\",\"lastUtc\":\"2999-01-01T00:00:00Z\"},{\"phones\":\"doi\"},{\"phones\":-1}]}");
        var row = Assert.Single(rows);
        Assert.DoesNotContain(row.Summary, c => char.IsControl(c) || c == '\u202E');
        Assert.True(row.Summary.Length < 1_000);
        Assert.False(row.Time.IsKnown);
        Assert.Contains("fără date care să poată fi citite", row.Summary);
        Assert.Equal(3, r.MalformedRecords);
    }

    [Fact]
    public void The_collector_writes_what_it_saw_and_the_pipeline_reads_it()
    {
        Phone("popescu", "0a1b", T0, "phone.db");
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "telefon", TestScopes.Valid());
        var o = new PhoneLinkCollector(() => [Profile("popescu", 1)]).Collect(new CollectorContext { Case = ws, IsElevated = false }, default);
        Assert.Equal((EvidenceStatus.Success, 0), (o.Status, o.Errors.Count));
        var stored = Path.Combine(ws.Root, Assert.Single(o.Evidence).StoredPath);
        Assert.Equal(PhoneLinkCollector.SourceType, InvestigationPipeline.ImportType(stored));
        Assert.Single(Directory.GetFiles(ws.Root, "*", SearchOption.AllDirectories), f => f.Contains("phone", StringComparison.OrdinalIgnoreCase));   // no database is copied
        var json = Path.Combine(_dir, "telefoane.json");
        File.WriteAllText(json, PhoneLinkCollector.ToJson(Read(Profile("popescu", 1)), DateTimeOffset.UtcNow));
        var imported = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "importat", TestScopes.Valid());
        Assert.Equal(PhoneLinkCollector.SourceType, Assert.Single(InvestigationPipeline.Import(imported, [json])).SourceType);
        var row = Assert.Single(new InvestigationPipeline().Run(imported, CollectionProfile.Quick, collect: false).Timeline, e => e.Source == PhoneLinkParser.EventSource);
        Assert.Equal(new DateTimeOffset(T0), row.Time.Utc);
        // the snapshot of the collector itself: a row on Windows, elsewhere (no drive letter) the reason why the profile was not read
        var (rows, parsed) = Parse(File.ReadAllText(stored));
        Assert.Equal(OperatingSystem.IsWindows() ? (1, 0) : (0, 1), (rows.Count, parsed.Gaps.Count));
        var failed = new PhoneLinkCollector(() => throw new UnauthorizedAccessException()).Collect(new CollectorContext { Case = ws, IsElevated = false }, default);
        Assert.Equal((EvidenceStatus.Failed, 0), (failed.Status, failed.Evidence.Count));
        Assert.Contains("lista profilurilor (ProfileList) nu a putut fi citită", Assert.Single(failed.Errors));
        Assert.Contains(InvestigationPipeline.AllCollectors, c => c is PhoneLinkCollector);
    }
}
