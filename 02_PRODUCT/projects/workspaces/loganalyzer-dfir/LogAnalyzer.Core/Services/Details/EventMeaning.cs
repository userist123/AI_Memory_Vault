using System;
using System.Collections.Generic;
using System.Linq;

namespace LogAnalyzer.Core.Services.Details
{
    /// <summary>
    /// Plain-language reading of the Windows events an investigator meets most, and of the codes inside them.
    /// Meanings are documented Microsoft semantics; nothing here asserts that an event is malicious.
    /// </summary>
    public static class EventMeaning
    {
        public static readonly Dictionary<string, string> LogonTypes = new()
        {
            ["0"] = "System", ["2"] = "interactiv (tastatură/ecran)", ["3"] = "rețea (ex. share SMB)", ["4"] = "batch (activitate planificată)",
            ["5"] = "serviciu", ["7"] = "deblocare ecran", ["8"] = "rețea cu parolă în clar (ex. IIS basic)",
            ["9"] = "NewCredentials (runas /netonly)", ["10"] = "RemoteInteractive (RDP)", ["11"] = "CachedInteractive (fără controler de domeniu)",
            ["12"] = "CachedRemoteInteractive", ["13"] = "CachedUnlock",
        };

        public static readonly Dictionary<string, string> NtStatus = new(StringComparer.OrdinalIgnoreCase)
        {
            ["0xc000006d"] = "nume de utilizator sau parolă greșite", ["0xc000006a"] = "parolă greșită", ["0xc0000064"] = "utilizator inexistent",
            ["0xc0000234"] = "cont blocat", ["0xc0000072"] = "cont dezactivat", ["0xc000006f"] = "autentificare în afara orelor permise",
            ["0xc0000070"] = "autentificare de pe o stație nepermisă", ["0xc0000071"] = "parolă expirată", ["0xc0000193"] = "cont expirat",
            ["0xc0000224"] = "parola trebuie schimbată la următoarea autentificare", ["0xc000015b"] = "tipul de logon nu este permis contului",
            ["0xc0000133"] = "ceas desincronizat între client și server", ["0xc000005e"] = "niciun server de autentificare disponibil",
            ["0xc0000413"] = "autentificare blocată de firewall-ul de autentificare", ["0x0"] = "succes",
        };

        public static readonly Dictionary<string, string> WellKnownSids = new(StringComparer.OrdinalIgnoreCase)
        {
            ["S-1-5-18"] = "LocalSystem", ["S-1-5-19"] = "LocalService", ["S-1-5-20"] = "NetworkService",
            ["S-1-5-32-544"] = "grupul Administrators", ["S-1-5-32-545"] = "grupul Users", ["S-1-5-32-555"] = "Remote Desktop Users",
            ["S-1-5-7"] = "Anonymous", ["S-1-1-0"] = "Everyone", ["S-1-0-0"] = "NULL SID",
        };

        public static readonly Dictionary<string, string> ElevationTypes = new(StringComparer.OrdinalIgnoreCase)
        {
            ["%%1936"] = "token complet (UAC dezactivat sau cont built-in)", ["%%1937"] = "token elevat (Run as administrator)", ["%%1938"] = "token limitat (neelevat)",
        };

