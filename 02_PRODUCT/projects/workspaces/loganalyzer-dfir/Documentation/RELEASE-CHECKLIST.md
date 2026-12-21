# Checklist de release — LogAnalyzer

Se parcurge în ordine, înainte de orice distribuție externă. Recuperat din LogAnalyzer.UI 137a626 și adaptat pentru aplicația unică `LogAnalyzer.exe` (modul AirGapped / Network se alege la pornire).

## 1. Build și teste

- [ ] `dotnet build LogAnalyzer.slnx -c Release`: zero erori și niciun warning nou
- [ ] `dotnet test LogAnalyzer.slnx -c Release`: toate testele trec
- [ ] Testele pe corpusul real trec local, cu `LADFIR_CORPUS` setat
- [ ] CI verde pe PR-ul de release (`loganalyzer-dfir-build.yml`: `build-test` și `package`)

## 2. Artefacte

- [ ] Publish cu `win-x64-singlefile` reușit local și în CI
- [ ] Executabilul pornește pe o mașină Windows curată, fără .NET instalat
- [ ] `Categories/*.json`, `Data/` și `LatoFont/` sunt prezente în output și se încarcă în UI
- [ ] Niciun `license.lic`, `.pdb` sau instrument de emitere a licențelor în pachet
- [ ] Dimensiune rezonabilă pentru self-contained (~150 MB)

### Pachet, instalator și semnare

- [ ] Variabila de repository `LOGANALYZER_LICENSE_PUBLIC_KEYS` (chei publice ECDSA P-256, base64) este setată; fără ea un tag `loganalyzer-v*` eșuează, iar pachetul refuză orice licență
- [ ] Semnare (opțională, decizie a proprietarului): secretele `LOGANALYZER_SIGN_PFX_BASE64` și `LOGANALYZER_SIGN_PFX_PASSWORD`, plus variabila `LOGANALYZER_TIMESTAMP_URL` (RFC 3161). Fără ele pachetul este nesemnat și `SHA256SUMS` dovedește doar integritatea
- [ ] Se livrează `LogAnalyzer-<Ediție>-<versiune>-win-x64.zip` cu `.zip.sha256`; hash-ul se comunică clientului pe alt canal decât arhiva (la pachetul semnat, și amprenta certificatului)
- [ ] Pe o stație curată: dezarhivare, `Instaleaza.cmd` ca administrator (verificare strictă: `-ExpectedThumbprint <amprentă>`), actualizare peste versiunea anterioară, `Dezinstaleaza.cmd`
- [ ] Datele și probele rămân după dezinstalare; `license.lic` și fișierele care nu vin din pachet sunt în `%ProgramFiles%\LogAnalyzer\_Pastrate\<Ediție>\`
- [ ] Pachetul conține `LICENTA.md`, `THIRD_PARTY_NOTICES.md` și folderul `docs\`

## 3. Fluxuri funcționale (smoke test pe mașină curată)

- [ ] Pe o stație cu Internet pornește în modul Network; pe o stație fără Internet (sau doar LAN) pornește în AirGapped
- [ ] `--mode=airgapped` și fișierul `LogAnalyzer.mode` forțează modul; în AirGapped receptorul Syslog și integrările online sunt refuzate
- [ ] Stație pornită în AirGapped, conectată apoi la rețea: apare avertizarea, modul rămâne AirGapped
- [ ] Activare offline: licența emisă din `LogAnalyzer.LicenseManager` pentru Hardware ID-ul afișat este acceptată
- [ ] Cheia publică de licență este în `LogAnalyzer.Core/Licensing/license-public-keys.txt`; o licență emisă cu `LogAnalyzer.KeyGen license-sign` este acceptată, una din schema veche (`CHEIE|AAAA-LL-ZZ`) este refuzată (`CoreLicenseKeyTests`, `LicenseCliTests`)
- [ ] O licență expirată sau emisă pentru alt Hardware ID este respinsă
- [ ] Import EVTX și CSV de triere; timeline-ul se populează
- [ ] Sigma/YARA rulează pe setul importat
- [ ] Rapoartele HTML și PDF se generează corect
- [ ] Exportul STIX 2.1 / MISP trece validarea
- [ ] Chain of custody: SHA-256 la intake, probe read-only, jurnalul de custodie este complet

## 4. Securitate

- [ ] Ghidurile vault-ului trec: `personal_data_guard.py`, `repository_hygiene.py`, `exempt_area_secret_scan.py`, `workflow_security_audit.py`
- [ ] Baza SQLCipher nu se poate deschide fără cheie
- [ ] Nicio dată din cazuri reale (corpus, rapoarte de incident) în repository sau în pachet

## 5. Release

- [ ] Versiunea confirmată în artefact
- [ ] PR de release revizuit și integrat în `main`
- [ ] Tag pe `main` și GitHub Release creat manual, cu artefactele din CI
- [ ] Semnare Authenticode activată (vezi „Pachet, instalator și semnare”)
