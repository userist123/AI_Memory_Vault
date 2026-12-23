# LogAnalyzer 1.1.0 — ghid de instalare și activare

Pentru operator și pentru administratorul stației. Textele în ghilimele „…” sunt cele de pe ecran.

## 1. Ce primiți

Un pachet pentru un singur modul, o arhivă `LogAnalyzer-<Ediție>-1.1.0-win-x64.zip`, și lângă ea fișierul `.sha256`.

| Modul (pe ecran și în rapoarte) | Ediție (numele din pachet) | Program | Pentru |
|---|---|---|---|
| „Insula — Stație izolată” | Standalone | `LogAnalyzer.Standalone.exe` | calculator izolat, fără rețea |
| „Arhipelag — Rețea izolată” | Rețea air-gap (`Retea`) | `LogAnalyzer.Retea.exe` | rețea închisă, fără internet |
| „Continent — Rețea conectată” | Internet | `LogAnalyzer.Internet.exe` | stații conectate |

În arhivă: aplicația (programul din tabel, `LogAnalyzer.Motor.exe` și fișierele lor), `VERSIUNE.txt` (versiunea pachetului), `SHA256SUMS`, semnătura `SHA256SUMS.p7s` (numai la versiunile semnate), `Install-LogAnalyzer.ps1` cu scripturile lui, lista componentelor software (SBOM, fișierul `.cdx.json`), `Instaleaza.cmd`, `Dezinstaleaza.cmd`, `LICENTA.html` (contractul), `THIRD_PARTY_NOTICES.md` și folderul `third-party-licenses/` (componentele altora și licențele lor) și folderul `docs/`. În `docs/` sunt: ghidul de utilizare (`GHID_DE_UTILIZARE.html`), acest ghid (`GHID_DE_INSTALARE_SI_ACTIVARE.html`), notele de lansare (`NOTE_DE_LANSARE.html`), anexa verificărilor și a codurilor (`ANEXA_VERIFICARI_SI_CODURI.html`), anexa regulilor de detecție (`ANEXA_REGULI_DE_DETECTIE.html`), pagina „Raportarea unei vulnerabilități” (`RAPORTAREA_UNEI_VULNERABILITATI.html`) și declarația de accesibilitate (`DECLARATIE_DE_ACCESIBILITATE.html`). Fișierele `.html` se deschid cu dublu clic, în browser, și se citesc fără rețea.

**Ce este `LogAnalyzer.Motor.exe`.** Este partea aplicației care citește, la o investigație, jurnalele de evenimente Windows ale cazului; o pornește numai aplicația, nu dumneavoastră. Un jurnal poate veni de pe o stație compromisă, de aceea este citit într-un proces separat, pe care Windows îl ține izolat: fără rețea, fără fișierele dumneavoastră, fără drepturile de administrator și fără să poată porni alte programe. Protecția are trei limite:

- dacă stația nu permite izolarea, procesul pornește numai cu drepturi reduse și poate citi fișierele pe care le poate citi contul. Verificarea opțională de la sfârșitul secțiunii 4 spune care dintre cele două este;
- unele înregistrări, sau tot jurnalul când motorul nu îl poate citi, sunt citite de componenta Windows, în aplicație. Numărul și ora fiecărei înregistrări întoarse de motor sunt comparate cu jurnalul; la prima diferență, restul este citit de componenta Windows;
- pe un calculator cu procesor ARM, Windows traduce motorul în timp ce rulează, deci acolo nu i se poate interzice codul creat în timpul rulării. Celelalte protecții rămân.

## 2. Cerințe

- Windows pe 64 de biți. Pachetul este făcut pentru procesoare x64 (Intel, AMD). Pe un procesor ARM rulează prin traducerea făcută de Windows 11, mai încet. Ținta declarată: Windows 11 (23H2, 24H2, 25H2), Windows 10 LTSC 2019 / 2021, Windows Server 2022 / 2025 cu interfață grafică. Ținta extinsă, fără garanție: Windows Server 2016 / 2019, Windows 10 22H2 și LTSB 2016.
- Versiunile din listă **nu au fost verificate pe rând în laborator**. Testele automate și proba completă a programului (instalare, activare, control, investigație, rapoarte) rulează pe o mașină virtuală cu Windows Server 2025; pentru modulul Insula, activarea, controlul, investigația și rapoartele au fost probate și pe Windows 11 (25H2, procesor ARM). Încercați programul pe o stație de același fel cu ale dumneavoastră înainte să vă bazați pe el.
- Pentru o licență de probă: faceți pașii din secțiunea 5 și trimiteți cererea furnizorului. Aplicația nu pornește fără licență.
- Nu trebuie instalat .NET: pachetul îl conține.
- Drepturi de administrator, la instalare și la fiecare pornire (Windows le cere singur).
- **Conturi.** Numai administratorul principal se poate autentifica cu parolă. Orice alt utilizator are nevoie de un smart card cu certificat emis de o autoritate de certificare, de un cititor și de programul cardului (de exemplu SafeNet). Vedeți secțiunea 11.

## 3. Verificați pachetul înainte de instalare

**De la furnizor, pe altă cale decât suportul cu arhiva** (hârtie, proces-verbal, telefon), cereți:

- amprenta SHA-256 a arhivei (64 de caractere);
- dacă versiunea este semnată: amprenta certificatului de semnare (40 de caractere, numită și „Thumbprint”).

Valorile aflate lângă arhivă, pe același suport, nu dovedesc nimic: cine schimbă arhiva le poate schimba și pe ele.

