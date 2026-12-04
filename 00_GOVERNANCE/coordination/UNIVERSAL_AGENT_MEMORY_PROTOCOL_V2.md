# UNIVERSAL AGENT MEMORY PROTOCOL V2 — PARALLEL-FIRST

Status: ACTIVE POLICY
Supersedes: V1 §§10–12 wherever execution model, branch policy, parallelism, or handoff conflicts.
Scope: CODEX, ANTIGRAVITY, PERPLEXITY, LUNA, Claude agents, and future agent runtimes.
Effective baseline: AI Memory Vault Orchestration Engine V2.

## 1. Persistent continuity remains mandatory

Every substantive session MUST leave portable, committed memory in the Vault. Chat history, local IDE state, temporary files, and uncommitted notes are not canonical continuity.

Maintain agent CURRENT, task record, project CURRENT, and session record as required by V1 §§1–9 and 13–16, except where explicitly superseded here.

## 2. Parallel-first execution policy

The canonical integration branch remains `main`. Agent implementation MUST occur in isolated Git worktrees on task branches. No agent may implement directly on `main`.

Every execution plan MUST pin one immutable full commit SHA from `main`. All independent lanes in that plan MUST start from that exact baseline SHA. A lane that cannot prove its baseline is blocked.

Parallel execution is the default when tasks are independent. Sequential execution is required where a dependency edge exists, where file ownership overlaps, or where a shared interface has not yet been stabilized.

## 3. Task and dependency contract

Every dispatched task MUST declare:
- stable PLAN_ID and TASK_ID;
- target agent/runtime and objective;
- baseline SHA;
- explicit dependency TASK_IDs;
- exact repository-relative file/directory ownership scopes;
- acceptance criteria and verification commands;
- required evidence level and evidence references;
- worktree path and branch;
- recovery/next action.

The dependency graph MUST be a DAG. Unknown dependencies and cycles are fatal plan errors. A task may start only after every dependency has reached independently verified COMPLETE.

## 4. File ownership and concurrency

Each task owns only its declared paths. Two active tasks MUST NOT own overlapping paths (same path, ancestor, or descendant) unless the dependency graph serializes them. Shared files require a single designated owner/integrator.

No agent may edit files outside its ownership. An integration audit MUST compare the committed diff against the declared ownership scopes and reject uncommitted/untracked changes.

## 5. Worktree and branch contract

Branch naming: `orchestrator/<plan-id>/<task-id>`.
Each task gets a distinct worktree and branch created from the plan baseline SHA. The branch must never be force-reset or rebased without explicit owner approval.

Agents MUST NOT:
- push to `main`;
- merge directly to `main`;
- force-push;
- delete another agent's branch/worktree;
- alter another lane's files or processes;
- treat legacy branches as active lanes without a new plan and baseline.

All integration to `main` occurs through PRs and required status checks.

## 6. Integration barrier

A plan's integration barrier remains CLOSED until:
1. every task is complete;
2. every task has independent verification by an identity different from its implementer;
3. evidence level is CODE_VERIFIED, TEST_VERIFIED, RUNTIME_VERIFIED, or CI_VERIFIED as applicable;
4. every task has a stable evidence reference and integration-audit reference;
5. each worktree is clean, descends from the exact baseline, and changes only owned paths;
6. conflicts are resolved by the designated integrator;
7. the combined tree passes the required test/security checks.

A green lane does not prove the integrated tree is green. The integrator MUST rerun relevant tests after integration.

## 7. Verification and evidence

Evidence labels retain the V1 semantics:
- CODE_VERIFIED
- TEST_VERIFIED
- RUNTIME_VERIFIED
- CI_VERIFIED
- DOCUMENT_VERIFIED
- CLAIMED_ONLY
- UNVERIFIED

Implementers cannot self-verify. A status may never be upgraded based only on another agent's assertion. Store command output, log paths, commit SHA, CI run, or audit report references.

## 8. Lease, recovery, and retry

Every active task has a worker identity and expiring lease token. Workers heartbeat/renew before expiry. Expired leases invalidate the old token and return the task to PENDING while preserving event history.

A FAILED task requires explicit authorized retry. Recovery MUST NOT delete worktrees, branches, processes, or temporary artifacts. The owner of a resource cleans only resources it created. Destructive cleanup remains a separate approved action.

## 9. Agent handoff

Every handoff MUST include:

`SOURCE_AGENT → TARGET_AGENT → PLAN_ID → TASK_ID → PROJECT_ID → BASELINE_SHA → BRANCH → WORKTREE_PATH → OWNED_PATHS → DEPENDENCIES → EVIDENCE_REFS → REQUIRED_NEXT_ACTION`

The receiving agent reconstructs state from Git and the Vault before acting. A handoff is incomplete without exact SHA, ownership, evidence, and next action.

## 10. Persistent execution ledger

The Orchestration Engine V2 SQLite ledger records plans, task state, leases, evidence, and append-only task events. The ledger is runtime state and must remain outside tracked source or be ignored. Canonical project/agent continuity still belongs under `00_GOVERNANCE/coordination/`.

## 11. Compatibility with V1

V1 §§1–9 and 13–16 remain active unless this document explicitly overrides them. V1 §§10–12 are superseded by this V2 execution model. If an agent encounters conflicting instructions, apply this V2 policy for execution topology and retain all non-conflicting V1 security, continuity, provenance, and evidence requirements.

## 12. Recovery objective

A cold-start agent must reconstruct:

`project → plan → baseline SHA → task → agent → branch/worktree → ownership → changes → verification → evidence → blockers → next action`.

That is the minimum continuity guarantee for parallel-first work.
