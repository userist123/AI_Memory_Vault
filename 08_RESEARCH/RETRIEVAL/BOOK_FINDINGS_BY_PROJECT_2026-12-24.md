# What the owner's books change in our projects (2026-12-24)

> Research note, not a production specification. It extends `STUDIES_FROM_BOOKS_2026-12-24.md` (retrieval studies) to all
> projects. The books are in `06_INBOX/Carti` (outside git); only paraphrase and short quotes are used here. "p." is the PDF
> page. An idea from a book is a reason to test, not proof that it works here.

## 1. How the list was made

- About 40 texts were read part by part by separate readers. Coverage was measured from what the Read tool returned, not from
  the readers' statements. Bibliographies, indexes, exercises and long proofs were skipped.
- About 600 ideas were noted, each with a page and usually a quote. A script searched the main quotes in the book text and
  compared the page: apart from line-break noise and two quotes that are not used here, all were found.
- For the ideas that fit a project, the code was then read to see what already exists. That inventory is static reading of
  `main` at `41383a09e`. Only the item marked MEASURED was run.

Not usable: *Why We Forget* and *Quantitative Value* (third-party summaries), *Cybernetics* (a sheet of quotations), *LLM
Engineer's Handbook* and *AI Engineering* (teasers), a syllabus, a cover page, one scrambled book. *A Philosophy of Software
Design* is a 20-page extract without the chapters on deep modules and design review.

## 2. MEASURED: accepted note updates disappear when two processes write

`MemoryController.update()` holds an in-process lock (`threading.RLock`), and `FileStorageEngine.set()` replaces the file
atomically. Neither compares the file with what the caller read. Kleppmann calls this a lost update (*Designing
Data-Intensive Applications*, p.265): atomic replacement protects the file from being half written, not from being overwritten.

Probe: `30_SCRIPTS/verification/lost_update_probe.py`, a temporary vault, one unattested CLASSIFIED note, each process reads
the note, appends one line and calls `update()`, 40 times, without pause.

| Run | Accepted | Present in the note | Lost without an error | Refused with an error |
|---|---:|---:|---:|---:|
| 1 process (control) | 40 | 40 | 0 | 0 |
| 2 processes, run 1 | 58 | 41 | 17 | 22 |
| 2 processes, run 2 | 63 | 46 | 17 | 17 |
| 4 processes | 101 | 40 | 61 | 59 |

Three earlier runs of a draft of the probe with 2 processes lost 15, 20 and 23. The errors are Windows `Access is denied` during the replacement. Two writers without a pause is a stress case, so this
shows that the loss is possible and silent, not how often it happens in daily use. Which entry points call `update()` from
several processes was not traced.

Fixed on 2026-12-24 (branch `claude/lost-updates-fix`): a vault-wide write lock held from the read to the replacement
(`memory/storage/write_lock.py`), and `update()` refuses when a field it replaces changed since it was read
(`NoteChangedError`; callers that compute a value from the old one pass `expected=`). The probe now
pauses up to 50 ms between updates, because without a pause the writers fall into step and one of them is refused every
time. With that pause main lost 6 of 74 accepted updates with 2 processes and 44 of 125 with 4 (one run each);
the fixed version, two runs each, lost 0 of 68 and 0 of 65 with 2, 0 of 72 and 0 of 83 with 4, every process getting writes in. The other
calls were refused with that error and wrote nothing. Tests: `20_TESTS/test_no_lost_note_updates.py`.

## 3. Memory Vault

| # | Change | Today | Source | Test that decides |
|---|---|---|---|---|
| 1 | Version-checked update with a cross-process lock | missing, section 2 | Kleppmann p.208, 265 | the probe: 0 lost |
| 2 | A derived note becomes stale when a source is superseded | `derived_from` is written by consolidation, nothing propagates | Laird, *Soar*, p.70 | supersede one source: the derived note leaves the top results |
| 3 | A test that a SUPERSEDED note never reaches agent search | the lifecycle floor does it; only ARCHIVED is tested | Newell p.480-487 | the test itself |
| 4 | Quarantined and withheld notes removed before the reranker | the filter runs after ranking | Kleppmann p.31; review of PR #392 | a planted quarantined note never appears in the reranker request |
| 5 | "Nothing reliable found", with the count of dropped notes | no abstention in production | Goodfellow p.439; Newell p.234 | preregistered; see the abstention section of the studies note |
| 6 | Baselines beside every score: random, newest first, keyword only, plain vector, full context | full context only | Huyen p.201-205; arXiv 2601.09113 p.32-33 | printed by the benchmark script |
| 7 | A/A run (same version twice) as the noise floor | not found | Minsky p.232 | a gain below that difference is reported as no gain |
| 8 | "When needed" phrases in the words of a later task, checked when the note is written | missing | Squire and Kandel p.88; Newell p.350 | hit rate at 5 with and without the field on 50 real questions |
| 9 | Negative results carry the version tried and a recheck date | missing | Laird p.183; Sutton p.218 | count of "does not work" notes without a date |
| 10 | Nightly self-check: hashes, index rebuilt and compared, one backup restored | hashes of ACTIVE notes, on push only | Kleppmann p.552 | flip a byte, drop an index row, cut a backup: all three are named |
| 11 | No separate episodic, semantic and procedural stores until a test demands them | n/a | Schacter and Tulving p.10-14, 222 | a path is added only if each one fails where the other works |

