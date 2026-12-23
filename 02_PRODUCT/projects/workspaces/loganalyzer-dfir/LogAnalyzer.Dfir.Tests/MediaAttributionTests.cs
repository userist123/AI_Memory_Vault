using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A drive letter is not a medium: a file is linked to a stick only by its volume serial or by the time the stick held the letter.</summary>
public sealed class MediaAttributionTests
{
    private const string A = "STICKAAAA0001", B = "STICKBBBB0002";
    private const string Neutral = "pe unitatea E: s-au folosit și fișiere care nu pot fi legate de un anumit stick";
    private static DateTimeOffset At(int day, int hour) => new(2026, 11, day, hour, 0, 0, TimeSpan.Zero);

    private static TimelineEvent Usb(string serial, DateTimeOffset at, string letter = "E:", string semantics = "USB device last arrival (DEVPKEY 0066)") => new()
    {
        Source = "USB", Time = new Timestamp(at, "", "test"), EvidenceId = "EV", Summary = "x", TimeSemantics = semantics,
        Fields = new(StringComparer.OrdinalIgnoreCase) { ["Serial"] = serial, ["DriveLetter"] = letter, ["FriendlyName"] = "Stick " + serial },
    };

    private static TimelineEvent Lnk(string file, DateTimeOffset? at, string serial = "") => new()
    {
        Source = "JumpList", Path = @"E:\" + file, TimeSemantics = "item last used through this application (Jump List DestList)",
        Time = at is { } t ? new Timestamp(t, "", "test") : Timestamp.Unknown(), EvidenceId = "EV", Summary = "x",
        Fields = new(StringComparer.OrdinalIgnoreCase) { ["VolumeSerial"] = serial, ["DriveType"] = "REMOVABLE" },
    };

    /// <summary>The volume serial of a stick as Partition/Diagnostic logs it is not needed by the pure attribution: it is set on the observed medium.</summary>
    private static List<string> FilesOf(string stick, List<TimelineEvent> events, params (string Stick, string Volume)[] volumes)
    {
        var media = Wp14Rules.ObservedUsb(events);
        foreach (var (s, v) in volumes) media.Single(m => m.Serial == s).VolumeSerials.Add(v);
        return Wp14Rules.ActivityOfMedium(media, media.Single(m => m.Serial == stick), events).Select(a => a.Event.Path[3..]).Order().ToList();
    }

    [Theory]
    // serial of the file equal to the stick's: it is from that stick, whatever the time says
    [InlineData("1111AAAA", 12, true)]
    [InlineData("1111AAAA", 9, true)]
    // a different serial excludes it
    [InlineData("2222BBBB", 12, false)]
    [InlineData("2222BBBB", 9, false)]
    // no serial on the trace: the time decides
    [InlineData("", 12, true)]
    [InlineData("", 9, false)]
    public void The_four_combinations_of_serial_and_time(string traceSerial, int day, bool attributed) =>
        Assert.Equal(attributed, FilesOf(A, [Usb(A, At(11, 10)), Lnk("f.docx", At(day, 10), traceSerial)], (A, "1111AAAA")).Count == 1);

    [Fact]
    public void A_trace_with_neither_time_nor_serial_is_not_attributed() =>
        Assert.Empty(FilesOf(A, [Usb(A, At(11, 10)), Lnk("f.docx", null)]));

    [Fact]
    public void A_volume_used_before_the_stick_first_connected_is_not_on_that_stick_later_either() =>
        Assert.Equal(["new.txt"], FilesOf(A, [Usb(A, At(11, 10)), Lnk("old.docx", At(10, 9), "DE400001"), Lnk("old-again.docx", At(12, 9), "DE400001"), Lnk("new.txt", At(11, 11), "DE409999")]));

