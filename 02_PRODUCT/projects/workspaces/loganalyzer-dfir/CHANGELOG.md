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
- `LogAnalyzer.Motor.exe`: cititor de jurnale Windows pentru investigație, într-un proces separat, izolat unde stația permite.
- Listele PCA din Windows 11 (programe pornite din interfață) și ultima folosire a camerei și a microfonului.
- Meniu pe clic dreapta în tabele, „Oprește importul”, pagina „Setări” cu pachetul pentru asistență și scurtăturile de la tastatură.
- Nivelurile „Simplu” și „Expert”.
- Măsurat de furnizor pe un Windows Server 2025 cu 4 procesoare: importul unui jurnal de 150.000 de evenimente (64 MB) a scăzut de la 49 de secunde la 7,5; motorul de citire a dat pe 128 de jurnale aceleași 74.250 de înregistrări ca Windows, caracter cu caracter; fereastra nu mai îngheață la căutare (înainte: 3,8 secunde); un jurnal Security cu 15.579 de înregistrări este citit de motor în 0,04 secunde, față de 0,79 cu cititorul Windows.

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
- Parolele recunoscute în comenzi se ascund în constatări și rapoarte; una scrisă altfel poate rămâne vizibilă.
- Un istoric de navigare pregătit anume nu mai poate șterge un fișier de pe calculatorul analistului și nu mai poate opri analiza.
- Lista conturilor modificată în afara aplicației nu dă nimănui drepturi și este spusă; la fel, un registru de transferuri scris din afară.
- Două calculatoare diferite nu mai sunt numărate ca două surse independente.
- Monitorul de dispozitive spune când nu mai poate citi lista și sigilează intervalul neurmărit.
- Politica firewall-ului privat se citește din cheile corecte.
- O versiune mai veche pornită pe același cont nu mai pierde rândurile din baza de lucru.
- La „Control nou”, ce ați scris și nu este într-un raport salvat nu se mai pierde fără întrebare.
- Au fost eliminate parsere și servicii pe care nu le apela nimic, inclusiv trimiterea către SIEM.
- Un jurnal Windows curat nu mai este spus corupt, unul fără sume de control este citit, iar o înregistrare pierdută este spusă.
- Un nume real scris ca un pseudonim nu mai rămâne la vedere în ieșirile mascate.
- Un jurnal de monitor necitit nu mai ascunde dispozitive sau abateri dovedite în jurnalul de audit.
- Un raport de control salvat dar neînregistrat în caz nu mai este spus nesalvat.
- Un text de comandă ostil nu mai oprește analiza unui caz la citirea comenzilor.
- O politică de stocare optică necitită nu mai este prezentată ca „fără blocare”.

### Securitate
- `LA1` (fără modul) este acceptată numai de Insula; instrumentele emit numai `LA2`.
- Operațiile de import, export, raport, conturi și politici cer licența; după expirare aplicația este în citire.
- Folderele de seturi de amprente și de informații despre amenințări pregătite de un utilizator standard sunt refuzate.
- Fișierele YAML neîncrezute sunt citite cu plafoane; regulile refuzate rămân listate.
- `--self-test-out` nu mai suprascrie alt fișier decât un raport self-test.
- Cheia pachetelor de date se scrie criptată.
- Motorul de citire a jurnalelor pornește într-un AppContainer fără drepturi, unde stația permite; altfel cu drepturi reduse.
- Fișierele și folderele se deschid numai prin `explorer.exe` din folderul Windows.
- Sesiunea blocată ascunde toate ferestrele aplicației, nu numai fereastra principală.
- Inactivitatea se măsoară după tastatură și mouse; o pagină care se reîmprospătează singură nu mai ține sesiunea deschisă.
- A fost scoasă din cod o a doua schemă de licențe, mai veche și mai slabă, rămasă nefolosită.

### De știut la actualizarea de la o versiune anterioară
- O stație cu serie generică a plăcii de bază primește un Hardware ID nou (include identificatorul SMBIOS): licența trebuie reemisă.
- Licențele `LA1` de pe Arhipelag și Continent trebuie înlocuite cu `LA2`.
- Cheile din schema veche nu sunt acceptate.

### Constatări deschise, în reparare (valul 15)
Lista completă, cu severități: `SECURITY_AUDIT.md`. Niciuna nu este critică.
- Mari: importul CSV (tabel de conturi citit ca administratori, oră fără fus orar, celule neobișnuite), căutarea cu diacritice, comenzi de oprire a protecției scrise codificat sau lipite.
- Medii și mici: vedeți documentul de securitate.

### Limite cunoscute
- Produsul nu este certificat și nu este acreditat.
- Matricea de versiuni Windows nu este testată integral; validarea pe corpus real nu este făcută de CI.
- Rapoartele sesiunii nu reverifică amprentele; reverificarea o face raportul de caz.
- Nu există SIEM, recepție syslog în interfață, actualizare automată, retragere de la distanță a licenței, notificări NIS2, CASE/UCO, Plaso sau conversie KQL/SPL.
- `intel.online` și `update.online` sunt rezervate, fără funcție.
- Semnătura Authenticode există numai dacă furnizorul a configurat-o.
- Mascarea nu recunoaște orice nume scris într-un text liber. Citiți fișierul mascat înainte de predare.
- Lista completă: `docs/utilizare/NOTE_DE_LANSARE.md`.
