using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;

namespace LogAnalyzer.UI.Services
{
    /// <summary>The clock of the times in the tables („Setări”, „Ora din tabele”). It changes what a table shows, never a report or an exported file.</summary>
    public enum ClockChoice { Romania, Utc }

    /// <summary>The one chosen clock and the headers that name it. A header binds to <c>[Ora]</c> and follows a change at once.</summary>
    public sealed class TableClock : INotifyPropertyChanged
    {
        public static TableClock Instance { get; } = new();

        /// <summary>The Romanian zone of this computer; where Windows has none, the same rule written here.</summary>
        public static TimeZoneInfo Romania { get; } = FindRomania("GTB Standard Time", "Europe/Bucharest");

        private ClockChoice _choice = ClockChoice.Romania;

        public ClockChoice Choice
        {
            get => _choice;
            set
            {
                if (_choice == value) return;
                _choice = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Choice)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public string Name => Choice == ClockChoice.Utc ? "UTC" : "România";

        /// <summary>The header of a column: „Ora (România)” or „Ora (UTC)”.</summary>
        public string this[string label] => $"{label} ({Name})";

        /// <summary>True for a header written by the indexer, in either clock.</summary>
        public static bool IsClockHeader(string header) => header.EndsWith(" (România)", StringComparison.Ordinal) || header.EndsWith(" (UTC)", StringComparison.Ordinal);

        /// <summary>A moment on the chosen clock. The hour that the change to winter time makes twice carries its offset.</summary>
        public string Format(DateTimeOffset moment, string format)
        {
            if (Choice == ClockChoice.Utc) return moment.UtcDateTime.ToString(format, CultureInfo.InvariantCulture);
            var there = TimeZoneInfo.ConvertTime(moment, Romania);
            var text = there.DateTime.ToString(format, CultureInfo.InvariantCulture);
            return Romania.IsAmbiguousTime(there.DateTime) ? $"{text} ({Offset(there.Offset)})" : text;
        }

        private static string Offset(TimeSpan offset) => (offset < TimeSpan.Zero ? "-" : "+") + offset.ToString(@"hh\:mm", CultureInfo.InvariantCulture);

        /// <summary>
        /// A date and hour a person typed, read on the chosen clock. In the hour that exists twice, <paramref name="later"/> picks the second of the two
        /// (the end of an interval), otherwise the first: the interval never gets narrower than what was typed.
        /// </summary>
        public DateTimeOffset FromWall(DateTime wall, bool later)
        {
            wall = DateTime.SpecifyKind(wall, DateTimeKind.Unspecified);
            if (Choice == ClockChoice.Utc) return new DateTimeOffset(wall, TimeSpan.Zero);
            var offset = Romania.IsAmbiguousTime(wall)
                ? (later ? Romania.GetAmbiguousTimeOffsets(wall).Min() : Romania.GetAmbiguousTimeOffsets(wall).Max())
                : Romania.IsInvalidTime(wall) ? Romania.BaseUtcOffset : Romania.GetUtcOffset(wall);
            return new DateTimeOffset(wall, offset).ToUniversalTime();
        }

        internal static TimeZoneInfo FindRomania(params string[] ids)
        {
            foreach (var id in ids)
                try { return TimeZoneInfo.FindSystemTimeZoneById(id); }
                catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException) { }
            // the rule of the European Union: summer time from the last Sunday of March, 03:00, to the last Sunday of October, 04:00
            var change = TimeZoneInfo.AdjustmentRule.CreateAdjustmentRule(DateTime.MinValue.Date, DateTime.MaxValue.Date, TimeSpan.FromHours(1),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 3, 0, 0), 3, 5, DayOfWeek.Sunday),
                TimeZoneInfo.TransitionTime.CreateFloatingDateRule(new DateTime(1, 1, 1, 4, 0, 0), 10, 5, DayOfWeek.Sunday));
            return TimeZoneInfo.CreateCustomTimeZone("Romania", TimeSpan.FromHours(2), "ora României", "ora României", "ora de vară a României", [change]);
        }
    }
}
