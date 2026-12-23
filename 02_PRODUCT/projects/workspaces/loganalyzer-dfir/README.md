# LogAnalyzer DFIR 1.0.0

Aplicație desktop WPF (.NET 10) pentru Windows: control de conformitate al stațiilor și analiză locală de probe digitale. Lucrează fără internet, calculează SHA-256, ține lanțul de custodie și declară explicit golurile de probă. Nu este certificată și nu este acreditată.

Un singur cod, **trei module**, fiecare cu executabilul lui. Postura stației este fixată la compilare: nu o alege operatorul, un fișier sau o politică.

| Modul (pe ecran și în rapoarte) | Ediție (numele din pachet) | Executabil | Ce conține |
|---|---|---|---|
| **Insula — Stație izolată** | Standalone | `LogAnalyzer.Standalone.exe` | stație fără rețea; fără cod de rețea și fără AI |
| **Arhipelag — Rețea izolată** | Retea | `LogAnalyzer.Retea.exe` | Insula + conectori interni (Active Directory în citire, monitorizare în timp real) și acțiuni de răspuns; fără AI |
| **Continent — Rețea conectată** | Internet | `LogAnalyzer.Internet.exe` | tot, plus explicații cu un model AI local opțional (numai pe loopback, neinclus) |

Verificările de control se aplică după postură; ce nu se aplică apare ca „Nu se aplică”. Regulile: `docs/dfir/EDITIONS_AND_POSTURE.md`.

## Instalare, licență, utilizare

| Pentru | Document |
|---|---|
| Instalare, activare, copie de siguranță, actualizare, probleme | `docs/utilizare/GHID_DE_INSTALARE_SI_ACTIVARE.md` |
| Primii pași în 10 minute, paginile și limitele lor | `docs/utilizare/GHID_DE_UTILIZARE.md` |
| Ce include versiunea și limitele ei | `docs/utilizare/NOTE_DE_LANSARE.md`, `CHANGELOG.md` |
| Cumpărător | `docs/vanzare/PREZENTARE_PRODUS.md`, `docs/vanzare/LICENTA_UTILIZATOR_FINAL.md` (proiect, de revizuit de jurist) |
| Furnizor: chei, licențe, livrare, poarta de lansare | `docs/vanzare/GHID_FURNIZOR_EMITERE_LICENTE_SI_LIVRARE.md` |
| Accesibilitate: ce s-a verificat și ce nu | `docs/utilizare/DECLARATIE_DE_ACCESIBILITATE.md` |
| Cum raportați o vulnerabilitate | `docs/utilizare/RAPORTAREA_UNEI_VULNERABILITATI.md` |
| Furnizor: procedura pentru vulnerabilități, deciziile de dinaintea primei vânzări, demonstrația | `docs/vanzare/PROCEDURA_VULNERABILITATI.md`, `docs/vanzare/DE_COMPLETAT_DE_FURNIZOR.md`, `docs/vanzare/GHID_DEMONSTRATIE.md` |

În pachet, documentele pentru cumpărător sunt pagini `.html` (`LICENTA.html`, `docs/*.html`), făcute la construire din fișierele de mai sus cu `eng/Convert-PackageDocuments.ps1`. În aplicație, ghidul se deschide din „Despre și licență” → „Ghid de utilizare”.

**Licență de probă:** salvați cererea de licență din fereastra de activare și trimiteți-o furnizorului; el poate emite o licență de 30 de zile. Aplicația nu are o perioadă de probă fără licență.

Licența este semnată ECDSA P-256, legată de Hardware ID, de modul și de capabilități, cu dată de expirare. Licențele noi sunt în formatul `LA2`; formatul vechi `LA1` este acceptat numai de Insula. După expirare aplicația pornește numai în citire (monitorul de dispozitive continuă să înregistreze, pentru că protejează stația; contract, 4.2). Aplicația conține doar cheia publică; fără ea refuză orice licență. Fereastra „Despre și licență” (bara de stare) arată versiunea, modulul, titularul, expirarea, drepturile, Hardware ID-ul și starea semnăturii; de acolo se reînnoiește licența. Cu cel mult 30 de zile înainte de expirare apare un avertisment.

