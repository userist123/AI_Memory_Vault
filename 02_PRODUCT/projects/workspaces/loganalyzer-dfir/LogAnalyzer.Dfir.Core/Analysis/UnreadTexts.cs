using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>The line of the result about the events whose text the rules could not judge (too slow to read, or longer than what is read).</summary>
public static class UnreadTexts
{
    private const int Named = 10;

    public static EvidenceGap? Gap(IEnumerable<TimelineEvent> unread)
    {
        var all = unread.Distinct().ToList();
        if (all.Count == 0) return null;
        var names = string.Join(", ", all.Take(Named).Select(e => $"{e.Source} {(e.Locator.Length > 0 ? e.Locator : e.EventId)}"));
        if (all.Count > Named) names += $", și încă {all.Count - Named}";
        return new EvidenceGap("Texte necitite de reguli", EvidenceStatus.Partial,
            $"{RoText.Count(all.Count, "eveniment are", "evenimente au")} texte pe care regulile nu le-au putut citi în timp sau în întregime: {names}.",
            "Constatările despre aceste texte pot lipsi", "Citiți textul acestor evenimente în cronologie", "Manual");
    }
}
