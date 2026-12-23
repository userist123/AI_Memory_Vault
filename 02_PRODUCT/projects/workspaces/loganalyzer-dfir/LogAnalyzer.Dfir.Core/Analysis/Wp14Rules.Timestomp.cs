using LogAnalyzer.Dfir.FileSystem;
using LogAnalyzer.Dfir.Model;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// NTFS-TIMESTOMP (T1070.006): the creation times of a file look changed after the file was created. Decided by <see cref="NtfsTimestomp"/> (shared with AF08).
/// High = the USN journal confirms it; Medium = only the $MFT shows it. A file name is always shown through <see cref="MftParser.SafeText"/>.
/// </summary>
public static partial class Wp14Rules
{
    internal const string TimestompRuleId = "NTFS-TIMESTOMP";
    internal const int TimestompFindingCap = 50;

    internal static void TimestompFindings(Ctx c, List<Finding> o)
    {
        var hits = NtfsTimestomp.Detect(c.Events);
        if (hits.Count == 0) return;
        var (bursts, single) = NtfsTimestomp.Bursts(hits);
        // a file that is not like the rest of its burst is not explained by the burst: it is told on its own
        var apart = new List<NtfsTimestomp.Hit>();
        for (int i = bursts.Count - 1; i >= 0; i--)
        {
            var outliers = BurstOutliers(bursts[i].Hits, c.Events, o);
            if (outliers.Count == 0) continue;
            apart.AddRange(outliers);
            var others = bursts[i].Hits.Except(outliers).ToList();
            if (others.Count == 0) bursts.RemoveAt(i);
            else bursts[i] = new NtfsTimestomp.Burst(bursts[i].Folder, others);
        }
        // Whoever changes the hours of a file may change those of many others too, to hide it behind them. So each kind has its own places: what the change journal confirms (first run on a Windows 11
        // desktop: the only confirmed file of 361 was left out by one cap for all), what a burst does not explain (review R25: 50 confirmed text files pushed out such a program), and the programs
        // outside every burst. The other files get the places that remain; in each kind the programs come first, and what is left out is named.
        const int cap = TimestompFindingCap;
        var confirmed = ProgramsFirst(single.Where(h => h.Level == NtfsTimestomp.Level.High));
        var unconfirmed = single.Where(h => h.Level != NtfsTimestomp.Level.High).ToLookup(h => IsProgram(h.Path));
        List<NtfsTimestomp.Hit> programs = ProgramsFirst(unconfirmed[true]), files = [.. unconfirmed[false]];
        apart = ProgramsFirst(apart.OrderBy(h => h.Path, StringComparer.Ordinal));
        List<NtfsTimestomp.Hit> told = [.. confirmed.Take(cap), .. apart.Take(cap), .. programs.Take(cap)];
        int room = Math.Max(0, cap - told.Count);
        told.AddRange(files.Take(room));
        foreach (var h in told) o.Add(TimestompFinding(c, h));
        foreach (var b in bursts) o.Add(TimestompBurstFinding(c, b));
        if (confirmed.Count > cap) o.Add(TimestompRest(c, told.Count, confirmed[cap..], confirmed: true));
        if (ProgramsFirst([.. apart.Skip(cap), .. programs.Skip(cap), .. files.Skip(room)]) is { Count: > 0 } rest) o.Add(TimestompRest(c, told.Count, rest, confirmed: false));
    }

