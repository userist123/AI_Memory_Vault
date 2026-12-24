using System.Globalization;
using System.Reflection;

namespace LogAnalyzer.Dfir.Integrity;

/// <summary>
/// Signature state of the running executable as Windows (WinVerifyTrust) sees it. The default is <see cref="Unknown"/> (not checked, or the check
/// failed). <see cref="ChainNotInstalled"/> (root missing or chain incomplete) and <see cref="Expired"/> are the only answers, besides
/// <see cref="Valid"/>, that the application's own check of the signature can complete.
/// </summary>
public enum SignatureState { Unknown = 0, Valid, Unsigned, Invalid, Untrusted, ChainNotInstalled, Expired }

/// <summary>
/// What the verifiers found: the state of the EMBEDDED signature according to Windows and, when valid, the thumbprint and name of its signer;
/// <paramref name="Embedded"/> is the application's own check (<see cref="EmbeddedSignature"/>), null when it was not made.
/// </summary>
public sealed record SignatureCheck(SignatureState State, string? SignerThumbprint = null, string SignerName = "", string Detail = "",
    EmbeddedSignatureResult? Embedded = null);

/// <summary>The default is <see cref="Refused"/>.</summary>
public enum ReleaseSignatureVerdict { Refused = 0, Allowed, NotConfigured }

/// <param name="Message">For the operator (the refusal box and the self-test report).</param>
/// <param name="DisplayText">For the identity rows of the sign-in window: only what was really checked.</param>
public sealed record ReleaseSignatureDecision(ReleaseSignatureVerdict Verdict, string Message, string DisplayText);

/// <summary>
/// Decides whether the running executable may start, from the signer thumbprints compiled into the build and the state of its own
/// Authenticode signature. Portable and pure (the verifiers are passed in). Fail closed: with an expectation compiled in, the start is allowed
/// only when the application's own check shows that an expected certificate signed exactly this file AND Windows finds the signature valid, or
/// objects only to the certificate chain (root or intermediate not installed, as on an isolated station) or to the validity period. The pinned
/// thumbprint, not the chain, is what establishes the publisher. Limit: whoever can patch the executable can also patch this check out; it
/// raises the bar and gives a signal that the installer, Windows and the operator can verify, it is not DRM.
/// </summary>
public static class ReleaseSignature
{
    /// <summary>Key of the <see cref="AssemblyMetadataAttribute"/> and name of the MSBuild property (Directory.Build.props).</summary>
    public const string MetadataKey = "LaExpectedSignerThumbprints";

    /// <summary>Process exit code of a refusal (3 = native libraries, 4 = install folder).</summary>
    public const int ExitCode = 5;

    public const string NotSignedBuildText = "versiune fără semnătură digitală: verificarea semnăturii nu este configurată";
    public const string NotConfiguredText = "verificarea semnăturii nu este configurată în acest build";
    public const string NotCheckedText = "semnătura programului nu a fost verificată: verificarea nu este configurată în acest build";
    public const string ChainNotInstalledText =
        "lanțul de încredere al certificatului nu este instalat pe această stație (obișnuit pe o stație izolată)";
    public const string ExpiredText = "certificatul sau lanțul lui este în afara perioadei de valabilitate după ceasul acestei stații";

    /// <summary>The result of the start-up check of this process; null before (or without) it.</summary>
    public static ReleaseSignatureDecision? Current { get; set; }

