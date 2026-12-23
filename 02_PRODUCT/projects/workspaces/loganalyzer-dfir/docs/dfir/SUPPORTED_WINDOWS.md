# LogAnalyzer - versiuni Windows susținute și lista de laborator

Sursa: `WINDOWS_TOOLING_COMPAT.md` (partea 3). Lista de versiuni este cea decisă de proprietar (deciziile 15 și 32, `CONTRACT_AUDIT_STAGE1.md` §8).
Versiunile nu au fost verificate pe rând în laborator, iar lista de laborator de la sfârșit nu este bifată pentru nicio versiune. S-a verificat automat numai pe mașini virtuale:
Windows Server 2025 și, numai proba de client a modulului Insula, Windows 11 cu procesor ARM. Coloana "Stare" spune ce.

## Pachetul este self-contained

Cele trei ediții se publică `win-x64`, `SelfContained`, single-file (`Properties/PublishProfiles/win-x64-singlefile.pubxml`), fiecare cu motorul de citire a jurnalelor lângă ea:

| Modul | Program | Numele vechi din documentele de proiect |
|---|---|---|
| Insula | `LogAnalyzer.Standalone.exe` | P1, `LogAnalyzer.Classified.exe`, "ediția clasificată" |
| Arhipelag | `LogAnalyzer.Retea.exe` | nu exista separat |
| Continent | `LogAnalyzer.Internet.exe` | P2/P3, `LogAnalyzer.exe`, "ediția neclasificată" |

Nu cer .NET instalat. Ele NU includ componentele sistemului de operare: `wevtapi.dll`, `esent.dll`, `FirewallAPI.dll`, WMI, Windows PowerShell 5.1.
Acestea există pe versiunile de mai jos.

`LogAnalyzer.<Ediție>.exe --self-test [--self-test-out=<fișier>]` încarcă toate assembly-urile, creează și citește o bază criptată,
randează un PDF cu QuestPDF, rulează de două ori pipeline-ul determinist pe un corpus mic încorporat (rezultate identice) și citește un jurnal de probă cu motorul;
rândul `motor` spune și dacă motorul rulează izolat sau numai cu drepturi reduse.
Cod de ieșire 0 = totul a mers. CI rulează comanda pe executabilul publicat, fără .NET în PATH și cu traficul de ieșire blocat.

## Versiuni

| Nivel | Versiuni | Stare |
|---|---|---|
| Țintă completă | Windows 11 23H2 / 24H2 / 25H2; Windows 10 LTSC 2019 / 2021 (inclusiv IoT); Windows Server 2022 / 2025 (Desktop Experience) | declarată; neverificată în laborator. Pe Windows Server 2025, mașină virtuală: verificată automat (mai jos). Pe Windows 11 25H2 cu procesor ARM, mașină virtuală: numai proba de client a modulului Insula |
| Țintă extinsă (best-effort) | Windows Server 2016 / 2019 (Desktop Experience); Windows 10 22H2 ("legacy", suportul Microsoft Home/Pro a încetat la 14.10.2025); Windows 10 LTSB 2016 | declarată; neverificată |
| Nesusținute | Server Core / Nano (WPF cere Desktop Experience, de confirmat), Windows 10 sub 22H2 (în afară de LTSC 2019 / 2021 și LTSB 2016), Server 2012 / 2012 R2 | - |

CI rulează pe `windows-latest`, care este acum Windows Server 2025, pentru toate cele trei ediții; proba de client rulează și pe Windows 11 cu procesor ARM, numai pentru Insula
(pachetul x64, tradus de Windows; arată că programul merge acolo, nu cât de repede):

- `loganalyzer-dfir-build.yml`: testele automate, apoi pachetul: instalare cu instalatorul lui, self-test, actualizare, dezinstalare;
- `loganalyzer-customer-run.yml`: programul publicat, condus prin ferestrele lui ca de un client: activare, primul administrator, fiecare pagină, controlul stației cu raportul lui,
  o investigație a stației, cazul demonstrativ, a doua pornire.

Restul matricei cere laborator.

## Ce nu depinde de PATH sau de `wmic`