        private static readonly Dictionary<int, string> Security = new()
        {
            [4624] = "Autentificare reușită pe această stație. Tipul de logon arată cum (local, rețea, RDP…); IpAddress/WorkstationName arată de unde.",
            [4625] = "Autentificare EȘUATĂ. Status/SubStatus spun de ce. Multe eșecuri la rând pentru același cont sau de la aceeași adresă indică ghicirea parolei.",
            [4634] = "Sesiune închisă (logoff). Se leagă de 4624 prin TargetLogonId.",
            [4647] = "Deconectare inițiată de utilizator.",
            [4648] = "Autentificare cu credențiale explicite (runas, conectare la alt server cu alt cont). Frecventă la mișcare laterală.",
            [4672] = "Sesiunii i s-au atribuit privilegii speciale (cont de administrator sau echivalent).",
            [4688] = "Proces nou creat. NewProcessName și CommandLine (dacă auditul liniei de comandă e activ) arată ce s-a rulat; ParentProcessName arată cine l-a pornit.",
            [4689] = "Proces încheiat.",
            [4697] = "Serviciu instalat în sistem (persistență frecventă).",
            [4698] = "Activitate planificată creată (persistență frecventă).",
            [4699] = "Activitate planificată ștearsă.",
            [4700] = "Activitate planificată activată.",
            [4702] = "Activitate planificată modificată.",
            [4719] = "Politica de audit a sistemului a fost modificată (cineva poate reduce ce se înregistrează).",
            [4720] = "Cont de utilizator creat.",
            [4722] = "Cont de utilizator activat.",
            [4723] = "Încercare de schimbare a propriei parole.",
            [4724] = "Resetare de parolă a altui cont (de către un administrator).",
            [4725] = "Cont de utilizator dezactivat.",
            [4726] = "Cont de utilizator șters.",
            [4728] = "Membru adăugat într-un grup global de securitate.",
            [4732] = "Membru adăugat într-un grup local de securitate (ex. Administrators).",
            [4733] = "Membru eliminat dintr-un grup local.",
            [4738] = "Cont de utilizator modificat.",
            [4740] = "Cont blocat după prea multe parole greșite.",
            [4768] = "Tichet Kerberos TGT cerut (autentificare în domeniu).",
            [4769] = "Tichet de serviciu Kerberos cerut. Cereri RC4 (0x17) către multe servicii pot indica Kerberoasting.",
            [4887] = "Autoritatea de certificare a emis un certificat. Un nume alternativ (SAN) cerut de solicitant poate permite autentificarea ca alt cont.",
            [4771] = "Pre-autentificare Kerberos eșuată (parolă greșită în domeniu).",
            [4776] = "Validare de credențiale NTLM.",
            [4778] = "Sesiune (RDP) reconectată.",
            [4779] = "Sesiune (RDP) deconectată.",
            [4798] = "Enumerare a grupurilor locale ale unui utilizator.",
            [4799] = "Enumerare a membrilor unui grup local (recunoaștere frecventă).",
            [4616] = "Ora sistemului a fost schimbată (poate afecta cronologia și poate fi folosită pentru a ascunde activitate).",
            [5140] = "Acces la un share de rețea.",
            [5145] = "Verificare de acces la un fișier dintr-un share de rețea.",
            [5156] = "Conexiune permisă de Windows Filtering Platform.",
            [5157] = "Conexiune BLOCATĂ de Windows Filtering Platform (de exemplu de o regulă de izolare).",
            [6416] = "Dispozitiv extern nou recunoscut (ex. stick USB).",
            [1102] = "Jurnalul Security a fost ȘTERS. Pe o stație auditată aproape întotdeauna necesită explicație.",
            // Senior review E1: events the engines analyse (Kerberos/AD, file server, employee activity, credentials) and that had no meaning.
            [4656] = "S-a cerut acces la un obiect (fișier, folder sau cheie de registru). Arată cine a încercat să-l deschidă și cu ce drepturi; apare doar dacă auditul accesului la obiecte este pornit.",
            [4662] = "S-a făcut o operație asupra unui obiect din Active Directory. Dacă operația folosește drepturile de replicare a parolelor și contul NU este un controler de domeniu, poate fi un furt al parolelor tuturor conturilor (DCSync).",
            [4663] = "S-a folosit un drept asupra unui obiect (fișier, folder sau cheie de registru). AccessMask arată dreptul folosit: citire, scriere sau ștergere. Dreptul de ștergere (DELETE) este folosit și la redenumire sau mutare: singur, evenimentul nu dovedește că obiectul a fost șters; ștergerea o confirmă evenimentul 4660 cu același HandleId. Multe ștergeri sau scrieri în scurt timp pot indica criptare (ransomware) sau distrugere de date.",
            [4659] = "S-a cerut deschiderea unui obiect pentru a fi șters. Este o cerere: singur, evenimentul nu dovedește că obiectul a fost șters.",
            [4739] = "Politica domeniului (parole, blocarea conturilor) a fost modificată.",
            [4742] = "Contul unui calculator din domeniu a fost modificat. O schimbare neașteptată (de exemplu nume de serviciu sau delegare) poate pregăti un atac asupra domeniului.",
            [4756] = "Membru adăugat într-un grup universal de securitate (grup valabil în toată pădurea de domenii).",
            [4800] = "Ecranul stației a fost blocat (utilizatorul a plecat de la stație sau a apăsat Win+L).",
            [4801] = "Ecranul stației a fost deblocat (utilizatorul s-a întors și a introdus parola).",
            [4907] = "Setările de audit ale unui obiect (ce se înregistrează despre el) au fost schimbate.",
            [4658] = "Un program a închis un fișier sau un obiect marcat pentru audit (împreună cu 4656 arată cât timp a fost deschis).",
            [4660] = "Un fișier sau un obiect marcat pentru audit a fost șters (numele lui este în evenimentul 4663 cu același HandleId).",
            [4670] = "Permisiunile unui obiect (fișier, folder, cheie de registru) au fost schimbate.",
            [307] = "Un document a fost tipărit (jurnalul PrintService/Operational): numele documentului, cine l-a tipărit, imprimanta și numărul de pagini.",
            [5136] = "Un obiect din Active Directory a fost modificat (ce atribut, valoarea veche și cea nouă). Modificările de politici de grup sau de drepturi trebuie să fie aprobate.",
            [5137] = "Un obiect nou a fost creat în Active Directory (cont, grup, calculator, politică de grup).",
            [5139] = "Un obiect din Active Directory a fost mutat în altă unitate organizațională.",
            [5141] = "Un obiect a fost șters din Active Directory.",
            [5379] = "Au fost citite credențiale salvate în Windows Credential Manager. Apare și la funcționarea normală a programelor; multe citiri la rând, făcute de un program neobișnuit, pot indica furtul parolelor salvate.",
        };

