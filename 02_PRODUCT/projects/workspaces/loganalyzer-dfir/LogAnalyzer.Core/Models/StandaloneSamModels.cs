using System;

namespace LogAnalyzer.Core.Models
{
    /// <summary>
    /// Sumar metrici securitate bază SAM și stație standalone.
    /// </summary>
    public class StandaloneSamSummary
    {
        public int LocalAccountsCreated { get; set; }
        public int LocalAccountsDeleted { get; set; }
        public int LocalAdminGroupModifications { get; set; }
        /// <summary>Changes of the audit policy (4719) and clears of the security log (1102) that nobody planned; what Windows changes by itself is not counted.</summary>
        public int AuditPolicyTamperingCount { get; set; }
        /// <summary>The different USB storage devices (sticks, disks, phones) in the events, not the number of events.</summary>
        public int UsbStorageEventsCount { get; set; }
        /// <summary>Logons of people's accounts that hold SeDebugPrivilege or SeTcbPrivilege (4672): how often they were given, not used.</summary>
        public int HighPrivilegeAssignmentsCount { get; set; }
    }

    /// <summary>
    /// Detecție forensică pe o stație izolată / standalone fără domeniu.
    /// </summary>
    public class StandaloneSamFinding
    {
        public string FindingType { get; set; } = string.Empty;
        public string Category { get; set; } = "Local Endpoint Security";
        public string Severity { get; set; } = "Medium";
        public string TargetAccountOrResource { get; set; } = string.Empty;
        /// <summary>Empty when what was seen is ordinary work and no technique of an attack.</summary>
        public string MitreTechniqueId { get; set; } = string.Empty;
        public string SourceProcessOrDevice { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public string RemediationActionRo { get; set; } = string.Empty;
        public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    }
}
