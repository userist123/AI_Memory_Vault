# LogAnalyzer — Detecție (P5)

Starea la 2026-10-05. Cod: `LogAnalyzer.Dfir.Core/Detection/` (`IocMatcher`, `YaraLite`, `SigmaLite`, `DetectionEngine`).

## Rezultatul unei detecții (`DetectionResult`, spec §10)

| Câmp | Semnificație |
|---|---|
| `RuleId`, `RuleVersion`, `RuleSha256` | regula exactă care s-a potrivit: identitate, versiune, hash-ul textului |
| `Kind` | `IOC`, `HASH`, `YARA`, `SIGMA` |
| `EvidenceId`, `Locator`, `EvidenceSha256` | proba și locul din ea; hash-ul sursei de la achiziție |
| `Match` | ce s-a potrivit (câmp, valoare, offset) |
| `Classification`, `Confidence`, `Explanation` | prezența criteriului (DIRECT); încrederea din regulă sau listă |

O potrivire arată că proba îndeplinește criteriile regulii. Nu dovedește singură intenția sau rezultatul unei activități. Aplicația nu declară „malware” doar dintr-un șir sau un nume de proces.

## Surse de reguli

`DetectionEngine.Load` citește:
- regulile livrate cu aplicația (`Rules/` lângă executabil);
- folderul `Rules/` al cazului: `ioc/*.csv`, `yara/*.yar`, `sigma/*.yml`.

Un fișier de reguli care nu se încarcă devine gol de probă (`Regulă …`) cu eroarea exactă. Nu oprește analiza și nu e sărit în tăcere. Fiecare caz scrie:
- `Analysis/rules.json` — regulile încărcate, cu hash;
- `Analysis/detections.json` — potrivirile;
- `Analysis/rules_not_checked.json` — regulile care nu au avut ce verifica și ce le lipsea.

La redeschiderea cazului cele trei fișiere sunt citite înapoi. Dacă lipsesc sau nu pot fi citite, pagina și raportul spun acest lucru; nu scriu „nicio potrivire”.

**Reguli fără ce verifica.** O regulă Sigma al cărei jurnal (sau ale cărei ID-uri de eveniment) lipsește din caz și o regulă YARA fără niciun fișier de scanat nu înseamnă „nicio potrivire”. Ele sunt numărate separat, apar ca gol de probă și în secțiunea de detecții a raportului, cu jurnalul lipsă. Raportul tipărește cel mult 25 de reguli cu potriviri, câte 3 potriviri la fiecare, și spune câte au rămas în `detections.json`.

## IOC (`IocMatcher`)