Item 6 matters most for judging the rest. In the survey's own run on LongMemEval, a plain vector baseline scored 0.630 at
about 1 s per question, against 0.602 for Mem0 at about 2,106 s and 0.550 for Zep at 176 s (arXiv 2601.09113, p.32-33). That is
one configuration of each product, not a verdict on them.

## 4. LogAnalyzer

Already present, not proposed again: missing evidence sources listed before the findings, "Verified" only with two
independent sources, chained and sealed audit trail, clock-change detection.

| # | Change | Today | Source | Test that decides |
|---|---|---|---|---|
| 1 | The clean-Windows run fails above a fixed number of findings per severity | the run exists and prints the report; no limit is checked. An earlier clean run gave 247 findings | Kahneman p.151 (base rates) | reintroduce one noisy rule: the run fails |
| 2 | Same case with user and computer renamed gives the same verdicts | one rule is tested this way | Huyen p.205 | verdict lists are equal after renaming back |
| 3 | Per source file: read = parsed + rejected + filtered; no "complete" when the sum is off | rejected are counted, filtered are not a shared number | Kleppmann p.31 | one malformed and one silently dropped record |
| 4 | "Order uncertain" for events from different sources within the clock error | only inside a window of a changed clock | Kleppmann p.315 | two sources, one second apart |

## 5. Other applications

| Project | Change | Today | Source |
|---|---|---|---|
| casa3d | Refuse to save a project made by a newer version, instead of dropping the fields it does not know | unknown top-level keys are removed on purpose (`lib/repo.ts`, `SNAPSHOT_KEYS`); the stored draft has no version | Kleppmann p.151 |
| casa3d | Test: change a wall, export, import, compare the dimensions | round trips exist for DXF and CSV parts, not for a changed project | Newell p.72 |
| AI App Studio | Retries with growing, random waits; after a timeout ask for the state before trying again | a retry limit exists, the loop retries at once | Kleppmann p.156; Astrom and Murray, ch. 3 |
| Clips pipeline | Store format and views per post, so that hooks and hours can be compared | hook and time are stored | Kahneman p.108 (small groups fill both ends) |
| Repository | Warn when a review unit has more than 400 changed lines | no check | *Making Software*, printed p.330-333 (2,500 reviews; author sells a review tool) |
| Repository | Flag a test whose verdict flips on the same commit | no check | Forsgren p.81 |

`20_TESTS/test_unified_route.py::test_every_runtime_is_told_the_same_specialist` fails on a PC that has personal skills
installed (4 cases, also on clean `main`) and passes in CI: the test depends on the home folder. Ashby's rule applies: an
unpredictable result means a variable is missing (*Introduction to Cybernetics*, block p.64).

## 6. Where several books agree independently

- **The one who does the work does not certify it**: Jorion p.65 and Harris p.211 (Barings), Sutton p.73, Huyen p.324.
- **After about three failed tries, change the kind of try**: Ashby *Design for a Brain* p.239, *Making Software* printed p.499-510.
  The number three is ours.
- **The best of many tries looks better than it is**: Harris p.355 and 474, Kahneman p.172-180, Goodfellow p.137-139, Huyen p.175.
- **Fix the measure before the work**: Harris p.443-444, Sutton p.72, Huyen p.324.
- **An inference repeated is still an inference**: Laird p.214, Squire and Kandel p.95, Kahneman p.64.

## 7. Order

1. Section 2 (data loss). 2. LogAnalyzer 1 and 2 (false accusations). 3. Vault 3 and 4 (small tests and a filter). 4. Vault 6
and 7, before any further retrieval experiment. The rest when the area is touched.
