using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Windows.Parsers;
using LogAnalyzer.Verification;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The SRUM table „Application Resource Usage” (what each program used, hour by hour) summed per program, account and day. The records are synthetic: the database itself is read by Windows
/// (CorpusRegressionTests, on a real SRUDB.dat).
/// </summary>
public sealed class SrumResourceUseTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private const int App = 10, Host = 11, Store = 12, User = 20, System = 21;
    private const string Sid = "S-1-5-21-1-2-3-1001", Path = @"\Device\HarddiskVolume3\Program Files\Unealta\unealta.exe";

    private static readonly Dictionary<int, string> Names = new()
    {
        [App] = Path, [Host] = "!!svchost.exe!2054/02/06:15:19:25!1642e![netsvcs] [Winmgmt]", [Store] = "Firma.Calculator_10.2.0.0_x64__8wekyb3d8bbwe", [User] = Sid, [System] = "S-1-5-18",
    };

    private static DateTime At(int day, int hour, int minute = 19) => new(2026, 12, day, hour, minute, 0, DateTimeKind.Utc);

    private static SrumResourceUse.Hour H(DateTime at, int? app = App, int? user = User, long? fgRead = 0, long? fgWritten = 0, long? bgRead = 0, long? bgWritten = 0, long? fgCycles = 0, long? bgCycles = 1000) =>
        new(at.ToOADate(), app, user, fgCycles, bgCycles, fgRead, fgWritten, bgRead, bgWritten);

    private static (List<TimelineEvent> Rows, ParseResult Result) Emit(SrumResourceUse use, Dictionary<int, string>? names = null)
    {
        use.Names = names ?? Names;
        var sink = new ListSink();
        var r = new ParseResult { EvidenceId = "EV-1", Parser = "SrumNetworkParser", ParserVersion = "1.1" };
        use.Emit(new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "SRUM", SourceType = "srum", StoredPath = "SRUDB.dat", OriginalName = "SRUDB.dat" }, sink, r);
        return (sink.Events.ToList(), r.Finish());
    }

    private static (List<TimelineEvent> Rows, ParseResult Result) Sum(params SrumResourceUse.Hour[] hours) => Sum(null, hours);

    private static (List<TimelineEvent> Rows, ParseResult Result) Sum(Dictionary<int, string>? names, params SrumResourceUse.Hour[] hours)
    {
        var use = new SrumResourceUse(SrumResourceUse.MaxGroups, Now, Now);
        foreach (var h in hours) use.Add(h);
        return Emit(use, names);
    }

    [Fact]
    public void The_hours_of_a_program_are_one_row_a_day_with_what_it_read_and_wrote()
    {
        var (rows, r) = Sum(H(At(1, 15), fgRead: 2_000_000, fgWritten: 500_000, fgCycles: 5), H(At(1, 8), bgRead: 1_000_000), H(At(1, 9), bgWritten: 1_500));
        Assert.Equal((EvidenceStatus.Success, 1, 0), (r.Status, r.Records, r.MalformedRecords));
        Assert.Empty(r.Gaps);
        var e = Assert.Single(rows);
        Assert.Equal($"SRUM: programul unealta.exe, contul {Sid}: prezent în 3 ore, între 2026-12-01 07:19 și 15:19 (UTC); a citit 3 MB și a scris 501.500 B pe disc, din care în prim-plan a citit 2 MB și a scris 500.000 B " +
                     "(contoarele Windows pe oră, nu momentul rulării)", e.Summary);
        Assert.Equal(("SRUM resurse", "unealta.exe", Path, Sid, "EV-1"), (e.Source, e.Process, e.Path, e.User, e.EvidenceId));
        Assert.Equal(new DateTimeOffset(At(1, 8)), e.Time.Utc);
        Assert.Equal(("3", "3", "2026-12-01", "2026-12-01T08:19:00Z", "2026-12-01T15:19:00Z", "nu"),
            (e.Fields["Hours"], e.Fields["Records"], e.Fields["Day"], e.Fields["FirstHourUtc"], e.Fields["LastHourUtc"], e.Fields["AtLeast"]));
        Assert.Equal(("2000000", "500000", "1000000", "1500", "5", "3000"), (e.Fields["ForegroundBytesRead"], e.Fields["ForegroundBytesWritten"], e.Fields["BackgroundBytesRead"],
            e.Fields["BackgroundBytesWritten"], e.Fields["ForegroundCycleTime"], e.Fields["BackgroundCycleTime"]));
        Assert.StartsWith(SrumResourceUse.Table + "/AppId=10/UserId=20/ts=2026-12-01T08:19", e.Locator);
        // the rules that look for data sent over the network never see these rows
        Assert.DoesNotContain(e.Fields.Keys, k => k is "BytesSent" or "BytesRecvd");
    }

    [Fact]
    public void Another_program_another_account_and_another_day_are_other_rows()
    {
        var (rows, _) = Sum(H(At(1, 8)), H(At(1, 8), app: Host), H(At(1, 8), user: System), H(At(1, 23, 59)), H(At(2, 1, 0)));
        Assert.Equal(4, rows.Count);
        Assert.Equal(4, rows.Select(e => e.Locator).Distinct().Count());
        Assert.Equal(["2026-12-01", "2026-12-02"], rows.Where(e => e.Process == "unealta.exe" && e.User == Sid).Select(e => e.Fields["Day"]).Order());
    }

    [Fact]
    public void Two_records_of_the_same_hour_are_one_hour()
    {
        var (rows, _) = Sum(H(At(1, 8, 5), bgRead: 10), H(At(1, 8, 45), bgRead: 20));
        var e = Assert.Single(rows);
        Assert.Contains("prezent într-o oră, între 2026-12-01 07:05 și 08:45 (UTC); a citit 30 B și a scris 0 B pe disc, totul în fundal (", e.Summary);
        Assert.Equal(("1", "2"), (e.Fields["Hours"], e.Fields["Records"]));
        // all the hours of a day, with the „de” that the number asks for
        Assert.Contains("prezent în 24 de ore, între 2026-12-01 00:19 și 2026-12-02 00:19 (UTC)", Assert.Single(Sum([.. Enumerable.Range(1, 24).Select(h => H(At(1, 0).AddHours(h)))]).Rows).Summary);
    }

    [Fact]
    public void The_hour_before_midnight_is_told_in_the_day_in_which_it_was()
    {
        // review R28-7: the time of a row is the end of the hour it counts, so 00:00 on the 10th is the work between 23:00 and 24:00 of the 9th
        var e = Assert.Single(Sum(H(At(10, 0, 0))).Rows);
        Assert.Equal("2026-12-09", e.Fields["Day"]);
        Assert.Contains("prezent într-o oră, între 2026-12-09 23:00 și 2026-12-10 00:00 (UTC);", e.Summary);
        // an hour that has minutes on both sides of midnight is told with both ends, together with the hours of the day in which it began
        e = Assert.Single(Sum(H(At(9, 22)), H(At(10, 0))).Rows);
        Assert.Equal("2026-12-09", e.Fields["Day"]);
        Assert.Contains("prezent în 2 ore, între 2026-12-09 21:19 și 2026-12-10 00:19 (UTC);", e.Summary);
        Assert.Equal(["2026-12-09", "2026-12-10"], Sum(H(At(10, 0, 59)), H(At(10, 1, 0))).Rows.Select(r => r.Fields["Day"]));
    }

    // ---- nothing, or not everything ----

    [Fact]
    public void A_table_that_is_missing_empty_or_read_in_part_is_said_with_its_reason()
    {
        var missing = new SrumResourceUse(10, Now, Now) { Error = "JetOpenTable failed (JET error -1305)." };
        var (rows, r) = Emit(missing);
        Assert.Empty(rows);
        var gap = Assert.Single(r.Gaps);
        Assert.Equal((EvidenceStatus.Partial, "SRUM Application Resource Usage"), (gap.Status, gap.Artifact));
        Assert.StartsWith("sursă lipsă: tabela SRUM Application Resource Usage {D10CA2FE-", gap.Reason);
        Assert.Contains("-1305", gap.Reason);

        Assert.EndsWith("există, dar nu are nicio înregistrare", Assert.Single(Sum().Result.Gaps).Reason);

        var part = new SrumResourceUse(10, Now, Now);
        part.Add(H(At(1, 8), bgRead: 5));
        part.Error = "JetMove failed (JET error -1206).";
        (rows, r) = Emit(part);
        Assert.Single(rows);                                    // what was read stays
        Assert.Contains("a fost citită numai în parte (1 înregistrare): JetMove", Assert.Single(r.Gaps).Reason);
    }

    // ---- hostile counters ----

    [Fact]
    public void A_sum_over_the_largest_number_stops_there_and_says_at_least()
    {
        var (rows, _) = Sum(H(At(1, 8), fgRead: long.MaxValue - 1, bgRead: 1, fgCycles: long.MaxValue), H(At(1, 9), fgRead: 5, bgRead: long.MaxValue, fgCycles: 7));
        var e = Assert.Single(rows);
        Assert.Equal(long.MaxValue.ToString(), e.Fields["ForegroundBytesRead"]);
        Assert.Equal(long.MaxValue.ToString(), e.Fields["ForegroundCycleTime"]);
        Assert.Equal("da", e.Fields["AtLeast"]);
        Assert.Contains("a citit cel puțin 9223372 TB și a scris 0 B pe disc, din care în prim-plan a citit cel puțin 9223372 TB și a scris 0 B (", e.Summary);
        Assert.DoesNotContain(e.Fields.Values, v => v.StartsWith('-'));

        // each direction fits, only their total does not
        e = Assert.Single(Sum(H(At(1, 8), fgRead: long.MaxValue, bgRead: 1)).Rows);
        Assert.Contains("a citit cel puțin 9223372 TB", e.Summary);
    }

    [Theory]
    [InlineData(-1L)]
    [InlineData(long.MinValue)]
    [InlineData(null)]
    public void A_counter_that_is_negative_or_missing_is_not_added_and_is_said(long? bad)
    {
        var (rows, r) = Sum(H(At(1, 8), bgRead: 700, bgWritten: bad), H(At(1, 9), bgRead: bad, bgWritten: bad));
        var e = Assert.Single(rows);
        Assert.Contains("a citit cel puțin 700 B și a scris un volum necunoscut pe disc, totul în fundal (", e.Summary);
        Assert.Equal(("700", "0", "da"), (e.Fields["BackgroundBytesRead"], e.Fields["BackgroundBytesWritten"], e.Fields["AtLeast"]));
        Assert.StartsWith("3 contoare sunt negative sau lipsesc din înregistrări și nu au fost adunate", Assert.Single(r.Gaps).Reason);
    }

    [Fact]
    public void A_base_where_every_byte_counter_is_zero_does_not_say_that_nothing_was_read()
    {
        // Windows Server 2019 and 2022 write 0 in all four columns, with real processor time
        var (rows, r) = Sum(H(At(1, 8)), H(At(1, 9), app: Host, user: System));
        Assert.All(rows, e => { Assert.DoesNotContain("0 B", e.Summary); Assert.Contains("nu se știu", e.Summary); });
        var gap = Assert.Single(r.Gaps);
        Assert.Contains("Windows Server 2019 sau 2022", gap.Reason);
        Assert.Contains("nu înseamnă că programele nu au citit", gap.Impact);
        // a 0 beside programs that have bytes is a counter like the others
        (rows, r) = Sum(H(At(1, 8)), H(At(1, 9), app: Host, bgRead: 5));
        Assert.Empty(r.Gaps);
        Assert.Contains(rows, e => e.Summary.Contains("a citit 0 B și a scris 0 B pe disc ("));
    }

    // ---- hostile names ----

    [Fact]
    public void A_record_without_a_program_or_with_an_index_that_has_no_name_says_so()
    {
        var (rows, _) = Sum(H(At(1, 8), app: null, user: null), H(At(1, 8), app: 812, user: 7));
        Assert.All(rows, e => Assert.Equal(("", "", ""), (e.Process, e.Path, e.User)));
        Assert.Contains(rows, e => e.Summary.StartsWith("SRUM: un program neidentificat (înregistrarea nu spune care), un cont neidentificat (înregistrarea nu spune care): prezent"));
        Assert.Contains(rows, e => e.Summary.StartsWith("SRUM: un program fără nume în bază (indicele 812), un cont fără nume în bază (indicele 7): prezent"));
    }

    [Fact]
    public void An_account_known_only_by_its_identifier_is_shown_by_it()
    {
        var e = Assert.Single(Sum(H(At(1, 8), user: System)).Rows);
        Assert.Equal("S-1-5-18", e.User);
        Assert.Contains("contul S-1-5-18:", e.Summary);
    }

    [Theory]
    [InlineData("!!svchost.exe!2054/02/06:15:19:25!1642e![netsvcs] [Winmgmt]", "svchost.exe [netsvcs] [Winmgmt]", "")]
    [InlineData("!!unealta.exe!2026/01/02:10:00:00!0!", "unealta.exe", "")]
    [InlineData("!!unealta.exe!2026/01/02:10:00:00", "unealta.exe", "")]
    [InlineData("!!!!!", "!!!!!", "")]
    [InlineData("Firma.Calculator_10.2.0.0_x64__8wekyb3d8bbwe", "Firma.Calculator_10.2.0.0_x64__8wekyb3d8bbwe", "")]
    [InlineData("System", "System", "")]
    [InlineData(@"\Device\HarddiskVolume3\Windows\System32\cmd.exe", "cmd.exe", @"\Device\HarddiskVolume3\Windows\System32\cmd.exe")]
    [InlineData(@"\Device\HarddiskVolume3\Unelte\", @"\Device\HarddiskVolume3\Unelte\", @"\Device\HarddiskVolume3\Unelte\")]
    [InlineData("   ", "", "")]
    [InlineData("", "", "")]
    public void The_name_of_a_program_is_the_one_a_person_knows(string written, string name, string path) =>
        Assert.Equal((name, path), SrumResourceUse.ProgramOf(written));

    [Fact]
    public void A_hostile_name_is_cut_and_cleaned()
    {
        var names = new Dictionary<int, string>(Names)
        {
            [1] = @"\Device\HarddiskVolume3\" + new string('a', 32_000) + ".exe", [2] = "!!" + new string('b', 32_000) + "!x!y!" + new string('c', 32_000), [3] = new string('d', 32_000),
            [4] = "\\Device\\HarddiskVolume3\\a\u202Efdp.exe", [5] = "nume\r\nrând fals\u0007\u0000", [6] = "cont\u202E\r\nfals" + new string('e', 32_000),
        };
        var (rows, _) = Sum(names, [.. Enumerable.Range(1, 5).Select(i => H(At(1, 8), app: i, user: 6, bgRead: 1))]);
        Assert.Equal(5, rows.Count);
        foreach (var e in rows)
        {
            Assert.InRange(e.Summary.Length, 1, 1_500);
            Assert.InRange(e.Path.Length, 0, 1_200);
            foreach (var text in new[] { e.Summary, e.Process, e.User })
            {
                Assert.DoesNotContain(text, c => char.IsControl(c));
                Assert.DoesNotContain('\u202E', text);
            }
        }
        Assert.Equal(names[4], rows.Single(e => e.Fields["AppId"] == "4").Path);     // as written, like the paths of the other sources
    }

    // ---- how many ----

    [Fact]
    public void A_million_records_are_kept_only_as_their_sums()
    {
        var use = new SrumResourceUse(SrumResourceUse.MaxGroups, Now, Now);
        var start = At(1, 1, 0);
        for (int i = 0; i < 1_000_000; i++) use.Add(H(start.AddHours(i % 48), app: i % 5, bgRead: 1));
        var (rows, r) = Emit(use);
        Assert.Equal((1_000_000L, 10), (use.Records, rows.Count));      // five programs, two days
        Assert.Equal(1_000_000, rows.Sum(e => long.Parse(e.Fields["BackgroundBytesRead"])));
        Assert.Empty(r.Gaps);
    }

    [Fact]
    public void What_does_not_fit_in_the_limit_of_groups_is_summed_apart_and_said()
    {
        var use = new SrumResourceUse(3, Now, Now);
        for (int app = 0; app < 100; app++) use.Add(H(At(1 + app % 2, 8), app: app, bgRead: 10));
        use.Add(H(At(1, 9), app: 0, bgRead: 10));                       // a group that exists still grows
        var (rows, r) = Emit(use);
        Assert.Equal(3, rows.Count);
        Assert.Equal("20", Assert.Single(rows, e => e.Fields["AppId"] == "0").Fields["BackgroundBytesRead"]);
        var gap = Assert.Single(r.Gaps);
        Assert.StartsWith("peste 3 grupe de program, cont și zi; 97 de înregistrări din 2026-12-01 – 2026-12-02 (UTC) sunt adunate la „altele”: a citit 970 B", gap.Reason);
        Assert.Equal("Programele de la „altele” nu au rând în cronologie", gap.Impact);
    }

    // ---- hostile times ----

    [Theory]
    [InlineData(null)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.MaxValue)]
    [InlineData(double.MinValue)]
    [InlineData(0.0)]            // 1899-12-30
    [InlineData(-1.5)]
    [InlineData(40908.9)]        // 2011-12-31, before SRUM existed
    [InlineData(46380.6)]        // 2026-12-24, more than a day after „now”
    [InlineData(2958466.0)]      // the first number after the calendar
    public void A_time_that_cannot_be_real_is_counted_and_never_placed(double? time)
    {
        var (rows, r) = Sum(H(At(1, 8), bgRead: 5), H(At(1, 9), bgRead: 7) with { OleTime = time });
        Assert.Equal("5", Assert.Single(rows).Fields["BackgroundBytesRead"]);
        Assert.Equal((1, EvidenceStatus.Partial), (r.MalformedRecords, r.Status));
        var gap = Assert.Single(r.Gaps);
        Assert.StartsWith("1 înregistrare are o oră care nu poate fi reală și nu a fost numărată: 1 ", gap.Reason);       // and with what kind of date
        Assert.EndsWith(time is not { } t || !(Math.Abs(t) < 2_958_466) ? "fără o dată din calendar" : t < 41_000 ? "dinaintea anului 2012, când SRUM nu exista" : "de după colectare (2026-12-24, UTC)", gap.Reason);
        Assert.Contains("dacă ceasul stației a fost greșit", gap.Impact);
        // alone it is not „no records”
        Assert.Equal(EvidenceStatus.Partial, Sum(H(At(1, 9)) with { OleTime = time }).Result.Status);
    }

    // ---- what a row means ----

    [Fact]
    public void Only_a_row_with_processor_time_says_that_the_program_ran()
    {
        // in the counters from 08:19, on the processor from 11:19
        var ran = Assert.Single(Sum(H(At(1, 8), bgCycles: 0, bgRead: 1), H(At(1, 11), fgCycles: 9, bgCycles: 0), H(At(1, 12))).Rows);
        Assert.Equal(new DateTimeOffset(At(1, 11)), ran.Time.Utc);
        Assert.Equal("2026-12-01T08:19:00Z", ran.Fields["FirstHourUtc"]);
        Assert.True(SrumResourceUse.Ran(ran));
        Assert.Contains("nu ora pornirii", ran.TimeSemantics);
        TimeFacts.Annotate(ran);
        Assert.Equal(SemanticType.Execution, ran.SemanticType);

        var seen = Assert.Single(Sum(H(At(1, 8), bgCycles: 0, bgRead: 1)).Rows);
        Assert.False(SrumResourceUse.Ran(seen));
        Assert.Contains("(UTC), fără timp de procesor;", seen.Summary);
        var unreadable = Assert.Single(Sum(H(At(1, 9), fgCycles: -5, bgCycles: null, bgRead: 1)).Rows);
        Assert.False(SrumResourceUse.Ran(unreadable));
        Assert.Contains("(UTC), timp de procesor necunoscut;", unreadable.Summary);
        TimeFacts.Annotate(seen);
        Assert.Equal(SemanticType.Observation, seen.SemanticType);
        // a row of the network table is not one of these
        Assert.False(SrumResourceUse.Ran(new TimelineEvent { Time = ran.Time, Source = "SRUM", EvidenceId = "EV-1", Summary = "", TimeSemantics = ran.TimeSemantics }));
    }

    [Fact]
    public void A_run_shown_only_by_the_counters_is_supported_by_its_row()
    {
        using var lab = new VerificationLab();
        lab.Evidence("srum", "srum");
        lab.Event(SrumResourceUse.EventSource, "srum", "r1", VerificationLab.T0, path: Path, semantics: SrumResourceUse.WorkedTime);
        lab.Add("F-1", "EXEC-DISGUISED-NAME", SemanticType.Execution, null, null, lab.Ref("srum", "r1"));
        lab.WriteAll();
        var v = Assert.Single(lab.Verify().Findings);
        Assert.Equal(StandardState.Supported, v.Verdict);
        Assert.Contains("cere cel puțin două", v.Reason);        // one kind of source: never more than supported
    }

    [Fact]
    public void The_new_table_is_named_wherever_a_source_is_named()
    {
        Assert.Equal("Procesorul și discul folosite de programe (SRUM)", TimelineSourceNames.Title(SrumResourceUse.EventSource));
        Assert.Equal("SRUM (procesor și disc)", ArtifactKinds.FamilyLabel(SrumResourceUse.EventSource));
        var said = new List<string>();
        LogAnalyzer.Core.Services.Details.ItemMeaning.Explain(Assert.Single(Sum(H(At(1, 8))).Rows), said);
        Assert.Contains("Ce este: un rând din cronologia cazului: în câte ore ale unei zile a apărut un program și cât a citit și a scris pe disc (SRUM).", said);
        var d = new SrumNetworkParser().Descriptor;
        Assert.Equal("1.1", d.Version);
        Assert.Contains(d.FormatVersions, f => f.Contains(SrumResourceUse.Table));
        Assert.Contains(d.Limitations, l => l.Contains("Application Resource Usage") && l.EndsWith("celelalte tabele SRUM nu sunt citite."));
        Assert.Contains(d.Limitations, l => l.Contains("nu spune ce fișiere au fost citite sau scrise"));
    }

    [Fact]
    public void Each_SRUM_table_has_its_own_limits_beside_a_finding()
    {
        var c = ParserCapabilities.For("SrumNetworkParser")!;
        Assert.Equal(["Destinația traficului.", "Conținutul transferului.", "Intenția."], c.CannotProveFor([("SRUM", "x")]));
        Assert.Equal(["Intenția.", "Ce fișiere a citit sau a scris un program și unde.", "Că o persoană a folosit programul: Windows numără și lucrul în fundal.", "Ora la care a pornit un program."],
            c.CannotProveFor([(SrumResourceUse.EventSource, "x")]));
    }
}
