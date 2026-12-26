# LogAnalyzer 1.1.0 — note de lansare

Aplicație Windows pentru controlul stațiilor și analiza probelor digitale. Aici aflați ce primiți, ce limite are și cum raportați o problemă.

## 1. Ce este nou în 1.1.0

- **Conexiuni spre alte calculatoare:** la ce calculatoare s-a pornit o conexiune (Remote Desktop, unități de rețea, PuTTY) și ce s-a căutat în File Explorer, pe fiecare cont.
- **Istoricul unui stick,** mai complet: litera, eticheta, cât a stat montat, cum a fost eliberat și cum s-a schimbat spațiul liber (numai pentru suporturi NTFS).
- **Drivere și unelte cunoscute:** driverele sunt comparate, după amprentă, cu o listă publică de drivere vulnerabile, rău intenționate sau legitime, dar folosite și de atacatori, iar programele, după numele fișierului, cu o parte dintr-o listă publică de unelte de acces de la distanță. Listele sunt în program; nu este nevoie de internet.
- **Două tabele cu numărători,** cu export CSV: câte înregistrări de autentificare, reușite și eșuate, are fiecare cont, de unde și cum; câte evenimente din fiecare fel are fiecare jurnal Windows.
- **Urme noi în cronologie:** ce a citit și a scris pe disc fiecare program, ecranele legate la stație, istoricul camerei și al microfonului pe aproximativ 30 de zile (Windows 11), telefoanele legate prin „Legătura cu telefonul”, programele folosite de pe bara de activități.
- **„Ce s-a șters și de cine?”** ține seama și de numărătoarea ștergerilor făcută de Windows și de urma uneltei SDelete.
- **Actualizările mari Windows:** aplicația arată când a fost instalat Windows-ul de acum și nu mai ia drept posibilă curățare urmele pe care o actualizare confirmată le-a refăcut.
- **La controlul stației:** dacă au rămas poze Windows Recall (poze ale ecranului, făcute de Windows), zilele rămase până la data acreditării scrisă de ofițer și recomandarea Microsoft de 14 caractere pentru parole.

Cazurile făcute cu 1.0.0 se deschid ca înainte. Urmele noi apar după „Reanalizează cazul deschis”; un caz închis se redeschide întâi. Istoricul camerei, telefoanele legate și mesajele Office cer o colectare nouă; urmele din registrul conturilor apar numai dacă el a fost colectat (de exemplu cu „Complet”).

### Ce aduce LogAnalyzer din versiunea 1.0

- **Controlul unei stații, cu raport pentru procesul-verbal.** Fiecare neconformitate cere măsură, responsabil și termen. La întrebările puse controlorului se poate răspunde și „Nu se aplică”, cu motiv. Raportul poate fi semnat cu cardul ofițerului de securitate.
- **Investigația unui caz.** Probele se iau de pe stația pe care lucrați sau se aduc de pe alta, cu amprentă SHA-256. Programul face cronologia, constatările și raportul. Raportul se alege după cititor: scurt pentru conducere, cu detalii pentru specialiști.
- **Un cititor propriu de jurnale Windows** (`LogAnalyzer.Motor.exe`), la investigație. Lucrează într-un proces separat, izolat de Windows unde stația permite, pentru că un jurnal poate veni de pe o stație compromisă.
- **Urme noi:** programele pornite pe Windows 11 (listele PCA), și la colectarea de pe altă stație, și ultima folosire a camerei și a microfonului.
- **„Ce s-a șters și de cine?”** Pagina cazului și raportul răspund la această întrebare: ce fișiere au fost șterse, când, din ce cont și ce sursă o arată. Unde sursa nu arată contul, cum este jurnalul de modificări al discului, răspunsul o spune și nu numește pe nimeni.
- **Monitorul dispozitivelor,** cu numărul de înregistrare al fiecărui mediu de stocare și alertă la cele fără număr.
- **O singură căutare,** sus în fereastră, în alerte, în evenimentele și cheile de registru încărcate, în cazul deschis, în reguli și în paginile programului. Alertele apar primele.
- **Tabele făcute cu alte unelte (CSV).** Dacă un tabel nu este recunoscut sau are rânduri care nu pot fi citite, programul spune care și de ce.
- **Un caz închis se poate redeschide** din „Flux de lucru”, de aprobatorul lui, cu un motiv, și după ce programul a fost pornit din nou. Rămâne numai pentru citire un caz închis pe altă cale sau unul ale cărui probe s-au schimbat. Raportul unui caz închis spune cine l-a închis, cine a aprobat și ce s-a hotărât.
- **Dacă se pierde cheia cu care este sigilat jurnalul de audit,** programul o spune la pornire. Un jurnal deja folosit nu este sigilat din nou de program: hotărăște administratorul principal, cu parola lui.
- **Lucrul de zi cu zi:** meniu pe clic dreapta în tabele, „Oprește importul”, pagina „Setări” cu pachetul pentru asistență și scurtăturile de la tastatură. La închidere, programul spune unde aveți modificări nesalvate și întreabă.

