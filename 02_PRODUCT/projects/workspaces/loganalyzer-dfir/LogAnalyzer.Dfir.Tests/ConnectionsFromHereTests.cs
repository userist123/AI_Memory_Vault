using System.Text;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Case;
using LogAnalyzer.Dfir.IO;
using LogAnalyzer.Dfir.Language;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Parsing;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Dfir.RemoteTools;
using LogAnalyzer.Dfir.Tests.Synthetic;
using LogAnalyzer.Dfir.Windows.Acquisition;
using LogAnalyzer.Dfir.Windows.Investigation;
using LogAnalyzer.Dfir.Windows.Parsers;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>The computers an account connected to from the station (Remote Desktop, network drives, PuTTY, WinSCP), read from synthetic NTUSER hives.</summary>
public sealed class ConnectionsFromHereTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 11, 20, 8, 0, 0, DateTimeKind.Utc);
    private const string Rdp = ConnectionsFromHere.RemoteDesktopKey, Kept = "; urma este păstrată în profilul „user”. ";
    private readonly string _dir = Directory.CreateTempSubdirectory("conexiuni_").FullName;

    public void Dispose()
    {
        foreach (var f in Directory.GetFiles(_dir, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);   // the evidence of a case is read-only
        Directory.Delete(_dir, true);
    }

    private string Hive(Action<RegfBuilder.Key> fill, Action<byte[]>? change = null)
    {
        var root = new RegfBuilder.Key("ROOT", T0);
        fill(root);
        var f = Path.Combine(_dir, Guid.NewGuid().ToString("N"), "NTUSER.DAT");
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        var bytes = RegfBuilder.Build(root, "NTUSER.DAT");
        change?.Invoke(bytes);
        File.WriteAllBytes(f, bytes);
        return f;
    }

    /// <summary>A key with a time of its own.</summary>
    private static RegfBuilder.Key At(RegfBuilder.Key root, string parent, string name, DateTime written)
    {
        var k = new RegfBuilder.Key(name, written);
        root.Sub(parent).Children.Add(k);
        return k;
    }

    private (List<TimelineEvent> Rows, ParseResult Result) Parse(Action<RegfBuilder.Key> fill, string originalPath = @"C:\Users\user\NTUSER.DAT", Action<byte[]>? change = null, bool withSearches = false)
    {
        var file = Hive(fill, change);
        var item = new EvidenceItem { EvidenceId = "EV-1", CaseId = "C", Source = "Registry", SourceType = "ntuser_hive", StoredPath = file, OriginalPath = originalPath };
        var sink = new ListSink();
        var r = new UserHiveParser().Parse(item, file, sink, default);
        return (sink.Events.Where(e => e.Source == ConnectionsFromHere.EventSource || withSearches && e.Source == UserActivityAnalysis.Searches).ToList(), r);
    }

    [Fact]
    public void Remote_Desktop_gives_one_row_for_an_address_that_is_in_the_list_and_among_the_servers()
    {
        var (rows, r) = Parse(k =>
        {
            var list = At(k, Rdp, "Default", T0.AddDays(3));
            list.Value("MRU1", RegfBuilder.String, "srv01.unitate.example");
            list.Value("MRU0", RegfBuilder.String, "192.0.2.15");
            list.Value("MRU2", RegfBuilder.String, "SRV02:3390");
            At(k, Rdp + @"\Servers", "SRV01.unitate.example", T0.AddDays(1)).Value("UsernameHint", RegfBuilder.String, @"UNITATE\ion.popescu");
            At(k, Rdp + @"\Servers", "arhiva", T0.AddDays(2));
        });
        Assert.Equal(["192.0.2.15", "srv01.unitate.example", "SRV02:3390", "arhiva"], rows.Select(e => e.Fields["RemoteAddress"]));
        Assert.All(rows, e => Assert.Equal((ConnectionsFromHere.Started, ConnectionsFromHere.RemoteDesktop, "user", "", ""), (e.EventId, e.Provider, e.User, e.Path, e.Process)));
        // the newest of the list has the time of the list, a server that of its own key, the others none
        Assert.Equal([T0.AddDays(3), T0.AddDays(1), null, T0.AddDays(2)], rows.Select(e => e.Time.Utc?.UtcDateTime));
        Assert.Equal("Conexiune pornită din acest profil prin Remote Desktop spre „192.0.2.15” (poziția 1 în listă)" + Kept + "Nu arată dacă a reușit.", rows[0].Summary);
        Assert.Equal(@"Conexiune pornită din acest profil prin Remote Desktop spre „srv01.unitate.example”, cu numele de utilizator „UNITATE\ion.popescu” (poziția 2 în listă)" + Kept + "Nu arată dacă a reușit.", rows[1].Summary);
        Assert.Equal(("192.0.2.15", "", null), (rows[0].RemoteIp, rows[0].Dns, rows[0].RemotePort));
        Assert.Equal(("", "SRV02", 3390), (rows[2].RemoteIp, rows[2].Dns, rows[2].RemotePort));
        Assert.Equal(@"NTUSER\Software\Microsoft\Terminal Server Client\Servers\SRV01.unitate.example\UsernameHint", rows[1].Locator);
        Assert.Equal("Remote Desktop: ultima scriere a cheii (ora celei mai noi intrări)", TimeSources.Ro(rows[0].TimeSemantics));
        Assert.Equal("ultima scriere a cheii de registru", TimeSources.Ro(rows[1].TimeSemantics));
        Assert.Equal("Remote Desktop: fără oră proprie (numai cea mai nouă intrare are ora cheii)", TimeSources.Ro(rows[2].TimeSemantics));
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == ConnectionsFromHere.EventSource);
    }

    [Fact]
    public void Network_drives_are_connections_and_the_list_of_the_window_only_addresses()
    {
        var (rows, _) = Parse(k =>
        {
            var z = At(k, "Network", "z", T0.AddDays(1));
            z.Value("RemotePath", RegfBuilder.String, @"\\NAS01\contabilitate");
            z.Value("UserName", RegfBuilder.Dword, 0);   // the account that is signed in
            var y = At(k, "Network", "Y", T0.AddDays(2));
            y.Value("RemotePath", RegfBuilder.String, @"\\192.0.2.20\arhiva");
            y.Value("UserName", RegfBuilder.String, @"NAS02\operator");
            var list = At(k, @"Software\Microsoft\Windows\CurrentVersion\Explorer", "Map Network Drive MRU", T0.AddDays(5));
            list.Value("a", RegfBuilder.String, @"\\NAS01\contabilitate");
            list.Value("b", RegfBuilder.String, @"\\NAS03\vechi");
            list.Value("c", RegfBuilder.String, @"\\NAS04\vechi");
            list.Value("MRUList", RegfBuilder.String, "bax");
        });
        Assert.Equal(
        [
            @"Conexiune pornită din acest profil: unitatea de rețea Y: spre „\\192.0.2.20\arhiva”, cu numele de utilizator „NAS02\operator”" + Kept + "Nu arată ce fișiere au fost deschise.",
            @"Conexiune pornită din acest profil: unitatea de rețea Z: spre „\\NAS01\contabilitate”" + Kept + "Nu arată ce fișiere au fost deschise.",
            @"Adresă din lista ferestrei de conectare a unităților de rețea: „\\NAS03\vechi” (poziția 1 în listă)" + Kept + "Nu arată că s-a pornit o conexiune.",
            @"Adresă din lista ferestrei de conectare a unităților de rețea: „\\NAS04\vechi”" + Kept + "Nu arată că s-a pornit o conexiune.",
        ], rows.Select(e => e.Summary));
        Assert.Equal([ConnectionsFromHere.Started, ConnectionsFromHere.Started, ConnectionsFromHere.Saved, ConnectionsFromHere.Saved], rows.Select(e => e.EventId));
        Assert.Equal([T0.AddDays(2), T0.AddDays(1), T0.AddDays(5), null], rows.Select(e => e.Time.Utc?.UtcDateTime));
        Assert.Equal(["192.0.2.20", "NAS01", "NAS03", "NAS04"], rows.Select(e => e.Dns + e.RemoteIp));
    }

    [Fact]
    public void A_key_accepted_in_PuTTY_is_a_connection_and_a_saved_session_is_not_and_no_password_is_shown()
    {
        var (rows, _) = Parse(k =>
        {
            var keys = At(k, ConnectionsFromHere.PuttyKey, "SshHostKeys", T0.AddDays(4));
            keys.Value("ssh-ed25519@22:srv01", RegfBuilder.String, "0x1,0x2");
            keys.Value("rsa2@22:srv01", RegfBuilder.String, "0x1,0x2");
            keys.Value("ssh-ed25519@2222:2001:db8::7", RegfBuilder.String, "0x1,0x2");
            var s = At(k, ConnectionsFromHere.PuttyKey + @"\Sessions", "server%20date", T0.AddDays(1));
            s.Value("HostName", RegfBuilder.String, "ion.popescu@srv02"); s.Value("UserName", RegfBuilder.String, ""); s.Value("PortNumber", RegfBuilder.Dword, 22); s.Value("Protocol", RegfBuilder.String, "ssh");
            s.Value("ProxyPassword", RegfBuilder.String, "Parola-1-Secreta");
            At(k, ConnectionsFromHere.PuttyKey + @"\Sessions", "Default%20Settings", T0).Value("PortNumber", RegfBuilder.Dword, 22);
            var w = At(k, ConnectionsFromHere.WinScpKey + @"\Sessions", "ion@srv03", T0.AddDays(2));
            w.Value("HostName", RegfBuilder.String, "srv03.unitate.example"); w.Value("UserName", RegfBuilder.String, "ion"); w.Value("Password", RegfBuilder.String, "A35C755E6D593D323332333133292F6D6B");
        });
        Assert.Equal(
        [
            "Conexiune pornită din acest profil prin PuTTY spre „srv01”, portul 22" + Kept + "Cheia unui server se păstrează după ce el a răspuns și cheia a fost acceptată; nu arată cu ce cont s-a intrat.",
            "Conexiune pornită din acest profil prin PuTTY spre „2001:db8::7”, portul 2222" + Kept + "Cheia unui server se păstrează după ce el a răspuns și cheia a fost acceptată; nu arată cu ce cont s-a intrat.",
            "Adresă salvată în PuTTY, sesiunea „server date”, are o parolă de proxy salvată: „srv02”, portul 22, cu numele de utilizator „ion.popescu”" + Kept + "Nu arată că s-a pornit o conexiune.",
            "Adresă salvată în WinSCP, sesiunea „ion@srv03”, are o parolă salvată: „srv03.unitate.example”, cu numele de utilizator „ion”" + Kept + "Nu arată că s-a pornit o conexiune.",
        ], rows.Select(e => e.Summary));
        Assert.Equal([null, null, T0.AddDays(1), T0.AddDays(2)], rows.Select(e => e.Time.Utc?.UtcDateTime));
        Assert.Equal("fără oră proprie (cheia nu spune care intrare este cea mai nouă)", TimeSources.Ro(rows[0].TimeSemantics));
        Assert.All(rows, e => Assert.DoesNotContain("Secreta", e.Summary + e.Locator + e.Notes + string.Join("|", e.Fields.Values)));
        Assert.All(rows, e => Assert.DoesNotContain("A35C755E", e.Summary + e.Locator + e.Notes + string.Join("|", e.Fields.Values)));
    }

    [Fact]
    public void Written_names_and_values_are_cut_and_cleaned_and_never_taken_for_a_program_or_an_address()
    {
        var hostile = new string('u', 32 * 1024);
        var (rows, r) = Parse(k =>
        {
            var list = At(k, Rdp, "Default", T0);
            list.Value("MRU0", RegfBuilder.String, "=cmd|' /C calc'!A0");
            list.Value("MRU1", RegfBuilder.String, "srv\u202e01\r\nrând nou;fals");
            list.Value("MRU2", RegfBuilder.Dword, 7);
            list.Value("MRU3", RegfBuilder.String, "");
            list.Value("MRU4", RegfBuilder.String, "a|b „c” d");
            list.Value("MRUx", RegfBuilder.String, "nu-este-o-poziție");
            At(k, Rdp + @"\Servers", new string('a', 255), T0).Value("UsernameHint", RegfBuilder.String, hostile);
            At(k, Rdp + @"\Servers", "a|b%0D%0A", T0).Value("UsernameHint", RegfBuilder.Binary, new byte[] { 1, 2, 3 });
            At(k, Rdp + @"\Servers", "[2001:db8::1]:3390", T0);
            var s = At(k, ConnectionsFromHere.PuttyKey + @"\Sessions", "a%5Cb%0D%0A%1B%FF%zz", T0);
            s.Value("HostName", RegfBuilder.String, "calc.exe"); s.Value("PortNumber", RegfBuilder.Dword, 99_999);
            var keys = At(k, ConnectionsFromHere.PuttyKey, "SshHostKeys", T0);
            foreach (var bad in new[] { "fără-formă", "@22:srv", "rsa2@:srv", "rsa2@99999:srv", "rsa2@22:" }) keys.Value(bad, RegfBuilder.String, "0x1");
        });
        Assert.All(rows, e =>
        {
            Assert.DoesNotContain(e.Summary + e.Locator + e.Dns + string.Concat(e.Fields.Values), char.IsControl);
            Assert.DoesNotContain('\u202e', e.Summary + e.Locator);
            Assert.True(e.Summary.Length < 1_000 && e.Locator.Length < 1_500, "lungime");
            Assert.Equal(("", ""), (e.Path, e.Process));
        });
        var formula = rows.Single(e => e.Summary.Contains("=cmd"));
        Assert.StartsWith("Conexiune pornită din acest profil prin Remote Desktop spre „=cmd|' /C calc'!A0” (nu are forma unei adrese)", formula.Summary);
        Assert.Equal(("", ""), (formula.Dns, formula.RemoteIp));
        Assert.Equal(("", ""), (rows.Single(e => e.Summary.Contains("fals")).Dns, rows.Single(e => e.Summary.Contains("a|b%")).Dns));
        Assert.Contains("„a|b \"c\" d” (nu are forma unei adrese) (poziția 5 în listă); urma", rows.Single(e => e.Summary.Contains("a|b \"c")).Summary);
        var v6 = rows.Single(e => e.RemoteIp.Length > 0);
        Assert.Equal(("2001:db8::1", 3390), (v6.RemoteIp, v6.RemotePort));
        Assert.Contains("spre „[2001:db8::1]:3390”; urma", v6.Summary);
        var session = rows.Single(e => e.Provider == ConnectionsFromHere.Putty);
        Assert.Contains(@"sesiunea „a\b", session.Summary);
        Assert.Null(session.RemotePort);
        Assert.Contains(r.Gaps, g => g.Reason == "1 intrare din registrul contului (Remote Desktop) nu a putut fi citită (date corupte sau de altă formă)");
        Assert.Contains(r.Gaps, g => g.Reason == "5 intrări din registrul contului (PuTTY) nu au putut fi citite (date corupte sau de altă formă)");
        // nothing of it opens a row of its own in the exported table, and no cell begins a formula
        var csv = Path.Combine(_dir, "t.csv");
        TimelineCsv.Write(csv, rows);
        Assert.Equal(rows.Count, TimelineCsv.Read(csv).Count);
        Assert.DoesNotContain(File.ReadAllLines(csv), l => l.Contains(",=") || l.Contains(",\"="));
    }

    [Fact]
    public void The_hive_of_a_service_says_nothing_about_a_person_and_an_empty_one_says_nothing()
    {
        static void One(RegfBuilder.Key k) => At(k, Rdp + @"\Servers", "srv01", T0);
        var row = Assert.Single(Parse(One, @"C:\Windows\ServiceProfiles\NetworkService\NTUSER.DAT").Rows);
        Assert.Equal("Conexiune pornită din acest profil prin Remote Desktop spre „srv01”; urma este păstrată într-un registru de utilizator despre care nu se știe al cui este. Nu arată dacă a reușit.", row.Summary);
        Assert.Equal(("", ""), (row.User, row.Fields["Account"]));
        var (none, r) = Parse(_ => { });
        Assert.Empty(none);
        Assert.DoesNotContain(r.Gaps, g => g.Artifact == ConnectionsFromHere.EventSource);
    }

    [Fact]
    public void A_damaged_key_is_a_gap_and_the_rest_is_read()
    {
        static void Fill(RegfBuilder.Key k)
        {
            foreach (var name in new[] { "srv01", "STRICAT", "srv03" }) At(k, Rdp + @"\Servers", name, T0).Value("UsernameHint", RegfBuilder.String, "ion");
            At(k, Rdp, "Default", T0).Value("MRU0", RegfBuilder.String, "srv04");
            At(k, "Network", "Z", T0).Value("RemotePath", RegfBuilder.String, @"\\NAS01\date");
        }
        static int KeyOf(byte[] hive, string name) { int at = hive.AsSpan().IndexOf(Encoding.ASCII.GetBytes(name)); Assert.True(at > 0); return at - 0x4C; }
        // the values of one server lead out of the file
        var (rows, r) = Parse(Fill, change: bytes => BitConverter.GetBytes(0x7FFFFF00).CopyTo(bytes, KeyOf(bytes, "STRICAT") + 0x28));
        Assert.Equal(["srv04", "srv01", "srv03", "NAS01"], rows.Select(e => e.Dns));
        Assert.Contains(r.Gaps, g => g.Artifact == ConnectionsFromHere.EventSource && g.Reason == "1 intrare din registrul contului (Remote Desktop) nu a putut fi citită (date corupte sau de altă formă)");
        // the key of one server is no key any more: the reader cannot list its parent, the other places are read
        (rows, r) = Parse(Fill, change: bytes => bytes[KeyOf(bytes, "STRICAT")] = (byte)'x');
        Assert.Equal(["srv04", "NAS01"], rows.Select(e => e.Dns));
        Assert.Contains(r.Gaps, g => g.Artifact == ConnectionsFromHere.EventSource && g.Reason == "1 cheie din registrul contului (Remote Desktop) nu a putut fi citită, cu tot ce este în ea (date corupte)");
    }

    [Fact]
    public void More_entries_than_the_limit_are_said()
    {
        var (rows, r) = Parse(k =>
        {
            var keys = At(k, ConnectionsFromHere.PuttyKey, "SshHostKeys", T0);
            for (int i = 0; i < ConnectionsFromHere.MaxEntries + 5; i++) keys.Value($"rsa2@22:srv{i}", RegfBuilder.String, "0x1");
        });
        Assert.Equal(ConnectionsFromHere.MaxEntries, rows.Count);
        Assert.Contains(r.Gaps, g => g.Reason == "peste 2.000 de intrări într-o cheie (PuTTY); restul nu au fost citite");
    }

    // ---- the other places that read the rows ----

    private static void Station(RegfBuilder.Key k)
    {
        At(k, Rdp + @"\Servers", "srv-contab7", T0).Value("UsernameHint", RegfBuilder.String, @"CONTOSO\mihalache");
        At(k, Rdp + @"\Servers", "gw.partener.example", T0.AddDays(1)).Value("UsernameHint", RegfBuilder.String, "tudorache@intern");
        At(k, Rdp + @"\Servers", "localhost", T0);
        var z = At(k, "Network", "Z", T0.AddDays(2));
        z.Value("RemotePath", RegfBuilder.String, @"\\NAS-SEDIU7\Salarii Ionescu"); z.Value("UserName", RegfBuilder.String, "georgescu");
        At(k, ConnectionsFromHere.PuttyKey, "SshHostKeys", T0).Value("ssh-ed25519@22:203.0.113.9", RegfBuilder.String, "0x1");
        At(k, ConnectionsFromHere.PuttyKey + @"\Sessions", "calculatorul%20Mariei", T0).Value("HostName", RegfBuilder.String, "pc-maria9");
        At(k, ConnectionsFromHere.WinScpKey + @"\Sessions", "x", T0).Value("HostName", RegfBuilder.String, "strada Lalelelor nr 3");
    }

    private static readonly string[] Secrets = ["srv-contab7", "mihalache", "CONTOSO", "gw.partener", "partener.example", "tudorache", "NAS-SEDIU7", "Salarii", "Ionescu", "georgescu", "203.0.113.9", "Mariei", "pc-maria9", "Lalelelor", "stoenescu"];

    [Fact]
    public void The_masked_rows_name_no_computer_no_account_no_share_and_no_session_fresh_or_read_back()
    {
        var (rows, _) = Parse(Station, @"C:\Users\stoenescu\NTUSER.DAT");
        Assert.Equal(7, rows.Count);
        var csv = Path.Combine(_dir, "timeline.csv");
        TimelineCsv.Write(csv, rows);
        foreach (var timeline in new[] { rows, TimelineCsv.Read(csv) })
        {
            Assert.Equal(7, timeline.Count);
            var masker = PiiMasker.FromTimeline(timeline);
            foreach (var e in timeline)
            {
                var m = masker.Mask(e);
                var text = string.Join("\n", new[] { m.Summary, m.Dns, m.RemoteIp, m.User, m.Locator, m.Notes }.Concat(m.Fields.Values));
                Assert.All(Secrets, s => Assert.DoesNotContain(s, text, StringComparison.OrdinalIgnoreCase));
                Assert.Equal(m.Summary, masker.Mask(m.Summary));   // masking what is masked changes nothing
            }
            var drive = masker.Mask(timeline.Single(e => e.Summary.Contains("unitatea de rețea Z:")).Summary);
            Assert.Matches(@"^Conexiune pornită din acest profil: unitatea de rețea Z: spre „\\\\Statie-\d+\\\[ascuns\]”, cu numele de utilizator „Utilizator-\d+”; urma este păstrată în profilul „Utilizator-\d+”\. ", drive);
        }
    }

    /// <summary>A finding that cites such a row prints its fields as a quote, „RemoteAddress=…; SavedSession=…”: there the masker sees no sentence.</summary>
    [Fact]
    public void The_quote_of_a_row_hides_as_much_as_the_row()
    {
        var (rows, _) = Parse(k =>
        {
            Station(k);
            k.Sub(UserActivity.SearchesKey).Value("0", RegfBuilder.Binary, Encoding.Unicode.GetBytes("Lalelelor; strada=Mariei\0"));
        }, @"C:\Users\stoenescu\NTUSER.DAT", withSearches: true);
        Assert.Equal(8, rows.Count);
        var masker = PiiMasker.FromTimeline(rows);
        foreach (var e in rows)
        {
            var quote = LogAnalyzer.Dfir.Integrity.EvidenceQuote.From(e).Quote;
            Assert.Matches("(RemoteAddress|SearchedText)=", quote);
            var masked = masker.Mask(quote);
            Assert.All(Secrets, s => Assert.DoesNotContain(s, masked, StringComparison.OrdinalIgnoreCase));
            Assert.Equal(masked, masker.Mask(masked));
        }
    }

    [Theory]
    [InlineData(NetworkCategory.StandalonePc, "Stația este declarată izolată, dar probele arată adresele a 4 calculatoare la care s-a pornit o conexiune (nu se știe dacă a reușit): gw.partener.example, srv-contab7, NAS-SEDIU7 și încă 1, păstrate în profilul „stoenescu” (EV-1).")]
    [InlineData(NetworkCategory.AirGappedNetwork, "Stația este declarată izolată, dar probele arată adresele a 2 calculatoare la care s-a pornit o conexiune (nu se știe dacă a reușit): gw.partener.example, 203.0.113.9, păstrate în profilul „stoenescu” (EV-1).")]
    [InlineData(NetworkCategory.Connected, "")]
    public void On_a_station_declared_isolated_the_traces_are_set_beside_the_declaration_also_after_reopening(NetworkCategory network, string expected)
    {
        var (rows, _) = Parse(Station, @"C:\Users\stoenescu\NTUSER.DAT");
        var csv = Path.Combine(_dir, "timeline.csv");
        TimelineCsv.Write(csv, rows);
        var info = new CaseInfo { CaseId = "C", Name = "c", Host = "LAB-PC", Scope = new CaseScope { Network = network, SystemsInScope = ["LAB-PC"] } };
        Assert.Equal(expected, DeclaredIsolation.Doubt(info, rows));
        Assert.Equal(expected, DeclaredIsolation.Doubt(info, TimelineCsv.Read(csv)));
        // a saved address and the station itself are not a connection to another computer
        Assert.Equal("", DeclaredIsolation.Doubt(info, [.. rows.Where(e => e.EventId == ConnectionsFromHere.Saved || e.Dns == "localhost")]));
    }

    [Fact]
    public void One_computer_is_said_in_the_singular() =>
        Assert.Equal("Stația este declarată izolată, dar probele arată adresa unui calculator la care s-a pornit o conexiune (nu se știe dacă a reușit): srv01, păstrată în profilul „user” (EV-1).",
            DeclaredIsolation.Doubt(new CaseInfo { CaseId = "C", Name = "c", Host = "LAB-PC", Scope = new CaseScope { Network = NetworkCategory.StandalonePc, SystemsInScope = ["LAB-PC"] } }, Parse(k => At(k, Rdp + @"\Servers", "srv01", T0)).Rows));

    [Fact]
    public void The_page_of_the_activity_lists_the_connections_without_reading_them_as_paths()
    {
        var (rows, _) = Parse(Station);
        var report = UserActivityAnalysis.Analyze(rows, [new ClassifiedRoot(@"\\NAS-SEDIU7\Salarii Ionescu", [])], ["Z"]);
        Assert.Equal(7, report.Total);
        Assert.DoesNotContain(report.Items, i => i.IsRelevant);
        Assert.Contains("Coș de reciclare 0, conexiuni spre alte calculatoare 7)", report.Summary);
        var rdp = report.Items.Single(i => i.Path == "srv-contab7");
        Assert.Equal(("Conexiuni spre alte calculatoare (registrul contului)", "user", "ultima scriere a cheii din registru; nu este neapărat ora unei conexiuni", "—"), (rdp.SourceLabel, rdp.Who, rdp.TimeMeaning, rdp.Relevance));
        Assert.Equal("fără oră proprie: registrul nu spune când a fost", report.Items.Single(i => i.Path == "203.0.113.9").TimeMeaning);
    }

    [Fact]
    public void A_case_keeps_the_rows_and_opens_them_again_on_the_page_of_the_activity()
    {
        var file = Path.Combine(_dir, "probe", "Users", "user", "NTUSER.DAT");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.Copy(Hive(Station), file);
        var ws = InvestigationPipeline.NewCase(Path.Combine(_dir, "caz"), "conexiuni", TestScopes.Valid());
        InvestigationPipeline.Import(ws, [file]);
        var made = new InvestigationPipeline().Run(ws, CollectionProfile.Quick, collect: false);
        Assert.Equal(7, made.Timeline.Count(e => e.Source == ConnectionsFromHere.EventSource));
        var opened = CaseLoader.Open(ws.Root, recheck: false);
        Assert.True(opened.Case is not null, opened.RefusedReason);
        var again = opened.Case!.Result.Timeline.Where(e => e.Source == ConnectionsFromHere.EventSource).ToList();
        Assert.Equal(made.Timeline.Where(e => e.Source == ConnectionsFromHere.EventSource).Select(e => (e.Summary, e.EventId, e.Provider, e.Dns, e.RemoteIp, e.User)), again.Select(e => (e.Summary, e.EventId, e.Provider, e.Dns, e.RemoteIp, e.User)));
    }
}
