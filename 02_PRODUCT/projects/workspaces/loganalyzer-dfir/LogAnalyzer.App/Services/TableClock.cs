using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using LogAnalyzer.Dfir.Language;

namespace LogAnalyzer.UI.Services
{
    /// <summary>The clock of the times in the tables („Setări”, „Ora din tabele”). It changes what a table shows, never a report or an exported file.</summary>
    public enum ClockChoice { Romania, Utc }

    /// <summary>The one chosen clock and the headers that name it. A header binds to <c>[Ora]</c> and follows a change at once.</summary>
    public sealed class TableClock : INotifyPropertyChanged
    {
        public static TableClock Instance { get; } = Create();

        /// <summary>The texts made outside the tables follow the same choice (<see cref="StationClock.Shown"/>).</summary>
        private static TableClock Create()
        {
            var clock = new TableClock();
            StationClock.Chosen = (moment, format) => $"{clock.Format(moment, format)} ({clock.Name})";
            return clock;
        }

        /// <summary>The Romanian zone of this computer; where Windows has none, the same rule written here.</summary>
        public static TimeZoneInfo Romania => StationClock.Romania;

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

        internal static TimeZoneInfo FindRomania(params string[] ids) => StationClock.Find(ids);
    }
}
