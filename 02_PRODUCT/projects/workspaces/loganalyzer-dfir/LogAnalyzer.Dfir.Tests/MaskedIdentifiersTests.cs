using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// M1: every kind of identifier is masked wherever a sentence, a file name or a cell puts it (review R10b: „10.0.0.5.” at the end of a sentence and „CASE-PC01-…” were printed in
/// clear), and the words that are not identifiers stay as they are. Synthetic values only.
/// </summary>
public class MaskedIdentifiersTests
{
    /// <summary>A masker that knows what the logs of a case name in their fields; the values with a form of their own (addresses, SIDs, paths) are not told to it.</summary>
    private static PiiMasker OfCase() => new PiiMasker().KnownHost("PC01").KnownHost("srv7.dep.example.org").KnownUser("popescu").KnownUser(@"CONTOSO\ionescu").KnownSerial("1A2B3C4D").KnownPerson("Ștefan Marinescu");

    public static TheoryData<string, string, string> Identifiers => new()
    {
        { "IPv4", "10.0.0.5", "10.0.0" },
        { "IPv6", "2001:db8:85a3::8a2e:370:7334", "85a3" },
        { "IPv6 scurt", "fe80::1c2b", "1c2b" },
        { "IPv6 cu zonă", "fe80::1c2b:3d4e:5f60:7182%12", "1c2b" },
        { "IPv6 întreg", "2001:0db8:85a3:0000:0000:8a2e:0370:7334", "85a3" },
        { "IPv4 în IPv6", "::ffff:10.0.0.5", "0.0.5" },
        { "MAC cu două puncte", "aa:bb:cc:dd:ee:01", "cc:dd" },
        { "MAC cu liniuțe", "AA-BB-CC-DD-EE-01", "CC-DD" },
        { "MAC cu puncte", "aabb.ccdd.ee01", "ccdd" },
        { "SID", "S-1-5-21-1111111111-2222222222-3333333333-1001", "2222222222" },
        { "SID Azure", "S-1-12-1-1111111111-2222222222-3333333333-4444444444", "2222222222" },
        { "e-mail", "ana.pop@firma.example", "ana.pop" },
        { "cont", "popescu", "popescu" },
        { "domeniu și cont", @"CONTOSO\ionescu", "CONTOSO" },
        { "domeniu și cont", @"CONTOSO\ionescu", "ionescu" },
        { "UNC", @"\\SRV-FILES\acte", "SRV-FILES" },
        { "UNC numai serverul", @"\\SRV-FILES", "SRV-FILES" },
        { "stație", "PC01", "PC01" },
        { "FQDN", "srv7.dep.example.org", "example" },
        { "FQDN necunoscut", "srv9.unitate.local", "unitate" },
        { "serie", "AA00000000000489", "0000489" },
        { "serie de volum", "1A2B3C4D", "1A2B" },
        { "serie de volum cu liniuță", "1A2B-3C4D", "3C4D" },
        { "GUID de volum", "Volume{d3000000-0000-11ee-8000-0a1b2c3d4e5f}", "0a1b2c3d4e5f" },
        { "volum Prefetch", @"\VOLUME{01dc3f5a6b7c8d9e-1a2b3c4d}", "1a2b3c4d" },
        { "instanță USB", @"USB\VID_0951&PID_1666\Zx9Qw2Lm7", "Zx9Qw2Lm7" },
        { "instanță USBSTOR", @"USBSTOR\Disk&Ven_X&Prod_Y&Rev_1.00\Zx9Qw2Lm7&0", "Zx9Qw2Lm7" },
        { "profil", @"C:\Users\georgescu", "georgescu" },
        { "fișier din profil", @"C:\Users\georgescu\Documents\plan.docx", "georgescu" },
        { "persoană", "Marinescu", "Marinescu" },
        { "persoană fără diacritice", "Stefan", "Stefan" },
    };

