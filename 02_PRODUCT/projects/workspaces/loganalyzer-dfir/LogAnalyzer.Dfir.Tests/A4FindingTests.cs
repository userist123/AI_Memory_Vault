using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Testing;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Review Z1 (H3, M2, low) and the wording found in the demonstration report.</summary>
public class A4FindingTests
{
    private const string A = "STICKAAAA0001", B = "STICKBBBB0002";
    private static DateTimeOffset At(int day, int hour) => new(2026, 11, day, hour, 0, 0, TimeSpan.Zero);

    private static TimelineEvent Usb(string serial, DateTimeOffset at, string letter = "E:", string semantics = "USB device last arrival (DEVPKEY 0066)") => new()
    {
        Source = "USB", Time = new Timestamp(at, "", "test"), EvidenceId = "EV", Summary = "x", TimeSemantics = semantics,
        Fields = new(StringComparer.OrdinalIgnoreCase) { ["Serial"] = serial, ["DriveLetter"] = letter, ["FriendlyName"] = "Stick " + serial },
    };

    private static TimelineEvent Removed(string serial, DateTimeOffset at, string letter = "E:") => Usb(serial, at, letter, "USB device last removal (DEVPKEY 0067)");

    private static TimelineEvent Lnk(string file, DateTimeOffset at, string serial = "") => new()
    {
        Source = "JumpList", Path = @"E:\" + file, TimeSemantics = "item last used through this application (Jump List DestList)",
        Time = new Timestamp(at, "", "test"), EvidenceId = "EV", Summary = "x",
        Fields = new(StringComparer.OrdinalIgnoreCase) { ["VolumeSerial"] = serial, ["DriveType"] = "REMOVABLE" },
    };

    private static List<string> FilesOf(string stick, params TimelineEvent[] events)
    {
        var media = Wp14Rules.ObservedUsb(events);
        return Wp14Rules.ActivityOfMedium(media, media.Single(m => m.Serial == stick), events).Select(a => a.Event.Path[3..]).Order().ToList();
    }

    [Fact]
    public void A_stick_already_removed_owns_no_later_file() =>
        Assert.Empty(FilesOf(A, Usb(A, At(10, 8)), Removed(A, At(10, 9)), Lnk("Secret.docx", At(11, 9))));

    [Fact]
    public void A_stick_without_a_known_letter_connected_in_between_leaves_no_owner() =>
        Assert.Empty(FilesOf(A, Usb(A, At(11, 7)), Usb(B, At(11, 8), ""), Lnk("Secret.docx", At(11, 9), "9999CCCC")));

    [Fact]
    public void A_removal_in_the_same_second_as_the_trace_leaves_no_owner() =>
        Assert.Empty(FilesOf(A, Usb(A, At(10, 8)), Removed(A, At(10, 9).AddMilliseconds(700)), Lnk("f.docx", At(10, 9).AddMilliseconds(100))));

    [Fact]
    public void A_stick_removed_and_connected_again_gets_the_files_of_both_stays_and_none_between() =>
        Assert.Equal(["a.txt", "c.txt"], FilesOf(A, Usb(A, At(10, 8), semantics: UsbDeviceTimes.FirstInstall), Removed(A, At(10, 10)), Usb(A, At(12, 8)),
            Lnk("a.txt", At(10, 9)), Lnk("b.txt", At(11, 9)), Lnk("c.txt", At(12, 9))));

    [Fact]
    public void A_file_opened_while_the_stick_was_in_stays_tied_to_it() =>
        Assert.Equal(["a.txt"], FilesOf(A, Usb(B, At(9, 8), ""), Usb(A, At(10, 8)), Lnk("a.txt", At(10, 9)), Removed(A, At(10, 10))));

