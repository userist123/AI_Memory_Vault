# AI Memory Vault Orchestration Engine V2

Parallel-first task execution for AI Memory Vault. V2 coordinates software-development tasks across agents. It is separate from `cognitive_core.orchestrator`, which coordinates Memory Engine agents at query/runtime level, and from the existing skill matcher.

## Guarantees

- One immutable Git baseline SHA per plan.
- Validated dependency DAG; missing dependencies and cycles are rejected.
- SQLite `BEGIN IMMEDIATE` transactions provide atomic task claims.
- Exclusive file/directory ownership scopes prevent overlapping concurrent writes.
- Renewable, expiring lease tokens fence stale workers.
- Completion requires a different verifier identity, verified evidence, an integration-audit reference, and the current lease token.
- Expired leases are recoverable without deleting event history; failed tasks require explicit retry.
- Worktrees are created on `orchestrator/<plan>/<task>` branches from the exact baseline.
- Integration audit rejects dirty worktrees, non-descendant commits, foreign repositories, and changes outside declared ownership.
- No direct writes to `main`, force-push, automatic branch deletion, or destructive cleanup.

V2 does not launch model agents itself. It exposes a durable scheduler/ledger and safe worktree primitives for Codex, Claude Code, Antigravity, Gemini CLI, or another authorized worker runtime.

## Install

```bash
python -m pip install -e '.[test]'
```

Python 3.11+; runtime has no third-party dependencies. Git is required for worktree operations. SQLite is included with Python.

## Plan format

```json
{
  "plan_id": "memory-vault-phase-1",
  "baseline_sha": "<full-40-or-64-character-commit-sha>",
  "tasks": [
    {
      "task_id": "backend-contract",
      "title": "Implement backend contract",
      "agent": "backend-specialist",
      "description": "Implement the API contract and tests",
      "dependencies": [],
      "owned_paths": ["src/api/", "tests/api/"]
    },
    {
      "task_id": "frontend-client",
      "title": "Implement frontend client",
      "agent": "frontend-specialist",
      "description": "Consume the stable API contract",
      "dependencies": ["backend-contract"],
      "owned_paths": ["src/web/", "tests/web/"]
    }
  ]
}
```

Paths are repository-relative POSIX paths. A trailing slash owns a directory subtree. Avoid broad scopes such as `src/` unless the task is intentionally exclusive.

## CLI

```bash
av-orchestrator-v2 --ledger .av-orchestrator/ledger.sqlite3 register plan.json
av-orchestrator-v2 --ledger .av-orchestrator/ledger.sqlite3 claim worker-01
av-orchestrator-v2 --ledger .av-orchestrator/ledger.sqlite3 status backend-contract
av-orchestrator-v2 --ledger .av-orchestrator/ledger.sqlite3 events backend-contract
av-orchestrator-v2 --ledger .av-orchestrator/ledger.sqlite3 recover
av-orchestrator-v2 --ledger .av-orchestrator/ledger.sqlite3 barrier --plan-id memory-vault-phase-1
```

`claim` emits the task payload and lease token. Workers call `renew_lease` during long work. After implementation, an independent verifier calls `complete` with evidence, integration audit reference, and the original lease token. Barrier exit code `0` means every task in the plan is independently verified; `2` means it remains closed.

## Python API

```python
from av_orchestrator_v2 import OrchestrationEngine, TaskSpec
from av_orchestrator_v2.worktrees import WorktreeManager

engine = OrchestrationEngine(".av-orchestrator/ledger.sqlite3")
engine.register_plan(baseline_sha, [
    TaskSpec("api", "API", "backend", "Build API", (), ("src/api/",)),
    TaskSpec("ui", "UI", "frontend", "Build UI", ("api",), ("src/ui/",)),
], plan_id="release-1")

claim = engine.claim("worker-01")
manager = WorktreeManager(repository_root, worktrees_root)
worktree = manager.create("release-1", claim.task_id, claim.baseline_sha)
# Implement, test, commit inside this isolated worktree.
audit = manager.audit(worktree, claim.baseline_sha, claim.owned_paths)
engine.complete(claim.task_id, "worker-01", verified_by="qa-01",
                evidence_level="TEST_VERIFIED", evidence_ref="pytest:21 passed",
                integration_audit_ref=f"worktree-audit:{audit['head_sha']}",
                integration_audit=audit, lease_token=claim.lease_token)
```

## Runtime adapter contract

Implement `AgentRuntimeAdapter.execute(task, worktree, heartbeat)` and `IndependentVerifier.verify(task, worktree, execution, audit)`. The adapter must call `heartbeat()` during long-running work. The verifier returns an allowed evidence level and stable evidence reference; its `verifier_id` must differ from the worker ID. `WorkerDispatcher.dispatch_one(worker_id, adapter, verifier)` runs one complete lane. It preserves worktrees on failure for recovery/inspection and never performs destructive cleanup.

## Integration barrier and merge policy

1. Every lane must be `COMPLETE` with independent verification evidence and a worktree-audit reference.
2. Each worktree must be clean and its HEAD must descend from the pinned baseline.
3. Each lane's diff must remain inside declared ownership scopes.
4. The integrator performs conflict-aware ordered integration and reruns the relevant full suite against the combined tree.
5. Changes reach `main` only through a PR and required repository checks. The engine does not bypass branch protection or merge PRs.

## Recovery and operational safety

- Lease expiry makes a running task eligible for recovery/reclaim; the previous token is invalidated.
- Recovery preserves event history and never deletes worktrees, branches, processes, or temporary files.
- Failed tasks are not silently retried; an authorized operator calls `retry`.
- Cleanup is owner-scoped. Workers clean only resources they created. Destructive cleanup is a separate explicit operation.
- Keep the ledger outside tracked source directories; never commit secrets, credentials, or sensitive prompts.

## Tests

```bash
python -m pytest -q
python -m compileall -q src tests
```
