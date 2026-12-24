using System.Reflection;
using System.Text;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The records of Ntfs/Operational in words: what a mount, a dismount and the summary of the free space prove, and hostile or missing values that must not become a statement.</summary>
public class NtfsVolumeLogTests
{
    private static string Meaning(TimelineEvent e) => NtfsVolumeLog.Meaning(e)!;
    private static NtfsVolumeRecord Read(TimelineEvent e) => NtfsVolumeLog.Read(e)!;

    [Fact]
    public void A_mount_says_the_volume_the_disk_and_what_it_does_not_show()
    {
        var r = Read(NtfsLab.Mount(" DEMO0001 ", 0));
        Assert.Equal(("E:", "DATE", "Kingston DataTraveler 3.0", "DEMO0001", 7), (r.Letter, r.Label, r.Model, r.Serial, r.Bus));
        var text = Meaning(NtfsLab.Mount("DEMO0001", 0));
        Assert.StartsWith("Volum NTFS montat: volumul E: (eticheta „DATE”), pe discul „Kingston DataTraveler 3.0”, seria DEMO0001, legătura USB.", text);
        Assert.Contains("se montează și la pornirea stației, și după o formatare", text);
        Assert.Contains("Nu arată cine l-a conectat și nici ce fișiere s-au folosit.", text);
        Assert.Contains("FAT32 sau exFAT", text);
    }

    [Theory]
    [InlineData("Surprise removal", "a dispărut fără eliminare în siguranță: a fost scos sau a pierdut legătura cu stația")]
    [InlineData("Explicit lock", "eliminarea în siguranță, dar și formatarea")]
    [InlineData("User request", "nu neapărat de o persoană")]
    public void The_reason_of_a_dismount_is_explained_without_naming_a_person(string reason, string says)
    {
        var text = Meaning(NtfsLab.Dismount("DEMO0001", 5, reason: reason, program: @"\Device\HarddiskVolume3\Windows\System32\vds.exe"));
        Assert.StartsWith("Volum NTFS demontat de programul „vds.exe”: volumul E:", text);
        Assert.Contains($"motivul scris de Windows: „{reason}”", text);
        Assert.Contains(says, text);
        Assert.Contains("Nu arată cine a scos discul", text);
    }

    [Fact]
    public void An_unknown_reason_is_shown_as_written_and_not_explained()
    {
        var text = Meaning(NtfsLab.Dismount("DEMO0001", 5, reason: "Something new"));
        Assert.Contains("„Something new”", text);
        Assert.DoesNotContain("înseamnă că", text);
    }

    [Fact]
    public void The_old_version_without_disk_fields_says_only_the_volume()
    {
        var e = NtfsLab.Row(4, 0, ("VolumeName", "f:"), ("VolumeLabel", "Vechi"));
        var r = Read(e);
        Assert.Equal(("F:", "Vechi", "", "", (int?)null), (r.Letter, r.Label, r.Model, r.Serial, r.Bus));
        Assert.StartsWith("Volum NTFS montat: volumul F: (eticheta „Vechi”). Arată", Meaning(e));
    }

    [Fact]
    public void An_event_that_names_neither_the_letter_nor_the_label_says_so()
    {
        Assert.StartsWith("Volum NTFS montat: un volum fără literă și fără etichetă în eveniment.", Meaning(NtfsLab.Row(4, 0, ("DeviceName", @"\Device\HarddiskVolume9"))));
        Assert.StartsWith("Spațiul liber al volumului NTFS: un volum fără literă și fără etichetă în eveniment, între 100 MB și 200 MB.",
            Meaning(NtfsLab.Row(142, 0, ("AvailabeSpaceMinStr", "100 MB"), ("AvailabeSpaceMaxStr", "200 MB"))));
        Assert.Null(NtfsVolumeLog.Meaning(NtfsLab.Row(98, 0)));                                                                    // another event of the same log
        Assert.Null(NtfsVolumeLog.Meaning(W11.Ev("System", 4, 0, "Microsoft-Windows-FilterManager")));
    }

