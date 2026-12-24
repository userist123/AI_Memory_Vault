using LogAnalyzer.Dfir.AI;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Tests.Demo;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;
using static LogAnalyzer.Dfir.Tests.W11;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Testers T5 and T4: sentences of the report that the reader of the same case can prove wrong, or cannot understand.</summary>
public sealed class ReportDoesNotDenyTests(DemoFixture demo) : IClassFixture<DemoFixture>
{
    private string Page1 => demo.PdfText[..demo.PdfText.IndexOf("Ce nu s-a putut verifica", StringComparison.Ordinal)];
    private Finding One(string rule) => Assert.Single(demo.Result.Findings, f => f.RuleId == rule);

    // ---- a station declared isolated (T5-3 of the brief) ----

    private static CaseInfo Info(NetworkCategory network, bool provisional = false, string host = "LAB-PC", params string[] systems) =>
        new() { CaseId = "C", Name = "N", Host = host, Scope = new CaseScope { Network = network, Provisional = provisional, SystemsInScope = systems.Length > 0 ? [.. systems] : ["LAB-PC"] } };

    private static TimelineEvent Download(string host) { var e = Row("BrowserDownload", 1, "a.zip"); return new() { Time = e.Time, Source = e.Source, EvidenceId = "EV-000011", Locator = "d=1", Summary = "s", Dns = host }; }
    private static TimelineEvent Session(string accepted, bool fields = true) => new()
    {
        Time = Timestamp.FromUtc(T0, "", "test"), Source = "Artifact:AnyDeskConnectionTrace", EvidenceId = "EV-000006", Locator = "l=1",
        Summary = $"AnyDesk: sesiune de intrare, {(accepted == "da" ? "acceptată" : "respinsă")}, partener 1", Fields = fields ? new() { ["Accepted"] = accepted, ["Direction"] = "Incoming" } : [],
    };

    [Fact]
    public void A_station_declared_isolated_is_set_beside_what_its_evidence_shows()
    {
        var isolated = Info(NetworkCategory.AirGappedNetwork);
        Assert.Equal("Stația este declarată izolată, dar probele arată o descărcare de pe „server.example” (EV-000011) și o sesiune de la distanță acceptată, cu AnyDesk (EV-000006).",
            DeclaredIsolation.Doubt(isolated, [Download("server.example"), Session("da")]));
        Assert.Contains("o sesiune de la distanță acceptată", DeclaredIsolation.Doubt(isolated, [Session("da", fields: false)]));   // a reopened case
        Assert.StartsWith("Stațiile sunt declarate izolate", DeclaredIsolation.Doubt(Info(NetworkCategory.StandalonePc, systems: ["A", "B"]), [Session("da")]));
    }

    [Fact]
    public void Nothing_is_said_without_a_declaration_or_for_what_stays_inside()
    {
        TimelineEvent[] outside = [Download("server.example"), Session("da")];
        Assert.Equal("", DeclaredIsolation.Doubt(Info(NetworkCategory.Connected), outside));
        Assert.Equal("", DeclaredIsolation.Doubt(Info(NetworkCategory.Unspecified), outside));
        Assert.Equal("", DeclaredIsolation.Doubt(Info(NetworkCategory.AirGappedNetwork, provisional: true), outside));   // filled in by the application, declared by nobody
        TimelineEvent[] inside = [Download("intranet"), Download("server.local"), Download("10.0.0.7"), Download(""), Download("fisiere.unitate.ro"), Session("nu"), Session("nu", fields: false)];
        Assert.Equal("", DeclaredIsolation.Doubt(Info(NetworkCategory.AirGappedNetwork, host: "pc1.unitate.ro"), inside));
    }

    [Fact]
    public void The_demonstration_says_on_page_one_that_the_isolated_station_was_not_isolated()
    {
        Assert.Equal((NetworkCategory.AirGappedNetwork, ClassificationLevel.Unclassified), (demo.Result.Case.Info.Scope.Network, demo.Result.Case.Info.Scope.Classification));
        var doubt = DeclaredIsolation.Doubt(demo.Result.Case.Info, demo.Result.Timeline);
        Assert.StartsWith("Stația este declarată izolată, dar probele arată ", doubt);
        foreach (var part in new[] { $"o descărcare de pe „{DemoStory.Domain}”", "o sesiune de la distanță acceptată, cu AnyDesk", $"5 conexiuni permise către adresa {DemoStory.Address}" }) Assert.Contains(part, doubt);
        Assert.Contains("Stația este declarată izolată, dar probele arată", Page1);
    }

    // ---- the grave findings of page 1 (T5-10, T4-18) ----

    [Fact]
    public void The_number_announced_is_the_number_shown_and_the_order_is_that_of_time()
    {
        var chain = One("INCIDENT-CHAIN");
        var summary = InvestigationReportText.Summarize(demo.Result, ReportIntegrity.Check(demo.Result));
        var grave = demo.Result.Findings.Where(f => f.Severity >= Severity.High).ToList();
        Assert.Equal(grave.Count, summary.NamedFindings.Count + 1);
        var times = summary.NamedFindings.Select(id => demo.Result.Findings.Single(f => f.FindingId == id).FirstSeenUtc!.Value).ToList();
        Assert.Equal(times.Order(), times);
        // four findings of high severity and the chain; the disguised name of the program is told by a finding of its own, which is not a step of the chain
        Assert.Equal($"A cincea constatare gravă, {chain.FindingId}, leagă între ele mai multe constatări: arată că s-au petrecut una după alta.", summary.SeriousMore);
        Assert.Contains(summary.SeriousMore, Page1);
    }

