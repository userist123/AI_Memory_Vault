# Procedura pentru vulnerabilități și incidente de securitate — pentru furnizor

Intern. Nu se livrează clienților. Nu este consultanță juridică: ce trebuie să confirme un jurist este marcat **„de confirmat de jurist”**.

**De ce există.** Regulamentul (UE) 2024/2847 (Cyber Resilience Act, CRA), art. 14, se aplică din **11.09.2026**, și pentru produsele vândute înainte (art. 69 alin. 3). Producătorul raportează autorităților o vulnerabilitate a produsului pe care cineva o folosește deja într-un atac și un incident grav care atinge securitatea produsului. Primul termen este de **24 de ore**.

## 1. Când sună telefonul: primele 24 de ore

1. **Scrieți data și ora la care ați aflat.** De aici curg termenele, nu de când ați terminat verificarea. Termenele în ore curg și noaptea, în weekend și de sărbători.
2. Deschideți un dosar nou (secțiunea 8) și puneți în el mesajul primit, neschimbat.
3. Răspundeți la două întrebări:
   - **Vulnerabilitate exploatată:** există dovezi credibile că cineva a folosit-o deja, fără drept, pe calculatorul altcuiva?
   - **Incident grav:** a fost atinsă capacitatea programului de a proteja date sau funcții importante, ori a ajuns sau putea ajunge cod străin în program sau la un client? Exemple la noi: cheia de licență, cheia de semnare sau contul GitHub furate; un pachet modificat livrat unui client.
4. **Dacă un răspuns este „da” sau „probabil da”:** trimiteți avertizarea (textul A) prin platforma ENISA, în 24 de ore de la ora scrisă la pasul 1. O avertizare se poate completa; una netrimisă la timp nu se mai poate repara.
5. **Dacă ambele sunt „nu”:** nu există termen de raportare. Scrieți în dosar de ce, corectați problema și treceți la secțiunea 6. Dacă apare mai târziu o dovadă de folosire, ceasul pornește atunci.
6. Anunțați clienții atinși (secțiunea 5). Nu așteptați corecția dacă există ceva ce pot face până atunci.

## 2. Termenele

| Ce trimiteți | Până când | De când curge |
|---|---|---|
| Avertizarea timpurie (textul A) | 24 de ore | de când ați aflat |
| Notificarea (textul B) | 72 de ore | de când ați aflat |
| Raportul final, vulnerabilitate exploatată (textul C) | 14 zile | de când există corecția sau o măsură care o ține sub control |
| Raportul final, incident grav (textul C) | o lună | de când ați trimis notificarea de 72 de ore |

Autoritatea poate cere între timp un raport intermediar.

**De confirmat de jurist:** momentul exact în care „ați aflat”, când verificarea durează; excepția de la art. 2 alin. (7) pentru produse făcute exclusiv pentru securitate națională, apărare sau informații clasificate (Insula ar putea intra, Arhipelag și Continent nu); regula de la art. 64 alin. (10) privind amenzile microîntreprinderilor pentru depășirea celor 24 de ore. Până la răspuns lucrăm ca și cum art. 14 se aplică tuturor modulelor, în întregime.

## 3. Cine răspunde și unde se raportează

**Cine.** Proprietarul firmei. O singură persoană nu acoperă concediul și boala, deci numiți un înlocuitor care știe unde este această pagină și are acces la platformă. Numele și telefoanele nu se scriu aici; țineți-le pe hârtie, lângă dosare.

**Unde.** Platforma unică de raportare a ENISA (Single Reporting Platform). Aceeași notificare ajunge la ENISA și la echipa națională desemnată (CSIRT coordonator) din statul în care firma are sediul principal.

- Pagina platformei: <https://www.enisa.europa.eu/topics/product-security/single-reporting-platform-srp>
- Lista echipelor naționale: <https://www.enisa.europa.eu/topics/product-security/single-reporting-platform-srp/list-of-csirts-designated-as-coordinators>

**De făcut acum, nu în ziua incidentului:** obțineți accesul la platformă, aflați cine este coordonatorul pentru România (rândul nu a putut fi citit când s-a scris pagina) și parcurgeți o dată formularul. Accesul **nu a fost încercat**.

Raportarea aceasta nu ține locul celor pe care le face clientul pentru el însuși (de exemplu GDPR art. 33, 72 de ore). Termenele lui curg de când află el: încă un motiv să îl anunțați repede.

## 4. Textele, gata de completat

Platforma are formularul ei; textele sunt făcute ca să fie copiate în câmpuri. Scrieți „nu se știe încă” unde nu știți. Nu puneți numele clienților, nume de stații sau date din cazuri.

