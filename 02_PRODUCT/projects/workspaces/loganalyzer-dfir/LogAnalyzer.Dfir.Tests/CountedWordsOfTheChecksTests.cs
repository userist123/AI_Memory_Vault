using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>R19B-8: „25 ore”, „1 fișiere”, „1 intrări” in the texts about the audit and the hidden traces.</summary>
public sealed class CountedWordsOfTheChecksTests
{
    private static TimelineEvent Security(int id, int hour, int record) => new()
    {
        Time = Timestamp.FromUtc(new DateTime(2026, 11, 1, 0, 30, 0, DateTimeKind.Utc).AddHours(hour), "x", "test"), Source = "EventLog:Security", EventId = id.ToString(), Summary = "s", EvidenceId = "EV-1", Locator = "EventRecordID=" + record,
    };

    [Theory]
    [InlineData(1, "în 1 oră cu activitate")]
    [InlineData(5, "în 5 ore cu activitate")]
    [InlineData(25, "în 25 de ore cu activitate")]
    public void The_hours_of_the_audit_are_counted_in_correct_romanian(int hours, string said)
    {
        var gaps = AuditCoverage.Gaps([.. Enumerable.Range(0, hours).Select(h => Security(4624, h, h + 1))]);
        Assert.NotEmpty(gaps);
        Assert.All(gaps, g => Assert.Contains(said, g.Reason));
    }

    [Fact]
    public void The_hours_of_an_audit_that_was_not_continuous_are_counted_in_correct_romanian()
    {
        var gaps = AuditCoverage.Gaps([.. Enumerable.Range(0, 25).Select(h => Security(4624, h, h + 1)), Security(4688, 3, 26)]);
        Assert.Contains("în doar 1 din 25 de ore cu activitate", Assert.Single(gaps, g => g.Status == EvidenceStatus.Partial).Reason);
    }

    private static string Af(string id, IEnumerable<TimelineEvent> events) => AntiForensics.Evaluate(events.ToList(), []).Single(c => c.Id == id).Reason;

    [Theory]
    [InlineData(1, "O intrare Amcache cu OriginalFileName")]
    [InlineData(3, "3 intrări Amcache cu OriginalFileName")]
    [InlineData(21, "21 de intrări Amcache cu OriginalFileName")]
    public void The_entries_of_amcache_are_counted_in_correct_romanian(int entries, string said) =>
        Assert.StartsWith(said, Af("AF15", Enumerable.Range(0, entries).Select(i => new TimelineEvent
        {
            Time = Timestamp.Unknown(), Source = "Amcache", Summary = "s", EvidenceId = "EV-1", Path = $@"C:\Program Files\x\p{i}.exe", Locator = "L" + i,
            Fields = new(StringComparer.OrdinalIgnoreCase) { ["OriginalFileName"] = $"p{i}.exe" },
        })));

    private static TimelineEvent FileTable(int records) => new()
    {
        Time = Timestamp.Unknown(), Source = "MFT", Summary = "s", EvidenceId = "EV-MFT", Locator = "MFT",
        Fields = new(StringComparer.OrdinalIgnoreCase) { ["Category"] = "summary", ["TotalRecords"] = records.ToString(), ["MismatchTotal"] = "0", ["RecentTotal"] = "0" },
    };

    /// <summary>A file whose creation time in the file table is older than its record: the check reports it from the table alone.</summary>
    private static TimelineEvent ChangedTime(int i)
    {
        const string old = "2019-03-14T09:26:53.1234567Z", made = "2026-11-13T18:28:51.9316850Z";
        return new()
        {
            Time = Timestamp.Unknown(), Source = "MFT", Summary = "s", EvidenceId = "EV-MFT", Path = $@"\x\fisier-{i}.txt", Locator = $"MFT#0x000100000000{i:X4}",
            Fields = new(StringComparer.OrdinalIgnoreCase)
            {
                ["Category"] = "mismatch", ["FileId"] = $"0x000100000000{i:X4}", ["FileName"] = $"fisier-{i}.txt", ["SiCreated"] = old, ["SiModified"] = old, ["SiAccessed"] = old, ["SiMftModified"] = "2026-11-13T18:28:53.9523090Z",
                ["FnCreated"] = made, ["FnModified"] = made, ["FnMftModified"] = made, ["FnAccessed"] = made,
            },
        };
    }

    [Theory]
    [InlineData(1, "Un fișier cu orele de creare")]
    [InlineData(4, "4 fișiere cu orele de creare")]
    [InlineData(22, "22 de fișiere cu orele de creare")]
    public void The_files_with_changed_times_are_counted_in_correct_romanian(int files, string said)
    {
        var text = Af("AF08", [FileTable(25), .. Enumerable.Range(48, files).Select(ChangedTime)]);
        Assert.StartsWith(said, text);
        Assert.Contains("25 de înregistrări $MFT", text);
    }

    [Theory]
    [InlineData(1, "o înregistrare $MFT")]
    [InlineData(25, "25 de înregistrări $MFT")]
    public void The_records_of_the_file_table_are_counted_in_correct_romanian(int records, string said)
    {
        var text = Af("AF08", [FileTable(records)]);
        Assert.True(text.Contains(said, StringComparison.Ordinal) || text.Contains(said.Replace(" $MFT", ""), StringComparison.Ordinal), text);
        Assert.DoesNotContain($"{records} înregistrări", text);
    }

    /// <summary>No sentence of the two files writes a number straight before a word it counts: „de” from 20 on and the singular come only from <see cref="RoText"/>.</summary>
    [Theory]
    [InlineData("AuditCoverage.cs")]
    [InlineData("AntiForensics.cs")]
    public void The_counts_of_the_checks_go_through_the_common_words(string file)
    {
        var source = File.ReadAllText(Path.Combine(Wp6aXamlTests.AppDir(), "..", "LogAnalyzer.Dfir.Core", "Analysis", file));
        Assert.DoesNotMatch(@"\{(?!LogAnalyzer)[^{}]*(?:Count\b|Count\((?:[^()]|\([^()]*\))*\)|records)[^{}]*\} (?:de )?(?:ore|fișiere|intrări|înregistrări|evenimente|programe|reguli|nepotriviri|jurnale|chei|ștergeri|goliri)\b", source);
    }
}
