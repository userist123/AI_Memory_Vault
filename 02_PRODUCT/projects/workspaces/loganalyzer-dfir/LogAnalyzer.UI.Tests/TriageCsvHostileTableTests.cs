using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure.Parsers;
using Xunit;

namespace LogAnalyzer.UI.Tests;

/// <summary>A table prepared by a user of the examined station: it must not stop the import, hide a command, name an administrator or move a time.</summary>
public class TriageCsvHostileTableTests
{
    private static async Task<(List<ParsedEvent> Rows, CsvImportReport Report)> Read(string text, string name = "tabel.csv")
    {
        var dir = Directory.CreateTempSubdirectory("s1csv").FullName;
        try
        {
            var file = Path.Combine(dir, name);
            File.WriteAllText(file, text, new UTF8Encoding(false));
            var report = new CsvImportReport();
            var rows = new List<ParsedEvent>();
            await foreach (var e in new TriageCsvParser().ParseArtifactAsync(file, report, default)) rows.Add(e);
            return (rows, report);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static string Told(ParsedEvent e)
    {
        var said = ForensicEventKnowledgeService.Analyze(e);
        return said.TitleRo + " " + said.ThreatScenarioRo;
    }

    [Theory]
    [InlineData("Name,Enabled,LastLogon,PasswordLastSet,SID,PrincipalSource\nGuest,False,,,S-1-5-21-1-2-3-501,Local\n", "tabel.csv")]
    [InlineData("Name,Enabled,SID,PrincipalSource\nGuest,False,S-1-5-21-1-2-3-501,Local\n", "tabel.csv")]
    [InlineData("Name,SID,PrincipalSource\nGuest,S-1-5-21-1-2-3-501,Local\n", "Users_members.csv")]
    public async Task An_account_is_not_called_administrator_by_a_table_that_does_not_say_it(string text, string name)
    {
        var row = Assert.Single((await Read(text, name)).Rows);
        Assert.DoesNotContain("grupului administratorilor", row.Message);
        Assert.DoesNotContain("drepturi depline", Told(row));
        Assert.DoesNotContain("grupul administratorilor", Told(row));
    }

    [Fact]
    public async Task The_administrators_file_of_our_collector_says_administrator()
    {
        var row = Assert.Single((await Read("Name,SID,PrincipalSource\nLAB-PC\\user,S-1-5-21-1-2-3-1001,Local\n", "LAB-PC_LocalAdmins.csv")).Rows);
        Assert.Contains("[Membru al grupului administratorilor]", row.Message);
        Assert.Contains("drepturi depline", Told(row));
    }
}
