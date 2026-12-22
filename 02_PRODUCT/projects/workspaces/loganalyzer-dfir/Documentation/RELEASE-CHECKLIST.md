# Checklist de release — LogAnalyzer

Se parcurge în ordine, înainte de orice distribuție externă. Există trei executabile: `LogAnalyzer.Standalone.exe`, `LogAnalyzer.Retea.exe`, `LogAnalyzer.Internet.exe`. Postura stației este fixată la compilare.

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

- [ ] Cheia publică din `LogAnalyzer.Core/Licensing/license-public-keys.txt` (ECDSA P-256, base64) este perechea cheii private cu care se emit licențele (Manager Licențe o confirmă); variabila de repository `LOGANALYZER_LICENSE_PUBLIC_KEYS`, dacă este setată, o înlocuiește. Fără nicio cheie un tag `loganalyzer-v*` eșuează, iar pachetul refuză orice licență
- [ ] Variabila `LOGANALYZER_EDITION_POLICY_PUBLIC_KEY` (cheia publică a politicii de stație, o singură linie base64, ECDSA P-256) este setată sau cheia este comisă; fără ea pachetele Arhipelag și Continent se construiesc (cu avertisment), dar nu acceptă nicio politică de stație: Continent rămâne izolat, Arhipelag nu poate fi restrâns și nu primește rolul CSIRT. Insula nu primește niciodată cheia
- [ ] **Condiție de vânzare:** variabila `LOGANALYZER_SUPPORT_CONTACT` (text, cel mult 200 de caractere) este setată și „Despre și licență” o arată. CI construiește și fără ea, numai cu un avertisment, dar atunci programul și pagina „Raportarea unei vulnerabilități” nu au un contact de dat
- [ ] **Condiție de vânzare:** contractul (`docs/vanzare/LICENTA_UTILIZATOR_FINAL.md`) a fost revizuit de jurist, iar data de sfârșit a suportului este hotărâtă (`docs/vanzare/DE_COMPLETAT_DE_FURNIZOR.md`)
- [ ] **Condiție de vânzare:** lista din `docs/vanzare/PROCEDURA_VULNERABILITATI.md`, secțiunea 9, este bifată
- [ ] Derogarea `release-gate/waivers/<versiune>.json` este semnată și comisă (fără ea poarta nu trece: corpusul real și comparația nu rulează în CI)
- [ ] Semnare (opțională, decizie a proprietarului): secretele `LOGANALYZER_SIGN_PFX_BASE64` și `LOGANALYZER_SIGN_PFX_PASSWORD`, plus variabila `LOGANALYZER_TIMESTAMP_URL` (RFC 3161). Fără ele pachetul este nesemnat și `SHA256SUMS` dovedește doar integritatea
- [ ] Se livrează `LogAnalyzer-<Ediție>-<versiune>-win-x64.zip` cu `.zip.sha256`; hash-ul se comunică clientului pe alt canal decât arhiva (la pachetul semnat, și amprenta certificatului)
- [ ] Pe o stație curată: dezarhivare, `Instaleaza.cmd` ca administrator (verificare strictă: `-ExpectedThumbprint <amprentă>`), actualizare peste versiunea anterioară, `Dezinstaleaza.cmd`
- [ ] Datele și probele rămân după dezinstalare; `license.lic` și fișierele care nu vin din pachet sunt în `%ProgramFiles%\LogAnalyzer\_Pastrate\<Ediție>\`
- [ ] Pachetul conține `LogAnalyzer.Motor.exe` (CI îi verifică amprenta cu `eng/Assert-MotorInPackage.ps1`), `THIRD_PARTY_NOTICES.md` și folderul `third-party-licenses\` (scris de `eng/New-EditionSbom.ps1`)
- [ ] Pachetul conține `LICENTA.html` și folderul `docs\` (ghidurile, notele de lansare, anexele `ANEXA_VERIFICARI_SI_CODURI.html` și `ANEXA_REGULI_DE_DETECTIE.html`, `RAPORTAREA_UNEI_VULNERABILITATI.html`, `DECLARATIE_DE_ACCESIBILITATE.html`), făcute din fișierele `.md` de `eng/Convert-PackageDocuments.ps1`; CI eșuează dacă un document lipsește sau o legătură dintre ele nu duce nicăieri în pachet
- [ ] La pachetul semnat există și `SHA256SUMS.p7s` (semnătură CMS separată a listei de amprente)

## 3. Fluxuri funcționale (smoke test pe mașină curată, pe fiecare modul)

- [ ] Insula și Arhipelag pornesc în modul lor fix; Continent fără politică semnată arată „Mod: izolat (fără rețea)”
- [ ] `--mode=` și fișierul `LogAnalyzer.mode` sunt ignorate; modul de rețea în Continent vine numai din politica semnată
- [ ] Activare offline: licența emisă din `LogAnalyzer.LicenseManager` pentru Hardware ID-ul afișat este acceptată
- [ ] O licență pentru alt modul, expirată sau pentru alt Hardware ID este respinsă; una din schema veche (`CHEIE|AAAA-LL-ZZ`) este refuzată; `LA1` este acceptată numai de Insula
- [ ] „Despre și licență” arată versiunea, modulul, titularul, expirarea și drepturile
- [ ] Import EVTX și folder de probe; cronologia se populează
- [ ] Sigma/YARA rulează pe cazul importat
- [ ] „Raport de incident (PDF)” și „Raport pentru proces-verbal (PDF)” se generează corect
- [ ] Export STIX 2.1 / MISP (Arhipelag, Continent): fișierul se deschide și conține indicatorii sesiunii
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
