using System;
using System.Collections.Generic;
using System.Linq;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Core.Services.Details;
using LogAnalyzer.Dfir.Privacy;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    /// <summary>Wave 12 N2: what is shared with others (STIX, MISP) and what the detail of an event says never show the password of a command.</summary>
    public class SecretsInSharedFilesTests
    {
        private const string Password = "Wq7TopSecret", Command = @"net use \\10.0.0.5\c$ Wq7TopSecret /user:LAB\user";

        private static List<DetectedIssue> Alerts(string command) => [new() { Title = "Conectare: " + command, Explanation = "S-a rulat: " + command, Severity = "High" }];

        private static int Count(string text, string part) => (text.Length - text.Replace(part, "").Length) / part.Length;

        [Fact]
        public void The_shared_files_hide_the_password_of_a_command_and_say_it_once()
        {
            List<IocItem> iocs = [new() { Type = IocType.URL, Value = "https://user:Wq7TopSecret@10.0.0.5/x" }];
            foreach (var text in new[] { StixMispExportService.BuildStix21(Alerts(Command), iocs), StixMispExportService.BuildMispJson(Alerts(Command), iocs, "operator") }.Select(System.Text.RegularExpressions.Regex.Unescape))
            {
                Assert.DoesNotContain(Password, text);
                Assert.Contains(SecretMask.Hidden + @" /user:LAB\user", text);      // whose password it was stays readable
                Assert.Contains("https://user:" + SecretMask.Hidden + "@10.0.0.5/x", text);
                Assert.Equal(1, Count(text, SecretMask.Notice));
            }
        }

        [Fact]
        public void A_shared_file_without_a_password_says_nothing_about_passwords()
        {
            var alerts = Alerts("notepad.exe a.txt");
            Assert.DoesNotContain("Parolele", System.Text.RegularExpressions.Regex.Unescape(StixMispExportService.BuildStix21(alerts, [])));
            Assert.DoesNotContain("Parolele", System.Text.RegularExpressions.Regex.Unescape(StixMispExportService.BuildMispJson(alerts, [], "operator")));
        }

        [Theory]
        [InlineData(4688, "CommandLine")]
        [InlineData(7045, "ImagePath")]
        public void The_meaning_of_an_event_hides_the_password(int id, string field)
        {
            var data = new Dictionary<string, string> { [field] = Command, ["NewProcessName"] = @"C:\Windows\System32\net.exe", ["ServiceName"] = "s" };
            var said = new List<string>();
            EventMeaning.Explain(id, "", data, said);
            Assert.DoesNotContain(said, s => s.Contains(Password));
            Assert.Contains(said, s => s.Contains(SecretMask.Hidden + @" /user:LAB\user"));
            Assert.Equal(Command, data[field]);
        }
    }
}
