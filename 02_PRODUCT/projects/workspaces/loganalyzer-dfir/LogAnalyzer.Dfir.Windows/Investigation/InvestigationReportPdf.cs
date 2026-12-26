using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Verification;
using LogAnalyzer.Core.Services;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace LogAnalyzer.Dfir.Windows.Investigation;

/// <summary>
/// Final investigation report: a first-page summary box, incident chains first (the story), then findings by severity with their evidence,
/// collection and parsing status, evidence gaps and custody pointers. Every statement points to evidence. Text is Romanian; the English
/// spec codes are explained in a legend at the end. Times: station local time with UTC in brackets, once per event.
/// </summary>
public static class InvestigationReportPdf
{
    private static readonly System.Text.RegularExpressions.Regex StepTime = new(@"^\[[^\]]*\]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>One step of a chain without technical words; its time stays as the analysis wrote it (an older case wrote „[08:44 UTC]”).</summary>
    public static string ChainStepText(string step)
    {
        var time = StepTime.Match(step).Value;
        var rest = LogAnalyzer.Dfir.Language.PlainStory.WithoutTechnicalTerms(RoText.StripVolumes(step[time.Length..]));
        // „[08:44]” of a case analysed before the steps carried their zone was a UTC time
        return (time.Length == 7 ? time[..^1] + " UTC] " : time.Length > 0 ? time + " " : "") + rest;
    }

    // WP18 S5: "Pentru cine este raportul?" chooses sections, never facts.
    private const string Ink = "#0f172a", Muted = "#64748b", Line = "#cbd5e1";

    /// <summary>Tests: receives every text block the report prints, joined by new lines, after the PDF is produced (async-local, so parallel tests do not mix).</summary>
    public static readonly AsyncLocal<Action<string>?> TextObserver = new();

    /// <param name="preCheck">F2: the evidence re-check made just before this report; null = run it now on the case (every PDF re-verifies first).</param>
    /// <param name="masker">F10: when given, every printed text goes through it (user, host, IP, e-mail and the user segment of paths become consistent pseudonyms) for sharing.</param>
    /// <summary>Header line while the case has no <c>case.closed</c> audit entry.</summary>
    public const string WorkingDocument = "Document în lucru — cazul nu este închis";

    public static void Write(InvestigationResult r, string path, string investigator, string notes = "", LogAnalyzer.Dfir.Reporting.ReportAudience audience = LogAnalyzer.Dfir.Reporting.ReportAudience.Everything,
                             LogAnalyzer.Dfir.Case.PreReportCheck? preCheck = null, LogAnalyzer.Dfir.Privacy.PiiMasker? masker = null)
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var sec = LogAnalyzer.Dfir.Reporting.ReportAudiences.Sections(audience);
        // T5-1: an audience whose findings are told in short reads cards without commands, keys, hashes or code names; the one for the management has no annexes for specialists either
        bool brief = !LogAnalyzer.Dfir.Reporting.ReportAudiences.FindingsInFull(audience);
        bool annexes = LogAnalyzer.Dfir.Reporting.ReportAudiences.TechnicalAnnexes(audience);
        bool S(LogAnalyzer.Dfir.Reporting.ReportSection x) => sec.Contains(x);
        var info = r.Case.Info;
        var (zone, zoneKnown) = InvestigationReportText.CaseZone(info);
        using var clock = CaseClock.Use(zone);
        string L(DateTimeOffset? t) => t is { } v ? InvestigationReportText.At(v, zone) : "—";
        var chains = r.Findings.Where(f => f.RuleId == "INCIDENT-CHAIN").ToList();
        var others = r.Findings.Where(f => f.RuleId != "INCIDENT-CHAIN").ToList();
        var pre = preCheck ?? LogAnalyzer.Dfir.Case.PreReportCheck.ForCase(r.Case);   // F2: re-verify every evidence hash before anything is printed
        // R7c: the verdict printed is the one of this moment, not of when the case was opened. When the check above ran here, its Recheck has just hashed
        // every evidence file: reuse those hashes instead of hashing the case a second time (review round 2); a check passed in by the caller may be older.
        if (S(LogAnalyzer.Dfir.Reporting.ReportSection.EvidenceCollected))
        {
            if (preCheck is null && r.Case.LastRecheck is { } fresh)
            {
                var (known, registered) = LogAnalyzer.Dfir.Case.AcquisitionRunVerifier.MapsFrom(r.Case, fresh);
                r.LoadAcquisitionRuns(r.Case, default, known, registered);
            }
            else r.LoadAcquisitionRuns(r.Case);
        }
        var integrity = ReportIntegrity.Check(r);
        if (pre.BlocksConfirmed && integrity.AllIntact) integrity = integrity with { AllIntact = false, Banner = integrity.Banner + " " + pre.Line };
        var accountOfSid = LogAnalyzer.Dfir.Language.AccountResolver.FromEvents(r.Timeline);
        bool open = !CaseLoader.IsClosed(r.Case);   // until a case.closed entry exists in the audit chain the report is a working document
        var closure = ClosureSection.Of(r.Case, !open);
        if (masker is not null)
        {
            // the sentences name the users register's people beside the accounts; the register is not in the timeline, so a masked export learns them first
            foreach (var person in InvestigationMasking.RegisterPeople(r)) masker.KnownPerson(person);
            // what the report prints and the timeline does not carry: the findings, the evidence index, the case and the collection runs
            masker.Learn(info, r.Findings, r.Case.LoadEvidence());
            InvestigationMasking.LearnRuns(masker, r.AcquisitionRuns);
            // the people of the case's stages, last: the pseudonyms given above stay the ones of the other masked exports
            foreach (var who in closure is null ? [] : ClosureSection.Accounts(closure)) _ = who.Contains(' ') && !who.Contains('\\') ? masker.KnownPerson(who) : masker.KnownUser(who);
        }
        string Worded(string s) => brief ? InvestigationReportPdfShort.FoldersInWords(s) : s;
        // the numbers of the files say nothing to a reader whose report has no list of the evidence
        string Page1(string s) => Worded(audience == LogAnalyzer.Dfir.Reporting.ReportAudience.Management ? InvestigationReportPdfShort.WithoutEvidenceNumbers(s) : s);
        string Plain(Finding f) => Worded(InvestigationReportText.Plain(f, zone, accountOfSid));
        // what the reviewer rejected as „fals pozitiv” stays in the report, told with the decision, but is not among the grave ones, the measures and what is to be investigated (tester T17-2)
        var rejected = ClosureSection.Rejected(r.Case, r.Findings);
        bool Standing(Finding f) => !rejected.ContainsKey(f.FindingId);
        // the decision at the findings of one kind: the words at the only one, else which of them are so
        IEnumerable<string> Decisions(FindingGroup g) => g.Members.Where(m => !Standing(m)).Select(m => $"Decizia: {(g.Members.Count > 1 ? m.FindingId + " " : "")}{ClosureSection.RejectedWords(rejected[m.FindingId])}, {L(rejected[m.FindingId].AtUtc)}");
        var stories = InvestigationReportText.PeopleStories(others, zone, accountOfSid, rejected);
        // where an imported file lay on the machine that did the import is not a fact of the case: its name is enough (station paths are untouched)
        var importPaths = new Lazy<List<EvidenceItem>>(() => r.Case.LoadEvidence().Where(e => e.AcquisitionMethod == "imported" && e.OriginalPath.Length > e.OriginalName.Length)
            .OrderByDescending(e => e.OriginalPath.Length).ToList());
        string W(string text)
        {
            var t = pre.Unconfirm(text);
            if (ProfileUnread.In(r.Gaps)) t = ProfileUnread.Say(t);
            foreach (var e in importPaths.Value) t = t.Replace(e.OriginalPath, e.OriginalName, StringComparison.OrdinalIgnoreCase);
            return masker is null ? t : masker.Mask(t);
        }
        var footprint = LogAnalyzer.Dfir.Case.AnalysisFootprint.ForCase(r.Case);
        var seal = LogAnalyzer.Dfir.Case.ReportSeal.For(r.Case);   // chain heads at the moment the report is printed (decision 30)
        var evidence = r.Case.LoadEvidence().ToDictionary(e => e.EvidenceId, StringComparer.Ordinal);
        var verification = r.Verification;   // the loader gives the one of the last run; a file left by an earlier run is not this one's verdict
        // the event id and time of an EVTX record come from its timeline row (one pass, only when a finding prints evidence lines)
        var EvtxRows = new Lazy<Dictionary<(string, string), TimelineEvent>>(() => r.Timeline.Where(t => t.Locator.StartsWith("EventRecordID=", StringComparison.Ordinal))
            .GroupBy(t => (t.EvidenceId, t.Locator)).ToDictionary(g => g.Key, g => g.First()));
        var station = LogAnalyzer.Dfir.Analysis.StationIdentity.FromEvidence(r.Timeline, info.Host, new EvidenceStations(r.Case, r.Timeline).CaseStation);   // the evidence's station, not the examiner's machine (review I1)
        var windowsLines = LogAnalyzer.Dfir.Analysis.WindowsHistory.From(r.Timeline, evidence.Values).Lines(zone);
        var versionLine = InvestigationReportText.AnalysisVersionLine(r);
        var summary = InvestigationReportText.Summarize(r, integrity, zone, accountOfSid);
        bool unfinished = InvestigationReportText.NotFinished(r).Length > 0;
        var mistakes = InvestigationReportText.Mistakes(others.Where(Standing));
        var ruleMistakes = InvestigationReportText.RuleMistakes(r.Detections, r.RulesUsed);   // planner #11 A7: high-level rule matches count as mistakes too
        int mistakeTotal = mistakes.Count + ruleMistakes.Count;
        var mistakeGroups = InvestigationReportText.GroupFindings(mistakes);
        var ownerGroups = InvestigationReportText.OwnerGroups(mistakes);
        var named = summary.NamedFindings.ToHashSet(StringComparer.Ordinal);
        var ownerSummary = InvestigationReportText.OwnerSummary(ownerGroups, named, [.. r.Findings.Where(Standing)]);
        // the hours of the records that the findings cite: they say from which of them the hour written at a finding is
        var citedRows = r.Findings.SelectMany(f => f.SupportingEvidence).Select(e => (e.EvidenceId, e.Locator)).ToHashSet();
        var citedHours = r.Timeline.Where(e => citedRows.Contains((e.EvidenceId, e.Locator))).ToLookup(e => (e.EvidenceId, e.Locator), e => e.Time.Utc?.ToUnixTimeSeconds());
        var timelineIndex = new Lazy<Dictionary<(string EvidenceId, string Locator), TimelineEvent>>(() => LogAnalyzer.Dfir.Integrity.EvidenceQuote.Index(r.Timeline));
        bool showMistakes = S(LogAnalyzer.Dfir.Reporting.ReportSection.Findings);   // the line on page 1 exists only where the section is printed
        var numberOfTitle = InvestigationReportPdfShort.NumbersOfTitles(r.Findings);
        var printed = new List<string>();
        var numbers = new InvestigationReportText.SectionCounter();
        var markingLine = LogAnalyzer.Dfir.Reporting.MarkingText.Line(info.Scope?.Marking);
        bool marked = !string.IsNullOrWhiteSpace(info.Scope?.Marking);
        string zoneName = RoText.ZoneName(zone, info.StartTimeUtc ?? DateTimeOffset.Now);
        string zoneLine = !zoneKnown ? $"Fusul orar al cazului nu este cunoscut: orele sunt în fusul calculatorului care a generat raportul, {zoneName}."
            : zone.BaseUtcOffset == TimeSpan.Zero && !zone.SupportsDaylightSavingTime ? "În raport, orele sunt în UTC (timpul universal, fusul cazului)."
            : $"În raport, orele sunt în fusul cazului, {zoneName}, cu ora UTC între paranteze.";

        // the manual steps: a command is printed once in the whole report; a later finding says where it is
        var stepAt = new Dictionary<string, string>(StringComparer.Ordinal);
        Func<EvidenceRef, IReadOnlyList<string>> StepsFor(string id) => e =>
        {
            var list = new List<string>();
            // no case root: the commands name the files relative to the case folder, never a path of the machine that printed the report
            foreach (var step in LogAnalyzer.Dfir.Presentation.ManualVerification.For(e, evidence.GetValueOrDefault(e.EvidenceId), null, EvtxRows.Value.GetValueOrDefault((e.EvidenceId, e.Locator))))
            {
                var line = step.ToLine().Replace($"{LogAnalyzer.Dfir.Presentation.ManualVerification.SpecialistTool}: {LogAnalyzer.Dfir.Presentation.ManualVerification.SpecialistTool}:", LogAnalyzer.Dfir.Presentation.ManualVerification.SpecialistTool + ":");
                if (stepAt.TryAdd(line, id)) list.Add(line);
                else if (stepAt[line] != id) list.Add(InvestigationReportText.StepElsewhere(e.EvidenceId, stepAt[line]));
            }
            return list;
        };

        var reportTitle = $"Raport de investigație — {info.Name}" + (audience == LogAnalyzer.Dfir.Reporting.ReportAudience.Everything ? "" : $" · {LogAnalyzer.Dfir.Reporting.ReportAudiences.Label(audience)}");
        var document = Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(28);
            page.DefaultTextStyle(x => x.FontSize(8.5f).FontFamily("Segoe UI").FontColor("#1e293b"));
            page.Header().Column(h =>
            {
                string heading = W(reportTitle);
                string sub = W(InvestigationReportText.CaseLine(info, station.Line, investigator));
                string masked = masker is null ? "" : "EXPORT CU DATE PERSONALE MASCATE (pseudonime consecvente)";
                if (marked) { printed.Add(W(markingLine)); h.Item().AlignCenter().Text(W(markingLine)).Bold().FontSize(8).FontColor("#b91c1c"); }
                printed.Add(heading); printed.Add(sub); printed.Add(zoneLine);
                // page 1: the title block; from page 2 on one line
                h.Item().ShowOnce().Column(t =>
                {
                    if (open) { printed.Add(WorkingDocument); t.Item().Text(WorkingDocument).Bold().FontSize(8).FontColor("#b45309"); }
                    t.Item().Text(heading).Bold().FontSize(14).FontColor(Ink);
                    // not given to the observer: the one line that changes from one print to the next
                    t.Item().Text($"Raport întocmit la {CaseClock.At(DateTimeOffset.UtcNow, zone)}").FontSize(8).FontColor(Ink);
                    t.Item().Text(sub).FontSize(7.5f).FontColor(Muted);
                    if (versionLine.Length > 0) { printed.Add(W(versionLine)); t.Item().Text(W(versionLine)).FontSize(8).FontColor("#b45309"); }
                    foreach (var line in windowsLines) { printed.Add(W(line)); t.Item().Text(W(line)).FontSize(7.5f).FontColor(Muted); }
                    t.Item().Text(W(zoneLine) + (masked.Length > 0 ? " · " + masked : "")).FontSize(7.5f).FontColor(Muted);
                    printed.Add(InvestigationReportText.RegisterLine);
                    t.Item().PaddingTop(4).Text(InvestigationReportText.RegisterLine).FontSize(8).FontColor(Ink);
                });
                h.Item().SkipOnce().Text(W($"Caz {info.CaseId} · {info.Name}") + (open ? " · document în lucru" : "") + (masked.Length > 0 ? " · date personale mascate" : "")).FontSize(7.5f).FontColor(Muted);
                if (masked.Length > 0) printed.Add(masked);
                h.Item().PaddingTop(3).LineHorizontal(0.8f).LineColor(Ink);
            });
            page.Content().PaddingVertical(8).Column(root =>
            {
                root.Spacing(5);
                var col = root;   // the section being printed; the blocks of page 1 are in none
                // a paragraph is not split between two pages: no page begins with the last line of a sentence (T5-11)
                TextBlockDescriptor P(ColumnDescriptor c, string text) { text = W(text); printed.Add(text); return c.Item().PreventPageBreak().Text(text); }
                // Heading: numbered in print order, whatever sections the audience includes. It opens a column of its own that holds the section too: the space is asked for the heading
                // and the beginning of what follows it, so a heading is never alone at the foot of a page (T5-11).
                void Head(string title, float keep = 90, bool whole = false)
                {
                    var t = W(numbers.Next(title)); printed.Add(t);
                    ColumnDescriptor section = root;
                    var item = root.Item().PaddingTop(5);
                    (whole ? item.PreventPageBreak() : item.EnsureSpace(keep)).Column(c => { c.Spacing(5); section = c; });
                    section.Item().BorderBottom(0.8f).BorderColor(Line).PaddingBottom(2).Text(t).Bold().FontSize(11).FontColor(Ink);
                    col = section;
                }
                // A table of one-line rows; the tests read each row as one line, its cells joined by " · ".
                void Table(ColumnDescriptor c, float[] widths, string[] header, IEnumerable<string[]> rows)
                {
                    var list = rows.Select(row => row.Select(W).ToArray()).ToList();
                    printed.Add(string.Join(" · ", header));
                    c.Item().Table(table =>
                    {
                        table.ColumnsDefinition(d => { foreach (var w in widths) d.RelativeColumn(w); });
                        table.Header(th => { foreach (var x in header) th.Cell().BorderBottom(0.8f).BorderColor(Ink).Padding(1.5f).Text(x).Bold().FontSize(7); });
                        foreach (var row in list)
                        {
                            printed.Add(string.Join(" · ", row));
                            foreach (var x in row) table.Cell().BorderBottom(0.4f).BorderColor(Line).Padding(1).Text(x).FontSize(7);
                        }
                    });
                }
                // One finding or rule match: the label of each line in bold, evidence and steps smaller.
                // The anchor is inside the part that moves to the next page, so the page printed for a finding is the one where its card begins; the last lines stay together (T5-11).
                void Card(IReadOnlyList<string> lines, string? anchor = null)
                {
                    var box = col.Item().EnsureSpace(110);
                    if (anchor is not null) box = box.Section(anchor);
                    box.Border(0.6f).BorderColor("#94a3b8").Padding(6).Column(c =>
                    {
                        c.Spacing(1);
                        bool head = true, afterLabel = false;
                        int n = 0, tail = Math.Max(2, lines.Count - 2);
                        ColumnDescriptor part = c;
                        foreach (var l in lines)
                        {
                            var text = W(l); printed.Add(text);
                            // a label („Dovada:”, „Cum verificați:”) goes with the first line under it, and a command is not cut from its path or its fingerprint (P3-20)
                            bool label = ++n < tail && text.EndsWith(':');
                            if (label || n == tail && !afterLabel) c.Item().PreventPageBreak().Column(t => { t.Spacing(1); part = t; });
                            else if (n < tail && !afterLabel) part = c;
                            afterLabel = label;
                            bool indented = text.StartsWith(' ');
                            int colon = text.IndexOf(':');
                            var item = part.Item().PreventPageBreak();
                            if (head) item.Text(text).Bold().FontSize(9).FontColor(Ink);
                            else if (!indented && colon > 0 && colon < 20 && !text.StartsWith("Pentru specialiști", StringComparison.Ordinal))
                                item.Text(t => { t.Span(text[..(colon + 1)]).Bold().FontSize(8); t.Span(text[(colon + 1)..]).FontSize(8); });
                            else item.Text(text).FontSize(indented ? 7 : 7.5f).FontColor(indented ? "#334155" : Muted);
                            head = false;
                        }
                    });
                }
                void MembersTable(IReadOnlyList<Finding> members)
                {
                    if (members.Count < 2) return;
                    // the title of the table goes with its first rows, and a short table is not cut in the middle of a row
                    var item = col.Item();
                    (members.Count <= 5 ? item.PreventPageBreak() : item.EnsureSpace(70)).Column(t =>
                    {
                        t.Spacing(5);
                        P(t, $"Celelalte constatări de același fel ({members.Count - 1}), cu ce diferă:").FontSize(7.5f).Bold();
                        // the evidence is long (paths, registry keys): under what differs, in the widest column, never squeezed into one of its own
                        Table(t, [8, 1, 1.8f, 1.4f], ["Ce diferă, apoi proba și locul", "Cod", "Când", "Cont"],
                            members.Skip(1).Select(m => InvestigationReportText.MemberRowOf(members[0], m, zone)).Select(x => new[] { $"{x.What} · probă și loc: {x.Evidence}", x.Code, x.When, x.Who }));
                    });
                }
                void FindingCard(FindingGroup g, IReadOnlyList<string>? decisions = null)
                {
                    var f = g.Lead;
                    var refs = InvestigationReportText.GroupEvidence(g).Where(e => f.SupportingEvidence.Contains(e)).ToList();
                    var block = InvestigationReportText.MistakeBlockOf(f, zone, StepsFor(f.FindingId), refs, g.Members.Count - 1, Plain(f), id => evidence.GetValueOrDefault(id)?.OriginalName,
                        (e, at) => citedHours.Contains((e.EvidenceId, e.Locator)) ? citedHours[(e.EvidenceId, e.Locator)].Contains(at.ToUnixTimeSeconds()) : null);
                    // right under the title: whoever reads the card knows first that it was rejected; what was rejected whole asks for nothing
                    bool nothingToDo = g.Members.All(m => !Standing(m));
                    Card(decisions is { Count: > 0 } ? [.. block.Lines.Take(1), .. decisions, .. block.Lines.Skip(1).Where(l => !nothingToDo || !l.StartsWith("Ce faceți: ", StringComparison.Ordinal))] : block.Lines, f.FindingId);
                    MembersTable(g.Members);
                }
                // beyond the cap: a shorter card, never a silent cut
                void ShortCard(FindingGroup g)
                {
                    var f = g.Lead;
                    var refs = InvestigationReportText.GroupEvidence(g).Where(e => f.SupportingEvidence.Contains(e)).ToList();
                    var block = InvestigationReportText.ShortBlockOf(f, zone, StepsFor(f.FindingId), refs, g.Members.Count - 1, Plain(f));
                    Card(block.Lines, f.FindingId);
                    MembersTable(g.Members);
                }

                // T5-1: the card of the short report; every label of it is one a reader who is not a specialist understands
                void BriefCard(IReadOnlyList<string> lines, string color = "#94a3b8") =>
                    col.Item().PreventPageBreak().BorderLeft(2).BorderColor(color).PaddingLeft(6).Column(c =>
                    {
                        c.Spacing(1);
                        for (int i = 0; i < lines.Count; i++)
                        {
                            var text = W(lines[i]); printed.Add(text);
                            int colon = text.IndexOf(':');
                            bool story = i == 0;
                            c.Item().Text(t =>
                            {
                                t.Span(text[..(colon + 1)]).Bold().FontSize(story ? 8.5f : 8);
                                var rest = t.Span(text[(colon + 1)..]).FontSize(story ? 8.5f : 8);
                                if (story) rest.Bold();
                            });
                        }
                    });
                string SeverityColor(Severity x) => x >= Severity.High ? "#b45309" : "#94a3b8";
                string RestKinds = rejected.Count == 0 ? "informative, inofensive sau contrazise" : "informative, inofensive, contrazise sau respinse de revizor";

                // ---- Page 1: "Concluzie pe scurt" before everything else ----
                // F2: the result of the re-verification made just before this report, first on page 1.
                var preColor = pre.BlocksConfirmed ? "#b91c1c" : pre.Applicable && pre.Unverified == 0 ? "#065f46" : "#78350f";
                P(col, pre.LineUnderTheCase).FontSize(7.5f).Bold().FontColor(preColor);
                if (masker is not null) P(col, InvestigationReportText.MaskedNotice(masker.Keep)).FontSize(7.5f).Bold().FontColor("#78350f");
                if (InvestigationReportText.PasswordNotice(r) is { } pw) P(col, pw).FontSize(7.5f);
                col.Item().Background("#f8fafc").Border(1.2f).BorderColor(Ink).Padding(8).Column(sc =>
                {
                    sc.Spacing(2.5f);
                    // a heading goes to the next page with the first line under it, never alone at the foot of a page (P3-20)
                    void Sub(string title, IEnumerable<string> lines, float size = 8.5f, float titleSize = 9, string over = "")
                    {
                        var all = lines.ToList();
                        sc.Item().PreventPageBreak().Column(first =>
                        {
                            first.Spacing(2.5f);
                            if (over.Length > 0) P(first, over).Bold().FontSize(9).FontColor(Ink);
                            P(first, title).Bold().FontSize(titleSize).FontColor(Ink);
                            if (all.Count > 0) P(first, all[0]).FontSize(size);
                        });
                        foreach (var l in all.Skip(1)) P(sc, l).FontSize(size);
                    }
                    P(sc, "Concluzie pe scurt").Bold().FontSize(12).FontColor(Ink);
                    P(sc, summary.Verdict).Bold().FontSize(9);
                    if (summary.Serious.Count > 0)
                    {
                        Sub("Ce este grav", summary.Serious.Select(s => "• " + Page1(s)));
                        if (summary.SeriousMore.Length > 0) P(sc, summary.SeriousMore).FontSize(7.5f);
                    }
                    if (summary.Rejected.Count > 0) Sub(InvestigationReportText.RejectedHeading, summary.Rejected.Select(s => "• " + Page1(s)), 7.5f);
                    if (summary.DataLeft.Count > 0) Sub(InvestigationReportText.DataLeftHeading, summary.DataLeft.Select(s => "• " + Page1(s)));
                    Sub(DeletionsText.Heading, (brief ? summary.DeletedShort : summary.Deleted).Select(s => "• " + Page1(s)));
                    Sub("Ce nu s-a putut verifica (surse lipsă sau incomplete)", summary.NotChecked.Select(s => "• " + (annexes ? s : InvestigationReportPdfShort.NotCheckedLine(s, r.Gaps))), 7.5f);
                    Sub("Ce înseamnă pentru dumneavoastră", [summary.Meaning]);
                    if (!brief)
                    {
                    // a step already given in the owner's list, for the same findings, is not said twice
                    var inList = showMistakes ? ownerGroups.Take(InvestigationReportText.OwnerSummaryCap).Select(g => $"{OwnerActions.For(g.Lead)} ({g.Lead.FindingId})").ToHashSet(StringComparer.Ordinal) : [];
                    var steps = summary.NextSteps.Where(s => !inList.Contains(s)).ToList();
                    Sub("Pași următori", steps.Select(s => "• " + s));
                    if (showMistakes && ownerGroups.Count > 0)
                    {
                        // planner #14 E1: every mistake of medium severity or higher, not only the grave ones listed above
                        // G5: settings to correct first, then traces to investigate; each block with its count
                        foreach (var b in ownerSummary.Blocks)
                            Sub(b.HeadingWithCount, b.Lines.Select(l => "• " + l), 7.5f, 8, over: b == ownerSummary.Blocks[0] ? InvestigationReportText.OwnerSummaryHeading : "");
                        if (ownerSummary.More is { } more) P(sc, more).FontSize(7.5f);
                    }
                    }
                    if (showMistakes)
                    {
                        P(sc, ruleMistakes.Count == 0 ? $"De explicat sau de îndreptat: {mistakeTotal} (vezi secțiunea „{InvestigationReportText.MistakesHeading}”)"
                            : $"De explicat sau de îndreptat: {mistakeTotal} (din care {RoText.Count(ruleMistakes.Count, "potrivire de reguli", "potriviri de reguli")}) — vezi secțiunea „{InvestigationReportText.MistakesHeading}”").Bold().FontSize(9);
                        if (ruleMistakes.Count > 0) P(sc, InvestigationReportText.CountedAsEvents).FontSize(7.5f);
                    }
                    Sub("Ce poate și ce nu poate dovedi acest raport", [summary.CanProve, summary.CannotProve], 7.5f);
                });

                if (brief)
                {
                    // the measures, once each, right after the conclusion: this is what the reader of a short report has to decide
                    Head(InvestigationReportPdfShort.MeasuresHeading);
                    P(col, InvestigationReportPdfShort.MeasuresIntro).FontSize(7.5f).Italic().FontColor(Muted);
                    col.Item().Column(ms =>
                    {
                        ms.Spacing(2);
                        int n = 0;
                        foreach (var m in InvestigationReportPdfShort.Measures(summary.NextSteps, showMistakes ? mistakeGroups : [], numberOfTitle)) P(ms, $"{++n}) {m.Line}").FontSize(8);
                    });
                }

                col = root;
                // Evaluation 2026-11-05: the scope (why, period, systems, approver, legal basis, category, act) was missing from the report.
                var scopeLines = LogAnalyzer.Dfir.Case.ScopeForm.ReportLines(info.Scope);
                bool scopeOk = info.Scope?.IsConfirmed == true;
                col.Item().EnsureSpace(60).Border(1).BorderColor(scopeOk ? Line : "#b45309").Padding(5).Column(sc =>
                {
                    P(sc, scopeLines[0]).Bold().FontColor(scopeOk ? Ink : "#b45309");
                    foreach (var l in scopeLines.Skip(1)) P(sc, l).FontSize(7.5f);
                });
                if (closure is not null) P(col, ClosureSection.Line(closure, zone)).FontSize(8).Bold().FontColor(open || closure.Problem.Length > 0 ? "#92400e" : Ink);
                // Red: a source changed or vanished. Amber: every hash matches, but a source was empty or of an unexpected format (not interpreted), or has the name of a file that was already deleted.
                var (ibg, iborder, ifg) = !integrity.AllIntact ? ("#fef2f2", "#b91c1c", "#7f1d1d")
                                        : integrity.HasNotices || integrity.DeletedNames ? ("#fffbeb", "#d97706", "#78350f")
                                        : ("#ecfdf5", "#10b981", "#065f46");
                var banner = W(Page1(RoText.FixSentences(integrity.Banner)));
                printed.Add(banner);
                col.Item().Background(ibg).Border(1).BorderColor(iborder).Padding(5).Text(banner).FontSize(8).Bold().FontColor(ifg);
                // WP4: one verification line (automatic cross-check by a separate module of this application, not an external verification) and a warning when needed.
                col.Item().Border(0.8f).BorderColor(Line).Padding(5).Column(vc =>
                {
                    P(vc, verification is null ? "Verificare: nerulată pentru acest caz (Analysis/verification.json lipsește)." : verification.BannerRomanian + " (verificare automată, nu externă)")
                        .FontSize(8).Bold().FontColor(Ink);
                    if (verification?.Warning is { } warn)
                    {
                        warn = W(warn);
                        printed.Add(warn);
                        vc.Item().PaddingTop(3).Background("#fef2f2").Border(1).BorderColor("#b91c1c").Padding(4).Text(warn).FontSize(8).Bold().FontColor("#7f1d1d");
                    }
                    // R22.5: AI text reaches this report only through the case-level claim validation (AiValidationText); never raw.
                    foreach (var l in LogAnalyzer.Dfir.AI.AiValidationText.Lines(r.Case.Root, AiCaseFactsFactory.ForResult(r)))
                    {
                        var t = P(vc, l.Text).FontSize(l.Heading ? 8 : 7.5f);
                        if (l.Heading) t.Bold();
                        t.FontColor(l.Struck ? Muted : l.Warning ? "#7f1d1d" : Ink);
                        if (l.Struck) t.Strikethrough();
                    }
                });
                col.Item().Row(row =>
                {
                    void Box(RowDescriptor rw, string value, string label, string sub, string color) { sub = W(sub); printed.Add($"{value} {label} {sub}".Trim()); InvestigationReportPdf.Box(rw, value, label, sub, color); }
                    // only the parts that are there: „0 cu probe verificate · 0 indicative” says nothing
                    string Split(int checkedCount, int indicative) => string.Join(" · ", new[]
                    {
                        checkedCount > 0 ? $"{checkedCount} cu probe verificate" : "", indicative > 0 ? RoText.Count(indicative, "indicativă", "indicative") : "",
                    }.Where(x => x.Length > 0));
                    void Severe(Severity s, string label, string split, string color)
                    {
                        int apart = r.Findings.Count(f => f.Severity == s && !Standing(f));
                        Box(row, r.Findings.Count(f => f.Severity == s && Standing(f)).ToString(), label, string.Join(" · ", new[] { split, apart > 0 ? $"în plus, {RoText.Count(apart, "respinsă", "respinse")} de revizor" : "" }.Where(x => x.Length > 0)), color);
                    }
                    Severe(Severity.Critical, "CRITICE", Split(summary.CriticalConfirmed, summary.CriticalIndicative), "#7f1d1d");
                    Severe(Severity.High, "RIDICATE", Split(summary.HighConfirmed, summary.HighIndicative), "#b45309");
                    Severe(Severity.Medium, "MEDII", "", "#78716c");
                    Box(row, RoText.Number(r.Timeline.Count), "EVENIMENTE", "", "#334155");
                    Box(row, ReadingNotes.Missing(r.Gaps).Count.ToString(), "SURSE LIPSĂ SAU INCOMPLETE", "", "#475569");
                });
                P(col, InvestigationReportText.SupportedMeans).FontSize(7).FontColor(Muted);
                P(col, r.ProcedureProfileLine).FontSize(7.5f).FontColor(Muted);
                if (notes.Length > 0) P(col, "Observații: " + notes);

                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.IncidentChains))
                {
                    Head("Ce s-a întâmplat (lanțuri de incident)", 120);
                    if (chains.Count == 0) P(col, "Nu s-au găsit constatări grave grupate în timp.").FontColor(Muted);
                    // a chain keeps the steps that the analysis found; which of them the reviewer rejected is said with it
                    IEnumerable<string> Chained(Finding c) => Decisions(new FindingGroup(c, [c])).Concat(c.RelatedFindingIds.Where(rejected.ContainsKey).ToList() is { Count: > 0 } steps
                        ? [$"Decizia: dintre constatările legate aici, {ClosureSection.RejectedCount(steps.Count)}: {string.Join(", ", steps.Select(id => $"{id} ({rejected[id].Reviewer})"))}"] : []);
                    if (brief) foreach (var c in chains) BriefCard([.. InvestigationReportPdfShort.CardLines(new FindingGroup(c, [c]), zone, Plain, numberOfTitle, rejected: !Standing(c)), .. Chained(c)], Standing(c) ? "#7f1d1d" : Line);
                    else foreach (var c in chains)
                        col.Item().EnsureSpace(90).Border(0.8f).BorderColor("#7f1d1d").Padding(6).Column(cc =>
                        {
                            cc.Spacing(1);
                            P(cc, $"{Plain(c)}  [{RoLabels.Severity(c.Severity)} · {RoLabels.Classification(c.Classification)} · {c.FindingId}]").Bold();
                            foreach (var d in Chained(c)) P(cc, d).FontSize(8).Bold();
                            foreach (var step in SecretMask.Apply(c.Description).Split(" → "))
                                P(cc, "→ " + ChainStepText(step)).FontSize(7.5f);
                            // announced as in the cards of the findings: an innocent explanation read as a warning turns the chain into a verdict (T5-24)
                            foreach (var a in c.AlternativeExplanations.Where(a => !string.IsNullOrWhiteSpace(a))) P(cc, InvestigationReportPdfShort.AlternativePrefix + a).FontSize(7).Italic().FontColor(Muted);
                            foreach (var m in c.MissingEvidence) P(cc, "Lipsește: " + m).FontSize(7).Italic().FontColor(Muted);
                            foreach (var x in c.ContradictingEvidence) P(cc, "Contrazice: " + x).FontSize(7).Italic().FontColor("#92400e");
                            foreach (var l in InvestigationReportText.SpecificLimitations(c).Specific) P(cc, "Limită: " + l).FontSize(7).Italic().FontColor(Muted);
                        });
                }
                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.Gaps) && !annexes)
                {
                    Head(InvestigationReportPdfShort.GapsHeading);
                    var missing = ReadingNotes.Missing(r.Gaps);
                    P(col, missing.Count > 0 ? InvestigationReportPdfShort.GapsIntro : unfinished ? InvestigationReportText.GapsNotWhole : "Nicio sursă lipsă raportată.").FontSize(7.5f).FontColor(Muted);
                    foreach (var l in InvestigationReportPdfShort.GapLines(missing)) P(col, "• " + l).FontSize(8);
                }
                else if (S(LogAnalyzer.Dfir.Reporting.ReportSection.Gaps))
                {
                    Head("Surse lipsă sau incomplete (înaintea constatărilor: limitează ce se poate afirma)");
                    var missing = ReadingNotes.Missing(r.Gaps);
                    if (unfinished || missing.Count == 0) P(col, unfinished ? InvestigationReportText.GapsNotWhole : "Nicio sursă lipsă raportată.").FontColor(Muted);
                    foreach (var g in missing)
                        P(col, RoText.FixSentences($"{LogAnalyzer.Dfir.Language.SourceNames.WithId(RoText.CleanPathsInText(g.Artifact))} — {RoLabels.Source(g.Status)}: {Sentence(RoText.CleanPathsInText(g.Reason))} Impact: {Sentence(g.Impact)} {(g.AlternativeSource.Length > 0 ? "Sursă alternativă: " + Sentence(g.AlternativeSource) : "")}".TrimEnd())).FontSize(7.5f);
                    if (ReadingNotes.Lines(r.Gaps) is { Count: > 0 } readingNotes)
                    {
                        P(col, ReadingNotes.Heading + ":").FontSize(7.5f).FontColor(Muted);
                        foreach (var n in readingNotes) P(col, RoText.FixSentences(n)).FontSize(7.5f).FontColor(Muted);
                    }
                }
                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.Findings) && brief)
                {
                    Head(InvestigationReportText.MistakesHeading, 110);
                    P(col, mistakeTotal > 0 ? InvestigationReportPdfShort.CardsIntro : rejected.Count == 0 ? InvestigationReportText.MistakesNone : InvestigationReportText.MistakesWithoutRejected).FontSize(7.5f).Italic().FontColor(Muted);
                    if (mistakes.Count > 0) P(col, InvestigationReportPdfShort.HowSureMeaning(mistakes)).FontSize(7.5f).Italic().FontColor(Muted);
                    if (r.DetectionsNotKept.Length > 0) P(col, "Potrivirile de reguli nu sunt incluse în această listă. " + r.DetectionsNotKept).FontSize(8).Italic();
                    foreach (var g in mistakeGroups) BriefCard(InvestigationReportPdfShort.CardLines(g, zone, Plain, numberOfTitle), SeverityColor(g.Lead.Severity));
                    foreach (var rule in ruleMistakes.GroupBy(m => m.Hit.RuleId, StringComparer.Ordinal)) BriefCard(InvestigationReportPdfShort.RuleCardLines(rule.ToList(), zone));
                    if (stories.Count > 0)
                    {
                        Head("Cine ce a făcut (pe persoane)");
                        P(col, InvestigationReportPdfShort.PeopleIntro).FontSize(7.5f).Italic().FontColor(Muted);
                        foreach (var s in stories) P(col, InvestigationReportPdfShort.PersonLine(s)).FontSize(8);
                    }
                    var told = mistakes.Select(f => f.FindingId).ToHashSet(StringComparer.Ordinal);
                    var rest = InvestigationReportText.GroupFindings(others.Where(f => !told.Contains(f.FindingId)));
                    if (rest.Count > 0 || mistakeTotal == 0)
                    {
                        Head($"Celelalte constatări ({RestKinds})");
                        if (rest.Count == 0) P(col, "Nicio constatare.").FontColor(Muted);
                        foreach (var g in rest) foreach (var l in InvestigationReportPdfShort.RestLines(g, Plain, rejected)) P(col, l).FontSize(8);
                    }
                    var general = InvestigationReportText.GenericLimitationLines(r.Findings);
                    if (general.Count > 0)
                    {
                        Head(InvestigationReportText.GenericLimitationsHeading);
                        foreach (var l in general) P(col, "• " + l).FontSize(7.5f);
                    }
                }
                else if (S(LogAnalyzer.Dfir.Reporting.ReportSection.Findings))
                {
                    // planner #11 A3: the mistakes first, each one checkable on paper; this is where a finding is told in full, once
                    // never the heading alone at the foot of a page with its first finding on the next: they move together
                    Head(InvestigationReportText.MistakesHeading, 230);
                    P(col, InvestigationReportText.MistakesRule + (rejected.Count == 0 ? "" : " " + InvestigationReportText.MistakesWithoutRejected)).FontSize(7.5f).Italic().FontColor(Muted);
                    if (ruleMistakes.Count > 0) P(col, InvestigationReportText.RuleMistakesRule + " " + InvestigationReportText.CountedAsEvents).FontSize(7.5f).Italic().FontColor(Muted);
                    if (mistakeTotal == 0) { if (rejected.Count == 0) P(col, InvestigationReportText.MistakesNone); }
                    else P(col, $"Comenzile de la „Cum verificați” se rulează din folderul cazului „{Path.GetFileName(r.Case.Root.TrimEnd('\\', '/'))}” (căile sunt relative la el).").FontSize(7.5f).FontColor(Muted);
                    if (r.DetectionsNotKept.Length > 0) P(col, "Potrivirile de reguli nu sunt incluse în această listă. " + r.DetectionsNotKept).FontSize(8).Italic();
                    foreach (var g in mistakeGroups.Take(InvestigationReportText.MistakesCap)) FindingCard(g);
                    var byRuleMatched = ruleMistakes.GroupBy(m => m.Hit.RuleId, StringComparer.Ordinal).ToList();
                    int room = Math.Max(0, InvestigationReportText.MistakesCap - Math.Min(mistakeGroups.Count, InvestigationReportText.MistakesCap));
                    foreach (var rule in byRuleMatched.Take(room))
                    {
                        var rm = rule.First();
                        var id = rm.Hit.RuleId;
                        var steps = StepsFor(id);
                        var blk = InvestigationReportText.RuleMistakeBlockOf(rm, zone, timelineIndex.Value.GetValueOrDefault((rm.Hit.EvidenceId, rm.Hit.Locator)), evidence.GetValueOrDefault(rm.Hit.EvidenceId),
                            e => LogAnalyzer.Dfir.Presentation.ManualVerification.For(e, evidence.GetValueOrDefault(e.EvidenceId), null, timelineIndex.Value.GetValueOrDefault((e.EvidenceId, e.Locator))));
                        Card(blk.Lines);
                        if (rule.Count() > 1)
                        {
                            P(col, $"Celelalte potriviri ale aceleiași reguli ({rule.Count() - 1}):").FontSize(7.5f).Bold();
                            Table(col, [5, 2.2f, 1.6f], ["Ce s-a potrivit", "Probă și loc", "Când"],
                                rule.Skip(1).Select(m => InvestigationReportText.RuleRowOf(m, zone, timelineIndex.Value.GetValueOrDefault((m.Hit.EvidenceId, m.Hit.Locator)))));
                        }
                    }
                    var beyondGroups = mistakeGroups.Skip(InvestigationReportText.MistakesCap).ToList();
                    if (beyondGroups.Count > 0)
                    {
                        P(col, InvestigationReportText.ShortCardsNote(beyondGroups.Sum(g => g.Members.Count))).FontSize(8).Italic();
                        foreach (var g in beyondGroups) ShortCard(g);
                    }
                    var beyondRules = byRuleMatched.Skip(room).SelectMany(g => g).Select(m => InvestigationReportText.RuleRowOf(m, zone, timelineIndex.Value.GetValueOrDefault((m.Hit.EvidenceId, m.Hit.Locator)))).ToList();
                    if (beyondRules.Count > 0)
                    {
                        P(col, $"Încă {RoText.Count(beyondRules.Count, "potrivire de reguli", "potriviri de reguli")}, pe câte un rând:").FontSize(8).Italic();
                        Table(col, [5, 2.6f, 1.8f], ["Ce s-a potrivit", "Probă și loc", "Când"], beyondRules);
                    }
                    // owner 2026-11-06 („cine se face vinovat”): the same findings regrouped by person, each in the order it happened; never a verdict of guilt
                    if (stories.Count > 0)
                    {
                        Head("Cine ce a făcut (pe persoane, în ordinea timpului)");
                        P(col, LogAnalyzer.Dfir.Language.PeopleStory.Intro).FontSize(7.5f).Italic().FontColor(Muted);
                        foreach (var s in stories)
                            col.Item().EnsureSpace(50).BorderLeft(2).BorderColor(s.Serious > 0 ? "#b45309" : Line).PaddingLeft(6).Column(pc =>
                            {
                                P(pc, s.Title).Bold().FontSize(8.5f).FontColor(Ink);
                                foreach (var l in s.Lines)
                                    P(pc, "• " + l.Sentence).FontSize(7.5f);
                                if (s.Omitted > 0) P(pc, s.OmittedLine).FontSize(7).Italic().FontColor(Muted);
                            });
                    }
                    Head("Constatări", 180);
                    var told = mistakes.Select(f => f.FindingId).ToHashSet(StringComparer.Ordinal);
                    var rest = InvestigationReportText.GroupFindings(others.Where(f => !told.Contains(f.FindingId)));
                    if (told.Count > 0)
                        P(col, $"Constatările din secțiunea „{InvestigationReportText.MistakesHeading}” sunt descrise o singură dată, acolo." + (rest.Count > 0 ? $" Aici sunt celelalte ({RestKinds})." : " Alte constatări nu există.")).FontSize(7.5f);
                    else if (rest.Count == 0) P(col, "Nicio constatare.").FontColor(Muted);
                    foreach (var g in rest) FindingCard(g, [.. Decisions(g)]);

                    var general = InvestigationReportText.GenericLimitationLines(r.Findings);
                    if (general.Count > 0)
                    {
                        Head(InvestigationReportText.GenericLimitationsHeading);
                        foreach (var l in general) P(col, "• " + l).FontSize(7.5f);
                        P(col, "Limitările specifice unei constatări sunt trecute la constatarea respectivă.").FontSize(7).Italic().FontColor(Muted);
                    }

                    // E7: user activity (ShellBags, RecentDocs, Office MRU, Recycle Bin): counts and the strongest rows, with what each time means; never an overclaim
                    foreach (var (text, head) in InvestigationReportText.UserActivityLines(r))
                    {
                        var line = P(col, RoText.CleanPathsInText(text)).FontSize(head ? 8.5f : 7.5f);
                        if (head) line.Bold();
                    }
                }
                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.EvidenceCollected))
                {
                    Head("Elemente de probă colectate și citite");
                    foreach (var c in r.Collection)
                        P(col, $"{LogAnalyzer.Dfir.Language.SourceNames.WithId(c.Collector)}: {RoLabels.Source(c.Status)}, {InvestigationReportText.Some(c.EvidenceCount, "niciun element de probă", "element de probă", "elemente de probă")} ({InvestigationReportText.Span(c.StartUtc, c.EndUtc, zone)}) {InvestigationReportText.GroupErrors(c.Errors)}").FontSize(7.5f);
                    P(col, "Fișele colectării").Bold().FontSize(9).FontColor(Ink);
                    if (r.AcquisitionRunsError.Length > 0)
                        P(col, RoText.CleanPathsInText("Fișele de colectare nu au putut fi citite: " + r.AcquisitionRunsError)).FontSize(7.5f).Bold();
                    else if (r.AcquisitionRuns.Count == 0)
                        P(col, "Nicio fișă de colectare (cazul nu are colectare făcută de aplicație)").FontSize(7.5f).FontColor(Muted);
                    foreach (var run in r.AcquisitionRuns)
                    {
                        var runLine = P(col, RoText.CleanPathsInText(run.IsTrusted
                            ? $"{run.ShortId}: {InvestigationReportText.Span(run.StartUtc, run.EndUtc, zone)} · operator {run.Operator} · stație {run.Station} · versiune {run.ApplicationVersion} · {run.StateText} · {RoText.Count(run.ItemCount, "fișier", "fișiere")} · {run.VerificationText}"
                            : $"{run.ShortId}: {run.VerificationText}")).FontSize(7.5f);
                        if (run.HasProblem) runLine.Bold();
                        foreach (var rc in run.Collectors)
                            P(col, RoText.CleanPathsInText($"    {LogAnalyzer.Dfir.Language.SourceNames.WithId(rc.Name)} {rc.Version}: {rc.StatusText}, {RoText.Count(rc.ItemCount, "fișier", "fișiere")}, amprentă listă {rc.ManifestShort}" + (rc.FirstError.Length > 0 ? $", motiv: {rc.FirstError}" : ""))).FontSize(7f).FontColor(Muted);
                    }
                    var parsed = r.Parsing.Where(p => p.Status != EvidenceStatus.SkippedByDesign).GroupBy(p => (p.Parser, p.ParserVersion, p.ParserStatus)).ToList();
                    if (parsed.Count > 0)
                        Table(col, [4.2f, 2, 0.8f, 1.1f, 1.2f], ["Parser și versiune", "Cât de testat", "Fișiere", "Înregistrări", "Stări"],
                            parsed.Select(g => new[]
                            {
                                $"{LogAnalyzer.Dfir.Language.SourceNames.WithId(g.Key.Parser)} {g.Key.ParserVersion}{ReadingNotes.ReadBy(g)}",
                                g.Key.ParserStatus.Length > 0 ? InvestigationReportText.ParserStatusRomanian(g.Key.ParserStatus) : "—",
                                RoText.Number(g.Count()), RoText.Number(g.Sum(p => p.Records)), string.Join(", ", g.Select(p => RoLabels.Source(p.Status)).Distinct()),
                            }));
                    foreach (var s in r.Parsing.Where(p => p.Status == EvidenceStatus.SkippedByDesign))
                        P(col, $"{s.EvidenceId} necitit (omis intenționat): {s.Error}").FontSize(7.5f).FontColor(Muted);
                    P(col, "Starea unui parser: „validat pe date reale” = test de regresie pe un corpus real; „testat doar pe date sintetice” = doar teste pe date create pentru test; descrierea completă a fiecărui parser: Analysis/parsers.json.").FontSize(7).Italic().FontColor(Muted);
                }
                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.Detections))
                {
                    Head("Detecții (reguli IOC / Sigma / YARA)");
                    foreach (var line in InvestigationReportText.DetectionStatusLines(r)) P(col, line).FontColor(Muted);
                    var rulesById = new Dictionary<string, LogAnalyzer.Dfir.Detection.DetectionRule>(StringComparer.Ordinal);
                    foreach (var rule in r.RulesUsed) rulesById.TryAdd(rule.RuleId, rule);
                    // the gravest first, so a rule of high level with one match is not left out behind noisy ones
                    var byRule = r.Detections.GroupBy(d => (d.RuleId, d.RuleVersion, d.RuleSha256, d.Title))
                        .Select(g => (g.Key, Hits: g.ToList(), Rank: g.Max(d => InvestigationReportText.DetectionRank(d, rulesById))))
                        .OrderByDescending(g => g.Rank).ThenByDescending(g => g.Hits.Count).ToList();
                    foreach (var g in byRule.Take(InvestigationReportText.MaxReportedRules))
                        col.Item().EnsureSpace(40).Column(cc =>
                        {
                            P(cc, $"{g.Key.Title} — {RoText.Count(g.Hits.Count, "potrivire", "potriviri")} (nivel {InvestigationReportText.LevelWord(g.Rank)})").Bold().FontSize(8);
                            P(cc, $"Regula {g.Key.RuleId} versiunea {g.Key.RuleVersion}, SHA-256 {Short(g.Key.RuleSha256)}").FontSize(7).FontColor(Muted);
                            foreach (var d in g.Hits.Take(InvestigationReportText.MaxReportedHits)) P(cc, $"Element de probă {d.EvidenceId} · {RoText.CleanPathsInText(d.Locator)} · {SecretMask.Apply(d.Match)}").FontSize(7).FontColor(Muted);
                            if (g.Hits.Count > InvestigationReportText.MaxReportedHits)
                                P(cc, $"… încă {RoText.Count(g.Hits.Count - InvestigationReportText.MaxReportedHits, "potrivire", "potriviri")} ale acestei reguli, în Analysis/detections.json.").FontSize(7).FontColor(Muted);
                        });
                    if (InvestigationReportText.OmittedRulesText(byRule.Select(g => g.Hits.Count).ToList(), byRule.Select(g => g.Rank).ToList()) is { } omitted) P(col, omitted).Bold().FontSize(7.5f);
                    P(col, "O potrivire arată că elementul de probă îndeplinește criteriile regulii; nu dovedește singură intenția sau rezultatul unei activități.").FontSize(7).Italic().FontColor(Muted);
                }
                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.Identities))
                {
                    Head("Conturi, sesiuni și căi (identități)");
                    foreach (var l in InvestigationReportText.IdentityLines(r.Identity, r.IdentityGraph, masked: masker is not null))
                        P(col, l.Text).FontSize(l.Heading ? 8 : 7.5f).FontColor(l.Warn ? "#92400e" : "#1e293b");
                    P(col, "Un cont este cheia SID-ului lui, nu numele. Procesele și resursele sunt legate de un cont numai prin aceeași stație și același LogonId, în intervalul sesiunii; ce nu poate fi legat este numărat, nu ghicit. Detalii: Analysis/identity.json și Analysis/identity_graph.json.")
                        .FontSize(7).Italic().FontColor(Muted);
                }
                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.AntiForensics))
                {
                    Head(brief ? "Ascunderea sau ștergerea urmelor" : "Ascunderea sau ștergerea urmelor (anti-forensics)");
                    if (brief && r.AntiForensics.Count > 0)
                        foreach (var l in InvestigationReportPdfShort.HiddenTraceLines(r.AntiForensics)) P(col, "• " + l).FontSize(8);
                    if (r.AntiForensics.Count == 0)
                        P(col, r.AntiForensicsNotKept.Length > 0 ? r.AntiForensicsNotKept : "Nicio verificare de ascundere a urmelor nu a fost făcută în această analiză.").FontSize(8).FontColor("#92400e");
                    if (!brief) foreach (var a in r.AntiForensics.OrderBy(a => a.Result).ThenBy(a => a.Id))
                    {
                        string color = a.Result == AntiForensicResult.Detected ? "#b91c1c" : a.Result == AntiForensicResult.Undetermined ? "#92400e" : "#1e293b";
                        col.Item().EnsureSpace(24).Column(ac =>
                        {
                            if (a.Plain.Length > 0)
                            {
                                // the plain sentence leads; the codes stay below for the specialist (owner 2026-11-06)
                                P(ac, a.Plain).FontSize(7.5f).FontColor(color);
                                P(ac, RoText.FixSentences($"Pentru specialiști: {a.Id} {a.Technique}{(a.Attack.Length > 0 ? $" ({a.Attack})" : "")} — {a.ResultRomanian}: {RoText.CleanPathsInText(SecretMask.Apply(a.Reason))}")).FontSize(7).FontColor(Muted);
                            }
                            else
                                P(ac, RoText.FixSentences($"{a.Id} {a.Technique}{(a.Attack.Length > 0 ? $" ({a.Attack})" : "")} — {a.ResultRomanian}: {RoText.CleanPathsInText(SecretMask.Apply(a.Reason))}")).FontSize(7.5f).FontColor(color);
                        });
                    }
                    if (!brief) P(col, "DETECTAT = urmă observată în elementele de probă (nu dovedește singură intenția); NEDETECTAT = sursa relevantă a fost analizată și nu arată urma; NEDETERMINAT = sursa lipsește, nu a fost citită sau nu acoperă perioada. Nicio verificare nu înseamnă „curat”.").FontSize(7).Italic().FontColor(Muted);
                }
                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.PolicyTimeline))
                {
                    Head("Cronologie politici");
                    P(col, r.PolicyTimelineLine).FontSize(7.5f);
                    if (r.PolicyTimeline is { } policyTimeline)
                        foreach (var pl in PolicyTimelineReport.Lines(policyTimeline))
                            P(col, pl.Text).FontSize(pl.Style == PolicyLineStyle.Heading ? 8.5f : 7.5f).FontColor(pl.Style switch
                            {
                                PolicyLineStyle.Bad => "#b91c1c", PolicyLineStyle.Warn => "#92400e", PolicyLineStyle.Muted => Muted, _ => "#1e293b",
                            });
                    P(col, "Comportament: observat / neobservat / neevaluabil, cu motivul; niciodată dedus dincolo de probe. Un nivel nedeterminat nu înseamnă conform. Detalii: Analysis/policy_timeline.json.")
                        .FontSize(7).Italic().FontColor(Muted);
                }
                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.Integrity))
                {
                    Head("Integritatea elementelor de probă (reverificată acum)");
                    var odd = integrity.Items.Where(i => i.SpecStatus != "AVAILABLE" || i.Detail.Length > 0).ToList();
                    P(col, $"{RoText.Count(integrity.Items.Count, "element de probă reverificat", "elemente de probă reverificate")}; starea și amprenta fiecăruia sunt în anexa de la sfârșit." +
                           (odd.Count > 0 ? " Cele cu probleme sau observații:" : "")).FontSize(7.5f);
                    foreach (var i in odd)
                        P(col, $"{i.EvidenceId} {InvestigationReportText.SpecStatusRomanian(i.SpecStatus)}" + (i.Detail.Length > 0 ? $" · {RoText.CleanPathsInText(i.Detail)}" : "")).FontSize(7.5f).FontColor(i.CanParse ? "#1e293b" : "#b91c1c");
                    if (r.RejectedFindings.Count > 0)
                        P(col, $"{RoText.Count(r.RejectedFindings.Count, "constatare", "constatări")} {(r.RejectedFindings.Count == 1 ? "a fost respinsă" : "au fost respinse")} pentru că nu trimit la elemente de probă din caz (detalii în findings.json).").FontSize(7.5f).Italic();
                }
                // T10-2: who answers for the case: who closed it, who approved, what was decided about the findings; the report of the management has the line above
                if (closure is not null && audience != LogAnalyzer.Dfir.Reporting.ReportAudience.Management)
                {
                    Head(ClosureSection.Heading);
                    foreach (var l in ClosureSection.Lines(closure, r.Findings, zone)) P(col, l).FontSize(8);
                }
                if (S(LogAnalyzer.Dfir.Reporting.ReportSection.LegalNotes))
                {
                    Head("Note juridice");
                    if (audience == LogAnalyzer.Dfir.Reporting.ReportAudience.Legal)
                        P(col, "Ce poate și ce nu poate dovedi acest raport: " + summary.CanProve + " " + summary.CannotProve).FontSize(7.5f);
                    else
                        P(col, "Ce poate și ce nu poate dovedi acest raport: vezi caseta „Concluzie pe scurt” de la începutul raportului.").FontSize(7.5f);
                    P(col, "Stările constatărilor folosesc cuvinte cu sens precis: „coroborată” înseamnă că cel puțin două surse independente de pe aceeași stație arată același fapt (o asociere sau o constatare despre mai multe fapte ori obiecte nu devine coroborată); „susținută” înseamnă că probele există și sunt intacte, dar nu două surse independente arată același fapt; „asociată” înseamnă doar legătură în timp sau în cale; „indiciu – de confirmat” cere confirmarea unui analist. Nicio stare nu stabilește intenția sau vinovăția.").FontSize(7.5f);
                    P(col, "Lanțul de custodie și jurnalul de audit au amprente în subsolul fiecărei pagini; amprenta fiecărui element de probă este în anexă. Orice modificare ulterioară a unui element de probă schimbă amprenta și este semnalată la reverificare.").FontSize(7.5f);
                }
                if (brief)
                {
                    // what the short report leaves out is said, with where it is and under which numbers
                    Head(InvestigationReportPdfShort.WhereHeading);
                    foreach (var l in InvestigationReportPdfShort.WhereLines(r.Findings, audience)) P(col, l).FontSize(8);
                    // which case it is and whether the application was on the station: the two lines of the annex below that are not for specialists only
                    if (!annexes) foreach (var l in footprint.Lines().Take(2)) P(col, l).FontSize(7.5f);
                }
                if (annexes)
                {
                // F10: what this application wrote or changed on the analysed station, paths generalised.
                Head("Amprenta analizei pe țintă");
                foreach (var l in footprint.Lines()) P(col, l).FontSize(7.5f);
                // the whole provenance, once; the footer of every page carries its short form
                foreach (var l in LogAnalyzer.Dfir.Windows.Audit.ReportFooter.ProvenanceFor(zone)) P(col, l).FontSize(7.5f);

                Head("Legendă coduri");
                P(col, "Corpul raportului folosește termeni în română; codurile în engleză din datele cazului (findings.json și celelalte fișiere din Analysis) se potrivesc astfel:").FontSize(7.5f);
                foreach (var l in InvestigationReportText.Legend()) P(col, l).FontSize(7).FontColor(Muted);
                // the ATT&CK numbers printed above (findings, checks for hidden traces): which were replaced since, and the notice of their owner
                foreach (var l in InvestigationReportText.AttackNotes(brief ? [] : r.Findings.Select(f => f.MitreTechniqueId).Concat(S(LogAnalyzer.Dfir.Reporting.ReportSection.AntiForensics) ? r.AntiForensics.Select(a => a.Attack) : [])))
                    P(col, l).FontSize(7).FontColor(Muted);
                }

                // usability 2026-10-16: the technical words printed above (and the SHA-256 of the evidence annex), explained in plain Romanian; only those that appear
                var explained = LogAnalyzer.Dfir.Windows.Audit.TermCatalog.AppendixLines(string.Join("\n", printed) + (annexes && evidence.Count > 0 ? "\nSHA-256" : ""));
                if (explained.Count > 0)
                {
                    Head(LogAnalyzer.Dfir.Windows.Audit.TermCatalog.AppendixTitle);
                    // two columns: the same terms in half the height
                    col.Item().Row(row =>
                    {
                        row.Spacing(12);
                        foreach (var half in explained.Chunk((explained.Count + 1) / 2))
                            row.RelativeItem().Column(c => { c.Spacing(2); foreach (var l in half) P(c, "• " + l).FontSize(7); });
                    });
                }

                if (!annexes) return;
                Head("Anexă: elemente de probă și amprente SHA-256");
                var states = integrity.Items.GroupBy(i => i.EvidenceId).ToDictionary(g => g.Key, g => g.First().SpecStatus, StringComparer.Ordinal);
                P(col, $"Cronologia completă: Analysis/timeline.csv · constatări: Analysis/findings.json · lanțul de custodie: Logs/chain_of_custody.csv (în folderul cazului „{Path.GetFileName(r.Case.Root.TrimEnd('\\', '/'))}”). " +
                       "„Indisponibil” înseamnă că sursa nu a putut fi citită, nu că activitatea nu a avut loc. O constatare marcată „indiciu – de confirmat” cere confirmarea analistului.")
                    .FontSize(7).Italic().FontColor(Muted);
                if (evidence.Count == 0) P(col, "Niciun element de probă în caz.").FontColor(Muted);
                else
                    Table(col, [1.2f, 3.8f, 1.7f, 4.6f], ["Probă și stare", "Fișierul în caz și mărimea", "Intrare în caz", "Amprenta"],
                        evidence.Values.OrderBy(e => e.EvidenceId, StringComparer.Ordinal).Select(e => new[]
                        {
                            $"{e.EvidenceId} {(states.TryGetValue(e.EvidenceId, out var st) ? InvestigationReportText.SpecStatusRomanian(st) : "neverificat")}",
                            $"{RoText.ReadablePath(e.StoredPath)} · {RoText.Count(e.Size, "octet", "octeți")}",
                            $"{InvestigationReportText.AcquisitionRomanian(e.AcquisitionMethod)} {L(e.AcquiredAtUtc)}",
                            $"SHA-256 {e.Sha256}",
                        }));
                // planner #14 E1: the printable checklist closes the report; same set and order as "Rezumat pentru proprietar"; printed through P, so masked like the rest
                // not in a short report: its lines send to the steps of each finding, which are only in the full one
                if (showMistakes && !brief && ownerGroups.Count > 0)
                {
                    // whole on one page when it fits on one, right after the annex when there is room left (T5-11): never a page break of its own
                    Head(InvestigationReportText.ChecklistHeading, whole: true);
                    P(col, "Printați lista; pașii fiecărei linii sunt la constatarea indicată. Bifați căsuța după ce ați verificat.").FontSize(7.5f).Italic().FontColor(Muted);
                    if (InvestigationReportText.ChecklistWithout(chains) is { Length: > 0 } without) P(col, without).FontSize(7.5f).Italic().FontColor(Muted);
                    var rows = InvestigationReportText.ChecklistRows(ownerGroups);
                    printed.Add("Constatarea · Rezultat · Verificat de: · Data");
                    col.Item().Table(table =>
                    {
                        table.ColumnsDefinition(d => { d.ConstantColumn(16); d.RelativeColumn(6.2f); d.RelativeColumn(2); d.RelativeColumn(1.6f); d.RelativeColumn(1.1f); });
                        table.Header(th => { foreach (var x in new[] { "", "Constatarea", "Rezultat", "Verificat de:", "Data" }) th.Cell().BorderBottom(0.8f).BorderColor(Ink).Padding(2).Text(x).Bold().FontSize(7.5f); });
                        foreach (var row in rows)
                        {
                            var title = W($"{row.Title}");
                            var where = W($"pașii: la constatarea {row.FindingId}");
                            printed.Add($"{InvestigationReportText.ChecklistBox} {title}");
                            printed.Add($"  {where}");
                            IContainer Cell() => table.Cell().ShowEntire().BorderBottom(0.4f).BorderColor(Line).Padding(2.5f).MinHeight(20);
                            Cell().PaddingTop(1).AlignLeft().Width(9).Height(9).Border(0.9f).BorderColor(Ink);
                            Cell().Column(c =>
                            {
                                c.Item().Text(title).Bold().FontSize(8);
                                c.Item().Text(t => { t.DefaultTextStyle(x => x.FontSize(7.5f).FontColor(Muted)); t.Span(where + ", pagina "); t.BeginPageNumberOfSection(row.FindingId); });
                            });
                            Cell(); Cell(); Cell();
                        }
                    });
                }
            });
            LogAnalyzer.Dfir.Windows.Audit.ReportFooter.Compose(page.Footer(), "investigation", $"LogAnalyzer {DfirInfo.ApplicationVersion} · {W(info.CaseId)}", seal,
                W(markingLine), zone);
        }));
        if (masker is not null)
        {
            // the first composition only teaches the masker: a name recognised on the last page is masked on the first one too
            document.GeneratePdf();
            printed.Clear(); stepAt.Clear(); numbers = new InvestigationReportText.SectionCounter();
        }
        document.Named(W(reportTitle)).GeneratePdf(path);   // masked like the page, after the first composition
        TextObserver.Value?.Invoke(string.Join("\n", printed));
    }

    /// <summary>One sentence ending in exactly one full stop (a reason that already ends with one is not given a second).</summary>
    private static string Sentence(string s) => s.Length == 0 ? "—." : s.TrimEnd().TrimEnd('.') + ".";

    /// <summary>The case's Analysis/verification.json, or null when absent or unreadable (a report must still be produced for an old case).</summary>
    internal static VerificationReport? ReadVerification(string caseRoot)
    {
        try { return VerificationReport.Read(Path.Combine(caseRoot, "Analysis", VerificationReport.FileName)); }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException or IOException or UnauthorizedAccessException) { return null; }
    }

    private static string Short(string sha) => sha.Length >= 16 ? sha[..16] + "…" : sha.Length > 0 ? sha : "—";

    private static void Box(RowDescriptor row, string value, string label, string sub, string color) =>
        row.RelativeItem().Padding(2).Background(color).Padding(6).Column(c =>
        {
            c.Item().AlignCenter().Text(value).Bold().FontSize(13).FontColor(Colors.White);
            c.Item().AlignCenter().Text(label).Bold().FontSize(7).FontColor(Colors.White);
            if (sub.Length > 0) c.Item().AlignCenter().Text(sub).FontSize(7).FontColor(Colors.White);
        });
}
