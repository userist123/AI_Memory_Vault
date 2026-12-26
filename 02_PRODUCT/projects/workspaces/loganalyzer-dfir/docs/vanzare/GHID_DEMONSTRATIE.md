# Ghid de demonstrație LogAnalyzer (15 minute)

Ghid pentru persoana care prezintă produsul. Nu cere cunoștințe de programare.

**Regula de bază:** toate probele demonstrației sunt **sintetice** (inventate). Spuneți acest lucru la început și ori de câte ori sunteți întrebat. Nu le prezentați ca un caz real.

## 0. Povestea, pe scurt

Stația **STATIE-DEMO**, utilizator **operator.demo**, fără domeniu, trei zile (10–12 noiembrie 2026):

1. în prima zi este folosit un stick de serviciu și se lucrează obișnuit (documente, imprimare, actualizări);
2. a doua zi se conectează un stick necunoscut;
3. de pe el se deschide `Situatie_lunara.pdf.exe`, un program care arată ca un document;
4. apare un program în folderul utilizatorului, care pornește singur (cheie Run și activitate planificată);
5. se folosește o unealtă de control de la distanță (AnyDesk);
6. în fișierul `hosts` apare un nume inventat, cu o adresă rezervată pentru exemple;
7. o comandă pune documentele din folderul „Proiect-Demo” într-o arhivă pe stickul necunoscut (`E:\copie-demo.zip`);
8. un fișier Prefetch (urma pe care Windows o lasă la pornirea unui program) este șters și un serviciu dispare;
9. o parte din jurnalul de securitate lipsește.

În fișa cazului, stația este declarată **izolată**. Descărcarea de pe internet și sesiunea AnyDesk contrazic declarația: exact asta trebuie să observe un control. Dacă sunteți întrebat „Ce caută internetul și AnyDesk pe o stație izolată?”, răspundeți: „Tocmai asta a găsit aplicația: stația este declarată izolată, iar probele arată altceva.”

## 1. Pregătire (cu o zi înainte)

**Folosiți un calculator de demonstrație fără date reale**, cel mai bine o mașină virtuală cu instantaneu (snapshot) făcut înainte. Pagina de control citește calculatorul pe care rulează, deci clientul vede pe ecran ce este pe el: conturi, programe, medii conectate.

Aveți nevoie de:

- arhiva produsului, verificată cu suma SHA-256 primită de la furnizor;
- o licență pentru calculatorul de demonstrație (este legată de calculator și are dată de expirare);
- demonstrația, primită **separat** de la furnizor (nu face parte din arhiva produsului): arhiva `LogAnalyzer-demonstratie-date-sintetice-1.1.0.zip` și amprenta ei SHA-256. În ea sunt `CITITI-MA.txt`, `probe`, `caz` și `raport-demonstratie-date-sintetice.pdf`;
- un stick USB gol, numai pentru demonstrație.

Pași:

1. Dezarhivați și rulați `Instaleaza.cmd` cu „Executare ca administrator”. Dacă Windows afișează un avertisment SmartScreen (de exemplu pentru o arhivă fără semnătură de cod), verificați SHA-256 înainte de a continua.
2. În fereastra „Activarea licenței”: „Salvează cererea de licență…”, trimiteți cererea furnizorului, apoi „Importă fișierul de licență…” și „Verifică și activează”.
3. La prima pornire: „Creează administratorul principal” (parolă de cel puțin 14 caractere) și „Am citit și accept condițiile de utilizare”.
4. Faceți o dată controlul stației (secțiunea 2, minutul 1–5) și notați cât durează. La primul „Înainte” se deschide fereastra „Scopul cazului stației”: completați-o atunci și apăsați „Confirmă scopul”. După o repornire a aplicației fereastra apare din nou, cu datele puse: apăsați „Confirmă scopul”.
5. Dacă la sfârșitul controlului scrie „Raportul nu poate fi făcut încă…”, apăsați „Completează măsurile”. În fața clientului spuneți: „Aplicația nu lasă un proces-verbal cu neconformități fără măsură, responsabil și termen.”
6. Verificați amprenta arhivei cu demonstrația (comanda este în ghidul de instalare, secțiunea 3; schimbați numele arhivei) și dezarhivați-o într-un loc scurt și neutru, de exemplu `D:\Demo`. `CITITI-MA.txt` trebuie să fie chiar în acest folder.
7. Deschideți o dată cazul (secțiunea 2, minutul 7–12), ca să vă obișnuiți cu ecranele, și parcurgeți PDF-ul.
8. Antivirusul calculatorului: după dezarhivare, urmăriți dacă apare o alertă. Fișierele nu conțin programe care se pot executa, dar nu am verificat comportamentul tuturor antivirusurilor. Dacă apare o alertă, nu dezactivați protecția în fața clientului; anunțați furnizorul.

