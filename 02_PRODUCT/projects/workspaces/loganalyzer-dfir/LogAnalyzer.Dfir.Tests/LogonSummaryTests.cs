using System.Diagnostics;
using System.Text.Json.Nodes;
using LogAnalyzer.Dfir.Identity;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Windows.Audit;
using LogAnalyzer.Dfir.Windows.Investigation;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>„Autentificări pe cont și adresă”: who signed in, from where, how and how many times, from the logons that the identity reconstruction counts.</summary>
public sealed class LogonSummaryTests
{
    private const string Dom = "S-1-5-21-1111111111-2222222222-3333333333";
    private const string Ion = Dom + "-1105", Ana = Dom + "-1106";
    private static int _record;

    private static readonly DateTimeOffset Start = new(2026, 11, 7, 8, 0, 0, TimeSpan.Zero);

    private static TimelineEvent Ev(string id, DateTimeOffset? at, string host, params (string K, string V)[] fields)
    {
        var e = new TimelineEvent
        {
            Time = at is { } t ? new Timestamp(t, t.ToString("o"), "EVTX SystemTime") : Timestamp.Unknown(""), Source = "EventLog:Security", EvidenceId = "ev-" + host, EventId = id,
            Provider = "Microsoft-Windows-Security-Auditing", Host = host, Summary = "Security " + id, Locator = $"EventRecordID={Interlocked.Increment(ref _record)}",
        };
        foreach (var (k, v) in fields) e.Fields[k] = v;
        return e;
    }

    private static TimelineEvent Logon(string sid, string name, string ip, int minute, string type = "3", string workstation = "-", string host = "WS01", string domain = "LAB") =>
        Ev("4624", Start.AddMinutes(minute), host, ("TargetUserSid", sid), ("TargetUserName", name), ("TargetDomainName", domain), ("TargetLogonId", "0x" + (100_000 + _record).ToString("x")),
            ("LogonType", type), ("IpAddress", ip), ("WorkstationName", workstation));

    private static TimelineEvent Refused(string name, string ip, int minute, string type = "3", string workstation = "-", string host = "WS01", string domain = "LAB") =>
        Ev("4625", Start.AddMinutes(minute), host, ("TargetUserSid", "S-1-0-0"), ("TargetUserName", name), ("TargetDomainName", domain), ("LogonType", type), ("IpAddress", ip), ("WorkstationName", workstation));

    private static LogonSummary Of(params TimelineEvent[] events) => LogonSummary.Build(IdentityReconstruction.Build(events), CodeExplainer.LogonTypeWords);

    private static string Row(LogonRow r) => string.Join(" | ", r.Account, r.From, r.Kind, r.Result, r.CountText);

    [Fact]
    public void One_row_for_each_account_place_kind_and_result_with_the_number_and_the_first_and_last_time()
    {
        var s = Of(
            Logon(Ion, "ion", "10.66.0.21", 5), Logon(Ion, "ion", "::ffff:10.66.0.21", 1), Logon(Ion, "ion", "10.66.0.21", 9),   // one address in two spellings
            Logon(Ion, "ion", "203.0.113.7", 20, type: "10", workstation: "WS01"),                                                // through Remote Desktop the station writes its own name
            Logon(Ana, "ana", "127.0.0.1", 30, type: "2", workstation: "WS01"),
            Refused("ion", "10.66.0.66", 2), Refused("ION", "10.66.0.66", 3), Refused("ion", "-", 4, workstation: "KALI"));
        Assert.Equal("5 autentificări reușite și 3 autentificări eșuate.", s.Line);
        Assert.Equal(
        [
            "LAB\\ion | 10.66.0.21 | Din rețea (de exemplu acces la un folder partajat) · tip 3 | reușită | 3",
            "LAB\\ion | 10.66.0.66 | Din rețea (de exemplu acces la un folder partajat) · tip 3 | eșuată | 2",
            "LAB\\ana | chiar de pe stație | La tastatura stației · tip 2 | reușită | 1",
            "LAB\\ion | stația KALI | Din rețea (de exemplu acces la un folder partajat) · tip 3 | eșuată | 1",
            "LAB\\ion | 203.0.113.7 | De la distanță (Remote Desktop) · tip 10 | reușită | 1",
        ], s.Rows.Select(Row));
        Assert.Equal((Start.AddMinutes(1), Start.AddMinutes(9)), (s.Rows[0].FirstUtc, s.Rows[0].LastUtc));
        Assert.Equal(Ion, s.Rows[1].Sid);   // the failed logon gives only the name: it is joined to the account that has it
        Assert.Empty(s.Notes);
        Assert.Equal("", s.LeftLine);
    }

