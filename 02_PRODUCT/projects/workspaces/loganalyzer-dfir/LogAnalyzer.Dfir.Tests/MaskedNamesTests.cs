using System.Text;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using LogAnalyzer.Testing;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review R12B of the masked outputs. The report leaves the institution: whoever reads it must not find out a station, an account or a person, and its sentences must stay true, also when
/// somebody chose the names on purpose (a station called „STATIE-01”, an account called „utilizator-5”). Synthetic values only.
/// </summary>
public class MaskedNamesTests
{
    private static TimelineEvent Row(string summary, string host = "", string user = "", params (string Key, string Value)[] fields)
    {
        var e = new TimelineEvent { Time = Timestamp.FromUtc(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), "", "t"), Source = "EventLog:Security", EvidenceId = "E-1", Summary = summary, Host = host, User = user, Locator = "x" };
        foreach (var (k, v) in fields) e.Fields[k] = v;
        return e;
    }

    // ---- names that read like a pseudonym ----

    [Theory]
    [InlineData("STATIE-01")]
    [InlineData("Statie-1")]
    [InlineData("statie-3")]
    [InlineData("Statie-2")]
    [InlineData("Stație-1")]
    [InlineData("Statie-7")]
    [InlineData("STATIE01")]
    [InlineData("MAC-01")]
    [InlineData("SERIAL-9")]
    [InlineData("IP-10-0-0-5")]
    [InlineData("Utilizator-1")]
    public void A_station_named_like_a_pseudonym_is_masked_everywhere_and_no_pseudonym_reads_like_it(string station)
    {
        var info = new CaseInfo { CaseId = $"CASE-{station}-20261222-101500", Name = "Test", Host = station, User = "ion.popescu" };
        TimelineEvent[] timeline =
        [
            Row($"Pe {station} s-a conectat contul ion.popescu", station, "ion.popescu", ("Computer", station + ".unitate.ro"), ("WorkstationName", "SRV-A")),
            Row($@"S-a copiat \\{station}\acte\raport_{station}.txt pe SRV-B", "SRV-B", "georgescu"),
        ];
        var m = PiiMasker.ForCase(info, timeline, [new Finding { FindingId = "F-1", RuleId = "R", Title = "Copiere de pe " + station, Description = station, Host = station }], []);
        var one = m.Host(station);
        Assert.Matches(@"^Statie-\d+$", one);
        Assert.Equal(3, new[] { one, m.Host("SRV-A"), m.Host("SRV-B") }.Distinct().Count());

        Assert.Equal($"Pe {one} s-a conectat contul {m.User("ion.popescu")}", m.Mask($"Pe {station} s-a conectat contul ion.popescu"));
        Assert.Equal($"Pe {one} și pe {one}.", m.Mask($"Pe {station.ToUpperInvariant()} și pe {station.ToLowerInvariant()}."));
        Assert.Equal(one, m.Mask(station));                                                     // a cell of a table
        Assert.Equal($"raport_{one}.txt", m.Mask($"raport_{station}.txt"));
        Assert.Equal($@"\\{one}\acte", m.Mask($@"\\{station}\acte"));
        Assert.Equal($"CASE-{one}-20261222-101500", m.Mask(info.CaseId));
        var row = m.Mask(timeline[0]);
        Assert.Equal((one, one), (row.Host, row.Fields["Computer"]));

        foreach (var text in timeline.Select(m.Mask).SelectMany(e => new[] { e.Summary, e.Host, e.User }.Concat(e.Fields.Values)).Append(m.Mask(info.CaseId)))
        {
            Assert.DoesNotContain(station, text, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(text, m.Mask(text));                                                   // masked text stays as it is
        }
        // no pseudonym is the real name in another spelling
        static string Bare(string s) => new([.. NameSpelling.Fold(s).Where(char.IsLetterOrDigit)]);
        Assert.DoesNotContain(m.Entries, e => Bare(e.Pseudonym).Replace("0", "") == Bare(station).Replace("0", ""));
    }

    [Theory]
    [InlineData("utilizator-5")]
    [InlineData("Utilizator-1")]
    [InlineData("UTILIZATOR-02")]
    [InlineData("Statie-1")]
    public void An_account_named_like_a_pseudonym_is_masked_and_no_pseudonym_reads_like_it(string account)
    {
        var m = PiiMasker.FromTimeline([Row($"contul {account} a deschis plan.docx", "PC01", account), Row("x", "PC01", "popescu"), Row("x", "PC02", "ionescu")], "PC01");
        var one = m.User(account);
        Assert.Matches(@"^Utilizator-\d+$", one);
        Assert.Equal(3, new[] { one, m.User("popescu"), m.User("ionescu") }.Distinct().Count());
        Assert.Equal($"contul {one} a deschis CV_{one}.docx", m.Mask($"contul {account} a deschis CV_{account}.docx"));
        Assert.Equal($@"C:\Users\{one}\x", m.Mask($@"C:\Users\{account}\x"));
        Assert.Equal($@"LAB\{one}", m.Mask($@"LAB\{account}").Replace(m.Mask("LAB\\popescu").Split('\\')[0], "LAB"));
        Assert.DoesNotContain(m.Entries, e => e.Pseudonym.Replace("-0", "-").Equals(account.Replace("-0", "-"), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_station_that_has_the_name_of_a_pseudonym_already_given_takes_it_back()
    {
        // the sentence of the review: „De pe Statie-2 s-a copiat pe Statie-2”
        var m = new PiiMasker().KnownHost("SRV-A").KnownHost("SRV-B").KnownHost("Statie-2");
        Assert.Equal("De pe Statie-4 s-a copiat pe Statie-3", m.Mask("De pe Statie-2 s-a copiat pe SRV-B"));
        Assert.Equal("Statie-1, Statie-3, Statie-4", string.Join(", ", m.Host("SRV-A"), m.Host("SRV-B"), m.Host("Statie-2")));
        // the case id of the station whose number was taken back says the new one
        var c = new PiiMasker().KnownCase("CASE-PC01-20261222-101500").KnownHost("STATIE-01");
        Assert.Equal("CASE-Statie-2-20261222-101500 și Statie-3", c.Mask("CASE-PC01-20261222-101500 și STATIE-01"));
    }

    [Fact]
    public void A_word_of_the_evidence_is_never_given_to_somebody_as_a_pseudonym()
    {
        // „Statie-1” is in the text of the first row only, no field names it; the address, the account and the mail likewise
        TimelineEvent[] rows = [Row("Notă: Statie-1, Utilizator-1, IP-1, email-1@mascat.invalid, SID-1", "PC01", "popescu"), Row("de la 10.0.0.5, ana@firma.ro, S-1-5-21-1-2-3-1001", "PC02", "ionescu")];
        var m = PiiMasker.FromTimeline(rows, "PC01");
        var all = string.Join(" | ", rows.Skip(1).Select(m.Mask).SelectMany(e => new[] { e.Summary, e.Host, e.User })) + m.Host("PC01") + m.User("popescu");
        foreach (var word in new[] { "Statie-1", "Utilizator-1", "IP-1", "email-1@", "SID-1" }) Assert.DoesNotContain(word + "|", all.Replace(" ", "|").Replace(",", "|") + "|");
    }

    // ---- one name in every spelling ----

    private static readonly string[] Written =
    [
        "Ștefănescu", "Ştefănescu", "Ștefănescu".Normalize(NormalizationForm.FormD), "Ştefănescu".Normalize(NormalizationForm.FormD), "Stefănescu", "Ștefanescu", "Stefanescu", "ștefănescu", "ŞTEFĂNESCU", "STEFANESCU",
    ];
    public static TheoryData<string> Spellings => new(Written);

    [Theory]
    [MemberData(nameof(Spellings))]
    public void A_name_is_one_name_with_a_comma_a_cedilla_decomposed_or_partly_without_diacritics(string spelling)
    {
        foreach (var known in Written)
        {
            foreach (var m in new[] { new PiiMasker().KnownPerson(known + " Ioniță"), new PiiMasker().KnownUser(known) })
            {
                Assert.Equal("CV_Utilizator-1.docx", m.Mask($"CV_{spelling}.docx"));
                Assert.Equal("lui Utilizator-1, apoi „Utilizator-1”; ședința a rămas.", m.Mask($"lui {spelling}, apoi „{spelling}”; ședința a rămas."));
                Assert.Equal(@"C:\Users\Utilizator-1\acte", m.Mask($@"C:\Users\{spelling}\acte"));
                Assert.Equal("contul Utilizator-1…", m.Mask($"contul {spelling[..^3]}…"));
            }
            var account = PiiMasker.FromTimeline([Row($@"LAB\{known}", "PC01", known)]);
            Assert.Equal(account.User(known), account.Mask(Row("x", "PC01", spelling)).User);
            Assert.EndsWith(@"\" + account.User(known), account.Mask($@"LAB\{spelling}"));
        }
    }

    [Fact]
    public void Text_that_is_no_name_keeps_its_letters()
    {
        var m = new PiiMasker().KnownPerson("Ștefan Marinescu").KnownHost("PC01");
        const string sentence = "Şedinţa din „ţară” s-a ținut; Ștefania și marinescului rămân, 1½ ore, ﬁșier, 한국 și Ångström.";
        Assert.Equal(sentence, m.Mask(sentence));
        Assert.Equal("a\u0301b Utilizator-1 x\u0327", new PiiMasker().KnownUser("popescu").Mask("a\u0301b popescu x\u0327").Replace("\u00e1", "a\u0301"));
    }

    // ---- persons and accounts ----

    [Theory]
    [InlineData("popescu ion")]
    [InlineData("popescu Ion")]
    [InlineData("cpt. ing. popescu ion")]
    [InlineData("Popescu Ion")]
    public void A_person_typed_without_capitals_is_learned_like_any_other(string typed)
    {
        var m = new PiiMasker().KnownPerson(typed);
        Assert.Equal("Semnat de Utilizator-1, CV_Utilizator-1.docx, Utilizator-1.", m.Mask("Semnat de Popescu, CV_popescu.docx, POPESCU."));
        Assert.DoesNotContain("Ion", m.Mask("Ion Popescu"));
        Assert.Equal("cpt. ing. a plecat", m.Mask("cpt. ing. a plecat"));
        Assert.StartsWith("Utilizator-", new PiiMasker().MaskSignerLabel("popescu ion"));
    }

    [Theory]
    [InlineData("personal tehnic", "Personalul tehnic și personal tehnic extern.")]
    [InlineData("agent de pază", "Un agent și un serviciu de pază; un agent antivirus.")]
    [InlineData("biroul documente", "Biroul are documente.")]
    public void A_description_in_place_of_a_person_does_not_take_words_out_of_the_sentences(string typed, string sentence)
    {
        var masked = new PiiMasker().KnownPerson(typed).Mask(sentence);
        Assert.Equal(sentence.Replace(typed, "Utilizator-1"), masked);
    }

    [Theory]
    [InlineData("ion_popescu", "CV_popescu.docx", "CV_Utilizator-1.docx")]
    [InlineData("popescu-ion", "popescu.pdf", "Utilizator-1.pdf")]
    [InlineData("maria-elena.popescu", "popescu.pdf", "Utilizator-1.pdf")]
    [InlineData("adm_popescu", "CV_popescu.docx", "CV_Utilizator-1.docx")]
    [InlineData("ion.popescu2", "CV_popescu.docx", "CV_Utilizator-1.docx")]
    [InlineData("popescu", "CV_popescu2024.docx", "CV_Utilizator-1_2024.docx")]
    [InlineData("popescu", "2024popescu.docx și CV2024popescu3.pdf", "2024_Utilizator-1.docx și CV2024_Utilizator-1_3.pdf")]
    [InlineData("ion.popescu", "ion.popescu2024.pst", "Utilizator-1_2024.pst")]
    [InlineData("svc_sqlserver", @"C:\Program Files\SqlServer\sqlserver.exe", @"C:\Program Files\SqlServer\sqlserver.exe")]
    [InlineData("svc-veeam", "Veeam a pornit", "Veeam a pornit")]
    public void The_surname_of_an_account_is_masked_in_the_names_of_files(string account, string text, string expected)
    {
        var m = new PiiMasker().KnownUser(account);
        Assert.Equal(expected, m.Mask(text));
        Assert.Equal(expected, m.Mask(expected));
    }

    [Fact]
    public void A_name_joined_to_a_number_never_reads_like_another_pseudonym_and_never_breaks_a_hash()
    {
        var m = new PiiMasker();
        for (int i = 0; i < 12; i++) m.KnownUser("cont" + (char)('a' + i) + "escu");
        Assert.Equal(m.User("contbescu") + "_1.docx", m.Mask("contbescu1.docx"));
        const string sha = "da39a3ee5e6b4b0d3255bfef95601890afd80709";
        Assert.Equal(sha, new PiiMasker().KnownUser("ada").KnownUser("fed").Mask(sha));
        var encoded = string.Concat(Enumerable.Repeat("aB3popescu7xZ", 20));
        Assert.Equal(encoded, new PiiMasker().KnownUser("popescu").Mask(encoded));               // an encoded text is no name
        // what the policy leaves readable keeps its own spelling
        var kept = new RedactionPolicy(RedactionMode.Irreversible, [PiiCategory.Hosts]).Apply(new PiiMasker().KnownPerson("Popescu Ion").KnownHost("PC01"));
        Assert.Equal("CV_popescu2024.docx și POPESCU de pe Statie-1", kept.Mask("CV_popescu2024.docx și POPESCU de pe PC01"));
    }

    [Fact]
    public void An_account_named_by_an_ordinary_word_is_masked_only_where_it_stands_as_an_account()
    {
        var row = Row(@"LAB\arhiva a intrat; contul arhiva și contul raport.", "PC01", "arhiva", ("SubjectUserName", "raport"), ("TargetUserName", "local"));
        var m = PiiMasker.FromTimeline([row], "PC01");
        string arhiva = m.User("arhiva"), raport = m.User("raport"), local = m.User("local");
        foreach (var sentence in new[]
        {
            "Arhiva a fost ștearsă; acest raport nu dovedește nimic singur.", "Arhivă", "Raport", "RAPORT DE INVESTIGAȚIE", "Fișierul arhiva.zip și raport_2026.pdf", "Un cont local și contul local.", "Rularea nu are raport cu arhiva.",
        }) Assert.Equal(sentence, m.Mask(sentence));
        Assert.Equal($"contul {arhiva}, Contul „{raport}” și utilizatorul {arhiva}.", m.Mask("contul arhiva, Contul „raport” și utilizatorul Arhiva."));
        Assert.Equal($"Conturile {arhiva}, {raport} și {arhiva}; arhiva s-a închis.", m.Mask("Conturile arhiva, raport și arhiva; arhiva s-a închis."));
        Assert.Equal($"TargetUserName={arhiva}; net user {raport} /add; contul „{local}”", m.Mask("TargetUserName=arhiva; net user raport /add; contul „local”"));
        Assert.Equal($"ssh {arhiva}@srv01, {local}@srv01", m.Mask("ssh arhiva@srv01, local@srv01"));
        Assert.Equal(arhiva, m.Mask("arhiva"));                                                  // a column of accounts
        Assert.Equal($@"C:\Users\{raport}\x", m.Mask(@"C:\Users\raport\x"));
        var masked = m.Mask(row);
        Assert.Equal((arhiva, raport, local), (masked.User, masked.Fields["SubjectUserName"], masked.Fields["TargetUserName"]));
        Assert.DoesNotContain("arhiva", masked.Summary);
        // an account that is a number does not take the counts out of the report
        var n = new PiiMasker().KnownUser("1001");
        Assert.Equal("1001 rânduri, constatarea F-1001, contul Utilizator-1", n.Mask("1001 rânduri, constatarea F-1001, contul 1001"));
    }

    [Fact]
    public void A_station_named_by_an_ordinary_word_is_masked_where_it_stands_as_a_station()
    {
        var m = new PiiMasker().KnownHost("ARHIVA").KnownUser("arhiva");
        Assert.Equal(@"Pe Statie-1 s-a deschis \\Statie-1\acte de pe stația Statie-1.", m.Mask(@"Pe ARHIVA s-a deschis \\ARHIVA\acte de pe stația arhiva."));
        Assert.Equal("Arhiva nu s-a pierdut. CONȚINUTUL DIN ARHIVA CAZULUI", m.Mask("Arhiva nu s-a pierdut. CONȚINUTUL DIN ARHIVA CAZULUI"));
        Assert.Equal("contul Utilizator-1 de pe calculatorul Statie-1", m.Mask("contul arhiva de pe calculatorul ARHIVA"));
    }

    [Fact]
    public void Two_stations_with_the_same_first_label_have_two_pseudonyms()
    {
        TimelineEvent[] rows = [Row("x", "PC01"), Row("de la srv01.a.unitate.ro", "srv01.a.unitate.ro"), Row("de la srv01.b.alta.ro", "srv01.b.alta.ro")];
        var m = PiiMasker.FromTimeline(rows, "PC01");
        string a = m.Mask(rows[1]).Host, b = m.Mask(rows[2]).Host;
        Assert.NotEqual(a, b);
        Assert.Equal($"de la {a}, apoi de la {b} și \\\\{b}\\acte", m.Mask(@"de la srv01.a.unitate.ro, apoi de la SRV01.b.alta.ro și \\srv01.b.alta.ro\acte"));
        Assert.DoesNotContain(m.Mask("srv01"), new[] { a, b, "srv01" });                          // it can mean either: it points to neither
        // the station of the case keeps one pseudonym for its short and for its whole name
        var own = PiiMasker.FromTimeline([Row("x", "srv01.a.unitate.ro"), Row("x", "srv01.b.alta.ro")], "SRV01", null, "CASE-SRV01-20261222-101500");
        Assert.Equal("CASE-Statie-1-20261222-101500, Statie-1, Statie-1", own.Mask("CASE-SRV01-20261222-101500, srv01, srv01.a.unitate.ro"));
        Assert.NotEqual("Statie-1", own.Mask("srv01.b.alta.ro"));
        // a file is no station
        Assert.Equal("Statie-1.evtx.zip și Statie-1", own.Mask("SRV01.evtx.zip și srv01.a.unitate.ro"));
    }

    [Fact]
    public void A_cut_name_that_can_be_of_two_persons_points_to_neither()
    {
        var m = new PiiMasker().KnownUser("popescu").KnownUser("popestean");
        var masked = m.Mask("contul popes… a intrat");
        Assert.DoesNotContain("popes", masked);
        Assert.DoesNotContain(m.User("popescu") + "…", masked);
        Assert.DoesNotContain(m.User("popestean") + "…", masked);
        Assert.Equal(masked, m.Mask("contul popes… a intrat"));
    }

    /// <summary>The time does not grow with the number of names: 2,000 names of each kind and 20,000 texts, some with a quote that is cut.</summary>
    [Fact]
    public void Twenty_thousand_texts_with_thousands_of_names_are_masked_in_seconds()
    {
        static string Word(int i) => string.Concat(Enumerable.Range(0, 4).Select(k => (char)('a' + i / (int)Math.Pow(23, k) % 23))) + "escu";
        var m = new PiiMasker();
        for (int i = 0; i < 2000; i++) m.KnownUser("ion." + Word(i)).KnownHost($"PC-{i:0000}.unitate{i % 50}.example").KnownPerson("Ana " + Word(i + 3000)).KnownSerial($"SN{i:0000}AB77");
        var texts = Enumerable.Range(0, 20_000).Select(i => (i % 4) switch
        {
            0 => $@"Fișierul C:\Users\ion.{Word(i % 2000)}\Desktop\CV_{Word(i % 2000)}2024.docx a fost copiat pe \\PC-{i % 2000:0000}\acte de la 10.{i % 250}.{i % 200}.7.",
            1 => $"Contul ion.{Word(i % 2000)} s-a conectat de pe PC-{i % 2000:0000}.unitate{i % 50}.example; proba E-{i:0000}, cmd.exe, urmă „ion.{Word(i % 2000)[..5]}…”.",
            2 => $"Suportul SN{i % 2000:0000}AB77 a fost atribuit lui Ștefan {Word(i % 2000)}, la ora 10:20:30, pe 22.12.2026.",
            _ => $"Folderul C:\\Users\\ion.{Word(i % 2000)} a fost șters de {Word(3000 + i % 2000)}",
        }).ToList();
        m.Mask("încălzire");
        var sw = WorkClock.StartNew();
        var masked = texts.Select(m.Mask).ToList();
        sw.Stop();
        Assert.DoesNotContain(masked, t => t.Contains("escu") || t.Contains("PC-") || t.Contains("AB77") || t == PiiMasker.NotChecked);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(30), sw.Elapsed.ToString());               // under 5 s on an idle machine; the limit allows for a busy one
        Console.WriteLine("mascate 20.000 de texte în " + sw.Elapsed);
    }
}
