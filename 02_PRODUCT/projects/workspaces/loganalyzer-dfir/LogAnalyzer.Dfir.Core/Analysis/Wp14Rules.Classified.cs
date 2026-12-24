using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Language;
using static LogAnalyzer.Dfir.Analysis.Wp11Rules;

namespace LogAnalyzer.Dfir.Analysis;

/// <summary>
/// Classified information on the case timeline (owner request 2026-10-15; HG 585 art. 291 access records, art. 294 media accounting): who accessed the
/// files of the procedure profile's classified folders and whether any left the station without an entry in the transfer register. The analysis itself
/// is <see cref="ClassifiedAccess"/>; this file turns the timeline into its records and its result into findings.
/// </summary>
public static partial class Wp14Rules
{
    internal const string ClassifiedAccessRuleId = "CLASSIFIED-ACCESS";
    internal const string ClassifiedUnjustifiedRuleId = "CLASSIFIED-EXPORT-UNJUSTIFIED";
    internal const string ClassifiedToVerifyRuleId = "CLASSIFIED-EXPORT-TO-VERIFY";
    internal const string ClassifiedApprovedRuleId = "CLASSIFIED-EXPORT-APPROVED";
    internal const string ClassifiedDeletedRuleId = "CLASSIFIED-DELETED";
    internal const string ClassifiedAuditChangedRuleId = "CLASSIFIED-AUDIT-CHANGED";

    /// <summary>The timeline rows the classified analysis reads, as neutral records (the row itself is kept as the origin for the evidence references).</summary>
    internal static List<AccessRecord> ClassifiedRecords(IReadOnlyList<TimelineEvent> events)
    {
        var l = new List<AccessRecord>();
        foreach (var e in events)
        {
            if (e.Source.StartsWith("EventLog:", StringComparison.OrdinalIgnoreCase) && int.TryParse(e.EventId, out var id))
            {
                var ch = e.Source["EventLog:".Length..];
                bool sec = ch.Equals("Security", StringComparison.OrdinalIgnoreCase) && id is 4656 or 4658 or 4660 or 4663 or 4670 or 4907 or 4688 or 5145;
                bool print = ch.Contains("PrintService", StringComparison.OrdinalIgnoreCase) && id == 307;
                if (sec || print) l.Add(new AccessRecord("event", sec ? "Security" : ch, id, T(e), $"{ch} {id} {e.Locator}".Trim(), e.Fields, e.Path, e));
            }
            else if (e.Source is "LNK" or "JumpList" or "USN")
                l.Add(new AccessRecord(e.Source, "", 0, e.Source == "LNK" && ParseIso(F(e, "LnkFileModifiedUtc")) is { } lt ? lt : T(e), $"{e.Source} {e.Locator}".Trim(), e.Fields,
                                       e.Path.Length > 0 ? e.Path : F(e, "LnkTarget"), e));
        }
        return l;
    }

