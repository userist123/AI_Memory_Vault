namespace LogAnalyzer.Dfir.Windows.Audit;

public static partial class ControlEvaluator
{
    /// <summary>What Microsoft recommends for the shortest password: „Minimum password length” is 14 in its security baseline for Windows, as in STIG WN11-AC-000035 and in CIS 1.1.4.</summary>
    internal const int RecommendedPasswordLength = 14;

    /// <summary>
    /// Checks P01 (the station) and DM30 (the domain) ask for 12 characters (owner decision). Below the recommendation the result says both numbers, so that a CONFORM at 12 or 13 is not read as if nobody asked for more.
    /// The baseline is named, because the general Microsoft page of this policy speaks of 8 or more.
    /// </summary>
    internal static string PasswordLengthAdvice(int minLength) =>
        minLength >= RecommendedPasswordLength ? ""
        : (minLength >= 12 ? " Minimul cerut este 12; recomandarea" : " Recomandarea") + $" Microsoft (linia de bază de securitate) este {RecommendedPasswordLength}.";
}
