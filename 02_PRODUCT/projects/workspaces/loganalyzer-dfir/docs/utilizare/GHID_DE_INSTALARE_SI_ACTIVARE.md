# LogAnalyzer 1.0.0 — ghid de instalare și activare

Pentru operator și pentru administratorul stației. Textele în ghilimele „…” sunt cele de pe ecran.

## 1. Ce primiți

Un pachet pentru un singur modul, o arhivă `LogAnalyzer-<Ediție>-1.0.0-win-x64.zip`, și lângă ea fișierul `.sha256`.

| Modul (pe ecran) | Ediție (în pachet și în rapoarte) | Program | Pentru |
|---|---|---|---|
| „Insula — Stație izolată” | Standalone | `LogAnalyzer.Standalone.exe` | calculator izolat, fără rețea |
| „Arhipelag — Rețea izolată” | Rețea air-gap (`Retea`) | `LogAnalyzer.Retea.exe` | rețea închisă, fără internet |
| „Continent — Rețea conectată” | Internet | `LogAnalyzer.Internet.exe` | stații conectate |

În arhivă: aplicația, `SHA256SUMS`, lista componentelor software (SBOM), `Instaleaza.cmd`, `Dezinstaleaza.cmd`, `LICENTA.md`, `THIRD_PARTY_NOTICES.md` și folderul `docs/`.

## 2. Cerințe

- Windows pe 64 de biți. Ținta declarată: Windows 11 (23H2, 24H2, 25H2), Windows 10 LTSC 2019 / 2021, Windows Server 2022 / 2025 cu interfață grafică. Ținta extinsă, fără garanție: Windows Server 2016 / 2019, Windows 10 22H2 și LTSB 2016.
- Matricea de versiuni **nu a fost testată integral în laborator**. Testele automate rulează pe Windows-ul serverului de construire.
- Nu trebuie instalat .NET: pachetul îl conține.
- Drepturi de administrator, la instalare și la fiecare pornire (Windows le cere singur).
- Pentru autentificarea cu card: cititor de smart card și programul cardului (de exemplu SafeNet). Administratorul principal poate lucra și fără card.

## 3. Verificați pachetul înainte de instalare

1. Primiți arhiva și fișierul `.sha256` pe un suport. Dacă se poate, primiți amprenta și pe altă cale (hârtie, proces-verbal).
2. În PowerShell, în folderul cu arhiva:

```powershell
Get-FileHash -Algorithm SHA256 .\LogAnalyzer-Standalone-1.0.0-win-x64.zip
Get-Content .\LogAnalyzer-Standalone-1.0.0-win-x64.zip.sha256
```

   Cele două amprente trebuie să fie identice. Înlocuiți `Standalone` cu ediția dumneavoastră.
3. Extrageți arhiva. Instalatorul verifică fișierele extrase după `SHA256SUMS`.
4. Dacă versiunea a fost semnată digital (Authenticode), verificați semnătura programului:

```powershell
Get-AuthenticodeSignature .\LogAnalyzer.Standalone.exe | Format-List Status, SignerCertificate
```

   `Status` trebuie să fie `Valid`, iar semnatarul trebuie să fie furnizorul dumneavoastră. O versiune semnată nu pornește dacă programul a fost modificat.

**Fără semnătură digitală se verifică numai integritatea** (fișierele nu s-au schimbat față de amprentele primite), **nu și cine le-a făcut**. Windows SmartScreen poate afișa un avertisment. Luați arhiva numai de la furnizor.

## 4. Instalare, actualizare, dezinstalare

**Instalare.** Rulați `Instaleaza.cmd` ca administrator. Programul verifică pachetul după `SHA256SUMS` și îl instalează în `%ProgramFiles%\LogAnalyzer\<Ediție>`.

Nu rulați aplicația dintr-un folder în care orice utilizator poate scrie (Descărcări, stick USB). La pornirea ca administrator, aplicația refuză un astfel de folder.

**Actualizare.** Închideți aplicația și rulați `Instaleaza.cmd` din pachetul nou. Fișierul `license.lic` se păstrează.

