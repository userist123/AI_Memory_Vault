# Ghid pentru furnizor — emiterea licențelor și livrarea

Intern. Nu se livrează clienților. `<W>` este folderul `02_PRODUCT/projects/workspaces/loganalyzer-dfir`.

## 1. O singură dată: perechea de chei de licență

Pe o mașină offline, cu `LogAnalyzer.KeyGen`. Din sursă, în loc de `LogAnalyzer.KeyGen` scrieți `dotnet run --project <W>/LogAnalyzer.KeyGen --`.

```powershell
LogAnalyzer.KeyGen license-keygen E:\chei\licenta.key E:\chei\licenta-publica.txt --passphrase
```

- Cu `--passphrase` cheia privată se poate muta și restaura. Fără nicio opțiune, este criptată DPAPI pentru contul Windows curent și **nu se poate folosi din alt cont sau de pe alt calculator**. Nu folosiți `--plain`.
- Comanda nu suprascrie o cheie și nu scrie cheia într-un depozit git.
- **Cheia privată** rămâne offline, cu o copie de siguranță. Parola se păstrează separat. Dacă o pierdeți, nu mai puteți emite licențe pentru pachetele livrate.
- **Cheia publică** (o linie) se pune într-unul din locurile:
  - variabila de depozit GitHub `LOGANALYZER_LICENSE_PUBLIC_KEYS` (pentru construirea în CI);
  - fișierul `<W>/LogAnalyzer.Core/Licensing/license-public-keys.txt` (pentru construire locală; fișierul se creează).
- Două linii permit schimbarea cheii. Fără nicio cheie publică, aplicația refuză orice licență.

## 2. Emiterea unei licențe

Clientul trimite `cerere_licenta_<HWID>.json`.

### Cu interfața grafică (`LogAnalyzer.LicenseManager`)
1. „Încarcă cerere…” (completează Hardware ID și modulul).
2. Completați „Client / stație”, „Titular”, „Valabilitate”, „Capabilități”.
3. La „Cheie privată licență” alegeți fișierul și scrieți parola.
4. „Generează licența”, apoi „Salvează license.lic…” sau „Copiază”.

Licența este verificată cu logica aplicației și trecută în `%APPDATA%\LogAnalyzer\LicenseManager\issued_licenses.csv`. Faceți copie acestui registru.

### Din consolă

```powershell
LogAnalyzer.KeyGen license-sign E:\chei\licenta.key --hardware-id A1B2C3D4E5F67890 --expires 2027-12-31 --module insula --holder "Denumirea clientului" --out license.lic
```

| Opțiune | Sens |
|---|---|
| `--hardware-id` | 16 caractere hexazecimale, din cerere |
| `--expires` | `AAAA-LL-ZZ`; licența ține toată ziua (UTC) |
| `--module` | `insula`, `arhipelag` sau `continent` |
| `--holder` | titularul, 1–120 de caractere |
| `--feature <nume>` | se repetă; fără el se dau toate capabilitățile modulului |
| `--id` | identificator propriu al licenței (opțional) |
| `--out` | scrie și un fișier |

Capabilități: `control.station`, `case.local`, `report.pv`, `registers` (toate modulele); `collect.lan`, `auth.ad`, `response.host` (arhipelag, continent); `intel.online`, `update.online` (continent; fără funcții în 1.0.0).

Consola nu scrie în registrul de licențe emise: notați singur.

**Emiteți numai cu `--module` (format `LA2`).** Fără `--module` rezultă o licență `LA1`, fără modul: orice ediție construită cu aceeași cheie o acceptă. Din același motiv nu folosiți `Generate-LicenseKey.ps1`, care produce `LA1`.

**Licență de evaluare:** o licență obișnuită cu expirare scurtă (de exemplu 30 de zile). O licență emisă nu poate fi retrasă de la distanță.

### Politica de stație (necesară pentru rețea în Continent)

Fără ea, Continent rămâne în mod izolat. Cheia politicii este **alta** decât cheia de licență.

```powershell
# o singură dată
pwsh release-gate/Sign-EditionPolicy.ps1 -NewKeyPair -KeyDir $HOME\.loganalyzer-policy
# cheia publică se copiază ca LogAnalyzer.App/Edition/Unclassified/edition-policy-public-key.b64, se comite, apoi se reconstruiește
pwsh release-gate/Sign-EditionPolicy.ps1 -Mode connected -Version 1 -NotBefore 2026-12-21 -Audience NUME-STATIE -Signer owner `
     -PrivateKeyPath $HOME\.loganalyzer-policy\policy-signer-private-key.pkcs8.b64 -Out .\LogAnalyzer.policy
