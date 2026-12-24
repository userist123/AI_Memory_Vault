using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>„Ora din tabele”: one clock for the time columns, chosen by the person. The tests set the one shared clock and put it back.</summary>
[Collection("CollectAllState")]   // the tests that type an hour run one at a time with these
public sealed class TableClockTests : IDisposable
{
    private readonly ClockChoice _before = TableClock.Instance.Choice;

    public void Dispose() => TableClock.Instance.Choice = _before;

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0) => new(2026, month, day, hour, minute, 0, TimeSpan.Zero);

    private static string? Text(object? value, ClockChoice clock)
    {
        TableClock.Instance.Choice = clock;
        return TableTimeConverter.Text(value, "yyyy-MM-dd HH:mm");
    }

    [Fact]
    public void Both_clocks_show_the_same_moment()
    {
        Assert.Equal("2026-01-15 12:00", Text(Utc(1, 15, 10), ClockChoice.Romania));
        Assert.Equal("2026-07-15 13:00", Text(Utc(7, 15, 10), ClockChoice.Romania));
        Assert.Equal("2026-07-15 10:00", Text(Utc(7, 15, 10), ClockChoice.Utc));
        Assert.Equal("2026-07-15 13:00", Text(Utc(7, 15, 10).UtcDateTime, ClockChoice.Romania));
        Assert.Equal("2026-07-15 13:00", Text("2026-07-15T10:00:00Z", ClockChoice.Romania));
        Assert.Equal("2026-07-15 13:00", Text(Utc(7, 15, 10).LocalDateTime, ClockChoice.Romania));
    }

    [Fact]
    public void The_hour_that_exists_twice_carries_its_offset()
    {
        Assert.Equal("2026-10-25 02:59", Text(Utc(10, 24, 23, 59), ClockChoice.Romania));
        Assert.Equal("2026-10-25 03:30 (+03:00)", Text(Utc(10, 25, 0, 30), ClockChoice.Romania));
        Assert.Equal("2026-10-25 03:30 (+02:00)", Text(Utc(10, 25, 1, 30), ClockChoice.Romania));
        Assert.Equal("2026-10-25 04:00", Text(Utc(10, 25, 2), ClockChoice.Romania));
        Assert.Equal("2026-10-25 01:30", Text(Utc(10, 25, 1, 30), ClockChoice.Utc));
    }

    [Fact]
    public void Nothing_is_invented_for_a_missing_or_kindless_time()
    {
        Assert.Null(Text(null, ClockChoice.Romania));
        Assert.Equal(DateDisplay.UnknownTime, Text(DateTimeOffset.MinValue, ClockChoice.Romania));
        Assert.Equal(DateDisplay.UnknownTime, Text(default(DateTime), ClockChoice.Romania));
        Assert.Equal("2026-07-15 10:00 (fus orar necunoscut)", Text(new DateTime(2026, 7, 15, 10, 0, 0), ClockChoice.Romania));
        Assert.Equal("", Text("", ClockChoice.Romania));
        Assert.Equal("necunoscut", Text("necunoscut", ClockChoice.Romania));
    }

    [Fact]
    public void A_station_without_the_windows_zone_gets_the_same_rule()
    {
        var own = TableClock.FindRomania("No Such Zone");
        foreach (var t in new[] { Utc(1, 15, 10), Utc(3, 29, 0, 59), Utc(3, 29, 1), Utc(7, 15, 10), Utc(10, 25, 0, 30), Utc(10, 25, 1, 30) })
            Assert.Equal(TimeZoneInfo.ConvertTime(t, TableClock.Romania).Offset, TimeZoneInfo.ConvertTime(t, own).Offset);
    }

    [Fact]
    public void The_header_names_the_clock_and_says_when_it_changes()
    {
        TableClock.Instance.Choice = ClockChoice.Romania;
        Assert.Equal("Ora (România)", TableClock.Instance["Ora"]);
        var raised = 0;
        System.ComponentModel.PropertyChangedEventHandler count = (_, e) => { if (e.PropertyName == "Item[]") raised++; };
        TableClock.Instance.PropertyChanged += count;
        try { TableClock.Instance.Choice = ClockChoice.Utc; }
        finally { TableClock.Instance.PropertyChanged -= count; }
        Assert.Equal(1, raised);
        Assert.Equal("Ora (UTC)", TableClock.Instance["Ora"]);
    }

    [Fact]
    public void A_typed_hour_is_read_on_the_chosen_clock()
    {
        TableClock.Instance.Choice = ClockChoice.Romania;
        Assert.True(InvestigationViewModel.TryUtc("2026-07-15 13:00", false, out var from));
        Assert.Equal(Utc(7, 15, 10), from);
        // the hour that exists twice: the interval takes both
        Assert.True(InvestigationViewModel.TryUtc("2026-10-25 03:30", false, out var first));
        Assert.True(InvestigationViewModel.TryUtc("2026-10-25 03:30 (+02:00)", false, out var second));
        Assert.Equal(Utc(10, 25, 0, 30), first);
        Assert.Equal(Utc(10, 25, 1, 30), second);
        Assert.True(InvestigationViewModel.TryUtc("2026-10-25 03:30", true, out var until));
        Assert.Equal(Utc(10, 25, 1, 31).AddTicks(-1), until);
        TableClock.Instance.Choice = ClockChoice.Utc;
        Assert.True(InvestigationViewModel.TryUtc("2026-07-15 13:00", false, out from));
        Assert.Equal(Utc(7, 15, 13), from);
    }

    [Fact]
    public void Changing_the_clock_keeps_the_moment_of_a_bound_already_typed()
    {
        TableClock.Instance.Choice = ClockChoice.Romania;
        var vm = new InvestigationViewModel { TimelineFromText = "2026-07-15 13:00", TimelineToText = "nu este dată" };
        vm.ChangeTableClock(ClockChoice.Utc);
        Assert.Equal(ClockChoice.Utc, TableClock.Instance.Choice);
        Assert.Equal("2026-07-15 10:00:00", vm.TimelineFromText);
        Assert.Equal("nu este dată", vm.TimelineToText);
    }

    [Fact]
    public void A_row_read_aloud_says_the_hour_of_its_cell()
    {
        TableClock.Instance.Choice = ClockChoice.Romania;
        Assert.Equal("Ora (România): 15.07.2026 13:00:00", GridRowNames.NameFor(new Row(Utc(7, 15, 10)), [(TableClock.Instance["Ora"], "TimeUtc")]));
    }

    private sealed record Row(DateTimeOffset TimeUtc);

    [Fact]
    public void The_choice_is_kept_and_an_older_file_means_the_Romanian_clock()
    {
        var old = UiSettings.Parse("{\"textScale\":115,\"startPage\":\"Home\"}");
        Assert.Equal(ClockChoice.Romania, old!.Clock);
        Assert.Equal(ClockChoice.Utc, UiSettings.Parse((old with { Clock = ClockChoice.Utc }).ToJson())!.Clock);
        Assert.Null(UiSettings.Parse("{\"textScale\":115,\"startPage\":\"Home\",\"clock\":\"Paris\"}"));
        var path = Path.Combine(Path.GetTempPath(), "clock-" + Guid.NewGuid().ToString("N") + ".settings");
        try
        {
            Assert.True(new UiSettingsStore(path).Update(s => s with { Clock = ClockChoice.Utc }));
            Assert.Equal(ClockChoice.Utc, new UiSettingsStore(path).Current.Clock);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void No_column_names_a_fixed_clock()
    {
        var columns = Directory.EnumerateFiles(AppSource.Dir(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !Regex.IsMatch(f, @"[\\/](bin|obj)[\\/]"))
            .SelectMany(f => XDocument.Load(f).Descendants().Where(e => e.Name.LocalName.StartsWith("DataGrid", StringComparison.Ordinal) && e.Name.LocalName.EndsWith("Column", StringComparison.Ordinal)))
            .ToList();
        var headers = columns.Select(c => (string?)c.Attribute("Header") ?? "").ToList();
        Assert.DoesNotContain(headers, h => h.Contains("(UTC)") || h.Contains("(locală)"));
        var clocked = columns.Where(c => ((string?)c.Attribute("Header") ?? "").Contains(":ClockHeader ")).ToList();
        Assert.True(clocked.Count >= 22, $"{clocked.Count} coloane");
        // each of them shows its cell on the same clock and still sorts by the time itself
        Assert.All(clocked, c =>
        {
            Assert.Contains(":TableTime ", (string?)c.Attribute("Binding"));
            Assert.False(string.IsNullOrEmpty((string?)c.Attribute("SortMemberPath")));
        });
    }
}
