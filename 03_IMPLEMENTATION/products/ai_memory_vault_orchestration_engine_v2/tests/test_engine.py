import pytest
from av_orchestrator_v2 import OrchestrationEngine, TaskSpec, TaskStatus


def task(task_id, *, deps=(), paths=(), agent=None):
    return TaskSpec(task_id=task_id, title=task_id, agent=agent or f"agent-{task_id}",
                    description=f"Implement {task_id}", dependencies=tuple(deps), owned_paths=tuple(paths))


def audit_report(baseline_sha="a" * 40, head_sha="b" * 40, *, clean=True, ownership_valid=True, changed_files=()):
    return {"baseline_sha": baseline_sha, "head_sha": head_sha, "clean": clean,
            "ownership_valid": ownership_valid, "changed_files": list(changed_files)}


def test_plan_rejects_dependency_cycles(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    with pytest.raises(ValueError, match="cycle"):
        engine.register_plan("a" * 40, [task("a", deps=("b",)), task("b", deps=("a",))])


def test_independent_tasks_can_be_claimed_concurrently(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a", paths=("src/a.py",)), task("b", paths=("src/b.py",))])
    a, b = engine.claim("worker-a"), engine.claim("worker-b")
    assert {a.task_id, b.task_id} == {"a", "b"}


def test_overlapping_file_ownership_blocks_second_claim(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a", paths=("src/",)), task("b", paths=("src/api.py",))])
    assert engine.claim("worker-a").task_id == "a"
    assert engine.claim("worker-b") is None


def test_dependencies_require_verified_completion(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a"), task("b", deps=("a",))])
    claimed = engine.claim("worker-a")
    engine.complete("a", "worker-a", verified_by="qa-agent", evidence_level="TEST_VERIFIED",
                    evidence_ref="pytest:ok", integration_audit_ref="worktree-audit:" + "b" * 40, integration_audit=audit_report(), lease_token=claimed.lease_token)
    assert engine.claim("worker-b").task_id == "b"


def test_completion_without_verification_is_not_a_barrier_pass(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a"), task("b", deps=("a",))])
    claimed = engine.claim("worker-a")
    with pytest.raises(ValueError, match="evidence"):
        engine.complete("a", "worker-a", verified_by="qa-agent", evidence_level="CLAIMED_ONLY",
                        evidence_ref="", integration_audit_ref="", integration_audit=audit_report(), lease_token=claimed.lease_token)


def test_claimed_task_requires_matching_owner_to_complete(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a")])
    claimed = engine.claim("worker-a")
    with pytest.raises(PermissionError):
        engine.complete("a", "worker-b", verified_by="qa-agent", evidence_level="TEST_VERIFIED",
                        evidence_ref="pytest:ok", integration_audit_ref="audit:ok", integration_audit=audit_report(), lease_token=claimed.lease_token)


def test_recovery_releases_expired_lease_without_erasing_history(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db", lease_seconds=0)
    engine.register_plan("a" * 40, [task("a")])
    engine.claim("worker-a")
    assert engine.recover_expired_leases() == ["a"]
    assert engine.status("a").status == TaskStatus.PENDING
    assert len(engine.events("a")) >= 3


def test_path_traversal_is_rejected(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    with pytest.raises(ValueError, match="unsafe path"):
        engine.register_plan("a" * 40, [task("a", paths=("../secrets.txt",))])


def test_implementer_cannot_self_verify(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a")])
    claimed = engine.claim("worker-a")
    with pytest.raises(ValueError, match="independent verifier"):
        engine.complete("a", "worker-a", verified_by="worker-a", evidence_level="TEST_VERIFIED",
                        evidence_ref="pytest:ok", integration_audit_ref="audit:ok", integration_audit=audit_report(), lease_token=claimed.lease_token)


def test_barrier_opens_only_when_every_task_is_verified(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a"), task("b")])
    assert engine.barrier_ready() is False
    first = engine.claim("worker-a")
    engine.complete(first.task_id, "worker-a", verified_by="qa-a", evidence_level="TEST_VERIFIED",
                    evidence_ref="pytest:a", integration_audit_ref="worktree-audit:" + "b" * 40, integration_audit=audit_report(), lease_token=first.lease_token)
    assert engine.barrier_ready() is False
    second = engine.claim("worker-b")
    engine.complete(second.task_id, "worker-b", verified_by="qa-b", evidence_level="CI_VERIFIED",
                    evidence_ref="ci:run-2", integration_audit_ref="worktree-audit:" + "b" * 40, integration_audit=audit_report(), lease_token=second.lease_token)
    assert engine.barrier_ready() is True


def test_unknown_dependency_is_rejected(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    with pytest.raises(ValueError, match="unknown dependencies"):
        engine.register_plan("a" * 40, [task("a", deps=("missing",))])


def test_concurrent_claims_never_assign_same_task_twice(tmp_path):
    from concurrent.futures import ThreadPoolExecutor
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a"), task("b")])
    with ThreadPoolExecutor(max_workers=2) as pool:
        claims = list(pool.map(engine.claim, ["worker-a", "worker-b"]))
    assert all(claim is not None for claim in claims)
    assert len({claim.task_id for claim in claims}) == 2


def test_failed_task_requires_explicit_retry(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a")])
    claimed = engine.claim("worker-a")
    engine.fail("a", "worker-a", claimed.lease_token, "agent crashed")
    assert engine.status("a").status == TaskStatus.FAILED
    assert engine.claim("worker-b") is None
    engine.retry("a", authorized_by="orchestrator-owner")
    assert engine.claim("worker-b").task_id == "a"


def test_lease_can_be_renewed_only_by_current_worker(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db", lease_seconds=60)
    engine.register_plan("a" * 40, [task("a")])
    claimed = engine.claim("worker-a")
    expiry = engine.renew_lease("a", "worker-a", claimed.lease_token, extension_seconds=120)
    assert expiry > claimed.lease_expires_at
    with pytest.raises(PermissionError, match="mismatch"):
        engine.renew_lease("a", "worker-b", claimed.lease_token, extension_seconds=120)


def test_completion_rejects_audit_report_from_wrong_baseline(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a")])
    claimed = engine.claim("worker-a")
    with pytest.raises(ValueError, match="audit report"):
        engine.complete("a", "worker-a", verified_by="qa-agent", evidence_level="TEST_VERIFIED",
                        evidence_ref="pytest:ok", integration_audit_ref="worktree-audit:" + "b" * 40,
                        integration_audit=audit_report(baseline_sha="c" * 40), lease_token=claimed.lease_token)


def test_completion_rejects_dirty_or_unowned_audit_report(tmp_path):
    engine = OrchestrationEngine(tmp_path / "ledger.db")
    engine.register_plan("a" * 40, [task("a")])
    claimed = engine.claim("worker-a")
    with pytest.raises(ValueError, match="audit report"):
        engine.complete("a", "worker-a", verified_by="qa-agent", evidence_level="TEST_VERIFIED",
                        evidence_ref="pytest:ok", integration_audit_ref="worktree-audit:" + "b" * 40,
                        integration_audit=audit_report(clean=False), lease_token=claimed.lease_token)
