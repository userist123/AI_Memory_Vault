using System.Text;
using LogAnalyzer.Dfir.Model;
using LogAnalyzer.Dfir.Privacy;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Wave 15: a name that the application knows is masked also where it is written otherwise than as a word of a sentence: with percent signs in an address, inside the code of „powershell -enc”,
/// joined to other letters in the name of a file. The opposite defect counts as much: a folder, a program or an ordinary word is not turned into somebody. Synthetic values only.
/// </summary>
public class MaskedKnownNamesTests
{
    private static TimelineEvent Row(string summary, string host = "", string user = "", params (string Key, string Value)[] fields)
    {
        var e = new TimelineEvent { Time = Timestamp.FromUtc(new DateTime(2026, 12, 1, 8, 0, 0, DateTimeKind.Utc), "", "t"), Source = "EventLog:Security", EvidenceId = "E-1", Summary = summary, Host = host, User = user, Locator = "x" };
        foreach (var (k, v) in fields) e.Fields[k] = v;
        return e;
    }

    private static void Same(PiiMasker m, string expected, string text)
    {
        Assert.Equal(expected, m.Mask(text));
        Assert.Equal(expected, m.Mask(expected));   // masked text stays as it is
    }

    // ---- percent signs ----

    [Theory]
    [InlineData("file:///C:/Users/%C8%99tef%C4%83nescu/x.pdf", "file:///C:/Users/Utilizator-1/x.pdf")]
    [InlineData("file:///C:/Users/%C5%9Etef%C4%83nescu/Desktop/a%20b.pdf", "file:///C:/Users/Utilizator-1/Desktop/a%20b.pdf")]
    [InlineData("file:///D:/acte/%C8%98tef%C4%83nescu.pdf", "file:///D:/acte/Utilizator-1.pdf")]
    [InlineData("https://site.example/get?f=CV_%C8%98tef%C4%83nescu%202024.pdf&x=%C8%9Bar%C4%83", "https://site.example/get?f=CV_Utilizator-1%202024.pdf&x=%C8%9Bar%C4%83")]
    [InlineData("https://site.example/go?u=http%3A%2F%2Falt.example%2F%C8%98tef%C4%83nescu.pdf", "https://site.example/go?u=http%3A%2F%2Falt.example%2FUtilizator-1.pdf")]
    [InlineData("C%3A%5CUsers%5C%C8%99tef%C4%83nescu%5Cx.pdf", "C%3A%5CUsers%5CUtilizator-1%5Cx.pdf")]
    [InlineData("S-a deschis „%C8%98tef%C4%83nescu.pdf”.", "S-a deschis „Utilizator-1.pdf”.")]
    [InlineData("S-a deschis %C8%98tef%C4%83nes…", "S-a deschis Utilizator-1…")]
    [InlineData("%25C8%2598tef%25C4%2583nescu.pdf", "Utilizator-1.pdf")]
    // an old program writes one byte for a letter
    [InlineData("file:///D:/acte/%AAtef%E3nescu.pdf", "file:///D:/acte/Utilizator-1.pdf")]
    [InlineData("https://site.example/get?f=%FEara%20%batef%e3nescu.pdf&x=%FEar%E3", "https://site.example/get?f=%FEara%20Utilizator-1.pdf&x=%FEar%E3")]
    public void A_known_name_written_with_percent_signs_is_masked(string text, string expected) => Same(new PiiMasker().KnownUser("ștefănescu"), expected, text);

