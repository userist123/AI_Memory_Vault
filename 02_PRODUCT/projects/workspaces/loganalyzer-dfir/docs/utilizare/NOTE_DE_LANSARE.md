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
| Politici și profil de proceduri | da | da | da |
| Active Directory, investigație în domeniu și e-mail | nu | da | da |
| Monitorizare în timp real, recepție syslog | nu | da | da |
| Izolarea proceselor suspecte, acțiuni de răspuns | nu | da | da |
| Informații despre amenințări | nu | da | da |
| Explicații cu model de inteligență artificială local (opțional, modelul nu este inclus) | nu | nu | da |
| Cod de rețea în program | nu | da, rețea internă | da |

Funcțiile de rețea merg doar când modul stației le permite. Într-un mod izolat sunt blocate. În Arhipelag modul de rețea este implicit. În Continent stația rămâne în mod izolat până primește o politică semnată (`LogAnalyzer.policy`), iar pachetul trebuie construit cu cheia publică a politicii.
Unele pagini cer o capabilitate în licență (vezi fișa de produs).

## 2. Ce este validat și cum

- **Teste automate** la fiecare modificare și la fiecare versiune, pe Windows, în CI (patru suite: nucleul DFIR, aplicația, interfața, separarea pe ediții).
- **Separarea edițiilor:** un test verifică fișierele construite. Insula nu conține cod de rețea; Arhipelag nu conține cod exclusiv de internet.
- **Autotestul programului publicat:** rulează `--self-test` fără .NET instalat și cu traficul de ieșire blocat.
- **Lanțul de aprovizionare:** versiuni de pachete blocate, verificare de vulnerabilități cunoscute, SBOM CycloneDX și `SHA256SUMS`.
- **Laborator:** modulele au fost verificate pe mașini virtuale izolate (vezi `docs/dfir/MASTER_PLAN_STATUS.md`). Unele verificări au folosit date sintetice.
- **Audit de securitate intern** (2026-10-12) cu revizuiri independente; constatările corectate au teste. Nu este un audit al unui organism extern.

## 3. Limite cunoscute

### Certificare și validare
- LogAnalyzer **nu este certificat și nu este acreditat** de ORNISS sau de altcineva. Sprijină controale cerute de HG 585/2002, dar nu este el însuși acreditat. Acreditarea unui sistem o decide autoritatea competentă.
- Validarea criminalistică pe un corpus real este o rulare separată, a proprietarului produsului. Testele din CI folosesc date sintetice.
- Controalele de integritate sunt la nivel de aplicație. Nu sunt o certificare ISO/IEC 27037 sau Common Criteria și nu sunt, singure, dovadă juridică de inalterabilitate.
- Matricea de versiuni Windows nu a fost testată integral.

### Semnătură și securitate
- Programul este semnat Authenticode **numai dacă** furnizorul a configurat semnarea la construire. Altfel se verifică doar integritatea.
- Un administrator local al stației controlează calculatorul. Aplicația poate evidenția modificări, nu le poate împiedica.
- O licență emisă nu poate fi retrasă de la distanță; expiră la data ei.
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
- Acțiunile de răspuns (izolare, blocare) sunt testate cu înlocuitori în CI, nu pe un firewall real.
- Monitorul de dispozitive vede numai cât timp aplicația rulează.
- Jurnalul de audit al unui caz este înlănțuit, dar nu sigilat cu cheie.
- Controler de domeniu scris cu nume scurt și cu FQDN apare ca două stații.
- Alte reziduuri pentru pachetele de informații, reanaliză, reguli Sigma și redactare sunt descrise în `docs/dfir/MASTER_PLAN_STATUS.md`. Ele așteaptă confirmarea proprietarului.

### Componentă terță cu condiție de licență
Rapoartele PDF folosesc QuestPDF. Licența gratuită „Community” nu este permisă entităților publice și nici organizațiilor peste pragul de venit din termenii ei. Vedeți `THIRD_PARTY_NOTICES.md`.
