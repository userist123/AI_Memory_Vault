# Operations runbook

## Start a parallel plan

1. Fetch latest `main` and capture its full commit SHA.
2. Create a plan JSON with disjoint ownership scopes for independent tasks and explicit dependencies for shared interfaces.
3. Register the plan in a local SQLite ledger.
4. Workers claim tasks. Every claim in the plan returns the same immutable baseline SHA.
5. Each worker provisions a worktree with `WorktreeManager.create(plan_id, task_id, baseline_sha)`.
6. Workers heartbeat with `renew_lease`; on interruption, run `recover` and dispatch a replacement worker.
7. Workers commit only in their own worktrees. No worker edits `main`.
8. Integrator runs `WorktreeManager.audit` for each lane and obtains independent verification evidence.
9. Only when the barrier opens may integration proceed. Integration is performed through a PR and required CI checks.

## Recovery

- `recover` moves expired running tasks to `PENDING`, invalidates their tokens, and appends `LEASE_EXPIRED_RECOVERED` events.
- It does not delete the stale worktree or branch. Inspect and preserve that lane before deciding whether to reuse or archive it.
- Failed tasks need explicit `retry(task_id, authorized_by=...)`.
- A worker with an old lease token cannot complete, fail, or renew after recovery/reclaim.

## Evidence

Use only evidence supported by an actual artifact or command output. Store a stable reference such as a CI run URL, test log path, commit SHA, or audit report identifier. Do not mark a task complete based only on the implementer's assertion.

## Resource cleanup

Each worker cleans only its own processes and temporary resources. V2 deliberately does not implement automatic destructive cleanup. Do not remove a worktree/branch while its task or recovery investigation is active.