    /// <summary>
    /// The row of a reopened case has no fields (its file does not keep them), and neither has an event whose text could not be read: nothing is known of the volume, so nothing is said to be
    /// missing from the event (R29-1, the same sentence on the other paths).
    /// </summary>
    [Fact]
    public void An_event_whose_fields_are_not_at_hand_is_explained_by_its_kind()
    {
        foreach (var id in new[] { 4, 142, 300, 303, 305 })
        {
            var row = Meaning(NtfsLab.Row(id, 0));
            var ofEvent = new List<string>();
            EventMeaning.Explain(id, NtfsVolumeLog.Provider, new Dictionary<string, string>(), ofEvent);
            var told = ForensicEventKnowledgeService.GetAssessment(new ParsedEvent { EventId = id, ProviderName = NtfsVolumeLog.Provider, MachineName = "LAB-PC", TimeCreated = W11.T0, Level = "Information" }).ThreatScenarioRo;
            Assert.All([row, NtfsVolumeLog.Summary(id, _ => null)!, Assert.Single(ofEvent), told], text => { Assert.DoesNotContain("fără", text); Assert.DoesNotContain("în eveniment.", text); Assert.DoesNotContain("această oră", text.Split(" Windows a scris acest eveniment. ")[^1]); });
        }
        Assert.Contains("FAT32 sau exFAT", Meaning(NtfsLab.Row(4, 0)));
        Assert.Contains("Nu arată cine", Meaning(NtfsLab.Row(303, 0)));
    }

    [Fact]
    public void A_shadow_copy_is_told_as_work_of_Windows_never_as_a_device()
    {
        foreach (var id in new[] { 4, 300, 303 })
        {
            var text = Meaning(NtfsLab.Row(id, 0, ("VolumeId", ""), ("VolumeLabel", ""), ("DeviceName", @"\Device\HarddiskVolumeShadowCopy12"), ("BusType", "0"), ("DismountReason", "User request")));
            Assert.Contains("copie de umbră", text);
            Assert.Contains("nu un dispozitiv conectat", text);
            Assert.DoesNotContain("USB", text);
        }
    }

    [Theory]
    [InlineData("0xC0210000", "volumul era blocat de BitLocker")]
    [InlineData("0xc000000e", "discul nu mai era conectat")]
    [InlineData("0xC0000185", "codul scris de Windows: 0XC0000185")]
    [InlineData("", "")]
    public void A_mount_that_failed_says_the_code_and_explains_only_the_known_ones(string code, string says)
    {
        var text = Meaning(NtfsLab.Row(305, 0, ("Error", code), ("VolumeName", "G:")));
        Assert.StartsWith("Montarea unui volum NTFS nu a reușit: volumul G:" + (says.Length > 0 ? "; " + says : "") + ".", text);
    }

    // ---- serials and texts written by whoever made the disk ----

