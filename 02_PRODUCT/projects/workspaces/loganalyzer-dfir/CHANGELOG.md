# Jurnalul versiunilor

## 1.1.0

Surse noi de probă. Cazurile făcute cu 1.0.0 se deschid ca înainte. „Reanalizează cazul deschis” scoate urmele noi și din registrele, jurnalele și baza SRUM (în care Windows ține ce consumă fiecare program) colectate mai demult. Istoricul camerei, telefoanele legate și mesajele Office cer o colectare nouă; urmele din registrul conturilor apar numai dacă el a fost colectat (de exemplu cu „Complet”).

### Nou
- Calculatoarele la care s-a pornit o conexiune din conturile stației (Remote Desktop, unități de rețea, PuTTY), adresele salvate în PuTTY și WinSCP și textele căutate în File Explorer, din registrul fiecărui cont. Parolele salvate nu sunt citite.
- Pe o stație declarată izolată, raportul pune lângă declarație calculatoarele la care s-a pornit o conexiune.
- Istoricul unui stick arată, din jurnalul volumelor NTFS, litera, eticheta, cât a stat montat, cum a fost eliberat și cum s-a schimbat spațiul liber. Un suport FAT32 sau exFAT nu apare în acest jurnal.
- Constatarea despre cine a folosit un suport spune și eticheta volumului, când registrul Windows o leagă de suport prin seria lui.
- Driverele vulnerabile, rău intenționate sau legitime, dar folosite și de atacatori, sunt recunoscute după amprentă (lista LOLDrivers), iar alte unelte de acces de la distanță după numele fișierului (o parte din lista LOLRMM), fără internet.
- Autentificările și evenimentele Windows sunt numărate în două tabele noi, cu export CSV; autentificările apar și în raport.
- Cronologia arată ce a citit și a scris pe disc fiecare program, adunat pe cont și pe zi (SRUM).
- Cronologia arată ecranele legate la stație, istoricul camerei, microfonului, locației și capturii de ecran (Windows 11), profilurile cu un telefon legat și programele folosite de pe bara de activități.
- „Ce s-a șters și de cine?” ține seama și de numărătoarea ștergerilor făcută de Windows și de urma uneltei SDelete (licența acceptată, din registrul contului). Documentele numite în mesajele Office apar la „Activitatea utilizatorului”.
- Aplicația arată de când este pe stație Windows-ul de acum și ce a fost înainte. Urmele refăcute de o actualizare nu mai sunt prezentate ca posibilă curățare, dacă o a doua urmă confirmă data.
- Controlul stației spune dacă au rămas poze Windows Recall (poze ale ecranului, făcute de Windows) în profiluri, câte zile au rămas până la data acreditării scrisă de ofițer și că Microsoft recomandă parole de cel puțin 14 caractere (minimul cerut de aplicație rămâne 12).

### Reparat
- Un rând din baza SRUM cu o dată care nu poate fi adevărată (nu este în calendar, este dinaintea anului 2012, când SRUM nu exista, sau cu peste o zi după colectare și după analiză) nu mai oprește citirea bazei și nu mai ajunge în constatări: este lăsat deoparte, iar raportul spune câte sunt și ce fel de dată au.
- Traficul în rețea din ultima oră a unei zile (UTC) nu mai este socotit în ziua următoare.
- Ieșirile documentelor clasificate nu mai numesc un stick când jurnalul volumelor NTFS arată că litera era a altui volum sau că eliberarea stickului începuse deja; textul spune de ce.
- Dacă fișierul `-wal` de lângă o bază de date (istoricul unui browser, indexul Windows Search) nu se poate citi până la capăt, analiza spune că ultimele înregistrări pot lipsi și de ce.
- Raportul mascat ascunde și etichetele volumelor, numele partajărilor din lista unităților de rețea ale unui cont, numele sesiunilor salvate și seriile ecranelor și ale stickurilor. O serie foarte scurtă sau scrisă altfel decât în probe poate rămâne vizibilă.
- La „Rulări și diferențe”, aceeași constatare care se sprijină pe alte înregistrări apare ca modificată, nu ca dispărută și apărută din nou. Prima pagină a raportului spune cu ce versiune s-a făcut analiza, dacă nu este cea a programului.
- Un fișier al cărui nume conține caractere ascunse, care pe ecran l-ar arăta altfel decât este, apare în tabelele investigației și în fișa de detalii cu acele caractere scrise, de exemplu `raport⟨U+202E⟩fdp.exe`.