    [Fact]
    public void The_failures_seen_by_a_domain_controller_have_rows_of_their_own()
    {
        var s = Of(Logon(Ion, "ion", "10.66.0.21", 0),
            Ev("4771", Start.AddMinutes(1), "DC01", ("TargetSid", Ion), ("TargetUserName", "ion"), ("IpAddress", "::ffff:10.66.0.66")),
            Ev("4776", Start.AddMinutes(2), "DC01", ("TargetUserName", "ion"), ("Workstation", "\\\\KALI"), ("Status", "0xc000006a")),
            Ev("4776", Start.AddMinutes(3), "DC01", ("TargetUserName", "ion"), ("Workstation", "WS01"), ("Status", "0x0")));   // the password was right: not a failure
        Assert.Contains("LAB\\ion | 10.66.0.66 | Kerberos, la controlerul de domeniu | eșuată | 1", s.Rows.Select(Row));
        Assert.Contains("ion | stația KALI | NTLM, verificarea parolei | eșuată | 1", s.Rows.Select(Row));
        Assert.Equal("O autentificare reușită și 2 autentificări eșuate.", s.Line);
    }

    [Fact]
    public void The_accounts_of_Windows_and_of_the_computers_stand_in_one_row_that_has_their_number()
    {
        var s = Of(
            Logon("S-1-5-18", "SYSTEM", "-", 0, type: "5", domain: "NT AUTHORITY"), Logon("S-1-5-18", "SYSTEM", "-", 1, type: "5", domain: "NT AUTHORITY"),
            Logon("S-1-5-19", "LOCAL SERVICE", "-", 2, type: "5", domain: "NT AUTHORITY"), Logon("S-1-5-20", "NETWORK SERVICE", "-", 3, type: "5", domain: "NT AUTHORITY"),
            Logon("S-1-5-90-0-1", "DWM-1", "-", 4, type: "2", domain: "Window Manager"), Logon("S-1-5-96-0-1", "UMFD-1", "-", 5, type: "2", domain: "Font Driver Host"),
            Logon(Dom + "-2001", "WS01$", "10.66.0.21", 6), Refused("WS01$", "10.66.0.21", 7),
            Logon(Ion, "ion", "10.66.0.21", 8));
        Assert.Equal(2, s.Rows.Count);
        var system = s.Rows[^1];
        Assert.Equal(("conturi ale sistemului", "7 reușite, una eșuată", 8L), (system.Account, system.Result, system.Count));
        Assert.Equal((Start, Start.AddMinutes(7)), (system.FirstUtc, system.LastUtc));
        Assert.Equal("8 autentificări reușite și o autentificare eșuată.", s.Line);   // the folded ones are in the total
        Assert.DoesNotContain("nu sunt ale stațiilor din caz", Assert.Single(s.Notes));
    }

