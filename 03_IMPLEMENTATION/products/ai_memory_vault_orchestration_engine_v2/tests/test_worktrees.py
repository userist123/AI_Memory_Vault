import subprocess
import pytest
from av_orchestrator_v2.worktrees import WorktreeManager


def git(path, *args):
    return subprocess.run(["git", "-C", str(path), *args], check=True, text=True, capture_output=True).stdout.strip()


def repo(tmp_path):
    root = tmp_path / "repo"
    root.mkdir()
    subprocess.run(["git", "init", str(root)], check=True, text=True, capture_output=True)
    git(root, "config", "user.email", "test@example.com")
    git(root, "config", "user.name", "Test")
    (root / "README.md").write_text("baseline\n")
    git(root, "add", "README.md")
    git(root, "commit", "-m", "baseline")
    return root, git(root, "rev-parse", "HEAD")


def test_create_isolated_worktree_from_exact_baseline(tmp_path):
    root, baseline = repo(tmp_path)
    manager = WorktreeManager(root, tmp_path / "lanes")
    path = manager.create("plan-1", "task-a", baseline)
    assert path.exists()
    assert git(path, "rev-parse", "HEAD") == baseline
    assert git(path, "branch", "--show-current") == "orchestrator/plan-1/task-a"


def test_rejects_non_commit_baseline(tmp_path):
    root, _ = repo(tmp_path)
    manager = WorktreeManager(root, tmp_path / "lanes")
    with pytest.raises(ValueError, match="baseline SHA"):
        manager.create("plan-1", "task-a", "not-a-commit")


def test_rejects_path_escape_identifiers(tmp_path):
    root, baseline = repo(tmp_path)
    manager = WorktreeManager(root, tmp_path / "lanes")
    with pytest.raises(ValueError, match="identifier"):
        manager.create("../outside", "task-a", baseline)


def test_audit_rejects_changes_outside_owned_scope(tmp_path):
    root, baseline = repo(tmp_path)
    manager = WorktreeManager(root, tmp_path / "lanes")
    path = manager.create("plan-1", "task-a", baseline)
    (path / "src").mkdir()
    (path / "src" / "a.py").write_text("owned = True\n")
    (path / "secret.txt").write_text("not owned\n")
    subprocess.run(["git", "-C", str(path), "add", "src/a.py", "secret.txt"], check=True)
    subprocess.run(["git", "-C", str(path), "commit", "-m", "change"], check=True, capture_output=True)
    with pytest.raises(ValueError, match="outside owned paths"):
        manager.audit(path, baseline, ("src/",))


def test_audit_accepts_clean_changes_inside_owned_scope(tmp_path):
    root, baseline = repo(tmp_path)
    manager = WorktreeManager(root, tmp_path / "lanes")
    path = manager.create("plan-1", "task-a", baseline)
    (path / "src").mkdir()
    (path / "src" / "a.py").write_text("owned = True\n")
    subprocess.run(["git", "-C", str(path), "add", "src/a.py"], check=True)
    subprocess.run(["git", "-C", str(path), "commit", "-m", "change"], check=True, capture_output=True)
    report = manager.audit(path, baseline, ("src/",))
    assert report["clean"] is True
    assert report["changed_files"] == ["src/a.py"]


def test_audit_rejects_uncommitted_worktree_changes(tmp_path):
    root, baseline = repo(tmp_path)
    manager = WorktreeManager(root, tmp_path / "lanes")
    path = manager.create("plan-1", "task-a", baseline)
    (path / "src").mkdir()
    (path / "src" / "a.py").write_text("uncommitted = True\n")
    with pytest.raises(ValueError, match="uncommitted"):
        manager.audit(path, baseline, ("src/",))
