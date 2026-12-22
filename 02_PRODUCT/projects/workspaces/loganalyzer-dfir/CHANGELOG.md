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

### Reparat
- Rapoartele sesiunii nu mai afirmă integritate, caracter oficial sau liste complete când nu le au.
- Orele evenimentelor sunt UTC și marcate ca atare.
- Orele lucrate se calculează numai din perechi reale de evenimente.
- Matricea MITRE pornește din detecțiile reale, iar acoperirea din regulile încărcate.
- Testarea regulilor folosește motorul real.
- O licență validă care nu poate fi salvată este raportată separat, iar cea veche nu se pierde.
- Exporturile CSV sunt complete și neutralizează formulele; STIX și MISP conțin indicatorii întregii sesiuni.
- Au fost eliminate din aplicație comenzi fără legătură, care inventau date.

### Securitate
- `LA1` (fără modul) este acceptată numai de Insula; instrumentele emit numai `LA2`.
- Operațiile de import, export, raport, conturi și politici cer licența; după expirare aplicația este în citire.
- Folderele de seturi de amprente și de informații despre amenințări pregătite de un utilizator standard sunt refuzate.
- Fișierele YAML neîncrezute sunt citite cu plafoane; regulile refuzate rămân listate.
- `--self-test-out` nu mai suprascrie alt fișier decât un raport self-test.
- Cheia pachetelor de date se scrie criptată.
- Fișierele și folderele se deschid numai prin `explorer.exe` din folderul Windows.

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
- Lista completă: `docs/utilizare/NOTE_DE_LANSARE.md`.
