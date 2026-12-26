# LogAnalyzer — ghid de utilizare

Ghidul este pentru oamenii care fac controale pe stații și pentru cei care sprijină răspunsul la incidente, **fără pregătire IT**.
Textele în ghilimele „…” sunt exact cele de pe ecran. Codurile tehnice (evenimente Windows, chei de registru etc.) sunt explicate în
[Anexa: verificările și codurile](ANEXA_VERIFICARI_SI_CODURI.md), generată din aceleași texte pe care le arată aplicația.

> Ghid pentru versiunea 1.1.0. Pozele sunt din modulul „Insula”, de pe o stație de probă: la dumneavoastră numele, cifrele și unele pagini din meniu sunt altele. În aplicație îl deschideți din „Despre și licență” → „Ghid de utilizare” sau din „Ce înseamnă?” (tasta F1) → „Ghidul complet”. Instalare și activare: [ghidul de instalare și activare](GHID_DE_INSTALARE_SI_ACTIVARE.md).

Aplicația are trei module: „Insula — Stație izolată”, „Arhipelag — Rețea izolată” și „Continent — Rețea conectată”. Modulul apare în titlul ferestrei și în rapoarte. Numai fișierele programului poartă alt nume, al ediției: `Standalone` (Insula), `Retea` (Arhipelag) și `Internet` (Continent).

---

## Primii pași în 10 minute

