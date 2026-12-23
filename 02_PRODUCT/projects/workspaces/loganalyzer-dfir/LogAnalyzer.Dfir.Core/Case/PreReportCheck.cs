using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Registers;

namespace LogAnalyzer.Dfir.Case;

/// <summary>
/// F2: what every PDF report (investigation, control, transfer register) re-verifies immediately before it is generated, and the one line it prints on
/// page 1: counts of evidence whose SHA-256 still matches acquisition (OK), changed, missing, and those that could not be verified. A changed or missing
/// item, or a broken custody / audit chain, blocks the word "confirmat" in the report (<see cref="Unconfirm"/>): a result resting on evidence that is no
/// longer the acquired one cannot be called confirmed.
/// </summary>
public sealed record PreReportCheck(int Ok, int Changed, int Missing, int Unverified, bool Applicable, bool ChainBroken, DateTimeOffset AtUtc, string Scope)
{
    public int Total => Ok + Changed + Missing + Unverified;

    /// <summary>Transfer register: not every transfer of the register was compared, so an „OK” does not speak for the whole register.</summary>
    public bool Partial { get; init; }

    /// <summary>Reports the application saved in the case earlier: not evidence, never counted above; a changed or lost one is still said, as what it is.</summary>
    public int DocumentsChanged { get; init; }
    public int DocumentsMissing { get; init; }

    public string DocumentsNote => DocumentsChanged + DocumentsMissing == 0 ? ""
        : $" Fișiere de raport salvate anterior de aplicație în caz (nu sunt probe): {DocumentsChanged} modificate · {DocumentsMissing} lipsă.";

    /// <summary>The evidence index entries that are the application's own reports.</summary>
    public static bool IsApplicationDocument(string sourceType) => sourceType is "control_report" or "control_report_pdf";

    /// <summary>True when the report must not use "confirmat" wording.</summary>
    public bool BlocksConfirmed => Changed > 0 || Missing > 0 || ChainBroken;

    /// <summary>The result line printed on page 1 (Romanian).</summary>
    public string Line => Told($", {Scope}");

    /// <summary>
    /// The same line right under the one that names the case. The hour of a report made between midnight and two is written with both dates; with the name of the case beside them the line
    /// broke in two and pushed the end of page 1 to the next page.
    /// </summary>
    public string LineUnderTheCase => Told("");

    private string Told(string scope)
    {
        if (!Applicable)
            return $"Reverificarea probelor înainte de raport, la {CaseClock.At(AtUtc)}: nedeterminat — {Scope}.";
        var line = $"Reverificarea probelor înainte de raport, la {CaseClock.At(AtUtc)}{scope}: {Ok} OK · {Changed} modificate · {Missing} lipsă" +
                   (Unverified > 0 ? $" · {Unverified} neverificabile" : "") + (ChainBroken ? " · lanț de custodie sau audit RUPT" : "") + ".";
        if (BlocksConfirmed)
            line += " Formularea „confirmat” este blocată în acest raport: cel puțin o probă nu mai este cea achiziționată.";
        return line + DocumentsNote;
    }

    /// <summary>Re-checks every evidence item of a case through <see cref="CaseWorkspace.Recheck"/> (re-hash, chains, outputs; audited as <c>case.recheck</c>).</summary>
    public static PreReportCheck ForCase(CaseWorkspace? ws, CancellationToken ct = default)
    {
        if (ws is null) return new(0, 0, 0, 0, false, false, DateTimeOffset.UtcNow, "raport generat fără caz, nu există probe de reverificat");
        var r = ws.Recheck(ct);
        bool broken = r.Chains.Custody.Status == ChainStatus.Broken || r.Chains.Audit.Status == ChainStatus.Broken;
        var documents = ws.LoadEvidence().Where(e => IsApplicationDocument(e.SourceType)).Select(e => e.EvidenceId).ToHashSet(StringComparer.Ordinal);
        var acquired = r.Evidence.Where(e => !documents.Contains(e.EvidenceId)).ToList();
        var own = r.Evidence.Where(e => documents.Contains(e.EvidenceId)).ToList();
        var check = new PreReportCheck(
            acquired.Count(e => e.Status == EvidenceCheckStatus.Intact),
            acquired.Count(e => e.Status == EvidenceCheckStatus.Modified),
            acquired.Count(e => e.Status == EvidenceCheckStatus.Missing),
            acquired.Count(e => e.Status is EvidenceCheckStatus.NoBaseline or EvidenceCheckStatus.Unreadable),
            true, broken, r.AtUtc, $"caz {ws.Info.CaseId}")
        {
            DocumentsChanged = own.Count(e => e.Status == EvidenceCheckStatus.Modified),
            DocumentsMissing = own.Count(e => e.Status == EvidenceCheckStatus.Missing),
        };
        ws.Audit("report.precheck", check.Line);
        return check;
    }

    /// <summary>
    /// Transfer register: re-runs the content verification of the last check (declared SHA-256 against the medium) when the medium is still available.
    /// Without a previous verification or with the medium gone the line says "nedeterminat"; it never reuses the old result as if it were fresh.
    /// </summary>
    public static PreReportCheck ForTransfer(TransferVerification? last, IReadOnlyList<TransferRow> allTransfers, CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        if (last is null) return new(0, 0, 0, 0, false, false, now, "nu a fost rulată „Verifică transferul după conținut”, deci nu există sume SHA-256 de reverificat pe suport");
        if (last.Root.Length == 0 || !Directory.Exists(last.Root))
            return new(0, 0, 0, 0, false, false, now, $"suportul verificat la {CaseClock.At(last.StartedUtc)} nu mai este disponibil; conectați-l și refaceți raportul");
        var all = new TransferRegister { Rows = [.. allTransfers] }.Effective.ToList();
        var scope = all.Where(t => last.TransferNumbers.Contains(t.RegistrationNumber, StringComparer.OrdinalIgnoreCase)).ToList();
        var v = TransferVerifier.Verify(scope, all, last.Root, new TransferVerifyOptions { ReportUnlisted = false }, null, ct);
        return new(v.Count(DeclaredFileStatus.Identical), v.Count(DeclaredFileStatus.DifferentContent), v.Count(DeclaredFileStatus.NotFound),
                   v.Count(DeclaredFileStatus.SameName) + v.Count(DeclaredFileStatus.Unreadable), true, false, now,
                   $"{scope.Count} din {RoText.Count(all.Count, "transfer verificat", "transferuri verificate")}; {RoText.Count(v.Declared.Count, "fișier declarat", "fișiere declarate")}, pe suport")
        { Partial = scope.Count < all.Count };
    }

    private static readonly Regex Confirmed = new(@"(?<![\p{L}])(?<!de\s)(?<c>[Cc])onfirmat(?<s>ă|e|i|ul)?(?![\p{L}])", RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(200));

    /// <summary>Rewrites "confirmat/confirmată/confirmate" to the negative form when <see cref="BlocksConfirmed"/>; "de confirmat" (to be confirmed) and "neconfirmat" stay.</summary>
    public string Unconfirm(string text) => BlocksConfirmed ? Neutralize(text) : text;

    public static string Neutralize(string text) =>
        Confirmed.Replace(text, m => (m.Groups["c"].Value == "C" ? "Neconfirmat" : "neconfirmat") + m.Groups["s"].Value);

    /// <summary>True when the text still contains a positive "confirmat" word (tests and the report guard).</summary>
    public static bool HasConfirmedWording(string text) => Confirmed.IsMatch(text);
}
