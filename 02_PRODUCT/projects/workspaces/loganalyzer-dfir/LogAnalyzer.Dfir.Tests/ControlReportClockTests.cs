using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Windows.Audit;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Every time of the control report is the station's clock, in one form (no ISO date, no „UTC” of its own).</summary>
public class ControlReportClockTests
{
    [Fact]
    public void Section_3b_prints_the_stations_clock()
    {
        var at = new DateTimeOffset(2026, 10, 11, 10, 5, 7, TimeSpan.Zero);
        var classified = new ClassifiedAccessReport();
        classified.SecurityChanges.Add(new ClassifiedSecurityChange(at, "user", "p.exe", @"D:\Clasificat", true, "4907"));
        var file = new ClassifiedFileReport { Path = @"D:\Clasificat\a.docx" };
        file.Exits.Add(new ClassifiedExit(ExitChannel.RemovableMedia, ExitVerdict.Unjustified, at, "user", file.Path, "E:", "copiat", [], "", []));
        classified.Files.Add(file);
        var r = new ControlReport { Facts = new StationFacts { Host = "LAB-PC", CollectedUtc = at, PeriodStartUtc = at.AddDays(-30) } };
        r.Classified = classified;

        var text = string.Join("\n", ControlReportPdf.ClassifiedSectionLines(r).Select(l => l.Text));

        Assert.Contains(ReportClock.Seconds(at), text);
        Assert.DoesNotContain("UTC", text);
        Assert.DoesNotContain("2026-10-11", text);
    }

    [Fact]
    public void No_source_of_the_control_reports_writes_its_own_time_form()
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !Directory.Exists(Path.Combine(dir, "LogAnalyzer.Dfir.Windows", "Audit"))) dir = Path.GetDirectoryName(dir);
        Assert.NotNull(dir);
        var bad = Directory.GetFiles(Path.Combine(dir!, "LogAnalyzer.Dfir.Windows", "Audit"), "*.cs")
            .Where(f => Path.GetFileName(f) is not ("ReportClock.cs" or "StigChecklist.cs"))   // the .cklb file title is a fixed UTC stamp for STIG Viewer (StigChecklistTests)
            .SelectMany(f => File.ReadAllLines(f).Select((line, i) => $"{Path.GetFileName(f)}:{i + 1} {line.Trim()}"))
            .Where(l => System.Text.RegularExpressions.Regex.IsMatch(l, @"\+ "" UTC""|HH:mm(:ss)?\} UTC|ToLocalTime\(\)"))
            .ToList();
        Assert.True(bad.Count == 0, string.Join("\n", bad));
    }
}