Aveți nevoie de aplicația instalată și activată ([ghidul de instalare](GHID_DE_INSTALARE_SI_ACTIVARE.md)) și de contul de administrator creat la prima pornire. Durata colectării și a analizei depinde de stație și de volumul probelor. Dacă stația este folosită de un angajat, citiți întâi [ce trebuie făcut înainte](#inainte-de-a-controla-o-statie-folosita-de-un-angajat).

1. **Porniți programul** din meniul Start: „LogAnalyzer Standalone” (Insula), „LogAnalyzer Retea” (Arhipelag) sau „LogAnalyzer Internet” (Continent). Windows cere drepturi de administrator: apăsați „Da” (pe un cont standard se cere parola unui administrator Windows). Acceptați notificarea de utilizare și autentificați-vă.
2. **Deschideți investigația.** Pe „Acasă”: „Analizează probe aduse de pe altă stație” (poate fi sub „Alte acțiuni”). Sau, din meniul din stânga: „Investigație completă (caz)”. Dacă pagina arată un caz deschis mai devreme, apăsați „Investigație nouă”: actul și marcajul celei dinainte se golesc.
3. **Alegeți probele:** „Această stație (colectez acum de aici)” și „Înainte”, sau „Un folder adus de la stația afectată” → „Alege folderul…”: după ce alegeți folderul, pagina trece singură la pasul următor. Dacă ați ales „Această stație”, o dată la fiecare pornire a programului se deschide întâi fereastra „Scopul cazului stației” ([secțiunea 4.5](#raportul-pentru-procesul-verbal)).
4. **Citiți ce s-a găsit** în folderul adus: ce conține, ce lipsește și ce nu este probă. Apăsați „Înainte”. La „Această stație” pasul lipsește.
5. **Completați scopul cazului**, pentru stația de la care vin probele. „Nume caz (opțional)” se tipărește în titlul raportului: scrieți în el și numele acelei stații. „Actul care autorizează” și „Marcaj raport” se tipăresc și ele; dacă rămân goale, raportul scrie „nespecificat” și „Fără marcaj introdus”. Celelalte câmpuri sunt obligatorii. Apăsați „Pornește analiza”: cazul se creează și probele se importă cu amprentă SHA-256.
6. **Citiți rezultatul.** După analiză (sau la deschiderea unui caz) pagina arată întâi un rezumat: câte constatări sunt pe fiecare severitate, regulile de detecție potrivite, cele mai grave cinci constatări, câte un rând pentru „Au plecat date?” și „Ce s-a șters și de cine?”, verdictul verificării probelor și ce nu s-a putut citi. „Vezi constatările” deschide lista; la clic pe o constatare vedeți de ce a apărut, dovezile și ce aveți de făcut. La coloanele de timp cu „(România)” sau „(UTC)” în antet, ceasul se alege în [„Setări”](#setari) → „Afișare” → „Ora din tabele”.
7. **Exportați raportul:** alegeți „Pentru cine este raportul?” și apăsați „Raport de incident (PDF)”. Acest raport reverifică amprentele probelor din caz. După salvare, sub rândul care spune unde a fost salvat apar „Deschide raportul” și „Deschide folderul”.
8. **Predați cazul:** în lista din stânga, „Semnătură, arhivă, partajare” → „Exportă arhiva cazului…”. La nivelul „Simplu” bifați întâi „Arată toate secțiunile”. Notați „SHA-256 manifest” din mesajul de după export: cu această amprentă se verifică arhiva la import ([cum aduceți cazul înapoi](GHID_DE_INSTALARE_SI_ACTIVARE.md#copie-de-siguranta-si-restaurare)).

Lipsa unei constatări nu dovedește că un fapt nu a avut loc. Verificați ce s-a găsit înainte de orice decizie.

## Nivelul „Simplu” și nivelul „Expert”

La început aplicația este la nivelul „Simplu”. Nivelul se schimbă din antet, la „Limbaj”, sau din „Setări” → „Afișare”. Datele sunt aceleași, dar la „Simplu” se văd mai puține butoane. **Dacă nu găsiți o filă sau un buton din acest ghid, treceți la „Expert”.**

Numai la „Expert” apar:

- „Colectează tot” și meniul „Avansat (toate paginile)”; de la „Simplu” ajungeți la el cu „Toate paginile (nivelul Expert)”;
- la „Monitor dispozitive”: filele „Acum”, „Toate dispozitivele”, „Protecțiile Windows” și „Confruntare între stații”, butoanele „Export CSV” și „Oprește supravegherea” și coloanele Producător, Model, VID, PID, Literă, Etichetă, Utilizator, Prima apariție, Ultima deconectare și Registru;
- la „Politici”: filele „Conformitate”, „Neacceptate la import” și „Istoric ciclu de viață”;
- la „Control stație”: „Avansat (parametrii controlului)”;
- la „Investigație completă (caz)”: formularul complet, cu alegerea colectării („Profil:”).

La registre și la „Profil de proceduri”, importul din fișiere, „Lipește în tabel” și „Validează” sunt la „Simplu” sub „Avansat”.

## Înainte de a controla o stație folosită de un angajat

Rezultatele arată ce a făcut un om pe stație, deci sunt date cu caracter personal. Pentru ele răspunde angajatorul care dispune controlul. Pagina aceasta este o informare, nu o consultanță juridică: hotărârea o iau conducerea, juristul și responsabilul cu protecția datelor.

**Ce citește programul despre oameni**

| Când | Ce citește |
|---|---|
| Controlul stației | conturile, autentificările, sesiunile cu drepturi de administrator, programele pornite și comenzile PowerShell păstrate de Windows în jurnal, dispozitivele și rețelele la care s-a conectat stația; numele documentelor tipărite și cine le-a tipărit, dacă Windows ține jurnalul de tipărire; numele și amprentele fișierelor din folderele clasificate și, dacă auditul lor este pornit, din ce cont au fost deschise; scurtăturile spre fișiere deschise recent din folderele clasificate sau de pe suporturi amovibile; dacă în profiluri există folderul Windows Recall (poze ale ecranului) sau fișierele unui telefon legat, fără să le deschidă |
| Colectarea „Rapid” | jurnalele Windows, și cu documentele numite în mesajele Office; conturile locale; urmele programelor pornite; detecțiile Microsoft Defender; dispozitivele și ecranele legate la stație și rețelele la care s-a conectat ea; ce rulează acum pe stație; din fiecare cont, numele, mărimea, ora și amprenta fișierelor aflate direct în folderele „Descărcări” și „Desktop”; numele și amprentele fișierelor de la începutul suporturilor amovibile conectate (rădăcina și primul nivel de foldere); din contul în care rulează programul, și numele capturilor de ecran salvate și ale arhivelor folosite; dacă pe stație există `Windows.old`, și jurnalele și registrele din instalarea veche, cu urmele fiecărui cont păstrate în `NTUSER.DAT` (cele de la „Complet”) |
| Colectarea „Standard”; „Colectează tot” pe o stație de control | în plus: istoricul de navigare și de descărcări (Chrome, Edge, Brave, Firefox); istoricul comenzilor PowerShell al fiecărui cont; jurnalele programelor de acces de la distanță (AnyDesk, TeamViewer, RustDesk); cât a trimis și a primit în rețea și cât a citit și a scris pe disc fiecare program, pe ore și pe conturi (SRUM); fișierele deschise recent; numele fișierelor de pe discul sistemului (și ale unora șterse) și ce s-a schimbat pe el și pe suporturile NTFS conectate prin USB; indexul Windows Search, în care pot fi fragmente din conținutul fișierelor; ultima folosire a camerei și a microfonului și, pe Windows 11, istoricul de aproximativ 30 de zile al camerei, microfonului, locației și capturii de ecran (programul și ora, nu ce s-a filmat, s-a înregistrat sau se vedea pe ecran); ce conturi au un telefon legat, fără mesajele, contactele și pozele lui |
| Colectarea „Complet”; „Colectează tot” pe o stație de sprijin | în plus, din fiecare cont: programele pornite și folderele deschise; documentele recente, și cele Office; fișierele alese în ferestrele Deschide/Salvează; textele scrise în fereastra „Executare”, în bara de adrese și în căutarea din File Explorer; suporturile conectate cât lucra contul acela; calculatoarele și unitățile de rețea la care s-a pornit o conexiune și adresele salvate în PuTTY și WinSCP, fără parole; programele folosite de pe bara de activități; uneltele Sysinternals a căror licență a fost acceptată; ultima folosire a camerei și a microfonului; transcrierile PowerShell (comenzile și răspunsurile lor). Și ce s-a șters în Coșul de reciclare (fără conținut) și filele din Notepad, cu textul celor nesalvate |
| „Colectare de pe altă stație (cu un suport)” (Arhipelag, Continent) | o parte din jurnalele Windows, programele pornite, dispozitivele și ecranele legate la stație, ultima folosire a camerei și a microfonului păstrată în registrul stației, numele fișierelor de pe discul sistemului, indexul Windows Search, filele din Notepad, cu textul celor nesalvate, jurnalele AnyDesk, TeamViewer și RustDesk; numai dacă bifați căsuțele, și registrele utilizatorilor (urmele din fiecare cont de la „Complet”), traficul în rețea și folosirea discului de către programe (SRUM), fișierele deschise recent și transcrierile PowerShell |
| „Monitor dispozitive” | ce s-a conectat și contul care lucra atunci la stație, cât timp programul rulează; numele fișierelor de la începutul suportului conectat (rădăcina și primul nivel de foldere), ca să îl verifice |
| „Monitorizare în timp real” (Arhipelag, Continent) | evenimentele de securitate ale stației alese, pe măsură ce apar, până apăsați „Oprește” |
| „Colectare date” (Arhipelag, Continent) | jurnalele Windows principale (Security, System, Application), conturile locale și ultima lor autentificare, sesiunile deschise, programele care rulează, conexiunile de rețea și numele de calculatoare și de site-uri căutate de curând (memoria DNS), stickurile conectate până acum, istoricul comenzilor PowerShell al fiecărui cont |
| „Investigație domeniu și e-mail” (Arhipelag, Continent) | conturile din domeniu: numele, adresa de e-mail, grupurile cu drepturi, ultima autentificare; din fișierele exportate de administratorul de e-mail pentru cutia poștală cerută: expeditorul, destinatarii, subiectul și ora mesajelor, regulile și redirecționările, nu și textul mesajelor |
| Fișierele aduse de dumneavoastră | urmele de mai sus care se află în ele, de exemplu într-un jurnal, într-un registru sau într-un istoric de navigare |

Programul nu înregistrează tastele și nu face capturi de ecran. În afară de monitorul dispozitivelor și de monitorizarea în timp real, citește ce păstrează deja Windows și programele instalate: și fapte mai vechi decât controlul, și conturile altor persoane care au folosit stația. La o investigație, fișiere întregi, cum sunt registrul unui cont sau istoricul de navigare, se copiază în folderul cazului; ele pot cuprinde și date pe care programul nu le arată.

**Cât timp rămân datele**

Până le ștergeți dumneavoastră. Programul nu are un termen de ștergere, nu șterge singur niciun caz și nu are un buton pentru asta: închideți cazul și ștergeți-i folderul din Windows, cu un cont de administrator. Folderul unui caz se deschide cu „Deschide folderul cazului”, al rapoartelor de control cu „Deschide folderul rapoartelor”. Jurnalul de audit și jurnalul monitorului rămân și după ștergerea unui caz. „Golește baza de lucru…” din „Setări” nu șterge cazuri.

**Ce trebuie să fi făcut angajatorul înainte**

Legea nr. 190/2018, art. 5, permite monitorizarea angajaților la locul de muncă, pentru interesul legitim al angajatorului, numai dacă:

1. interesul este temeinic justificat și cântărește mai mult decât drepturile și libertățile angajaților: faceți evaluarea în scris;
2. angajații au fost informați înainte, complet și explicit;
3. sindicatul sau reprezentanții angajaților au fost consultați înainte de introducerea monitorizării;
4. alte căi, mai puțin intruzive, nu și-au dovedit înainte eficiența;
5. datele se păstrează atât cât cere scopul, **cel mult 30 de zile**, în afară de situațiile prevăzute expres de lege și de cazurile temeinic justificate.

Regulamentul (UE) 2016/679 (GDPR) cere și un temei al prelucrării (art. 6), informarea persoanelor (art. 13 și 14) și, când riscul pentru ele este ridicat, o evaluare a impactului (art. 35).

La informații clasificate, legea cere o păstrare mai lungă a evidenței accesului: HG nr. 585/2002, art. 291, cel puțin 3 ani la secret și strict secret și cel puțin 10 ani la strict secret de importanță deosebită. La secret de serviciu, durata o fixează documentația de acreditare.

„Notificare de utilizare”, de la autentificare, o citesc numai cei care folosesc LogAnalyzer. Ea nu ține locul informării angajaților.

**Cum luați și arătați numai cât trebuie**

- Alegeți perioada cea mai scurtă care răspunde la întrebare. La o investigație, colectarea se alege la „Profil:”, în formularul de la nivelul „Expert”: luați „Rapid”, dacă ajunge. Fără o alegere se face cea „Standard”.
- În „Scopul cazului stației” treceți „Motivul”, „Aprobator” și „Actul care autorizează”.
- Când raportul unei investigații iese din echipă, folosiți **„Export cu date personale mascate”** („Investigație completă (caz)” → „Semnătură, arhivă, partajare”; la nivelul „Simplu” bifați întâi „Arată toate secțiunile”). Bifați ce se ascunde (utilizatori, stații și domenii, adrese IP și MAC, e-mailuri, SID-uri, numere de serie), apăsați „Previzualizează redactarea”, apoi „Raport mascat (PDF)…” sau „Cronologie mascată (CSV)…”. Numele devin pseudonime. Numele scrise cu semne de procent într-o adresă, lipite de alte cuvinte în numele unui fișier sau aflate în codul unei comenzi PowerShell se maschează și ele, în limitele scrise sub căsuțe; codul apare ca „[comandă codificată, ascunsă]”. Etichetele volumelor, numele partajărilor din lista unităților de rețea ale unui cont, numele sesiunilor salvate și textele căutate apar ca „[ascuns]”, iar seriile ecranelor și ale stickurilor sunt înlocuite. O serie foarte scurtă sau scrisă altfel decât în probe (cu spații, cu alte liniuțe) poate rămâne vizibilă. Rămân vizibile și adresele de internet, numele partajărilor din căile documentelor și din evenimentele de acces și numele pe care proprietarul l-a dat unui telefon sau unui dispozitiv Bluetooth.
- Citiți fișierul mascat înainte de a-l preda: un nume scris într-un text liber sau o parolă dintr-o comandă, scrisă într-o formă pe care aplicația nu o recunoaște, poate rămâne la vedere. Arhiva cazului și raportul controlului nu au variantă mascată.

## Pagina „Investigație completă (caz)”

- **Înainte de analiză:** formularul (de unde vin probele, scopul cazului) și „Pornește analiza”.
- **În timpul analizei:** pasul la care s-a ajuns, timpul scurs, jurnalul și „Oprește”. Nu există procent: aplicația nu poate măsura cât a mai rămas.
- **După analiză:** rezumatul descris mai sus, cu „Raport de incident (PDF)”, „Pentru cine este raportul?”, „Vezi constatările”, „Deschide folderul cazului”, „Amprente pentru registrul de custodie” și „Investigație nouă”. Formularul se strânge într-un rând cu colectarea; „Arată formularul” îl deschide, „Înapoi la rezultat” îl închide. „Amprente pentru registrul de custodie” dă codurile de acum ale cazului și nu îl închide; cazul se închide din „Flux de lucru” ([mai jos](#inchiderea-si-redeschiderea-unui-caz)).
- **Dacă analiza se oprește sau dă eroare:** pagina spune ce a rămas pe disc și ce aveți de făcut.
- **Dacă un pas al analizei nu se încheie**, celelalte merg mai departe. Analiza apare cu starea „Parțial”, cu numele pasului, iar rezultatul lui de la o rulare mai veche nu se mai arată. Faceți din nou analiza: secțiunea „Rulări și diferențe” (la nivelul „Simplu” bifați întâi „Arată toate secțiunile”), butonul „Reanalizează cazul deschis”.
- **Un caz analizat cu o versiune mai veche** se deschide ca înainte. Dacă versiunea analizei nu este cea a programului, prima pagină a raportului o spune. După „Reanalizează cazul deschis”, „Rulări și diferențe” arată ce constatări au apărut, au dispărut sau s-au schimbat; una care se sprijină acum pe alte înregistrări apare ca modificată.

![Pagina „Investigație completă (caz)” după analiză: butonul „Raport de incident (PDF)”, câte constatări sunt pe fiecare severitate, cele mai grave cinci, apoi răspunsurile la „Au plecat date?” și „Ce s-a șters și de cine?”](imagini/investigatie.jpg)

*Rezumatul cazului de demonstrație, făcut din date inventate.*

Sub rezumat, lista din stânga grupează secțiunile: **Rezultatul** (Lanțul incidentului, Constatări, Cine ce a făcut, Reguli potrivite), **Probele** (Colectări, Acoperire în timp, Surse lipsă sau incomplete, Executabile, Memorie (Volatility) și, numai în Arhipelag și Continent, Colectare de pe altă stație), **Analize** (Identități, Secvențe, Activitatea utilizatorului, Cronologie, Legături între evenimente, Ascunderea sau ștergerea urmelor, Cronologie politici, Integritate air-gap (semne că izolarea stației nu a fost respectată), Analiză AI unde există) și **Lucrul la caz** (Flux de lucru, Rulări și diferențe, Laborator de reguli, Semnătură, arhivă, partajare). La nivelul „Simplu” apar „Rezultatul” și „Colectări”; pentru restul (de exemplu „Surse lipsă sau incomplete”, „Cronologie”, „Ascunderea sau ștergerea urmelor”) bifați „Arată toate secțiunile”, sub listă. Lista se parcurge și cu săgețile.

**Un caz în al cărui folder se află o legătură** (joncțiune sau legătură simbolică) nu se deschide, iar mesajul spune calea ei. Folderul în care țineți cazurile poate fi el însuși o legătură.

**Un caz deschis din nou** se citește din fișierele lui. Nu se reîncarcă toate verificările, deci unele numere pot diferi de cele din raportul făcut la analiză.

„Reguli potrivite” spune câte reguli de detecție au fost încărcate, câte nu au avut ce verifica și care s-au potrivit. O potrivire este un indiciu de verificat, nu o constatare.

Aplicația recunoaște comenzile care opresc protecția și când sunt codificate sau scurtate. O comandă doar afișată sau căutată nu este semnalată.

**„Constatări”.** Un clic pe un rând arată fișa constatării sub tabel: ce s-a întâmplat, dovezile și ce aveți de făcut. Dublu clic sau Enter duce la fișă.

![Secțiunea „Constatări”: un tabel cu severitatea, ce s-a întâmplat, tipul probei, verificarea și ora; sub tabel, fișa constatării alese, cu „Ce știm”, „Ce suspectăm” și „Ce nu putem demonstra”](imagini/constatari.jpg)

**Raportul investigației.** Se alege după cititor, la „Pentru cine este raportul?”. „Pentru conducere” și „Pentru audit / conformitate” sunt scurte: ce s-a întâmplat, cât de sigur este și ce urmează, fără comenzi și fără chei de registru. Celelalte au și detaliile tehnice. Faptele sunt aceleași în toate, iar numele fișierului spune pentru cine este raportul. Prima pagină răspunde la „Au plecat date?” cu ce arată cazul:

- o comandă care copiază fișiere pe un suport amovibil: ora, ținta și codul constatării. Comanda nu arată dacă fișierele au ajuns pe suport;
- conexiunile permise de la stație către o adresă din afară: câte sunt, către ce adresă și între ce ore. Ele nu arată ce s-a trimis.

Dacă în scopul cazului stația este trecută ca izolată, dar probele arată o descărcare de pe internet, o sesiune de la distanță sau o conexiune în afară, prima pagină o spune.

**„Ce s-a șters și de cine?”** urmează după „Au plecat date?”: ce fișiere s-au șters, când, sub ce cont și din ce sursă se știe. Răspunsul vine numai din urmele care sunt în caz:

| Sursa | Ce arată | Când există |
|---|---|---|
| Coșul de reciclare | ce, când și al cui este Coșul; nu și ce s-a șters fără să treacă prin Coș | la colectarea „Complet” sau dacă aduceți fișierele `$I` |
| auditul fișierelor (jurnalul Security, 4663 și 4660; Sysmon, 23 și 26) | ce, când, contul și programul | numai dacă a fost pornit înainte de ștergere, pentru folderul acela |
| jurnalul de modificări al discului | ce și când, **fără cont** | la colectările „Standard” și „Complet” |
| comenzile de ștergere | ce s-a cerut, nu și dacă a reușit | dacă Windows le-a păstrat |
| numărătoarea făcută de Windows (jurnalul Ntfs, evenimentul 151) | câte fișiere s-au șters într-un interval și cu ce programe; **fără numele fișierelor și fără cont** | numai pe unele versiuni de Windows 10 și 11 |
| licența uneltei SDelete, din registrul contului | că licența a fost acceptată în acel profil; nu ce s-a șters | la colectarea „Complet” |

Răspunsul nu spune ce om era la tastatură, ci numai sub ce cont s-a lucrat. Dacă nu s-a găsit nimic, aceasta nu dovedește că nu s-a șters nimic. Dacă în caz lipsește sursa în care s-ar vedea contul, raportul o numește. Ca data viitoare contul să se vadă, cereți administratorului Windows să pornească auditul fișierelor pentru folderele importante.

**Fișiere aduse, dar necitite.** Un fișier pe care investigația nu îl poate citi rămâne în caz, iar analiza apare cu starea „Parțial”. Rezumatul spune câte sunt, iar în raport și la „Surse lipsă sau incomplete” ele sunt pe primul rând, „Fișiere aduse, dar necitite”, fiecare cu ce aveți de făcut. La un folder adus, pagina le numește și înainte de analiză, la „Ce s-a găsit?”. Până atunci, lipsa unei constatări nu spune nimic despre ele.

| Fișierul | Ce faceți |
|---|---|
| gol (0 octeți) | copiați-l din nou de la sursă |
| `.evt`, jurnal Windows vechi | deschideți-l în Vizualizatorul de evenimente, salvați-l ca `.evtx` și aduceți copia |
| `.csv` | „Jurnale Windows (EVTX)” → „Încarcă jurnale Windows” |
| arhivă (`.zip`, `.7z`, `.rar`) | dezarhivați-o și aduceți fișierele din ea |
| imagine de disc (`.e01`, `.iso`, `.vhdx`) | montați-o numai pentru citire și aduceți fișierele din ea |
| imagine de memorie (`.raw`, `.mem`, `.dmp`) | secțiunea „Memorie (Volatility)” a cazului |
| alt tip | deschideți-l separat, cu programul potrivit |

Apoi faceți din nou analiza, cu fișierele bune. Rândul „Surse care nu au fost aduse” spune ce fel de urme lipsesc cu totul dintre fișierele aduse.

**Istoricul unui stick.** Pentru un suport formatat NTFS, constatarea arată din jurnalul volumelor litera, eticheta, cât a stat montat, cum a fost eliberat și cum s-a schimbat spațiul liber. Un suport FAT32 sau exFAT, cum sunt cele mai multe stickuri noi, nu apare în acest jurnal. Când jurnalul arată că litera era atunci a altui volum sau că eliberarea suportului începuse deja, fișierele nu sunt legate de niciun suport, iar textul spune de ce.

**Pe o stație declarată izolată**, raportul pune lângă declarație calculatoarele la care s-a pornit o conexiune din conturile ei (Remote Desktop, unități de rețea, PuTTY). Registrul păstrează adresa, nu și dacă s-a reușit conectarea. Dacă profilul unui cont se mută între stații, urma poate veni de pe alta.

**Drivere și programe cunoscute.** Driverele din caz sunt comparate, după amprentă, cu lista publică LOLDrivers (2.253 de fișiere: 1.903 vulnerabile, 343 rău intenționate și 7 legitime, folosite și de atacatori), iar numele programelor cu 212 nume de fișiere, de la 112 unelte, din lista publică LOLRMM a uneltelor de acces de la distanță. La 18 intrări din LOLDrivers descrierea spune altceva decât categoria; programul urmează descrierea și o spune. Listele sunt în program și nu cer internet; sunt din decembrie 2026, deci nu le cuprind pe cele apărute după aceea. La drivere, potrivirea arată ce fișier este; la programe, numai că numele fișierului este în listă: alt program poate avea același nume. Niciuna nu arată un atac. Un driver fără amprentă în probe nu este comparat.

**Când a fost instalat sau actualizat Windows.** Cronologia arată de când este pe stație Windows-ul de acum și ce versiuni au fost înainte. O actualizare mare reface singură multe urme (Prefetch, jurnalele, datele dispozitivelor USB). Când o a doua urmă confirmă data ei, lipsa urmelor mai vechi nu mai este prezentată ca posibilă ștergere. Un dispozitiv care are urme și după actualizare rămâne semnalat. După o instalare, programul spune că lipsa se explică prin instalare, dar nu cine a instalat Windows și de ce. Data vine din registru, care poate fi schimbat de un administrator.

**Tabele cu numărători**, la nivelul „Expert” sau, la „Simplu”, după ce bifați „Arată toate secțiunile”, fiecare cu „Exportă tabelul (CSV)…”:

- „Identități” → „Autentificări pe cont și adresă”: câte înregistrări de autentificare, reușite și eșuate, are fiecare cont, de unde și cum. O singură intrare poate lăsa două înregistrări;
- „Acoperire în timp” → „Câte evenimente din fiecare fel”: câte evenimente are fiecare jurnal Windows și ce înseamnă ele.

**„Cronologie”.** Clic dreapta → „Exportă cronologia filtrată (CSV)”. Dacă textul unui eveniment este prea lung sau prea greu de citit, raportul îl numără la „Texte necitite de reguli”; citiți-l în cronologie.

### Decizia revizorului despre o constatare

În „Flux de lucru”, când cazul este în etapa „Revizuire”, revizorul alege una sau mai multe constatări, decizia și motivul, apoi apasă „Înregistrează decizia”. O constatare respinsă ca „fals pozitiv” nu se șterge și nu mai este numărată la cele grave: apare după ele, cu cine a respins-o, în rapoarte, în rezultatul cazului, pe „Acasă” și între alertele paginilor avansate. După o analiză nouă, decizia rămâne la constatarea ei, chiar dacă aceasta are alt număr, cât timp probele, severitatea, orele, stația, persoana și descrierea ei sunt aceleași (în raport: „F-0004 (acum F-0005)”); altfel se dă din nou, iar până atunci constatarea este numărată la cele grave. Dacă la caz lucrează mai multe persoane, decizia celui care a investigat nu se numără.

### Închiderea și redeschiderea unui caz

În secțiunea „Flux de lucru” (la nivelul „Simplu” bifați întâi „Arată toate secțiunile”) cazul trece prin etapele „Nou”, „Triere”, „Investigație”, „Revizuire” și „Închis”: alegeți „Etapa următoare:” și apăsați „Mută cazul”. La „Participanți și roluri” treceți cine este investigator, revizor și aprobator.

**Închiderea** o face aprobatorul, cu „Închide cazul”, când toate condițiile din „Lista de închidere” sunt îndeplinite. Dacă la caz lucrează mai mulți, nu îl poate închide cine a fost investigator. Treceți atunci în registrul de custodie codurile din mesajul „Cazul este închis. Înscrieți în registrul de custodie: …”. Într-un caz închis, „Amprente pentru registrul de custodie” arată din nou codurile închiderii, fără să scrie nimic în caz. Raportul făcut după închidere nu mai poartă „Document în lucru — cazul nu este închis”.

**Redeschiderea.** Într-un caz închis probele, constatările și deciziile nu se mai schimbă, iar cazul nu se mai analizează din nou; deschiderile, reverificările și rapoartele se adaugă în jurnalul de audit, după înregistrarea închiderii. Îl redeschide numai aprobatorul lui, din contul lui LogAnalyzer, cu un motiv; se poate și după ce programul a fost repornit:

1. Deschideți cazul de pe „Acasă” și mergeți la „Flux de lucru”.
2. Apăsați „Redeschide cazul…” și scrieți motivul.
3. Apăsați „Redeschide cazul”. Apare „Cazul este redeschis, în etapa Investigație.” Motivul rămâne în istoricul cazului.

Ca să fie închis din nou, cazul trece iar prin revizuire. **Nu se poate redeschide** dacă o probă sau un jurnal al cazului a fost schimbat ori lipsește, sau cât timp licența este expirată; pagina spune motivul. Cu probe schimbate, cazul rămâne numai pentru citire: faceți o investigație nouă din probele originale.

## Paginile: ce arată și ce limite au

| Pagina | Ce arată | Limite |
|---|---|---|
| „Acasă” | acțiunile principale | depind de rolul și modul stației |
| „Panou general” | numărători despre datele încărcate; în Arhipelag și Continent, separat, ce se primește în timp real | numai ce s-a încărcat în aplicație |
| „Jurnale Windows (EVTX)” | evenimentele încărcate, cu filtre | 100 pe pagină; clicul pe antetul unei coloane ordonează toate evenimentele, nu numai pagina („Mesaj / rezumat” nu se sortează) |
| „Analiza registrului Windows” | chei din fișierele de registru încărcate sau din cazul deschis | 100 pe pagină; orele sunt în UTC, ora de referință internațională |
| „Cronologia evenimentelor” | evenimentele în ordinea timpului | 100 pe pagină; rezumatul este al paginii; orele sunt în UTC, nu în ora României |
| „Amenințări și detecții” | alerte și testarea regulilor Sigma, YARA, IOC cu motorul real | testează pe cazul deschis; fără caz, pe jurnalele importate. Numai subsetul din laboratorul de reguli |
| „Analiza riscului” | scor euristic; punctele din tabel dau scorul | nu este o dovadă. Când sunt încărcate peste 50.000 de evenimente, pagina spune lângă scor ce s-a citit, iar un nivel scăzut nu mai este verde |
| „Firul atacului” | etape posibile, cu dată și oră UTC | corelare automată, nevalidată |
| „Tehnici de atac (MITRE ATT&CK)” | alerte pe tehnică și tehnicile pentru care există o regulă | zero nu dovedește că tehnica nu a fost folosită |
| „Conturi locale și USB” (în „Examinare”) și, în Arhipelag și Continent, „Active Directory” (în „Rețea și domeniu”) | evenimente și conturi din datele încărcate. Înainte de raport verificați câmpul „Marcaj (nivel) pe raport” | matricea de conformitate este orientativă, neatestată. Când sunt încărcate peste 50.000 de evenimente, conturile, grupurile, politicile, indiciile Kerberos și mediile USB se caută în toate; conectările, sesiunile, atributele, fișierele și modificările DNS, numai în cele mai noi 50.000. Pagina spune sus ce s-a citit |
| „Investigație completă (caz)” | caz, probe, cronologie, constatări, flux de lucru, acoperire în timp, laborator de reguli | o sursă necitită apare ca lacună |
| „Colectare date” (Arhipelag, Continent) | scriptul de audit | doar pe acest calculator |
| „Istoricul probelor” | lanțul de custodie al cazului deschis; „Sigilează pachetul cazului” și „Raport de suprascriere (PDF)” | lanțul: numai cazul deschis; deschiderea cazului și rapoartele făcute de dumneavoastră sunt în jurnalul de audit al cazului (în folderul lui, `Logs\LogAnalyzer_Audit.log`), nu pe pagină; suprascrierea este ireversibilă |
| „Control stație” | verificările stației | secțiunile 4 și 5 |
| „Monitor dispozitive” | medii de stocare și dispozitive | vede numai cât timp aplicația rulează; nu blochează |
| „Registru utilizatori”, „Registrul de transferuri” | registrele | ce s-a scris în ele |
| „Politici”, „Profil de proceduri” | politicile importate și procedurile unității | aplicarea unei politici: numai în Arhipelag și Continent |
| „Autentificare și conturi” | conturi, carduri, certificate, liste de revocare | |
| „Setări” | opțiunile aplicației, cu valoarea lor de acum, și scurtăturile de la tastatură | secțiunea 10; pe cele de securitate le schimbă numai administratorul global |
| „Informații despre amenințări” (Arhipelag, Continent) | suprapunerea tehnicilor cu profile publice; export STIX 2.1 și MISP | nu este atribuire |
| „Monitorizare în timp real” (Arhipelag, Continent) | evenimente citite pe măsură ce apar | cere modul de rețea |
| „Izolare procese suspecte” (Arhipelag, Continent) | izolarea unui program prin Windows Firewall | cere drepturi de administrator |
| „Investigație domeniu și e-mail” (Arhipelag, Continent) | inventar de domeniu în citire, analiza exporturilor de e-mail. Dacă nu s-a citit niciun jurnal al unui controler de domeniu, pagina și raportul o spun: lipsa evenimentelor nu înseamnă că utilizatorul nu a făcut nimic | cere modul de rețea; scripturile de e-mail le rulează administratorul de e-mail |

**Rapoartele sesiunii** (PDF din „Firul atacului”, CSV, STIX, MISP) sunt rapoarte de lucru. Amprentele din ele sunt cele calculate la import și **nu sunt reverificate**. Raportul de caz din „Investigație completă (caz)” reverifică. PDF-ul spune și câte semne de atac asupra parolelor de domeniu (Kerberos) s-au găsit, cât de grave sunt și, în Arhipelag și Continent, pe ce pagină se văd. Semnele se caută în toate evenimentele încărcate. Cât timp analiza este în curs, PDF, STIX și MISP nu se fac.

**Tabelele de alerte, de evenimente și de chei de registru** și „Cronologia evenimentelor”: un clic selectează rândul, iar dublu clic sau Enter îl deschide. Clic dreapta arată meniul tabelului. În „Jurnale Windows (EVTX)”, filtrul „Nivel” alege rândurile după coloana „Nivel”: Critic, Eroare, Avertisment, Informativ. Nivelul „necunoscut” înseamnă că datele cazului nu păstrează nivelul evenimentului.

**„Amenințări și detecții”.** Alertele se fac din toate evenimentele încărcate; la un jurnal foarte mare durează, iar până se termină puteți lucra în alte pagini. Testarea unei reguli, fără un caz deschis, citește cel mult cele mai noi 50.000 de evenimente. Când o regulă Sigma își numește autorul, numele lui apare lângă potrivire („regula lui …”). Parolele greșite urmate de o intrare reușită a aceluiași cont sunt o singură alertă, „Ridicată”, cu ce aveți de făcut. Aceeași autentificare, adusă de două fișiere exportate, se numără o singură dată.

**Parolele din comenzi.** Parolele recunoscute în comenzi se ascund; una scrisă altfel poate rămâne vizibilă. Citiți raportul înainte de a-l trimite. În locul unei parole ascunse apare „•••”; textul original rămâne neschimbat în probe (jurnalele și fișierele din care provine), deci și în arhiva cazului și în fișierul făcut cu „Exportă cronologia filtrată (CSV)”.

**Notele analistului** se salvează în cazul deschis. Ele nu sunt tipărite în raportul de caz. Fără un caz deschis, nota nu se salvează și textul rămâne în casetă.

**Orele lucrate** se calculează numai din perechi reale de evenimente de început și sfârșit; altfel apar ca „necunoscut”.

## Importul jurnalelor și „Oprește importul”

„Încarcă jurnale Windows” și „Încarcă un folder de probe” aduc fișierele în paginile avansate. Un folder se citește întreg, cu fișierele ascunse; legăturile din el sunt numite, nu urmate. Rândurile fără oră nu apar în cronologie. Cât durează citirea, vedeți etapa, fișierul și câte evenimente s-au citit din el. Un fișier primit de două ori se citește o singură dată.

**Ce era pe pagini nu se pierde.** Dacă există deja date încărcate, aplicația întreabă înainte de a le înlocui. Dacă niciunul dintre fișierele alese nu poate fi citit, paginile rămân cum erau.

**Fișierele CSV** (tabele făcute cu alte unelte) sunt recunoscute după numele coloanelor din primul rând, nu după numele fișierului. Dacă tabelul nu este recunoscut sau are rânduri care nu pot fi citite, programul spune care și de ce. Un CSV din care nu s-a citit niciun rând are în lanțul de custodie al aplicației o înregistrare proprie, cu motivul. Citiți un tabel ținând seama de trei lucruri:

- **Ora.** Dacă tabelul nu spune fusul orar, ora este socotită ora României, iar rândul o spune: „Fișierul nu spune fusul orar; ora a fost citită ca oră a României.” Dacă tabelul vine de pe un calculator cu alt fus orar, orele lui sunt decalate.
- **Administratorii.** O listă cu membrii unui grup arată „Membru al unui grup local”, pentru că fișierul nu spune care grup. Ca administrator apare numai cine este în lista grupului de administratori scrisă de colectarea aplicației.
- **Fișierul citit numai în parte.** Rămâne numit, cu numărul de rânduri lăsate deoparte, pe pagini, în rapoartele sesiunii și în exporturi, până încărcați alte date. Dacă nu apar alerte, asta nu spune nimic despre rândurile necitite.

**„Oprește importul”** oprește citirea. Ce s-a citit până atunci rămâne în pagini. Aplicația spune ce fișier a fost citit numai în parte și care nu au fost citite deloc, iar paginile și rapoartele repetă avertismentul până încărcați alte date. În etapele 3 și 4 fișierele sunt deja citite și nu mai este nimic de oprit.

După un import oprit nu trageți nicio concluzie din ce lipsește: poate fi în partea necitită.

**Jurnalele pline.** Când un jurnal Windows este plin, Windows scrie din nou de la începutul lui; aplicația spune câte înregistrări vechi au mai rămas în fișier, dar nu le citește.

**Folderul cu probe pentru investigație.** Dacă în folder este cel puțin un fișier pe care îl citește numai investigația, programul îl numește și întreabă întâi dacă deschideți „Investigație completă (caz)”.

**După închiderea programului** datele încărcate rămân. La pornire, regulile se verifică din nou asupra lor; până se termină, paginile nu dau număr de alerte sau scor, iar raportul sesiunii nu se face.

**Închiderea programului** în timpul unui import, al unei colectări sau al unui control întreabă întâi. Un import întrerupt este semnalat la pornirea următoare, în pagini și în rapoarte. Cu un cont Windows merge o singură copie LogAnalyzer.

## Tabelele: copiere, filtrare, căutare

Clic dreapta într-un tabel deschide meniul lui. De la tastatură: tasta Meniu sau Shift + F10.

| Comanda | Ce face |
|---|---|
| „Copiază celula” | copiază textul celulei, așa cum se vede |
| „Copiază rândul”, „Copiază rândurile selectate” | copiază rândurile, cu antetul coloanelor |
| „Arată numai rândurile cu această valoare” | ascunde rândurile care au altă valoare în coloana aleasă |
| „Arată tot” | scoate filtrul; apare numai cât timp există unul |
| „Caută această valoare (în toate paginile)” | ține locul filtrului în „Jurnale Windows (EVTX)” și „Analiza registrului Windows”: pune valoarea în câmpul de căutare al paginii; merge pentru coloanele în care pagina poate căuta |
| „Adaugă la notițe” | pune rândurile în „Notițe”; se păstrează numai după ce apăsați „Salvează” acolo |

Cât timp tabelul este filtrat, titlul coloanei începe cu „Filtrat: ”, iar aplicația spune câte rânduri se văd din câte sunt. Filtrul nu șterge nimic și dispare când plecați de pe pagină sau se încarcă alte date.

Copierea unui rând întreg este un export: cere o sesiune deschisă și dreptul de raportare din licență și se trece în jurnalul de audit (pagina și numărul de rânduri, nu conținutul). O singură celulă se copiază liber.

**Căutarea.** Scrieți textul în „Caută în evenimente, reguli și artefacte” (sus) și apăsați Enter: apare lista cu ce s-a găsit, iar un clic pe rând deschide locul lui. O constatare se deschide gata aleasă, cu fișa ei. Se caută și în câmpurile evenimentelor: programul părinte, amprenta, numele documentului.

- **Se caută toate cuvintele.** Se găsesc rândurile care au toate cuvintele scrise, în forma scrisă sau într-una înrudită; alertele apar primele. Textul pus între ghilimele se caută exact.
- **Literele mari și diacriticele nu contează:** „stefan” găsește și „Ștefan”, și „ȘTEFAN”.
- **Paginile se găsesc și după cuvinte obișnuite**, nu numai după titlu: „stick”, „USB”, „parolă”, „licență”, „custodie”, „conturi”, „raport”. La fel în „Salt rapid la o pagină” (Ctrl + K).
- **Semnele** `_`, `%`, `[` și `\` sunt căutate ca atare; nu țin locul altor litere.
- **Citiți unde s-a căutat.** Lista spune și unde nu s-a căutat, de exemplu în conținutul fișierelor sau în restul cronologiei cazului, care are filtrul ei în „Investigație completă (caz)” → „Cronologie”. „Nimic găsit” este adevărat numai pentru locurile numite acolo.

**Pe un ecran mic**, „Jurnale Windows (EVTX)” strânge filtrele și detaliile în butoanele „Filtre” și „Detalii” și ascunde coloanele mai puțin importante, numite sub tabel.

---

## 1. Ce face aplicația, pe scurt

- **Citește** stația: conturi, setări de securitate, jurnalele Windows. Controlul **nu modifică setările** stației.
- **Judecă** ce a găsit după reguli și după procedurile organizației și spune pentru fiecare verificare: CONFORM, NECONFORM, DE VERIFICAT, NEDETERMINAT sau NU SE APLICĂ ([ce înseamnă](#cum-cititi-rezultatele)).
- **Explică** fiecare rezultat pe înțeles: ce s-a verificat, de ce contează, cum, ce s-a găsit și ce aveți de făcut.
- **Produce** raportul pentru procesul-verbal (PDF), cu amprenta lui (SHA-256), cu care se poate verifica ulterior dacă fișierul a fost schimbat.

Pe ecran apare doar **numele stației** (de exemplu `1234DOC5143SV` sau `NETWS01`). Felul în care lucrează stația nu se alege în aplicație: îl dau modulul instalat și, în Arhipelag și Continent, politica de stație semnată de furnizor.

## 2. Înainte de a începe

1. **Aplicația pornește numai cu drepturi de administrator**: Windows le cere la pornire (sau clic dreapta pe LogAnalyzer → „Executare ca administrator”).
   *De ce:* fără ele, Windows nu lasă citirea jurnalului Security și a politicii de audit.
2. **Prima pornire pe o stație.** Aplicația cere crearea administratorului principal al aplicației: „Cont”, „Nume și prenume”, parolă și „Confirmare parolă”. Țineți parola într-un loc sigur.
3. **Autentificarea** se face cu cardul în cititor (de obicei slotul tastaturii): apăsați „Autentificare cu card” și introduceți PIN-ul în fereastra Windows / SafeNet (aplicația nu vede și nu păstrează PIN-ul). Administratorul principal se poate autentifica și cu cont și parolă.
   Înainte de autentificare citiți „Notificare de utilizare” din stânga ferestrei și bifați „Am citit și accept condițiile de utilizare”; până atunci butoanele de autentificare sunt inactive. Acceptarea se înregistrează în jurnalul sigilat. Textul se scrie în [„Profil de proceduri”](#profil-de-proceduri-regulile-unitatii), la „Notificarea de utilizare”; dacă nu este completat, se folosește textul implicit al aplicației. La deblocarea unei sesiuni deschise nu vi se cere din nou.
4. **Licență expirată: mod doar citire.** La pornire apare fereastra de activare, cu motivul. Dacă licența a expirat, dar este în rest valabilă (semnătura, modulul și stația se potrivesc), apăsați „Continuă în mod doar citire”, apoi autentificați-vă. Sus scrie „Licență expirată — mod doar citire (data expirării …)”.
   - **Puteți** deschide cazurile, citi rapoartele, verifica integritatea și vedea registrele.
   - **Nu puteți** colecta, face controlul stației, face „Raportul controlului (PDF)”, salva registre sau profilul, schimba un caz ori izola un program. Fiecare astfel de buton răspunde „Licență expirată — mod doar citire” și nu face nimic; refuzul se scrie în jurnalul sigilat.
   - **Merg totuși:** monitorul dispozitivelor, care notează mai departe ce se conectează la stație, pentru că o protejează (numerele de înregistrare nu se mai pot schimba); ridicarea unei izolări puse de aplicație (ca stația să nu rămână tăiată de rețea); dezactivarea unui cont sau a unui card; importul unei liste de revocare.
   - **Licența nouă:** cereți-o pentru Hardware ID-ul stației și importați-o cu „Reînnoiește licența” (sus) sau din „Despre și licență” → „Licență nouă / reînnoire”; la întrebarea „Închideți aplicația acum?” răspundeți „Da” și porniți-o din nou. Nu copiați fișierul de mână peste `license.lic`.
   - Dacă ceasul stației a fost dat înapoi, expirarea se măsoară față de ultima oră înregistrată de aplicație, nu față de ceas.
   - La orice altă problemă cu licența (semnătură greșită, alt modul, altă stație, fișier lipsă sau deteriorat) nu există mod doar citire: rămâne fereastra de activare.

**Folderul de date al aplicației (`%ProgramData%\LogAnalyzer`).** Aici stau profilul, persoanele autorizate, registrele și uneltele. La fiecare pornire, înainte de a citi ceva din el, aplicația îl verifică:

- dacă lipsește, îl creează numai pentru Administrators și SYSTEM (celelalte conturi nu au niciun drept, nici citire);
- dacă totul aparține acelor conturi, dar drepturile lasă și alte conturi să citească sau să modifice, le restrânge singură și trece faptul în jurnalul de audit;
- dacă ceva aparține altui cont sau este o legătură (junction, legătură simbolică sau fizică), apare o fereastră cu lista. „Închide aplicația” este alegerea implicită. „Am verificat conținutul: preia folderul” apare activ doar când nu există legături; el închide întâi folderul pentru celelalte conturi, apoi înlocuiește fiecare fișier acceptat cu o copie verificată (octet cu octet, după amprenta SHA-256), deținută de Administrators, și trece în audit căile și amprentele. Un fișier care nu poate fi copiat și verificat oprește preluarea și este numit în mesaj. O legătură se șterge de mână;
- dacă verificarea însăși nu reușește, aplicația spune că folderul **nu a fost verificat**, trece faptul în audit și pornește.

În `%ProgramData%\LogAnalyzer\AuditLogs\LogAnalyzer.<Ediție>` (de exemplu `LogAnalyzer.Standalone`) aplicația ține jurnalul de lucru, câte un fișier pe zi (`SOC_Audit_<data>.log`), și registrul `provenance_ledger.json`. Le pot citi numai administratorii și SYSTEM. Versiunile de dinainte le scriau lângă program, unde le putea citi orice cont; la prima pornire, versiunea nouă le mută singură.

Folderul `auth` își păstrează propria verificare la autentificare. O legătură, un folder sau un fișier prea mare pus în locul jurnalului monitorului nu oprește pornirea: este înlocuit, iar faptul se trece în audit.

## 3. Ecranul „Acasă”

Sus vedeți numele stației și întrebarea **„Ce doriți să faceți?”**.

![Pagina „Acasă” la prima pornire: meniul în stânga, butonul „Pornește controlul” și, sub el, lista de acțiuni](imagini/acasa.jpg)

**„Pornește controlul”** (sau Ctrl + Enter) face controlul dintr-un clic, de la ultimul control; la primul, pe ultimele 90 de zile. Rezultatul apare tot pe „Acasă”, deasupra butonului. Dacă o neconformitate nu are măsură, responsabil și termen, apăsați întâi „Completează măsurile”. Apoi, la „Alte acțiuni” din rezultat: „Raportul controlului (PDF)”, care îl salvează în caz și îl deschide, „Semnează ca ofițer de securitate”, „Exportă pentru ofițer” și „Vezi toate detaliile”. Pentru altă perioadă sau pentru controlul pas cu pas apăsați „Schimbă perioada” (secțiunea 4).

![Pagina „Acasă” după un control: câte verificări sunt NECONFORM, DE VERIFICAT, NEDETERMINAT, CONFORM și NU SE APLICĂ, codul de ancorare, butonul „Completează măsurile” și „Alte acțiuni”](imagini/rezultat-acasa.jpg)

Dedesubt e o listă scurtă de acțiuni; fiecare rând spune într-o propoziție ce face. Restul acțiunilor sunt sub **„Alte acțiuni”**. Pe stația de control, principalele acțiuni sunt:

| Acțiune | Ce face |
|---|---|
| „Verifică această stație” | Deschide controlul pas cu pas. La nivelul „Simplu” rândul lipsește, fiindcă există butonul mare. |
| „Verifică un suport (USB, CD/DVD)” | Deschide „Monitor dispozitive”: ce s-a conectat la stație și numărul de înregistrare al fiecărui mediu. |
| „Cine a lucrat și când” | Conturi, autentificări locale și de la distanță, sesiuni cu drepturi de administrator, cu dovada fiecăreia. |
| „Deschide un control anterior” | Deschide folderul unui caz (cel care conține `case.json`); probele se reverifică. Rezultatul unui **control** mai vechi nu se arată pe ecran: deschideți cazul stației (`LIVE-<numele stației>`), apoi „Investigație completă (caz)” → „Deschide folderul cazului” și PDF-ul din `Control\CONTROL_<data>_<ora>`. |
| „Raportul controlului (PDF)” | PDF-ul pentru procesul-verbal, salvat în caz cu amprentă SHA-256. |

Pe o stație de sprijin pentru răspunsul la incidente, acțiunile sunt „Primește probe de la o stație”, „Ce s-a întâmplat?”, „Ce fac acum?”, „Raport de incident” și „Cazuri deschise”. Rolul acesta îl dă numai o politică de stație semnată de furnizor; fără ea, stația este de control.

La nivelul „Expert”, **„Colectează tot”** din antet face o colectare și analiza ei completă: „Standard”, urmată de controlul stației, pe o stație de control; „Complet” pe una de sprijin. „Colectează acum”, de pe paginile fără date, face același lucru.

Dacă o acțiune nu este disponibilă pe stația dumneavoastră, la clic aplicația spune **de ce** (de exemplu că funcțiile de rețea sunt oprite și cine le poate porni).

## 4. Controlul unei stații, pas cu pas

### 4.1 Pașii controlului

Înainte de primul control, administratorul aplicației completează [„Profil de proceduri”](#profil-de-proceduri-regulile-unitatii) și [registrele](#registrele); altfel multe verificări ies NEDETERMINAT.

Deschideți **„Control stație”** din meniu sau apăsați „Schimbă perioada” pe „Acasă”. Pe ecran apare o singură întrebare odată; mergeți cu **„Înainte”**, reveniți cu **„Înapoi”** sau renunțați cu **„Oprește”**.

1. **„Ce stație?”**: numele stației, ce înseamnă (de exemplu cod unitate, compartiment, număr de înregistrare) și dacă funcțiile de rețea ale aplicației sunt oprite sau pornite. Regulile aplicate depind de modul; nu se aleg aici. La „Înainte”, o dată la fiecare pornire a programului, se deschide fereastra „Scopul cazului stației” ([secțiunea 4.5](#raportul-pentru-procesul-verbal)).
2. **„Procesul-verbal anterior (opțional)”**: scrieți codul de ancorare de pe procesul-verbal anterior. Puteți lăsa gol, de exemplu la primul control.
3. **„Ce perioadă?”**: „De la ultimul control”, „Ultimele 30 de zile”, „Ultimele 90 de zile” sau „Interval ales de mine”. Fără un control anterior, aplicația verifică 90 de zile și vă spune asta. Când scopul are o perioadă care cuprinde ziua de azi, controlul începe în prima ei zi, la ora 00:00 (ora României); perioada unui ordin care s-a încheiat nu se preia.
4. **„Ce proceduri?”**: secțiunile profilului de proceduri după care se judecă stația. O secțiune nedefinită nu poate da CONFORM ([cum se completează](#profil-de-proceduri-regulile-unitatii)). Tot aici completați cine controlează, funcția, numărul de înregistrare și „Marcaj (nivel)”, marcajul raportului ([secțiunea 4.5](#raportul-pentru-procesul-verbal)).

La întrebarea M01, despre acreditare, puteți scrie lângă „Da” și data până la care este valabilă. Dacă la data controlului acreditarea expirase, răspunsul se socotește abatere, ca un „Nu”. În ultima ei zi, acreditarea este încă valabilă.

La ultimul pas butonul devine **„Pornește controlul”**. Controlul durează de la câteva secunde la câteva minute.

### 4.2 Rezultatul

După control, pagina arată întâi constatarea și filele cu verificările. Sub ele urmează fișa rezultatului, măsurile pentru neconformități, semnătura ofițerului de securitate, comparația cu controlul anterior și, la sfârșit, registrele. Un răspuns „NU” dat de dumneavoastră la o întrebare a controlorului se numără în constatare, la fel ca o verificare NECONFORMĂ, și cere o măsură; numărul lui este scris separat de verificările automate, și pe „Acasă”.

Fișa rezultatului are patru răspunsuri: „Există o problemă?”, „Cât de grav?”, „Sunt probele de încredere?”, „Ce s-a găsit?”. Dedesubt, **„Ce urmează?”** listează pașii recomandați. Tot aici sunt butoanele:

- **„Raportul controlului (PDF)”**, **„Salvează o copie…”** și **„Exportă pentru ofițer”** ([secțiunea 4.5](#raportul-pentru-procesul-verbal));
- **„Compară cu controlul anterior”**: ce s-a schimbat de la ultimul control;
- **„Deschide folderul rapoartelor”**;
- **„Control nou”**: golește pagina pentru controlul următor (vedeți mai jos ce rămâne completat).

**„Sunt probele de încredere?”** spune doar ce s-a verificat: fie „Sursele citite acoperă toată perioada controlului (… zile).”, fie „Probe parțiale:” urmat de cel mult trei motive, cel mai important primul (fără drepturi de administrator, surse necitite, jurnale care acoperă doar o parte din perioadă, jurnale șterse, verificări nefăcute). La NEDETERMINAT aplicația spune și cauza: regula instituției necompletată în Profilul de proceduri, registru lipsă, sursă care nu a putut fi citită, control anterior făcut cu un cod mai vechi sau cauză necunoscută.

Dacă o sursă a stației nu poate fi citită, controlul continuă; verificările care depind de ea apar NEDETERMINAT, iar sursa este trecută la „Surse lipsă sau incomplete”.

**„Control nou” și ce ați scris.** Dacă apăsați „Control nou” cât timp răspunsurile, observațiile, măsurile, numărul de înregistrare sau marcajul nu sunt într-un raport salvat, aplicația întreabă dacă le păstrați („Da” = rămân completate, „Nu” = se șterg, „Anulare” = rămâneți la controlul de pe ecran); la repetarea controlului ele rămân completate. După ce raportul a fost salvat, ce ați scris pentru el se golește la controlul următor, ca să nu ajungă în raportul altui control. Un control rămâne în caz numai dacă ați salvat raportul lui: apăsați întâi **„Raportul controlului (PDF)”**.

### 4.2.1 Măsurile pentru neconformități

Raportul pentru procesul-verbal nu se poate face cât timp o neconformitate nu are măsură, responsabil și termen: aplicația spune într-o singură frază câte sunt, iar butonul **„Completează măsurile”** (și pe pagina „Acasă”) duce la tabel. Celulele care lipsesc sunt marcate.

1. **„Completează măsurile propuse”** completează doar măsurile goale, din recomandarea verificării. Fiecare rămâne marcată ca propunere până o acceptați (**„Acceptă”** pe rând sau **„Acceptă propunerile”**, care se consemnează în jurnalul aplicației) ori o modificați. O propunere neacceptată nu intră în raport ca măsură hotărâtă. O verificare fără recomandare rămâne goală și o scrieți dumneavoastră.
2. Pentru mai multe rânduri scrieți o singură dată la **„Responsabil:”** și la **„Termen (zz.ll.aaaa):”** (sau apăsați **„30 de zile”**, **„60 de zile”**, **„90 de zile”**), apoi **„Aplică la rândurile necompletate”** sau **„Aplică la rândurile selectate”**. Un termen din trecut este refuzat.
3. **„Lista neconformităților (document de lucru)”** tipărește neconformitățile, proba pe scurt, măsura propusă și loc pentru responsabil și termen. Pe fiecare pagină scrie **„DOCUMENT DE LUCRU — nu este raportul pentru procesul-verbal”**. Se salvează în caz, în folderul „Documente_de_lucru”, nu se semnează și nu ține locul raportului.
4. O măsură pe care programul nu o poate închide, fiindcă numai organizația știe dacă s-a rezolvat, se închide cu **„Închide de ofițer…”**, cu motiv. Raportul scrie numele și motivul, separat de ce a constatat aplicația.

Dacă schimbați un răspuns „NU” în „Da”, măsura scrisă pentru el rămâne în tabel, închisă, cu această explicație; la un nou „NU” se deschide din nou, cu textul scris.

![Pagina „Control stație”, sub verificări: răspunsurile la „Există o problemă?”, „Cât de grav?”, „Sunt probele de încredere?” și „Ce s-a găsit?”, apoi tabelul „Neconformități: măsuri, responsabili și termene”](imagini/masuri.jpg)

### 4.3 Verificările: listă în stânga, explicație în dreapta

În fila **„Verificări”** fiecare rând este o verificare (codul ei, de exemplu `P04`, titlul și ce s-a găsit). Prima verificare este deja aleasă; **dați clic pe oricare rând** și în dreapta apare:

- rezultatul și ce înseamnă (de exemplu „NECONFORM: ce s-a găsit încalcă regula…”);
- **Ce verificăm**, **De ce contează**, **Cum a verificat aplicația**;
- **Ce s-a găsit** și **Cum se citește rezultatul**;
- **Ce faceți**: pasul concret;
- **Codurile care apar, pe înțeles**: fiecare cod din probe (de exemplu „Security 1102”, „S-1-5-32-544”, „Services\USBSTOR\Start”) cu ce este, de ce contează și ce înseamnă valoarea;
- **Probele**: înregistrările exacte pe care se bazează rezultatul, cu jurnalul, numărul înregistrării și ora.

![Fila „Verificări”: lista verificărilor în stânga, cu rezultatul, codul și ce s-a găsit; în dreapta, explicația verificării A02, „Dimensiunea jurnalului Security”](imagini/verificari.jpg)

Butonul **„Copiază explicația (pentru procesul-verbal)”** copiază totul ca text, gata de lipit în document.

Din lista de deasupra tabelului, în dreapta (la început „Toate”), alegeți să vedeți doar NECONFORM, doar DE VERIFICAT etc.

**Sfârșitul suportului Windows.** Verificarea S03 spune până când primește stația actualizări de securitate, după tabelul aplicației (edițiile LTSC/LTSB au datele lor). La o investigație apare și o constatare, când suportul s-a încheiat sau se încheie în cel mult 90 de zile după colectare.

### 4.4 Celelalte file

- **„Verificări făcute de dumneavoastră”**: lucruri care nu se pot vedea din calculator. Uitați-vă și răspundeți „Da”, „NU”, „Nu am putut verifica” sau „Nu se aplică”. „Nu se aplică” cere motivul. Răspunsurile și motivele intră în raport.
- **„Informații clasificate”**: fișierele din folderele clasificate ale profilului de proceduri, cine le-a accesat și pe unde au ieșit. Rândurile cu ieșiri nejustificate sunt primele; la clic apar ieșirile, probele și accesele.
- **„Utilizatori”**: pentru fiecare persoană, autentificările la tastatură, cele de la distanță (RDP), eșecurile, sesiunile cu drepturi de administrator, prima și ultima activitate.
- **„Cronologia acțiunilor”**: cine a făcut ce și când (conturi create, jurnale șterse, suporturi conectate, programe instalate). La clic pe un rând, dedesubt apare ce înseamnă codul din coloana „Probă”.

### 4.5 Raportul pentru procesul-verbal

Apăsați **„Raportul controlului (PDF)”**.

**Scopul cazului.** După fiecare pornire a programului, la primul control sau la prima investigație pe această stație se deschide fereastra **„Scopul cazului stației”**, completată cu datele de data trecută: scop, aprobator, sisteme în scop, perioada, motivul, categoria sistemului (în ediția „Insula” fără „Conectat”), clasificare, observații, actul care autorizează și marcajul.

- La un control nou schimbați „Aprobator”, „Actul care autorizează” și perioada, apoi apăsați „Confirmă scopul”. Ce ați schimbat se scrie în cazul stației și în jurnalul de audit. Rapoartele făcute de acum tipăresc datele noi; cele salvate rămân cum sunt.
- Pentru alt control, fără să reporniți programul, deschideți fereastra din nou cu „Schimbă scopul…”, pe pagina „Control stație”.
- Cu „Mai târziu” controlul poate rula, dar raportul nu se face până nu confirmați scopul.
- Probele aduse de pe altă stație au scopul lor, scris la investigație.

![Fereastra „Scopul cazului stației”: scop, aprobator, sisteme în scop, perioada, motivul, categoria sistemului, clasificare, observații, actul care autorizează și marcajul raportului; jos, „Confirmă scopul” și „Mai târziu”](imagini/scopul-cazului.jpg)

**Marcaj raport.** În aceeași fereastră scrieți, la „Marcaj raport”, marcajul de clasificare pe care îl cere unitatea (de exemplu SECRET DE SERVICIU). Câmpul pornește cu „Nivelul stației” din „Profil de proceduri”; îl puteți schimba sau goli înainte de „Confirmă scopul”. Îl vedeți și îl puteți schimba și înainte de tipărire: la control, la pasul 4, în „Marcaj (nivel)”; la investigație, în formular; la registre, lângă butonul de tipărire. Aplicația îl tipărește exact cum l-ați scris, în antetul și în subsolul fiecărei pagini a rapoartelor (investigație, verificări, confruntare între stații, incident, control, transfer). Marcajul **nu este verificat de aplicație** (nu se potrivește automat cu conținutul și nu se aplică pe paragrafe): dumneavoastră hotărâți dacă este cel corect. Dacă goliți câmpul, raportul scrie „Fără marcaj introdus”; cuvinte precum „neclasificat” sau „NESECRET” nu sunt acceptate ca marcaj. Raportul de investigație poartă „Document în lucru — cazul nu este închis” până la închiderea cazului.

Raportul se salvează în cazul stației, cu amprenta lui; locul lui apare sub buton, cu „Deschide raportul” și „Deschide folderul”. Dacă în cazul stației nu se mai scrie, fiindcă a fost închis, raportul nu se salvează: deschideți cazul din „Cazuri recente” și cereți aprobatorului lui să îl redeschidă, din „Flux de lucru”, cu un motiv. Pentru o copie în alt loc apăsați „Salvează o copie…”; originalul rămâne în caz. Raportul conține verificările, pe ce se bazează fiecare și golurile de probă (sursele care nu au putut fi citite și ce înseamnă asta pentru control). Prima pagină spune pe scurt dacă stația respectă regulile, ce nu este conform, cine răspunde de măsuri și până când, și ce nu s-a putut verifica.

**Semnătura ofițerului.** Pe fiecare raport scrie: „Fără semnătura electronică calificată a ofițerului de securitate acesta NU este raport oficial”. Pentru semnare apăsați „Semnează ca ofițer de securitate”; ofițerul introduce cardul, iar Windows cere PIN-ul. „Exportă pentru ofițer” pune raportul și copia jurnalului pentru CD-R într-un folder nou. „Verifică raport semnat…” controlează un raport primit. Dacă după semnare nu se poate scrie jurnalul sau codul de ancorare, raportul rămâne semnat, iar pagina spune unde este fișierul și ce nu s-a putut face.

**O singură dată pe fiecare stație (și pe stația ofițerului), înainte de prima semnătură:**

1. După un control, sub rezultat, un administrator al aplicației apasă „Ofițeri de securitate…”, cu cardul ofițerului în cititor, și trece amprenta afișată pe procesul-verbal. Fără acest pas semnătura este refuzată.
2. Apasă „Importă autorități de certificare și liste de revocare…” și alege certificatul autorității și lista de revocare (CRL), aduse pe un suport.
3. La „Verifică raport semnat…” scrieți amprenta de pe procesul-verbal. Fără amprentă, autoritate sau listă de revocare verdictul rămâne „VALID, DAR NEOFICIAL”. Același verdict îl primește un raport trecut în jurnalul de audit doar înainte de ultima resigilare.

### 4.6 Colectarea pentru investigație: ce aduce profilul „Complet”

În ecranul de investigație, la nivelul „Expert”, câmpul „Profil:” alege ce se colectează; la „Simplu” se face colectarea „Standard (+ SRUM)”. Profilul „Complet (+ hive-uri utilizatori, Coș $I)” aduce, pe lângă ce aduce „Standard”, urmele de activitate ale **fiecărui profil de utilizator** de pe stație. Un „hive” este un fișier în care Windows ține o parte din registrul lui; fiecare utilizator le are pe ale lui. Fișierele utilizatorilor doar se citesc. Pentru cele pe care Windows le ține ocupate se fac copii de umbră temporare ale discului, de către aplicație sau de unealta Windows `esentutl`; ele se șterg după copiere, iar raportul spune câte a făcut aplicația și dacă ștergerea vreuneia nu este confirmată. Când spațiul rezervat lor este plin, Windows le șterge singur pe cele mai vechi. Windows poate înregistra și pornirea aplicației. Este nevoie de drepturi de administrator: fără ele aplicația scrie că nu a colectat nimic și de ce.

- **Istoricul de navigare** (și la „Standard”) din Chrome, Edge, Brave și Firefox. Dintr-un fișier de istoric se citesc cel mult ultimele 300 000 de vizite și ultimele 300 000 de descărcări; dacă au fost mai multe, un gol spune câte au rămas necitite. Din fiecare adresă, titlu sau cale se păstrează cel mult 2 048 de caractere; ce a fost scurtat se termină cu „… (tăiat)”. O vizită arată că pagina a fost încărcată în browser, nu că omul a citit-o.
- **Programe pornite și cameră/microfon.** Pe Windows 11 22H2 și mai nou (nu pe Server) se copiază, cu drepturi de administrator, și listele PCA din `C:\Windows\appcompat\pca`: ce programe au fost pornite din interfața Windows și când ultima dată, nu cine le-a pornit. Din registrul fiecărui cont colectat și din registrul stației se citește ultima folosire a camerei și a microfonului: programul și ora, nu ce s-a filmat sau înregistrat.
- **Istoricul camerei și al microfonului** (și la „Standard”, pe Windows 11 22H2 și mai nou, cu drepturi de administrator): aproximativ ultimele 30 de zile, din `CapabilityAccessManager.db`. Windows ține fișierul numai pentru un serviciu al lui; aplicația îl citește cu dreptul administratorului de a face copii de rezervă și nu schimbă nimic la el. Arată ce program a folosit camera, microfonul, locația sau captura de ecran și când; nu ce s-a filmat, s-a înregistrat sau se vedea pe ecran.
- **Telefoanele legate** (și la „Standard”): pentru fiecare profil se notează dacă un telefon este sau a fost legat prin „Legătura cu telefonul” din Windows. Mesajele, contactele și pozele nu se deschid și nu se copiază.
- **Ecranele legate la stație** (la orice nivel, cu drepturi de administrator): producătorul, numele, seria și ultima conectare, din registrul stației. Nu arată ce s-a văzut pe ecran.
- **Ce a citit și a scris pe disc fiecare program** (și la „Standard”), din SRUM: un rând pentru fiecare program, cont și zi. Ziua este în ora internațională (UTC), iar o oră este socotită în ziua în care a început. Nu arată ce fișiere au fost citite sau scrise.
- **Cheile de registru șterse** se caută în fiecare fișier de registru. Dacă un fișier are peste 512 niveluri de chei, prea multe chei sau căutarea depășește 3 minute, cheile lui șterse nu se mai caută, iar raportul spune de ce.
- **NTUSER.DAT** și **UsrClass.dat** (`AppData\Local\Microsoft\Windows`) ale fiecărui profil din lista de profiluri a Windows (cheia `ProfileList`): se copiază dintr-o copie de umbră (VSS) cu `esentutl /vss`, la fel ca Amcache. Baza SRUM și jurnalele ei se iau împreună, dintr-o singură copie de umbră făcută de aplicație. Profilurile de serviciu (S-1-5-18, 19, 20) se iau doar dacă au hive. Jurnalele de tranzacții ale hive-urilor (`.LOG1`, `.LOG2`) nu se copiază.
- **Coșul de reciclare**: fișierele `$I` din `$Recycle.Bin\<SID>` de pe fiecare volum fix (ora ștergerii, calea inițială, dimensiunea). Pentru fiecare `$I` se notează doar **dacă fișierul `$R` (conținutul) exista și ce dimensiune avea** în momentul colectării; **conținutul `$R` nu se copiază niciodată**.
- **Filele din Notepad** (Windows 11): fișierele în care Notepad păstrează filele deschise, cu textul celor nesalvate.
- **Transcrierile PowerShell**: sesiunile salvate ca text de Windows sau de utilizator, cu comenzile și răspunsurile lor. Pot cuprinde parole și date personale.
- Fiecare copie primește amprenta SHA-256 în momentul colectării, iar în notele probei apar SID-ul și profilul.
- Ce nu s-a putut lua apare ca lacună, cu motivul: lipsa drepturilor, copia de umbră indisponibilă sau eșuată, folderul profilului lipsă sau necitibil, hive lipsă, Coș necitibil, limite atinse (cel mult 200 de profiluri, 10 000 de fișiere `$I` pentru un SID și 20 000 în total, un `$I` de cel mult 128 KiB). Legăturile (joncțiuni, legături simbolice) din calea profilului sau din Coș nu se urmează, iar folderele al căror nume nu este un SID se omit cu o notă.

### 4.7 „Activitatea utilizatorului”: ce arată fila și ce înseamnă orele

În pagina **„Investigație completă (caz)”**, secțiunea **„Activitatea utilizatorului”** listează urmele pe care Windows le păstrează în profilul fiecărui utilizator și în Coșul de reciclare: **ShellBags** (foldere afișate în Explorer), **RecentDocs** (documente recente), **Office MRU** (fișiere deschise recent în Word, Excel etc.), **Mesaje Office** (documente numite în întrebările Office), **Conexiuni spre alte calculatoare** (Remote Desktop, unități de rețea, PuTTY, WinSCP), **Căutări în Explorer** (textele scrise în caseta de căutare) și **Coșul de reciclare ($I)** (elemente șterse). Mesajele Office vin din jurnalele Windows, care se colectează la orice nivel, dar nu și de pe altă stație (vezi 4.8); celelalte apar doar dacă investigația a folosit profilul de colectare „Complet” (vezi 4.6) sau dacă ați importat hive-urile și fișierele `$I`; fără ele fila spune că nu există nicio urmă, ceea ce **nu dovedește** că nu s-a întâmplat nimic.

Coloanele sunt: **Relevanță** (folder clasificat din profilul de proceduri, volum amovibil sau „—”), **Sursă**, **Cale**, **Ora**, **Ce înseamnă ora**, **Utilizator / SID** (profilul, sau SID-ul proprietarului pentru Coș), **Detalii** și **Probă**. Rândurile din foldere clasificate sau de pe volume amovibile sunt primele. Deasupra tabelului sunt numărătorile și explicația orelor.

**Ce înseamnă ora, pe sursă (nu este niciodată „ora accesului”):**

- **ShellBags**: ultima actualizare a intrării folderului de către Explorer (ora cheii BagMRU). Nu este prima deschidere și nu dovedește că un fișier a fost citit, doar că Explorer a afișat folderul. Doar cea mai nouă intrare din cheie are ora cheii; celelalte apar „fără oră”. Orele din interiorul elementului (data DOS, rezoluție 2 secunde, ora locală fără fus) sunt ale folderului însuși și apar doar la Detalii.
- **RecentDocs**: ora cheii, valabilă doar pentru cea mai nouă intrare. RecentDocs păstrează numai numele documentului, nu calea întreagă, deci nu poate fi legat de un folder.
- **Office MRU**: ultima deschidere a fișierului de către aplicația Office (UTC).
- **Mesaje Office**: ora la care Office a scris mesajul în jurnalul lui, de exemplu „Doriți să salvați modificările?”. Documentul poate să nu mai existe. Mesajul nu arată contul și nici răspunsul.
- **Conexiuni spre alte calculatoare**: ultima scriere a cheii din registru, nu ora unei conexiuni. O adresă doar salvată în PuTTY sau WinSCP nu arată o conexiune. Parolele salvate nu sunt citite.
- **Căutări în Explorer**: ora cheii, valabilă doar pentru cea mai nouă căutare. Textul nu arată ce s-a găsit și nici ce s-a deschis.
- **Coș de reciclare**: ora ștergerii (UTC), calea inițială și dimensiunea. Dacă fișierul `$R` lipsește, textul spune „conținut golit sau eliminat”: asta nu înseamnă că elementul nu a existat. Ștergerea definitivă (Shift+Del) nu lasă urme în Coș.

**Când deschideți din nou un caz:** folderele clasificate ale profilului folosit, literele suporturilor amovibile confirmate de stație și câmpurile proprii fiecărui fel de urmă se salvează în caz (`Analysis/user_activity.json`). Un caz mai vechi, fără acest fișier, arată „neevaluabil la redeschidere: profilul și literele confirmate nu au fost salvate cu acest caz”; rulați din nou investigația pentru a-l evalua. Răspunsul la „Ce s-a șters și de cine?” este în `Analysis/deletions.json`; fără acest fișier, el este refăcut din cronologie, care nu păstrează toate conturile și comenzile.

**Când un folder clasificat poate lipsi din rezultat:**

- ShellBags păstrează căile cum le-a arătat Explorer („Documente\Clasificat”, „Desktop\…”, „Descărcări\…”, „Rețea\server\share\…”). Aplicația le transformă în calea întreagă numai dacă știe folderul profilului, scris la colectarea de pe stație în nota probei „Profil `<SID>` (`<cale>`)”.
- Un fișier de registru importat are calea de pe calculatorul pe care faceți investigația, nu de pe stație: căile lui nu se transformă, iar rândul spune asta.
- Un folder mutat de la locul lui (OneDrive, alt disc) este căutat la locul obișnuit din profil și poate să nu se potrivească.
- RecentDocs păstrează numai numele documentului: nu se potrivește niciodată cu un folder.
- Numele scurte 8.3 și legăturile simbolice nu sunt rezolvate. Litera unității se ia numai din calea arătată de Explorer.

**Regulile care citesc aceste urme** (apar la Constatări și în fila „Integritate air-gap”):

| Regula | Ce caută |
|---|---|
| `USER-ACTIVITY-CLASSIFIED` | un folder clasificat în ShellBags, în Office MRU sau în listele ferestrei Deschide/Salvează |
| `USER-ACTIVITY-REMOVABLE` | căi pe litera unui suport amovibil din istoricul dispozitivelor din caz; la alte litere decât C:, „posibil amovibilă”, cu incertitudinea scrisă |
| `USER-ACTIVITY-DELETED` | elemente din Coș șterse dintr-un folder clasificat sau de pe un volum amovibil |

Sunt urme slabe și indirecte: rezultatul este **DE VERIFICAT**, niciodată NECONFORM numai din ele, iar severitatea este provizorie. Legătura cu un suport se face după **litera** unității, care poate fi refolosită, nu după seria volumului.

**Listele ferestrei Deschide/Salvează** (OpenSaveMRU: fișierul ales; LastVisitedMRU: ultimul folder folosit de un program) arată numai că un fișier sau un folder a fost ales într-o fereastră a unui program, nu că a fost citit, scris sau copiat. Ora aparține numai celei mai recente alegeri din listă. O cale aflată și în lista „*”, și în lista extensiei ei, se numără o singură dată.

**În raport:** raportul investigației are, după constatări, un paragraf „Activitatea utilizatorului” (numărători, cele mai relevante urme, cu ora și ce înseamnă ea). Raportul de control nu cuprinde aceste urme: secțiunea 3b spune că activitatea utilizatorului nu a fost evaluată de acest raport. **Ce nu citește aplicația:** marcajul pe care Windows îl pune pe fișierele descărcate (`Zone.Identifier`, „Mark-of-the-Web”) și jurnalele de tranzacții ale hive-urilor (`.LOG1`, `.LOG2`).

### 4.8 Colectarea de pe altă stație (cu un suport)

În Arhipelag și Continent puteți lua probe de pe o stație la care nu ajungeți cu aplicația. Aplicația scrie un script, `Colectare_<stație>.ps1`, pe care un administrator îl rulează pe stația aceea. Scriptul nu folosește rețeaua și nu schimbă setările stației. Pentru fișierele pe care Windows le ține ocupate poate face o copie de umbră temporară, pe care o șterge; dacă una rămâne, rezultatul o spune. Probele, cu amprentele lor SHA-256, se scriu într-un folder, lângă script.

1. La nivelul „Expert”, în „Investigație completă (caz)” → „Colectare de pe altă stație (cu un suport)”, scrieți numele calculatorului la „Stația țintă (nume calculator):” și motivul la „Justificare:”.
2. Registrul fiecărui cont se ia numai dacă bifați „Include hive-urile utilizatorilor (NTUSER.DAT, UsrClass.dat: istoric personal)”. Consumul programelor (SRUM), fișierele deschise recent și transcrierile PowerShell se iau numai dacă bifați „Include istoricul personal (SRUM, fișiere recente, transcrieri PowerShell)”. Filele din Notepad, cu textul celor nesalvate, și indexul Windows Search, în care pot fi fragmente din conținutul fișierelor, se iau de fiecare dată.
3. Apăsați „Autorizează și generează pachetul…” și salvați scriptul pe un suport înregistrat. Cererea, cu justificarea ei, se trece în cazul stației pe care lucrați. Pagina arată apoi, în pași numerotați, ce aveți de făcut pe cealaltă stație.
4. Pe stația numită, un administrator deschide „Windows PowerShell” cu „Executare ca administrator” și rulează scriptul, de exemplu: `powershell -NoProfile -ExecutionPolicy RemoteSigned -File "E:\Colectare_STATIE-01.ps1"`. Pe alt calculator scriptul se oprește și nu colectează nimic.
5. Aduceți înapoi folderul întreg, `LA_<stație>_<data și ora>`. Apăsați „Verifică și importă pachetul…” și alegeți-l. Aplicația verifică cererea, stația și amprenta fiecărui fișier. Un pachet schimbat sau incomplet nu se importă, iar pagina spune de ce.
6. Fișierele acceptate se adaugă la lista de probe: porniți analiza. Pagina numește și ce lipsea pe stație sau nu s-a putut copia.

**Ce aduce:** jurnalele Windows, registrul stației, activitățile planificate, jurnalul firewall-ului și al instalării dispozitivelor, detecțiile Microsoft Defender, numele fișierelor de pe discul sistemului, indexul Windows Search, filele din Notepad, jurnalele AnyDesk, TeamViewer și RustDesk și urmele programelor pornite (Prefetch, Amcache). Pe Windows 11 22H2 și mai nou aduce și listele PCA: ce programe au fost pornite din interfața Windows și când ultima dată, nu cine le-a pornit.

**Ce nu aduce niciodată:** istoricul de navigare, parolele și cookie-urile salvate în browser (cookie-urile sunt fișierele prin care un site recunoaște browserul), istoricul camerei și al microfonului, telefoanele legate, mesajele Office, jurnalul volumelor NTFS (cât a stat montat un stick, spațiul lui liber, numărătoarea ștergerilor), jurnalul Partition/Diagnostic (discurile și stickurile conectate), jurnalul tipăririlor, jurnalul de modificări al discului, Coșul de reciclare și istoricul comenzilor PowerShell al fiecărui cont.

**Păstrați pachetul ca pe un document cu parole.** Registrul stației se copiază întreg. Dacă stația pornește singură cu o parolă salvată, parola este în el, iar în registrul unui cont pot fi parolele salvate în WinSCP. Aplicația nu le arată.

## 5. Cum citiți rezultatele

| Rezultat | Ce înseamnă | Ce faceți |
|---|---|---|
| **CONFORM** | Ce s-a verificat corespunde regulii. | Nimic. |
| **NECONFORM** | Ce s-a găsit încalcă regula. | Se trece în procesul-verbal și se cere remedierea (vezi „Ce faceți” în explicație). |
| **DE VERIFICAT** | Aplicația arată faptele, dar doar organizația poate spune dacă erau aprobate. | Comparați cu documentele: registre, aprobări, liste de software. |
| **NEDETERMINAT** | Nu s-a putut stabili. Nu înseamnă nici bine, nici rău. | Citiți cauza scrisă la verificare: regulă necompletată în „Profil de proceduri”, registru lipsă sau gol, sursă necitită. Completați ce lipsește și rulați din nou; dacă sursa rămâne necitită, notați asta. |
| **NU SE APLICĂ** | Regula nu privește ediția sau configurația aceasta; motivul este scris la verificare. Nu se numără nici ca abatere, nici ca verificare făcută. | Nimic. |

**Important:** lipsa urmelor nu dovedește că un lucru nu s-a întâmplat. De aceea, de exemplu, faptul că nu s-a găsit niciun stick USB apare DE VERIFICAT, nu CONFORM: jurnalele au o istorie limitată.

### 5.1 Cum verificați dumneavoastră o constatare

Butonul „Verifică” de la o constatare arată verificarea automată, făcută de aplicație. Ca să verificați dumneavoastră, cu instrumente obișnuite din Windows:

1. Deschideți „Arată dovezile”: sub tabel apare „Cum se verifică”. În raportul de investigație (PDF) aceiași pași sunt la fiecare constatare, sub „Cum verificați”; pașii tipăriți deja la altă constatare nu se repetă, ci se spune unde sunt.
2. Urmați pașii în ordine. Fiecare numește instrumentul (Event Viewer, PowerShell, Registry Editor, Proprietăți fișier), comanda sau calea exactă și ce trebuie să comparați. Dacă numele din dovadă conține caractere care ar schimba comanda, el lipsește din ea: comanda arată toată lista, iar numele se caută acolo.

Două exemple:

- **Un fișier din caz:** `Get-FileHash -Algorithm SHA256` trebuie să dea amprenta din raport.
- **O înregistrare din jurnalul de evenimente:** o comandă `Get-WinEvent` pe copia din caz, apoi, dacă jurnalul original este cunoscut, aceeași înregistrare în Event Viewer. Windows scrie peste înregistrările vechi: dacă ea nu mai este pe stație, contează copia din caz.

Comenzile doar citesc. Singura excepție este încărcarea unui fișier de registru: se face numai pe o copie de lucru, sub numele `LA_VERIFY`, și se descarcă la final. Procesele și conexiunile sunt cele din momentul colectării și se pot reverifica numai din copia din caz. Dacă pentru o dovadă nu există procedură, apare „Verificare de specialist”, fără nicio comandă.

## 6. Mediile de stocare și dispozitivele

Pagina **„Monitor dispozitive”** urmărește mediile de stocare și dispozitivele conectate din exterior. La nivelul „Simplu” are fila „Monitor în timp real”; la „Expert” apar și „Acum”, „Toate dispozitivele”, „Protecțiile Windows” și „Confruntare între stații”. Filele „Acum” și „Toate dispozitivele” arată și restul mediilor cunoscute de stație (discuri interne, unități de rețea, discuri virtuale ISO/VHD).

**„Monitor în timp real”** pornește singur cu aplicația, fără niciun buton, și vede numai cât timp aplicația rulează.

- **Ce apare:** stick USB, card de memorie, disc extern, unitate optică, telefon sau tabletă (MTP, PTP, ADB), cameră foto/video, scaner, imprimantă, adaptor de rețea, Wi-Fi sau modem USB, dispozitiv Bluetooth, tastatură și mouse externe, cititor de carduri (cardul introdus are rândul lui) și cititor de carduri smart.
- **Ce nu apare:** hub-urile și controlerele USB, discurile interne, camera, tastatura și touchpad-ul integrate, radioul Bluetooth, adaptoarele virtuale (Hyper-V, VPN) și celelalte componente interne.
- **Un rând pentru fiecare dispozitiv fizic.** Un telefon, un mouse sau o tastatură pe care Windows le vede ca mai multe dispozitive au un singur rând, de tipul funcției principale (un mouse cu colecții de tastatură pentru macro-uri este „Mouse extern”). Adaptorul USB-SATA al unui disc extern face parte din rândul discului.
- **Lista arată implicit dispozitivele conectate sau deconectate care au fost conectate la stație ca medii de stocare sau dispozitive externe**, cu istoricul conectărilor. Rândul rămâne și după ce dispozitivul a fost scos, și după repornirea aplicației. Filtrul „Conectate acum” arată numai ce este prezent și nu șterge nimic.
- **Ordinea:** întâi cele conectate, apoi cea mai recentă conectare. Un clic pe antetul unei coloane o schimbă.

| Coloana | Ce arată |
|---|---|
| „Stare” | cerc verde cât timp dispozitivul este conectat, gri după ce a fost scos, roșu când cere atenție, și starea scrisă: „Conectat”, „Deconectat”, „Nu funcționează (fără driver)” sau „Dezactivat” |
| „Nume”, „Tip”, „Producător”, „Model”, „VID”, „PID” | ce este dispozitivul |
| „Serie” | seria lui; „fără serie unică”, dacă a inventat-o Windows; „fără serie unică (serie generică)”, dacă este același caracter repetat (de exemplu 000000000000). O astfel de serie nu se compară pentru clone |
| „Capacitate”, „Literă”, „Etichetă” | numai la mediile de stocare. Capacitatea este scrisă întâi cum o arată Windows, apoi cum scrie pe etichetă: „14,9 GB (16 GB pe etichetă)” |
| „Utilizator” | contul conectat la consolă în momentul conectării; „—”, dacă nu era nimeni |
| „Prima apariție”, „Ultima conectare”, „Ultima deconectare” | data și ora, cu secunde, pe ceasul ales la „Ora din tabele” ([secțiunea 10](#setari)) și scris în antet |
| „Nr. de înregistrare” | numărul din evidența unității; îl scrieți aici |
| „Registru” | „Înregistrat” sau „Neînregistrat” |
| „Alertă” | de ce cere atenție |

**Numărul de înregistrare.** Scrieți-l în coloana lui pentru fiecare mediu de stocare (se poate și pentru orice alt dispozitiv). Fiecare schimbare se trece în jurnalul de audit al aplicației, cu valoarea veche, cea nouă, operatorul și ora. Un card dintr-un cititor este recunoscut după seria volumului și capacitate: același card își păstrează rândul și numărul și, odată înregistrat, nu mai dă alertă. Aceeași serie cu altă capacitate sau alt producător apare ca rând separat, marcat „serie duplicată – posibilă clonă”, și dă alertă critică. Cu licența expirată numărul de înregistrare nu se mai schimbă.

**Mesajele.** La fiecare conectare apare sus, pe orice pagină, un mesaj: albastru pentru informare, **roșu cu sunet** pentru un mediu de stocare fără număr de înregistrare, o serie dublă sau, pe o stație izolată, un telefon, un dispozitiv Bluetooth, un adaptor Wi-Fi, un modem sau un adaptor de rețea USB. „Vezi dispozitivul” vă duce la el, „Am văzut” închide mesajul. Același dispozitiv și același fel de alertă dau cel mult un mesaj la 10 minute, iar la peste 20 de mesaje pe minut restul se rețin; pagina arată „N alerte suprimate”. Fiecare alertă rămâne totuși în jurnalul monitorului și în jurnalul de audit sigilat.

**Verificarea suportului introdus.** Un stick, un card de memorie sau un disc extern este verificat singur de fiecare dată când îl introduceți, cât timp aplicația rulează. Se caută semne suspecte la rădăcină și pe primul nivel de foldere: pornire automată (`autorun.inf`), foldere ascunse, scurtături, programe la rădăcină și programe ascunse în foldere. Nu este un antivirus: „nimic suspect la rădăcină și primul nivel” nu înseamnă că suportul este curat.

- Dacă găsește ceva, sus în pagina „Monitor dispozitive” apare „ATENȚIE …”, cu sunet și cu ce s-a găsit. Nu deschideți nimic de pe suport; anunțați responsabilul de securitate.
- Verificarea se poate cere din nou, fără să scoateți suportul, cu „Verifică suportul introdus” (fila „Acum”, nivelul „Expert”).
- Verificarea nu rulează și nu scrie nimic pe suport. Citește numele fișierelor și conținutul scurtăturilor, ceea ce poate schimba ora ultimei accesări a scurtăturilor. Un suport care este probă se introduce în stație numai printr-un dispozitiv care blochează scrierea.

**„Istoric”**, pe fiecare rând, deschide evenimentele dispozitivului **din jurnalul sigilat**: prima apariție, conectări, deconectări, schimbări ale numărului de înregistrare (vechi → nou, cu operatorul), alerte și schimbări de stare. Ce nu a putut fi sigilat încă este marcat „în așteptare (nesigilat)”. „Tip reclasificat” înseamnă că aplicația și-a schimbat regula după care numește dispozitivul, nu că dispozitivul este altul; verificarea D05 o arată ca informație.

**„Export CSV”** (nivelul „Expert”) salvează lista afișată, în ordinea de pe ecran, într-un fișier care se deschide direct în Excel. În jurnalul sigilat se trec operatorul, numărul de rânduri și amprenta SHA-256 a fișierului, nu și calea. Perioada este în numele fișierului. O listă goală nu se scrie.

**Când monitorul nu poate vedea sau scrie tot**, pagina o spune:

- Bluetooth oprit sau absent ori Wi-Fi dezactivat: „Bluetooth oprit – dispozitivele Bluetooth nu pot fi observate” (la fel pentru Wi-Fi), nu „niciun dispozitiv”; la fel în raport.
- Evenimentele nu pot fi sigilate: bandă roșie „Monitorul nu poate sigila evenimentele: porniți LogAnalyzer ca administrator. Până atunci D05 rămâne DE VERIFICAT.”, iar raportul listează dovada „monitorul a rulat fără drept de sigilare”.
- Dacă lista dispozitivelor nu mai poate fi citită, un mesaj roșu spune de când și de ce. Ce se conectează atunci nu se înregistrează, iar D05 socotește intervalul neurmărit.
- Un interval pierdut (eroare sau stația în repaus): monitorul citește din nou tot și marchează ce a apărut sau a dispărut „observat la reluare”.

**Ce rămâne scris.** Jurnalul monitorului este în `%ProgramData%\LogAnalyzer\device_monitor` și este comun tuturor conturilor Windows ale stației. În jurnalul de audit sigilat, monitorul își trece pornirea, un puls la 15 minute, oprirea și intervalele pierdute. Raportul de control le folosește la secțiunea „3c” și la verificarea D05: aceleași dispozitive, alertele date și cât din perioadă a fost acoperit (calculat numai din jurnalul sigilat). Dacă monitorul nu și-a putut citi jurnalul, verificarea D05 ia dispozitivele și alertele acelui interval din jurnalul sigilat, le judecă la fel și socotește intervalul neacoperit.

**Celelalte situații și file:**

- **Medii fără serie unică** (stick-uri ieftine cu serie generică, ex. 000000000000): numărul de înregistrare este legat de capacitatea și de seria volumului mediului pentru care a fost introdus; un alt mediu de același model pe același rând nu moștenește numărul, apare „neînregistrat” cu alertă critică sigilată.
- **„Acum”**: ce este conectat în acest moment și, dedesubt, tot ce s-a conectat sau s-a scos de la pornirea aplicației, cu ora. Tot aici scrie ce a găsit verificarea suportului introdus și câte fișiere par copiate pe el, după orele lor. Butonul „Oprește supravegherea”, din partea de sus a paginii, oprește completarea acestei file și verificarea automată a suporturilor; „Monitor în timp real” înregistrează mai departe.
- **„Toate dispozitivele”**: fiecare dispozitiv cunoscut de stație, inclusiv cele conectate în trecut. La clic, în dreapta apar toate datele lui, fiecare cu explicația: ce este, producător, model, serie, VID:PID, capacitate, literă, etichetă (descifrată după convenția `xxxx-yyyyL`), criptare, prima și ultima conectare, ultima deconectare, istoricul conectărilor din jurnal, sursele. „Copiază datele (pentru procesul-verbal)” le pune gata de lipit în document.
- **„Protecțiile Windows”**: dacă Windows însuși blochează stick-urile, CD/DVD-urile sau telefoanele, dacă cere stick-uri criptate și dacă **înregistrează copierea fișierelor** pe suporturi. Dacă nu o înregistrează, controlul nu poate spune ce fișiere au ieșit, iar pagina spune asta.
- **Un registru separat de medii nu există în aplicație.** Numărul de înregistrare al fiecărui mediu se scrie în monitor; evidența oficială rămâne cea a unității. De aceea verificarea D04 apare „Nu se aplică”.
- **Registrul de transferuri** are pagina lui, lângă „Monitor dispozitive” în meniu; o deschide și butonul „Deschide registrul de transferuri”. Cum se completează: [secțiunea 7](#registrele).

Aplicația **nu blochează** dispozitive; pentru blocare se folosesc politicile Windows (GPO) sau un produs dedicat. Windows păstrează în fișa unui dispozitiv doar **ultima** conectare; istoricul complet vine din jurnal și are o durată limitată.

### 6.1 Istoricul mediilor și confruntarea între stații

Ofițerul de securitate urmărește un mediu de transfer pe toate stațiile:

1. **Pe fiecare stație**, după control, apăsați **„Exportă istoricul mediilor pentru ofițer”** (pe „Control stație”, lângă „Copiază jurnalul pentru CD-R…”, sau pe „Acasă”, sub rezultat). Ofițerul, prezent, introduce cardul și semnează; exportul (mediile văzute, conectările, fișierele scrise sau citite de pe ele, rândurile din registrul de transferuri, codul de ancorare) se scrie pe mediul ofițerului. Exportul se trece întâi în jurnalul aplicației.
2. **Pe stația ofițerului**, la nivelul „Expert”, „Monitor dispozitive” → **„Confruntare între stații”**: alegeți perioada, apăsați „Importă exporturile stațiilor…” și selectați toate fișierele. Un export modificat, nesemnat sau semnat de altcineva decât un ofițer de pe listă este **respins**.
3. Opțional, scrieți codurile de ancorare de pe procesele-verbale ale stațiilor, câte unul pe rând (`STAȚIE = COD`). Un cod diferit de cel din export arată că jurnalul aplicației de pe acea stație a fost rescris. Dacă apare „cod de pe procesul-verbal pentru o stație necunoscută”, verificați numele scris.
4. Tabelul arată, în ordinea gravității: transferurile confirmate (mediul la sursă, la destinație, fișierele pe destinație), stațiile în care mediul a fost introdus fără un transfer aprobat (cu fișierele văzute acolo), posibilele clonări ale seriei (aceeași serie pe două stații în același timp sau prea aproape în timp) și stațiile care nu au predat exportul. Mediile neînregistrate nu se pot stabili din confruntare, iar raportul spune asta.
5. **„Exportă raportul semnat (cardul ofițerului)”** scrie raportul PDF semnat cu cardul și tabelul CSV.

**Cât puteți crede un export.** El aduce și răspunsurile stației la verificările de integritate (A05, A11, A12, A13, A16, A17, S05). Dacă unul nu este CONFORM sau lipsește (un export mai vechi nu are A17), tabelul spune că istoricul acelei stații poate fi incomplet. Răspunsurile le calculează stația verificată însăși: un administrator care oprește serviciul de jurnale și șterge înregistrări le poate lăsa curate. Codul de ancorare dovedește numai că jurnalul aplicației nu a fost rescris, nu că istoricul dispozitivelor din Windows este complet.

Raportul spune mereu ce nu poate arăta: stațiile fără export, exporturile mai vechi decât perioada, mediile fără serie, stațiile fără auditarea fișierelor.

## 7. Registrele

**Registrul utilizatorilor** (pagina „Registru utilizatori”) nu se scrie de la zero. Apăsați **„Preia de pe stație”**: aplicația adaugă conturile găsite pe stație. Dumneavoastră completați doar ce stația nu poate ști, de exemplu autorizațiile, apoi apăsați **„Salvează”**. Fără „Salvează”, ce ați scris nu se păstrează; la fel la celelalte registre din tabele. Dacă există modificări nesalvate, programul întreabă înainte de închidere, de reîncărcarea paginii și de un import care le-ar înlocui. Un rând se șterge cu „Șterge rândul” sau cu tasta Delete. Datele se pot scrie 15.03.2026 sau 2026-03-15.

Numerele de înregistrare ale mediilor de stocare se scriu în „Monitor dispozitive” (secțiunea 6). Etichetele și numele se citesc așa:

- **Eticheta unui suport** are forma `xxxx-yyyyL`: `xxxx` = cifre (codul), `yyyy` = numărul de înregistrare, `L`/`LL`/`LLL` = nivelul de clasificare (litere).
- **Numele stației izolate**, de exemplu `1234DOC5143SV`: `1234` = cod, `DOC` = compartimentul sau rețeaua, `5143` = numărul de înregistrare, `SV` = clasificarea.
- **Numele stației din rețea**, de exemplu `NETWS01`: `NET` = rețeaua, `WS` = stație de lucru, `01` = numărul.

Doar administratorul aplicației poate salva registrul utilizatorilor și registrele din pagina „Control stație”; ceilalți le pot citi, iar ecranul spune asta.

**Importul unui registru.** Butonul „CSV gol, cu antet” scrie fișierul de completat; linia care începe cu „EXEMPLU:” nu se importă. Coloanele nerecunoscute sunt numite, iar dacă se pot pierde date sau autorizări, programul întreabă înainte de import. Rândurile care nu pot fi citite sigur nu se importă, iar programul le spune linia: ghilimele puse greșit, mai multe valori decât coloane în antet, litere pierdute la salvare (un „?” în locul lui ș sau ț). Din Excel salvați ca „CSV UTF-8”: dintr-un fișier „CSV (MS-DOS)” nu se importă rândurile cu diacritice. Un registru cu rânduri nesalvate nu se tipărește ca identic cu fișierul.

**Registrul de transferuri** (pagina cu același nume) are un rând pentru fiecare transfer de date pe un mediu de stocare. Un transfer greșit nu se șterge: îl alegeți în tabel, scrieți motivul și martorul și apăsați „Anulează transferul ales”.

1. Alegeți „Direcție” și mediul conectat; tipul, seria și numărul lui de înregistrare se completează singure.
2. Alegeți fișierele, cu „Alege fișierele…” sau „Tot conținutul mediului”. Aplicația le calculează amprentele SHA-256.
3. Verificați clasificarea și sursa, apoi scrieți destinația și martorul. Martorul nu poate fi persoana care face transferul.
4. Când ies fișiere clasificate, formularul cere „Aprobat de (șeful structurii)”: fără aprobare, transferul nu justifică la control ieșirea lor.
5. Pentru o zi trecută scrieți și ora (ora României). Apăsați „Înregistrează transferul”. Înainte de înregistrare, programul arată toate câmpurile care vor fi scrise și cere confirmarea.

Aprobarea, martorul, numărul de copii și clasificarea nu se preiau de la transferul anterior.

![Pagina „Registrul de transferuri”: în stânga formularul transferului nou, în dreapta perioada raportului, conectările fără transfer înregistrat, transferurile înregistrate și verificarea după conținut](imagini/registrul-de-transferuri.jpg)

„Conectări fără transfer înregistrat” arată mediile conectate în ultimele 30 de zile care nu au un rând. „Verifică transferul după conținut” compară fișierele de pe un suport cu amprentele din registru. „Raportul registrului (PDF)” tipărește perioada aleasă; verificați „Marcaj (nivel)” înainte de tipărire.

**Registrul actualizărilor offline** (pagina „Control stație”, secțiunea cu același nume) are un rând pentru fiecare actualizare adusă pe stație pe un suport: data, felul (windows, antivirus sau aplicație), pachetul, amprenta SHA-256, de unde vine, cine l-a adus și pe ce mediu.

1. Apăsați „Preia de pe stație”: se adaugă actualizările Windows instalate care lipsesc din registru, cu data și numărul KB.
2. Scrieți dumneavoastră restul. La o actualizare Windows scrieți numărul KB, iar la un pachet antivirus versiunea semnăturilor (de exemplu 1.419.200.0): după ele regăsește aplicația actualizarea pe stație.

**Registrul intervențiilor hardware și software** (pagina „Control stație”, secțiunea cu același nume) se completează de mână: un rând pentru fiecare intervenție pe echipamentele sau programele stației, cu data și ora, felul (hardware, software, configurare sau reparație), componentele sau programele, descrierea, **executantul** și **martorul**.

- Orice modificare a sistemului se face de cel puțin două persoane (HG 585 art. 277). Un rând fără martor sau cu executantul ca martor nu se salvează.
- După o reparație sau o schimbare de hardware se verifică dispozitivele de securitate (art. 329 alin. 2). Treceți data și persoana în coloanele „Verificare după intervenție”, în cel mult 7 zile.

**Registrul copiilor de siguranță** (pagina „Control stație”, secțiunea cu același nume; modelul ORNISS Anexa 21) se completează de mână: un rând pentru fiecare copie, cu data, stația, ce s-a copiat (date sau sistem), suportul și numărul lui, **cine a făcut copia** și locul unde se păstrează. Când încercați restaurarea dintr-o copie, treceți data și persoana în coloanele „Test de restaurare”. Aplicația nu citește copiile, doar registrul.

**Instruirea și angajamentul de confidențialitate** se trec în registrul utilizatorilor, în coloanele „Ultima instruire” și „Angajament semnat”. La reînnoirea unei abilitări adăugați un rând nou și păstrați-l pe cel vechi: este nevoie de el pentru faptele din trecut.

**Termenele** se pun în „Profil de proceduri”, între 1 și 3650 de zile. Gol sau 0 înseamnă valoarea obișnuită: 30 de zile la „Vechimea maximă a copiei de siguranță”, 180 la „Vechimea maximă a testului de restaurare”, 365 la „Vechimea maximă a instruirii”.

**Butonul „Tipărește”**, la registrele care îl au, face un PDF cu toate rândurile, amprenta SHA-256, marcajul pe fiecare pagină și liniile de semnătură (întocmit, verificat, aprobat). Are nevoie de dreptul de raport din licență și nu merge în modul doar citire.

**Ce verifică controlul în registre**

| Verificarea | NECONFORM | DE VERIFICAT |
|---|---|---|
| S04, actualizările Windows | o actualizare instalată în perioadă nu este în registru | registrul lipsește sau este gol, ori Windows nu arată nicio actualizare în perioadă |
| S06, semnăturile antivirus | o actualizare de semnături nu este în registru sau una din registru nu a ajuns pe stație | registrul nu are nicio actualizare antivirus, ori jurnalul Defender nu acoperă perioada |
| S08, intervențiile | un rând nu are martor, ori au trecut mai mult de 7 zile fără verificarea de după o reparație sau o schimbare de hardware | cele 7 zile nu au trecut, ori Windows arată o instalare sau o dezinstalare fără rând la acea dată (se acceptă o zi diferență) |
| S09, copiile de siguranță | ultima copie este mai veche decât termenul | nu este trecut niciun test de restaurare sau ultimul este mai vechi decât termenul |
| U07, utilizatorii | un cont local activ nu are rând sau nu are nicio abilitare valabilă la data controlului | rândurile contului nu au nivel de abilitare, instruirea lipsește sau este mai veche decât termenul, angajamentul nu este trecut, ori stația nu are niciun cont local de persoană |

S08, S09 și U07 sunt NEDETERMINAT dacă registrul lipsește, este gol sau nu poate fi citit. S04 și S06 nu se aplică în modulul Continent. U07 se uită numai la conturile locale ale stației, nu și la cele de domeniu.

Registrul arată numai ce s-a scris în el. Lipsa unui rând nu dovedește că o intervenție nu a avut loc, iar un rând nu dovedește că instruirea sau copia s-a făcut.

### 7.1 „Profil de proceduri”: regulile unității

Stația se judecă după regulile scrise în această pagină. **Completați-o înainte de primul control.** O secțiune goală înseamnă „nedefinit”: verificările care depind de ea nu pot ieși CONFORM. Nimic de aici nu se aplică pe Windows. Salvează numai administratorul aplicației.

1. La „Nivelul stației” alegeți nivelul de secretizare. De el depind verificarea A18 (cât timp se păstrează jurnalele de acces) și, în modulul Continent, N14 (dacă stația poate avea internet). El este și marcajul propus pe rapoarte, când scopul cazului nu are altul.
2. Completați filele:

| Fila | Ce scrieți |
|---|---|
| „Program de lucru” | zilele și orele în care se lucrează |
| „Conturi aprobate pentru golirea jurnalelor”, „Ferestre de mentenanță” | cine are voie să golească jurnalele Windows și când se face mentenanța |
| „Software aprobat” | programele aprobate: numele, editorul, calea; dacă scrieți și amprenta SHA-256, se verifică și dacă programul a fost schimbat |
| „Politică GPO așteptată” | politica importată în „Politici” pe care trebuie să o aibă stația |
| „Zone” | zonele organizației |
| „Foldere clasificate” | calea completă a fiecărui folder cu documente clasificate, de exemplu `D:\Clasificat` |

La nivelul „Simplu”, celelalte file (sărbători legale, schimburi, rotirea jurnalelor, canale și destinații de transfer) apar după ce bifați „Mai multe secțiuni”.

3. Apăsați „Salvează”.
4. Deschideți „Antetul rapoartelor unității (pentru procesul-verbal)”, scrieți unitatea, structura, funcția celui care controlează și etichetele semnăturilor, apoi apăsați „Salvează antetul”.

## 8. Politicile (import GPO, verificare, aplicare)

Ecranul **„Politici”** spune mereu, sus, **pasul următor** și de ce, cu un singur buton care îl face:

1. „Deschide politica…”: fișierul primit (de exemplu copia de siguranță a unei politici de grup Windows, GPO, arhivată) sau folderul lui;
2. „Înregistrează politica”: se păstrează amprenta ei, ca nimeni să nu o schimbe pe ascuns;
3. „Validează”: fiecare regulă este completă;
4. „Rulare de probă”: se citește fiecare setare de pe stație, fără nicio modificare;
5. **aprobarea**: o face **alt administrator al aplicației**, **în același cont Windows** în care a fost înregistrată politica. Primul apasă „Încheie sesiunea și închide aplicația” („Autentificare și conturi”); al doilea pornește aplicația, se autentifică (un cont creat în aplicație intră numai cu cardul), deschide aceeași politică, scrie „Justificare aprobare” și apasă „Aprobă”. Cine a aprobat nu poate și aplica planul;
6. „Calculează planul”: exact ce s-ar schimba;
7. „Aplică planul…”: cu confirmare, iar fiecare setare se recitește după scriere (numai în Arhipelag și Continent); „Anulează ultima aplicare…” pune la loc valorile dinainte;
8. „Verifică conformitatea”.

La deschiderea unei politici testate, aplicația arată fiecare setare, iar „Aprobă” merge numai după aceasta. Lângă titlul scris de autorul politicii apare setarea pe care o schimbă de fapt. După anulare, politica apare „Anulată pe această stație” sau „Anulată numai în parte” și poate fi aplicată din nou.

### 8.1 Ce face fiecare setare: listă în stânga, explicație în dreapta

Ținând mouse-ul pe un rând din plan apare, pe un rând, ce face setarea. La clic pe rând, în dreapta apare explicația completă, pe înțeles:

- **Ce face** setarea, fără termeni tehnici;
- **De ce contează pe o stație izolată** care tratează informații clasificate;
- **Valoarea recomandată**. Unde valoarea o hotărăște organizația (de exemplu durata blocării contului), scrie „valoarea cerută de procedura dumneavoastră (profilul de proceduri)”, iar dedesubt apare valoarea pe care o cere politica deschisă; unde există un reper Microsoft, acesta este menționat ca reper, nu ca obligație;
- **Ce înseamnă valoarea de acum** a stației (de exemplu, pentru valoarea 0 a pragului de blocare: „contul nu se blochează niciodată, oricâte parole greșite se încearcă”);
- **Unde se setează**: calea din editorul de politici de grup (în engleză, între ghilimele, cum apare în Windows) și, pentru IT, locul tehnic (cheia de registru, comanda auditpol sau „net accounts”).

Butonul „Copiază explicația (pentru procesul-verbal)” copiază tot textul, gata de lipit într-un document. Catalogul cuprinde politica de parole și de blocare a conturilor, toate categoriile auditului avansat, serviciile cunoscute și valorile de registru folosite de obicei pe o stație izolată (UAC, ecran, suporturi amovibile, instalarea dispozitivelor, AutoPlay, BitLocker, firewall, Defender, PowerShell, Recall, Copilot, cameră, microfon, ceas). O setare din afara catalogului este spusă cinstit: aplicația arată ce fel de setare este și unde se află, dar nu îi ghicește semnificația; titlul controlului din politică o descrie.

Elementele pe care aplicația nu le poate citi din politică sunt listate în fila „Neacceptate la import”.

## 9. Când ceva nu merge

| Ce vedeți | Ce înseamnă | Ce faceți |
|---|---|---|
| Aplicația nu pornește din cauza licenței | Vedeți mesajul din fereastra de activare. | [Tabelul mesajelor](GHID_DE_INSTALARE_SI_ACTIVARE.md#cand-ceva-nu-merge). |
| Multe verificări NEDETERMINAT | Lipsesc reguli din „Profil de proceduri”, registre sau surse ale stației. | Citiți cauza fiecărei verificări și completați ce lipsește: [profilul](#profil-de-proceduri-regulile-unitatii) sau [registrele](#registrele). |
| „Ceasul stației arată o oră dinaintea ultimei activități…” sau „S-a detectat o înregistrare făcută cu ceasul greșit…” | Ceasul este sau a fost greșit; verificarea S05 nu iese CONFORM. | Corectați data și ora Windows, apoi pe „Acasă” scrieți motivul și apăsați „Confirm că ceasul a fost corectat”. Confirmarea intră în jurnalul de audit. |
| „Nu s-a salvat nimic: … scopul …” | Fereastra „Scopul cazului stației” a fost închisă fără confirmare. | Apăsați din nou butonul, completați fereastra și apăsați „Confirmă scopul”. |
| Un mesaj începe cu „Ca să faceți acest pas” | Acțiunea are nevoie de un pas anterior. | Faceți pasul spus în mesaj. |
| O acțiune de pe „Acasă” spune că nu e disponibilă | Modulul instalat sau politica stației nu o permite. | Motivul este scris în mesaj; nu este o eroare. |
| „Calea nu a fost deschisă: este o cale de rețea” | Aplicația rulează ca administrator și nu deschide foldere de rețea, în afara celui ales chiar atunci într-un dialog. | Deschideți calea dintr-un Explorer pornit normal. |
| „Calea nu a fost deschisă: are … de caractere” | Explorer acceptă cel mult 259 de caractere. | Fișierul există la calea scrisă în mesaj; mutați sau redenumiți folderele mai lungi. |
| Monitorul spune că niște înregistrări „în așteptare” nu au fost trecute în audit | Au fost găsite în jurnalul monitorului, care nu este sigilat: îl pot modifica administratorii stației, iar la o versiune mai veche a aplicației îl putea modifica orice cont. În audit se trece doar numărul lor. | Verificați cine a avut acces la stație. |
| „Baza de lucru locală nu mai poate fi citită” | Fișierul în care aplicația ține datele paginilor avansate este deteriorat sau nu mai poate fi deschis. Cazurile, rapoartele și registrele nu sunt atinse. Dacă se întâmplă în timpul unui export, fișierul nu se creează, iar aplicația spune de ce. | Răspundeți „Da”: fișierul vechi este pus deoparte, nu se șterge. Apoi încărcați din nou jurnalele sau deschideți cazul. La pornire, „Nu” închide aplicația fără să schimbe nimic. |
| „O versiune mai veche a aplicației … a încărcat alte date” | O altă copie, mai veche, pornită cu același cont Windows, a folosit aceeași bază de lucru. | Închideți versiunea veche, apoi încărcați din nou jurnalele sau deschideți din nou cazul. |
| „Pe această stație a existat un jurnal de audit … Acum lipsește, în întregime sau în parte.” (la autentificare) | Jurnalul în care aplicația își scrie acțiunile a fost șters sau înlocuit. Constatarea este scrisă în jurnalul de acum. | Dacă ați reinstalat sau ați șters datele cu știință, continuați. Dacă nu știți de ce, nu creați alt administrator: închideți aplicația și anunțați persoana care răspunde de securitatea stației. |
| „Cheia cu care se sigilează jurnalul de audit lipsea și a fost făcută din nou.” sau, în „Autentificare și conturi”, „Atenție: integritatea conturilor nu se verifică” | Sigiliul vechi nu mai poate fi verificat, iar cardurile sunt refuzate. | Aflați întâi cine a umblat în folderul aplicației. Apoi hotărăște administratorul principal: [pașii](GHID_DE_INSTALARE_SI_ACTIVARE.md#cheia-jurnalului-de-audit-lipseste). |
| Un cod din probe nu are explicație | Codul nu este încă în catalogul aplicației; nu i se inventează un sens. | Arătați înregistrarea unui specialist IT. |

## 10. „Setări”

Pagina se deschide din butonul „Setări” al barei de sus (rotița, la ambele niveluri), cu Ctrl + virgulă, din „Salt rapid la o pagină” (Ctrl + K) sau din meniul „Avansat (toate paginile)” → „Administrare”. Rândul de linkuri de sub titlu duce la fiecare secțiune.

![Pagina „Setări”: linkurile către secțiuni și secțiunea „Afișare”, cu limbajul, mărimea textului, pagina de pornire și ora din tabele](imagini/setari.jpg)

| Secțiunea | Ce găsiți |
|---|---|
| „Afișare” | Limbajul (același ca în bara de sus), „Mărimea textului” (100, 115 sau 130 %; mărește conținutul paginilor, nu meniul), „Pagina de pornire” și „Ora din tabele”: ora României (implicit) sau UTC. Antetul coloanei spune ceasul folosit, „(România)” sau „(UTC)”; fără această mențiune poate fi ora calculatorului sau ora UTC. Rapoartele și fișierele exportate nu se schimbă. Orele scrise în texte și pe fișe spun ce ceas folosesc; momentele în care aplicația a salvat sau a verificat ceva sunt în ora României. Alegerile se păstrează pentru contul dumneavoastră Windows. |
| „Rapoarte” | Antetul care se tipărește (se schimbă în [„Profil de proceduri”](#profil-de-proceduri-regulile-unitatii)), [semnătura digitală a rapoartelor](#semnatura-digitala-a-rapoartelor) și ce ascunde exportul cu date personale mascate. |
| „Securitate” | Blocarea după inactivitate, încercările greșite până la blocarea temporară, refuzul fără o listă la zi a cardurilor retrase. Le schimbă numai administratorul global; ceilalți văd valorile și motivul. Fiecare schimbare intră în jurnalul de audit. Administratorul vede aici și dacă jurnalul de audit se verifică și ultimele coduri de ancorare și semnături. |
| „Date” | Folderul cu date, spațiul liber, câte cazuri sunt și cât ocupă, mărimea bazei de lucru. „Golește baza de lucru…” scoate datele arătate în paginile avansate, după o întrebare; cazurile, probele, rapoartele și registrele nu se ating. |
| „Liste de detecție” | Ce liste și câte reguli se folosesc; aducerea unui pachet nou, dacă versiunea are cheia cu care se verifică. |
| „Licență și versiune” | Versiunea, modulul, valabilitatea și starea licenței; la „Suport și corecții de securitate”, unde găsiți data până la care primiți corecții: în Anexa de comandă (clauza 11 din `LICENTA.html`). „Verifică fișierele instalate” compară programul cu lista din pachetul de instalare. |
| „Asistență” | Pachetul pentru asistență, mai jos. |
| „Scurtături de la tastatură” | Lista de mai jos. |

**Dacă pagina de pornire aleasă nu există** în modulul sau în licența stației ori nu se vede la nivelul „Simplu”, aplicația pornește cu „Acasă”, iar „Setări” spune de ce.

**Dacă fișierul cu alegerile de afișare este deteriorat**, aplicația folosește valorile obișnuite, spune ce a găsit și nu scrie peste el. „Înlocuiește fișierul deteriorat” păstrează o copie alături.

### 10.1 Pachetul pentru asistență

1. Apăsați „Arată conținutul pachetului”. Aplicația se verifică pe ea însăși câteva secunde, apoi arată pe pagină tot ce va conține arhiva.
2. Citiți textul. Sunt versiunea și modulul, data până la care este valabilă licența, alegerile de afișare, versiunea Windows și .NET, procesoarele, memoria, limba și fusul orar, rezultatul verificărilor și jurnalul de pornire al aplicației.
3. Apăsați „Salvează pachetul…”. Se scrie exact ce ați citit, iar exportul se trece în jurnalul de audit. Aplicația nu trimite pachetul; îl predați dumneavoastră.

Din jurnal rămân numai orele, pașii programului, tipul erorilor și locul din program în care au apărut. Mesajele erorilor, căile și orice alt rând se scot, iar textul spune câte rânduri lipsesc. Pachetul nu conține nume de persoane, de conturi, de stații sau de organizații, numere de serie, fișierul sau numărul licenței ori date din cazuri.

### 10.2 Scurtături de la tastatură

| Taste | Ce fac |
|---|---|
| Ctrl + K | „Salt rapid la o pagină”: scrieți o parte din nume, Enter deschide prima pagină găsită |
| Esc | închide saltul rapid |
| Ctrl + , | deschide „Setări” |
| F1 | deschide „Ce înseamnă?”, explicația termenilor |
| F5 | apasă butonul „Reîncarcă” sau „Reîmprospătează” al paginii deschise. Pe o pagină fără un astfel de buton și cât timp scrieți într-un câmp nu face nimic. Dacă aveți rânduri nesalvate, aplicația întreabă întâi; alegerea implicită, „Nu”, le păstrează |
| F6 | duce cursorul în pagina deschisă, peste meniu |
| Ctrl + F | mută cursorul în câmpul de filtrare al paginii; unde nu există, în căutarea din antet |
| Enter, în căutarea din antet | caută în evenimente, reguli și artefacte |
| Esc, în căutarea din antet | închide lista cu ce s-a găsit |
| Ctrl + Shift + L | blochează sesiunea acum; deblocarea cere cardul sau parola. Același lucru face un clic pe numele utilizatorului, apoi „Blochează acum” |
| Ctrl + Enter | face controlul stației cu opțiunile obișnuite; rezultatul apare pe „Acasă” |
| Ctrl + O | deschide raportul controlului făcut |
| Ctrl + Shift + S | semnează raportul ca ofițer; Windows cere PIN-ul cardului |
| Ctrl + E | exportă pentru ofițer raportul și jurnalul |

Ultimele patru sunt pentru stațiile cu rol de control. Pe celelalte nu pornesc nimic, iar motivul apare pe „Acasă”.

### 10.3 Semnătura digitală a rapoartelor

Cu o cheie de semnare, aplicația scrie o semnătură (un fișier `.sig`) lângă rapoartele PDF ale investigației și ale controlului și lângă registrele tipărite; arhiva unui caz primește și ea una. Fără cheie, ele rămân nesemnate, iar aplicația spune asta.

**Faceți cheia**, o singură dată pentru fiecare cont Windows:

1. În „Setări”, secțiunea „Rapoarte”, apăsați „Creează cheia de semnare…”.
2. Păstrați folderul propus sau bifați „Vreau alt folder” și alegeți unul al dumneavoastră: nu din rețea și nu folderul unui caz.
3. Scrieți de două ori o parolă de cel puțin 14 caractere, apoi apăsați „Creează cheia”. Parola se cere la fiecare semnare și nu este păstrată nicăieri. Dacă o uitați, faceți altă cheie și dați din nou cheia publică.
4. La „Semnatar” scrieți numele care apare lângă semnătură și apăsați „Salvează setările semnăturii”. Dacă rămâne gol, apare numele contului Windows.
5. Păstrați cheia privată (`.key`) și nu o dați nimănui. Dați cheia publică (`.txt`) celor care primesc rapoarte, pe altă cale decât raportul, și spuneți-le amprenta ei.

**Cine primește raportul:**

1. lipește conținutul fișierului `.txt` la „Chei publice de încredere”, compară amprenta afișată cu cea spusă de dumneavoastră și apasă „Salvează setările semnăturii”;
2. ține raportul și fișierul `.sig` în același folder;
3. apasă „Verifică un raport…”, în „Setări” → „Rapoarte” sau în „Investigație completă (caz)” → „Semnătură, arhivă, partajare” (acolo, la nivelul „Simplu”, bifează întâi „Arată toate secțiunile”);
4. citește răspunsul de sub buton:

| Răspunsul | Ce înseamnă și ce face |
|---|---|
| „VALID” | fișierul nu a fost schimbat după semnare, iar cheia este una de încredere |
| „MODIFICAT” | raportul sau semnătura lui a fost schimbată ori semnătura este a altui raport: nu folosește raportul; cere din nou ambele fișiere |
| „CHEIE NECUNOSCUTĂ” | semnătura este făcută cu o cheie care nu este în lista de la pasul 1: compară amprenta cheii cu cea spusă de expeditor |
| „SEMNĂTURĂ STRICATĂ” | fișierul `.sig` nu poate fi citit: cere-l din nou |
| „FĂRĂ SEMNĂTURĂ” | lângă raport nu este niciun fișier `.sig` |

Semnătura dovedește numai că fișierul nu a fost schimbat, nu cine l-a semnat sau când. Nu ține locul semnăturii calificate de pe cardul ofițerului de securitate ([secțiunea 4.5](#raportul-pentru-procesul-verbal)).

Pentru lucrul cu un cititor de ecran sau cu text mărit vedeți [declarația de accesibilitate](DECLARATIE_DE_ACCESIBILITATE.md).
