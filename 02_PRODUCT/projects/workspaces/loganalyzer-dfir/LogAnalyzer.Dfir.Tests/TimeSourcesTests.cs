using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Presentation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The source of a time is shown in Romanian; the parsers keep their own texts (rules compare them, old cases store them).</summary>
public sealed class TimeSourcesTests
{
    private static string Root([CallerFilePath] string here = "") => Path.GetDirectoryName(Path.GetDirectoryName(here)!)!;

    [Fact]
    public void Every_time_meaning_a_parser_writes_is_Romanian_or_has_a_translation()
    {
        var folders = new[] { "FileSystem", "Persistence", "Devices", "Network", "Scripting", "Memory", "RemoteTools" }.Select(d => Path.Combine(Root(), "LogAnalyzer.Dfir.Core", d))
            .Append(Path.Combine(Root(), "LogAnalyzer.Dfir.Windows", "Parsers"));
        var literal = new Regex("\\$?\"((?:[^\"\\\\]|\\\\.)*)\"");
        var bad = new List<string>();
        var seen = 0;
        foreach (var file in folders.SelectMany(f => Directory.EnumerateFiles(f, "*.cs", SearchOption.AllDirectories)))
            foreach (Match statement in Regex.Matches(File.ReadAllText(file),
                         "(?:TimeSemantics =|[sS]emantics =|Semantics:|const string \\w*Semantics\\w* =|\\(\"00\\d\\d\",)\\s*((?:[^;,{}\"]|\\$?\"(?:[^\"\\\\]|\\\\.|\\{[^}]*\\})*\"|\\{[^{}]*\\})*)"))
                foreach (Match m in literal.Matches(statement.Groups[1].Value))
                {
                    var s = m.Groups[1].Value;
                    // a short word is a field name or a comparison, not a meaning
                    if (s.Length < 8 || !s.Contains(' ')) continue;
                    seen++;
                    var shown = TimeSources.Ro(s);
                    bool romanian = shown != s || Regex.IsMatch(s, "[ăâîșțĂÂÎȘȚ]|\\b(rezumatul|Fișierul|fără|ora)\\b|^\\$STANDARD_INFORMATION creare");
                    if (!romanian) bad.Add($"{Path.GetFileName(file)}: {s}");
                }
        Assert.True(seen > 45, $"the scan found only {seen} texts");
        Assert.Empty(bad);
    }

    private static TimelineEvent Row(string source, string semantics, string parser = "") => new()
    {
        Time = new Timestamp(DateTimeOffset.UnixEpoch, "", "test"), Source = source, TimeSemantics = semantics, ParserId = parser, EvidenceId = "EV", Summary = "x",
    };

    [Fact]
    public void The_quote_says_the_time_in_Romanian_and_an_exported_log_is_not_called_EVTX()
    {
        Assert.Equal("Din sursă: prima instalare a dispozitivului USB", EvidenceQuote.From(Row("USB", UsbDeviceTimes.FirstInstall)).TimeSource);
        // 0064 changes with the driver; an older build read it as the first installation, and its cases keep those words
        foreach (var last in new[] { UsbDeviceTimes.LastInstall, "USB device first install (DEVPKEY 0064)" })
            Assert.Equal("Din sursă: ultima instalare a dispozitivului USB (se schimbă la actualizarea driverului)", EvidenceQuote.From(Row("USB", last)).TimeSource);
        Assert.Equal(EvidenceQuote.EvtxTime, EvidenceQuote.From(Row("EventLog:Security", "event recorded", "EvtxParser")).TimeSource);
        Assert.Equal("Din sursă: ora la care a fost înregistrat evenimentul", EvidenceQuote.From(Row("EventLog:Security", "event recorded", "DemoSyntheticEventParser")).TimeSource);
        Assert.Equal(EvidenceQuote.PrefetchEarlierTime, EvidenceQuote.From(Row("Prefetch", "previous run (prefetch)")).TimeSource);
    }

    [Theory]
    [InlineData("jurnal.json", "(Get-Content -Raw -LiteralPath ")]
    [InlineData("Security.evtx", "Get-WinEvent -Path")]
    public void The_manual_step_follows_the_format_of_the_copy(string name, string command)
    {
        var item = new EvidenceItem { EvidenceId = "EV", CaseId = "C", Source = "s", SourceType = "x", OriginalPath = name, StoredPath = "Raw/" + name, Sha256 = "AA" };
        var steps = ManualVerification.For(new EvidenceRef("EV", "EventRecordID=7", "d"), item);
        Assert.StartsWith(command, steps[0].Action);
        if (name.EndsWith(".json")) Assert.DoesNotContain(steps, s => s.Action.Contains("Get-WinEvent"));
    }
}