**Dezinstalare.** Rulați `Dezinstaleaza.cmd` ca administrator. Cazurile, registrele și jurnalul sigilat **nu se șterg niciodată**.

| Date | Unde sunt |
|---|---|
| Cazuri | `%LOCALAPPDATA%\LogAnalyzer\Cases` (pentru fiecare cont Windows) |
| Politica stației (dacă există) | `%ProgramData%\LogAnalyzer\LogAnalyzer.policy` |
| Conturile aplicației și jurnalul sigilat de autentificare | `%ProgramData%\LogAnalyzer\auth` |
| Registre | `%ProgramData%\LogAnalyzer\registers` |
| Licența | `license.lic`, lângă program |

Faceți copii de siguranță ale folderelor de date după regulile unității.

**Verificare opțională după instalare** (din folderul instalat, într-o fereastră de administrator):

```powershell
.\LogAnalyzer.Standalone.exe --self-test --self-test-out=C:\Temp\autotest.txt
```

În fișier trebuie să apară `SELF-TEST PASSED`.

## 5. Activarea licenței (fără internet)

La prima pornire apare fereastra „Activarea licenței”, cu textul „Programul pornește numai cu o licență semnată pentru această stație.” În stânga, la „Cum se activează”, scrie:

> 1. Salvați cererea de licență pe un suport înregistrat și duceți-o celui care emite licențele (stația nu trimite nimic în rețea).
> 2. Importați fișierul de licență primit sau lipiți licența, apoi apăsați „Verifică și activează”.
>
> Licența este legată de această stație și de acest modul; una emisă pentru alt modul este refuzată.

**Pasul 1 — Cererea de licență.** Vedeți „Identificatorul acestei stații (Hardware ID)” (16 caractere). Apăsați „Salvează cererea de licență…”. Se scrie fișierul `cerere_licenta_<Hardware ID>.json`. El conține numai: produsul, modulul, Hardware ID-ul și data cererii. Nu conține nume de utilizator sau de stație. Butonul „Copiază” copiază doar Hardware ID-ul.

**Între pași.** Duceți fișierul furnizorului, pe un suport înregistrat. Furnizorul vă dă licența (un text care începe cu `LA2.`).

**Pasul 2 — Licența primită.** Apăsați „Importă fișierul de licență…” (fișier `.lic` sau `.txt`), sau lipiți licența întreagă și apăsați „Verifică și activează”. La reușită apare: „Licența a fost verificată și activată pentru această stație.”

## 6. Prima pornire

1. După activare, aplicația cere **crearea administratorului principal**: „Nume și prenume”, „Cont”, „Parolă”, „Confirmare parolă”. Parola are cel puțin 14 caractere, diferă de nume și nu este o parolă obișnuită. Apăsați „Creează administratorul principal”.
2. Păstrați parola conform regulilor unității.
3. Citiți „Notificare de utilizare” și bifați „Am citit și accept condițiile de utilizare”.
4. Ceilalți utilizatori se creează de administrator și folosesc numai card și PIN.
5. Continuați cu [ghidul de utilizare](GHID_DE_UTILIZARE.md).

### Numai pentru „Continent”: politica stației