- **Format:** CSV, fie formatul inventarului din investigație (`Type, Value, Context, Classification, Confidence, Source`), fie `type, value, description`.
- **Tipuri:**
  - `sha256` (comparat și cu hash-ul fișierelor achiziționate), `sha1`, `md5`;
  - `ip`;
  - `domain` (inclusiv subdomenii);
  - `path` (`…\` = prefix de folder; `*` și `?`; cale normalizată);
  - `filename`, `task`, `registry`, `ja3`.
- **Alte nume acceptate:** `ipv4`, `ipv6`, `ip-address`, `ip-src`, `ip-dst`, `ipv4-addr`, `ipv6-addr`; `hostname`, `host`, `fqdn`, `domain-name`; `sha-256`, `sha-1`, `hash` (după lungime); `filepath`, `file-path`, `file-name`, `scheduled-task`, `regkey`, `registry-key`.
- **Refuzate, cu numărul lor:** orice alt tip (de exemplu `url`), o adresă IP sau un nume de gazdă nevalid (de exemplu un interval `10.0.0.0/8`). Dacă nu rămâne niciun indicator folosibil, lista este refuzată.
- Sunt comparate și câmpurile Sysmon `DestinationIp`, `QueryName` și `Hashes` (MD5, SHA1, SHA256). Un nume de gazdă se potrivește numai pe etichete întregi, o adresă numai întreagă.

## YARA-lite (`YaraLite`) — subset implementat aici, nu libyara

- **Șiruri:**
  - text cu `ascii`, `wide`, `nocase`, `fullword`; secvențele `\"`, `\\`, `\t`, `\n`, `\r`, `\xNN` (un octet). `wide` pune un octet zero după fiecare octet, ca în YARA; cu litere din afara ASCII este refuzat;
  - hex cu `??` și salturi `[n-m]`, fără modificatori;
  - `/regex/`, cu indicatorii `i` și `s` și cuvintele `ascii`, `nocase` (regex .NET peste octeți citiți ca Latin-1; `.` nu trece de sfârșit de rând fără `s`). Literele din afara ASCII se scriu `\xNN`;
  - șiruri anonime `$`, numărate fiecare separat.
- **Diferențe față de libyara:** `#a` numără potrivirile care nu se suprapun; `\w`, `\b` și `nocase` într-un regex țin cont și de literele Latin-1.
- **Condiții:** `$a`, `#a op N`, `any|all|N of them`, `any|all|N of ($p*)`, `filesize op N[KB|MB]`, `and`, `or`, `not`, paranteze.
- **Orice altceva e eroare de parsare, cu numele lui:** `xor`, `base64`, `private`, `at`, `in`, module, `for … of`, `import`, reguli `global` sau `private`, text între reguli, două șiruri sau două reguli cu același nume.
- **Ce se scanează:** doar probele de tip `file` (fișiere importate fără parser dedicat), după un preflight care confirmă că nu s-au schimbat. Limita este de 256 MB per fișier; peste ea, fișierul devine gol de probă.

## Sigma-lite (`SigmaLite`) — subset implementat aici, nu pySigma

- **logsource:** `product: windows` și `service` ∈ security, system, application, powershell, windefend, taskscheduler, sysmon, firewall. `category` nu este acceptat.
- **Selecții:** hartă (AND între câmpuri, OR între valorile unei liste) sau listă de hărți (OR).
- **Modificatori:** `contains`, `startswith`, `endswith`, `all`, `re`.
- **`Data`:** când evenimentul nu are un câmp cu acest nume, condiția pe `Data` se aplică fiecărei valori fără nume din EventData (`Data0`, `Data1`, …).
- **Mai multe documente într-un fișier:** un document refuzat este numit (titlu sau poziție), celelalte se aplică. Colecțiile cu `action:` sunt refuzate în întregime.
- **Metacaractere (specificația Sigma):** `*` = orice șir, și gol; `?` = exact un caracter (o unitate UTF-16); `\*` și `\?` = caracterele ca atare; `\\` = o singură bară inversă; o bară inversă înaintea oricărui alt caracter rămâne bară inversă. Atenție: o cale UNC se scrie `\\\\server`. Valabile și cu `contains`, `startswith`, `endswith`; nu cu `re`. O valoare cu metacaractere are cel mult 2048 de caractere.
- **`null`:** `câmp: null` (sau valoare goală, fără ghilimele) = câmpul lipsește sau este gol. `'null'` este text. `câmp: ''` = câmpul există și este gol. Orice altă comparație, inclusiv `re` și `*`, cere ca câmpul să existe. `null` nu se combină cu modificatori.
- **Text sau listă:** `tags` și `falsepositives` pot lipsi, pot fi goale, un text sau o listă.
- **Refuzate:** căutarea după cuvinte-cheie, `status: unsupported`, `logsource.category`, `timeframe`, orice alt modificator.
- **Starea regulii (`status`):** numai `stable` și `test` pot da încredere ridicată. Orice altă stare (`experimental`, `deprecated`, lipsă) se aplică, dar dă cel mult încredere medie; propoziția care spune de ce intră în explicația potrivirii și în textul rezultatelor fals pozitive al regulii, pe care raportul îl tipărește. La fel pentru corelări (starea lor și a regulilor referite) și pentru YARA (`status` din `meta`). `unsupported` rămâne refuzat la încărcare.
- **Condiții:** nume, `and`, `or`, `not`, paranteze, `1|all of nume*`, `1|all of them` (fără selecțiile al căror nume începe cu `_`). Ordinea: `not`, apoi `and`, apoi `or`.
- **Câmpuri:** numele din EventData. `EventID`, `Provider_Name`, `Channel`, `Computer`, `Level` și `EventRecordID` vin din antetul evenimentului. `Keywords`, `Opcode`, `Task`, `ThreadID`, `Qualifiers`, `ActivityID`, `RelatedActivityID` nu sunt păstrate: regula se încarcă, iar rezultatul are o notă. Pentru celelalte câmpuri nu se poate ști dinainte (fiecare furnizor are numele lui); laboratorul de reguli numește câmpurile pe care niciun eveniment testat nu le are. Comparațiile de șiruri ignoră majusculele, ca în Sigma.

## Regulile livrate și validarea lor

Lista completă, pentru client: `docs/utilizare/ANEXA_REGULI_DE_DETECTIE.md` (generată din fișiere; `RuleAnnexTests` o compară). Pachetul: 95 de documente Sigma în 47 de fișiere (un fișier pe subiect, un document pe sursă, cu GUID fix) și 5 reguli YARA.

### Validare pe date reale (numai cele trei reguli vechi, măsurată înainte de 2026-12-22)

| Regulă | Validare pe date reale |
|---|---|
| YARA `MSBuild_PropertyFunction_EntityObfuscation` (T1127.001) | se declanșează pe `NetworkMonitor.targets` din incident și pe niciunul dintre fișierele vecine; 0 potriviri pe cele 496 de `.targets`/`.props` din SDK-ul .NET (90 folosesc legitim funcții de proprietate) |
| Sigma Defender 1116/1117 | aceleași 418 înregistrări ca `wevtutil qe` cu XPath, pe jurnalul real |
| Sigma 7045 din AppData/Temp/Public | aceleași înregistrări ca `wevtutil` + ImagePath; în corpus e driverul GPU-Z extras în Temp: semantica regulii e respectată, contextul e benign |
| IOC (inventarul investigației) | toate cele 9 probe cu SHA-256 în inventar au hash identic la import; folderul loader-ului apare în Prefetch-ul MSIEXEC |

La 2026-12-22 acestor trei li s-au adăugat doar texte (`falsepositives`, la MSBuild și titlul în română); condițiile nu s-au schimbat. Versiunea și SHA-256 ale fișierelor sunt altele.

### Regulile adăugate la 2026-12-22 (`status: experimental`)

- **Ce s-a verificat** (`ShippedRulesTests.cs`, clasa `ShippedRulePackTests`): fiecare document Sigma se potrivește cu cel puțin un eveniment sintetic scris ca de parsere și nu se potrivește cu cel puțin două din jurnalul lui; fiecare regulă YARA nouă are un eșantion care se potrivește și cel puțin două care nu; liniile de comandă obișnuite din lista `Ordinary` (Windows Update, instalatoare, Office, browsere, tipărire, backup, administrare, comenzile aplicației însăși) nu dau niciun rezultat de nivel ridicat, iar fiecare alt rezultat este declarat cu motivul; scripturile de colectare ale aplicației nu se potrivesc.
- **Ce nu s-a verificat:** nicio regulă nouă nu a fost rulată pe un jurnal sau pe un fișier dintr-un incident real ori pe o stație reală. Rata alarmelor false în exploatare nu este cunoscută.
- **Performanță:** 200.000 de evenimente sintetice, tot pachetul: 3-4 s (Debug, container Linux cu 4 nuclee).
- **Ce scapă:** în Security 4688 un program redenumit nu mai este recunoscut după nume (Sysmon 1 îl recunoaște după `OriginalFileName`, unde regula cere un program); fără auditul liniei de comandă regulile pe text nu văd nimic; comenzile obfuscate (caret, variabile, abrevieri de opțiuni neprevăzute) scapă; procdump cerut după PID, fără cuvântul lsass, nu se vede; YARA nu vede scripturi UTF-16.
- **Lăsate în seama regulilor din investigația completă** (nu sunt dublate): dezactivarea AMSI în PowerShell 4104 (`PS-SUSPICIOUS`), seria de comenzi de descoperire (`DISCOVERY-BURST`, deci pachetul nu are nicio regulă de corelare), ștergerea copiilor de umbră, `wbadmin delete catalog|systemstatebackup` și `bcdedit` (`VSS-SNAPSHOT-DELETED`, T1490), serviciile PsExec și uneltele de control de la distanță din lista proprie.
- **Tehnici:** fiecare regulă are un număr ATT&CK. T1016.002 (cheia Wi-Fi) nu are încă descriere în catalogul aplicației (`ItemMeaning`).
- **Antivirusul stației:** fișierele de reguli nu conțin linii de comandă întregi (un test compară cu comenzile din teste), iar cuvintele căutate de YARA sunt scrise ca secvențe hexazecimale. Comportamentul unui antivirus real nu a fost verificat.

## Limite de timp și de rezultate

| Limită | Implicit |
|---|---|
| Timpul unei reguli (pe toate evenimentele sau fișierele) | 5 min |
| Timpul întregii rulări | 30 min |
| Potriviri păstrate pentru o regulă Sigma | 50.000 |
| Potriviri Sigma și IOC păstrate în total | 200.000 |
| Potriviri date corelărilor | 1.000.000 |
| Fișiere de reguli pe tip și folder | 5.000 |

O limită atinsă apare ca lacună, cu cât s-a evaluat („evaluată pe 12.000 din 80.000 de evenimente”) sau păstrat. Fără o limită atinsă, două rulări pe aceleași date dau aceleași rezultate. Anularea analizei oprește și regulile.

Măsurat pe o cronologie sintetică (1.000.000 de evenimente, 200 de reguli, Release, container Linux cu 4 nuclee ocupate și de alte procese): 24–39 s, față de 113 s înainte de compilarea condiției. O rulare obișnuită rămâne mult sub limite.

## Reguli refuzate și plafoane

- Două reguli diferite cu același identificator sunt semnalate, cu numele ambelor fișiere.

- Un fișier YAML cu formă greșită sau peste plafoane este refuzat cu motivul. Regula refuzată rămâne listată în rezultat și în `Analysis/findings.json`.
- Plafoane pentru condiții (4096 de caractere, adâncime 32) și pentru expresii regulate (2048 de caractere). Lista IOC: cel mult 32 MB.
- Pagina „Amenințări și detecții” testează regulile cu același motor ca laboratorul de reguli, pe cazul deschis sau, fără caz, pe jurnalele importate.
- Acoperirea MITRE ATT&CK se calculează din regulile încărcate și din regulile investigației complete (`InvestigationTechniques.cs`; un test o compară cu sursele). O tehnică fără alerte nu dovedește că nu a fost folosită.
- Aplicația nu convertește reguli în KQL sau SPL.

## Limite

- Regulile Sigma și YARA publice (SigmaHQ, colecții YARA) nu sunt incluse și nu sunt descărcate automat. Se pot pune în folderul `Rules/` al cazului; cele care depășesc subsetul sunt raportate ca neîncărcate.
- `timeframe` și `count` în condiție nu sunt acceptate; corelarea se scrie ca document `correlation:` (vezi `RULE_LAB.md`). Același eveniment prezent în două copii ale unui jurnal (același canal, stație, RecordID, ID și oră) se numără o dată.
