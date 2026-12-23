using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Verification;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Wave 13 (T1-5, T1-7, T1-23, T1-28): the report tells the whole story of the demonstration case and says „lipsește” only for what is not in the case.</summary>
public sealed class P5ReportSaysTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 11, 9, 0, 0, TimeSpan.Zero);

    private Finding One(string rule) => Assert.Single(demo.Result.Findings, f => f.RuleId == rule);

    // ---- the demonstration case, through the whole pipeline ----

    [Fact]
    public void The_archive_written_to_the_stick_is_found_and_is_the_last_step_of_the_incident()
    {
        var copy = One("MEDIA-COPY-COMMAND");
        Assert.Equal(Severity.Medium, copy.Severity);   // high on a classified station (P5CopyOutTests); the demonstration is declared „Neclasificat”
        Assert.Contains(@"E:\copie-demo.zip", copy.Title);
        Assert.Contains("DEMOSTICK9999", copy.Description);
        // the transcript and the typed history tell the same command; the history was imported, so it names no profile (once: the kind of the file, „ps_readline_history”)
        Assert.Equal(2, copy.SupportingEvidence.Count);
        Assert.DoesNotContain(demo.Result.Timeline, e => e.Source == "PsReadLineHistory" && e.Fields.GetValueOrDefault("Profile") == "ps_readline_history");
        var chain = One("INCIDENT-CHAIN");
        Assert.Equal(One("EXEC-FROM-REMOVABLE").FindingId, chain.RelatedFindingIds[0]);
        Assert.Equal(copy.FindingId, chain.RelatedFindingIds[^1]);
        Assert.StartsWith("[", chain.Description);
        Assert.Contains("Situatie_lunara.pdf.exe", chain.Description.Split(" → ")[0]);
    }

    [Fact]
    public void Page_one_answers_whether_data_left()
    {
        var copy = One("MEDIA-COPY-COMMAND");
        var page1 = demo.PdfText[..demo.PdfText.IndexOf("Ce nu s-a putut verifica", StringComparison.Ordinal)];
        Assert.Contains(InvestigationReportText.DataLeftHeading, page1);
        Assert.Contains(copy.FindingId, page1);
        Assert.Contains("ce a ajuns pe suport se vede doar pe suport", page1);
    }

    [Fact]
    public void What_the_case_has_is_not_said_to_be_missing()
    {
        // the start of the child is in the Security log, with its parent (the program on the stick) and its command line
        Assert.DoesNotContain(One("EXEC-USERPATH-CORRELATED").MissingEvidence, m => m.Contains("proces părinte") || m.Contains("linie de comandă"));
        var stick = One("EXEC-FROM-REMOVABLE").MissingEvidence;
        Assert.DoesNotContain(stick, m => m.Contains("linia de comandă") || m.Contains("contul") || m.Contains("suportul"));
        Assert.Contains(stick, m => m.Contains("semnătura programului", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(One("PERSIST-TASK").MissingEvidence, m => m.Contains("Prefetch"));
        Assert.DoesNotContain(One("REMOTE-TOOL-EXECUTED").MissingEvidence, m => m.Contains("Jurnalele propriei unelte") || m.Contains("contul"));
        var chain = Assert.Single(One("INCIDENT-CHAIN").MissingEvidence);
        Assert.Contains("„sincronizare-demo.exe” a fost pornit de „Situatie_lunara.pdf.exe”", chain);
        Assert.Contains("ceilalți pași", chain);
        Assert.DoesNotContain("Dovada directă a legăturii", demo.PdfText);
    }

    [Fact]
    public void No_event_of_the_case_is_described_in_english()
    {
        foreach (var e in demo.Result.Timeline.Where(e => e.Source is "Prefetch" or "SRUM"))
            Assert.DoesNotMatch(@"\b(execution|recorded|run count|sent|received|latest|previous)\b", e.Summary);
        Assert.Contains(demo.Result.Timeline, e => e.Source == "Prefetch" && e.Summary.Contains("rulare înregistrată de Prefetch"));
    }

    [Fact]
    public void The_report_names_the_investigator_of_the_case_and_who_made_the_document()
    {
        var info = new CaseInfo { CaseId = "C-1", Name = "n", Host = "LAB-PC", Investigator = "Ana Pop" };
        var line = InvestigationReportText.CaseLine(info, "stația LAB-PC", "operator2");
        Assert.Contains("investigatorul cazului: Ana Pop", line);
        Assert.Contains("raport întocmit de: operator2", line);
        Assert.Contains("investigatorul cazului: nespecificat", InvestigationReportText.CaseLine(new CaseInfo { CaseId = "C-1", Name = "n", Host = "LAB-PC" }, "s", "operator2"));
        Assert.Contains("investigatorul cazului: " + demo.Result.Case.Info.Investigator, demo.PdfText);
    }

    [Fact]
    public void The_technique_numbers_carry_the_notice_of_their_owner_and_the_numbers_replaced_since()
    {
        Assert.Contains("© 2026 The MITRE Corporation. This work is reproduced and distributed with the permission of The MITRE Corporation.", demo.PdfText);
        var notes = InvestigationReportText.AttackNotes(["T1562.004", "", "T1110.001 / T1078"]);
        Assert.Contains("T1562.004 este azi T1686", notes[0]);
        Assert.Equal(2, notes.Count);
        Assert.Empty(InvestigationReportText.AttackNotes(["", "fără"]));
    }

    // ---- „lipsește” on small timelines ----

    [Fact]
    public void Every_text_that_can_be_corrected_is_a_text_of_the_catalogue()
    {
        var catalogue = RuleContracts.All.SelectMany(r => r.MissingEvidence).ToHashSet(StringComparer.Ordinal);
        Assert.All(MissingEvidenceCheck.Known, k => Assert.Contains(k.Whole, catalogue));
        Assert.Contains(MissingEvidenceCheck.ChainText, catalogue);
        // the texts a rule writes itself: read from its source, so a changed text cannot fall out of the check silently
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "LogAnalyzer.slnx"))) root = root.Parent;
        var rules = string.Concat(new[] { "Correlation.cs", "Wp11Rules.Tools.cs" }.Select(f => File.ReadAllText(Path.Combine(root!.FullName, "LogAnalyzer.Dfir.Core", "Analysis", f))));
        Assert.All(MissingEvidenceCheck.OfRules, k => Assert.Contains($"\"{k.Whole}\"", rules));
    }

    private static TimelineEvent E(string source, string id, int minutes, string locator, string path = "", string process = "", params (string K, string V)[] fields)
    {
        var e = new TimelineEvent { Time = Timestamp.FromUtc(T0.AddMinutes(minutes).UtcDateTime, "", "test"), Source = source, EventId = id, EvidenceId = "EV-1", Locator = locator, Summary = "s", Path = path, Process = process };
        foreach (var (k, v) in fields) e.Fields[k] = v;
        return e;
    }

    private static Finding F(string rule, string missing, int minutes = 0, string file = "", string process = "", string ip = "", string locator = "", string title = "t") => new()
    {
        FindingId = "F-1", RuleId = rule, Title = title, Description = "d", File = file, Process = process, Ip = ip, FirstSeenUtc = T0.AddMinutes(minutes), MissingEvidence = [missing],
        SupportingEvidence = locator.Length > 0 ? [new EvidenceRef("EV-1", locator, "r")] : [],
    };

    private static List<string> Corrected(Finding f, params TimelineEvent[] timeline) { MissingEvidenceCheck.Correct([f], timeline); return f.MissingEvidence; }

    [Fact]
    public void Each_part_goes_only_when_the_record_is_about_the_same_program()
    {
        const string text = "Dovada directă a legăturii (proces părinte, linie de comandă).";
        const string app = @"C:\Users\user\AppData\Roaming\Demo\app.exe";
        TimelineEvent Start(string image, string parent, string cmd, int minutes = 0) => E("EventLog:Security", "4688", minutes, "r=" + image + minutes, fields: [("NewProcessName", image), ("ParentProcessName", parent), ("CommandLine", cmd)]);
        Assert.Empty(Corrected(F("EXEC-USERPATH-CORRELATED", text, file: app), Start(app, @"E:\x.exe", "app.exe /s")));
        Assert.Equal(["Dovada directă a legăturii (linie de comandă)."], Corrected(F("EXEC-USERPATH-CORRELATED", text, file: app), Start(app, @"E:\x.exe", "")));
        Assert.Equal([text], Corrected(F("EXEC-USERPATH-CORRELATED", text, file: app), Start(@"C:\Alt\app.exe", @"E:\x.exe", "app.exe")));
        // Prefetch gives only the name: the start counts when it is at the time of the finding
        Assert.Empty(Corrected(F("EXEC-USERPATH-CORRELATED", text, process: "APP.EXE"), Start(app, @"E:\x.exe", "app.exe", 1)));
        Assert.Equal([text], Corrected(F("EXEC-USERPATH-CORRELATED", text, process: "APP.EXE"), Start(app, @"E:\x.exe", "app.exe", 300)));
    }

    [Fact]
    public void Runs_logons_and_tool_logs_that_are_in_the_case_are_not_missing()
    {
        const string app = @"C:\Users\user\AppData\Roaming\Demo\app.exe";
        const string tasks = "Rulările activității planificate (TaskScheduler 200/201) și Prefetch pentru executabil.";
        var created = E("EventLog:Security", "4698", 0, "r=1", fields: [("TaskName", @"\Demo"), ("TaskContent", $"<Command>{app}</Command>")]);
        Assert.Equal(["Rulările activității planificate (TaskScheduler 200/201)."], Corrected(F("PERSIST-TASK", tasks, locator: "r=1"), created, E("Prefetch", "", 1, "pf", process: "APP.EXE")));
        Assert.Empty(Corrected(F("PERSIST-TASK", tasks, locator: "r=1"), created, E("Prefetch", "", 1, "pf", process: "APP.EXE"), E("EventLog:Microsoft-Windows-TaskScheduler/Operational", "200", 5, "r=9", fields: [("TaskName", @"\Demo")])));
        Assert.Equal([tasks], Corrected(F("PERSIST-TASK", tasks, locator: "r=1"), created));

        const string later = "Autentificări reușite ulterioare (4624) de la aceeași adresă.";
        TimelineEvent Logon(int minutes, string ip) => E("EventLog:Security", "4624", minutes, "l" + minutes, fields: [("IpAddress", ip)]);
        Assert.Empty(Corrected(F("CRED-BRUTEFORCE", later, ip: "203.0.113.9"), Logon(5, "203.0.113.9")));
        Assert.Equal([later], Corrected(F("CRED-BRUTEFORCE", later, ip: "203.0.113.9"), Logon(-5, "203.0.113.9"), Logon(5, "203.0.113.10")));

        const string ran = "Dovada că intrarea a rulat (Prefetch, BAM).";
        Assert.Equal(["Dovada că programul a fost pornit de această intrare (că programul a rulat se vede în probe)."], Corrected(F("PERSIST-RUNKEY-USERPATH", ran, file: app), E("BAM", "", 1, "bam", path: @"\Device\HarddiskVolume3\Users\user\AppData\Roaming\Demo\app.exe")));
    }

    [Fact]
    public void A_chain_whose_steps_are_all_tied_lacks_no_link_and_one_tied_in_part_says_which_link_it_has()
    {
        const string a = @"E:\a.exe", b = @"C:\Demo\b.exe", c = @"C:\Demo\c.exe";
        Finding Step(string id, string file) => new() { FindingId = id, RuleId = "R-" + id, Title = "t", Description = "d", File = file, FirstSeenUtc = T0 };
        List<string> Missing(params TimelineEvent[] timeline)
        {
            var chain = new Finding { FindingId = "F-9", RuleId = "INCIDENT-CHAIN", Title = "t", Description = "d", FirstSeenUtc = T0, RelatedFindingIds = ["F-1", "F-2", "F-3"], MissingEvidence = [MissingEvidenceCheck.ChainText] };
            MissingEvidenceCheck.Correct([Step("F-1", a), Step("F-2", b), Step("F-3", c), chain], timeline);
            return chain.MissingEvidence;
        }
        TimelineEvent Start(string image, string parent) => E("EventLog:Security", "4688", 0, "r=" + image, fields: [("NewProcessName", image), ("ParentProcessName", parent)]);
        Assert.Equal([MissingEvidenceCheck.ChainText], Missing());
        var part = Assert.Single(Missing(Start(b, a)));
        Assert.Contains("ceilalți pași", part);
        Assert.Contains("„b.exe” a fost pornit de „a.exe”", part);
        Assert.Empty(Missing(Start(b, a), Start(c, b)));
    }

    // ---- the other texts of the report ----

    [Fact]
    public void A_long_list_of_errors_says_how_many_are_not_shown()
    {
        var gap = GapWording.Of("Sursă", EvidenceStatus.Partial, Enumerable.Range(1, 11).Select(i => $"eroarea {i}").ToList(), false, true);
        Assert.Contains("eroarea 8; și încă 3", gap.Reason);
        Assert.DoesNotContain("și încă", GapWording.Of("Sursă", EvidenceStatus.Partial, ["a", "b"], false, true).Reason);
    }

    [Fact]
    public void The_newer_sources_have_a_name_in_the_verification() =>
        Assert.Equal(("PCA", "Cameră și microfon"), (ArtifactKinds.FamilyLabel("PCA"), ArtifactKinds.FamilyLabel("Cameră și microfon")));

    [Fact]
    public void The_sources_of_the_registry_of_an_account_have_a_name_in_the_verification() =>
        Assert.Equal(("registrul conexiunilor spre alte calculatoare", "căutările din File Explorer", "registrul etichetelor de volum"),
            (ArtifactKinds.FamilyLabel(LogAnalyzer.Dfir.RemoteTools.ConnectionsFromHere.EventSource), ArtifactKinds.FamilyLabel(UserActivityAnalysis.Searches), ArtifactKinds.FamilyLabel(LogAnalyzer.Dfir.Devices.VolumeLabels.EventSource)));

    [Fact]
    public void A_parser_that_said_what_is_missing_is_not_repeated_in_general_words()
    {
        static ParseResult Partial(string error, params EvidenceGap[] gaps) { var r = new ParseResult { EvidenceId = "EV-1", Parser = "p", ParserVersion = "1", Status = EvidenceStatus.Partial, Error = error }; r.Gaps.AddRange(gaps); return r; }
        var own = new EvidenceGap("Security.evtx", EvidenceStatus.Partial, "3 înregistrări pierdute", "", "", "");
        var note = new EvidenceGap("Security.evtx", EvidenceStatus.Success, "citit de Windows", "", "", "");
        Assert.Null(InvestigationPipeline.UnsaidGap(Partial("", own), "Security.evtx"));
        Assert.NotNull(InvestigationPipeline.UnsaidGap(Partial("", note), "Security.evtx"));
        Assert.NotNull(InvestigationPipeline.UnsaidGap(Partial(""), "Security.evtx"));
        Assert.Contains("nu s-a putut citi", InvestigationPipeline.UnsaidGap(Partial("nu s-a putut citi", own), "Security.evtx")!.Reason);
    }
}
