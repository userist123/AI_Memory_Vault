# Architecture and invariants

## Scope

V2 coordinates software-development tasks across independent agents. It is not a replacement for `cognitive_core.orchestrator` or the skill matcher. The matcher identifies candidate skills; V2 turns an approved execution plan into durable, isolated work lanes.

## Execution model

`Plan -> DAG validation -> durable ledger -> atomic claims -> isolated worktrees -> ownership audit -> independent verification -> integration barrier -> PR`.

Every plan pins one baseline SHA. Every lane is created from that SHA. Dependency edges gate claims. Independent nodes may run concurrently only when their declared path scopes do not overlap.

## Components

| Component | Responsibility | Implementation |
|---|---|---|
| Plan validator | Unique task IDs, known dependencies, acyclic DAG, safe paths | `engine.py` |
| Scheduler | Atomic ready-task claims and path-conflict checks | `engine.py` |
| Ownership registry | Exclusive active path scopes | SQLite task rows + overlap check |
| Lease manager | Expiry, heartbeat, token fencing | `engine.py` |
| Execution ledger | Task state and append-only event history | SQLite `plans`, `tasks`, `events` |
| Worktree manager | Branch/worktree creation from exact SHA | `worktrees.py` |
| Integration audit | Clean worktree, baseline ancestry, owned-path diff | `worktrees.py` |
| Verification barrier | Independent verifier + evidence + audit reference | `engine.py` |
| Recovery manager | Expired lease recovery and explicit retry | `engine.py` |
| CLI | Registration, claim, status, events, recovery, barrier | `cli.py` |

## State machine

```text
PENDING --claim--> RUNNING --independent verification--> COMPLETE
                       |                                  terminal
                       +--failure-----------------------> FAILED
                       +--lease expiry/recovery---------> PENDING
FAILED --authorized retry------------------------------> PENDING
```

A dependency is ready only when every prerequisite is `COMPLETE`. Failed, running, or pending prerequisites block downstream tasks.

## Concurrency and ownership

SQLite write transactions use `BEGIN IMMEDIATE`, preventing two workers from claiming the same task. While a task is running, its declared scopes are leased. A scope conflicts with an identical, ancestor, or descendant scope. A task with no declared paths may run only if it makes no file changes; integration audit enforces this.

## Verification semantics

Completion requires:
- worker identity matches the active claim;
- lease token matches the active claim and has not expired;
- verifier identity differs from worker identity;
- evidence level is one of `CODE_VERIFIED`, `TEST_VERIFIED`, `RUNTIME_VERIFIED`, `CI_VERIFIED`;
- evidence reference and integration-audit reference are non-empty;
- the complete audit report is persisted in the event ledger and matches the plan baseline, clean-state, ownership, and audited HEAD invariants.

`CLAIMED_ONLY`, `UNVERIFIED`, and `DOCUMENT_VERIFIED` cannot open the code integration barrier.

## Security boundaries

- No shell command is constructed from task descriptions or agent-provided strings.
- Plan/task identifiers are restricted; worktree targets are resolved and checked for path escape.
- Worktree audit verifies the target root and shared Git repository.
- V2 never checks out or writes to `main` for agent work.
- No force push, branch deletion, worktree deletion, process termination, or automatic destructive cleanup is implemented.
- Imported skill content and task descriptions are data, not privileged instructions.

## Agent runtime integration

The dispatcher is provider-neutral. Runtime adapters implement `execute(task, worktree, heartbeat)`; independent verifiers implement `verify(task, worktree, execution, audit)`. This keeps provider-specific command invocation outside the scheduler and makes heartbeat, audit, and independent verification mandatory.

## Known limitations

- Provider-specific model-agent adapters must be configured by the deployment; V2 does not select or launch a model without an adapter.
- SQLite is intended for a single host/local filesystem, not distributed multi-host coordination on an unreliable network filesystem.
- Integrator merge/cherry-pick is intentionally not automated; PR protection remains the final integration control.
- Workers must call the lease heartbeat API; V2 does not spawn worker processes.
- Multi-repository plans and cross-repository transactions are out of scope.
