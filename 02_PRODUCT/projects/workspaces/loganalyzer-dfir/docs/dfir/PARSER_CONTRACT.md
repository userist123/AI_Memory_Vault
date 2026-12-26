# LogAnalyzer — Contractul parserelor

Starea la 2026-10-05 (P2). Cod: `LogAnalyzer.Dfir.Core/Parsing/IEvidenceParser.cs`, `ParserRegistry.cs`, `LogAnalyzer.Dfir.Windows/Parsers/WindowsParsers.cs`.

## Interfața

```csharp
public interface IEvidenceParser
{
    ParserDescriptor Descriptor { get; }
    PreflightResult Preflight(EvidenceItem item, string fullPath);
    ParseResult Parse(EvidenceItem item, string fullPath, IEventSink sink, CancellationToken ct);
}
```

`EvidenceParserBase` impune semantica erorilor (spec §5):
- excepție → `FAILED`, sau `PARTIAL` dacă s-au extras deja înregistrări;
- anulare → `PARTIAL`;
- zero înregistrări fără eroare → `EMPTY`;
- fișier lipsă → `NOT_AVAILABLE`.

`Preflight` = `EvidencePreflight.Check` cu formatele din descriptor (vezi `EVIDENCE_MODEL.md`).

## Descriptorul

| Câmp | Semnificație |
|---|---|
| `ParserId`, `Version` | identitatea, scrisă în fiecare eveniment, `ParseResult` și custodie |
| `Artifact` | ce citește, în cuvinte |
| `SourceTypes`, `FileNames` | ce probe îi revin după tipul declarat (`EventLog:*` = prefix) sau după nume |
| `Fingerprints` | formatele de conținut pe care le poate citi (`evtx`, `prefetch`, `prefetch_mam`, `ese`, `regf`, `pcapng`, `task_xml`, `sqlite`, `lnk`, `cfb`) |
| `SupportedOs`, `FormatVersions` | unde rulează și ce versiuni de format înțelege |
| `Limitations` | ce **nu** face; apare în `Analysis/parsers.json` al fiecărui caz |
| `Status` | `VALIDATED` (regresie pe corpus real) / `TESTED` (doar date sintetice, valori exacte) / `EXPERIMENTAL` (fără teste) |
| `Validation` | testele care susțin statusul |

Statusul vine din testele existente, nu din ce pretinde parserul.

## Selecția (`ParserRegistry.Select`)

1. **Candidații:** parserele al căror descriptor acceptă tipul sau numele probei.
2. **Fără candidat:** proba apare în `parsing.json` ca `SKIPPED_BY_DESIGN`, cu motivul („niciun parser înregistrat pentru tipul …”). Excepție: fotografiile live, care sunt citite de `LiveStateAnalyzer`. Nicio probă nu este ignorată în tăcere.
3. **Preflight** cu reuniunea formatelor candidaților. Dacă eșuează (lipsă, blocată, modificată, alt format), parsarea este refuzată: `FAILED` + gol + audit.
4. **Alegerea:** rulează **toți** parserii al căror descriptor conține formatul recunoscut din conținut. O sursă poate alimenta mai mulți parseri: un hive SYSTEM dă și artefacte de execuție (`SystemHiveExecutionParser`), și servicii (`ServicesParser`). Fiecare are propriul `ParseResult`, propria post-verificare și propria proveniență pe evenimente.
5. **Post-verificare:** după parsare, `parser.Preflight` încă o dată. Dacă sursa s-a schimbat, evenimentele ei sunt eliminate.

Registrul refuză doi parseri cu același `ParserId`.

## Parserele înregistrate

