# Motorul de citire a jurnalelor (LogAnalyzer.Motor)

Citește un jurnal de evenimente Windows (`.evtx`) și scrie, pentru fiecare înregistrare, exact XML-ul pe care îl dă Windows (`EvtRender`,
`EventRecord.ToXml()`). Lucrează pe toate nucleele, într-un proces separat, pe care aplicația îl pornește cu drepturi reduse și, unde Windows
permite, izolat (AppContainer fără capabilități): fără rețea și fără fișierele utilizatorului. Autotestul aplicației spune care dintre ele este pe stația aceea.
Un jurnal vine de pe o stație posibil compromisă: fiecare octet al lui este tratat ca ostil. Scris în Rust, fără cod `unsafe` și fără nicio dependență.

## Contract (fluxul 1)

- `LogAnalyzer.Motor evtx`: jurnalul este **intrarea standard**, un fișier deschis, nu o conductă. Programul nu deschide nimic după nume, nu primește căi,
  nu citește variabile de mediu, nu folosește rețeaua, nu pornește procese; scrie doar la ieșirea standard și, la eșec, un rând scurt la ieșirea de erori.
- `LogAnalyzer.Motor --version` scrie `LogAnalyzer.Motor <versiunea> flux 1`.
- Ieșirea, little-endian: `LAMOTOR1`, apoi cadre: `u32` lungimea a ceea ce urmează (1 ... 16 MiB), `u8` felul, conținutul.

| Fel | Conținut |
|---|---|
| 1, înregistrare | `u64` EventRecordID, `u64` FILETIME din antetul înregistrării, `u32` numărul bucății în fișier, `u32` poziția în bucată, XML-ul în UTF-8 |
| 2, problemă | `u32` bucata, `u32` poziția (0 = toată bucata), `u64` prima și `u64` ultima înregistrare (0 = nu se știe), `u8` codul, text ASCII scurt |
| 255, sfârșit | `u64` bucăți citite, bucăți stricate, înregistrări scrise, înregistrări stricate, octeții fișierului. Fără el citirea este întreruptă |

- Coduri de problemă: 1 antetul sau suma de control a unei bucăți, 2 antetul unei înregistrări (restul bucății este pierdut), 3 XML-ul binar, 4 o limită
  atinsă, 5 fișierul se termină prea devreme.
- Coduri de ieșire: 0 tot a fost citit; 2 terminat, cu probleme; 3 nu este un jurnal EVTX; 64 pornit greșit; 70 eroare internă.
- Ordinea este cea a jurnalului: un jurnal plin continuă peste bucata lui cea mai veche, iar motorul începe cu aceea.
- **EventRecordID este numărul din XML**, cel pe care îl dă și `EventRecord.RecordId`. Un jurnal exportat sau unul de evenimente redirecționate are în antetele
  înregistrărilor altă numerotare, proprie fișierului; numai cadrele de problemă o folosesc pe aceea, pentru că XML-ul lor nu există.
- O bucată este citită numai dacă sumele ei de control sunt bune (aceleași reguli ca în `EvtxRepair.cs`). Una care spune că nu are sume de control (indicatorul 4) este
  citită fără ele, cum face și Windows. O bucată goală nu este o greșeală. Aplicația numără singură înregistrările fiecărei bucăți: una sărită de motor oprește citirea cu el.

## Limite

O înregistrare: 64 de niveluri de elemente, 8 MiB de XML. O bucată: 16 MiB de XML. Citirea are și un număr maxim de pași, ca un jurnal ostil să nu poată cere
ore de lucru. Peste limită: problemă cu codul 4. Procesul: sub 256 MB pentru orice fișier. Măsurat cu cele mai umflate jurnale și un cititor
care stă pe loc: 79 MB pe 4 nuclee (testul `process::its_memory_stays_bounded`), cel mult 144 MiB alocați cu 8 fire, numărul maxim (măsurat o dată, în afara
testelor).

