# Memo și act nou: fluxurile lungi (v3.0, 24.12.2026)

Completează `SKILL.md`; regula de bază, cele șase probe, scripturile și gradele sunt acolo și se aplică și aici. Căile
`references/`, `module_legale/`, `scripts/` pornesc din dosarul skill-ului. Copiile și memo-urile stau în dosarul de lucru al
proprietarului sau, dacă nu există, într-un dosar temporar; în chat fără disc, registrul de citări are URL și data accesării.

## 0. Ce e citare și ce e pistă
- Un articol, un termen, o sumă sau un număr de decizie apare în Analiză și în Concluzii numai cu un rând în **Registrul de
  citări** (C1, C2…) și cu text regăsit literal în copie. Un fragment dintr-un motor de căutare nu e sursă.
- Ce ai doar din memorie stă la **Piste neverificate** (P1, P2…), cu ce trebuie descărcat. O pistă nu susține nicio concluzie.
- Nu pui între ghilimele text de lege refăcut din memorie.

## 1. Cine face ce
| Etapă | Cine | Ce predă |
|---|---|---|
| Captura | scripturile sau un ajutor ieftin | `.html`, `.txt`, `.manifest.json`; fără rezumat |
| Extragerea articolelor din acte lungi | `articol.py` sau un ajutor de nivel mediu | text literal și fișierul |
| Lista normelor, forma aplicabilă, analiza, memo-ul | modelul principal, de nivel înalt | memo după `_SABLON_memo.md` |
| Verificarea independentă | alt context, care nu a scris memo-ul (`vault-reviewer`) | pentru fiecare citare: există / e exactă / susține concluzia |

Cine analizează citește fișierele, nu povestirea unui ajutor. Către ajutoare externe pleacă doar numele actelor și întrebări
de drept, niciodată fapte, nume sau documente. Fără verificator, scrii în memo „verificare independentă: neefectuată”.

## 2. Memo: pașii
0. **Datele:** data faptei, data fiecărui act primit, data analizei. Lipsește una: presupunere scrisă, plus ce se schimbă dacă
   e alta.
1. **Premisele.** Fiecare lege, decizie sau „drept” pe care îl numește omul primește un verdict: confirmat, infirmat,
   neverificat. Se scriu în tabelul de fapte și ipoteze.
2. **Procedura înaintea fondului.** Ce act se contestă, la cine, până când, cu ce taxă, ce se pierde dacă termenul trece și
   dacă mai e o cale (repunere în termen, cerere nouă). Datele cu `termen.py`.
3. **Lista normelor** de care are nevoie raționamentul, înainte de redactare; legea specială înaintea celei generale.
4. Pentru fiecare normă care susține o concluzie, **protocolul de citare** (secțiunea 3). Pentru normele de context ajung
   pașii 1 și 6.
5. **Analiza.** Separi TEXT (ce scrie), INTERPRETARE (ce deduci) și APLICARE (la fapte): pui fiecare condiție a normei lângă
   faptul care o îndeplinește. O condiție fără fapt e o informație lipsă, nu o concluzie.
6. **Argumentul contrar.** Pentru fiecare concluzie A sau B scrii cea mai bună apărare a celeilalte părți, cu temei, și de ce
   cade sau de ce scade gradul. Dacă nu găsești niciuna, spui unde ai căutat.
7. **Probele și costurile:** cine trebuie să dovedească, ce are omul deja, ce trebuie păstrat acum, taxa, cine plătește dacă
   pierde.
8. `verifica_memo.py memo.md` fără defecte, apoi verificarea independentă.

Modulele din `_INDEX.md` sunt punct de plecare: un modul PARȚIAL sau EXPIRAT ori un articol din afara ariei lui se reverifică
pe text. Lipsa unui modul nu oprește memo-ul. O lacună se clarifică, nu se prezumă.

## 3. Protocolul de citare
| Pas | Ce faci | Ce rămâne scris |
|---|---|---|
| 1 | Forma actuală și, dacă articolul s-a schimbat după faptă, forma de la data faptei (`--la-data`) | manifest: URL, ora, SHA-256, `forma_valabila_*` |
| 2 | Modificările dintre faptă și azi, cu dispozițiile tranzitorii ale legilor modificatoare (`legis.py modificari`) | diferențele pe articol |
| 3 | Decizii CCR și ÎCCJ (RIL, HP) pe articol: `articol.py --note`, apoi `legis.py decizii` | căutarea, data, rezultatul |
| 4 | Drept UE, doar unde domeniul e armonizat: actul la zi, `ue.py hotarari`; la directive, legea de transpunere | idem |
| 5 | Citatul: există, e exact, susține propoziția | verdictul |
| 6 | Rândul din Registrul de citări | abia acum norma poate fi citată |

Regulile de aplicare în timp și de intrare în vigoare, cu temeiul lor verificat, sunt în `module_legale/_SURSE_OFICIALE.md`.

## 4. Act nou: pașii
1. `captura_act.py`; exit 2 înseamnă pagină respinsă, salvată ca `.RESPINS.*`, fără să atingă copia bună.
2. Deconstrucție (obiect, sferă, instituții, obligații, interdicții, sancțiuni, corelări), fiecare element cu articolul și
   textul literal.
3. Act secundar: conformitatea cu legea (secțiunea 5).
4. Modulul după `_SABLON_modul.md`, verificat de altcineva pe copiile locale; abia apoi starea devine VERIFICAT și intră în
   `_INDEX.md`.

## 5. Act secundar: conformitatea cu legea
Temeiuri (Legea 24/2000, text verificat, vezi `_SURSE_OFICIALE.md`): art. 4 alin. (3), art. 13 lit. b), art. 16 alin. (4),
art. 78.
(1) Emitentul și temeiul de competență. (2) Delegarea din actul superior. (3) Fiecare dispoziție secundară, lângă norma primară
pe care o execută. (4) Adaugă condiții, sancțiuni sau destinatari? Schimbă soluția legii? (5) Publicare, intrare în vigoare,
modificări. (6) Neconcordanța se semnalează, iar analiza aplică norma superioară.