    [Fact]
    public void The_folder_of_an_account_is_masked_also_when_its_first_letter_is_written_with_percent_signs_and_nobody_told_the_name()
    {
        var m = new PiiMasker();
        Assert.Equal("file:///C:/Users/Utilizator-1/x.pdf", m.Mask("file:///C:/Users/%C8%99tef%C4%83nescu/x.pdf"));
        Assert.Equal(@"C:\Users\Utilizator-1\x.pdf", m.Mask(@"C:\Users\ștefănescu\x.pdf"));                    // the same account
        Assert.DoesNotContain("tef", m.Mask("file:///C:/Users/%AAtef%E3nescu/x.pdf"));                         // the escapes of an old code page
        Assert.Equal("Utilizator-2%20CV.pdf și email-1%40mascat.invalid", new PiiMasker().KnownUser("ana").KnownPerson("Popescu Ion").Mask("Popescu%20Ion%20CV.pdf și ana.pop%40firma.example"));
    }

    [Theory]
    [InlineData(@"C:\Users\%USERNAME%\AppData\x.exe")]
    [InlineData(@"C:\Users\%ADMIN%\x")]
    [InlineData(@"C:\Users\%DEFAULTUSER%.LAB\x")]
    [InlineData(@"C:\Users\%s\AppData, C:\Users\%1\x, C:\Users\%d\x")]
    [InlineData("50%de reducere, 100%25 sigur, a%20b, %DE%, %CD%\\x, 12%, %")]
    [InlineData("https://site.example/%C8%9Bar%C4%83/pagina%20mea.html?x=1%2B2")]
    public void A_variable_and_an_address_that_names_nobody_stay_as_they_are(string text) => Same(new PiiMasker().KnownUser("ștefănescu").KnownHost("PC01"), text, text);

    [Fact]
    public void The_zone_of_an_address_is_no_encoded_letter()
    {
        var m = new PiiMasker().KnownUser("popescu");
        Assert.Equal("IP-1, IP-1, IP-1", m.Mask("fe80::1c2b:3d4e:5f60:7182, fe80::1c2b:3d4e:5f60:7182%41, fe80::1c2b:3d4e:5f60:7182%20"));
    }

    // ---- letters written by their number ----

    [Theory]
    [InlineData("""{"nume":"\u0218tef\u0103nescu","tara":"\u021bar\u0103"}""", """{"nume":"Utilizator-1","tara":"țară"}""")]
    [InlineData("""{"text":"{\"nume\":\"\\u0218tef\\u0103nescu\"}"}""", """{"text":"{\"nume\":\"Utilizator-1\"}"}""")]
    [InlineData("""{"cale":"C:\\Users\\\u0219tef\u0103nescu\\x.pdf"}""", """{"cale":"C:\\Users\\Utilizator-1\\x.pdf"}""")]
    [InlineData("""D:\acte\x.json: {"nume":"\u0218tef\u0103nescu"}""", """D:\acte\x.json: {"nume":"Utilizator-1"}""")]
    [InlineData(@"D:\acte\x.txt spune \u0218tef\u0103nescu", @"D:\acte\x.txt spune Utilizator-1")]
    [InlineData("https://site.example/get?f=%u0218tef%u0103nescu.pdf", "https://site.example/get?f=Utilizator-1.pdf")]
    [InlineData("S-a deschis &#536;tef&#259;nescu.pdf", "S-a deschis Utilizator-1.pdf")]
    [InlineData("S-a deschis &#x218;tef&#X103;nescu.pdf", "S-a deschis Utilizator-1.pdf")]
    [InlineData("S-a deschis &amp;#536;tef&amp;#259;nescu.pdf", "S-a deschis Utilizator-1.pdf")]
    [InlineData("S&#806;tefa&#774;nescu, &#115;&#116;&#101;&#102;anescu", "Utilizator-1, Utilizator-1")]
    public void A_known_name_written_with_the_numbers_of_its_letters_is_masked(string text, string expected) => Same(new PiiMasker().KnownUser("ștefănescu"), expected, text);

    [Theory]
    [InlineData("""{"tara":"\u021bar\u0103","semn":"\u0022"}""")]
    [InlineData("&#539;ar&#259; &lt;b&gt; &amp; &icirc;n &#0; &#1114112; &nimic; &")]
    [InlineData(@"D:\acte\u0219\x.pdf, \u, \u02, %u, %u02G1, \\\\\\u")]
    public void What_names_nobody_keeps_its_form(string text) => Same(new PiiMasker().KnownUser("ștefănescu").KnownHost("PC01"), text, text);