    internal static void ClassifiedFindings(Ctx c, List<Finding> o)
    {
        var folders = c.Profile?.ClassifiedFolders.Where(f => f.Path.Trim().Length > 0).Select(f => new ClassifiedRoot(f.Path.Trim(), null, f.Note)).ToList() ?? [];
        if (folders.Count == 0) return;   // no classified folders: the station control's A10 says so; the timeline has nothing to compare with
        // each medium with the computer on which it was connected; those that nothing ties to one of the computers of the case are named for none
        List<(string Station, List<Observed> Media)> sticks = [.. c.Sticks.Each().Select(s => (s.Host, s.Media)), ("", c.Sticks.Unplaced)];
        var letters = sticks.SelectMany(s => s.Media.Where(m => m.Letter.Length > 0).Select(m => (Letter: m.Letter + ":", s.Station))).ToLookup(x => x.Letter, x => x.Station, StringComparer.OrdinalIgnoreCase);
        // an arrival written by several sources is one connection, so a document read near it is told once
        var media = sticks.SelectMany(s => s.Media.SelectMany(m => Connections(m).Select(k => (Medium: m, Seen: new MediumSeen(k.ConnectUtc, m.Serial, Kind(m), m.Letter, k.DisconnectUtc, s.Station))))).ToList();
        var mediumOf = new Dictionary<MediumSeen, Observed>(media.Select(x => KeyValuePair.Create(x.Seen, x.Medium)), ReferenceEqualityComparer.Instance);
        var input = new ClassifiedInput
        {
            Folders = folders, Records = ClassifiedRecords(c.Events), Transfers = c.Input.Transfers,
            RemovableDrives = letters.Select(l => l.Key).ToHashSet(StringComparer.OrdinalIgnoreCase), RemovableOn = letters,
            Media = media.Select(x => x.Seen).ToList(), NotItsLetter = (seen, letter, at) => mediumOf.TryGetValue(seen, out var m) ? LetterWhy(m, letter, at) : "",
            ShowsLetter = (seen, letter, at) => mediumOf.TryGetValue(seen, out var m) && m.Letters.Shows(m, letter, at),
            StationOf = c.Stations.Several ? o => o is TimelineEvent e ? c.Stations.Name(RecordStations.Of(e)) : "" : null, SameStation = (a, b) => c.Stations.Same(a, b),
            NetworkApplies = c.Scope.Network != NetworkCategory.StandalonePc,
            RegisterZone = StationClock.Romania,   // the page of transfers writes Romania's time, on any station
        };
        ClassifiedAccessReport rep;
        try { rep = ClassifiedAccess.Analyze(input); }
        catch (Exception ex)
        {
            // the analysis must never stop the investigation: the failure is reported as a finding that says nothing was evaluated
            o.Add(new Finding
            {
                FindingId = c.NextId(), RuleId = ClassifiedAccessRuleId, Title = "Accesul la fișierele clasificate nu a putut fi analizat",
                Severity = Severity.Info, Category = c.FindingCategory, Classification = Classification.Unproven, Confidence = Confidence.Low,
                Description = $"Analiza accesului și a ieșirilor fișierelor clasificate a eșuat ({ErrorText.Of(ex).TrimEnd('.')}); nicio ieșire nu a fost evaluată.",
                ClassificationReason = "Eroare la analiză, nu o observație.", SemanticType = SemanticType.Observation,
            });
            return;
        }
        static List<EvidenceRef> Refs(IEnumerable<object?> origins, string what) =>
            origins.OfType<TimelineEvent>().Distinct().Take(20).Select(e => Ref(e, what + ": " + e.Summary)).ToList();

        foreach (var f in rep.Ordered)
        {
            foreach (var x in f.Exits)
            {
                var (rule, sev, cls) = x.Verdict switch
                {
                    ExitVerdict.Unjustified => (ClassifiedUnjustifiedRuleId, Severity.High, Classification.Correlated),
                    ExitVerdict.Approved => (ClassifiedApprovedRuleId, Severity.Info, Classification.Correlated),
                    _ => (ClassifiedToVerifyRuleId, Severity.Medium, Classification.Candidate),
                };
                o.Add(new Finding
                {
                    FindingId = c.NextId(), RuleId = rule,
                    Title = $"Informație clasificată, ieșire {x.VerdictText}: {ClassifiedAccess.FileName(f.Path)} — {x.ChannelText}",
                    Severity = sev, Category = c.FindingCategory, Classification = cls,
                    Confidence = x.Channel == ExitChannel.TemporalCoincidence || x.Weak ? Confidence.Low : Confidence.Medium,
                    FirstSeenUtc = x.TimeUtc, LastSeenUtc = x.TimeUtc, User = x.Who, File = f.Path, PlainWhat = ExitPlain(x, f.Path),
                    Description = $"{x.Detail} Destinație: {x.Target}. Lanțul probelor: {string.Join(" → ", x.Chain)}",
                    ClassificationReason = x.Verdict == ExitVerdict.Unjustified
                        ? "O înregistrare arată fișierul clasificat (sau unul cu același nume) mergând în afara folderului, iar registrul transferurilor nu are o intrare care să acopere ieșirea."
                        : x.Verdict == ExitVerdict.Approved ? "Ieșirea corespunde unei intrări din registrul transferurilor (fișier, suport, oră)."
                        : x.Channel == ExitChannel.TemporalCoincidence ? ClassifiedAccess.TemporalNote + ": apropierea în timp nu arată copierea."
                        : "Urma arată o mișcare a fișierului, dar nu destinația sau nu fișierul însuși; trebuie verificată.",
                    SemanticType = x.Channel == ExitChannel.TemporalCoincidence ? SemanticType.Inference : SemanticType.Correlation,
                    SupportingEvidence = Refs(x.Origins, x.ChannelText),
                    MissingEvidence = x.Verdict == ExitVerdict.Approved ? [] : ["Hash-ul fișierului de pe destinație", "Registrul transferurilor completat pentru această ieșire"],
                });
            }
            if (f.Deleted)
                o.Add(new Finding
                {
                    FindingId = c.NextId(), RuleId = ClassifiedDeletedRuleId, Title = $"Fișier clasificat șters: {ClassifiedAccess.FileName(f.Path)}",
                    Severity = Severity.Medium, Category = c.FindingCategory, Classification = Classification.Direct, Confidence = Confidence.High,
                    FirstSeenUtc = f.Accesses.First(a => a.Access.StartsWith("șters", StringComparison.Ordinal)).TimeUtc, File = f.Path,
                    User = string.Join(", ", f.Accesses.Where(a => a.Access.StartsWith("șters", StringComparison.Ordinal)).Select(a => a.Who).Distinct()),
                    PlainWhat = DeletedPlain(f),
                    Description = $"Windows a înregistrat ștergerea fișierului {f.Path} (4663 cu DELETE urmat de 4660). Distrugerea unui document clasificat se face pe bază de proces-verbal.",
                    ClassificationReason = "Ștergerea este înregistrată direct de Windows; dacă era aprobată se vede doar din documentele organizației.",
                    SemanticType = SemanticType.Observation,
                    SupportingEvidence = Refs(f.Accesses.Where(a => a.Access.StartsWith("șters", StringComparison.Ordinal)).Select(a => a.Origin), "ștergere"),
                });
            var strong = f.Accesses.Where(a => !a.Weak).ToList();
            if (f.Accesses.Count > 0)
                o.Add(new Finding
                {
                    FindingId = c.NextId(), RuleId = ClassifiedAccessRuleId, Title = $"Accese la fișierul clasificat {ClassifiedAccess.FileName(f.Path)} ({f.Accesses.Count})",
                    Severity = Severity.Info, Category = c.FindingCategory, Classification = strong.Count > 0 ? Classification.Direct : Classification.Candidate,
                    Confidence = strong.Count > 0 ? Confidence.High : Confidence.Low, File = f.Path, User = f.WhoText,
                    FirstSeenUtc = f.Accesses.Min(a => a.TimeUtc), LastSeenUtc = f.Accesses.Max(a => a.TimeUtc), PlainWhat = AccessPlain(f, strong.Count),
                    Description = $"{f.Path}: {LogAnalyzer.Dfir.Language.RoText.Count(strong.Count, "acces înregistrat", "accese înregistrate")} de auditul Windows, {f.Accesses.Count - strong.Count} urme ale stației (dovadă mai slabă). " +
                                  string.Join("; ", f.Accesses.OrderBy(a => a.TimeUtc).Take(15).Select(a => $"{CaseSeconds.At(a.TimeUtc)} {a.Who} {a.Process} {a.Access}")),
                    ClassificationReason = "Cronologia acceselor din auditul fișierelor (SACL + „File System”) și din urmele stației.",
                    SemanticType = SemanticType.Observation,
                    SupportingEvidence = Refs(f.Accesses.Select(a => a.Origin), "acces"),
                });
        }
        foreach (var s in rep.SecurityChanges)
            o.Add(new Finding
            {
                FindingId = c.NextId(), RuleId = ClassifiedAuditChangedRuleId,
                Title = (s.AuditRules ? "Regulile de audit (SACL) ale unui obiect clasificat au fost schimbate: " : "Permisiunile unui obiect clasificat au fost schimbate: ") + s.Object,
                Severity = s.AuditRules ? Severity.High : Severity.Medium, Category = c.FindingCategory, Classification = Classification.Direct, Confidence = Confidence.High,
                FirstSeenUtc = s.TimeUtc, LastSeenUtc = s.TimeUtc, User = s.Who, Process = s.Process, File = s.Object, PlainWhat = AuditChangedPlain(s),
                Description = $"{s.Who} a schimbat {(s.AuditRules ? "regulile de audit" : "permisiunile")} pentru {s.Object} cu {s.Process}. " +
                              (s.AuditRules ? "Cine schimbă regulile de audit poate opri înregistrarea accesului la documente." : "Permisiunile decid cine poate deschide documentele."),
                ClassificationReason = "Schimbarea este înregistrată direct de Windows (Security 4670 / 4907).",
                SemanticType = SemanticType.Configuration,
                SupportingEvidence = Refs([s.Origin], s.AuditRules ? "4907" : "4670"),
            });
    }