## Modul de rețea (Network / AirGapped)

| Modul | Fără politică semnată | Cu politică semnată validă |
|---|---|---|
| Insula | mereu AirGapped | mereu AirGapped |
| Arhipelag | Network (numai rețeaua internă) | politica îl poate restrânge la AirGapped |
| Continent | AirGapped | modul cerut de politică (`connected` sau `airgapped`) |

În AirGapped funcțiile de rețea sunt blocate (`NetworkPolicy`). Argumentul `--mode=`, fișierul `LogAnalyzer.mode` și starea conexiunii nu aleg modul. Politica este `%ProgramData%\LogAnalyzer\LogAnalyzer.policy`, verificată cu o cheie publică încorporată la construire. Depozitul nu conține o astfel de cheie. Detalii: `docs/dfir/EDITIONS.md`.

## Funcționalități principale

- Controlul stației, raport pentru proces-verbal, monitor de dispozitive, registre, politici (verificare; aplicarea numai în Arhipelag și Continent)
- Caz și probe cu statusuri explicite (SUCCESS / EMPTY / FAILED / NOT_AVAILABLE / PARTIAL / SKIPPED_BY_DESIGN); parsere: EVTX, registru, Prefetch, SRUM, LNK / Jump Lists, browsere, PCAPNG și altele
- Detecție cu reguli Sigma, YARA și IOC (subsetul descris în `docs/dfir/DETECTION.md`), corelare și cronologie (în investigație orele sunt în fusul cazului, cu UTC; unele tabele arată UTC)
- Raport de incident (PDF) din cazul deschis, care reverifică amprentele probelor; arhiva sigilată a cazului
- Rapoarte de lucru din sesiune: PDF și CSV; STIX 2.1 și MISP numai în Arhipelag și Continent. Amprentele din ele sunt cele de la import, nereverificate
- Baza de lucru a aplicației este criptată cu AES-256, în formatul SQLCipher 4; secretele sunt protejate cu Windows DPAPI. Folderele de caz nu sunt criptate de aplicație

## Roluri de stație și interfața simplă (WP18)

Pe lângă mod, fiecare PC are un **rol de stație**, stabilit tot de politica semnată (câmpul `role`):

| Rol | Pentru cine | Ce oferă pe Acasă |
|---|---|---|
| **Stație de control** (implicit) | controalele pe linia protecției informațiilor clasificate, pe stații izolate | Verifică această stație · Verifică un suport · Cine a lucrat și când · Deschide un control anterior · Raportul controlului (PDF) |
| **Stație de sprijin răspuns la incidente** (`csirt`) | centrul de răspuns la incidente de securitate cibernetică | Primește probe de la o stație · Ce s-a întâmplat? · Ce fac acum? · Raport de incident · Cazuri deschise |

- Fără politică validă, rolul este „Stație de control”. Insula este mereu stație de control. Rolul nu se schimbă din aplicație.
- Butoanele și textele sunt scrise pentru oameni fără pregătire IT, **administratori incluși**. Nivelul „Simplu” este implicit pentru orice cont, iar „Expert” este un comutator în antet. Datele sunt aceleași în ambele niveluri.
- „Ce înseamnă?” din antet deschide glosarul. Paginile tehnice rămân toate sub „Avansat”.
- Detalii: `docs/dfir/STATION_ROLES.md`.

## Izolarea proceselor suspecte

Fila **„Izolare procese suspecte”** (sau `--tab=13`) există în modulele Arhipelag și Continent, funcționează în ambele moduri, fără să deschidă nicio conexiune:

1. **Caută procese suspecte.** Încredere mare înseamnă un program nesemnat, care rulează dintr-o locație în care orice utilizator poate scrie (AppData, Temp, ProgramData, Downloads) și are conexiuni în Internet. Este tiparul din cazul VendorAgent.
2. **Izolează și scanează.**
   - O regulă Windows Firewall (ieșire și intrare) blochează **doar programul**; restul PC-ului rămâne conectat.
   - Opțional, procesul se suspendă.
   - Urmează scanarea, fără să se modifice nimic: SHA-256, semnătura (inclusiv cea din cataloagele Windows), PE și importuri, IOC-uri din conținut, procesul părinte și linia de comandă, conexiunile active, autostart, Prefetch și Defender (cu remedierea dezactivată, ca proba să rămână intactă).
