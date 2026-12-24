# Ghid pentru furnizor — de la zero până la livrare

Intern. Nu se livrează clienților. `<W>` este folderul `02_PRODUCT/projects/workspaces/loganalyzer-dfir`.
Pași, în ordine: 1. chei · 2. variabile de depozit · 3. semnare · 4. etichetă de versiune · 5. pachete · 6. licențe · 7. reînnoire.

Alte trei pagini, tot interne: lista de lansare, de bifat în ordine (`LISTA_DE_LANSARE.md`), [ce hotărâți și ce completați înainte de vânzare](DE_COMPLETAT_DE_FURNIZOR.md) (contractul, Anexa de comandă, data de sfârșit a suportului) și [procedura pentru vulnerabilități](PROCEDURA_VULNERABILITATI.md) (primul termen legal este de 24 de ore).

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
| `LOGANALYZER_LICENSE_PUBLIC_KEYS` | numai dacă pachetele trebuie construite cu altă cheie decât cea din depozit: cheia publică de licență (base64); mai multe chei pe linii separate sau cu `;` | se folosește cheia din `LogAnalyzer.Core/Licensing/license-public-keys.txt` |
| `LOGANALYZER_EDITION_POLICY_PUBLIC_KEY` | cheia publică a politicii de stație (secțiunea 8) | Arhipelag și Continent nu acceptă nicio politică semnată; în Continent funcțiile de rețea rămân oprite |
| `LOGANALYZER_SUPPORT_CONTACT` | contactul de suport încorporat la construire: apare în „Despre și licență”, iar pagina „Raportarea unei vulnerabilități” din pachet trimite la el. Un singur rând, cel mult 200 de caractere | programul nu arată niciun contact; CI dă numai un avertisment. **Pentru pachetul de vânzare este obligatorie** |

Cheia publică de licență este în depozit, în `<W>/LogAnalyzer.Core/Licensing/license-public-keys.txt`, și intră în orice pachet construit, local sau în CI. Un pachet acceptă numai licențele semnate cu perechea ei privată. Verificați perechea înainte de prima livrare: emiteți o licență de probă cu Manager Licențe (secțiunea 6). Mesajul de după „Generează licența” spune dacă aplicația acceptă cheia. La schimbarea cheii adăugați linia nouă lângă cea veche; licențele emise cu o cheie scoasă din fișier nu mai sunt acceptate de pachetele noi. Fără nicio cheie, pachetul refuză orice licență, iar o etichetă de versiune eșuează.

## 3. Semnarea codului (opțională, dar recomandată)

Din 1 iunie 2023, regulile CA/Browser Forum cer ca cheia privată a unui certificat de semnare a codului recunoscut public să fie generată și păstrată în hardware certificat (token USB, HSM sau un serviciu de semnare în cloud). O autoritate publică de certificare nu mai livrează deci un fișier PFX cu cheia. Aveți două căi:

| | A. Certificat de la o autoritate publică | B. Certificat de la o autoritate proprie |
|---|---|---|
| Unde stă cheia | în token, HSM sau serviciu de semnare în cloud | într-un fișier PFX |
| CI din depozit | **nu poate semna** așa cum este: primește numai un PFX | semnează |
| La client | Windows recunoaște editorul, dacă stația are certificatul rădăcină public | Windows nu recunoaște editorul; clientul compară amprenta |

**A. Autoritate publică.** În depozit nu există integrare cu un serviciu de semnare în cloud sau cu un token. Fie adăugați integrarea în workflow, cu uneltele furnizorului de semnare (o modificare de cod, de revizuit), fie construiți și semnați pachetele pe calculatorul la care este tokenul. Pentru a doua variantă depozitul nu are un script care să refacă toți pașii din CI, iar ea nu a fost încercată.

**B. Autoritate proprie.** Certificatul trebuie să aibă utilizarea „code signing” și cheie privată; PFX-ul trebuie să conțină exact un certificat cu cheie privată. CI ia secretele de semnare numai la o etichetă `loganalyzer-v*`, din mediul protejat `loganalyzer-release`. Pregătiți-l o singură dată, la Settings → Environments → New environment:

1. Numele: `loganalyzer-release`. Bifați „Required reviewers” și treceți contul dumneavoastră: fără aprobarea dumneavoastră nicio rulare nu ajunge la secrete.
2. La „Deployment branches and tags” alegeți „Selected branches and tags” și adăugați regula de etichetă `loganalyzer-v*`.
3. În acest mediu, nu la secretele depozitului, puneți `LOGANALYZER_SIGN_PFX_BASE64` (PFX codificat Base64) și `LOGANALYZER_SIGN_PFX_PASSWORD`.
4. Variabila `LOGANALYZER_TIMESTAMP_URL` (un serviciu de marcare temporală RFC 3161) se pune la variabilele depozitului.

