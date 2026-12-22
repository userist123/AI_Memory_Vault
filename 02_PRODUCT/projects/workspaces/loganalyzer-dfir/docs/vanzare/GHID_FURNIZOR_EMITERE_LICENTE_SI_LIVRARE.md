# Ghid pentru furnizor — de la zero până la livrare

Intern. Nu se livrează clienților. `<W>` este folderul `02_PRODUCT/projects/workspaces/loganalyzer-dfir`.
Pași, în ordine: 1. chei · 2. variabile de depozit · 3. semnare · 4. etichetă de versiune · 5. pachete · 6. licențe · 7. reînnoire.

## 0. De ce aveți nevoie

- Depozitul de cod pe GitHub, cu drepturi de a seta variabile și secrete.
- O mașină offline cu Windows și .NET SDK în versiunea din `<W>/global.json`, pentru chei și licențe.
- Deciziile și cumpărăturile din secțiunea 9.

## 1. O singură dată: perechea de chei de licență

Pe mașina offline, din `<W>`. Mai jos, `LogAnalyzer.KeyGen` se poate înlocui cu `dotnet run --project LogAnalyzer.KeyGen --`.

```powershell
LogAnalyzer.KeyGen license-keygen E:\chei\licenta.key E:\chei\licenta-publica.txt --passphrase
```

- Cu `--passphrase` cheia privată se poate muta și restaura. Fără opțiune, este criptată DPAPI pentru contul Windows curent și **nu se poate folosi din alt cont sau de pe alt calculator**. Nu folosiți `--plain`.
- Comanda nu suprascrie o cheie și nu scrie cheia într-un depozit git.
- **Cheia privată** rămâne offline, cu o copie de siguranță. Parola se păstrează separat. Dacă o pierdeți, nu mai puteți emite licențe pentru pachetele livrate.
- **Cheia publică** este o singură linie. Ea poate fi publică.

## 2. Variabile de depozit GitHub

În setările depozitului, la variabile (nu la secrete):

| Variabilă | Ce conține | Fără ea |
|---|---|---|
| `LOGANALYZER_LICENSE_PUBLIC_KEYS` | cheia publică de licență (base64); mai multe chei pe linii separate sau cu `;` | pachetul refuză orice licență; o etichetă de versiune eșuează |
| `LOGANALYZER_EDITION_POLICY_PUBLIC_KEY` | cheia publică a politicii de stație (secțiunea 8) | Arhipelag și Continent nu acceptă nicio politică semnată; Continent rămâne în mod izolat |
| `LOGANALYZER_SUPPORT_CONTACT` | contactul de suport încorporat la construire | pachetul nu are contactul dumneavoastră |

Pentru construire locală, cheile publice de licență se pun în `<W>/LogAnalyzer.Core/Licensing/license-public-keys.txt` (fișierul se creează).

## 3. Semnarea codului (opțională, dar recomandată)

1. Obțineți un certificat de semnare a codului pe numele furnizorului (fișier PFX).
2. În depozit adăugați:
   - secretul `LOGANALYZER_SIGN_PFX_BASE64` (PFX codificat Base64);
   - secretul `LOGANALYZER_SIGN_PFX_PASSWORD`;
   - variabila `LOGANALYZER_TIMESTAMP_URL` (serviciul de marcare temporală RFC 3161 al emitentului).
3. CI semnează numai dacă există secretele. Cu secrete, dar fără variabila de marcare temporală, construirea eșuează. Fără secrete, pachetul este nesemnat.

## 4. Eticheta de versiune și poarta de lansare

Eticheta `loganalyzer-v1.0.0` rulează poarta în mod **enforce**: fiecare punct trebuie să fie `PASS` sau `WAIVED`. Dacă poarta eșuează, pachetele nu se mai construiesc.

Punctele `real_corpus` și `differential` nu rulează în CI. Pentru ca eticheta să treacă, aveți nevoie de o derogare semnată pentru versiunea 1.0.0. Numai aceste două puncte pot fi derogate. Depozitul conține o cheie publică de derogare (`release-gate/waiver-signer-public-key.b64`), dar nicio derogare pentru 1.0.0.

```powershell
cd 02_PRODUCT/projects/workspaces/loganalyzer-dfir
# numai dacă NU dețineți cheia privată pereche a cheii publice din release-gate/
pwsh release-gate/Sign-ReleaseWaiver.ps1 -NewKeyPair -KeyDir $HOME\.loganalyzer-waiver
copy $HOME\.loganalyzer-waiver\waiver-signer-public-key.b64 release-gate\
# pentru versiune
pwsh release-gate/Sign-ReleaseWaiver.ps1 -Version 1.0.0 -Waives real_corpus,differential -Signer owner `
     -Reason "<motivul real, cel puțin 20 de caractere>" `
     -PrivateKeyPath $HOME\.loganalyzer-waiver\waiver-signer-private-key.pkcs8.b64
```

