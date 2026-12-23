# LogAnalyzer 1.0.0 — fișă de produs

Aplicație Windows pentru controlul stațiilor și analiza locală a probelor digitale. Lucrează fără internet.

## Pentru cine
- Cei care fac controale pe stații, inclusiv stații izolate care prelucrează informații clasificate.
- Echipele care sprijină răspunsul la incidente.
- Operatori fără pregătire IT: există un nivel de limbaj „Simplu” și un nivel „Expert”, cu aceleași date.

## Ce probleme rezolvă
- **„Este stația în regulă?”** Verifică setări, conturi, jurnale și suporturi conectate. Fiecare verificare are un rezultat: CONFORM, NECONFORM, DE VERIFICAT sau NEDETERMINAT (unele nu se aplică ediției), cu probe.
- **„Cine a lucrat, când și cu ce suport?”** Autentificări, sesiuni cu drepturi de administrator, dispozitive conectate.
- **„Ce s-a întâmplat?”** Adună probele într-un caz, le analizează și le leagă într-o cronologie.
- **„Ce punem în procesul-verbal?”** Raport PDF, cu amprentă SHA-256 și, opțional, semnătură cu cardul ofițerului de securitate.

Aplicația arată fapte și candidați. Concluzia o trage un om.

## Cele trei module

| | **Insula** | **Arhipelag** | **Continent** |
|---|---|---|---|
| Mediu | stație izolată | rețea închisă, fără internet | stații conectate |
| Program | `LogAnalyzer.Standalone.exe` | `LogAnalyzer.Retea.exe` | `LogAnalyzer.Internet.exe` |
| Controlul stației și raportul pentru proces-verbal | da | da | da |
| Cazuri, probe, custodie, investigație completă | da | da | da |
| Jurnale EVTX, registru, cronologie, detecții, MITRE ATT&CK | da | da | da |
| Monitor de dispozitive, registre (utilizatori, transferuri) | da | da | da |
| Profil de proceduri și politici: verificare | da | da | da |
| Aplicarea unei politici pe stație | nu | da | da |
| Colectarea prin scriptul de audit (pagina „Colectare date”) | nu | da | da |
| Active Directory, investigație domeniu și e-mail | nu | da | da |
| Monitorizare în timp real | nu | da | da |
| Izolarea proceselor suspecte | nu | da | da |
| Informații despre amenințări, export STIX 2.1 / MISP | nu | da | da |
| Explicații cu un model AI local (opțional; modelul nu este inclus) | nu | nu | da |
| Cod de rețea în program | nu există | rețea internă | da |

Colectarea de probe din pagina „Investigație completă (caz)” merge în toate modulele. Paginile de rețea cer modul de rețea; în Continent el vine numai dintr-o politică de stație semnată, emisă de furnizor.

## De ce se pot verifica rezultatele
| Mecanism | Ce face |
|---|---|
| Amprentă SHA-256 la primire | O modificare ulterioară a probei se poate constata; probele brute sunt marcate doar-citire. |
| Lanț de custodie | Intrările se adaugă înlănțuit, fiecare legată de precedenta. |
| Jurnal sigilat | Autentificările și acțiunile intră într-un jurnal înlănțuit și sigilat cu cheie; o rescriere se poate detecta. |
| Lacune declarate | O sursă care nu s-a putut citi apare ca lipsă sau eșec, nu ca „nimic găsit”. |
| „Cum se verifică” | Pași cu unelte Windows obișnuite pentru a reverifica o dovadă. |
| Lucru fără internet | Activarea și analiza nu cer internet. Insula nu conține cod de rețea. |

## Date personale și asistență
- Raportul și cronologia unei investigații se pot exporta cu utilizatorii, stațiile, adresele și seriile înlocuite cu pseudonime. Fișierul mascat se citește înainte de predare: un nume scris într-un text liber poate rămâne la vedere.
- Pachetul pentru asistență se citește pe ecran înainte de salvare. Nu conține nume, numere de serie sau date din cazuri, iar programul nu îl trimite nicăieri.
- Corecțiile și anunțurile de securitate se dau până la data scrisă în Anexa de comandă (contract, clauza 11).