O instalare nouă pornește ca „Stație de control”. Numele de pagini de mai jos sunt cele din această configurație.

## 2. Client de tip A: control de stație fără rețea (15 minute)

**Minutul 0–1. Prezentare.** Arătați pagina „Acasă”.
Spuneți: „Aplicația citește stația și spune ce a găsit și pe ce se bazează. Controlul nu schimbă setările stației; cazul și jurnalele aplicației se scriu pe acest calculator.”

**Minutul 1–5. Controlul acestei stații.** În meniu: „Control stație”. Răspundeți pe rând la „Ce stație?”, „Procesul-verbal anterior (opțional)”, „Ce perioadă?”, „Ce proceduri?”, apoi „Pornește controlul”. Dacă apare „Scopul cazului stației”, datele sunt puse de la pregătire: apăsați „Confirmă scopul”. Durata depinde de calculator; o știți de la pregătire.
Clientul vede întâi rezultatul, într-o propoziție, și fila „Verificări”; sub ea, „Există o problemă?”, „Cât de grav?”, „Sunt probele de încredere?”, „Ce s-a găsit?” și „Ce urmează?”.
Spuneți: „Ce vedeți acum este calculatorul de demonstrație, nu povestea inventată; acolo unde lipsesc date, aplicația spune că lipsesc.”

**Minutul 5–7. Mediile conectate.** În meniu: „Monitor dispozitive”, fila „Monitor în timp real”. Introduceți stickul gol.
Clientul vede: stickul apare în listă; există coloana „Nr. de înregistrare”.
Spuneți: „Fiecare mediu conectat se vede pe loc și poate primi numărul de înregistrare al organizației.”

**Minutul 7–12. Cazul pregătit.** Pe „Acasă”: „Deschide un control anterior”. În fereastra „Folderul unui caz existent (conține case.json)” alegeți `D:\Demo\caz\DEMONSTRATIE-STATIE-DEMO-20261112`. Așteptați, pe „Acasă”, mesajul „Caz deschis: DEMONSTRAȚIE – date sintetice — stick necunoscut pe STATIE-DEMO (DEMONSTRATIE-STATIE-DEMO-20261112)”. Apoi, în meniu, „Investigație completă (caz)”.
Clientul vede: atenție ridicată, 21 de constatări, dintre care 5 de severitate ridicată.
Apar și două note; sunt normale: cronologia a fost citită din fișierul `timeline.csv` (doar coloanele lui), iar detecțiile și regulile sunt citite din caz. La acoperire, „Jurnale de evenimente Windows” apare „Necolectat”, deși pagina „Jurnale Windows (EVTX)” are 13 rânduri: cazul nu conține fișiere de jurnal Windows (.evtx), iar cele 13 rânduri sunt evenimente inventate. Spuneți asta înainte să fiți întrebat.
Nu apăsați „Reanalizează cazul deschis” pe cazul pregătit: cele 13 evenimente inventate nu stau într-un fișier, deci lipsesc după o analiză nouă, iar constatările se schimbă. Dacă ați apăsat din greșeală, dezarhivați din nou demonstrația.
Arătați, pe rând:

- fila „Lanțul incidentului”: programul pornit de pe stick, programul lăsat de el în folderul utilizatorului, activitatea planificată care îl pornește singur, unealta de acces de la distanță și, la sfârșit, comanda de arhivare pe stick;
- fila „Constatări”: apăsați o dată pe un rând. Fișa constatării apare sub tabel; în ea apăsați „Arată dovezile”. Dublul clic pe rând duce la aceeași fișă;
- la nivelul „Expert”, fila „Surse lipsă sau incomplete”.

Activitatea planificată `SincronizareDemo` apare o singură dată, deși se vede în două locuri (jurnalul de securitate și fișierul XML al activității): este o singură constatare, cu toate probele, „Coroborată”.

Dacă aveți timp, treceți la nivelul „Expert” și deschideți din „Avansat (toate paginile)”:

- „Firul atacului”: povestea în cinci etape, în ordinea orelor. Orele de pe această pagină sunt în UTC, ora de referință internațională: 08:43 înseamnă 10:43, ora României;
- „Istoricul probelor”: la „Cine”, pașii sunt pe numele „Operator demonstrativ”. Deschiderea cazului și rapoartele făcute de dumneavoastră se scriu în jurnalul de audit al cazului, nu pe această pagină;
- „Analiza registrului Windows”: rândurile citite din registrul cazului, între care cele două stickuri. Și aici orele sunt în UTC.