    [Fact]
    public void Two_sticks_with_one_letter_each_get_only_their_own_turn()
    {
        List<TimelineEvent> events = [Usb(A, At(10, 8)), Usb(B, At(11, 8)), Lnk("a.txt", At(10, 9)), Lnk("b.txt", At(11, 9))];
        Assert.Equal(["a.txt"], FilesOf(A, events));
        Assert.Equal(["b.txt"], FilesOf(B, events));
    }

    [Fact]
    public void A_stick_connected_twice_gets_its_two_turns_and_not_the_one_between()
    {
        List<TimelineEvent> events = [Usb(A, At(10, 8), semantics: UsbDeviceTimes.FirstInstall), Usb(B, At(11, 8)), Usb(A, At(12, 8)),
            Usb(A, At(12, 10), semantics: "USB device last removal (DEVPKEY 0067)"), Lnk("a1.txt", At(10, 9)), Lnk("b.txt", At(11, 9)), Lnk("a2.txt", At(12, 9))];
        Assert.Equal(["a1.txt", "a2.txt"], FilesOf(A, events));
        Assert.Equal(["b.txt"], FilesOf(B, events));
    }

    /// <summary>
    /// The driver of stick A was installed again (0064) after its removal: by an update, or because it was plugged in. It is no connection of A, and a file used after it is no longer surely
    /// from the stick that connected before.
    /// </summary>
    [Theory]
    [InlineData("E:")]
    [InlineData("")]
    public void A_driver_installed_again_is_no_connection_and_leaves_the_owner_of_a_file_open(string letterOfA)
    {
        List<TimelineEvent> events = [Usb(A, At(10, 8), letterOfA, UsbDeviceTimes.FirstInstall), Usb(A, At(10, 9), letterOfA), Usb(A, At(10, 10), letterOfA, UsbDeviceTimes.LastRemoval),
            Usb(B, At(11, 8)), Lnk("b1.txt", At(11, 9)), Usb(A, At(11, 12), letterOfA, UsbDeviceTimes.LastInstall), Lnk("b2.txt", At(11, 13))];
        Assert.Equal(["b1.txt"], FilesOf(B, events));
        Assert.Empty(FilesOf(A, events));
        var a = Wp14Rules.ObservedUsb(events).Single(m => m.Serial == A);
        Assert.Equal([At(10, 8), At(10, 9)], Wp14Rules.ConnectionTimes(a));
        Assert.Equal(("o conectare dovedită", At(10, 10)), (Wp14Rules.Moments(a).Count, a.Times.Max()));
        // the history still has the date, with its meaning
        var again = Assert.Single(Wp14Rules.History(events, A), t => t.WhenUtc == At(11, 12));
        Assert.Contains("ultima instalare a dispozitivului USB (se schimbă la actualizarea driverului)", again.Text);
    }

    /// <summary>With nothing but the last installation, no connection is proved: also in a case where an older build called it the first one.</summary>
    [Theory]
    [InlineData(UsbDeviceTimes.LastInstall)]
    [InlineData(UsbDeviceTimes.LastInstallBefore)]
    public void The_last_installation_alone_proves_no_connection(string semantics)
    {
        var (count, detail) = Wp14Rules.Moments(Assert.Single(Wp14Rules.ObservedUsb([Usb(A, At(10, 8), semantics: semantics)])));
        Assert.Equal(("urme fără o oră de conectare dovedită", $"ultima instalare a driverului, {Wp14Rules.PlainMoment(At(10, 8))}"), (count, detail));
    }