### Ce include fiecare modul

| Funcție | Insula | Arhipelag | Continent |
|---|:---:|:---:|:---:|
| Controlul stației și raportul pentru proces-verbal | da | da | da |
| Cazuri, probe, custodie, investigație completă | da | da | da |
| Jurnale Windows, registru, cronologie, amenințări și detecții (tehnicile MITRE ATT&CK) | da | da | da |
| Monitor de dispozitive și medii de stocare | da | da | da |
| Registrul utilizatorilor și registrul de transferuri | da | da | da |
| Politici (verificare) și profil de proceduri | da | da | da |
| Aplicarea unei politici pe stație | nu | da | da |
| Scriptul de audit (pagina „Colectare date”) și colectarea de pe altă stație, cu un suport | nu | da | da |
| Active Directory, investigație în domeniu și e-mail | nu | da | da |
| Monitorizare în timp real | nu | da | da |
| Izolarea proceselor suspecte, acțiuni de răspuns | nu | da | da |
| Informații despre amenințări, export în formatele STIX 2.1 și MISP | nu | da | da |
| Explicații cu model de inteligență artificială local (opțional, modelul nu este inclus) | nu | nu | da |
| Cod de rețea în program | nu | da, rețea internă | da |

Funcțiile de rețea merg doar când modul stației le permite. În Arhipelag sunt pornite de la instalare. În Continent stația rămâne izolată până primește o politică semnată de furnizor (`LogAnalyzer.policy`), iar pachetul trebuie construit cu cheia cu care se verifică politica.
Unele pagini cer un drept în licență; drepturile licenței dumneavoastră apar în „Despre și licență”. Drepturile `intel.online` și `update.online` sunt rezervate, fără funcție în 1.1.

### Ce s-a măsurat
Am măsurat noi (furnizorul), pe un Windows Server 2025 cu 4 procesoare (mașină virtuală). Pe alt calculator timpii pot fi alții.
- Importul unui jurnal de 150.000 de evenimente (64 MB): între 5,5 și 10,1 secunde, în opt măsurători ale versiunii 1.0. O versiune anterioară avea nevoie de 49.
- Motorul de citire, scris în Rust: pe 128 de jurnale, aceleași 74.250 de înregistrări ca Windows, caracter cu caracter.
- Căutarea nu blochează fereastra cât timp lucrează.
- Un jurnal Security cu 15.579 de înregistrări: 0,04 secunde cu motorul, față de 0,79 cu cititorul Windows.

## 2. Ce s-a verificat și cum

- **Teste automate** pe Windows Server 2025, la construirea fiecărei versiuni.
- **Proba completă,** pe o mașină virtuală cu Windows Server 2025, pentru fiecare modul: programul este condus prin ferestrele lui, ca de un client (activare, primul administrator, paginile, controlul stației cu raport, o investigație, cazul demonstrativ).
- **Separarea modulelor:** un test verifică fișierele construite. Insula nu conține cod de rețea; Arhipelag nu conține cod exclusiv de internet.
- **Autotestul programului** (`--self-test`): trece fără .NET instalat și cu traficul de ieșire blocat.
- **Componente:** versiuni de pachete blocate, verificare de vulnerabilități cunoscute, lista componentelor (SBOM, CycloneDX) și `SHA256SUMS`.
- **Laborator:** modulele au fost încercate pe mașini virtuale izolate, în parte cu date sintetice. Nu toate funcțiile au fost încercate pe echipamente reale.
- **Verificare de securitate internă.** Nu este un audit al unui organism extern.

## 3. Limite cunoscute

