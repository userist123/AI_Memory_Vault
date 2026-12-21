# LogAnalyzer 1.0.0 — fișă de produs

## Pentru cine
- Cei care fac controale pe stații, inclusiv stații izolate care prelucrează informații clasificate.
- Echipele care sprijină răspunsul la incidente.
- Operatori fără pregătire IT: există un nivel de limbaj „Simplu” și un nivel „Expert”, cu aceleași date.

## Ce probleme rezolvă
- **„Este stația în regulă?”** Verifică setări, conturi, jurnale și suporturi conectate. Fiecare verificare are un rezultat: CONFORM, NECONFORM, DE VERIFICAT sau NEDETERMINAT, cu probe.
- **„Cine a lucrat, când și cu ce suport?”** Autentificări, sesiuni cu drepturi de administrator, dispozitive conectate.
- **„Ce s-a întâmplat?”** Adună probele într-un caz, le analizează și le leagă într-o cronologie.
- **„Ce punem în procesul-verbal?”** Raport PDF, cu amprentă SHA-256 și, opțional, semnătură cu cardul ofițerului de securitate.

Aplicația arată fapte și candidați. Concluzia o trage un om.

## Cele trei module

| | **Insula** | **Arhipelag** | **Continent** |
|---|---|---|---|
| Mediu | stație izolată | rețea închisă, fără internet | stații conectate |
| Program | `LogAnalyzer.Standalone.exe` | `LogAnalyzer.Retea.exe` | `LogAnalyzer.Internet.exe` |
| Control, cazuri, rapoarte, registre, monitor de dispozitive | da | da | da |
| Active Directory, domeniu, syslog, monitorizare în timp real | nu | da | da |
| Izolare de procese și răspuns | nu | da | da |
| Model AI local opțional (neinclus) | nu | nu | da |
| Cod de rețea | nu există | rețea internă | da |

În Continent, funcțiile de rețea se deschid numai cu o politică de stație semnată, emisă de furnizor.

## De ce se pot verifica rezultatele
| Mecanism | Ce face |
|---|---|
| Amprentă SHA-256 la primire | Orice modificare ulterioară a probei se poate constata; probele brute sunt marcate doar-citire. |
| Lanț de custodie | Intrările se adaugă înlănțuit, fiecare legată de precedenta. |
| Jurnal sigilat | Autentificările și acțiunile intră într-un jurnal înlănțuit și sigilat cu cheie; o rescriere se poate detecta. |
| Lacune declarate | O sursă care nu s-a putut citi apare ca lipsă sau eșec, nu ca „nimic găsit”. |
| „Cum verifici tu” | Pași cu unelte Windows obișnuite pentru a reverifica o dovadă. |
| Lucru fără internet | Activarea și analiza nu cer internet. Insula nu conține cod de rețea. |

Limitele sunt în [notele de lansare](../utilizare/NOTE_DE_LANSARE.md). Produsul **nu este certificat și nu este acreditat**.

## Cerințe
- Windows 64 de biți (lista versiunilor: [ghidul de instalare](../utilizare/GHID_DE_INSTALARE_SI_ACTIVARE.md)).
- Drepturi de administrator. Nu trebuie instalat .NET.
- Pentru card: cititor de smart card și programul cardului.

## Licențiere
- **Pe stație**, legată de Hardware ID (procesor și placă de bază).
- **Pe modul**: o licență pentru alt modul este refuzată.
- **Cu dată de expirare.** După expirare, aplicația pornește doar în citire.
- **Pe capabilități:** licența poate cuprinde toate capabilitățile modulului sau mai puține.
- Activare fără internet, printr-un fișier de cerere.

| Capabilitate | Acoperă | Insula | Arhipelag | Continent |
|---|---|:---:|:---:|:---:|
| `control.station` | controlul stației, monitorul de dispozitive | da | da | da |
| `case.local` | cazuri, colectare, istoricul probelor | da | da | da |
| `report.pv` | rapoarte pentru proces-verbal | da | da | da |
| `registers` | registre | da | da | da |
| `collect.lan` | colectare din rețea, domeniu, monitorizare | nu | da | da |
| `auth.ad` | Active Directory | nu | da | da |
| `response.host` | izolare și răspuns | nu | da | da |
| `intel.online`, `update.online` | rezervate; nicio funcție din 1.0.0 nu depinde de ele | nu | nu | da |

## Ce cuprinde pachetul
Arhivă pe ediție cu amprentă `.sha256`: aplicația, `SHA256SUMS`, SBOM, instalare și dezinstalare, `LICENTA.md`, `THIRD_PARTY_NOTICES.md`, `docs/`.