        // Events of the Security log only: unlike the table above, never read for another source (the same number can mean something else there).
        private static readonly Dictionary<int, string> SecurityOnly = new()
        {
            [4608] = "Windows pornește (subsistemul de securitate s-a încărcat).",
            [4610] = "Autoritatea locală de securitate (LSA) a încărcat un pachet de autentificare. Apare la pornire.",
            [4611] = "Un proces de autentificare de încredere s-a înregistrat la autoritatea locală de securitate (LSA). Apare la pornire.",
            [4614] = "Managerul conturilor (SAM) a încărcat un pachet de notificare, care este anunțat la schimbarea parolelor. Unul necunoscut poate fura parole.",
            [4622] = "Autoritatea locală de securitate (LSA) a încărcat un pachet de securitate. Unul necunoscut poate fura parole.",
            [4627] = "Lista grupurilor din care face parte contul care s-a autentificat (însoțește 4624).",
            [4661] = "S-a cerut acces la un obiect din Active Directory sau din baza conturilor (SAM).",
            [4673] = "A fost apelat un serviciu care cere un privilegiu. Apare des și la funcționarea normală.",
            [4674] = "S-a încercat o operație asupra unui obiect protejat, cu un privilegiu. Apare des și la funcționarea normală.",
            [4690] = "Un program a încercat să copieze un identificator (handle) al unui obiect deschis.",
            [4696] = "Unui proces i s-a atribuit un jeton de securitate (identitatea cu care rulează).",
            [4701] = "Activitate planificată dezactivată.",
            [4703] = "Drepturile unui cont au fost activate sau dezactivate într-un proces. Apare des și la funcționarea normală.",
            [4704] = "Unui cont i s-a dat un drept de utilizator.",
            [4705] = "Unui cont i s-a retras un drept de utilizator.",
            [4717] = "Unui cont i s-a dat un drept de conectare la sistem.",
            [4718] = "Unui cont i s-a retras un drept de conectare la sistem.",
            [4727] = "Grup global de securitate creat.",
            [4729] = "Membru eliminat dintr-un grup global de securitate.",
            [4731] = "Grup local de securitate creat.",
            [4734] = "Grup local de securitate șters.",
            [4735] = "Grup local de securitate modificat.",
            [4737] = "Grup global de securitate modificat.",
            [4741] = "Contul unui calculator a fost creat în domeniu.",
            [4743] = "Contul unui calculator a fost șters din domeniu.",
            [4757] = "Membru eliminat dintr-un grup universal de securitate.",
            [4767] = "Cont de utilizator deblocat.",
            [4781] = "Numele unui cont a fost schimbat.",
            [4902] = "Windows a creat tabela politicii de audit pe utilizatori. Apare la pornire.",
            [4904] = "S-a încercat înregistrarea unei surse de evenimente în jurnalul Security.",
            [4905] = "S-a încercat anularea înregistrării unei surse de evenimente din jurnalul Security.",
            [4945] = "La pornirea firewall-ului Windows a fost listată o regulă existentă.",
            [4946] = "O regulă a fost adăugată în lista de excepții a firewall-ului Windows.",
            [4947] = "O regulă din lista de excepții a firewall-ului Windows a fost modificată.",
            [4948] = "O regulă din lista de excepții a firewall-ului Windows a fost ștearsă.",
            [4957] = "Firewall-ul Windows nu a aplicat o regulă.",
            [4985] = "S-a schimbat starea unei tranzacții (o operație pe fișiere sau pe registru).",
            [5024] = "Serviciul firewall Windows a pornit.",
            [5025] = "Serviciul firewall Windows a fost oprit.",
            [5033] = "Driverul firewall-ului Windows a pornit.",
            [5038] = "Verificarea integrității codului a găsit că amprenta unui fișier nu este cea așteptată: fișierul poate fi modificat sau discul poate avea erori.",
            [5058] = "Operație cu un fișier care păstrează o cheie criptografică.",
            [5059] = "Operație de mutare (export sau import) a unei chei criptografice.",
            [5061] = "Operație criptografică.",
            [5142] = "Un share de rețea a fost adăugat.",
            [5143] = "Un share de rețea a fost modificat.",
            [5144] = "Un share de rețea a fost șters.",
            [5152] = "Windows Filtering Platform a blocat un pachet de rețea.",
            [5154] = "Windows Filtering Platform a permis unui program sau serviciu să asculte pe un port.",
            [5158] = "Windows Filtering Platform a permis legarea la un port local.",
            [5159] = "Windows Filtering Platform a blocat legarea la un port local.",
            [5447] = "Un filtru al Windows Filtering Platform (firewall) a fost schimbat.",
        };

