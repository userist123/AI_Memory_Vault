"""cost-router follows the vault's main (A) and the other installed skills are synced from it (B).

A local git repository stands in for GitHub (passed to update() directly; the hook has no URL override), so
everything runs offline through the real path: fetch of main's tip -> pin read AT THAT COMMIT -> seq and ancestry
checks -> fetch_verified of the pinned commit -> the installed `install.py --self-update`; then the skill sync.
"""
from __future__ import annotations

import copy
import importlib.util
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import cost_router_signing as sg  # noqa: E402
from cost_router_start import run as run_program  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
INSTALL = SKILL / "install.py"
FILES = (".claude/skills/cost-router", ".claude/agents",
         "03_IMPLEMENTATION/packages/routing/claude_model_router.py", "04_CONFIG/claude_model_routing.json")
PIN_REL = ".claude/skills/cost-router/release_pin.json"
GIT = ["-c", "user.name=t", "-c", "user.email=t@t"]

pytestmark = pytest.mark.skipif(shutil.which("git") is None, reason="git not installed")


@pytest.fixture(autouse=True)
def _hermetic(monkeypatch):
    for k in ("COST_ROUTER_NO_SELF_INSTALL", "COST_ROUTER_OFF"):
        monkeypatch.delenv(k, raising=False)
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")


