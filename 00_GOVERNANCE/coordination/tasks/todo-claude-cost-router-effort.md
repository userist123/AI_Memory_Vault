---
id: "39184697-9759-57a2-b1a0-5273456d7dae"
title: "Checkpoint: Claude Code - default effort of agents, shorter GitHub checks"
type: "project"
lifecycle: "REVIEW"
created: "2026-12-24T08:10:00Z"
updated: "2026-12-24T09:42:00Z"
verification: "unverified"
provenance:
  source_type: "execution"
  source_ref: "00_GOVERNANCE/coordination/tasks/todo-claude-cost-router-effort.md"
  created_by: "claude-code"
tags:
  - "checkpoint"
---
# todo-claude-cost-router-effort
STATUS: DONE with the merge of the PR that brings this file (open until then)        UPDATED: 2026-12-24T09:42:00Z
TASK: two follow-ups of `todo-claude-router-all-ai.md` (that work is in main: PR #447, #449, #450, #451), approved by the owner on 2026-12-24: shorter GitHub checks, and a default effort for agents that name none.
BRANCH / PR: claude/eloquent-gates-b1qyd0 / PR #453 (tests, merged 2026-12-24), then a PR of its own for the installer, which brings this file.    BASE: 41383a09e
DONE:
- PR #453: hook tests share one running Python (`20_TESTS/cost_router_start.py`), a test repository is built once and copied, `router-hooks.yml` runs in three parts and starts every program for real. Independent review in two rounds: the first found two serious and three medium faults, the second approved with four small ones; all repaired. What stays different from a real start stands in the docstring of the helper.
- Installer: a run by the owner writes `CLAUDE_CODE_SUBAGENT_EFFORT=medium` into the user settings. Independent review: nothing blocking; the messages, the policy text and one missing test repaired.
NEXT (in order):
1. PR for the installer: green on GitHub, then the owner merges it with "Create a merge commit" (the release pin names a commit of the branch).
2. The owner runs `python .claude/skills/cost-router/install.py` once on each computer.
BLOCKERS / OWNER QUESTIONS:
- Pin numbers: PR #389 brought 50 into main on 2026-12-24; the installer carries 51.
MEASURED on GitHub, with the speed of the machine taken out (from the test files that the change does not touch): the whole suite takes 25 minutes instead of 33 in `enforce` and 20 instead of 28 in `zero-regression-gate`. One run of each took as long as before or longer because its machine was slower (1.33 and 1.55 times). What is left is not hook tests; the next large step would be four processes (`pytest-xdist`), not tried.
KEY FILES: `.claude/skills/cost-router/install.py` (`_apply_agent_effort`), `20_TESTS/test_cost_router_install_robustness.py`, `20_TESTS/cost_router_start.py`, `20_TESTS/test_cost_router_start.py`, `.github/workflows/router-hooks.yml`.
VERIFICATION SO FAR: live with Claude Code 2.1.358 in a session at `high`: the same agent without an effort ran at `high` without the line and at `medium` with it. Not verified: a whole Workflow, macOS.
