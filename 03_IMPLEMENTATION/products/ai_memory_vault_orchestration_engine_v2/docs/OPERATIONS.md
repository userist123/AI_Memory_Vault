# Operations runbook

## Start a parallel plan

1. Fetch latest `main` and capture its full commit SHA.
2. Create a plan JSON with disjoint ownership scopes for independent tasks and explicit dependencies for shared interfaces.
3. Register the plan in a local SQLite ledger.
4. Configure one `AgentRuntimeAdapter` per worker runtime and an independent `IndependentVerifier`.
5. Call `WorkerDispatcher.dispatch_one(worker_id, adapter, verifier)`. The dispatcher claims the task, provisions the worktree, and passes a heartbeat callback to the adapter.
6. The adapter commits only inside its own worktree and calls the heartbeat callback during long-running work. No worker edits `main`.
7. The dispatcher audits the clean worktree, invokes the independent verifier, and persists both evidence references.
8. On interruption, run `recover` and inspect the preserved lane before retrying.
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
