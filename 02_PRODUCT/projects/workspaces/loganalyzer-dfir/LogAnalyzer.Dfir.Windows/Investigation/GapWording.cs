using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// What a missing source means, told from what the collector itself reported: it does not exist on this station, or it exists and could not be read.
/// An alternative is named only when there is one; „run as administrator” is never proposed to a run that already was one.
/// A source the profile did not ask for is not collected and has no gap.
/// </summary>
public static class GapWording
{
    // the collectors' own words for „there is nothing of this kind here”
    private static readonly string[] Absent =
        ["indisponibil pe acest sistem", "nu există", "Niciun suport extern", "folderul există, dar este gol", "jurnalizarea firewall-ului"];

    // …which never count when the same line says that reading failed
    private static readonly string[] Unread = ["necopiat", "nu a putut", "refuzat", "eșuat", "timp depășit"];

    public static bool DoesNotExistHere(IReadOnlyList<string> errors) => errors.Count > 0 && errors.All(e =>
        Absent.Any(a => e.Contains(a, StringComparison.OrdinalIgnoreCase)) && !Unread.Any(u => e.Contains(u, StringComparison.OrdinalIgnoreCase)));

    public static EvidenceGap Of(string source, EvidenceStatus status, IReadOnlyList<string> errors, bool requiresElevation, bool elevated)
    {
        bool whole = status is EvidenceStatus.NotAvailable or EvidenceStatus.Failed;
        var reason = string.Join("; ", errors.Take(8));
        var shown = whole ? status : EvidenceStatus.Partial;
        if (DoesNotExistHere(errors))
            return new EvidenceGap(source, shown, reason,
                whole ? "Sursa nu există pe această stație (sau stația nu o ține), deci nu are ce analiza" : "O parte din surse nu există pe această stație (sau stația nu le ține)",
                "", "Nu se aplică");
        var impact = whole ? "Sursa nu a putut fi citită și lipsește din analiză; motivul este cel de mai sus" : "O parte din surse nu a putut fi citită; motivul este cel de mai sus";
        var alternative = !elevated && (requiresElevation || !whole) ? "Rulare ca administrator sau import manual al probei" : "Import manual al probei";
        return new EvidenceGap(source, shown, reason, impact, alternative, elevated ? "Posibil" : "Cu drepturi de administrator");
    }
}
