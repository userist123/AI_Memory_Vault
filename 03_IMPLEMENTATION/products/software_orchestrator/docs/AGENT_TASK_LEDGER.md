# Agent task ledger

Status values: COMPLETED AND VERIFIED, COMPLETED BUT NOT FULLY VERIFIED, BLOCKED, NOT IMPLEMENTED,
plus IN PROGRESS while running.

| ID | Description | Owner | Dependencies | Status | Acceptance criteria | Verification evidence | Blocking issues |
|---|---|---|---|---|---|---|---|
| T-000 | Orchestrator setup (12 agents, CLAUDE.md, docs, validator) | main session | none | COMPLETED AND VERIFIED | python scripts/validate_agents.py exits 0 | `python scripts/validate_agents.py` printed `OK: 12 agents valid, CLAUDE.md references resolve` (exit 0); setup commit 47d3ee6 | none |
| T-001 | Review fixes F1-F10 (Opus floor for security/architect in cost-router, stricter validator, single ownership table, REVIEW before BUILD) | main session | T-000 | COMPLETED AND VERIFIED | validator exits 0 on the repo and 1 on mutated copies | `python scripts/validate_agents.py` printed `OK: 12 agents valid, CLAUDE.md references resolve, no project hooks` (exit 0); temp copies with an extra frontmatter key, a .claude/settings.json with hooks, and a .claude/settings.local.json with hooks each printed FAIL (exit 1); commit on main after 47d3ee6 titled "Repară constatările recenziei: ..." (see `git log`) | none |
