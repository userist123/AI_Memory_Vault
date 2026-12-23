using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;
using static LogAnalyzer.Dfir.Tests.W14;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Wave 10, C2: what the investigation says about media, tools and people.</summary>
[Collection("MediaRegisterFeature")]
public class WaveTenMediaToolsTests
{
    private static readonly TimeZoneInfo Bucharest = TimeZoneInfo.FindSystemTimeZoneById("Europe/Bucharest");
    private const string Volume = "VOLUME{d3000000-0000-4000-8000-000000000001}";

    private static TimelineEvent Trace(double minute, string semantics, string serial = "STICK1")
    {
        var u = Usb(serial, minute, letter: "E");
        return new TimelineEvent { Time = u.Time, Source = u.Source, Fields = u.Fields, EvidenceId = u.EvidenceId, Locator = u.Locator, Summary = u.Summary, TimeSemantics = semantics };
    }

    private static TimelineEvent Arrival(double minute) => Trace(minute, "USB device last arrival (DEVPKEY 0066)");
    private static TimelineEvent Install(double minute) => Trace(minute, UsbDeviceTimes.FirstInstall);
    private static TimelineEvent Removal(double minute) => Trace(minute, "USB device last removal (DEVPKEY 0067)");

    private static TimelineEvent Logon(double minute, string user, string id) => Sec(4624, minute, ("TargetUserName", user), ("TargetLogonId", id), ("LogonType", "2"));
    private static TimelineEvent Logoff(double minute, string id) => Sec(4634, minute, ("TargetLogonId", id));

    private static TimelineEvent Lnk(double written, double used, string path = @"E:\doc.docx") => Row("LNK", written, path: path,
        f: [("DriveType", "REMOVABLE"), ("LnkFileModifiedUtc", new DateTimeOffset(T0.AddMinutes(used), TimeSpan.Zero).ToString("o"))]);

    private static Finding One(List<Finding> f, string rule) => Assert.Single(f, x => x.RuleId == rule);
    private static DateTimeOffset At(double minute) => new(T0.AddMinutes(minute), TimeSpan.Zero);

    [Fact]
    public void Media_usage_first_and_last_seen_cover_everything_it_cites()
    {
        using var clock = CaseClock.Use(Bucharest);
        var events = new List<TimelineEvent> { Arrival(100), Logon(90, "ana", "0x1"), Lnk(written: 20, used: 110), Lnk(written: 500, used: 110, path: @"E:\late.docx") };
        var usage = One(Go(events), "MEDIA-USAGE");
        foreach (var r in usage.SupportingEvidence)
            foreach (var e in events.Where(e => e.EvidenceId == r.EvidenceId && e.Locator == r.Locator))
                Assert.InRange(e.Time.Utc!.Value, usage.FirstSeenUtc!.Value, usage.LastSeenUtc!.Value);
        // the sentence tells the connection, never the span of the cited traces as the time of use
        var told = PlainStory.Tell(usage, null, Bucharest);
        Assert.True(told.Contains("14:40"), told);
        Assert.DoesNotContain("Între ", told);
        Assert.Contains("conectat pe 1 octombrie 2026, la ora 14:40", told);
    }

    [Fact]
    public void Accounts_of_different_connections_are_named_per_connection()
    {
        var found = Go([Arrival(100), Logon(90, "ana", "0x1"), Removal(110), Logoff(120, "0x1"), Trace(1000, "USB device arrival (Kernel-PnP)"), Logon(990, "bogdan", "0x2")]);
        var said = One(found, "MEDIA-USAGE").PlainWhat;
        Assert.DoesNotContain("la toate", said);
        Assert.Matches("la cea de [^;]*contul „ana”", said);
        Assert.Matches("la cea de [^;]*contul „bogdan”", said);
    }

    [Fact]
    public void A_driver_installation_is_told_apart_from_the_proven_connections()
    {
        var history = One(Go([Install(0), Arrival(10_000), Removal(10_040)]), "MEDIA-HISTORY").PlainWhat;
        Assert.Contains("” a fost văzut prima dată pe ", history);
        Assert.Contains(" (instalarea driverului) și are o conectare dovedită, de 40 de minute, pe ", history);
        Assert.DoesNotContain("2 conectări", history);
        // installed at its first connection: one moment, told as before
        Assert.Contains("o conectare dovedită: prima urmă, instalarea driverului", One(Go([Install(0), Arrival(0.2), Removal(40)]), "MEDIA-HISTORY").PlainWhat);
    }

    [Fact]
    public void After_connect_and_file_activity_tell_the_time_of_use_not_the_write_time()
    {
        using var clock = CaseClock.Use(Bucharest);
        var found = Go([Arrival(100), Lnk(written: 101, used: 5000)]);
        Assert.DoesNotContain(found, f => f.RuleId == "MEDIA-AFTER-CONNECT");   // used days later: not „after the connection”
        var activity = One(found, "MEDIA-FILE-ACTIVITY");
        var told = PlainStory.Tell(activity, null, Bucharest);
        Assert.True(told.Contains("5 octombrie 2026"), told);
        Assert.DoesNotContain("la ora 14:41", PlainStory.Tell(activity, null, Bucharest));

        var opened = One(Go([Arrival(100), Lnk(written: 5, used: 105)]), "MEDIA-AFTER-CONNECT");   // written long before, opened after
        Assert.Contains("doc.docx", opened.PlainWhat);
        Assert.Contains("14:45 (UTC 11:45)", opened.Description);
        // from the connection to the use, never from the day when the document was written (review R19B, 4); the shortcut is named with its file
        Assert.Equal<DateTimeOffset?>(At(100), opened.FirstSeenUtc);
        Assert.Equal<DateTimeOffset?>(At(105), opened.LastSeenUtc);
        Assert.Contains("Ora folosirii pentru „doc.docx”", opened.Description);
    }

