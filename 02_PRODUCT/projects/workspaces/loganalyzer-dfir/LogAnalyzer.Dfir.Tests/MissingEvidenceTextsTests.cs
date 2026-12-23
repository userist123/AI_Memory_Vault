using System.Text.RegularExpressions;
using LogAnalyzer.Dfir.Analysis;
using LogAnalyzer.Dfir.Model;
using Xunit;

namespace LogAnalyzer.Dfir.Tests;

/// <summary>
/// Review R16B, 7: a „ce lipsește” text that <see cref="MissingEvidenceCheck"/> does not know is printed even when the case has what it asks for. Every such text, of the catalogue and of the
/// rules, is known there or is on the list below: what it names is never in a case, or the program cannot tell that it is.
/// </summary>
public sealed class MissingEvidenceTextsTests
{
    /// <summary>
    /// The written list. Each names something that is not in a case (contents, papers, registers, other computers, decisions of people), or that the program cannot tell to be there for this very
    /// finding (whether a cmd.exe that ran was started by this shortcut). A text that the case can answer goes in <see cref="MissingEvidenceCheck"/> instead.
    /// </summary>
    private const string NotAnswered = """
        Activitatea anterioară ștergerii (SRUM, Prefetch, Amcache, copii VSS).
        Activitatea anterioară ștergerii nu mai este în jurnal; surse alternative: SRUM, Prefetch, Amcache, copii VSS.
        Activitatea din sesiune (procese, fișiere), jurnalele gateway-ului RDP.
        Activitatea din sesiune (procese, fișiere), jurnalele stației sursă, evenimentele dinaintea începutului jurnalului.
        Activitatea din sesiune (procese, fișiere), jurnalele stației sursă.
        Activitatea pe volum (LNK/JumpList, 4663, USN) și hash-urile fișierelor.
        Adresa atribuită, serverul DHCP, interfața, traficul.
        Alte surse de autentificări (EDR, controlerul de domeniu).
        Aprobarea modificării, autentificările contului după adăugare.
        Arhivele de pe suport, fișierele conținute, jurnalul USN, ora ultimei modificări a cheii de registru.
        Auditul accesului la fișiere (4663) pentru aceeași perioadă, conținutul fișierelor deschise, hive-urile profilurilor care nu au fost colectate, fișierele .LOG1/.LOG2 ale hive-urilor (modificări recente nescrise încă).
        Auditul autorității de certificare este oprit implicit; fără el aceste evenimente nu există.
        Auditul detaliat de partajări (5145), dacă nu este activ.
        Auditul „Kerberos Authentication Service” trebuie activat pe controlerul de domeniu.
        Auditul „Kerberos Service Ticket Operations” trebuie activat pe controlerul de domeniu; fără el regula nu vede nimic.
        Auditul „Logon” trebuie activat pe serverul ținta.
        Auditul „Removable Storage”, destinația arhivei sau a mutării, conținutul suportului.
        Autentificarea care a precedat accesul (4624 tip 3) și jurnalele stației sursă.
        Autentificările contului (4624/4648) din perioade sau de pe alte stații necolectate.
        Ce a ajuns pe suport (se vede doar pe suport), conținutul și hash-urile fișierelor copiate.
        Ce a făcut contul după autentificare (4672, 4662, 4769).
        Ce proces a schimbat orele (jurnalul USN nu păstrează procesul sau contul).
        Ce program a scris fișierele (jurnalul USN nu păstrează procesul sau contul).
        Ce s-a afișat (rezultatul comenzilor nu este înregistrat).
        Ce sistem a pornit efectiv, partițiile celuilalt sistem, cifrarea discurilor.
        Cine a adăugat rândul și când (proprietățile fișierului, jurnalele de acces la fișier).
        Cine a adăugat rândul și când.
        Cine a cerut contul (ticket).
        Comanda sau scriptul consumatorului și contul care l-a creat.
        Comenzile rulate în sesiune (4688 / Sysmon 1), cheile autorizate.
        Conexiunea efectivă (firewall 5156, Sysmon 3, PCAP) și răspunsul DNS.
        Confirmarea că fișierele XML și hive-ul provin de la aceeași stație.
        Contextul scriptului: cine, de unde, ce a făcut.
        Contul care a folosit suportul (Security 6416 / 4663), zona sistemului declarată de operator.
        Contul încercat (Security 4625 tip 3 pe aceeași stație, 4771/4776 pe controlerul de domeniu).
        Contul și procesul care au făcut încercarea.
        Contul și procesul care au modificat setarea.
        Contul și procesul care au oprit serviciul (Security 4688/4656), starea actuală a produsului.
        Contul și programul care au creat scurtătura.
        Conținutul discului virtual, montările (VHDMP), copierea lui pe un suport.
        Conținutul discului, jurnalele instrumentului de inscripționare, registrul discurilor (serie imposibilă).
        Conținutul fișierelor, jurnalul USN al suportului, stațiile pe care a fost folosit suportul, urme de scriere de pe stația analizată (constatarea „Urme de activitate pe unitatea …”).
        Conținutul imaginilor, transferul lor pe un suport de stocare, Recall.
        Conținutul istoricului, sincronizarea cu un cont.
        Conținutul suportului, jurnalele celeilalte stații sau rețele, registrul de transfer.
        Conținutul și destinația copierilor, hash-urile fișierelor, sesiunea exactă a utilizatorului.
        Conținutul, semnătura și hash-ul fișierului.
        Copia fișierului original sau o copie de rezervă, pentru comparație.
        Crearea activității (Security 4698, TaskScheduler 106) și rulările ei (TaskScheduler 200/201).
        Cât timp rămâne exact un rând gather după ștergere nu se știe (în laborator: mai puțin de o oră).
        Dacă PC-ul are alt administrator local.
        Dacă agentul a rămas deconectat de consola lui după aceea.
        Dacă autoritatea de certificare acceptă SAN din atribute (ESC6), dacă certificatul a fost folosit la autentificare.
        Dacă autoritatea de certificare are EDITF_ATTRIBUTESUBJECTALTNAME2 (ESC6): nu se vede în jurnale.
        Dacă certificatul a fost apoi folosit la autentificare (4768 cu certificat).
        Dacă hash-urile au fost sparte (nu se vede în jurnale).
        Dacă hash-urile au fost sparte, stația sursă și procesele ei.
        Dacă parola contului este goală.
        Dacă răspunsul a fost spart (nu se vede în jurnale).
        Dacă răspunsul a fost spart, stația sursă a cererii.
        Data retragerii sau distrugerii, documentul de predare, activitatea pe volum.
        Data ultimei schimbări a parolei.
        Descriptorul de securitate vechi și nou (OldSd / NewSd) comparat cu politica organizației.
        Destinațiile (firewall 5156, captură de rețea), conținutul trimis, aprobarea transferului.
        Destinațiile finale și conținutul intenționat.
        Destinațiile traficului (captură de rețea, jurnale firewall/proxy).
        Destinațiile în timp (firewall, PCAP), istoricul rulărilor.
        Discul scris, IMAPI, jurnalul programului de inscripționare.
        Discul scris, imaginea folosită, registrul discurilor.
        Dovada că acțiunea consumatorului a rulat.
        Dovada că registrul era în vigoare la momentul observat (istoricul registrului este în jurnalul de audit al registrelor).
        Dovada pornirilor trecute.
        Dovada ștergerii sau mutării ($MFT, $UsnJrnl, Coșul de reciclare), starea actuală a fișierului.
        Dovada ștergerii sau mutării ($MFT, $UsnJrnl, Coșul de reciclare).
        Dovezi de activitate a produsului după eveniment (telemetrie EDR).
        Drepturile de scriere pe folderele din cale (icacls) și existența unui fișier pe una dintre căile scurte; semnătura binarului.
        Drepturile de scriere pe folderele din cale (icacls), existența unui fișier pe calea scurtă, semnătura binarului.
        Evenimentele 1102, 104, 1100, 4719.
        Evenimentele de instalare și pornire, semnătura binarului.
        Evenimentul 1116-1119 cu același Detection ID, dovada golirii jurnalului (Security 1102, System 104), starea fișierului detectat.
        Evidența suporturilor ținută de unitate și seria suportului (din Partition/Diagnostic sau Security 6416).
        Evidența suporturilor ținută de unitate, în care să căutați seria {m.Serial}.
        Existența copiilor înainte și după (vssadmin list shadows, copii în VSS), activitatea de modificare în masă a fișierelor (USN).
        Fișierele copiate pe dispozitiv, conținutul dispozitivului, persoana care l-a conectat.
        Fișierele jurnalului de tranzacții ale hive-ului (.LOG1/.LOG2) și copii de siguranță ale hive-ului, care pot păstra versiuni mai vechi.
        Foile tipărite și registrul de tipărire, fișierele PDF produse, jurnalul serverului de tipărire.
        Folosirea (Capability Access Manager, jurnalul aplicațiilor), starea din BIOS, acoperirea fizică a camerei.
        Folosirea adaptorului (NetworkProfile, DHCP-Client, SRUM), telefonul sau modemul conectat, aprobarea.
        GroupPolicy/Operational de la stație și conținutul GPO din SYSVOL (gpresult / RSoP).
        Grupurile din care face parte contul.
        Hash-ul fișierului de pe destinație
        Hash-ul fișierului de pe destinație, procesul-verbal al transferului, suportul însuși.
        Hash-urile arhivei și ale fișierelor de pe suport, jurnalele programului, contul care a pornit programul (Prefetch nu îl conține).
        Hash-urile fișierelor, 4663 cu SACL pe fișierele sensibile, jurnalul USN al volumului suportului, jurnalele serverului de fișiere.
        Hash-urile fișierelor, jurnalul USN al volumului amovibil, 4663 cu SACL pe fișierele sensibile.
        Hash-urile tuturor copiilor, ordinea copierilor (USN, LNK, JumpList), originea fișierului (Zone.Identifier).
        IMAPI, programe de inscripționare executate, folderul Burn, discurile predate.
        Identificarea sursei comune a evenimentelor.
        Ieșirea comenzii (fișierul brut), procesul părinte și contul real care a pornit sesiunea.
        Inventarul adreselor calculatorului (DNS / CMDB).
        Inventarul adreselor calculatorului, jurnalele DHCP, activitatea contului după autentificare.
        Inventarul fizic al suporturilor, aprobarea de utilizare, activitatea pe volum.
        Istoricul actualizărilor din Windows Update, lista de pachete instalate (Get-HotFix), politica de actualizare a organizației.
        Istoricul conexiunilor și conținutul.
        Istoricul configurației DNS (DHCP-Client, copii ale registrului), politica de rețea așteptată.
        Istoricul programului, originea lui, rezultate ale altor scanere.
        Jurnalele DHCP care leagă adresa de un calculator.
        Jurnalele Hyper-V, discurile virtuale, rețeaua mașinii virtuale, folderele partajate.
        Jurnalele arhivate (Archive-*.evtx), Windows.old și copiile de umbră, dacă nu au fost aduse.
        Jurnalele arhivate (Archive-*.evtx), Windows.old\Windows\System32\winevt și config sau copiile de umbră pot conține conectări mai vechi.
        Jurnalele serverului țintă (SMBServer/Security 551, Security 4625).
        Jurnalul USN al volumului, care poate confirma sau infirma schimbarea după creare.
        Jurnalul controlerului de domeniu.
        Justificarea fiecărui cont.
        Linia de comandă a procesului, contul, identificatorul fizic al dispozitivului (VID/PID), jurnalele PowerShell.
        Lista fișierelor care nu au putut fi copiate din System32\Tasks (lipsuri de colectare, nevăzute de această regulă).
        Lista fișierelor care nu au putut fi copiate din System32\Tasks.
        Lista fișierelor necopiate din System32\Tasks și crearea activității (Security 4698, TaskScheduler 106).
        Momentele copierii fișierului și hive-ului; modificarea activității (Security 4702, TaskScheduler 140).
        Momentele exacte ale copierii fișierului și ale hive-ului.
        Momentul creării și contul care a creat abonamentul (jurnalul Microsoft-Windows-WMI-Activity/Operational).
        Momentul și autorul modificării controlului (Security 4719/4657, GroupPolicy/Operational), restabilirea controlului, activitatea pe volumul suportului.
        Nimic din jurnal nu lipsește din cauza acestei opriri: jurnalizarea reia la pornirea următoare.
        O comandă deletejournal ar apărea în același jurnal de procese; dacă jurnalele de procese (4688 cu linie de comandă, Sysmon 1) nu erau activate, ștergerea nu se vede.
        Ora ștergerii și contul (Security 4657, Sysmon 12/13), jurnalele de tranzacții ale hive-ului, copii mai vechi ale hive-ului.
        Ora ștergerii și contul care a șters (Registrul Windows nu le păstrează; ar putea apărea în Security 4657 sau Sysmon 12/13 dacă erau activate).
        Originea fișierului și contul care l-a creat.
        Politica organizației privind parolele.
        Politicile de grup aplicate (gpresult), starea efectivă pe stație și jurnalul de audit al modificării (Security 4657) dacă a fost activat.
        Procesul care a creat filtrul blocant.
        Procesul care a creat filtrul, aplicațiile vizate, starea agentului în consola EDR.
        Procesul care a schimbat orele (Prefetch, Security 4688, Sysmon 1), copia originală a fișierului, jurnalul USN al volumului.
        Procesul părinte, când auditul nu îl înregistrează.
        Procesul și sesiunea care au făcut schimbarea, motivul operațional.
        Procesul-verbal de distrugere, conținutul Coșului de reciclare, copiile de umbră.
        Procesul-verbal de distrugere, conținutul din copii de umbră, auditul ștergerii (4660).
        Registrul de dinainte (Windows.old, copii de umbră sau de siguranță), dacă nu a fost adus: acolo se vede dacă dispozitivele aveau cheie.
        Registrul de medii definit, în care să căutați seria {m.Serial}.
        Registrul foilor tipărite, contorul imprimantei, jurnalul serverului de tipărire.
        Registrul transferurilor completat pentru această ieșire
        Regulile de audit ale folderului la data accesului, jurnalul Security complet al perioadei.
        Reputația domeniului și proprietarul lui.
        Rezultatul comenzii (4688 nu arată dacă a reușit) și jurnalul USN anterior ștergerii, care nu mai poate fi citit după ștergere.
        Rezultatul comenzii și jurnalul USN anterior ștergerii, care nu mai există.
        Rezultatul regulii pe intrările listate.
        Rezultatul remedierii (curățat/pus în carantină).
        SRUM nu arată destinațiile; folosiți captura de rețea sau jurnalele firewall-ului pentru adrese.
        Scripturile și comenzile din sesiune (PowerShell 4104, 4688), stația sursă.
        Security 4624 pentru contul respectiv.
        Security 4719 (schimbarea politicii), dacă a fost auditat.
        Security 4719 (schimbarea politicii).
        Security 4732 (adăugarea în grup), dacă a fost auditat.
        Semnătura digitală a programului (nu este în evenimentul de firewall).
        Semnătura și hash-ul programului, originea lui (descărcare).
        Seria volumului (Partition/Diagnostic 1006), MountPoints2 al tuturor profilurilor, sesiunile de logon din jurul conectării.
        Seria volumului din LNK / ShellBags, evidența suporturilor ținută de unitate, conținutul și destinația oricărei copieri.
        Starea actuală a adaptorului, istoricul de driver, setările BIOS.
        Starea actuală a permisiunilor.
        Starea actuală a protecției.
        Starea din manage-bde -status, politica de grup BitLocker, unde este salvată cheia de recuperare.
        Starea efectivă a paravanului (Get-NetFirewallProfile).
        Starea efectivă a setării (auditpol /get, AuditQuerySystemPolicy).
        Stația sursă, dacă adresa este NAT sau proxy.
        Sursa independentă (stația de unde s-a autentificat contul), cererea de creare.
        Ce s-a șters cu adevărat și dacă există o copie (Coșul de reciclare, copii de siguranță, copii umbră).
        Tipul dispozitivului (tastatură, telefon), transferurile Bluetooth.
        Tipăririle făcute (PrintService 307), segmentul de rețea al imprimantei.
        Programul care a pus driverul pe stație, contul și data.
        Trafic efectiv al programului (firewall 5156, SRUM).
        Traficul în fereastră, BSSID-ul, adaptorul și cine l-a activat.
        Un EDR sau Sysmon care înregistrează procesele în alt jurnal.
        Un SAN pus doar în extensia cererii (CSR), cum este la șabloanele ESC1, NU apare în 4886 / 4887: absența acestui semnal nu exclude ESC1.
        Un export complet al jurnalului sau o copie VSS pentru comparație.
        Un jurnal USN mai complet (acesta nu arată o schimbare separată după creare).
        Urme de execuție pentru ținta scurtăturii, originea fișierului .lnk (descărcare, arhivă, suport).
        Verificarea conținutului transferat (hash) pe suport.
        Zone.Identifier (Mark-of-the-Web) al fișierului extras; jurnalul de extragere al arhivei.
        Zone.Identifier al fișierului extras; jurnalul de extragere al arhivei.
        sursă lipsă: cine a reinițializat magazinul de autentificare, de ce lipsește: magazinul nou nu păstrează contul celui care l-a șters, cum se pornește: Security 4663 pe folderul %ProgramData%\LogAnalyzer\auth (audit pe obiect, pornit de administrator).
        sursă lipsă: conținutul traficului (captură de pachete, PCAP), de ce lipsește: Windows nu păstrează conținutul traficului și o captură nu se poate face după fapt, cum se pornește: doar o captură pornită în timpul conectării (pktmon / netsh trace); pe o stație izolată nu există.
        sursă lipsă: jurnalul firewall-ului acelor profiluri, de ce lipsește: calea nu este pe un disc local fix și nu este urmată, cum se pornește: administratorul mută jurnalul pe un disc local (Proprietăți firewall → Jurnalizare).
        sursă lipsă: procesul-verbal de instalare a aplicației, de ce lipsește: nu este o sursă Windows, cum se pornește: se cere documentul de instalare și configurare a stației.
        sursă lipsă: starea stației înainte de instalare (imaginea sau procesul-verbal de pregătire), de ce lipsește: nu este o sursă Windows, cum se pornește: se cere procesul-verbal de pregătire / reinstalare a stației.
        """;

