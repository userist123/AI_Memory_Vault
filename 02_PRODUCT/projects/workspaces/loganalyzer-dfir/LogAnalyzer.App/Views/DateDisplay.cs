using System;
using System.Globalization;
using System.Windows.Data;
using LogAnalyzer.Infrastructure.Services;

namespace LogAnalyzer.UI.Views
{
    /// <summary>Display-only dates (row 14): the register stores "yyyy-MM-dd HH:mm"; the grid shows dd.MM.yyyy HH:mm. The stored value is never changed.</summary>
    public static class DateDisplay
    {
        private static readonly string[] Formats = ["yyyy-MM-dd HH:mm", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd"];

        public static string Transfer(string stored)
        {
            var s = (stored ?? "").Trim();
            if (!DateTime.TryParseExact(s, Formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return stored ?? "";
            return s.Length <= 10 ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : d.ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);
        }

        public const string UnknownTime = "necunoscut";

        /// <summary>An event time as every event grid shows it: date and time in UTC (the column or the text says "UTC").</summary>
        public static string Utc(DateTime time) =>
            time.Ticks == 0 ? UnknownTime : StoredTime.ToUtc(time).ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);

        /// <summary>The copied form: ISO 8601 UTC, e.g. 2026-12-22T00:15:30.1234567Z; null when the event carries no time.</summary>
        public static string? IsoUtc(DateTime time) => time.Ticks == 0 ? null : StoredTime.Write(time);
    }

    /// <summary>An event time in UTC; the parameter, when given, is appended to a known time ("UTC").</summary>
    public sealed class EventTimeConverter : IValueConverter
    {
        public static EventTimeConverter Instance { get; } = new();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not DateTime time) return DateDisplay.UnknownTime;
            var text = DateDisplay.Utc(time);
            return parameter is string suffix && time.Ticks != 0 ? $"{text} {suffix}" : text;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }

    public sealed class TransferDateConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => DateDisplay.Transfer(value as string ?? "");
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}