## Ce s-a măsurat
- Un jurnal Windows cu 150.000 de evenimente (64 MB) s-a importat în **7,5 secunde** (într-o versiune anterioară: 49 de secunde).
- Motorul de citire a jurnalelor, scris în Rust, a dat pe 128 de jurnale aceleași 74.250 de înregistrări ca Windows, comparate caracter cu caracter.
- Cine a măsurat și pe ce: noi (furnizorul), pe un Windows Server 2025 cu 4 procesoare. Nu este o verificare independentă și nu este o promisiune pentru alte calculatoare sau alte jurnale: cereți furnizorului o măsurătoare pe stația dumneavoastră.

## Ce nu face
- **Nu este certificat și nu este acreditat.** Nu înlocuiește acreditarea unui sistem.
- Nu blochează dispozitive și nu este antivirus sau EDR.
- Nu are SIEM, funcții de cloud sau actualizare automată și nu primește jurnale prin syslog.
- Nu produce notificări NIS2, fișiere CASE/UCO sau Plaso și nu convertește reguli în KQL sau SPL.
- Rapoartele din sesiune (PDF, CSV, STIX, MISP) sunt de lucru: amprentele sunt cele de la import. Reverificarea o face raportul de caz.
- Nu oprește un administrator al calculatorului să modifice datele sau programul.

Restul limitelor: [notele de lansare](../utilizare/NOTE_DE_LANSARE.md).

## Cerințe de sistem
- Windows pe 64 de biți. Nu trebuie instalat .NET.
- Ținta declarată: Windows 11 (23H2, 24H2, 25H2), Windows 10 LTSC 2019 / 2021, Windows Server 2022 / 2025 cu interfață grafică. Ținta extinsă, fără garanție: Windows Server 2016 / 2019, Windows 10 22H2 și LTSB 2016.
- Aceste versiuni **nu au fost testate toate în laborator**. Server Core, Server 2012 / 2012 R2 și Windows 10 sub 22H2 (în afara ediției LTSC/LTSB numite) nu sunt susținute.
- Drepturi de administrator.
- **Pentru mai mulți utilizatori pe stație:** fiecare are nevoie de un smart card cu certificat emis de o autoritate de certificare, de un cititor și de programul cardului. Fără carduri, aplicația se folosește numai cu contul administratorului principal (cont și parolă).

## Licență de probă și cumpărare
1. Primiți pachetul modulului dorit și instalați-l.
2. În fereastra de activare apăsați „Salvează cererea de licență…” și trimiteți fișierul furnizorului.
3. Furnizorul poate emite o licență de probă (de obicei 30 de zile) sau o licență pe durată mai lungă.

Aplicația nu pornește fără licență.

## Licențiere
- **Pe stație**, legată de Hardware ID (procesor și placă de bază).
- **Pe modul**: o licență pentru alt modul este refuzată.
- **Cu dată de expirare.** După expirare, aplicația pornește doar în citire; monitorul de dispozitive continuă să înregistreze, pentru că protejează stația.
- **Pe capabilități:** licența poate cuprinde toate capabilitățile modulului sau mai puține.
- Activare fără internet, printr-un fișier de cerere.

| Capabilitate | Acoperă | Insula | Arhipelag | Continent |
|---|---|:---:|:---:|:---:|
| `control.station` | controlul stației, monitorul de dispozitive | da | da | da |
| `case.local` | cazuri, colectare, istoricul probelor | da | da | da |
| `report.pv` | rapoarte și exporturi | da | da | da |
| `registers` | registre | da | da | da |
| `collect.lan` | monitorizare în timp real, investigație în domeniu | nu | da | da |
| `auth.ad` | pagina Active Directory | nu | da | da |
| `response.host` | izolarea proceselor | nu | da | da |
| `intel.online`, `update.online` | rezervate, fără funcție în 1.0; nu se emit implicit | nu | nu | da |

## Ce cuprinde pachetul
O arhivă pe modul, cu amprentă `.sha256`: aplicația, împreună cu `LogAnalyzer.Motor.exe` (partea care citește jurnalele Windows la o investigație), `SHA256SUMS`, lista componentelor (SBOM), instalare și dezinstalare, `LICENTA.html`, `THIRD_PARTY_NOTICES.md` cu licențele componentelor în `third-party-licenses/` și ghidurile în `docs/`, ca pagini care se deschid cu dublu clic.
Semnătura digitală a programului există numai dacă furnizorul a configurat-o.