Dacă nu semnați, creați mediul la fel, fără secrete, sau lăsați GitHub să îl creeze gol la prima etichetă; pachetul iese nesemnat.

CI semnează numai dacă există secretele. Cu secrete, dar fără variabila de marcare temporală, construirea eșuează. Fără secrete, pachetul este nesemnat. După semnare, CI cere pentru fiecare fișier semnat exact amprenta certificatului, marca temporală și un conținut nemodificat; un lanț care nu este de încredere pe mașina de construire este acceptat și apare ca avertisment.

Ce vede clientul în varianta B: Windows poate afișa „Editor necunoscut” la cererea de drepturi de administrator și un avertisment SmartScreen; `Get-AuthenticodeSignature` dă `UnknownError`; programul pornește și spune că lanțul certificatului nu este instalat pe stație. Editorul este dovedit numai de amprentă, deci trimiteți-o **pe altă cale** decât arhiva. Clientul nu trebuie să importe certificatul dumneavoastră rădăcină.

## 4. Eticheta de versiune și poarta de lansare

Eticheta `loganalyzer-v1.0.0` rulează poarta în mod **enforce**: fiecare punct trebuie să fie `PASS` sau `WAIVED`. Dacă poarta eșuează, pachetele nu se mai construiesc. Numărul din etichetă trebuie să fie versiunea scrisă în program (`ApplicationVersion` din `LogAnalyzer.Dfir.Core/Model/CaseInfo.cs`, aceeași cu `<Version>` din `Directory.Build.props`); altfel poarta eșuează.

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

Tot CI face arhiva demonstrației, `LogAnalyzer-demonstratie-date-sintetice-1.0.0.zip` + `.sha256`, **numai pentru vânzător** ([ghidul de demonstrație](GHID_DEMONSTRATIE.md)). Nu se dă clientului.

Listă de verificare înainte de trimitere:
- [ ] CI verde pentru etichetă; raportul porții arată `RELEASE READY`, nu `NOT READY`.
- [ ] Arhiva și `.sha256` corespund (`Get-FileHash -Algorithm SHA256`).
- [ ] În arhivă: programul modulului, `LogAnalyzer.Motor.exe`, `SHA256SUMS` (dacă semnați, și `SHA256SUMS.p7s`), SBOM (`.cdx.json`), `Instaleaza.cmd`, `Dezinstaleaza.cmd`, `LICENTA.html`, `THIRD_PARTY_NOTICES.md`, folderul `third-party-licenses/`, `docs/` (numai pagini `.html`, care se deschid cu dublu clic).
- [ ] `LICENTA.html` a fost revizuit de jurist (textul este în `docs/vanzare/LICENTA_UTILIZATOR_FINAL.md`; o schimbare cere reconstruirea). Pagina nu spune că ar fi un proiect, deci verificați aici.
- [ ] Anexa de comandă este semnată și are **data de sfârșit a suportului** și persoana clientului pentru anunțuri de securitate ([modelul](DE_COMPLETAT_DE_FURNIZOR.md)).
- [ ] „Despre și licență” arată contactul de suport.
- [ ] Niciun `license.lic`, nicio cheie privată și niciun instrument de emitere.
- [ ] Dacă semnați: `Get-AuthenticodeSignature` pe program arată amprenta certificatului dumneavoastră, cu `Status` egal cu `Valid` (autoritate publică) sau `UnknownError` (autoritate proprie), și amprenta certificatului a fost trimisă clientului pe altă cale.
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
| `--feature <nume>` | se repetă; fără el se dau drepturile implicite ale modulului |
| `--id` | identificator propriu al licenței (opțional) |
| `--out` | scrie și un fișier |

Drepturi (în contract, „capabilități”): `control.station`, `case.local`, `report.pv`, `registers` (toate modulele); `collect.lan`, `auth.ad`, `response.host` (Arhipelag, Continent). `intel.online` și `update.online` sunt rezervate, fără funcție în 1.0; nu se emit implicit.

Consola nu scrie în registrul de licențe emise: notați singur.

**Licență de probă:** o licență obișnuită cu expirare scurtă (de exemplu 30 de zile). O licență emisă nu poate fi retrasă de la distanță.

