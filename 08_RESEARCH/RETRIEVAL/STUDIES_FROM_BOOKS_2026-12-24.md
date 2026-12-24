# Studies worth using from the owner's books (2026-12-24)

> Research note, not a production specification. Nothing here changes `search()`; every experiment below needs its own
> preregistration. Sources: `06_INBOX/Carti` (outside git), read by four readers on separate slices, `TRADING/` not read.
> "Page" is the PDF page. "Checked" = the quote was found again on that page, or the abstract was opened at the source, by
> the main session. Effects on this vault are UNVERIFIED unless a number measured here is given.

## 1. Two measurements that set the order

Computed from the data already committed with the reranker experiment (`30_SCRIPTS/evaluation/reranker_answer_gate.py`).
Descriptive: chosen after seeing the results, on the same 160 questions.

**Abstain when the best reranker score is low.** Answers of arm C (reranked memory) replaced by "I don't know" below a
threshold on the top score:

| Threshold | Correct / wrong of 130 (judge 1) | Correct / wrong (judge 2) |
|---:|---:|---:|
| none (today) | 52 / 35 | 55 / 29 |
| 0.05 | 49 / 21 | 52 / 16 |
| 0.10 | 48 / 16 | 51 / 11 |
| 0.15 | 46 / 11 | 49 / 6 |
| 0.20 | 42 / 10 | 45 / 6 |

Threshold chosen on one half (keep at least 90% of the correct answers) and applied to the other, 500 random splits:
median 46 correct (p5-p95 43-48) and 15 wrong (11-19). Romanian pays more: at 0.15, 12 -> 8 correct and 18 -> 4 wrong.
The older signals (top fused score, margin, retriever agreement) did not separate anything
(`07_EVALUATION/r025_wp11_abstention/`); the reranker score is a new signal, not a retry.

**Where multi-hop questions are lost (40 questions, arm C, 3 correct).** The answer note is missing in 24; in 19 of those
24 the bridge note (the first hop) was already served. When both notes were served (10), 1 answer was correct. So two
steps are missing: follow the link from a served note, and show the relation to the reader. Better single-note ranking
does not address either.

## 2. Shortlist, in the order to run

