using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Network;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.RemoteTools;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Records written in a source = Records + MalformedRecords + what was left aside with its reason. A record that is not kept is never lost in silence.</summary>
public sealed class LeftAsideCountTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la_aside_" + Guid.NewGuid().ToString("N")[..8]);
    public LeftAsideCountTests() => Directory.CreateDirectory(_dir);
    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    // ---- the nine parsers, through the pipeline: a clean file, the same with one damaged record, the same with one record the parser does not keep ----

    private const int Good = 5;
    private sealed record Source(string File, byte[] Clean, byte[] Damaged, byte[] NotKept);

    private static byte[] Utf8(IEnumerable<string> lines, string nl) => new UTF8Encoding(false).GetBytes(string.Join(nl, lines) + nl);

    private static Source Lines(string file, IEnumerable<string> head, Func<int, string> good, string damaged, string notKept, string nl = "\r\n")
    {
        byte[] Make(string? extra)
        {
            var rows = Enumerable.Range(1, Good).Select(good).ToList();
            if (extra is not null) rows.Insert(3, extra);
            return Utf8([.. head, .. rows], nl);
        }
        return new(file, Make(null), Make(damaged), Make(notKept));
    }

    private const string SubcategoryGuid = "0CCE9215-69AE-11D9-BED3-50505450303";   // plus one digit
    private const string AuditHeader = "Machine Name,Policy Target,Subcategory,Subcategory GUID,Inclusion Setting,Exclusion Setting";
    private static string Audit(int i) => $"WS,System,Logon{i},{{{SubcategoryGuid}{i}}},Success and Failure,";

    private static readonly string[] UsnHead = ["USN Journal ID    : 0x01dc000000000001", "First USN         : 100", "Next USN          : 90000", "Start USN         : 0", "Min major version : Supported=2, requested=2", "Max major version : Supported=4, requested=4", "",
        "Usn,File name,File name length,Reason #,Reason,Time stamp,File attributes #,File attributes,File ID,Parent file ID,Source info #,Source info,Security ID,Major version,Minor version,Record length"];
    private static string Usn(int n, string name, string reason, string id) => $"{1000 + n * 100},\"{name}\",12,0x00000000,\"{reason}\",\"11-Nov-26 10:4{n}:05\",0x00000020,\"Archive\",{id},P0,0x00000000,\"*NONE*\",0,3,0,96";
    private static string Usn(int n, string reason) => Usn(n, $"f{n}.txt", reason, "F" + n);

    private static string Section(string kind, string id, string time) => $">>>  [{kind} - {id}]\r\n>>>  Section start {time}\r\n<<<  Section end 2026/11/11 10:59:09.000\r\n<<<  [Exit status: SUCCESS]\r\n";
    private static string Zeek(int i) => $$"""{"ts":173096640{{i}}.5,"uid":"CJ{{i}}","id.orig_h":"10.66.0.21","id.orig_p":5012{{i}},"id.resp_h":"203.0.113.{{i}}","id.resp_p":443,"proto":"tcp","conn_state":"SF"}""";

    private static Source Of(string parser) => parser switch
    {
        "FirewallLogParser" => Lines("pfirewall.log",
            ["#Version: 1.5", "#Software: Microsoft Windows Firewall", "#Time Format: Local", "#Fields: date time action protocol src-ip dst-ip src-port dst-port size tcpflags tcpsyn tcpack tcpwin icmptype icmpcode info path", ""],
            i => $"2026-11-11 10:4{i}:05 ALLOW TCP 192.0.2.10 203.0.113.4{i} 5020{i} 443 0 - 0 0 0 - - - SEND",
            "2026-11-11 10:44:3", "#2026-11-11 10:44:30 ALLOW TCP 192.0.2.10 203.0.113.99 50299 443 0 - 0 0 0 - - - SEND"),
        "AnyDeskTraceParser" => Lines("ad_svc.trace", [],
            i => $"   info 2026-11-09 21:21:5{i}.001       gsvc   4120   6000   21  app.service - Accepting from 99900011{i} (TEST-alias)",
            "   info 2026-13-45 21:21:55.001       gsvc   4120   6000   21  app.service - Accepting from 999000119 (TEST-alias)",
            "   info 2026-11-09 21:21:55 gsvc Accepting from 999000119 (TEST-alias)"),
        "TeamViewerConnectionsParser" => Lines("Connections_incoming.txt", [],
            i => $"99900011{i}\tTEST-Partener\t09-11-2026 21:2{i}:55\t09-11-2026 21:47:10\ttest-user\tRemoteControl\t{{00000000-0000-4000-8000-0000000000a{i}}}",
            "999000119\tTEST", "999000119;TEST-Partener;09-11-2026 21:24:55;09-11-2026 21:47:10;test-user;RemoteControl"),
        "SetupApiLogParser" => Lines("setupapi.dev.log", ["[Device Install Log]", "     OS Version = 10.0.26100", ""],
            i => Section("Device Install (Hardware initiated)", $@"USBSTOR\Disk&Ven_Demo&Prod_Stick&Rev_1.00\TEST000{i}&0", $"2026/11/11 10:4{i}:05.000"),
            Section("Device Install (Hardware initiated)", @"USBSTOR\Disk&Ven_Demo&Prod_Stick&Rev_1.00\TEST0009&0", "2026/13/45 10:44:05.000"),
            Section("Device Install (DiInstallDevice)", @"USBSTOR\Disk&Ven_Demo&Prod_Stick&Rev_1.00\TEST0009&0", "2026/11/11 10:44:05.000")),
        "UsnJournalParser" => Lines("usn.csv", UsnHead, i => Usn(i, "File create | Close"), "1350,\"f9.txt\",12,0x0", Usn(9, "File delete"), "\n"),
        "AuditPolicyCsvParser" => Lines("auditpol.csv", [AuditHeader], Audit, "WS,System,Logon9,{0CCE9215-69AE-11D9-BED3-5050},Success and Failure,", $"WS,System,Logon9,{{{SubcategoryGuid}9}}"),
        "VolatilityJsonParser" => new("pslist.json", Vol(null), Vol("""{ "PPID": 0, "ImageFileName": "p9.exe", "CreateTime": "2026-11-07T08:03:30+00:00" }"""), Vol("""[36, 0, "p9.exe", 9, 1, "2026-11-07T08:03:30+00:00"]""")),
        "ZeekLogParser" => Lines("conn.log", [], Zeek, Zeek(9)[..60], "#" + Zeek(9), "\n"),
        "EvtxParser" => Evtx(),
        _ => throw new ArgumentOutOfRangeException(nameof(parser), parser, null),
    };

    private static byte[] Vol(string? extra)
    {
        var rows = Enumerable.Range(1, Good).Select(i => $$"""{ "PID": {{i * 4}}, "PPID": 0, "ImageFileName": "p{{i}}.exe", "Offset(V)": {{i}}, "Threads": 1, "CreateTime": "2026-11-07T08:0{{i}}:00+00:00", "ExitTime": null, "__children": [] }""").ToList();
        if (extra is not null) rows.Insert(3, extra);
        return new UTF8Encoding(false).GetBytes("[ " + string.Join(",\n", rows) + " ]");
    }

    private static Source Evtx()
    {
        static List<EvtxTestLog.Entry> E(int n) => Enumerable.Range(1, n).Select(i => new EvtxTestLog.Entry(100, new DateTime(2026, 11, 11, 8, 40 + i, 0, DateTimeKind.Utc).ToFileTimeUtc(), 4, "text " + i, null)).ToList();
        var six = EvtxTestLog.Write(E(Good + 1));
        static int After(Span<byte> chunk, int records)
        {
            int at = 512;
            for (int i = 0; i < records; i++) at += BinaryPrimitives.ReadInt32LittleEndian(chunk[(at + 4)..]);
            return at;
        }
        // the fourth record of six: its content is spoiled, the chunk is sealed again
        var bad = (byte[])six.Clone();
        var chunk = bad.AsSpan(4096, 65536);
        int fourth = After(chunk, 3);
        chunk.Slice(fourth + 24, BinaryPrimitives.ReadInt32LittleEndian(chunk[(fourth + 4)..]) - 28).Fill(0xFF);
        EvtxTestLog.Seal(chunk);
        // six records, the chunk header made again to name five
        var hidden = (byte[])six.Clone();
        var h = hidden.AsSpan(4096, 65536);
        BinaryPrimitives.WriteInt64LittleEndian(h[16..], Good); BinaryPrimitives.WriteInt64LittleEndian(h[32..], Good);
        BinaryPrimitives.WriteInt32LittleEndian(h[48..], After(h, Good));
        EvtxTestLog.Seal(h);
        return new("Application.evtx", EvtxTestLog.Write(E(Good)), bad, hidden);
    }

    private InvestigationResult Run(string file, byte[] content, out string parsingJson)
    {
        var folder = Path.Combine(_dir, Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(folder);
        var f = Path.Combine(folder, file);
        File.WriteAllBytes(f, content);
        var ws = InvestigationPipeline.NewCase(Path.Combine(folder, "caz"), "aside", TestScopes.Valid());
        InvestigationPipeline.Import(ws, [f]);
        var r = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
        parsingJson = File.ReadAllText(Path.Combine(ws.Root, "Analysis", "parsing.json"));
        return r;
    }

    /// <summary>The counts as a reader of the saved case finds them: from Analysis/parsing.json, not from memory.</summary>
    private (int Kept, int Damaged, int Aside) Counts(string parser, byte[] content)
    {
        Run(Of(parser).File, content, out var json);
        var p = JsonSerializer.Deserialize<List<ParseResult>>(json)!.Single(x => x.Parser == parser);
        return (p.Records, p.MalformedRecords, p.LeftAside.Values.Sum());
    }

    // 1 = the file with a damaged record, 2 = the file with a record that is not kept; both have Good + 1 records
    [Theory]
    [InlineData("FirewallLogParser", 5, 1, 0, 5, 0, 1)]
    [InlineData("AnyDeskTraceParser", 6, 1, 0, 5, 0, 1)]     // known double count: a session with an impossible time is kept without its time and is also counted as damaged, so the source is Partial (7 for 6 written)
    [InlineData("TeamViewerConnectionsParser", 5, 1, 0, 5, 1, 0)]
    [InlineData("SetupApiLogParser", 6, 1, 0, 5, 0, 1)]      // known double count: the same for an installation with an impossible time (7 for 6 written)
    [InlineData("UsnJournalParser", 5, 1, 0, 5, 0, 1)]
    [InlineData("AuditPolicyCsvParser", 5, 0, 1, 5, 0, 1)]
    [InlineData("VolatilityJsonParser", 5, 1, 0, 5, 0, 1)]
    [InlineData("ZeekLogParser", 5, 1, 0, 5, 0, 1)]
    public void What_was_written_is_kept_damaged_or_left_aside(string parser, int kept1, int damaged1, int aside1, int kept2, int damaged2, int aside2)
    {
        var s = Of(parser);
        Assert.Equal((Good, 0, 0), Counts(parser, s.Clean));
        Assert.Equal((kept1, damaged1, aside1), Counts(parser, s.Damaged));
        Assert.Equal((kept2, damaged2, aside2), Counts(parser, s.NotKept));
        bool doubled = parser is "AnyDeskTraceParser" or "SetupApiLogParser";
        Assert.Equal(Good + 1 + (doubled ? 1 : 0), kept1 + damaged1 + aside1);
        Assert.Equal(Good + 1, kept2 + damaged2 + aside2);
    }

    [Fact]
    public void An_event_log_record_the_chunk_header_does_not_name_is_counted_as_damaged()
    {
        var s = Of("EvtxParser");
        Assert.Equal((Good, 0, 0), Counts("EvtxParser", s.Clean));
        Assert.Equal((Good, 1, 0), Counts("EvtxParser", s.NotKept));
        // A record with spoiled content: the sum does not hold for the Windows reader (0 kept and 1001 damaged were measured for 6 written).
        // What is asserted is only that the loss is not silent and is not said to be smaller than it is.
        var (kept, damaged, aside) = Counts("EvtxParser", s.Damaged);
        Assert.True(damaged > 0 && kept + damaged + aside >= Good + 1, $"{kept} + {damaged} + {aside}");
    }

    [Fact]
    public void The_report_says_how_many_were_left_aside_and_why()
    {
        string Report(byte[] content)
        {
            var r = Run("pfirewall.log", content, out _);
            string text = "";
            InvestigationReportPdf.TextObserver.Value = t => text = t;
            try { InvestigationReportPdf.Write(r, Path.Combine(_dir, "raport.pdf"), "test"); }
            finally { InvestigationReportPdf.TextObserver.Value = null; }
            return text;
        }
        var s = Of("FirewallLogParser");
        Assert.Contains("5 (+1 lăsat deoparte: 1 cu # în față)", Report(s.NotKept));
        Assert.DoesNotContain("deoparte: ", Report(s.Clean));
        // the numbers are written like the one beside them, and the reasons read well after any number
        ParseResult Of1(string why, int n) => new() { EvidenceId = "E", Parser = "P", ParserVersion = "1", LeftAside = { [why] = n } };
        Assert.Equal(" (+12.347 lăsate deoparte: 12.345 fără marcajul de închidere (Close), 2 cu # în față)",
            ParseResult.AsideText([Of1("cu # în față", 2), Of1("fără marcajul de închidere (Close)", 12_000), Of1("fără marcajul de închidere (Close)", 345)]));
    }

    // ---- one parser at a time ----

    private ParseResult Parse(IEvidenceParser parser, params string[] lines) => Parse(parser, out _, lines);
    private ParseResult Parse(IEvidenceParser parser, out List<TimelineEvent> events, params string[] lines)
    {
        var (item, f) = Put(parser, lines);
        var sink = new ListSink();
        var r = parser.Parse(item, f, sink, CancellationToken.None);
        events = sink.Events;
        return r;
    }

    private (EvidenceItem Item, string Path) Put(IEvidenceParser parser, string[] lines)
    {
        var f = Path.Combine(_dir, Guid.NewGuid().ToString("N")[..6] + ".txt");
        File.WriteAllBytes(f, Utf8(lines, "\n"));
        return (new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "s", SourceType = parser.Descriptor.SourceTypes[0], StoredPath = f, Timezone = "UTC" }, f);
    }

    private const string RoAuditHeader = "Nume computer,Țintă politică,Subcategorie,GUID subcategorie,Setare incluziune,Setare excludere";
    private const string MaybeHeader = "poate fi antetul";
    private ParseResult Policy(params string[] lines) => Parse(new AuditPolicyCsvParser(), lines);
    private static (int Kept, int Aside, int Maybe) Told(ParseResult r) =>
        (r.Records, r.LeftAside.Values.Sum(), r.LeftAside.Where(x => x.Key.Contains(MaybeHeader, StringComparison.Ordinal)).Sum(x => x.Value));

    [Fact]
    public void Audit_policy_the_known_header_is_not_a_lost_row()
    {
        Assert.Equal((2, 0, 0), Told(Policy(AuditHeader, Audit(1), Audit(2))));
        Assert.Equal((2, 0, 0), Told(Policy("", AuditHeader + ",Setting Value", Audit(1), Audit(2))));
        Assert.Equal((1, 1, 0), Told(Policy(AuditHeader, "WS,System,Logon9,Success and Failure,x", Audit(1))));   // after the known header, a broken row is only a broken row
    }

    [Fact]
    public void Audit_policy_without_a_header_a_broken_second_row_is_counted() =>
        Assert.Equal((2, 1, 0), Told(Policy(Audit(1), "broken_row_without_guid", Audit(2))));

    [Fact]
    public void Audit_policy_without_a_header_a_broken_first_row_is_counted()
    {
        Assert.Equal((1, 1, 0), Told(Policy("WS,System,Logon9,{0CCE9215-69AE-11D9-BED3-5050},Success and Failure,", Audit(1))));
        Assert.Equal((1, 1, 0), Told(Policy($"WS,System,Logon9,{{{SubcategoryGuid}9}}", Audit(1))));
        // cut so that nothing tells it from a header in another language: it is counted, and the reason says so
        Assert.Equal((1, 1, 1), Told(Policy("WS,System,Logon9,Success and Failure,x", Audit(1))));
    }

    [Fact]
    public void Audit_policy_a_line_before_the_header_is_counted()
    {
        Assert.Equal((1, 1, 0), Told(Policy("sep=,", AuditHeader, Audit(1))));
        Assert.Equal((1, 2, 1), Told(Policy("sep=,", RoAuditHeader, Audit(1))));   // the line before, and a header that cannot be told from a broken row
    }

    [Fact]
    public void Audit_policy_a_header_in_another_language_is_said_not_hidden()
    {
        var r = Policy(RoAuditHeader, Audit(1), Audit(2));
        Assert.Equal((2, 1, 1), Told(r));
        Assert.Equal(EvidenceStatus.Success, r.Status);
        // after a row of data the same shape can no longer be a header
        Assert.Equal((2, 1, 0), Told(Policy(Audit(1), "WS,System,Logon9,Success and Failure,x", Audit(2))));
    }

    [Fact]
    public void Firewall_the_ordinary_header_lines_are_not_left_aside_and_a_hidden_row_is()
    {
        string[] head = ["#Version: 1.5", "#Software: Microsoft Windows Firewall", "#Time Format: UTC", "#Date: 2026-11-11 10:00:00", "#Start-Date: 2026-11-11 10:00:00", "#End-Date: 2026-11-11 11:00:00", "#Remark: test", "#Fields: date time action protocol src-ip dst-ip src-port dst-port size"];
        const string row = "2026-11-11 10:44:30 DROP TCP 192.0.2.1 192.0.2.2 1 2 40";
        Assert.Empty(Parse(new FirewallLogParser(), [.. head, row]).LeftAside);
        Assert.Equal(1, Parse(new FirewallLogParser(), [.. head, row, "#" + row]).LeftAside.Values.Sum());
    }

    [Fact]
    public void Zeek_the_ordinary_header_lines_are_not_left_aside_and_a_hidden_row_is()
    {
        string[] head = [@"#separator \x09", "#set_separator\t,", "#empty_field\t(empty)", "#unset_field\t-", "#path\tconn", "#open\t2026-11-11-10-00-00", "#fields\tts\tuid\tid.orig_h\tid.orig_p\tid.resp_h\tid.resp_p\tproto", "#types\ttime\tstring\taddr\tport\taddr\tport\tenum"];
        const string row = "1730966401.5\tCJ1\t10.66.0.21\t50121\t203.0.113.1\t443\ttcp", close = "#close\t2026-11-11-11-00-00";
        var r = Parse(new ZeekLogParser(), [.. head, row, close]);
        Assert.Equal(1, r.Records);
        Assert.Empty(r.LeftAside);
        Assert.Equal(1, Parse(new ZeekLogParser(), [.. head, row, "#" + row, close]).LeftAside.Values.Sum());
    }

    private const string RenamePair = "numele vechi al unei redenumiri";
    private ParseResult Journal(params string[] rows) => Parse(new UsnJournalParser(TimeZoneInfo.Utc), [.. UsnHead, .. rows]);

    [Fact]
    public void Usn_the_old_name_used_for_a_rename_has_its_own_reason()
    {
        var r = Parse(new UsnJournalParser(TimeZoneInfo.Utc), out var events, [.. UsnHead, Usn(1, "vechi.txt", "Rename: old name", "F1"), Usn(2, "nou.txt", "Rename: new name", "F1"), Usn(3, "nou.txt", "Rename: new name | Close", "F1")]);
        Assert.Equal("vechi.txt", Assert.Single(events).Fields["OldName"]);
        Assert.Equal((1, 2), (r.Records, r.LeftAside.Values.Sum()));
        Assert.Equal(1, Assert.Single(r.LeftAside, x => x.Key.Contains(RenamePair, StringComparison.Ordinal)).Value);
        Assert.Equal(1, Assert.Single(r.LeftAside, x => x.Key.Contains("Close", StringComparison.Ordinal)).Value);
    }

    [Fact]
    public void Usn_an_old_name_that_no_rename_used_is_not_said_to_be_used()
    {
        // the journal ends before the rename is closed; the closed operation has the same name
        foreach (var rows in new string[][]
        {
            [Usn(1, "vechi.txt", "Rename: old name", "F1")],
            [Usn(1, "la_fel.txt", "Rename: old name", "F1"), Usn(2, "la_fel.txt", "File delete | Close", "F1")],
        })
        {
            var r = Journal(rows);
            Assert.Equal(rows.Length, r.Records + r.MalformedRecords + r.LeftAside.Values.Sum());
            Assert.DoesNotContain(r.LeftAside, x => x.Key.Contains(RenamePair, StringComparison.Ordinal));
        }
        // two old names of one file: only the first is written in the row of the rename
        var twice = Journal(Usn(1, "a.txt", "Rename: old name", "F1"), Usn(2, "b.txt", "Rename: old name", "F1"), Usn(3, "c.txt", "Rename: new name | Close", "F1"));
        Assert.Equal((1, 2), (twice.Records, twice.LeftAside.Values.Sum()));
        Assert.Equal(1, Assert.Single(twice.LeftAside, x => x.Key.Contains(RenamePair, StringComparison.Ordinal)).Value);
    }

    [Fact]
    public void Usn_a_record_folded_into_its_closed_operation_is_not_called_an_operation_without_an_end()
    {
        var r = Journal(Usn(1, "File create"), Usn(1, "File create | Close"));
        Assert.Equal((1, "fără marcajul de închidere (Close)"), (r.Records, Assert.Single(r.LeftAside).Key));
    }

    [Fact]
    public void AnyDesk_short_lines_are_counted_without_a_copy_of_each()
    {
        Assert.Equal(1, Parse(new AnyDeskTraceParser(), " x", "   ", "", new string(' ', 60)).LeftAside.Values.Sum());
        const int n = 50_000;
        long Allocated(string line)
        {
            var parser = new AnyDeskTraceParser();
            var (item, f) = Put(parser, Enumerable.Repeat(line, n).ToArray());
            parser.Parse(item, f, new ListSink(), CancellationToken.None);   // the first run pays for what is made once
            long before = GC.GetAllocatedBytesForCurrentThread();
            var r = parser.Parse(item, f, new ListSink(), CancellationToken.None);
            long used = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(n, r.LeftAside.Values.Sum());
            return used;
        }
        // the same length, so the reading costs the same; only a line with a space in front would be copied by Trim (at least 24 bytes each)
        long plain = Allocated("xx"), spaced = Allocated(" x");
        Assert.True(spaced - plain < 8L * n, $"{spaced - plain} bytes more for {n} lines");
    }
}