    private static readonly string[] Sentences =
    [
        "{0} apare în jurnal.", "Legătura a venit de la {0}.", "Legătura a venit de la {0}. Apoi s-a închis.", "De la {0}, la ora 10:20, s-a copiat un fișier.", "De la {0}; apoi nimic.", "De la {0}: refuzat.",
        "S-a găsit o urmă ({0}).", "S-a găsit „{0}”.", "S-a găsit „{0}”, apoi nimic.", "S-a găsit \"{0}\".", "{0}", "Proba E-0001 · {0} · citat", "Chiar {0}!", "Era {0}?", "Legătura cu {0}… s-a pierdut.",
    ];

    [Theory]
    [MemberData(nameof(Identifiers))]
    public void Every_kind_is_masked_at_every_place_of_a_sentence_and_in_a_cell(string kind, string value, string secret)
    {
        foreach (var sentence in Sentences)
        {
            var text = string.Format(System.Globalization.CultureInfo.InvariantCulture, sentence, value);
            var masker = OfCase();
            var masked = masker.Mask(text);
            Assert.False(masked.Contains(secret, StringComparison.OrdinalIgnoreCase), $"{kind}: „{text}” -> „{masked}”");
            Assert.Equal(masked, masker.Mask(masked));   // idempotent
            // the sentence around it stays, with its punctuation
            var parts = sentence.Split("{0}");
            Assert.True(masked.StartsWith(parts[0], StringComparison.Ordinal) && masked.EndsWith(parts[1], StringComparison.Ordinal), $"{kind}: „{text}” -> „{masked}”");
        }
    }

    [Theory]
    [MemberData(nameof(Identifiers))]
    public void The_place_in_the_sentence_never_changes_the_pseudonym(string kind, string value, string secret)
    {
        var masker = OfCase();
        var alone = masker.Mask(value);
        foreach (var sentence in Sentences)
            Assert.True(masker.Mask(string.Format(System.Globalization.CultureInfo.InvariantCulture, sentence, value)) == string.Format(System.Globalization.CultureInfo.InvariantCulture, sentence, alone), $"{kind} ({secret}): {sentence}");
    }

    [Fact]
    public void The_address_at_the_end_of_the_sentence_of_the_review_is_the_one_of_the_title()
    {
        var m = new PiiMasker();
        Assert.Equal("Parole încercate de la IP-1", m.Mask("Parole încercate de la 10.0.0.5"));
        Assert.Equal("S-au încercat parole de la adresa IP-1.", m.Mask("S-au încercat parole de la adresa 10.0.0.5."));
        Assert.Equal("versiunea 10.0.26100.1742, OID 1.3.6.1.4.1.311", m.Mask("versiunea 10.0.26100.1742, OID 1.3.6.1.4.1.311"));
        Assert.Equal("::ffff:127.0.0.1, 127.0.0.1, 255.255.255.0 și 224.0.0.251.", m.Mask("::ffff:127.0.0.1, 127.0.0.1, 255.255.255.0 și 224.0.0.251."));
    }

