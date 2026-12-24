using System.Text.Json;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>A reopened case has no fields in its timeline: without the kept answer it could no longer say which account deleted which file (2026-12-23).</summary>
public sealed class SavedDeletionsTests : IDisposable
{
    private const string Sid = "S-1-5-21-1-2-3-1001";
    private readonly string _dir = Directory.CreateTempSubdirectory("ladfir_del_").FullName;

    public void Dispose()
    {
        foreach (var f in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
        Directory.Delete(_dir, true);
    }

    private static TimelineEvent Opened(int id, double minute, string path) => Sec(id, minute, ("SubjectUserName", "ion.popescu"), ("SubjectDomainName", "FIRMA"), ("SubjectLogonId", "0x3e9"),
        ("HandleId", "0x44"), ("ProcessId", "0x10"), ("ProcessName", @"C:\Windows\explorer.exe"), ("ObjectType", path.Length > 0 ? "File" : ""), ("ObjectName", path), ("AccessMask", path.Length > 0 ? "0x10000" : ""));

    private static List<TimelineEvent> Timeline() =>
    [
        Opened(4663, 10, @"D:\Contabilitate\facturi.xlsx"), Opened(4660, 10.01, ""),
        Row("RecycleBin", 12, path: @"D:\Acte\contract.docx", f: [("OriginalPath", @"D:\Acte\contract.docx"), ("OwnerSid", Sid)]),
        Sec(4688, 14, ("SubjectUserName", "ion.popescu"), ("SubjectDomainName", "FIRMA"), ("NewProcessName", @"C:\Windows\System32\cmd.exe"), ("CommandLine", @"cmd /c del /q ""D:\Arhiva 2026\oferta.pdf""")),
        Sec(4624, 1, ("TargetUserName", "ion.popescu"), ("TargetUserSid", Sid), ("LogonType", "2")),
    ];

    /// <summary>What timeline.csv keeps of a record.</summary>
    private static TimelineEvent Bare(TimelineEvent e) => new() { Time = e.Time, Source = e.Source, EvidenceId = e.EvidenceId, EventId = e.EventId, Locator = e.Locator, Path = e.Path, User = e.User, Summary = e.Summary };

    private static string Text(DeletionReport d, IReadOnlyList<TimelineEvent> t) => string.Join("\n", DeletionsText.Lines(d, [], TimeZoneInfo.Utc, AccountResolver.FromEvents(t)));

    [Fact]
    public void The_kept_answer_says_after_reopening_what_the_analysis_said()
    {
        var live = Timeline();
        var d = Deletions.Of(live);
        var path = Path.Combine(_dir, "deletions.json");
        SavedDeletions.From(d, live, AccountResolver.FromEvents(live))!.Write(path);

        var reopened = live.Select(Bare).ToList();
        var said = Text(d, live);
        Assert.Contains("ion.popescu", said);
        Assert.Contains("facturi.xlsx", said);
        Assert.Contains("oferta.pdf", said);
        Assert.Equal(said, Text(SavedDeletions.ReadFile(path)!.Over(reopened)!, reopened));
        Assert.Contains("Cazul păstrează", Text(Deletions.Of(reopened), reopened));   // without it: the case says what it no longer knows
    }

    [Fact]
    public void An_answer_is_never_put_over_another_timeline()
    {
        var live = Timeline();
        var kept = SavedDeletions.From(Deletions.Of(live), live, _ => null)!;
        Assert.NotNull(kept.Over([.. live.Select(Bare)]));
        Assert.Null(kept.Over([.. live.Skip(1).Select(Bare)]));
        Assert.Null(kept.Over([]));
        Assert.Null(SavedDeletions.ReadFile(Path.Combine(_dir, "lipsa.json")));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"schema_version\":\"9.0\"}")]
    [InlineData("{\"schema_version\":\"1.0\",\"files\":null}")]
    [InlineData("{\"schema_version\":\"1.0\",\"files\":[null]}")]
    [InlineData("{\"schema_version\":\"1.0\",\"files\":[{\"row\":0,\"key\":\"x\",\"path\":null,\"source\":\"AUDIT\",\"account\":\"\",\"program\":\"\",\"confirmed\":true,\"toBin\":false}]}")]
    [InlineData("{\"schema_version\":\"1.0\",\"files\":[{\"row\":0,\"key\":\"x\",\"path\":\"a\",\"source\":77,\"account\":\"\",\"program\":\"\",\"confirmed\":true,\"toBin\":false}]}")]
    [InlineData("{\"schema_version\":\"1.0\",\"other\":-3}")]
    [InlineData("{\"schema_version\":\"1.0\",\"unplaced\":-1}")]
    [InlineData("{\"schema_version\":\"1.0\",\"restored\":-1}")]
    [InlineData("{\"schema_version\":\"1.0\",\"lost\":-1}")]
    public void A_damaged_answer_is_refused_never_read_as_nothing_deleted(string text)
    {
        var path = Path.Combine(_dir, "deletions.json");
        File.WriteAllText(path, text);
        Assert.True(Record.Exception(() => SavedDeletions.ReadFile(path)) is JsonException or InvalidDataException);
    }

    /// <summary>Only what the command deleted is kept, never its whole line; a password inside the target itself is masked.</summary>
    [Theory]
    [InlineData(@"cmd /c net use \\srv\date /user:FIRMA\ion Parola-Mea-77 && del /q ""\\srv\date\oferta.pdf""", "oferta.pdf")]
    [InlineData(@"powershell -c Remove-Item 'https://ion:Parola-Mea-77@srv/date/oferta.pdf'", "oferta.pdf")]
    public void A_password_in_a_command_is_not_kept(string command, string deleted)
    {
        var live = new List<TimelineEvent> { Sec(4688, 1, ("NewProcessName", @"C:\Windows\System32\cmd.exe"), ("CommandLine", command)) };
        var d = Deletions.Of(live);
        Assert.NotEmpty(d.Commands);
        var path = Path.Combine(_dir, "deletions.json");
        SavedDeletions.From(d, live, _ => null)!.Write(path);
        var kept = File.ReadAllText(path);
        Assert.Contains(deleted, kept);
        Assert.DoesNotContain("Parola-Mea-77", kept);
    }

    [Fact]
    public void The_masked_report_of_a_reopened_case_hides_the_accounts_of_the_kept_answer()
    {
        var ws = CaseWorkspace.Create(Path.Combine(_dir, "caz"), new CaseInfo { CaseId = "CASE-DEL", Name = "ștergeri", CreatedAtUtc = DateTimeOffset.UtcNow, Host = "LAB-WS01", Scope = TestScopes.Valid() });
        var live = Timeline();
        var reopened = live.Select(Bare).ToList();
        var r = new InvestigationResult { Case = ws, DeletedFiles = SavedDeletions.From(Deletions.Of(live), live, AccountResolver.FromEvents(live))!.Over(reopened) };
        r.Timeline.AddRange(reopened);
        var masked = InvestigationMasking.MaskerFor(r).Mask(Text(r.DeletedFiles!, reopened));
        Assert.DoesNotContain("popescu", masked, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Contabilitate", masked);
    }
}