    [Fact]
    public void What_the_list_leaves_out_is_counted_by_kind()
    {
        Finding F(int n, string title, string rule = "R", List<string>? related = null) => new() { FindingId = $"F-{n}", RuleId = rule, Title = title, Description = "d", Severity = Severity.High, RelatedFindingIds = related ?? [] };
        var told = Enumerable.Range(1, 5).Select(n => F(n, "t" + n)).ToList();
        Assert.Equal("", InvestigationReportText.GraveLeftOut(told, told));
        var chain = F(9, "lanț", "INCIDENT-CHAIN", ["F-1", "F-2"]);
        Assert.Equal("A șasea constatare gravă, F-9, leagă între ele mai multe constatări: arată că s-au petrecut una după alta.", InvestigationReportText.GraveLeftOut([.. told, chain], told));
        Assert.Equal("Din cele 9 constatări grave, aici sunt 5. Celelalte 4 sunt în secțiunile de mai jos: una care leagă între ele constatări petrecute una după alta (F-9), 2 la fel cu cele de aici, în alt loc și 1 de alt fel.",
            InvestigationReportText.GraveLeftOut([.. told, chain, F(6, "t1"), F(7, "t1"), F(8, "altul")], told));
        Assert.Equal("Din cele 6 constatări grave, aici sunt 5. Cealaltă este în secțiunile de mai jos: 1 de alt fel.", InvestigationReportText.GraveLeftOut([.. told, F(8, "altul")], told));
    }

    // ---- the head of a group (T5-12) ----

    [Fact]
    public void The_finding_printed_in_full_is_the_step_of_the_incident_or_the_one_with_the_most_traces()
    {
        Finding F(string id, int traces) => new() { FindingId = id, RuleId = "R", Title = "t", Description = "d", Severity = Severity.Low, ClassificationReason = "r", SupportingEvidence = Enumerable.Range(0, traces).Select(n => new EvidenceRef("EV-1", "l" + n, "")).ToList() };
        var byTraces = Assert.Single(InvestigationReportText.GroupFindings([F("F-1", 1), F("F-2", 3), F("F-3", 3)]));
        Assert.Equal("F-2", byTraces.Lead.FindingId);
        Assert.Equal(["F-2", "F-1", "F-3"], byTraces.Members.Select(m => m.FindingId));
        var chain = new Finding { FindingId = "F-9", RuleId = "INCIDENT-CHAIN", Title = "l", Description = "d", Severity = Severity.High, RelatedFindingIds = ["F-1"] };
        Assert.Equal("F-1", InvestigationReportText.GroupFindings([F("F-1", 1), F("F-2", 3), chain]).Single(g => g.Members.Count == 2).Lead.FindingId);
    }

    // ---- words of the report (T5-17, 18, 23, 28, 29) ----

    [Fact]
    public void An_edition_without_the_AI_module_does_not_speak_of_an_AI_analysis()
    {
        Assert.DoesNotContain("Analiză AI", demo.PdfText);
        Assert.Contains("nerulată", Assert.Single(AiValidationText.Lines(demo.Result.Case.Root, null!)).Text);   // the module is beside the tests
    }

    [Fact]
    public void The_deleted_trace_is_named_and_a_result_is_not_said_twice()
    {
        var deleted = Assert.Single(demo.Result.AntiForensics, a => a.Id == "AF06").Reason;
        Assert.Matches(@"^1 fișier \.pf șters \(jurnal USN\): SITUATIE_LUNARA\.PDF\.EXE-\w+\.pf, ", deleted);
        Assert.DoesNotContain("Nedeterminat:", demo.PdfText);
        Assert.DoesNotContain("copie cu reg save", demo.PdfText);
        Assert.DoesNotContain("(vezi A11)", demo.PdfText);
        Assert.DoesNotContain("vederea unită", demo.PdfText);
        Assert.DoesNotContain("încă neverificată", demo.PdfText);
    }

    [Fact]
    public void A_name_coded_by_Windows_stands_beside_its_readable_form()
    {
        const string key = @"NTUSER\Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count\";
        Assert.Equal(key + @"R:\Fvghngvr_yhanen.cqs.rkr (nume codat de Windows; decodat: E:\Situatie_lunara.pdf.exe)", InvestigationReportText.ShownLocator(key + @"R:\Fvghngvr_yhanen.cqs.rkr"));
        Assert.Equal(@"SYSTEM\MountedDevices, valoarea \DosDevices\E:", InvestigationReportText.ShownLocator(@"SYSTEM\MountedDevices, valoarea \DosDevices\E:"));
    }

    [Fact]
    public void The_programs_of_the_demonstration_have_their_own_numbers_and_name_their_parent()
    {
        var starts = demo.Result.Timeline.Where(e => e.EventId == "4688").ToList();
        Assert.Equal(starts.Count, starts.Select(e => e.Fields["NewProcessId"]).Distinct().Count());
        foreach (var child in starts)
            if (starts.SingleOrDefault(e => e.Path == child.Fields["ParentProcessName"]) is { } parent)
                Assert.Equal(parent.Fields["NewProcessId"], child.Fields["ProcessId"]);
        Assert.All(demo.Result.Timeline.Where(e => e.Source.StartsWith("EventLog:", StringComparison.Ordinal)), e => Assert.NotEqual("", e.Fields.GetValueOrDefault("_xLevel", "")));
        Assert.Contains("„Cazuri recente”", DemoPackage.Note);
    }
}
