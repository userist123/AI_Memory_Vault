---
id: "8089a00e-c159-4b17-9f24-50ce7f587df9"
title: "Checkpoint: Claude Code - gaps of the cost-router found with ChatGPT, Gemini and the official documentation"
type: "project"
lifecycle: "REVIEW"
created: "2026-12-24T14:10:00Z"
updated: "2026-12-24T15:20:00Z"
verification: "unverified"
provenance:
  source_type: "execution"
  source_ref: "00_GOVERNANCE/coordination/tasks/todo-claude-cost-router-gaps.md"
  created_by: "claude-code"
tags:
  - "checkpoint"
---
# todo-claude-cost-router-gaps
STATUS: DONE with the merge of the PR that brings this file (open until then)        UPDATED: 2026-12-24T15:20:00Z
TASK: the owner asked on 2026-12-24 to ask ChatGPT and Google and to search the web for what the cost-router, the orchestrator and their skills still need. Kept: what breaks daily use, what nothing reads, what promises more than is proven.
BRANCH / PR: claude/eloquent-gates-b1qyd0 / the PR that brings this file (release 52, not signed)    BASE: 482417437
DONE:
- A count was lost on Windows (`router-hooks (windows-latest, hooks)` on `main`): a state file that another hook is just replacing cannot be opened there and was read as "no state". Reading and deleting now wait up to 0.3 s on Windows, and a call waits while a lock goes from hand to hand (4 s at most for all the locks of one hook, which has 10).
- `CLAUDE_CODE_SUBAGENT_MODEL` is the default of agents that name no model (Claude Code 2.1.251 and later); the Agent hook had still read it as an override. As documented, `inherit` in a definition and Claude Code's own `Explore` and `Plan` stay on the model of the session.
- Antigravity: the 21 project agents name `flash` (their default was the main chat model); under `#local` the tools `run_workflow` and `swarm` are refused too; the hook passes `flash` and `flash_lite` only; one rule file had no trigger and was dropped silently; two model names of the catalogue did not exist outside the Enterprise plan.
- The dispatcher reads `status` and `usage` from the answer of `agy`; the route line names no specialist for a goal nobody recognised; `escalation.md` has a row for failures of the surroundings.
NEXT (in order):
1. `router-hooks (windows-latest, hooks)` has to pass on the last commit: its first run failed on a fault of the new Windows-only test itself.
2. The owner merges with "Create a merge commit" (the pin names a commit of the branch) and runs `python .claude/skills/cost-router/install.py` once on each computer.
OWNER QUESTIONS:
- Sonnet as the default model of Claude Code agents that name none (Codex has the same default in `.codex/config.toml`).
- A note instead of the refusal after three direct steps: ChatGPT and Gemini both name it first, no study was found for a limit of three.
LATER (not started): matcher for Workflow calls, readability of the memory notes and its reranker, the imported library in `.agents/skills`, tests in four processes.
KEY FILES: `.claude/skills/cost-router/lib/hook_shared.py` (same file in `.agents/`), `lib/route_state.py`, `hook_agent_model.py`, `.agents/skills/cost-router/hook_antigravity.py`, `04_CONFIG/provider_native_catalogues.json`, `03_IMPLEMENTATION/packages/routing/dispatcher.py`.
VERIFICATION SO FAR: the new tests fail on the old code, except the ones that only keep what already held. The lost count is reproduced with a Windows Python 3.11 under Wine 9: with 12 calls at once the hook of `main` miscounted in 15 of 150 runs (with 24 calls in 5 of 40), the new one in none of 290; without its wait when reading it miscounts again (11 of 100). Two rounds of independent review found the time limit counted per lock and five cases of the model order; all repaired. The Agent hook against the one of `main` on 4,200 starts: none on Fable (11 before), 89 cheaper, 12 dearer, all with the variable set and a brief that judges something. Live on Windows with Antigravity CLI 1.6.3: the dispatcher's command answers, exit 0. Not verified: a workflow or a swarm in Antigravity, macOS.