    public static string? ExpectedFrom(Assembly assembly) =>
        assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == MetadataKey)?.Value;

    /// <summary>Upper-case 40 hex digits, or null. Only white space and invisible format characters (copy-paste from the certificate dialog) are dropped.</summary>
    public static string? Normalize(string? thumbprint)
    {
        if (thumbprint is null) return null;
        var s = new string(thumbprint.Where(c => !char.IsWhiteSpace(c) && char.GetUnicodeCategory(c) != UnicodeCategory.Format).ToArray());
        return s.Length == 40 && s.All(char.IsAsciiHexDigit) ? s.ToUpperInvariant() : null;
    }

    /// <summary>Runs <paramref name="verify"/> on the executable; an unknown path or any exception is <see cref="SignatureState.Unknown"/>.</summary>
    public static ReleaseSignatureDecision Evaluate(string? expected, string? processPath, Func<string, SignatureCheck> verify,
        bool signatureCoversCode = true)
    {
        SignatureCheck check;
        try
        {
            check = string.IsNullOrEmpty(processPath)
                ? new(SignatureState.Unknown, Detail: "calea executabilului nu poate fi determinată")
                : verify(processPath);
        }
        catch (Exception ex)   // every failure of the check is an answer ("unknown"), never a reason to skip the decision
        {
            check = new(SignatureState.Unknown, Detail: $"verificarea a eșuat ({ex.GetType().Name})");
        }
        return Decide(expected, check, signatureCoversCode);
    }

    public static ReleaseSignatureDecision Decide(string? expected, SignatureCheck check, bool signatureCoversCode = true)
    {
        if (string.IsNullOrEmpty(expected))
        {
            // "nesemnat" only when the file was found without a signature: a signed file is not called unsigned, and neither is one that was not checked.
            var text = check.State switch { SignatureState.Unsigned => NotSignedBuildText, SignatureState.Unknown => NotCheckedText, _ => NotConfiguredText };
            return new(ReleaseSignatureVerdict.NotConfigured, text, text);
        }

        var allowed = expected.Split(';').Select(Normalize).Where(t => t is not null).ToHashSet(StringComparer.Ordinal);
        if (allowed.Count == 0) return Refuse("lista semnatarilor așteptați din acest build nu conține nicio amprentă de certificat corectă");
        var detail = check.Detail.Length > 0 ? $" ({check.Detail})" : "";
        switch (check.State)
        {
            case SignatureState.Valid or SignatureState.ChainNotInstalled or SignatureState.Expired: break;
            case SignatureState.Unsigned: return Refuse("executabilul nu are semnătură digitală" + detail);
            case SignatureState.Invalid: return Refuse("semnătura nu este validă: fișierul a fost modificat după semnare" + detail);
            case SignatureState.Untrusted: return Refuse("semnătura nu este de încredere pe această stație" + detail);
            default: return Refuse("semnătura executabilului nu a putut fi verificată" + detail);
        }
        if (check.Embedded is not { Ok: true } own)
            return Refuse("verificarea proprie a semnăturii fișierului nu a reușit"
                + (check.Embedded is { Detail.Length: > 0 } failed ? $" ({failed.Detail})" : ""));
        const string otherSigner = "executabilul este semnat cu alt certificat decât cel al editorului";
        if (Normalize(own.SignerThumbprint) is not { } signer || !allowed.Contains(signer)) return Refuse(otherSigner);
        if (check.State == SignatureState.Valid && (Normalize(check.SignerThumbprint) is not { } windows || !allowed.Contains(windows)))
            return Refuse(otherSigner);
        if (!signatureCoversCode)
            return Refuse("codul aplicației se află în fișiere separate, pe care semnătura executabilului nu le acoperă");

        var name = check.SignerName.Length > 0 ? check.SignerName : own.SignerName;
        var by = name.Length > 0 ? $"{name} ({signer})" : signer;
        if (check.State == SignatureState.Valid)
            return new(ReleaseSignatureVerdict.Allowed, $"semnătură verificată la pornire, semnatar {by}",
                $"verificată la pornire: semnat de {(name.Length > 0 ? name : signer)}");
        var chain = check.State == SignatureState.Expired ? ExpiredText : ChainNotInstalledText;
        var pinned = $"programul este cel semnat cu certificatul editorului (amprenta {signer}); {chain}";
        return new(ReleaseSignatureVerdict.Allowed, $"semnătură verificată la pornire: {pinned}", $"verificată la pornire: {pinned}");
    }

    /// <summary>The line of the self-test report.</summary>
    public static string CheckLine(ReleaseSignatureDecision decision)
    {
        var message = decision.Message.Replace('\r', ' ').Replace('\n', ' ');
        return decision.Verdict switch
        {
            ReleaseSignatureVerdict.Allowed => $"CHECK release-signature: ok {message}",
            ReleaseSignatureVerdict.NotConfigured => $"CHECK release-signature: not-configured {message}",
            _ => $"CHECK release-signature: REFUSED (exit {ExitCode}) {message}",
        };
    }

    private static ReleaseSignatureDecision Refuse(string reason) => new(ReleaseSignatureVerdict.Refused,
        $"Aplicația nu pornește: {reason}. Nu folosiți această copie; reinstalați din pachetul original al editorului.",
        "refuzată: " + reason);
}
