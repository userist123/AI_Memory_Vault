using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Every configuration finding says what to do, who does it and how it is checked again.</summary>
public class ConfigurationMeasuresTests
{
    private static List<Finding> Run(params (ConfigProbe Probe, string? Data)[] values)
    {
        var hive = new ConfigHive { Hive = "SOFTWARE", EvidenceId = "EV-1", Sha256 = new string('a', 64) };
        foreach (var (p, d) in values) hive.Values[p.Locator] = new ConfigValue(d, null);
        int n = 0;
        return ConfigurationAudit.Evaluate([hive], "PC", () => $"F-{++n}").Findings;
    }

    [Fact]
    public void Autologon_with_a_stored_password_says_to_turn_it_off_delete_it_and_change_the_password()
    {
        var f = Assert.Single(Run((ConfigurationAudit.AutoAdminLogon, "1"), (ConfigurationAudit.DefaultUserName, "user"), (ConfigurationAudit.DefaultPassword, ConfigurationAudit.SecretPresent)));
        var todo = OwnerActions.For(f);
        foreach (var part in new[] { "AutoAdminLogon = 0", "ștergeți valoarea DefaultPassword", "schimbați parola", "Face:" }) Assert.Contains(part, todo);
        Assert.Contains(f.RecommendedNextSteps, s => s.StartsWith("După remediere") && s.Contains("AutoAdminLogon") && !s.Contains("/v DefaultPassword"));
    }

    [Fact]
    public void A_single_data_volume_and_several_are_told_in_whole_sentences()
    {
        static TimelineEvent Volume(string letter) => new()
        {
            Time = Timestamp.FromUtc(new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), "raw", "test"), Summary = "x", Source = BitLockerAudit.Source, EvidenceId = "EV-1", Locator = "BitLocker[" + letter + "]",
            Fields = new(StringComparer.OrdinalIgnoreCase) { ["DriveLetter"] = letter, ["ProtectionStatus"] = "0", ["VolumeType"] = "1", ["IsOsVolume"] = "nu" },
        };
        var one = Assert.Single(BitLockerAudit.Evaluate([Volume("D:")], "PC", () => "F-1").Findings);
        Assert.Equal("Windows nu protejează prin BitLocker discul de date D:", one.PlainWhat);
        Assert.StartsWith("Volumul de date D: are", one.Description);
        Assert.Contains("Face:", OwnerActions.For(one));
        var two = Assert.Single(BitLockerAudit.Evaluate([Volume("D:"), Volume("E:")], "PC", () => "F-1").Findings);
        Assert.Equal("Windows nu protejează prin BitLocker discurile de date D: și E:", two.PlainWhat);
    }
}
