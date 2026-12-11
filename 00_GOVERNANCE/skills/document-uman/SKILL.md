---
name: document-uman
description: Write and build Word (.docx), Excel (.xlsx) and PDF documents start to finish so they read and look like the work of a competent human professional, not AI - styles-based layout, Romanian typography, clean metadata, prose without AI tells, and a mandatory checker run before delivery. Use automatically whenever the owner asks for any document - cerere, adresă, raport, memoriu, scrisoare, contract, ofertă, proces-verbal, lucrare, tabel, foaie de calcul, PDF. Triggers - "fă-mi un document", "redactează", "scrie o cerere", "fă un raport", "tabel Excel", "fă un PDF", "document Word", "să nu pară făcut de AI", "să pară scris de om", "natural", "profesionist".
---

# Document uman (human-made documents)

Distilled on 2026-11-22 from ~50 expert YouTube tutorials, official writing guides, Romanian legal
texts and three rounds of blind review. Items marked [RO] are Romanian conventions from general
knowledge.

Works together with `anthropic-skills:docx`, `anthropic-skills:xlsx`, `anthropic-skills:pdf` (tooling)
and `surse-web` (facts). This skill decides HOW the result must look and read.

## 0. Workflow (always this order)

Files in this skill folder:
- `genuri.md` - genre templates (cerere, adresă, notificare/somație, plângere prealabilă, contract,
  proces-verbal, decizie, referat, raport, e-mail) + lessons from blind reviews. READ IT for the genre.
- `docx_ro.py` - builder: A4, margins, styles, ro-RO proofing, clean metadata, nbsp, signature blocks,
  tables, "Pagina X din Y", `finalizeaza_in_word()`.
- `check_doc.py` - text/layout/metadata checker. `render_doc.py` - Word->PDF + PNG pages.
- `docx_complex.py`, `xlsx_ro.py`, `pdf_ro.py` - long reports, workbooks, PDF dossiers (section 7b).
- `cifre_ro.py` - rounding (Excel-compatible), exact allocation, numbers in words, DOOM "de",
  plausible document numbers, prose-vs-model reconciliation. Use it for every number in a document.
- `vba.md`, `vba_ro.py`, `vba_templates/` - VBA macros the owner re-runs himself in Word/Excel (section 9).

1. Purpose, reader, what the reader must do after reading. One sentence. If missing, infer the safe
   default and note it in the report to the owner (never ask - owner rule).
2. Genre: open `genuri.md`; if an official standard form exists for this request (F.1, ANAF, ONRC...),
   find it on the institution's site and follow it instead of free text.
3. Outline (headings only) before prose. Main request in the first paragraph.
4. Write the text (section 2 rules). Real facts only: names, dates, amounts, article numbers, from the
   owner or verified sources (laws: re-check the current text). Unknown fact -> placeholder
   `[de completat: ...]`, never invented, never textbook sample values.
5. Build with `docx_ro` (styles only), save, then `finalizeaza_in_word(path)`.
6. `python -P -E <skill dir>\check_doc.py <file> [--word] [--date model.json]`. The first dossier set ("runda3") was the
counter-example the blind review took apart; its scripts are not kept in this folder.

Content rules learned the hard way (2026-11-22, blind review of runda3 - the tooling was fine, the
numbers and the story were not):
- ONE data model (dict/JSON) generates the Excel inputs, every Word table, every number and count in
  the prose, chart labels and the agenda. No number is typed into prose; the build ends with
  `cifre_ro.reconciliaza_text(text, model)` (must be empty) and `check_doc.py --date model.json`.
- One rounding routine: `cifre_ro.rotunjire` / `ro` / `suma` (ROUND_HALF_UP on 15 significant
  digits, like Excel). Never `round()` or `f"{x:.2f}"` (half-even: 5.964,5 -> 5.964 vs Excel 5.965).
- Reconcile every total: parts must add up to the total shown; allocations use
  `cifre_ro.repartizeaza` and the remainder goes on a visible "diferențe din rotunjire" line;
  rounded percentages get a note or no total.
- Counts in words must equal the rows they describe ("șase apartamente" next to 5 rows was the
  finding); generate them from len() with `cifre_ro.in_litere(n, gen)`.
- Ledger vs narrative: contract dates vs invoices (new supplier only after the contract date), "the
  only new contract" vs the contract list, contributions vs expenses, "no debts" vs unpaid invoices.
- One cut-off date for everything; the title says it ("Situație la 31.10.2026").
- Cash reconciliation for anything with money in and out: opening + receipts - payments = closing =
  bank statement + cash book; funds (rulment, reparații) tied to it.
