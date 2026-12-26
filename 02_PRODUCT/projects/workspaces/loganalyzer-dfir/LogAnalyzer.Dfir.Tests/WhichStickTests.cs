using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Profile;
using LogAnalyzer.Dfir.Registers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Which stick, really (review R27). A letter is not a stick: when the volume log shows the letter elsewhere at that hour, no stick is named for a file, a command or a classified document,
/// and the text says why. The other way round, a stick that was there after its validity is never told as authorised.
/// </summary>
public class WhichStickTests
{
    private const string A = "DEMO0001", B = "DEMO0002", C = "DEMO0003";
    private const string Folder = @"C:\CLASIFICAT";
    private const string Arrival = "USB device last arrival (DEVPKEY 0066)";

    private static TimelineEvent As(TimelineEvent e, string semantics) => new() { Time = e.Time, TimeSemantics = semantics, Source = e.Source, EvidenceId = e.EvidenceId, Locator = e.Locator, Summary = e.Summary, Fields = e.Fields };
    private static TimelineEvent Usb(string serial, double minute, string letter = "") => As(W14.Usb(serial, minute, letter: letter), Arrival);
    private static TimelineEvent Migrated(string serial, double minute) => As(W14.Usb(serial, minute), DeviceMigration.Meaning);
    private static TimelineEvent Part1006(string serial, double minute) =>
        W11.Ev("Microsoft-Windows-Partition/Diagnostic", 1006, minute, "Microsoft-Windows-Partition", ("SerialNumber", serial), ("BusType", "7"), ("Capacity", "15502147584"), ("Manufacturer", "Kingston"), ("Model", "DataTraveler 3.0"));
    private static TimelineEvent Request(string serial, double minute) =>
        W11.Ev("Microsoft-Windows-Storage-ClassPnP/Operational", 507, minute, "Microsoft-Windows-StorDiag", ("Vendor", "Kingston "), ("Model", "DataTraveler 3.0"), ("SerialNumber", serial));
    private static TimelineEvent Noted(string serial, double minute) =>
        W11.Ev("Microsoft-Windows-StorageSpaces-Driver/Operational", 207, minute, "Microsoft-Windows-StorageSpaces-Driver", ("DriveManufacturer", "Kingston"), ("DriveModel", "DataTraveler 3.0"), ("DriveSerial", serial));
    private static TimelineEvent Lnk(string path, double minute) => W11.Row("LNK", minute, path: path, f: [("DriveType", "REMOVABLE")]);
    private static TimelineEvent On(string host, TimelineEvent e) => new()
    {
        Time = e.Time, TimeSemantics = e.TimeSemantics, Source = e.Source, EvidenceId = "EV-" + host, EventId = e.EventId, Provider = e.Provider, Host = host, Locator = e.Locator, Summary = e.Summary, Fields = e.Fields,
    };
    /// <summary>A disk image or an inner disk that got the letter of a stick.</summary>
    private static TimelineEvent Vhd(double minute, string letter = "E:", string bus = "15", int stay = 70) => NtfsLab.Mount("", minute, stay, bus, letter, "IMAGINE", "Msft", "Virtual Disk");

    // ---- a classified document that left the station (R27-1) ----

