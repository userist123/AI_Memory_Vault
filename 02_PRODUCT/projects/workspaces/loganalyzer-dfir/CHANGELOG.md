# Jurnalul versiunilor

## 1.0.0

Prima versiune destinată vânzării.

### Nou
- Trei module dintr-un singur cod: Insula (stație izolată), Arhipelag (rețea izolată), Continent (rețea conectată).
- Controlul stației cu raport pentru proces-verbal; cazuri cu probe, custodie, cronologie, constatări și raport de incident.
- Licență offline `LA2`, pe stație, pe modul și pe capabilități, cu dată de expirare. Cererea de licență este un fișier.
- Fereastra „Despre și licență”: versiune, modul, titular, expirare, drepturi, Hardware ID, starea semnăturii; reînnoire oricând; avertisment cu 30 de zile înainte de expirare.
- License Manager pentru vânzător: valabilități gata făcute (probă 30 de zile, 1 an, 2 ani, dată aleasă) și registrul licențelor emise.
- Monitor de dispozitive, registre, politici și profil de proceduri.
- Încărcarea fișierelor locale în toate modulele; paginare la evenimente, cronologie și registru.
- Notele analistului se salvează în cazul deschis.
- Runtime .NET 10.0.16 inclus în pachet; YamlDotNet 18.1.2.
- `LogAnalyzer.Motor.exe`: cititor de jurnale Windows pentru investigație, într-un proces separat, cu drepturi reduse.
- Listele PCA din Windows 11 (programe pornite din interfață) și ultima folosire a camerei și a microfonului.
- Meniu pe clic dreapta în tabele, „Oprește importul”, pagina „Setări” cu pachetul pentru asistență și scurtăturile de la tastatură.
- Nivelurile „Simplu” și „Expert”.
- Măsurat pe Windows Server 2025 cu 4 procesoare: importul a 150.000 de evenimente a scăzut de la 49 de secunde la sub 15; fereastra nu mai îngheață la căutare (înainte: 3,8 secunde); un jurnal Security cu 15.579 de înregistrări este citit de motor în 0,04 secunde, față de 0,79 cu cititorul Windows.

### Reparat
- Rapoartele sesiunii nu mai afirmă integritate, caracter oficial sau liste complete când nu le au.
- Orele au fusul scris: în investigație, ora cazului cu UTC în paranteză; în unele tabele, UTC.
- Orele lucrate se calculează numai din perechi reale de evenimente.
- Matricea MITRE pornește din detecțiile reale, iar acoperirea din regulile încărcate.
- Testarea regulilor folosește motorul real.
- O licență validă care nu poate fi salvată este raportată separat, iar cea veche nu se pierde.
- Exporturile CSV sunt complete și neutralizează formulele; STIX și MISP conțin indicatorii întregii sesiuni.
- Au fost eliminate din aplicație comenzi fără legătură, care inventau date.
- Un ceas pus odată greșit nu mai face refuzate licențele emise ulterior: ora înregistrată se ține separat pe fiecare licență.
- Actualizarea nu mai este refuzată după un autotest rulat din folderul instalat.
- Instalarea, actualizarea și dezinstalarea nu mai eșuează când antivirusul ține deschis câteva secunde un fișier al programului: se reiau, cel mult un minut.
- Aplicația pornește și când WMI sau lista plăcilor de rețea nu răspunde, iar o primă pornire întreruptă se reia.
- O bază de lucru care nu mai poate fi citită (parolă Windows resetată, fișier deteriorat) nu mai oprește pornirea: aplicația întreabă, o pune deoparte și face una nouă.
- O listă de conturi deteriorată sau ținută de alt program nu mai este luată drept prima pornire, care ar fi scris peste ea.
- Acoperirea din matricea MITRE numără și regulile investigației complete.
- O constatare este „coroborată” numai când două surse independente arată același fapt despre același obiect.
- Exportul mascat ascunde identificatori care rămâneau la vedere (adrese urmate de punct, stații cu nume scurt, nume din fișiere).
- Parolele scrise în comenzi nu se mai arată în constatări și rapoarte.
- Politica firewall-ului privat se citește din cheile corecte.
- O versiune mai veche pornită pe același cont nu mai pierde rândurile din baza de lucru.
- La „Control nou”, ce ați scris și nu este într-un raport salvat nu se mai pierde fără întrebare.
- Au fost eliminate parsere și servicii pe care nu le apela nimic, inclusiv trimiterea către SIEM.

### Securitate
- `LA1` (fără modul) este acceptată numai de Insula; instrumentele emit numai `LA2`.
- Operațiile de import, export, raport, conturi și politici cer licența; după expirare aplicația este în citire.
- Folderele de seturi de amprente și de informații despre amenințări pregătite de un utilizator standard sunt refuzate.
- Fișierele YAML neîncrezute sunt citite cu plafoane; regulile refuzate rămân listate.
- `--self-test-out` nu mai suprascrie alt fișier decât un raport self-test.
- Cheia pachetelor de date se scrie criptată.
- Fișierele și folderele se deschid numai prin `explorer.exe` din folderul Windows.
- Sesiunea blocată ascunde toate ferestrele aplicației, nu numai fereastra principală.
- Inactivitatea se măsoară după tastatură și mouse; o pagină care se reîmprospătează singură nu mai ține sesiunea deschisă.
- A fost scoasă din cod o a doua schemă de licențe, mai veche și mai slabă, rămasă nefolosită.

### De știut la actualizarea de la o versiune anterioară
- O stație cu serie generică a plăcii de bază primește un Hardware ID nou (include identificatorul SMBIOS): licența trebuie reemisă.
- Licențele `LA1` de pe Arhipelag și Continent trebuie înlocuite cu `LA2`.
- Cheile din schema veche nu sunt acceptate.

### Limite cunoscute
- Produsul nu este certificat și nu este acreditat.
- Matricea de versiuni Windows nu este testată integral; validarea pe corpus real nu este făcută de CI.
- Rapoartele sesiunii nu reverifică amprentele; reverificarea o face raportul de caz.
- Nu există SIEM, recepție syslog în interfață, actualizare automată, retragere de la distanță a licenței, notificări NIS2, CASE/UCO, Plaso sau conversie KQL/SPL.
- `intel.online` și `update.online` sunt rezervate, fără funcție.
- Semnătura Authenticode există numai dacă furnizorul a configurat-o.
- La mascare, un nume real scris ca un pseudonim (de exemplu o stație `STATIE-01`) rămâne la vedere. Citiți fișierul mascat înainte de predare.
- Lista completă: `docs/utilizare/NOTE_DE_LANSARE.md`.
