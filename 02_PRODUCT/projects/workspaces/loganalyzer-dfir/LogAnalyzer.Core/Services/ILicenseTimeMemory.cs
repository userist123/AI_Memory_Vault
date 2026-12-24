using System;

namespace LogAnalyzer.Core.Services
{
    /// <summary>
    /// What the station remembers about time and licences. The application keeps it in its sealed audit (LicenseTimeRecord has the rules and the reasons);
    /// <see cref="LicenseService"/> only asks and tells. Without a memory nothing is remembered and no licence gets an own time.
    /// </summary>
    public interface ILicenseTimeMemory
    {
        /// <summary>The recorded time (UTC) the expiry of this licence is measured against, besides the clock; <see cref="DateTime.MinValue"/> when none.</summary>
        DateTime FloorFor(string licenseId);

        /// <summary>The station has met this licence before (it was activated here, or found saved here).</summary>
        bool HasSeen(string licenseId);

        /// <summary>
        /// Remembers the licence as met. With <paramref name="ownTimeFrom"/> (its signed issue date) its expiry is measured from that date on, without the times
        /// recorded before now; throws <see cref="InvalidOperationException"/> when that cannot be recorded, and the caller must then not use the licence.
        /// </summary>
        void Remember(string licenseId, DateTime? ownTimeFrom);
    }
}