    [Fact]
    public void A_folder_that_looks_like_a_letter_is_a_folder()
    {
        var m = new PiiMasker().KnownUser("ștefănescu");
        Same(m, @"C:\Users\Utilizator-2\Desktop\Utilizator-1.pdf", @"C:\Users\u0219\Desktop\ștefănescu.pdf");
        Same(m, @"C:\Documents and Settings\Utilizator-2\Utilizator-1.pdf", @"C:\Documents and Settings\u0219\ștefănescu.pdf");
        Same(m, @"\\Statie-1\Utilizator-2\Utilizator-1.pdf", @"\\srv01\u0219\ștefănescu.pdf");
    }

    [Fact]
    public void Many_letters_written_by_their_number_take_no_time()
    {
        var m = new PiiMasker().KnownUser("ștefănescu");
        foreach (var piece in new[] { @"\u0219", @"D:\u0219", @"\\u0219 ", "&#537;", "&amp;amp;amp;amp;", "%BA", @"\" })
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            m.Mask(string.Concat(Enumerable.Repeat(piece, 100_000 / piece.Length)));
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"{piece}: {watch.Elapsed}");
        }
    }

    // ---- the genitive ----

    [Theory]
    [InlineData("laptopul Popescului și contul Ioanei", "laptopul Utilizator-1 și contul Utilizator-1")]
    [InlineData("mapa POPESCULUI, mapa popescului", "mapa Utilizator-1, mapa popescului")]
    [InlineData("mapa Radului, stick-ul Bogdanului", "mapa Utilizator-2, stick-ul Utilizator-2")]
    [InlineData("mapa Monicăi, mapa Monicai, mapa Andreei, mapa Anei", "mapa Utilizator-3, mapa Utilizator-3, mapa Utilizator-3, mapa Utilizator-4")]
    public void The_genitive_of_a_known_name_is_masked(string text, string expected) =>
        Same(new PiiMasker().KnownPerson("Popescu Ioana").KnownPerson("Radu Bogdan").KnownPerson("Monica Andreea").KnownPerson("Ana Stan"), expected, text);

    [Theory]
    [InlineData("Portului, serverului, Arhivei, arhivei, laptopului, Ionilor, anei, lui, ei, ai, i")]
    [InlineData("Domnului director i s-a cerut parola serverului")]
    public void The_genitive_of_an_ordinary_word_names_nobody(string text) =>
        Same(new PiiMasker().KnownUser("port").KnownUser("arhiva").KnownUser("server").KnownPerson("Ana Stan"), text, text);

    // ---- the code of a command ----

    private static string Code(string script) => Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