def _load(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


RP = _load("rp_follow", SKILL / "lib" / "release_pin.py")
RS = sg.load_sig("rs_follow")


class World:
    def __init__(self, tmp: Path, installed_seq: int = 1):
        self.tmp, self.origin, self.home = tmp, tmp / "origin", tmp / "home"
        self.n = 0
        self.t = 1_000_000.0
        for rel in FILES:
            src, dst = ROOT / rel, self.origin / rel
            dst.parent.mkdir(parents=True, exist_ok=True)
            if src.is_dir():
                shutil.copytree(src, dst, ignore=shutil.ignore_patterns("__pycache__"))
            else:
                shutil.copy2(src, dst)
        self.git("init", "-q", "-b", "main")
        self.git("config", "uploadpack.allowAnySHA1InWant", "true")
        self.git("config", "uploadpack.allowFilter", "true")
        self.put(".claude/skills/foo/SKILL.md", "foo v1\n")
        self.put(".claude/skills/foo/sub/a.txt", "a v1\n")
        self.put(".agents/skills/bar/SKILL.md", "bar v1\n")
        self.put(".claude/skills/baz/SKILL.md", "baz v1\n")
        self.git(*GIT, "add", "-A")
        self.git(*GIT, "commit", "-q", "-m", "v1")
        self.v1 = self.git("rev-parse", "HEAD")
        self.write_pin(self.v1, installed_seq)
        self.install()

    def copy(self, tmp: Path) -> "World":
        """A world like this one in another place. Its repository is copied: to build one takes far longer."""
        other = copy.copy(self)
        other.tmp, other.origin, other.home = tmp, tmp / "origin", tmp / "home"
        shutil.copytree(self.origin, other.origin, symlinks=True)
        other.install()
        return other

    def install(self):
        pin = self.tmp / "pin1.json"
        pin.write_bytes((self.origin / PIN_REL).read_bytes())
        r = run_program([sys.executable, str(INSTALL), "--home", str(self.home), "--release-pin", str(pin),
                         "--source-ref", self.v1], env=self.env(), capture_output=True, text=True, timeout=90)
        assert r.returncode == 0, r.stderr
        # signed release gate: a throwaway key, outside the origin clone and the skills tree, anchored in the home
        self.key, pub = sg.make_key(self.tmp / "keys")
        sg.write_anchor(self.home, sg.anchor_line(pub))

    def env(self):
        return dict(os.environ, HOME=str(self.home), USERPROFILE=str(self.home))

    def git(self, *args):
        return subprocess.run(["git", "-C", str(self.origin), *args], check=True, capture_output=True,
                              text=True).stdout.strip()

    def put(self, rel: str, text: str | bytes):
        p = self.origin / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(text if isinstance(text, bytes) else text.encode("utf-8"))

    def write_pin(self, commit: str, seq: int, mutate=None):
        pin = RP.generate(self.origin, commit, seq)
        if mutate:
            mutate(pin)
            pin["files_sha256"] = RP.files_digest(pin["files"])
        (self.origin / PIN_REL).write_text(json.dumps(pin, indent=2, sort_keys=True) + "\n", encoding="utf-8")

    def release(self, seq: int, mutate=None, sign: bool = True) -> str:
        """A change to the skill on main, then its pin (a separate commit, like the real procedure), then the signed
        tag rel/<seq> built by the release helper (lib/release_sig.py sign)."""
        self.n += 1
        p = self.origin / ".claude/skills/cost-router/SKILL.md"
        p.write_bytes(p.read_bytes() + f"\n<!-- follow {self.n} -->\n".encode())
        # `-a` would drop index-only entries (the symlink test): stage exactly the two release files instead
        self.git(*GIT, "add", ".claude/skills/cost-router/SKILL.md")
        self.git(*GIT, "commit", "-q", "-m", f"release {self.n}")
        sha = self.git("rev-parse", "HEAD")
        self.write_pin(sha, seq, mutate)
        self.git(*GIT, "add", PIN_REL)
        self.git(*GIT, "commit", "-q", "-m", f"pin {seq}")
        if sign:
            RS.sign_release(self.key, self.origin, seq)
        return sha

    def commit_files(self, msg="change"):
        self.git(*GIT, "add", "-A")
        self.git(*GIT, "commit", "-q", "-m", msg)

    def install_skill(self, name: str, files: dict[str, str]):
        for rel, text in files.items():
            p = self.home / ".claude" / "skills" / name / rel
            p.parent.mkdir(parents=True, exist_ok=True)
            p.write_text(text, encoding="utf-8", newline="")

    def hook(self):
        return _load(f"hook_follow_{abs(hash(str(self.home)))}",
                     self.home / ".claude" / "skills" / "cost-router" / "hook_self_update.py")

    def update(self, mod=None) -> tuple[str, object]:
        mod = mod or self.hook()
        self.t += 7200
        return mod.update(self.home, now=self.t, url=self.origin.as_uri()), mod

    def installed(self, rel="SKILL.md") -> str:
        return (self.home / ".claude" / "skills" / "cost-router" / rel).read_text(encoding="utf-8")

    def sk(self, name, rel) -> Path:
        return self.home / ".claude" / "skills" / name / rel

    def log(self) -> str:
        p = self.home / ".claude" / "cost-router.skill-sync.log"
        return p.read_text(encoding="utf-8") if p.exists() else ""


@pytest.fixture(scope="session")
def first_world(tmp_path_factory):
    return World(tmp_path_factory.mktemp("first_world"))


@pytest.fixture()
def w(tmp_path, first_world):
    return first_world.copy(tmp_path)


# ---- A: follow main -----------------------------------------------------------------------------------------------

def test_a_higher_seq_on_main_updates(w):
    v2 = w.release(2)
    res, mod = w.update()
    assert res == "updated" and mod.LAST_FOLLOW == "followed"
    assert "<!-- follow 1 -->" in w.installed()
    assert w.installed("VERSION").splitlines()[0] == v2
    assert json.loads(w.installed("release_pin.json"))["seq"] == 2


class _Clock:
    def __init__(self):
        self.t = 0.0

    def monotonic(self):
        return self.t

    def __getattr__(self, name):  # everything else (time.time, sleep, ...) is the real module
        return getattr(time, name)


def test_a_slow_git_stays_inside_the_budget_and_skips_the_fallback(w, monkeypatch):
    w.release(2)
    mod = w.hook()
    clock = _Clock()
    monkeypatch.setattr(mod, "time", clock)
    calls = []

    def slow_run(args, timeout, cwd=None, lazy_fetch=True):  # every git call burns its whole timeout (floor 1 s)
        calls.append((args[2] if args[0] == "-C" else args[0], timeout))
        clock.t += max(1.0, timeout)
        raise mod._rp.FetchError("git timed out")

    def slow_probe(url, repo, timeout):
        clock.t += timeout
        return repo, "a" * 40

    installs = []

    def slow_install(*a, **k):
        installs.append(clock.t)
        clock.t += 30.0
        return "install-failed"

    monkeypatch.setattr(mod._rp, "_run", slow_run)
    monkeypatch.setattr(mod, "_probe_main", slow_probe)
    monkeypatch.setattr(mod, "_follow_candidate", lambda r, t, p, left: (b"{}", {"commit": "b" * 40, "seq": 99}))
    monkeypatch.setattr(mod, "_install_pinned", slow_install)
    synced = []
    monkeypatch.setattr(mod, "_ss", type("S", (), {"sync": staticmethod(lambda *a, **k: synced.append(1))}))
    mod.update(w.home, now=w.t + 7200, url=w.origin.as_uri())
    assert len(installs) == 1, "fallback re-sync must be skipped when little time is left"
    assert not synced, "skill sync must be skipped when little time is left"
    assert clock.t <= 55.0


def test_a_follow_candidate_reads_are_bounded_by_the_remaining_time(w, monkeypatch):
    mod = w.hook()
    seen = []

    def fake_run(args, timeout, cwd=None, lazy_fetch=True):
        seen.append(timeout)
        raise mod._rp.FetchError("x")

    monkeypatch.setattr(mod._rp, "_run", fake_run)
    assert mod._follow_candidate(w.tmp, "a" * 40, {"seq": 1}, lambda: 4.0) is None
    assert seen == [4.0]
    assert mod._follow_candidate(w.tmp, "a" * 40, {"seq": 1}, lambda: 1.0) is None
    assert seen == [4.0]  # under 2 s left: not even started


def test_a_equal_seq_is_a_noop(w):
    w.release(1)
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "up-to-date"
    assert "follow 1" not in w.installed()


def test_a_lower_seq_is_refused(tmp_path):
    w = World(tmp_path, installed_seq=5)
    w.release(2)
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "rollback-refused"
    assert "follow 1" not in w.installed() and json.loads(w.installed("release_pin.json"))["seq"] == 5


def test_a_pinned_commit_not_on_main_is_refused(w):
    w.git("checkout", "-q", "-b", "side")
    p = w.origin / ".claude/skills/cost-router/SKILL.md"
    p.write_bytes(p.read_bytes() + b"\n<!-- side -->\n")
    w.git(*GIT, "commit", "-q", "-am", "side")
    side = w.git("rev-parse", "HEAD")
    w.git("checkout", "-q", "main")
    w.write_pin(side, 9)  # a valid pin for a real commit that main does not contain
    w.git(*GIT, "commit", "-q", "-am", "pin to side")
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "not-on-main"
    assert "<!-- side -->" not in w.installed()


def test_a_tampered_byte_is_refused(w):
    def bad(pin):
        k = ".claude/skills/cost-router/SKILL.md"
        pin["files"][k] = "0" * 64
    w.release(2, mutate=bad)
    before = w.installed()
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "verify-failed"
    assert w.installed() == before and json.loads(w.installed("release_pin.json"))["seq"] == 1


def test_a_opt_out_does_nothing(w, monkeypatch):
    w.release(2)
    (w.home / ".claude" / "cost-router.disabled").write_text("x", encoding="utf-8")
    res, mod = w.update()
    assert res == "disabled" and "follow 1" not in w.installed()
    assert not (w.home / ".claude" / "cost-router.skill-sync.log").exists()
    # no opt-in: main() never reaches update()
    (w.home / ".claude" / "cost-router.disabled").unlink()
    monkeypatch.setenv("HOME", str(w.home))
    monkeypatch.setenv("USERPROFILE", str(w.home))
    monkeypatch.delenv("COST_ROUTER_SELF_INSTALL")
    calls = []
    monkeypatch.setattr(mod, "update", lambda *a, **k: calls.append(a))
    assert mod.main() == 0 and calls == []


# ---- B: skill sync -----------------------------------------------------------------------------------------------

def test_b_unchanged_file_is_updated_to_main(w):
    w.install_skill("foo", {"SKILL.md": "foo v1\n", "sub/a.txt": "a v1\n"})
    w.update()
    w.put(".claude/skills/foo/SKILL.md", "foo v2\n")
    w.commit_files()
    w.release(2)  # skills follow the signed release commit, not the tip
    w.update()
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8") == "foo v2\n"
    assert "skill-sync" in w.log()
    man = json.loads((w.home / ".claude" / "cost-router.skill-sync.json").read_text(encoding="utf-8"))
    assert "SKILL.md" in man["skills"]["foo"]["files"]


def test_b_locally_edited_file_is_kept_and_conflict_logged(w):
    w.install_skill("foo", {"SKILL.md": "foo v1\n", "sub/a.txt": "a v1\n"})
    w.update()
    w.sk("foo", "SKILL.md").write_text("my edit\n", encoding="utf-8")
    w.put(".claude/skills/foo/SKILL.md", "foo v2\n")
    w.commit_files()
    w.release(2)
    _, mod = w.update()
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8") == "my edit\n"
    assert "conflict foo/SKILL.md" in w.log()
    assert mod.LAST_SYNC["conflicts"] == 1


def test_b_first_run_backs_up_then_updates(w):
    w.install_skill("foo", {"SKILL.md": "local original\n"})
    _, mod = w.update()
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8").replace("\r\n", "\n") == "foo v1\n"
    backups = list((w.home / ".claude" / "backups").glob("skill-sync-*/foo/SKILL.md"))
    assert len(backups) == 1 and backups[0].read_text(encoding="utf-8") == "local original\n"
    assert w.sk("foo", "sub/a.txt").read_text(encoding="utf-8") == "a v1\n"  # new file of an installed skill


def test_b_agents_skill_is_followed_and_missing_ones_are_not_installed(w):
    w.install_skill("bar", {"SKILL.md": "old bar\n"})
    w.install_skill("localonly", {"SKILL.md": "mine\n"})
    w.update()
    assert w.sk("bar", "SKILL.md").read_text(encoding="utf-8") == "bar v1\n"
    assert not (w.home / ".claude" / "skills" / "baz").exists()  # in main, never installed here
    assert w.sk("localonly", "SKILL.md").read_text(encoding="utf-8") == "mine\n"
    man = json.loads((w.home / ".claude" / "cost-router.skill-sync.json").read_text(encoding="utf-8"))
    assert set(man["skills"]) == {"bar"}


def test_b_excluded_skill_is_untouched(w):
    w.install_skill("foo", {"SKILL.md": "keep me\n"})
    (w.home / ".claude" / "skill-sync.exclude").write_text("# mine\nfoo\n", encoding="utf-8")
    w.update()
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8") == "keep me\n"
    assert not (w.home / ".claude" / "backups").exists()


def test_b_deleted_on_main_is_removed_only_when_unchanged(w):
    w.install_skill("foo", {"SKILL.md": "foo v1\n", "sub/a.txt": "a v1\n", "extra.txt": "x\n"})
    w.put(".claude/skills/foo/extra.txt", "x\n")
    w.commit_files()
    w.release(2)
    w.update()
    w.sk("foo", "sub/a.txt").write_text("edited\n", encoding="utf-8")
    (w.origin / ".claude/skills/foo/sub/a.txt").unlink()
    (w.origin / ".claude/skills/foo/extra.txt").unlink()
    w.commit_files("delete")
    w.release(3)
    w.update()
    assert not w.sk("foo", "extra.txt").exists()
    assert list((w.home / ".claude" / "backups").glob("skill-sync-*/foo/extra.txt"))
    assert w.sk("foo", "sub/a.txt").exists() and "conflict foo/sub/a.txt" in w.log()


def test_b_pycache_and_oversize_are_skipped(w):
    w.put(".claude/skills/foo/__pycache__/x.pyc", b"\x00\x01")
    w.put(".claude/skills/foo/big.bin", b"\x00" * (5 * 1024 * 1024 + 1))
    w.commit_files()
    w.release(2)
    w.install_skill("foo", {"SKILL.md": "foo v1\n"})
    w.update()
    assert not w.sk("foo", "__pycache__/x.pyc").exists() and not w.sk("foo", "big.bin").exists()
    assert w.sk("foo", "sub/a.txt").exists()


def test_b_traversal_path_rejects_the_skill(tmp_path, monkeypatch):
    ss = _load("skill_sync_t", SKILL / "lib" / "skill_sync.py")
    home = tmp_path / "home"
    skill = home / ".claude" / "skills" / "foo"
    skill.mkdir(parents=True)
    (skill / "SKILL.md").write_text("mine\n", encoding="utf-8")
    oid = "a" * 40
    for bad in ("../evil.txt", "/abs.txt", "a/../../evil.txt", "a\\b.txt", "C:x.txt"):
        monkeypatch.setattr(ss, "_list_skill", lambda *a, _b=bad, **k: {"SKILL.md": ("100644", "blob", oid),
                                                                     _b: ("100644", "blob", oid)})
        res = ss.sync(home, tmp_path / "norepo", "f" * 40, 5)
        assert res["errors"] == 1 and res["skills"] == [], bad
    assert not (tmp_path / "evil.txt").exists() and (skill / "SKILL.md").read_text(encoding="utf-8") == "mine\n"
    assert "error foo" in (home / ".claude" / "cost-router.skill-sync.log").read_text(encoding="utf-8")


def test_b_symlink_entry_in_main_is_not_followed(w):
    blob = subprocess.run(["git", "-C", str(w.origin), "hash-object", "-w", "--stdin"], input=b"/etc/passwd",
                          capture_output=True, check=True).stdout.decode().strip()
    w.git("update-index", "--add", "--cacheinfo", f"120000,{blob},.claude/skills/foo/link")
    w.git(*GIT, "commit", "-q", "-m", "symlink")
    w.release(2)
    w.install_skill("foo", {"SKILL.md": "foo v1\n"})
    _, mod = w.update()
    assert not w.sk("foo", "link").exists() and "non-regular" in w.log()


def _junction(link: Path, target: Path) -> None:
    import _winapi  # Windows only
    _winapi.CreateJunction(str(target), str(link))


win_only = pytest.mark.skipif(os.name != "nt", reason="directory junctions are Windows only")


@win_only
def test_b_top_level_junction_skill_dir_is_synced_into_its_target(w):
    target = w.tmp / "elsewhere" / "foo"
    target.mkdir(parents=True)
    (target / "SKILL.md").write_text("old\n", encoding="utf-8", newline="")
    link = w.home / ".claude" / "skills" / "foo"
    link.parent.mkdir(parents=True, exist_ok=True)
    _junction(link, target)
    w.update()
    assert (target / "SKILL.md").read_text(encoding="utf-8") == "foo v1\n"
    assert (target / "sub" / "a.txt").read_text(encoding="utf-8") == "a v1\n"


@win_only
def test_b_nested_junction_inside_skill_skips_the_whole_skill(w):
    w.install_skill("foo", {"SKILL.md": "mine\n"})
    outside = w.tmp / "outside"
    outside.mkdir()
    (outside / "a.txt").write_text("outside\n", encoding="utf-8", newline="")
    _junction(w.sk("foo", "sub"), outside)
    w.update()
    assert (outside / "a.txt").read_text(encoding="utf-8") == "outside\n"
    assert sorted(p.name for p in outside.iterdir()) == ["a.txt"]
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8") == "mine\n"  # whole skill skipped
    assert "error foo" in w.log() and "link" in w.log()


def test_b_file_symlink_inside_skill_skips_the_whole_skill(w):
    w.install_skill("foo", {"SKILL.md": "mine\n"})
    victim = w.tmp / "victim.txt"
    victim.write_text("victim\n", encoding="utf-8", newline="")
    try:
        os.symlink(victim, w.sk("foo", "extra.link"))
    except (OSError, NotImplementedError):
        pytest.skip("symlinks need privileges here")
    w.update()
    assert victim.read_text(encoding="utf-8") == "victim\n"
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8") == "mine\n"


def test_b_network_failure_is_silent_exit_0(w, monkeypatch, capsys):
    mod = w.hook()
    monkeypatch.setenv("HOME", str(w.home))
    monkeypatch.setenv("USERPROFILE", str(w.home))
    monkeypatch.setattr(mod, "REPO_URL", (w.tmp / "no-such-repo").as_uri())
    monkeypatch.setattr(mod.sys, "stdin", __import__("io").StringIO("{}"))
    before = w.installed()
    t0 = time.monotonic()
    assert mod.main() == 0
    assert capsys.readouterr().out == "" and w.installed() == before and time.monotonic() - t0 < 60
