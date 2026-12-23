using System.Text;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The program lists of the Program Compatibility Assistant (Windows 11 22H2 and later): reading, hostile text, collection and the way to the report. All data is synthetic.</summary>
public sealed class PcaLaunchParserTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("pca_").FullName;
    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the evidence of a case is read-only
        Directory.Delete(_dir, true);
    }

    private static readonly DateTime Now = new(2026, 12, 22, 12, 0, 0, DateTimeKind.Utc);
    private static readonly Encoding Cp1250 = CodePagesEncodingProvider.Instance.GetEncoding(1250)!;

    private (List<TimelineEvent> Rows, ParseResult Result) Parse(byte[] content, string name = PcaLaunchParser.LaunchFileName)
    {
        var path = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".txt");
        File.WriteAllBytes(path, content);
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "PCA", SourceType = PcaLaunchParser.SourceTypeOf(name)!, StoredPath = path, OriginalName = name };
        var sink = new ListSink();
        var r = new PcaLaunchParser(() => Cp1250, () => Now).Parse(item, path, sink, default);
        return (sink.Events.ToList(), r);
    }

    private (List<TimelineEvent> Rows, ParseResult Result) Parse(string content, string name = PcaLaunchParser.LaunchFileName) => Parse(Encoding.ASCII.GetBytes(content), name);

    [Fact]
    public void Each_line_is_a_program_started_from_the_Windows_interface_at_its_time()
    {
        var (rows, r) = Parse("C:\\Program Files\\Unealta\\unealta.exe|2026-11-20 08:15:30.125\nD:\\portabil\\copiere.exe|2026-11-21 19:02:00.000\n");
        Assert.Equal(EvidenceStatus.Success, r.Status);
        Assert.Empty(r.Gaps);
        Assert.Equal(2, rows.Count);
        var e = rows[1];
        Assert.Equal(new DateTimeOffset(2026, 11, 21, 19, 2, 0, TimeSpan.Zero), e.Time.Utc);
        Assert.Equal((@"D:\portabil\copiere.exe", "copiere.exe", "PCA", "line=2"), (e.Path, e.Process, e.Source, e.Locator));
        Assert.Equal(@"D:\portabil\copiere.exe|2026-11-21 19:02:00.000", e.Fields["RawLine"]);
        Assert.Contains("a fost pornit din interfața Windows", e.Summary);
        Assert.Equal("", e.User);                                // the file does not say who
        Assert.DoesNotContain("executat", e.Summary);
    }

    public static TheoryData<string, byte[]> Encodings()
    {
        const string text = "C:\\Unelte\\Măsurători\\țintă.exe|2026-11-20 08:15:30.125\r\nC:\\b.exe|2026-11-20 08:16:00.000\r\n";
        byte[] With(Encoding e, params byte[] mark) => [.. mark, .. e.GetBytes(text)];
        var wide = new UnicodeEncoding(false, false); var big = new UnicodeEncoding(true, false);
        return new()
        {
            { "UTF-8", With(new UTF8Encoding(false)) }, { "UTF-8 cu marcaj", With(new UTF8Encoding(false), 0xEF, 0xBB, 0xBF) },
            { "UTF-16 LE", With(wide) }, { "UTF-16 LE cu marcaj", With(wide, 0xFF, 0xFE) }, { "UTF-16 BE", With(big) }, { "UTF-16 BE cu marcaj", With(big, 0xFE, 0xFF) },
        };
    }

    [Theory]
    [MemberData(nameof(Encodings))]
    public void The_encoding_is_found_in_the_bytes(string name, byte[] content)
    {
        var (rows, r) = Parse(content);
        Assert.True(rows.Count == 2, name);
        Assert.Equal(@"C:\Unelte\Măsurători\țintă.exe", rows[0].Path);
        Assert.All(rows, e => Assert.True(e.Time.IsKnown));
        Assert.Empty(r.Gaps);
    }

    [Fact]
    public void A_line_in_a_Windows_code_page_is_read_and_said_and_does_not_change_the_other_lines()
    {
        byte[] content = [.. Encoding.UTF8.GetBytes("C:\\Unelte\\țintă.exe|2026-11-20 08:15:30.125\n"), .. Cp1250.GetBytes("C:\\Măsurători\\b.exe|2026-11-20 08:16:00.000\n")];
        var (rows, r) = Parse(content);
        Assert.Equal([@"C:\Unelte\țintă.exe", @"C:\Măsurători\b.exe"], rows.Select(e => e.Path));
        var gap = Assert.Single(r.Gaps);
        Assert.Contains("1 rând nu este în UTF-8 sau UTF-16", gap.Reason);
        Assert.Contains("1250", gap.Reason);
        Assert.Contains("diacritice", gap.Impact);
    }

    [Fact]
    public void Hostile_lines_are_counted_and_an_impossible_time_never_reaches_the_timeline()
    {
        var (rows, r) = Parse(string.Join("\n",
            "C:\\bun.exe|2026-11-20 08:15:30.125",
            "fără separator", "|2026-11-20 08:15:30.125", "\u0001\u0002|2026-11-20 08:15:30.125", "C:\\trei.exe|coloane|2026-11-20 08:15:30.125",
            "C:\\x\u0001\u001b[31m.exe|2026-13-45 25:61:00.000", "C:\\viitor.exe|9999-12-31 23:59:59.999", "C:\\vechi.exe|1601-01-01 00:00:00.000", "C:\\maine.exe|2026-12-24 00:00:00.000", "C:\\gol.exe|", ""));
        Assert.Equal(6, rows.Count);
        Assert.Equal(["bun.exe"], rows.Where(e => e.Time.IsKnown).Select(e => e.Process));
        Assert.All(rows, e => Assert.DoesNotContain(e.Summary + e.Path + e.Process, char.IsControl));
        Assert.StartsWith("x[31m.exe", rows[1].Process);                        // the name, then the note about the removed characters
        Assert.Contains("cu o oră imposibilă: „9999-12-31 23:59:59.999”", rows.Single(e => e.Process == "viitor.exe").Summary);
        Assert.Equal(4, r.MalformedRecords);
        Assert.Contains(r.Gaps, g => g.Reason.Contains("4 rânduri nu au forma cunoscută"));
        Assert.Contains(r.Gaps, g => g.Reason.Contains("5 rânduri au o oră care nu poate fi reală"));
        Assert.Equal(EvidenceStatus.Partial, r.Status);
    }

    [Fact]
    public void Stray_zero_bytes_do_not_blind_the_file()
    {
        var (rows, _) = Parse("C:\\a\0.exe|2026-11-20 08:15:30.125\nC:\\b.exe|2026-11-20 08:16:00.000\n");
        Assert.Equal(2, rows.Count);
        Assert.StartsWith("a.exe", rows[0].Process);
        Assert.Equal("b.exe", rows[1].Process);
    }

    [Fact]
    public void Too_many_lines_a_very_long_line_and_a_very_large_file_are_limited_and_said()
    {
        var (rows, r) = Parse(string.Concat(Enumerable.Range(0, PcaLaunchParser.MaxLines + 5).Select(i => $"C:\\p{i}.exe|2026-11-20 08:15:30.125\n")));
        Assert.Equal(PcaLaunchParser.MaxLines, rows.Count);
        Assert.Contains(r.Gaps, g => g.Reason.Contains("peste 50.000 de rânduri"));

        (rows, r) = Parse("C:\\" + new string('a', PcaLaunchParser.MaxLineChars) + "|2026-11-20 08:15:30.125\nC:\\b.exe|2026-11-20 08:16:00.000\n");
        Assert.Equal("b.exe", Assert.Single(rows).Process);
        Assert.Contains(r.Gaps, g => g.Reason.Contains("1 rând nu are forma cunoscută"));

        // the line cut by the limit is not read as a program
        var big = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("C:\\" + new string('a', 9_000) + "|2026-11-20 08:15:30.125\n", 1_000)));
        (rows, r) = Parse(big);
        Assert.Equal(PcaLaunchParser.MaxReadBytes / (big.Length / 1_000), rows.Count);
        Assert.All(rows, e => Assert.True(e.Time.IsKnown));
        Assert.Contains(r.Gaps, g => g.Reason.Contains("peste 8 MB"));
    }

    [Fact]
    public void A_note_of_Windows_about_a_program_is_quoted_and_its_code_is_not_interpreted()
    {
        const string id = "00001234567890abcdef1234567890abcdef0000ffff";
        var text = $"2026-11-20 08:15:30.125|2|%programfiles%\\unealta\\unealta.exe|unealta|producător|1.2.3|{id}|Abnormal process exit with code 0x2\n" +
                   $"2026-11-20 08:16:00.000|3|%programfiles%\\unealta\\alta.exe|||| |PCA resolve is called, resolver name: X | result: 0\n" + "2026-11-20 08:17:00.000|3|prea|puține\n";
        var (rows, r) = Parse(new UnicodeEncoding(false, false).GetBytes(text), "PcaGeneralDb0.txt");
        Assert.Equal(2, rows.Count);
        Assert.Equal("PCA: Windows a notat că unealta.exe s-a închis anormal („Abnormal process exit with code 0x2”): %programfiles%\\unealta\\unealta.exe", rows[0].Summary);
        Assert.Equal(("2", "producător", "1.2.3", id), (rows[0].Fields["Code"], rows[0].Fields["Company"], rows[0].Fields["FileVersion"], rows[0].Fields["ProgramId"]));
        Assert.StartsWith("PCA: Windows a notat despre alta.exe („PCA resolve is called, resolver name: X | result: 0”)", rows[1].Summary);
        Assert.Contains(r.Gaps, g => g.Reason.Contains("1 rând nu are forma cunoscută"));
    }

    [Fact]
    public void An_empty_list_is_empty_and_not_a_failure()
    {
        var (rows, r) = Parse(Array.Empty<byte>());
        Assert.Empty(rows);
        Assert.Equal(EvidenceStatus.Empty, r.Status);
        var f = Path.Combine(_dir, PcaLaunchParser.LaunchFileName);
        File.WriteAllBytes(f, []);
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "PCA", SourceType = PcaLaunchParser.LaunchSourceType, StoredPath = f };
        Assert.Equal("PcaLaunchParser", Assert.Single(WindowsParsers.Registry.Select(item, f).Parsers).Descriptor.ParserId);
    }

    // ---- collection and the way to the report ----

    private CollectorOutcome Collect(CaseWorkspace ws, string folder, bool expected)
    {
        var o = new CollectorOutcome();
        new ExecutionArtifactsCollector().CollectPca(folder, expected, ws, o, default);
        return o;
    }

    [Fact]
    public void The_collected_lists_reach_the_timeline_and_the_report()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "pca")).FullName;
        File.WriteAllText(Path.Combine(folder, "PcaAppLaunchDic.txt"), "E:\\portabil\\copiere.exe|2026-11-21 19:02:00.000\n");
        File.WriteAllBytes(Path.Combine(folder, "PcaGeneralDb0.txt"), new UnicodeEncoding(false, false).GetBytes("2026-11-20 08:15:30.125|2|e:\\portabil\\copiere.exe|p|c|1|id|Abnormal process exit with code 0x2\n"));
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "pca", TestScopes.Valid());

        var o = Collect(ws, folder, expected: true);
        Assert.Empty(o.Errors);
        Assert.Equal(["pca_general", "pca_launch"], o.Evidence.Select(e => e.SourceType).Order());
        Assert.All(o.Evidence, e => Assert.Equal("ExecutionArtifactsCollector", e.Collector));
        Assert.All(o.Evidence, e => Assert.Equal(Hashing.Sha256File(ws.FullPath(e.StoredPath)), e.Sha256));
        Assert.Contains(o.Commands, c => c.Contains("PcaGeneralDb1.txt") && c.Contains("nu există"));

        var r = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
        Assert.Equal(2, r.Timeline.Count(e => e.Source == "PCA"));
        Assert.All(r.Parsing.Where(p => o.Evidence.Any(e => e.EvidenceId == p.EvidenceId)), p => Assert.Equal(("PcaLaunchParser", EvidenceStatus.Success), (p.Parser, p.Status)));
        Assert.DoesNotContain(r.Findings, f => f.SupportingEvidence.Any(e => o.Evidence.Any(x => x.EvidenceId == e.EvidenceId)));   // a source, not an alarm

        var report = "";
        InvestigationReportPdf.TextObserver.Value = t => report = t;
        InvestigationReportPdf.Write(r, Path.Combine(_dir, "raport.pdf"), "investigator");
        Assert.Contains("Programele pornite din interfața Windows (PCA) [PcaLaunchParser]", report);
    }

    [Fact]
    public void Imported_lists_are_known_by_name_even_with_a_hostile_first_line()
    {
        var f = Path.Combine(_dir, "PcaAppLaunchDic.txt");
        File.WriteAllText(f, "<?xml version=\"1.0\"?><Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\nC:\\b.exe|2026-11-20 08:16:00.000\n");
        Assert.Equal(PcaLaunchParser.LaunchSourceType, InvestigationPipeline.ImportType(f));
        Assert.Equal(PcaLaunchParser.GeneralSourceType, InvestigationPipeline.ImportType(Path.Combine(_dir, "pcageneraldb1.TXT")));
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "ostil", TestScopes.Valid());
        InvestigationPipeline.Import(ws, [f]);
        var r = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
        Assert.Equal("b.exe", Assert.Single(r.Timeline, e => e.Source == "PCA").Process);
    }

    [Fact]
    public void A_missing_list_is_said_only_where_Windows_keeps_one()
    {
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "lipsa", TestScopes.Valid());
        var none = Path.Combine(_dir, "nu-exista");
        var older = Collect(ws, none, expected: false);
        Assert.Empty(older.Errors);
        Assert.Equal(3, older.Commands.Count(c => c.Contains("de la Windows 11 22H2")));

        var missing = Assert.Single(Collect(ws, none, expected: true).Errors);
        Assert.Contains("PcaAppLaunchDic.txt (programele pornite din interfața Windows) nu există pe stație", missing);
        // the list was possibly deleted: not „there is nothing of this kind on this Windows”
        Assert.False(GapWording.DoesNotExistHere([missing]));
        var gap = GapWording.Of("ExecutionArtifactsCollector", EvidenceStatus.Partial, [missing], true, true);
        Assert.Contains("poate fi ștearsă", gap.Impact);
        Assert.DoesNotContain("nu există pe această stație", gap.Impact);

        Assert.True(ExecutionArtifactsCollector.KeepsPcaLists(22621, "Client"));
        Assert.False(ExecutionArtifactsCollector.KeepsPcaLists(22000, "Client"));
        Assert.False(ExecutionArtifactsCollector.KeepsPcaLists(26100, "Server"));
        Assert.False(ExecutionArtifactsCollector.KeepsPcaLists(26100, null));
    }

    [Fact]
    public void A_file_far_larger_than_a_real_list_is_not_copied_and_that_is_said()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_dir, "mare")).FullName;
        using (var fs = new FileStream(Path.Combine(folder, "PcaAppLaunchDic.txt"), FileMode.Create)) fs.SetLength(ExecutionArtifactsCollector.MaxPcaBytes + 1);
        var o = Collect(InvestigationPipeline.NewCase(Path.Combine(_dir, "cases"), "mare", TestScopes.Valid()), folder, expected: true);
        Assert.Empty(o.Evidence);
        Assert.Contains("necopiat, are peste 64 MB", Assert.Single(o.Errors));
        Assert.False(GapWording.DoesNotExistHere(o.Errors));
    }
}
