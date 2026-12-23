using LogAnalyzer.Dfir.Analysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Verification;
using LogAnalyzer.Core.Services;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace LogAnalyzer.Dfir.Windows.Audit;

/// <summary>"Raport de control al stației": summary, every check with its evidence, user activity, action timeline, gaps.</summary>
public static class ControlReportPdf
{
    private const string Ink = "#0f172a", Muted = "#64748b", Line = "#cbd5e1";

    /// <summary>Tests: receives the F2 pre-report line printed on page 1 (async-local).</summary>
    public static readonly AsyncLocal<Action<string>?> PrintedLines = new();

    /// <summary>Tests: receives the texts of the page-1 "Concluzie pe scurt" box and the section headings, in print order (async-local).</summary>
    public static readonly AsyncLocal<Action<string>?> TextObserver = new();

    /// <param name="header">WP18 S5: the "proces-verbal" header (unit, station, Hardware ID, period, inspector, role, registration number, marking, signatures).</param>
    /// <param name="result">WP18 S5: the five answers, printed on the first page before the checks, together with the evidence gaps.</param>
    public static void Write(ControlReport r, string path, string inspector, string notes = "", VerificationReport? verification = null, LogAnalyzer.Dfir.Case.ReportSeal? seal = null,
        ControlReportHeader? header = null, ControlResultScreen? result = null, IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult>? manual = null, string authorizingAct = "",
        LogAnalyzer.Dfir.Case.PreReportCheck? preCheck = null, IReadOnlyList<CorrectiveAction>? actions = null, ControlComparison? comparison = null, string versionNote = "")
    {
        QuestPDF.Settings.License = LicenseType.Community;
        var f = r.Facts;
        // F2: without a case (preCheck null) there is no evidence to re-verify and the line says so; SaveToCase passes the case re-check.
        var pre = preCheck ?? LogAnalyzer.Dfir.Case.PreReportCheck.ForCase(null);
        string W(string s) => pre.Unconfirm(s);
        string L(DateTimeOffset? t) => ReportClock.Stamp(t, "—");
        // every text printed through P is also given to TextObserver (tests read the page-1 box without parsing the PDF)
        TextBlockDescriptor P(ColumnDescriptor c, string text) { TextObserver.Value?.Invoke(text); return c.Item().Text(text); }

        // a section heading goes to the next page unless room for the first lines under it is left
        void Section(ColumnDescriptor col, string title, IEnumerable<(string Text, bool Head, string Color)> lines) =>
            col.Item().EnsureSpace(70).Column(block =>
            {
                block.Spacing(8);
                P(block, title).Bold().FontSize(11).FontColor(Ink);
                foreach (var (text, head, color) in lines)
                {
                    var t = P(block, W(text)).FontSize(head ? 8.5f : 7.5f).FontColor(color);
                    if (head) t.Bold();
                }
            });

        var reportTitle = header is null ? $"Raport de control — stația {f.Host}" : $"Raport de control pentru proces-verbal — stația {f.Host}";
        var generated = Document.Create(doc => { doc.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(26);
            page.DefaultTextStyle(x => x.FontSize(8.5f).FontFamily("Segoe UI").FontColor("#1e293b"));
            page.Header().Column(h =>
            {
                if (header is not null) h.Item().AlignCenter().Text(header.MarkingLine).Bold().FontSize(8).FontColor("#b91c1c");
                h.Item().AlignCenter().Text(OfficialLabel).Bold().FontSize(9).FontColor("#b91c1c");
                h.Item().Text(reportTitle).Bold().FontSize(14).FontColor(Ink);
                h.Item().Text($"Perioada controlată: {L(f.PeriodStartUtc)} – {L(f.PeriodEndUtc)}  · colectat {L(f.CollectedUtc)} · " +
                              $"Modulul: {LogAnalyzer.Core.Services.Edition.ModuleCatalog.DisplayName(f.Posture)} · nivelul stației: {LogAnalyzer.Dfir.Profile.StationLevelRules.Describe(f.StationLevel)} · drepturi de administrator: {(f.IsAdministrator ? "da" : "NU (rezultate incomplete)")}")
                    .FontSize(7.5f).FontColor(Muted);
                h.Item().Text($"Cine controlează: {inspector}").FontSize(7.5f).FontColor(Muted);
                h.Item().PaddingTop(4).LineHorizontal(1).LineColor(Ink);
            });

            page.Content().PaddingVertical(8).Column(col =>
            {
                col.Spacing(8);
                P(col, ReportClock.ZoneSentence(f.CollectedUtc)).FontSize(8).Bold();
                if (versionNote.Length > 0) P(col, versionNote).FontSize(8.5f).Bold();
                // a case with nothing acquired has nothing to re-check: three zeros would read as a result
                var preLine = pre.Applicable && pre.Total == 0 && !pre.BlocksConfirmed ? "Cazul nu conține probe achiziționate de reverificat." + pre.DocumentsNote + (pre.ChainBroken ? " Lanț de custodie sau audit RUPT." : "") : ReportClock.Localize(pre.Line);
                col.Item().Text(preLine).FontSize(8).Bold().FontColor(pre.BlocksConfirmed || pre.DocumentsNote.Length > 0 ? "#b91c1c" : pre.Applicable ? "#065f46" : "#78350f");
                PrintedLines.Value?.Invoke(preLine);
                // page 1: "Concluzie pe scurt", as in the investigation report (review 2026-10-12)
                var box = ControlConclusion.Build(r, manual ?? []);
                col.Item().Background("#f8fafc").Border(1.2f).BorderColor(Ink).Padding(8).Column(sc =>
                {
                    sc.Spacing(3);
                    P(sc, "Concluzie pe scurt").Bold().FontSize(12).FontColor(Ink);
                    P(sc, W(box.Verdict)).Bold().FontSize(9);
                    if (box.Serious.Count > 0)
                    {
                        P(sc, "Ce nu este conform (pe domenii)").Bold().FontSize(8.5f);
                        foreach (var s in box.Serious) P(sc, "• " + W(s)).FontSize(8);
                    }
                    if (box.Controller.Count > 0)
                    {
                        P(sc, "Întrebările pentru controlor").Bold().FontSize(8.5f);
                        foreach (var s in box.Controller) P(sc, "• " + W(s)).FontSize(8);
                    }
                    P(sc, "Ce înseamnă pentru dumneavoastră").Bold().FontSize(8.5f);
                    P(sc, box.Meaning).FontSize(8);
                    P(sc, "Pași următori").Bold().FontSize(8.5f);
                    for (int i = 0; i < box.NextSteps.Count; i++)
                        P(sc, "• " + W(box.NextSteps[i]) + (box.StepCodes.ElementAtOrDefault(i) is { Length: > 0 } code ? $" ({code})" : "")).FontSize(8);
                    if (box.MoreSteps.Length > 0) P(sc, box.MoreSteps).FontSize(8);
                    P(sc, "Măsuri, responsabili și termene").Bold().FontSize(8.5f);
                    foreach (var s in MeasuresSummary(actions, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(f.CollectedUtc, TimeZoneInfo.Local).DateTime), r.Checks, manual)) P(sc, "• " + W(s)).FontSize(8);
                    P(sc, "Ce nu s-a putut verifica").Bold().FontSize(8.5f);
                    foreach (var s in box.NotChecked) P(sc, "• " + W(s)).FontSize(8);
                });
                col.Item().Row(row =>
                {
                    Badge(row, "CONFORM", r.Count(ControlStatus.Conform), "#15803d");
                    Badge(row, "NECONFORM", r.Count(ControlStatus.Neconform), "#b91c1c");
                    Badge(row, "DE VERIFICAT", r.Count(ControlStatus.DeVerificat), "#b45309");
                    Badge(row, "NEDETERMINAT", r.Count(ControlStatus.Nedeterminat), "#475569");
                    if (r.Count(ControlStatus.NuSeAplica) > 0) Badge(row, "NU SE APLICĂ", r.Count(ControlStatus.NuSeAplica), "#94a3b8");
                });
                // the badges are the application's own checks: what the inspector answered is counted apart
                var controlDay = LogAnalyzer.Dfir.Flow.AccreditationDate.DayOf(f.CollectedUtc);
                bool expired = LogAnalyzer.Dfir.Flow.AccreditationDate.ExpiredIn(manual, controlDay) is not null;
                int said = LogAnalyzer.Dfir.Flow.ManualChecks.Deviations(manual ?? [], controlDay).Count - (expired ? 1 : 0);
                P(col, $"{RoText.CountFem(r.Checks.Count, "verificare automată", "verificări automate")}{(said == 0 ? "" : $"; {RoText.Count(said, "răspuns „NU” al controlorului", "răspunsuri „NU” ale controlorului")}")}{(expired ? "; acreditarea declarată de controlor a expirat" : "")}.").FontSize(8).FontColor(Muted);
                if (header is not null)
                    col.Item().EnsureSpace(140).Border(0.8f).BorderColor(Ink).Padding(6).Table(t =>
                    {
                        t.ColumnsDefinition(c => { c.ConstantColumn(170); c.RelativeColumn(); });
                        foreach (var (label, value) in header.Lines())
                        {
                            t.Cell().Padding(2).Text(label).Bold().FontSize(8);
                            t.Cell().Padding(2).Text(value).FontSize(8);
                        }
                    });
                if (result is not null)
                    col.Item().Border(0.8f).BorderColor(Line).Padding(6).Column(rc =>
                    {
                        rc.Item().Text(W(result.Headline)).Bold().FontSize(11).FontColor(Ink);
                        rc.Item().Text(W("Există o problemă? " + result.Problem)).FontSize(8.5f);
                        rc.Item().Text(W("Cât de grav? " + result.Seriousness)).FontSize(8.5f);
                        P(rc, W("Sunt probele de încredere? " + (pre.BlocksConfirmed ? "NU — " + preLine + " " : "") + ControlTrust.OnPaper(r))).FontSize(8.5f);
                        rc.Item().Text(W("Ce s-a găsit? " + result.Found)).FontSize(8.5f);
                        var left = result.WithMeasures(actions).NextSteps.Where(s => s != ControlResultScreen.SaveStep).ToList();
                        if (left.Count > 0) P(rc, "Ce urmează?").Bold().FontSize(8.5f);
                        foreach (var st in left) P(rc, W("• " + st)).FontSize(8);
                    });
                if (header is not null || result is not null)
                {
                    col.Item().Text("Surse lipsă sau incomplete și surse necitite (înaintea verificărilor, pentru că limitează ce se poate afirma)").Bold().FontSize(9.5f).FontColor("#b45309");
                    foreach (var (text, warn) in SourceLines(f)) col.Item().Text(text).FontSize(8).FontColor(warn ? "#b45309" : Muted);
                    foreach (var c in f.Coverage.Where(c => !c.Readable)) col.Item().Text($"Sursă necitită: {c.Channel} {c.Note}").FontSize(8).FontColor("#b45309");
                    foreach (var g in f.Gaps) col.Item().Text(GapLine(g.Artifact, g.Status, g.Reason, g.Impact)).FontSize(8).FontColor("#b45309");
                }
                if (notes.Length > 0) col.Item().Text("Observații: " + notes);
                // WP4: when the case holds a verification run of its investigation findings, one line (and the warning, if any) is shown here too.
                if (verification is not null)
                    col.Item().Border(0.8f).BorderColor(Line).Padding(5).Column(vc =>
                    {
                        vc.Item().Text(verification.Banner + " (constatările investigației din acest caz; verificare automată, nu externă)").FontSize(8).Bold().FontColor(Ink);
                        if (verification.Warning is { } warn)
                            vc.Item().PaddingTop(3).Background("#fef2f2").Border(1).BorderColor("#b91c1c").Padding(4).Text(warn).FontSize(8).Bold().FontColor("#7f1d1d");
                    });

                var firstOfAll = true;
                TextObserver.Value?.Invoke("1. Verificări");
                foreach (var area in r.Checks.GroupBy(c => c.Area))
                {
                    var first = true;
                    foreach (var c in area)
                    {
                        // the area's name travels with its first check, so it is never left alone at the foot of a page
                        var heading = first ? area.Key : null; first = false;
                        var section = firstOfAll; firstOfAll = false;
                        col.Item().EnsureSpace(section ? 120 : heading is null ? 70 : 90).Column(block =>
                        {
                        if (section) block.Item().PaddingBottom(6).Text("1. Verificări").Bold().FontSize(11).FontColor(Ink);
                        if (heading is not null) block.Item().PaddingBottom(4).Text(heading).Bold().FontSize(9.5f);
                        block.Item().Border(0.5f).BorderColor(Line).Padding(5).Column(cc =>
                        {
                            cc.Item().Row(rr =>
                            {
                                rr.ConstantItem(78).Text(StatusText(c.Status)).Bold().FontColor(StatusColor(c.Status));
                                rr.RelativeItem().Text($"{c.Id} · {c.Title}").Bold();
                            });
                            cc.Item().Text(W(c.Detail));
                            foreach (var e in c.Evidence.Take(25)) cc.Item().Text("– " + W(e)).FontSize(7).FontColor(Muted);
                            if (c.Evidence.Count > 25) cc.Item().Text($"… încă {LogAnalyzer.Dfir.Language.RoText.Count(c.Evidence.Count - 25, "intrare", "intrări")} (în fișierul JSON al raportului)").FontSize(7).FontColor(Muted);
                            // an older report may carry a recommendation on a CONFORM check: nothing is to be done there
                            if (c.Recommendation.Length > 0 && c.Status is not (ControlStatus.Conform or ControlStatus.NuSeAplica)) cc.Item().Text(W("Recomandare: " + c.Recommendation)).FontSize(7.5f).Italic();
                        });
                        });
                    }
                }

                // checks only the controller can do (physical, documents): every question is printed; unanswered ones as „Neverificat”
                var answers = (manual ?? []).ToDictionary(m => m.Id);
                col.Item().EnsureSpace(90).Column(mc =>
                {
                    mc.Spacing(8);
                    mc.Item().Text("1b. Verificări făcute de controlor (fizic și pe documente)").Bold().FontSize(11).FontColor(Ink);
                    mc.Item().Text(LogAnalyzer.Dfir.Flow.ManualChecks.Summary(answers.Values, controlDay)).FontSize(8.5f);
                    if (LogAnalyzer.Dfir.Flow.ManualChecks.NotApplicable(answers.Values).Count > 0) P(mc, NotApplicableNote).FontSize(7.5f).FontColor(Muted);
                });
                foreach (var q in LogAnalyzer.Dfir.Flow.ManualChecks.All)
                {
                    var a = answers.GetValueOrDefault(q.Id);
                    P(col, AnswerLine(q, a, controlDay)).FontSize(8).FontColor(LogAnalyzer.Dfir.Flow.ManualChecks.Counted(a, controlDay) == LogAnalyzer.Dfir.Flow.ManualAnswer.No ? "#b91c1c" : Ink);
                    var before = comparison is null ? "" : LogAnalyzer.Dfir.Flow.ManualChecks.Recall(ReportClock.Day(comparison.PreviousUtc), comparison.PreviousManual.FirstOrDefault(m => m.Id == q.Id));
                    if (before.Length > 0) P(col, before).FontSize(7.5f).FontColor("#b45309");
                }

                col.Item().EnsureSpace(70).Column(uc =>
                {
                uc.Spacing(8);
                uc.Item().Text("2. Activitatea utilizatorilor").Bold().FontSize(11).FontColor(Ink);
                if (r.Users.Count == 0) uc.Item().Text("Nu există date (jurnalul Security necitit sau fără autentificări în perioadă).").FontColor(Muted);
                else uc.Item().Table(t =>
                {
                    t.ColumnsDefinition(c => { c.RelativeColumn(2); c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(); c.RelativeColumn(1.6f); c.RelativeColumn(1.6f); });
                    t.Header(h =>
                    {
                        foreach (var head in new[] { "Utilizator", "Local", "RDP", "Eșuate", "Privilegiat", "Prima", "Ultima" })
                            h.Cell().Background("#e2e8f0").Padding(2).Text(head).Bold().FontSize(7.5f);
                    });
                    foreach (var u in r.Users)
                        foreach (var v in new[] { u.User, u.InteractiveLogons.ToString(), u.RemoteLogons.ToString(), u.FailedLogons.ToString(), u.PrivilegedSessions.ToString(), L(u.FirstLogonUtc), L(u.LastLogonUtc) })
                            t.Cell().BorderBottom(0.4f).BorderColor(Line).Padding(2).Text(v).FontSize(7.5f);
                });
                });

                col.Item().EnsureSpace(70).Column(chrono =>
                {
                chrono.Spacing(8);
                chrono.Item().Text($"3. Cronologia acțiunilor importante ({r.Actions.Count})").Bold().FontSize(11).FontColor(Ink);
                if (r.Actions.Count == 0) chrono.Item().Text("Nicio acțiune de trecut în cronologie din sursele citite.").FontColor(Muted);
                else chrono.Item().Table(t =>
                {
                    t.ColumnsDefinition(c => { c.ConstantColumn(70); c.RelativeColumn(1.3f); c.RelativeColumn(1.4f); c.RelativeColumn(3); });
                    t.Header(h =>
                    {
                        foreach (var head in new[] { "Ora stației", "Cine", "Ce", "Detalii / probă" })
                            h.Cell().Background("#e2e8f0").Padding(2).Text(head).Bold().FontSize(7.5f);
                    });
                    foreach (var a in r.Actions.Take(1500))
                    {
                        t.Cell().BorderBottom(0.3f).BorderColor(Line).Padding(2).Text(L(a.TimeUtc)).FontSize(7);
                        t.Cell().BorderBottom(0.3f).BorderColor(Line).Padding(2).Text(a.Who).FontSize(7);
                        t.Cell().BorderBottom(0.3f).BorderColor(Line).Padding(2).Text(a.Action).FontSize(7);
                        t.Cell().BorderBottom(0.3f).BorderColor(Line).Padding(2).Text($"{a.Detail}  [{a.Source}]").FontSize(7);
                    }
                });
                });

                // classified information: per file, accesses and exits (approved / unjustified / to verify), worst first
                Section(col, ClassifiedSectionTitle, ClassifiedSectionLines(r));

                // owner decision 2026-10-16: every device the real-time monitor saw in the period (check D05), with state, registration number and alerts
                Section(col, DeviceSectionTitle, DeviceSectionLines(r));

                // matrix HG 585 rows 38 and 39: the measures with their deadlines and the difference from the previous control belong to the "document de constatare"
                var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(f.CollectedUtc, TimeZoneInfo.Local).DateTime);
                TextObserver.Value?.Invoke(CorrectiveActions.SectionTitle);
                var firstBlock = true;
                foreach (var block in Blocks(CorrectiveActions.SectionLines(actions, today)))   // a non-conformity is not parted from its measure at a page end
                {
                    var titled = firstBlock; firstBlock = false;
                    col.Item().EnsureSpace(titled ? 90 : 60).Column(bc =>
                    {
                        bc.Spacing(1);
                        if (titled) bc.Item().PaddingBottom(6).Text(CorrectiveActions.SectionTitle).Bold().FontSize(11).FontColor(Ink);
                        foreach (var (text, head, color) in block)
                        {
                            var t = P(bc, W(text)).FontSize(head ? 8.5f : 7.5f).FontColor(color);
                            if (head) t.Bold();
                        }
                    });
                }
                Section(col, ControlComparison.SectionTitle, ControlComparison.SectionLines(comparison));

                // the heading keeps its first lines with it (EnsureSpace), so it is not left alone at the foot of a page
                col.Item().EnsureSpace(60).Column(cov =>
                {
                    cov.Spacing(8);
                    cov.Item().Text("4. Acoperirea jurnalelor și surse lipsă sau incomplete").Bold().FontSize(11).FontColor(Ink);
                    foreach (var c in f.Coverage)
                        cov.Item().Text(!c.Readable && (header is not null || result is not null)
                            ? $"{c.Channel}: necitit (motivul este scris înaintea verificărilor)." : CoverageLine(c)).FontSize(7.5f);
                });
                if ((header is not null || result is not null) && f.Gaps.Count > 0)   // listed in full before the checks
                    col.Item().Text($"Sursele lipsă sau incomplete ({f.Gaps.Count}) sunt enumerate înaintea verificărilor, la începutul raportului.").FontSize(7.5f).FontColor("#b45309");
                else foreach (var g in f.Gaps)
                    col.Item().Text(GapLine(g.Artifact, g.Status, g.Reason, g.Impact)).FontSize(7.5f).FontColor("#b45309");
                col.Item().PaddingTop(6).Text("„DE VERIFICAT” înseamnă că faptele sunt prezentate, dar numai organizația poate spune dacă au fost autorizate. " +
                                              "„NEDETERMINAT” înseamnă că verificarea nu s-a putut face, din motivul scris în dreptul ei; nu înseamnă că activitatea nu a avut loc.").FontSize(7).Italic().FontColor(Muted);

                // mandatory "Limitări" (legal research G7): what this report can and cannot prove, stated every time
                col.Item().EnsureSpace(60).Column(limits =>
                {
                    limits.Spacing(8);
                    limits.Item().PaddingTop(6).Text("5. Limitări").Bold().FontSize(11).FontColor(Ink);
                    foreach (var lim in Limitations(f))
                        limits.Item().Text("• " + lim).FontSize(7.5f);
                });
                // usability 2026-10-16: every technical word, result and check id printed in this report, explained in plain Romanian (only those that appear)
                var terms = TermCatalog.AppendixLines(Corpus(r, inspector, notes, header, result, manual, actions, comparison));
                if (terms.Count > 0)
                {
                    P(col, TermCatalog.AppendixTitle).Bold().FontSize(11).FontColor(Ink);
                    foreach (var line in terms) P(col, "• " + line).FontSize(7.5f);
                }
                // basis and declaration (legal research G1, G4)
                col.Item().PaddingTop(8).Text("Actul care autorizează controlul: " + (authorizingAct.Length > 0 ? authorizingAct : "nespecificat în scopul cazului")).FontSize(8)
                    .FontColor(authorizingAct.Length > 0 ? Ink : "#b45309");
                col.Item().Text($"Declar că am efectuat controlul stației {f.Host} folosind aplicația indicată în subsolul paginii, doar prin citire, fără a modifica stația, " +
                                "și că rezultatele de mai sus reproduc fidel ce a constatat aplicația și ce am verificat personal.").FontSize(8);
                if (header is not null)
                    col.Item().PaddingTop(28).Row(row =>
                    {
                        row.RelativeItem().Column(c => { c.Item().LineHorizontal(0.8f).LineColor(Ink); c.Item().PaddingTop(3).Text(header.SignatureLeft).FontSize(8); c.Item().Text("Nume, semnătura, data").FontSize(7).FontColor(Muted); });
                        row.ConstantItem(40);
                        row.RelativeItem().Column(c => { c.Item().LineHorizontal(0.8f).LineColor(Ink); c.Item().PaddingTop(3).Text(header.SignatureRight).FontSize(8); c.Item().Text("Nume, semnătura, data").FontSize(7).FontColor(Muted); });
                    });
                // owner decision 2026-10-16: anchor code for the next control and the security officer's signature (last section, so it is on the last page)
                P(col, "6. Ancorarea jurnalului aplicației și semnătura ofițerului de securitate").Bold().FontSize(11).FontColor(Ink);
                foreach (var line in OfficerSectionLines(r)) P(col, line).FontSize(8.5f);
            });

            ReportFooter.Compose(page.Footer(), "control", $"LogAnalyzer {DfirInfo.ApplicationVersion} · control {f.Host}", seal, header?.MarkingLine);
        });
        // the officer's signature place: an empty box on a last page of its own, and the empty signature field over it (owner decision, review round 3)
        SignatureBoxPage.Add(doc, header?.MarkingLine, SignHere); }).Named(reportTitle).GeneratePdf();
        File.WriteAllBytes(path, LogAnalyzer.Dfir.Reporting.SignatureField.Reserve(generated));
    }

    /// <summary>
    /// The texts this report prints (header, conclusion, results, checks, users, actions, classified files, coverage, limitations, the officer section and
    /// the signature page): what the „Ce înseamnă termenii” appendix is built from, so it lists only the terms that appear in this report.
    /// </summary>
    public static string Corpus(ControlReport r, string inspector = "", string notes = "", ControlReportHeader? header = null, ControlResultScreen? result = null,
        IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult>? manual = null, IReadOnlyList<CorrectiveAction>? actions = null, ControlComparison? comparison = null)
    {
        var f = r.Facts;
        var sb = new System.Text.StringBuilder();
        void A(string? s) { if (!string.IsNullOrEmpty(s)) sb.Append(s).Append('\n'); }
        A(OfficialLabel); A(SignHere); A(inspector); A(notes);
        A(StatusText(ControlStatus.Conform)); A(StatusText(ControlStatus.Neconform)); A(StatusText(ControlStatus.DeVerificat)); A(StatusText(ControlStatus.Nedeterminat));
        if (r.Count(ControlStatus.NuSeAplica) > 0) A(StatusText(ControlStatus.NuSeAplica));
        if (header is not null) { A(header.MarkingLine); A(header.SignatureLeft); A(header.SignatureRight); foreach (var (l, v) in header.Lines()) { A(l); A(v); } }
        var box = ControlConclusion.Build(r, manual ?? []);
        foreach (var s in box.Controller) A(s);
        A(box.Verdict); A(box.Meaning); foreach (var s in box.Serious.Concat(box.NextSteps).Concat(box.NotChecked)) A(s);
        if (result is not null) { A(result.Headline); A(result.Problem); A(result.Seriousness); A(ControlTrust.OnPaper(r)); A(result.Found); foreach (var s in result.WithMeasures(actions).NextSteps.Where(s => s != ControlResultScreen.SaveStep)) A(s); }
        foreach (var c in f.Coverage) { A(c.Channel); A(c.Note); }
        foreach (var g in f.Gaps) { A(g.Artifact); A(g.Reason); A(g.Impact); }
        foreach (var c in r.Checks)
        {
            A(StatusText(c.Status)); A(c.Id); A(c.Area); A(c.Title); A(c.Detail); A(c.Recommendation);
            foreach (var e in c.Evidence.Take(25)) A(e);
        }
        foreach (var q in LogAnalyzer.Dfir.Flow.ManualChecks.All) { A(q.Id); A(q.Question); }
        foreach (var m in manual ?? []) A(m.Note);
        if (r.Users.Count > 0) { A("RDP"); foreach (var u in r.Users) A(u.User); }
        foreach (var a in r.Actions.Take(1500)) { A(a.Action); A(a.Detail); A(a.Source); }
        foreach (var (text, _, _) in ClassifiedSectionLines(r)) A(text);
        foreach (var (text, _, _) in DeviceSectionLines(r)) A(text);
        foreach (var (text, _, _) in CorrectiveActions.SectionLines(actions, DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(f.CollectedUtc, TimeZoneInfo.Local).DateTime))) A(text);
        foreach (var (text, _, _) in ControlComparison.SectionLines(comparison)) A(text);
        foreach (var lim in Limitations(f)) A(lim);
        foreach (var line in OfficerSectionLines(r)) A(line);
        return sb.ToString();
    }

    /// <summary>Under the heading of section 1b, when the controller answered „Nu se aplică” anywhere: whose reason it is and how it is counted.</summary>
    public const string NotApplicableNote = "„NU SE APLICĂ”, la aceste întrebări, este răspunsul controlorului: întrebarea nu are obiect în această unitate, din motivul scris în dreptul ei. " +
        "Nu este o neconformitate și nu cere măsură, dar nici nu se numără la „în regulă”.";

    /// <summary>One question of section 1b with its answer and what the controller wrote; „Nu se aplică” with its reason and the person who said it; the accreditation with
    /// its date, judged on the day of the control.</summary>
    public static string AnswerLine(LogAnalyzer.Dfir.Flow.ManualCheck q, LogAnalyzer.Dfir.Flow.ManualCheckResult? a, DateOnly? controlDay = null)
    {
        var answer = LogAnalyzer.Dfir.Flow.ManualChecks.Counted(a);
        var line = $"{q.Id} · {q.Question} — {LogAnalyzer.Dfir.Flow.ManualChecks.AnswerText(answer)}";   // the answer he gave: an expired accreditation is said after his „Da”
        if (answer == LogAnalyzer.Dfir.Flow.ManualAnswer.NotApplicable)
            return line + $". Motivul: {a!.Note.Trim().TrimEnd('.')}. " + (string.IsNullOrWhiteSpace(a.By) ? "Nu este notat cine a răspuns." : $"A răspuns: {a.By.Trim()}.");
        if (LogAnalyzer.Dfir.Flow.AccreditationDate.Declared(a) is { } until)
            line += ". " + (controlDay is { } day ? LogAnalyzer.Dfir.Flow.AccreditationDate.Sentence(until, day) : $"Acreditarea a fost declarată valabilă până la {LogAnalyzer.Dfir.Flow.AccreditationDate.Text(until)}");
        return line + (a?.Note is { Length: > 0 } n ? $". Observație: {n}" : "");
    }

    /// <summary>Printed on every page: the report is official only with the security officer's qualified electronic signature (owner decision 2026-10-16).</summary>
    /// <summary>Page 1: what has to be done, by whom and by when, counted from the recorded measures; nothing is assumed for what is missing.</summary>
    public static IReadOnlyList<string> MeasuresSummary(IReadOnlyList<CorrectiveAction>? actions, DateOnly today,
        IReadOnlyList<ControlCheck>? checks = null, IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult>? manual = null)
    {
        if (actions is null) return ["Măsurile, responsabilii și termenele nu sunt stabilite în acest raport."];
        var open = actions.Where(a => a.State == CorrectiveState.Deschisa).ToList();
        // a „NU” of the controller without a measure is said, never covered by „toate cu măsură”
        var unmeasured = LogAnalyzer.Dfir.Flow.ManualChecks.Deviations(manual ?? [], today).Select(d => d.Check.Id).Where(id => !actions.Any(a => a.CheckId == id)).ToList();
        var missing = unmeasured.Count == 0 ? null : $"Pentru {(unmeasured.Count == 1 ? "abaterea constatată" : "abaterile constatate")} de controlor ({string.Join(", ", unmeasured)}) nu este stabilită nicio măsură în acest raport.";
        // closed by a person, not found remedied by the program: said on page 1, not only in section 3d
        var byOfficer = actions.Where(a => a.State == CorrectiveState.Inchisa && a.ClosedBy.Length > 0).ToList();
        var closed = byOfficer.Count == 0 ? null : (byOfficer.Count == 1 ? "Închisă de ofițer, nu de program: " : "Închise de ofițer, nu de program: ")
            + string.Join("; ", byOfficer.GroupBy(a => a.ClosedBy).Select(g => $"{string.Join(", ", g.Select(a => a.CheckId))}, de {g.Key}"))
            + $". {(byOfficer.Count == 1 ? "Motivul este" : "Motivele sunt")} în secțiunea „{CorrectiveActions.SectionTitle}”.";
        var none = missing ?? "Nicio neconformitate deschisă.";
        if (open.Count == 0) return closed is null ? [none] : [none, closed];
        int incomplete = CorrectiveActions.Missing(open).Count;
        var l = new List<string>
        {
            LogAnalyzer.Dfir.Language.RoText.CountFem(open.Count, "neconformitate deschisă", "neconformități deschise")
            + (incomplete == 0 ? (open.Count == 1 ? ", cu măsură, responsabil și termen." : ", toate cu măsură, responsabil și termen.") : $"; fără măsură, responsabil sau termen complet: {incomplete}."),
        };
        if (missing is not null) l.Add(missing);
        // the number of open non-conformities and the number of NECONFORM checks are explained when they differ
        if (checks is not null)
        {
            var bad = checks.Where(c => c.Status == ControlStatus.Neconform).Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
            if (open.Count != bad.Count)
            {
                var questions = open.Where(a => LogAnalyzer.Dfir.Flow.ManualChecks.All.Any(q => q.Id == a.CheckId) && !bad.Contains(a.CheckId)).Select(a => a.CheckId).ToList();
                var carried = open.Select(a => a.CheckId).Where(id => !bad.Contains(id) && !questions.Contains(id)).ToList();
                var parts = new List<string>();
                if (carried.Count > 0) parts.Add($"rămase deschise de la un control anterior, deși verificarea nu este NECONFORMĂ acum: {string.Join(", ", carried)}");
                if (questions.Count > 0) parts.Add($"din răspunsurile controlorului: {string.Join(", ", questions)}");
                if (parts.Count > 0) l.Add($"Verificări NECONFORME acum: {bad.Count}. Neconformitățile deschise le includ și pe cele {string.Join("; și pe cele ", parts)}.");
            }
        }
        var who = open.Where(a => !string.IsNullOrWhiteSpace(a.Responsible)).GroupBy(a => a.Responsible.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.CurrentCulture).ToList();
        if (who.Count > 0)
            l.Add("Responsabili: " + string.Join("; ", who.Take(4).Select(g => $"{g.Key} ({g.Count()})")) + (who.Count > 4 ? $"; alții: {who.Count - 4}" : "") + ".");
        var dates = open.Select(a => CorrectiveActions.TryDeadline(a.Deadline, out var d) ? d : (DateOnly?)null).OfType<DateOnly>().OrderBy(d => d).ToList();
        if (dates.Count > 0)
        {
            int late = open.Count(a => CorrectiveActions.IsOverdue(a, today));
            l.Add($"Cel mai apropiat termen: {dates[0]:dd.MM.yyyy}; cel mai îndepărtat: {dates[^1]:dd.MM.yyyy}" + (late > 0 ? $"; cu termen depășit: {late}" : "") + ".");
        }
        if (closed is not null) l.Add(closed);
        l.Add($"Lista completă: secțiunea „{CorrectiveActions.SectionTitle}”.");
        return l;
    }

    /// <summary>One source of section 4: how much was read, how far back the log goes, and what limits it.</summary>
    public static string CoverageLine(ChannelCoverage c)
    {
        var read = !c.Readable ? "necitit"
            : (c.Records == 0 ? "niciun eveniment dintre cele căutate" : $"{LogAnalyzer.Dfir.Language.RoText.Count(c.Records, "eveniment citit", "evenimente citite")}")
              + (c.OldestUtc is { } o ? $"; cel mai vechi eveniment din jurnal: {ReportClock.Stamp(o)}" : "");
        var note = ReportClock.Localize(c.Note);
        return $"{c.Channel}: {read}{(note.Length > 0 ? "; " + note.TrimEnd('.', ' ') : "")}.";
    }

    /// <summary>What limits the sources, before the checks; the reassuring sentence only when nothing at all limits them.</summary>
    public static IReadOnlyList<(string Text, bool Warn)> SourceLines(StationFacts f)
    {
        var limits = ControlTrust.LogCoverage(f).ToList();
        if (ControlTrust.Clears(f) is { } clears) limits.Add(clears);
        bool allRead = f.Coverage.Count > 0 && f.Coverage.All(c => c.Readable);
        var l = limits.Select(x => (char.ToUpper(x[0]) + x[1..] + ".", true)).ToList();
        if (f.Coverage.Count == 0) l.Add(("Nu s-a citit nicio sursă.", true));
        else if (limits.Count == 0 && allRead && f.Gaps.Count == 0) l.Add(("Niciun gol raportat; toate sursele au fost citite.", false));
        return l;
    }

    private static IEnumerable<List<(string Text, bool Head, string Color)>> Blocks(IEnumerable<(string Text, bool Head, string Color)> lines)
    {
        var block = new List<(string Text, bool Head, string Color)>();
        foreach (var line in lines)
        {
            // a closed measure is not glued to the open one above it
            if ((line.Head || line.Text.Contains("— ÎNCHISĂ", StringComparison.Ordinal)) && block.Count > 0) { yield return block; block = []; }
            block.Add(line);
        }
        if (block.Count > 0) yield return block;
    }

    /// <summary>The line under "Semnătura ofițerului de securitate" on the signature page.</summary>
    public const string SignHere = "Se semnează doar în acest câmp, cu certificatul calificat de pe card: în LogAnalyzer („Semnează ca ofițer de securitate”) sau în Adobe, alegând câmpul existent „Semnatura ofiterului de securitate”.";

    public const string OfficialLabel = "Fără semnătura electronică calificată a ofițerului de securitate acesta NU este raport oficial";

    /// <summary>The lines of section 6: the anchor code to copy on the proces-verbal, how the report becomes official, and the registered officers' fingerprints.</summary>
    public static IReadOnlyList<string> OfficerSectionLines(ControlReport r)
    {
        var l = new List<string>();
        l.Add(r.Anchor is { } a
            ? a.Line + ". Treceți codul pe procesul-verbal; la controlul următor se introduce în aplicație ca să se verifice că jurnalul aplicației nu a fost rescris (verificarea A11)."
            : "Cod de ancorare: indisponibil (jurnalul aplicației nu a putut fi citit).");
        // the install date is recorded with the anchor and compared at the next control (A16): it goes on the paper next to the code
        // the values STORED in the anchored state entry (read back from the log), never a fresh computation
        l.Add(r.AnchoredState is { } st
            ? "Data instalării aplicației (din starea ancorată): " + (st.Utc is { } inst ? ReportClock.Seconds(inst) : "necunoscută") +
              (st.Basis.Length > 0 ? $" ({ReportClock.Localize(st.Basis)})" : "") +
              (st.Chain is { } c ? $"; identitatea jurnalului: prima înregistrare {c.FirstKind} la {Written(c.FirstWhenUtc)}, amprenta {(c.FirstHash.Length > 16 ? c.FirstHash[..16] : c.FirstHash)}" : "") +
              ". Treceți-le pe procesul-verbal lângă cod."
            : "Data instalării aplicației: indisponibilă (starea ancorată nu a fost scrisă).");
        // review of PR #295: the register in force goes on the paper, so the officer compares it across stations
        if (r.Facts.SignedMedia is { } sm)
            l.Add((sm.Usable
                    ? $"Registrul de medii semnat în vigoare: versiunea {sm.Doc!.Version}, SHA-256 {sm.Sha256} (emis de „{sm.Doc.StationId}” la {sm.Doc.IssuedUtc})"
                    : "Registrul de medii semnat: niciunul în vigoare (" + sm.Problem + ")") +
                  ". Treceți versiunea și amprenta pe procesul-verbal; o stație care nu are ultima versiune se vede doar comparând procesele-verbale ale stațiilor.");
        l.Add(OfficialLabel + ". Ofițerul de securitate semnează fișierul cu certificatul calificat de pe cardul său („Semnează ca ofițer de securitate” în aplicație, sau în Adobe); semnătura se verifică cu „Verifică raport semnat”, comparând amprenta certificatului cu cea de pe procesul-verbal.");
        if (UnreadControlInputs.Reason(r.Facts, UnreadControlInputs.Officers) is { } officersUnread) l.Add(UnreadControlInputs.Sentence(UnreadControlInputs.Officers, officersUnread));
        else if (r.RegisteredOfficers.Count == 0) l.Add("Ofițeri de securitate declarați pe stație: niciunul.");
        foreach (var o in r.RegisteredOfficers)
            l.Add($"Ofițer de securitate declarat pe stație (neconfirmat): {o.Name}, amprenta certificatului {o.Fingerprint} ({o.Basis}). Se confirmă doar prin amprenta de pe procesul-verbal semnat.");
        return l;
    }

    /// <summary>A stored round-trip time as a person writes it on paper: the station's clock, to the second.</summary>
    private static string Written(string stored) =>
        DateTimeOffset.TryParse(stored, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var t) ? ReportClock.Seconds(t) : stored;

    /// <summary>The state of a missing or incomplete source, in words.</summary>
    private static string GapState(LogAnalyzer.Dfir.Model.EvidenceStatus s) => s switch
    {
        LogAnalyzer.Dfir.Model.EvidenceStatus.Failed => "citirea a eșuat",
        LogAnalyzer.Dfir.Model.EvidenceStatus.NotAvailable => "indisponibilă",
        LogAnalyzer.Dfir.Model.EvidenceStatus.Partial => "citită parțial",
        LogAnalyzer.Dfir.Model.EvidenceStatus.Empty => "fără date",
        LogAnalyzer.Dfir.Model.EvidenceStatus.SkippedByDesign => "necitită intenționat",
        _ => "citită",
    };

    private static string GapLine(string artifact, LogAnalyzer.Dfir.Model.EvidenceStatus status, string reason, string impact) =>
        $"Gol: {artifact} — {GapState(status)}: {reason.TrimEnd('.', ' ')}. Impact: {impact}";

    /// <summary>The classified section for the JSON report (the origins are runtime objects and are left out).</summary>
    private static object? ClassifiedJson(ControlReport r) => r.Classified is not { } c ? null : new
    {
        c.Unjustified, c.ToVerify, c.Approved, c.Deleted, c.AuditRecords, c.Notes,
        SecurityChanges = c.SecurityChanges.Select(s => new { s.TimeUtc, s.Who, s.Process, s.Object, s.AuditRules, s.Evidence }),
        Files = c.Ordered.Select(f => new
        {
            f.Path, f.StatusText,
            Exits = f.Exits.Select(x => new { Channel = x.ChannelText, Verdict = x.VerdictText, x.TimeUtc, x.Who, x.Target, x.Detail, x.Chain, x.RegisterEntry, x.Weak }),
            Accesses = f.Accesses.Select(a => new { a.TimeUtc, a.Who, a.Process, a.Access, a.Weak, a.Evidence }),
        }),
    };

    /// <summary>The user-activity part for the JSON report: the summary and the rows that are in classified folders or on removable volumes (null = not evaluated by this control).</summary>
    private static object? UserActivityJson(ControlReport r) => r.UserActivity is not { } u ? null : new
    {
        u.Summary,
        Rows = u.Items.Where(i => i.IsRelevant).Select(i => new { i.Source, i.Path, i.TimeUtc, i.TimeMeaning, i.Who, i.Relevance, i.RContent }),
    };

    public const string ClassifiedSectionTitle = "3b. Informații clasificate — acces și ieșiri";

    public const string DeviceSectionTitle = "3c. Dispozitive văzute de monitorul în timp real (verificarea D05)";

    /// <summary>
    /// The lines of the device section: a summary, the alerts raised in the period, every device seen (those that break the rule first, in red) with class,
    /// state (connected, disconnected, not working, disabled) and the registration number or „fără număr de înregistrare”. Pure, so the tests read it without
    /// parsing the PDF.
    /// </summary>
    public static List<(string Text, bool Head, string Color)> DeviceSectionLines(ControlReport r, int maxDevices = 1000)
    {
        const string Red = "#b91c1c", Amber = "#b45309";
        var l = new List<(string, bool, string)>();
        var f = r.Facts;
        if (f.DeviceMonitorProblem.Length > 0) l.Add((f.DeviceMonitorProblem, false, Amber));
        if (f.DeviceMonitor is not { } journal)
        {
            l.Add(("Jurnalul monitorului de dispozitive lipsește: monitorul nu a rulat pe această stație, deci dispozitivele nu pot fi listate (vezi istoricul Windows, D01).", false, Amber));
            return l;
        }
        bool isolated = f.Posture != LogAnalyzer.Core.Services.Edition.StationPosture.Internet;
        var from = f.PeriodStartUtc;
        var to = f.PeriodEndUtc == default ? DateTimeOffset.MaxValue : f.PeriodEndUtc;
        var s = LogAnalyzer.Dfir.Devices.DeviceMonitorReport.Build(journal, from, to, isolated);
        var alerts = LogAnalyzer.Dfir.Devices.DeviceAlertComparison.Of(journal, s, f.DeviceAudit, from, to);
        l.Add(($"Medii de stocare și dispozitive conectate extern, văzute în perioadă: {s.Devices.Count} ({(s.Devices.Count(d => d.Present) == 1 ? "1 conectat acum" : $"{s.Devices.Count(d => d.Present)} conectate acum")}) · încalcă regula: {s.Offending.Count} · alerte: {s.Alerts.Count} ({(s.Critical == 1 ? "1 critică" : $"{s.Critical} critice")}){alerts.CountNote}. " +
               "Se listează doar mediile de stocare și dispozitivele conectate extern (aceeași listă ca în pagina monitorului și în verificarea D05); componentele interne nu se numără. " +
               "Monitorul vede doar cât timp aplicația este pornită; orele sunt cele la care a observat schimbarea.", false, Ink));
        if (f.DeviceJournalUntrusted.Length > 0) l.Add((f.DeviceJournalUntrusted, false, Amber));
        if (f.DeviceAudit is { ChainValid: true } audit && f.PeriodEndUtc != default)
        {
            var cov = LogAnalyzer.Dfir.Devices.DeviceMonitorCoverage.Analyze(audit.Runs, audit.Gaps, from, to);
            l.Add((!cov.AnyCoverage ? "Acoperire: nicio rulare sigilată a monitorului nu acoperă perioada."
                : cov.Gaps.Count == 0 ? "Acoperire: monitorul a rulat pe toată perioada (din înregistrările sigilate)."
                : "Acoperire incompletă: " + string.Join("; ", cov.Gaps.Take(8).Select(g => $"{ReportClock.Stamp(g.FromUtc)} – {ReportClock.Stamp(g.ToUtc)}")) + ".", false, cov.Complete ? Ink : Amber));
        }
        foreach (var x in journal.Radios.Where(x => x.BlindNow || x.LastBlindUtc >= from && x.FirstBlindUtc <= to)) l.Add((x.Text, false, Amber));
        if (f.DeviceAudit is { ChainValid: true } reclassAudit)
            foreach (var line in LogAnalyzer.Dfir.Devices.DeviceMonitorAuditCheck.Reclassifications(journal, reclassAudit)) l.Add((line, false, Muted));
        l.Add(("Alertele date în perioadă", true, Ink));
        l.AddRange(DeviceAlertLines(alerts, f.DeviceAudit is null, maxDevices));
        l.Add(("Dispozitivele (stare, tip, nume, producător/model, VID/PID, serie, capacitate/literă, utilizator la conectare, prima apariție, ultima conectare/deconectare, nr. de înregistrare, registru)", true, Ink));
        var offending = new HashSet<LogAnalyzer.Dfir.Devices.DeviceJournalEntry>(s.Offending);
        if (s.Devices.Count == 0) l.Add(("Niciun dispozitiv de acest fel văzut de monitor în perioadă.", false, Muted));
        foreach (var d in s.Offending.Concat(s.Devices.Where(d => !offending.Contains(d))).Take(maxDevices))
            l.Add(((offending.Contains(d) ? "ÎNCALCĂ REGULA: " : "") + LogAnalyzer.Dfir.Devices.DeviceMonitorReport.Line(d, f.DeviceAudit, journal.PendingSeals), false, offending.Contains(d) ? Red : Ink));
        if (s.Devices.Count > maxDevices) l.Add(($"… încă {LogAnalyzer.Dfir.Language.RoText.Count(s.Devices.Count - maxDevices, "dispozitiv", "dispozitive")} (în jurnalul monitorului).", false, Muted));
        return l.Select(x => (ReportClock.Localize(x.Item1), x.Item2, x.Item3)).ToList();
    }

    /// <summary>
    /// The alerts of the device section. With a usable sealed audit: the alerts it confirms, its critical alerts the journal has lost, the critical alerts only the
    /// journal holds (marked), and the number of informational ones only the journal holds (their text is whatever was written into that file, so it is not printed).
    /// Without it: the journal's alerts, said to be unconfirmed.
    /// </summary>
    private static List<(string Text, bool Head, string Color)> DeviceAlertLines(LogAnalyzer.Dfir.Devices.DeviceAlertComparison alerts, bool auditMissing, int max)
    {
        const string Red = "#b91c1c", Amber = "#b45309";
        var l = new List<(string, bool, string)>();
        static string ColorOf(LogAnalyzer.Dfir.Devices.DeviceAlertRecord a) => a.Severity == LogAnalyzer.Dfir.Devices.DeviceAlertSeverity.Critical ? Red : Muted;
        if (!alerts.AuditUsable)
        {
            l.Add(((auditMissing ? "Jurnalul sigilat de audit nu a putut fi citit" : "Jurnalul sigilat de audit nu se verifică (lanț rupt sau sigiliu nevalid)") +
                   ": ce urmează vine numai din jurnalul monitorului, un fișier nesigilat, și nu este confirmat.", false, Amber));
            if (alerts.Unconfirmed.Count == 0) l.Add(("Nicio alertă în jurnalul monitorului pentru perioadă.", false, Muted));
            foreach (var a in alerts.Unconfirmed.Take(max)) l.Add((LogAnalyzer.Dfir.Devices.DeviceMonitorReport.AlertLine(a), false, ColorOf(a)));
            if (alerts.Unconfirmed.Count > max) l.Add(($"… încă {LogAnalyzer.Dfir.Language.RoText.Count(alerts.Unconfirmed.Count - max, "alertă", "alerte")} (în jurnalul monitorului).", false, Muted));
            return l;
        }
        foreach (var a in alerts.Confirmed) l.Add((LogAnalyzer.Dfir.Devices.DeviceMonitorReport.AlertLine(a), false, ColorOf(a)));
        foreach (var a in alerts.MissingCritical)
            l.Add(($"ALERTĂ CRITICĂ {LogAnalyzer.Dfir.Devices.DeviceMonitorReport.UtcText(a.TimeUtc)}: {a.Device} — {a.Text} (din jurnalul sigilat; în jurnalul monitorului nu apare la această oră)", false, Red));
        foreach (var a in alerts.UnconfirmedCritical.Take(max))
            l.Add((LogAnalyzer.Dfir.Devices.DeviceMonitorReport.AlertLine(a) + " — NECONFIRMATĂ: apare numai în jurnalul monitorului; jurnalul sigilat nu o are la această oră", false, Amber));
        if (alerts.UnconfirmedCritical.Count > max) l.Add(($"… încă {LogAnalyzer.Dfir.Language.RoText.Count(alerts.UnconfirmedCritical.Count - max, "alertă critică neconfirmată", "alerte critice neconfirmate")} (în jurnalul monitorului).", false, Amber));
        if (alerts.MissingInfo > 0)
            l.Add(($"Alerte informative aflate numai în jurnalul sigilat: {alerts.MissingInfo}. În jurnalul monitorului (care păstrează cel mult {LogAnalyzer.Dfir.Devices.DeviceJournal.MaxInfoAlerts} de alerte informative) rândurile lor lipsesc sau au altă oră.", false, Muted));
        if (alerts.UnconfirmedInfoText.Length > 0) l.Add((alerts.UnconfirmedInfoText, false, Amber));
        if (l.Count == 0) l.Add(("Nicio alertă în perioadă.", false, Muted));
        return l;
    }

    /// <summary>
    /// The lines of the classified-information section: per file (unjustified exits first), the exits with their verdict and register entry, then the
    /// accesses; without classified folders, why nothing can be said. Pure, so the tests read it without parsing the PDF.
    /// </summary>
    public static List<(string Text, bool Head, string Color)> ClassifiedSectionLines(ControlReport r, int maxAccessesPerFile = 25)
    {
        var l = new List<(string, bool, string)>();
        if (r.Classified is not { } c)
        {
            l.Add(((UnreadControlInputs.Reason(r.Facts, UnreadControlInputs.Profile) is { } unread
                    ? UnreadControlInputs.Sentence(UnreadControlInputs.Profile, unread)[..^1] + ": nu se știe ce foldere sunt clasificate, deci"
                    : ControlEvaluator.WhyNotFollowed(r.Facts) + ":") +
                   " accesul la documentele clasificate și ieșirile lor nu au putut fi urmărite.", false, "#b45309"));
            AddUserActivity(r, l);
            return l;
        }
        l.Add(($"Ieșiri nejustificate: {c.Unjustified} · de verificat: {c.ToVerify} · aprobate (în registrul transferurilor): {c.Approved} · fișiere șterse: {c.Deleted} · " +
               $"schimbări de permisiuni sau de reguli de audit: {c.SecurityChanges.Count} · înregistrări de audit citite: {c.AuditRecords}.", false, Ink));
        foreach (var n in c.Notes) l.Add((n, false, "#b45309"));
        foreach (var s in c.SecurityChanges)
            l.Add(($"{(s.AuditRules ? "REGULI DE AUDIT SCHIMBATE" : "PERMISIUNI SCHIMBATE")}: {s.Object} — {s.Who}, {s.Process}, {(s.TimeUtc is { } t ? ReportClock.Seconds(t) : "ora necunoscută")} [{s.Evidence}]", false, s.AuditRules ? "#b91c1c" : "#b45309"));
        if (c.Files.Count == 0) l.Add(("Niciun acces și nicio ieșire a unui fișier clasificat în sursele citite.", false, Muted));
        if (c.SelfActivity.Count > 0)
        {
            l.Add(($"Înregistrări lăsate de aplicație la calculul amprentelor ({ClassifiedAccess.SelfLabel}): {c.SelfActivity.Count}; nu sunt accese ale cuiva.", false, Muted));
            foreach (var a in c.SelfActivity.Take(10)) l.Add(($"  {(a.TimeUtc is { } t ? ReportClock.Seconds(t) : "ora necunoscută")} · {a.Who} · {a.Access} [{a.Evidence}]", false, Muted));
        }
        foreach (var f in c.Ordered)
        {
            l.Add(($"{f.StatusText} · {f.Path}", true, f.Rank == 0 ? "#b91c1c" : f.Rank == 1 ? "#b45309" : Ink));
            foreach (var x in f.Exits.OrderBy(x => x.Verdict))
            {
                l.Add(($"  Ieșire {x.VerdictText}: {x.ChannelText} → {x.Target}, {(x.TimeUtc is { } t ? ReportClock.Seconds(t) : "ora necunoscută")}, {x.Who}. {x.Detail}" + (x.Weak ? " (dovadă mai slabă)" : ""),
                       false, x.Verdict == ExitVerdict.Unjustified ? "#b91c1c" : x.Verdict == ExitVerdict.ToVerify ? "#b45309" : Ink));
                foreach (var step in x.Chain) l.Add(("      – " + step, false, Muted));
            }
            foreach (var a in f.Accesses.OrderBy(a => a.TimeUtc).Take(maxAccessesPerFile))
                l.Add(($"  Acces {(a.TimeUtc is { } t ? ReportClock.Seconds(t) : "ora necunoscută")} · {a.Who} · {a.Process} · {a.Access}{(a.Weak ? " (dovadă mai slabă)" : "")} [{a.Evidence}]", false, Muted));
            if (f.Accesses.Count > maxAccessesPerFile) l.Add(($"  … încă {LogAnalyzer.Dfir.Language.RoText.Count(f.Accesses.Count - maxAccessesPerFile, "acces", "accese")} (în fișierul JSON al raportului)", false, Muted));
        }
        AddUserActivity(r, l);
        return l;
    }

    /// <summary>E7: the user-activity rows of section 3b (counts, strongest traces with the meaning of their time, limits), or the statement that this control did not evaluate them.</summary>
    private static void AddUserActivity(ControlReport r, List<(string Text, bool Head, string Color)> l)
    {
        foreach (var (text, head) in LogAnalyzer.Dfir.Analysis.UserActivityAnalysis.ReportLines(r.UserActivity))
            l.Add((text, head, head ? Ink : Muted));
    }

    /// <summary>The limits of a control report, always printed (legal research G7, docs/dfir/RESEARCH_2026-10-11_PROBE_VALOARE_JURIDICA.md).</summary>
    public static IReadOnlyList<string> Limitations(StationFacts f)
    {
        var l = new List<string>
        {
            "Controlul a citit stația; nu a modificat nimic pe ea. Concluziile se sprijină doar pe sursele enumerate la punctul 4.",
            "Lipsa unei urme nu dovedește că un fapt nu a avut loc: jurnalele au o capacitate limitată, se suprascriu și pot fi șterse.",
            "Windows păstrează pentru fiecare dispozitiv doar ultima conectare; istoricul complet depinde de jurnale.",
            "Faptele „DE VERIFICAT” trebuie confirmate cu documentele organizației (aprobări, registre); aplicația nu le poate califica singură.",
            "Orele sunt cele ale stației (fusul orar este trecut la începutul raportului și în subsolul fiecărei pagini).",
        };
        if (!f.IsAdministrator) l.Insert(0, "Controlul a rulat FĂRĂ drepturi de administrator: jurnalul Security, politica de audit și o parte din setări nu au putut fi citite.");
        if (f.Gaps.Count > 0) l.Add($"{(f.Gaps.Count == 1 ? "Există o sursă lipsă sau incompletă" : "Există " + LogAnalyzer.Dfir.Language.RoText.Count(f.Gaps.Count, "sursă lipsă sau incompletă", "surse lipsă sau incomplete"))} (punctul 4); verificările care depind de {(f.Gaps.Count == 1 ? "ea" : "ele")} pot fi NEDETERMINATE sau incomplete.");
        return l;
    }

    /// <summary>The first files of a control carry no number; the next ones „_2”, „_3”.</summary>
    private static string Suffix(int version) => version <= 1 ? "" : "_" + version.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The line a later version of the report prints: which one it is, and which files it leaves unchanged.</summary>
    public static string VersionNote(int version, IReadOnlyList<string> earlier) => version <= 1 ? ""
        : $"Versiunea {version} a raportului acestui control: este cea mai nouă la data generării și înlocuiește {string.Join(", ", earlier)}, " +
          $"{(earlier.Count == 1 ? "care rămâne neschimbat" : "care rămân neschimbate")} în caz.";

    /// <summary>
    /// Saves the report (JSON) and its PDF in the case, registered as evidence with SHA-256. A registered file is never rewritten: saving the same control
    /// again writes new files with the next number („…_2.pdf”, „control_report_2.json”, „report_manifest_2.json”).
    /// </summary>
    public static (string Json, string Pdf) SaveToCase(ControlReport r, CaseWorkspace ws, string inspector, string notes = "", ControlReportHeader? header = null, ControlResultScreen? result = null,
        IReadOnlyList<LogAnalyzer.Dfir.Flow.ManualCheckResult>? manual = null, IReadOnlyList<CorrectiveAction>? actions = null, ControlComparison? comparison = null)
    {
        var dir = Path.Combine(ws.Root, "Control", $"CONTROL_{r.Facts.CollectedUtc:yyyyMMdd_HHmmss}");
        Directory.CreateDirectory(dir);
        var pdfName = $"Raport_control_{r.Facts.Host}_{r.Facts.CollectedUtc:yyyyMMdd}";
        int version = 1;
        string suffix = "";
        while (File.Exists(Path.Combine(dir, $"control_report{suffix}.json")) || File.Exists(Path.Combine(dir, $"{pdfName}{suffix}.pdf")) || File.Exists(Path.Combine(dir, $"report_manifest{suffix}.json")))
            suffix = Suffix(++version);
        var earlier = Enumerable.Range(1, version - 1).Select(n => pdfName + Suffix(n) + ".pdf").Where(n => File.Exists(Path.Combine(dir, n))).ToList();
        var json = Path.Combine(dir, $"control_report{suffix}.json");
        // every file is written under a temporary name and renamed when whole, the JSON last: a save that fails halfway leaves no truncated report behind
        var pdf = Path.Combine(dir, $"{pdfName}{suffix}.pdf");
        var (jsonTemp, pdfTemp) = (Path.Combine(dir, $"~control_report{suffix}.json.tmp"), Path.Combine(dir, $"~{pdfName}{suffix}.pdf.tmp"));
        var content = JsonSerializer.Serialize(new { r.Facts, r.Checks, r.Users, r.Actions, Classified = ClassifiedJson(r), UserActivity = UserActivityJson(r), ManualChecks = manual ?? [], CorrectiveActions = actions, Comparison = comparison },
            new JsonSerializerOptions { WriteIndented = true, Converters = { new JsonStringEnumConverter() } });
        var pre = LogAnalyzer.Dfir.Case.PreReportCheck.ForCase(ws);   // F2: re-verify the case evidence first; its audit entry is inside the printed chain heads
        try
        {
            Write(r, pdfTemp, inspector, notes, Investigation.InvestigationReportPdf.ReadVerification(ws.Root), LogAnalyzer.Dfir.Case.ReportSeal.For(ws), header, result, manual, ws.Info.Scope.AuthorizingAct, pre, actions, comparison, VersionNote(version, earlier));
            File.WriteAllText(jsonTemp, content);
            // until the version is registered and has its manifest it carries this note; ControlArchive leaves such a version out (R12B M4)
            File.WriteAllText(Path.Combine(dir, PendingName(suffix)), "Acest raport nu a fost înregistrat complet în caz; nu îl folosiți.");
            File.Move(pdfTemp, pdf);
            try { File.Move(jsonTemp, json); }
            catch { File.Delete(pdf); File.Delete(Path.Combine(dir, PendingName(suffix))); throw; }
        }
        finally
        {
            foreach (var temp in new[] { pdfTemp, jsonTemp })
                try { File.Delete(temp); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }   // never hides the failure of the save itself
        }
        try
        {
        ws.RegisterStored(json, "live:" + r.Facts.Host, "control", "control_report", TemporalType.CurrentSnapshot, "StationFactCollector", DfirInfo.ApplicationVersion);
        ws.RegisterStored(pdf, "live:" + r.Facts.Host, "control", "control_report_pdf", TemporalType.Derived, "ControlReportPdf", DfirInfo.ApplicationVersion);
        // WP3b: the report files are also outputs in the custody chain, listed with the chain heads in a manifest next to them.
        var relJson = Path.GetRelativePath(ws.Root, json); var relPdf = Path.GetRelativePath(ws.Root, pdf);
        ws.RecordOutput(relJson, "ControlReportPdf", DfirInfo.ApplicationVersion);
        ws.RecordOutput(relPdf, "ControlReportPdf", DfirInfo.ApplicationVersion);
        ws.WriteManifest(Path.Combine(Path.GetDirectoryName(relJson)!, $"report_manifest{suffix}.json"), [relJson, relPdf], "ControlReportPdf", DfirInfo.ApplicationVersion);
        ws.Audit("control.report", $"{r.Facts.Host} {r.Checks.Count} checks, NECONFORM {r.Count(ControlStatus.Neconform)}, {pdf}");
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { throw new ControlReportNotRegisteredException(pdf, ex); }
        File.Delete(Path.Combine(dir, PendingName(suffix)));
        return (json, pdf);
    }

    internal static string PendingName(string suffix) => $"neinregistrat{suffix}.txt";

    public static string StatusText(ControlStatus s) => s switch
    {
        ControlStatus.Conform => "CONFORM", ControlStatus.Neconform => "NECONFORM", ControlStatus.DeVerificat => "DE VERIFICAT", ControlStatus.NuSeAplica => "NU SE APLICĂ", _ => "NEDETERMINAT",
    };

    private static string StatusColor(ControlStatus s) => s switch
    {
        ControlStatus.Conform => "#15803d", ControlStatus.Neconform => "#b91c1c", ControlStatus.DeVerificat => "#b45309", ControlStatus.NuSeAplica => "#94a3b8", _ => "#475569",
    };

    private static void Badge(RowDescriptor row, string label, int n, string color) =>
        row.RelativeItem().Padding(2).Background(color).Padding(6).Column(c =>
        {
            c.Item().AlignCenter().Text(n.ToString()).Bold().FontSize(14).FontColor(Colors.White);
            c.Item().AlignCenter().Text(label).Bold().FontSize(7.5f).FontColor(Colors.White);
        });
}

/// <summary>The report files are in the case, but registering them (evidence index, custody, manifest or audit) failed.</summary>
public sealed class ControlReportNotRegisteredException(string pdf, Exception inner) : IOException(inner.Message, inner)
{
    public string Pdf { get; } = pdf;
}
