using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>One family of evidence as the intake screen lists it: present (how many files) or missing.</summary>
public sealed record IncomingFamily(string Id, string HumanName, int Files, long Bytes)
{
    public bool Present => Files > 0;
    private static string Size(long bytes) => bytes >= 1024 * 1024 ? $"{RoText.Number(bytes / 1024.0 / 1024.0, "0.#")} MB"
        : bytes >= 1024 ? $"{RoText.Number(bytes / 1024.0, "0.#")} KB" : LogAnalyzer.Dfir.Language.RoText.Count((int)bytes, "octet", "octeți");
    public string Text => Present ? $"{HumanName}: {LogAnalyzer.Dfir.Language.RoText.Count(Files, "fișier", "fișiere")} ({Size(Bytes)})" : $"{HumanName}: lipsește";
}

/// <summary>What a folder brought from another PC contains, before anything is imported (WP18 S4, "Primește probe de la o stație", step 2).</summary>
public sealed record IncomingEvidenceScan(string Folder, IReadOnlyList<IncomingFamily> Families, IReadOnlyList<string> Importable, IReadOnlyList<string> Problems)
{
    private const int MaxNamed = 10;
    /// <summary>The files the analysis will not read: no parser takes them and they are not programs, which are read by their own triage (tester T8-1).</summary>
    public IReadOnlyList<string> Unread { get; init; } = [];
    /// <summary>Families with a parser that are absent; "Alte fișiere" is never listed as missing.</summary>
    public IReadOnlyList<string> MissingFamilies => Families.Where(f => !f.Present && f.Id is not (IncomingEvidence.OtherFamily or IncomingEvidence.OtherParsedFamily)).Select(f => f.HumanName).ToList();
    public int PresentFamilies => Families.Count(f => f.Present);
    public int OtherFiles => Families.FirstOrDefault(f => f.Id == IncomingEvidence.OtherFamily)?.Files ?? 0;
    public bool HasAnything => Importable.Count > 0;
    public string Summary => !HasAnything
        ? "Folderul nu conține fișiere."
        : $"{LogAnalyzer.Dfir.Language.RoText.Count(Importable.Count, "fișier", "fișiere")} se vor importa ca probe; lipsesc: {(MissingFamilies.Count == 0 ? "nimic" : string.Join(", ", MissingFamilies))}."
          + (OtherFiles > 0 ? $" {LogAnalyzer.Dfir.Language.RoText.Count(OtherFiles, "fișier", "fișiere")} {(OtherFiles == 1 ? "nu are" : "nu au")} un analizor dedicat: se importă oricum, cu amprentă, și se verifică cu indicatorii suspecți și regulile pe conținut." : "")
          + UnreadText;

    /// <summary>Which files will not be read and what happens with them, before anything starts; "" when there is none.</summary>
    public string UnreadText => Unread.Count == 0 ? ""
        : $" Nu {(Unread.Count == 1 ? "va fi citit" : "vor fi citite")}: {string.Join(", ", Unread.Take(MaxNamed).Select(f => $"„{Path.GetFileName(f)}”"))}"
          + (Unread.Count > MaxNamed ? $" și încă {RoText.Number(Unread.Count - MaxNamed)}" : "")
          + $"; ce scrie în {(Unread.Count == 1 ? "el" : "ele")} nu va apărea în rezultat, iar raportul o spune."
          + (Unread.Any(f => Path.GetExtension(f).Equals(".csv", StringComparison.OrdinalIgnoreCase)) ? " " + RoText.Capitalize(UnreadEvidence.CsvAdvice) + "." : "");
}

public static class IncomingEvidence
{
    public const string OtherFamily = "file";
    /// <summary>Files of no family above that a parser reads all the same (application logs, transcripts, firewall or setupapi logs, …).</summary>
    public const string OtherParsedFamily = "parsed";