| ParserId | Artefact | Formate | Status | Validare |
|---|---|---|---|---|
| EvtxParser 1.2 | EVTX; din 1.2 spune în cuvinte montarea și scoaterea volumelor (jurnalul Ntfs/Operational), numărătoarea ștergerilor făcută de Windows (Ntfs, evenimentul 151) și mesajele Office (OAlerts, evenimentul 300) | EVTX 3.x | VALIDATED | corpus (Defender, Application), EvtxRepairTests; motorul rapid: MotorWindowsTests, EvtxMotorTests |
| PrefetchParser 1.0 | Prefetch | SCCA v30/v31, MAM | VALIDATED | corpus (SETUP.EXE, MSIEXEC.EXE) |
| PcaLaunchParser 1.0 | Asistentul de compatibilitate Windows (PCA), Windows 11 22H2 și mai nou: `%SystemRoot%\appcompat\pca\PcaAppLaunchDic.txt` (programele pornite din interfața Windows, cu ora UTC a ultimei porniri), `PcaGeneralDb0.txt` și `PcaGeneralDb1.txt` (note despre programe, de exemplu închideri anormale) | text „cale\|AAAA-LL-ZZ HH:MM:SS.mmm”; opt câmpuri separate prin „\|” în PcaGeneralDb; codarea se decide din octeți (marcaj, octeți zero, UTF-8 valid, altfel pagina de cod Windows, spusă ca lacună) | TESTED | fișiere sintetice în toate codările + input ostil (caractere de control, rânduri fără separator, date imposibile și în viitor, 50.000 de rânduri, 8 MB); citire de control pe un eșantion public din Windows 11 (55 + 176 de rânduri, niciunul necitit). Nu dovedește cine a pornit programul, de câte ori, nici pornirile din linia de comandă sau din servicii |
| SrumNetworkParser 1.1 | SRUM Network Data Usage, Network Connectivity; din 1.1 și Application Resource Usage, adunată pe program, cont și zi | ESE | VALIDATED | corpus (msbuild.exe, bytes exacți); însumarea Application Resource Usage este testată numai pe date sintetice, la fel rândurile cu dată imposibilă |
| DefenderDetectionHistoryParser 1.0 | Istoricul detecțiilor Defender (DetectionHistory) | TLV binar | TESTED | înregistrare reală EICAR din laborator + teste de input ostil |
| NotepadTabStateParser 1.0 | Filele Notepad din Windows 11 (TabState) | „NP” + uLEB128 + UTF-16 + CRC32 | TESTED | două file reale din laborator (Notepad 11.2312.18.0, filă nesalvată și filă a unui fișier salvat) + teste de input ostil (uLEB128, lungimi, plafoane, UTF-16, FILETIME, CRC32, text ostil); WindowState neinterpretat |
| AnyDeskConnectionTraceParser 1.0 | Jurnalul de sesiuni AnyDesk (connection_trace.txt) | text: direcție, „AAAA-LL-ZZ, HH:MM”, metodă, ID la distanță, ID local | TESTED | mostre sintetice TEST (nu o instalare reală) + teste de input ostil (UTF-16, ANSI, linii uriașe, ID-uri și metode ostile, date imposibile și în viitor, rânduri false, plafoane, fișier blocat); ora locală se convertește doar cu fusul probei |
| AnyDeskTraceParser 1.0 | Jurnalul AnyDesk (ad.trace, ad_svc.trace): rândurile despre sesiuni | text: „nivel dată oră proces pid tid nr modul - mesaj” | TESTED | mostre sintetice TEST + teste de input ostil (IP-uri și ID-uri invalide, caractere ascunse și bloc Tag, linii tăiate la 2.048, plafon de 50.000 de rânduri relevante, 64 MiB, fișier blocat) |
| TeamViewerConnectionsParser 1.0 | Jurnalul de sesiuni TeamViewer (Connections_incoming.txt, Connections.txt) | text cu tab: ID, nume, început „zz-LL-AAAA HH:MM:SS”, sfârșit, cont, tip, GUID | TESTED | mostre sintetice TEST + teste de input ostil (nume și ID-uri ostile, interval invers, date imposibile și în viitor, tab lipsă, linii uriașe, plafoane, fișier blocat); TeamViewer15_Logfile.log este citit de TeamViewerLogfileParser |
| TeamViewerLogfileParser 1.0 | Jurnalul principal TeamViewer (TeamViewer<NN>_Logfile.log, _OLD) | rânduri „AAAA/LL/ZZ HH:MM:SS.mmm pid tid ETICHETĂ mesaj” (ora locală), antet cu „Start: … (UTC±h:mm)”; markeri verificați pe un jurnal real TeamViewer 15.55 (2024); doar sesiunile de intrare, un eveniment per sesiune (IncomingSession / FailedAuthentication) | TESTED | mostră sintetică TEST + teste de input ostil (fără sesiune, sesiune fără sfârșit, sesiuni suprapuse cu atribuire ambiguă, nume cu U+202E / control / 10.000 de caractere, IP invalide, rând de 5 MB, fișier peste plafon, UTF-16, antet UTC+5:45 / UTC-3:30, „Start:” lipsă, oră în viitor, nume asemănător cu alt conținut); transferurile de fișiere NU sunt citite (nu există mostră reală) |
| RustDeskLogParser 1.0 | Jurnalul RustDesk (rustdesk_rCURRENT.log, rustdesk_rAAAA-LL-ZZ_HH-MM-SS.log; per profil `AppData\Roaming\RustDesk\log\`, `log\server\`, `log\cm\` și profilul serviciului LocalService) | rânduri „[AAAA-LL-ZZ HH:MM:SS.uuuuuu ±HH:MM] NIVEL [fișier:linie] mesaj” (flexi_logger::opt_format; decalajul UTC pe fiecare rând, deci ora UTC este exactă); markeri „#id Connection opened from”, „Connection closed: motiv”, „connection loop exited”, „new wakelock” / „drop wakelock”; un eveniment per sesiune „#id” (IncomingConnection; adresa loopback = LocalConnection, Session Evidence = nu), Accepted = necunoscut; transferuri de fișiere (libs/base/src/fs.rs): „new write File: <cale>” = FileWrite (fișier scris pe stație, primit de la distanță; în `log\cm\`), „new read File: <cale>” = FileRead (fișier citit de pe stație, trimis la distanță; în jurnalul principal), „Bytes” = date din memorie, fără cale; evenimente separate (Session Evidence = da, Direction gol, câmpuri Transfer, Transfer Data, File Path sanitizat și plafonat la 4096 de caractere, Session Id doar când în același fișier este deschisă exact o sesiune de partener); calea poate fi falsificată; rândurile „new write/read” cu alt text sunt numărate într-un gap, nu interpretate | TESTED | mostră sintetică TEST + teste de input ostil (fără sesiuni, deschidere fără închidere, închidere fără deschidere, sesiuni intercalate și wakelock ambiguu, motiv cu U+202E / control / 10.000 de caractere, IP invalide / 010.0.0.1 / IPv6 cu port, decalaj +05:45 / -03:30 / +25:00, rând de 5 MB, fișier peste plafon, UTF-16, continuare pe mai multe rânduri, oră în viitor, nume asemănător cu alt conținut, 2.000 de sesiuni; transferuri: cale cu U+202E / control / 10.000 de caractere / UNC / relativă, „new write” fără „File:”, 10.000 de transferuri, două sesiuni deschise); autentificarea RustDesk NU este citită: autentificarea obișnuită nu este jurnalizată (singurul mesaj, „Permanent password accepted via logon-screen fallback”, este rar) |
| WindowsSearchIndexParser 1.0 | Indexul Windows Search (Windows.db, Windows 11) | SQLite, tabelele SystemIndex_1_PropertyStore și _Metadata | TESTED | index real din laborator (Windows 11 26100, 1.171 intrări cu cale) + baze sintetice de input ostil (id-uri de coloană diferite, tipuri de valoare, FILETIME, plafoane, bază coruptă, alt Windows.db, SHA-256 al probei neschimbat); AutoSummary doar în câmpul sensibil |
| WindowsSearchGatherParser 1.0 | Baza gatherer Windows Search (Windows-gather.db, Windows 11) | SQLite, tabelele SystemIndex_Gthr și SystemIndex_GthrPth (colație UNICODE_en-US_LINGUISTIC_IGNORECASE înregistrată) | TESTED | baze sintetice cu schema reală de Windows 11 26100 (lanț de căi, cicluri, FILETIME ostil, nume de 5 MB, plafoane, bază coruptă, WAL al altei baze, SHA-256 al probei neschimbat); un rând poate rămâne după ștergerea fișierului; TransactionFlags neinterpretat |
| PcapngParser 1.0 | PCAPNG | PCAPNG 1.0 | VALIDATED | corpus (fluxuri, DNS, SNI) |
| SystemHiveExecutionParser 1.1 | BAM (inclusiv UWP), ShimCache; din 1.1 și instalările mai vechi de Windows (`Setup\Source OS`, doar sintetic) | BAM Win10 1709+, ShimCache 10ts (inclusiv big-data) | VALIDATED | hive SYSTEM real vs `reg query`: 72 valori BAM, AppCompatCache identic octet cu octet |
| AmcacheParser 1.1 | Amcache InventoryApplicationFile; din 1.1 și InventoryDriverBinary (un driver din inventar a fost pe stație; inventarul nu arată că a fost încărcat) | Win10/11 | VALIDATED | Amcache.hve real (>6000 intrări) + sintetic; inventarul de drivere numai sintetic |
| UserHiveParser 1.3 | NTUSER: UserAssist, Run/RunOnce; din 1.3 și calculatoarele la care s-a pornit o conexiune (Remote Desktop, unități de rețea, PuTTY, WinSCP; parolele salvate nu sunt citite), textele căutate în File Explorer (WordWheelQuery), programele folosite de pe bara de activități (FeatureUsage, fără ore) și uneltele Sysinternals cu licența acceptată, toate doar sintetic; din 1.2 și ultima folosire a camerei și a microfonului, program cu program (`CapabilityAccessManager\ConsentStore\{webcam,microphone}`, Windows 10 1903 și mai nou; doar sintetic: arată programul, nu ce s-a filmat sau înregistrat) | UserAssist v5/v3 | VALIDATED | NTUSER real vs reg export: fiecare intrare UserAssist (număr de rulări, FILETIME), fiecare valoare Run/RunOnce |
| SoftwareHiveParser 1.2 | SOFTWARE: din 1.2 și etichetele volumelor (EMDMgmt, VolumeInfoCache) și instalarea de acum a Windows, ambele doar sintetic; ultima folosire a camerei și a microfonului notată pentru tot calculatorul (aceeași cheie, doar sintetic), Run/RunOnce (+WOW6432Node), Winlogon, IFEO Debugger, TaskCache (un eveniment per acțiune: Exec, ComHandler; ultima rulare/rezultat; ora = momentul înregistrării în cache, nu crearea; anomalii Tree/Tasks ca câmpuri și lacune; plafon 50 000 de evenimente/hive) | TaskCache Actions și DynamicInfo v3 | VALIDATED | SOFTWARE real vs reg export (Run, RunOnce, WOW6432Node, Winlogon Shell/Userinit); TaskCache: 226 activități reale vs Get-ScheduledTask (acțiuni, ultima rulare) |
| ServicesParser 1.0 | SYSTEM: servicii și drivere (ControlSet curent) | — | VALIDATED | SYSTEM.hiv real vs WMI Win32_Service: nume, StartMode, StartName, PathName pentru toate cele peste 300 de servicii (3 cu StartMode „Unknown” în WMI) |
| BrowserHistoryParser 1.0 | Istoric Chromium (Chrome, Edge): vizite, descărcări, lanț de URL-uri | schema History cu urls/visits/downloads | VALIDATED | History real (Default) vs extracția independentă din investigația manuală: 5 descărcări identice; toate cele peste 2000 de vizite din 18–20.09 (URL-urile lungi erau trunchiate în referință) |
| LnkParser 1.0 | Shortcut .lnk (MS-SHLLINK) | antet, LinkInfo, StringData, TrackerDataBlock | VALIDATED | 182 linkuri reale din Recent comparate cu shell-ul Windows (WScript.Shell): țintă, argumente, folder de lucru; shell-ul pierde caracterele non-ANSI („ș” → „?”), parserul păstrează calea Unicode |
| UsbDevicesParser 1.2 | SYSTEM: stocare USB (USBSTOR, UAS, MountedDevices); din 1.2 și dispozitivele păstrate de o actualizare mare Windows (DeviceMigration, doar sintetic: numai data ultimei prezențe) | Windows 8 – 11 | VALIDATED | SYSTEM.hiv real vs Partition/Diagnostic 1006: toate cele 5 dispozitive din jurnal găsite cu producător și model identice; fiecare oră de ultimă conectare din hive corespunde unui 1006 (±2 min) |
| ScreensParser 1.0 | SYSTEM: ecranele legate la stație (`Enum\DISPLAY`): producătorul, numele și seria spuse de ecran (EDID), prima instalare, ultima conectare și ultima scoatere | EDID (primii 128 de octeți), proprietățile 0064–0067, Windows 8 – 11 | TESTED | EDID și hive-uri sintetice + input ostil (lungimi, sumă de control, texte și ore ostile, 10.000 de ecrane); nu arată ce s-a văzut pe ecran și nici cine l-a legat |
| CapabilityHistoryParser 1.0 | Istoricul camerei, microfonului, locației și capturii de ecran (`CapabilityAccessManager.db`), aproximativ 30 de zile | SQLite, Windows 11 22H2 – 25H2: PackagedUsageHistory, NonPackagedUsageHistory și tabelele lor de nume | TESTED | baze sintetice cu forma din 22H2 și 24H2 + input ostil (baze și jurnale ostile, limite); arată programul, nu ce s-a filmat sau înregistrat. Pe stația pornită Windows refuză fișierul și administratorilor: se citește cu dreptul de copie de rezervă (SeBackupPrivilege), fără schimbarea permisiunilor |
| PhoneLinkParser 1.0 | Profilurile cu un telefon legat prin „Legătura cu telefonul” (instantaneu JSON la colectare) | JSON scris de colector | TESTED | profiluri sintetice (legat, nelegat, două telefoane, de necitit) + JSON ostil; mesajele, contactele și pozele nu sunt deschise, copiate sau numărate |
| JumpListParser 1.0 | Jump List automată (OLE CFB + DestList + linkuri) | DestList v3–v6 | **TESTED** | CFB sintetic cu valori exacte; pe 54 de fișiere reale doar consistență internă (1.880 de intrări, 1.555 de căi identice între DestList și linkuri). Nu există încă o referință independentă, deci nu e VALIDATED |
| FirefoxHistoryParser 1.0 | Istoric Firefox (places.sqlite): vizite, descărcări | Firefox 57+ | VALIDATED | places.sqlite real comparat cu modulul `sqlite3` din Python (altă implementare SQLite): fiecare vizită (oră brută, URL) și fiecare descărcare |
| ScheduledTaskParser 1.0 | Definiții de task (System32\Tasks XML) | schema 1.1–1.6 | VALIDATED | 303 fișiere reale comparate cu `schtasks /query /v` (comanda + argumentele, „Multiple actions”); XML sintetic |

Limitările complete sunt în descriptori și în `Analysis/parsers.json`.

## Defect găsit la validare: valori „big data” trunchiate

DiscUtils.Registry 0.16.13 nu citește celulele `db` (valori peste 16.344 octeți, format hive 1.4+). În loc de valoare întoarce cei 12 octeți ai antetului `db`, fără nicio eroare. Pe hive-ul real, AppCompatCache avea astfel 0 intrări în loc de toate.

`LogAnalyzer.Dfir.Core/IO/RawRegistry` citește o valoare urmând nk → lf/lh/li/ri → vk → db → segmente. Acum ShimCache se citește prin el, iar rezultatul e identic octet cu octet cu `reg query`.

Al doilea defect DiscUtils, găsit la validarea UserAssist: numele de valori stocate ca UTF-16 care nu formează text valid (unele programe scriu octeți ANSI acolo) nu sunt întoarse așa cum le arată regedit. Câteva intrări UserAssist reale nu puteau fi astfel puse în corespondență cu exportul. `RawRegistry` decodează numele exact după flag-ul din vk (Latin-1 pentru nume comprimate, unități UTF-16 neschimbate altfel) și întoarce `REG_EXPAND_SZ` neexpandat.

**Regulă:** parserele noi de registru citesc prin `RawRegistry.OpenKey` (subchei, valori brute cu tip, LastWriteTime), nu prin DiscUtils. Toate parserele de registru (SYSTEM, servicii, Amcache, NTUSER, SOFTWARE) citesc acum doar prin `RawRegistry`. DiscUtils.Registry a rămas doar în proiectul de teste, pentru a construi hive-uri sintetice; validarea pe corpus a rămas identică după mutare.

## Adăugarea unui parser

Parserul se adaugă doar cu:
- format real documentat;
- descriptor complet;
- teste cu valori exacte;
- test negativ (format greșit);
- test de corupție;
- corpus, când există.

Statusul pornește de la `EXPERIMENTAL` și urcă doar odată cu testele. Parserele vechi din `LogAnalyzer.Infrastructure/Parsers` nu sunt în registru (vezi `REALITY_AUDIT.md`, FACADE).