### Textul A — avertizarea timpurie (24 de ore)

> **Producător:** [denumire, stat]. **Contact:** [persoana, telefon, e-mail].
> **Produs:** LogAnalyzer DFIR, modulul [Insula / Arhipelag / Continent], versiunea [1.0.0], aplicație Windows.
> **Raportăm:** [o vulnerabilitate exploatată activ / un incident grav].
> **Am aflat la:** [data, ora, fusul orar], din [sursa: client, cercetător, verificare proprie].
> **Pe scurt:** [o frază: ce poate face atacatorul].
> **Bănuim o acțiune rău-intenționată sau ilegală:** [da / nu / nu se știe încă].
> **State membre în care știm că produsul a fost livrat:** [România, …].
> Notificarea completă urmează în 72 de ore de la ora de mai sus.

### Textul B — notificarea (72 de ore)

> **Completează avertizarea nr.** [numărul primit de la platformă].
> **Produsul și versiunile atinse:** [modulele, versiunile; de la ce versiune apare problema].
> **Natura vulnerabilității sau a incidentului:** [componenta, felul problemei, ce condiții îi trebuie atacatorului: fișier pregătit, cont pe stație, acces fizic].
> **Cum este folosită, din ce știm:** [descriere, fără pași care pot fi repetați].
> **Prima evaluare:** gravitate [scăzută / medie / ridicată / critică], pentru că [motivul]. Clienți atinși: [numărul].
> **Ce am făcut:** [măsuri luate, cu data].
> **Ce pot face utilizatorii acum:** [pași concreți].
> **Cât de sensibile sunt informațiile:** [pot fi publicate / numai pentru autorități până la corecție].

### Textul C — raportul final (14 zile de la corecție, respectiv o lună)

> **Completează notificarea nr.** […].
> **Descriere:** [ce s-a întâmplat, de la ce dată, cu ce gravitate și ce urmări].
> **Cauza:** [greșeala din program, componenta terță, cheia sau contul compromis].
> **Cine a folosit-o:** [ce se știe despre atacator sau „nu avem informații”].
> **Corecția:** versiunea [x.y.z], publicată la [data], amprenta SHA-256 a arhivei [ … ]; ce schimbă.
> **Măsuri în curs:** [ce mai urmează, cu termen].
> **Clienți anunțați:** [câți, la ce date]; au confirmat instalarea: [câți].

## 5. Cum anunțăm clienții

Art. 14 alin. (8) cere anunțarea utilizatorilor atinși și, când este cazul, a tuturor. Programul **nu trimite nimic furnizorului și nu primește nimic de la el**: nu are telemetrie, nu se actualizează singur, iar Insula nu are cod de rețea. Știți numai ce vă confirmă clientul.

1. **Lista clienților** se face din registrul de licențe emise (`%APPDATA%\LogAnalyzer\LicenseManager\issued_licenses.csv`) și din Anexele de comandă. Licențele emise din consolă nu sunt în registru: adăugați-le de mână.
2. **Omul de contact.** Fiecare Anexă de comandă are o persoană pentru anunțuri de securitate, cu telefon și adresă de corespondență. Anunțul merge la om, nu la stație.
3. **Trimiteți pe două căi:** telefon și scrisoare sau e-mail. Nu scrieți ce stații are clientul și la ce le folosește.
4. **Client cu stație fără rețea:** corecția este un pachet nou, dus pe un mediu înregistrat. Amprenta SHA-256 a arhivei merge **pe altă cale** decât mediul (telefon, hârtie). Clientul rulează `Instaleaza.cmd`; licența, cazurile și registrele rămân.
5. **Cereți confirmarea scrisă:** data, versiunea instalată, câte stații. Fără răspuns în 5 zile lucrătoare, sunați din nou. Notați fiecare încercare în dosar.

### Textul pentru clienți

> **Anunț de securitate LogAnalyzer nr.** [AAAA-NN], [data]
> **Vă privește dacă** aveți modulul [ … ], versiunea [ … ] (o vedeți în „Despre și licență”).
> **Ce se poate întâmpla:** [o frază pe înțeles].
> **Ce faceți acum:** [pași concreți, de exemplu „nu deschideți jurnale primite din surse pe care nu le cunoașteți”].
> **Corecția:** versiunea [ … ]. O primiți [pe mediu / prin …] la [data]. Amprenta SHA-256 v-o dăm separat, la telefon.
> **După instalare:** trimiteți-ne data, versiunea și numărul de stații.
> **Întrebări:** [contactul de suport].

