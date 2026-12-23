using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Reporting;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>What the pages of the investigation report claimed without knowing it, or said in a form that its reader cannot use (tester P3, T10-25).</summary>
public sealed class ReportSaysWhatItKnowsTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    private static readonly DateTimeOffset In = new(2026, 12, 23, 5, 46, 0, TimeSpan.Zero);

    private static EvidenceItem E(string id, string name, string method = "imported", string collector = "Import", string path = "", DateTimeOffset? at = null) => new()
    {
        EvidenceId = id, CaseId = "C", Source = "s", SourceType = "t", OriginalName = name, OriginalPath = path.Length > 0 ? path : name, AcquisitionMethod = method, Collector = collector, AcquiredAtUtc = at ?? In,
    };

    private static TimelineEvent Usn(string name, string reason, DateTimeOffset at, bool fields = true) => new()
    {
        Time = Timestamp.FromUtc(at.UtcDateTime, at.ToString("o"), "test"), Source = "USN", EvidenceId = "EV-000009", Locator = "USN=1", Path = @"…\" + name, Summary = $"USN: {name} — (în jurnal: {reason} | Close)",
        Fields = fields ? new() { ["FileName"] = name, ["Reason"] = reason + " | Close" } : [],
    };

    private static Finding F(string id, SemanticType kind, Severity severity = Severity.Medium, string process = "", string rule = "R", params string[] limits)
    {
        var f = new Finding { FindingId = id, RuleId = rule, Title = "constatarea " + id, Severity = severity, Description = "d", SemanticType = kind, Process = process };
        f.Limitations.AddRange(limits);
        return f;
    }

    // ---- P3-8 ----

    [Fact]
    public void The_hash_is_the_one_of_the_import_and_what_happened_before_it_is_not_known()
    {
        using var clock = CaseClock.Use(TimeZoneInfo.Utc);
        Assert.Equal("2 elemente de probă au aceeași amprentă SHA-256 ca la aducerea lor în caz, la 2026-12-23 05:46 UTC; ce s-a întâmplat cu ele înainte de această oră nu este documentat în caz.",
            ReportIntegrity.Unchanged([E("EV-1", "a"), E("EV-2", "b")]));
        Assert.Equal("1 element de probă are aceeași amprentă SHA-256 ca la aducerea lui în caz, la 2026-12-23 05:46 UTC; ce s-a întâmplat cu el înainte de această oră nu este documentat în caz.",
            ReportIntegrity.Unchanged([E("EV-1", "a")]));
        Assert.Contains("înainte de aducere nu este documentat în caz", ReportIntegrity.Unchanged([E("EV-1", "a"), E("EV-2", "b", at: In.AddHours(3))]));
        // what the application collected, here or on another station, has its history in the case
        var own = ReportIntegrity.Unchanged([E("EV-1", "a", "acquired", "EventLog"), E("EV-2", "b", collector: RemoteCollection.CollectorName)]);
        Assert.Equal("2 elemente de probă au aceeași amprentă SHA-256 ca la colectare.", own);
        var mixed = ReportIntegrity.Unchanged([E("EV-1", "a", "acquired", "EventLog"), E("EV-2", "b")]);
        Assert.Contains("ca la intrarea lor în caz; unul a fost adus ca fișier, la 2026-12-23 05:46 UTC, iar ce s-a întâmplat cu el înainte de această oră nu este documentat în caz.", mixed);
        Assert.Equal("niciun element de probă în caz.", ReportIntegrity.Unchanged([]));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // a case opened again: its rows have no fields
    public void A_file_brought_under_the_name_of_a_deleted_one_is_pointed_out(bool fields)
    {
        using var clock = CaseClock.Use(TimeZoneInfo.Utc);
        var gone = In.AddDays(-40);
        var evidence = new[] { E("EV-000004", "Nota.pdf.lnk"), E("EV-000015", "A.EXE-1A2B0004.pf") };
        Assert.Equal("2 elemente de probă (EV-000004, EV-000015) au numele unor fișiere pe care jurnalul discului (EV-000009) le arată șterse la 2026-11-13 05:46 UTC, înainte de aducerea lor în caz: "
            + "cine le-a adus trebuie să arate din ce copie provin (copie de umbră, copie de siguranță sau o colectare mai veche).",
            ReportIntegrity.DeletedBefore(evidence, [Usn("nota.pdf.lnk", "File delete", gone, fields), Usn("A.EXE-1A2B0004.pf", "File delete", gone, fields)]));

        string One(EvidenceItem e, params TimelineEvent[] rows) => ReportIntegrity.DeletedBefore([e], rows);
        var lnk = E("EV-000004", "Nota.pdf.lnk");
        Assert.StartsWith("1 element de probă (EV-000004) are numele unui fișier pe care jurnalul discului (EV-000009) îl arată șters la ", One(lnk, Usn("Nota.pdf.lnk", "File create", gone.AddDays(-1), fields), Usn("Nota.pdf.lnk", "File delete", gone, fields)));
        Assert.Equal("", One(lnk, Usn("Nota.pdf.lnk", "File delete", gone, fields), Usn("Nota.pdf.lnk", "File create", gone.AddDays(1), fields)));   // made again
        Assert.Equal("", One(lnk, Usn("Nota.pdf.lnk", "File delete", In.AddDays(1), fields)));                                                          // deleted after the import
        Assert.Equal("", One(lnk, Usn("Alta.pdf.lnk", "File delete", gone, fields)));
        Assert.Equal("", One(E("EV-000004", "Nota.pdf.lnk", collector: RemoteCollection.CollectorName), Usn("Nota.pdf.lnk", "File delete", gone, fields)));
        Assert.Equal("", One(E("EV-000004", "Nota.pdf.lnk", path: @"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy3\Nota.pdf.lnk"), Usn("Nota.pdf.lnk", "File delete", gone, fields)));
    }

    [Fact]
    public void The_demonstration_says_where_its_files_come_from_and_the_management_gets_no_numbers_of_files()
    {
        Assert.Matches(@"23 de elemente de probă au aceeași amprentă SHA-256 ca la aducerea lor în caz, [^\n]+ nu este documentat în caz\. 2 elemente de probă \(EV-000004, EV-000015\) au numele unor fișiere", demo.PdfText);
        Assert.DoesNotContain("identic cu cel de la achiziție", demo.PdfText);
        var file = Path.Combine(demo.Folder, "conducere_x7.pdf");
        var text = "";
        InvestigationReportPdf.TextObserver.Value = t => text = t;
        try { InvestigationReportPdf.Write(demo.Result, file, "investigator", audience: ReportAudience.Management); }
        finally { InvestigationReportPdf.TextObserver.Value = null; File.Delete(file); }
        Assert.Contains("2 elemente de probă au numele unor fișiere pe care jurnalul discului le arată șterse", text);
        Assert.DoesNotContain("EV-0", text);
    }

    // ---- P3-13 ----

    [Fact]
    public void A_general_limit_names_the_findings_it_holds_for()
    {
        string inference = FindingContract.SemanticLimitation(SemanticType.Inference), setting = FindingContract.SemanticLimitation(SemanticType.Configuration), nobody = "Verificare independentă: neefectuată.";
        var lines = InvestigationReportText.GenericLimitationLines(
        [
            F("F-0001", SemanticType.Inference, limits: [inference, nobody, "o limită numai a ei"]), F("F-0002", SemanticType.Configuration, limits: [setting, nobody]), F("F-0004", SemanticType.Configuration, limits: [setting, nobody]),
            F("F-0005", SemanticType.Configuration, limits: [setting, nobody]), F("F-0006", SemanticType.Configuration, limits: [setting, nobody]),
        ]);
        Assert.Equal(["F-0001: este o deducție, nu o observație directă.", "Toate constatările — verificare independentă: neefectuată.", "F-0002 și F-0004–F-0006: configurația arată ce este setat, nu că a fost folosit."], lines);
        Assert.Equal("F-0002, F-0003 și F-0009", InvestigationReportText.Numbers(["F-0009", "F-0003", "F-0002"]));
        Assert.DoesNotContain("valabile pentru toate constatările", demo.PdfText);
    }

    // ---- P3-18, P3-11, P3-6 ----

    [Fact]
    public void Page_one_names_the_traces_and_what_is_not_known_and_cuts_no_word()
    {
        var s = InvestigationReportText.Summarize(demo.Result, ReportIntegrity.Check(demo.Result));
        Assert.Contains("3 urme pot arăta ascundere sau ștergere: goluri în numerotarea unui jurnal Windows; evidența programelor rulate, oprită sau ștearsă; un serviciu Windows șters. Niciuna nu dovedește singură intenția.", s.Serious);
        var sources = Assert.Single(s.NotChecked, l => l.Contains("surse lipsă sau incomplete: ", StringComparison.Ordinal));
        Assert.Contains("nu au fost aduse: consumul de rețea al programelor (SRUM), captură de rețea, metadate Coș de reciclare ($I), politica de audit și conturi locale (auditpol, conturi, administratori);", sources);
        Assert.Contains("BAM — nu se știe din ea ce programe a pornit fiecare cont;", sources);
        Assert.Contains("TaskCache — activitățile planificate din registru sunt necunoscute;", sources);
        Assert.DoesNotContain("lipsește din hive", sources);
        Assert.DoesNotContain("…", sources);

        var r = new InvestigationResult { Case = demo.Result.Case };
        r.Gaps.Add(new EvidenceGap("Jurnalul programului", EvidenceStatus.Partial, "fișierul are multe rânduri care nu au putut fi citite, pentru că programul care le-a scris a folosit alt format decât cel din documentația lui de acum", "nu se știe ce a făcut programul", "", "Nu"));
        var cut = InvestigationReportText.Summarize(r, ReportIntegrity.Check(r)).NotChecked[0];
        Assert.Matches(@"a folosit alt format…\.$|\p{L}…\.$", cut);
        var kept = Regex.Match(cut, @"— (?<t>.+)…").Groups["t"].Value;
        Assert.Contains(kept + " ", r.Gaps[0].Reason);   // the cut stands between two words
    }

    [Fact]
    public void The_identities_say_that_the_administrators_are_not_known()
    {
        string First(int n) => InvestigationReportText.IdentityLines(new IdentityReport { Identities = [.. Enumerable.Range(0, n).Select(i => new IdentityRecord { Key = "k" + i, Sid = "S" + i })] }, null)[0].Text;
        Assert.StartsWith("1 identitate, nu se știe dacă are drepturi de administrator (", First(1));
        Assert.StartsWith("2 identități, nu se știe dacă vreuna are drepturi de administrator (", First(2));
        Assert.DoesNotContain("niciuna privilegiată", demo.PdfText);
    }

    // ---- T10-25 ----

    [Fact]
    public void A_setting_tied_to_a_grave_finding_is_a_trace_to_investigate()
    {
        var chain = F("F-0008", SemanticType.Correlation, Severity.High, rule: "INCIDENT-CHAIN");
        chain.RelatedFindingIds.Add("F-0002");
        var ran = F("F-0007", SemanticType.Correlation, Severity.High, process: @"C:\Demo\PROGRAM.EXE", rule: "RAN");
        Finding task = F("F-0002", SemanticType.Configuration, Severity.High, rule: "TASK"), key = F("F-0004", SemanticType.Configuration, process: "program.exe", rule: "KEY"), uac = F("F-0003", SemanticType.Configuration, Severity.High, rule: "UAC"), other = F("F-0005", SemanticType.Configuration, process: "altul.exe", rule: "OTHER");
        Finding[] all = [chain, ran, task, key, uac, other];
        var groups = InvestigationReportText.OwnerGroups(all.Where(f => f != chain));
        var (blocks, _) = InvestigationReportText.OwnerSummary(groups, null, all);
        Assert.Equal([(InvestigationReportText.SettingsBlockHeading, 2), (InvestigationReportText.TracesBlockHeading, 3)], blocks.Select(b => (b.Heading, b.Total)));
        Assert.All(blocks[0].Lines, l => Assert.Matches("constatarea F-000[35] ", l));
        // the demonstration: the planned task is a step of the chain, the Run key starts the program that ran
        Assert.DoesNotContain(InvestigationReportText.SettingsBlockHeading, demo.PdfText);
    }

    // ---- P3-20, P3-21 ----

    [Fact]
    public void The_report_has_its_hour_a_line_for_the_register_and_places_that_a_person_can_find()
    {
        var lines = demo.PdfText.Split('\n');
        int register = Array.IndexOf(lines, InvestigationReportText.RegisterLine);
        Assert.InRange(register, 1, 4);                                                                       // one of the title lines
        Assert.StartsWith("Reverificarea probelor înainte de raport", lines[register + 1]);   // the check of the files stays right under them
        Assert.DoesNotContain("locul în probă line=", demo.PdfText);
        Assert.Matches(@"rândul \d+ din hosts \(EV-\d+\)", demo.PdfText);
        Assert.Equal("rândul 5 din ConsoleHost_history.txt (EV-000005)", InvestigationReportText.Place("EV-000005", "line=5", "ConsoleHost_history.txt"));
        Assert.Equal("rândul 16 din transcriere.txt (EV-000006)", InvestigationReportText.Place("EV-000006", "transcriere.txt:line=16"));
        Assert.Equal("rândul 5 din proba EV-000005", InvestigationReportText.Place("EV-000005", "line=5"));
        Assert.Equal("locul în probă EventRecordID=1008", InvestigationReportText.Place("EV-000022", "EventRecordID=1008", "Security.evtx"));
        Assert.DoesNotContain("de pe prima pagină", demo.PdfText);
        Assert.Contains("F-0008 (lanțul) nu are pași proprii: se verifică prin constatările pe care le leagă.", demo.PdfText);
    }
}