Spuneți: „Fiecare constatare trimite la proba din care provine, iar ce nu s-a putut verifica este scris separat.”

**Minutul 12–15. Raportul.** Deschideți `raport-demonstratie-date-sintetice.pdf`.
Raportul are în jur de 20 de pagini. Clientul vede:

- pagina 1: „Concluzie pe scurt” (ce este grav, dacă au plecat date, ce s-a șters, ce nu s-a putut verifica, pașii următori); se termină pe pagina 2, cu ce poate și ce nu poate dovedi raportul. „DEMONSTRAȚIE – date sintetice” apare în titlu și în antetul paginilor următoare;
- tot pe pagina 1, întâi de toate, propoziția că stația este declarată izolată, dar probele arată o descărcare, o sesiune AnyDesk și conexiuni în afară. Opriți-vă la ea: un ofițer de securitate o caută prima;
- la „Au plecat date?”, comanda care pune documentele într-o arhivă pe stick și cele cinci conexiuni permise către adresa inventată din fișierul `hosts` (10:44–11:23). Raportul spune și că nu se știe ce s-a trimis prin ele;
- la „Ce s-a șters și de cine?”, comanda de ștergere pentru `sincronizare-demo.zip`, cele două fișiere șterse în a treia zi, 12 noiembrie, la 09:15, și urma de rulare (Prefetch) a programului de pe stick, ștearsă tot atunci. Jurnalul discului nu arată contul; raportul spune asta și nu numește pe nimeni drept autor. Este un bun exemplu de limită spusă deschis;
- de la pagina 2, „Ce s-a întâmplat (lanțuri de incident)”, „Surse lipsă sau incomplete” și „Ce trebuie explicat sau îndreptat” (16): fiecare constatare descrisă o singură dată, cu proba și pașii de verificare;
- spre final: „Ascunderea sau ștergerea urmelor” și anexa cu amprentele SHA-256.

Numerele de pagină pot diferi cu una sau două; verificați-le în PDF-ul primit, la pregătire.
Spuneți: „Acesta este un material de lucru cu amprente verificabile, nu un raport de expertiză.”
Despre semnare: pe pagina de control există „Semnează ca ofițer de securitate” și „Exportă pentru ofițer”. Semnarea cere cardul și certificatul calificat ale ofițerului. **Nu o simulați**; arătați butonul și explicați.

## 3. Client de tip B: investigarea unui incident (15 minute)

**Minutul 0–1. Prezentare.** Spuneți: „Primiți fișiere de pe stația afectată; aplicația le importă, le verifică integritatea și spune ce a găsit.”

**Minutul 1–5. Import în fața clientului.** În meniu: „Investigație completă (caz)”. La „Primește probe de la o stație” alegeți „Un folder adus de la stația afectată”, „Alege folderul…” și selectați `D:\Demo\probe`. Pagina trece singură la „Ce s-a găsit?”: ecranul spune că se vor importa 21 de fișiere și enumeră ce lipsește (jurnale Windows, SRUM, captură de rețea, Coș de reciclare, politica de audit și conturile locale).
Spuneți: „Aplicația spune ce lipsește din ce i-ați dat.”

Apăsați „Înainte” și completați:

- „Nume caz (opțional):” `DEMONSTRAȚIE – date sintetice`
- „De ce (scop):” `DEMONSTRAȚIE – date sintetice`
- „Cine aprobă:” `Demonstrație`
- „Pe ce sisteme:” `STATIE-DEMO`
- „Perioada de la:” 10.11.2026, „până la:” 12.11.2026
- „Motivul:” și „Sistemul este:” alegeți ce se potrivește clientului

Apăsați „Pornește analiza”.
Clientul vede: rezumatul cazului, apoi constatările („Vezi constatările”).

Acest import dă **mai puține rezultate** decât cazul pregătit, pentru că folderul `probe` nu conține jurnale Windows: 20 de constatări, față de 21. Nu apare golul din jurnal. Activitatea planificată apare numai din definiția ei: se vede autorul scris în ea, dar nu se poate dovedi cine a creat-o.

