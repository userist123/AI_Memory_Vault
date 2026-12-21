using System.Globalization;
using System.Reflection;

namespace LogAnalyzer.Dfir.Integrity;

/// <summary>Signature state of the running executable. The default is <see cref="Unknown"/> (not checked, or the check failed).</summary>
public enum SignatureState { Unknown = 0, Valid, Unsigned, Invalid, Untrusted }

/// <summary>What the verifier found: the state of the EMBEDDED signature and, when valid, the thumbprint and name of its signer.</summary>
public sealed record SignatureCheck(SignatureState State, string? SignerThumbprint = null, string SignerName = "", string Detail = "");

/// <summary>The default is <see cref="Refused"/>.</summary>
public enum ReleaseSignatureVerdict { Refused = 0, Allowed, NotConfigured }

/// <param name="Message">For the operator (the refusal box and the self-test report).</param>
/// <param name="DisplayText">For the identity rows of the sign-in window: only what was really checked.</param>
public sealed record ReleaseSignatureDecision(ReleaseSignatureVerdict Verdict, string Message, string DisplayText);

/// <summary>
/// Decides whether the running executable may start, from the signer thumbprints compiled into the build and the state of its own
/// Authenticode signature. Portable and pure (the Windows verifier is passed in). Fail closed: with an expectation compiled in, only a
/// valid embedded signature by an expected signer is allowed. Limit: whoever can patch the executable can also patch this check out; it
/// raises the bar and gives a signal that the installer, Windows and the operator can verify, it is not DRM.
/// </summary>
public static class ReleaseSignature
{
    /// <summary>Key of the <see cref="AssemblyMetadataAttribute"/> and name of the MSBuild property (Directory.Build.props).</summary>
    public const string MetadataKey = "LaExpectedSignerThumbprints";

    /// <summary>Process exit code of a refusal (3 = native libraries, 4 = install folder).</summary>
    public const int ExitCode = 5;

    public const string NotSignedBuildText = "build nesemnat: verificarea semnăturii nu este configurată";
    public const string NotConfiguredText = "verificarea semnăturii nu este configurată în acest build";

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
            // "nesemnat" only when the file was not found signed; a signed file without an expectation is not called unsigned.
            var text = check.State is SignatureState.Unsigned or SignatureState.Unknown ? NotSignedBuildText : NotConfiguredText;
            return new(ReleaseSignatureVerdict.NotConfigured, text, text);
        }

        var allowed = expected.Split(';').Select(Normalize).Where(t => t is not null).ToHashSet(StringComparer.Ordinal);
        if (allowed.Count == 0) return Refuse("lista semnatarilor așteptați din acest build nu conține nicio amprentă de certificat corectă");
        var detail = check.Detail.Length > 0 ? $" ({check.Detail})" : "";
        switch (check.State)
        {
            case SignatureState.Valid: break;
            case SignatureState.Unsigned: return Refuse("executabilul nu are semnătură digitală" + detail);
            case SignatureState.Invalid: return Refuse("semnătura nu este validă: fișierul a fost modificat după semnare" + detail);
            case SignatureState.Untrusted: return Refuse("semnătura nu este de încredere pe această stație" + detail);
            default: return Refuse("semnătura executabilului nu a putut fi verificată" + detail);
        }
        if (Normalize(check.SignerThumbprint) is not { } signer || !allowed.Contains(signer))
            return Refuse("executabilul este semnat cu alt certificat decât cel al editorului");
        if (!signatureCoversCode)
            return Refuse("codul aplicației se află în fișiere separate, pe care semnătura executabilului nu le acoperă");

        var by = check.SignerName.Length > 0 ? $"{check.SignerName} ({signer})" : signer;
        return new(ReleaseSignatureVerdict.Allowed, $"semnătură verificată la pornire, semnatar {by}",
            $"verificată la pornire: semnat de {(check.SignerName.Length > 0 ? check.SignerName : signer)}");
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