## 1.0.0

Prima versiune destinată vânzării.

### Nou
- Trei module dintr-un singur cod: Insula (stație izolată), Arhipelag (rețea izolată), Continent (rețea conectată).
- Controlul stației cu raport pentru proces-verbal; cazuri cu probe, custodie, cronologie, constatări și raport de incident.
- Licență offline `LA2`, pe stație, pe modul și pe capabilități, cu dată de expirare. Cererea de licență este un fișier.
- Fereastra „Despre și licență”: versiune, modul, titular, expirare, drepturi, Hardware ID, starea semnăturii; reînnoire oricând; avertisment cu 30 de zile înainte de expirare.
- License Manager pentru vânzător: valabilități gata făcute (probă 30 de zile, 1 an, 2 ani, dată aleasă) și registrul licențelor emise.
- Monitor de dispozitive, registre, politici și profil de proceduri.
- Încărcarea fișierelor locale în toate modulele; paginare la evenimente, cronologie și registru.
- Notele analistului se salvează în cazul deschis.
- Runtime .NET 10.0.16 inclus în pachet; YamlDotNet 18.1.2.
- Baza de lucru este cifrată cu SQLite3 Multiple Ciphers 2.8.0 (SQLite 3.54.1), în locul unei biblioteci care nu mai primea reparații. Bazele existente se deschid fără nicio conversie.
- `LogAnalyzer.Motor.exe`: cititor de jurnale Windows pentru investigație, într-un proces separat, izolat unde stația permite.
- Listele PCA din Windows 11 (programe pornite din interfață) și ultima folosire a camerei și a microfonului.
- Meniu pe clic dreapta în tabele, „Oprește importul”, pagina „Setări” cu pachetul pentru asistență și scurtăturile de la tastatură.
- Nivelurile „Simplu” și „Expert”.
- Ghidul de utilizare și ghidul de instalare au poze ale ferestrelor.
- Măsurat de furnizor pe un Windows Server 2025 cu 4 procesoare: importul unui jurnal de 150.000 de evenimente (64 MB) a scăzut de la 49 de secunde la 5,5–10,1, în șapte măsurători; motorul de citire a dat pe 128 de jurnale aceleași 74.250 de înregistrări ca Windows, caracter cu caracter; fereastra nu mai îngheață la căutare (înainte: 3,8 secunde); un jurnal Security cu 15.579 de înregistrări este citit de motor în 0,04 secunde, față de 0,79 cu cititorul Windows.

