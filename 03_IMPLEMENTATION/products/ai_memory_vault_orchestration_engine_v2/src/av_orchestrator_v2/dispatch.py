"""Adapter-driven task dispatch with mandatory worktree and verifier barriers."""
from __future__ import annotations

from dataclasses import dataclass
from pathlib import Path
from typing import Callable, Protocol

from .engine import ClaimedTask, OrchestrationEngine, TaskStatus
from .worktrees import WorktreeManager


@dataclass(frozen=True)
class ExecutionResult:
    commit_sha: str
    summary: str


@dataclass(frozen=True)
class VerificationResult:
    evidence_level: str
    evidence_ref: str


@dataclass(frozen=True)
class DispatchReport:
    task_id: str
    worktree: Path
    commit_sha: str
    status: TaskStatus
    evidence_ref: str
    integration_audit_ref: str


class AgentRuntimeAdapter(Protocol):
    def execute(self, task: ClaimedTask, worktree: Path, heartbeat: Callable[[], float]) -> ExecutionResult: ...


class IndependentVerifier(Protocol):
    verifier_id: str

    def verify(self, task: ClaimedTask, worktree: Path, execution: ExecutionResult,
               audit: dict) -> VerificationResult: ...


class WorkerDispatcher:
    """Claims one task, runs its adapter, audits its lane, and requires independent verification."""

    def __init__(self, engine: OrchestrationEngine, worktrees: WorktreeManager):
        self.engine = engine
        self.worktrees = worktrees

    def dispatch_one(self, worker_id: str, adapter: AgentRuntimeAdapter,
                     verifier: IndependentVerifier) -> DispatchReport | None:
        claim = self.engine.claim(worker_id)
        if claim is None:
            return None
        worktree: Path | None = None
        try:
            worktree = self.worktrees.create(self.engine.plan_id_for_task(claim.task_id), claim.task_id, claim.baseline_sha)
            heartbeat = lambda: self.engine.renew_lease(claim.task_id, worker_id, claim.lease_token)
            execution = adapter.execute(claim, worktree, heartbeat)
            if not isinstance(execution, ExecutionResult):
                raise TypeError("runtime adapter must return ExecutionResult")
            audit = self.worktrees.audit(worktree, claim.baseline_sha, claim.owned_paths)
            if execution.commit_sha != audit["head_sha"]:
                raise ValueError("adapter commit SHA does not match audited worktree HEAD")
            verification = verifier.verify(claim, worktree, execution, audit)
            if not isinstance(verification, VerificationResult):
                raise TypeError("independent verifier must return VerificationResult")
            audit_ref = f"worktree-audit:{audit['head_sha']}"
            self.engine.complete(claim.task_id, worker_id, verified_by=verifier.verifier_id,
                                 evidence_level=verification.evidence_level,
                                 evidence_ref=verification.evidence_ref,
                                 integration_audit_ref=audit_ref,
                                 integration_audit=audit,
                                 lease_token=claim.lease_token)
            return DispatchReport(claim.task_id, worktree, execution.commit_sha, TaskStatus.COMPLETE,
                                  verification.evidence_ref, audit_ref)
        except Exception as exc:
            try:
                self.engine.fail(claim.task_id, worker_id, claim.lease_token, str(exc) or type(exc).__name__)
            except Exception as fail_exc:
                exc.add_note(f"Task failure could not be persisted (lease may have expired): {fail_exc}")
            raise