    [Theory]
    [InlineData("PC01")]
    [InlineData("S1")]
    [InlineData("PC")]
    [InlineData("X")]
    [InlineData("SERVER")]
    [InlineData("LAB-WS02")]
    [InlineData("STATIE-FOARTE-LUNGA")]
    public void The_station_in_the_id_of_a_case_is_masked_however_short_its_name(string station)
    {
        var info = new CaseInfo { CaseId = $"CASE-{station}-20261222-101500", Name = "Test", Host = station };
        var m = new PiiMasker().Learn(info, [], []);
        foreach (var text in new[] { $"Caz {info.CaseId} · Test", $"Raport_{info.CaseId}_mascat.pdf", $"folderul cazului „{info.CaseId}”.", info.CaseId })
        {
            var masked = m.Mask(text);
            Assert.DoesNotContain($"-{station}-", masked, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("CASE-Statie-1-20261222-101500", masked);
        }
        Assert.Equal("LIVE-Statie-1", new PiiMasker().Learn(new CaseInfo { CaseId = "LIVE-" + station, Name = "t" }, [], []).Mask("LIVE-" + station));
    }

    [Theory]
    [InlineData("CV_popescu.docx", "CV_Utilizator-1.docx")]
    [InlineData("popescu-evaluare 2026.pdf", "Utilizator-1-evaluare 2026.pdf")]
    [InlineData("scan-popescu_v2.pdf", "scan-Utilizator-1_v2.pdf")]
    [InlineData("PC01_log.txt și raport-pc01.txt", "Statie-1_log.txt și raport-Statie-1.txt")]
    [InlineData("HKU\\S-1-5-21-1-2-3-1001_Classes", "HKU\\SID-1_Classes")]
    [InlineData("captura_10.0.0.5.pcap", "captura_IP-1.pcap")]
    [InlineData("export_ana.pop@firma.example_2026.eml", "email-1@mascat.invalid_2026.eml")]
    [InlineData("jurnal_srv7.dep.example.org-20261222.log", null)]
    [InlineData("popescului și popescu1", "popescului și Utilizator-1_1")]
    public void A_name_joined_to_other_words_is_masked_too_but_never_inside_a_longer_word(string text, string? expected)
    {
        var masked = new PiiMasker().KnownHost("PC01").KnownUser("popescu").Mask(text);
        if (expected is not null) Assert.Equal(expected, masked);
        Assert.DoesNotContain("example.org", OfCase().Mask(text));
    }

    [Fact]
    public void One_serial_in_every_notation_is_one_pseudonym()
    {
        foreach (var first in new[] { "1A2B-3C4D", "1A2B3C4D", "1a2b3c4d" })
        {
            var m = new PiiMasker().KnownSerial(first);
            Assert.Equal("Serial-1, Serial-1, serie de volum Serial-1, \\VOLUME{Serial-1}\\WINDOWS", m.Mask("1A2B-3C4D, 1A2B3C4D, serie de volum 1a2b3c4d, \\VOLUME{01dc3f5a6b7c8d9e-1a2b3c4d}\\WINDOWS"));
        }
        var d = new PiiMasker().KnownSerial("WD-WX11A1234567");
        Assert.Equal("Serial-1 și Serial-1", d.Mask("WD-WX11A1234567 și WDWX11A1234567"));
        var v = new PiiMasker();
        Assert.Equal(@"Volume{Serial-1} montat, MountPoints2\{Serial-1}, {4d36e972-e325-11ce-bfc1-08002be10318}",
            v.Mask(@"Volume{d3000000-0000-11ee-8000-0a1b2c3d4e5f} montat, MountPoints2\{D3000000-0000-11EE-8000-0A1B2C3D4E5F}, {4d36e972-e325-11ce-bfc1-08002be10318}"));
    }

    [Theory]
    [InlineData("contul popes…", "contul Utilizator-1…")]
    [InlineData("fișierul CV_popes…", "fișierul CV_Utilizator-1…")]
    [InlineData(@"C:\Users\popes…", @"C:\Users\Utilizator-1…")]
    [InlineData("de la 10.20.30…", "de la IP-1…")]
    [InlineData("S-1-5-21-1111111111-22222…", "SID-1…")]
    [InlineData("seria SN77AB…", "seria Serial-1…")]
    [InlineData("adaptor aa:bb:cc:d…", "adaptor MAC-1…")]
    [InlineData("contul popescu…", "contul Utilizator-1…")]
    [InlineData("SHA-256 4f9a0b1c2d3e4f5a…", "SHA-256 4f9a0b1c2d3e4f5a…")]
    [InlineData("primele 102… din listă, popularea bazei…", "primele 102… din listă, popularea bazei…")]
    public void A_name_cut_at_the_end_of_a_quote_is_masked_like_the_whole_one(string text, string expected)
    {
        var m = new PiiMasker().KnownUser("popescu").KnownSerial("SN77AB1234");
        m.Mask("10.20.30.40, S-1-5-21-1111111111-2222222222-3333333333-1001, aa:bb:cc:dd:ee:01, 102.1.1.1");
        Assert.Equal(expected, m.Mask(text));
    }

    [Fact]
    public void An_account_of_two_letters_is_masked_only_where_the_text_says_that_it_is_an_account()
    {
        var m = new PiiMasker().KnownUser("ab").KnownUser("de").KnownUser("ion");
        Assert.Equal("contul Utilizator-1 a intrat", m.Mask("contul ab a intrat"));
        Assert.Equal("contul „Utilizator-1” și LAB\\Utilizator-1", m.Mask("contul „ab” și LAB\\ab").Replace("Domeniu-1", "LAB"));
        Assert.Equal("Utilizator-1", m.Mask("ab"));                     // a cell of a table
        Assert.Equal("Utilizator-1, Utilizator-3, SYSTEM", m.Mask("ab, ion, SYSTEM"));
        Assert.Equal(@"C:\Users\Utilizator-1\x.txt", m.Mask(@"C:\Users\ab\x.txt"));
        Assert.Equal("fișierul ab.txt de pe stick", m.Mask("fișierul ab.txt de pe stick"));
    }

    [Fact]
    public void Persons_of_the_registers_are_learned_from_the_sentences_of_the_analysis()
    {
        static Finding F(string description) => new() { FindingId = "F-1", RuleId = "R", Title = "t", Description = description };
        var m = new PiiMasker().Learn(null,
        [
            F("Registru: 12 (tip USB, nivel secret de serviciu, atribuit Ionescu Dan, zona nespecificată)."),
            F("utilizatorul observat (popescu) diferă de utilizatorul atribuit (Vasilescu Ana)"),
            F("utilizatorul care a folosit suportul nu a putut fi stabilit din sursele colectate (registrul îl atribuie lui Georgescu Radu)"),
            F("Corespunde transferului înregistrat T-7 (2026-12-01 10:00, Dumitrescu Mihai, USB SER12345, aprobat de cpt. Stanciu Horia)."),
            F("Registru: 13 (tip USB, nivel secret, atribuit nespecificat, zona nespecificată)."),
        ], []);
        foreach (var name in new[] { "Ionescu", "Vasilescu", "Georgescu", "Dumitrescu", "Stanciu", "Horia", "Radu" })
        {
            Assert.DoesNotContain(name, m.Mask($"Semnat de {name}, CV_{name}.docx, {name.ToUpperInvariant()}."), StringComparison.OrdinalIgnoreCase);
        }
        Assert.Contains("nespecificat", m.Mask("atribuit nespecificat"));
    }

    [Theory]
    [InlineData("Nesecret, exemplarul 1, resp. Stoica Dan", "Nesecret, exemplarul 1, resp. Utilizator-1")]
    [InlineData("Secret de serviciu, întocmit de cpt. ing. Stoica Dan, ex. unic", "Secret de serviciu, întocmit de cpt. ing. Utilizator-1, ex. unic")]
    [InlineData("SECRET DE SERVICIU, exemplarul 2", "SECRET DE SERVICIU, exemplarul 2")]
    [InlineData("Strict Secret de Importanță Deosebită", "Strict Secret de Importanță Deosebită")]
    public void A_person_the_operator_typed_in_the_marking_is_masked_and_the_level_stays(string marking, string expected)
    {
        var m = new PiiMasker().Learn(new CaseInfo { CaseId = "C-1", Name = "n", Scope = new CaseScope { Marking = marking } }, [], []);
        Assert.Equal($"Marcaj: {expected} (marcaj introdus manual, neverificat de aplicație)", m.Mask(LogAnalyzer.Dfir.Reporting.MarkingText.Line(marking)));
    }

    [Fact]
    public void A_surname_shared_by_two_accounts_points_to_neither()
    {
        var m = new PiiMasker().KnownUser("ion.popescu").KnownUser("maria.popescu");
        var file = m.Mask("CV_popescu.docx");
        Assert.DoesNotContain("popescu", file);
        Assert.DoesNotContain(m.User("ion.popescu") + ".", file);
        Assert.DoesNotContain(m.User("maria.popescu") + ".", file);
        Assert.Equal("CV_" + new PiiMasker().KnownUser("ion.popescu").User("ion.popescu") + ".docx", new PiiMasker().KnownUser("ion.popescu").Mask("CV_popescu.docx"));
    }

    [Fact]
    public void A_path_without_anything_after_the_profile_folder_keeps_the_rest_of_the_sentence()
    {
        var m = new PiiMasker().KnownUser("ion popescu");
        Assert.Equal(@"Folderul C:\Users\Utilizator-1 a fost șters.", m.Mask(@"Folderul C:\Users\ion popescu a fost șters."));
        Assert.Equal(@"Folderul C:\Users\Utilizator-2 a fost șters.", m.Mask(@"Folderul C:\Users\georgescu a fost șters."));
        Assert.Equal(@"Folderul C:\Users\Utilizator-3, apoi D:\Users\Utilizator-3\x", m.Mask(@"Folderul C:\Users\Ana Pop, apoi D:\Users\Ana Pop\x"));
        Assert.Equal(@"{""cale"":""C:\\Users\\Utilizator-2\\a.txt"",""prog"":""C:\\Windows\\System32\\cmd.exe""}", m.Mask(@"{""cale"":""C:\\Users\\georgescu\\a.txt"",""prog"":""C:\\Windows\\System32\\cmd.exe""}"));
        Assert.Equal("file:///C:/Users/Utilizator-3/Desktop/plan.docx", m.Mask("file:///C:/Users/Ana%20Pop/Desktop/plan.docx"));
        Assert.Equal(@"C:\Users\Public.", m.Mask(@"C:\Users\Public."));
    }

    [Fact]
    public void Servers_are_masked_in_every_form_of_a_network_path()
    {
        foreach (var path in new[] { @"\\SRV-ACTE\doc$\plan.docx", @"\\?\UNC\SRV-ACTE\doc", @"\Device\Mup\SRV-ACTE\doc\a.exe", @"\Device\LanmanRedirector\;Z:0000000000012345\SRV-ACTE\doc", "file://SRV-ACTE/doc/plan.docx", "http://srv-acte:8080/x", "https://srv-acte/", @"Locul:\\SRV-ACTE\doc", @"\\srv-acte.unitate.ro\doc", @"\\\\SRV-ACTE\\doc" })
            Assert.DoesNotContain("srv-acte", new PiiMasker().Mask(path), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_computer_account_and_the_domain_of_an_account_do_not_say_the_station_or_the_institution()
    {
        var e = new TimelineEvent { Time = Timestamp.FromUtc(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), "", "t"), Source = "EventLog:Security", EvidenceId = "E-1", User = "SRV44$", Host = "10.0.0.7", Summary = "4624 SRV44$ din MINISTER" };
        e.Fields["SubjectUserName"] = "PC77$"; e.Fields["SubjectDomainName"] = "MINISTER"; e.Fields["TargetDomainName"] = "NT AUTHORITY"; e.Fields["WorkstationName"] = @"\\PC88";
        var m = PiiMasker.FromTimeline([e]);
        var x = m.Mask(e);
        var all = string.Join("\n", new[] { x.User, x.Host, x.Summary }.Concat(x.Fields.Values));
        foreach (var secret in new[] { "SRV44", "PC77", "PC88", "MINISTER", "10.0.0.7" }) Assert.DoesNotContain(secret, all);
        Assert.Contains("NT AUTHORITY", all);
        Assert.Equal("Seria 10 are 10 rânduri", m.Mask("Seria 10 are 10 rânduri"));   // the first number of an address is never learned as a station
    }

    /// <summary>What a reader needs to stay readable, with a masker that knows accounts and stations made of ordinary words.</summary>
    [Fact]
    public void Ordinary_sentences_stay_unchanged()
    {
        var m = new PiiMasker().KnownHost("SERVER").KnownHost("PC01").KnownUser("admin").KnownUser("audit").KnownUser("ion").KnownUser("popescu").KnownUser(@"NT SERVICE\MSSQLSERVER").KnownUser("necunoscut")
            .KnownUser("DWM-1").KnownPerson("Popescu Ion").KnownPerson("nespecificat").KnownHost("necunoscut").KnownSerial("0000-0000");
        foreach (var sentence in new[]
        {
            "Raportul a fost făcut de aplicație la ora 14:05:30, pe 22.12.2026.",
            "S-au găsit 3 constatări grave; una cere confirmarea unui analist.",
            "Windows Server 2025, versiunea 10.0.26100.1742.",
            "Un server de fișiere nu este o probă.",
            "Jurnalul de securitate a fost șters (System 104, Security 1102).",
            "Acțiunea nu dovedește intenția; ionizarea aerului nu are legătură.",
            "Regula AUDIT-LOG-CLEARED și regula REMOTE-RDP-INTERNAL.",
            "Contul care a făcut acțiunea este necunoscut.",
            "Suportul nu este înregistrat; seria nu este cunoscută.",
            @"Cheia HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Run.",
            @"C:\Windows\System32\cmd.exe și C:\Program Files\Aplicatie\a.exe",
            "Contul SYSTEM (S-1-5-18) și grupul S-1-5-32-544.",
            "Serviciul MSSQLSERVER a pornit.",
            "Amprenta E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855, prescurtat SHA-256 E3B0C44298FC1C14….",
            "[System.Convert]::FromBase64String și [System.DirectoryServices.ActiveDirectory.Domain]::GetCurrentDomain()",
            "www.microsoft.com, update.microsoft.com și powershell.exe",
            @"Regula caută \\Temp\\evil.exe și \d+\w.",
            "Între 10:20:30 și 10:20:45; raport 1:2:3.",
            "Lista are 1.234 de rânduri, 12,5% din total.",
            "https://localhost:8080/ și http://127.0.0.1/",
            "Capitolul 1.2.3, pasul 4.",
        })
            Assert.Equal(sentence, m.Mask(sentence));
    }

    [Fact]
    public void An_account_named_like_a_pseudonym_does_not_break_the_pseudonyms()
    {
        var m = new PiiMasker().KnownUser("popescu").KnownUser("Serial").KnownUser("utilizator").KnownUser("IP");
        var once = m.Mask("popescu, 10.0.0.5 și AA00000000000489");
        Assert.Equal("Utilizator-1, IP-1 și Serial-1", once);
        Assert.Equal(once, m.Mask(once));
    }

    [Fact]
    public void A_text_that_cannot_be_checked_in_time_is_left_out_and_said()
    {
        Assert.Contains("omis", PiiMasker.NotChecked);
        // long texts of the logs (scripts, encoded commands) are masked, not refused
        var m = OfCase();
        var script = string.Concat(Enumerable.Repeat("$x = 'aGVsbG8gd29ybGQ' + \"C:\\Users\\georgescu\\a.txt\"; ", 2000)) + "popescu";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var masked = m.Mask(script);
        Assert.DoesNotContain("georgescu", masked);
        Assert.DoesNotContain("popescu", masked);
        Assert.NotEqual(PiiMasker.NotChecked, masked);
        Assert.NotEqual(PiiMasker.NotChecked, m.Mask(new string('a', 200_000) + " 10.0.0.5"));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), sw.Elapsed.ToString());
    }