    /// <summary>„labbackup$” and „SYSTEM” are also names that an attacker gives: the row of the system does not hide them.</summary>
    [Fact]
    public void A_name_made_to_look_like_the_system_is_not_hidden()
    {
        var s = Of(
            Logon(Dom + "-3001", "labbackup$", "10.66.0.66", 0), Logon(Dom + "-3001", "labbackup$", "10.66.0.66", 1), Logon(Dom + "-2001", "WS01$", "10.66.0.21", 2),
            Logon(Dom + "-3001", "labbackup$", "10.66.0.66", 3, type: "10"),
            Refused("SYSTEM", "10.66.0.66", 4), Logon(Dom + "-3002", "DWM-1", "-", 5, type: "2"), Logon("S-1-5-7", "ANONYMOUS LOGON", "10.66.0.66", 6, domain: "NT AUTHORITY"));
        Assert.Equal(["LAB\\DWM-1", "LAB\\SYSTEM", "LAB\\labbackup$", "NT AUTHORITY\\ANONYMOUS LOGON", "conturi ale sistemului"], s.Rows.Select(r => r.Account).Order(StringComparer.Ordinal).OrderBy(a => a == LogonSummary.SystemAccounts));
        Assert.Contains("nu sunt ale stațiilor din caz: LAB\\labbackup$ (2). Verificați-le", Assert.Single(s.Notes));
    }

    [Fact]
    public void A_case_without_logons_says_what_that_means_and_never_a_zero()
    {
        var none = Of();
        Assert.Empty(none.Rows);
        Assert.StartsWith("Cazul nu are evenimente de securitate Windows despre conturi", none.Line);
        var quiet = Of(Ev("4720", Start, "WS01", ("TargetSid", Ion), ("TargetUserName", "ion")));
        Assert.Empty(quiet.Rows);
        Assert.StartsWith("Jurnalele din caz nu au nicio înregistrare de autentificare", quiet.Line);
        Assert.Contains("Nu înseamnă că nu s-a conectat nimeni", quiet.Line);
    }

    [Fact]
    public void An_empty_name_and_a_dash_are_counted_as_an_account_without_a_name()
    {
        var s = Of(Refused("", "10.66.0.66", 0, domain: ""), Refused("-", "10.66.0.66", 1, domain: "-"));
        Assert.Equal("cont fără nume în jurnal | 10.66.0.66 | Din rețea (de exemplu acces la un folder partajat) · tip 3 | eșuată | 2", Row(Assert.Single(s.Rows)));
    }

