# Contract de licență pentru utilizatorul final — LogAnalyzer 1.1.0

**Părțile** sunt Furnizorul și Beneficiarul numiți în Anexa de comandă.

**Anexa de comandă** este documentul semnat de ambele părți la cumpărare și face parte din contract. Ea cuprinde datele părților, stațiile și modulele, prețul, data de sfârșit a suportului, persoanele de contact și condițiile convenite separat. Dacă anexa și acest text spun lucruri diferite, se aplică anexa.

**Licență de probă, fără Anexă de comandă:** Furnizorul este cel care a emis licența, iar Beneficiarul este titularul înscris în ea. Clauza 11 (suport) nu se aplică.

## 1. Definiții
„Software” este aplicația LogAnalyzer și documentația din pachet. „Stație” este un calculator identificat prin Hardware ID. „Modul” este Insula, Arhipelag sau Continent. „Licență tehnică” este textul semnat care activează Software-ul.

## 2. Acordarea licenței

2.1. Furnizorul acordă Beneficiarului o licență neexclusivă și netransferabilă de folosire a Software-ului, pentru stațiile și modulele din Anexa de comandă.

2.2. Fiecare Licență tehnică este legată de o Stație și de un Modul, are o dată de expirare și o listă de capabilități.

2.3. Dacă se schimbă procesorul, placa de bază sau alt element din care se calculează Hardware ID-ul Stației, Furnizorul emite o licență nouă pentru durata rămasă, după ce primește o cerere nouă de pe Stație, în condițiile din Anexa de comandă.

## 3. Restricții
Beneficiarul nu are dreptul:

a) să copieze, vândă, închirieze sau sublicențieze Software-ul în afara celor permise aici;
b) să ocolească, modifice sau falsifice mecanismul de licențiere;
c) să modifice, decompileze sau dezasambleze Software-ul, în afara cazurilor permise de lege;
d) să elimine mențiunile de drepturi de autor;
e) să folosească Software-ul pentru a accesa sisteme sau date fără drept.

## 4. Durată și expirare

4.1. Licența durează până la data înscrisă în Licența tehnică, inclusiv (ora UTC).

4.2. După expirare, Software-ul pornește în mod doar citire, dacă licența este în rest validă: datele existente se pot citi; nu se colectează și nu se scriu date noi. Excepții: se poate ridica o izolare pusă de Software, se pot dezactiva conturi și carduri și se poate importa o listă de revocare. De asemenea, monitorul de dispozitive rămâne pornit: continuă să scrie în jurnalul stației și în jurnalul de audit sigilat ce dispozitive se conectează și se deconectează, cu contul Windows de la consolă, și starea propriei funcționări, pentru că protejează stația.

4.3. Reînnoirea se face prin emiterea unei licențe noi.

## 5. Componente ale terților

5.1. Software-ul include componente ale terților, fiecare cu licența ei, enumerate în `THIRD_PARTY_NOTICES.md`; textele licențelor sunt în folderul `third-party-licenses`. Acele licențe prevalează pentru componentele respective.

5.2. Componenta de rapoarte PDF (QuestPDF) are condiții proprii de licențiere. Obținerea licenței potrivite pentru ea revine Furnizorului.

## 6. Datele și confidențialitatea

6.1. Datele prelucrate rămân pe Stație sau pe suporturile alese de Beneficiar. Software-ul nu conține telemetrie și nu trimite date Furnizorului.

6.2. Cererea de licență conține numai produsul, modulul, Hardware ID-ul și data cererii. Beneficiarul o transmite singur.

6.3. Pe fiecare modul:

| Modul | Comunicații în rețea |
|---|---|
| Insula | Programul nu conține cod de rețea. |
| Arhipelag | Numai în rețeaua internă, pentru funcțiile de domeniu și de colectare folosite de Beneficiar (de exemplu interogări de director, verificarea controlerului de domeniu, citirea jurnalelor). Nu conține componenta de inteligență artificială. |
| Continent | Aceleași funcții ca la Arhipelag și, opțional, un model de inteligență artificială rulat local, pe aceeași Stație. |

6.4. Scripturile pe care Software-ul le generează pentru e-mail sunt rulate de administratorul Beneficiarului și se conectează la serviciile lui de e-mail.

