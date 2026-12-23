using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Devices;
using LogAnalyzer.Dfir.Graph;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>P4 evidence graph: no edge without evidence or derivation; edges come only from what events and findings show.</summary>
public sealed class EvidenceGraphTests
{
    private static readonly DateTime T0 = new(2026, 9, 19, 14, 52, 42, DateTimeKind.Utc);

    private static TimelineEvent E(string source, string ev, string locator, int minute, string path = "", string process = "", string dns = "",
                                   string eventId = "", params (string K, string V)[] f) => new()
    {
        Time = Timestamp.FromUtc(T0.AddMinutes(minute), "", "test"), Source = source, EvidenceId = ev, Locator = locator, Path = path,
        Process = process, Dns = dns, EventId = eventId, Summary = "t", Fields = f.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase),
    };

    private static List<TimelineEvent> Incident() =>
    [
        E("BrowserDownload", "EV-H", "downloads.id=1", 0, @"C:\Users\u\Downloads\Tool_302044.zip", "Tool_302044.zip", "mailjilq.tzd4is.cyou", "",
          ("TabUrl", "https://mailjilq.tzd4is.cyou/"), ("UrlChain", "blob:x")),
        E("Prefetch", "EV-PF1", "pf1", 4, "", "SETUP.EXE", "", "", ("ReferencedFiles", @"\VOLUME{x}\USERS\U\DOWNLOADS\TOOL_302044\SETUP.EXE|\VOLUME{x}\WINDOWS\SYSTEM32\NTDLL.DLL"), ("RunCount", "4")),
        E("Prefetch", "EV-PF2", "pf2", 19, "", "MSIEXEC.EXE", "", "", ("ReferencedFiles", @"\VOLUME{x}\WINDOWS\SYSTEM32\MSIEXEC.EXE|\VOLUME{x}\USERS\U\APPDATA\LOCAL\VENDORX\VXUTILSVC HELPER\VENDOR_HELPER.CMD"), ("RunCount", "9")),
        E("EventLog:Microsoft-Windows-Windows Defender/Operational", "EV-DEF", "EventRecordID=7", 14, "", "", "", "1116",
          ("Threat Name", "Behavior:Win32/GenCodeInjected.H"), ("Path", @"process:_pid:52196; file:_C:\Users\u\Downloads\TOOL_302044\VendorAgent32.exe")),
        new()
        {
            Time = Timestamp.FromUtc(T0.AddMinutes(20), "", "test"), Source = "Service", EvidenceId = "EV-SYS", Locator = @"SYSTEM\ControlSet001\Services\VxUtilSvc",
            Service = "VxUtilSvc", Path = @"C:\ProgramData\VendorX\VxUtilSvc.exe", Process = "VxUtilSvc.exe", Summary = "svc",
        },
    ];

    [Fact]
    public void Explorer_lists_an_entitys_edges_with_their_support_and_the_path_between_two_entities()
    {
        var events = Incident();
        var g = EvidenceGraph.Build(events, Correlation.Run(events), "WS-01");
        var found = GraphExplorer.Search(g, "302044").Select(e => e.Type).ToList();
        Assert.Contains("Fișier", found);
        var zip = g.Find("File", "Tool_302044.zip")!;
        var rows = GraphExplorer.EdgesOf(g, zip.Id);
        var dl = Assert.Single(rows, r => r.Relation == "sursă pentru" && r.OtherType == "Nume de internet" && r.OtherLabel.Contains("tzd4is.cyou") && r.Reason.Contains("final"));
        Assert.Equal(("←", "Observată direct", "EV-H · downloads.id=1"), (dl.Direction, dl.Classification, dl.Support));
        var derived = Assert.Single(rows, r => r.Relation == "provine din");
        Assert.Equal(("←", "Asociată (în timp sau cale)"), (derived.Direction, derived.Classification));
        Assert.StartsWith("derivat: F-", derived.Support);
        Assert.Contains("(DOWNLOAD-THEN-EXEC)", derived.Support);   // the title of the finding first, the code of the rule after it

        var domain = g.Find("Domain", "tzd4is.cyou")!;
        var setup = g.Find("File", @"TOOL_302044\SETUP.EXE")!;
        var path = GraphExplorer.PathBetween(g, domain.Id, setup.Id);
        Assert.Equal(["sursă pentru", "provine din"], path.Select(p => p.Relation));
        // no name from the code is on the screen: every type and relation of the graph has a Romanian one
        Assert.All(Enum.GetValues<RelationType>(), t => Assert.NotEqual(t.ToString(), GraphExplorer.RelationLabel(t)));
        Assert.All(g.Entities, e => Assert.NotEqual(e.Type, GraphExplorer.TypeLabel(e.Type)));
        Assert.Equal(setup.Id, path[^1].OtherId);
        Assert.Empty(GraphExplorer.PathBetween(g, domain.Id, "File:NU-EXISTA"));
        Assert.Equal(("Observată direct", "Indiciu – de confirmat", "Nedemonstrată"), (StateLabels.ForClassification(Classification.Direct), StateLabels.ForClassification(Classification.Candidate), StateLabels.ForClassification(Classification.Unproven)));
    }
    [Fact]
    public void A_relationship_needs_evidence_or_an_explicit_derivation()
    {
        Assert.Throws<ArgumentException>(() => new Relationship("R", "a", "b", RelationType.Executed, Timestamp.Unknown(), "", "", "",
            Classification.Direct, Confidence.High, ""));
        Assert.Throws<ArgumentException>(() => new Relationship("R", "a", "b", RelationType.Executed, Timestamp.Unknown(), "EV-1", "", "",
            Classification.Direct, Confidence.High, ""));
        Assert.Equal("DERIVED_FROM", new Relationship("R", "a", "b", RelationType.DerivedFrom, Timestamp.Unknown(), "", "", "rule X",
            Classification.Correlated, Confidence.Medium, "").TypeName);
    }

    [Fact]
    public void Graph_holds_only_what_the_evidence_shows_and_marks_correlation_as_such()
    {
        var events = Incident();
        var findings = Correlation.Run(events);
        var g = EvidenceGraph.Build(events, findings, "WS-01");

        Assert.All(g.Relationships, r => Assert.True(r.EvidenceId.Length > 0 && r.Locator.Length > 0 || r.Derivation.Length > 0));
        var domain = g.Find("Domain", "tzd4is.cyou")!;
        var zip = g.Find("File", "Tool_302044.zip")!;
        var setup = g.Find("File", @"TOOL_302044\SETUP.EXE")!;
        var nan = g.Find("File", "VendorAgent32.exe")!;
        var threat = g.Find("Threat", "GenCodeInjected")!;

        var dl = Assert.Single(g.Edges(domain.Id), r => r.Type == RelationType.Downloaded);
        Assert.Equal((zip.Id, "EV-H", "downloads.id=1", Classification.Direct), (dl.TargetEntity, dl.EvidenceId, dl.Locator, dl.Classification));
        Assert.Contains(g.Edges(threat.Id), r => r.Type == RelationType.Detected && r.TargetEntity == nan.Id && r.EvidenceId == "EV-DEF");
        var msiexec = g.Find("File", "MSIEXEC.EXE")!;
        Assert.Contains(g.Edges(msiexec.Id), r => r.Type == RelationType.Loaded && r.TargetEntity.Contains("VENDOR_HELPER.CMD"));
        Assert.DoesNotContain(g.Edges(msiexec.Id), r => r.TargetEntity.Contains("NTDLL"));          // system DLLs are not drawn
        Assert.Contains(g.Relationships, r => r.Type == RelationType.Persisted && r.TargetEntity == "Service:vxutilsvc");

        // SETUP.EXE ← zip is a correlation (DOWNLOAD-THEN-EXEC), carried as a derivation, not as direct evidence.
        var derived = Assert.Single(g.Relationships, r => r.Type == RelationType.DerivedFrom);
        Assert.Equal((setup.Id, zip.Id, Classification.Correlated), (derived.SourceEntity, derived.TargetEntity, derived.Classification));
        Assert.StartsWith("DOWNLOAD-THEN-EXEC", derived.Derivation);

        // No evidence links SETUP.EXE to VendorAgent32.exe directly; the only path goes through findings (correlation).
        Assert.DoesNotContain(g.Relationships, r => (r.SourceEntity == setup.Id && r.TargetEntity == nan.Id) || (r.SourceEntity == nan.Id && r.TargetEntity == setup.Id));
        var path = g.Path(domain.Id, threat.Id);
        Assert.NotEmpty(path);
        Assert.Contains(path, r => r.Type is RelationType.PartOf or RelationType.Supports or RelationType.DerivedFrom);
    }

    // ---- T14-3: the verb and the hour of a link say what its source proves

    private const string TargetWrite = "target file last modified, as recorded in the link header", LastUsed = "item last used through this application (Jump List DestList)";

    private static TimelineEvent Row(string source, string locator, string path, string semantics, DateTime? at, string dns = "", string task = "", string process = "", string user = "", params (string K, string V)[] f) => new()
    {
        Time = at is { } t ? Timestamp.FromUtc(t, "", "test") : Timestamp.Unknown(), TimeSemantics = semantics, Source = source, EvidenceId = "EV-" + source, Locator = locator, Path = path, Dns = dns,
        Task = task, Process = process, User = user, Summary = "s", Fields = f.ToDictionary(x => x.K, x => x.V, StringComparer.OrdinalIgnoreCase),
    };

    private static IReadOnlyList<GraphEdgeRow> RowsOf(EvidenceGraph g, string path) => GraphExplorer.EdgesOf(g, EvidenceGraph.FileId(path));

    [Fact]
    public void A_shortcut_is_not_an_opening_and_the_last_write_of_its_target_is_not_the_hour_of_the_link()
    {
        const string path = @"E:\Situatie_lunara.pdf.exe";
        var written = new DateTime(2026, 11, 9, 8, 43, 0, DateTimeKind.Utc);
        var finding = new Finding { FindingId = "F-0001", RuleId = "R", Title = "T", Description = "D", SupportingEvidence = [new EvidenceRef("EV-LNK", "MS-SHLLINK", "o scurtătură")] };
        var rows = RowsOf(EvidenceGraph.Build(
            [Row("LNK", "MS-SHLLINK", path, TargetWrite, written), Row("JumpList", "DestList entry 1 / stream 1", path, LastUsed, written.AddDays(2)),
             Row("JumpList", "offset 0x40", path, TargetWrite, written.AddDays(-1)), Row("JumpList", "DestList entry 2 / stream 2", path, LastUsed, null)], [finding], "STATIE-DEMO"), path);

        var opened = Assert.Single(rows, r => r.Relation == "a deschis");      // only the list of the application, with its hour of use
        Assert.Equal(("EV-JumpList · DestList entry 1 / stream 1", "2026-11-11T08:43:00.000Z"), (opened.Support, opened.TimeUtc));

        var shortcuts = rows.Where(r => r.Relation == "are o scurtătură spre").ToDictionary(r => r.Support);
        Assert.Equal(3, shortcuts.Count);
        Assert.All(shortcuts.Values, r => Assert.Equal("", r.TimeUtc));
        var lnk = shortcuts["EV-LNK · MS-SHLLINK"];
        Assert.Contains("nu dovedește că fișierul a fost deschis; ultima modificare a fișierului țintă, cum o reține scurtătura (nu ora deschiderii): ", lnk.Reason);
        Assert.EndsWith(CaseClock.AtSeconds(new DateTimeOffset(written)), lnk.Reason);
        Assert.Contains("ultima modificare a fișierului țintă", shortcuts["EV-JumpList · offset 0x40"].Reason);
        Assert.Contains("fără ora folosirii", shortcuts["EV-JumpList · DestList entry 2 / stream 2"].Reason);

        var supports = Assert.Single(rows, r => r.Relation == "susține");       // the same hour stood beside the finding too
        Assert.Equal("", supports.TimeUtc);
        Assert.StartsWith("o scurtătură; ultima modificare a fișierului țintă", supports.Reason);
    }

    [Fact]
    public void The_last_write_of_a_key_and_the_date_of_a_task_are_named_and_what_is_disabled_does_not_start()
    {
        var at = new DateTime(2026, 11, 11, 8, 44, 0, DateTimeKind.Utc);
        var g = EvidenceGraph.Build(
        [
            Row("Service", @"SYSTEM\Services\Upd", @"C:\a\upd.exe", "service key last written (any change to the key)", at, f: [("StartValue", "2")]),
            Row("Service", @"SYSTEM\Services\Fax", @"C:\a\fax.exe", "service key last written (any change to the key)", at, f: [("StartValue", "4")]),
            Row("ScheduledTask", "Actions/Exec[1]", @"C:\a\task.exe", "task registration date (RegistrationInfo/Date, author-supplied)", at, task: @"\Sarcina", f: [("Enabled", "true")]),
            Row("ScheduledTask", "Actions/Exec[2]", @"C:\a\off.exe", "task registration date (RegistrationInfo/Date, author-supplied)", at, task: @"\Oprita", f: [("Enabled", "false")]),
            Row("RunKey", @"SOFTWARE\Run\Demo", @"C:\a\run.exe", "Run key last written (not this value's creation)", at),
            Row("Winlogon", @"SOFTWARE\Winlogon\Shell", @"C:\a\shell.exe", "Winlogon key last written", at),
            Row("IFEO", @"SOFTWARE\IFEO\sethc.exe\Debugger", @"C:\a\cmd.exe", "IFEO subkey last written", at, f: [("Target", "sethc.exe")]),
        ], [], "STATIE-DEMO");
        foreach (var (name, verb, reason, hour) in new[]
        {
            ("upd", "pornește prin", "serviciu configurat", "ultima scriere a cheii serviciului (orice schimbare a cheii)"), ("fax", "parte din", "serviciu dezactivat", "ultima scriere a cheii serviciului"),
            ("task", "pornește prin", "activități planificate", "data înregistrării activității, scrisă de autorul ei"), ("off", "parte din", "dezactivate", "data înregistrării activității"),
            ("run", "pornește prin", "cheia Run", "nu momentul adăugării acestei valori"), ("shell", "pornește prin", "la intrarea în Windows", "ultima scriere a cheii Winlogon"),
            ("cmd", "pornește prin", "în locul programului sethc.exe", "ultima scriere a subcheii IFEO"),
        })
        {
            var row = Assert.Single(RowsOf(g, $@"C:\a\{name}.exe"));
            Assert.Equal((verb, ""), (row.Relation, row.TimeUtc));
            Assert.Contains(reason, row.Reason);
            Assert.Contains(hour, row.Reason);
            Assert.EndsWith(CaseClock.AtSeconds(new DateTimeOffset(at)), row.Reason);
        }
    }

    [Fact]
    public void A_run_a_download_and_a_flow_say_no_more_than_their_source()
    {
        const string script = @"\VOLUME{x}\USERS\U\APPDATA\LOCAL\X\AJUTOR.CMD", exe = @"\VOLUME{x}\WINDOWS\SYSTEM32\MSIEXEC.EXE", hour = "2026-11-11T08:44:00.000Z";
        var at = new DateTime(2026, 11, 11, 8, 44, 0, DateTimeKind.Utc);
        (string, string)[] refs = [("ReferencedFiles", exe + "|" + script)];
        var g = EvidenceGraph.Build(
        [
            Row("Prefetch", "M.pf#run0", "", "last run (prefetch)", at, process: "MSIEXEC.EXE", f: refs), Row("Prefetch", "M.pf#run1", "", "previous run (prefetch)", at.AddDays(-1), process: "MSIEXEC.EXE", f: refs),
            Row("BAM", "b", @"C:\a\bam.exe", "last execution (BAM)", at, user: "S-1-5-21-1-2-3-1001"),
            Row("UserAssist", "u1", @"C:\a\pornit.exe", "last run from Explorer / Start menu (GUI, UserAssist)", at, f: [("RunCount", "3"), ("FocusCount", "9")]),
            Row("UserAssist", "u2", @"C:\a\folosit.exe", "last run from Explorer / Start menu (GUI, UserAssist)", null, f: [("RunCount", "0"), ("FocusCount", "5")]),
            Row("UserAssist", "u3", @"C:\a\niciodata.exe", "last run from Explorer / Start menu (GUI, UserAssist)", null, f: [("RunCount", "0"), ("FocusCount", "0")]),
            Row("BrowserDownload", "d1", @"C:\d\fara_domeniu.zip", "download started (downloads.start_time)", at),
            Row("BrowserDownload", "d2", @"C:\d\anulat.zip", "download started (downloads.start_time)", at, dns: "server.example", f: [("State", "cancelled"), ("TabUrl", "https://pagina.example/")]),
            Row("USB", "0065", "", UsbDeviceTimes.FirstInstall, at, f: [("Serial", "AA01")]), Row("USB", "0066", "", "USB device last arrival (DEVPKEY 0066)", at, f: [("Serial", "AA01")]),
            Row("PCAP:DNS", "frame=1", "", "packet captured", at, dns: "server.example", f: [("Kind", "response"), ("Answers", "192.0.2.10")]),
            Row("PCAP:flow", "frame=2", "", "flow first seen", at, f: [("Protocol", "TCP"), ("ClientIP", "10.0.0.5"), ("ServerIP", "192.0.2.10"), ("ServerPort", "443"), ("SYN", "3"), ("SYNACK", "0")]),
            E("EventLog:Microsoft-Windows-Windows Defender/Operational", "EV-DEF", "r", 0, eventId: "1116", f: [("Threat Name", "Trojan:Win32/X"), ("Path", @"file:_C:\a\virus.exe")]),
        ], [], "STATIE-DEMO");

        Assert.Equal(["a rulat", "a rulat", "a accesat la pornire"], RowsOf(g, exe).Select(r => r.Relation));
        var listed = Assert.Single(RowsOf(g, script));                          // one list for both runs, and it does not say which of them
        Assert.Equal(("a accesat la pornire", ""), (listed.Relation, listed.TimeUtc));
        Assert.Contains("nu spune după care", listed.Reason);
        Assert.Equal(("a rulat", hour), RowsOf(g, @"C:\a\bam.exe").Select(r => (r.Relation, r.TimeUtc)).Single());
        Assert.Contains("pornit din interfață", RowsOf(g, @"C:\a\pornit.exe").Single().Reason);
        Assert.Contains("nicio pornire din interfață nu este numărată", RowsOf(g, @"C:\a\folosit.exe").Single().Reason);
        Assert.Null(g.Find("File", "niciodata.exe"));                           // Windows lists it, nothing shows that it ran

        var station = RowsOf(g, @"C:\d\fara_domeniu.zip").Single();
        Assert.Equal(("a descărcat", "STATIE-DEMO", hour), (station.Relation, station.OtherLabel, station.TimeUtc));
        Assert.DoesNotContain("URL-ului final", station.Reason);
        Assert.All(RowsOf(g, @"C:\d\anulat.zip"), r => { Assert.Equal("sursă pentru", r.Relation); Assert.Contains("neterminată", r.Reason); });

        Assert.Equal([("instalat pe", hour), ("conectat la", hour)], GraphExplorer.EdgesOf(g, "Device:aa01").Select(r => (r.Relation, r.TimeUtc)));
        var address = GraphExplorer.EdgesOf(g, "IpAddress:192.0.2.10");
        Assert.Equal(["are adresa", "trafic spre"], address.Select(r => r.Relation));
        Assert.Contains("niciun răspuns la cererea de conectare", address[1].Reason);
        Assert.Equal(("←", "detectată în"), RowsOf(g, @"C:\a\virus.exe").Select(r => (r.Direction, r.Relation)).Single());
        Assert.Equal(["are adresa", "trafic spre"], GraphExplorer.PathBetween(g, "Domain:server.example", "IpAddress:10.0.0.5").Select(r => r.Relation));
    }

    [Fact]
    public void Snapshot_is_deterministic_json_with_hash()
    {
        var events = Incident();
        var g1 = EvidenceGraph.Build(events, Correlation.Run(events), "H");
        var g2 = EvidenceGraph.Build(events, Correlation.Run(events), "H");
        var (json, sha) = g1.Snapshot("C-1");
        Assert.Equal(sha, g2.Snapshot("C-1").Sha256);
        Assert.Contains("\"DOWNLOADED\"", json);
        Assert.Equal(64, sha.Length);
    }
}