## Compilare

    cd LogAnalyzer.Motor
    cargo build --release --locked

`rust-toolchain.toml` fixează versiunea de Rust. Comanda se dă **din acest folder**, altfel cargo nu citește `.cargo/config.toml`; variabila `RUSTFLAGS` l-ar înlocui.
Rezultatul este `target/release/loganalyzer-motor.exe` (rustc nu acceptă un punct în numele unui program); pachetul îl instalează ca `LogAnalyzer.Motor.exe`.

Pentru Windows: biblioteca C este în program, Control Flow Guard, CET, ASLR pe 64 de biți, DLL-uri numai din System32 (`/DEPENDENTLOADFLAG:0x800`), fără data
compilării în fișier (`/Brepro`). `build.rs` scrie de mână resursa cu versiunea și manifestul (`asInvoker`, căi lungi). Căile mașinii de construire nu ajung în fișier: cargo îi dă
lui rustc căi relative, `strip` scoate restul, iar `check/Test-Engine.ps1` caută în fișierul gata făcut (`--remap-path-prefix` ar cere o cale scrisă fix în configurație).

## Verificare

- `cargo test --release`: jurnale scrise de teste (`tests/log`), fiecare tip de valoare, ordinea, fișiere stricate și tăiate, programul însuși, 240.000 de bucăți
  modificate cu sămânță fixă (circa 10 secunde).
- `check/Compare-WithWindows.ps1`, pe un Windows adevărat, ca administrator: fiecare canal al stației, exportat și citit de două ori, și un jurnal al
  scriptului pe care Windows l-a scris peste începutul lui (ordinea unui jurnal rotit). Limita de diferențe este zero. Ce nu a putut verifica spune, cu codul
  de ieșire 2. Scrie și MB pe secundă pentru cel mai mare jurnal, la motor și la cititorul Windows.
- `check/Test-Compare.ps1`: comparația însăși; un caracter, o înregistrare lipsă, două schimbate între ele, puse anume, trebuie găsite. Rulează oriunde.
- `check/Test-Engine.ps1`: versiunea, manifestul și protecțiile fișierului construit.
- Toate rulează în `.github/workflows/loganalyzer-motor.yml`.

### Modelul de amenințări și testele lui

| Ce poate face un jurnal ostil | Test |
|---|---|
| mărimi, numere și poziții care mint, dincolo de bucată sau peste limita unui număr | `hostile::sizes_counts_and_offsets_that_lie`, `container::record_header_limits` |
| tabele și lanțuri de nume sau șabloane care se întorc la ele însele | `hostile::sizes_and_tables_that_are_not_needed_cannot_mislead` |
| un șablon care se conține pe sine | `hostile::a_template_that_contains_itself` |
| mii de elemente unul în altul | `hostile::nesting_as_deep_as_a_chunk_allows` |
| 65.535 de valori, liste cu elemente de zero octeți | `hostile::as_many_values_and_items_as_a_record_can_name`, `hostile::sizes_counts_and_offsets_that_lie` |
| o înregistrare mică din care ies gigaocteți sau ore de lucru | `hostile::a_small_record_that_would_grow_to_gigabytes`, `hostile::names_that_grow_when_they_are_only_named` |
| sfârșitul zonei de înregistrări minte | `hostile::a_free_space_pointer_that_lies` |
| UTF-16 greșit, NUL, caractere de control | `hostile::text_that_is_no_text`, `text::*` |
| un nume sau un text care ar ieși din marcaj | `hostile::names_that_would_break_out_of_the_markup`, `events::markup_in_texts_and_values_is_escaped` |
| fișierul se scurtează, se schimbă sau nu mai poate fi citit | `hostile::a_file_that_shrinks_changes_or_cannot_be_read_while_it_is_read`, `logs::a_file_that_ends_early` |
| peste 4 GiB | `hostile::a_log_of_more_than_four_gib` |
| cel care citește ieșirea se oprește sau pleacă | `hostile::a_reader_that_stands_still_makes_the_engine_wait`, `hostile::a_reader_that_goes_away`, `process::a_reader_that_goes_away_ends_it` |
| memorie fără limită | `process::its_memory_stays_bounded` (Linux) |
| orice altceva: octeți schimbați la întâmplare, cu sume de control refăcute sau nu | `mutations::*` |