    /// <summary>Families shown on the intake screen, keyed by the evidence types of <see cref="InvestigationPipeline.ImportType"/> (one rule for both).</summary>
    private static readonly (string Id, string Human, string[] Types)[] Families =
    [
        ("evtx", "Jurnale Windows (.evtx)", ["evtx"]),
        ("prefetch", "Istoricul pornirii programelor (Prefetch)", ["prefetch"]),
        ("srum", "Consumul de rețea al programelor (SRUM)", ["srum"]),
        ("pcapng", "Captură de rețea", ["pcapng"]),
        ("hives", "Registrul Windows (SYSTEM, SOFTWARE, NTUSER, UsrClass, Amcache)", ["system_hive", "software_hive", "ntuser_hive", "usrclass_hive", "amcache"]),
        ("tasks", "Activități planificate", ["task_xml"]),
        ("usn", "Jurnalul modificărilor de fișiere (USN)", ["usn_journal"]),
        ("lnk", "Scurtături și liste de documente recente", ["lnk", "jumplist_auto"]),
        ("recycle", "Metadate Coș de reciclare ($I)", ["recycle_info"]),
        ("browser", "Istoric de navigare", ["chromium_history", "firefox_places"]),
        ("localsecurity", "Politica de audit și conturi locale (auditpol, conturi, administratori)", ["auditpol_csv", "local_accounts_json", "bitlocker_volumes_json"]),
        ("userhistory", "Istoric PowerShell (PSReadLine) și fișierul hosts", ["ps_readline_history", "hosts_file"]),
        (OtherParsedFamily, "Alte jurnale și fișiere cu analizor dedicat", []),
        (OtherFamily, "Alte fișiere (inclusiv exporturi de control)", ["file"]),
    ];

    /// <summary>Lists, without copying or hashing, what the folder holds. Every file is imported, exactly as <see cref="InvestigationPipeline.Import"/> does.</summary>
    public static IncomingEvidenceScan Scan(string folder)
    {
        var counts = Families.ToDictionary(f => f.Id, _ => (Files: 0, Bytes: 0L));
        var importable = new List<string>(); var problems = new List<string>(); var unread = new List<string>();
        IncomingEvidenceScan Result() => new(folder, Families.Select(f => new IncomingFamily(f.Id, f.Human, counts[f.Id].Files, counts[f.Id].Bytes)).ToList(), importable, problems) { Unread = unread };
        if (!Directory.Exists(folder)) { problems.Add("Folderul nu există sau nu poate fi citit."); return Result(); }
        List<string> files;
        try { files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add(ErrorText.Of(ex)); return Result(); }
        foreach (var f in files)
        {
            string type;
            long size = 0;
            try { type = InvestigationPipeline.ImportType(f); size = new FileInfo(f).Length; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { problems.Add($"{f}: {ErrorText.Of(ex)}"); continue; }
            var fam = Families.FirstOrDefault(x => x.Types.Contains(type) && x.Id != OtherFamily).Id
                      // "no dedicated parser" only for what no parser of the pipeline accepts, by its type or its name
                      ?? (LogAnalyzer.Dfir.Windows.Parsers.WindowsParsers.Registry.Candidates(new LogAnalyzer.Dfir.Model.EvidenceItem
                              { EvidenceId = "", CaseId = "", Source = "", SourceType = type, StoredPath = f }).Count > 0 ? OtherParsedFamily : OtherFamily);
            var c = counts[fam]; counts[fam] = (c.Files + 1, c.Bytes + size);
            importable.Add(f);
            if (fam == OtherFamily && !UnreadEvidence.IsProgram(f)) unread.Add(f);
        }
        return Result();
    }

    public const string NotBroughtArtifact = "Surse care nu au fost aduse";

    /// <summary>
    /// What the assistant said is missing from the brought folder is said by the result too (tester T8-14). For a run over brought files only: a collection
    /// tells by itself, source by source, what it did not get. A log that gave events is there, whatever the type of its file.
    /// </summary>
    public static EvidenceGap? NotBrought(IReadOnlyCollection<EvidenceItem> evidence, IEnumerable<TimelineEvent> timeline)
    {
        if (!evidence.Any(e => e.AcquisitionMethod.Equals("imported", StringComparison.OrdinalIgnoreCase))) return null;
        var present = evidence.Select(e => e.SourceType).Concat(timeline.Select(e => e.Source).Where(IsLog).Take(1))
            .Select(t => IsLog(t) ? "evtx" : t).ToHashSet(StringComparer.Ordinal);
        static bool IsLog(string type) => type.StartsWith("EventLog:", StringComparison.Ordinal);
        var missing = Families.Where(f => f.Id is not (OtherFamily or OtherParsedFamily) && !f.Types.Any(present.Contains)).Select(f => f.Human).ToList();
        return missing.Count == 0 ? null : new EvidenceGap(NotBroughtArtifact, EvidenceStatus.NotAvailable, $"Nu sunt printre fișierele aduse: {string.Join("; ", missing)}.",
            "Ce arată numai aceste surse nu este în rezultat; lipsa unei constatări nu spune nimic despre ele", "Aceleași surse, cerute de la stația de pe care vin probele", "Numai dacă au fost păstrate");
    }
}
