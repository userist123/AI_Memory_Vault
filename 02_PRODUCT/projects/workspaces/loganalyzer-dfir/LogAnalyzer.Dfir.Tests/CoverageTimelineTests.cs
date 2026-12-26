using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Coverage;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.RemoteTools;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Master plan 6.4: events per source and day, and silent days inside a source's active period reported as candidate gaps only.</summary>
public sealed class CoverageTimelineTests
{
    private static readonly DateTime D0 = new(2026, 11, 1, 10, 0, 0, DateTimeKind.Utc);
    private static TimelineEvent E(string source, int day, int i = 0) => new()
    {
        Time = Timestamp.FromUtc(D0.AddDays(day).AddMinutes(i), "", "t"), Source = source, EvidenceId = "EV-1", Summary = "x", Locator = $"{source}-{day}-{i}",
    };

    [Fact]
    public void Events_are_counted_per_source_and_day_and_a_silent_stretch_inside_activity_is_a_candidate_gap()
    {
        var t = new List<TimelineEvent>();
        foreach (var d in new[] { 0, 1, 2, 6, 7 }) for (int i = 0; i < 3; i++) t.Add(E("EventLog:Security", d, i));
        t.Add(E("USB", 4));
        t.Add(new TimelineEvent { Time = Timestamp.Unknown("??"), Source = "Prefetch", EvidenceId = "EV-1", Summary = "fără oră" });
        var c = CoverageTimeline.Build(t);
        Assert.Equal(8, c.Days);
        Assert.Equal(1, c.WithoutTime);
        var sec = c.Rows.Single(r => r.Source == "EventLog:Security");
        Assert.Equal(new[] { 3, 3, 3, 0, 0, 0, 3, 3 }, sec.PerDay);
        Assert.Equal((3, 3), Assert.Single(sec.Gaps));
        var line = Assert.Single(c.GapLines());
        Assert.Contains("2026-11-04 și 2026-11-06", line);
        Assert.Contains("lacună posibilă", line);
        Assert.DoesNotContain("CANDIDATE", line);
        Assert.Empty(c.Rows.Single(r => r.Source == "USB").Gaps);     // one day of activity: nothing before and after to compare with
    }

    /// <summary>Tester T10-17: „Lacune posibile:” stood alone when there was nothing to list. „niciuna” is only for a case in which a daily log was there to be searched.</summary>
    [Fact]
    public void The_title_of_the_gaps_says_none_only_when_a_daily_log_was_searched()
    {
        Assert.Equal("Lacune posibile: niciuna.", CoverageTimeline.Build([E("EventLog:Security", 0), E("EventLog:Security", 1), E("USB", 5)]).GapTitle);
        Assert.Equal("Lacune posibile:", CoverageTimeline.Build([E("EventLog:Security", 0), E("EventLog:Security", 6)]).GapTitle);
        var unsearched = CoverageTimeline.Build([E("USB", 0), E("USB", 6)]).GapTitle;
        Assert.DoesNotContain("niciuna.", unsearched);
        Assert.StartsWith("Lacune posibile: nu s-au putut căuta.", unsearched);
        Assert.Equal("", CoverageTimeline.Build([]).GapTitle);
    }

