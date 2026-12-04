"""Safe Git worktree provisioning; never mutates the canonical main worktree."""
from __future__ import annotations

import re
import subprocess
from pathlib import Path


class WorktreeManager:
    def __init__(self, repository: str | Path, worktrees_root: str | Path):
        self.repository = Path(repository).resolve()
        self.worktrees_root = Path(worktrees_root).resolve()
        if not (self.repository / ".git").exists():
            raise ValueError(f"not a Git repository: {self.repository}")

    @staticmethod
    def _identifier(value: str) -> str:
        if not isinstance(value, str) or not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,63}", value) or value in {".", ".."}:
            raise ValueError(f"unsafe identifier: {value!r}")
        return value

    def _git(self, *args: str) -> str:
        result = subprocess.run(["git", "-C", str(self.repository), *args],
                                check=False, capture_output=True, text=True)
        if result.returncode:
            raise RuntimeError(result.stderr.strip() or f"git {' '.join(args)} failed")
        return result.stdout.strip()

    def create(self, plan_id: str, task_id: str, baseline_sha: str) -> Path:
        plan = self._identifier(plan_id)
        task = self._identifier(task_id)
        if not re.fullmatch(r"[0-9a-fA-F]{40}|[0-9a-fA-F]{64}", baseline_sha or ""):
            raise ValueError("baseline SHA must be a full Git object SHA")
        try:
            self._git("cat-file", "-e", f"{baseline_sha}^{{commit}}")
        except RuntimeError as exc:
            raise ValueError(f"baseline SHA is not an available commit: {baseline_sha}") from exc
        branch = f"orchestrator/{plan}/{task}"
        target = (self.worktrees_root / plan / task).resolve()
        if target != self.worktrees_root / plan / task or target.exists():
            raise ValueError(f"worktree target already exists or escapes root: {target}")
        if self._git("branch", "--list", branch):
            raise ValueError(f"worktree branch already exists: {branch}")
        target.parent.mkdir(parents=True, exist_ok=True)
        result = subprocess.run(["git", "-C", str(self.repository), "worktree", "add", "-b", branch,
                                 str(target), baseline_sha], check=False, capture_output=True, text=True)
        if result.returncode:
            raise RuntimeError(result.stderr.strip() or "git worktree add failed")
        actual = subprocess.run(["git", "-C", str(target), "rev-parse", "HEAD"],
                                check=True, capture_output=True, text=True).stdout.strip()
        if actual.lower() != baseline_sha.lower():
            raise RuntimeError(f"worktree baseline mismatch: expected {baseline_sha}, got {actual}")
        return target

    def audit(self, worktree: str | Path, baseline_sha: str, owned_paths: tuple[str, ...]) -> dict:
        path = Path(worktree).resolve()
        if not path.is_relative_to(self.worktrees_root):
            raise ValueError("worktree is outside the configured worktrees root")

        def run(*args: str) -> str:
            result = subprocess.run(["git", "-C", str(path), *args], check=False,
                                    capture_output=True, text=True)
            if result.returncode:
                raise RuntimeError(result.stderr.strip() or f"git {' '.join(args)} failed")
            return result.stdout.strip()

        if Path(run("rev-parse", "--show-toplevel")).resolve() != path:
            raise ValueError("audit target is not the worktree root")
        common_dir = Path(run("rev-parse", "--git-common-dir"))
        if not common_dir.is_absolute():
            common_dir = (path / common_dir).resolve()
        expected_common = Path(self._git("rev-parse", "--git-common-dir"))
        if not expected_common.is_absolute():
            expected_common = (self.repository / expected_common).resolve()
        if common_dir.resolve() != expected_common.resolve():
            raise ValueError("worktree belongs to a different Git repository")
        run("merge-base", "--is-ancestor", baseline_sha, "HEAD")
        dirty = run("status", "--porcelain", "--untracked-files=all")
        if dirty:
            raise ValueError("worktree contains uncommitted or untracked changes")
        changed = run("diff", "--name-only", f"{baseline_sha}...HEAD").splitlines()
        if not owned_paths and changed:
            raise ValueError("task has no file ownership but changed files")
        scopes = tuple(scope.rstrip("/") for scope in owned_paths)
        outside = [name for name in changed if not any(
            name == scope or name.startswith(scope + "/") for scope in scopes
        )]
        if outside:
            raise ValueError(f"changes outside owned paths: {outside}")
        return {"baseline_sha": baseline_sha, "head_sha": run("rev-parse", "HEAD"),
                "changed_files": changed, "clean": True, "ownership_valid": True}
