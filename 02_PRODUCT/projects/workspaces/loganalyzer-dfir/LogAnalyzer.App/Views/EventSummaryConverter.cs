using System;
using System.Globalization;
using System.Windows.Data;
using LogAnalyzer.Core.Models;
using LogAnalyzer.UI.ViewModels;

namespace LogAnalyzer.UI.Views
{
    /// <summary>The short text of an event row (<see cref="EventSummary"/>), made when the row is shown; <see cref="Whole"/> adds the event's own text, for the pointer.</summary>
    public sealed class EventSummaryConverter(bool whole) : IValueConverter
    {
        public static EventSummaryConverter Line { get; } = new(false);
        public static EventSummaryConverter Whole { get; } = new(true);

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is not ParsedEvent e ? "" : whole ? EventSummary.Whole(e) : EventSummary.Of(e);

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
