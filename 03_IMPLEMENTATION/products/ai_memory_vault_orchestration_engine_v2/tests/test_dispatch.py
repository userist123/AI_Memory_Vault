import subprocess
import pytest
from av_orchestrator_v2 import OrchestrationEngine, TaskSpec, TaskStatus
from av_orchestrator_v2.dispatch import WorkerDispatcher, ExecutionResult, VerificationResult
from av_orchestrator_v2.worktrees import WorktreeManager


class FakeAdapter:
    def execute(self, task, worktree, heartbeat):
        heartbeat()
        target = worktree / "src" / "worker.py"
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_text("result = 'implemented'\n")
        subprocess.run(["git", "-C", str(worktree), "add", "src/worker.py"], check=True)
        subprocess.run(["git", "-C", str(worktree), "commit", "-m", "implement task"], check=True, capture_output=True)
        sha = subprocess.run(["git", "-C", str(worktree), "rev-parse", "HEAD"],
                             check=True, capture_output=True, text=True).stdout.strip()
        return ExecutionResult(commit_sha=sha, summary="implemented and committed")


class FakeVerifier:
    verifier_id = "independent-qa"

    def verify(self, task, worktree, execution, audit):
        assert audit["ownership_valid"] is True
        return VerificationResult("TEST_VERIFIED", "pytest:unit-suite-passed")


def make_repo(tmp_path):
    root = tmp_path / "repo"
    root.mkdir()
    subprocess.run(["git", "init", str(root)], check=True, capture_output=True)
    subprocess.run(["git", "-C", str(root), "config", "user.email", "test@example.com"], check=True)
    subprocess.run(["git", "-C", str(root), "config", "user.name", "Test"], check=True)
    (root / "README.md").write_text("baseline\n")
    subprocess.run(["git", "-C", str(root), "add", "README.md"], check=True)
    subprocess.run(["git", "-C", str(root), "commit", "-m", "baseline"], check=True, capture_output=True)
    sha = subprocess.run(["git", "-C", str(root), "rev-parse", "HEAD"],
                         check=True, capture_output=True, text=True).stdout.strip()
    return root, sha


def test_dispatch_runs_worker_audits_and_independently_verifies(tmp_path):
    root, baseline = make_repo(tmp_path)
    engine = OrchestrationEngine(tmp_path / "ledger.sqlite3")
    engine.register_plan(baseline, [TaskSpec("task-a", "Task A", "backend", "Implement A", (), ("src/",))],
                         plan_id="dispatch-plan")
    dispatcher = WorkerDispatcher(engine, WorktreeManager(root, tmp_path / "lanes"))
    report = dispatcher.dispatch_one("worker-a", FakeAdapter(), FakeVerifier())
    assert report.task_id == "task-a"
    assert report.status == TaskStatus.COMPLETE
    assert engine.barrier_ready("dispatch-plan") is True


def test_dispatch_failure_marks_task_failed_without_deleting_worktree(tmp_path):
    root, baseline = make_repo(tmp_path)
    engine = OrchestrationEngine(tmp_path / "ledger.sqlite3")
    engine.register_plan(baseline, [TaskSpec("task-a", "Task A", "backend", "Implement A", (), ("src/",))],
                         plan_id="dispatch-plan")
    dispatcher = WorkerDispatcher(engine, WorktreeManager(root, tmp_path / "lanes"))

    class BrokenAdapter:
        def execute(self, task, worktree, heartbeat):
            raise RuntimeError("worker failed")

    with pytest.raises(RuntimeError, match="worker failed"):
        dispatcher.dispatch_one("worker-a", BrokenAdapter(), FakeVerifier())
    assert engine.status("task-a").status == TaskStatus.FAILED
    assert (tmp_path / "lanes" / "dispatch-plan" / "task-a").exists()