    private static TimelineEvent Copy(double minute) => W11.Sec(4688, minute, ("SubjectUserName", "user"), ("NewProcessId", "0x10"), ("NewProcessName", @"C:\Windows\System32\cmd.exe"),
        ("CommandLine", @"cmd /c copy C:\CLASIFICAT\plan.docx E:\"));
    private static TimelineEvent File4663(double minute, string path, string mask, string handle) => W11.Sec(4663, minute, ("SubjectUserName", "user"), ("ObjectType", "File"), ("ObjectName", path), ("AccessMask", mask),
        ("HandleId", handle), ("ProcessId", "0x2"), ("ProcessName", @"C:\Windows\explorer.exe"));
    private static TimelineEvent[] Written(double minute) => [File4663(minute - 1, Folder + @"\plan.docx", "0x1", "0x1"), File4663(minute, @"E:\plan.docx", "0x2", "0x3")];

    private static TransferRegister Allows(string serial, double minute) => new()
    {
        Rows = [new() { RegistrationNumber = "TR-1", DateTime = LogAnalyzer.Dfir.Language.StationClock.Romanian(new DateTimeOffset(W11.T0.AddMinutes(minute)), "yyyy-MM-dd HH:mm"), Direction = "ieșire", Content = "plan.docx; CLASIFICAT", MediumSerial = serial, Approver = "sef" }],
    };
    private static Finding Exit(TransferRegister? register, params TimelineEvent[] events)
    {
        int n = 0;
        var found = Wp14Rules.Run([.. events], () => $"F-{++n:D4}", new Wp14Input
        {
            Scope = W14.Classified(NetworkCategory.StandalonePc), Transfers = register, Profile = new ProcedureProfile { ClassifiedFolders = [new ClassifiedFolderRow { Path = Folder }] },
        });
        return Assert.Single(found, f => f.RuleId.StartsWith("CLASSIFIED-EXPORT-", StringComparison.Ordinal));
    }
    private static string Told(Finding f) => f.Title + "\n" + f.PlainWhat + "\n" + f.Description + "\n" + f.ClassificationReason;

    [Fact]
    public void A_classified_exit_names_the_stick_that_had_the_letter()
    {
        foreach (TimelineEvent[] act in new[] { [Copy(90)], Written(90) })
        {
            Assert.Contains("(SN DEMO0001)", Exit(null, [Usb(A, 0, "E"), .. act]).Description);
            Assert.Contains("(SN DEMO0001)", Exit(null, [Usb(A, 0, "E"), NtfsLab.Mount(A, 0), .. act]).Description);
            Assert.Contains("(SN DEMO0001)", Exit(null, [Usb(A, 0, "E"), NtfsLab.Mount(A, 0), NtfsLab.Dismount(A, 200), .. act]).Description);
            Assert.Equal("CLASSIFIED-EXPORT-APPROVED", Exit(Allows(A, 90), [Usb(A, 0, "E"), NtfsLab.Mount(A, 0), .. act]).RuleId);
            Assert.Equal("CLASSIFIED-EXPORT-UNJUSTIFIED", Exit(Allows(B, 90), [Usb(A, 0, "E"), NtfsLab.Mount(A, 0), .. act]).RuleId);
        }
    }

    /// <summary>The last letter of the registry is E: for stick A, but the volume log shows that at that hour E: was not its letter.</summary>
    public static TheoryData<string> Contrary => ["other stick", "released", "own other letter", "disk image", "taken later"];
    private static TimelineEvent[] Proof(string how) => how switch
    {
        "other stick" => [NtfsLab.Mount(A, 0, 1, letter: "F:"), NtfsLab.Mount(B, 0, 2), NtfsLab.Dismount(B, 300, 2)],
        "released" => [NtfsLab.Mount(A, 0), NtfsLab.Dismount(A, 30)],
        "own other letter" => [NtfsLab.Mount(A, 0, 1, letter: "F:")],
        "disk image" => [NtfsLab.Mount(A, 0), Vhd(40)],
        _ => [NtfsLab.Mount(B, 40, 2)],
    };

    [Theory]
    [MemberData(nameof(Contrary))]
    public void A_classified_exit_names_no_stick_when_the_log_shows_the_letter_elsewhere(string how)
    {
        foreach (TimelineEvent[] act in new[] { [Copy(90)], Written(90) })
        {
            TimelineEvent[] events = [Usb(A, 0, "E"), .. Proof(how), .. act];
            var f = Exit(null, events);
            Assert.DoesNotContain(A, Told(f));
            Assert.DoesNotContain(B, Told(f));
            Assert.Contains("Din probe nu se știe pe care suport", f.Description);
            Assert.Contains("CLASSIFIED-EXPORT-UNJUSTIFIED", f.RuleId);                                  // no entry at all in the register: the document did leave
            // the entry of the stick that is not proved approves nothing, and it is not told as an entry of another stick either
            foreach (var serial in new[] { A, B })
            {
                f = Exit(Allows(serial, 90), events);
                Assert.Equal("CLASSIFIED-EXPORT-TO-VERIFY", f.RuleId);
                Assert.Contains("seria suportului pe care a ieșit fișierul nu este cunoscută", f.Description);
                Assert.DoesNotContain("suportul diferă", f.Description);
            }
        }
    }

    [Fact]
    public void The_only_stick_of_the_day_is_not_named_against_the_volume_log_or_the_letter_of_another()
    {
        // B has the letter E: in the registry and was connected days before; A came today and its letter is known only from the log, if at all
        const string named = "(SN DEMO0001)";
        TimelineEvent old = Usb(B, -9000, "E"), today = Usb(A, 0);
        Assert.DoesNotContain(named, Exit(null, [old, today, NtfsLab.Mount(A, 0, letter: "F:"), .. Written(90)]).Description);
        Assert.DoesNotContain(named, Exit(null, [old, today, Vhd(20), .. Written(90)]).Description);
        Assert.DoesNotContain(named, Exit(null, [old, today, .. Written(90)]).Description);             // B may still be there: nothing shows its removal
        // the registry gives E: to a stick that came only later: before it, the only stick of the day is the one that can have had it
        Assert.Contains(named, Exit(null, [Usb(B, 9000, "E"), today, .. Written(90)]).Description);
    }

    [Fact]
    public void With_two_stations_the_letter_is_judged_on_the_station_of_the_act()
    {
        TimelineEvent[] sticks = [On("LAB-A", Part1006(A, 0)), Usb(A, 0, "E"), On("LAB-A", NtfsLab.Mount(A, 0)), On("LAB-B", Part1006(C, 0)), On("LAB-B", NtfsLab.Mount(C, 0, 9, letter: "G:"))];
        Assert.Contains("(SN DEMO0001)", Exit(null, [.. sticks, On("LAB-A", Copy(90))]).Description);
        Assert.Contains("(SN DEMO0001)", Exit(null, [.. sticks, On("LAB-B", Vhd(40)), On("LAB-A", Copy(90))]).Description);
        Assert.DoesNotContain(A, Told(Exit(null, [.. sticks, On("LAB-A", Vhd(40)), On("LAB-A", Copy(90))])));
        Assert.DoesNotContain(A, Told(Exit(null, [.. sticks, On("LAB-A", NtfsLab.Dismount(A, 30)), On("LAB-A", Copy(90))])));
    }

    /// <summary>Two sticks that take turns: the registry keeps the letter for the one that came last, days after the act, and the volume log shows it on the one that was there (review R33-1).</summary>
    [Fact]
    public void The_stick_that_the_volume_log_shows_with_the_letter_is_named_although_another_one_got_it_later()
    {
        const string named = "(SN DEMO0001)";
        const double Days = 24 * 60;
        // B before and after, with the letter E: in the registry; A only on the day of the act
        TimelineEvent[] other = [Usb(B, 3 * Days, "E"), Part1006(B, -3 * Days), NtfsLab.Mount(B, -3 * Days, 2), NtfsLab.Dismount(B, -3 * Days + 60, 2), NtfsLab.Mount(B, 3 * Days, 3)];
        foreach (TimelineEvent[] act in new[] { [Copy(90)], Written(90) })
        {
            TimelineEvent[] events = [.. other, Usb(A, 0), NtfsLab.Mount(A, 0), NtfsLab.Dismount(A, 200), .. act];
            Assert.Contains(named, Exit(null, events).Description);
            Assert.Equal("CLASSIFIED-EXPORT-APPROVED", Exit(Allows(A, 90), events).RuleId);
            var wrong = Exit(Allows(B, 90), events);
            Assert.Equal("CLASSIFIED-EXPORT-UNJUSTIFIED", wrong.RuleId);
            Assert.Contains("suportul diferă", wrong.Description);
            // the end of the mount is often not in the log
            Assert.Contains(named, Exit(null, [.. other, Usb(A, 0), NtfsLab.Mount(A, 0), .. act]).Description);
            // the log shows A without the letter, released before the act, or not at all: B could still have been there
            foreach (TimelineEvent[] less in new TimelineEvent[][] { [NtfsLab.Mount(A, 0, letter: "F:")], [NtfsLab.Mount(A, 0), NtfsLab.Dismount(A, 30)], [NtfsLab.Mount(A, 120)], [] })
                Assert.Contains("Din probe nu se știe pe care suport", Exit(null, [.. other, Usb(A, 0), .. less, .. act]).Description);
        }
    }

    // ---- a file, a command and a program on the letter (R27-5) ----

    private static bool Given(params TimelineEvent[] events) => NtfsLab.Rules([.. events, Lnk(@"E:\plan.docx", 5)]).Any(f => f.RuleId == "MEDIA-FILE-ACTIVITY");

    [Fact]
    public void A_letter_taken_by_another_volume_gives_the_file_to_no_stick()
    {
        var stick = Usb(A, 0, "E");
        Assert.True(Given(stick));
        // B has the letter from before to after the file: no end in the log, but a summary of its free space later; or no beginning
        Assert.False(Given(stick, NtfsLab.Mount(B, -60, 2), NtfsLab.Free(-50, 900, 900, 2), NtfsLab.Free(30, 900, 900, 2)));
        Assert.False(Given(stick, NtfsLab.Free(-50, 900, 900, 2), NtfsLab.Dismount(B, 30, 2)));
        Assert.False(Given(stick, NtfsLab.Internal(-100), NtfsLab.Dismount(B, 30, 2)));                 // mounted before the first record of the log
        Assert.False(Given(stick, NtfsLab.Mount(C, -90, 3), NtfsLab.Dismount(C, -80, 3), NtfsLab.Free(-50, 900, 900, 2), NtfsLab.Free(30, 900, 900, 2), NtfsLab.Dismount(B, 60, 2)));   // named only by its end
        // B got it after A was connected, and nothing else is known of that mount; the registry gives B another letter
        Assert.False(Given(stick, Usb(B, 1, "F"), NtfsLab.Mount(B, 1, 2)));
        Assert.False(Given(stick, NtfsLab.Mount(A, 0), Usb(B, 1, "F"), NtfsLab.Mount(B, 1, 2)));
        // released before the file, but after A had come: A did not get it
        Assert.False(Given(stick, Usb(B, -60, "F"), NtfsLab.Mount(B, -60, 2), NtfsLab.Dismount(B, 2, 2)));
        // A got another letter, and the end of that mount is not in the log
        Assert.False(Given(stick, NtfsLab.Mount(A, 0, letter: "F:")));
    }

    [Theory]
    [InlineData("15")]   // a disk image
    [InlineData("11")]   // a disk of the station
    [InlineData("17")]
    public void A_disk_that_is_no_medium_takes_the_letter_too(string bus)
    {
        var stick = Usb(A, 0, "E");
        Assert.False(Given(stick, Vhd(1, bus: bus)));
        Assert.False(Given(stick, NtfsLab.Mount(A, 0), Vhd(1, bus: bus)));
        // the letter came to the disk only after its mount, which wrote none
        Assert.False(Given(stick, Vhd(1, letter: @"\\?\Volume{11111111-2222-3333-4444-555555555555}", bus: bus), NtfsLab.Free(3, 900, 900, 70)));
        Assert.False(NtfsLab.Rules(stick, Vhd(1, bus: bus)).Any(f => (f.Title + f.PlainWhat + f.Description).Contains("Virtual Disk", StringComparison.Ordinal)));   // and it is told as no medium
        // it had the letter before the stick, or has another one
        Assert.True(Given(stick, Vhd(-60, bus: bus), NtfsLab.Mount(A, 0)));
        Assert.True(Given(stick, Vhd(-60, bus: bus)));
        Assert.True(Given(stick, Vhd(1, letter: "G:", bus: bus)));
    }

    [Fact]
    public void The_normal_use_of_two_sticks_one_after_the_other_is_still_told()
    {
        var stick = Usb(A, 0, "E");
        Assert.True(Given(stick, NtfsLab.Mount(A, 0), NtfsLab.Free(1, 900, 900), NtfsLab.Free(61, 900, 900)));
        Assert.True(Given(stick, NtfsLab.Mount(B, -60, 2), NtfsLab.Dismount(B, -1, 2)));                // B was released, then A came
        Assert.True(Given(stick, NtfsLab.Mount(B, -60, 2)));                                            // the end of B is not known, but the letter of the registry came to A after it
        Assert.True(Given(stick, NtfsLab.Mount(A, 0), NtfsLab.Mount(B, 60, 2)));                        // B came after the file
        Assert.True(Given(stick, NtfsLab.Mount(A, 0), NtfsLab.Mount(B, 1, 2, letter: "F:")));
        // formatted before the file: released and mounted again
        Assert.True(Given(stick, NtfsLab.Mount(A, 0), NtfsLab.Dismount(A, 2), NtfsLab.Mount(A, 2.02, 3)));
    }

    /// <summary>
    /// The clock was ahead when B was mounted and right again when it was released, so the mount comes in time long after its own end. It does not keep the letter from one to the other (review R33-2).
    /// </summary>
    [Theory]
    [InlineData(-10 * 24 * 60, 20 * 24 * 60)]
    [InlineData(-1, 9)]
    public void A_mount_written_with_a_wrong_clock_after_its_own_end_does_not_keep_the_letter(double released, double mounted)
    {
        TimelineEvent[] wrong = [NtfsLab.Dismount(B, released, 2), NtfsLab.Mount(B, mounted, 2)];
        Assert.True(Given([Usb(A, 0, "E"), NtfsLab.Mount(A, 0), .. wrong]));
        Assert.True(Given([Usb(A, 0, "E"), .. wrong]));
        Assert.Contains("(SN DEMO0001)", Exit(null, [Usb(A, 0, "E"), NtfsLab.Mount(A, 0), .. wrong, .. Written(8)]).Description);
        // mounted again, and still there: from then on the letter is of B
        Assert.False(Given([Usb(A, 0, "E"), NtfsLab.Dismount(B, -20, 2), NtfsLab.Mount(B, 2, 2)]));
    }

    [Fact]
    public void A_stick_known_only_from_the_list_of_the_update_may_have_had_the_letter()
    {
        var stick = Usb(A, 0, "E");
        Assert.False(Given(stick, Migrated(B, 6)));                                                    // last seen there a minute after the file
        Assert.False(Given(stick, Migrated(B, 3)));
        Assert.True(Given(stick, Migrated(B, -60)));                                                   // last seen before the stick came
        Assert.True(Given(stick, Migrated(B, 3 * 24 * 60)));                                           // days later: nothing ties it to this hour
    }

    [Fact]
    public void A_copy_command_and_the_name_of_a_program_follow_the_same_proof()
    {
        static string Copied(params TimelineEvent[] events) => Assert.Single(Wp14Rules.CopyOut([.. events, Copy(90)], () => "F-0001", new Wp14Input { Scope = W14.Unclassified() })).Description;
        Assert.Contains("DEMO0001", Copied(Usb(A, 0, "E")));
        foreach (var how in Contrary) Assert.DoesNotContain("era a suportului amovibil", Copied([Usb(A, 0, "E"), .. Proof(how)]));
        Assert.DoesNotContain("era a suportului amovibil", Copied(Usb(A, 0, "E"), Migrated(B, 91)));
        Assert.DoesNotContain("era a suportului amovibil", Copied(Usb(A, 0, "E"), Part1006(B, 40)));    // a stick without a known letter came meanwhile
        // two sticks with the letter (two copies of the registry): the one that came last, not the first of the list
        Assert.Contains("DEMO0002", Copied(Usb(A, 0, "E"), Usb(B, 30, "E")));
        Assert.DoesNotContain("DEMO0001", Copied(Usb(A, 0, "E"), Usb(B, 30, "E")));
    }

    // ---- authorised or not (R27-4) ----

    private const double Day = 24 * 60;
    private static Finding Status(string from, string to, params TimelineEvent[] events) =>
        Assert.Single(W14.Go(events, W14.Unclassified(), W14.Media(W14.Row(A, from: from, to: to))), f => f.RuleId is "MEDIA-AUTHORIZED" or "MEDIA-UNAUTHORIZED" or "MEDIA-REGISTERED");

    [Fact]
    public void A_stick_that_was_there_after_its_validity_is_not_authorised()
    {
        var inTime = Part1006(A, 0);   // 1 October 2026
        Assert.Equal("MEDIA-AUTHORIZED", Status("2026-01-01", "2026-10-10", inTime, NtfsLab.Mount(A, 0), NtfsLab.Free(60, 900, 900), NtfsLab.Dismount(A, 90)).RuleId);
        foreach (TimelineEvent[] later in new TimelineEvent[][]
                 {
                     [NtfsLab.Mount(A, 14 * Day)],                                                      // the mount that is not counted as a connection: no removal between
                     [NtfsLab.Mount(A, 0), NtfsLab.Dismount(A, 14 * Day, reason: "User request")],
                     [NtfsLab.Mount(A, 0), NtfsLab.Free(14 * Day, 900, 900)],
                     [Noted(A, 14 * Day)], [Request(A, 5), Request(A, 14 * Day)],
                 })
        {
            var f = Status("2026-01-01", "2026-10-10", [inTime, .. later]);
            Assert.Equal("MEDIA-UNAUTHORIZED", f.RuleId);
            Assert.Contains("după încheierea ei (2026-10-15", f.Description);
            Assert.Equal(new DateTimeOffset(W11.T0.AddMinutes(14 * Day)), f.LastSeenUtc);
        }
    }

    [Fact]
    public void A_stick_that_was_there_before_its_validity_is_not_authorised_even_when_the_oldest_mounts_are_left_out()
    {
        Assert.Equal("MEDIA-UNAUTHORIZED", Status("2026-10-05", "2026-12-31", Part1006(A, 10 * Day), NtfsLab.Dismount(A, 0, 1)).RuleId);
        // one mount more than are kept, and only the oldest is before the first day
        var many = Enumerable.Range(0, Wp14Rules.MaxStays).SelectMany(i => new[] { NtfsLab.Mount(A, 10 * Day + i, 10 + i), NtfsLab.Dismount(A, 10 * Day + i + 0.5, 10 + i) });
        Assert.Equal("MEDIA-AUTHORIZED", Status("2026-10-05", "2026-12-31", [Part1006(A, 10 * Day), .. many]).RuleId);
        Assert.Equal("MEDIA-UNAUTHORIZED", Status("2026-10-05", "2026-12-31", [Part1006(A, 10 * Day), NtfsLab.Mount(A, 0), .. many]).RuleId);
    }

    /// <summary>A failed request (507) says that the disk was there or had just been taken out: a few seconds into the next day it accuses nobody.</summary>
    [Fact]
    public void A_failed_request_just_after_midnight_does_not_prove_the_day()
    {
        using var clock = LogAnalyzer.Dfir.Language.CaseClock.Use(LogAnalyzer.Dfir.Language.StationClock.Romania);
        var midnight = (new DateTimeOffset(2026, 10, 11, 0, 0, 0, TimeSpan.FromHours(3)) - new DateTimeOffset(W11.T0)).TotalMinutes;
        Assert.Equal("MEDIA-AUTHORIZED", Status("2026-01-01", "2026-10-10", Part1006(A, 0), Request(A, midnight + 0.2)).RuleId);
        Assert.Equal("MEDIA-UNAUTHORIZED", Status("2026-01-01", "2026-10-10", Part1006(A, 0), Request(A, midnight + 2)).RuleId);
    }

    // ---- the date kept by an update is no arrival (R27-2) ----

    [Fact]
    public void The_date_that_an_update_kept_is_no_arrival_and_swallows_no_mount()
    {
        var f = Assert.Single(NtfsLab.Rules(Migrated(A, 0), NtfsLab.Mount(A, 4 * Day)), f => f.RuleId == "MEDIA-HISTORY");
        Assert.Contains("are o conectare dovedită", f.PlainWhat);
        Assert.DoesNotContain("urme fără o oră de conectare dovedită", f.PlainWhat);
    }

    // ---- the label of a volume (R27-10) ----

    [Fact]
    public void A_label_whose_row_names_a_device_is_given_to_that_device_only()
    {
        static TimelineEvent Label(string label, string volume, string usb) => new()
        {
            Time = Timestamp.Unknown(""), Source = VolumeLabels.EventSource, EvidenceId = "EV-3", Summary = "x", Fields = new(StringComparer.OrdinalIgnoreCase) { ["VolumeLabel"] = label, ["VolumeSerial"] = volume, ["Serial"] = usb },
        };
        static string Of(params TimelineEvent[] rows) => VolumeLabels.Of(rows, new HashSet<string>(["1A2B3C4D"], StringComparer.OrdinalIgnoreCase), usb => usb == A);
        Assert.Contains("„AL LUI A”", Of(Label("AL LUI A", "1A2B3C4D", A)));
        Assert.Contains("„AL LUI A”", Of(Label("AL LUI A", "99999999", A)));                            // the volume serial is not known, the device is named
        Assert.Contains("„FARA NUME”", Of(Label("FARA NUME", "1A2B3C4D", "")));                         // the row names no device: the serial of the volume ties it
        Assert.Equal("", Of(Label("AL LUI B", "1A2B3C4D", B)));                                         // a copied volume has the same serial on another device
    }
}