- Agenda vs votes: every proposal in the report is on the agenda and on the proxy form, and vice versa.
- Dossier completeness: everything announced is attached; opis with page ranges computed from the
  parts; bookmarks numbered like the opis; continuous page labels (`uneste(..., etichete_continue=True)`).
- No half-empty pages: chapters flow (`pregateste(d, h1_pagina_noua=False)`), only annexes start a
  page; landscape tables go to the last annex; move notes under a table into its source line rather
  than leaving a total row alone on a page. `check_doc.py` FAILs a page > 60 % empty that does not end
  a chapter (PDF input, or `--word` for .docx).
- DOOM "de": `cifre_ro.cu_de(n, "lei")` -> "1.800 de lei", "103 persoane", "16,21 lei", "2.788 mc"
  (unit symbols take no "de"); the checker FAILs violations.
- Plausible document numbers: `cifre_ro.NumereDocumente` (monotonic per issuer, irregular gaps;
  own registers such as the chitanțier strictly sequential). Never a constant step.
- Post-merge metadata: see pdf_ro below; check /Info against XMP and against the file header.

Word - `docx_complex.py` (import with docx_ro; call `dc.pregateste(d)` right after `new_document`):
- Headings via `dc.titlu(d, text, nivel)`: 1. / 1.1. / 1.1.1. from ONE multilevel list linked to
  Heading 1-3, never typed (A1.2-5). Unnumbered but in TOC: `titlu_nenumerotat` (Rezumat);
  annexes `anexa(d, 1, "Titlu")`, new page, outside the numbering, own caption sequence (A19).
- Sections (A14-17): `coperta` -> `sectiune(d, format_numar="lowerRoman", start=1, leaga_antet=False)`
  + `antet_gol` + `subsol_numar` for front matter -> `sectiune(..."decimal", start=1, leaga_antet=False)`
  + `antet_raport` + `subsol_numar(sec, "pagina_din", "_UltimaPagina")` + `marcaj_final(d)` at the end
  (NUMPAGES would count cover and front matter). Wide table: `sectiune(d, orientare="peisaj")` ...
  `sectiune(d, orientare="portret")`; place it at a chapter end so it leaves no half-empty page.
- `cuprins(d)` (TOC \o "1-3" \h \z \u) and, with >= 5 tables/figures, `lista_legende(..., pagina_noua=True)`.
- Text with `dc.paragraf(d, "... {{ref:cheie}} ... {{nota:footnote text}} ... **bold**")`: REF fields to
  captions (forward references allowed; `referinte_nerezolvate(d)` must be empty before save), real
  Word footnotes (A13), `{{pag:cheie}}` for PAGEREF. Cite every table/figure in the text before it.
- `tabel_pro(...)`: caption above with SEQ + bookmark, table style "Tabel raport" (horizontal rules,
  shaded header, header row repeated, rows never split, fixed widths), numbers right-aligned with their
  headers, units in the header, totals computed in code, `sursa=` / `nota_text=` line under it, short
  tables kept on one page (A21-31). `figura(...)`: inline PNG, alt text, caption below (A32).
  Charts: opaque PNG (matplotlib, 200 dpi), greys + one accent, direct labels, no gridlines.
- `lista(d, items, numerotata=True/False)` for real lists (en dash bullets).
- `docx_ro.finalizeaza_in_word(path)` now updates every field (body, footnotes, headers/footers, TOC,
  tables of figures) twice before saving.

