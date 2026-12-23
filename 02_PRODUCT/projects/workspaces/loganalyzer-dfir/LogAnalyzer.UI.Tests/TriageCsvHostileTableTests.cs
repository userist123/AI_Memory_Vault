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
        var said = ForensicEventKnowledgeService.GetAssessment(e);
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

    [Theory]
    [InlineData("2026-12-22 15:15:04", "2026-12-22 13:15:04")]
    [InlineData("2026-07-22 15:15:04", "2026-07-22 12:15:04")]
    [InlineData("2026-10-25 03:30:00", "2026-10-25 00:30:00")]   // made twice in autumn: the first one
    [InlineData("2026-03-29 03:30:00", "2026-03-29 01:30:00")]   // skipped in spring: moved forward
    [InlineData("2026-12-22T15:15:04Z", "2026-12-22 15:15:04")]
    public async Task A_time_without_a_zone_is_the_clock_of_Romania(string written, string utc)
    {
        var (rows, report) = await Read($"Level,Date and Time,Source,Event ID\nx,{written},s,1\n");
        Assert.Equal(DateTime.Parse(utc, System.Globalization.CultureInfo.InvariantCulture), Assert.Single(rows).TimeCreated);
        Assert.Equal(written.EndsWith('Z') ? 0 : 1, report.Notes.Count(n => n.Contains("ca oră a României")));
    }

    [Theory]
    [InlineData("{\"\"EventData\"\":\"\"\"\"}")]
    [InlineData("{\"\"EventData\"\":null}")]
    [InlineData("{\"\"EventData\"\":[]}")]
    [InlineData("{\"\"EventData\"\":7}")]
    [InlineData("[]")]
    [InlineData("7")]
    [InlineData("\"\"text\"\"")]
    [InlineData("{\"\"EventData\"\":{\"\"Data\"\":[{\"\"@Name\"\":\"\"a\"\",\"\"#text\"\":\"\"\\ud800\"\"}]}}")]
    public async Task A_payload_without_fields_stops_nothing(string payload)
    {
        const string header = "TimeCreated,EventId,Level,Provider,Computer,Payload\n";
        var (rows, report) = await Read(header + "2026-04-13 10:00:00,1,Info,p,LAB-PC,\n2026-04-13 10:00:01,2,Info,p,LAB-PC,\"" + payload + "\"\n2026-04-13 10:00:02,3,Info,p,LAB-PC,\n");
        Assert.Equal(new[] { 1, 2, 3 }, rows.Select(r => r.EventId));
        Assert.Null(report.Problem("a.csv"));
    }

    [Theory]
    [InlineData("TaskName,Actions\nupd,\"{0}\"\n", "cmd.exe /c rem </Action> & vssadmin delete shadows /all /quiet", "Action")]
    [InlineData("User,Command\nuser,\"{0}\"\n", "<#</Command>#> vssadmin delete shadows /all /quiet", "Command")]
    public async Task A_cell_cannot_hide_its_end_from_the_rules(string table, string command, string field)
    {
        var row = Assert.Single((await Read(string.Format(table, command))).Rows);
        var plain = Assert.Single((await Read(string.Format(table, command.Replace($"</{field}>", "")))).Rows);
        Assert.Equal(command, EventFields.Xml(row.XmlData, field));
        Assert.Equal("Critical", plain.PotentialCriticality);
        Assert.Equal(plain.PotentialCriticality, row.PotentialCriticality);
    }

    [Theory]
    [InlineData("LogAlways")]
    [InlineData("0")]
    public async Task Level_zero_is_information_as_for_an_evtx(string level)
    {
        var (rows, _) = await Read($"TimeCreated,EventId,Level,Provider,Computer,Payload\n2026-04-13 10:00:00,1,{level},p,LAB-PC,\n");
        Assert.Equal("Information", Assert.Single(rows).Level);
    }

    [Fact]
    public async Task A_refusal_names_what_is_wrong_and_the_known_tables_are_a_separate_text()
    {
        var (_, report) = await Read("a,b\n1,2\n");
        Assert.Equal("a.csv (CSV): nu recunosc coloanele. Găsite: a, b.", report.Problem("a.csv"));
        Assert.True(report.UnknownColumns);
        Assert.Contains("procese (", CsvImportReport.KnownTables);
    }

    [Fact]
    public async Task The_column_Mesaj_is_the_message_of_the_event()
    {
        var (rows, _) = await Read("Nivel;Data și ora;Sursă;ID eveniment;Mesaj\nInformații;13.04.2026 10:11:12;s;1;Serviciul a pornit.\n");
        Assert.Equal("Serviciul a pornit.", Assert.Single(rows).Message);
    }

    [Fact]
    public async Task The_lines_a_late_quote_swallows_are_each_counted()
    {
        var (rows, report) = await Read("Name,Id,Path\na,1,p\n\"b,2,p\nc,3,p\nd,4,p\ne\",5\nf,6,p\n");
        Assert.Equal(2, rows.Count);
        Assert.Equal(4, report.Misaligned);
    }

    [Fact]
    public async Task A_dot_names_no_station()
    {
        var (rows, _) = await Read("Name,Id,Path,MachineName\na,1,p,.\n");
        Assert.Equal(TriageCsvParser.UnknownStation, Assert.Single(rows).MachineName);
    }

    [Theory]
    [InlineData("3/04/2026 3:15:04 PM", 1)]
    [InlineData("3/24/2026 3:15:04 PM", 0)]
    public async Task A_month_decided_only_by_AM_PM_is_said(string written, int said)
    {
        var (rows, report) = await Read($"Level,Date and Time,Source,Event ID\nx,{written},s,1\n");
        Assert.Equal(3, Assert.Single(rows).TimeCreated.Month);
        Assert.Equal(said, report.Notes.Count(n => n.Contains("lună/zi/an")));
    }

    [Fact]
    public async Task The_administrators_file_of_our_collector_says_administrator()
    {
        var row = Assert.Single((await Read("Name,SID,PrincipalSource\nLAB-PC\\user,S-1-5-21-1-2-3-1001,Local\n", "LAB-PC_LocalAdmins.csv")).Rows);
        Assert.Contains("[Membru al grupului administratorilor]", row.Message);
        Assert.Contains("drepturi depline", Told(row));
    }
}
