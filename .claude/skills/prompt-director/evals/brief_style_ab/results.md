# A/B test: brief style (current prompt-director style vs brief-style.md)

Date: 2026-12-13. Model: Sonnet (`claude -p --model sonnet`, tools Read/Write/Edit/Bash, stdin closed).
Each run: fresh temp dir with the task fixture, one run of the brief, then the deterministic check
(`taskN-check.py`). Briefs: `taskN-A.md` (current style), `taskN-B.md` (same content, rewritten with
`references/brief-style.md`). 5 tasks x 2 briefs x 2 runs = 20 runs. No run was repeated or dropped.

| Task | Check | A run1 | A run2 | B run1 | B run2 | A wall s (r1/r2) | B wall s (r1/r2) |
|---|---|---|---|---|---|---|---|
| 1 word_freq + tests | function cases + pytest | PASS | PASS | PASS | PASS | 114/104 | 109/106 |
| 2 fix 3 bugs in inventory.py | behaviour cases | PASS | PASS | PASS | FAIL | 210/200 | 202/111 |
| 3 JSON summary from CSV | exact keys + values | PASS | PASS | PASS | PASS | 114/105 | 105/103 |
| 4 edit README per spec | headings, bullets, text kept | PASS | PASS | PASS | PASS | 111/101 | 103/101 |
| 5 count ERROR lines (shell) | answer.txt + per_file.txt | FAIL | PASS | PASS | PASS | 49/18 | 18/110 |

Passes: A 9/10, B 9/10. Output length (bytes of the final reply) was similar: A 185-1219, B 250-1410.
Wall time varied 18-210 s with no clear difference between A and B (the machine ran 5 runs in parallel).

## Failures (honest cause)
- Task 2, B run2: `restock` still had `qty = amount` (docstring says "add"); the model fixed the other two bugs
  and missed this one. This is a real miss of the brief, not of the harness.
- Task 5, A run1: `per_file.txt` was not written. The owner's cost-router hook blocked the Write
  and the model stopped (the reply says so). This is harness interference, not the brief. It is counted as a
  FAIL anyway, because the rule counts raw results and no run was re-done.

## Decision
Rule: add the pointer to SKILL.md only if B passes >= A on every task and B total >= A total.
Total B = A (9 = 9), but task 2 has B (1) < A (2). The rule is not met, so SKILL.md is NOT changed.
`references/brief-style.md` ships as optional guidance only.

## Limits
Two runs per cell, 5 small tasks, one model: the test cannot show a difference smaller than one run in ten.
It shows no gain from B on these tasks (both styles were nearly saturated), not a loss either.