        private static readonly Dictionary<int, string> System_ = new()
        {
            [104] = "Un jurnal de evenimente a fost șters.",
            [7045] = "Serviciu nou instalat (persistență frecventă; verificați ImagePath).",
            [7036] = "Un serviciu și-a schimbat starea (pornit/oprit).",
            [7040] = "Tipul de pornire al unui serviciu a fost schimbat.",
            [6005] = "Serviciul Event Log a pornit (pornire sistem).",
            [6006] = "Serviciul Event Log s-a oprit (oprire sistem).",
            [6008] = "Oprirea anterioară a sistemului a fost neașteptată.",
            [6011] = "Numele calculatorului s-a schimbat (evenimentul arată numele vechi și pe cel nou).",
            [1074] = "Oprire/repornire inițiată de un proces sau utilizator.",
            [1100] = "Serviciul de jurnalizare a evenimentelor s-a oprit. La o oprire normală a stației este firesc; altfel, cât timp serviciul este oprit nu se înregistrează nimic.",
            [1102] = "Jurnalul Security a fost ȘTERS. Pe o stație auditată aproape întotdeauna necesită explicație.",
            [1] = "Ora sistemului a fost schimbată (Kernel-General 1). Motivul (Reason) arată dacă a fost sincronizarea automată sau o schimbare făcută de o persoană ori de un program.",
            [22] = "Fusul orar al sistemului a fost schimbat (Kernel-General 22). Orele locale din jurnale se mută; orele UTC rămân corecte.",
        };