    [Fact]
    public void A_case_of_an_older_version_shows_the_kept_sessions_and_asks_for_a_new_analysis()
    {
        var path = Path.Combine(Path.GetTempPath(), "ladfir_e4_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            IdentityReport.Write(path, IdentityReconstruction.Build([Logon(Ion, "ion", "::ffff:10.66.0.21", 0), Logon(Ion, "ion", "10.66.0.21", 1), Refused("ion", "10.66.0.66", 2),
                Ev("4634", Start.AddMinutes(3), "WS01", ("TargetUserSid", Ana), ("TargetLogonId", "0x77"))]));   // a session whose beginning is not in the log is not a logon
            Assert.Equal(2, IdentityReport.Read(path)!.LogonCounts!.Count);
            var json = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
            foreach (var added in new[] { "logonCounts", "logonsOver", "failedLogonsOver" }) Assert.True(json.Remove(added));
            File.WriteAllText(path, json.ToJsonString());

            var s = LogonSummary.Build(IdentityReport.Read(path)!, CodeExplainer.LogonTypeWords);
            Assert.Equal("LAB\\ion | 10.66.0.21 | Din rețea (de exemplu acces la un folder partajat) · tip 3 | reușită | 2", Row(Assert.Single(s.Rows)));
            Assert.Equal("Din sesiunile păstrate în caz: 2 autentificări reușite. Eșecurile pe adrese nu sunt păstrate (cazul a fost analizat cu o versiune anterioară): analizați din nou cazul, din „Rulări și diferențe”.", s.Line);

            json["sessions"] = new JsonArray();
            File.WriteAllText(path, json.ToJsonString());
            var bare = LogonSummary.Build(IdentityReport.Read(path)!);
            Assert.Empty(bare.Rows);
            Assert.Equal("Cazul a fost analizat cu o versiune care nu număra autentificările pe adrese: analizați din nou cazul, din „Rulări și diferențe”.", bare.Line);
        }
        finally { File.Delete(path); }
    }

    /// <summary>What an older version knows of the file: it reads the new one, because the counts are only added.</summary>
    private sealed class OlderReport { public string Version { get; set; } = ""; public List<HostSession> Sessions { get; set; } = []; public int EventsUsed { get; set; } }

    [Fact]
    public void An_older_version_still_reads_the_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "ladfir_e4_" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            IdentityReport.Write(path, IdentityReconstruction.Build([Logon(Ion, "ion", "10.66.0.21", 0)]));
            var old = Json.Read<OlderReport>(path);
            Assert.Equal(("1.0", 1, 1), (old.Version, old.Sessions.Count, old.EventsUsed));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_same_event_imported_twice_counts_once()
    {
        var one = Refused("ion", "10.66.0.66", 0);
        var again = Refused("ion", "10.66.0.66", 0);
        var copy = new TimelineEvent { Time = one.Time, Source = one.Source, EvidenceId = "ev-copie", EventId = one.EventId, Provider = one.Provider, Host = one.Host, Summary = one.Summary, Locator = one.Locator, Fields = one.Fields };
        Assert.Equal(1, Assert.Single(Of(one, copy).Rows).Count);
        Assert.Equal(2, Assert.Single(Of(one, again).Rows).Count);   // another record of the same second is another logon
    }

    [Fact]
    public void A_record_without_a_time_or_with_an_impossible_one_counts_and_moves_neither_the_first_nor_the_last()
    {
        TimelineEvent At(DateTimeOffset? t) => Ev("4625", t, "WS01", ("TargetUserName", "ion"), ("TargetDomainName", "LAB"), ("LogonType", "3"), ("IpAddress", "10.66.0.66"));
        var y1601 = new DateTimeOffset(1601, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var row = Assert.Single(Of(At(null), At(y1601), At(DateTimeOffset.MaxValue), At(DateTimeOffset.MinValue)).Rows);
        Assert.Equal((4L, null, null), (row.Count, row.FirstUtc, row.LastUtc));
        row = Assert.Single(Of(At(null), At(y1601), At(Start), At(DateTimeOffset.MaxValue)).Rows);
        Assert.Equal((4L, Start, Start), (row.Count, row.FirstUtc, row.LastUtc));
    }

    [Fact]
    public void A_million_invented_names_stay_in_bounds_and_do_not_push_out_the_logons_that_succeeded()
    {
        var tally = new LogonTally();
        var refused = Refused("x", "10.66.0.66", 0);
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 1_000_000; i++) tally.Add(refused, "name:LAB\\X" + i);
        tally.Add(Logon(Ion, "ion", "10.66.0.21", 1), Ion);
        var report = new IdentityReport { EventsUsed = 1 };
        tally.Into(report, key => key == Ion ? new IdentityRecord { Key = Ion, Sid = Ion, Names = [new("ion", "LAB", "", "")] } : new IdentityRecord { Key = key, Names = [new(key[^7..], "LAB", "", "")] });
        Assert.Equal(LogonTally.MaxRows + 1, report.LogonCounts!.Count);
        Assert.Equal((0, 1_000_000 - LogonTally.MaxRows), (report.LogonsOver, report.FailedLogonsOver));

        var s = LogonSummary.Build(report);
        Assert.Equal(LogonSummary.MaxRows + 1, s.Rows.Count);
        Assert.Equal(("altele", 990_000L, "niciuna reușită, 990.000 de eșuate"), (s.Rows[^1].Account, s.Rows[^1].Count, s.Rows[^1].Result));
        Assert.Equal("O autentificare reușită și 1.000.000 de autentificări eșuate.", s.Line);
        Assert.Equal((9_501, 9_501L), (s.RowsLeft, s.LogonsLeft));
        Assert.Contains("Alte 9.501 rânduri, cu 9.501 autentificări, sunt numai în fișierul CSV.", s.LeftLine);
        Assert.Contains("10.000 pentru reușite", Assert.Single(s.Notes));
        Assert.Contains(LogonSummary.Build(report, maxRows: int.MaxValue).Rows, r => r is { Account: "LAB\\ion", Result: "reușită" });
        Assert.True(clock.Elapsed < TimeSpan.FromMinutes(2), clock.Elapsed.ToString());
    }

    [Fact]
    public void Names_written_by_an_attacker_are_shown_safely_and_are_no_formula_in_the_file()
    {
        var names = new[] { "ion\u202Efdp.exe", "ion\r\nana", "=cmd|' /C calc'!A0", new string('x', 10_000), "@SUM(1)" };
        var s = Of([.. names.Select((n, i) => Refused(n, "10.66.0.66", i, domain: "")), Refused("ana", "-", 9, workstation: "=KALI\u202E\n", domain: "")]);
        Assert.Equal(6, s.Rows.Count);
        Assert.All(s.Rows, r => Assert.All(new[] { r.Account, r.From, r.Kind }, t =>
        {
            Assert.DoesNotContain(t, c => char.IsControl(c) || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.Format);
            Assert.True(t.Length <= 260, t.Length.ToString());
        }));
        Assert.Contains(s.Rows, r => r.Account == "ion\\u202Efdp.exe");
        var path = Path.Combine(Path.GetTempPath(), "ladfir_e4_" + Guid.NewGuid().ToString("N") + ".csv");
        try
        {
            s.WriteCsv(path);
            var lines = File.ReadAllLines(path);
            Assert.Equal("Cont,SID,De unde,Cum,Rezultat,Câte,Prima (UTC),Ultima (UTC)", lines[0]);
            Assert.Equal(1 + 6 + 2, lines.Length);   // the header, a line for each row, the sentence and the legend
            Assert.Contains(lines, l => l.StartsWith("'=cmd|", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("'@SUM", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.Contains(",2026-11-07 08:01:00,2026-11-07 08:01:00", StringComparison.Ordinal));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void The_report_has_the_first_ten_rows_and_says_how_many_more_the_page_has()
    {
        var events = Enumerable.Range(0, 14).SelectMany(i => Enumerable.Range(0, 20 - i).Select(n => Refused("cont" + i.ToString("00"), "10.66.0.66", n)))
            .Append(Logon("S-1-5-18", "SYSTEM", "-", 0, type: "5", domain: "NT AUTHORITY")).ToList();
        var lines = InvestigationReportText.IdentityLines(IdentityReconstruction.Build(events), null).Select(l => l.Text).ToList();
        int at = lines.IndexOf("Autentificări pe cont și adresă");
        Assert.True(at > 0);
        Assert.StartsWith("De 20 de ori: LAB\\cont00 · 10.66.0.66 · Din rețea (de exemplu acces la un folder partajat) · tip 3 · eșuată · între ", lines[at + 2]);
        Assert.StartsWith("De 11 ori: LAB\\cont09 ", lines[at + 11]);
        Assert.StartsWith("O dată: conturi ale sistemului · una reușită, niciuna eșuată · la ", lines[at + 12]);
        Assert.Equal("… și alte 4 rânduri, în pagina Identități.", lines[at + 13]);
        // a case without security events says so in the first line and has no such part
        Assert.DoesNotContain("Autentificări pe cont și adresă", InvestigationReportText.IdentityLines(IdentityReconstruction.Build([]), null).Select(l => l.Text));
    }

    /// <summary>A page that tells an identity „1 reușită” beside a table that tells 2 would contradict itself.</summary>
    [Fact]
    public void The_successful_logons_of_a_name_joined_to_its_SID_are_added_too()
    {
        var bare = Ev("4624", Start, "WS01", ("TargetUserName", "ion"), ("TargetDomainName", "LAB"), ("LogonType", "3"), ("IpAddress", "10.66.0.21"));
        var report = IdentityReconstruction.Build([bare, Logon(Ion, "ion", "10.66.0.21", 1)]);
        Assert.Equal(2, Assert.Single(report.Identities).Logons);
        Assert.Equal(2, Assert.Single(LogonSummary.Build(report).Rows).Count);
    }
}
