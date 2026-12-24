---
id: "7c1f0a52-3f0e-5d0b-9b1e-5a3e6f2c8d41"
title: "Checkpoint: Claude Code - analist-juridic v3"
type: "project"
lifecycle: "REVIEW"
created: "2026-12-24T00:50:00Z"
updated: "2026-12-24T03:07:00Z"
verification: "unverified"
provenance:
  source_type: "execution"
  source_ref: "00_GOVERNANCE/coordination/tasks/todo-claude-analist-juridic-v3.md"
  created_by: "claude-code"
tags:
  - "checkpoint"
---
# todo-claude-analist-juridic-v3
STATUS: IN_PROGRESS        UPDATED: 2026-12-24T04:44:18Z
TASK: make the skill `analist-juridic` faster and more professional; make the router name it for every real legal question.
BRANCH / PR: feat/analist-juridic-skill / PR #389    BASE: a922e510 (origin/main)
DONE:
- Step 1: cost-router release 49 installed on the PC, doctor healthy; branch tree equal to main (version 2.0 removed, 2.1 kept).
- Step 2 started: six baseline answers with 2.1, two separate answer-key builders.
- Step 3: internet report done; ChatGPT answered (partial), Gemini failed in agent-bridge; leads only, nothing cited from them.
- Step 6 (commit c3a8d5b3): triggers by area of life. Work half of the blind messages (30 legal, 20 look-alikes): cost-router 3 -> 23 of 30,
  prompt-director 2 -> 25 of 30, false alarms 1 and 1 of 20. The half kept aside is measured once, at the end; its totals (not its messages)
  were seen once for an early draft (8 of 30).
- Found in 2.1: `--celex` always fails (Cellar redirects to http), no wait on HTTP 429, articol.py cuts long text silently.
- Scripts v3 done (retea, legis, termen, ue, captura_act --la-data, articol, verifica_memo --chat): tests/test_scripts.py 138, OK.
- Texts v3 done: SKILL.md, system_prompt.md, acces_surse.md, memo template, harta_domenii.md (consumer, tax, pension, condominium areas wait for the portal).
- Not yet live: --istoric, --la-data, the `penal` regime of termen.py (refused until CPP art. 269 is captured).
- Owner, 2026-12-24: the skill must think critically and be trained on cases: premise check, special law first, strongest counter-argument,
  quote exists / is exact / supports the conclusion; every error found becomes one short rule plus one permanent test.
- Baseline so far (calls / seconds): renting 21/1264, recording 41/1527, CV 30/988, debt 38/1678. Answers are legally solid but slow and
  50-70 lines long; most calls go into finding the act and into HTTP 429 (partly caused by eight agents at once: same load for version 3).
- Decision: add references/harta_domenii.md (per area of life: special law before general law, articles for time limit and court, official id,
  known trap). It is a pointer list, never a source. Built after the scripts, because retea.py paces all agents together.
- Practice round (6 other questions, 9 agents): 6 of 6 conclusions right, 1 serious omission; each error became one rule plus one test.
- Comparison, blind, same six questions, judge against a key built from official texts:
  - Round 1 (a, b, c, f; 400-word cap): new version better on a, worse on b, c, f (it left points out). Criterion not met, so repaired:
    list "De spus" per area of life, field "Ce urmează", cap 550 words.
  - Round 2 (all six, fresh agents, fresh judges): new version better on 6 of 6; points 74 of 79 against 69 of 79; no serious error, but two
    medium errors (d: recording a private talk is an offence anywhere, not only in a home; f: a credit paid in instalments is one whole).
    Both rules corrected in the map with the official text and a practised case. Second attempt on the same questions: disclose.
  - Round 3: d and f again (new version better on both), plus three questions never used before: online return 19 against 17 of 21 (new better),
    child support 12 and 12 of 12 (old slightly better), phone contract price rise 10 and 10 of 11 (new better, the old one had a medium error).
  - Round 4, on the version that is delivered (map and scripts had changed after round 3): fresh answers, fresh blind judges, new version better on
    6 of 6; points 75 of 78 against 66 of 78; no serious or medium error in the new one. The judges found the old answers easier for a layperson
    on a, c and e: the new ones are denser. The questions had been used in earlier rounds: disclose.
