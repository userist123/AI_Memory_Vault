# software-orchestrator (Claude Code project template)

A project template that turns a Claude Code session into a small software team: 12 specialist
subagents (architect, backend, frontend, mobile, UI/UX, QA, security, DevOps, release, docs,
code review, product analysis), quality gates and a task ledger.

## Use

1. Copy `CLAUDE.md`, `.claude/`, `docs/` and `scripts/` into a new application repository.
2. Run `python scripts/validate_agents.py` (expected exit code 0) to check the agent files.
3. Start from `docs/START_PROJECT_PROMPT.md`.

## Notes

- Hooks and routing come from the globally installed cost-router. The template ships no
  project `settings.json`.
- The agents live in `<template>/.claude/agents/` on purpose. They must not be copied into the
  vault root `.claude/agents/`, which the cost-router installer installs globally.
- Standalone mirror: https://github.com/userist123/software-orchestrator