- Nu există nicio utilizare `wmic` în aplicație sau în scriptul livrat.
- Export evtx: `EvtExportLog` (wevtapi) în proces; canalul absent se raportează "indisponibil pe acest sistem", nu ca eroare.
- Politica de audit (citire): `AuditQuerySystemPolicy`, independent de limbă. Activarea auditului de eșec (doar Arhipelag și Continent,
  la cererea operatorului) rămâne `auditpol.exe /set` cu calea completă.
- Izolare stație / blocare IoC (doar Arhipelag și Continent): Windows Firewall COM (`HNetCfg.FwPolicy2`); `netsh.exe` rămâne rezervă explicită (`NetshRunner`).
- Colectarea de audit (doar Arhipelag și Continent): `Scripts\AuditCollector.ps1` livrat lângă executabil (`#Requires -Version 5.1`), pornit din
  `%WINDIR%\System32\WindowsPowerShell\v1.0\powershell.exe`; lipsa scriptului sau a PowerShell se raportează explicit.

## Ce procese pornește aplicația

| Proces | Pentru ce | Unde |
|---|---|---|
| `LogAnalyzer.Motor.exe` | citirea jurnalelor Windows; izolat (AppContainer) sau, unde nu se poate, cu drepturi reduse; nu poate porni alte procese; codul creat în timpul rulării este interzis, mai puțin pe procesoare ARM, unde Windows traduce programul | toate edițiile |
| `esentutl.exe /vss` | copia fișierelor pe care Windows le ține ocupate (de exemplu Amcache, registrul utilizatorilor; SRUM numai când aplicația nu poate face ea copia de umbră) | toate edițiile |
| `reg.exe save` | copia unor părți de registru | toate edițiile |
| `auditpol.exe /get`, `bcdedit.exe /enum` | politica de audit și setările de pornire Windows, la colectarea unei investigații; numai citire | toate edițiile |
| `explorer.exe` | deschiderea unui folder sau a unui raport, la cererea operatorului | toate edițiile |
| Volatility | analiza unei imagini de memorie, numai cu programul aprobat de unitate | toate edițiile, la cerere |
| `MpCmdRun.exe` | verdictul Microsoft Defender la „Izolare procese suspecte” | Arhipelag, Continent |
| `powershell.exe`, `auditpol.exe /set`, `netsh.exe` | cele de mai sus | Arhipelag, Continent |

Cele din Windows rulează cu calea lor completă, niciodată din `PATH`. Înlocuirea lor este urmărită în `WINDOWS_TOOLING_COMPAT.md` 3.8.

## Lista de laborator (de bifat de proprietar pe fiecare versiune)

Pentru fiecare: Windows 10 22H2, 11 24H2, 11 25H2, Server 2016, 2019, 2022, 2025. Mașină curată, fără .NET, fără rețea.

1. Instalează pachetul ediției cu `Instaleaza.cmd`; rulează `LogAnalyzer.<Ediție>.exe --self-test --self-test-out=%TEMP%\st.txt`; verifică `SELF-TEST PASSED` și ce scrie rândul `motor`.
2. Aceeași probă pentru fiecare din cele trei ediții.
3. Pornește aplicația dintr-un cont standard (cu parola unui administrator) și dintr-unul de administrator; colectare „Rapid”; verifică în raport rândurile de acoperire
   (canale lipsă, Prefetch gol/dezactivat, Defender absent) - niciun canal nu trebuie omis tăcut.
4. Hash-ul unui `.evtx` exportat cu aplicația = hash-ul exportului `wevtutil epl` pentru același canal oprit (sau aceleași înregistrări).
5. Arhipelag și Continent: izolare stație și ridicare; `Get-NetFirewallRule -DisplayName DFIR_EMERGENCY_ISOLATION` o vede, apoi dispare.
6. Arhipelag și Continent, colectare de audit pe PC: `AuditCollector.ps1` produce `CollectionManifest.csv`, cod de ieșire 0 sau 2; modulele lipsă = UNAVAILABLE.
7. Insula: Procmon/Wireshark arată zero conexiuni de rețea, iar procesele copil sunt numai cele din tabelul de mai sus.
8. După închiderea aplicației, folderul `%LOCALAPPDATA%\Packages\loganalyzer.motor` nu mai există.
