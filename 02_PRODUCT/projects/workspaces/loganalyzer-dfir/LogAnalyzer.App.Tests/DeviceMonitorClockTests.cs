using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.UI.Services;
using LogAnalyzer.UI.ViewModels;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>The hours of the page „Monitor dispozitive” follow „Ora din tabele”, in the tables and in the sentences, and the sentences name the clock.</summary>
[Collection("CollectAllState")]   // the tests that set the one shared clock run one at a time
public sealed class DeviceMonitorClockTests : IDisposable
{
    private readonly ClockChoice _before = TableClock.Instance.Choice;
    public void Dispose() => TableClock.Instance.Choice = _before;

    [Fact]
    public void An_hour_in_a_sentence_names_its_clock_and_gets_a_date_when_it_is_not_todays()
    {
        var t = new DateTimeOffset(2027, 3, 1, 22, 30, 5, TimeSpan.Zero);
        TableClock.Instance.Choice = ClockChoice.Romania;
        Assert.Equal("00:30:05, ora României", DeviceMonitorViewModel.ClockText(t, t.AddMinutes(5)));
        Assert.Equal("02.03.2027 00:30:05, ora României", DeviceMonitorViewModel.ClockText(t, t.AddDays(1)));
        TableClock.Instance.Choice = ClockChoice.Utc;
        Assert.Equal("22:30:05 UTC", DeviceMonitorViewModel.ClockText(t, t.AddMinutes(5)));
        Assert.Equal("01.03.2027 22:30:05 UTC", DeviceMonitorViewModel.ClockText(t, t.AddHours(3)));
    }

    [Fact]
    public void Every_time_column_of_the_page_is_in_the_clock_of_the_tables()
    {
        var root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "LogAnalyzer.slnx"))) root = Path.GetDirectoryName(root);
        var page = File.ReadAllText(Path.Combine(root!, "LogAnalyzer.App", "Views", "MediaCenterView.xaml"));
        foreach (var bare in new[] { "FirstSeenText", "LastConnectedText", "LastDisconnectedText", "TimeText" }) Assert.DoesNotContain("{Binding " + bare, page);
        foreach (var path in new[] { "FirstSeenUtc", "LastConnectedUtc", "LastDisconnectedUtc", "TimeUtc" })
            Assert.Matches("Header=\"\\{views:ClockHeader [^\"]*\"[^>]*Binding=\"\\{views:TableTime " + path + "[,}][^>]*SortMemberPath=\"" + path + "\"", page);
        // the properties exist with these names on the rows (a wrong path would leave the column empty)
        foreach (var name in new[] { "FirstSeenUtc", "LastConnectedUtc", "LastDisconnectedUtc" }) Assert.NotNull(typeof(DeviceMonitorRow).GetProperty(name));
        Assert.NotNull(typeof(LiveDeviceEntry).GetProperty("TimeUtc"));
    }
}
