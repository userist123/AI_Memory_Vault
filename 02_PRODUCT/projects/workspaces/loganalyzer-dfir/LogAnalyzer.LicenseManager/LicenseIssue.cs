using System.Globalization;
using LogAnalyzer.Core.Services;

namespace LogAnalyzer.LicenseManager;

public enum ExpiryPreset { Trial30Days, OneYear, TwoYears, Custom }

/// <summary>A right as the seller sees it: the licence name, the Romanian label, whether the module may carry it and whether it is ticked at first.</summary>
public sealed record FeatureChoice(string Id, string Label, bool Allowed, bool ByDefault);

/// <summary>The rules of the License Manager, free of the window so that they can be tested.</summary>
public static class LicenseIssue
{
    public static DateTime? Expiry(ExpiryPreset preset, DateTime? custom, DateTime todayUtc, out string error)
    {
        error = "";
        var today = todayUtc.Date;
        switch (preset)
        {
            case ExpiryPreset.Trial30Days: return today.AddDays(30);
            case ExpiryPreset.OneYear: return today.AddYears(1);
            case ExpiryPreset.TwoYears: return today.AddYears(2);
            default:
                if (custom is { } d && d.Date > today) return d.Date;
                error = "Alegeți o dată de expirare din viitor.";
                return null;
        }
    }

    /// <summary>Null when the licence may be issued, otherwise the reason in Romanian.</summary>
    public static string? Problem(string hardwareId, string holder, string module, IReadOnlyCollection<string> features)
    {
        if (!LicenseService.IsHardwareId(hardwareId))
            return "Hardware ID invalid: trebuie să aibă exact 16 caractere hexazecimale, așa cum apare în fereastra de activare a aplicației.";
        if (holder.Trim().Length == 0 || holder.Trim().Length > LicenseService.MaxHolderLength)
            return $"Titularul este obligatoriu (1–{LicenseService.MaxHolderLength} caractere).";
        if (holder.Trim().Any(char.IsControl)) return "Titularul conține caractere de control (de exemplu tabulator sau rând nou); scrieți-l din nou.";
        if (!LicenseFeatures.IsKnownModule(module)) return "Alegeți modulul.";
        if (features.Count == 0) return "Alegeți cel puțin un drept.";
        return null;
    }

    /// <summary>
    /// Whether a licence signed with the key of <paramref name="publicKey"/> can be accepted by the application built with the same sources as this
    /// License Manager. <c>Trusted</c> false = a warning the seller must see; <c>Text</c> always names the key.
    /// </summary>
    public static (bool Trusted, string Text) KeyNotice(string publicKey, IReadOnlyList<string> embeddedPublicKeys)
    {
        var id = "Amprenta cheii folosite: " + LogAnalyzer.Dfir.Reporting.ReportSignature.KeyId(publicKey) + ".";
        if (embeddedPublicKeys.Count == 0)
            return (false, id + " ATENȚIE: acest Manager Licențe este construit fără nicio cheie publică de licență, deci nu poate verifica dacă aplicația livrată acceptă această cheie.");
        return embeddedPublicKeys.Any(k => string.Equals(k.Trim(), publicKey.Trim(), StringComparison.Ordinal))
            ? (true, id + " Cheia este printre cele compilate în această versiune LogAnalyzer.")
            : (false, id + " ATENȚIE: cheia NU este printre cele compilate în această versiune LogAnalyzer; aplicația construită din ea va refuza licența.");
    }

    /// <summary>Warns when this computer's date is before the last licence in the register: the issue date written in the licence would be wrong.</summary>
    public static string? ClockNotice(IEnumerable<DateTime> issuedUtc, DateTime nowUtc)
    {
        var last = issuedUtc.Select(d => d.ToUniversalTime()).DefaultIfEmpty(DateTime.MinValue).Max();
        return nowUtc.Date < last.Date
            ? string.Create(CultureInfo.InvariantCulture, $"ATENȚIE: data acestui calculator ({nowUtc:yyyy-MM-dd}) este înaintea ultimei licențe din registru ({last:yyyy-MM-dd}); data emiterii scrisă în licență ar fi greșită. Verificați ceasul.")
            : null;
    }

    public static IReadOnlyList<FeatureChoice> Choices(string module) =>
        LicenseFeatures.All.Select(f => new FeatureChoice(f, LicenseFeatures.DisplayName(f), LicenseFeatures.IsAllowedFor(module, f),
            LicenseFeatures.IssueDefaultFor(module).Contains(f))).ToList();

    public static string Summary(string module, string hardwareId, string holder, IEnumerable<string> features, DateTime expiry) =>
        string.Create(CultureInfo.InvariantCulture, $"modul {module}, Hardware ID {hardwareId}, titular {holder}, valabilă până la {expiry:yyyy-MM-dd} inclusiv (UTC), drepturi: ") +
        string.Join("; ", features.Select(LicenseFeatures.DisplayName));
}
