using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Wave 8, Y8: the investigation's sentences are true, grammatical and told on one clock.</summary>
public class Y8SentenceTests
{
    private static readonly DateTimeOffset T = new(2026, 11, 11, 8, 43, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Bucharest = TimeZoneInfo.FindSystemTimeZoneById("Europe/Bucharest");

    private static Finding F(string rule, string title, Severity severity = Severity.High, string user = "", Confidence confidence = Confidence.High) => new()
    {
        FindingId = "F-1", RuleId = rule, Title = title, Severity = severity, Classification = Classification.Direct, Confidence = confidence, Description = "", Category = "x",
        User = user, Host = "LAB-PC", FirstSeenUtc = T,
    };

    [Fact]
    public void No_rule_of_the_catalogue_is_announced_by_its_title()
    {
        Assert.All(RuleContracts.All, c =>
        {
            var told = PlainStory.Tell(F(c.RuleId, "Titlu tehnic: obiect", Severity.Medium), null, Bucharest);
            Assert.DoesNotContain("S-a observat", told);
            Assert.DoesNotContain("Titlu tehnic", told);
            Assert.DoesNotContain("{o}", told);
            Assert.DoesNotMatch(@"calculatorul LAB-PC, (A|Un|O|Pe|În|Au|Există) ", told);
        });
    }

    [Fact]
    public void A_program_run_from_a_stick_stands_under_the_account_the_evidence_names()
    {
        var run = F("EXEC-FROM-REMOVABLE", "Program rulat de pe un suport amovibil: Situatie_lunara.pdf.exe", user: "operator.demo");
        Assert.Equal("Pe 11 noiembrie 2026, la ora 10:43, pe calculatorul LAB-PC, utilizatorul cu contul „operator.demo” a rulat de pe un suport amovibil programul „Situatie_lunara.pdf.exe”.",
            PlainStory.Tell(run, null, Bucharest));
        var story = Assert.Single(PeopleStory.Build([run], null, f => PlainStory.Tell(f, null, Bucharest)));
        Assert.Equal(PersonStoryKind.Person, story.Kind);
    }

    [Fact]
    public void A_program_only_seen_on_a_stick_is_not_told_as_run_by_anyone()
    {
        var seen = F("EXEC-FROM-REMOVABLE", "Program de pe un suport amovibil (doar văzut): x.exe", user: "operator.demo", confidence: Confidence.Medium);
        var told = PlainStory.Tell(seen, null, Bucharest);
        Assert.Contains("nu este dovedit că a rulat", told);
        Assert.DoesNotContain("operator.demo", told);
    }

    [Fact]
    public void One_omitted_finding_is_told_in_the_singular() =>
        Assert.Equal("… și încă o constatare, nelistată aici.", new PersonStory("x", PersonStoryKind.Person, [], 0, 1).OmittedLine);
}