### Reparat
- Rapoartele sesiunii nu mai afirmă integritate, caracter oficial sau liste complete când nu le au.
- Orele au fusul scris: în investigație, ora cazului cu UTC în paranteză; în unele tabele, UTC.
- Orele lucrate se calculează numai din perechi reale de evenimente.
- Matricea MITRE pornește din detecțiile reale, iar acoperirea din regulile încărcate.
- Testarea regulilor folosește motorul real.
- O licență validă care nu poate fi salvată este raportată separat, iar cea veche nu se pierde.
- Exporturile CSV sunt complete și neutralizează formulele; STIX și MISP conțin indicatorii întregii sesiuni.
- Au fost eliminate din aplicație comenzi fără legătură, care inventau date.
- Un ceas pus odată greșit nu mai face refuzate licențele emise ulterior: ora înregistrată se ține separat pe fiecare licență.
- Actualizarea nu mai este refuzată după un autotest rulat din folderul instalat.
- Instalarea, actualizarea și dezinstalarea nu mai eșuează când antivirusul ține deschis câteva secunde un fișier al programului: se reiau, cel mult un minut.
- Aplicația pornește și când WMI sau lista plăcilor de rețea nu răspunde, iar o primă pornire întreruptă se reia.
- O bază de lucru care nu mai poate fi citită (parolă Windows resetată, fișier deteriorat) nu mai oprește pornirea: aplicația întreabă, o pune deoparte și face una nouă.
- O listă de conturi deteriorată sau ținută de alt program nu mai este luată drept prima pornire, care ar fi scris peste ea.
- Acoperirea din matricea MITRE numără și regulile investigației complete.
- O constatare este „coroborată” numai când două surse independente arată același fapt despre același obiect.
- Exportul mascat ascunde identificatori care rămâneau la vedere (adrese urmate de punct, stații cu nume scurt, nume din fișiere).
- Parolele recunoscute în comenzi se ascund în constatări și rapoarte; una scrisă altfel poate rămâne vizibilă.
- Un istoric de navigare pregătit anume nu mai poate șterge un fișier de pe calculatorul analistului și nu mai poate opri analiza.
- Lista conturilor modificată în afara aplicației nu dă nimănui drepturi și este spusă; la fel, un registru de transferuri scris din afară.
- Două calculatoare diferite nu mai sunt numărate ca două surse independente.
- Monitorul de dispozitive spune când nu mai poate citi lista și sigilează intervalul neurmărit.
- Politica firewall-ului privat se citește din cheile corecte.
- O versiune mai veche pornită pe același cont nu mai pierde rândurile din baza de lucru.
- La „Control nou”, ce ați scris și nu este într-un raport salvat nu se mai pierde fără întrebare.
- Au fost eliminate parsere și servicii pe care nu le apela nimic, inclusiv trimiterea către SIEM.
- Un jurnal Windows curat nu mai este spus corupt, unul fără sume de control este citit, iar o înregistrare pierdută este spusă.
- Un nume real scris ca un pseudonim nu mai rămâne la vedere în ieșirile mascate.
- Un jurnal de monitor necitit nu mai ascunde dispozitive sau abateri dovedite în jurnalul de audit.
- Un raport de control salvat dar neînregistrat în caz nu mai este spus nesalvat.
- Un text de comandă ostil nu mai oprește analiza unui caz la citirea comenzilor.
- O politică de stocare optică necitită nu mai este prezentată ca „fără blocare”.

### Reparat după ultimele verificări
Pe domenii, după ce se vede în program.

#### Protecție
- Un jurnal de audit folosit nu mai este sigilat din nou de program când îi lipsește cheia: programul o spune la pornire, iar administratorul principal hotărăște, cu parola lui.
- Dacă datele aplicației au fost șterse, prima pornire spune că stația a mai fost folosită, cât timp există fișierul martor, ținut separat.
- Un jurnal de audit ținut deschis de alt program nu mai închide aplicația.
- Comenzile de verificare manuală nu mai pot porni un text ascuns într-un nume din probe, nici când rândul tipărit se rupe în două.
- Sunt recunoscute mai multe feluri de a opri protecția Windows și de a goli jurnalele: comenzi codificate, lipite, scrise în buclă sau cu denumirea serviciului.
- O comandă scrisă anume ca să blocheze citirea nu mai ține pe loc importul, investigația sau monitorul.
- Un jurnal Windows golit prin marcarea blocurilor lui nu mai trece drept jurnal fără evenimente.
- Exportul mascat ascunde și numele lipite de alte litere, scrise cu semne procentuale sau la genitiv, și mai multe feluri de parole scrise în comenzi.
- A doua persoană vede setările unei politici înainte de a o aproba, iar o politică anulată nu mai rămâne „Verificată”.
- Un folder de caz în care este pusă o legătură către alt loc este refuzat înainte de prima scriere.
- O cale scrisă de un utilizator al stației care duce la alt calculator nu mai este deschisă de program; constatarea spune că semnătura nu a fost verificată.
- După resigilarea jurnalului de audit nu mai contează aprobările, politicile și controalele scrise înainte; fereastra o spune înainte de confirmare.
- Jurnalul de lucru al aplicației și registrul de proveniență stau în folderul protejat al programului, nu lângă program, unde le putea citi orice cont.
- Un fișier de registru Windows cu mii de chei una în alta nu mai ține analiza pe loc.
- O colectare pornită ca administrator nu mai deschide programe și nu mai citește foldere ale unui utilizator care duc la alt calculator.
- Un raport trecut în jurnalul de audit doar înainte de ultima resigilare nu mai este confirmat la verificare.
- Oprirea auditului Windows de către un om (evenimentul 4719) apare și în alertele live, cu aceeași gravitate ca în „Conturi locale și USB”.

