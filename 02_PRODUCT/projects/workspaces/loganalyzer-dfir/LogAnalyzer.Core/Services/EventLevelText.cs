namespace LogAnalyzer.Core.Services
{
    /// <summary>The Romanian name of an event level, as the event grids show it; any other word is kept.</summary>
    public static class EventLevelText
    {
        public static string Romanian(string? level) => (level ?? "").Trim().ToLowerInvariant() switch
        {
            "information" or "informational" => "Informativ",
            "warning" => "Avertisment",
            "error" => "Eroare",
            "critical" => "Critic",
            "verbose" => "Detaliat",
            _ => level ?? "",
        };
    }
}