**`LogAnalyzer.Motor.exe`, dacă vă întreabă clientul.** Este partea aplicației care citește, la o investigație, jurnalele de evenimente Windows ale cazului; este scrisă în Rust. Un jurnal poate veni de pe o stație compromisă. De aceea este citit într-un proces separat, care nu poate porni alte programe și pe care Windows îl ține izolat, unde stația permite: fără rețea, fără fișierele utilizatorului, fără drepturi de administrator. Unde izolarea nu este posibilă, procesul pornește numai cu drepturi reduse. Pe un calculator cu procesor ARM Windows traduce programul în timp ce rulează, deci acolo nu i se poate interzice codul creat în timpul rulării. Unele înregistrări sunt citite de componenta Windows, în aplicație. Aplicația compară numărul și ora fiecărei înregistrări primite cu jurnalul și nu ia de bun un răspuns care nu se potrivește. Dacă motorul lipsește sau nu este cel din pachet, aplicația nu îl pornește și citește jurnalele cu componenta Windows.

## 7. Reînnoire și reemitere

**Suportul.** Corecțiile pentru 1.0.0 se dau până la data din Anexa de comandă, dar nu mai puțin decât ține licența (contract, clauza 11). Înainte de o reînnoire comparați noua dată de expirare cu data de sfârșit a suportului: dacă o depășește, prelungiți întâi suportul, printr-o anexă nouă.

- **Reînnoire:** emiteți o licență nouă, cu aceeași cerere (același Hardware ID). Clientul o importă din „Despre și licență” → „Licență nouă / reînnoire”.
- **Client al cărui ceas a fost cândva dat înainte:** licența folosită deja pe stație rămâne refuzată ca expirată (altfel ar putea fi redeschisă oricând prin mutarea ceasului). Clientul corectează ceasul, apoi îi emiteți o licență **nouă**, obișnuită: aplicația o măsoară de la data emiterii ei. Același fișier trimis din nou nu ajută, iar data de pe calculatorul dumneavoastră trebuie să fie corectă, fiindcă se scrie în licență.
- **Schimbare de procesor, placă de bază sau calculator:** cereți o cerere nouă.
- **Licențe vechi:** `LA1` (fără modul) este acceptată numai de Insula. Instrumentele emit numai `LA2`.
- **Stații cu serie generică a plăcii de bază:** Hardware ID-ul folosește identificatorul SMBIOS. O licență emisă de o versiune anterioară pentru o astfel de stație trebuie reemisă.

## 8. Politica de stație (rețea în Continent)

Fără ea, în Continent funcțiile de rețea rămân oprite. Cheia politicii este **alta** decât cheia de licență.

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
| Certificat de semnare a codului (autoritate publică sau proprie; secțiunea 3) | Fără semnătură, clientul verifică numai integritatea. Cu autoritate proprie, Windows nu recunoaște editorul. Un certificat public cere o modificare a construirii. |
| Licența QuestPDF (verificare sau cumpărare) | Licența „Community” nu este permisă entităților publice, societăților listate și organizațiilor cu venit anual de cel puțin 1.000.000 USD. Altfel: licență plătită, înainte de folosire în producție. Vedeți `THIRD_PARTY_NOTICES.md`. |
| Revizuirea de către jurist a `LICENTA_UTILIZATOR_FINAL.md` și a Anexei de comandă | Nu au fost văzute de un jurist. Punctele de confirmat: [aici](DE_COMPLETAT_DE_FURNIZOR.md). |
| Data de sfârșit a suportului pentru 1.0.0 | Vă obligă la corecții până atunci; se scrie în fiecare Anexă de comandă. |
| Cheia de licență de producție | Fără ea pachetele nu acceptă nicio licență. |
| Cheia politicii de stație | Fără ea Continent nu are funcții de rețea. |
| Rularea pe corpusul real | Validarea criminalistică nu este făcută de CI. |
| Registrul de constatări | `release-gate/findings-register.json` a fost pregătit pentru o versiune de demonstrație; se revede înainte de vânzare unei instituții. |

## 10. Ce nu pleacă niciodată de pe calculatorul vânzătorului

- cheia privată de licență și parola ei;
- cheia privată a politicii de stație;
- cheia privată de derogare;
- cheia privată a pachetelor de date (`datapack-keygen` o scrie criptată, cu DPAPI sau `--passphrase`);
- certificatul PFX și parola lui (în afara secretelor GitHub) sau tokenul de semnare;
- `LogAnalyzer.LicenseManager`, `LogAnalyzer.KeyGen`, `Generate-LicenseKey.ps1`;
- registrul de licențe emise, Anexele de comandă și dosarele de vulnerabilități.
