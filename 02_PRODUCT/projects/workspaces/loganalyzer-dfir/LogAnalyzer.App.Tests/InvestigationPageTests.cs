using System;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

[Collection(GlobalStateCollection.Name)]   // PlainStory.CurrentPersonOf: a users register loaded by another test would tell the stored sentences again
public sealed class InvestigationPageTests : IDisposable
{
    private readonly Func<string, string?>? _personOf = LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOf;
    public InvestigationPageTests() { if (_personOf is not null) LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOf = null; }
    public void Dispose() { if (_personOf is not null) LogAnalyzer.Dfir.Language.PlainStory.CurrentPersonOf = _personOf; }

    private static string Src(params string[] parts)
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !Directory.Exists(Path.Combine(d.FullName, "LogAnalyzer.App"))) d = d.Parent;
        return File.ReadAllText(Path.Combine([d!.FullName, "LogAnalyzer.App", .. parts]));
    }

    private static XElement[] Sections() => XDocument.Parse(Src("Views", "InvestigationView.xaml")).Descendants()
        .Where(e => e.Name.LocalName == "TabItem").ToArray();

    /// <summary>Every panel of the base version (ebfcfb07b) is still there under its name; only „Reguli potrivite” is new.</summary>
    [Fact]
    public void No_panel_of_the_base_version_is_lost()
    {
        string[] before =
        [
            "Lanțul incidentului", "Cine ce a făcut", "Colectări", "Constatări", "Flux de lucru", "Acoperire în timp", "Laborator de reguli", "Executabile", "Identități",
            "Memorie (Volatility)", "Rulări și diferențe", "Integritate air-gap", "Secvențe", "Activitatea utilizatorului", "Cronologie", "{views:Term evidence_graph}",
            "Ascunderea sau ștergerea urmelor", "Cronologie politici", "Analiză AI (locală)", "Colectare de pe altă stație (cu un suport)", "Surse lipsă sau incomplete", "Semnătură, arhivă, partajare",
        ];
        var now = Sections().Select(e => (string)e.Attribute("Header")!).ToList();
        Assert.Equal(before.Append("Reguli potrivite").OrderBy(x => x, StringComparer.Ordinal), now.OrderBy(x => x, StringComparer.Ordinal));
    }

    [Fact]
    public void The_sections_are_grouped_and_Simplu_can_still_open_every_one()
    {
        var items = Sections();
        Assert.Equal(["Rezultatul", "Probele", "Analize", "Lucrul la caz"], items.Select(e => (string?)e.Attribute("Tag")).Where(t => t is not null));
        var always = items.Where(e => (string?)e.Attribute("Style") == "{StaticResource NavItemStyle}").Select(e => (string)e.Attribute("Header")!);
        Assert.Equal(["Lanțul incidentului", "Constatări", "Cine ce a făcut", "Reguli potrivite", "Colectări"], always);
        Assert.All(items, e => Assert.Contains((string)e.Attribute("Style")!, new[] { "{StaticResource NavItemStyle}", "{StaticResource NavExpertItemStyle}" }));
        var xaml = Src("Views", "InvestigationView.xaml");
        Assert.Contains("IsChecked=\"{Binding ShowAllSections}\"", xaml);
        Assert.Contains("TabStripPlacement=\"Left\"", xaml);
        Assert.False(new InvestigationViewModel().ShowAllSections);
    }

    [Fact]
    public void Before_during_and_after_show_one_state_each()
    {
        var vm = new InvestigationViewModel();
        Assert.True(vm.IsFormShown);
        Assert.False(vm.ShowSummary);
        vm.IsBusy = true;
        Assert.False(vm.IsFormShown);
        Assert.False(vm.ShowSummary);
        Assert.StartsWith("Timp scurs: 00:0", vm.ElapsedText);
        vm.IsBusy = false;
        vm.HasResult = true;
        Assert.False(vm.IsFormShown);
        Assert.True(vm.ShowSummary);
        vm.ShowFormCommand.Execute(null);
        Assert.True(vm.IsFormShown);
        Assert.False(vm.ShowSummary);       // the form's „Pornește analiza” and the report button are never both there
        vm.BackToResultCommand.Execute(null);
        Assert.True(vm.ShowSummary);
        vm.NewInvestigationCommand.Execute(null);
        Assert.True(vm.IsFormShown);
        Assert.Empty(vm.ImportFiles);
        vm.ShowFindingsCommand.Execute(null);
        Assert.True(vm.IsFindingsSelected);
    }

    private static Finding F(string id, Severity s) => new() { FindingId = id, RuleId = "R", Title = "t " + id, Severity = s, Description = "d", Plain = "fraza " + id };

    [Fact]
    public void The_card_counts_by_severity_and_shows_the_five_gravest_in_plain_words()
    {
        var list = new[] { F("F1", Severity.Low), F("F2", Severity.High), F("F3", Severity.Critical), F("F4", Severity.Medium), F("F5", Severity.Info), F("F6", Severity.High) };
        Assert.Equal("6 constatări: 1 critică, 2 ridicate, 1 medie, 1 scăzută, 1 informativă.", InvestigationCasePage.SeverityLine(list));
        var top = InvestigationCasePage.Gravest(list);
        Assert.Equal(5, top.Count);
        Assert.Equal("CRITICĂ · fraza F3", top[0]);
        Assert.DoesNotContain(top, t => t.Contains("F5"));
        Assert.NotEqual("", InvestigationCasePage.MoreLine(6));
        Assert.Equal("", InvestigationCasePage.MoreLine(5));
        Assert.Contains("nu înseamnă „curat”", InvestigationCasePage.SeverityLine([]));
    }

    private static Finding At(string id, Severity s, int minute, string rule = "R", params string[] related) => new()
    {
        FindingId = id, RuleId = rule, Title = "t " + id, Severity = s, Description = "d", Plain = "fraza " + id, RelatedFindingIds = [.. related],
        FirstSeenUtc = new DateTimeOffset(2026, 11, 11, 9, minute, 0, TimeSpan.Zero),
    };

    [Fact]
    public void What_is_as_grave_as_the_five_is_never_left_out_in_silence()
    {
        // tester T4: six grave findings, the chain among the five and the last step, the copy to the stick, left out without a word
        var steps = Enumerable.Range(1, 5).Select(n => At("F" + n, Severity.High, n)).ToList();
        var six = InvestigationCasePage.Gravest([At("F9", Severity.High, 1, "INCIDENT-CHAIN", "F1", "F2", "F3", "F4", "F5"), .. steps]);
        Assert.Equal(["RIDICATĂ · fraza F1", "RIDICATĂ · fraza F2", "RIDICATĂ · fraza F3", "RIDICATĂ · fraza F4", "RIDICATĂ · fraza F5", "A șasea constatare gravă, F9, leagă între ele constatările de mai sus: arată că s-au petrecut una după alta."], six);
        var seven = InvestigationCasePage.Gravest([.. steps, At("F6", Severity.High, 6), At("F7", Severity.High, 7)]);
        Assert.Equal("Din cele 7 constatări grave, aici sunt 5. Celelalte 2 sunt în „Constatări”: 2 de alt fel.", seven[^1]);
        Assert.Equal("RIDICATĂ · fraza F9", Assert.Single(InvestigationCasePage.Gravest([At("F9", Severity.High, 1, "INCIDENT-CHAIN")])));   // the chain alone is told
    }

    [Fact]
    public void The_page_of_a_case_says_what_contradicts_the_declared_isolation_and_whether_data_left()
    {
        var dir = Path.Combine(Path.GetTempPath(), "la-casepage-" + Guid.NewGuid().ToString("N"));
        try
        {
            LogAnalyzer.Dfir.Windows.Investigation.InvestigationResult R(string id, NetworkCategory network)
            {
                var r = new LogAnalyzer.Dfir.Windows.Investigation.InvestigationResult
                {
                    Case = LogAnalyzer.Dfir.Case.CaseWorkspace.Create(Path.Combine(dir, id), new CaseInfo
                    {
                        CaseId = id, Name = id, Host = "LAB-PC", CreatedAtUtc = DateTimeOffset.UtcNow, Timezone = "UTC",
                        Scope = new CaseScope { Purpose = "test", PeriodFromUtc = DateTimeOffset.UtcNow.AddDays(-1), PeriodToUtc = DateTimeOffset.UtcNow, SystemsInScope = ["LAB-PC"], Approver = "x", LegalBasis = LegalBasis.Control, Network = network, Classification = ClassificationLevel.Unclassified },
                    }),
                };
                r.Findings.Add(At("F1", Severity.High, 1));
                r.Timeline.Add(new TimelineEvent
                {
                    Time = Timestamp.FromUtc(new DateTime(2026, 11, 11, 9, 0, 0, DateTimeKind.Utc), "", "test"), Source = "BrowserDownload", EvidenceId = "EV-000011", Locator = "d=1", Summary = "s", Dns = "server.example",
                });
                return r;
            }
            var isolated = InvestigationCasePage.Gravest(R("CASE-1", NetworkCategory.AirGappedNetwork));
            Assert.Equal("Stația este declarată izolată, dar probele arată o descărcare de pe „server.example” (EV-000011).", isolated[0]);
            Assert.Equal("RIDICATĂ · fraza F1", isolated[1]);
            Assert.StartsWith("Au plecat date?", isolated[^2]);
            Assert.StartsWith("Ce s-a șters și de cine?", isolated[^1]);
            var connected = InvestigationCasePage.Gravest(R("CASE-2", NetworkCategory.Connected));
            Assert.Equal("RIDICATĂ · fraza F1", connected[0]);
            Assert.StartsWith("Au plecat date?", connected[^2]);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                Directory.Delete(dir, true);
            }
        }
    }

    [Fact]
    public void A_stopped_or_failed_run_says_what_was_kept_and_what_to_do()
    {
        var stopped = InvestigationCasePage.StoppedNotice("/cases/CASE-1", earlierShown: true);
        Assert.Contains("/cases/CASE-1", stopped);
        Assert.Contains("cazului anterior", stopped);
        Assert.Contains("Pornește analiza", stopped);
        var failed = InvestigationCasePage.FailedNotice("disc plin.", null, earlierShown: false);
        Assert.Contains("disc plin.", failed);
        Assert.Contains("Nu s-a creat niciun caz nou", failed);
        Assert.DoesNotContain("cazului anterior", failed);
        Assert.DoesNotContain("formular", failed);   // tester T7-10: a failure is not put on the form
    }

    private static LogAnalyzer.Dfir.Windows.Investigation.InvestigationResult Result() =>
        new() { Case = null! };   // the rule texts do not read the case

    [Fact]
    public void The_text_that_matched_a_rule_is_listed_without_a_password()
    {
        var r = Result();
        r.Detections.Add(new DetectionResult("S1", "1", "aa", DetectionKind.Sigma, "Cont nou", "E1", "rec 1", "h", "CommandLine=net user ana Wq7TopSecret /add", Classification.Direct, Confidence.High, "x"));
        Assert.EndsWith("CommandLine=net user ana ••• /add", Assert.Single(InvestigationCasePage.MatchedRules(r)).Places);
    }

    [Fact]
    public void Rule_matches_are_listed_with_level_count_and_places_and_said_apart_from_findings()
    {
        var r = Result();
        r.RulesUsed.Add(new DetectionRule("S1", "1", DetectionKind.Sigma, "Ștergere jurnale", "aa", "x", Level: "high"));
        r.RulesUsed.Add(new DetectionRule("S2", "1", DetectionKind.Sigma, "Altceva", "bb", "x", Level: "low"));
        r.RulesNotCheckable = [new UncheckedRule("S2", "Altceva", "jurnalul Sysmon")];
        for (int i = 0; i < 5; i++)
            r.Detections.Add(new DetectionResult("S1", "1", "aa", DetectionKind.Sigma, "Ștergere jurnale", "E1", "rec " + i, "h", "m", Classification.Direct, Confidence.High, "x"));
        var rule = Assert.Single(InvestigationCasePage.MatchedRules(r));
        Assert.True(rule.High);
        Assert.Equal("nivel: ridicat", rule.LevelText);
        Assert.Equal("5 potriviri", rule.CountText);
        Assert.Contains("E1", rule.Places);
        Assert.Contains("încă 2 potriviri", rule.Places);
        Assert.Contains("2 reguli încărcate: una a avut ce verifica, una nu a avut.", InvestigationCasePage.RulesIntro(r));
        Assert.Contains("jurnalul Sysmon", InvestigationCasePage.RulesIntro(r));
        Assert.StartsWith("1 regulă de detecție cu nivel ridicat sau critic s-a potrivit", InvestigationCasePage.DetectionsLine(r));
        Assert.Contains("nu constatări", InvestigationCasePage.DetectionsLine(r));
    }

    [Fact]
    public void No_matches_is_never_said_without_saying_what_ran()
    {
        var r = Result();
        Assert.Contains("Nicio regulă de detecție nu a fost aplicată", InvestigationCasePage.DetectionsLine(r));
        r.DetectionsNotKept = "Detecțiile nu au fost păstrate în acest caz.";
        Assert.Equal(r.DetectionsNotKept, InvestigationCasePage.DetectionsLine(r));
        Assert.Equal(r.DetectionsNotKept, InvestigationCasePage.RulesIntro(r));
    }

    [Fact]
    public void A_run_keeps_which_rules_had_nothing_to_check_beside_it()
        => Assert.Contains("Analysis/rules_not_checked.json", LogAnalyzer.Dfir.Case.AnalysisRuns.TrackedOutputs);
}