    [Fact]
    public void The_report_names_no_file_it_cannot_link_and_says_so_once()
    {
        // the demonstration's case: a file opened the day before the unknown stick was ever connected, from a volume of another serial
        List<TimelineEvent> events = [Usb(A, At(11, 10)), Lnk("Raport-activitate.docx", At(10, 9), "DE400001"), Lnk("Situatie.pdf", At(11, 11), "DE409999")];
        var n = 0;
        var findings = Wp14Rules.Run(events, () => $"F-{++n:D4}", new Wp14Input());
        var media = findings.Single(f => f.RuleId.StartsWith("MEDIA-UN", StringComparison.Ordinal));
        Assert.Contains("„Situatie.pdf”", media.PlainWhat);
        // the file of the day before is told with its own time and apart from this stick, never among the files linked to it (tester P3-14)
        var elsewhere = $"; pe unitatea E: a mai fost folosit „Raport-activitate.docx”, {Wp14Rules.PlainMoment(At(10, 9))}, înainte de prima urmă a acestui stick";
        Assert.EndsWith(elsewhere, media.PlainWhat);
        Assert.DoesNotContain("Raport-activitate", media.PlainWhat[..^elsewhere.Length]);
        Assert.DoesNotContain(Neutral, media.PlainWhat);
        var activity = findings.Single(f => f.RuleId == "MEDIA-FILE-ACTIVITY");
        Assert.DoesNotContain("Raport-activitate", activity.PlainWhat + activity.Description + string.Join(" ", activity.SupportingEvidence.Select(r => r.Description)));
        Assert.Single(findings, f => (f.PlainWhat ?? "").Contains("a mai fost folosit"));
    }

    /// <summary>A file used after the first trace of the stick, on a volume of another serial, cannot be told apart by time: only that no stick can be named for it.</summary>
    [Fact]
    public void A_file_that_time_does_not_tell_apart_is_said_to_belong_to_no_known_stick()
    {
        List<TimelineEvent> events = [Usb(A, At(11, 10)), Usb(B, At(11, 10)), Lnk("Alt.docx", At(11, 12), "DE400001")];
        var n = 0;
        var media = Wp14Rules.Run(events, () => $"F-{++n:D4}", new Wp14Input()).Where(f => f.RuleId.StartsWith("MEDIA-UN", StringComparison.Ordinal)).ToList();
        Assert.Contains(Neutral, Assert.Single(media, f => f.PlainWhat.Contains("pe unitatea E: ", StringComparison.Ordinal) && f.PlainWhat.Contains("stick", StringComparison.Ordinal) && f.PlainWhat.Contains("nu pot fi legate", StringComparison.Ordinal)).PlainWhat);
    }
}

/// <summary>MEDIA-USAGE rests only on the logons of the time the medium was used, not on every logon of the case.</summary>
public sealed class MediaUsageLogonEvidenceTests
{
    private static readonly DateTimeOffset Arrival = new(2026, 11, 11, 8, 41, 0, TimeSpan.Zero);

    private static TimelineEvent Logon(DateTimeOffset at, string record) => new()
    {
        Time = new Timestamp(at, "", "test"), Source = "EventLog:Security", EvidenceId = "EV", EventId = "4624", Summary = "x", Locator = record,
        Fields = new() { ["TargetUserName"] = "ana", ["TargetLogonId"] = record, ["LogonType"] = "2" },
    };

    [Fact]
    public void A_logon_of_another_day_is_not_evidence_of_this_use()
    {
        var usb = new TimelineEvent
        {
            Time = new Timestamp(Arrival, "", "test"), Source = "USB", EvidenceId = "EV", Summary = "x",
            Fields = new() { ["Serial"] = "STICKAAAA0001", ["FriendlyName"] = "Stick" },
        };
        var n = 0;
        var f = Wp14Rules.Run([Logon(Arrival.AddDays(-1), "r1"), usb, Logon(Arrival.AddDays(1), "r2")], () => $"F-{++n:D4}", new Wp14Input())
            .Single(x => x.RuleId == "MEDIA-USAGE");
        Assert.DoesNotContain(f.SupportingEvidence, r => r.Locator is "r1" or "r2");
        Assert.Contains("Sesiuni deschise dinainte de conectare: ana", f.Description);
        Assert.Contains("r1", f.Description);
        Assert.DoesNotContain("r2", f.Description);
    }
}