    private static string Excluded(string command) =>
        Correlation.Run([Sec(4688, 0, ("NewProcessName", @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe"), ("CommandLine", "powershell.exe " + command))])
            .Single(f => f.RuleId == "DEF-TAMPER").PlainWhat;

    [Theory]
    [InlineData(@"Add-MpPreference -ExclusionPath C:\Temp,C:\")]
    [InlineData(@"Add-MpPreference -ExclusionPath 'C:\Temp', 'C:\'")]
    [InlineData(@"Add-MpPreference -ExclusionPath @('C:\Temp', 'C:\')")]
    [InlineData(@"Add-MpPreference -ExclusionPath C:\Temp -ExclusionPath C:\")]
    public void Every_excluded_folder_is_told_and_a_whole_drive_first(string command)
    {
        var text = Excluded(command);
        Assert.Contains("să nu mai verifice discul C:", text);
        Assert.Contains(@"folderul „C:\Temp”", text);
    }

    [Fact]
    public void Removing_an_exclusion_is_never_told_as_adding_it()
    {
        var text = Excluded(@"Set-MpPreference -DisableRealtimeMonitoring $true; Remove-MpPreference -ExclusionPath 'C:\Build'");
        Assert.DoesNotContain("să nu mai verifice", text);
        Assert.Contains("a cerut oprirea: protecția în timp real", text);
        Assert.Contains(@"scoaterea din lista de excluderi a: „C:\Build”", text);
    }

    [Fact]
    public void Switching_off_stays_in_the_sentence_beside_an_added_exclusion()
    {
        var text = Excluded(@"Set-MpPreference -DisableRealtimeMonitoring $true; Add-MpPreference -ExclusionPath C:\Temp");
        Assert.Contains(@"folderul „C:\Temp”", text);
        Assert.Contains("protecția în timp real", text);
    }

    [Theory]
    [InlineData("sc.exe stop WinDefend", "DEF-TAMPER")]
    [InlineData("netsh advfirewall set allprofiles state off", "FIREWALL-OFF-COMMAND")]
    public void Commands_the_session_rules_judge_are_findings_here_too(string command, string rule) =>
        Assert.Equal(rule, Assert.Single(Correlation.Run([Sec(4688, 0, ("NewProcessName", @"C:\Windows\System32\cmd.exe"), ("CommandLine", command))]),
            f => f.RuleId is "DEF-TAMPER" or "FIREWALL-OFF-COMMAND").RuleId);

    [Fact]
    public void Every_excluded_program_and_extension_is_told()
    {
        var text = Excluded(@"Add-MpPreference -ExclusionProcess a.exe,b.exe -ExclusionExtension @("".tmp"","".dat"")");
        foreach (var x in new[] { "a.exe", "b.exe", ".tmp", ".dat" }) Assert.Contains($"„{x}”", text);
    }

    [Fact]
    public void Two_COM_monikers_with_different_classes_are_two_commands() =>
        Assert.NotEqual(GroupKeys.Command("[activator]::x('new:11111111-2222-3333-4444-555555555555')"), GroupKeys.Command("[activator]::x('new:99999999-2222-3333-4444-555555555555')"));

    [Fact]
    public void Four_thousand_tunnel_candidates_are_analysed_quickly()
    {
        var created = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        static string T(DateTime t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", System.Globalization.CultureInfo.InvariantCulture);
        var events = new List<TimelineEvent>();
        for (int i = 0; i < 4000; i++)
        {
            var id = "0x" + (1000 + i).ToString("x");
            events.Add(new TimelineEvent { Time = Timestamp.FromUtc(created, "", "t"), Source = "MFT", EvidenceId = "M", Locator = "r" + i, Summary = "t", Path = $@"\Users\user\f{i}.exe",
                Fields = new Dictionary<string, string> { ["FileId"] = id, ["SiCreated"] = T(created.AddYears(-2)), ["FnCreated"] = T(created), ["SiMftModified"] = T(created.AddSeconds(1)) } });
            foreach (var (reason, n) in new[] { ("File create | Close", 0), ("Basic info change | Close", 1) })
                events.Add(new TimelineEvent { Time = Timestamp.FromUtc(created.AddSeconds(i * 20 + n), "", "t"), Source = "USN", EvidenceId = "U", Locator = $"u{i}-{n}", Summary = "t",
                    Fields = new Dictionary<string, string> { ["FileId"] = id, ["Usn"] = (i * 10 + n).ToString(), ["Reason"] = reason, ["FileName"] = $"f{i}.exe", ["ParentFileId"] = "0x5" } });
        }
        var watch = WorkClock.StartNew();
        var found = NtfsTimestomp.Detect(events);
        Assert.Equal(4000, found.Count);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(2), watch.Elapsed.ToString());
    }

    [Fact]
    public void A_record_number_gap_tells_its_interval_and_is_not_a_step_of_an_incident()
    {
        TimelineEvent R(long id, double minute) => new()
        {
            Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = "EventLog:System", EventId = "1", EvidenceId = "EV-GAP", Locator = "EventRecordID=" + id, Summary = "t",
        };
        var f = Assert.Single(Correlation.Run([R(1010, 0), R(1991, 1200)]), x => x.RuleId == "LOG-GAP");
        Assert.Equal(new DateTimeOffset(T0, TimeSpan.Zero), f.FirstSeenUtc);
        Assert.Equal(new DateTimeOffset(T0.AddMinutes(1200), TimeSpan.Zero), f.LastSeenUtc);
        Assert.Equal(2, f.SupportingEvidence.Count);
        Assert.Contains(f.SupportingEvidence, r => r.Description == "după golul de 980 de înregistrări");
    }

    private static TimelineEvent Pf(string name, string reason, int second) => new()
    {
        Time = Timestamp.FromUtc(new DateTime(2026, 10, 3, 13, 54, second, DateTimeKind.Utc), "t", "test"), Source = "USN", EvidenceId = "EV-U",
        Locator = $"USN={name}{second}", Summary = "s", Fields = { ["FileName"] = name, ["Reason"] = reason, ["JournalId"] = "0x01dc84b0d77fa447" },
    };

    [Fact]
    public void One_deleted_prefetch_file_says_only_what_is_informative()
    {
        var reason = AntiForensics.Evaluate([Pf("A.pf", "File delete | Close", 27)], []).Single(c => c.Id == "AF06").Reason;
        Assert.DoesNotContain("din care 0", reason);
        Assert.DoesNotContain("cel mai mare grup", reason);
        Assert.StartsWith("1 fișier .pf șters (jurnal USN)", reason);
    }

    [Theory]
    [InlineData(1, 1, "Singurul serviciu instalat (7045) nu mai există")]
    [InlineData(3, 3, "Toate cele 3 servicii instalate (7045) lipsesc")]
    [InlineData(3, 7, "3 din 7 servicii instalate (7045) nu mai există")]
    [InlineData(1, 7, "1 din 7 servicii instalate (7045) nu mai există")]
    public void Missing_services_are_said_in_natural_Romanian(int gone, int installed, string start)
    {
        var events = Enumerable.Range(0, installed).Select(i => Sys(7045, i, "Service Control Manager", ("ServiceName", "s" + i), ("ImagePath", $@"C:\x\{i}.exe"))).ToList();
        for (int i = gone; i <= installed; i++)
            events.Add(new TimelineEvent { Time = Timestamp.FromUtc(T0, "", "t"), Source = "Service", EvidenceId = "H", Locator = "k" + i, Summary = "t", Service = "s" + i, Fields = new Dictionary<string, string>() });
        Assert.StartsWith(start, AntiForensics.Evaluate(events, []).Single(c => c.Id == "AF11").Reason);
    }

    [Fact]
    public void The_journal_creation_check_says_what_was_compared()
    {
        var log = new TimelineEvent { Time = Timestamp.FromUtc(new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc), "t", "x"), Source = "EventLog:System", EvidenceId = "E", Summary = "s", Locator = "EventRecordID=1" };
        var reason = AntiForensics.Evaluate([log, Pf("x", "Close", 1)], []).Single(c => c.Id == "AF07").Reason;
        Assert.DoesNotContain("percentila", reason);
        Assert.DoesNotContain("fără mai mult de", reason);
        Assert.Contains("Am comparat", reason);
    }

    [Theory]
    [InlineData(false, false, true)]    // the stick was in: named
    [InlineData(true, false, false)]    // removed before the write
    [InlineData(false, true, false)]    // a stick of unknown letter arrived after it
    public void A_classified_exit_names_a_stick_only_while_it_held_the_letter(bool removed, bool letterless, bool named)
    {
        var t = new DateTimeOffset(T0, TimeSpan.Zero);
        AccessRecord Access(DateTimeOffset at, string obj, string mask, string handle) => new("event", "Security", 4663, at, $"Security 4663 {handle}", new Dictionary<string, string>
        { ["ObjectName"] = obj, ["AccessMask"] = mask, ["HandleId"] = handle, ["SubjectUserName"] = "ion", ["ProcessName"] = @"C:\Windows\explorer.exe", ["ObjectType"] = "File" });
        var media = new List<MediumSeen> { new(t.AddHours(-2), "SN1", "Kingston", "E", removed ? t.AddHours(-1) : null) };
        if (letterless) media.Add(new MediumSeen(t.AddHours(-1), "SN2", "Other"));
        var exit = Assert.Single(ClassifiedAccess.Analyze(new ClassifiedInput
        {
            Folders = [new ClassifiedRoot(@"D:\Clasificat")], Media = media, RemovableDrives = new HashSet<string>(["E:"], StringComparer.OrdinalIgnoreCase), RegisterZone = TimeZoneInfo.Utc,
            Records = [Access(t, @"D:\Clasificat\a.docx", "0x1", "0x1"), Access(t.AddMinutes(1), @"E:\a.docx", "0x2", "0x2")],
        }).Files.SelectMany(f => f.Exits), x => x.Channel == ExitChannel.RemovableMedia);
        Assert.Equal(named, exit.Target.Contains("SN1"));
        Assert.Equal(!named, exit.Detail.Contains("nu se știe pe care suport"));
    }
}