```

`-Audience` este numele calculatorului sau `*`. O politică nouă are `-Version` mai mare. Opțional: `-NotAfter`, `-Role control|csirt`. Clientul o pune în `%ProgramData%\LogAnalyzer\`. Cheia publică a politicii nu există în depozit; CI-ul nu o preia dintr-o variabilă.

## 3. Construirea și livrarea

CI-ul (`.github/workflows/loganalyzer-dfir-build.yml`) construiește, testează și publică fiecare ediție. Pachetul unei ediții: `LogAnalyzer-<Ediție>-1.0.0-win-x64.zip` și `.sha256`.

Listă de verificare înainte de trimitere:
- [ ] CI verde pentru eticheta de versiune; raportul porții de lansare arată READY.
- [ ] Arhiva și `.sha256` corespund (`Get-FileHash -Algorithm SHA256`).
- [ ] În arhivă: `SHA256SUMS`, SBOM, `Instaleaza.cmd`, `Dezinstaleaza.cmd`, `LICENTA.md`, `THIRD_PARTY_NOTICES.md`, `docs/`.
- [ ] `LICENTA.md` nu mai conține `[FURNIZOR]`, `[CUI]` sau alte câmpuri goale și a fost revizuit de jurist.
- [ ] Niciun `license.lic`, nicio cheie și niciun instrument de emitere în pachet.
- [ ] Dacă semnați: `Get-AuthenticodeSignature` dă `Valid` pe program.
- [ ] Instalare, activare cu o licență de probă și autotest pe o mașină curată.
- [ ] Amprenta arhivei trimisă clientului și pe altă cale.

## 4. Eticheta de versiune și poarta de lansare

Eticheta `loganalyzer-v1.0.0` rulează poarta în mod **enforce**: fiecare punct trebuie să fie `PASS` sau `WAIVED`.

Punctele `real_corpus` și `differential` nu rulează în CI. Pentru 1.0.0 trebuie fie rulate, fie acoperite de o derogare semnată de proprietar (numai aceste două pot fi derogate).

```powershell
cd 02_PRODUCT/projects/workspaces/loganalyzer-dfir
# o singură dată, dacă nu dețineți cheia privată a cheii publice din release-gate/
pwsh release-gate/Sign-ReleaseWaiver.ps1 -NewKeyPair -KeyDir $HOME\.loganalyzer-waiver
copy $HOME\.loganalyzer-waiver\waiver-signer-public-key.b64 release-gate\
# pentru versiune
pwsh release-gate/Sign-ReleaseWaiver.ps1 -Version 1.0.0 -Waives real_corpus,differential -Signer owner `
     -Reason "<motivul real, cel puțin 20 de caractere>" `
     -PrivateKeyPath $HOME\.loganalyzer-waiver\waiver-signer-private-key.pkcs8.b64
```

Derogarea și, dacă s-a schimbat, cheia publică se comit înainte de etichetă. Cheia privată nu se pune în depozit.

Sau rulați validarea pe corpusul real, pe Windows:

```powershell
pwsh release-gate/Invoke-ReleaseGate.ps1 -Mode Enforce -Version 1.0.0 -RunTests -CorpusRoot D:\corpus\caz -RunDifferential
```

## 5. Semnarea codului (Authenticode)

1. Obțineți un certificat de semnare a codului pe numele furnizorului (fișier PFX).
2. În depozitul GitHub adăugați:
   - secretul `LOGANALYZER_SIGN_PFX_BASE64` (PFX codificat Base64);
   - secretul `LOGANALYZER_SIGN_PFX_PASSWORD`;
   - variabila `LOGANALYZER_TIMESTAMP_URL` (serviciul de marcare temporală al emitentului).
3. CI semnează numai când toate trei sunt configurate. O versiune semnată refuză să pornească dacă executabilul a fost modificat.
4. Verificați semnătura pe artefact înainte de livrare.

## 6. Decizii deschise ale proprietarului

| Decizie | De ce contează |
|---|---|
| Certificat de semnare | Fără el clientul verifică numai integritatea și vede avertismentul SmartScreen. |
| Eligibilitatea pentru licența QuestPDF | „Community” nu este permisă entităților publice, societăților listate și organizațiilor peste pragul de venit. Altfel: licență plătită, înainte de folosire în producție. |
| Arborii de cod vechi (`_recovered/` și proiectele din rădăcină) | Nu sunt în soluție; trebuie păstrați sau șterși. |
| Rularea pe corpusul real | Validarea criminalistică nu este făcută de CI. |
| Cheia de licență de producție | Fără ea pachetele nu acceptă nicio licență. |
| Cheia politicii de stație | Fără ea Continent nu are funcții de rețea. |
| Registrul de constatări | `release-gate/findings-register.json` a fost pregătit pentru o versiune de demonstrație; se revede înainte de vânzare unei instituții. |
