using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.Tests.Synthetic;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The screens a station knew: the identity a screen gives (EDID) and the keys Windows keeps for it in the SYSTEM hive, both synthetic.</summary>
public sealed class ScreensParserTests : IDisposable
{
    private const string Display = @"ControlSet001\Enum\DISPLAY", Times = @"\Properties\{83da6326-97a6-4088-9453-a1923f573b29}\";
    private static readonly DateTime T0 = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
    private readonly string _dir = Directory.CreateTempSubdirectory("ecrane_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    // ---- the identity ----

    private static byte[] Edid(string maker = "DEL", int product = 0x41A4, uint serial = 0, int year = 2019, params (byte Tag, byte[] Text)[] texts)
    {
        var b = new byte[ScreenIdentity.BlockBytes];
        new byte[] { 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0 }.CopyTo(b, 0);
        BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(8), (ushort)((maker[0] - '@') << 10 | (maker[1] - '@') << 5 | (maker[2] - '@')));
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(10), (ushort)product);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), serial);
        b[16] = 10; b[17] = (byte)(year - 1990); b[18] = 1; b[19] = 4;
        b[54] = 0x02; b[55] = 0x3A;                                    // the first descriptor is a timing
        for (int i = 0; i < texts.Length; i++)
        {
            int at = 72 + 18 * i;
            b[at + 3] = texts[i].Tag;
            b.AsSpan(at + 5, 13).Fill(0x20);
            texts[i].Text.AsSpan(0, Math.Min(13, texts[i].Text.Length)).CopyTo(b.AsSpan(at + 5));
        }
        return Sum(b);
    }

    private static byte[] Sum(byte[] b) { b[127] = 0; b[127] = (byte)(256 - b.Take(127).Sum(x => x) % 256); return b; }
    private static byte[] T(string s) => Encoding.Latin1.GetBytes(s);
    private static ScreenIdentity? Id(byte[] b) => ScreenIdentity.Read(b, 2026);

    [Fact]
    public void A_screen_says_its_maker_product_serial_name_and_year()
    {
        var s = Id(Edid(serial: 77, texts: [(0xFC, T("DELL U2419H\n")), (0xFF, T("DEMO0001\n")), (0xFE, T("panou\n"))]))!;
        Assert.Equal(("DEL", "41A4", 77u, "DEMO0001", "DELL U2419H", "panou", 2019, true), (s.Maker, s.ProductCode, s.SerialNumber, s.SerialText, s.Name, s.OtherText, s.Year!.Value, s.ChecksumValid));
        Assert.Equal("DEMO0001", s.Serial);                                             // the text before the number
        Assert.Equal("4711", Id(Edid(serial: 4711))!.Serial);
        // a name of thirteen characters has no line feed, and a longer one goes on in the next descriptor
        Assert.Equal("ABCDEFGHIJKLM NOP", Id(Edid(texts: [(0xFC, T("ABCDEFGHIJKLM")), (0xFC, T("NOP\n"))]))!.Name);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(127, false)]
    [InlineData(128, true)]
    [InlineData(129, true)]
    [InlineData(65536, true)]
    public void Any_length_is_read_without_an_error_and_less_than_a_block_gives_nothing(int length, bool read)
    {
        var b = new byte[length];
        Edid(texts: (0xFC, T("Ecran\n"))).AsSpan(0, Math.Min(length, 128)).CopyTo(b);
        b.AsSpan(Math.Min(length, 128)).Fill(0xFF);                                     // extension blocks, never read
        Assert.Equal(read, Id(b) is not null);
        if (read) Assert.Equal(("Ecran", true), (Id(b)!.Name, Id(b)!.ChecksumValid));
    }

    [Fact]
    public void Another_header_gives_nothing_and_a_wrong_checksum_is_told()
    {
        var other = Edid(); other[0] = 1;
        Assert.Null(Id(Sum(other)));
        Assert.Null(Id(new byte[128]));
        var wrong = Edid(texts: (0xFC, T("Ecran\n"))); wrong[127]++;
        Assert.Equal(("Ecran", false), (Id(wrong)!.Name, Id(wrong)!.ChecksumValid));
    }

    [Fact]
    public void Letters_years_and_serials_that_cannot_be_real_are_left_out()
    {
        Assert.Equal("", Id(Edid(maker: "D@L"))!.Maker);
        Assert.Null(Id(Edid(year: 1990))!.Year);                                       // 0 = not given
        Assert.Null(Id(Edid(year: 1990 + 255))!.Year);
        Assert.Equal(2027, Id(Edid(year: 2027))!.Year);
        var model = Edid(); model[16] = 0xFF;                                          // the year of the model, not the one it was made in
        Assert.Equal((2019, true, false), (Id(Sum(model))!.Year!.Value, Id(Sum(model))!.YearOfModel, Id(Edid())!.YearOfModel));
        foreach (var n in new uint[] { 0, 0x01010101, uint.MaxValue }) Assert.Equal("", Id(Edid(serial: n))!.Serial);
        foreach (var t in new[] { "0000000000000", "16843009\n", "01010101\n", "\n" }) Assert.Equal("", Id(Edid(texts: (0xFF, T(t))))!.Serial);
        Assert.Equal("4711", Id(Edid(serial: 4711, texts: (0xFF, T("000000\n"))))!.Serial);
    }

    /// <summary>What many makers leave in the place of the serial tells no screen from another (R30-9).</summary>
    [Theory]
    [InlineData("N/A")]
    [InlineData("n.a.")]
    [InlineData("None")]
    [InlineData("Serial")]
    [InlineData("SERIAL NUMBER")]
    [InlineData("S/N")]
    [InlineData("Unknown")]
    [InlineData("000000" + "0000000")]
    [InlineData("XXXXXXXX")]
    [InlineData("1234567" + "890123")]
    [InlineData("0123456789")]
    [InlineData("12345678")]
    public void A_serial_that_the_maker_left_unwritten_is_not_told_as_one(string text)
    {
        var s = Id(Edid(texts: [(0xFC, T("Ecran\n")), (0xFF, T(text.Length < 13 ? text + "\n" : text))]))!;
        Assert.Equal(("", text), (s.Serial, s.SerialText));
        Assert.Equal("4711", Id(Edid(serial: 4711, texts: (0xFF, T(text.Length < 13 ? text + "\n" : text))))!.Serial);
        var row = Assert.Single(Parse(k => Screen(k, "DEL41A4", "a", Edid(texts: [(0xFC, T("DELL U2419H\n")), (0xFF, T(text.Length < 13 ? text + "\n" : text))]), ("0066", Ft(T0)))).Rows);
        Assert.Equal(("", text), (row.Fields["Serial"], row.Fields["SerialText"]));     // the text as written stays in the row
        Assert.Contains($"fără o serie reală (producătorul a scris „{text}”)", row.Summary);
        Assert.DoesNotContain("seria „", row.Summary);
    }

    [Theory]
    [InlineData("DEMO0001")]
    [InlineData("123456A")]
    [InlineData("1234")]
    [InlineData("SN12345678")]
    public void An_ordinary_serial_stays_one(string text) => Assert.Equal(text, Id(Edid(texts: (0xFF, T(text + "\n"))))!.Serial);

    [Fact]
    public void A_number_that_the_maker_left_as_an_example_is_not_a_serial()
    {
        foreach (var n in new uint[] { 12_345_678, 123_456_789, 1_234_567_890 }) Assert.Equal("", Id(Edid(serial: n))!.Serial);
    }

    [Fact]
    public void Hidden_and_control_characters_do_not_reach_a_text()
    {
        var s = Id(Edid(texts: [(0xFC, [0x1B, (byte)'[', (byte)'3', (byte)'1', (byte)'m', (byte)'X', 0x85, 0x9B, 0xAD, (byte)'Y', 0x0D, 0x07, 0x7F]), (0xFF, T("AB\0ascuns"))]))!;
        Assert.DoesNotContain(s.Name, c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
        Assert.Equal("AB", s.SerialText);
    }

    // ---- the registry ----

    private static byte[] Ft(DateTime t) => BitConverter.GetBytes(t.ToFileTimeUtc());

    private (List<TimelineEvent> Rows, ParseResult Result) Parse(Action<RegfBuilder.Key> fill, Action<byte[]>? spoil = null)
    {
        var root = new RegfBuilder.Key("ROOT", T0);
        root.Sub("Select").Value("Current", RegfBuilder.Dword, 1);
        fill(root);
        var bytes = RegfBuilder.Build(root, "SYSTEM");
        spoil?.Invoke(bytes);
        var file = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".hiv");
        File.WriteAllBytes(file, bytes);
        var item = new EvidenceItem { EvidenceId = "EV-S", CaseId = "C", Source = "Registry", SourceType = "system_hive", StoredPath = file, OriginalPath = @"C:\Windows\System32\config\SYSTEM" };
        var sink = new ListSink();
        using (CaseClock.Use(TimeZoneInfo.Utc))
        {
            var r = new ScreensParser().Parse(item, file, sink, default);
            return (sink.Events.Where(e => e.Source == ScreensParser.EventSource).ToList(), r);
        }
    }

    private static RegfBuilder.Key Screen(RegfBuilder.Key root, string id, string instance, byte[]? edid, params (string Id, byte[] Time)[] times)
    {
        var k = root.Sub($@"{Display}\{id}\{instance}");
        if (edid is not null) k.Sub("Device Parameters").Value("EDID", RegfBuilder.Binary, edid);
        foreach (var (time, data) in times) root.Sub($@"{Display}\{id}\{instance}{Times}{time}").Value("", RegfBuilder.Binary, data);
        return k;
    }

    [Fact]
    public void Each_screen_has_one_row_with_who_it_is_and_when_it_was_attached()
    {
        var (rows, r) = Parse(k =>
        {
            Screen(k, "DEL41A4", "5&1a2b3c4d&0&UID256", Edid(texts: [(0xFC, T("DELL U2419H\n")), (0xFF, T("DEMO0001\n"))]),
                ("0064", Ft(T0.AddDays(3))), ("0065", Ft(T0)), ("0066", Ft(T0.AddDays(9))), ("0067", Ft(T0.AddDays(9).AddHours(2))));
            Screen(k, "LGD05E5", "4&5e6f7a8b&0&UID8388688", Edid("LGD", 0x05E5, texts: (0xFE, T("LP140WF7\n"))), ("0065", Ft(T0)))
                .Value("ContainerID", RegfBuilder.String, "{00000000-0000-0000-FFFF-FFFFFFFFFFFF}");
        });
        Assert.Equal(2, rows.Count);
        var desk = rows.Single(e => e.Fields["MonitorId"] == "DEL41A4");
        Assert.Equal("Ecranul „DELL U2419H” (producător DEL, cod de produs 41A4, seria „DEMO0001”, fabricat în 2019), notat de Windows: ultima conectare 2026-11-29 08:00 UTC; prima instalare 2026-11-20 08:00 UTC; "
            + "ultima deconectare 2026-11-29 10:00 UTC. Nu arată ce s-a văzut pe ecran și nici cine l-a legat.", desk.Summary);
        Assert.Equal((new DateTimeOffset(T0.AddDays(9)), ScreensParser.ArrivalTime, @"DISPLAY\DEL41A4\5&1a2b3c4d&0&UID256"), (desk.Time.Utc!.Value, desk.TimeSemantics, desk.Fields["InstanceId"]));
        Assert.Equal($@"SYSTEM\{Display}\DEL41A4\5&1a2b3c4d&0&UID256", desk.Locator);
        var own = rows.Single(e => e.Fields["MonitorId"] == "LGD05E5");
        Assert.Contains("Windows îl ține ca parte a calculatorului, cum este de obicei ecranul încorporat al unui laptop.", own.Summary);
        Assert.Equal((ScreensParser.FirstInstallTime, "true", ""), (own.TimeSemantics, own.Fields["BuiltIn"], own.Fields["Serial"]));
        Assert.DoesNotContain("parte a calculatorului", desk.Summary);                  // no container: nothing is claimed
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == ScreensParser.EventSource);
        Assert.All(rows, e => Assert.NotEqual(TimeSources.Ro(e.TimeSemantics), e.TimeSemantics));
    }

    [Fact]
    public void A_screen_without_an_identity_or_without_times_says_so()
    {
        var (rows, r) = Parse(k =>
        {
            Screen(k, "SAM0F99", "5&1&0&UID1", null, ("0064", Ft(T0.AddDays(1))));
            Screen(k, ScreensParser.NoName, "5&1&0&UID2", null);
            Screen(k, "ACR0001", "5&1&0&UID3", new byte[40]);
            var bad = Edid(serial: 4711); bad[127]++;
            Screen(k, "DEL41A4", "5&1&0&UID4", bad, ("0066", Ft(T0)));
            k.Sub($@"{Display}\GOL0000");                                              // a kind of screen without any screen
        });
        string Of(string id) => rows.Single(e => e.Fields["MonitorId"] == id).Summary;
        Assert.Equal(4, rows.Count);
        Assert.StartsWith("Ecranul „SAM0F99” (fără date de identificare în registru), notat de Windows: ultima instalare 2026-11-21 08:00 UTC.", Of("SAM0F99"));
        Assert.StartsWith("Un ecran care nu își spune numele (Default_Monitor; poate fi și o ieșire video fără niciun ecran), notat de Windows fără ora conectării; ora rândului este cea la care a fost scrisă ultima dată cheia lui", Of(ScreensParser.NoName));
        Assert.StartsWith("Ecranul „ACR0001” (datele lui de identificare nu au forma cunoscută)", Of("ACR0001"));
        Assert.Contains("seria „4711”", Of("DEL41A4"));
        Assert.Contains("Suma de control a datelor ecranului este greșită, deci numele și seria pot fi greșite.", Of("DEL41A4"));
        Assert.Equal(ScreensParser.KeyTime, rows.Single(e => e.Fields["MonitorId"] == ScreensParser.NoName).TimeSemantics);
        Assert.Contains("1 ecran are date de identificare (EDID) care nu au forma cunoscută și nu au fost citite", Assert.Single(r.Gaps, g => g.Artifact == ScreensParser.EventSource).Reason);
    }

    [Fact]
    public void A_time_that_cannot_be_real_is_said_and_never_used()
    {
        var (rows, r) = Parse(k =>
        {
            Screen(k, "AAA0001", "a", Edid(), ("0066", BitConverter.GetBytes(-5L)), ("0065", Ft(T0)));
            Screen(k, "AAA0002", "a", Edid(), ("0066", BitConverter.GetBytes(long.MaxValue)));
            Screen(k, "AAA0003", "a", Edid(), ("0066", Ft(DateTime.UtcNow.AddYears(5))));
            Screen(k, "AAA0004", "a", Edid(), ("0066", Ft(new DateTime(2001, 1, 1, 0, 0, 0, DateTimeKind.Utc))));
            Screen(k, "AAA0005", "a", Edid(), ("0066", BitConverter.GetBytes(0L)), ("0065", [1, 2, 3]));   // not given
        });
        Assert.Equal(5, rows.Count);
        Assert.All(rows, e => Assert.NotEqual(ScreensParser.ArrivalTime, e.TimeSemantics));
        Assert.Equal((new DateTimeOffset(T0), ScreensParser.FirstInstallTime), (rows[0].Time.Utc!.Value, rows[0].TimeSemantics));
        Assert.Equal(4, rows.Count(e => e.Summary.Contains("O oră scrisă în registru nu poate fi reală și nu este folosită.")));
        Assert.StartsWith("4 ecrane au în registru o oră care nu poate fi reală", Assert.Single(r.Gaps, g => g.Artifact == ScreensParser.EventSource).Reason);
    }

    [Fact]
    public void Ten_thousand_screens_are_cut_at_the_limit_which_is_said()
    {
        var edid = Edid(texts: (0xFC, T("Ecran\n")));
        var watch = new Stopwatch();
        var (rows, r) = Parse(k =>
        {
            var model = k.Sub($@"{Display}\AAA0001");
            for (int i = 0; i < 10_000; i++)
            {
                var one = new RegfBuilder.Key($"5&{i:x}&0&UID1", T0);
                one.Sub("Device Parameters").Value("EDID", RegfBuilder.Binary, edid);
                model.Children.Add(one);
            }
            watch.Start();
        });
        watch.Stop();
        Assert.Equal(ScreensParser.MaxScreens, rows.Count);
        Assert.StartsWith("peste 1.000 de ecrane în registru; restul nu au fost citite", Assert.Single(r.Gaps, g => g.Artifact == ScreensParser.EventSource).Reason);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), watch.Elapsed.ToString());
    }

    [Fact]
    public void Damaged_keys_are_counted_and_the_other_screens_stay()
    {
        var (rows, r) = Parse(k =>
        {
            Screen(k, "AAA0001", "bun", Edid(), ("0066", Ft(T0)));
            Screen(k, "AAA0002", "stricat", Edid(), ("0066", Ft(T0)));
        }, bytes =>
        {
            int at = bytes.AsSpan().IndexOf("stricat"u8);                              // the name follows 76 bytes after the mark of its key
            Assert.Equal("nk"u8.ToArray(), bytes[(at - 76)..(at - 74)]);
            bytes[at - 76] = (byte)'x';
        });
        Assert.Equal("AAA0001", Assert.Single(rows).Fields["MonitorId"]);
        Assert.True(r.MalformedRecords > 0);
        Assert.Contains("1 cheie despre ecrane nu a putut fi citită (date corupte)", Assert.Single(r.Gaps, g => g.Artifact == ScreensParser.EventSource).Reason);
    }

    [Fact]
    public void A_station_without_the_key_of_screens_says_it_and_a_part_of_a_hive_does_not()
    {
        var (none, r) = Parse(k => k.Sub(@"ControlSet001\Enum\ROOT\SYSTEM"));
        Assert.Empty(none);
        Assert.Contains("lipsește, deși Windows o ține pe orice calculator (poate a fost ștearsă)", Assert.Single(r.Gaps, g => g.Artifact == ScreensParser.EventSource).Reason);
        Assert.DoesNotContain(Parse(k => k.Sub(@"ControlSet001\Services")).Result.Gaps, g => g.Artifact == ScreensParser.EventSource);
    }

    [Theory]
    [InlineData("DEMO0001\n", 0u, "DEMO0001")]
    [InlineData("DEMO 0001\n", 0u, "DEMO 0001")]
    [InlineData("\n", 47110815u, "47110815")]
    [InlineData("\n", 4711u, "4711")]
    public void The_masked_report_does_not_carry_the_serial_of_a_screen(string text, uint number, string serial)
    {
        var row = Assert.Single(Parse(k => Screen(k, "DEL41A4", "a", Edid(text.Length > 9 ? "D@L" : "DEL", serial: number, texts: [(0xFC, T("DELL U2419H\n")), (0xFF, T(text))]), ("0066", Ft(T0)))).Rows);
        Assert.Contains($"seria „{serial}”", row.Summary);
        // a case opened again has only the sentence, not the fields
        foreach (var known in new[] { new TimelineEvent { Time = row.Time, Source = row.Source, EvidenceId = row.EvidenceId, Summary = row.Summary }, row })
        {
            var masked = PiiMasker.FromTimeline([known]).Mask(row.Summary);
            Assert.DoesNotContain(serial, masked);
            Assert.Contains("DELL U2419H", masked);
        }
    }
}
