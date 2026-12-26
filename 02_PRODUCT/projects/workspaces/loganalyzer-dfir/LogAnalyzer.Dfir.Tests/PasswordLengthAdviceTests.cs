using System.Text.Json;
using LogAnalyzer.Core.Services.Edition;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Dfir.Windows.Native;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>P01 accepts 12 characters (owner decision); Microsoft's security baseline and STIG ask for 14, and the result says so where it matters.</summary>
public class PasswordLengthAdviceTests
{
    private static ControlReport Report(int minLength) => ControlEvaluator.Evaluate(new StationFacts
    {
        Host = "LAB-PC", Posture = StationPosture.Standalone, IsAdministrator = true,
        PasswordPolicy = new(minLength, TimeSpan.FromDays(42), TimeSpan.Zero, 5, 10, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(10)),
    });

    private static ControlCheck P01(int minLength) => Report(minLength).Checks.Single(c => c.Id == "P01");

    [Theory]
    [InlineData(0, ControlStatus.Neconform, "Parola poate avea 0 caractere; cerut: cel puțin 12. Recomandarea Microsoft (linia de bază de securitate) este 14.")]
    [InlineData(7, ControlStatus.Neconform, "Parola poate avea 7 caractere; cerut: cel puțin 12. Recomandarea Microsoft (linia de bază de securitate) este 14.")]
    [InlineData(11, ControlStatus.DeVerificat, "Parola poate avea 11 caractere; cerut: cel puțin 12. Recomandarea Microsoft (linia de bază de securitate) este 14.")]
    [InlineData(12, ControlStatus.Conform, "Parola trebuie să aibă cel puțin 12 caractere. Minimul cerut este 12; recomandarea Microsoft (linia de bază de securitate) este 14.")]
    [InlineData(13, ControlStatus.Conform, "Parola trebuie să aibă cel puțin 13 caractere. Minimul cerut este 12; recomandarea Microsoft (linia de bază de securitate) este 14.")]
    [InlineData(14, ControlStatus.Conform, "Parola trebuie să aibă cel puțin 14 caractere.")]
    [InlineData(20, ControlStatus.Conform, "Parola trebuie să aibă cel puțin 20 de caractere.")]
    public void The_threshold_stays_and_the_recommendation_is_said_below_it(int minLength, ControlStatus status, string detail)
    {
        var c = P01(minLength);
        Assert.Equal((status, detail), (c.Status, c.Detail));
    }

    [Fact]
    public void The_guide_and_the_stig_list_ask_for_the_same_number_and_neither_takes_twelve_as_enough_for_stig()
    {
        var guide = CheckGuides.For("P01")!;
        Assert.Contains("Conform = cel puțin 12, minimul cerut de aplicație.", guide.Meaning);
        Assert.Contains("WN11-AC-000035 cer 14", guide.Meaning);

        using var doc = JsonDocument.Parse(StigChecklist.Build(Report(12), new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero)));
        var rule = doc.RootElement.GetProperty("stigs")[0].GetProperty("rules").EnumerateArray().Single(x => x.GetProperty("rule_version").GetString() == "WN11-AC-000035");
        Assert.Contains($"{ControlEvaluator.RecommendedPasswordLength} characters", rule.GetProperty("rule_title").GetString());
        Assert.Equal(StigChecklist.NotReviewed, rule.GetProperty("status").GetString());   // the 12 of the application never closes the 14 of the STIG
        Assert.Contains("este 14.", rule.GetProperty("finding_details").GetString());
    }
}