        // Senior review E1: providers the engines read that none of the dictionaries above covers. Provider is matched by a fragment of its name.
        private static readonly (string Provider, int Id, string Text)[] ByProvider =
        [
            ("DNSServer", 513, "O zonă DNS a fost ștearsă."),
            ("DNSServer", 515, "O înregistrare DNS a fost creată."),
            ("DNSServer", 516, "O înregistrare DNS a fost ștearsă."),
            ("DNSServer", 519, "O înregistrare DNS a fost creată prin actualizare dinamică."),
            ("DNSServer", 520, "O înregistrare DNS a fost ștearsă prin actualizare dinamică."),
            // the ScreenConnect (ConnectWise Control) client writes its sessions to the Application log with ID 0 and source "ScreenConnect Client (<thumbprint>)"
            ("ScreenConnect Client", 0, "ScreenConnect (aplicație de acces de la distanță): un rând din jurnalul sesiunilor clientului, de exemplu o conectare, o deconectare, un transfer de fișiere sau o comandă executată de la distanță. Textul arată ce s-a întâmplat; cine s-a conectat nu reiese întotdeauna din el."),
            ("Kernel-Power", 41,"Stația a repornit fără o oprire corectă (pană de curent, blocare, buton de pornire ținut apăsat). Ce rula atunci s-a întrerupt brusc."),
            ("WindowsUpdateClient", 19, "Windows Update: o actualizare a fost instalată cu succes; titlul ei (updateTitle) arată ce a fost instalat. Ultima instalare reușită dă vârsta actualizărilor stației."),
            ("WLAN-AutoConfig", 8001, "Wi-Fi: stația s-a conectat la o rețea fără fir; evenimentul are numele rețelei (SSID), adaptorul folosit și tipul de autentificare."),
            ("WLAN-AutoConfig", 8003, "Wi-Fi: stația s-a deconectat de la o rețea fără fir (marchează sfârșitul conectării)."),
            ("WLAN-AutoConfig", 11001, "Wi-Fi: asocierea cu rețeaua fără fir a reușit; evenimentul are adaptorul, adresa fizică locală (LocalMac) și numele rețelei (SSID)."),
            ("NCSI", 4042, "Windows a schimbat verdictul de acces al unei rețele: internet, doar rețea locală sau fără conectivitate."),
            ("WinRM", 6, "WinRM: această stație a deschis o sesiune de comenzi de la distanță către alt calculator."),
            ("WinRM", 91, "WinRM: pe această stație s-a creat o sesiune de comenzi de la distanță (cineva a rulat comenzi aici de pe alt calculator)."),
            ("WinRM", 142, "WinRM: o operație de comenzi de la distanță a eșuat."),
            ("DNS-Server", 257, "Server DNS: a răspuns cu succes la o cerere de nume."),
            ("DNS-Server", 258, "Server DNS: a răspuns cu eroare la o cerere de nume (numele nu există sau cererea a fost refuzată)."),
            ("DNS-Server", 259, "Server DNS: a ignorat o cerere de nume."),
            ("DNS-Server", 260, "Server DNS: a trimis cererea mai departe, către alt server DNS (recursivitate)."),
            ("GroupPolicy", 5016, "Politica de grup: o componentă (extensie) a terminat aplicarea setărilor pe stație."),
            ("GroupPolicy", 5017, "Politica de grup: un pas din aplicarea politicii s-a încheiat (cu durata lui)."),
            ("GroupPolicy", 5312, "Politica de grup: lista politicilor (GPO) care se aplică acestei stații sau acestui utilizator."),
            ("GroupPolicy", 7320, "Politica de grup: eroare la aplicare. Codul de eroare din eveniment arată cauza (de exemplu controlerul de domeniu nu a putut fi contactat)."),
            ("UserPnp", 20001, "Windows a instalat driverul unui dispozitiv nou conectat (de exemplu un stick USB). Numele și seria dispozitivului sunt în eveniment."),
            ("UserPnp", 20003, "Windows a adăugat serviciul (driverul) pentru un dispozitiv nou conectat (de exemplu un stick USB)."),
            ("Microsoft Office", 300, "Un mesaj al programelor Office (de exemplu întrebarea dacă se salvează modificările), cu numele documentului când mesajul îl spune. Documentul poate să nu mai existe; nu se vede ce s-a răspuns."),
            ("Ntfs", 151, "Windows a numărat singur câte fișiere au fost șterse într-un interval, pe programe. Înregistrarea nu spune ce fișiere și nici ce cont; numele programelor sunt scurtate la 14 litere."),
            ("StorDiag", 507, "O cerere a Windows către un disc (alta decât o citire sau o scriere) nu a reușit. Producătorul, modelul și seria discului sunt în eveniment. Nu arată cine l-a conectat și nici ce s-a făcut cu el."),
            ("StorageSpaces-Driver", 207, "Windows a notat un disc al stației. Producătorul, modelul și seria lui sunt în eveniment. Nu arată cine l-a conectat și nici ce s-a făcut cu el."),
            ("volsnap", 25, "Copiile de umbră (punctele de restaurare) ale unui disc au fost abandonate, de obicei din lipsă de spațiu. Fișierele vechi nu mai pot fi recuperate din ele."),
            ("volsnap", 33, "Cea mai veche copie de umbră a unui disc a fost ștearsă ca să se facă loc pentru una nouă."),
        ];

