using System;
using System.Globalization;

namespace LogAnalyzer.Infrastructure.Services
{
    /// <summary>
    /// How event times are kept in the working database: always UTC, ISO 8601 with "Z", so the text order is the time order (also across the repeated hour
    /// at the end of daylight-saving time). Older versions wrote the station's local time with its offset (or no offset at all); <see cref="Read"/> accepts
    /// those too. A missing time (<c>default</c>) stays missing.
    /// </summary>
    public static class StoredTime
    {
        /// <summary>The same instant as UTC. A value without a kind is taken as already being UTC.</summary>
        public static DateTime ToUtc(DateTime value)
        {
            if (value.Ticks == 0) return default;
            return value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc);
        }

        public static string Write(DateTime value) =>
            DateTime.SpecifyKind(ToUtc(value), DateTimeKind.Utc).ToString("o", CultureInfo.InvariantCulture);

        /// <summary>The stored instant as the application's model carries it (local time, as before); <c>default</c> when the text is empty or not a date.</summary>
        public static DateTime Read(string? stored)
        {
            if (!DateTime.TryParse(stored, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) || t.Year <= 1) return default;
            return t.Kind == DateTimeKind.Local ? t : DateTime.SpecifyKind(t, DateTimeKind.Utc).ToLocalTime();
        }
    }
}
