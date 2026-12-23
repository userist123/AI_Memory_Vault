# LogAnalyzer 1.1.0 — fișă de produs

Aplicație Windows pentru controlul stațiilor și analiza locală a probelor digitale, fără internet. Este pentru cei care fac controale pe stații, inclusiv izolate, cu informații clasificate, și pentru echipele de răspuns la incidente. Nivelul „Simplu” nu cere pregătire IT; „Expert” arată aceleași date, cu detalii. Aplicația arată fapte și posibilități; concluzia o trage un om.

## Ce probleme rezolvă
- **„Este stația în regulă?”** Verifică setări, conturi, jurnale și suporturi conectate. Fiecare verificare are un rezultat, cu motivul lui: CONFORM, NECONFORM, DE VERIFICAT, NEDETERMINAT sau NU SE APLICĂ.
- **„Cine a lucrat, când și cu ce suport?”** Autentificări, sesiuni cu drepturi de administrator, dispozitive conectate, conexiuni pornite din conturile stației spre alte calculatoare.
- **„Ce s-a întâmplat?”** Adună probele într-un caz, le analizează și le leagă într-o cronologie. Rezumatul cazului răspunde și la „Au plecat date?” și „Ce s-a șters și de cine?”, atât cât arată urmele. Raportul se scrie pentru cititorul lui: scurt pentru conducere, cu detalii pentru specialiști.
- **„Ce punem în procesul-verbal?”** Raport PDF, cu amprentă SHA-256 și, opțional, semnătură cu cardul ofițerului de securitate.

## Cele trei module

| | **Insula**: stație izolată | **Arhipelag**: rețea fără internet | **Continent**: stații conectate |
|---|---|---|---|
| Controlul stației și raportul pentru proces-verbal; monitor de dispozitive; registre (utilizatori, transferuri) | da | da | da |
| Investigație completă: probe, custodie, jurnale Windows, registru, cronologie, detecții, MITRE ATT&CK | da | da | da |
| Politici și profil de proceduri | verificare | verificare și aplicare | verificare și aplicare |
| Scriptul de audit („Colectare date”); colectarea de pe altă stație, cu un script dus pe un suport | nu | da | da |
| Active Directory, investigație domeniu și e-mail, monitorizare în timp real | nu | da | da |
| Izolarea proceselor suspecte; informații despre amenințări, export STIX 2.1 și MISP | nu | da | da |
| Explicații cu un model AI local (opțional; modelul nu este inclus) | nu | nu | da |
| Cod de rețea în program | nu există | rețea internă | da |

Programele se numesc `LogAnalyzer.Standalone.exe` (Insula), `LogAnalyzer.Retea.exe` (Arhipelag) și `LogAnalyzer.Internet.exe` (Continent). Colectarea probelor de pe stația pe care rulează programul merge în toate modulele. În Continent, funcțiile de rețea pornesc numai cu o politică de stație semnată, emisă de furnizor.

## De ce se pot verifica rezultatele
- **Amprentă SHA-256** la primirea fiecărei probe: o modificare ulterioară se poate constata.
- **Lanț de custodie și jurnal sigilat.** Fiecare înregistrare este legată de precedenta: o rescriere se poate detecta.
- **Lacune declarate.** O sursă care nu s-a putut citi apare ca lipsă, nu ca „nimic găsit”.
- **„Cum se verifică”:** pași cu unelte Windows obișnuite pentru a verifica din nou o dovadă.
- **Măsurat de noi**, furnizorul, nu de cineva independent (mașină virtuală Windows Server 2025, 4 procesoare): 150.000 de evenimente (64 MB) importate în 5,5 până la 10,1 secunde, în opt măsurători ale versiunii 1.0; pe 128 de jurnale, aceleași 74.250 de înregistrări ca Windows, comparate caracter cu caracter. Pe alt calculator timpii pot fi alții: cereți o măsurătoare pe stația dumneavoastră.

## Date personale
- Programul nu trimite nimic furnizorului; pachetul pentru asistență îl citiți pe ecran și îl predați dumneavoastră.
- Raportul unei investigații se poate exporta cu nume, stații, adrese și serii înlocuite cu pseudonime. Citiți-l înainte de predare: un nume dintr-un text liber poate rămâne la vedere.

## Ce nu face
- **Nu este certificat și nu este acreditat.** Nu înlocuiește acreditarea unui sistem și nu este o expertiză. O validare criminalistică independentă nu există încă.
- Nu dovedește că o stație este curată: ce nu a fost găsit poate să fi existat.
- Nu blochează dispozitive și nu este antivirus sau EDR (program care oprește atacuri în timp real).
- Nu ține locul evidenței oficiale a suporturilor de stocare, care rămâne a unității. În „Monitor dispozitive” se scrie numai numărul de înregistrare al fiecărui suport.
- Nu citește jurnalele Linux sau macOS.
- Nu are SIEM (centralizarea jurnalelor), funcții de cloud sau actualizare automată și nu primește jurnale prin syslog.
- Nu produce notificări NIS2, fișiere CASE/UCO sau Plaso și nu convertește reguli în KQL sau SPL.
- Nu criptează folderele cazurilor și nu oprește un administrator al calculatorului să modifice datele sau programul. Restul limitelor: [notele de lansare](../utilizare/NOTE_DE_LANSARE.md).

## Ce vă trebuie
- Windows pe 64 de biți și drepturi de administrator. Nu trebuie instalat .NET.
- Versiuni declarate: Windows 11 (23H2, 24H2, 25H2), Windows 10 LTSC 2019 / 2021, Windows Server 2022 / 2025 cu interfață grafică. Fără garanție: Windows Server 2016 / 2019, Windows 10 22H2 și LTSB 2016. **Nu au fost verificate pe rând în laborator:** cereți o probă pe o stație a dumneavoastră.
- Pentru mai mulți utilizatori: câte un smart card cu certificat, un cititor și programul cardului. Fără carduri lucrează numai administratorul principal.

## Licența și livrarea
- O stație (Hardware ID, din procesor și placa de bază), un modul, o perioadă. Fără licență aplicația nu pornește. O cereți cu „Salvează cererea de licență…” și o activați fără internet; cea de probă este de obicei de 30 de zile.
- Licența poate cuprinde toate drepturile modulului sau mai puține; drepturile primite apar în „Despre și licență”.
- După expirare aplicația pornește doar în citire: cazurile făcute rămân și se pot citi, iar monitorul de dispozitive continuă să înregistreze.
- Primiți o arhivă pe modul, cu amprenta ei (`.sha256`): aplicația, contractul, ghidurile, lista și licențele componentelor. Programul este semnat digital numai dacă furnizorul a configurat semnarea. Corecțiile de securitate se dau până la data din Anexa de comandă (contract, clauza 11).