        /// <summary>Microsoft Entra ID sign-in error codes (documented AADSTS codes), as the cloud engines read them from sign-in logs.</summary>
        public static readonly Dictionary<int, string> EntraSignInCodes = new()
        {
            [50053] = "Autentificare în cloud blocată: contul a fost blocat temporar după prea multe parole greșite sau încercarea a venit de la o adresă cunoscută ca rău-intenționată.",
            [50074] = "Autentificarea în cloud a cerut verificarea în doi pași (MFA). Parola era corectă; dacă utilizatorul nu a încercat atunci să intre, altcineva îi știe parola.",
            [50125] = "Autentificarea în cloud a fost întreruptă ca să se schimbe parola sau să se înregistreze o metodă de verificare.",
            [53003] = "Autentificare în cloud blocată de o regulă de acces condiționat a organizației (loc, dispozitiv sau risc nepermis).",
        };

        /// <summary>True when any of the tables above has a plain-language meaning for this event ID (for whatever provider).</summary>
        public static bool HasMeaning(int eventId) =>
            Security.ContainsKey(eventId) || SecurityOnly.ContainsKey(eventId) || System_.ContainsKey(eventId) || Other.ContainsKey(eventId) ||
            ByProvider.Any(p => p.Id == eventId) || EntraSignInCodes.ContainsKey(eventId) || LogAnalyzer.Dfir.Devices.NtfsVolumeLog.Meaning(eventId, _ => null) is not null;