#### Investigație
- „Ce s-a șters și de cine?”: răspunsul este pe pagina cazului și în raport și se păstrează în caz.
- Fișierele aduse și necitite sunt numite; raportul nu mai spune „nu s-a găsit nimic” peste ele.
- Probele aduse de pe altă stație nu mai sunt amestecate pe tăcute cu ale acestui calculator, iar constatările rămân pe stația lor.
- O sursă sau un pas care nu reușește nu mai oprește analiza: starea devine parțială și numește pasul, fără rezultatul unei rulări mai vechi.
- O constatare citează numai faptele din intervalul ei și de pe calculatorul ei.
- Actul, aprobatorul și scopul nu mai trec de la o investigație la următoarea și nu mai înlocuiesc ce ați scris.
- Un caz închis se redeschide de aprobator, cu motiv, și după repornirea programului.
- „Amprente pentru registrul de custodie” afișează codurile fără să închidă cazul; închiderea se face din „Flux de lucru”.
- O analiză întreruptă, de operator sau de oprirea calculatorului, este spusă prima, pe pagină și în raport, iar constatările rămase sunt arătate ca ale analizei dinainte.
- Constatările spun numai ce arată probele lor: au ora faptei proprii, numesc constatările vecine cu număr și oră, iar o scurtătură nu mai este prezentată ca dovadă că fișierul a fost deschis.
- „Nedetectat” despre ascunderea urmelor se spune numai când jurnalele acoperă perioada; altfel raportul spune „nedeterminat”.
- Raportul unui caz închis spune cine l-a închis, cine a aprobat și ce s-a hotărât despre constatări.
- După o analiză nouă, o decizie rămâne la constatarea ei, chiar dacă aceasta are alt număr, și nu mai trece la altă constatare cu numărul ei vechi.
- O constatare respinsă de revizor ca fals pozitiv nu mai este numărată la cele grave: apare după ele, cu cine a respins-o, în rapoarte, în rezultatul cazului, pe „Acasă” și între alerte.
- Un calculator cu nume lung, pe care Windows îl scrie uneori scurtat la 15 litere, nu mai este luat drept două calculatoare. Două calculatoare ale căror nume diferă abia după a 15-a literă rămân două când jurnalele le scriu pe amândouă.
- La un caz nou, decizia aleasă pentru cel dinainte nu mai rămâne aleasă. Lista deciziei pornește goală: fără o alegere nu se înregistrează nimic.
- O respingere dată înainte de probe noi nu le mai ascunde, iar raportul nu mai numără o respingere pe care închiderea cazului o refuză.
- În „Flux de lucru”, răspunsul apare lângă butonul apăsat, iar un nume care nu este cont nu mai blochează închiderea.
- Secțiunea „Legături între evenimente” se vede și într-un caz redeschis.
- Cu jurnalele mai multor calculatoare în același caz, un stick este numit numai pentru ce s-a făcut pe calculatorul la care a fost conectat; la fel rețelele, sesiunile și documentele clasificate.
- În „Legături între evenimente”, o scurtătură nu mai apare ca deschidere a fișierului.
- Prima pagină a raportului spune în cuvinte simple ce arată constatarea care le leagă pe celelalte și câte hotărâri mai sunt valabile.
- Formularul de jos investighează folderul ales la pasul 1, nu calculatorul pe care lucrați.
- Raportul mascat al unui caz redeschis ascunde tot ce ascundea primul.
- Un caz închis arată din nou codurile închiderii, fără să scrie nimic în caz.
- „Prima instalare” a unui stick este data care nu se mai schimbă. Înainte, investigația dădea sub acest nume data ultimei instalări, pe care o schimbă orice actualizare a driverului; acum ultima instalare este spusă separat și nu mai trece drept conectare.

