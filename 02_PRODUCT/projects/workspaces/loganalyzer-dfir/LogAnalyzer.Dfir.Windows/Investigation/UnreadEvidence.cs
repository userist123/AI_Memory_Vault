using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Integrity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// The brought files the analysis did not read (tester T8-1: a report said „Nu s-a constatat nimic” about a case in which four files of five had never been
/// opened). They are in the case, copied and hashed; what is written in them is not in the result. One gap says how many, which, why and what to do with
/// each, and everything that sums up a result asks here before it says that nothing was found.
/// </summary>
public static class UnreadEvidence
{
    public const string Artifact = "Fișiere aduse, dar necitite";
    private const int MaxNamed = 20, MaxName = 80;

    /// <summary>What to do with an export of the Event Viewer: the page that reads it.</summary>
    public const string CsvAdvice = "pentru un export CSV folosiți pagina „Jurnale Windows (EVTX)” → „Încarcă jurnale Windows”";

    private static readonly string[] Archives = [".zip", ".7z", ".rar", ".cab", ".tar", ".gz", ".tgz", ".xz"];
    private static readonly string[] MemoryImages = [".raw", ".mem", ".dmp", ".vmem", ".lime"];
    private static readonly string[] DiskImages = [".e01", ".ex01", ".dd", ".img", ".iso", ".vhd", ".vhdx", ".vmdk"];