    [Theory]
    [InlineData("DEMO0001&0", "DEMO0001")]
    [InlineData("  demo0001  ", "DEMO0001")]
    [InlineData("DEMO0001.", "DEMO0001")]
    [InlineData("DEMO.0001", "DEMO.0001")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    [InlineData("NULL", "")]
    [InlineData("null", "")]
    [InlineData("0", "")]
    [InlineData("0000" + "0000" + "0000" + "0000", "")]
    [InlineData("0000_0000_0000_0000.", "")]
    [InlineData("DEMO\u202E0001", "")]
    [InlineData("DEMO\u00070001", "")]
    [InlineData("DÉMO0001", "")]
    public void A_serial_is_compared_in_one_form_and_one_that_names_nothing_is_none(string written, string serial) => Assert.Equal(serial, NtfsVolumeLog.SerialOf(written));

    [Fact]
    public void A_serial_or_a_label_of_a_thousand_characters_is_cut_or_refused()
    {
        Assert.Equal("", NtfsVolumeLog.SerialOf(new string('A', 1000)));
        var r = Read(NtfsLab.Mount(new string('A', 1000), 0, label: new string('L', 1_000_000), product: new string('P', 1000)));
        Assert.Equal("", r.Serial);
        Assert.True(r.Label.Length <= NtfsVolumeLog.MaxText + 1 && r.Label.EndsWith('…'));
        Assert.True(Meaning(NtfsLab.Mount("A", 0, label: new string('\u202E', 1_000_000))).Length < 1000);
    }

    [Fact]
    public void Control_and_bidi_characters_of_a_label_are_shown_not_obeyed()
    {
        var text = Meaning(NtfsLab.Mount("DEMO0001", 0, label: "a\u202Eb\nc", product: "x\u0000y\u2066z"));
        Assert.DoesNotContain(text, c => char.IsControl(c) || c is '\u202E' or '\u2066');
        Assert.Contains(@"a\u202Eb\u000Ac", text);
    }

    // ---- sizes ----

    [Theory]
    [InlineData("-1.2 GB", -1288490188L)]
    [InlineData("1,2 GB", 1288490188L)]
    [InlineData("0 bytes", 0L)]
    [InlineData("512 bytes", 512L)]
    [InlineData(" 10 MB ", 10485760L)]
    [InlineData("1.25 KB", 1280L)]
    public void A_size_is_read_when_it_is_certain(string text, long bytes) => Assert.Equal(bytes, NtfsVolumeLog.Bytes(text));

    [Theory]
    [InlineData("1,234 GB")]          // a thousand, or one and a bit
    [InlineData("1.2.3 GB")]
    [InlineData("1.5 bytes")]
    [InlineData("GB")]
    [InlineData("--1 GB")]
    [InlineData("1e9 GB")]
    [InlineData("99999999999 TB")]
    [InlineData("1.2 gb")]
    [InlineData("٣ GB")]
    [InlineData("")]
    [InlineData(null)]
    public void A_size_that_is_not_certain_gives_no_number(string? text) => Assert.Null(NtfsVolumeLog.Bytes(text));

    [Fact]
    public void The_free_space_prefers_the_exact_numbers_and_refuses_the_impossible_ones()
    {
        static (long, long)? Of(params (string K, string V)[] f) => NtfsVolumeLog.Free(n => f.Where(x => x.K == n).Select(x => x.V).FirstOrDefault());
        Assert.Equal((4096L * 10, 4096L * 20), Of(("AvailableClustersMin", "10"), ("AvailableClustersMax", "20"), ("ClusterSize", "4096"), ("AvailabeSpaceMinStr", "9 GB"), ("AvailabeSpaceMaxStr", "9 GB")));
        Assert.Equal((5L, 7L), Of(("LowestFreeSpaceInBytes", "5"), ("HighestFreeSpaceInBytes", "7")));
        Assert.Equal((1L << 30, 2L << 30), Of(("AvailabeSpaceMinStr", "1 GB"), ("AvailabeSpaceMaxStr", "2 GB")));
        Assert.Null(Of(("LowestFreeSpaceInBytes", "7"), ("HighestFreeSpaceInBytes", "5")));
        Assert.Null(Of(("AvailableClustersMin", $"{long.MaxValue}"), ("AvailableClustersMax", $"{long.MaxValue}"), ("ClusterSize", "4096")));
        Assert.Null(Of(("AvailabeSpaceMinStr", "-1 GB"), ("AvailabeSpaceMaxStr", "2 GB")));
        Assert.Null(Of());
        Assert.StartsWith("Spațiul liber al volumului NTFS: volumul E:, între 100 MB și 200 MB.", Meaning(NtfsLab.Free(0, 100, 200)));
        Assert.StartsWith("Spațiul liber al volumului NTFS: volumul E:.", Meaning(NtfsLab.Row(142, 0, ("VolumeName", "E:"), ("AvailabeSpaceMinStr", "1,234 GB"), ("AvailabeSpaceMaxStr", "gunoi"))));
        Assert.Contains("Nu arată ce fișiere s-au scris sau s-au șters, cine a făcut-o și nici dacă volumul a fost formatat.", Meaning(NtfsLab.Free(0, 100, 200)));
    }

    // ---- every place that explains an event ----

    private sealed record Record(string Channel, int EventId, string Data) : IEvtxRecord
    {
        public int Id => EventId;
        public string? ProviderName => NtfsVolumeLog.Provider;
        public string? LogName => Channel;
        public string? MachineName => "LAB-PC";
        public string? UserId => null;
        public int? ProcessId => 4;
        public long? RecordId => 12;
        public DateTime? TimeCreated => new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc).ToLocalTime();
        public EvtxParser.XmlOutcome ReadFields(Dictionary<string, string> fields) => EvtxParser.ReadFields(() =>
            $"<Event xmlns='http://schemas.microsoft.com/win/2004/08/events/event'><System><Provider Name='{ProviderName}'/><EventID>{EventId}</EventID><Channel>{Channel}</Channel><Computer>LAB-PC</Computer></System><EventData>{Data}</EventData></Event>", fields);
        public string? FormatDescription() => null;
        public void Dispose() { }
    }