6.5. Beneficiarul hotărăște ce date se prelucrează și de ce și răspunde de temeiul legal al prelucrării datelor personale și clasificate și de protecția lor. Furnizorul nu are acces la aceste date. Dacă pentru asistență ar trebui să primească date personale, părțile încheie întâi, în scris, un acord de prelucrare (art. 28 din Regulamentul (UE) 2016/679).

6.6. Software-ul citește urme ale activității persoanelor care au folosit Stația. Înainte de a-l folosi pe stațiile angajaților, Beneficiarul îndeplinește condițiile din art. 5 al Legii nr. 190/2018. Ghidul de utilizare arată ce citește Software-ul și unde rămân datele.

## 7. Natura rezultatelor

7.1. Software-ul este un instrument de sprijin. Constatările, corelările și textele generate sunt indicii și trebuie confirmate de o persoană competentă înainte de orice decizie.

7.2. Lipsa unei constatări nu dovedește că un fapt nu a avut loc.

7.3. Software-ul nu este certificat și nu este acreditat de ORNISS sau de alt organism. Nu înlocuiește acreditarea unui sistem informatic și de comunicații.

## 8. Garanție
Software-ul este furnizat „așa cum este”. În limitele permise de lege, Furnizorul nu garantează că este lipsit de erori, că detectează toate incidentele sau că se potrivește unui scop anume. O garanție comercială suplimentară există numai dacă este scrisă în Anexa de comandă. Această clauză nu micșorează obligațiile din clauza 11.

## 9. Limitarea răspunderii

9.1. În limitele permise de lege, Furnizorul nu răspunde pentru pierderi indirecte, pierderi de date sau de profit.

9.2. Răspunderea totală a Furnizorului nu depășește suma scrisă în Anexa de comandă; dacă anexa nu scrie o sumă, nu depășește prețul plătit pentru licențele din ea.

9.3. Limitările nu se aplică în cazurile în care legea nu permite limitarea, inclusiv prejudiciile cauzate cu intenție sau din culpă gravă.

## 10. Încetare
Licența încetează la expirare sau dacă Beneficiarul încalcă acest contract și nu remediază în 30 de zile de la notificare. La încetare, Beneficiarul nu mai folosește Software-ul. Datele și cazurile sale rămân ale sale.

## 11. Suport și actualizări

11.1. **Ce primiți.** În perioada de suport, fără plată separată, Furnizorul:

a) corectează vulnerabilitățile Software-ului și greșelile din cauza cărora un rezultat este fals sau se pierd date, și livrează corecția ca pachet nou;
b) anunță persoana de contact din Anexa de comandă despre o vulnerabilitate care privește versiunea livrată și despre ce se poate face până la corecție;
c) răspunde la întrebările despre instalare și folosire, la contactul din Anexa de comandă.

11.2. **Până când.** Perioada de suport a versiunii 1.1.0 începe la livrare și se încheie la data (luna și anul) din Anexa de comandă. Ea nu se încheie înainte de expirarea licențelor cumpărate prin acea anexă.

11.3. **Cum vine o corecție.** Software-ul nu se actualizează singur și nu anunță singur o versiune nouă. Corecția este un pachet complet, cu amprentă SHA-256, pe care îl instalează Beneficiarul; pe o Stație fără rețea se aduce pe un suport înregistrat. Suportul se acordă pentru cea mai nouă versiune corectată care a fost livrată Beneficiarului.

11.4. **Ce se întâmplă după.** După data de sfârșit, Furnizorul nu mai datorează corecții și răspunsuri. Software-ul nu se oprește și nu șterge date din această cauză: merge cât este valabilă licența, apoi în mod doar citire (4.2). O vulnerabilitate descoperită după această dată poate rămâne necorectată; Beneficiarul hotărăște dacă îl mai folosește.

11.5. **Ce nu este cuprins**, dacă anexa nu prevede altfel: un termen garantat de răspuns, deplasări, instruire, recuperarea datelor, modificări la cerere și versiunile cu funcții noi.

## 12. Lege aplicabilă și litigii
Contractul este guvernat de legea română. Litigiile se rezolvă pe cale amiabilă și, în lipsă, de instanțele competente potrivit legii.

## 13. Dispoziții finale
Dacă o clauză este nulă, restul rămân valabile. Modificările se fac în scris. Semnăturile părților sunt pe Anexa de comandă.
