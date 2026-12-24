"""The cost-router self-update: one install keeps itself current from the canonical repository.

A local git repository stands in for GitHub (passed to update() directly; the hook has no URL
override), so the tests run offline and exercise the real path: fetch of the PINNED commit -> hash
verification -> the installed `install.py --self-update --source-root <verified staging>`. (Pinned-update
probes P1..P11 are in test_cost_router_pinned_update.py; HIGH-2: the hook no longer follows `main`.) The registered hook command itself is run only where it cannot reach
the network (throttled, disabled, no git).
"""
from __future__ import annotations

import json
import os
import shutil
import importlib.util
import subprocess
import sys
import time
import types
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from cost_router_start import run as run_program  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
INSTALL = SKILL / "install.py"
FILES = (".claude/skills/cost-router", ".claude/agents",
         "03_IMPLEMENTATION/packages/routing/claude_model_router.py", "04_CONFIG/claude_model_routing.json")

pytestmark = pytest.mark.skipif(shutil.which("git") is None, reason="git not installed")


@pytest.fixture(autouse=True)
def _hermetic_switches(monkeypatch):
    """A runner (benchmark child, CI) may export the isolation switches; each test sets the one it exercises."""
    for k in ("COST_ROUTER_NO_SELF_INSTALL", "COST_ROUTER_OFF"):
        monkeypatch.delenv(k, raising=False)
    # Hook-driven refresh is default OFF since 2026-10-22 (owner); these tests exercise the refresh machinery of an
    # owner who opted in. The default-off behaviour is pinned in regression/test_phase6_stabilization.py.
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")


def _git(repo: Path, *args: str) -> str:
    return subprocess.run(["git", "-C", str(repo), *args], check=True, capture_output=True, text=True).stdout.strip()


@pytest.fixture(scope="session")
def first_origin(tmp_path_factory):
    repo = tmp_path_factory.mktemp("first_origin")
    for rel in FILES:
        src, dst = ROOT / rel, repo / rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        if src.is_dir():
            shutil.copytree(src, dst, ignore=shutil.ignore_patterns("__pycache__"))
        else:
            shutil.copy2(src, dst)
    _git(repo, "init", "-q", "-b", "main")
    _git(repo, "config", "uploadpack.allowAnySHA1InWant", "true")
    _git(repo, "config", "uploadpack.allowFilter", "true")
    _git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "add", "-A")
    _git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-m", "v1")
    return repo


@pytest.fixture()
def origin(tmp_path, first_origin):
    """A stand-in for the canonical repository holding only the skill's files; built once, every test has a copy."""
    return shutil.copytree(first_origin, tmp_path / "origin", symlinks=True)


def _commit(repo: Path, rel: str, extra: str) -> str:
    p = repo / rel
    p.write_text(p.read_text(encoding="utf-8") + extra, encoding="utf-8")
    _git(repo, "-c", "user.name=t", "-c", "user.email=t@t", "commit", "-q", "-am", "next")
    return _git(repo, "rev-parse", "--short", "HEAD")


def _pin_for(origin: Path, ref: str, out: Path, seq: int = 1) -> Path:
    spec = importlib.util.spec_from_file_location("rp_selfupdate", SKILL / "lib" / "release_pin.py")
    rp = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(rp)
    out.write_text(json.dumps(rp.generate(origin, ref, seq), indent=2, sort_keys=True) + "\n", encoding="utf-8")
    return out


def _env(home: Path) -> dict:
    env = dict(os.environ, HOME=str(home), USERPROFILE=str(home))
    env.pop("COST_ROUTER_OLLAMA_ENDPOINT", None)
    return env


