using System;

namespace LogAnalyzer.Core.Models
{
    /// <summary>
    /// The one invariant value of <see cref="ParsedEvent.Level"/>. Windows translates <c>LevelDisplayName</c> ("Eroare", "Warnung"), so a parser
    /// takes the numeric level (<see cref="FromNumber"/>); names already stored or given by other sources are brought to the same value
    /// (<see cref="Canonical"/>). Audit success / failure is not a level: Security events carry level 0 (Information) and keywords.
    /// </summary>
    public static class EventLevels
    {
        public const string Critical = "Critical", Error = "Error", Warning = "Warning", Information = "Information", Verbose = "Verbose";

        /// <summary>1 Critical, 2 Error, 3 Warning, 4 and 0 Information, 5 Verbose; other numbers as they are; no number = "".</summary>
        public static string FromNumber(byte? level) => level switch
        {
            null => "",
            1 => Critical,
            2 => Error,
            3 => Warning,
            0 or 4 => Information,
            5 => Verbose,
            _ => level.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),
        };

        /// <summary>An English, Romanian or German level name as the invariant value; any other word is kept.</summary>
        public static string? Canonical(string? name) => name?.Trim().ToLowerInvariant() switch
        {
            "critical" or "critic" or "kritisch" => Critical,
            "error" or "eroare" or "fehler" => Error,
            "warning" or "avertisment" or "avertizare" or "warnung" => Warning,
            "information" or "informational" or "info" or "informativ" or "informații" or "informaţii" or "informationen" or "logalways" or "0" => Information,   // EvtxECmd writes level 0 as „LogAlways”
            "verbose" or "detaliat" or "ausführlich" => Verbose,
            _ => name,
        };
    }
}
