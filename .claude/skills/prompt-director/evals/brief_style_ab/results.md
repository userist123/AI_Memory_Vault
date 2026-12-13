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
- Two runs per cell, 5 small tasks, one model: the test cannot show a difference smaller than one run in ten.
  It shows no gain from B on these tasks (both styles were nearly saturated), not a loss either.
- The A and B briefs do not carry exactly the same content. B (written with `brief-style.md`) differs from A in these ways,
  so a result difference is not purely a style effect:
  - Tasks 1 and 2: B drops the "Verified state" section that the prompt-director TASK PROMPT template requires.
  - Task 1: B adds a requirement, a third test with a mixed-case sentence, that A does not have.
  - Task 3: B drops "Any tool may be used".
  - Task 5: A says "level ERROR (as a separate word)", B says "contain the word ERROR"; the checker counts `ERROR`.
  - Task 2: B adds a step to reply with a list of the functions changed and what was wrong (A asks for a short list).
- The environment was not isolated. The owner's hooks stayed active (the cost-router hook blocked a write in task 5 A run 1, see
  above), and 5 runs ran in parallel, so the wall times are not comparable and the task 5 A failure is interference. No run
  without hooks was made, so we do not know whether A would have scored 10/10 without the block. Nothing was re-run in round 2.
- Per-run data: the table above has pass/fail and seconds per run. The reply length per run was recorded only as the
  range (A 185-1219 bytes, B 250-1410 bytes); the per-run byte counts and the raw replies were not saved, so they cannot
  be reconstructed.

## Reproducing the acceptance checks
The original run directories were not saved. Round 2 added `taskN-fixture/` (inventory.py with 3 bugs, sales.csv with 7 rows,
the Tiny Tool README, `logs_src/` with 3 `*.log.src` files (4 ERROR lines in total) plus a non-log `notes.txt`; the script renames the folder to `logs/` and each file to `.log` because .gitignore excludes `logs/` and `*.log`; the self-test asserts at least 2 `.log` files and a total above 0) rebuilt to satisfy the checkers, and `run_ab.py`.
- `python -I run_ab.py` runs offline, no network and no model: each checker must FAIL on the unsolved fixture and PASS after a
  reference solution (expected output ends with `SELFTEST_FAILURES=0`).
- `python -I run_ab.py --live A|B --runs 2` runs the briefs through `claude -p` and prints a per-run table
  (task, style, run, result, seconds, reply bytes). It needs the claude CLI and network and was not executed in round 2:
  a live run on the rebuilt fixtures is a new run, not a replay of the table above.