**Cum deschideți PowerShell.** Meniul Start, scrieți `PowerShell`, apăsați „Windows PowerShell”. Apoi mergeți în folderul cu arhiva (înlocuiți `E:\livrare` cu folderul dumneavoastră):

```powershell
cd "E:\livrare"
```

1. Comparați arhiva cu amprenta primită. Lipiți amprenta între ghilimelele din dreapta și înlocuiți `Standalone` cu ediția dumneavoastră. Răspunsul trebuie să fie `True`. La `False`, nu instalați.

```powershell
(Get-FileHash -Algorithm SHA256 .\LogAnalyzer-Standalone-1.1.0-win-x64.zip).Hash -eq "LIPIȚI-AMPRENTA-PRIMITĂ"
```

2. Extrageți arhiva într-un folder gol (clic dreapta, „Extract All…” / „Extragere totală…”). În PowerShell intrați în folderul extras, cu `cd`.
3. Numai la versiunile semnate: verificați semnătura scripturilor de instalare și a programului **înainte** de a rula ceva din pachet. Înlocuiți `Standalone` cu ediția dumneavoastră (`Retea` sau `Internet`).

```powershell
Get-AuthenticodeSignature .\Install-LogAnalyzer.ps1, .\LogAnalyzer.Installer.psm1, .\LogAnalyzer.Standalone.exe | Format-List Path, Status, @{n='Amprenta';e={$_.SignerCertificate.Thumbprint}}
```

   La toate trei, `Amprenta` trebuie să fie cea primită de la furnizor. `Status` este `Valid` sau, când Windows nu poate confirma lanțul certificatului, `UnknownError` (vedeți „Stație fără certificatul rădăcină”). `HashMismatch`, `NotSigned`, alt `Status` sau altă amprentă: nu instalați.

**Ce dovedește fiecare verificare.**

- Instalatorul compară fiecare fișier extras cu `SHA256SUMS`. Singură, această comparație arată că fișierele nu sunt stricate, **nu** cine le-a făcut.
- `SHA256SUMS.p7s` este semnătura furnizorului peste `SHA256SUMS`. Cu `-ExpectedThumbprint` (secțiunea 4), instalatorul cere ca ea să fie a certificatului cu amprenta dată; atunci toate fișierele listate sunt cele semnate de furnizor. Nu se verifică lanțul de încredere și revocarea certificatului: contează amprenta.
- Instalatorul face parte din pachet. Un pachet modificat poate conține un instalator modificat, care să afișeze orice. De aceea pașii 1 și 3 se fac înainte, cu uneltele din Windows.
- O semnătură validă nu spune că pachetul este cel mai nou: un pachet vechi, întreg, al aceluiași furnizor se verifică la fel. Comparați versiunea din `VERSIUNE.txt` cu cea pe care o așteptați.

**Fără semnătură digitală** rămâne numai comparația de la pasul 1. Luați arhiva numai de la furnizor.

Dacă arhiva a ajuns prin descărcare, Windows poate afișa un avertisment (SmartScreen sau „fișier din internet”) la pornirea scripturilor din pachet, iar la cererea de drepturi de administrator poate scrie „Editor necunoscut”. Avertismentul nu înlocuiește verificările de mai sus și nici nu le anulează.

## 4. Instalare, actualizare, dezinstalare

### Instalare

Varianta simplă: în folderul extras, clic dreapta pe `Instaleaza.cmd`, apoi „Executare ca administrator”.

Varianta cu verificarea semnăturii (recomandată la versiunile semnate): Meniul Start, scrieți `cmd`, clic dreapta pe „Command Prompt”, „Executare ca administrator”. Apoi (folderul și amprenta sunt exemple):

```bat
cd /d "E:\livrare\pachet"
Instaleaza.cmd -ExpectedThumbprint "0123456789ABCDEF0123456789ABCDEF01234567"
```

Ca să vedeți ce s-ar întâmpla, fără nicio modificare: `Instaleaza.cmd -WhatIf`.

Instalatorul:

1. verifică fiecare fișier după `SHA256SUMS` și, dacă există, semnătura `SHA256SUMS.p7s`;
2. copiază în `%ProgramFiles%\LogAnalyzer\LogAnalyzer.<Ediție>` (de exemplu `LogAnalyzer.Standalone`) și verifică din nou copia;
3. **probează versiunea nouă pe această stație** (`--self-test`, fără ferestre, cel mult 5 minute). Dacă proba nu reușește, nu instalează nimic, iar versiunea existentă rămâne;
4. la prima instalare creează `%ProgramData%\LogAnalyzer`, la care au acces numai Administratorii și SYSTEM (conturile standard nu îl pot nici citi, vedeți secțiunea 11).

Dacă nu dați `-ExpectedThumbprint` și pachetul este semnat, instalatorul afișează semnatarul și amprenta. **Comparați-le dumneavoastră** cu amprenta primită.

Nu rulați aplicația dintr-un folder în care orice utilizator poate scrie (Descărcări, stick USB). La pornirea ca administrator, aplicația refuză un astfel de folder.

### Actualizare

