using System;

namespace LogAnalyzer.Core.Models
{
    /// <summary>
    /// Anomalie comportamentală detectată de motorul UBA.
    /// </summary>
    public class UbaAnomalyItem
    {
        public string Username { get; set; } = string.Empty;
        public string Workstation { get; set; } = string.Empty;
        public string AnomalyType { get; set; } = string.Empty;
        public string Severity { get; set; } = "Medium";
        public string Description { get; set; } = string.Empty;
        /// <summary>Always 0: the application gives a logon no score, and no page or report shows one.</summary>
        public double RiskWeight { get; set; }
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }

    /// <summary>
    /// Activitate sesiune utilizator. Un capăt sau o durată necunoscută rămâne <c>null</c> și se afișează „necunoscut”, niciodată o valoare presupusă.
    /// </summary>
    public class EmployeeSessionActivity
    {
        public string Username { get; set; } = string.Empty;
        public string Workstation { get; set; } = string.Empty;
        public DateTime? LogonTime { get; set; }
        public DateTime? LogoffTime { get; set; }
        /// <summary>Hours between the two events of the session; null when one of them is missing.</summary>
        public double? ActiveHours { get; set; }
        /// <summary>Hours between lock and unlock events inside the session; null when the data does not show them.</summary>
        public double? LockedHours { get; set; }
        public int LockCount { get; set; }
        public int UnlockCount { get; set; }
        public string SessionStatus { get; set; } = "Necunoscută";
        /// <summary>Which events the row comes from, or which are missing.</summary>
        public string SourceNote { get; set; } = string.Empty;

        public string LogonText => Local(LogonTime) ?? "necunoscut";
        public string LogoffText => Local(LogoffTime) ?? (SessionStatus == "Deschisă" ? "sesiune deschisă" : "necunoscut");
        public string HoursText => ActiveHours?.ToString("0.00") ?? "necunoscut";
        public string LockedText => LockedHours?.ToString("0.00") ?? "necunoscut";

        private static string? Local(DateTime? t) => t is null ? null
            : (t.Value.Kind == DateTimeKind.Utc ? t.Value.ToLocalTime() : t.Value).ToString("yyyy-MM-dd HH:mm:ss 'UTC'zzz", System.Globalization.CultureInfo.InvariantCulture);
    }
}
