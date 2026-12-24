using System.Diagnostics;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// The mounts of Ntfs/Operational in the history of a removable medium. The worst mistake is an internal disk told as a stick; then a connection that never was, a letter given to the wrong
/// medium and a length across a clock that was set back.
/// </summary>
public class NtfsVolumeRulesTests
{
    private const string Serial = "DEMO0001";
    private static TimelineEvent Usb(double minute, string letter = "") => Arrival(W14.Usb(Serial, minute, letter: letter));
    private static TimelineEvent Arrival(TimelineEvent e, string semantics = "USB device last arrival (DEVPKEY 0066)") => new()
    {
        Time = e.Time, TimeSemantics = semantics, Source = e.Source, EvidenceId = e.EvidenceId, Locator = e.Locator, Summary = e.Summary, Fields = e.Fields,
    };
    private static TimelineEvent Part1006(string serial, double minute, string bus = "7", string capacity = "15502147584", string maker = "Kingston", string model = "DataTraveler 3.0") =>
        W11.Ev("Microsoft-Windows-Partition/Diagnostic", 1006, minute, "Microsoft-Windows-Partition", ("SerialNumber", serial), ("BusType", bus), ("Capacity", capacity), ("Manufacturer", maker), ("Model", model));
    private static TimelineEvent On(string host, TimelineEvent e) => new()
    {
        Time = e.Time, TimeSemantics = e.TimeSemantics, Source = e.Source, EvidenceId = "EV-" + host, EventId = e.EventId, Provider = e.Provider, Host = host, Locator = e.Locator, Summary = e.Summary, Fields = e.Fields,
    };

    private static Finding History(params TimelineEvent[] events) => Assert.Single(NtfsLab.Rules(events), f => f.RuleId == "MEDIA-HISTORY");
    private static bool NamesMedia(IEnumerable<Finding> found) => found.Any(f => f.RuleId.StartsWith("MEDIA-", StringComparison.Ordinal));

    // ---- what enters the history ----

    [Fact]
    public void A_stick_is_told_with_its_letter_its_label_and_how_long_it_stayed()
    {
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Dismount(Serial, 37, reason: "Surprise removal"));
        Assert.Contains("montat ca E:, eticheta „DATE”", f.Description);
        Assert.Contains("scos fără eliminare în siguranță sau cu legătura pierdută, după 37 de minute", f.Description);
        Assert.Contains("Microsoft-Windows-Ntfs/Operational 4", f.Description);
        Assert.Contains("Microsoft-Windows-Ntfs/Operational 303", f.Description);
        Assert.StartsWith("Stick-ul „Kingston DataTraveler” are o conectare dovedită", f.PlainWhat);
        Assert.Contains("volumul lui NTFS a fost montat ca E:, eticheta „DATE”, pe 1 octombrie 2026", f.PlainWhat);
        Assert.Contains("și scos fără eliminare în siguranță (sau cu legătura pierdută) după 37 de minute", f.PlainWhat);
        Assert.Contains(f.AlternativeExplanations, a => a.Contains("FAT32 sau exFAT", StringComparison.Ordinal));
        Assert.Contains(f.SupportingEvidence, r => r.Description.Contains("montat ca E:", StringComparison.Ordinal));
        Assert.Contains(f.SupportingEvidence, r => r.Description.Contains("scos fără eliminare", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("Explicit lock", "System", "eliberat la cererea Windows (System), care a blocat întâi volumul (eliminare în siguranță sau formatare), după 5 minute")]
    [InlineData("User request", @"\Device\HarddiskVolume3\Windows\System32\vds.exe", "eliberat la cererea programului „vds.exe”, după 5 minute")]
    [InlineData("User request", "", "eliberat la cererea unui program, după 5 minute")]
    [InlineData("Altceva", "System", "demontat, cu motivul „Altceva”, după 5 minute")]
    [InlineData("", "", "demontat, după 5 minute")]
    public void The_way_it_was_released_is_said_as_the_log_writes_it(string reason, string program, string says)
    {
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Dismount(Serial, 5, reason: reason, program: program));
        Assert.Contains(says, f.Description);
        Assert.DoesNotContain("ultima scoatere", f.PlainWhat);                       // only a surprise is a removal
    }