3. **Unde a încercat să meargă.** După activarea auditului „Filtering Platform Connection”, butonul „Reîmprospătează încercările blocate” citește evenimentele Security 5157 ale programului.
4. **Incidentul** se salvează în cazul live (`%LOCALAPPDATA%\LogAnalyzer\Cases\LIVE-<stație>\Incidents\INC-nnnn`), cu copia programului ca probă (SHA-256 și custodie), jurnalul acțiunilor și constatările. **Export PDF** produce raportul complet.
5. **Ridică izolarea** anulează regulile și suspendarea.

Câteva reguli de funcționare:
- **Izolarea automată** (comutatorul din antet) acționează la fiecare minut, doar pe procesele cu încredere mare care nu sunt aprobate. Nu suspendă procese.
- **„E de încredere”** aprobă un program după SHA-256. Dacă fișierul se schimbă, aprobarea trebuie confirmată din nou.
- Pentru firewall, Prefetch și autostart complet, aplicația trebuie rulată ca administrator.

## Controlul stației (utilizatori și administratori)

Fila **„Control stație”** (`LogAnalyzer.Internet.exe --tab=14`) pregătește verificările de conformitate. Funcționează pe stații izolate (AirGapped) și pe stații conectate. Aplicația doar citește din stație; nu modifică nimic.

- **Ce verifică:**
  - conturi și administratori, Guest, politica de parole și de blocare;
  - UAC, autologon, RDP, firewall, Defender (inclusiv excluderile), BitLocker, SMBv1, WDigest, blocarea USB;
  - politica de audit și dimensiunea jurnalelor;
  - jurnale șterse, politica de audit sau ora schimbate;
  - modificări în grupul Administrators și în conturi;
  - autentificări locale și RDP, serii de parole greșite, sesiuni privilegiate;
  - dispozitive USB (USBSTOR și Partition/Diagnostic 1006, fără discurile interne);
  - **conectările la rețele ale unei stații care ar trebui să fie izolată** (NetworkList, WLAN, NetworkProfile);
  - software instalat, servicii (separat de drivere), task-uri.
- **Rezultatul fiecărei verificări:**
  - **CONFORM** sau **NECONFORM**;
  - **DE VERIFICAT**: faptele sunt prezentate, dar numai organizația poate spune dacă au fost autorizate;
  - **NEDETERMINAT**: sursa nu a putut fi citită. Nu înseamnă că activitatea nu a avut loc.
- **Raportul** conține verificările, cu probele fiecăreia (jurnal, RecordID, ora), activitatea pe utilizator, cronologia acțiunilor (cine, ce, când) și golurile de probă. Se salvează în cazul stației (`Control/CONTROL_<dată>/`), ca JSON și PDF înregistrate cu SHA-256.
- Pentru jurnalul Security și politica de audit, aplicația trebuie rulată ca administrator.
## Investigație în domeniu și e-mail

Fila **„Investigație domeniu și e-mail”** (`LogAnalyzer.Internet.exe --tab=15`, în modulele Arhipelag și Continent) are trei părți:

- **Domeniu.** Inventar LDAP doar în citire, făcut cu contul Windows curent. Verificările sunt implementate de noi, după modelul PingCastle:
  - conturi cu SPN (Kerberoasting) și conturi fără pre-autentificare (AS-REP roasting);
  - PASSWD_NOTREQD, criptare reversibilă, DES;
  - membrii recursivi ai grupurilor privilegiate (dezactivați, neutilizați, cu parolă care nu expiră);
  - conturi și calculatoare neutilizate, vechimea parolei krbtgt, delegare neconstrânsă, adminCount orfan;
  - sisteme de operare fără suport, politica de parole și de blocare.