#### Controlul stației
- Răspunsul „NU” al controlorului intră în concluzie și cere o măsură, care nu se mai pierde când răspunsul este schimbat și pus la loc.
- Un punct este CONFORM numai dacă s-a citit ceva și „remediat” numai dacă a trecut de la NECONFORM la CONFORM.
- Perioada începe în prima zi a ordinului, iar zilele sunt cele din calendarul României.
- Două recomandări americane, fără temei românesc, nu mai apar ca neconformități.
- Măsura unui punct pe care programul nu îl poate declara conform este închisă de ofițer, cu motiv și nume.
- Întrebările controlorului au și răspunsul „Nu se aplică”, cu motiv obligatoriu, tipărit în raport.
- Într-un caz închis al stației nu se mai scrie un control nou; programul spune ce aveți de făcut.
- Un răspuns devenit „NU” redeschide măsura închisă de ofițer, iar „Nu se aplică” își cere propriul motiv.
- „Control nou” citește din nou controalele dinainte, iar un raport deja salvat nu mai este cerut încă o dată.
- Redeschiderea unei măsuri, făcută de un răspuns nou, este spusă pe pagină și trecută în jurnalul de audit.

#### Registre
- Aprobatorul, martorul, numărul de copii și clasificarea nu mai trec de la un transfer la următorul.
- Un CSV salvat din Excel păstrează literele românești din nume. Rândurile stricate, coloanele necunoscute și ghilimelele neînchise sunt spuse, cu numărul rândului, nu trecute cu goluri.
- Un registru tipărit cu rânduri nesalvate o spune.
- Un tabel salvat din Excel ca „CSV (MS-DOS)” este refuzat, în loc să fie citit cu alte litere în nume.
- Un transfer este verificat înainte de întrebarea care nu se mai poate anula.
- Un cont scris pentru două persoane este semnalat și nu este pus pe seama niciuneia.
- Orele din registre sunt ora României, oricare ar fi fusul stației.

#### Import și căutare
- Un tabel cu conturile unei stații nu mai este citit ca listă de administratori.
- O oră fără fus orar este citită ca ora României, iar programul o spune.
- Căutarea nu ține cont de literele mari sau de diacritice și caută și în câmpurile evenimentului.
- Fișierele pe care importul nu le-a citit sunt numite, și cele fără extensie; ce poate citi numai investigația este trimis acolo.
- Căutarea de sus găsește după cuvinte și după formele lor; alertele vin primele.
- „Panou general” arată datele încărcate în toate modulele.
- Rândurile unui tabel fără oră rămân fără oră și nu mai intră în cronologie.
- Parolele greșite urmate de o intrare reușită sunt o singură alertă, gravă, cu ce aveți de făcut.
- După repornirea programului, regulile se verifică din nou asupra datelor păstrate; până se termină, paginile nu dau număr de alerte.
- Căutarea găsește și pluralul și alte forme ale cuvintelor din tabele, iar când nu găsește nimic spune care cuvânt are rezultate singur.
- Alertele se fac din toate evenimentele încărcate, nu numai din cele mai noi 20.000. Când sunt încărcate peste 50.000, „Analiza riscului” spune lângă scor ce s-a citit, iar un nivel scăzut nu mai este verde. Punctele din tabel dau scorul.
- Raportul sesiunii spune câte semne de atac asupra parolelor de domeniu (Kerberos) s-au găsit, cât de grave sunt și pe ce pagină se văd.
- Atacurile asupra domeniului, conturile, grupurile și mediile USB mai vechi decât cele mai noi 50.000 de evenimente apar pe pagini și în rapoarte. Dacă peste 200.000 de evenimente contează, se folosesc cele mai noi, iar pagina spune câte. Conectările de verificat se caută numai în cele mai noi 50.000, iar rapoartele o spun lângă cifră.
- Pe paginile „Active Directory” și „Conturi locale și USB” și în rapoartele lor, rândurile grave sunt primele. Un tabel cu peste 1.000 de rânduri este scurtat în PDF și în HTML, iar raportul spune câte sunt; fișierul CSV le are pe toate.
- Fiecare raport PDF are un titlu, pe care programul de citit îl arată în locul numelui fișierului, și limba română, după care cititorul de ecran alege vocea.
- Un jurnal golit poartă același nume în alertă și în cronologie, iar o schimbare a auditului făcută de Windows nu mai este pusă pe seama procedurii unității.

