using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Infrastructure.Parsers;
using Xunit;

namespace LogAnalyzer.UI.Tests;

public class TriageCsvByHeaderTests
{
    private static async Task<(List<ParsedEvent> Rows, CsvImportReport Report)> Read(byte[] content, string name = "tabel.csv")
    {
        var dir = Directory.CreateTempSubdirectory("p13csv").FullName;
        try
        {
            var file = Path.Combine(dir, name);
            File.WriteAllBytes(file, content);
            var report = new CsvImportReport();
            var rows = new List<ParsedEvent>();
            await foreach (var e in new TriageCsvParser().ParseArtifactAsync(file, report, default)) rows.Add(e);
            return (rows, report);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static Task<(List<ParsedEvent> Rows, CsvImportReport Report)> Read(string text, string name = "tabel.csv") => Read(Encoding.UTF8.GetBytes(text), name);

    [Fact]
    public async Task A_process_list_is_read_by_the_names_of_its_columns_and_the_station_is_not_the_file_name()
    {
        var (rows, report) = await Read("\"ParentId\",\"Name\",\"Path\",\"Id\"\r\n\"942\",\"app77.exe\",\"C:\\Tools\\app77.exe\",\"5120\"\r\n", "x_Processes.csv");
        var row = Assert.Single(rows);
        Assert.Equal(20107, row.EventId);
        Assert.Contains("PID: 5120 | Nume: app77.exe | Cale: C:\\Tools\\app77.exe", row.Message);
        Assert.Equal("necunoscută", row.MachineName);
        Assert.Null(report.Problem("x_Processes.csv"));
    }

    [Theory]
    [InlineData("#TYPE System.Diagnostics.Process\n\"Name\",\"SI\",\"Handles\",\"Id\",\"Path\"\n\"notepad\",\"1\",\"90\",\"12\",\"C:\\Windows\\notepad.exe\"\n", 20107)]
    [InlineData("\"Image Name\",\"PID\",\"Session Name\",\"Session#\",\"Mem Usage\"\n\"cmd.exe\",\"12\",\"Console\",\"1\",\"3,000 K\"\n", 20107)]
    [InlineData("Status,Name,DisplayName\nRunning,Spooler,Print Spooler\n", 0)]
    [InlineData("\"HostName\",\"TaskName\",\"Status\",\"Task To Run\",\"Run As User\"\n\"LAB-PC\",\"\\x\",\"Ready\",\"cmd.exe /c x\",\"SYSTEM\"\n\"HostName\",\"TaskName\",\"Status\",\"Task To Run\",\"Run As User\"\n", 20103)]
    [InlineData("LocalAddress,LocalPort,RemoteAddress,RemotePort,State,OwningProcess\n10.0.0.1,5000,203.0.113.5,443,Established,44\n", 20108)]
    [InlineData("SourceFilename,ExecutableName,RunCount,LastRun\nA.pf,CMD.EXE,3,2026-01-02 10:00:00\n", 0)]
    [InlineData("ApplicationName,FileKeyLastWriteTimestamp,SHA1,FullPath\nx,2026-01-02 10:00:00,abc,c:\\x.exe\n", 0)]
    [InlineData("ControlSet,CacheEntryPosition,Path,LastModifiedTimeUTC,Executed\n1,0,c:\\x.exe,2026-01-02 10:00:00,NA\n", 0)]
    [InlineData("Name,DisplayName,State,Path,IsSigned,Signer\ndisk,Disk,Running,C:\\d.sys,True,CN=x\n", 20102)]
    [InlineData("Name,SID,PrincipalSource\nLAB-PC\\user,S-1-0-0,Local\n", 20104)]
    [InlineData("Setting,Value\nPreference,\"{\"\"ExclusionPath\"\":[\"\"C:\\\\x\"\"]}\"\n", 20105)]
    public async Task The_known_tables_are_recognised_by_their_header(string text, int id)
    {
        var (rows, report) = await Read(text);
        Assert.Null(report.Problem("a.csv"));
        Assert.Equal(id, rows[0].EventId);
    }

    [Theory]
    [InlineData(";", "Nivel;Data și ora;Sursă;ID eveniment;Categorie activitate", "Informații;13.04.2026 10:11:12;Microsoft-Windows-Security-Auditing;4624;Logon;\"An account was successfully logged on.\nLogon Type: 3\"")]
    [InlineData(",", "Level,Date and Time,Source,Event ID,Task Category", "Information,4/13/2026 10:11:12 AM,Microsoft-Windows-Security-Auditing,4624,Logon,\"An account was successfully logged on.\nLogon Type: 3\"")]
    [InlineData("\t", "Keywords\tDate and Time\tSource\tEvent ID\tTask Category", "Audit Success\t2026-04-13 10:11:12\tMicrosoft-Windows-Security-Auditing\t4624\tLogon\t\"An account was successfully logged on.\nLogon Type: 3\"")]
    public async Task An_event_viewer_export_keeps_id_time_source_and_description(string _, string header, string line)
    {
        var (rows, report) = await Read("﻿" + header + "\r\n" + line + "\r\n");
        var row = Assert.Single(rows);
        Assert.Equal((4624, new DateTime(2026, 4, 13, 10, 11, 12), "Microsoft-Windows-Security-Auditing"), (row.EventId, row.TimeCreated, row.ProviderName));
        Assert.Contains("Logon Type: 3", row.Message);
        Assert.Contains(report.Notes, n => n.Contains("fusul orar"));
        Assert.Null(report.Problem("a.csv"));
    }

    [Fact]
    public async Task EvtxECmd_gives_the_fields_of_the_payload_and_Hayabusa_its_own_level()
    {
        var (rows, _) = await Read("RecordNumber,TimeCreated,EventId,Level,Provider,Computer,MapDescription,Payload\n" +
            "1,2026-04-13 10:11:12.1234567,4688,LogAlways,Microsoft-Windows-Security-Auditing,LAB-PC,Process,\"{\"\"EventData\"\":{\"\"Data\"\":[{\"\"@Name\"\":\"\"NewProcessName\"\",\"\"#text\"\":\"\"C:\\\\a&b.exe\"\"}]}}\"\n");
        Assert.Equal(@"C:\a&b.exe", LogAnalyzer.Core.Services.EventFields.Xml(rows[0].XmlData, "NewProcessName"));
        Assert.Equal("LAB-PC", rows[0].MachineName);

        var (hits, report) = await Read("\"Timestamp\",\"RuleTitle\",\"Level\",\"Computer\",\"Channel\",\"EventID\",\"Details\"\n\"2026-04-13 13:11:12.000 +03:00\",\"Test rule\",\"high\",\"LAB-PC\",\"Sec\",4625,\"x\"\n");
        Assert.Equal((0, "High", new DateTime(2026, 4, 13, 10, 11, 12)), (hits[0].EventId, hits[0].Level, hits[0].TimeCreated));
        Assert.Empty(report.Notes);
    }

    [Fact]
    public async Task An_ambiguous_date_is_decided_by_the_column_or_said_never_guessed()
    {
        const string header = "Level,Date and Time,Source,Event ID\n";
        var (rows, _) = await Read(header + "x,03/04/2026 10:00,s,1\nx,25/04/2026 10:00,s,1\n");
        Assert.Equal(new DateTime(2026, 4, 3, 10, 0, 0), rows[0].TimeCreated);
        var (none, report) = await Read(header + "x,03/04/2026 10:00,s,1\n");
        Assert.Empty(none);
        Assert.Contains("ziua este scrisă înaintea lunii", report.Problem("a.csv"));
    }

    [Theory]
    [InlineData("", "gol")]
    [InlineData("a,b,c\n1,2,3\n", "nu recunosc coloanele. Găsite: a, b, c.")]
    [InlineData("Name,Id,Path\n", "numai antetul")]
    [InlineData("acesta este un text\ncare nu este un tabel\n", "nu recunosc coloanele")]
    public async Task A_file_that_gives_nothing_is_named_with_its_reason(string text, string reason)
    {
        var (rows, report) = await Read(text);
        Assert.Empty(rows);
        Assert.Contains(reason, report.Problem("a.csv"));
    }

    [Fact]
    public async Task Cut_and_misaligned_rows_are_counted()
    {
        var (rows, report) = await Read("Name,Id,Path\na,1,p\nb,2\nc,3,p,q\nd,4,\"never closed\n");
        Assert.Single(rows);
        Assert.Equal((2L, 1L), (report.Misaligned, report.Cut));
        Assert.Contains("1 rând citit, 3 rânduri lăsate deoparte", report.Problem("a.csv"));
    }

    [Fact]
    public async Task The_marks_and_code_pages_of_Excel_are_read_and_a_wrong_mark_is_refused()
    {
        const string text = "Name,Id,Path\nștire,1,p\n";
        Assert.Contains("știre", (await Read(Encoding.Unicode.GetBytes(text))).Rows[0].Message);
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        Assert.Contains("Nume: ã", (await Read(Encoding.GetEncoding(1250).GetBytes("Name,Id,Path\nă,1,p\n"))).Rows[0].Message.Replace('ă', 'ã'));
        var wrong = await Read([0xFF, 0xFE, .. Encoding.UTF8.GetBytes(text)]);
        Assert.Empty(wrong.Rows);
        Assert.NotNull(wrong.Report.Problem("a.csv"));
    }

    [Fact(Timeout = 60000)]
    public async Task Hostile_files_end_in_time_and_say_what_was_left_out()
    {
        await Task.Yield();
        var endless = await Read("Name,Id,Path\n" + new string('x', 30_000_000) + "\nok,1,p\n");
        Assert.Single(endless.Rows);
        Assert.Equal(1, endless.Report.Cut);

        var columns = await Read(new string(',', 1_000_000) + "\n");
        Assert.Contains("antet", columns.Report.Problem("a.csv"));

        var quotes = await Read("Name,Id,Path\nb,2,\"" + string.Concat(Enumerable.Repeat("x\n", 400_000)) + "ok,1,p\n");
        Assert.True(quotes.Report.LeftOut > 100_000);
        Assert.Equal("ok", quotes.Rows[^1].Message!.Split("Nume: ")[1].Split(' ')[0]);

        Assert.Empty((await Read(new byte[2_000_000])).Rows);
        var nul = await Read("Name,Id,Path\na\0b,1,=cmd|' /c calc'!A1\n");
        Assert.Contains("Nume: ab", Assert.Single(nul.Rows).Message);
    }
}