- **Utilizator.** Profilul din AD, grupurile privilegiate și traseul autentificărilor din jurnalele Security ale controlerelor de domeniu (4624/4625/4740/4768/4769/4771/4776 și modificările de cont), plus sursele de autentificare.
- **E-mail.** Aplicația generează scriptul oficial Microsoft: Exchange Online (`Get-MessageTraceV2`, `Get-InboxRule`, redirecționări) sau Exchange local (`Get-MessageTrackingLog`). Administratorul de e-mail îl rulează și se autentifică el însuși, deci aplicația nu primește parole. Exportul se importă și se analizează pentru:
  - rafale de mesaje trimise (cont compromis folosit pentru spam);
  - adresele IP de pe care s-a trimis;
  - reguli de inbox care redirecționează, șterg sau ascund mesaje;
  - redirecționarea automată a cutiei poștale;
  - mesaje trimise în afara organizației.

Toate interogările de rețea trec prin `NetworkPolicy`. În modul AirGapped sunt blocate. În Arhipelag modul rețea este pornit de la instalare, iar în Continent vine doar din politica semnată a stației (argumentul `--mode=` este ignorat). Rezultatele se salvează în cazul stației (`Investigations/`), ca probe, și se pot exporta ca PDF.
## Investigația completă (caz)

Fila **„Investigație completă (caz)”** (`LogAnalyzer.Internet.exe --tab=16`) reface cap-coadă o investigație ca cea de pe o stație de laborator:

1. **Colectare de pe stație.**
   - Jurnalele de evenimente sunt exportate brut (lista canalelor: `Acquisition/Collectors.cs`).
   - Prefetch, listele de programe din Windows 11 (PCA) și istoricul browserelor se copiază (istoricul, de la profilul „Standard”).
   - SRUM se copiază prin VSS, pentru că fișierul e blocat de sistem.
   - Se fotografiază starea live: procese cu părinte, linie de comandă și semnătură; conexiuni; servicii; task-uri; autostart.
   - Pe lângă colectare sau în locul ei, se pot **importa** probe dintr-un folder (EVTX, `.pf`, `SRUDB.dat`, `.pcapng` și celelalte fișiere pe care le primește asistentul), de exemplu de pe o stație izolată. Formularul numește ce lasă afară și ce nu va fi citit.
   - În Arhipelag și Continent, „Colectare de pe altă stație (cu un suport)” scrie un script care se rulează pe altă stație, local și fără rețea; pachetul lui se verifică (cerere, stație, SHA-256) înainte de import.
2. **Parsare** cu parserele reale (EVTX, Prefetch MAM, SRUM ESE, PCA, PCAPNG și altele) într-o singură cronologie: `Analysis/timeline.csv`.
3. **Corelare.** Fiecare constatare are clasificarea DIRECT / CORRELATED / CANDIDATE și probele pe care se sprijină (dovadă și locator):
   - detecții Defender și dezactivarea lui;
   - jurnale șterse și goluri de RecordID;
   - servicii și task-uri din locații scriabile;
   - scripturi rulate prin unelte Windows abuzate frecvent;
   - trafic de rețea al acestor unelte (SRUM, confirmat de Prefetch);
   - încercări repetate de ghicire a parolei, RDP de pe IP-uri publice, PowerShell suspect.
4. **Lanțul incidentului (INCIDENT-CHAIN).** Constatările grave apropiate în timp sunt legate într-o poveste ordonată.
5. **Raport PDF**, cu lanțurile la început, apoi constatările cu probe, starea colectării și golurile de probă.

Regresia pe un caz de laborator real (`InvestigationTests`) rulează numai unde există corpusul local; CI o sare.

## Cerințe

- Rulare: Windows x64, drepturi de administrator. Pachetul este self-contained (include runtime-ul .NET 10); nu cere .NET instalat. Versiuni: `docs/dfir/SUPPORTED_WINDOWS.md` (declarate; nu au fost verificate pe rând în laborator).
- Dezvoltare: Windows, .NET SDK din `global.json`; pentru motorul de citire a jurnalelor, Rust în versiunea din `LogAnalyzer.Motor/rust-toolchain.toml`.