    private static readonly HashSet<string> CannotBeAnswered = NotAnswered.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal);

    private static string Root
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "LogAnalyzer.slnx"))) root = root.Parent;
            return root!.FullName;
        }
    }

    [Fact]
    public void Every_text_about_what_is_missing_is_known_or_is_on_the_written_list()
    {
        var known = MissingEvidenceCheck.Known.Concat(MissingEvidenceCheck.OfRules).Select(k => k.Whole).Append(MissingEvidenceCheck.ChainText).ToHashSet(StringComparer.Ordinal);
        var texts = RuleContracts.All.SelectMany(r => r.MissingEvidence).ToHashSet(StringComparer.Ordinal);
        int fromCatalogue = texts.Count;
        foreach (var file in new[] { "LogAnalyzer.Dfir.Core", "LogAnalyzer.Dfir.Windows" }.SelectMany(p => Directory.EnumerateFiles(Path.Combine(Root, p), "*.cs", SearchOption.AllDirectories))
                     .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && Path.GetFileName(f) != "RuleContracts.cs"))
            foreach (Match list in Regex.Matches(File.ReadAllText(file), """MissingEvidence\s*=\s*(?<l>[^;\r\n]*?\[.*?\])\s*(?:,\s*$|,\r?$|\}|;)""", RegexOptions.Singleline | RegexOptions.Multiline))
                foreach (Match text in Regex.Matches(list.Groups["l"].Value, "\"(?<t>(?:[^\"\\\\]|\\\\.)*)\""))
                    if (text.Groups["t"].Value.Length > 0) texts.Add(Regex.Unescape(text.Groups["t"].Value));
        Assert.True(fromCatalogue > 50 && texts.Count > fromCatalogue + 5, $"{fromCatalogue} {texts.Count}");
        var unknown = texts.Where(t => !known.Contains(t) && !CannotBeAnswered.Contains(t)).Order(StringComparer.Ordinal).ToList();
        Assert.True(unknown.Count == 0, "Texte „ce lipsește” necunoscute: puneți-le în MissingEvidenceCheck sau, dacă nu se pot verifica în caz, în lista scrisă de aici:\n" + string.Join("\n", unknown));
        Assert.Empty(CannotBeAnswered.Where(t => !texts.Contains(t)));   // a text that no rule writes any more is taken off the list
    }

    /// <summary>The proven case: the log of the tool is in the case, and Sysmon 3 names the tool among its connections.</summary>
    [Theory]
    [InlineData("Conexiunile de rețea ale uneltei.", "")]
    [InlineData("Conexiunile de rețea ale uneltei și contul care a pornit-o.", "Contul care a pornit-o.")]
    public void The_connections_of_a_tool_that_are_in_the_case_are_not_called_missing(string text, string left)
    {
        var at = new DateTime(2026, 10, 1, 10, 0, 0, DateTimeKind.Utc);
        string Said(params TimelineEvent[] timeline)
        {
            var f = new Finding { FindingId = "F-1", RuleId = "REMOTE-TOOL-EXECUTED", Title = "AnyDesk", Description = "d", File = @"C:\Demo\AnyDesk.exe", FirstSeenUtc = at, MissingEvidence = [text] };
            MissingEvidenceCheck.Correct([f], timeline);
            return string.Join(" ", f.MissingEvidence);
        }
        Assert.Equal(text, Said());
        Assert.Equal(left, Said(W11.Sysmon(3, 1, ("Initiated", "true"), ("Image", @"C:\Demo\AnyDesk.exe"), ("DestinationIp", "203.0.113.10"))));
    }
}