## Ce s-a comparat cu un Windows adevărat și ce nu

Prima comparație (Windows Server 2025, 26100, mașina fluxului de verificare, 22 decembrie 2026): 126 de canale, 122,4 MB, 73.982 de înregistrări. 73.970 au fost
identice la caracter, 9 aveau același XML scris altfel (`>` într-un atribut) și 3 altă valoare (numere cu virgulă aflate exact la jumătate, `4335642` la Windows
și `4335643` la motor). Amândouă sunt reparate, cu valorile acelea în teste; comparația de după reparație este cea din fluxul de verificare (`comparatie-windows.txt`).
Jurnalele „rotite” făcute atunci de script nu au dovedit nimic: Windows nu citea nimic din ele. Pentru ordine vorbesc copiile fișierelor pe care Windows le ține
deschise: 125 din 126 au fost la fel, cu aceeași ordine, printre ele PowerShell/Operational, care are 15 MB, cât limita lui implicită (prima înregistrare rămasă are numărul
10892); a 126-a avea doar cele 3 valori de mai sus. Acum scriptul își face un jurnal pe care îl rotește chiar Windows, iar acela hotărăște rezultatul.

Înainte de ea, identice la caracter cu `EvtRender` de pe Windows Server 2025 (26100): 783 de înregistrări publicate de proiectul `evtx` (27 de jurnale și un jurnal cu fiecare tip
de valoare: numere, virgulă mobilă, date imposibile, texte cu caractere interzise, liste), nepreluate în acest depozit. Windows nu poate reda listele de SID; motorul le redă.

Așa scrie Windows Server 2025, deci și motorul:

- textele ANSI: fiecare octet devine caracterul cu același număr (ISO 8859-1), oricare ar fi pagina de cod a stației; un text se oprește la primul NUL, iar un caracter pe
  care XML îl interzice devine `_`;
- `>` devine `&gt;` în textul unui element și rămâne `>` în textul fix al unui atribut;
- un număr cu virgulă se rotunjește la 7 cifre (15 pentru cele pe 64 de biți, 32 într-o listă) după valoarea lui exactă, iar jumătatea merge la cifra pară. La Windows
  jumătatea s-a văzut numai la 7 cifre; că este la fel la 15 și la 32 este o presupunere.

Presupuneri, până le confirmă comparația pe Windows:

- într-o valoare pusă într-un atribut, `>` rămâne și el neschimbat, iar apostroful se scrie `&apos;` (cititorul XML dă aceeași valoare și dacă Windows le scrie altfel); scriptul
  arată acum cum le scrie Windows, în rândul „semne într-un atribut”;
- o valoare lipsă care nu este opțională lasă atributul gol, nu îl scoate;
- referințele la caractere (`&#65;`), instrucțiunile `<?...?>` și o secțiune CDATA care conține `]]>` se scriu cum cere XML; nu am avut un exemplu de la Windows;
- literele unui GUID sunt mici, ca pe Windows 11 și Server 2025; versiunile mai vechi le scriu mari;
- și un jurnal mărit după ce s-a rotit are pe disc bucățile într-o rotație. Dacă Windows le-ar pune altfel, înregistrările ar fi toate, dar în altă ordine; scriptul arată acum
  aceasta, în rândul „limita mărită după rotire”.

Nu se ghicește: un tip de valoare necunoscut, `EvtHandle`, `EvtXml`, o listă într-un atribut sau lângă alt conținut, o listă de valori binare și un nume pe care XML 1.0 nu îl permite
sunt probleme cu codul 3, iar înregistrările din jur sunt citite.