    private const string MountXml = "<Data Name='VolumeCorrelationId'>{00000001-1111-4222-8333-444444444444}</Data><Data Name='VolumeId'>E:</Data><Data Name='VolumeLabel'>DATE</Data><Data Name='VendorId'>Kingston </Data>" +
        "<Data Name='ProductId'>DataTraveler 3.0</Data><Data Name='DeviceSerialNumber'>DEMO0001</Data><Data Name='BusType'>7</Data>";

    private static TimelineEvent Parsed(string channel, int id, string data)
    {
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C-1", Source = channel, SourceType = "evtx" };
        var made = typeof(EvtxParser).GetMethod("ToEvent", BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, [item, new Record(channel, id, data)])!;
        return (TimelineEvent)made.GetType().GetField("Item1")!.GetValue(made)!;
    }

    [Fact]
    public void The_timeline_row_of_the_log_reads_as_a_sentence_and_keeps_every_field()
    {
        var row = Parsed(NtfsVolumeLog.Channel, 4, MountXml);
        Assert.Equal("Microsoft-Windows-Ntfs 4: Volum NTFS montat: volumul E: (eticheta „DATE”), pe discul „Kingston DataTraveler 3.0”, seria DEMO0001, legătura USB", row.Summary);
        Assert.StartsWith("Kingston", row.Fields["VendorId"]);
        Assert.Equal("7", row.Fields["BusType"]);
        Assert.Contains("VolumeId=E:", Parsed(NtfsVolumeLog.Channel, 98, MountXml).Summary);          // an event that has no meaning here stays as before
        Assert.Contains("VolumeId=E:", Parsed("System", 4, MountXml).Summary);
    }

    [Fact]
    public void The_explanations_of_the_event_and_of_the_row_say_the_same()
    {
        var row = Parsed(NtfsVolumeLog.Channel, 4, MountXml);
        var ofRow = new List<string>();
        ItemMeaning.Explain(row, ofRow);
        Assert.Contains(Meaning(row), ofRow);

        var ofEvent = new List<string>();
        EventMeaning.Explain(4, NtfsVolumeLog.Provider, row.Fields, ofEvent);
        Assert.Contains(Meaning(row), ofEvent);

        var told = ForensicEventKnowledgeService.GetAssessment(new ParsedEvent { EventId = 4, ProviderName = NtfsVolumeLog.Provider, MachineName = "LAB-PC", TimeCreated = W11.T0, Level = "Information", XmlData = $"<EventData>{MountXml}</EventData>" });
        Assert.Equal("Volum NTFS montat", told.TitleRo);
        Assert.Contains(Meaning(row), told.ThreatScenarioRo);
        Assert.Equal("Informativ", told.SeverityRo);
    }

    [Fact]
    public void Every_event_that_the_rules_read_has_a_meaning() =>
        Assert.All(new[] { 4, 142, 300, 303, 305, 507, 207 }, id => Assert.True(EventMeaning.HasMeaning(id), $"{id}"));

    [Fact]
    public void The_log_is_described_beside_the_other_sources_with_what_it_cannot_show()
    {
        foreach (var id in new[] { NtfsVolumeLog.Mounted, NtfsVolumeLog.FreeSpace, NtfsVolumeLog.DismountBegun, NtfsVolumeLog.Dismounted, NtfsVolumeLog.MountFailed })
            Assert.Contains(ParserCapabilities.For("EvtxParser")!.ChannelFor(NtfsVolumeLog.Channel, id)!.CannotProve, t => t.Contains("FAT32 și exFAT", StringComparison.Ordinal));
    }
}