Derogarea (și cheia publică, dacă s-a schimbat) se comit înainte de etichetă. Cheia privată nu se pune în depozit. Apoi:

```powershell
git tag loganalyzer-v1.0.0
git push origin loganalyzer-v1.0.0
```

Separat, puteți verifica pe corpusul real, local, pe Windows. Această rulare nu schimbă rezultatul din CI:

```powershell
pwsh release-gate/Invoke-ReleaseGate.ps1 -Mode Enforce -Version 1.0.0 -RunTests -CorpusRoot D:\corpus\caz -RunDifferential
```

## 5. Pachetele

CI (`.github/workflows/loganalyzer-dfir-build.yml`) produce pentru fiecare modul o arhivă și amprenta ei:

| Modul | Arhivă |
|---|---|
| Insula | `LogAnalyzer-Standalone-1.0.0-win-x64.zip` + `.sha256` |
| Arhipelag | `LogAnalyzer-Retea-1.0.0-win-x64.zip` + `.sha256` |
| Continent | `LogAnalyzer-Internet-1.0.0-win-x64.zip` + `.sha256` |

Listă de verificare înainte de trimitere:
- [ ] CI verde pentru etichetă; raportul porții arată READY.
- [ ] Arhiva și `.sha256` corespund (`Get-FileHash -Algorithm SHA256`).
- [ ] În arhivă: `SHA256SUMS`, SBOM, `Instaleaza.cmd`, `Dezinstaleaza.cmd`, `LICENTA.html`, `THIRD_PARTY_NOTICES.md`, `docs/` (numai pagini `.html`, care se deschid cu dublu clic).
- [ ] `LICENTA.html` nu mai conține câmpuri între paranteze drepte și a fost revizuit de jurist (textul se completează în `docs/vanzare/LICENTA_UTILIZATOR_FINAL.md`, înainte de construire).
- [ ] Niciun `license.lic`, nicio cheie privată și niciun instrument de emitere.
- [ ] Dacă semnați: `Get-AuthenticodeSignature` dă `Valid` pe program.
- [ ] Instalare, activare cu o licență de probă și autotest pe o mașină curată.
- [ ] Amprenta arhivei trimisă clientului și pe altă cale.

## 6. Emiterea unei licențe

Clientul trimite `cerere_licenta_<HWID>.json`.

### Cu interfața grafică (`LogAnalyzer.LicenseManager`)

`dotnet run --project LogAnalyzer.LicenseManager`

1. „Încarcă cerere…” (completează Hardware ID și modulul).
2. Completați „Client / stație”, „Titular”, „Drepturi”.
3. La „Valabilitate” alegeți „Probă 30 de zile”, „1 an”, „2 ani” sau „Până la:”.
4. La „Cheie privată licență” apăsați „Alege…” și scrieți parola.
5. „Generează licența”, apoi „Salvează license.lic…” sau „Copiază”.

După generare, câmpurile clientului se golesc. Mesajul de stare arată amprenta cheii folosite și avertizează dacă această cheie nu este printre cele compilate în Managerul Licențe (deci nici în aplicația construită din aceleași surse), dacă nu este compilată nicio cheie sau dacă data calculatorului este înaintea ultimei licențe din registru.

**Data emiterii.** Fiecare licență nouă conține data emiterii (UTC), luată din ceasul calculatorului vânzătorului: verificați-l. Stația refuză activarea dacă data ei este cu mai mult de o zi înaintea datei emiterii. O versiune a aplicației construită înainte de introducerea datei emiterii refuză licențele noi ca nevalide: livrați aplicația și instrumentele din aceleași surse.

Licența este verificată cu logica aplicației și trecută în registrul `%APPDATA%\LogAnalyzer\LicenseManager\issued_licenses.csv`. Faceți copie acestui registru.

### Din consolă

```powershell
LogAnalyzer.KeyGen license-sign E:\chei\licenta.key --hardware-id A1B2C3D4E5F67890 --expires 2027-12-31 --module insula --holder "Denumirea clientului" --out license.lic
```

| Opțiune | Sens |
|---|---|
| `--hardware-id` | 16 caractere hexazecimale, din cerere |
| `--expires` | `AAAA-LL-ZZ`; licența ține toată ziua (UTC) |
| `--module` | obligatoriu: `insula`, `arhipelag` sau `continent` |
| `--holder` | obligatoriu: titularul, 1–120 de caractere |
| `--feature <nume>` | se repetă; fără el se dau capabilitățile implicite ale modulului |
| `--id` | identificator propriu al licenței (opțional) |
| `--out` | scrie și un fișier |