**Minutul 5–11. Cazul complet.** Pe „Acasă”: „Deschide un control anterior”, alegeți `D:\Demo\caz\DEMONSTRATIE-STATIE-DEMO-20261112`, apoi „Investigație completă (caz)”. (Notele de la redeschidere sunt explicate în secțiunea 2.)
Spuneți înainte: „În acest caz, evenimentele de jurnal sunt scrise direct ca date sintetice (fișiere JSON), nu citite din jurnale Windows.”
Arătați:

- „Constatări”: programul de pe stick, activitatea planificată, AnyDesk, comanda de arhivare pe stick, golul din jurnal (un clic pe rând, apoi „Arată dovezile” în fișa de sub tabel);
- „Lanțul incidentului” și „Cine ce a făcut”;
- „Cronologie” (fila din caz, la nivelul „Expert”);
- tehnicile de atac: treceți la nivelul „Expert” și deschideți din „Avansat (toate paginile)” pagina „Tehnici de atac (MITRE ATT&CK)”.

Spuneți: „Ordinea evenimentelor este o asociere în timp; nu dovedește singură cine a făcut și cu ce intenție.”

**Minutul 11–15. Raportul.** La „Pentru cine este raportul?” alegeți „Pentru conducere” și apăsați „Raport de incident (PDF)”. Iese un raport scurt, de cel mult 6 pagini, fără comenzi și fără chei de registru; prima pagină se poate citi singură. Apoi alegeți „Pentru răspuns la incident” și apăsați din nou: aceleași fapte, cu detaliile tehnice. Numele propus pentru fișier spune publicul, deci al doilea raport nu îl înlocuiește pe primul.
După salvare apare „Raportul NU este semnat digital”: este normal fără cheia din „Setări” → „Rapoarte”.
Dacă rămâne timp, arătați PDF-ul complet din folderul de demonstrație (are și partea despre ascunderea urmelor).
Spuneți: „Același caz se scrie diferit pentru conducere, pentru IT sau pentru consilierul juridic. Faptele sunt aceleași.”

## 4. Ce să spuneți despre rezultate

- Pe pagina 2 a PDF-ului, sub concluzie, scrie verdictul verificării automate: **7 coroborate, 13 susținute, 1 nedemonstrată**; niciuna contrazisă și niciuna nedeterminată. „Susținută” înseamnă că probele sunt bune, dar nu vin din două surse independente sau constatarea este o asociere.
  - „Coroborată” înseamnă cel puțin două surse independente care arată același fapt despre același obiect; registrul, definiția unei activități și starea live a aceleiași setări sunt o singură sursă.
  - „Nedemonstrată” este numai golul din jurnal: o deducție, nu o observație. Nu o prezentați ca fapt.
- **Cine a folosit stickurile?** Registrul arată că ambele stickuri au fost montate din contul „operator.demo”. Registrul contului arată contul, nu omul de la tastatură și nici ora conectării; ora vine din registrul SYSTEM.
- Suporturile apar ca „NEDETERMINAT”: în demonstrație nu există un registru de medii cu care să fie comparate. Aplicația nu afirmă că un stick este autorizat sau neautorizat. Pagina „Registrul de medii” este dezactivată în versiunea curentă; nu o promiteți.
- Evenimentele din cazul pregătit au în raport mențiuni care par de jurnal Windows (de exemplu „canal: Security” și „EventRecordID”). Sunt date sintetice; nu există fișiere EVTX și nu se pot verifica cu uneltele Windows.

### Ce pagini să nu deschideți cu acest caz

Aceste pagini nu au ce arăta din cazul demonstrativ; goale, ar părea o lipsă de probe:

- „Analiza riscului”: scorul se calculează numai din fișiere de jurnal Windows (.evtx), iar cazul nu are;
- „Conturi locale și USB”: la fel, se completează numai din fișiere .evtx (stickurile se arată din „Constatări” și „Analiza registrului Windows”);
- „Informații despre amenințări” (există numai în modulele „Arhipelag” și „Continent”): depinde de pachetele de amenințări instalate, nu de acest caz;
- panoul „Arborele proceselor” din „Jurnale Windows (EVTX)”: nu îl desfaceți; arată procesele care rulează acum pe calculatorul de demonstrație, nu pe cele din poveste.

## 5. Întrebări ale clientului și răspunsuri cinstite

**Merge pe o stație izolată?** Da. Modulul „Insula — Stație izolată” nu conține cod de rețea.

**De ce nu merge pe Linux sau pe Mac?** Pentru că citește ce ține Windows despre el însuși: jurnalele, registrul, conturile și politicile. Un calculator cu Linux sau cu macOS nu are aceste lucruri, iar aplicația nu are cititoare pentru jurnalele lui. Pentru astfel de stații este nevoie de altă unealtă.