#### Ecrane
- Severitatea are aceeași culoare, același semn și același cuvânt în toate tabelele. La monitorul de dispozitive și la conturi, roșul este păstrat pentru alarme.
- Textul mărunt a fost mărit, iar un buton inactiv se poate citi.
- La controlul stației și la conturi, răspunsul apare lângă butonul apăsat. Numele acțiunilor vin dintr-o singură listă.
- Sesiunea se blochează din antet sau cu Ctrl+Shift+L.
- Autentificarea, scopul controlului, registrul de transferuri și profilul de proceduri se pot folosi și pe un ecran mic sau cu textul mărit.
- Toate tabelele au un nume pentru cititorul de ecran, iar marginile butoanelor și ale câmpurilor se văd mai bine.
- Pagina „Active Directory” rămâne în meniu și cu funcțiile de rețea oprite, iar o pagină oprită spune de ce și cine o pornește.
- Rotița mausului nu mai schimbă valoarea unei liste închise și derulează pagina și peste parole, carduri sau la capătul unei zone.
- Confirmarea transferului încape pe ecran, iar reușita apare lângă buton.

#### Documente
- Rapoartele despre Active Directory și despre conturile locale poartă marcajul, stația, unitatea și autorul.
- Ghidul și anexele folosesc numele de pe ecran.

### Securitate
- `LA1` (fără modul) este acceptată numai de Insula; instrumentele emit numai `LA2`.
- Operațiile de import, export, raport, conturi și politici cer licența; după expirare aplicația este în citire.
- Folderele de seturi de amprente și de informații despre amenințări pregătite de un utilizator standard sunt refuzate.
- Fișierele YAML neîncrezute sunt citite cu plafoane; regulile refuzate rămân listate.
- `--self-test-out` nu mai suprascrie alt fișier decât un raport self-test.
- Cheia pachetelor de date se scrie criptată.
- Motorul de citire a jurnalelor pornește într-un AppContainer fără drepturi, unde stația permite; altfel cu drepturi reduse.
- Fișierele și folderele se deschid numai prin `explorer.exe` din folderul Windows.
- Sesiunea blocată ascunde toate ferestrele aplicației, nu numai fereastra principală.
- Inactivitatea se măsoară după tastatură și mouse; o pagină care se reîmprospătează singură nu mai ține sesiunea deschisă.
- A fost scoasă din cod o a doua schemă de licențe, mai veche și mai slabă, rămasă nefolosită.
- Programele livrate nu conțin calea folderului în care au fost compilate; un pachet în care ea apare este refuzat la împachetare.
- Scriptul de colectare din pachet este comparat cu cel cu care a fost compilat programul.

### De știut la actualizarea de la o versiune anterioară
- O stație cu serie generică a plăcii de bază primește un Hardware ID nou (include identificatorul SMBIOS): licența trebuie reemisă.
- Licențele `LA1` de pe Arhipelag și Continent trebuie înlocuite cu `LA2`.
- Cheile din schema veche nu sunt acceptate.

### Constatări deschise
Opt, niciuna critică sau mare: cinci așteaptă o hotărâre a proprietarului produsului, iar trei sunt limite mici, cunoscute: ale mascării, ale citirii unui script și ora UTC din „Cronologia evenimentelor”. Lista: `release-gate/findings-register.json`; cele de securitate și de licență sunt descrise în `SECURITY_AUDIT.md`.

### Limite cunoscute
- Produsul nu este certificat și nu este acreditat.
- Matricea de versiuni Windows nu este testată integral; validarea pe corpus real nu este făcută de CI.
- Rapoartele sesiunii nu reverifică amprentele; reverificarea o face raportul de caz.
- Nu există SIEM, recepție syslog în interfață, actualizare automată, retragere de la distanță a licenței, notificări NIS2, CASE/UCO, Plaso sau conversie KQL/SPL.
- `intel.online` și `update.online` sunt rezervate, fără funcție.
- Semnătura Authenticode există numai dacă furnizorul a configurat-o.
- Mascarea nu recunoaște orice nume scris într-un text liber. Citiți fișierul mascat înainte de predare.
- Lista completă: `docs/utilizare/NOTE_DE_LANSARE.md`.