        private static readonly Dictionary<int, string> Other = new()
        {
            [4104] = "PowerShell: conținutul unui bloc de script executat (Script Block Logging). Căutați descărcări, cod codificat, dezactivare Defender.",
            [400] = "PowerShell: motorul a pornit (HostApplication arată linia de comandă).",
            [1116] = "Microsoft Defender a detectat malware.",
            [1117] = "Microsoft Defender a acționat împotriva malware-ului.",
            [5001] = "Protecția în timp real a Microsoft Defender a fost DEZACTIVATĂ.",
            [5010] = "Căutarea programelor spion și a programelor nedorite de către Microsoft Defender a fost DEZACTIVATĂ.",
            [5012] = "Căutarea virușilor de către Microsoft Defender a fost DEZACTIVATĂ.",
            [5007] = "Configurația Microsoft Defender a fost modificată (verificați excluderile).",
            [1] = "Sysmon: proces creat (cu hash și linie de comandă).",
            [3] = "Sysmon: conexiune de rețea inițiată de un proces.",
            [11] = "Sysmon: fișier creat.",
            [22] = "Sysmon: interogare DNS a unui proces.",
            [7] = "Sysmon: un program a încărcat o bibliotecă (DLL). O bibliotecă încărcată din Temp sau din Public poate fi cod rău-intenționat strecurat într-un program legitim.",
            [8] = "Sysmon: un proces a pornit un fir de execuție în ALT proces (CreateRemoteThread). Este tehnica clasică de injectare a codului în alt program.",
            [10] = "Sysmon: un proces a deschis memoria altui proces. Dacă ținta este lsass.exe (procesul care păstrează parolele), poate fi furt de parole.",
            [12] = "Sysmon: o cheie de registru a fost creată sau ștearsă.",
            [13] = "Sysmon: o valoare din registru a fost modificată.",
            [14] = "Sysmon: o cheie sau o valoare din registru a fost redenumită.",
            [15] = "Sysmon: a fost scris un flux alternativ al unui fișier (de exemplu marcajul „descărcat de pe internet”). Datele pot fi ascunse în astfel de fluxuri.",
            [11707] = "Windows Installer: produs instalat.",
            [11724] = "Windows Installer: produs dezinstalat.",
        };

