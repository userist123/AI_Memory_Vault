# De hotărât și de completat înainte de vânzare — pentru furnizor

Intern. Nu se livrează clienților. Nu este consultanță juridică: ce trebuie să confirme un jurist este marcat **„de confirmat de jurist”**.

Contractul (`LICENTA_UTILIZATOR_FINAL.md`) intră în pachet ca `LICENTA.html` și este **același pentru toți clienții**. De aceea nu are câmpuri goale. Tot ce ține de un client anume stă în **Anexa de comandă** (secțiunea 2), pe care o completați și o semnați cu fiecare client.

## 1. De hotărât o singură dată, înainte de prima vânzare

| Ce hotărâți | Ce scrie acum în contract | De ce contează |
|---|---|---|
| **Data de sfârșit a suportului pentru 1.0.0** (lună și an) | 11.2: data din anexă, nu înainte de expirarea licențelor cumpărate | Regulamentul (UE) 2024/2847 cere, pentru exemplarele puse pe piață din 11.12.2027, o perioadă de regulă de cel puțin 5 ani, cu data arătată la cumpărare. Propunere: aceeași dată pentru toți clienții, **decembrie 2031**. Promiteți numai ce puteți ține. |
| Ce cuprinde suportul | 11.1: corecții, anunțuri de securitate și răspunsuri la întrebări, fără plată separată | Vă obligă și în anul în care nu mai vindeți. Dacă nu vreți să promiteți c), ștergeți-l înainte de construirea pachetului. |
| Ce nu cuprinde | 11.5: termen de răspuns, deplasări, instruire, recuperare de date, modificări, versiuni cu funcții noi | Se pot adăuga, contra cost, în anexă. |
| Limita răspunderii | 9.2: suma din anexă sau, fără ea, prețul licențelor | |
| Termenul de remediere | 10: 30 de zile | |
| Reemiterea licenței la schimbarea componentelor | 2.3: condițiile din anexă | Se întâmplă la fiecare placă de bază înlocuită. |
| Cine obține licența QuestPDF | 5.2: Furnizorul | Verificați înainte de prima vânzare dacă aveți dreptul la licența „Community” (venit anual sub 1.000.000 USD); altfel cumpărați licența plătită. O instituție publică nu poate folosi licența „Community”: întrebați în scris autorul QuestPDF dacă licența dumneavoastră acoperă un program instalat la o instituție publică. Vedeți `THIRD_PARTY_NOTICES.md`. |
| Contactul de suport | „contactul din Anexa de comandă” | Același cu variabila `LOGANALYZER_SUPPORT_CONTACT`, care apare în „Despre și licență”. Fără ea, programul nu arată niciun contact. |

După o schimbare în contract, reconstruiți pachetele.

## 2. Anexa de comandă (model)

> **ANEXA DE COMANDĂ nr.** [ … ] din [data], la contractul de licență LogAnalyzer 1.0.0
>
> **Furnizor:** [denumire], CUI [ … ], sediul [ … ], reprezentat de [ … ].
> **Beneficiar:** [denumire], CUI [ … ], sediul [ … ], reprezentat de [ … ].

| Punct | De completat |
|---|---|
| Licențe | câte una pe rând: Hardware ID, modulul (Insula / Arhipelag / Continent), drepturile (capabilitățile din contract, 2.2), data expirării |
| Prețul și plata | [suma, moneda, TVA, termenul de plată] |
| Data de sfârșit a suportului pentru 1.0.0 | [luna și anul; nu înainte de ultima expirare de mai sus] |
| Contactul Furnizorului pentru suport | [adresă de e-mail, telefon, program] |
| Persoana Beneficiarului pentru anunțuri de securitate | [funcția, telefon, adresă de corespondență]; o a doua cale de contact: [ … ] |
| Cum ajung corecțiile la stațiile fără rețea | [mediu înregistrat, cine îl aduce, pe ce cale se dă amprenta SHA-256] |
| Licență nouă la schimbarea componentelor | [gratuită / prețul; de câte ori pe an] |
| Limita răspunderii (9.2) | [suma] sau „prețul licențelor” |
| Garanție comercială (8) | [text] sau „nu se oferă” |
| Suport suplimentar (11.5) | [termen de răspuns, deplasări, instruire, versiuni noi] sau „nu se oferă” |
| Date personale (6.5) | „Furnizorul nu primește date personale” sau acordul de prelucrare nr. [ … ] |

> [LOCALITATE, DATA]
> Furnizor: [nume, semnătură]. Beneficiar: [nume, semnătură].

Anexa completată conține date ale clientului: nu o puneți în depozitul de cod. Pentru o licență de probă nu este nevoie de anexă (contractul spune ce se aplică).

## 3. De confirmat de jurist

- [ ] Contractul întreg, în forma care intră în pachet. Până atunci **nu îl livrați**: în pachet nu scrie nicăieri că este un proiect.
- [ ] Clauza 4.2: după expirarea licenței, monitorul de dispozitive continuă să scrie în jurnalul stației și în jurnalul de audit sigilat (dispozitive conectate și deconectate, contul Windows de la consolă), ca excepție de la „nu se colectează și nu se scriu date noi”. Motivul: protejează stația. De confirmat și temeiul prelucrării acestor date după expirare.
- [ ] Trimiterea la Anexa de comandă în locul datelor părților și regula pentru licența de probă, fără anexă.
- [ ] Clauza 9: limitarea răspunderii, inclusiv față de noua răspundere pentru produse (Directiva (UE) 2024/2853, pentru ce se pune pe piață după 09.12.2026).
- [ ] Clauza 11: perioada de suport, ce se întâmplă după ea și legătura cu Regulamentul (UE) 2024/2847; excepția pentru produse făcute pentru informații clasificate.
- [ ] Clauzele 6.5 și 6.6: datele personale și art. 5 al Legii nr. 190/2018.
- [ ] Pagina „Înainte de a controla o stație folosită de un angajat” din ghidul de utilizare: rezumatul art. 5 al Legii nr. 190/2018 și al art. 291 din HG nr. 585/2002; dacă un control făcut o singură dată este „monitorizare”; ce temei are o autoritate publică, care nu se poate sprijini pe interesul legitim când își exercită atribuțiile (GDPR, art. 6 alin. (1)); când este obligatorie evaluarea impactului.
- [ ] Clauza 3 c) (dezasamblarea): cum rămâne permisă căutarea de bună-credință a vulnerabilităților.
- [ ] Clauza 12, când Beneficiarul este o autoritate contractantă și contractul vine dintr-o achiziție publică.
- [ ] Continent, cu un model de inteligență artificială ales de client: dacă vânzătorul are obligații după art. 50 din Regulamentul (UE) 2024/1689.
- [ ] Punctele din [procedura pentru vulnerabilități](PROCEDURA_VULNERABILITATI.md).
