using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>Planner #14 E1: every rule the configuration, host, persistence, defender, log, account, credential and remote families can emit has a "Ce faci" sentence or an intended fallback.</summary>
public sealed class OwnerActionsTests
{
    // the ids the code emits in the families named by the brief (constants in ConfigurationAudit, LocalSecurityAudit, HostsFileRules and the live, persistence, defender, log, account, credential, remote rules)
    private static readonly string[] Emitted =
    [
        ConfigurationAudit.RuleUac, ConfigurationAudit.RuleUacPrompt, ConfigurationAudit.RuleSmb1, ConfigurationAudit.RuleWdigest, ConfigurationAudit.RuleLsa,
        ConfigurationAudit.RuleDefenderOff, ConfigurationAudit.RuleDefenderExcl, ConfigurationAudit.RuleRdpNla,
        ConfigurationAudit.RuleFirewallOff, ConfigurationAudit.RuleRemoteRegistry, ConfigurationAudit.RuleAutologon, ConfigurationAudit.RuleTokenFilter, ConfigurationAudit.RuleAlwaysInstall,
        ConfigurationAudit.RuleSmbSigning, "SVC-UNQUOTED-PATH", ConfigurationAudit.RuleOsEol, ConfigurationAudit.RulePsv2, ConfigurationAudit.RuleOsInsider, WindowsUpdateAudit.Rule, BitLockerAudit.Rule,
        LocalSecurityAudit.RuleProcess, LocalSecurityAudit.RuleLogon, LocalSecurityAudit.RuleCredVal, LocalSecurityAudit.RuleGuest, LocalSecurityAudit.RuleExtraAdmins,
        LocalSecurityAudit.RuleNoPasswordRequired, LocalSecurityAudit.RulePasswordNeverExpires, LocalSecurityAudit.RuleBuiltinAdminEnabled,
        "PS-HISTORY-SUSPICIOUS", "HOSTS-REDIRECT", "HOSTS-SECURITY-DOMAIN", "LIVE-WMI-SUBSCRIPTION", "LIVE-STARTUP-FILE", "LIVE-STARTUP-LNK",
        "LIVE-UNSIGNED-USERPATH", "LIVE-UNSIGNED-USERPATH-NET", "LIVE-TASK-USERPATH", "LIVE-AUTORUN-USERPATH", "LIVE-SERVICE-USERPATH",
        "PERSIST-IFEO-DEBUGGER", "PERSIST-RUNKEY-USERPATH", "PERSIST-SERVICE-CONFIG", "PERSIST-SERVICE-USERPATH", "PERSIST-STARTUP-FOLDER", "PERSIST-TASK",
        "PERSIST-TASK-CACHE-MISMATCH", "PERSIST-TASK-CONFIG", "PERSIST-TASK-NO-SD", "PERSIST-TASK-NO-XML", "PERSIST-WINLOGON", "PERSIST-WMI",
        "DEF-TAMPER", "DEF-DETECTION", "DEF-HISTORY-ONLY", "DRIVER-KNOWN-VULNERABLE", "DRIVER-KNOWN-MALICIOUS", "DRIVER-KNOWN-DUAL-USE", "LOG-TAMPER", "LOG-GAP",
        "ACCOUNT-ADDED-PRIVILEGED-GROUP", "ACCOUNT-CREATED", "ACCOUNT-CREATED-THEN-USED", "CRED-BRUTEFORCE", "CRED-SPRAY",
        "REMOTE-PSEXEC", "REMOTE-RDP-INTERNAL", "REMOTE-RDP-PUBLIC", "REMOTE-SSH", "REMOTE-TOOL-EXECUTED", "REMOTE-TOOL-PRESENT", "REMOTE-WINRM",
    ];

    private static Finding Fin(string rule) => new() { FindingId = "F-1", RuleId = rule, Title = "t", Description = "d" };

    [Fact]
    public void Every_emitted_rule_of_the_named_families_has_a_table_sentence_and_the_general_one_is_the_fallback()
    {
        foreach (var id in Emitted)
        {
            var s = OwnerActions.ForRule(id);
            Assert.True(s is { Length: > 10 }, $"{id} has no Ce faci sentence");
            Assert.NotEqual(OwnerActions.Fallback, s);
        }
        Assert.Null(OwnerActions.ForRule("UNKNOWN-RULE-X"));
        Assert.Equal("Verificați constatarea cu pașii „Cum verificați” și decideți dacă a fost o acțiune autorizată.", OwnerActions.Fallback);
        Assert.Equal(OwnerActions.Fallback, OwnerActions.For(Fin("UNKNOWN-RULE-X")));
    }

