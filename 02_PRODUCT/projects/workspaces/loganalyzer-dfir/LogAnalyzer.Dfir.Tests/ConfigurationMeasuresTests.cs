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
        Assert.StartsWith(ConfigurationSteps.Gate, todo);
        foreach (var part in new[] { "AutoAdminLogon = 0", "ștergeți valoarea DefaultPassword", "schimbați parola", "Face:" }) Assert.Contains(part, todo);
        Assert.Contains(f.RecommendedNextSteps, s => s.StartsWith("După remediere") && s.Contains("AutoAdminLogon") && !s.Contains("/v DefaultPassword"));
    }

    /// <summary>
    /// Tester P3-16: the title of the finding said „copie din fișierul SYSTEM, nu starea de la colectare” and its limit „Valoarea este starea din hive la colectare”; „Ora afișată este…” stood under
    /// „oră necunoscută”; and the sentence for the owner was „Windows nu are cerută explicit protecția procesului de securitate lsass (LSA)”.
    /// </summary>
    [Fact]
    public void The_missing_protection_of_LSA_is_told_in_plain_words_and_a_copied_hive_as_a_copy()
    {
        static Finding Of(string origin, DateTimeOffset? written)
        {
            var hive = new ConfigHive { Hive = "SYSTEM", EvidenceId = "EV-000020", Sha256 = new string('a', 64), Origin = origin };
            hive.Values[ConfigurationAudit.Lsa(hive.ControlSet).Locator] = new ConfigValue(null, written);
            return Assert.Single(ConfigurationAudit.Evaluate([hive], "LAB-PC", () => "F-1").Findings, f => f.RuleId == ConfigurationAudit.RuleLsa);
        }
        var copy = Of("fișierul SYSTEM, proba EV-000020", null);
        Assert.Equal("Pe calculatorul LAB-PC, setarea care apără parolele din memorie (protecția LSA, RunAsPPL) nu este scrisă în registru; Windows 11 o poate porni singur, deci nu se știe dacă este oprită.",
            LogAnalyzer.Dfir.Language.PlainStory.Tell(copy, null, TimeZoneInfo.Utc));
        Assert.Contains(copy.Limitations, l => l == "Valoarea este cea din fișierul SYSTEM, proba EV-000020 (stația poate avea azi altă valoare).");
        Assert.DoesNotContain(copy.Limitations, l => l.Contains("la colectare", StringComparison.Ordinal) || l.Contains("Ora afișată", StringComparison.Ordinal));

        var live = Of("", new DateTimeOffset(2026, 11, 3, 9, 0, 0, TimeSpan.Zero));
        Assert.Contains(live.Limitations, l => l == "Valoarea este starea din hive la colectare.");
        Assert.Contains(live.Limitations, l => l.StartsWith("Ora afișată este ultima scriere a cheii", StringComparison.Ordinal));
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
