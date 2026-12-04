# ORCHESTRATION_ENGINE_V2-001 — Implement Parallel-first Orchestration Engine V2

Status: READY_FOR_REVIEW
Project: ORCHESTRATION_ENGINE_V2
Branch: codex/ai-memory-vault-orchestration-engine-v2
Base main SHA: e1e154bbd93251f4c1e94e02d42067d9cce870b3
Current branch SHA at checkpoint: de51fd650302f870e6296669f720f4bedd10674d

## Objective

Implement a durable parallel-first task orchestration runtime with baseline pinning, DAG dependencies, exclusive file ownership, isolated worktrees, integration audit, independent verification, recovery, CLI, and persistent evidence.

## Acceptance criteria

- [x] Reject invalid DAGs, duplicate IDs, missing dependencies, cycles, and unsafe paths.
- [x] Pin every task to one plan baseline SHA.
- [x] Claim tasks atomically and allow independent lanes to proceed concurrently.
- [x] Block overlapping file/directory ownership scopes.
- [x] Require renewable lease tokens; stale workers cannot complete, fail, or renew.
- [x] Require a verifier identity different from the implementer.
- [x] Require verified evidence and integration-audit reference before task completion.
- [x] Recover expired leases without erasing task event history.
- [x] Require explicit authorization to retry failed tasks.
- [x] Create worktrees from exact baseline and audit repository identity, clean state, ancestry, and ownership diff.
- [x] Provide CLI and operational/architecture documentation.
- [x] Update governance policy and agent-orchestrator skill for parallel-first development.
- [x] Add dedicated CI workflow with pinned GitHub Actions.
- [x] Local staging validation: 21 tests passed; compileall and CLI smoke test passed.
- [ ] Remote GitHub Actions and protected branch checks observed passing.
- [ ] Owner review and merge to main.

## Implementation paths

`03_IMPLEMENTATION/products/ai_memory_vault_orchestration_engine_v2/`
`00_GOVERNANCE/coordination/UNIVERSAL_AGENT_MEMORY_PROTOCOL_V2.md`
`.github/workflows/orchestration-engine-v2.yml`
`.agents/skills/agent-orchestrator/SKILL.md`

## Evidence classification

- Local unit/integration tests: TEST_VERIFIED (staging copy; 21 passed)
- Python compile: CODE_VERIFIED (staging copy)
- CLI install/help: RUNTIME_VERIFIED (staging copy)
- Remote GitHub Actions: UNVERIFIED
- Main integration: UNVERIFIED

NEXT: Create PR, inspect CI logs, remediate any findings, and request owner review.