Excel - `xlsx_ro.py` (B36-56): `registru` (named styles Intrare/Antet/Total/Notă, properties),
`foaie` (buffer row/col, no gridlines), `tabel_excel` (named ListObject, calculated columns with full
structured refs `tbl[[#This Row],[Col]]`, total row with SUBTOTAL outside the table), `nume` (named
cells; list sources as names over Table columns), `validare_lista/data/numar/formula` (input message +
stop alert), `format_conditionat` (one meaning, one hue), `verificare` (OK/EROARE cells),
`grafic_coloane/grafic_bare` (one series, data labels, no legend/gridlines/value axis, title linked to
a cell), `protejeaza` (no password, inputs unlocked), `tiparire` (A4, 1 page wide, print titles,
centred, header + "Pagina X din Y"), `ascunde_restul` (dashboard), `salveaza` (Excel recalculation,
absPath strip, chart label format patch, scan for #REF!/EROARE), `constante_in_formule`.
Rates and tolerances live in Parametri cells, never inside formulas. Check the cached values against
the Python model the Word text uses (read them back with openpyxl `data_only=True` after `xlsx_ro.salveaza`).

PDF - `pdf_ro.py` (C57-68): `word_la_pdf(docx, etichete=[(0,"Copertă","",1),(1,"","r",1),(n,"","D",1)])`
(bookmarks from headings, tags, doc properties, /Lang ro-RO, DisplayDocTitle, opens on bookmarks;
`pdfa=True` -> PDF/A-1, opaque images only); `excel_la_pdf(xlsx, foi=[...])` (RO separators, chosen
sheets as one print job); `uneste(parti, out, titlu, autor)` (dossier: one bookmark per part + its own
bookmarks one level down, page labels per part, Unicode prefixes); `verifica(pdf)`.
Limits: a merged dossier is not tagged and not PDF/A (PyMuPDF and pypdf drop the structure tree;
deliver the tagged Word PDFs of the parts as the accessible copies); no veraPDF/PAC on this PC.
Honest metadata: single-source PDFs keep Word's Producer/Creator; `uneste` sets Producer =
"MuPDF x.y" (it wrote the file, the header says so), Creator = the apps of the parts ("Microsoft®
Word 2021; Microsoft® Excel® 2021"), CreationDate/ModDate = now, XMP mirroring /Info, no stray
/Info in the Catalog. `verifica` FAILs Producer "Word" on a file written by MuPDF and /Info-XMP
mismatches. `docx_ro.finalizeaza_xlsx` restores lastModifiedBy = creator (Excel stamps the PC user);
`finalizeaza_in_word` re-applies ro-RO to every story after the TOC update (TOC runs came out en-GB).
`lista_legende(..., alte_secvente=("TabelulA1", ...))` lists annex tables too.

Checks: `check_doc.py` now also FAILs on field errors ("Error! Reference source not found",
"Eroare! ..."), leftover `{{ref:` markup, 3+ empty paragraphs, long tables without repeated header,
images without alt text, a long document (>= 8 pages, >= 10 headings) without TOC or with an
empty TOC, PDF >= 10 pages without bookmarks / without title / with non-embedded fonts, workbook
formula errors or EROARE checks, input sheets without validation, sheets without print setup; WARNs
on hard-coded constants in formulas, hand-typed captions, missing page labels, /Lang, DisplayDocTitle.
`--word` checks through Word which tables really cross a page and exports a temporary PDF to find
half-empty pages. Round-3b additions: FAIL on pages > 60 % empty not ending a chapter, DOOM "de"
errors, lastModifiedBy != author (docx/xlsx), PDF Producer vs file header / XMP mismatch, stray
Catalog /Info; `--date model.json` FAILs amounts in the text missing from the model (WARN for counts). Then render and look at every page:
the checker cannot see a half-empty page, an orphaned source line or labels colliding in a chart.

## 8. Delivery report to the owner (Romanian)

Path of the file, what was assumed, which placeholders remain, checker result (PASS/WARN counts).

## 7c. Lessons from the final phase-3 review (2026-11-22)
- Commitments against one fund/budget are summed before stating any remaining balance: if the
  terrace (19.800) and the meters (3.600) both come from the repair fund, the text must show
  23.400 vs the balance and say how the gap is covered. Check every "rămâne"/"disponibil" claim.
- Derived totals (averages, "media + cotizație") are computed from the SAME rounded values the
  reader sees, or the difference is explained - a 1-ban gap in a total is a finding.
- Every "peak/maximum/minimum" claim in prose is checked against the series (max() in code).
- Locate pages for bookmarks/opis by the UNIQUE heading text (exact match of the first line),
  never by a substring that can also occur in a table row.
- Lists of tables/figures: no empty paragraphs between entries (TOC field switches, not spacers).
- Merged PDFs: Creator = the application of the main part only (pdf_ro.uneste does it).
- Review sequence that worked: one data model -> generated text/tables/Excel -> assertion pass ->
  render + look -> blind review by a fresh reviewer -> fix -> delta review. Keep it.

## 9. VBA macros

When the owner must re-run a job himself in Office (monthly reports, batch formatting, find/replace across
a folder, mail merge to one PDF per record, consolidation, arrears calculations), deliver a .xlsm/.docm
instead of a one-off file. Read `vba.md` first: security rules (no Shell, network, deletion, registry,
auto-run), the entry-Sub/worker-Function pattern, 8 tested templates in `vba_templates/`, build and
test with `vba_ro.py` (static check must PASS, also on the built project; AccessVBOM is set only during
the build, under an exclusive lock, with the macros of opened files disabled, and restored exactly).
Dialogs stay without diacritics; text in cells and documents uses the `RO()` helper (`vba.md` section 3).