## 6. Un raport venit din afară

Clienții și cercetătorii au în pachet pagina „Raportarea unei vulnerabilități” (`docs/RAPORTAREA_UNEI_VULNERABILITATI.html`). Ea trimite la contactul din „Despre și licență”, adică la variabila `LOGANALYZER_SUPPORT_CONTACT`. **Fără variabilă, pachetul nu are contact.** Setați-o înainte de construirea pachetului de vânzare și citiți zilnic adresa respectivă.

1. **Confirmați primirea** în cel mult 2 zile lucrătoare. Dacă raportul spune că problema este deja folosită, ceasul de 24 de ore a pornit la primire.
2. **Fișierele primite sunt ostile** până la proba contrarie: deschideți-le numai într-o mașină virtuală fără rețea și fără date reale. Nu cereți și nu primiți date din cazuri; cereți un exemplu inventat.
3. **Refaceți problema** și scrieți rezultatul în dosar. Spuneți-i raportorului ce ați găsit, și când nu sunteți de acord.
4. **Conveniți data publicării.** Obișnuit: când corecția este la clienți, cel mult 90 de zile.
5. **Nu amenințați** pe cineva care a raportat cu bună-credință. Ce puteți promite în scris: **de confirmat de jurist**.
6. Mulțumiți-i și numiți-l în notele de lansare numai dacă vrea.

> **Răspuns la primire.** Bună ziua. Am primit mesajul dumneavoastră din [data, ora] despre [subiectul]. L-am înregistrat cu numărul [VULN-AAAA-NN]. Îl verificăm și vă scriem până la [data]. Vă rugăm să nu publicați detaliile până atunci și să nu ne trimiteți date personale sau date din cazuri reale.

**Depozitul de cod este public. Nu scrieți vulnerabilitatea în el** înainte ca pachetul corectat să existe: nici într-un „issue”, nici în numele unei ramuri, nici în mesajul unui commit sau într-un pull request. Pe GitHub folosiți o ciornă de „security advisory”.

## 7. Corecția

1. Corectați, adăugați un test care eșuează fără corecție, măriți versiunea.
2. Construiți și livrați ca la orice versiune: [ghidul furnizorului](GHID_FURNIZOR_EMITERE_LICENTE_SI_LIVRARE.md), secțiunile 4 și 5.
3. Scrieți în notele de lansare ce s-a corectat, fără pașii atacului.
4. Dacă o cheie a fost compromisă: licență sau politică de stație — pereche nouă, pachete noi și licențe reemise; semnarea codului — revocați certificatul și anunțați amprenta celui nou pe altă cale.

**Problemele din componentele altora.** Construirea se oprește dacă un pachet NuGet are o vulnerabilitate cunoscută, dar verificarea are loc **numai când rulează CI**. Porniți workflow-ul „LogAnalyzer DFIR Build & Package” de mână o dată pe săptămână și după fiecare actualizare de securitate .NET. Motorul (`LogAnalyzer.Motor.exe`) folosește numai biblioteca standard Rust, pe care CI nu o verifică: urmăriți dumneavoastră anunțurile Rust (versiunea este în `LogAnalyzer.Motor/rust-toolchain.toml`). Fișierul `.cdx.json` din pachet (SBOM) spune ce componente are fiecare versiune livrată.

## 8. Dosarul: ce se păstrează

Câte un folder pentru fiecare caz, `VULN-AAAA-NN`, pe calculatorul offline al furnizorului, cu o copie de siguranță criptată. **Nu în depozitul de cod.**

- mesajul primit și ora; cine a hotărât, ce și de ce, cu ora fiecărei hotărâri;
- textele trimise și confirmările platformei;
- lista clienților anunțați: data, calea, confirmarea;
- corecția: commitul, versiunea, amprentele arhivelor livrate.

Păstrați dosarul cel puțin până la sfârșitul suportului versiunii. Termenul legal: **de confirmat de jurist**.

## 9. Înainte de prima vânzare

- [ ] Acces la platforma ENISA și coordonatorul din România notat pe hârtie.
- [ ] Un înlocuitor numit și instruit.
- [ ] `LOGANALYZER_SUPPORT_CONTACT` setat; un mesaj de probă trimis la acea adresă a fost citit.
- [ ] Fiecare Anexă de comandă are contactul pentru anunțuri de securitate.
- [ ] O probă făcută cu ceasul în mână: raport inventat, textul A completat, lista clienților scoasă din registru.
- [ ] Punctele „de confirmat de jurist” au răspuns.
