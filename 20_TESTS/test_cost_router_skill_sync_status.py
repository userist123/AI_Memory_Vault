"""skill_sync.sync(): status semantics and failure isolation, with a fake git (no network, no real repository)."""
from __future__ import annotations

import hashlib
import importlib.util
import json
from pathlib import Path

import pytest

SKILL = Path(__file__).resolve().parents[1] / ".claude" / "skills" / "cost-router"
spec = importlib.util.spec_from_file_location("skill_sync_status_t", SKILL / "lib" / "skill_sync.py")
ss = importlib.util.module_from_spec(spec)
spec.loader.exec_module(ss)

TIP = "c" * 40


def _oid(data: bytes) -> str:
    return hashlib.sha1(b"blob %d\0" % len(data) + data).hexdigest()


class FakeGit:
    """Serves ls-tree / fetch / cat-file for skills {name: {rel: bytes}}; `broken` skills fail at cat-file."""

    def __init__(self, skills, broken=()):
        self.skills, self.broken, self.calls = skills, set(broken), []
        self.blobs = {_oid(d): (n, d) for n, files in skills.items() for d in files.values()}

    def __call__(self, repo, args, timeout, lazy=True):
        self.calls.append((list(args), lazy))
        cmd = [a for a in args if a in ("ls-tree", "fetch", "cat-file", "merge-base")][0]
        if cmd == "merge-base":  # the C2 rollback guard (--is-ancestor): every earlier commit counts as an ancestor
            return b""
        if cmd == "ls-tree":
            root = args[-1]
            name = root.rsplit("/", 1)[-1]
            if not root.startswith(".claude/skills/") or name not in self.skills:
                return b""
            return b"".join(f"100644 blob {_oid(d)}\t{root}/{rel}".encode() + b"\0"
                            for rel, d in self.skills[name].items())
        if cmd == "fetch":
            return b""
        oid = args[-1]
        owner, data = self.blobs[oid]
        if owner in self.broken:
            raise ss.SyncError("git cat-file failed: bad file")
        return data


def _home(tmp_path, names):
    for n in names:
        d = tmp_path / ".claude" / "skills" / n
        d.mkdir(parents=True)
        (d / "SKILL.md").write_text("local " + n + "\n", encoding="utf-8")
    return tmp_path


def _manifest(home):
    return json.loads((home / ".claude" / ss.MANIFEST).read_text(encoding="utf-8"))


def _log(home):
    return (home / ".claude" / ss.LOG).read_text(encoding="utf-8")


def _skills(names):
    return {n: {"SKILL.md": f"main {n}\n".encode()} for n in names}


def test_all_ok_is_ok(tmp_path, monkeypatch):
    home = _home(tmp_path, ["a", "b"])
    monkeypatch.setattr(ss, "_git", FakeGit(_skills("ab")))
    r = ss.sync(home, tmp_path / "repo", TIP)
    assert r["status"] == "ok" and r["errors"] == 0 and r["failed"] == [] and r["skills"] == ["a", "b"]
    assert "failed=" not in _log(home)


def test_one_failed_skill_is_partial_not_ok(tmp_path, monkeypatch):
    home = _home(tmp_path, ["a", "b"])
    monkeypatch.setattr(ss, "_git", FakeGit(_skills("ab"), broken=["b"]))
    r = ss.sync(home, tmp_path / "repo", TIP)
    assert r["status"] == "partial" and r["errors"] == 1 and r["failed"] == ["b"] and r["skills"] == ["a"]
    assert "status=partial" in _log(home) and "failed=b" in _log(home)
    assert (home / ".claude/skills/a/SKILL.md").read_text(encoding="utf-8") == "main a\n"


def test_all_failed_is_error(tmp_path, monkeypatch):
    home = _home(tmp_path, ["a", "b"])
    monkeypatch.setattr(ss, "_git", FakeGit(_skills("ab"), broken=["a", "b"]))
    r = ss.sync(home, tmp_path / "repo", TIP)
    assert r["status"] == "error" and r["errors"] == 2 and r["failed"] == ["a", "b"] and r["skills"] == []
    assert "status=error" in _log(home)