    [Fact]
    public void Exact_ids_beat_prefixes_and_a_prefix_covers_an_unlisted_id_and_sentences_are_sentences_without_verdict_words()
    {
        Assert.StartsWith(ConfigurationSteps.Gate + "aflați cine a schimbat setarea", OwnerActions.ForRule("CFG-UAC-NOPROMPT"));
        Assert.Contains("apoi readuceți la nivelul implicit setarea Control cont utilizator", OwnerActions.ForRule("CFG-UAC-NOPROMPT"));
        Assert.Contains("auditpol /set", OwnerActions.ForRule("CFG-AUDIT-NEW-SUBCATEGORY"));
        Assert.NotNull(OwnerActions.ForRule("CRED-NEW"));
        foreach (var s in Emitted.Select(i => OwnerActions.ForRule(i)!).Append(OwnerActions.Fallback))
        {
            Assert.EndsWith(".", s);
            Assert.DoesNotContain("conform", s, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("ş", s, StringComparison.Ordinal);   // cedilla forms are wrong; comma-below only
            Assert.DoesNotContain("ţ", s, StringComparison.Ordinal);
        }
    }

    private static readonly System.Text.RegularExpressions.Regex Change = new(
        @"(?<!\b[Nn]u )(?<!\bnu îl )(?<!\bnu o )\b(ștergeți|mutați|opriți|porniți|reporniți|dezactivați|activați|setați|schimbați|scoateți|instalați|readuceți|treceți|blocați|izolați|cereți semnarea|faceți parola|să pună)\b",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Every sentence of the table, by its rule or its prefix.</summary>
    private static List<(string Rule, string Text)> Table()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(ShippedData.ReadEmbedded("owner_actions.json"));
        return new[] { "exact", "prefix" }.SelectMany(p => doc.RootElement.GetProperty(p).EnumerateObject().Select(x => (x.Name, x.Value.GetString()!)).ToList()).ToList();
    }

    /// <summary>Tester P3-10: „Ștergeți rândul din fișierul hosts” and „reporniți calculatorul” were said to the owner of an examined station as the first thing to do; what had to be kept came after.</summary>
    [Fact]
    public void A_step_that_changes_the_station_waits_for_the_specialist_and_says_first_what_to_check_or_save()
    {
        // it cuts a program that may be stealing data from the network and changes nothing else; and an advice for the day when the people change
        string[] free = ["LIVE-UNSIGNED-USERPATH-NET", "CFG-PASSWORD-NEVER-EXPIRES"];
        var changing = Table().Where(x => Change.IsMatch(x.Text) && !free.Contains(x.Rule)).ToList();
        Assert.True(changing.Count >= 45, changing.Count.ToString());
        Assert.All(changing, x => Assert.StartsWith(ConfigurationSteps.Gate, x.Text));
        // what is checked, noted or copied stands before the first change; a password that everybody can read and one that is being guessed wait for nothing more
        foreach (var (rule, text) in changing.Where(x => x.Rule is not ("CFG-AUTOLOGON" or "CRED-*")))
        {
            string after = text[ConfigurationSteps.Gate.Length..], before = after[..Change.Match(after).Index];
            Assert.True(System.Text.RegularExpressions.Regex.IsMatch(before, "^(verificați|aflați|notați|deschideți) "), $"{rule}: {after}");
        }
        Assert.Contains("să îl opriți și anunțați un specialist", OwnerActions.ForRule("LIVE-UNSIGNED-USERPATH-NET"));
    }

    [Fact]
    public void The_steps_of_a_configuration_finding_have_no_check_that_comes_after_the_change()
    {
        foreach (var rule in Emitted.Where(r => r.StartsWith("CFG-", StringComparison.Ordinal) || r.StartsWith("HOSTS-", StringComparison.Ordinal) || r == "SVC-UNQUOTED-PATH"))
        {
            var steps = ConfigurationSteps.For(rule, "faceți o nouă colectare.");
            Assert.Equal(2, steps.Count);
            Assert.StartsWith(OwnerActions.ForRule(rule), steps[0]);
            Assert.EndsWith("Face: administratorul calculatorului.", steps[0]);
            Assert.StartsWith("După remediere, verificați din nou: ", steps[1]);
            // its checks are in its own sentence, not in the general one of the family
            Assert.NotEqual(OwnerActions.ForRule("CFG-X-NEW"), OwnerActions.ForRule(rule));
        }
    }

    [Fact]
    public void The_findings_own_first_step_is_used_before_the_table()
    {
        var f = Fin("CFG-SMB1");
        Assert.Equal(OwnerActions.ForRule("CFG-SMB1"), OwnerActions.For(f));
        f.RecommendedNextSteps.AddRange(["Primul pas.", "Al doilea."]);
        Assert.Equal("Primul pas.", OwnerActions.For(f));
    }
}