### Certificare și validare
- LogAnalyzer **nu este certificat și nu este acreditat** de ORNISS sau de altcineva. Sprijină controale cerute de HG 585/2002, dar nu este el însuși acreditat. Acreditarea unui sistem o decide autoritatea competentă.
- O validare criminalistică independentă nu există încă. Cititoarele marcate „validat pe date reale” au fost comparate cu fișiere Windows reale; celelalte și regulile care trag concluzii au fost încercate pe date sintetice și pe mașini virtuale.
- Controalele de integritate sunt la nivel de aplicație. Nu sunt o certificare ISO/IEC 27037 sau Common Criteria și nu sunt, singure, dovadă juridică de inalterabilitate.
- Versiunile de Windows declarate nu au fost verificate pe rând în laborator. Încercați programul pe o stație de același fel cu ale dumneavoastră.

### Funcții care nu există în 1.1
- Trimitere din program către un SIEM (centralizarea jurnalelor) și primire de jurnale prin rețea (syslog).
- Un registru separat al mediilor de stocare: numărul de înregistrare al fiecărui mediu se scrie în „Monitor dispozitive”.
- Citirea jurnalelor Linux sau macOS.
- Notificări NIS2, fișiere CASE/UCO, cronologie Plaso, traducerea regulilor în KQL sau SPL (formate ale altor unelte).
- Actualizare automată și retragere de la distanță a licenței.

### Rapoarte
- Rapoartele sesiunii (PDF, CSV, STIX, MISP) sunt de lucru: amprentele sunt cele calculate la import, nereverificate. Raportul de caz din „Investigație completă (caz)” reverifică.
- Notele analistului se salvează în caz, dar nu sunt tipărite în raportul de caz.

### Semnătură și securitate
- Programul este semnat digital (Authenticode) **numai dacă** furnizorul a configurat semnarea la construire. Altfel puteți verifica numai că fișierele nu s-au schimbat, nu și cine le-a făcut.
- Un administrator local al stației controlează calculatorul. Aplicația poate evidenția modificări, nu le poate împiedica.
- O licență emisă nu poate fi retrasă de la distanță; expiră la data ei.
- Licența se verifică pe stație, fără rețea. Un administrator care modifică programul o poate ocoli.
- Autentificarea cu card și cititor real nu este acoperită de testele automate.
- Motorul de citire a jurnalelor pornește izolat (fără rețea și fără fișierele utilizatorului) unde stația permite; altfel pornește cu drepturi reduse și poate citi fișierele pe care le poate citi contul. O parte din înregistrări sunt citite de componenta Windows, în aplicație.

### Depind de setările de audit din Windows
Fără ele, aplicația nu poate arăta faptele și raportează NEDETERMINAT sau lacună.
- Jurnalul Security și politica de audit se citesc doar cu drepturi de administrator.
- Copierea fișierelor pe suporturi: auditul „Removable Storage”; accesul la folderele clasificate: auditul fișierelor pe acele foldere.
- Linia de comandă a programelor (evenimentul 4688): setarea Windows care o adaugă.
- Tipăririle: jurnalul PrintService/Operational activat.
- Încercările de conexiune blocate (izolare): auditul „Filtering Platform Connection”.
- Jurnalele au istorie limitată. Lipsa urmelor nu dovedește că un lucru nu s-a întâmplat.