def test_failed_skill_leaves_manifest_entry_and_files_untouched(tmp_path, monkeypatch):
    home = _home(tmp_path, ["a", "b"])
    monkeypatch.setattr(ss, "_git", FakeGit(_skills("ab")))
    ss.sync(home, tmp_path / "repo", TIP)  # first run writes both
    before = _manifest(home)["skills"]["b"]
    local_before = (home / ".claude/skills/b/SKILL.md").read_bytes()
    newer = _skills("ab")
    newer["b"]["SKILL.md"] = b"main b v2\n"
    monkeypatch.setattr(ss, "_git", FakeGit(newer, broken=["b"]))
    r = ss.sync(home, tmp_path / "repo", "d" * 40)
    assert r["status"] == "partial" and r["failed"] == ["b"]
    assert _manifest(home)["skills"]["b"] == before
    assert (home / ".claude/skills/b/SKILL.md").read_bytes() == local_before


def test_timeout_stays_timeout(tmp_path, monkeypatch):
    home = _home(tmp_path, ["a"])
    monkeypatch.setattr(ss, "_git", FakeGit(_skills("a")))
    r = ss.sync(home, tmp_path / "repo", TIP, seconds=0.0)
    assert r["status"] == "timeout" and r["skills"] == []


def test_blob_fetch_uses_noop_negotiation_and_no_lazy_cat_file(tmp_path, monkeypatch):
    """Regression for 'fatal: bad revision <oid>' / 'did not send all necessary objects' (reproduced against
    GitHub): a bare-blob fetch with the default negotiation fails, the lazy-fetch form (noop negotiation) works."""
    home = _home(tmp_path, ["a"])
    fake = FakeGit(_skills("a"))
    monkeypatch.setattr(ss, "_git", fake)
    ss.sync(home, tmp_path / "repo", TIP)
    fetch = [c for c, _ in fake.calls if "fetch" in c][0]
    assert "fetch.negotiationAlgorithm=noop" in fetch and "--filter=blob:none" in fetch
    assert all(lazy is False for c, lazy in fake.calls if "cat-file" in c)


class _Clock:
    """Stand-in for the `time` module inside skill_sync: git calls advance it, nothing really sleeps."""

    def __init__(self):
        self.t = 0.0

    def monotonic(self):
        return self.t

    def __getattr__(self, name):
        import time
        return getattr(time, name)


class SlowGit(FakeGit):
    """Every blob fetch burns `cost` seconds of the fake clock (the observed 'status=timeout' situation)."""

    def __init__(self, skills, clock, cost=4.0, **kw):
        super().__init__(skills, **kw)
        self.clock, self.cost = clock, cost

    def __call__(self, repo, args, timeout, lazy=True):
        if "fetch" in args:
            self.clock.t += self.cost
        return super().__call__(repo, args, timeout, lazy)


def test_timeout_run_is_resumable_run_two_continues_where_run_one_stopped(tmp_path, monkeypatch):
    home = _home(tmp_path, ["a", "b", "c", "d"])
    clock = _Clock()
    monkeypatch.setattr(ss, "time", clock)
    monkeypatch.setattr(ss, "_git", SlowGit(_skills("abcd"), clock))
    r1 = ss.sync(home, tmp_path / "repo", TIP, seconds=10.0)
    assert r1["status"] == "timeout" and r1["skills"] == ["a", "b", "c"]
    assert not (home / ".claude/skills/d/.x").exists()
    assert (home / ".claude/skills/d/SKILL.md").read_text(encoding="utf-8") == "local d\n"
    m = _manifest(home)["skills"]
    assert [m[n].get("tip") for n in "abc"] == [TIP] * 3 and "d" not in m
    clock.t = 0.0
    r2 = ss.sync(home, tmp_path / "repo", TIP, seconds=10.0)
    assert r2["skills"][0] == "d", "the skill that was never synced must go first"
    assert (home / ".claude/skills/d/SKILL.md").read_text(encoding="utf-8") == "main d\n"
    assert _manifest(home)["skills"]["d"]["tip"] == TIP


def test_stale_tip_skills_go_before_current_ones(tmp_path, monkeypatch):
    home = _home(tmp_path, ["a", "b", "c"])
    monkeypatch.setattr(ss, "_git", FakeGit(_skills("abc")))
    ss.sync(home, tmp_path / "repo", TIP)
    m = _manifest(home)
    m["skills"]["b"]["tip"] = "e" * 40  # b was last synced at an older tip
    (home / ".claude" / ss.MANIFEST).write_text(json.dumps(m), encoding="utf-8")
    r = ss.sync(home, tmp_path / "repo", TIP)
    assert r["skills"] == ["b", "a", "c"]
    assert _manifest(home)["skills"]["b"]["tip"] == TIP