Capabilități: `control.station`, `case.local`, `report.pv`, `registers` (toate modulele); `collect.lan`, `auth.ad`, `response.host` (Arhipelag, Continent). `intel.online` și `update.online` sunt rezervate, fără funcție în 1.0; nu se emit implicit.

Consola nu scrie în registrul de licențe emise: notați singur.

**Licență de probă:** o licență obișnuită cu expirare scurtă (de exemplu 30 de zile). O licență emisă nu poate fi retrasă de la distanță.

## 7. Reînnoire și reemitere

- **Reînnoire:** emiteți o licență nouă, cu aceeași cerere (același Hardware ID). Clientul o importă din „Despre și licență” → „Licență nouă / reînnoire”.
- **Client al cărui ceas a fost cândva dat înainte:** licența folosită deja pe stație rămâne refuzată ca expirată (altfel ar putea fi redeschisă oricând prin mutarea ceasului). Clientul corectează ceasul, apoi îi emiteți o licență **nouă**, obișnuită: aplicația o măsoară de la data emiterii ei. Același fișier trimis din nou nu ajută, iar data de pe calculatorul dumneavoastră trebuie să fie corectă, fiindcă se scrie în licență.
- **Schimbare de procesor, placă de bază sau calculator:** cereți o cerere nouă.
- **Licențe vechi:** `LA1` (fără modul) este acceptată numai de Insula. Instrumentele emit numai `LA2`.
- **Stații cu serie generică a plăcii de bază:** Hardware ID-ul folosește identificatorul SMBIOS. O licență emisă de o versiune anterioară pentru o astfel de stație trebuie reemisă.

## 8. Politica de stație (rețea în Continent)

Fără ea, Continent rămâne în mod izolat. Cheia politicii este **alta** decât cheia de licență.

```powershell
# o singură dată
pwsh release-gate/Sign-EditionPolicy.ps1 -NewKeyPair -KeyDir $HOME\.loganalyzer-policy
# pentru fiecare client
pwsh release-gate/Sign-EditionPolicy.ps1 -Mode connected -Version 1 -NotBefore 2027-01-01 -Audience NUME-STATIE -Signer owner `
     -PrivateKeyPath $HOME\.loganalyzer-policy\policy-signer-private-key.pkcs8.b64 -Out .\LogAnalyzer.policy
```

Cheia publică (`edition-policy-public-key.b64`) se pune în variabila `LOGANALYZER_EDITION_POLICY_PUBLIC_KEY` sau se comite ca `LogAnalyzer.App/Edition/Unclassified/edition-policy-public-key.b64`, apoi se reconstruiește. `-Audience` este numele calculatorului sau `*`. O politică nouă are `-Version` mai mare. Opțional: `-NotAfter`, `-Role control|csirt`. Clientul o pune în `%ProgramData%\LogAnalyzer\`.

## 9. Ce trebuie să decideți sau să cumpărați

| Punct | De ce contează |
|---|---|
| Certificat de semnare a codului (cumpărare) | Fără el clientul verifică numai integritatea și poate vedea avertismentul SmartScreen. |
| Licența QuestPDF (verificare sau cumpărare) | Licența „Community” nu este permisă entităților publice, societăților listate și organizațiilor cu venit anual de cel puțin 1.000.000 USD. Altfel: licență plătită, înainte de folosire în producție. Vedeți `THIRD_PARTY_NOTICES.md`. |
| Revizuirea de către jurist a `LICENTA_UTILIZATOR_FINAL.md` | Este un proiect, cu câmpuri necompletate. |
| Cheia de licență de producție | Fără ea pachetele nu acceptă nicio licență. |
| Cheia politicii de stație | Fără ea Continent nu are funcții de rețea. |
| Rularea pe corpusul real | Validarea criminalistică nu este făcută de CI. |
| Registrul de constatări | `release-gate/findings-register.json` a fost pregătit pentru o versiune de demonstrație; se revede înainte de vânzare unei instituții. |

## 10. Ce nu pleacă niciodată de pe calculatorul vânzătorului

- cheia privată de licență și parola ei;
- cheia privată a politicii de stație;
- cheia privată de derogare;
- cheia privată a pachetelor de date (`datapack-keygen` o scrie criptată, cu DPAPI sau `--passphrase`);
- certificatul PFX și parola lui (în afara secretelor GitHub);
- `LogAnalyzer.LicenseManager`, `LogAnalyzer.KeyGen`, `Generate-LicenseKey.ps1`;
- registrul de licențe emise.