    /// <summary>What the caps leave out: counted, the first of them named; the confirmed ones in a finding as grave as theirs.</summary>
    private static Finding TimestompRest(Ctx c, int told, List<NtfsTimestomp.Hit> rest, bool confirmed)
    {
        bool one = rest.Count == 1;
        int low = rest.Count(h => h.Level == NtfsTimestomp.Level.Low);
        string count = one ? "este un fișier" : "sunt " + LogAnalyzer.Dfir.Language.RoText.Count(rest.Count, "fișier", "fișiere"), cap = LogAnalyzer.Dfir.Language.RoText.Count(TimestompFindingCap, "fișier", "fișiere");
        return new Finding
        {
            FindingId = c.NextId(), RuleId = TimestompRuleId,
            Title = "Încă fișiere cu orele de creare care par schimbate" + (confirmed ? ", confirmate de jurnalul discului" : ""),
            PlainWhat = $"Mai {count} cu orele de creare mai vechi decât momentul în care Windows {(one ? "l-a creat; nu este detaliat" : "le-a creat; nu sunt detaliate")} aici",
            Severity = confirmed ? Severity.High : Severity.Low, Category = "Defense Evasion", Classification = Classification.Candidate, Confidence = confirmed ? Confidence.Medium : Confidence.Low,
            MitreTechniqueId = "T1070.006",
            Description = $"Pe lângă cele {LogAnalyzer.Dfir.Language.RoText.Count(told, "constatare", "constatări")} de mai sus mai {count} cu același tipar " +
                          (confirmed ? "(jurnalul USN arată o schimbare separată a orelor). " : $"(doar din $MFT: {rest.Count - low}; doar din $MFT și cu nume scurt, posibil tunelare: {low}). ") +
                          (one ? $"Numele: {Named(rest.Select(h => h.Path))}. " : $"Numele, întâi programele: {Named(rest.Select(h => h.Path))}. ") +
                          $"Se detaliază întâi cele confirmate de jurnalul USN, cele pe care rafala lor nu le explică și programele, cel mult {cap} din fiecare fel. Toate sunt în cronologia cazului (Analysis/timeline.csv, sursele MFT și USN).",
            ClassificationReason = confirmed ? "Corelație între $MFT și jurnalul USN, aceeași ca la constatările detaliate." : "Un singur indicator ($MFT); jurnalul USN nu confirmă.",
            SemanticType = SemanticType.Observation,
            SupportingEvidence = rest.Take(NamesInText).Select(h => Ref(h.Mft, "înregistrare $MFT cu orele $SI mai vechi decât $FILE_NAME")).ToList(),
            AlternativeExplanations = ["O unealtă de sincronizare, de restaurare sau de arhivare care setează orele după scriere poate produce același tipar."],
            RecommendedNextSteps = ["Verificați întâi programele și scripturile dintre ele: de unde au venit și dacă au rulat."],
            Limitations = ["Constatare de sinteză: fiecare dintre aceste fișiere are aceleași limite ca o constatare obișnuită NTFS-TIMESTOMP."],
        };
    }

    // what a person, a task or a service can start by itself, then what another program loads
    private static readonly string[] StartedExtensions = [".exe", ".scr", ".com", ".ps1", ".bat", ".cmd", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".pif", ".hta", ".msi", ".lnk", ".jar"], LoadedExtensions = [".dll", ".sys", ".cpl"];
    private static bool Ends(string path, string[] extensions) => extensions.Any(x => path.EndsWith(x, StringComparison.OrdinalIgnoreCase));
    private static bool IsProgram(string path) => Ends(path, StartedExtensions) || Ends(path, LoadedExtensions);

    /// <summary>What can be started, then what is loaded, then the other files; in each the order stays.</summary>
    private static List<NtfsTimestomp.Hit> ProgramsFirst(IEnumerable<NtfsTimestomp.Hit> hits) =>
        [.. hits.OrderBy(h => Ends(h.Path, StartedExtensions) ? 0 : Ends(h.Path, LoadedExtensions) ? 1 : 2)];

    /// <summary>How many files are named in the text of a finding about more of them; the others are counted.</summary>
    internal const int NamesInText = 20;

    /// <summary>„a.exe; b.exe … și încă 40”.</summary>
    private static string Named(IEnumerable<string> paths)
    {
        var all = paths.ToList();
        return string.Join("; ", all.Take(NamesInText).Select(MftParser.SafeText)) + (all.Count > NamesInText ? $" și încă {LogAnalyzer.Dfir.Language.RoText.Number(all.Count - NamesInText)}" : "");
    }