## Build și testare

```powershell
dotnet build LogAnalyzer.slnx -c Release
dotnet test LogAnalyzer.slnx -c Release
```

Testele pe corpusul real (`[CorpusFact]`) rulează doar dacă `LADFIR_CORPUS` indică un corpus local. Corpusul nu se pune în repository.

## Publicare

```powershell
dotnet publish LogAnalyzer.App.Classified/LogAnalyzer.App.Classified.csproj -c Release -p:PublishProfile=win-x64-singlefile   # Insula (Standalone)
dotnet publish LogAnalyzer.App.Network/LogAnalyzer.App.Network.csproj -c Release -p:PublishProfile=win-x64-singlefile        # Arhipelag (Retea)
dotnet publish LogAnalyzer.App/LogAnalyzer.App.csproj -c Release -p:PublishProfile=win-x64-singlefile                        # Continent (Internet)
```

Comenzile de mai sus fac o aplicație **fără motorul de citire**: ea spune aceasta și citește jurnalele cu cititorul Windows. Pentru un pachet cu motor, construiți-l întâi (`LogAnalyzer.Motor/README.md`) și adăugați `-p:LaMotorPath=<calea executabilului>`.

Rezultatul: `publish\LogAnalyzer.<Standalone|Retea|Internet>\win-x64\`. CI-ul (`.github/workflows/loganalyzer-dfir-build.yml`, la rădăcina vault-ului) face pachetele.

Un pachet publicat fără cheia publică de licență nu acceptă nicio licență (ghidul furnizorului, secțiunea 1).

## Structura

| Cale | Rol |
|---|---|
| `LogAnalyzer.App/`, `LogAnalyzer.App.Classified/`, `LogAnalyzer.App.Network/` | cele trei aplicații WPF |
| `LogAnalyzer.Core/`, `LogAnalyzer.Infrastructure/` | modele, licențiere, parsere, motoare |
| `LogAnalyzer.Dfir.Core/`, `LogAnalyzer.Dfir.Windows/` | platforma DFIR: caz, probe, custodie, audit, colectoare |
| `LogAnalyzer.Motor/` | motorul de citire a jurnalelor Windows, scris în Rust, proces separat |
| `LogAnalyzer.Verification/` | verificarea constatărilor (coroborare, contradicții) |
| `LogAnalyzer.Dfir.ChainWorker/` | program ajutător pentru teste |
| `LogAnalyzer.Connectors/`, `LogAnalyzer.Response/`, `LogAnalyzer.Ai/` | rețea internă, răspuns, AI local |
| `*.Tests/` | teste (xUnit) |
| `LogAnalyzer.LicenseManager/`, `LogAnalyzer.KeyGen/` | emiterea licențelor (nu se livrează clienților) |
| `docs/`, `Documentation/`, `release-gate/`, `eng/` | documente, liste de lansare, poarta de lansare, SBOM |

## Ce nu face 1.0

- Nu trimite nimic către un SIEM și nu primește jurnale prin syslog.
- Nu are funcții de cloud, nu se actualizează singură și nu are retragere de la distanță a licenței.
- Nu produce notificări NIS2, fișiere CASE/UCO sau Plaso și nu convertește reguli în KQL sau SPL.
- Nu blochează dispozitive.
- Licențierea offline nu oprește un proprietar al calculatorului care modifică programul.

## Stare

- Versiunea 1.0.0.
- Defectele cunoscute și încă deschise: `SECURITY_AUDIT.md` și `release-gate/findings-register.json`.
- Validarea pe corpus real și comparația de laborator nu rulează în CI (cer rulare sau derogare semnată de proprietar).
- Semnarea Authenticode și licența QuestPDF sunt decizii ale proprietarului. Tot el păstrează cheia privată a licențelor; cea publică este în cod.
- Nu este certificată și nu este acreditată (ORNISS, ISO/IEC 27037, Common Criteria).
- Vulnerabilități: `SECURITY.md`. Înainte de distribuție: `Documentation/RELEASE-CHECKLIST.md`.