În modulul Continent, funcțiile de rețea (Active Directory, monitorizare, syslog) rămân blocate până când stația primește o **politică semnată** de la furnizor. Administratorul copiază fișierul `LogAnalyzer.policy` în `%ProgramData%\LogAnalyzer\` și repornește aplicația. Fără politică validă, ecranul arată „Mod: izolat (fără rețea)”.

În Arhipelag funcțiile de rețea internă merg fără politică. Insula nu are funcții de rețea.

## 7. Licență expirată: mod doar citire

Licența este valabilă toată ziua de expirare (ora UTC). Apoi, dacă este în rest validă (semnătură, stație, modul), fereastra de activare spune că licența a expirat și oferă „Continuă în mod doar citire”.

- **Puteți:** deschide cazurile, citi rapoartele și registrele.
- **Nu puteți:** colecta, rula controlul, salva registre, exporta rapoarte noi, izola.
- Sus apare „Licență expirată — mod doar citire” cu data, și butonul „Reînnoiește licența”. După activare aplicația se închide; porniți-o din nou.
- Dacă dați ceasul înapoi, expirarea se măsoară față de ultima oră înregistrată de aplicație.

**Reînnoire înainte de expirare:** închideți aplicația, înlocuiți `license.lic` din folderul programului cu licența nouă (drepturi de administrator) și porniți din nou.

## 8. Schimbare de componente sau de calculator

Hardware ID-ul se calculează din procesor și din placa de bază. Dacă schimbați una dintre ele, licența veche este refuzată. Salvați o cerere nouă și cereți furnizorului o licență nouă. Schimbarea discului sau a memoriei nu intră în calcul.

## 9. Când ceva nu merge

Mesajele de mai jos sunt textul exact al aplicației.

| Mesaj | Ce faceți |
|---|---|
| Licența este validă pentru această stație. | Nimic. |
| Această cheie este din schema veche de licențiere (cheie de 20 de caractere urmată de „|” și dată). Cheile din schema veche nu mai sunt valabile, pentru că oricine le putea calcula. Trimiteți Hardware ID-ul de mai sus celui care v-a dat licența și cereți o licență nouă, semnată (începe cu „LA1.”). | Salvați cererea de licență și cereți o licență nouă (ea va începe cu `LA2.`). |
| Această versiune a aplicației nu conține nicio cheie publică de licență, deci nu poate accepta nicio licență. Cereți o versiune a aplicației construită cu cheia publică a celui care emite licențele. | Pachetul este greșit. Cereți furnizorului pachetul corect. |
| Semnătura licenței nu este validă: licența a fost modificată sau nu a fost emisă de cel care emite licențele pentru această aplicație. | Copiați licența întreagă sau importați fișierul. Dacă persistă, cereți-o din nou. |
| Licența a fost emisă pentru altă stație (alt Hardware ID). Cereți o licență pentru Hardware ID-ul afișat mai sus. | Trimiteți cererea de pe această stație. Vedeți secțiunea 8. |
| Licența a expirat. Cereți o licență nouă pentru Hardware ID-ul afișat mai sus. | Cereți o licență nouă. Vedeți secțiunea 7. |
| Licența este pentru alt produs. | Cereți o licență pentru LogAnalyzer. |
| Hardware ID-ul acestei stații nu poate fi citit (interogarea WMI a procesorului sau a plăcii de bază a eșuat), deci licența nu poate fi activată sau verificată. Reporniți stația sau serviciul Windows Management Instrumentation și încercați din nou; dacă problema rămâne, contactați administratorul. | Urmați mesajul. |
| Hardware ID-ul acestei stații nu poate fi calculat: nici procesorul, nici placa de bază nu raportează o valoare care identifică stația (valoare goală sau text generic al producătorului, de exemplu „To be filled by O.E.M.” sau „Default string”). Un astfel de Hardware ID ar fi același pe multe stații, deci licența nu poate fi activată sau verificată. Contactați administratorul sau furnizorul stației. | Contactați furnizorul calculatorului sau al aplicației (se întâmplă și pe unele mașini virtuale). |
| Licența este pentru alt modul decât cel al acestui program. Cereți o licență pentru modulul acestui program. | Cereți licența pentru modulul instalat. Mesajul poate numi ambele module. |
| Licența conține o capabilitate pe care modulul ei nu o permite, deci nu este acceptată. Cereți o licență nouă celui care o emite. | Cereți o licență nouă. |
| Textul introdus nu este o licență: o licență începe cu „LA1.” sau „LA2.” și se copiază întreagă, exact cum a fost primită. | Lipiți textul întreg, fără spații adăugate. Dacă textul este corect, verificați că aplicația poate scrie în folderul ei (porniți ca administrator): același mesaj apare și când `license.lic` nu poate fi salvat. |
| Această funcție nu este inclusă în licența acestei stații. | Cereți furnizorului o licență care o include. |
| Aplicația nu pornește: bibliotecile native din folderul aplicației nu corespund manifestului scris la publicare | Reinstalați din pachetul original, cu `Instaleaza.cmd`. |