    [Fact]
    public void An_executed_remote_tool_names_the_account_its_evidence_names()
    {
        TimelineEvent Start(double m, string user) => Sec(4688, m, ("NewProcessName", @"C:\Users\x\Desktop\AnyDesk.exe"), ("SubjectUserName", user));
        var one = Assert.Single(Run([Start(1, "ana")]), f => f.RuleId == "REMOTE-TOOL-EXECUTED");
        Assert.Equal("ana", one.User);
        Assert.Contains("contul „ana”", PlainStory.Tell(one, null, Bucharest));

        var two = Assert.Single(Run([Start(1, "ana"), Start(2, "bogdan")]), f => f.RuleId == "REMOTE-TOOL-EXECUTED");
        var told = PlainStory.Tell(two, null, Bucharest);
        Assert.Contains("„ana”", told);
        Assert.Contains("„bogdan”", told);
        Assert.DoesNotContain("una dintre", told);

        var none = Assert.Single(Run([Row("Prefetch", 1, process: "ANYDESK.EXE", path: @"C:\Users\x\Desktop\AnyDesk.exe")]), f => f.RuleId == "REMOTE-TOOL-EXECUTED");
        Assert.Contains("probele nu arată contul", PlainStory.Tell(none, null, Bucharest));
    }

    [Fact]
    public void A_span_across_the_autumn_clock_change_says_the_offsets()
    {
        var a = new DateTimeOffset(2026, 10, 25, 0, 50, 0, TimeSpan.Zero);   // 03:50 UTC+03
        Assert.Equal("Pe 25 octombrie 2026, între orele 03:50 (UTC+03:00) și 03:10 (UTC+02:00)", PlainStory.When(a, a.AddMinutes(20), Bucharest));
        Assert.Equal("Pe 25 octombrie 2026, între orele 12:00 și 12:20", PlainStory.When(a.AddHours(9).AddMinutes(10), a.AddHours(9).AddMinutes(30), Bucharest));
    }

    [Fact]
    public void The_open_case_shows_its_own_zone()
    {
        var at = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("Asia/Tokyo");
        CaseClock.ShowCase(new CaseInfo { CaseId = "C", Name = "n", Timezone = "Asia/Tokyo" });
        try { Assert.Equal(CaseClock.At(at, zone), CaseClock.At(at)); }
        finally { CaseClock.ShowCase(null); }
        Assert.Equal(TimeZoneInfo.Local, CaseClock.Zone);
    }

    [Fact]
    public void A_gap_in_the_people_story_keeps_both_ends()
    {
        var gap = new Finding { FindingId = "F-0001", RuleId = "LOG-GAP", Title = "Goluri", Severity = Severity.Medium, Description = "x", PlainWhat = "Există în jurnalul „Security” un gol",
            FirstSeenUtc = new DateTimeOffset(2026, 10, 1, 8, 0, 0, TimeSpan.Zero), LastSeenUtc = new DateTimeOffset(2026, 10, 2, 8, 0, 0, TimeSpan.Zero) };
        var line = Assert.Single(Assert.Single(PeopleStory.Build([gap], null, f => PlainStory.Tell(f, null, Bucharest))).Lines);
        Assert.Contains("Între 1 octombrie 2026", line.Sentence);
        Assert.Contains("și 2 octombrie 2026", line.Sentence);
    }

    private static Finding Task(string id, string rule, string command, string description, string locator) => new()
    {
        FindingId = id, RuleId = rule, Title = "t", File = command, Description = description, SupportingEvidence = [new EvidenceRef(id, locator, "test")],
    };

    [Theory]
    [InlineData(@"C:\Windows\System32\cmd.exe /c C:\Users\u\a.cmd", @"C:\Windows\System32\cmd.exe /c C:\Users\u\b.cmd", 2)]
    [InlineData(@"""C:\Windows\System32\cmd.exe"" /c C:\Users\u\a.cmd", @"C:\Windows\System32\cmd.exe  /c C:\Users\u\a.cmd", 1)]
    [InlineData(@"C:\Windows\System32\cmd.exe", @"C:\Windows\System32\cmd.exe /c C:\Users\u\b.cmd", 2)]
    public void A_live_task_is_absorbed_only_when_program_and_arguments_agree(string live, string stored, int findings)
    {
        var path = @"C:\Windows\System32\cmd.exe";
        var result = LiveFindingMerger.Merge(
        [
            Task("F-1", "PERSIST-TASK-CONFIG", path, $"Upd rulează {stored} ca ana (LeastPrivilege); declanșatori: ; autor x.", "task xml"),
            Task("F-2", "LIVE-TASK-USERPATH", live, "live", @"Tasks[\Upd]"),
        ]);
        Assert.Equal(findings, result.Findings.Count);
    }
}