def _updater(home: Path, path: Path | None = None):
    """The installed hook module, loaded in-process so a test can hand update() a local origin."""
    path = path or home / ".claude" / "skills" / "cost-router" / "hook_self_update.py"
    spec = importlib.util.spec_from_file_location(f"self_update_{abs(hash(str(home)))}", path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def _update(home: Path, origin: Path, capsys=None) -> str:
    result = _updater(home).update(home, url=origin.as_uri())
    if capsys is not None:
        out = capsys.readouterr()
        assert out.out == "", "SessionStart stdout would become session context"
    return result


def _self_update_entry(hooks: dict) -> dict:
    found = [e for e in hooks["SessionStart"] if "hook_self_update.py" in json.dumps(e)]
    assert len(found) == 1, found
    return found[0]


def _find_bash() -> str | None:
    if sys.platform != "win32":
        return shutil.which("bash") or shutil.which("sh")
    candidates = [
        r"C:\Program Files\Git\bin\bash.exe",  # hygiene: intentional-absolute-path
        r"C:\Program Files (x86)\Git\bin\bash.exe",  # hygiene: intentional-absolute-path
        os.path.expandvars(r"%LOCALAPPDATA%\Programs\Git\bin\bash.exe"),
    ]
    for c in candidates:
        if os.path.isfile(c):
            return c
    w = shutil.which("bash")
    if w and not w.lower().startswith(r"c:\windows\system32"):  # hygiene: intentional-absolute-path
        return w
    w = shutil.which("sh")
    if w and not w.lower().startswith(r"c:\windows\system32"):  # hygiene: intentional-absolute-path
        return w
    return None


def _hook_command(home: Path):
    """Run the hook exactly as settings.json registers it (only where it cannot reach the network)."""
    bash = _find_bash()
    if not bash:
        pytest.skip("Functional bash interpreter not available on this platform")
    settings = json.loads((home / ".claude" / "settings.json").read_text(encoding="utf-8"))
    cmd = _self_update_entry(settings["hooks"])["hooks"][0]["command"]
    return subprocess.run([bash, "-c", cmd], input='{"hook_event_name":"SessionStart","source":"startup"}',
                          env=_env(home), capture_output=True, text=True, timeout=120)


def _install(home: Path, *extra: str):
    if "--release-pin" in extra and "--source-ref" not in extra:  # a pinned release install records the pin's commit
        pin_file = Path(extra[extra.index("--release-pin") + 1])
        extra += ("--source-ref", json.loads(pin_file.read_text(encoding="utf-8"))["commit"])
    r = run_program([sys.executable, str(INSTALL), "--home", str(home), *extra], env=_env(home),
                    capture_output=True, text=True, timeout=90)
    assert r.returncode == 0, r.stderr
    return r


def test_install_registers_each_hook_once_and_uninstall_removes_them(tmp_path):
    home = tmp_path / "home"
    _install(home)
    _install(home)
    hooks = json.loads((home / ".claude" / "settings.json").read_text(encoding="utf-8"))["hooks"]
    assert {event: len(entries) for event, entries in hooks.items()} == {"PreToolUse": 3, "SessionStart": 2, "UserPromptSubmit": 1}
    start = _self_update_entry(hooks)
    assert start["matcher"] == "startup|resume" and start["hooks"][0]["timeout"] == 60
    assert "cost-router/hook_self_update.py" in start["hooks"][0]["command"].replace("\\", "/")
    _install(home, "--uninstall")
    assert "hooks" not in json.loads((home / ".claude" / "settings.json").read_text(encoding="utf-8"))


def _repin(home: Path, pin_file: Path) -> None:
    """The owner pins a newer release: the installed pin and VERSION line 1 name it. (install.py refuses to record a
    pin whose files differ from the source it installs, M12 finding 1, so the v1 install cannot carry the v2 pin.)"""
    skill = home / ".claude" / "skills" / "cost-router"
    (skill / "release_pin.json").write_bytes(pin_file.read_bytes())
    lines = (skill / "VERSION").read_text(encoding="utf-8").splitlines()
    commit = json.loads(pin_file.read_text(encoding="utf-8"))["commit"]
    (skill / "VERSION").write_text("\n".join([commit, *lines[1:]]) + "\n", encoding="utf-8")


def test_update_pulls_the_latest_version_silently(tmp_path, origin, capsys):
    home = tmp_path / "home"
    _install(home, "--release-pin", str(_pin_for(origin, "HEAD", tmp_path / "pin1.json")))  # v1, pinned
    _commit(origin, ".claude/skills/cost-router/SKILL.md", "\n<!-- v2 -->\n")
    ref = _commit(origin, ".claude/agents/Explore.md", "\n<!-- agent v2 -->\n")
    _repin(home, _pin_for(origin, "HEAD", tmp_path / "pin.json", seq=2))  # the owner pins v2
    assert _update(home, origin, capsys) == "updated"
    installed = home / ".claude" / "skills" / "cost-router"
    assert "<!-- v2 -->" in (installed / "SKILL.md").read_text(encoding="utf-8")
    assert (installed / "VERSION").read_text(encoding="utf-8").splitlines()[0].startswith(ref)  # full pinned sha; line 2 is the manifest hash
    # an agent the owner never edited follows the repository
    assert "<!-- agent v2 -->" in (home / ".claude" / "agents" / "Explore.md").read_text(encoding="utf-8")
    hooks = json.loads((home / ".claude" / "settings.json").read_text(encoding="utf-8"))["hooks"]
    assert {event: len(entries) for event, entries in hooks.items()} == {"PreToolUse": 3, "SessionStart": 2, "UserPromptSubmit": 1}, \
        "re-install must not duplicate hooks"
    assert not list((home / ".claude").glob("cost-router.staging-*")) and not list((home / ".claude").glob("cost-router.old-*"))
    assert not (home / ".claude" / "cost-router.lock").exists()


def test_owner_edited_agent_survives_the_update(tmp_path, origin):
    home = tmp_path / "home"
    _install(home, "--release-pin", str(_pin_for(origin, "HEAD", tmp_path / "pin1.json")))
    _commit(origin, ".claude/agents/vault-worker.md", "\n<!-- upstream change -->\n")
    _repin(home, _pin_for(origin, "HEAD", tmp_path / "pin.json", seq=2))
    mine = home / ".claude" / "agents" / "vault-worker.md"
    mine.write_text("my own worker\n", encoding="utf-8")
    assert _update(home, origin) == "updated"
    assert mine.read_text(encoding="utf-8") == "my own worker\n"


def test_throttle_future_stamp_and_offline(tmp_path, origin, capsys):
    home = tmp_path / "home"
    _install(home, "--release-pin", str(_pin_for(origin, "HEAD", tmp_path / "pin.json")))
    skill_md = home / ".claude" / "skills" / "cost-router" / "SKILL.md"
    stamp = home / ".claude" / "cost-router.last-update"
    skill_md.write_text("drift 1\n", encoding="utf-8")
    assert _update(home, origin) == "updated"
    pinned = skill_md.read_bytes()  # the pinned blob bytes (git may have stored LF where the worktree has CRLF)
    assert pinned != b"drift 1\n"
    skill_md.write_text("drift 2\n", encoding="utf-8")
    assert _update(home, origin, capsys) == "throttled"  # same hour
    assert skill_md.read_text(encoding="utf-8") == "drift 2\n"
    stamp.write_text(f"{time.time() + 86400:.0f}\n", encoding="utf-8")  # clock moved back
    assert _update(home, origin) == "updated"
    assert skill_md.read_bytes() == pinned
    stamp.unlink()
    before = skill_md.read_bytes()
    assert _updater(home).update(home, url=(tmp_path / "no-such-repo").as_uri()) == "fetch-failed"
    assert skill_md.read_bytes() == before, "an unreachable source leaves the install as it is"
    assert stamp.exists(), "offline sessions do not retry on every start"


def test_uninstall_wins_over_a_self_update(tmp_path, origin):
    """Reviewer finding: an update must never undo --uninstall."""
    home = tmp_path / "home"
    _install(home)
    _install(home, "--uninstall")
    marker = home / ".claude" / "cost-router.disabled"
    # the hook (source copy: the installed one is gone) stops before any fetch
    assert _updater(home, SKILL / "hook_self_update.py").update(home, url=origin.as_uri()) == "disabled"
    # the installer itself refuses in self-update mode and keeps the marker
    r = _install(home, "--self-update")
    assert "skipped" in r.stdout and marker.exists()
    assert not (home / ".claude" / "skills" / "cost-router").exists()
    assert "hooks" not in json.loads((home / ".claude" / "settings.json").read_text(encoding="utf-8"))


def test_concurrent_installs_never_lose_the_skill(tmp_path):
    """Reviewer finding: two sessions starting together used to leave a half-deleted skill."""
    home = tmp_path / "home"
    _install(home)
    def run(_):
        return run_program([sys.executable, str(INSTALL), "--home", str(home)], env=_env(home),
                           capture_output=True, text=True, timeout=120).returncode
    with ThreadPoolExecutor(max_workers=4) as pool:
        codes = list(pool.map(run, range(12)))
    assert codes == [0] * 12
    skill = home / ".claude" / "skills" / "cost-router"
    for name in ("SKILL.md", "hook_self_update.py", "hook_agent_model.py", "hook_prompt_route.py", "lib/route.py"):
        assert (skill / name).exists(), name
    assert not (home / ".claude" / "cost-router.lock").exists()


def test_a_killed_run_is_recovered(tmp_path):
    """A stale lock and a leftover staging dir from a killed run do not block the next install."""
    home = tmp_path / "home"
    _install(home)
    lock = home / ".claude" / "cost-router.lock"
    lock.write_text("12345\n", encoding="utf-8")
    old = time.time() - 600
    os.utime(lock, (old, old))
    (home / ".claude" / "cost-router.staging-12345").mkdir()
    _install(home)
    assert (home / ".claude" / "skills" / "cost-router" / "SKILL.md").exists() and not lock.exists()
    assert not (home / ".claude" / "cost-router.staging-12345").exists(), "leftovers of a killed run are cleaned"
    # a live lock makes a hook-driven run skip quietly instead of waiting
    lock.write_text("1\n", encoding="utf-8")
    r = _install(home, "--self-update")
    assert "skipped" in r.stdout and lock.exists()
    lock.unlink()


def test_registered_command_is_silent_offline_and_never_blocks(tmp_path):
    home = tmp_path / "home"
    _install(home)
    stamp = home / ".claude" / "cost-router.last-update"
    stamp.write_text(f"{time.time():.0f}\n", encoding="utf-8")  # throttled: no network
    r = _hook_command(home)
    assert r.returncode == 0 and r.stdout == "", (r.stdout, r.stderr)
    stamp.unlink()
    env = _env(home)
    env["PATH"] = str(tmp_path / "empty-path")  # git not found: no network
    r = run_program([sys.executable, str(home / ".claude" / "skills" / "cost-router" / "hook_self_update.py")],
                    input="{}", env=env, capture_output=True, text=True, timeout=60)
    assert r.returncode == 0 and r.stdout == ""


def test_update_keeps_the_owners_context_choice(tmp_path, origin):
    """--no-context at install time stays honoured by every later self-update, and vice versa."""
    off, on = tmp_path / "off", tmp_path / "on"
    pin = str(_pin_for(origin, "HEAD", tmp_path / "pin.json"))
    _install(off, "--no-context", "--release-pin", pin)
    _install(on, "--release-pin", pin)
    assert _update(off, origin) == "updated" and _update(on, origin) == "updated"
    assert not (off / ".claude" / "CLAUDE.md").exists()
    assert "deny" not in json.loads((off / ".claude" / "settings.json").read_text(encoding="utf-8")).get("permissions", {})
    assert "cost-router:context-rules:start" in (on / ".claude" / "CLAUDE.md").read_text(encoding="utf-8")


def _verify(home: Path, *extra: str):
    return run_program([sys.executable, str(INSTALL), "--home", str(home), "--verify", *extra], env=_env(home),
                       capture_output=True, text=True, timeout=90)


def test_verify_passes_right_after_install_and_names_drift(tmp_path):
    home = tmp_path / "home"
    _install(home)
    r = _verify(home)
    assert r.returncode == 0, r.stdout + r.stderr
    skill = home / ".claude" / "skills" / "cost-router"
    version = (skill / "VERSION").read_text(encoding="utf-8").splitlines()
    assert len(version) == 2 and len(version[1]) == 64
    assert json.loads(_verify(home, "--json").stdout)["ok"] is True
    (skill / "SKILL.md").write_text("tampered", encoding="utf-8")
    (skill / "stray.txt").write_text("x", encoding="utf-8")
    (skill / "policy.json").unlink()
    r = _verify(home)
    assert r.returncode == 1
    assert "differing: SKILL.md" in r.stdout and "extra: stray.txt" in r.stdout and "missing: policy.json" in r.stdout
    data = json.loads(_verify(home, "--json").stdout)
    assert data["ok"] is False and data["differing"] == ["SKILL.md"]


def test_verify_fails_without_version_or_install(tmp_path):
    home = tmp_path / "home"
    _install(home)
    (home / ".claude" / "skills" / "cost-router" / "VERSION").unlink()
    r = _verify(home)
    assert r.returncode == 1 and "MISSING" in r.stdout
    assert _verify(tmp_path / "empty").returncode == 1


def test_verify_rejects_a_bogus_version_hash_and_a_bad_ref(tmp_path):
    home = tmp_path / "home"
    _install(home)
    vfile = home / ".claude" / "skills" / "cost-router" / "VERSION"
    good = vfile.read_text(encoding="utf-8").splitlines()
    vfile.write_text(f"{good[0]}\nbogus\n", encoding="utf-8")
    r = _verify(home)
    assert r.returncode == 1 and "VERSION problem" in r.stdout and "manifest hash" in r.stdout
    vfile.write_text(f"bad ref with spaces\n{good[1]}\n", encoding="utf-8")
    r = _verify(home)
    assert r.returncode == 1 and "VERSION problem" in r.stdout
    vfile.write_text("\n".join(good) + "\n", encoding="utf-8")
    assert _verify(home).returncode == 0


def test_session_start_install_writes_version_and_stays_quiet(tmp_path, monkeypatch):
    for k in ("COST_ROUTER_NO_SELF_INSTALL", "COST_ROUTER_OFF"):  # hermetic: a runner may export the kill switches
        monkeypatch.delenv(k, raising=False)
    home = tmp_path / "home"
    spec = importlib.util.spec_from_file_location("install_session_start", INSTALL)
    inst = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(inst)
    # an automatic run needs a signed release; the signature itself is covered by the release-gate tests
    signed = types.SimpleNamespace(verify_release=lambda *a, **k: (True, "sig-ok"))
    monkeypatch.setattr(inst, "_load_release_sig", lambda: signed)
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")
    assert inst.main(["--home", str(home), "--session-start"]) == 0
    assert len((home / ".claude" / "skills" / "cost-router" / "VERSION").read_text(encoding="utf-8").splitlines()) == 2
    assert _verify(home).returncode == 0


def test_session_start_is_inert_under_cost_router_no_self_install(tmp_path):
    """E1 (phase 4): benchmark children set COST_ROUTER_NO_SELF_INSTALL=1; --session-start must not touch --home."""
    home = tmp_path / "home"
    home.mkdir()
    env = dict(_env(home), COST_ROUTER_NO_SELF_INSTALL="1")
    r = run_program([sys.executable, str(INSTALL), "--home", str(home), "--session-start"], env=env,
                    capture_output=True, text=True, timeout=90)
    assert r.returncode == 0 and r.stdout == "" and r.stderr == ""
    assert list(home.rglob("*")) == [], "no files may be written"
    env.pop("COST_ROUTER_NO_SELF_INSTALL")  # control: without the switch it runs, and reaches the signature gate
    r = run_program([sys.executable, str(INSTALL), "--home", str(home), "--session-start"], env=env,
                    capture_output=True, text=True, timeout=90)
    assert r.returncode == 1 and "sig-no-trust" in r.stderr
    assert not (home / ".claude" / "skills" / "cost-router").exists()


@pytest.mark.parametrize("switch", ["COST_ROUTER_NO_SELF_INSTALL", "COST_ROUTER_OFF"])
def test_self_update_hook_main_is_inert_under_the_isolation_switches(tmp_path, monkeypatch, switch):
    """Audit B HIGH-1: no git, no network, no subprocess and no write under HOME when a switch is set."""
    home = tmp_path / "home"
    home.mkdir()
    for k in ("COST_ROUTER_NO_SELF_INSTALL", "COST_ROUTER_OFF"):
        monkeypatch.delenv(k, raising=False)
    monkeypatch.setenv(switch, "1")
    monkeypatch.setenv("HOME", str(home))
    monkeypatch.setenv("USERPROFILE", str(home))
    mod = _updater(home, ROOT / ".claude" / "skills" / "cost-router" / "hook_self_update.py")

    calls = []

    def boom(*a, **k):  # main() swallows exceptions, so record the call and assert on the record
        calls.append(a)
        raise AssertionError("self-update ran a command under an isolation switch")

    monkeypatch.setattr(mod, "_git", boom)
    monkeypatch.setattr(mod, "update", boom)
    monkeypatch.setattr(mod.subprocess, "run", boom)
    monkeypatch.setattr(mod.sys, "stdin", __import__("io").StringIO('{"hook_event_name":"SessionStart"}'))
    assert mod.main() == 0
    assert calls == [], calls
    assert list(home.rglob("*")) == []


def test_install_self_update_is_inert_under_no_self_install(tmp_path):
    """Audit B HIGH-1: install.py --self-update honours COST_ROUTER_NO_SELF_INSTALL like --session-start."""
    home = tmp_path / "home"
    home.mkdir()
    env = dict(_env(home), COST_ROUTER_NO_SELF_INSTALL="1")
    env.pop("COST_ROUTER_OFF", None)
    r = run_program([sys.executable, str(INSTALL), "--home", str(home), "--self-update", "--source-ref", "abc1234"],
                    env=env, capture_output=True, text=True, timeout=90)
    assert r.returncode == 0 and r.stdout == "" and r.stderr == ""
    assert list(home.rglob("*")) == [], "no files may be written"
