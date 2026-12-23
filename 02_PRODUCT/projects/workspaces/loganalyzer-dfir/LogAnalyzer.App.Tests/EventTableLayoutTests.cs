using LogAnalyzer.Core.Interfaces;
using LogAnalyzer.UI.Views;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>
/// „Jurnale Windows” on a small screen: at 130 % text size a 1366x768 window left 2 rows in view and pushed the message off the screen. The page has about 850 x 460 units there (400 with
/// the bar of Windows and the title of the window), measured on a picture of the page.
/// </summary>
public sealed class EventTableLayoutTests
{
    [Theory]
    [InlineData(462)]
    [InlineData(400)]
    public void At_130_percent_on_1366_x_768_eight_rows_are_on_the_screen(double visible)
    {
        Assert.True(EventTableLayout.IsLow(visible));
        var rows = (EventTableLayout.TableHeight(visible) - EventTableLayout.HeaderHeight) / EventTableLayout.RowHeight;
        Assert.True(rows >= EventTableLayout.Rows, $"{rows} rows");
        Assert.True(100 + EventTableLayout.TableHeight(visible) <= visible, "the last of the rows is on the screen");
    }

    [Fact]
    public void A_screen_with_room_folds_nothing() => Assert.False(EventTableLayout.IsLow(538));   // 1366x768 at 100 %, with the bar of Windows

    /// <summary>T4-15: at 130 % the filters wrap into several lines and three rows were left; they fold.</summary>
    [Theory]
    [InlineData(538, 172, true)]
    [InlineData(538, 115, false)]
    [InlineData(900, 172, false)]
    [InlineData(538, 0, false)]
    public void Tall_filters_fold_when_they_would_leave_few_rows(double visible, double filters, bool low) =>
        Assert.Equal(low, EventTableLayout.IsLow(visible, filters));

    [Theory]
    [InlineData(1100, "")]
    [InlineData(805, "Provider")]             // 1366x768 at 130 %, the details folded
    [InlineData(683, "Provider,Station")]     // 1366x768 at 100 %
    [InlineData(530, "Provider,Station,Level")]
    public void The_message_has_its_width_and_less_important_columns_give_way_first(double table, string hidden)
    {
        var columns = EventTableLayout.Hidden(table, EventColumn.Time);
        Assert.Equal(hidden, string.Join(",", columns));
        var others = 180 + 60 + (columns.Contains(EventColumn.Level) ? 0 : 100) + (columns.Contains(EventColumn.Provider) ? 0 : 140) + (columns.Contains(EventColumn.Station) ? 0 : 110) + 18;
        Assert.True(table - others >= EventTableLayout.MessageWidth, $"{table - others} left for the message");
    }

    [Fact]
    public void The_column_the_rows_are_ordered_by_stays_and_the_hidden_ones_are_named()
    {
        Assert.Equal([EventColumn.Station, EventColumn.Level], EventTableLayout.Hidden(683, EventColumn.Provider));
        Assert.Equal("Coloanele ascunse ca să încapă mesajul: Stație, Nivel. Se văd când tabelul este mai lat.", EventTableLayout.HiddenText([EventColumn.Station, EventColumn.Level]));
        Assert.Equal("Coloana ascunsă ca să încapă mesajul: Sursă. Se vede când tabelul este mai lat.", EventTableLayout.HiddenText([EventColumn.Provider]));
        Assert.Equal("", EventTableLayout.HiddenText([]));
    }
}
