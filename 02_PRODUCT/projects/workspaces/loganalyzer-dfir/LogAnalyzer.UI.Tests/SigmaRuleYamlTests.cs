using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Xml.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Dfir.Detection;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Infrastructure.Engines;
using Xunit;
using static LogAnalyzer.UI.Tests.WindowsEvents;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>The YAML of a built-in rule says what the program does: the rules on Windows logs, given to the Sigma evaluator of the full investigation, match the same events.</summary>
    public class SigmaRuleYamlTests
    {
        private static TimelineEvent Row(ParsedEvent e, int number)
        {
            var xml = XElement.Parse(e.XmlData!);
            return new TimelineEvent
            {
                Time = Timestamp.FromUtc(e.TimeCreated, e.TimeCreated.ToString("o"), "test"), EvidenceId = "E1", Locator = $"EventRecordID={number}", EventId = e.EventId.ToString(), Host = Host, Provider = e.ProviderName!,
                Source = "EventLog:" + xml.Descendants().First(x => x.Name.LocalName == "Channel").Value, Summary = "",
                Fields = xml.Descendants().Where(x => x.Name.LocalName == "Data" && x.Attribute("Name") is not null).ToDictionary(x => x.Attribute("Name")!.Value, x => x.Value),
            };
        }

        private static string Encoded(string text) => Convert.ToBase64String(Encoding.Unicode.GetBytes(text));

        [Fact]
        public void The_yaml_of_a_rule_and_the_program_match_the_same_events()
        {
            const string shell = @"C:\Windows\System32\WindowsPowerShell\v1.0\powershell.exe", vss = @"C:\Windows\System32\vssadmin.exe", lsass = @"\Device\HarddiskVolume3\Windows\System32\lsass.exe";
            var events = OrdinaryCommands.All.Select(c => Started(OrdinaryCommands.ImageOf(c.Line), c.Line, OrdinaryCommands.Full(c.Parent))).Concat(
            [
                Started(shell, "powershell.exe -NoProfile -enc " + Encoded("Get-Date")), Started(shell, "powershell -e " + Encoded("whoami /all")), Started(shell, "powershell.exe -File C:\\Scripturi\\a.ps1 -enc QUJDREVGR0g="),
                Started(shell, "powershell.exe -ExecutionPolicy Bypass -File C:\\Scripturi\\a.ps1"), Started(vss, "vssadmin delete shadows /all /quiet"), Started(vss, "vssadmin.exe Delete Shadows /For=C: /Oldest"),
                Started(vss, "vssadmin delete shadows /shadow={00000000-0000-0000-0000-000000000001}"), Started(vss, "vssadmin list shadows"), Started(@"C:\Windows\System32\notepad.exe", "notepad.exe \"vssadmin delete shadows.txt\""),
                LogCleared(1102, "Security"), LogCleared(104, "Application"), LoggedOn("ana", 2),
                FileAccessed(lsass, "0x1010", process: @"C:\Users\Public\a.exe", type: "Process"), FileAccessed(lsass, "0x1000", process: @"C:\Users\Public\a.exe", type: "Process"),
                FileAccessed(lsass, "0x1fffff", id: 4656, process: @"C:\Users\ana\AppData\Local\Temp\b.exe", type: "Process"), FileAccessed(lsass, "0x1010", process: @"C:\Windows\System32\svchost.exe", type: "Process"),
                FileAccessed(lsass, "0x1010", process: @"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe", type: "Process"), FileAccessed(@"D:\Kit\lsass.exe", "0x10", process: @"C:\Users\Public\a.exe"),
            ]).ToList();
            var rows = events.Select(Row).ToList();
            var rules = new SigmaRuleEngine().Rules.Where(r => r.YamlContent.Contains("product: windows")).ToList();
            Assert.Equal(4, rules.Count);
            foreach (var rule in rules)
            {
                var program = Enumerable.Range(0, events.Count).Where(i => rule.MatchPredicate(events[i])).ToList();
                var yaml = SigmaLite.Load((rule.Id + ".yml", rule.YamlContent)).Match(rows).Select(m => rows.IndexOf(m.Event)).Order().ToList();
                Assert.NotEmpty(program);
                Assert.True(program.SequenceEqual(yaml), $"{rule.Title}\nprogram: {string.Join(" ", program)}\nyaml: {string.Join(" ", yaml)}");
            }
        }

        [Fact]
        public void A_rule_names_no_file_and_no_technique_it_does_not_have()
        {
            var rules = new SigmaRuleEngine().Rules;
            Assert.Equal(6, rules.Count);
            Assert.All(rules, r => Assert.Equal("", r.FilePath));   // the rules are part of the program: a path would name a file nobody finds
            Assert.All(rules, r => Assert.NotEqual("Critical", r.Severity));
            Assert.All(rules, r => Assert.Contains("title: " + r.Title, r.YamlContent));
            Assert.All(rules, r => Assert.Contains("level: " + r.Severity.ToLowerInvariant(), r.YamlContent));
            Assert.Equal("", rules.Single(r => r.Title.Contains("Driver")).MitreTechnique);   // an unsigned driver in a table is not the use of a technique
        }
    }
}
