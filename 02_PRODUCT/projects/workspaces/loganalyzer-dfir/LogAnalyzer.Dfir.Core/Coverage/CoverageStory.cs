namespace LogAnalyzer.Dfir.Coverage;

/// <summary>The coverage matrix for a reader who is not a specialist: what was read, what is missing and what that means. The names are those of the matrix.</summary>
public static class CoverageStory
{
    /// <param name="windows">The last installation or update of Windows: what it rebuilt is missing from before it, and that is said here too.</param>
    public static List<string> Lines(CoverageMatrix m, LogAnalyzer.Dfir.Analysis.WindowsRefresh? windows = null)
    {
        var lines = new List<string>();
        if (m.Overall == OverallCoverage.Unknown)
        {
            lines.Add("Nu se știe ce s-a citit în acest caz: nu există probe, colectări sau citiri înregistrate. Lipsa unei constatări nu arată nimic.");
            return lines;
        }
        void Group(string lead, CoverageState state)
        {
            var names = m.Rows.Where(r => r.State == state).Select(r => r.HumanFamily).ToList();
            if (names.Count > 0) lines.Add($"{lead} ({names.Count}): {string.Join("; ", names)}.");
        }
        Group("Citite", CoverageState.Collected);
        Group("Citite doar în parte", CoverageState.Partial);
        Group("Nu s-au putut obține sau citi", CoverageState.Unavailable);
        Group("Nu au fost colectate sau aduse în caz", CoverageState.NotCollected);
        if (m.Rows.FirstOrDefault(r => r.State == CoverageState.NotCollected && r.Reason == CoverageMatrix.LogRowsElsewhere) is { } logs) lines.Add(logs.Reason);
        Group("Aplicația nu le poate citi", CoverageState.NotSupported);
        lines.Add(m.Gaps.Count > 0
            ? "Ce înseamnă: despre ce era în sursele citite în parte, neobținute sau neaduse nu se poate spune tot; lipsa unei constatări nu arată că nu s-a întâmplat."
            : "Ce înseamnă: tot ce aplicația poate citi din acest caz a fost citit; aceasta nu înseamnă că stația este „curată”.");
        if (windows is { IsSupported: true }) lines.Add(windows.Because("jurnalele, fișierele Prefetch, setupapi.dev.log, cheile dispozitivelor USB și evidența activităților planificate"));
        return lines;
    }
}
