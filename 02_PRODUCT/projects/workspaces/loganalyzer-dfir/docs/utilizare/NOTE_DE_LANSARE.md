# LogAnalyzer 1.0.0 — note de lansare

Aplicație Windows pentru controlul stațiilor și analiza probelor digitale. Trei module dintr-un singur cod.

## 1. Ce include fiecare modul

| Funcție | Insula | Arhipelag | Continent |
|---|:---:|:---:|:---:|
| Controlul stației și raportul pentru proces-verbal | da | da | da |
| Cazuri, probe, custodie, investigație completă | da | da | da |
| Jurnale Windows, registru, cronologie, amenințări și detecții, MITRE ATT&CK | da | da | da |
| Monitor de dispozitive și medii de stocare | da | da | da |
| Registrul utilizatorilor și registrul de transferuri | da | da | da |
| Politici (verificare) și profil de proceduri | da | da | da |
| Aplicarea unei politici pe stație | nu | da | da |
| Colectarea prin scriptul de audit (pagina „Colectare date”) | nu | da | da |
| Active Directory, investigație în domeniu și e-mail | nu | da | da |
| Monitorizare în timp real | nu | da | da |
| Izolarea proceselor suspecte, acțiuni de răspuns | nu | da | da |
| Informații despre amenințări, export STIX 2.1 și MISP | nu | da | da |
| Explicații cu model de inteligență artificială local (opțional, modelul nu este inclus) | nu | nu | da |
| Cod de rețea în program | nu | da, rețea internă | da |

Funcțiile de rețea merg doar când modul stației le permite. Într-un mod izolat sunt blocate. În Arhipelag modul de rețea este implicit. În Continent stația rămâne în mod izolat până primește o politică semnată (`LogAnalyzer.policy`), iar pachetul trebuie construit cu cheia publică a politicii.
Unele pagini cer un drept în licență; drepturile licenței dumneavoastră apar în „Despre și licență”. Capabilitățile `intel.online` și `update.online` sunt rezervate, fără funcție în 1.0.

## Ce primiți în 1.0.0 față de versiunile de dezvoltare

- Un cititor propriu de jurnale Windows (`LogAnalyzer.Motor.exe`) pentru investigație, într-un proces separat, cu drepturi reduse.
- Citirea listelor PCA din Windows 11 și a ultimei folosiri a camerei și a microfonului.
- Meniu pe clic dreapta în tabele, „Oprește importul”, pagina „Setări” cu pachetul pentru asistență și scurtăturile de la tastatură.
- Reparații: „coroborată” cere același fapt despre același obiect; parolele din comenzi nu se arată; exportul mascat ascunde mai mulți identificatori; textele tastate la controlul stației nu se mai pierd fără întrebare.

### Ce s-a măsurat
Am măsurat noi (furnizorul), pe un Windows Server 2025 cu 4 procesoare (mașină virtuală). Pe alt calculator timpii pot fi alții.
- Importul unui jurnal de 150.000 de evenimente (64 MB): 7,5 secunde (înainte: 49).
- Motorul de citire, scris în Rust: pe 128 de jurnale, aceleași 74.250 de înregistrări ca Windows, caracter cu caracter.
- Căutare: fereastra nu mai îngheață (înainte: 3,8 secunde).
- Un jurnal Security cu 15.579 de înregistrări: 0,04 secunde cu motorul, față de 0,79 cu cititorul Windows.

## 2. Ce s-a verificat și cum

- **Teste automate** pe Windows, la construirea fiecărei versiuni.
- **Separarea edițiilor:** un test verifică fișierele construite. Insula nu conține cod de rețea; Arhipelag nu conține cod exclusiv de internet.
- **Autotestul programului:** rulează `--self-test` fără .NET instalat și cu traficul de ieșire blocat.
- **Componente:** versiuni de pachete blocate, verificare de vulnerabilități cunoscute, lista componentelor (SBOM, CycloneDX) și `SHA256SUMS`.
- **Laborator:** modulele au fost încercate pe mașini virtuale izolate, în parte cu date sintetice. Nu toate funcțiile au fost încercate pe echipamente reale.
- **Verificare de securitate internă.** Nu este un audit al unui organism extern.

## 3. Limite cunoscute

### Defecte cunoscute, în reparare
Sunt defecte, nu limite alese. Lipsesc din listă numai cele mici.
- **Critic:** un istoric de navigare pregătit anume, luat de pe o stație, poate șterge la analiză un fișier de pe calculatorul analistului. Până la reparare nu analizați istorice de navigare din surse în care nu aveți încredere.
- După ce o versiune mai veche a fost pornită pe același cont, rândurile a două cazuri pot rămâne amestecate, iar un PDF de sesiune, STIX sau MISP poate numi cazul vechi.
- Un istoric de navigare cu o adresă foarte lungă, vizitată des, poate opri analiza din lipsă de memorie.
- Unele parole din comenzi rămân lizibile în citate, descrieri și ecrane; uneori masca ascunde o a doua comandă din același rând.
- Evenimente de pe două calculatoare diferite pot fi numărate ca două surse independente. Verificați stația fiecărei probe înainte de a scrie „coroborat”.
- Cine poate scrie în folderul de date poate modifica fișierul de conturi (și își poate da rol de administrator) sau registrul de transferuri, iar aplicația nu o arată cum trebuie. Comparați registrul tipărit cu evidența proprie.
- „Acceptă starea curentă a conturilor” resigilează și un jurnal de audit rupt, fără să o spună.
- Monitorul de dispozitive poate arăta că este pornit când nu mai citește lista.
- Listele de programe din Windows 11 (PCA) apar în cronologie, dar regulile de corelare nu le folosesc; o listă ștearsă este explicată greșit ca inexistentă.
- O bază de date ostilă din probe sau un rând de comandă pregătit anume poate bloca analiza mult timp.