- Legal text reviewed twice by a separate agent (87 points, then 77 changed statements); every gap checked on the official text and fixed.
  Pensions (civil and military), telephone contracts and refused access added to the map.
- Code reviewed twice by separate agents: F1-F10, then N1-N7 on the changes only. All reproduced ones fixed, red test first. No third round.
- Live runs, once each: captura_act --istoric, --la-data, --celex; legis.py cauta, modificari, decizii, text; ue.py; termen.py (four regimes).
- Routing, main -> this branch. Unseen set of 60 (30 legal, 30 look-alikes): cost-router 2 -> 18 of 30, false alarms 0 -> 2; prompt-director
  3 -> 17 of 30, false alarms 1 -> 0. Kept-aside half: 1 -> 13 and 1 -> 8 of 30. Totals (never the messages) were seen more than once.
- A broad word such as "impozit" alone gives way to any specialist named directly and does not count next to a clear word of programming.
ACCEPTED RESIDUALS:
- registry.json has about 100 bytes left under its 16 KB limit: a new skill with many phrases needs a decision on the limit first.
- verifica_memo --chat: quotes under 12 characters and text in backticks are not checked; an answer over 20,000 characters is refused.
- A server that sends nothing at all can overrun the time limit of a request by its socket timeout.
- `penal` regime of termen.py filled from CPP art. 269. Tax code id corrected in the map: 171280 (170005 is the tax procedure code).
GAP TABLE (12 rows; "failed" = what went wrong with 2.1 on a real question):
| # | Failed question | Source opened | Repair | Test | Cost per answer | Decision |
|---|---|---|---|---|---|---|
| 1 | a, b, f: last day counted by hand | CPC 181, Civil Code 2551-2556, Reg. 1182/71 art. 3 | termen.py (last day + safe day) | test_termen.py | 1 call, no network | keep |
| 2 | all: 50-70 lines | six baseline answers | short answer, at most 15 lines, checked by verifica_memo --chat | test_scripts.py | 1 call | keep |
| 3 | b, c, f: which law first | OG 2/2001, Civil Code, CPC | harta_domenii.md: question, act id, trap per area | practice round | 1 read | keep |
| 4 | all: no attack on the own conclusion | owner's request | six probes: premise, special law, counter-argument, exists/exact/supports | practice round | none | keep |
| 5 | d, f: old copy of the CPC used | consolidated forms on the portal | captura_act --la-data, --istoric | test_retea.py | 1-2 calls | keep |
| 6 | c: act id found by trial | official SOAP service | legis.py cauta, modificari, decizii | test_cautare.py | about 5 s each | keep |
| 7 | b: Labour Code not opened (429) | portal answers of 24.12.2026 | shared pace, wait, cache in retea.py | test_retea.py | saves calls | keep |
| 8 | e: `--celex` always failed | Cellar | redirect fix, ue.py versiuni and hotarari | test_cautare.py | 2 calls | keep |
| 9 | f: long article cut silently | CPC, Civil Code | articol.py whole text, --alineat, --note | test_texte.py | none | keep |
| 10 | notice period in days | Labour Code 75, 81 (working days) | calculator for notice | - | - | drop: wrong unit, no question needs it |
| 11 | d: ECHR case search | - | search command for HUDOC | - | - | drop: no baseline answer failed without it |
| 12 | fees, interest, odds of winning | OUG 80/2013 | calculators | - | - | drop: article numbers in the map are enough; odds cannot be proven |
NEXT (in order):
1. PR #389: read CI once.
2. Owner: merge PR #389 with a merge commit (not squash: the pin names a commit of this branch), then sign the release (`release_sig.py sign`, tag rel/50).
3. After the merge: install on the PC from a clean copy of main.
BLOCKERS / OWNER QUESTIONS:
- The agent-bridge HTTP port 8765 is taken by another local server; not touched.
KEY FILES:
- .claude/skills/analist-juridic/
- .claude/skills/cost-router/registry_src/skills/analist-juridic/route.meta.json
- 20_TESTS/fixtures/specialist_golden.json
VERIFICATION SO FAR: full pytest once: 14401 passed, 6 failed. Two were ours (new skill tests not listed for CI) and pass after the repair,
  135 passed in the three affected files. The other four are test_unified_route[codex, gemini_cli, antigravity, chatgpt]: they fail on this PC
  because an installed skill (agent-bridge) is not in the repository; the test file is the same as on main.
