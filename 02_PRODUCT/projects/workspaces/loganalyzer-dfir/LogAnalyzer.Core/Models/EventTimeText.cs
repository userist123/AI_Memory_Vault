using System;
using System.Globalization;

namespace LogAnalyzer.Core.Models
{
    /// <summary>A time of evidence as text: always UTC with date and zone; a missing time says so, it is never replaced by the analyst's clock.</summary>
    public static class EventTimeText
    {
        public const string Unknown = "fără oră";

        /// <summary>The same instant as UTC; a value without a kind is already UTC; a missing time stays <c>default</c> (kind UTC).</summary>
        public static DateTime ToUtc(DateTime time) =>
            time.Ticks == 0 ? DateTime.SpecifyKind(default, DateTimeKind.Utc)
            : time.Kind == DateTimeKind.Local ? time.ToUniversalTime() : DateTime.SpecifyKind(time, DateTimeKind.Utc);

        public static string Utc(DateTime time) =>
            time.Ticks == 0 ? Unknown : ToUtc(time).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
    }
}