| # | Problem | Study | What it reports | Experiment here |
|---|---|---|---|---|
| 1 | Wrong answers rise when more memory is served (26 -> 35) | Joren et al., *Sufficient Context*, arXiv:2411.06037 (checked; **not in the books**). Goodfellow et al. 2014, Street View numbers, in *Deep Learning* p. 457 (checked) | Large models answer wrongly instead of abstaining when context is insufficient, small ones err or abstain even when it is sufficient; guided abstention gives +2-10% correct among answered. Street View: accuracy held at 98%, coverage optimised | Preregister the gate of section 1 with a frozen threshold on NEW questions; primary metric: wrong answers at a fixed maximum loss of correct ones |
| 2 | Multi-hop 3/40 | Gutierrez et al., *HippoRAG 2*, arXiv:2502.14802 (checked), via 2512.13564 p. 22, 63. Bunsey & Eichenbaum 1996, in *Mind to Molecules* p. 117-118 | Personalized PageRank from the retrieved nodes, 7% better on associative tasks than the best embedding model. Rats that learned A-B and B-C choose C from A; with hippocampal lesions they do not | After reranking, add the declared neighbours of the five served notes, rerank them, and print the relation in the context. Baseline to beat: question decomposition (Visconde, 2512.13564 p. 62, checked) |
| 3 | Romanian: 32 of 61 outside the top 50 | Chen et al., *M3-Embedding*, arXiv:2402.03216; Goworek et al., *What Drives Cross-lingual Ranking?*, arXiv:2511.19324 (both checked; **not in the books**) | One model, 100+ languages; dense models trained for cross-language search beat lexical matching and gain little from translation | Re-snapshot first (21 notes became servable in PR #392), then top 50 lexical + top 50 `bge-m3`, same reranker, gold-in-pool on the 61 questions |
| 4 | Judges not calibrated on people | *How to Correctly Report LLM-as-a-Judge Evaluations*, arXiv:2511.21140, ICML 2026 (checked; **not in the books**). Hoffman, Slovic & Rorer 1968, in *Thinking, Fast and Slow* p. 218 (checked). *Anatomy of Agentic Memory*, 2602.19320 p. 7-8 (checked) | Judge sensitivity/specificity bias the raw score, a human-labelled set corrects it. Radiologists contradict themselves 20% of the time on the same X-ray. The judge prompt alone moves one system by up to 0.18 | Owner labels about 60 stored answers blind; report corrected accuracy with an interval, plus each judge's self-contradiction rate on repeated items |
| 5 | When to search at all | Jeong et al., *Adaptive-RAG*, arXiv:2403.14403 (checked; **not in the books**). Gorski & Laird 2011, in *Soar* p. 291-296 (checked) | A small classifier, labelled from actual model outcomes, picks no / single / multi-step retrieval. A Soar agent learned when to retrieve and with which cue | Label the 130 questions from arms A/B/C (already stored) and test a gate on new questions, with a cost per search |
| 6 | Long notes, near-duplicates in the context | *xMemory*, 2602.02007 (checked p. 9) | Fact-level components instead of chunks: average F1 36.48 -> 40.77 (Table 5, p. 18); pruning retrieved text lowers it to 34.58 | Rerank one-fact components, serve the parent note. Later: 422k tokens to build in the paper, no abstention test |

Procedure changes that need no experiment:

- **State the power.** Cohen 1962 and Tversky & Kahneman 1971 (*Thinking, Fast and Slow* p. 111, checked): intuitive sample
  sizes left a 50% risk of missing a true effect. Every preregistration states McNemar power from the expected
  discordant pairs; an underpowered null is "inconclusive".
- **Scan for near-duplicates** between evaluation questions and notes: Barz & Denzler 2020 (*Designing Machine Learning
  Systems* p. 174, checked) found 3.3% and 10% of CIFAR test images duplicated in training.
- **Recall by popularity bucket** before any policy that keeps notes by usage: Chia et al. 2021 (same book, p. 269).

## 3. Useful later

- Conflicts and validity: Zep, arXiv:2501.13956 (2512.13564 p. 57): expire a contradicted fact instead of deleting it.
  2601.09113 p. 32-33 measured it at 0.200 with an 8B model, so take the idea, not the product.
- Hypothetical document as query (HyDE, arXiv:2212.10496, checked): tested by its authors on Swahili, Korean and Japanese,
  not Romanian; costs one generation per search, against a 2 s budget. After item 3.
- Interference: Anderson & Reder 1999, fan effect (WCS_1488 p. 10, 12): penalise highly connected notes in item 2.
- External benchmark with abstention and updated facts: LongMemEval, arXiv:2410.10813.

## 4. Correction to H1-BOOK-002

`WCS_1488` (Ritter, Tehranchi & Oury) was searched in full. It says ACT adopted the spreading activation model (p. 3), that the
goal buffer "serves as a source of activation for declarative memory retrievals" (p. 10) and that connectedness affects
retrieval time (p. 10). It prints no equation ("available in the ACT-R manual", p. 10) and no evidence of multi-step
recall. The recorded principle is stronger than its source; the evidence is added to B-0007, whose status is unchanged.

Local evidence against the plain mechanism: 1-hop expansion from lexical seeds gave 0.0000 multi-hop gain (`r009`), and 54 of
56 links could not be turned into a valid graph test (`r025_wp12`). Item 2 differs: it starts from reranked, served notes.

## 5. Condition of the files

- Corrected later on 2026-12-24: Minsky *Society of Mind* and Ashby *Introduction to Cybernetics* are scans, but the inbox
  already holds OCR text for both (Ashby misses about seven double pages). The 20-page *A Philosophy of Software Design*
  extract was read through OCR; the full book is still missing. All the books, `TRADING/` included, have since been read:
  `BOOK_FINDINGS_BY_PROJECT_2026-12-24.md`.
- *How Can the Human Mind Occur...* is random words, not Anderson's book. A real copy would supply the ACT-R equations.
- *AI Engineering* (3 pages) and *LLM Engineer's Handbook* (14 pages) are teasers. The first in full is the most useful
  missing book: evaluation, RAG, LLM judges.
- `ilide.info-memory-in-the-age-of-ai-agents` is v1 of `2512.13564v2`; keep v2.
- `am08-complete` is *Feedback Systems* (Astrom & Murray), not a retrieval book; not read for this note.

## 6. Not found in the books

Romanian or cross-language retrieval; context sufficiency for language models; calibration of LLM judges against people; a measured
decision of when to search. Items 1, 3, 4 and 5 therefore rest on papers found on the web, of which only the abstracts were read.