    /// <summary>
    /// The members of a burst that the burst does not explain: a program or script among files that are mostly something else; a file with a trace that it
    /// ran; a file another finding already names. A kit that brought as many programs as make a burst by themselves is explained by it, which tells their number and names
    /// the first of them (first run on a Windows 11 desktop: 50 findings with the same words about the programs of one installed kit).
    /// </summary>
    internal static List<NtfsTimestomp.Hit> BurstOutliers(IReadOnlyList<NtfsTimestomp.Hit> hits, IReadOnlyList<TimelineEvent> events, IReadOnlyList<Finding> found)
    {
        // the last folder and the name: sources write the volume differently (a letter, a volume id, nothing)
        static string Tail(string path) => string.Join('\\', path.Replace('/', '\\').Split('\\', StringSplitOptions.RemoveEmptyEntries).TakeLast(2));
        int programCount = hits.Count(h => IsProgram(h.Path));
        bool fewPrograms = programCount < NtfsTimestomp.BurstMinFiles && programCount * 4 < hits.Count;
        var programs = hits.Where(h => IsProgram(h.Path)).Select(h => Tail(h.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ran = programs.Count == 0 ? [] : events
            .Where(e => e.Source is "Prefetch" or "BAM" or "UserAssist" || e.EventId is "4688" || e.EventId == "1" && e.Provider.Contains("Sysmon", StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => new[] { e.Path, e.Process }).Where(x => x.Length > 0).Select(Tail).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var named = found.Where(f => f.File.Length > 0).Select(f => Tail(f.File)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return hits.Where(h => IsProgram(h.Path) && (fewPrograms || ran.Contains(Tail(h.Path))) || named.Contains(Tail(h.Path))).ToList();
    }

    /// <summary>„Dintre ele, unul este program sau script: a.exe.” / „Dintre ele, 188 de programe sau scripturi: a.exe; b.dll … și încă 168.”</summary>
    internal static string ProgramsAmong(IReadOnlyList<string> programs) =>
        $"Dintre ele, {(programs.Count == 1 ? "unul este program sau script" : LogAnalyzer.Dfir.Language.RoText.Count(programs.Count, "program sau script", "programe sau scripturi"))}: {Named(programs)}.";

    /// <summary>One Low finding for the files an installer or an archive tool explains together; every one of them stays in the timeline.</summary>
    private static Finding TimestompBurstFinding(Ctx c, NtfsTimestomp.Burst b)
    {
        var folder = MftParser.SafeText(b.Folder);
        var byAge = b.Hits.OrderBy(h => h.SiCreated).ThenBy(h => h.Path, StringComparer.Ordinal).ToList();
        DateTime from = b.Hits.Min(h => h.FnCreated), to = b.Hits.Max(h => h.FnCreated);
        var programs = ProgramsFirst(byAge.Where(h => IsProgram(h.Path)));
        string InFolder(string path) => path.Length > b.Folder.Length + 1 && path.StartsWith(b.Folder, StringComparison.OrdinalIgnoreCase) && path[b.Folder.Length] == '\\' ? path[(b.Folder.Length + 1)..] : path;
        var count = LogAnalyzer.Dfir.Language.RoText.Count(b.Hits.Count, "fișier", "fișiere");
        return new Finding
        {
            FindingId = c.NextId(), RuleId = TimestompRuleId,
            Title = $"Orele de creare păstrate la {count} create într-o singură rafală: {folder}",
            PlainWhat = $"În folderul „{folder}” {(b.Hits.Count == 1 ? "a fost creat" : "au fost create")} în câteva minute {count} cu ore de creare mai vechi decât momentul în care {(b.Hits.Count == 1 ? "a fost scris" : "au fost scrise")}; așa lasă un program de instalare sau o arhivă care păstrează orele fișierelor",
            Severity = Severity.Low, Category = "Defense Evasion", Classification = Classification.Candidate, Confidence = Confidence.Low, MitreTechniqueId = "T1070.006",
            File = b.Folder, FirstSeenUtc = new DateTimeOffset(from, TimeSpan.Zero), LastSeenUtc = new DateTimeOffset(to, TimeSpan.Zero),
            Description = $"Folder: {folder}. {count} cu ora de creare din $STANDARD_INFORMATION cu mult înaintea celei din $FILE_NAME, toate create ($FILE_NAME) între {NtfsTimestomp.Iso(from)} și {NtfsTimestomp.Iso(to)}. " +
                          $"Cea mai veche oră de „creare”: {NtfsTimestomp.Iso(byAge[0].SiCreated)} ({MftParser.SafeText(byAge[0].Path)}); cea mai nouă: {NtfsTimestomp.Iso(byAge[^1].SiCreated)} ({MftParser.SafeText(byAge[^1].Path)}). " +
                          $"Exemple: {string.Join("; ", byAge.Take(5).Select(h => MftParser.SafeText(h.Path)))}. " +
                          (programs.Count > 0 ? ProgramsAmong([.. programs.Select(h => InFolder(h.Path))]) + " " : "") +
                          "Explicația obișnuită: un program de instalare sau o arhivă care scrie fișierele și le păstrează orele proprii. Nu dovedește că sunt legitime: aceeași unealtă poate aduce și fișiere nedorite. " +
                          "Lista completă este în cronologia cazului (Analysis/timeline.csv, sursa MFT).",
            ClassificationReason = $"Un singur indicator ($MFT), comun la cel puțin {LogAnalyzer.Dfir.Language.RoText.Count(NtfsTimestomp.BurstMinFiles, "fișier", "fișiere")} din același arbore de foldere, create fără pauze mai mari de {LogAnalyzer.Dfir.Language.RoText.Count((int)NtfsTimestomp.BurstMaxPause.TotalSeconds, "secundă", "secunde")}; jurnalul USN nu confirmă o schimbare separată a orelor.",
            SemanticType = SemanticType.Observation,
            SupportingEvidence = [.. GroupKeys.FirstAndLast(byAge).Concat(programs.Take(NamesInText)).Distinct().Select(h => Ref(h.Mft, "înregistrare $MFT: orele $STANDARD_INFORMATION și $FILE_NAME"))],
            AlternativeExplanations = ["Program de instalare, actualizare sau dezarhivare care păstrează orele fișierelor."],
            MissingEvidence = ["Ce program a scris fișierele (jurnalul USN nu păstrează procesul sau contul)."],
            RecommendedNextSteps = ["Verificați că în acel interval a fost instalat sau dezarhivat un produs cunoscut în acest folder.", "Verificați semnătura programelor din folder."],
            Limitations = ["Constatare de sinteză: un fișier adăugat de cineva în aceeași rafală nu se deosebește de celelalte după ore."],
        };
    }

    private static Finding TimestompFinding(Ctx c, NtfsTimestomp.Hit h)
    {
        var name = MftParser.SafeText(h.Path);
        bool high = h.Level == NtfsTimestomp.Level.High, low = h.Level == NtfsTimestomp.Level.Low;
        bool rename = h.Kind == NtfsTimestomp.Kind.Rename;
        const string Closing = "Constatarea arată ce a rămas în urmă, nu cine a schimbat orele și de ce.";
        string description;
        if (high && !rename)
            description = $"Ora de creare din $STANDARD_INFORMATION ({NtfsTimestomp.Iso(h.SiCreated)}) este cu mult înaintea celei din $FILE_NAME ({NtfsTimestomp.Iso(h.FnCreated)}), iar jurnalul USN arată o schimbare a orelor într-o operație separată, după crearea fișierului {name}. " +
                          "Orele de creare par să fi fost schimbate după crearea fișierului. Ora de schimbare a înregistrării $MFT nu este mai veche decât crearea, deci nu este tiparul unei copieri cu păstrarea metadatelor (robocopy /COPY:DAT, Copy-Item). " + Closing;
        else if (high)
            description = $"Jurnalul USN arată pentru fișierul {name}, în ordine, crearea, o operație separată de schimbare a atributelor de bază și o redenumire sau mutare. Ora de creare din $STANDARD_INFORMATION ({NtfsTimestomp.Iso(h.SiCreated)}) este cu peste 24 de ore înaintea creării din jurnal ({NtfsTimestomp.Iso(h.CreateAt!.Value)}). " +
                          "Redenumirea sau mutarea a copiat orele $STANDARD_INFORMATION în $FILE_NAME, de aceea $MFT singur nu mai arată nicio nepotrivire. Orele de creare par să fi fost schimbate după crearea fișierului. " + Closing;
        else if (low)
            description = $"În $MFT, fișierul {name} are ora de creare din $STANDARD_INFORMATION ({NtfsTimestomp.Iso(h.SiCreated)}) cu mult înaintea celei din $FILE_NAME ({NtfsTimestomp.Iso(h.FnCreated)}), dar înregistrarea are și un nume scurt 8.3, deci este posibilă tunelarea: " +
                          "o salvare cu fișier temporar moștenește ora de creare a fișierului vechi. " + (h.HasUsn ? "Jurnalul USN al acestui fișier nu arată o schimbare separată a orelor după creare. " : "Nu există jurnal USN pentru acest fișier care să confirme sau să infirme. ") + Closing;
        else
            description = $"În $MFT, fișierul {name} are ora de creare din $STANDARD_INFORMATION ({NtfsTimestomp.Iso(h.SiCreated)}) cu mult înaintea celei din $FILE_NAME ({NtfsTimestomp.Iso(h.FnCreated)}), iar ora de schimbare a înregistrării nu arată o copiere. " +
                          (h.HasUsn ? "Jurnalul USN al acestui fișier nu arată o schimbare separată a orelor după creare, deci nu confirmă. " : "Nu există jurnal USN pentru acest fișier care să confirme. ") +
                          "Orele de creare par să fi fost schimbate după crearea fișierului, dar arhivatoarele care restaurează ora de creare produc același tipar. " + Closing;
        var refs = new List<EvidenceRef> { Ref(h.Mft, "înregistrare $MFT: orele $STANDARD_INFORMATION și $FILE_NAME") };
        if (h.UsnCreate is not null) refs.Add(Ref(h.UsnCreate, "jurnal USN: crearea fișierului"));
        if (h.UsnChange is not null) refs.Add(Ref(h.UsnChange, "jurnal USN: operație separată „Basic info change”"));
        if (h.UsnRename is not null) refs.Add(Ref(h.UsnRename, "jurnal USN: redenumire sau mutare"));
        return new Finding
        {
            FindingId = c.NextId(), RuleId = TimestompRuleId,
            Title = "Orele de creare ale unui fișier par schimbate după crearea lui",
            PlainWhat = $"Fișierul „{name}” are ora de creare mai veche decât momentul în care Windows l-a creat; orele par să fi fost schimbate după crearea fișierului",
            Severity = high ? Severity.High : low ? Severity.Low : Severity.Medium, Category = "Defense Evasion",
            Classification = Classification.Candidate, Confidence = high ? Confidence.Medium : Confidence.Low,
            MitreTechniqueId = "T1070.006", File = h.Path,
            FirstSeenUtc = rename ? new DateTimeOffset(h.CreateAt!.Value, TimeSpan.Zero) : high ? new DateTimeOffset(h.FnCreated, TimeSpan.Zero) : null,
            Description = description,
            ClassificationReason = high ? "Corelație între $MFT (orele $SI / $FN) și jurnalul USN (creare, o operație separată de schimbare a atributelor de bază" + (rename ? ", redenumire)." : ").") : low ? "Un singur indicator ($MFT) și un nume scurt 8.3: tunelarea NTFS poate produce același tipar." : "Un singur indicator ($MFT); jurnalul USN nu confirmă.",
            SemanticType = SemanticType.Observation,
            SupportingEvidence = refs,
            AlternativeExplanations =
            [
                .. low ? (string[])["Tunelare NTFS: un fișier creat cu numele unuia șters sau redenumit în ultimele 15 secunde moștenește ora lui de creare (apare doar cu nume 8.3 pe volum), de exemplu la salvarea unui document cu fișier temporar."] : [],
                "Un arhivator care restaurează ora de creare (de exemplu 7-Zip cu -mtc, WinRAR cu ore de creare salvate) produce același tipar.",
                "O unealtă de sincronizare sau de restaurare care setează orele după scriere poate produce aceeași operație separată.",
            ],
            MissingEvidence =
            [
                "Ce proces a schimbat orele (jurnalul USN nu păstrează procesul sau contul).",
                high ? "Copia fișierului original sau o copie de rezervă, pentru comparație." : h.HasUsn ? "Un jurnal USN mai complet (acesta nu arată o schimbare separată după creare)." : "Jurnalul USN al volumului, care poate confirma sau infirma schimbarea după creare.",
            ],
            RecommendedNextSteps =
            [
                "Verificați dacă fișierul a fost adus printr-o arhivă sau o copiere și cu ce unealtă.",
                "Căutați în jurul orei din jurnalul USN execuția unor programe (Prefetch, 4688, Sysmon 1) care ar fi putut schimba orele.",
            ],
            Limitations =
            [
                "Uneltele care schimbă și $FILE_NAME sau și ora de schimbare a înregistrării nu se văd în acest tipar.",
                "Fără jurnal USN, o schimbare urmată de redenumire sau mutare pe același volum nu se vede (Windows copiază orele $SI în $FILE_NAME).",
            ],
        };
    }
}
