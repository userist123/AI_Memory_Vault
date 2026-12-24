using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// The list of missing sources holds two things: sources that are missing or incomplete, and notes about how a source was read when nothing is missing because of it
/// (<see cref="EvidenceGap.IsNote"/>: the fast engine stopped and Windows read the rest of the log). A note is said once, under its own heading; it is never counted
/// as a missing source and never raises an alarm. The report and the pages take both lists from here, so they say the same thing.
/// </summary>
public static class ReadingNotes
{
    public const string Heading = "De știut despre citire (nu lipsește nimic din această cauză)";
    public const int MaxShown = 10;

    /// <summary>The sources that are really missing or incomplete.</summary>
    public static IReadOnlyList<EvidenceGap> Missing(IEnumerable<EvidenceGap> gaps) => gaps.Where(g => !g.IsNote).ToList();

    /// <summary>The notes, one line each; past <see cref="MaxShown"/> the last line says how many more there are and where they all are.</summary>
    public static IReadOnlyList<string> Lines(IEnumerable<EvidenceGap> gaps)
    {
        var notes = gaps.Where(g => g.IsNote).Select(g => $"{SourceNames.Title(g.Artifact)}: {RoText.CleanPathsInText(g.Reason).TrimEnd('.')}.").Distinct(StringComparer.Ordinal).ToList();
        return notes.Count <= MaxShown ? notes : [.. notes.Take(MaxShown), $"Și încă {RoText.Count(notes.Count - MaxShown, "notă", "note")} de acest fel; toate sunt în fișierul Analysis/parsing.json al cazului."];
    }

    /// <summary>„; citit cu motorul rapid LogAnalyzer.Motor (120 de fișiere), cititorul Windows (3 fișiere)”; empty when the parser has one reader only and does not say it.</summary>
    public static string ReadBy(IEnumerable<ParseResult> results)
    {
        var readers = results.Where(p => !string.IsNullOrEmpty(p.Reader)).GroupBy(p => p.Reader, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} ({RoText.Count(g.Count(), "fișier", "fișiere")})").ToList();
        return readers.Count == 0 ? "" : "; citit cu " + string.Join(", ", readers);
    }
}