def test_failed_skill_does_not_starve_the_others_next_run(tmp_path, monkeypatch):
    home = _home(tmp_path, ["a", "b", "c"])
    monkeypatch.setattr(ss, "_git", FakeGit(_skills("abc"), broken=["a"]))
    r1 = ss.sync(home, tmp_path / "repo", TIP)
    assert r1["failed"] == ["a"] and r1["skills"] == ["b", "c"]
    m = _manifest(home)
    m["skills"]["c"]["tip"] = "e" * 40
    (home / ".claude" / ss.MANIFEST).write_text(json.dumps(m), encoding="utf-8")
    r2 = ss.sync(home, tmp_path / "repo", TIP)
    assert r2["skills"][0] == "c"


class _CutOffGit(FakeGit):
    """A fetch needs `cost` seconds; with a smaller timeout it burns that timeout and fails (a real git cut-off)."""

    def __init__(self, skills, clock, cost=4.0, **kw):
        super().__init__(skills, **kw)
        self.clock, self.cost = clock, cost

    def __call__(self, repo, args, timeout, lazy=True):
        if "fetch" in args:
            if timeout < self.cost:
                self.clock.t += timeout
                raise ss.SyncError("git fetch timed out")
            self.clock.t += self.cost
        return super().__call__(repo, args, timeout, lazy)


def test_budget_cut_off_fetch_is_not_a_failure_and_every_skill_reaches_the_tip(tmp_path, monkeypatch):
    names = "abcde"
    home = _home(tmp_path, list(names))
    clock = _Clock()
    monkeypatch.setattr(ss, "time", clock)
    monkeypatch.setattr(ss, "_git", _CutOffGit(_skills(names), clock))
    for _ in range(5):
        clock.t = 0.0
        r = ss.sync(home, tmp_path / "repo", TIP, seconds=10.0)
        assert r["failed"] == [] and not _manifest(home).get("failed")
        m = _manifest(home)["skills"]
        if all(m.get(n, {}).get("tip") == TIP for n in names):
            break
    assert all(_manifest(home)["skills"][n]["tip"] == TIP for n in names)


class _PerSkillCostGit(FakeGit):
    """A fetch costs costs[owner] seconds (owner = skill of the fetched blobs); a smaller timeout burns and fails."""

    def __init__(self, skills, clock, costs):
        super().__init__(skills)
        self.clock, self.costs = clock, costs

    def __call__(self, repo, args, timeout, lazy=True):
        if "fetch" in args:
            owners = {self.blobs[a][0] for a in args if a in self.blobs}
            cost = sum(self.costs.get(o, 1.0) for o in owners)
            if timeout < cost:
                self.clock.t += timeout
                raise ss.SyncError("git fetch timed out")
            self.clock.t += cost
        return super().__call__(repo, args, timeout, lazy)


def test_oversized_skill_does_not_block_the_skills_after_it(tmp_path, monkeypatch):
    names = "abcde"
    home = _home(tmp_path, list(names))
    clock = _Clock()
    monkeypatch.setattr(ss, "time", clock)
    monkeypatch.setattr(ss, "_git", _PerSkillCostGit(_skills(names), clock, {"a": 15.0}))
    for _ in range(3):
        clock.t = 0.0
        ss.sync(home, tmp_path / "repo", TIP, seconds=12.0)
    m = _manifest(home)
    assert all(m["skills"][n]["tip"] == TIP for n in "bcde")
    assert m["failed"].get("a") == TIP and "a" not in m.get("cutoff", {})
    assert "does not fit in the 12 s budget" in _log(home)


def test_cut_off_skill_resumes_first_and_is_not_failed(tmp_path, monkeypatch):
    names = "abcde"
    home = _home(tmp_path, list(names))
    clock = _Clock()
    monkeypatch.setattr(ss, "time", clock)
    monkeypatch.setattr(ss, "_git", _PerSkillCostGit(_skills(names), clock, {n: 4.0 for n in names}))
    clock.t = 0.0
    r = ss.sync(home, tmp_path / "repo", TIP, seconds=10.0)
    assert r["status"] == "timeout" and r["failed"] == []
    m = _manifest(home)
    assert m["cutoff"] == {"c": TIP} and not m["failed"]
    assert ss._order(list(names), m, TIP)[0] == "c"