    // ---- plain sentences (owner 2026-11-06): the classified document, what was done to it, and whether the transfer register covers it ----

    private static string ExitPlain(ClassifiedExit x, string path)
    {
        var doc = $"fișierul clasificat {PlainPhrases.Q(PlainPhrases.Leaf(path))}";
        var known = PlainPhrases.KnownActor(x.Who);
        var target = System.Text.RegularExpressions.Regex.Replace(x.Target ?? "", @"\s*\(SN [^)]*\)", "").Trim();
        var where = System.Text.RegularExpressions.Regex.IsMatch(target, @"^(?:[A-Za-z]:|\\\\)") && x.Channel is ExitChannel.RemovableMedia or ExitChannel.MoveOrRename or ExitChannel.Archive
            ? $", destinația fiind {PlainPhrases.Q(target)}" : "";
        string act, pass;
        // review 2026-11-07: the evidence is a write of a file with the same name (4663), not a proven copy, and an unresolved
        // \Device\HarddiskVolumeN is counted as removable: say exactly that, never „a copiat documentul”
        var medium = target.StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase) ? "un volum neidentificat (posibil un suport amovibil)" : "un suport amovibil";
        switch (x.Channel)
        {
            case ExitChannel.RemovableMedia:
                act = $"a scris pe {medium} un fișier cu același nume ca {doc}{where}"; pass = $"S-a scris pe {medium} un fișier cu același nume ca {doc}{where}"; break;
            case ExitChannel.Print: act = $"a tipărit {doc}"; pass = $"S-a tipărit {doc}"; break;
            case ExitChannel.Archive: act = $"a arhivat {doc}{where}"; pass = $"S-a arhivat {doc}{where}"; break;
            case ExitChannel.CopyCommand: act = $"a dat o comandă de copiere pentru {doc}"; pass = $"S-a dat o comandă de copiere pentru {doc}"; break;
            case ExitChannel.MoveOrRename:   // a write outside the classified folders with no delete: a copy as likely as a move
                act = $"a scris în afara folderelor clasificate un fișier cu același nume ca {doc}{where}"; pass = $"S-a scris în afara folderelor clasificate un fișier cu același nume ca {doc}{where}"; break;
            case ExitChannel.NetworkShare: act = $"a citit {doc} prin rețea, dintr-o partajare"; pass = $"S-a citit {doc} prin rețea, dintr-o partajare"; break;
            case ExitChannel.OpenedFromMedium: act = $"a deschis {doc} de pe un suport amovibil"; pass = $"S-a deschis {doc} de pe un suport amovibil"; break;
            default:
                act = $"a lucrat cu {doc} aproape de momentul în care a apărut un suport amovibil; apropierea în timp nu arată că fișierul a fost copiat";
                pass = $"S-a lucrat cu {doc} aproape de momentul în care a apărut un suport amovibil; apropierea în timp nu arată că fișierul a fost copiat";
                break;
        }
        var verdict = x.Verdict switch
        {
            ExitVerdict.Unjustified => "; registrul transferurilor nu are nicio intrare care să acopere această posibilă ieșire",
            ExitVerdict.Approved => "; ieșirea corespunde unei intrări din registrul transferurilor" +
                                    (x.RegisterEntry is { Length: > 0 } e ? $" (numărul {e.Split(' ')[0]})" : ""),
            _ => "; trebuie verificat dacă registrul transferurilor are o intrare pentru ea",
        };
        return (known ? act : pass) + verdict;
    }

    private static string DeletedPlain(ClassifiedFileReport f)
    {
        var who = string.Join(", ", f.Accesses.Where(a => a.Access.StartsWith("șters", StringComparison.Ordinal)).Select(a => a.Who).Distinct());
        var doc = $"fișierul clasificat {PlainPhrases.Q(PlainPhrases.Leaf(f.Path))}";
        return PlainPhrases.KnownActor(who) ? $"a șters {doc}; ștergerea este înregistrată direct de Windows" : $"S-a șters {doc}; ștergerea este înregistrată direct de Windows";
    }

    private static string AccessPlain(ClassifiedFileReport f, int strong)
    {
        var doc = $"fișierul clasificat {PlainPhrases.Q(PlainPhrases.Leaf(f.Path))}";
        var n = f.Accesses.Count;
        var times = n == 1 ? "o dată" : PlainPhrases.Times(n);
        var tail = strong > 0 ? "" : " (doar urme ale calculatorului, care arată că fișierul a fost deschis, nu cine l-a deschis)";
        // only traces of the computer (no audited access): they never name who opened it, so the sentence names no one
        return strong > 0 && PlainPhrases.KnownActor(f.WhoText) ? $"a avut acces la {doc} {times}" : $"S-a înregistrat accesul la {doc} {times}{tail}";
    }

    private static string AuditChangedPlain(ClassifiedSecurityChange s)
    {
        var obj = PlainPhrases.Q(s.Object);
        var known = PlainPhrases.KnownActor(s.Who);
        var verb = known ? "a schimbat" : "S-a schimbat";
        return s.AuditRules
            ? $"{verb} regulile de audit (înregistrarea accesului) pentru obiectul clasificat {obj}; cine schimbă regulile de audit poate opri înregistrarea accesului la documente"
            : $"{verb} permisiunile (cine poate deschide documentele) pentru obiectul clasificat {obj}";
    }
}
