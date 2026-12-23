# LogAnalyzer 1.0.0 — declarație de accesibilitate

Pagina este pentru cei care lucrează cu tastatura, cu un cititor de ecran sau cu text mărit. Spune ce s-a verificat, ce nu s-a verificat și ce nu merge.

**Nu este o declarație de conformitate.** Programul nu a fost evaluat după standardul EN 301 549 și nu a fost încercat de persoane cu dizabilități.

## Ce s-a verificat

| Ce | Cum |
|---|---|
| Câmpurile, listele și casetele de bifat din toate ferestrele au un nume pe care îl poate spune un cititor de ecran | test automat |
| Un text care se schimbă nu este înlocuit pentru cititorul de ecran de un nume fix | test automat |
| La autentificare, tasta Tab ajunge la câmpuri în ordinea citirii, înaintea butonului de ieșire | test automat |
| Elementul la care ați ajuns cu tastatura se vede pe ecran | test automat, pe stilurile programului |
| Paginile principale încap la mărirea de 150 % într-o fereastră lată de 1366 de pixeli, fără derulare laterală și fără etichete tăiate | test automat |
| Textul paginilor se poate citi prin UI Automation, calea folosită în Windows de cititoarele de ecran | rulare automată pe Windows Server 2025, modulul Insula, la 22.12.2026 |
| Textul obișnuit și cuvintele care arată gravitatea au față de fundal un contrast de cel puțin 4,5 la 1, cu excepțiile de la „Ce nu merge” | calcul din culorile temei |

Rezultatul unei verificări și gravitatea unei constatări sunt scrise în cuvinte, nu arătate numai prin culoare.

## Ce puteți regla

- **Mărimea textului:** „Setări” → „Afișare” → „Mărimea textului”, 100, 115 sau 130 %. Mărește paginile, nu și meniul.
- **Tastatura:** scurtăturile sunt în „Setări” → „Scurtături de la tastatură” și în [ghidul de utilizare](GHID_DE_UTILIZARE.md). Meniul tabelelor se deschide cu tasta Meniu sau cu Shift + F10.
- **Limbajul:** la nivelul „Simplu” textele sunt pe înțelesul tuturor; „Ce înseamnă?” (F1) explică termenii.

## Ce nu s-a verificat

- Lucrul de la un capăt la altul cu un cititor de ecran (de exemplu Narator sau NVDA).
- Lucrul în toate paginile numai cu tastatura.
- Mai multe ecrane cu scări diferite: pe al doilea ecran, imaginea poate fi neclară.

## Ce nu merge

- Programul are o singură temă de culori. Nu urmează tema de contrast ridicat și nici culorile alese în Windows.
- Marginile câmpurilor și ale tabelelor au un contrast mic față de fundal (sub 3 la 1). La fel textul butoanelor inactive și eticheta gravității din fereastra unei alerte; acolo gravitatea este scrisă și în cuvinte, dar se citește greu.
- Unele tabele nu au un nume: cititorul de ecran poate spune numai că este un tabel, nu și care. Printre ele: cele din „Jurnale Windows (EVTX)”, „Registru utilizatori”, „Analiza registrului Windows” și „Politici”.
- Rapoartele PDF nu au marcaje de accesibilitate: un cititor de ecran poate citi greșit ordinea tabelelor.

## Dacă ceva vă împiedică să lucrați

Scrieți furnizorului, la „Contact de suport” din „Despre și licență” sau, dacă rândul lipsește, la contactul din Anexa de comandă: ce pagină, ce ați vrut să faceți și ce program ajutător folosiți. Nu trimiteți date din cazuri.
