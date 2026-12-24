using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The labels of the volumes that Windows saw (EMDMgmt, VolumeInfoCache), read from synthetic SOFTWARE hives.</summary>
public sealed class VolumeLabelsTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
    private const string Usb = "_??_USBSTOR#Disk&Ven_Acme&Prod_Stick&Rev_1.00#DEMO0001&0#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}", Fixed = "_??_SCSI#Disk&Ven_Acme&Prod_SSD#5&1a2b3c4d&0&000000#{53f56307-b6bf-11d0-94f2-00a0c91efb8b}";
    private readonly string _dir = Directory.CreateTempSubdirectory("etichete_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private (List<TimelineEvent> Rows, ParseResult Result) Parse(Action<RegfBuilder.Key> fill, Action<byte[]>? change = null)
    {
        var root = new RegfBuilder.Key("ROOT", T0);
        fill(root);
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N"));
        var bytes = RegfBuilder.Build(root, "SOFTWARE");
        change?.Invoke(bytes);
        File.WriteAllBytes(file, bytes);
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "Registry", SourceType = "software_hive", StoredPath = file, OriginalPath = @"C:\Windows\System32\config\SOFTWARE" };
        var sink = new ListSink();
        var r = new SoftwareHiveParser().Parse(item, file, sink, default);
        return (sink.Events.Where(e => e.Source == VolumeLabels.EventSource).ToList(), r);
    }

    private static void Emd(RegfBuilder.Key root, params string[] names) { foreach (var n in names) root.Sub(VolumeLabels.EmdKey).Children.Add(new RegfBuilder.Key(n, T0.AddDays(1))); }

    [Theory]
    [InlineData(Usb + "ARHIVA_3768285815", "ARHIVA", "E09B7A77", "DEMO0001")]     // the number and its hexadecimal form of a published case
    [InlineData(Usb + "ARHIVA_2026_A_123456", "ARHIVA_2026_A", "0001E240", "DEMO0001")]
    [InlineData(Usb + "_123456", "", "0001E240", "DEMO0001")]
    [InlineData(Fixed + "Windows_1", "Windows", "00000001", "")]
    [InlineData("VAG___Un nume_3768285815", null, "E09B7A77", "")]                 // no interface: where the label begins is not written
    public void The_name_of_the_key_gives_the_label_and_the_serial_that_shortcuts_carry(string name, string? label, string serial, string usb)
    {
        var v = VolumeLabels.Parse(name)!;
        Assert.Equal((label, serial, usb), (v.Label, v.Serial, v.UsbSerial));
    }

    [Theory]
    [InlineData("fara liniuta")]
    [InlineData("")]
    [InlineData("_")]
    [InlineData(Usb + "ARHIVA_12345678901")]
    [InlineData(Usb + "ARHIVA_-5")]
    [InlineData(Usb + "ARHIVA_4294967296")]
    [InlineData(Usb + "ARHIVA_12a4")]
    [InlineData(Usb + "ARHIVA_ 12")]
    public void A_name_without_a_serial_of_32_bits_is_not_read(string name) => Assert.Null(VolumeLabels.Parse(name));

    [Fact]
    public void Each_volume_has_a_row_that_says_what_the_registry_proves()
    {
        var (rows, r) = Parse(k =>
        {
            Emd(k, Usb + "ARHIVA_123456", Fixed + "Windows_77", "WE_Q__Birou_3565214542", "fara liniuta");
            var e = k.Sub(VolumeLabels.CacheKey + @"\E:"); e.Value("VolumeLabel", RegfBuilder.String, "ARHIVA"); e.Value("DriveType", RegfBuilder.Dword, 2);
            var c = k.Sub(VolumeLabels.CacheKey + @"\C:"); c.Value("VolumeLabel", RegfBuilder.String, "Windows"); c.Value("DriveType", RegfBuilder.Dword, 3);
            var f = k.Sub(VolumeLabels.CacheKey + @"\F:"); f.Value("VolumeLabel", RegfBuilder.String, ""); f.Value("DriveType", RegfBuilder.Dword, 2);
            k.Sub(VolumeLabels.CacheKey + @"\altceva").Value("VolumeLabel", RegfBuilder.String, "x");
        });
        const string Same = " Seria este cea pe care o poartă și scurtăturile spre fișierele de pe volum.";
        Assert.Equal(
        [
            "Volum văzut de Windows cu eticheta „ARHIVA”, cu seria 0001E240; este al dispozitivului USB cu seria DEMO0001 (EMDMgmt)." + Same,
            "Volum văzut de Windows cu eticheta „Windows”, cu seria 0000004D; registrul nu spune că este de pe un suport amovibil (EMDMgmt)." + Same,
            "Volum văzut de Windows, cu seria D480DB4E; eticheta nu se poate despărți sigur de numele discului: „WE_Q__Birou”; registrul nu spune că este de pe un suport amovibil (EMDMgmt)." + Same,
            "Windows Search ține minte pentru unitatea C: eticheta „Windows” (disc fix). Seria volumului nu este păstrată aici, deci nu se știe ce suport a fost.",
            "Windows Search ține minte pentru unitatea E: eticheta „ARHIVA” (suport amovibil). Seria volumului nu este păstrată aici, deci nu se știe ce suport a fost.",
        ], rows.Select(e => e.Summary).OrderBy(s => s.StartsWith("Windows")).ThenBy(s => s.Contains("USB cu") ? 0 : s.Contains("„Windows”") ? 1 : 2));
        Assert.All(rows, e => Assert.Equal(("", "", ""), (e.User, e.Path, e.Process)));
        var stick = rows.Single(e => e.Summary.Contains("DEMO0001"));
        Assert.Equal((T0.AddDays(1), "ultima scriere a cheii de registru", "0001E240"), (stick.Time.Utc!.Value.UtcDateTime, TimeSources.Ro(stick.TimeSemantics), stick.Fields["VolumeSerial"]));
        Assert.DoesNotContain(rows, e => e.Provider == "VolumeInfoCache" && e.Fields.ContainsKey("VolumeSerial"));
        Assert.Contains(r.Gaps, g => g.Artifact == VolumeLabels.EventSource && g.Reason == "1 volum din EMDMgmt nu a putut fi citit (date corupte sau nume de altă formă)");
        Assert.Contains(r.Gaps, g => g.Artifact == VolumeLabels.EventSource && g.Reason == "1 volum din VolumeInfoCache nu a putut fi citit (date corupte sau nume de altă formă)");
    }

    [Fact]
    public void Hostile_names_are_cleaned_and_a_hive_without_the_keys_says_nothing()
    {
        var (rows, _) = Parse(k =>
        {
            Emd(k, Usb + "a\u0001\u001b[31m\r\nb_1", Usb + new string('x', 150) + "_2");
            var e = k.Sub(VolumeLabels.CacheKey + @"\e"); e.Value("VolumeLabel", RegfBuilder.String, "x\u202e„fals”\r\nrând" + new string('y', 5000)); e.Value("DriveType", RegfBuilder.String, "2");
        });
        Assert.Equal(3, rows.Count);
        Assert.All(rows, e => { Assert.DoesNotContain(e.Summary + e.Locator, char.IsControl); Assert.DoesNotContain('\u202e', e.Summary); Assert.True(e.Summary.Length < 600); });
        var cache = rows.Single(e => e.Provider == "VolumeInfoCache");
        Assert.Contains("(fel nespus)", cache.Summary);
        Assert.Equal(1, cache.Summary.Count(c => c == '„'));
        var csv = Path.Combine(_dir, "t.csv");
        TimelineCsv.Write(csv, rows);
        Assert.Equal(3, TimelineCsv.Read(csv).Count);
        var (none, r) = Parse(k => k.Sub(@"Microsoft\Windows\CurrentVersion"));
        Assert.Empty(none);
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == VolumeLabels.EventSource);
    }

    [Fact]
    public void A_damaged_volume_is_a_gap_and_more_than_the_limit_is_said()
    {
        var (rows, r) = Parse(k => { Emd(k, Usb + "UNU_1"); k.Sub(VolumeLabels.CacheKey + @"\E:").Value("VolumeLabel", RegfBuilder.String, "ARHIVA"); },
            bytes => { int at = bytes.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes("_??_USBSTOR")); bytes[at - 0x4C] = (byte)'x'; });
        Assert.Equal("VolumeInfoCache", Assert.Single(rows).Provider);
        Assert.Contains(r.Gaps, g => g.Artifact == VolumeLabels.EventSource && g.Reason == "cheia EMDMgmt nu a putut fi citită, cu tot ce este în ea (date corupte)");
        (rows, r) = Parse(k => Emd(k, [.. Enumerable.Range(1, VolumeLabels.MaxVolumes + 1).Select(i => $"{Usb}V_{i}")]));
        Assert.Equal(VolumeLabels.MaxVolumes, rows.Count);
        Assert.Contains(r.Gaps, g => g.Reason == "peste 2.000 de volume în EMDMgmt; restul nu au fost citite");
    }

    /// <summary>
    /// The label is said in the finding about a medium when the row names that device; an equal label says nothing about it, and neither does an equal serial of the volume on another device: a copied
    /// volume keeps it (review R27, 10).
    /// </summary>
    [Fact]
    public void The_finding_about_a_medium_has_its_label_by_the_serial_and_never_by_the_label_alone()
    {
        static TimelineEvent Row(string source, string id, string path, params (string Key, string Value)[] f) => new()
        {
            Time = Timestamp.FromUtc(new DateTime(2026, 9, 19, 16, 0, 0, DateTimeKind.Utc), "", "test"), Source = source, EvidenceId = "EV-V", EventId = id, Path = path, Locator = source, Summary = source,
            Fields = f.ToDictionary(x => x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase),
        };
        List<TimelineEvent> stick =
        [
            Row("EventLog:Microsoft-Windows-Partition/Diagnostic", "1006", "", ("SerialNumber", "STICK0001"), ("BusType", "7"), ("Capacity", "32000000000"), ("Manufacturer", "Acme"), ("Model", "Stick"),
                ("Vbr0", Convert.ToHexString(VolumeSerialLinkTests.ExFat(123456)))),
            Row("USB", "", "", ("Serial", "STICK0001"), ("VidPid", "VID_1234&PID_5678"), ("FriendlyName", "Acme Stick"), ("DriveLetter", "E")),
            Row("JumpList", "", @"E:\docs\plan.xlsx", ("VolumeSerial", "0001E240"), ("DriveType", "REMOVABLE")),
        ];
        string Said(params string[] keys)
        {
            int n = 0;
            var input = new Wp14Input { Scope = new CaseScope { Network = NetworkCategory.AirGappedNetwork, Classification = ClassificationLevel.Unclassified } };
            return Assert.Single(Wp14Rules.Run([.. stick, .. Parse(k => Emd(k, keys)).Rows], () => $"F-{++n:D4}", input), f => f.RuleId == "MEDIA-USAGE").Description;
        }
        var own = Usb.Replace("DEMO0001", "STICK0001");
        Assert.Contains(" Eticheta volumului, din registru (EMDMgmt), după serie: „ARHIVA” (seria volumului 0001E240, EV-1).", Said(own + "ARHIVA_123456", Usb + "ARHIVA_99"));
        Assert.Contains(" Eticheta volumului, din registru (EMDMgmt), după serie: „VECHI” (seria volumului 0000004D, EV-1).", Said(own + "VECHI_77"));
        Assert.DoesNotContain("EMDMgmt", Said(Usb + "ARHIVA_123456"));                                  // the same volume, copied on another device
        Assert.DoesNotContain("EMDMgmt", Said(Usb + "ARHIVA_99", Usb + "_123456"));
    }

    /// <summary>The serial of the volume stands in the name of the key as a decimal number too: the masked place does not give it back.</summary>
    [Fact]
    public void The_masked_rows_give_no_serial_fresh_or_read_back()
    {
        var (rows, _) = Parse(k => Emd(k, Usb.Replace("DEMO0001", "SN77AB1234") + "ARHIVA_3768285815"));
        var csv = Path.Combine(_dir, "timeline.csv");
        TimelineCsv.Write(csv, rows);
        foreach (var timeline in new[] { rows, TimelineCsv.Read(csv) })
        {
            var masker = PiiMasker.FromTimeline(timeline);
            var m = masker.Mask(Assert.Single(timeline));
            Assert.All(new[] { "SN77AB1234", "3768285815", "E09B7A77" }, s => Assert.DoesNotContain(s, m.Summary + m.Locator + string.Join("|", m.Fields.Values), StringComparison.OrdinalIgnoreCase));
            Assert.Equal(m.Locator, masker.Mask(m.Locator));
        }
    }
}