### Limite de analiză acceptate
- Monitorul de dispozitive vede numai cât timp aplicația rulează.
- Listele de drivere și de unelte cunoscute sunt din decembrie 2026 și se schimbă numai cu o versiune nouă a programului. Un driver sau o unealtă care nu este în ele nu este, prin asta, sigură.
- Data instalării sau a actualizării Windows este o valoare din registru, pe care un administrator o poate schimba. Programul își schimbă o apreciere după ea numai când o a doua urmă o confirmă.
- Urmele noi din versiunea 1.1 au fost încercate numai pe registre, jurnale și baze de probă făcute de noi, nu și comparate cu fișiere Windows reale. Verificați-le cu o a doua sursă înainte să vă bazați pe ele.
- Dintr-un fișier de istoric al browserului se citesc cel mult ultimele 300.000 de vizite și 300.000 de descărcări, iar din fiecare adresă, titlu sau cale cel mult 2.048 de caractere. Programul spune ce a rămas necitit. Colectarea de pe altă stație nu aduce istoricul de navigare, istoricul camerei și al microfonului, telefoanele legate, mesajele Office, jurnalul volumelor NTFS (cât a stat montat un stick, spațiul lui liber, numărătoarea ștergerilor), jurnalul Partition/Diagnostic (discurile și stickurile conectate), jurnalul tipăririlor, jurnalul de modificări al discului, Coșul de reciclare și istoricul comenzilor PowerShell al fiecărui cont.
- Un jurnal exportat ca CSV din Vizualizatorul de evenimente este citit de pagina „Jurnale Windows (EVTX)”, cu „Încarcă jurnale Windows”, nu de investigație. Pentru un caz aduceți jurnalul ca `.evtx`; raportul numește fișierele care nu au fost citite.
- Semnele de trafic suspect au praguri fixe. Un program care ia legătura cu serverul lui la intervale neregulate („beacon”) sau o scanare lentă a rețelei pot trece neobservate.
- La explicațiile date de un model AI (numai în Continent) se verifică valorile citate, nu și sensul frazelor.
- Izolarea unui program și blocarea unei adrese (Arhipelag, Continent) sunt testate automat cu înlocuitori, nu pe un firewall real.
- Jurnalul de audit al unui caz este înlănțuit, dar nu sigilat cu cheie.
- Același server de domeniu, scris o dată cu numele scurt și altă dată cu numele complet, apare ca două stații. Rândurile CSV identice din fișiere diferite se numără de două ori, în afară de autentificări: aceeași autentificare se numără o dată.
- După o analiză nouă, o decizie de revizuire rămâne la constatarea ei, chiar dacă aceasta are alt număr. Dacă s-au schimbat probele, severitatea, orele, stația, persoana sau descrierea constatării, decizia trebuie luată din nou; lista de închidere o cere.
- Dacă jurnalul fluxului de lucru și jurnalul de audit al cazului sunt scurtate sau rescrise împreună, potrivit unul cu altul, aplicația nu observă. Rămâne comparația cu codurile afișate de „Amprente pentru registrul de custodie” și trecute de dumneavoastră în registru.
- Un administrator al calculatorului poate pune la loc o stare mai veche, completă și sigilată, a pachetelor cu informații despre amenințări.
- La regulile de detecție (Sigma) scrise de dumneavoastră, două reguli fără `id` în același fișier primesc același identificator.
- La mascare, un câmp și rezumatul aceluiași rând pot ajunge mascate diferit. Verificați exportul mascat înainte de predare.

### De știut înainte de a preda un document
- Mascarea nu recunoaște orice nume scris într-un text liber.
- Parolele din comenzi sunt recunoscute în formele obișnuite, nu în orice formă.

### Componentă terță cu condiție de licență
Rapoartele PDF folosesc QuestPDF. Licența gratuită „Community” nu este permisă entităților publice și nici organizațiilor peste pragul de venit din termenii ei. Licența potrivită o obține furnizorul (contract, 5.2). Vedeți fișierul `THIRD_PARTY_NOTICES.md` din pachet.

## 4. Cum raportați o problemă

- **O problemă de securitate:** citiți [Raportarea unei vulnerabilități](RAPORTAREA_UNEI_VULNERABILITATI.md). Pagina spune cui scrieți, ce trimiteți și ce urmează.
- **Altă problemă** (un mesaj de eroare, un rezultat greșit, un buton care nu răspunde): scrieți la „Contact de suport”, rândul din „Despre și licență”. Dacă rândul nu apare, folosiți contactul din Anexa de comandă a contractului.
- **Ce scrieți:** versiunea și modulul (din „Despre și licență”), versiunea Windows, ce ați apăsat, ce ați așteptat să vedeți și ce a apărut, cu mesajul întreg. Puteți adăuga pachetul din „Setări” → „Asistență”; îl citiți înainte de salvare.
- **Ce nu trimiteți:** probe, rapoarte sau alte date din cazuri reale, nume de persoane sau de stații, parole, fișierul licenței, informații clasificate.
- **Până când primiți corecții:** până la data scrisă în Anexa de comandă ([contractul, clauza 11](../vanzare/LICENTA_UTILIZATOR_FINAL.md#suport-si-actualizari)). O corecție este un pachet nou; programul nu se actualizează singur.