    [Theory]
    [InlineData(@"Copy-Item C:\Users\ion.popescu\Desktop\plan.docx E:\")]
    [InlineData(@"Get-ChildItem \\PC01\acte")]
    [InlineData("whoami; echo popescu")]
    [InlineData("Invoke-WebRequest http://10.20.30.40/a.exe")]
    [InlineData("Remove-Item 'CV Ștefănescu.docx'")]
    public void The_code_of_a_command_that_says_a_name_is_left_out(string script)
    {
        foreach (var word in new[] { "-enc ", "-EncodedCommand ", "/e ", "-ec \"" })
        {
            var m = new PiiMasker().KnownUser("ion.popescu").KnownUser("ștefănescu").KnownHost("PC01");
            var masked = m.Mask($"powershell.exe -nop {word}{Code(script)}");
            Assert.Equal($"powershell.exe -nop {word}[comandă codificată, ascunsă]", masked);
            Assert.Equal(masked, m.Mask(masked));
        }
        // a quote that was cut: what is left of the code still says it
        var cut = Code("Set-Location C:\\; " + script + " ; exit")[..^12];
        Assert.DoesNotContain(cut[..16], new PiiMasker().KnownUser("ion.popescu").KnownUser("ștefănescu").KnownHost("PC01").Mask($"powershell -enc {cut}…"));
    }

    [Fact]
    public void The_code_of_a_command_that_names_nobody_stays_and_so_does_what_the_policy_leaves_readable()
    {
        var m = new PiiMasker().KnownUser("ion.popescu").KnownHost("PC01");
        var clean = "powershell -enc " + Code("Get-Process | Sort-Object CPU -Descending | Select-Object -First 5");
        Assert.Equal(clean, m.Mask(clean));
        const string hash = "C:/Windows/System32/config/systemprofile AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA nU9rZ0Vn1yq0mFf3f8c5yq2q3r8lH2o5b7mW1xY4z6A=";
        Assert.Equal(hash, m.Mask(hash));
        // stations stay readable: a code that names only a station is not hidden, one that names a person is
        var kept = new RedactionPolicy(RedactionMode.Irreversible, [PiiCategory.Users]).Apply(new PiiMasker().KnownUser("ion.popescu").KnownHost("PC01"));
        var station = "powershell -enc " + Code(@"dir \\PC01\acte");
        Assert.Equal(station, kept.Mask(station));
        Assert.Equal("powershell -enc [comandă codificată, ascunsă]", kept.Mask("powershell -enc " + Code(@"dir C:\Users\ion.popescu")));
    }

    // ---- names joined to other letters ----

    [Theory]
    [InlineData("CVPopescu.docx", "CV_Utilizator-1.docx")]
    [InlineData("cvPopescu.docx", "cv_Utilizator-1.docx")]
    [InlineData("IPopescu.docx", "I_Utilizator-1.docx")]
    [InlineData("PopescuIon.pdf", "Utilizator-1.pdf")]
    [InlineData("IonPopescuCV.pdf", "Utilizator-1_CV.pdf")]
    [InlineData("ionpopescu.zip", "Utilizator-1.zip")]
    [InlineData("popescuion2024.zip", "Utilizator-1_2024.zip")]
    [InlineData("POPESCUcv.docx", "Utilizator-1_cv.docx")]
    [InlineData("PopescuEvaluare2026.docx", "Utilizator-1_Evaluare2026.docx")]
    [InlineData("backupPC01.zip", "backup_Statie-1.zip")]
    [InlineData("PC01backup.zip", "Statie-1_backup.zip")]
    [InlineData("2024PC01.zip", "2024_Statie-1.zip")]
    [InlineData("backupLAB-WS02.zip", "backup_Statie-2.zip")]
    [InlineData("ArhivaDC01.zip", "Arhiva_Statie-3.zip")]
    [InlineData(@"E:\ActePopescu\CVPopescuIon.docx", @"E:\Acte_Utilizator-1\CV_Utilizator-1.docx")]
    public void A_known_name_joined_to_other_letters_is_masked(string text, string expected) =>
        Same(new PiiMasker().KnownUser("ion.popescu").KnownHost("PC01").KnownHost("LAB-WS02").KnownHost("DC01"), expected, text);

    [Fact]
    public void The_two_words_of_a_person_are_one_name_also_when_they_are_joined()
    {
        var m = new PiiMasker().KnownPerson("cpt. Ștefănescu Maria-Elena").KnownPerson("Ionescu Ana");
        Same(m, "Utilizator-1.pdf, Utilizator-1.docx, Utilizator-2.zip și CV_Utilizator-2.pdf", "StefanescuElena.pdf, elenaștefănescu.docx, anaionescu.zip și CVIonescuAna.pdf");
        // an account of its own that is written like the two words is another account
        var two = new PiiMasker().KnownUser("ion.popescu").KnownUser("ionpopescu");
        Assert.NotEqual(two.User("ion.popescu"), two.User("ionpopescu"));
        // two persons that make the same word: it points to neither
        var both = new PiiMasker().KnownUser("ion.popescu").KnownUser("popescu.ion");
        Assert.DoesNotContain(both.Mask("ionpopescu.zip"), new[] { "ionpopescu.zip", both.User("ion.popescu") + ".zip", both.User("popescu.ion") + ".zip" });
    }

    /// <summary>What reads like a name inside a longer word, with accounts of every kind known: nothing here names anybody.</summary>
    [Fact]
    public void Ordinary_words_programs_and_values_keep_their_letters()
    {
        var m = new PiiMasker().KnownPerson("Popescu Ion").KnownPerson("Dan Ana").KnownUser("maria.marin").KnownUser("i.roman").KnownUser("ada").KnownUser("admin").KnownUser("audit").KnownUser("server").KnownUser("oracle")
            .KnownUser("veeam").KnownUser("test").KnownUser("student").KnownUser("raport").KnownUser("user").KnownHost("PC01").KnownHost("DC01").KnownHost("PC").KnownHost("ARHIVA").KnownHost("S1").KnownHost("WIN10").KnownUser("owner");
        foreach (var text in new[]
        {
            "VersionInfo, ActionId, SessionId, RegionInfo, TargetUserName, EventRecordID, ProductVersion și LogonType.", "AuditPolicyChange, AdminTools, ServerName, UserData, TestFile.txt, StudentView, RaportFinal.docx",
            "OracleService.exe, VeeamAgent.exe, MariaDB.exe, MariaDBServer.msi, TimesNewRoman.ttf, OwnerSid și SetupWin10.exe", "PC012, PC0123 și XPC01 rămân altceva decât stația.", "submarin, marinar, romani, Romania, popescului, marinescu",
            "SHA-256 DA39A3EE5E6B4B0DC013BFEF95601890AFD80709DA39A3EE5E6B4B0DC01AA0B1, MD5 4f9a0dc01b2c3d4e4f9a0dc01b2c3d4e", "ArhivaVeche.zip, PCsettings.txt, S1x și xS1", "cheia aB3PC01xZ din \"" + string.Concat(Enumerable.Repeat("aB3Popescu7xZ", 8)) + "\"",
        })
            if (text.StartsWith("cheia", StringComparison.Ordinal)) Assert.Contains("aB3Popescu7xZaB3", m.Mask(text));           // an encoded text is no name
            else Assert.Equal(text, m.Mask(text));
    }

    [Fact]
    public void What_stands_in_place_of_a_person_is_nobody()
    {
        const string label = "DEMONSTRAȚIE – date sintetice";
        var info = new CaseInfo { CaseId = "DEMONSTRATIE-STATIE-DEMO-20261112", Name = label + " — stick necunoscut", Host = "STATIE-DEMO", User = "operator.demo", Investigator = label, Scope = new CaseScope { Approver = label } };
        var row = Row("Serviciu instalat; cont: LocalSystem", "STATIE-DEMO", "LocalSystem", ("AccountName", "LocalSystem"), ("ServiceAccount", @"NT AUTHORITY\LocalService"));
        var profile = Row("Profilul „profil necunoscut” a montat volumul E:", "", "profil necunoscut");
        var m = PiiMasker.ForCase(info, [row, profile], [], []);
        Assert.Equal($"Raport — {label} — stick necunoscut pe Statie-1", m.Mask($"Raport — {label} — stick necunoscut pe STATIE-DEMO"));   // the masked report still says that it is a demonstration
        Assert.Equal("DEMONSTRATIE-Statie-1-20261112", m.Mask(info.CaseId));
        Assert.Equal((row.Summary, "LocalSystem", @"NT AUTHORITY\LocalService"), (m.Mask(row).Summary, m.Mask(row).User, m.Mask(row).Fields["ServiceAccount"]));
        Assert.Equal((profile.Summary, profile.User), (m.Mask(profile).Summary, m.Mask(profile).User));
        Assert.Equal("contul Utilizator-1", m.Mask("contul operator.demo"));
        // two ordinary words make no name: „LocalAdmin” is not the account „admin.local”
        Assert.Equal("LocalAdmin și DemoOperator", new PiiMasker().KnownUser("admin.local").KnownUser("operator.demo").Mask("LocalAdmin și DemoOperator"));
    }

    // ---- folders, keys, stations, programs ----

    [Theory]
    [InlineData(@"C:\Documents and Settings\ion.popescu", @"C:\Documents and Settings\Utilizator-1")]
    [InlineData(@"C:\Documents and Settings\ion.popescu\Desktop\x.doc", @"C:\Documents and Settings\Utilizator-1\Desktop\x.doc")]
    [InlineData(@"D:\Date Proiect\ion.popescu", @"D:\Date Proiect\Utilizator-1")]
    [InlineData(@"S-a deschis „D:\Date Proiect\ion.popescu”.", @"S-a deschis „D:\Date Proiect\Utilizator-1”.")]
    [InlineData(@"\\PC01\Acte Vechi\ion.popescu a fost șters", @"\\Statie-1\Acte Vechi\Utilizator-1 a fost șters")]
    [InlineData(@"%USERPROFILE%\Date Proiect\ion.popescu", @"%USERPROFILE%\Date Proiect\Utilizator-1")]
    [InlineData(@"{""cale"":""D:\\Date Proiect\\ion.popescu""}", @"{""cale"":""D:\\Date Proiect\\Utilizator-1""}")]
    [InlineData(@"D:\DATE PROIECT\ION.POPESCU", @"D:\DATE PROIECT\Utilizator-1")]
    // a word before „\” in a sentence is a domain, also after a path
    [InlineData(@"Autentificare MINISTER\ion.popescu", @"Autentificare Domeniu-1\Utilizator-1")]
    [InlineData(@"C:\Windows\cmd.exe a fost pornit de MINISTER\ion.popescu", @"C:\Windows\cmd.exe a fost pornit de Domeniu-1\Utilizator-1")]
    [InlineData(@"C:\Windows\cmd.exe rulat de minister\ion.popescu", @"C:\Windows\cmd.exe rulat de Domeniu-1\Utilizator-1")]
    [InlineData(@"Folderul D:\Acte a fost șters de minister\ion.popescu", @"Folderul D:\Acte a fost șters de Domeniu-1\Utilizator-1")]
    [InlineData(@"Legătură la \\PC01 cu MINISTER\ion.popescu", @"Legătură la \\Statie-1 cu Domeniu-1\Utilizator-1")]
    [InlineData(@"D:\Acte cu MINISTER\ion.popescu", @"D:\Acte cu Domeniu-1\Utilizator-1")]
    public void A_folder_with_a_blank_in_its_name_is_no_domain(string text, string expected) => Same(new PiiMasker().KnownUser("ion.popescu").KnownHost("PC01"), expected, text);

    [Fact]
    public void An_account_in_a_path_is_read_whole_and_the_sentence_after_it_stays()
    {
        var m = new PiiMasker().KnownPerson("Popescu Ion").KnownUser("ion.popescu").KnownHost("PC01");   // „ion” alone is known too
        var account = m.User("ion.popescu");
        Assert.Equal($@"D:\Date Proiect\{account}\raport.docx", m.Mask(@"D:\Date Proiect\ion.popescu\raport.docx"));
        Assert.Equal($@"Arhiva\{account}\Acte Vechi\raport.docx", m.Mask(@"Arhiva\ion.popescu\Acte Vechi\raport.docx"));
        Assert.Equal($@"C:\Users\{account} și \\Statie-1\d$", m.Mask(@"C:\Users\ion.popescu și \\PC01\d$"));
        Assert.Equal($@"C:\\Users\\{account}\\Desktop", m.Mask(@"C:\\Users\\ion.popescu\\Desktop"));
        Assert.Equal($@"Domeniu-1\{account}.", m.Mask(@"MINISTER\ion.popescu."));
    }

    [Fact]
    public void The_key_that_keeps_the_path_of_a_program_does_not_say_the_account()
    {
        const string key = @"HKCU\Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam\NonPackaged\C:#Users#{0}#AppData#Local#Programs#x.exe";
        foreach (var account in new[] { "ion.popescu", "ion popescu", "ștefănescu" })
            Assert.Equal(string.Format(key, "Utilizator-1"), new PiiMasker().Mask(string.Format(key, account)));
        Assert.Equal(string.Format(key, "Public"), new PiiMasker().Mask(string.Format(key, "Public")));
        Assert.Equal("C:#Program Files#x.exe", new PiiMasker().Mask("C:#Program Files#x.exe"));
    }

    [Fact]
    public void Two_long_stations_with_the_same_first_fifteen_characters_have_two_pseudonyms()
    {
        // the logs name the station as NetBIOS cuts it; the two long names are only in the texts
        foreach (var (cut, one, two) in new[] { ("LABORATOR-CENTR", "LABORATOR-CENTRAL-01", "LABORATOR-CENTRAL-02"), ("STATIE-BIROU-12", "STATIE-BIROU-12-01", "STATIE-BIROU-12-02") })
        {
            var m = PiiMasker.FromTimeline([Row("x", cut, "ion"), Row($"de pe {one} pe {two}", "PC01")], cut);
            var masked = m.Mask($"de pe {one} pe {two}, apoi iar pe {one.ToLowerInvariant()} și {two.ToLowerInvariant()}");
            Assert.Equal("de pe Statie-1 pe Statie-3, apoi iar pe Statie-1 și Statie-3", masked);
            Assert.Equal(masked, m.Mask(masked));
            Assert.Equal("Statie-1", m.Mask(cut));
            // a file made on the station is not another station
            Assert.Equal("Statie-1.zip, Statie-1.zip și Statie-1.zip", m.Mask($"{one}-20261222.zip, {one}-copie.zip și {cut}-copie.zip"));
        }
    }

    [Fact]
    public void The_id_of_a_program_in_a_jump_list_is_no_serial_and_the_name_of_a_site_is_no_station()
    {
        const string id = "5f7b5f1e01b83767";
        var row = Row($@"Jump List {id}: C:\Users\ion.popescu\plan.docx folosit de 3 ori", "PC01", "ion.popescu", ("AppId", id), ("SerialNumber", "4c530001230722"));
        var m = PiiMasker.FromTimeline([row], "PC01");
        var masked = m.Mask(row);
        Assert.Equal($@"Jump List {id}: C:\Users\Utilizator-1\plan.docx folosit de 3 ori", masked.Summary);
        Assert.Equal((id, "Serial-1"), (masked.Fields["AppId"], masked.Fields["SerialNumber"]));
        Assert.Equal($"Raw/Import_jumplist_auto/{id}.automaticDestinations-ms", m.Mask($"Raw/Import_jumplist_auto/{id}.automaticDestinations-ms"));
        Assert.Equal($"9b9cdc69c1c24e2b.customDestinations-ms", new PiiMasker().Mask("9b9cdc69c1c24e2b.customDestinations-ms"));
        Assert.Equal("seria Serial-2", m.Mask("seria 9a9cdc69c1c24e2b"));                                          // sixteen signs without such a word are still a serial
        // a field with the same name in another source is a path
        Assert.Equal(@"C:\Users\Utilizator-1\x.exe", m.Mask(Row("y", "PC01", "", ("AppId", @"C:\Users\ion.popescu\x.exe"))).Fields["AppId"]);
        // an address outside the network is not a station: it stays, and the page says so
        Assert.Equal("http://actualizare.depozit-demo.example/a.exe", m.Mask("http://actualizare.depozit-demo.example/a.exe"));
        Assert.Contains("adresele de internet", RedactionPolicy.NotSeen);
    }

    // ---- the preview ----

    [Fact]
    public void The_preview_begins_shortly_before_the_first_thing_that_is_changed()
    {
        var m = new RedactionPolicy(RedactionMode.Irreversible, [PiiCategory.Users]).Apply(new PiiMasker().KnownUser("ion.popescu").KnownHost("PC01"));
        const string lead = "Un program a fost pornit de pe suportul amovibil la o oră la care nu lucra nimeni, iar rezultatul a fost scris în folderul lui ";
        var finding = new Finding { FindingId = "F-0001", RuleId = "R", Title = "Program pornit de pe suport", Description = lead + "ion.popescu, pe stația PC01." };
        var rows = Redactions.Preview([Row(lead + "ion.popescu", "PC01", "SYSTEM"), Row("contul ion.popescu", "PC01", "SYSTEM")], [finding], m);
        Assert.Equal(3, rows.Count);
        foreach (var row in rows.Take(2))
        {
            Assert.StartsWith("…", row.Before);
            Assert.StartsWith("…", row.After);
            Assert.InRange(row.Before.IndexOf("ion.popescu", StringComparison.Ordinal), 10, 40);
            Assert.Equal(row.Before.IndexOf("ion.popescu", StringComparison.Ordinal), row.After.IndexOf("Utilizator-1", StringComparison.Ordinal));
            Assert.Contains(row.Before[1..^1].Split(' ')[0], lead.Split(' '));                                    // it begins with a whole word
        }
        Assert.Equal(("PC01 | SYSTEM | contul ion.popescu", "PC01 | SYSTEM | contul Utilizator-1"), (rows[2].Before, rows[2].After));   // a short row is whole
        // a path has no blank to begin at
        var path = Assert.Single(Redactions.Preview([Row(@"D:\" + new string('a', 80) + @"\ion.popescu", "", "")], [], m));
        Assert.Contains(@"\ion.popescu", path.Before);
        Assert.InRange(path.Before.Length, 40, 50);
    }

    // ---- the time ----

    [Fact]
    public void Texts_written_to_be_slow_are_masked_in_seconds()
    {
        var m = new PiiMasker().KnownUser("ion.popescu").KnownHost("PC01");
        for (int i = 0; i < 500; i++) m.KnownUser($"ion.pop{(char)('a' + i % 26)}{(char)('a' + i / 26)}escu").KnownHost($"PC-{i:0000}");
        var rnd = new Random(7);
        string Mixed(int n) => new([.. Enumerable.Range(0, n).Select(_ => "aBcDeFgHiJkLmNoPqRsTuVwXyZ0123456789"[rnd.Next(36)])]);
        string[] texts =
        [
            "%" + string.Concat(Enumerable.Repeat("25", 50_000)) + "41", string.Concat(Enumerable.Repeat("%41 ", 50_000)), string.Concat(Enumerable.Repeat("%C8%98tef%20", 10_000)), new string('%', 200_000),
            string.Join(' ', Enumerable.Range(0, 3000).Select(_ => Mixed(64))), string.Concat(Enumerable.Repeat("aB", 100_000)), string.Concat(Enumerable.Repeat("PC", 100_000)), string.Concat(Enumerable.Repeat(@"D:\a b", 30_000)),
            string.Concat(Enumerable.Repeat(@"Date Proiect\ion.popescu ", 8_000)), "powershell -enc " + Code(string.Concat(Enumerable.Repeat("Get-Process; ", 20_000)) + "popescu"), new string('A', 300_000),
        ];
        foreach (var text in texts)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var masked = m.Mask(text);
            Assert.DoesNotContain("popescu", masked);
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"{text[..20]}…: {sw.Elapsed}");                    // under a second each on an idle machine
            Console.WriteLine($"{text[..12]}… ({text.Length:N0}) mascat în {sw.ElapsedMilliseconds} ms{(masked == PiiMasker.NotChecked ? ", omis" : "")}");
        }
    }
}
