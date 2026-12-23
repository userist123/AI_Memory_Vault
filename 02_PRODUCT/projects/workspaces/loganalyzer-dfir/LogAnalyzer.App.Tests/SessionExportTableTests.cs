using System.IO;
using System.Linq;
using System.Text.Json;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services;
using LogAnalyzer.Infrastructure.Services;
using LogAnalyzer.Infrastructure.Watchers;
using LogAnalyzer.UI.ViewModels;
using Xunit;

namespace LogAnalyzer.App.Tests;

/// <summary>Wave 6: an export holds what the screen holds, says what it covers, and nothing of the analyst's own computer.</summary>
public sealed class SessionExportTableTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "la-table-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime At = new(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    private DatabaseService Database()
    {
        Directory.CreateDirectory(_dir);
        var db = new DatabaseService(_dir, Enumerable.Repeat((byte)7, 32).ToArray());
        db.InitializeDatabase();
        var events = Enumerable.Range(0, 30).Select(i => new ParsedEvent
        {
            EventId = i < 2 ? 4625 : i == 2 ? 4771 : 4624,
            TimeCreated = At.AddMinutes(i),
            Level = i < 2 ? "Error" : "Information",
            ProviderName = "p",
            MachineName = "LAB-PC",
            Message = "linia întâi\n=2+3; rest " + i,
        }).ToList();
        db.SaveEvents(events);
        db.SaveTimeline(events.Select(e => new TimelineItem
        {
            Timestamp = e.TimeCreated, Source = "EVTX", Category = "EID " + e.EventId, Severity = MainViewModel.TimelineSeverity(e.Level), Description = e.Message!, UserOrHost = "LAB-PC",
        }));
        db.SaveRegistryArtifacts([new RegistryArtifact { KeyPath = "a", Category = "Persistență" }, new RegistryArtifact { KeyPath = "b", Category = "Alta" }]);
        return db;
    }

    /// <summary>Data lines: between the column header, which is the first line, and the line that names the table, which is the last.</summary>
    private static string[] Rows(TableCsv table)
    {
        var w = new StringWriter();
        var written = table.Write(w, "Filtre: x.");
        var lines = w.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Contains("Tabel: " + table.Title, lines[^1]);
        Assert.Contains($"Rânduri în tabel: {table.Count}.", lines[^1]);
        Assert.Equal(written, lines.Length - 2);
        Assert.Equal(table.Count, written);
        return lines[1..^1];
    }

    [Theory]
    [InlineData("ro-RO", ';')]
    [InlineData("en-US", ',')]
    public async Task The_exported_table_opens_in_columns_and_is_read_back_by_the_import(string culture, char separator)
    {
        var before = System.Globalization.CultureInfo.CurrentCulture;
        var file = Path.GetTempFileName();
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
            var table = TableCsv.Alerts([new DetectedIssue { Title = "unu, doi; =1+1", CreatedAt = new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc) }]);
            var w = new StringWriter();
            table.Write(w, "Filtre: x.");
            var lines = w.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
            Assert.StartsWith($"Severitate{separator}Tehnică{separator}Titlu{separator}", lines[0]);
            Assert.Contains("\"unu, doi;'=1+1\"".Replace(";'", "; '"), lines[1]);

            File.WriteAllText(file, w.ToString(), System.Text.Encoding.UTF8);
            var report = new LogAnalyzer.Infrastructure.Parsers.CsvImportReport();
            var read = new System.Collections.Generic.List<ParsedEvent>();
            await foreach (var e in new LogAnalyzer.Infrastructure.Parsers.TriageCsvParser().ParseArtifactAsync(file, report, default)) read.Add(e);
            Assert.Null(report.Problem("a.csv"));
            Assert.Contains("unu, doi; '=1+1", Assert.Single(read).Message);
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = before;
            File.Delete(file);
        }
    }

    [Theory]
    [InlineData("", "", 30, 30)]
    [InlineData("[FILTER:EVENTIDS:4625,4771]", "", 3, 30)]
    [InlineData("[FILTER:LEVELS:High]", "", 2, 2)]
    [InlineData("rest 29", "", 1, 1)]
    [InlineData("", "4625", 2, 30)]
    public void The_file_holds_as_many_rows_as_the_table_shows(string search, string profileId, int events, int timeline)
    {
        var db = Database();
        var ids = profileId.Length == 0 ? new List<int>() : [int.Parse(profileId)];
        Assert.Equal(events, Rows(TableCsv.Events(db, search, ids)).Length);
        Assert.Equal(timeline, Rows(TableCsv.Timeline(db, search)).Length);
    }

    [Fact]
    public void Registry_and_alert_tables_are_exported_as_listed()
    {
        var db = Database();
        Assert.Equal(2, Rows(TableCsv.Registry(db, "")).Length);
        Assert.Single(Rows(TableCsv.Registry(db, MainViewModel.RegistrySearch("Persistență (Run/Autorun)", ""))));
        var rows = Rows(TableCsv.Alerts([new DetectedIssue { Title = "a doua" }, new DetectedIssue { Title = "prima" }]));
        Assert.Contains("a doua", rows[0]);
        Assert.Contains("prima", rows[1]);
    }

    [Fact]
    public void A_line_break_inside_a_message_does_not_start_a_new_row() =>
        Assert.Equal("\"linia întâi ⏎ =2+3; rest\"", MainViewModel.CsvCell("linia întâi\n=2+3; rest"));

    [Fact]
    public void Stix_and_misp_files_are_strict_json_with_allowed_pairs()
    {
        Directory.CreateDirectory(_dir);
        var issues = new List<DetectedIssue> { new() { Title = "t", Severity = "High" } };
        var iocs = new List<IocItem> { new() { Type = IocType.IPv4, Value = "10.0.0.5" }, new() { Type = IocType.Hash, Value = new string('a', 64) } };
        var stix = Path.Combine(_dir, "s.json");
        var misp = Path.Combine(_dir, "m.json");
        StixMispExportService.ExportToStix21(stix, issues, iocs, scope: ["Volum: 0 evenimente."]);
        StixMispExportService.ExportToMispJson(misp, issues, iocs, "analist", scope: ["Volum: 0 evenimente."]);

        foreach (var file in new[] { stix, misp }) Assert.Equal((byte)'{', File.ReadAllBytes(file)[0]);   // no byte-order mark
        using var s = JsonDocument.Parse(File.ReadAllBytes(stix));
        var required = new Dictionary<string, string[]>
        {
            ["identity"] = ["name"], ["incident"] = ["name"], ["note"] = ["content", "object_refs"],
            ["indicator"] = ["pattern", "pattern_type", "valid_from"], ["relationship"] = ["relationship_type", "source_ref", "target_ref"],
        };
        foreach (var o in s.RootElement.GetProperty("objects").EnumerateArray())
        {
            var type = o.GetProperty("type").GetString()!;
            foreach (var name in required[type].Concat(["id", "spec_version", "created", "modified"])) Assert.True(o.TryGetProperty(name, out _), type + "." + name);
            if (type == "note") Assert.NotEqual("", o.GetProperty("content").GetString()!.Trim());
            if (type == "relationship") Assert.Equal("related-to", o.GetProperty("relationship_type").GetString());
        }
        var allowed = new[] { "Other/text", "Other/comment", "Network activity/ip-dst", "Network activity/domain", "Network activity/url", "Payload delivery/sha256" };
        using var m = JsonDocument.Parse(File.ReadAllBytes(misp));
        foreach (var a in m.RootElement.GetProperty("Event").GetProperty("Attribute").EnumerateArray())
            Assert.Contains(a.GetProperty("category").GetString() + "/" + a.GetProperty("type").GetString(), allowed);
        Assert.Contains("Volum: 0 evenimente.", File.ReadAllText(misp));
    }

    [Fact]
    public void The_live_status_counts_the_channels_that_started()
    {
        Assert.Contains("ACTIVĂ", LiveEventLogWatcherService.StartStatus(5, []));
        var part = LiveEventLogWatcherService.StartStatus(5, [("Security", "acces refuzat")]);
        Assert.Contains("activă parțial (4 din 5", part);
        Assert.Contains("Security: acces refuzat", part);
        var none = LiveEventLogWatcherService.StartStatus(1, [("Security", "acces refuzat")]);
        Assert.Contains("NU este activă", none);
        Assert.DoesNotContain("ACTIVĂ", none);
        Assert.Equal("Urmărirea jurnalelor Windows: oprită", MainViewModel.LiveBadge(false, false));
    }

    [Fact]
    public void A_watcher_that_could_watch_nothing_is_not_running()
    {
        if (OperatingSystem.IsWindows()) return;   // on Windows the channels of the machine exist; here every subscription is refused
        using var watcher = new LiveEventLogWatcherService();
        var said = new List<string>();
        watcher.OnStatusChanged += said.Add;
        watcher.StartWatching();
        Assert.False(watcher.IsRunning);
        Assert.DoesNotContain(said, s => s.Contains("ACTIVĂ"));
    }

    [Fact]
    public void Live_alerts_never_enter_the_alerts_of_the_session()
    {
        var src = SessionExportsRemovedTests.MainViewModelSource();
        var drain = src[src.IndexOf("internal void DrainLiveQueue()", StringComparison.Ordinal)..src.IndexOf("private void StopLiveMonitoring()", StringComparison.Ordinal)];
        Assert.Contains("LiveAlerts.Insert(0, alert)", drain);
        Assert.DoesNotContain("DetectedIssues.", drain);
    }

    /// <summary>T16-3: the signs of attack on the domain are on a page of their own, and the report of the session said nothing of them.</summary>
    [Fact]
    public void The_session_report_says_how_many_signs_against_the_domain_there_are_how_serious_and_where()
    {
        static string Line(string? severities, bool securityLog = true, string page = "Active Directory") =>
            MainViewModel.KerberosLine(severities?.Split(',', StringSplitOptions.RemoveEmptyEntries), securityLog, page);
        Assert.Equal("3 semne de atac asupra parolelor de domeniu (Kerberos): 2 cu severitate ridicată, 1 cu severitate medie. Nu sunt în lista alertelor; se văd în aplicație pe pagina „Active Directory”.", Line("Medium,High,Info,High"));
        Assert.Equal("1 semn de atac asupra parolelor de domeniu (Kerberos), cu severitate ridicată. Nu este în lista alertelor; se vede în aplicație pe pagina „Active Directory”.", Line("High"));
        Assert.Equal("2 semne de atac asupra parolelor de domeniu (Kerberos), cu severitate medie. Nu sunt în lista alertelor, iar această ediție a aplicației nu are o pagină care să le arate.", Line("Medium,Medium", page: ""));
        Assert.StartsWith("1 semn", Line("High", securityLog: false));      // found, whatever else was loaded
        foreach (var none in new[] { "", "Info" }) Assert.Equal("", Line(none));
        foreach (var notLookedFor in new[] { Line("", securityLog: false), Line("Info", securityLog: false) })
            Assert.Equal("Semnele de atac asupra parolelor de domeniu (Kerberos) nu au fost căutate: nu s-a analizat niciun jurnal de securitate.", notLookedFor);
        // no analysis of these rows: whether they are of a security log is not the reason
        foreach (var securityLog in new[] { true, false })
            Assert.Equal("Semnele de atac asupra parolelor de domeniu (Kerberos) nu au fost căutate: analiza evenimentelor nu s-a făcut pe datele de acum.", Line(null, securityLog));
        // over the limit of the memory the line says what was left out, also when nothing was found
        Assert.Equal("Nu s-au găsit semne de atac asupra parolelor de domeniu (Kerberos). Atât s-a citit.", MainViewModel.KerberosLine([], true, "Active Directory", "Atât s-a citit."));
        Assert.EndsWith("pe pagina „Active Directory”. Atât s-a citit.", MainViewModel.KerberosLine(["High"], true, "Active Directory", "Atât s-a citit."));
    }

    [Fact]
    public void The_session_report_names_its_sources_volume_and_period()
    {
        var lines = string.Join("\n", MainViewModel.SessionScopeLines(MainViewModel.NoCaseSourceLine, "[SHA-256] ab  |  a.evtx (10 bytes)\n", 25000, 1, 2, At, At.AddHours(1)));
        Assert.Contains("a.evtx", lines);
        Assert.Contains("Volum: 25.000 de evenimente, 1 artefact de registru, 2 intrări în cronologie.", lines);
        Assert.Contains("2026-03-01 10:00:00 UTC", lines);
        Assert.DoesNotContain("20 000", lines);   // T16-2: the rules read all the events, so nothing is left to restrict
        Assert.Contains("nu sunt incluse", lines);
        Assert.DoesNotContain("Kerberos", lines);
        Assert.Contains("\nK.\n", string.Join("\n", MainViewModel.SessionScopeLines(MainViewModel.NoCaseSourceLine, "", 5, 0, 5, default, default, kerberos: "K.")));
        var stored = string.Join("\n", MainViewModel.SessionScopeLines(MainViewModel.NoCaseSourceLine, "", 5, 0, 5, default, default));
        Assert.Contains("nu au rulat", stored);
        Assert.Contains("necunoscută", stored);
    }
}