    [Fact]
    public void A_history_without_this_log_is_the_one_of_before()
    {
        var f = History(Usb(0));
        Assert.DoesNotContain("NTFS", f.Description + f.PlainWhat + string.Join(" ", f.AlternativeExplanations));
        Assert.Empty(NtfsLab.Rules());
    }

    [Fact]
    public void Every_sentence_passes_the_check_for_claims_that_the_evidence_does_not_carry()
    {
        foreach (var f in NtfsLab.Rules(Usb(0, "E"), NtfsLab.Mount(Serial, 0), NtfsLab.Free(1, 900, 1000), NtfsLab.Free(61, 100, 200), NtfsLab.Dismount(Serial, 90, reason: "Surprise removal"), NtfsLab.Mount("DEMO0002", 100, 2)))
            Assert.Empty(AntiOverclaim.Violations(f));
    }

    // ---- never an internal disk ----

    [Theory]
    [InlineData("11", "D:")]    // SATA
    [InlineData("17", "D:")]    // NVMe
    [InlineData("15", "D:")]    // a virtual disk
    [InlineData("14", "D:")]
    [InlineData("8", "D:")]
    [InlineData("10", "D:")]
    [InlineData("0", "D:")]
    [InlineData("1", "D:")]
    [InlineData("", "D:")]
    [InlineData("gunoi", "D:")]
    [InlineData("-7", "D:")]
    [InlineData("7", "C:")]     // Windows started from a USB disk
    [InlineData("12", "C:")]
    public void An_internal_a_virtual_or_the_system_volume_says_nothing_about_sticks(string bus, string letter) =>
        Assert.False(NamesMedia(NtfsLab.Rules(NtfsLab.Mount("DEMOINTERN01", 0, bus: bus, letter: letter), NtfsLab.Dismount("DEMOINTERN01", 9, bus: bus, letter: letter, reason: "Surprise removal"))));

    [Fact]
    public void A_shadow_copy_is_never_a_medium_even_on_a_stick() =>
        Assert.False(NamesMedia(NtfsLab.Rules(NtfsLab.Mount("", 0, letter: "", label: "", bus: "0", device: @"\Device\HarddiskVolumeShadowCopy3"), NtfsLab.Mount("DEMO0009", 0, 2, device: @"\Device\HarddiskVolumeShadowCopy4"))));

    [Fact]
    public void The_second_volume_of_the_disk_that_Windows_starts_from_is_not_a_card()
    {
        // the memory soldered on the board of a tablet stands on the bus of the card readers
        Assert.False(NamesMedia(NtfsLab.Rules(NtfsLab.Mount("DEMOEMMC", 0, 1, "12", "C:", "Windows", "", "eMMC 64GB"), NtfsLab.Mount("DEMOEMMC", 0, 2, "12", "D:", "Date", "", "eMMC 64GB"))));
        Assert.False(NamesMedia(NtfsLab.Rules(NtfsLab.Mount("", 0, 1, "13", "C:", "Windows", "", "eMMC 64GB"), NtfsLab.Mount("", 0, 2, "13", "D:", "Date", "", "eMMC 64GB"))));
        Assert.False(NamesMedia(NtfsLab.Rules(NtfsLab.Mount("DEMOWTG", 0, 1, "7", "F:", "Boot", boot: true), NtfsLab.Mount("DEMOWTG", 0, 2, "7", "G:", "Date"))));
    }