    /// <summary>T10-17, T11-29: the map, its gaps and the filter of the timeline name a source as „Acasă” does, never by its id.</summary>
    [Fact]
    public void A_source_has_the_name_of_the_first_page_and_no_two_sources_share_one()
    {
        Assert.StartsWith("Jurnalul Securitate: nicio înregistrare", Assert.Single(CoverageTimeline.Build([E("EventLog:Security", 0), E("EventLog:Security", 6)]).GapLines()));
        Assert.Equal(SourceNames.Of("UsnJournalParser"), TimelineSourceNames.Of("USN"));
        Assert.Equal(SourceNames.Of("AnyDeskConnectionTraceParser"), TimelineSourceNames.Of("Artifact:AnyDeskConnectionTrace"));
        Assert.Equal("Programele pornite automat (cheia Run)", TimelineSourceNames.Title("RunKey"));
        Assert.Equal("Jurnalul Windows „TaskScheduler/Operational”", TimelineSourceNames.Title("EventLog:Microsoft-Windows-TaskScheduler/Operational"));
        string[] ids = ["USN", "MFT", "I30", "Prefetch", "BAM", "ShimCache", "Amcache", "PCA", "SRUM", "SRUM resurse", "USB", "SetupAPI", "MountPoints2", "MountedVolume", "Ecrane", "LNK", "JumpList", "RecentDocs", "OfficeMRU",
            "OpenSaveMRU", "LastVisitedMRU", "CIDSizeMRU", "UserAssist", "FeatureUsage", "MUICache", "ShellBags", "RecycleBin", "BrowserVisit", "BrowserDownload", "RunKey", "Winlogon", "IFEO", "Service", "ScheduledTask",
            "TaskCache", "SystemConfig", "Instalare Windows", "DeletedRegistryKey", "HostsFile", "PsReadLineHistory", "PowerShellTranscript", "WindowsSearch", "WindowsSearchGather", "BitLocker", "auditpol", "Conturi locale", "Cameră și microfon", "Locație și captură de ecran", "Legătura cu telefonul", ConnectionsFromHere.EventSource, UserActivityAnalysis.Searches, LogAnalyzer.Dfir.Devices.VolumeLabels.EventSource,
            "Sysinternals",
            "Firewall:pfirewall.log", "Zeek:conn", "Zeek:dns", "PCAP:flow", "PCAP:dns", "Memory:pslist", "Memory:netscan", "Artifact:AnyDeskTrace", "Artifact:AnyDeskConnectionTrace",
            "Artifact:TeamViewerConnections", "Artifact:TeamViewerLogfile", "Artifact:RustDeskLog", "Artifact:NotepadTabState", "Artifact:DefenderDetectionHistory", "EventLog:Security", "EventLog:System",
            "EventLog:Application", "EventLog:Microsoft-Windows-Sysmon/Operational", "EventLog:Microsoft-Windows-PowerShell/Operational", "EventLog:Windows PowerShell"];
        Assert.All(ids, id => Assert.NotEqual(id, TimelineSourceNames.Of(id)));
        Assert.Equal(ids.Length, ids.Select(TimelineSourceNames.Of).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        // an id of a newer version is shown as it is written, never hidden
        Assert.Equal("SursăNouă", TimelineSourceNames.Title("SursăNouă"));
        Assert.Equal("Artifact:Altceva", TimelineSourceNames.Title("Artifact:Altceva"));
    }

    [Fact]
    public void The_legend_explains_the_signs_of_the_cells()
    {
        Assert.Contains("cu punct (•)", CoverageTimeline.Legend);
        Assert.Contains("„?”", CoverageTimeline.Legend);
        Assert.Contains("Celulă albă: nicio înregistrare", CoverageTimeline.Legend);
    }

    [Fact]
    public void One_quiet_day_is_not_listed_and_the_edges_of_a_source_are_never_gaps()
    {
        var t = new[] { E("EventLog:System", 2), E("EventLog:System", 4), E("EventLog:System", 9) }.ToList();
        var c = CoverageTimeline.Build(t, D0, D0.AddDays(12));
        var row = Assert.Single(c.Rows);
        Assert.Equal(13, c.Days);
        Assert.Equal((5, 4), Assert.Single(row.Gaps));            // days 5..8; day 3 alone is under the 2-day minimum; days 0-1 and 10-12 are edges
    }

    /// <summary>T14-5: „Scurtăturile (LNK) 0” for a source with two events before the period, and four events of 71 that the page did not count anywhere.</summary>
    [Fact]
    public void Events_outside_the_period_of_the_case_are_said_and_the_numbers_add_up()
    {
        List<TimelineEvent> t = [E("LNK", 0), E("LNK", 1), E("USB", 2), E("USB", 9), E("EventLog:Security", 9), E("EventLog:Security", 10), E("Prefetch", 14),
            new TimelineEvent { Time = Timestamp.Unknown("??"), Source = "MountedVolume", EvidenceId = "EV-1", Summary = "fără oră" }];
        var c = CoverageTimeline.Build(t, D0.AddDays(8), D0.AddDays(11));
        string Of(string source) => c.TotalText(c.Rows.Single(r => r.Source == source));
        Assert.Equal(("0 în perioadă, 2 în afara ei", "1 în perioadă, 1 în afara ei", "2", "0 în perioadă, 1 în afara ei"), (Of("LNK"), Of("USB"), Of("EventLog:Security"), Of("Prefetch")));
        Assert.Equal("pe hartă: 3 evenimente din 8; 4 evenimente sunt în afara perioadei cazului; 1 eveniment fără oră UTC nu apare pe hartă", c.EventsLine(t.Count, 40));
        Assert.Equal(t.Count, c.Rows.Sum(r => r.Total) + c.OffMap + c.WithoutTime);

        // more sources than the map has room for: their events are said too
        var rest = c.Rows.Skip(2).Sum(r => r.Total);
        Assert.Contains($"; {RoText.Count(rest, "eveniment", "evenimente")} {(rest == 1 ? "este" : "sunt")} la sursele care nu încap pe hartă", c.EventsLine(t.Count, 2));
        Assert.Contains($"pe hartă: {RoText.Count(3 - rest, "eveniment", "evenimente")} din 8", c.EventsLine(t.Count, 2));

        // without a period the days are those of the events: nothing is outside
        var whole = CoverageTimeline.Build(t);
        Assert.Equal(0, whole.OffMap);
        Assert.Equal("pe hartă: 7 evenimente din 8; 1 eveniment fără oră UTC nu apare pe hartă", whole.EventsLine(t.Count, 40));
    }

    [Fact]
    public void A_source_that_writes_only_when_something_happens_has_no_gaps()
    {
        var t = new[] { E("USB", 0), E("USB", 7), E("Prefetch", 0), E("Prefetch", 9), E("EventLog:Microsoft-Windows-DriverFrameworks-UserMode/Operational", 0),
                        E("EventLog:Microsoft-Windows-DriverFrameworks-UserMode/Operational", 7) }.ToList();
        var c = CoverageTimeline.Build(t);
        Assert.All(c.Rows, r => Assert.Empty(r.Gaps));
        Assert.Empty(c.GapLines());
    }

    [Fact]
    public void A_very_long_period_keeps_the_most_recent_part_and_says_so()
    {
        var c = CoverageTimeline.Build([E("System", 0), E("System", 1000)]);
        Assert.True(c.Truncated);
        Assert.Equal(CoverageTimeline.MaxDays, c.Days);
        Assert.Equal(1, c.Rows[0].Total);
        // the older event is of the case, only not of the days that are shown
        Assert.Equal("1 în zilele arătate, 1 în afara lor", c.TotalText(c.Rows[0]));
        Assert.Equal("pe hartă: 1 eveniment din 2; 1 eveniment este în afara zilelor arătate", c.EventsLine(2, 40));
    }
}
