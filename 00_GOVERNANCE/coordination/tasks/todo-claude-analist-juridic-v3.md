---
id: "7c1f0a52-3f0e-5d0b-9b1e-5a3e6f2c8d41"
title: "Checkpoint: Claude Code - analist-juridic v3"
type: "project"
lifecycle: "REVIEW"
created: "2026-12-24T00:50:00Z"
updated: "2026-12-24T00:50:00Z"
verification: "unverified"
provenance:
  source_type: "execution"
  source_ref: "00_GOVERNANCE/coordination/tasks/todo-claude-analist-juridic-v3.md"
  created_by: "claude-code"
tags:
  - "checkpoint"
---
# todo-claude-analist-juridic-v3
STATUS: IN_PROGRESS        UPDATED: 2026-12-24T00:50:00Z
TASK: make the skill `analist-juridic` faster and more professional; make the router name it for every real legal question.
BRANCH / PR: feat/analist-juridic-skill / PR #389    BASE: a922e510 (origin/main)
DONE:
- Step 1: cost-router release 49 installed on the PC, doctor healthy; branch tree equal to main (version 2.0 removed, 2.1 kept).
- Step 2 started: six baseline answers with 2.1, two separate answer-key builders.
- Step 3 started: internet reader; ChatGPT + Gemini asked through agent-bridge in stdio mode.
NEXT (in order):
1. Table of at most 12 gaps, then build only what survives it.
2. Blind comparison of the same six questions, old against new.
3. Router triggers, generated files, release pin 50 (the owner signs it).
4. Two independent reviews, full pytest once, push, PR text.
BLOCKERS / OWNER QUESTIONS:
- The agent-bridge HTTP port 8765 is taken by another local server; not touched.
KEY FILES:
- .claude/skills/analist-juridic/
- .claude/skills/cost-router/registry_src/skills/analist-juridic/route.meta.json
- 20_TESTS/fixtures/specialist_golden.json
VERIFICATION SO FAR: `git diff --stat origin/main` empty after the merge commit.
