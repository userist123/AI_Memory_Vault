using System.Globalization;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Registers;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// What the application says about the unit's record of media. The signed media register is switched off by default (<see cref="MediaRegisterFeature"/>):
/// then no sentence sends the reader to a register the application does not show; it says why it cannot tell and what a person can compare.
/// </summary>
public static class MediaWording
{
    /// <summary>True when the register texts apply: the feature is on, or a register with rows was really supplied to this analysis.</summary>
    public static bool RegisterInUse(MediaRegister? supplied = null) => MediaRegisterFeature.Enabled || supplied is { IsDefined: true };

    public static string Pick(string withRegister, string without, MediaRegister? supplied = null) => RegisterInUse(supplied) ? withRegister : without;

    public const string UnknownRecord = "aplicația nu cunoaște evidența suporturilor ținută de unitate";
    public const string CompareBySerial = "Comparați seria stick-ului cu evidența suporturilor ținută de unitate (pe hârtie sau în sistemul unității).";

    public static string SystemZoneLabel => Pick("Zona sistemului analizat (pentru compararea cu registrul de medii):", "Zona sistemului analizat (declarată de operator):");
}

/// <summary>A time with seconds on the clock of the case, for rows of evidence: "2026-10-11 14:05:07 (UTC 11:05:07)", or "… UTC" when the zone is UTC.</summary>
public static class CaseSeconds
{
    public static string At(DateTimeOffset? t)
    {
        if (t is not { } time) return "ora necunoscută";
        var zone = CaseClock.Zone;
        var utc = time.ToUniversalTime();
        if (zone.BaseUtcOffset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime) return utc.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC";
        var local = CaseClock.Local(time);
        var day = local.Date == utc.Date ? "" : utc.ToString("yyyy-MM-dd ", CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"{local:yyyy-MM-dd HH:mm:ss} (UTC {day}{utc:HH:mm:ss})");
    }
}
