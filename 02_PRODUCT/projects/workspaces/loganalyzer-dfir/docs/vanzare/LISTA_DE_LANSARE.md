# Lista de lansare 1.0.0 — pentru proprietar

Intern. Nu se livrează clienților. Bifați în ordine; la o versiune nouă înlocuiți `1.0.0` cu numărul ei.

Explicațiile și comenzile sunt în alte pagini; cifra de după nume este secțiunea: **Ghid** = [ghidul furnizorului](GHID_FURNIZOR_EMITERE_LICENTE_SI_LIVRARE.md), **Hotărâri** = [ce hotărâți și ce completați](DE_COMPLETAT_DE_FURNIZOR.md), **Poartă** = [regulile porții de lansare](../dfir/RELEASE_GATE.md), în engleză.

## 1. Hotărârile

- [ ] Juristul a răspuns, iar data de sfârșit a suportului și licența QuestPDF sunt hotărâte (Hotărâri, 1 și 3).
- [ ] Lista „Înainte de prima vânzare” din [procedura pentru vulnerabilități](PROCEDURA_VULNERABILITATI.md) este bifată.
- [ ] Ați citit constatările deschise din `release-gate/findings-register.json`. Poarta oprește lansarea numai pentru una `critical`; pentru cele `high` hotărâți dumneavoastră. Alertele CodeQL din GitHub (Security → Code scanning) poarta nu le citește: uitați-vă și acolo.
- [ ] Folderul vechi `_recovered/` din depozitul public: hotărât dacă se șterge. Nu intră în pachete, dar zece fișiere din `legacy_root_ui_2026-11-04/Categories/` au încă textele copiate din „Ultimate Windows Security”, scoase din program; rămân și în istoria Git.

## 2. Depozitul GitHub

Variabilele se pun la Settings → Secrets and variables → Actions; secretele de semnare, numai în mediul `loganalyzer-release` (Ghid, 3).

- [ ] Cheia publică de licență din depozit este perechea cheii private pe care o aveți (Ghid, 2).
- [ ] Variabila `LOGANALYZER_SUPPORT_CONTACT` are contactul de suport (Ghid, 2).
- [ ] Numai pentru politica de stație (rețea în Continent): variabila `LOGANALYZER_EDITION_POLICY_PUBLIC_KEY` (Ghid, 8).
- [ ] Numai dacă semnați: mediul protejat `loganalyzer-release` există, cere aprobarea dumneavoastră, primește numai etichete `loganalyzer-v*` și are secretele `LOGANALYZER_SIGN_PFX_BASE64` și `LOGANALYZER_SIGN_PFX_PASSWORD`; variabila `LOGANALYZER_TIMESTAMP_URL` este pusă (Ghid, 3).
- [ ] La secretele depozitului nu a rămas nicio copie a certificatului sau a parolei lui.

## 3. Eticheta și poarta de lansare

- [ ] La 1.0.0: cererile de unire (PR) #370 și apoi #446 sunt unite în `main`, în ordinea aceasta. Dacă ramura lui #370 nu se șterge la unire, schimbați întâi baza lui #446 în `main`; altfel ajunge în ramura veche.
- [ ] Pe `main`, ultimele rulări „LogAnalyzer DFIR Build & Package” și „LogAnalyzer customer run” sunt verzi; la fel ultima rulare „LogAnalyzer engine”, care pornește numai când se schimbă motorul.
- [ ] Versiunea scrisă în program este cea pe care o puneți în etichetă (Ghid, 4). Altfel poarta oprește lansarea.
- [ ] Derogarea `release-gate/waivers/1.0.0.json` este semnată de dumneavoastră și pusă în depozit (Ghid, 4; regulile: Poartă, 3). Fără ea, eticheta nu produce niciun pachet. Motivul scris în ea este public.
- [ ] Eticheta `loganalyzer-v1.0.0` este pusă după derogare și trimisă (Ghid, 4).
- [ ] Dacă ați cerut aprobarea la mediul `loganalyzer-release`: ați aprobat cele trei pachete în pagina rulării („Review deployments”).
- [ ] Rularea etichetei este verde, iar pasul „Release gate (enforce)” scrie `RELEASE READY`.
- [ ] La pachete nu apar avertismentele „pachetul nu are contactul de suport” și, dacă semnați, „pachetul este NESEMNAT”.

## 4. Ce descărcați: pagina rulării, la „Artifacts”

GitHub le șterge după **30 de zile** și pune fiecare artefact într-o arhivă a lui: ce predați este arhiva dinăuntru.

- [ ] `LogAnalyzer-Standalone-win-x64` (Insula), `LogAnalyzer-Retea-win-x64` (Arhipelag), `LogAnalyzer-Internet-win-x64` (Continent): arhiva modulului și `.sha256`.
- [ ] `LogAnalyzer-demonstratie-date-sintetice-1.0.0`: [demonstrația](GHID_DEMONSTRATIE.md), **numai pentru vânzător**.
- [ ] `loganalyzer-release-gate`: raportul porții, pentru dosarul dumneavoastră.
- [ ] O copie a tuturor, pe un suport ținut deconectat.

## 5. Verificarea

- [ ] Amprenta SHA-256 a arhivei este cea din `.sha256`; dacă semnați, și semnătura este bună (comenzile: [ghidul de instalare](../utilizare/GHID_DE_INSTALARE_SI_ACTIVARE.md), 3).
- [ ] „Listă de verificare înainte de trimitere” (Ghid, 5) este bifată, cu instalarea pe o mașină curată. Punctul despre Anexa de comandă se bifează la 6: Hardware ID-ul din ea se află abia după ce clientul instalează.

## 6. Primul client: ce predați și licența

- [ ] Ați predat arhiva modulului cerut și `.sha256`. **Pe altă cale** (hârtie, proces-verbal, telefon): amprenta SHA-256 a arhivei și, dacă semnați, amprenta certificatului.
- [ ] Clientul a instalat și v-a adus cererea de licență. Anexa de comandă este completată și semnată de amândoi (Hotărâri, 2).
- [ ] Licența este emisă din cerere (Ghid, 6), iar clientul a primit `license.lic`.
- [ ] Numai la Continent, dacă folosește rețeaua: clientul a primit și politica de stație, `LogAnalyzer.policy` (Ghid, 8).
- [ ] Clientul a importat licența, programul pornește și administratorul principal este creat ([ghidul de instalare](../utilizare/GHID_DE_INSTALARE_SI_ACTIVARE.md), 5 și 6).
- [ ] Registrul de licențe emise are o copie (Ghid, 6).
- [ ] Nimic altceva nu a plecat: demonstrația, paginile interne, cheile și uneltele de licență rămân la dumneavoastră (Ghid, 10).