    [Fact]
    public void Two_maskers_of_one_case_number_everything_the_same_way_and_the_timeline_brings_nothing_new()
    {
        var info = new CaseInfo { CaseId = "CASE-PC01-20261222-101500", Name = "Test", Host = "PC01", User = "popescu" };
        static TimelineEvent Row(string summary, string user = "") => new() { Time = Timestamp.FromUtc(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), "", "t"), Source = "s", EvidenceId = "E-1", Summary = summary, User = user };
        TimelineEvent[] timeline = [Row("de la 10.0.0.9 și ana@firma.ro"), Row("de la 10.0.0.5, SID S-1-5-21-1-2-3-1001", "ionescu"), Row(@"\\SRV5\x, aa:bb:cc:dd:ee:01")];
        Finding[] findings = [new() { FindingId = "F-1", RuleId = "R", Title = "Parole de la 10.0.0.5", Description = "de la adresa 10.0.0.5.", User = "georgescu", Host = "PC01" }];
        PiiMasker a = PiiMasker.ForCase(info, timeline, findings, []), b = PiiMasker.ForCase(info, timeline, findings, []);
        a.Mask("10.0.0.77"); a.Mask(findings[0].Title);                       // the report prints its own lines first
        foreach (var e in timeline) { var before = b.Entries.Count; Assert.Equal(a.Mask(e).Summary, b.Mask(e).Summary); Assert.Equal(before, b.Entries.Count); }
        Assert.Equal(a.Mask("Parole de la 10.0.0.5"), b.Mask("Parole de la 10.0.0.5"));
        Assert.Equal(a.Mask("contul georgescu"), b.Mask("contul georgescu"));
        Assert.DoesNotContain("georgescu", b.Mask("contul georgescu"));
    }
}