Faceți întâi copia de siguranță (secțiunea 10). Închideți aplicația și rulați `Instaleaza.cmd` din pachetul nou, la fel ca la instalare. Fișierul `license.lic` se păstrează. Fișierele modificate de dumneavoastră care nu se reiau sunt copiate în `%ProgramFiles%\LogAnalyzer\_Pastrate\LogAnalyzer.<Ediție>\`, într-un folder cu data și ora. Aplicația nu se actualizează singură și nu anunță singură o versiune nouă.

**Până când primiți corecții.** Corecțiile pentru versiunea 1.1.0 se dau până la data de sfârșit a suportului, scrisă în Anexa de comandă a contractului (`LICENTA.html`, clauza 11), dar nu mai puțin decât ține licența cumpărată. După această dată programul nu se oprește: merge cât este valabilă licența, apoi în mod doar citire, dar o problemă de securitate găsită mai târziu poate rămâne necorectată. O licență de probă nu cuprinde suport. Dacă găsiți o problemă de securitate: [raportarea unei vulnerabilități](RAPORTAREA_UNEI_VULNERABILITATI.md).

### Revenire la o versiune mai veche

O versiune mai veche decât cea instalată este refuzată. Dacă o vreți intenționat, faceți copia de siguranță, apoi, din folderul pachetului vechi:

```bat
Instaleaza.cmd -AllowDowngrade
```

Datele scrise de versiunea mai nouă pot să nu fie citite de cea veche. Aceeași versiune se poate reinstala fără parametri.

### Sărirea probei

`Instaleaza.cmd -SkipSelfTest` instalează fără probă și afișează un avertisment. Folosiți-l numai la cererea furnizorului: o versiune care nu pornește o poate înlocui astfel pe cea care mergea.

### Stație fără certificatul rădăcină (de obicei izolată)

La o versiune semnată, Windows de pe stație poate să nu aibă certificatul rădăcină al semnatarului: o stație izolată sau un furnizor cu autoritate proprie de certificare. Este o situație obișnuită:

- `Get-AuthenticodeSignature` dă `UnknownError`;
- instalatorul scrie „Windows nu a putut confirma lanțul certificatului (lipsă, expirat sau revocat)”, urmat de răspunsul Windows, și continuă;
- Windows poate afișa „Editor necunoscut” la cererea de drepturi de administrator;
- programul pornește. La „Semnătura programului” (fereastra de autentificare și „Despre și licență”) scrie că programul este cel semnat cu certificatul editorului, cu amprenta, și că lanțul de încredere nu este instalat pe stație.

Nu trebuie să importați niciun certificat în Windows. Editorul este dovedit numai de **amprentă**: comparați-o cu cea primită de la furnizor pe altă cale. Aplicația nu verifică revocarea certificatului; dacă furnizorul anunță un certificat compromis, nu mai instalați pachete semnate cu el.

Un program semnat nu pornește dacă fișierul a fost modificat după semnare, este semnat cu alt certificat, nu mai are semnătură sau Windows marchează semnătura ca lipsită de încredere pe stație.

### Când instalatorul refuză

După `EROARE:` apare motivul. La un refuz versiunea instalată rămâne cum era.

| Textul conține | Ce înseamnă și ce faceți |
|---|---|
| „cere drepturi de administrator” | Porniți „Executare ca administrator”. |
| „Pachet modificat”, „Pachet incomplet”, „Pachet refuzat”, „SHA256SUMS: linia” | Pachetul nu mai este cel livrat. Extrageți din nou arhiva într-un folder gol. Dacă se repetă, nu instalați și anunțați furnizorul și responsabilul de securitate. |
| „SHA256SUMS.p7s este semnat cu alt certificat”, „nu corespunde fișierului SHA256SUMS”, „nu este o semnătură”, „exact un semnatar”, „nu conține certificatul” | Semnătura nu este a furnizorului sau nu este pentru acest pachet. Nu instalați; anunțați furnizorul și responsabilul de securitate. |
| „pachetul nu are semnătură (lipsește SHA256SUMS.p7s)” | Ați cerut semnătură, iar pachetul nu este semnat. Verificați că ați primit versiunea semnată. |
| „semnătura executabilului nu corespunde conținutului”, „semnat cu alt certificat”, „iar executabilul nu are semnătură”, „Windows nu acceptă semnătura” | Programul a fost modificat, este semnat de altcineva ori certificatul este respins de stație. Nu instalați. |
| „trebuie să aibă 40 de cifre” | Amprenta dată este incompletă. Copiați-o întreagă, între ghilimele. |
| „Versiunea nouă nu trece proba pe această stație” | Citiți rândurile `FAIL` sau `REFUSED` de deasupra. Cauze obișnuite: o regulă de blocare a programelor (AppLocker, WDAC, antivirus), fișier stricat, semnătură refuzată (rândul `CHECK release-signature: REFUSED`). După remediere reluați; dacă persistă, trimiteți furnizorului textul afișat. |
| „mai veche decât cea instalată”, „nu poate fi comparată” | Vedeți „Revenire la o versiune mai veche”. |
| „rulează” | Închideți aplicația (pentru toți utilizatorii) și reluați. |
| „drepturi nesigure” | Alt cont decât Administratorii și SYSTEM poate scrie în folderul programului. Administratorul stației corectează drepturile. |
| „joncțiune sau o legătură” | Folderul de instalare sau pachetul conține o redirecționare. Nu o urmați; anunțați responsabilul de securitate. |
| „nu poate fi instalat din folderul de instalare” | Mutați pachetul extras în alt loc. |
| „mai multe versiuni vechi rămase” | Au rămas două foldere `.old-…` după întreruperi. Cereți ajutorul furnizorului; nu le ștergeți fără copie. |
| „are numele unei versiuni vechi lăsate de instalator, dar nu poate fi pus la loc” | Un folder `.old-…` din `%ProgramFiles%\LogAnalyzer` este o joncțiune sau poate fi modificat de alte conturi. Nu îl folosiți; anunțați responsabilul de securitate. |

„Atenție: folderul de date … nu este deținut de Administratori…” nu oprește instalarea. Folderul `%ProgramData%\LogAnalyzer` exista deja și poate fi creat de alt cont. Verificați cine l-a creat și ce conține; instalatorul nu îl modifică.

**Întrerupere.** Dacă o actualizare este oprită (Ctrl+C, eroare), instalatorul pune versiunea anterioară la loc. Dacă fereastra a fost închisă sau a căzut curentul, rulați din nou `Instaleaza.cmd`: găsește versiunea anterioară și o pune întâi la loc. Dacă apare „versiunea anterioară nu a putut fi pusă la loc”, mesajul arată folderul în care este: nu îl ștergeți, închideți programul care ține fișierele deschise (de obicei antivirusul) și rulați din nou `Instaleaza.cmd`.

### Dezinstalare

Clic dreapta pe `Dezinstaleaza.cmd` (din folderul programului sau din pachet), „Executare ca administrator”; sau din „Aplicații instalate” din Windows, unde programul se numește „LogAnalyzer (Standalone)”, „LogAnalyzer (Retea)” sau „LogAnalyzer (Internet)”. Cazurile, registrele și jurnalul sigilat **nu se șterg**. `license.lic` și fișierele care nu vin din pachet sunt copiate în `%ProgramFiles%\LogAnalyzer\_Pastrate\LogAnalyzer.<Ediție>\`, într-un folder cu data și ora.

După o instalare întreruptă, folderul programului poate lipsi. Rulați atunci `Dezinstaleaza.cmd` din pachet: resturile lăsate de instalator (`.old-…`, `.staging-…`, `.removing-…`) sunt numite și șterse, după ce `license.lic` este copiat în `_Pastrate`. Un rest care este o joncțiune sau poate fi modificat de alte conturi nu este șters; mesajul îl arată.

**Ce rămâne pe calculator.** Datele dumneavoastră, din tabelul de mai jos. Dacă ele nu mai trebuie, le ștergeți dumneavoastră, după copia de siguranță și după regulile unității.

**Folderul gol al motorului.** Cât timp rulează, aplicația înregistrează în Windows, pentru contul care a pornit-o, un spațiu izolat și gol în care pornește `LogAnalyzer.Motor.exe`: folderul `%LOCALAPPDATA%\Packages\loganalyzer.motor`. Nu conține probe și nici date ale dumneavoastră. Aplicația îl șterge singură la închidere. Dacă a fost oprită forțat (din „Manager de activități” sau la o pană de curent), folderul gol poate rămâne: îl puteți șterge.

| Date | Unde sunt |
|---|---|
| Cazuri | `%LOCALAPPDATA%\LogAnalyzer\Cases`, pentru fiecare cont Windows. Pe un cont standard, este folderul administratorului a cărui parolă s-a scris la pornirea programului |
| Baza de lucru criptată, politicile importate, preferințele | `%LOCALAPPDATA%\LogAnalyzer` |
| Politica stației (dacă există) | `%ProgramData%\LogAnalyzer\LogAnalyzer.policy` |
| Conturile aplicației și jurnalul sigilat de autentificare | `%ProgramData%\LogAnalyzer\auth` (citibil numai de Administratori și SYSTEM) |
| Martorul anti-revenire al jurnalului | `%ProgramFiles%\LogAnalyzer\witness` |
| Registre, profil de proceduri, istoricul monitorului de dispozitive | `%ProgramData%\LogAnalyzer` (`registers`, `profile`, `device_monitor`) |
| Jurnalul de lucru al aplicației și registrul de proveniență | `%ProgramData%\LogAnalyzer\AuditLogs\LogAnalyzer.<Ediție>` (citibil numai de Administratori și SYSTEM) |
| Licența | `license.lic`, lângă program |

**Verificare opțională după instalare.** În PowerShell pornit ca administrator (înlocuiți `Standalone` cu ediția dumneavoastră):

```powershell
Start-Process -FilePath "$env:ProgramFiles\LogAnalyzer\LogAnalyzer.Standalone\LogAnalyzer.Standalone.exe" -ArgumentList '--self-test', "--self-test-out=$env:TEMP\autotest.txt" -Wait
Get-Content "$env:TEMP\autotest.txt"
```

La final trebuie să apară `SELF-TEST PASSED`. Tot aici scrie cum pornește motorul de citire a jurnalelor: „motorul rulează izolat, fără rețea și fără fișierele utilizatorului” sau „motorul rulează cu drepturi reduse; izolarea nu este posibilă aici”, urmat de motiv. Dacă scrie „motorul rapid nu poate fi folosit pe această stație”, jurnalele sunt citite de componenta Windows, în aplicație.

## 5. Activarea licenței (fără internet)

Porniți programul din meniul Start: „LogAnalyzer Standalone” (Insula), „LogAnalyzer Retea” (Arhipelag) sau „LogAnalyzer Internet” (Continent). Windows cere drepturi de administrator: apăsați „Da” (pe un cont standard se cere parola unui administrator Windows).

La prima pornire apare fereastra „Activarea licenței”, cu textul „Programul pornește numai cu o licență semnată pentru această stație.” În stânga, la „Cum se activează”, scrie:

> 1. Salvați cererea de licență pe un suport înregistrat și duceți-o celui care emite licențele (stația nu trimite nimic în rețea).
> 2. Importați fișierul de licență primit sau lipiți licența, apoi apăsați „Verifică și activează”.
>
> Licența este legată de această stație și de acest modul; una emisă pentru alt modul este refuzată.

![Fereastra „Activarea licenței” a modulului „Insula”: „Pasul 1 — Cererea de licență”, cu Hardware ID-ul stației, și „Pasul 2 — Licența primită”, cu locul pentru licență și butonul „Verifică și activează”](imagini/activare.jpg)

**Pasul 1 — Cererea de licență.** Vedeți „Identificatorul acestei stații (Hardware ID)” (16 caractere). Apăsați „Salvează cererea de licență…”. Se scrie fișierul `cerere_licenta_<Hardware ID>.json`. El conține numai: produsul, modulul, Hardware ID-ul și data cererii. Nu conține nume de utilizator sau de stație. Butonul „Copiază” copiază doar Hardware ID-ul.

**Între pași.** Duceți fișierul furnizorului, pe un suport înregistrat. Furnizorul vă dă licența (un text care începe cu `LA2.`).

**Pasul 2 — Licența primită.** Apăsați „Importă fișierul de licență…” (fișier `.lic` sau `.txt`), sau lipiți licența întreagă și apăsați „Verifică și activează”. La reușită apare: „Licența a fost verificată și activată pentru această stație.”

Licența primită se **importă din această fereastră** (sau din „Despre și licență”); nu o copiați de mână peste `license.lic`.

**Ceasul și data emiterii.** Puneți data și ora corecte înainte de activare. Activarea este refuzată dacă data stației este cu mai mult de o zi înaintea datei la care a fost emisă licența; mesajul arată ambele date.

Dacă o licență salvată nu este acceptată la pornire, fereastra de activare spune motivul.

## 6. Prima pornire

1. După activare, aplicația cere **crearea administratorului principal**. Citiți „Notificare de utilizare” din aceeași fereastră și bifați „Am citit și accept condițiile de utilizare”: butonul de creare este activ numai după bifare.
2. Completați „Cont”, „Nume și prenume”, „Parolă”, „Confirmare parolă”. Parola are cel puțin 14 caractere, diferă de nume și nu este o parolă obișnuită. Apăsați „Creează administratorul principal”.
3. Păstrați parola conform regulilor unității.
4. Ceilalți utilizatori se creează de administrator și folosesc numai card și PIN.
5. Continuați cu [ghidul de utilizare](GHID_DE_UTILIZARE.md).

### Numai pentru „Continent”: politica stației

În modulul Continent, funcțiile de rețea (monitorizarea în timp real, investigația de domeniu și e-mail) rămân blocate până când stația primește o **politică semnată** de la furnizor. Administratorul copiază fișierul `LogAnalyzer.policy` în `%ProgramData%\LogAnalyzer\`, cu comanda din [secțiunea 10](#copie-de-siguranta-si-restaurare) (nu din Explorer), și repornește aplicația. Fără politică validă, ecranul arată „Mod: funcțiile de rețea sunt oprite”.

În Arhipelag funcțiile de rețea internă merg fără politică. Insula nu are funcții de rețea.

## 7. Licență: stare, reînnoire, expirare

**Stare.** Butonul „Despre și licență” din bara de stare arată versiunea, modulul, titularul, expirarea, drepturile, Hardware ID-ul și semnătura fișierului programului. Din aceeași fereastră deschideți ghidul de utilizare („Ghid de utilizare”).

**Reînnoire.** Se poate oricând: „Despre și licență” → „Licență nouă / reînnoire”. După activare aplicația întreabă dacă o închideți acum; paginile și drepturile noi apar după repornire. Cu cel mult 30 de zile înainte de expirare apare textul „Licența expiră în … zile (la …). Cereți din timp o licență nouă.”

**Expirare.** Licența este valabilă toată ziua de expirare (ora UTC). Apoi, dacă este în rest validă (semnătură, stație, modul), fereastra de activare oferă „Continuă în mod doar citire”.

- **Puteți:** deschide cazurile, citi rapoartele și registrele, ridica o izolare pusă de aplicație, dezactiva un cont sau un card, importa o listă de revocare.
- **Nu puteți:** colecta, rula controlul, salva registre, exporta rapoarte noi, izola.
- **Monitorul dispozitivelor merge mai departe:** notează ce se conectează la stație, pentru că o protejează. Numerele de înregistrare ale mediilor nu se mai pot schimba.
- Sus apare „Licență expirată — mod doar citire” cu data și butonul „Reînnoiește licența”.
- Dacă dați ceasul înapoi, expirarea se măsoară față de ultima oră înregistrată de aplicație.
- **Dacă ceasul a fost cândva dat înainte din greșeală**, licența folosită până atunci poate fi refuzată ca expirată, deși data ei nu a trecut. Mesajul arată data stației și data înregistrată. Corectați ceasul și cereți vânzătorului o licență nouă: o licență care nu a mai fost folosită pe stație se măsoară de la data emiterii ei.

## 8. Hardware ID: schimbare de componente sau de calculator

Hardware ID-ul se calculează din procesor și din seria plăcii de bază. Dacă seria plăcii de bază este goală sau generică, se folosește în locul ei identificatorul SMBIOS al calculatorului. Atunci fereastra de activare afișează: „Placa de bază a acestei stații nu raportează un număr de serie propriu, deci Hardware ID-ul este calculat și din identificatorul SMBIOS al calculatorului. Dacă stația a avut o licență emisă de o versiune anterioară, Hardware ID-ul ei s-a schimbat: cereți vânzătorului o licență nouă pentru ID-ul afișat aici.”

Dacă schimbați procesorul, placa de bază sau calculatorul, licența veche este refuzată. Salvați o cerere nouă și cereți o licență nouă. Schimbarea discului sau a memoriei nu intră în calcul.

## 9. Când ceva nu merge

Mesajele de mai jos sunt textul exact al aplicației.

| Mesaj | Ce faceți |
|---|---|
| Licența este validă pentru această stație. | Nimic. |
| Această cheie este din schema veche de licențiere (cheie de 20 de caractere urmată de „\|” și dată). Cheile din schema veche nu mai sunt valabile, pentru că oricine le putea calcula. Trimiteți Hardware ID-ul de mai sus celui care v-a dat licența și cereți o licență nouă, semnată (începe cu „LA2.”). | Salvați cererea de licență și cereți o licență nouă. |
| Licența este în formatul vechi (LA1), care nu indică modulul și este acceptată numai de modulul Insula. Cereți vânzătorului o licență nouă pentru acest modul, pentru Hardware ID-ul afișat mai sus. | Cereți o licență `LA2`. |
| Această versiune a aplicației nu conține nicio cheie publică de licență, deci nu poate accepta nicio licență. Cereți o versiune a aplicației construită cu cheia publică a celui care emite licențele. | Pachetul este greșit. Cereți furnizorului pachetul corect. |
| Semnătura licenței nu este validă: licența a fost modificată sau nu a fost emisă de cel care emite licențele pentru această aplicație. | Importați fișierul primit. Dacă persistă, cereți licența din nou. |
| Licența a fost emisă pentru altă stație (alt Hardware ID). Cereți o licență pentru Hardware ID-ul afișat mai sus. | Trimiteți cererea de pe această stație. Vedeți secțiunea 8. |
| Licența a expirat. Cereți o licență nouă pentru Hardware ID-ul afișat mai sus. | Cereți o licență nouă. Vedeți secțiunea 7. |
| Licența este pentru alt produs. | Cereți o licență pentru LogAnalyzer. |
| Hardware ID-ul acestei stații nu poate fi citit (interogarea WMI a procesorului sau a plăcii de bază a eșuat), deci licența nu poate fi activată sau verificată. Reporniți stația sau serviciul Windows Management Instrumentation și încercați din nou; dacă problema rămâne, contactați administratorul. | Urmați mesajul. |
| Hardware ID-ul acestei stații nu poate fi calculat: nici placa de bază, nici identificatorul SMBIOS al calculatorului nu raportează o valoare care identifică stația (valoare goală sau text generic al producătorului, de exemplu „To be filled by O.E.M.” sau „Default string”); procesorul singur este același pe toate stațiile cu același model. Un astfel de Hardware ID ar fi același pe multe stații, deci licența nu poate fi activată sau verificată. Contactați administratorul sau furnizorul stației. | Contactați furnizorul calculatorului sau al aplicației. |
| Licența este pentru alt modul decât cel al acestui program. Cereți o licență pentru modulul acestui program. | Cereți licența pentru modulul instalat. |
| Licența este pentru modulul X; acest program este modulul Y. (cu numele modulelor) | La fel. |
| Licența conține o capabilitate pe care modulul ei nu o permite, deci nu este acceptată. Cereți o licență nouă celui care o emite. | Cereți o licență nouă. |
| Caseta „Licența” este goală: lipiți în ea licența primită sau folosiți „Importă fișierul de licență…”. | Lipiți licența întreagă sau importați fișierul primit. |
| Textul introdus nu este o licență: o licență începe cu „LA2.” (sau „LA1.”, pentru licențele vechi ale modulului Insula) și se copiază întreagă, exact cum a fost primită. | Lipiți textul întreg sau importați fișierul. |
| Licența este validă, dar fișierul nu a putut fi salvat în … (cu calea și motivul) | Licența este bună. Porniți aplicația ca administrator și verificați drepturile de scriere în folderul ei. Licența veche nu se pierde. |
| Această funcție nu este inclusă în licența acestei stații. | Cereți furnizorului o licență care o include. |
| Licență expirată — mod doar citire (data expirării …). Operațiunea nu a fost executată; cazurile, rapoartele și registrele se pot citi. Cereți o licență nouă pentru Hardware ID-ul stației. | Reînnoiți licența. |
| Nu există o licență verificată în această sesiune; operațiunea nu a fost executată. | Reporniți aplicația și activați licența. |
| Aplicația nu pornește: bibliotecile native din folderul aplicației nu corespund manifestului scris la publicare … | Reinstalați din pachetul original, cu `Instaleaza.cmd`. |
| Aplicația nu pornește ca administrator: folderul ei poate fi modificat și de alte conturi decât Administratorii și SYSTEM … | Instalați cu `Instaleaza.cmd`; nu rulați din Descărcări sau de pe un stick. |
| Aplicația nu pornește: … Nu folosiți această copie; reinstalați din pachetul original al editorului. | Semnătura programului nu trece verificarea. Faceți ce spune mesajul. |
| Baza de lucru locală nu mai poate fi citită. … | Apare de obicei după ce un administrator a resetat parola contului Windows. „Da” pune baza veche deoparte (fișierul primește `.necitibil-` în nume) și pornește cu una nouă; cazurile și registrele nu sunt atinse. Încărcați din nou probele pe care le vizualizați. |
| Lista conturilor există, dar nu poate fi folosită: … | Vedeți secțiunea 11. |
| Un program (de obicei antivirusul) ține deschis un fișier din … (la instalare) | Așteptați: instalatorul reia singur, cel mult un minut. Dacă apoi se oprește, versiunea veche rămâne; reluați instalarea. |

## 10. Copie de siguranță și restaurare

Aplicația nu are o funcție de copie de siguranță a întregului folder de date. O faceți cu uneltele unității sau cu comenzile de mai jos, cu aplicația închisă.

**Puneți fișiere în `%ProgramData%\LogAnalyzer` numai din „Command Prompt” pornit cu „Executare ca administrator”, nu din Explorer.** Cele puse din Explorer rămân ale contului dumneavoastră, iar aplicația le socotește nesigure și se oprește la pornire sau la autentificare.

### Copia

1. În contul Windows din care se lucrează cu aplicația, deschideți „Command Prompt” cu „Executare ca administrator” și dați comenzile de mai jos (`F:\copie` este un exemplu). A doua copiază cazurile acelui cont: repetați-o din fiecare cont Windows care a lucrat. Pe un cont standard, folosiți parola aceluiași administrator ca la pornirea aplicației.

```bat
robocopy "%ProgramData%\LogAnalyzer" "F:\copie\ProgramData" /E /COPY:DAT /R:1 /W:1 /XJ
robocopy "%LOCALAPPDATA%\LogAnalyzer" "F:\copie\%USERNAME%" /E /COPY:DAT /R:1 /W:1 /XJ
```

2. Păstrați și fișierul licenței primit de la vânzător (sau `license.lic` din folderul programului). După reinstalare importați-l din fereastra de activare. Dacă semnați rapoartele, păstrați și cheia de semnare (fișierul `.key`).
3. Păstrați copia criptată și înregistrată: cazurile nu sunt criptate de aplicație.

**Un singur caz** închis sau predat: „Investigație completă (caz)” → „Semnătură, arhivă, partajare” → „Exportă arhiva cazului…” (la nivelul „Simplu” bifați întâi „Arată toate secțiunile”). La export notați „SHA-256 manifest” (este și în fișierul `.zip.sha256` de lângă arhivă). Ca să aduceți cazul înapoi, scrieți amprenta în câmpul de deasupra butonului „Importă arhivă de caz…” și alegeți arhiva; fără amprentă se poate importa numai ca „neverificată”.

### Restaurarea

Instalați întâi programul. Apoi, cu aplicația închisă, pe același calculator și din același cont Windows, în „Command Prompt” pornit cu „Executare ca administrator”:

```bat
robocopy "F:\copie\ProgramData" "%ProgramData%\LogAnalyzer" /E /COPY:DAT /R:1 /W:1 /XJ
robocopy "F:\copie\%USERNAME%" "%LOCALAPPDATA%\LogAnalyzer" /E /COPY:DAT /R:1 /W:1 /XJ
```

Dacă puneți la loc numai lista conturilor sau numai politica semnată a stației (`E:` este un exemplu), dați comanda potrivită și, dacă se cere, confirmați înlocuirea:

```bat
copy "F:\copie\ProgramData\auth\accounts.json" "%ProgramData%\LogAnalyzer\auth\"
copy "E:\LogAnalyzer.policy" "%ProgramData%\LogAnalyzer\"
```

- Baza de lucru este legată de contul Windows, iar cheia jurnalului de autentificare este legată de instalarea Windows. Pe alt calculator sau după reinstalarea Windows ele **nu se pot decripta**. Acolo copiați numai folderele de caz (`Cases`) și creați din nou conturile.
- O copie mai veche a folderului `auth` pusă peste cea curentă poate fi semnalată de martorul anti-revenire.
- Încercați restaurarea pe un calculator de probă înainte să vă bazați pe ea. Restaurarea nu este testată automat.

## 11. Conturi, carduri și parola administratorului principal

Conturile se administrează în pagina „Autentificare și conturi”, de un administrator al aplicației.

### Un utilizator nou

1. **Autoritatea de certificare, o singură dată.** La „Simplu” deschideți „Setări avansate”; la „Expert” butonul este direct pe pagină: „Adu certificatul autorității de certificare (CA)…”. Aduceți certificatul autorității care a emis cardurile: rădăcina și, dacă există, autoritatea intermediară. Magazinul de certificate al Windows nu este folosit.
2. **Lista cardurilor retrase.** „Adu lista certificatelor revocate (CRL)…”. Aplicația nu o descarcă; aduceți una nouă înainte să expire. La instalare, în Insula autentificarea cu card este refuzată fără o listă la zi, iar în Arhipelag și Continent apare doar un avertisment. Administratorul global schimbă regula în „Setări” → „Securitate”; schimbarea intră în jurnalul de audit.
3. **Contul.** La „Cont nou” scrieți contul și numele persoanei, bifați „administrator global” dacă este cazul, apoi „Adaugă persoana (creează contul)”.
4. **Cardul.** Introduceți cardul, apăsați „Detectează cardul”, alegeți certificatul, selectați persoana, apoi „Înregistrează cardul ales (secțiunea de sus) pentru persoana selectată”. Persoana introduce PIN-ul în fereastra Windows / SafeNet.

Un nume scris greșit se corectează în aceeași pagină: alegeți contul, scrieți numele corect și apăsați „Corectează numele”; jurnalul păstrează ambele nume.

Dezactivarea unui cont sau a unui card încheie în câteva secunde sesiunea deschisă cu el.

### Blocarea sesiunii

Sesiunea se blochează după 10 minute fără tastatură și mouse (se schimbă în „Setări” → „Securitate”, între 1 și 480 de minute) și când cardul este scos din cititor. Cât este blocată, aplicația își ascunde toate ferestrele. O lucrare începută continuă, iar mesajele ei apar după deblocare. Deblocarea cere același card cu PIN sau aceeași parolă.

### Parola administratorului principal a fost uitată

Nu există o parolă de rezervă, nici la furnizor. Este nevoie de un administrator Windows al stației, iar operația rămâne în jurnalul de audit.

1. Închideți LogAnalyzer.
2. Mutați `%ProgramData%\LogAnalyzer\auth\primary_password.json` într-un loc sigur.
3. Porniți LogAnalyzer. Apare „Recuperare parolă (procedura offline)”. Scrieți parola nouă și apăsați „Setează parola”. Conturile și cardurile rămân.

### „Lista conturilor există, dar nu poate fi folosită”

Aplicația se închide și nu scrie nimic peste listă.

- Dacă alt program ținea fișierul deschis, porniți din nou aplicația.
- Dacă fișierul este deteriorat, puneți la loc `accounts.json` din copia de siguranță, cu comanda din [secțiunea 10](#copie-de-siguranta-si-restaurare). Dacă lista se schimbase între timp, cardurile și schimbările de conturi sunt refuzate până când administratorul principal apasă „Acceptă starea curentă a conturilor (administrator principal)”, citește ce diferă și își scrie parola. Un jurnal de audit rupt se resigilează separat, cu butonul lui.
- Fără copie de siguranță: mutați `accounts.json` și `primary_password.json` în afara folderului și lăsați restul fișierelor. La pornire se creează din nou administratorul principal; celelalte conturi și cardurile se înregistrează din nou. Operația rămâne în jurnalul de audit.

### Cheia jurnalului de audit lipsește

Aplicația își trece acțiunile într-un jurnal de audit, sigilat cu o cheie din folderul `auth`. Pe o stație folosită, când cheia lipsește, fereastra de autentificare scrie „Cheia cu care se sigilează jurnalul de audit lipsea și a fost făcută din nou.” Aplicația nu sigilează singură jurnalul vechi cu cheia nouă: el apare rupt, iar cardurile sunt refuzate.

1. Aflați întâi cine a umblat în folder. Copiați folderul `%ProgramData%\LogAnalyzer\auth` pe un suport, ca dovadă.
2. Administratorul principal intră cu parola și deschide „Autentificare și conturi”. Sus scrie ce nu se verifică.
3. În „Setări avansate”, la „Audit și integritate”, apasă „Resigilează jurnalul de audit (administrator principal)”, citește întrebarea și își scrie parola. Un jurnal din care s-au schimbat sau șters intrări nu se poate resigila.
4. Verifică lista conturilor, apoi apasă „Acceptă starea curentă a conturilor (administrator principal)” și își scrie din nou parola. Resigilarea nu acceptă lista.

După resigilare nu mai contează ce s-a scris în jurnal până atunci, pentru că nu se poate deosebi de o intrare falsă. În practică:

- politicile înregistrate sau aprobate înainte se înregistrează și se aprobă din nou, tot de două persoane;
- o politică aplicată înainte nu mai poate fi anulată din aplicație;
- următorul control al stației nu mai pornește singur de la data controlului dinainte: verificați perioada.

**„Pe această stație a existat un jurnal de audit cu cel puțin … Acum lipsește, în întregime sau în parte.”** Aplicația a mai fost folosită aici, iar jurnalul ei a fost șters sau înlocuit. După o reinstalare făcută de dumneavoastră, continuați. Dacă nu știți de ce, nu creați alt administrator: închideți aplicația și anunțați persoana care răspunde de securitatea stației. Lipsa mesajului nu dovedește că stația este nouă: cine poate șterge tot folderul șterge și urmele lui.

### Drepturile folderului de date

| Folder | Administratori și SYSTEM | Utilizatori (Users), Authenticated Users, Everyone |
|---|---|---|
| `%ProgramData%\LogAnalyzer` și tot ce este în el | control total | **niciun drept**, nici citire |

Aplicația rulează numai ca administrator, deci nimic din folder nu trebuie să fie accesibil altor conturi. Un cont care poate citi un fișier îl poate și ține deschis, iar aplicația nu l-ar mai putea citi; în `auth` se află în plus amprenta (hash-ul) parolei administratorului principal. La prima pornire după actualizare, aplicația retrage singură drepturile mai largi ale versiunii anterioare și trece schimbarea în jurnalul de audit.

Dacă în locul jurnalului monitorului de dispozitive (`device_monitor\device_monitor.json`) se află o legătură, un folder, un fișier al altui cont sau un fișier prea mare, aplicația îl înlocuiește la pornire, trece faptul în audit (`data_root.journal_replaced`) și pornește.

### „Magazia de conturi neprotejată”

Alte conturi decât Administratorii și SYSTEM au drepturi asupra folderului conturilor. Un administrator Windows corectează drepturile o singură dată, din „Command Prompt” pornit cu „Executare ca administrator”. Comenzile folosesc identificatorii `S-1-5-32-544` (Administratori) și `S-1-5-18` (SYSTEM), pentru că numele grupurilor sunt traduse în Windows în limba română.

```bat
icacls "%ProgramData%\LogAnalyzer\auth" /setowner "*S-1-5-32-544" /T
icacls "%ProgramData%\LogAnalyzer\auth" /reset /T
icacls "%ProgramData%\LogAnalyzer\auth" /inheritance:r /grant:r "*S-1-5-32-544:(OI)(CI)F" "*S-1-5-18:(OI)(CI)F"
```
