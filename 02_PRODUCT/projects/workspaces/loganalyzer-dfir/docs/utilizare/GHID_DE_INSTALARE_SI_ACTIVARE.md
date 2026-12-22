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
- Pentru o licență de probă: faceți pașii din secțiunea 5 și trimiteți cererea furnizorului. Aplicația nu pornește fără licență.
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

**Actualizare.** Faceți întâi copia de siguranță (secțiunea 10). Închideți aplicația și rulați `Instaleaza.cmd` din pachetul nou. Fișierul `license.lic` se păstrează. Aplicația nu se actualizează singură.

**Dezinstalare.** Rulați `Dezinstaleaza.cmd` ca administrator. Cazurile, registrele și jurnalul sigilat **nu se șterg**. `license.lic` și fișierele care nu vin din pachet sunt copiate în `%ProgramFiles%\LogAnalyzer\_Pastrate\<Ediție>\`.

| Date | Unde sunt |
|---|---|
| Cazuri | `%LOCALAPPDATA%\LogAnalyzer\Cases` (pentru fiecare cont Windows) |
| Baza de lucru criptată, politicile importate, preferințele | `%LOCALAPPDATA%\LogAnalyzer` |
| Politica stației (dacă există) | `%ProgramData%\LogAnalyzer\LogAnalyzer.policy` |
| Conturile aplicației și jurnalul sigilat de autentificare | `%ProgramData%\LogAnalyzer\auth` |
| Martorul anti-revenire al jurnalului | `%ProgramFiles%\LogAnalyzer\witness` |
| Registre, profil de proceduri, istoricul monitorului de dispozitive | `%ProgramData%\LogAnalyzer` (`registers`, `profile`, `device_monitor`) |
| Licența | `license.lic`, lângă program |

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

Licența primită se **importă din această fereastră** (sau din „Despre și licență”); nu o copiați de mână peste `license.lic`.

**Ceasul și data emiterii.** Puneți data și ora corecte înainte de activare. Activarea este refuzată dacă data stației este cu mai mult de o zi înaintea datei la care a fost emisă licența; mesajul arată ambele date.

Dacă o licență salvată nu este acceptată la pornire, fereastra de activare spune motivul.

## 6. Prima pornire

1. După activare, aplicația cere **crearea administratorului principal**: „Nume și prenume”, „Cont”, „Parolă”, „Confirmare parolă”. Parola are cel puțin 14 caractere, diferă de nume și nu este o parolă obișnuită. Apăsați „Creează administratorul principal”.
2. Păstrați parola conform regulilor unității.
3. Citiți „Notificare de utilizare” și bifați „Am citit și accept condițiile de utilizare”.
4. Ceilalți utilizatori se creează de administrator și folosesc numai card și PIN.
5. Continuați cu [ghidul de utilizare](GHID_DE_UTILIZARE.md).

### Numai pentru „Continent”: politica stației

În modulul Continent, funcțiile de rețea (Active Directory, monitorizare, syslog) rămân blocate până când stația primește o **politică semnată** de la furnizor. Administratorul copiază fișierul `LogAnalyzer.policy` în `%ProgramData%\LogAnalyzer\` și repornește aplicația. Fără politică validă, ecranul arată „Mod: izolat (fără rețea)”.

În Arhipelag funcțiile de rețea internă merg fără politică. Insula nu are funcții de rețea.

## 7. Licență: stare, reînnoire, expirare

**Stare.** Butonul „Despre și licență” din bara de stare arată versiunea, modulul, titularul, expirarea, drepturile, Hardware ID-ul și starea semnăturii fișierelor.

**Reînnoire.** Se poate oricând: „Despre și licență” → „Licență nouă / reînnoire”. După activare aplicația întreabă dacă o închideți acum; paginile și drepturile noi apar după repornire. Cu cel mult 30 de zile înainte de expirare apare textul „Licența expiră în … zile (la …). Cereți din timp o licență nouă.”

**Expirare.** Licența este valabilă toată ziua de expirare (ora UTC). Apoi, dacă este în rest validă (semnătură, stație, modul), fereastra de activare oferă „Continuă în mod doar citire”.

- **Puteți:** deschide cazurile, citi rapoartele și registrele, ridica o izolare pusă de aplicație, dezactiva un cont sau un card, importa o listă de revocare.
- **Nu puteți:** colecta, rula controlul, salva registre, exporta rapoarte noi, izola.
- Sus apare „Licență expirată — mod doar citire” cu data și butonul „Reînnoiește licența”.
- Dacă dați ceasul înapoi, expirarea se măsoară față de ultima oră înregistrată de aplicație.
- **Dacă ceasul a fost cândva dat înainte din greșeală**, aplicația păstrează data aceea: o licență valabilă după data reală poate fi refuzată ca expirată. Mesajul arată data stației și data înregistrată. Această versiune nu poate anula data înregistrată; cereți vânzătorului o licență a cărei dată de expirare este cel puțin data înregistrată.

## 8. Hardware ID: schimbare de componente sau de calculator

Hardware ID-ul se calculează din procesor și din seria plăcii de bază. Dacă seria plăcii de bază este goală sau generică, se folosește în locul ei identificatorul SMBIOS al calculatorului. Atunci fereastra de activare afișează: „Placa de bază a acestei stații nu raportează un număr de serie propriu, deci Hardware ID-ul este calculat și din identificatorul SMBIOS al calculatorului. Dacă stația a avut o licență emisă de o versiune anterioară, Hardware ID-ul ei s-a schimbat: cereți vânzătorului o licență nouă pentru ID-ul afișat aici.”

Dacă schimbați procesorul, placa de bază sau calculatorul, licența veche este refuzată. Salvați o cerere nouă și cereți o licență nouă. Schimbarea discului sau a memoriei nu intră în calcul.

## 9. Când ceva nu merge

Mesajele de mai jos sunt textul exact al aplicației.

| Mesaj | Ce faceți |
|---|---|
| Licența este validă pentru această stație. | Nimic. |
| Această cheie este din schema veche de licențiere (cheie de 20 de caractere urmată de „|” și dată). Cheile din schema veche nu mai sunt valabile, pentru că oricine le putea calcula. Trimiteți Hardware ID-ul de mai sus celui care v-a dat licența și cereți o licență nouă, semnată (începe cu „LA2.”). | Salvați cererea de licență și cereți o licență nouă. |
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
| Textul introdus nu este o licență: o licență începe cu „LA2.” (sau „LA1.”, pentru licențele vechi ale modulului Insula) și se copiază întreagă, exact cum a fost primită. | Lipiți textul întreg sau importați fișierul. |
| Licența este validă, dar fișierul nu a putut fi salvat în … (cu calea și motivul) | Licența este bună. Porniți aplicația ca administrator și verificați drepturile de scriere în folderul ei. Licența veche nu se pierde. |
| Această funcție nu este inclusă în licența acestei stații. | Cereți furnizorului o licență care o include. |
| Licență expirată — mod doar citire (data expirării …). Operațiunea nu a fost executată; cazurile, rapoartele și registrele se pot citi. Cereți o licență nouă pentru Hardware ID-ul stației. | Reînnoiți licența. |
| Nu există o licență verificată în această sesiune; operațiunea nu a fost executată. | Reporniți aplicația și activați licența. |
| Aplicația nu pornește: bibliotecile native din folderul aplicației nu corespund manifestului scris la publicare … | Reinstalați din pachetul original, cu `Instaleaza.cmd`. |
| Aplicația nu pornește ca administrator: folderul ei poate fi modificat și de alte conturi decât Administratorii și SYSTEM … | Instalați cu `Instaleaza.cmd`; nu rulați din Descărcări sau de pe un stick. |
| Aplicația nu pornește: … Nu folosiți această copie; reinstalați din pachetul original al editorului. | Semnătura programului nu trece verificarea. Faceți ce spune mesajul. |

## 10. Copie de siguranță și restaurare

Aplicația nu are o funcție de copie de siguranță a întregului folder de date. O faceți cu uneltele unității, cu aplicația închisă.

1. Copiați `%LOCALAPPDATA%\LogAnalyzer` (pentru fiecare cont Windows care a lucrat) și `%ProgramData%\LogAnalyzer`.
2. Păstrați copia criptată și înregistrată: cazurile nu sunt criptate de aplicație.
3. Pentru un singur caz închis sau predat, folosiți „Exportă arhiva cazului…” (pagina „Investigație completă (caz)”).

**Restaurare.** Puneți folderele la loc, în același cont Windows, pe același calculator.
- Baza de lucru este legată de contul Windows, iar cheia jurnalului de autentificare este legată de calculator. Pe alt calculator ele **nu se pot decripta**. Acolo copiați numai folderele de caz (`Cases`) și creați din nou conturile.
- O copie mai veche a folderului `auth` pusă peste cea curentă poate fi semnalată de martorul anti-revenire.
- Încercați restaurarea pe un calculator de probă înainte să vă bazați pe ea. Acest scenariu nu este acoperit de testele automate.
