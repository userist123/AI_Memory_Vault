using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Dfir.Language;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>The page „Firul atacului”: an alert stands in one stage, the one its rule or its technique names; the words of its title decide nothing, and an alert without a stage is not lost.</summary>
    public class StorylineStagesTests
    {
        private static DetectedIssue Alert(string technique, string title = "alertă", string severity = "High", string tactic = "") =>
            new() { Title = title, Severity = severity, MitreTechniqueId = technique, MitreTacticName = tactic, Explanation = "text" };
        private static AttackStoryline Story(params DetectedIssue[] alerts) => new AttackStorylineEngine().GenerateStoryline(alerts);
        private static string Stage(DetectedIssue alert) => Regex.Replace(Assert.Single(Story(alert).Nodes).StageName, @"^1\. ", "");

        [Fact]
        public void One_alert_is_one_stage_whatever_words_its_title_has()
        {
            // the old list put this one alert under execution, persistence, privilege escalation and defence evasion
            var story = Story(Alert("T1036.005", "Masquerading: serviciu Windows pornit din alt loc prin PowerShell, cu privilegii"));
            Assert.Equal(1, story.TotalStagesDetected);
            Assert.Contains("Evitarea apărării", Assert.Single(story.Nodes).StageName);
        }

        [Fact]
        public void Failed_logons_are_not_the_point_of_entry()
        {
            var story = Story(Alert("T1110.003", "Autentificări eșuate pe multe conturi, din aceeași sursă"));
            Assert.DoesNotContain("intrare", story.OverallSummary);
            Assert.Contains("credenția", Assert.Single(story.Nodes).StageName);
        }

        [Theory]
        [InlineData("T1105", "Comandă și control")]
        [InlineData("T1071.001", "Comandă și control")]
        [InlineData("T1218.005", "Evitarea apărării")]
        [InlineData("T1055", "Evitarea apărării")]
        [InlineData("T1027", "Evitarea apărării")]
        [InlineData("T1207", "Evitarea apărării")]
        [InlineData("T1134.001", "Escaladarea privilegiilor")]
        [InlineData("T1569.002", "Execuție")]
        [InlineData("T1098", "Persistență")]
        [InlineData("T1558.003", "credenția")]
        [InlineData("T1003.006", "credenția")]
        [InlineData("T1557.001", "credenția")]
        [InlineData("T1021.002", "Mișcare laterală")]
        [InlineData("T1114.003", "Colectare")]
        [InlineData("T1567", "Exfiltrare")]
        [InlineData("T1490", "Impact")]
        public void The_technique_names_the_stage(string technique, string stage) => Assert.Contains(stage, Stage(Alert(technique)));

        [Fact]
        public void The_category_of_a_case_finding_comes_before_the_technique() =>
            Assert.Contains("Mișcare laterală", Stage(Alert("T1078", tactic: RoLabels.Category("Lateral Movement"))));

        [Theory]
        [InlineData("Configurație", "T1548.002", "F-7 · Controlul contului de utilizator (UAC) este dezactivat")]
        [InlineData("Control gap", "T1562.002", "F-8 · Decalaj de control: auditul este configurat, dar evenimentele nu se văd")]
        [InlineData("Air-gap integrity", "T1599", "F-9 · Placă de rețea activă pe o stație izolată")]
        public void A_setting_of_the_station_is_not_a_step_of_an_attack_but_is_named(string category, string technique, string title)
        {
            var story = Story(Alert(technique, title, tactic: RoLabels.Category(category)));
            Assert.Empty(story.Nodes);
            Assert.Contains(title, story.OverallSummary);
            Assert.Equal("NEDETERMINAT", story.RiskLevel);
            Assert.Equal("Nicio etapă de atac grupată", story.IncidentTitle);
        }

        /// <summary>T1-6 (wave 13): what was done with a stick, a device that types by itself and remote access are steps of an attack, also when the finding stands in the category of the media or of the isolated station.</summary>
        [Theory]
        [InlineData("Air-gap integrity", "T1091", "F-1 · Program rulat de pe un suport amovibil", "Acces inițial")]
        [InlineData("Removable media", "T1091", "F-1 · Program rulat de pe un suport amovibil", "Acces inițial")]
        [InlineData("Air-gap integrity", "T1052.001", "F-2 · Comandă de arhivare pe un suport amovibil", "Exfiltrare")]
        [InlineData("Air-gap integrity", "T1200", "F-3 · Dispozitiv care tastează singur", "Acces inițial")]
        [InlineData("Air-gap integrity", "T1219", "F-4 · Unealtă de acces de la distanță", "Comandă și control")]
        public void What_was_done_with_a_medium_or_a_device_is_a_step(string category, string technique, string title, string stage)
        {
            var alert = Alert(technique, title, tactic: RoLabels.Category(category));
            Assert.Contains(stage, Stage(alert));
            Assert.DoesNotContain("nu ține de o etapă", Story(alert).OverallSummary);
        }

        [Fact]
        public void Only_a_setting_is_said_not_to_belong_to_an_attack()
        {
            var setting = Story(Alert("T1548.002", "UAC este dezactivat", tactic: RoLabels.Category("Configurație"))).OverallSummary;
            Assert.Contains("nu ține de o etapă a unui atac (setări ale stației)", setting);
            var unknown = Story(Alert("", "Serviciu nou RunC2 cu privilegii"), Alert("T1599", "Placă de rețea activă", tactic: RoLabels.Category("Air-gap integrity"))).OverallSummary;
            Assert.DoesNotContain("de o etapă a unui atac", unknown);
            Assert.Contains("nu au o etapă cunoscută (pot ține totuși de un atac)", unknown);
        }

        [Theory]
        [InlineData("T1091", "Acces inițial")]
        [InlineData("T1200", "Acces inițial")]
        [InlineData("T1219", "Comandă și control")]
        [InlineData("T1052.001", "Exfiltrare")]
        public void The_matrix_has_a_place_for_media_devices_and_remote_access(string technique, string tactic)
        {
            var map = new MitreMatrixCoverageEngine().GenerateHeatmap([Alert(technique)]);
            Assert.DoesNotContain(map.Columns, c => c.TacticName == "Alte tehnici detectate");
            Assert.Contains(tactic, Assert.Single(map.Columns, c => c.DetectedTechniquesCount > 0).TacticName);
        }

        [Fact]
        public void An_alert_without_a_stage_stands_next_to_the_stages_and_is_not_lost()
        {
            var story = Story(Alert("T1490", "Copii de siguranță șterse"), Alert("", "Serviciu nou RunC2 cu privilegii"), Alert("T9999", "Tehnică necunoscută"));
            Assert.Equal("Copii de siguranță șterse", Assert.Single(story.Nodes).Title);
            Assert.Contains("2 alerte", story.OverallSummary);
            Assert.Contains("Serviciu nou RunC2 cu privilegii", story.OverallSummary);
            Assert.Contains("Tehnică necunoscută", story.OverallSummary);
        }

        [Fact]
        public void The_summary_says_how_many_alerts_a_stage_holds_and_does_not_name_a_model_it_does_not_follow()
        {
            var story = Story(Alert("T1059.001", "Prima"), Alert("T1059.003", "A doua"), Alert("T1204.002", "A treia"));
            Assert.Contains("3 alerte", story.OverallSummary);
            Assert.DoesNotContain("Kill Chain", story.OverallSummary);
        }

        [Fact]
        public void A_storyline_that_was_not_built_says_nothing_critical() => Assert.NotEqual("CRITICĂ", new AttackStoryline().RiskLevel);

        /// <summary>Every technique that a rule of the session analysis or of the live alerts can write has a stage; a new rule must not fall out of the page silently.</summary>
        [Fact]
        public void Every_technique_the_engines_write_has_a_stage()
        {
            var root = AppContext.BaseDirectory;
            while (root is not null && !File.Exists(Path.Combine(root, "LogAnalyzer.sln")) && !Directory.Exists(Path.Combine(root, "LogAnalyzer.Core"))) root = Path.GetDirectoryName(root);
            var sources = new[] { Path.Combine("LogAnalyzer.Core", "Services"), Path.Combine("LogAnalyzer.Infrastructure", "Engines"), Path.Combine("LogAnalyzer.Dfir.Core", "Analysis") }
                .SelectMany(d => Directory.EnumerateFiles(Path.Combine(root!, d), "*.cs", SearchOption.AllDirectories))
                .Where(f => !f.EndsWith("AttackStorylineEngine.cs", StringComparison.Ordinal) && !f.EndsWith("ItemMeaning.cs", StringComparison.Ordinal)
                    && !f.EndsWith("AttackNumbers.cs", StringComparison.Ordinal));   // the descriptions of techniques and their new numbers are no rules
            var ids = sources.SelectMany(f => Regex.Matches(File.ReadAllText(f), "\"(T1\\d{3}(?:\\.\\d{3})?)\"").Select(m => m.Groups[1].Value)).Distinct().Order().ToList();
            Assert.True(ids.Count > 40, $"numai {ids.Count} tehnici găsite în surse");
            ids.AddRange(Directory.EnumerateFiles(Path.Combine(root!, "LogAnalyzer.Dfir.Core", "Rules"), "*.yml", SearchOption.AllDirectories)
                .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"attack\.(t1\d{3}(?:\.\d{3})?)").Select(m => m.Groups[1].Value.ToUpperInvariant())));
            Assert.Equal([], ids.Where(id => Story(Alert(id)).Nodes.Count != 1));
        }
    }
}