    [Fact]
    public void A_disk_moved_from_a_dock_into_the_computer_is_not_the_stick_any_more()
    {
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Mount(Serial, 600, 2, bus: "11", letter: "D:", label: "MUTAT"));
        Assert.DoesNotContain("MUTAT", f.Description + f.PlainWhat);
    }

    [Fact]
    public void A_disk_in_a_USB_dock_known_only_from_this_log_is_a_USB_device_not_a_stick()
    {
        var found = NtfsLab.Rules(NtfsLab.Mount("DEMODOCK01", 0, vendor: "Samsung", product: "SSD 870 EVO 1TB"));
        Assert.True(NamesMedia(found));
        foreach (var f in found.Where(f => f.RuleId.StartsWith("MEDIA-", StringComparison.Ordinal)))
        {
            Assert.DoesNotContain("tick-ul", f.PlainWhat);
            Assert.DoesNotContain("acest stick", f.PlainWhat);
        }
        Assert.Contains(found, f => f.RuleId == "MEDIA-HISTORY" && f.PlainWhat.StartsWith("Dispozitivul USB „Samsung SSD 870 EVO 1TB”", StringComparison.Ordinal));
        // a card reader is no USB device, and a name between quotes stays as it is
        var card = History(NtfsLab.Mount("DEMOCARD01", 0, bus: "12", vendor: "", product: "stick-ul meu"));
        Assert.StartsWith("Suportul de stocare „stick-ul meu”", card.PlainWhat);
    }

    [Fact]
    public void An_unknown_bus_counts_only_with_the_serial_of_a_known_medium()
    {
        Assert.Contains("montat ca E:", History(Usb(0), NtfsLab.Mount(Serial + "&0", 0, bus: "0")).Description);
        Assert.DoesNotContain("montat ca E:", History(Usb(0), NtfsLab.Mount("DEMO0002", 0, bus: "0")).Description);
    }

    // ---- serials that name nothing, or two devices ----

    [Theory]
    [InlineData("")]
    [InlineData("NULL")]
    [InlineData("0")]
    [InlineData("0000" + "0000" + "0000" + "0000")]
    [InlineData("DEMO\u202E0001")]
    public void A_serial_that_names_nothing_ties_the_volume_to_no_known_stick(string serial)
    {
        var histories = NtfsLab.Rules(W14.Usb("0000" + "0000" + "0000" + "0000"), Usb(0), NtfsLab.Mount(serial, 0, product: "Alt model")).Where(f => f.RuleId == "MEDIA-HISTORY").ToList();
        Assert.Equal(2, histories.Count);
        Assert.DoesNotContain(histories, f => f.Description.Contains("montat ca", StringComparison.Ordinal));
    }

    [Fact]
    public void A_disk_without_serial_and_name_is_not_a_medium() =>
        Assert.False(NamesMedia(NtfsLab.Rules(NtfsLab.Mount("NULL", 0, vendor: " ", product: "NULL"))));

    [Fact]
    public void The_same_serial_on_another_model_is_said() =>
        Assert.Contains("montat ca E:, eticheta „DATE”, pe „SanDisk Ultra”, care are aceeași serie", History(Usb(0), NtfsLab.Mount(Serial, 0, vendor: "SanDisk", product: "Ultra")).Description);

    [Fact]
    public void A_hostile_label_stays_short_and_cannot_turn_the_line()
    {
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0, label: "a\u202Eb\n" + new string('x', 100_000)));
        Assert.DoesNotContain(f.Description + f.PlainWhat, c => char.IsControl(c) || c == '\u202E');
        Assert.True(f.Description.Length < 4000);
    }

    // ---- stays that are not whole ----

    [Fact]
    public void A_mount_without_a_dismount_has_no_length()
    {
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0));
        Assert.Contains("montat ca E:, eticheta „DATE”; demontarea nu este în jurnal", f.Description);
        Assert.Contains("ora la care a fost eliberat nu este în jurnal", f.PlainWhat);
        Assert.DoesNotContain("după", f.Description[f.Description.IndexOf("Urme:", StringComparison.Ordinal)..]);
    }

    [Fact]
    public void A_dismount_without_a_mount_is_told_and_is_not_a_connection()
    {
        var f = History(Usb(0), NtfsLab.Dismount(Serial, 30, reason: "User request"));
        Assert.Contains("eliberat la cererea Windows (System); montarea nu este în jurnal", f.Description);
        Assert.Contains("are o conectare dovedită", f.PlainWhat);
        Assert.False(NamesMedia(NtfsLab.Rules(NtfsLab.Dismount("DEMO0002", 30))));     // a disk of which only the end is known stays in the timeline
    }

    [Fact]
    public void A_volume_mounted_again_on_a_stick_that_stayed_is_not_a_second_connection()
    {
        // formatted at minute 10: released by a program, mounted again a second later
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0.05), NtfsLab.Dismount(Serial, 10), NtfsLab.Mount(Serial, 10.02, 2, label: "NOU"));
        Assert.Contains("are o conectare dovedită", f.PlainWhat);
        Assert.Contains("montat de 2 ori, ultima dată ca E:, eticheta „NOU”", f.PlainWhat);
        // pulled out and mounted again later: it did come back
        f = History(Usb(0), NtfsLab.Mount(Serial, 0.05), NtfsLab.Dismount(Serial, 10, reason: "Surprise removal"), NtfsLab.Mount(Serial, 60, 2));
        Assert.Contains("are 2 conectări dovedite", f.PlainWhat);
    }

    [Fact]
    public void A_clock_set_back_gives_no_length()
    {
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Dismount(Serial, -30, reason: "User request"));
        Assert.Contains("ceasul stației a fost dat înapoi între timp, deci durata nu se poate spune", f.Description);
        Assert.Contains("ceasul stației a fost dat înapoi înainte de demontare", f.PlainWhat);
        Assert.DoesNotContain("după 30 de minute", f.Description + f.PlainWhat);
    }

    [Fact]
    public void The_beginning_of_a_dismount_closes_the_stay_only_when_the_end_is_missing()
    {
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Dismount(Serial, 5, id: 300), NtfsLab.Dismount(Serial, 6));
        Assert.Contains("după 6 minute", f.Description);
        Assert.DoesNotContain("după 5 minute", f.Description);
        f = History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Dismount(Serial, 5, id: 300));
        Assert.Contains("demontare începută la cererea Windows (System), după 5 minute; sfârșitul ei nu este în jurnal", f.Description);
        Assert.Contains("ora la care a fost eliberat nu este în jurnal", f.PlainWhat);
    }

    [Fact]
    public void Old_records_without_the_number_of_the_mount_are_paired_by_disk_and_letter()
    {
        static TimelineEvent Bare(TimelineEvent e) { e.Fields.Remove("VolumeCorrelationId"); return e; }
        var f = History(Usb(0), Bare(NtfsLab.Mount(Serial, 0)), Bare(NtfsLab.Mount(Serial, 20)), Bare(NtfsLab.Dismount(Serial, 25)), Bare(NtfsLab.Dismount(Serial, 40)));
        Assert.Contains("demontarea nu este în jurnal", f.Description);                 // two mounts in a row: the end of the first is not known
        Assert.Contains("după 5 minute", f.Description);
        Assert.Contains("montarea nu este în jurnal", f.Description);
        Assert.DoesNotContain("după 25 de minute", f.Description);
        Assert.DoesNotContain("după 40 de minute", f.Description);
    }

    [Fact]
    public void Two_copies_of_one_log_are_one_stay()
    {
        var mount = NtfsLab.Mount(Serial, 0);
        var end = NtfsLab.Dismount(Serial, 5);
        var f = History(Usb(0), mount, end, On("", mount), On("", end));
        Assert.DoesNotContain("de 2 ori", f.PlainWhat);
        Assert.DoesNotContain("montarea nu este în jurnal", f.Description);
    }

    // ---- the letter and the files ----

    private static TimelineEvent Lnk(string path, double minute) => W11.Row("LNK", minute, path: path, f: [("DriveType", "REMOVABLE")]);
    private static bool GivenToStick(params TimelineEvent[] events) => NtfsLab.Rules(events).Any(f => f.RuleId == "MEDIA-FILE-ACTIVITY");

    [Fact]
    public void A_file_is_not_given_to_a_stick_that_had_another_letter_or_was_already_released()
    {
        Assert.True(GivenToStick(Usb(0, "E"), Lnk(@"E:\plan.docx", 5)));
        Assert.True(GivenToStick(Usb(0, "E"), NtfsLab.Mount(Serial, 0), NtfsLab.Dismount(Serial, 30), Lnk(@"E:\plan.docx", 5)));
        Assert.False(GivenToStick(Usb(0, "E"), NtfsLab.Mount(Serial, 0), NtfsLab.Dismount(Serial, 30), Lnk(@"E:\plan.docx", 45)));
        Assert.False(GivenToStick(Usb(0, "E"), NtfsLab.Mount(Serial, 0, letter: "F:"), NtfsLab.Dismount(Serial, 30, letter: "F:"), Lnk(@"E:\plan.docx", 5)));
        // a device that arrived meanwhile could have taken the letter, unless the log shows that it got another one
        Assert.True(GivenToStick(Usb(0, "E"), NtfsLab.Mount("DEMO0002", 1, 2, letter: "F:"), Lnk(@"E:\plan.docx", 5)));
        Assert.False(GivenToStick(Usb(0, "E"), NtfsLab.Mount("DEMO0002", 1, 2, letter: ""), Lnk(@"E:\plan.docx", 5)));
        // another stick had the letter then
        Assert.False(GivenToStick(Usb(0, "E"), NtfsLab.Mount("DEMO0002", 1, 2), NtfsLab.Dismount("DEMO0002", 30, 2), Lnk(@"E:\plan.docx", 5)));
    }

    [Fact]
    public void A_letter_known_only_from_this_log_is_said_so_and_never_called_unknown()
    {
        var found = NtfsLab.Rules(Usb(0), NtfsLab.Mount(Serial, 0));
        var text = string.Join("\n", found.Select(f => f.PlainWhat + f.Description));
        Assert.DoesNotContain("nu se știe ce literă", text);
        Assert.DoesNotContain("litera de unitate nu este cunoscută", text);
        Assert.Contains("litera (E:) o arată numai jurnalul", text);
        Assert.Contains("nu se știe ce literă a primit", string.Join("\n", NtfsLab.Rules(Usb(0)).Select(f => f.PlainWhat)));
    }

    // ---- a stick that the registry no longer knows ----

    private static Finding? Cleaned(params TimelineEvent[] events) => NtfsLab.Rules(events).SingleOrDefault(f => f.RuleId == "MEDIA-TRACES-DELETED");

    [Fact]
    public void A_USB_disk_of_this_log_without_a_key_in_the_registry_is_told_with_the_innocent_explanations()
    {
        var f = Cleaned(NtfsLab.Mount("DEMO0002", 0), W14.Usb("LIVE01"))!;
        Assert.Contains("Dispozitive din jurnalul Ntfs/Operational 4 care nu mai au nicio cheie în registru (Enum\\USBSTOR): DEMO0002", f.Description);
        Assert.DoesNotContain("Partition/Diagnostic", f.Description + f.ClassificationReason);
        Assert.Contains("Există în registrul calculatorului un dispozitiv USB pe care Windows l-a văzut conectat, dar care nu mai are nicio urmă în registrul calculatorului", f.PlainWhat);
        Assert.Contains("nu arată cine a șters și de ce", f.PlainWhat);
        Assert.Contains(f.AlternativeExplanations, a => a.Contains("O actualizare mare de Windows reface cheile dispozitivelor", StringComparison.Ordinal));
        Assert.Contains(f.AlternativeExplanations, a => a.Contains("același dispozitiv cu altă serie", StringComparison.Ordinal));
        Assert.Contains(f.SupportingEvidence, r => r.Description == "Ntfs/Operational 4 (dispozitiv fără cheie în Registrul Windows)");
        Assert.Contains("TRACES_MAY_BE_CLEANED", f.Signals!);
        Assert.Empty(AntiOverclaim.Violations(f));
    }

    [Fact]
    public void Both_logs_are_named_when_both_know_the_device_and_the_old_text_stays_for_one()
    {
        Assert.Contains("Dispozitive din jurnalele Partition/Diagnostic 1006 și Ntfs/Operational 4 care", Cleaned(Part1006("DEMO0002", 0), NtfsLab.Mount("DEMO0002", 0.05), W14.Usb("LIVE01"))!.Description);
        var old = Cleaned(Part1006("DEMO0002", 0), W14.Usb("LIVE01"))!;
        Assert.Contains("Dispozitive din jurnalul Partition/Diagnostic 1006 care", old.Description);
        Assert.Equal(3, old.AlternativeExplanations.Count);
    }

    [Fact]
    public void Nothing_is_said_about_the_registry_without_a_registry_for_a_card_an_internal_disk_or_with_several_stations()
    {
        Assert.Null(Cleaned(NtfsLab.Mount("DEMO0002", 0)));                                                    // no hive was read
        Assert.Null(Cleaned(NtfsLab.Mount("LIVE01", 0), W14.Usb("LIVE01")));                                   // the key is there
        Assert.Null(Cleaned(NtfsLab.Mount("DEMO0002", 0, bus: "12"), W14.Usb("LIVE01")));                     // cards have their keys elsewhere
        Assert.Null(Cleaned(NtfsLab.Internal(0), NtfsLab.Internal(0, letter: "D:", stay: 901), W14.Usb("LIVE01")));
        Assert.Null(Cleaned(NtfsLab.Mount("NULL", 0), W14.Usb("LIVE01")));                                    // no serial, nothing to look for
        Assert.Null(Cleaned(On("LAB-A", NtfsLab.Mount("DEMO0002", 0)), On("LAB-B", W11.Sec(4624, 1, ("TargetUserName", "user"))), On("LAB-B", W11.Sec(4624, 2, ("TargetUserName", "user"))), W14.Usb("LIVE01")));
    }

    // ---- the free space ----

    [Fact]
    public void The_free_space_of_a_stay_is_one_line_with_what_it_does_not_say()
    {
        var hours = Enumerable.Range(0, 30).Select(i => NtfsLab.Free(1 + 60 * i, 5000 - 100 * i, 5000 - 100 * i)).ToArray();
        var f = History([Usb(0), NtfsLab.Mount(Serial, 0), .. hours, NtfsLab.Dismount(Serial, 2000)]);
        Assert.Contains("spațiul liber a scăzut cu cel puțin 2,8 GB între", f.Description);
        Assert.Contains("nu arată ce s-a scris sau s-a șters, cine a făcut-o și nici dacă volumul a fost formatat", f.Description);
        Assert.Equal(1, f.Description.Split("spațiul liber").Length - 1);
        Assert.DoesNotContain("copiat", f.PlainWhat);
    }

    [Theory]
    [InlineData(100, 100, 900, 900, "spațiul liber a crescut cu cel puțin 800 MB între")]
    [InlineData(100, 500, 200, 400, "spațiul liber a fost între 100 MB și 500 MB la primul rezumat și între 200 MB și 400 MB la ultimul (între")]
    [InlineData(100, 500, 100, 500, "spațiul liber a fost între 100 MB și 500 MB la primul rezumat și între 100 MB și 500 MB la ultimul (între")]
    [InlineData(100, 500, 500, 900, "spațiul liber a fost între 100 MB și 500 MB la primul rezumat și între 500 MB și 900 MB la ultimul (între")]
    [InlineData(500, 500, 100, 500, "spațiul liber a fost de aproximativ 500 MB la primul rezumat și între 100 MB și 500 MB la ultimul (între")]
    [InlineData(500, 500, 500, 500, "")]
    public void A_growth_a_swing_and_no_change_are_told_apart(int low1, int high1, int low2, int high2, string says)
    {
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Free(1, low1, high1), NtfsLab.Free(61, low2, high2), NtfsLab.Dismount(Serial, 90));
        if (says.Length == 0) Assert.DoesNotContain("spațiul liber", f.Description);
        else Assert.Contains(says, f.Description);
        Assert.DoesNotContain("a scăzut", f.Description);
    }

    /// <summary>A summary says the least and the most free space since the one before it: two that touch prove no fall, however far their ends are (review R32, 1).</summary>
    [Fact]
    public void A_fall_is_told_only_when_the_two_summaries_have_no_value_in_common_and_only_as_much_as_is_sure()
    {
        string Free(long low1, long high1, long low2, long high2) => History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Free(1, low1, high1), NtfsLab.Free(61, low2, high2), NtfsLab.Dismount(Serial, 90)).Description;
        var touching = Free(10_240, 20_480, 10_239, 20_480);
        Assert.Contains("spațiul liber a fost între 10 GB și 20 GB la primul rezumat și între 10 GB și 20 GB la ultimul (între", touching);
        Assert.Contains("jurnalul nu arată ce s-a scris sau s-a șters", touching);
        Assert.DoesNotContain("a scăzut", touching);
        Assert.Contains("a scăzut cu cel puțin 1 GB între", Free(10_240, 20_480, 5_000, 9_216));             // from 10 GB, the least of the first, to 9 GB, the most of the last
        Assert.Contains("a crescut cu cel puțin 1 GB între", Free(5_000, 9_216, 10_240, 20_480));
        Assert.Contains("a scăzut cu cel puțin 1,9 GB între", Free(5_000, 5_000, 2_960, 2_960));             // 1,99 GB, rounded down
    }

    [Fact]
    public void One_summary_alone_gives_no_direction()
    {
        var f = History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Free(30, 100, 300), NtfsLab.Dismount(Serial, 40));
        Assert.Contains("spațiul liber a variat cu aproximativ 200 MB înainte de", f.Description);
        Assert.DoesNotContain("a scăzut", f.Description);
        Assert.DoesNotContain("a crescut", f.Description);
    }

    [Fact]
    public void The_free_space_of_another_volume_an_internal_disk_or_an_uncertain_number_is_not_given_to_the_stick()
    {
        TimelineEvent[] stay = [Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Dismount(Serial, 90)];
        Assert.DoesNotContain("spațiul liber", History([.. stay, NtfsLab.Free(1, 900, 900, 77), NtfsLab.Free(61, 100, 100, 77)]).Description);
        Assert.DoesNotContain("spațiul liber", History([.. stay, NtfsLab.Internal(0), NtfsLab.Free(1, 900, 900, 900, "C:"), NtfsLab.Free(61, 100, 100, 900, "C:")]).Description);
        static TimelineEvent Text(double minute, string low, string high) => NtfsLab.Row(142, minute, ("VolumeCorrelationId", NtfsLab.Stay(1)), ("VolumeName", "E:"), ("AvailabeSpaceMinStr", low), ("AvailabeSpaceMaxStr", high), ("AvailabeSpaceDeltaStr", "-1.2 GB"));
        Assert.DoesNotContain("spațiul liber", History([.. stay, Text(1, "1,234 GB", "1,234 GB"), Text(61, "gunoi", "")]).Description);
        Assert.Contains("spațiul liber a fost de aproximativ 3 GB la primul rezumat și de aproximativ 1,5 GB la ultimul", History([.. stay, Text(1, "3 GB", "3 GB"), Text(61, "1.5 GB", "1,5 GB")]).Description);
    }

    [Fact]
    public void A_summary_without_the_number_of_the_mount_needs_the_letter_and_both_ends()
    {
        static TimelineEvent Old(double minute, long bytes) => NtfsLab.Row(142, minute, ("VolumeName", "E:"), ("LowestFreeSpaceInBytes", bytes.ToString()), ("HighestFreeSpaceInBytes", bytes.ToString()));
        Assert.Contains("a scăzut cu cel puțin 1 GB", History(Usb(0), NtfsLab.Mount(Serial, 0), Old(1, 2L << 30), Old(61, 1L << 30), NtfsLab.Dismount(Serial, 90)).Description);
        Assert.DoesNotContain("spațiul liber", History(Usb(0), NtfsLab.Mount(Serial, 0), Old(1, 2L << 30), Old(61, 1L << 30)).Description);        // the letter could be another volume's since
        Assert.DoesNotContain("spațiul liber", History(Usb(0), NtfsLab.Mount(Serial, 0), NtfsLab.Dismount(Serial, 0.5), Old(1, 2L << 30), Old(61, 1L << 30)).Description);
    }

    // ---- several stations, many records ----

    [Fact]
    public void The_mounts_of_another_station_do_not_close_or_open_a_stay_here()
    {
        var f = History(On("LAB-A", Part1006(Serial, 0)), On("LAB-A", NtfsLab.Mount(Serial, 0)), On("LAB-B", NtfsLab.Dismount(Serial, 8, reason: "Surprise removal")), On("LAB-B", Part1006(Serial, 5)));
        Assert.DoesNotContain("după 8 minute", f.Description);
        Assert.Contains("demontarea nu este în jurnal", f.Description);
        Assert.Contains("montarea nu este în jurnal", f.Description);
    }

    [Fact]
    public void A_hundred_thousand_records_are_read_in_seconds_and_told_in_short()
    {
        var events = new List<TimelineEvent> { Usb(0) };
        for (int i = 0; i < 40_000; i++) { events.Add(NtfsLab.Mount(Serial, i, i + 1)); events.Add(NtfsLab.Dismount(Serial, i + 0.5, i + 1, reason: "Surprise removal")); }
        for (int i = 0; i < 20_000; i++) events.Add(NtfsLab.Mount($"DEMOMULT{i:D6}", i, 50_000 + i));
        var clock = Stopwatch.StartNew();
        var media = Wp14Rules.ObservedUsb(events);
        clock.Stop();
        var stick = Assert.Single(media, m => m.Serial == Serial);
        Assert.Equal((Wp14Rules.MaxStays, 40_000), (stick.Stays.Count, stick.StayCount));
        Assert.Equal(1 + Wp14Rules.MaxVolumeLogMedia, media.Count);
        Assert.Equal(20_000 - Wp14Rules.MaxVolumeLogMedia, stick.VolumeMediaLeftOut);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(60), $"{clock.Elapsed}");
        var f = Assert.Single(NtfsLab.Rules([.. events.Take(80_001)]), f => f.RuleId == "MEDIA-HISTORY");
        Assert.Contains(f.AlternativeExplanations, a => a.Contains("Jurnalul are 40.000 de montări ale acestui suport", StringComparison.Ordinal));
        Assert.True(f.Description.Length < 10_000);
    }
}