### Certificare și validare
- LogAnalyzer **nu este certificat și nu este acreditat** de ORNISS sau de altcineva. Sprijină controale cerute de HG 585/2002, dar nu este el însuși acreditat. Acreditarea unui sistem o decide autoritatea competentă.
- Aplicația nu vine cu o validare criminalistică pe probe reale. Testele automate folosesc date sintetice.
- Controalele de integritate sunt la nivel de aplicație. Nu sunt o certificare ISO/IEC 27037 sau Common Criteria și nu sunt, singure, dovadă juridică de inalterabilitate.
- Matricea de versiuni Windows nu a fost testată integral.

### Funcții care nu există în 1.0
- Trimitere către un SIEM și recepție syslog din interfață.
- Notificări NIS2, fișiere CASE/UCO, super-cronologie Plaso, conversie în KQL sau SPL.
- Actualizare automată și retragere de la distanță a licenței.

### Rapoarte
- Rapoartele sesiunii (PDF, CSV, STIX, MISP) sunt de lucru: amprentele sunt cele calculate la import, nereverificate. Raportul de caz din „Investigație completă (caz)” reverifică.
- Notele analistului se salvează în caz, dar nu sunt tipărite în raportul de caz.

### Semnătură și securitate
- Programul este semnat Authenticode **numai dacă** furnizorul a configurat semnarea la construire. Altfel se verifică doar integritatea.
- Un administrator local al stației controlează calculatorul. Aplicația poate evidenția modificări, nu le poate împiedica.
- O licență emisă nu poate fi retrasă de la distanță; expiră la data ei.
- Licențierea offline nu oprește un proprietar al calculatorului care modifică programul.
- Autentificarea cu card și cititor real nu este acoperită de testele automate.

### Depind de setările de audit din Windows
Fără ele, aplicația nu poate arăta faptele și raportează NEDETERMINAT sau lacună.
- Jurnalul Security și politica de audit se citesc doar cu drepturi de administrator.
- Copierea fișierelor pe suporturi: auditul „Removable Storage”; accesul la folderele clasificate: auditul fișierelor pe acele foldere.
- Linia de comandă a programelor (evenimentul 4688): setarea Windows care o adaugă.
- Tipăririle: jurnalul PrintService/Operational activat.
- Încercările de conexiune blocate (izolare): auditul „Filtering Platform Connection”.
- Jurnalele au istorie limitată. Lipsa urmelor nu dovedește că un lucru nu s-a întâmplat.

### Limite de analiză acceptate
- Pragurile euristicilor de rețea sunt fixe. Un „beacon” neregulat sau o scanare lentă pot trece neobservate.
- Validarea afirmațiilor modelului AI compară valorile citate, nu sensul lor.
- Acțiunile de răspuns (izolare, blocare) sunt testate automat cu înlocuitori, nu pe un firewall real.
- Monitorul de dispozitive vede numai cât timp aplicația rulează.
- Jurnalul de audit al unui caz este înlănțuit, dar nu sigilat cu cheie.
- Același controler de domeniu scris o dată cu numele scurt și altă dată cu numele complet (FQDN) apare ca două stații. Rândurile CSV identice din probe diferite se numără de două ori.
- Deciziile de revizuire se leagă de numărul constatării (`F-0001`, `F-0002`…). La o nouă analiză numărul se poate schimba: verificați deciziile după reanaliză.
- Dacă jurnalul unui flux de lucru și auditul cazului sunt scurtate simultan, cu aceeași lungime, aplicația nu observă. Rămâne comparația cu registrul de închidere.
- Un administrator poate pune la loc o stare mai veche, completă și sigilată, a depozitului de pachete de informații.
- Două reguli Sigma de bază fără `id` în același fișier primesc același identificator de regulă.
- La mascare, un câmp și rezumatul aceluiași rând pot ajunge mascate diferit. Verificați exportul mascat înainte de predare.

### De știut înainte de a preda un document
- Mascarea nu recunoaște orice nume scris într-un text liber.
- Parolele din comenzi sunt recunoscute în formele obișnuite, nu în orice formă.
- Motorul de citire pornește izolat (AppContainer) unde stația permite; altfel cu drepturi reduse, și poate citi fișierele pe care le poate citi contul. O parte din înregistrări sunt citite de componenta Windows, în aplicație.

### Componentă terță cu condiție de licență
Rapoartele PDF folosesc QuestPDF. Licența gratuită „Community” nu este permisă entităților publice și nici organizațiilor peste pragul de venit din termenii ei. Licența potrivită o obține furnizorul (contract, 5.2). Vedeți fișierul `THIRD_PARTY_NOTICES.md` din pachet.