def test_short_budget_never_marks_failed(tmp_path, monkeypatch):
    home = _home(tmp_path, ["a"])
    clock = _Clock()
    monkeypatch.setattr(ss, "time", clock)
    monkeypatch.setattr(ss, "_git", _PerSkillCostGit(_skills("a"), clock, {"a": 6.0}))
    clock.t = 0.0
    r = ss.sync(home, tmp_path / "repo", TIP, seconds=5.0)
    m = _manifest(home)
    assert r["failed"] == [] and not m["failed"] and m["cutoff"] == {"a": TIP}


class _DivergedGit(FakeGit):
    """The manifest commit is NOT an ancestor of the tip; `same_trees` says whether the skill trees still match."""

    def __init__(self, skills, same_trees):
        super().__init__(skills)
        self.same_trees = same_trees

    def __call__(self, repo, args, timeout, lazy=True):
        if "merge-base" in args:
            self.calls.append((list(args), lazy))
            raise ss.SyncError("git merge-base failed: ")
        if "diff-tree" in args:
            self.calls.append((list(args), lazy))
            assert "--quiet" in args and ".claude/skills" in args and ".agents/skills" in args
            assert "--no-textconv" in args and "--no-ext-diff" in args
            if not self.same_trees:
                raise ss.SyncError("git diff failed: ")
            return b""
        return super().__call__(repo, args, timeout, lazy)


def _diverged_home(tmp_path):
    home = _home(tmp_path, ["alpha"])
    (home / ".claude" / ss.MANIFEST).write_text(json.dumps({"schema": 1, "commit": "d" * 40, "skills": {}}),
                                               encoding="utf-8")
    return home


def test_manifest_commit_not_an_ancestor_but_identical_skill_trees_is_rebased_and_synced(tmp_path, monkeypatch):
    home = _diverged_home(tmp_path)
    git = _DivergedGit(_skills(["alpha"]), same_trees=True)
    monkeypatch.setattr(ss, "_git", git)
    out = ss.sync(home, tmp_path / "repo", TIP, 20.0)
    assert out["status"] == "ok" and out["skills"] == ["alpha"]
    assert _manifest(home)["commit"] == TIP
    assert "skills-rebased" in _log(home) and "skills-rollback-refused" not in _log(home)


def test_rebase_records_the_new_commit_even_when_no_skill_is_installed(tmp_path, monkeypatch):
    home = _diverged_home(tmp_path)
    for p in (home / ".claude" / "skills" / "alpha").iterdir():
        p.unlink()
    (home / ".claude" / "skills" / "alpha").rmdir()
    monkeypatch.setattr(ss, "_git", _DivergedGit(_skills(["alpha"]), same_trees=True))
    out = ss.sync(home, tmp_path / "repo", TIP, 20.0)
    assert out["status"] == "ok" and _manifest(home)["commit"] == TIP and "skills-rebased" in _log(home)


def test_manifest_commit_not_an_ancestor_and_different_skill_trees_is_still_refused(tmp_path, monkeypatch):
    home = _diverged_home(tmp_path)
    monkeypatch.setattr(ss, "_git", _DivergedGit(_skills(["alpha"]), same_trees=False))
    out = ss.sync(home, tmp_path / "repo", TIP, 20.0)
    assert out["status"] == "rollback-refused" and out["skills"] == []
    assert _manifest(home)["commit"] == "d" * 40
    assert (home / ".claude" / "skills" / "alpha" / "SKILL.md").read_text(encoding="utf-8") == "local alpha\n"
    assert "skills-rollback-refused" in _log(home) and "skills-rebased" not in _log(home)


@pytest.mark.parametrize("bad", ["--output=pwned.txt", "HEAD", "main", "D" * 40, 12345, ["x"], {"a": 1}])
def test_a_tampered_manifest_commit_is_refused_without_any_diff(tmp_path, monkeypatch, bad):
    home = _home(tmp_path, ["alpha"])
    (home / ".claude" / ss.MANIFEST).write_text(json.dumps({"schema": 1, "commit": bad, "skills": {}}), encoding="utf-8")
    git = _DivergedGit(_skills(["alpha"]), same_trees=True)
    monkeypatch.setattr(ss, "_git", git)
    out = ss.sync(home, tmp_path / "repo", TIP, 20.0)
    assert out["status"] == "rollback-refused" and out["skills"] == []
    assert not any("diff-tree" in c[0] for c in git.calls)
    assert not (tmp_path / "pwned.txt").exists()
    assert "skills-rollback-refused" in _log(home)