**Ce date pleacă din organizație?** Produsul nu are telemetrie și nu trimite date furnizorului. Cererea de licență conține produsul, modulul, identificatorul calculatorului (Hardware ID) și data; o transmiteți dumneavoastră. Modulele de rețea comunică în rețeaua dumneavoastră pentru funcțiile de domeniu și colectare.

**Cine vede ce am controlat?** Furnizorul nu: rezultatele rămân pe calculatorul de control sau pe suportul ales de dumneavoastră. Pe calculator, cazurile stau în folderul contului Windows care a lucrat, iar registrele și jurnalul sigilat într-un folder la care ajung numai administratorii și sistemul. Aplicația nu criptează cazurile: un administrator Windows al acelui calculator le poate deschide.

**Cât durează un control?** Depinde de calculator și de cât de mari sunt jurnalele lui. În proba noastră automată, pe o mașină virtuală cu Windows Server 2025, pasul „Control stație”, cu măsuri și cu raportul PDF, a durat în jur de un minut. Spuneți durata măsurată de dumneavoastră la pregătire, nu pe aceasta.

**Are inteligență artificială?** Modulul „Insula” nu conține niciun model.

**Ce acoperă licența?** Un calculator, un modul, o perioadă. După expirare aplicația pornește doar în citire; monitorul dispozitivelor continuă să scrie în jurnalul stației. Condițiile exacte sunt în textul licenței.

**Ce se întâmplă cu datele mele dacă nu mai plătesc?** Rămân ale dumneavoastră, pe calculatorul dumneavoastră. Programul nu le șterge și nu le blochează: după expirarea licenței pornește doar în citire, deci cazurile făcute se pot deschide și citi. Nu se mai fac controale noi până la o licență nouă.

**Este certificat sau acreditat?** Nu. Nu înlocuiește acreditarea unui sistem.

**Este antivirus sau EDR?** Nu. Nu blochează dispozitive și nu oprește atacuri în timp real. Nu are SIEM și nici actualizare automată.

**Ce NU dovedește?** Intenția și persoana. Ce nu a fost colectat. Absența unei constatări nu înseamnă că stația este curată. Raportul nu este raport de constatare și nici expertiză.

**Pe ce a fost testat?** Cititoarele marcate „validat pe date reale” au fost comparate cu fișiere Windows reale. Celelalte și regulile care trag concluzii au fost încercate pe date sintetice și pe mașini virtuale. O validare criminalistică independentă nu există încă.

**Programul este semnat digital?** Răspundeți după arhiva pe care o aveți: dacă furnizorul nu a semnat-o, Windows poate afișa un avertisment și integritatea se verifică prin SHA-256.

**Ce Windows cere?** Windows pe 64 de biți; .NET nu trebuie instalat. Versiunile declarate sunt Windows 11, Windows 10 LTSC 2019/2021 și Windows Server 2022/2025 cu interfață grafică; nu au fost verificate pe rând în laborator. Propuneți o probă pe o stație a clientului.

## 6. Ce să NU promiteți

- că găsește orice atac sau că „stația este curată”;
- că spune cine este vinovat;
- că înlocuiește expertul, antivirusul sau acreditarea;
- că blochează stickuri;
- că are un registru de medii în interfață;
- că spune ce s-a trimis printr-o conexiune: arată că a existat, către ce adresă și când, nu și conținutul;
- termene, funcții sau certificări care nu sunt în documentele furnizorului.

## 7. După demonstrație: readuceți calculatorul la starea inițială

**Cel mai sigur:** reveniți la instantaneul mașinii virtuale făcut înainte.

Fără instantaneu:

1. Închideți aplicația.
2. Ștergeți `D:\Demo` (confirmați și ștergerea fișierelor marcate „doar citire”).
3. În `%LOCALAPPDATA%\LogAnalyzer\Cases` ștergeți **numai** cazurile create la demonstrație.
4. Pe „Acasă”, la „Cazuri recente”, folosiți „Elimină din listă” pentru ele.

Ce nu se șterge astfel: urmele controlului rulat pe calculator, istoricul monitorului de dispozitive și al stickului conectat și jurnalele aplicației (în `%ProgramData%\LogAnalyzer` și în Windows). `Dezinstaleaza.cmd` nu șterge cazurile și registrele. Dacă trebuie să nu rămână nimic, folosiți instantaneul.

**Nu amestecați niciodată cazul de demonstrație cu cazuri reale** și nu instalați demonstrația pe o stație a clientului.