    /// <summary>Why this file is not read and what to do with it: one sentence that fits one file and several.</summary>
    private static string Why(string name, long size)
    {
        if (size == 0) return "fără conținut (0 octeți); copiați din nou de la sursă";
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext == ".csv") return "investigația citește jurnalele Windows ca .evtx; " + CsvAdvice;
        if (ext == ".evt") return "format vechi de jurnal (.evt); deschideți în Vizualizatorul de evenimente, salvați ca .evtx și aduceți copia";
        if (Archives.Contains(ext)) return "investigația nu deschide arhive; dezarhivați și adăugați fișierele dinăuntru";
        if (MemoryImages.Contains(ext)) return "investigația nu citește imagini de memorie; pentru ele este secțiunea „Memorie (Volatility)” a cazului";
        if (DiskImages.Contains(ext)) return "investigația nu deschide imagini de disc; montați imaginea doar pentru citire și adăugați fișierele din ea";
        return "aplicația nu are un cititor pentru acest tip de fișier; deschideți separat, cu programul potrivit";
    }

    private const string ReadingFailed = "citirea a eșuat; motivul este în rândul cu numele fișierului";

    /// <summary>A Windows program has no parser of events, but it is read (never run) by the triage of programs.</summary>
    internal static bool IsProgram(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var head = new byte[64];
            if (fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false) < head.Length || head[0] != 'M' || head[1] != 'Z') return false;
            int pe = BitConverter.ToInt32(head, 60);
            if (pe < 64 || pe > fs.Length - 24) return false;
            fs.Position = pe;
            return fs.ReadByte() == 'P' && fs.ReadByte() == 'E' && fs.ReadByte() == 0 && fs.ReadByte() == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>The transaction log of a hive that is in the case too: it is applied to a copy of the hive, not read by itself.</summary>
    private static bool IsLogOfHive(EvidenceItem e, IReadOnlyList<EvidenceItem> all) =>
        Path.GetExtension(e.OriginalPath).ToUpperInvariant() is ".LOG1" or ".LOG2"
        && all.Any(h => h.EvidenceId != e.EvidenceId && h.SourceType != "file" && h.OriginalPath.Equals(e.OriginalPath[..^5], StringComparison.OrdinalIgnoreCase));

    /// <summary>The gap of the brought files that were not read; null when every one of them was.</summary>
    public static EvidenceGap? Gap(CaseWorkspace ws, IReadOnlyCollection<ParseResult> parsing)
    {
        var all = ws.LoadEvidence();
        var brought = all.Where(e => e.AcquisitionMethod.Equals("imported", StringComparison.OrdinalIgnoreCase)).ToList();
        var results = parsing.ToLookup(p => p.EvidenceId, StringComparer.Ordinal);
        var unread = new List<(string Name, string Why)>();
        foreach (var e in brought)
        {
            var file = e.OriginalName.Length > 0 ? e.OriginalName : Path.GetFileName(e.StoredPath);
            var name = EvidenceQuote.Truncate(file, MaxName);
            var of = results[e.EvidenceId].ToList();
            if (of.Count > 0 && of.All(p => p.Status is EvidenceStatus.Failed or EvidenceStatus.NotAvailable)) unread.Add((name, ReadingFailed));
            else if (e.SourceType == "file" && of.All(p => p.Status == EvidenceStatus.SkippedByDesign) && !IsLogOfHive(e, all)
                     && !(ws.TryFullPath(e.StoredPath, out var full) && IsProgram(full)))
                unread.Add((name, Why(file, e.Size)));
        }
        if (unread.Count == 0) return null;
        // the short report prints only the impact: it carries the number too
        var total = RoText.Count(brought.Count, "fișier", "fișiere");
        var count = unread.Count < brought.Count ? $"{RoText.Number(unread.Count)} din cele {total} aduse {(unread.Count == 1 ? "nu a fost citit" : "nu au fost citite")}"
            : brought.Count == 1 ? "Singurul fișier adus nu a fost citit" : $"Niciunul din cele {total} aduse nu a fost citit";
        return new EvidenceGap(Artifact, unread.Count == brought.Count ? EvidenceStatus.NotAvailable : EvidenceStatus.Partial, Reason(unread, brought.Count),
            $"{count}: lipsa unei constatări nu spune nimic despre ce scrie în {(unread.Count == 1 ? "el" : "ele")}",
            "Aceleași date într-un format pe care investigația îl citește, sau pagina ori programul numit la fiecare fișier", "Da");
    }

    private static string Reason(IReadOnlyList<(string Name, string Why)> unread, int brought)
    {
        var sentence = unread.Count < brought
            ? $"{RoText.Number(unread.Count)} din cele {RoText.Count(brought, "fișier", "fișiere")} aduse {(unread.Count == 1 ? "este în caz, dar nu a fost citit" : "sunt în caz, dar nu au fost citite")}"
            : brought == 1 ? "Singurul fișier adus este în caz, dar nu a fost citit"
            : $"Niciunul din cele {RoText.Count(brought, "fișier", "fișiere")} aduse nu a fost citit, deși sunt toate în caz";
        var named = unread.Take(MaxNamed).GroupBy(u => u.Why, StringComparer.Ordinal)
            .Select(g => $"{string.Join(", ", g.Select(u => $"„{u.Name}”"))}: {g.Key}.");
        var more = unread.Count > MaxNamed ? $" Și încă {RoText.Number(unread.Count - MaxNamed)}; toate sunt în Analysis/parsing.json." : "";
        return $"{sentence}. {string.Join(" ", named)}{more}";
    }

    /// <summary>„4 din cele 5 fișiere aduse sunt în caz, dar nu au fost citite”; "" when every brought file was read. Taken from the gap, so a case opened later says the same.</summary>
    public static string Sentence(IEnumerable<EvidenceGap> gaps)
    {
        var reason = gaps.FirstOrDefault(g => g.Artifact == Artifact)?.Reason ?? "";
        int end = reason.IndexOf(". ", StringComparison.Ordinal);
        return end > 0 ? reason[..end] : reason.TrimEnd('.');
    }

    /// <summary>What a report over unread files says in place of „Nu s-a constatat nimic”; null when every brought file was read.</summary>
    public static string? Verdict(IEnumerable<EvidenceGap> gaps) => Sentence(gaps) is { Length: > 0 } s
        ? $"Nu se poate spune că nu s-a întâmplat nimic: {Inside(s)}. În ce s-a citit nu există nicio constatare." : null;

    /// <summary>What it says in place of „nu este nevoie de o acțiune urgentă”; null when every brought file was read.</summary>
    public static string? Meaning(IEnumerable<EvidenceGap> gaps) => Sentence(gaps) is { Length: > 0 }
        ? "Nu se poate spune dacă este nevoie de o acțiune urgentă: întâi trebuie citite și celelalte fișiere aduse. Care sunt și cum se citesc scrie la „Surse lipsă sau incomplete”." : null;

    /// <summary>The state of a run that left brought files unread: it is not a complete one, and the reason says how many.</summary>
    internal static (OperationState State, string Reason) Limit(OperationState state, string reason, IEnumerable<EvidenceGap> gaps)
    {
        if (Sentence(gaps) is not { Length: > 0 } s) return (state, reason);
        return state == OperationState.Completed
            ? (OperationState.Partial, $"Analiza s-a încheiat fără tot ce s-a adus: {Inside(s)}. Aceasta nu verifică constatările.")
            : (state, $"{reason} {s}.");
    }

    private static string Inside(string sentence) => char.ToLowerInvariant(sentence[0]) + sentence[1..];
}