        public static void Explain(int eventId, string provider, IReadOnlyDictionary<string, string> data, List<string> into)
        {
            string? text = null;
            if (provider.Contains("Security-Auditing", StringComparison.OrdinalIgnoreCase) || provider.Equals("Security", StringComparison.OrdinalIgnoreCase))
            {
                if (!Security.TryGetValue(eventId, out text)) SecurityOnly.TryGetValue(eventId, out text);
            }
            else if (provider.Contains("Eventlog", StringComparison.OrdinalIgnoreCase) || provider.Contains("Service Control Manager", StringComparison.OrdinalIgnoreCase) ||
                     provider.Contains("Kernel-General", StringComparison.OrdinalIgnoreCase) || provider.Equals("User32", StringComparison.OrdinalIgnoreCase))
                System_.TryGetValue(eventId, out text);
            text ??= ByProvider.FirstOrDefault(p => p.Id == eventId && provider.Contains(p.Provider, StringComparison.OrdinalIgnoreCase)).Text;
            if (provider.Contains(LogAnalyzer.Dfir.Devices.NtfsVolumeLog.Provider, StringComparison.OrdinalIgnoreCase)) text ??= LogAnalyzer.Dfir.Devices.NtfsVolumeLog.Meaning(eventId, k => data.GetValueOrDefault(k));
            text ??= Other.TryGetValue(eventId, out var o) &&
                     (provider.Contains("PowerShell", StringComparison.OrdinalIgnoreCase) || provider.Contains("Defender", StringComparison.OrdinalIgnoreCase) ||
                      provider.Contains("Sysmon", StringComparison.OrdinalIgnoreCase) || provider.Contains("MsiInstaller", StringComparison.OrdinalIgnoreCase))
                ? o : null;
            text ??= Security.TryGetValue(eventId, out var s) && eventId >= 4600 ? s : null;
            text ??= EntraSignInCodes.TryGetValue(eventId, out var entra) &&
                     (provider.Contains("Azure", StringComparison.OrdinalIgnoreCase) || provider.Contains("Entra", StringComparison.OrdinalIgnoreCase) ||
                      provider.Contains("AAD", StringComparison.OrdinalIgnoreCase) || provider.Contains("SignIn", StringComparison.OrdinalIgnoreCase) ||
                      provider.Contains("M365", StringComparison.OrdinalIgnoreCase))
                ? entra : null;
            if (text is not null) into.Add(text);

            string D(string k) => data.TryGetValue(k, out var v) ? v : "";
            switch (eventId)
            {
                case 4624:
                case 4625:
                    var lt = D("LogonType");
                    if (LogonTypes.TryGetValue(lt, out var ltText)) into.Add($"Tip de logon {lt}: {ltText}.");
                    var who = $"{D("TargetDomainName")}\\{D("TargetUserName")}".Trim('\\');
                    if (who.Length > 0) into.Add($"Cont: {who}.");
                    var from = $"{D("IpAddress")} {D("WorkstationName")}".Trim();
                    if (from.Length > 0 && from != "-" && from != "- -") into.Add($"Origine: {from}.");
                    if (eventId == 4625)
                    {
                        var st = D("SubStatus").Length > 0 && D("SubStatus") != "0x0" ? D("SubStatus") : D("Status");
                        if (NtStatus.TryGetValue(st, out var why)) into.Add($"Motivul eșecului: {why} ({st}).");
                    }
                    if (D("ElevatedToken") == "%%1842") into.Add("Sesiunea are token elevat (drepturi de administrator).");
                    // Owner 2026-10-11: a controller must not mistake the operating system's own logons for a person's activity.
                    if (eventId == 4624 && (lt is "0" or "5" || D("TargetUserSid") is "S-1-5-18" or "S-1-5-19" or "S-1-5-20" || D("TargetUserName").EndsWith('$') ||
                                            D("TargetUserName") is "SYSTEM" or "LOCAL SERVICE" or "NETWORK SERVICE" || D("TargetUserName").StartsWith("DWM-") || D("TargetUserName").StartsWith("UMFD-")))
                        into.Add("Pe înțeles: operație normală a Windows (un serviciu sau sistemul însuși s-a autentificat), NU activitatea unei persoane. Astfel de evenimente apar de sute de ori pe zi; la control nu contează.");
                    else if (eventId == 4624 && lt is "2" or "10" or "11" or "7")
                        into.Add("Pe înțeles: o persoană a intrat pe stație" + (lt == "10" ? " de la distanță (Remote Desktop)." : lt == "7" ? " deblocând ecranul." : " la tastatură.") + " Contul și ora se compară cu cine avea voie să lucreze atunci.");
                    break;
                case 4688:
                    if (D("NewProcessName").Length > 0) into.Add($"A rulat: {D("NewProcessName")}");
                    if (D("CommandLine").Length > 0) into.Add($"Linie de comandă: {SecretMask.Apply(D("CommandLine"))}");
                    if (D("ParentProcessName").Length > 0) into.Add($"Pornit de: {D("ParentProcessName")}");
                    if (ElevationTypes.TryGetValue(D("TokenElevationType"), out var el)) into.Add($"Elevare: {el}.");
                    break;
                case 4720:
                case 4726:
                case 4732:
                case 4728:
                    into.Add($"Cont țintă: {D("TargetDomainName")}\\{D("TargetUserName")} {D("MemberName")}; modificare făcută de: {D("SubjectDomainName")}\\{D("SubjectUserName")}.".Replace("\\ ", " "));
                    break;
                case 5157:
                case 5156:
                    into.Add($"Aplicație: {D("Application")}; destinație {D("DestAddress")}:{D("DestPort")}; protocol {D("Protocol")}.");
                    break;
                case 7045:
                    into.Add($"Serviciu: {D("ServiceName")}; executabil: {SecretMask.Apply(D("ImagePath"))}; cont: {D("AccountName")}; pornire: {D("StartType")}.");
                    break;
            }
        }
    }
}
