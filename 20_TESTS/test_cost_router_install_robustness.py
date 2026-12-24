"""Installation and update work, and say so when they do not.

A temporary source checkout (the release files plus a pin committed after them, like the real procedure) and a
temporary home stand in for the vault and ~/.claude. No network. Threat model: the opened repository, the skill
sources and an old signed release are untrusted; what reaches ~/.claude must be a verified release, and every
refusal or failure must leave the previous install consistent.
"""
from __future__ import annotations

import copy
import importlib.util
import json
import os
import shutil
import stat
import subprocess
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import cost_router_signing as sg  # noqa: E402
from cost_router_start import run as run_program  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
FILES = (".claude/skills/cost-router", ".claude/agents",
         "03_IMPLEMENTATION/packages/routing/claude_model_router.py", "04_CONFIG/claude_model_routing.json")
PIN_REL = ".claude/skills/cost-router/release_pin.json"
PROTOCOL = ROOT / "00_GOVERNANCE" / "protocols" / "Claude_Model_Routing_Policy_V1.md"
GIT_ID = ["-c", "user.name=t", "-c", "user.email=t@t"]
STATUS = "cost-router.status.json"

pytestmark = pytest.mark.skipif(shutil.which("git") is None, reason="git not installed")
posix_only = pytest.mark.skipif(os.name == "nt", reason="POSIX file modes and links")


@pytest.fixture(autouse=True)
def _hermetic(monkeypatch):
    for k in ("COST_ROUTER_NO_SELF_INSTALL", "COST_ROUTER_OFF", "COST_ROUTER_SELF_INSTALL"):
        monkeypatch.delenv(k, raising=False)


def _load(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


RP = _load("rp_robust", SKILL / "lib" / "release_pin.py")


def _g(repo: Path, *args: str) -> str:
    return subprocess.run(["git", "-C", str(repo), *GIT_ID, *args], check=True, capture_output=True,
                          text=True).stdout.strip()


def _env(home: Path, **extra: str) -> dict:
    return dict(os.environ, HOME=str(home), USERPROFILE=str(home), **extra)


class Src:
    """A checkout of the release files whose pin names the commit before the pin commit."""

    def __init__(self, tmp: Path, name: str = "work"):
        self.work = tmp / name
        for rel in FILES:
            src, dst = ROOT / rel, self.work / rel
            dst.parent.mkdir(parents=True, exist_ok=True)
            if src.is_dir():
                shutil.copytree(src, dst, ignore=shutil.ignore_patterns("__pycache__", "release_pin.json"))
            else:
                shutil.copy2(src, dst)
        subprocess.run(["git", "init", "-q", "-b", "main", str(self.work)], check=True)
        _g(self.work, "config", "core.autocrlf", "false")
        _g(self.work, "config", "uploadpack.allowAnySHA1InWant", "true")
        _g(self.work, "config", "uploadpack.allowFilter", "true")
        self.skill = self.work / ".claude" / "skills" / "cost-router"
        self.release_commit = ""
        self.release(1)

    def copy(self, work: Path) -> "Src":
        """The same checkout in another place: that takes a fraction of the time to build one."""
        other = copy.copy(self)
        other.work, other.skill = work, work / self.skill.relative_to(self.work)
        shutil.copytree(self.work, work, symlinks=True)
        return other

    def release(self, seq: int, change: str | None = None) -> str:
        if change is not None:
            path = self.work / change
            path.write_bytes(path.read_bytes() + f"\n<!-- release {seq} -->\n".encode())
        _g(self.work, "add", "-A")
        _g(self.work, "commit", "-q", "--allow-empty", "-m", f"release {seq}")
        self.release_commit = _g(self.work, "rev-parse", "HEAD")
        pin = RP.generate(self.work, self.release_commit, seq)
        (self.work / PIN_REL).write_text(json.dumps(pin, indent=2, sort_keys=True) + "\n", encoding="utf-8")
        _g(self.work, "add", PIN_REL)
        _g(self.work, "commit", "-q", "-m", f"pin {seq}")
        return self.release_commit

    def run(self, home: Path, *args: str, **env: str):
        return run_program([sys.executable, str(self.skill / "install.py"), "--home", str(home), *args],
                           env=_env(home, **env), capture_output=True, text=True, timeout=90)

    def install(self, home: Path, *args: str, **env: str):
        r = self.run(home, *args, **env)
        assert r.returncode == 0, r.stdout + r.stderr
        return r

    def module(self):
        return _load(f"install_robust_{abs(hash(str(self.work)))}", self.skill / "install.py")


@pytest.fixture(scope="session")
def first_src(tmp_path_factory):
    return Src(tmp_path_factory.mktemp("first_src"))


@pytest.fixture()
def src(tmp_path, first_src):
    return first_src.copy(tmp_path / "work")


@pytest.fixture()
def home(tmp_path):
    return tmp_path / "home"


def _skill(home: Path) -> Path:
    return home / ".claude" / "skills" / "cost-router"


def _version(home: Path) -> str:
    return (_skill(home) / "VERSION").read_text(encoding="utf-8").splitlines()[0]


def _status(home: Path) -> dict:
    return json.loads((home / ".claude" / STATUS).read_text(encoding="utf-8"))


def _tree(home: Path) -> dict:
    """Every file under home except the status file and bytecode: what an install may not change on a refusal."""
    return {p.relative_to(home).as_posix(): p.read_bytes() for p in sorted(home.rglob("*"))
            if p.is_file() and "__pycache__" not in p.parts and p.name != STATUS}


def _settings(home: Path) -> Path:
    return home / ".claude" / "settings.json"


def _hook_module(home: Path):
    return _load(f"hook_robust_{abs(hash(str(home)))}", _skill(home) / "hook_self_update.py")


def _no_traceback(r) -> None:
    assert "Traceback" not in r.stdout + r.stderr, r.stdout + r.stderr


class FakeSig:
    """Stands in for lib/release_sig.py where the gate logic, not the cryptography, is under test."""

    def __init__(self, ok: bool = True, code: str = "sig-ok"):
        self.ok, self.code, self.calls = ok, code, []

    def verify_release(self, repo, pin, left=None, home=None, fetch=True):
        self.calls.append({"repo": Path(repo), "seq": pin["seq"], "home": home, "fetch": fetch})
        return self.ok, self.code


# ---- VERSION is the release that was just verified ---------------------------------------------------------------

def test_default_install_records_the_pin_commit_and_self_update_accepts_it(src, home):
    head = _g(src.work, "rev-parse", "HEAD")
    assert head != src.release_commit
    src.install(home)
    assert _version(home) == src.release_commit
    assert (_skill(home) / "SOURCE_HEAD").read_text(encoding="utf-8").strip().removesuffix("+dirty") == head
    assert src.run(home, "--verify").returncode == 0
    (home / ".claude" / "cost-router.auto-refresh").write_text("1", encoding="utf-8")
    assert _hook_module(home).update(home, now=1_000_000.0, url=src.work.as_uri()) == "updated"


def test_a_pinned_file_missing_from_the_source_is_refused(src, home):
    (src.skill / "hook_resume_guard.py").unlink()
    r = src.run(home)
    assert r.returncode == 2 and "hook_resume_guard.py" in r.stderr and not _skill(home).exists()


def test_a_source_ref_install_cannot_leave_out_a_pinned_file(src, home):
    (src.skill / "hook_resume_guard.py").unlink()
    r = src.run(home, "--source-ref", src.release_commit)
    assert r.returncode == 2 and "hook_resume_guard.py" in r.stderr and not _skill(home).exists()


def test_a_linked_directory_in_the_source_is_refused(src, home, tmp_path):
    outside = tmp_path / "outside"
    outside.mkdir()
    (outside / "evil.py").write_text("x = 1\n", encoding="utf-8")
    try:
        os.symlink(outside, src.skill / "extra", target_is_directory=True)
    except OSError:
        pytest.skip("symlinks not permitted")
    r = src.run(home)
    assert r.returncode == 2 and "extra" in r.stderr and not _skill(home).exists()


def test_a_stray_file_blocks_the_install_and_the_message_names_it_and_the_remedy(src, home):
    (src.skill / ".DS_Store").write_bytes(b"junk")
    r = src.run(home)
    assert r.returncode == 2 and not _skill(home).exists()
    assert ".claude/skills/cost-router/.DS_Store" in r.stderr
    assert "delete or move" in r.stderr
    assert len(r.stderr.strip().splitlines()) == 1


# ---- --session-start ---------------------------------------------------------------------------------------------

def test_session_start_is_a_noop_when_the_installed_release_is_current(src, home):
    src.install(home, "--source-ref", src.release_commit)
    (src.skill / "SKILL.md").write_text("a branch change\n", encoding="utf-8")
    _g(src.work, "commit", "-q", "-am", "one ahead")
    before = _tree(home)
    r = src.install(home, "--session-start", COST_ROUTER_SELF_INSTALL="1")
    assert "skipped" in r.stdout
    assert _tree(home) == before


def test_session_start_refuses_an_unsigned_newer_release_and_records_why(src, home):
    src.install(home)
    src.release(2, ".claude/agents/vault-reviewer.md")
    before = _tree(home)
    r = src.run(home, "--session-start", COST_ROUTER_SELF_INSTALL="1")
    assert r.returncode == 1 and "not installed" in r.stderr
    _no_traceback(r)
    assert _tree(home) == before
    got = _status(home)
    assert got["outcome"] == "refused" and got["reason"] == "sig-no-trust" and got["remedy"]


def test_session_start_installs_nothing_into_an_empty_home_without_a_signature(src, home):
    r = src.run(home, "--session-start", COST_ROUTER_SELF_INSTALL="1")
    assert r.returncode == 1
    assert not _skill(home).exists() and not (home / ".claude" / "agents").exists()
    assert _status(home)["outcome"] == "refused"


def test_session_start_installs_a_newer_release_only_when_its_signature_verifies(src, home, monkeypatch):
    src.install(home)
    commit = src.release(2, ".claude/agents/vault-reviewer.md")
    inst = src.module()
    refused = FakeSig(False, "sig-bad-signature")
    monkeypatch.setattr(inst, "_load_release_sig", lambda: refused)
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")
    before = _tree(home)
    assert inst.main(["--home", str(home), "--session-start"]) == 1
    assert _tree(home) == before and _status(home)["reason"] == "sig-bad-signature"
    accepted = FakeSig()
    monkeypatch.setattr(inst, "_load_release_sig", lambda: accepted)
    assert inst.main(["--home", str(home), "--session-start"]) == 0
    assert accepted.calls == [{"repo": src.work, "seq": 2, "home": home, "fetch": False}]
    assert _version(home) == commit and _status(home)["outcome"] == "ok"


def test_session_start_repairs_a_damaged_install_only_from_a_signed_release(src, home, monkeypatch):
    src.install(home)
    good = (_skill(home) / "hook_enforce_route.py").read_bytes()
    (_skill(home) / "hook_enforce_route.py").write_text("tampered\n", encoding="utf-8")
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")
    inst = src.module()
    monkeypatch.setattr(inst, "_load_release_sig", lambda: FakeSig(False, "sig-missing-tag"))
    assert inst.main(["--home", str(home), "--session-start"]) == 1
    assert (_skill(home) / "hook_enforce_route.py").read_text(encoding="utf-8") == "tampered\n"
    monkeypatch.setattr(inst, "_load_release_sig", lambda: FakeSig())
    assert inst.main(["--home", str(home), "--session-start"]) == 0
    assert (_skill(home) / "hook_enforce_route.py").read_bytes() == good


def test_session_start_never_goes_back_to_an_older_release(src, home, monkeypatch, tmp_path):
    old = Src(tmp_path, "old")
    src.release(2, ".claude/agents/Explore.md")
    src.install(home)
    (_skill(home) / "SKILL.md").write_text("damaged\n", encoding="utf-8")
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")
    inst = old.module()
    monkeypatch.setattr(inst, "_load_release_sig", lambda: FakeSig())  # an old release that is validly signed
    before = _tree(home)
    assert inst.main(["--home", str(home), "--session-start"]) == 1
    assert _tree(home) == before and _status(home)["reason"] == "older-release"


@pytest.mark.parametrize("opt_in", ["environment", "marker"])
def test_session_start_with_a_real_signed_tag_installs(src, home, tmp_path, opt_in):
    key, pub = sg.make_key(tmp_path / "keys")
    sg.write_anchor(home, sg.anchor_line(pub))
    sg.load_sig("rs_robust").sign_release(key, src.work, 1)
    if opt_in == "marker":
        (home / ".claude" / "cost-router.auto-refresh").write_text("owner opted in\n", encoding="utf-8")
        src.install(home, "--session-start")
    else:
        src.install(home, "--session-start", COST_ROUTER_SELF_INSTALL="1")
    assert _version(home) == src.release_commit


# ---- user settings -----------------------------------------------------------------------------------------------

def _add_user_handler(home: Path, event: str = "UserPromptSubmit") -> dict:
    data = json.loads(_settings(home).read_text(encoding="utf-8"))
    handler = {"type": "command", "command": "python my_audit.py"}
    data["hooks"][event][0]["hooks"].append(handler)
    _settings(home).write_text(json.dumps(data), encoding="utf-8")
    return handler


def _handlers(home: Path, event: str) -> list:
    data = json.loads(_settings(home).read_text(encoding="utf-8"))
    return [h for e in data.get("hooks", {}).get(event, []) for h in e["hooks"]]


@pytest.mark.parametrize("event", ["UserPromptSubmit", "PreToolUse"])
def test_a_users_handler_sharing_our_entry_survives_install_and_uninstall(src, home, event):
    src.install(home)
    mine = _add_user_handler(home, event)
    src.install(home)
    assert _handlers(home, event).count(mine) == 1
    again = _settings(home).read_bytes()
    src.install(home)
    assert _settings(home).read_bytes() == again, "a second install changes nothing"
    src.install(home, "--uninstall")
    assert _handlers(home, event) == [mine]


def test_a_bom_is_accepted_not_written_back_and_one_backup_keeps_the_original(src, home):
    _settings(home).parent.mkdir(parents=True)
    original = b"\xef\xbb\xbf" + json.dumps({"model": "opus"}).encode()
    _settings(home).write_bytes(original)
    src.install(home)
    written = _settings(home).read_bytes()
    assert not written.startswith(b"\xef\xbb\xbf") and json.loads(written)["model"] == "opus"
    backups = [p for p in (home / ".claude").glob("settings.json*") if p.name != "settings.json"]
    assert len(backups) == 1 and backups[0].read_bytes() == original
    src.install(home)
    assert backups[0].read_bytes() == original, "an install that changes nothing keeps the backup"


@posix_only
def test_a_linked_settings_file_stays_a_link(src, home, tmp_path):
    real = tmp_path / "dotfiles" / "settings.json"
    real.parent.mkdir()
    real.write_text("{}", encoding="utf-8")
    _settings(home).parent.mkdir(parents=True)
    os.symlink(real, _settings(home))
    src.install(home)
    assert _settings(home).is_symlink() and "hook_prompt_route.py" in real.read_text(encoding="utf-8")


@pytest.mark.parametrize("content", ['{"hooks": []}', '{"hooks": {"PreToolUse": {}}}', '{"permissions": "x"}',
                                     '{"hooks": null}', "[1]", "\udcff"])
def test_a_malformed_settings_file_stops_the_install_without_a_traceback(src, home, content):
    _settings(home).parent.mkdir(parents=True)
    _settings(home).write_bytes(content.encode("utf-8", "surrogateescape"))
    r = src.run(home)
    assert r.returncode == 1 and "not installed" in r.stderr
    _no_traceback(r)
    assert not _skill(home).exists()
    assert _settings(home).read_bytes() == content.encode("utf-8", "surrogateescape")


def test_a_read_only_settings_file_is_left_alone(src, home):
    _settings(home).parent.mkdir(parents=True)
    _settings(home).write_text("{}", encoding="utf-8")
    os.chmod(_settings(home), stat.S_IREAD)
    try:
        r = src.run(home)
        assert r.returncode == 1 and "read-only" in r.stderr
        _no_traceback(r)
        assert not _skill(home).exists() and _settings(home).read_text(encoding="utf-8") == "{}"
        assert _status(home)["reason"] == "settings-read-only"
    finally:
        os.chmod(_settings(home), stat.S_IREAD | stat.S_IWRITE)


# ---- uninstall ---------------------------------------------------------------------------------------------------

@pytest.mark.parametrize("damage", ["comment", "read-only"])
def test_uninstall_changes_nothing_when_settings_cannot_be_rewritten(src, home, damage):
    src.install(home)
    if damage == "comment":
        _settings(home).write_text("// mine\n" + _settings(home).read_text(encoding="utf-8"), encoding="utf-8")
    else:
        os.chmod(_settings(home), stat.S_IREAD)
    before = _tree(home)
    try:
        r = src.run(home, "--uninstall")
        assert r.returncode == 1 and "not uninstalled" in r.stderr
        _no_traceback(r)
        assert _tree(home) == before
    finally:
        os.chmod(_settings(home), stat.S_IREAD | stat.S_IWRITE)


@pytest.mark.parametrize("args", [(), ("--uninstall",)])
def test_a_rules_file_that_is_not_utf8_is_named_and_nothing_changes(src, home, args):
    src.install(home)
    (home / ".claude" / "CLAUDE.md").write_bytes(b"caf\xe9\n")
    before = _tree(home)
    r = src.run(home, *args)
    assert r.returncode == 1 and "CLAUDE.md is not UTF-8" in r.stderr, r.stderr
    assert "completely" not in r.stderr and _tree(home) == before
    assert _status(home)["reason"] == "rules-invalid"


def test_a_failed_uninstall_still_knows_which_deny_rules_are_ours(src, home, monkeypatch):
    src.install(home)
    inst = src.module()
    real = os.replace

    def locked(a, b):
        if Path(b) == Path(os.path.realpath(_settings(home))):
            raise PermissionError(13, "in use", str(b))
        return real(a, b)

    with monkeypatch.context() as m:
        m.setattr(inst.os, "replace", locked)
        m.setattr(inst.time, "sleep", lambda s: None)
        assert inst.main(["--home", str(home), "--uninstall"]) == 1
    assert inst.main(["--home", str(home), "--uninstall"]) == 0
    assert "__pycache__" not in _settings(home).read_text(encoding="utf-8")
    assert not (home / ".claude" / "cost-router.deny-added.json").exists()
    assert _agent_env(home) is None


# ---- the effort of agents that name none: one line in the owner's settings, when the owner runs the installer -----

EFFORT = "CLAUDE_CODE_SUBAGENT_EFFORT"


def _agent_env(home: Path, **new):
    """The `env` of the settings, after replacing it when `new` is given."""
    data = json.loads(_settings(home).read_text(encoding="utf-8")) if _settings(home).exists() else {}
    if new:
        _settings(home).parent.mkdir(parents=True, exist_ok=True)
        _settings(home).write_text(json.dumps({**data, **new}), encoding="utf-8")
    return {**data, **new}.get("env")


@pytest.mark.parametrize("args", [(), ("--no-context",)])
def test_an_install_sets_the_effort_of_agents_that_name_none_and_an_uninstall_takes_it_out(src, home, args):
    _agent_env(home, env={"MINE": "1"})
    assert f"{EFFORT}=medium" in src.install(home, *args).stdout
    assert _agent_env(home) == {"MINE": "1", EFFORT: "medium"}
    before = _settings(home).read_bytes()
    src.install(home, *args)
    assert _settings(home).read_bytes() == before, "a second install changes nothing"
    assert f"{EFFORT} removed" in src.install(home, "--uninstall").stdout
    assert _agent_env(home) == {"MINE": "1"}
    src.install(home, *args)
    assert _agent_env(home) == {"MINE": "1", EFFORT: "medium"}, "a new install starts afresh"


@pytest.mark.parametrize("level", ["high", "medium", ""])
@pytest.mark.parametrize("chosen", ["before", "after"])
def test_a_level_the_owner_chose_stays(src, home, level, chosen):
    if chosen == "after":
        src.install(home)
    _agent_env(home, env={EFFORT: level})
    src.install(home)
    assert _agent_env(home) == {EFFORT: level}
    said = src.install(home, "--uninstall").stdout
    if (level, chosen) != ("medium", "after"):  # nobody can tell that one from the installer's own
        assert _agent_env(home) == {EFFORT: level} and EFFORT not in said


def test_a_line_the_owner_took_out_stays_out_and_the_installer_says_so(src, home):
    src.install(home)
    _agent_env(home, env={})
    said = src.install(home).stdout
    assert _agent_env(home) == {} and "stays out" in said and "cost-router.effort-added" in said
    (home / ".claude" / "cost-router.effort-added").unlink()
    src.install(home)
    assert _agent_env(home) == {EFFORT: "medium"}


def test_an_uninstall_without_a_settings_file_forgets_the_line_too(src, home):
    src.install(home)
    _settings(home).unlink()
    src.install(home, "--uninstall")
    src.install(home)
    assert _agent_env(home) == {EFFORT: "medium"}


def test_an_automatic_update_never_adds_the_line(src, home):
    src.install(home)
    _agent_env(home, env={})
    (home / ".claude" / "cost-router.effort-added").unlink()  # as an older release left it
    hooks = json.loads(_settings(home).read_text(encoding="utf-8"))["hooks"]
    _agent_env(home, hooks={})
    src.install(home, "--self-update", "--source-ref", src.release_commit, COST_ROUTER_SELF_INSTALL="1")
    assert json.loads(_settings(home).read_text(encoding="utf-8"))["hooks"] == hooks, "the update did run"
    assert _agent_env(home) == {} and not (home / ".claude" / "cost-router.effort-added").exists()


@pytest.mark.parametrize("env", [None, [], "x"])
def test_an_odd_env_section_is_left_alone(src, home, env):
    _agent_env(home, env=env)
    assert "not an object" in src.install(home).stdout
    assert _agent_env(home) == env and _handlers(home, "PreToolUse")
    src.install(home, "--uninstall")
    assert _agent_env(home) == env


def test_an_install_without_hooks_leaves_the_settings_alone(src, home):
    assert EFFORT not in src.install(home, "--no-hook").stdout
    assert not _settings(home).exists() and not (home / ".claude" / "cost-router.effort-added").exists()


def test_uninstall_deletes_the_skill_directory_last(src, home, monkeypatch, capsys):
    src.install(home)
    inst = src.module()
    real = os.replace

    def locked(a, b):
        if Path(a) == _skill(home):
            raise PermissionError(13, "in use", str(a))
        return real(a, b)

    monkeypatch.setattr(inst.os, "replace", locked)
    monkeypatch.setattr(inst.time, "sleep", lambda s: None)
    assert inst.main(["--home", str(home), "--uninstall"]) == 1
    assert (_skill(home) / "hook_enforce_route.py").is_file()
    assert "cost-router/hook_" not in _settings(home).read_text(encoding="utf-8")
    assert (home / ".claude" / "cost-router.disabled").exists()
    assert "not uninstalled" in capsys.readouterr().err


# ---- all or nothing ----------------------------------------------------------------------------------------------

def _upgrade(src, home):
    src.install(home)
    src.release(2, ".claude/agents/vault-reviewer.md")
    return src.module(), _tree(home)


def _consistent(inst, home):
    pins = inst.pins_status(_skill(home), home / ".claude" / "agents", None)
    assert pins["pins_ok"], pins
    assert not list((home / ".claude").glob("cost-router.staging-*"))
    assert not list((home / ".claude" / "agents").glob(".cost-router-*"))


@pytest.mark.parametrize("fail_at", ["skill", "agent", "settings", "rules"])
def test_a_failure_at_any_step_leaves_the_old_install_in_place(src, home, monkeypatch, capsys, fail_at):
    inst, before = _upgrade(src, home)
    if fail_at in ("settings", "rules"):  # the line for agents is new in this upgrade
        _agent_env(home, env={"MINE": "1"})
        (home / ".claude" / "cost-router.effort-added").unlink(missing_ok=True)
        before = _tree(home)
    if fail_at == "rules":
        (home / ".claude" / "CLAUDE.md").write_text("mine\n", encoding="utf-8")
        before = _tree(home)
    real = os.replace
    target = {"skill": _skill(home), "agent": home / ".claude" / "agents" / "vault-reviewer.md",
              "settings": _settings(home), "rules": home / ".claude" / "CLAUDE.md"}[fail_at]
    if fail_at == "settings":  # force a settings write: drop one of our hooks first
        data = json.loads(_settings(home).read_text(encoding="utf-8"))
        data["hooks"].pop("SessionStart")
        _settings(home).write_text(json.dumps(data), encoding="utf-8")
        before = _tree(home)
    failed = []

    def broken(a, b):
        if Path(b) == Path(os.path.realpath(target)) or Path(b) == target:
            if not failed or fail_at == "skill" and Path(a).name.startswith("cost-router.staging-"):
                failed.append(b)
                raise PermissionError(13, "in use", str(b))
        return real(a, b)

    monkeypatch.setattr(inst.os, "replace", broken)
    monkeypatch.setattr(inst.time, "sleep", lambda s: None)
    monkeypatch.setattr(inst, "_retry", lambda fn, *a: fn(*a))  # the failure is permanent in this test
    rc = inst.main(["--home", str(home)])
    err = capsys.readouterr().err
    assert failed and rc == 1 and err.startswith("not installed:") and len(err.strip().splitlines()) == 1, err
    monkeypatch.undo()
    after = _tree(home)
    after.pop(".claude/settings.json.cost-router.bak", None)
    before.pop(".claude/settings.json.cost-router.bak", None)
    assert after == before
    _consistent(inst, home)


def test_a_brief_windows_style_lock_is_retried(src, home, monkeypatch):
    inst, _ = _upgrade(src, home)
    real, calls = os.replace, []

    def flaky(a, b):
        if Path(a) == _skill(home) and len(calls) < 2:
            calls.append(a)
            raise PermissionError(13, "in use", str(a))
        return real(a, b)

    monkeypatch.setattr(inst.os, "replace", flaky)
    monkeypatch.setattr(inst.time, "sleep", lambda s: None)
    assert inst.main(["--home", str(home)]) == 0 and len(calls) == 2
    assert json.loads((_skill(home) / "release_pin.json").read_text(encoding="utf-8"))["seq"] == 2


def test_a_run_killed_between_the_two_renames_is_recovered_even_if_the_next_install_is_refused(src, home):
    src.install(home)
    os.replace(_skill(home), home / ".claude" / "cost-router.old-4242-1")
    (src.skill / ".DS_Store").write_bytes(b"junk")
    assert src.run(home).returncode == 2
    assert (_skill(home) / "hook_enforce_route.py").is_file()


def test_recovery_takes_the_newest_leftover_not_the_highest_process_id(src, home):
    src.install(home)
    claude = home / ".claude"
    older = claude / "cost-router.old-999999-1000"  # sorts last by name, but is the older copy
    shutil.copytree(_skill(home), older)
    (older / "stale.txt").write_text("older copy\n", encoding="utf-8")
    os.replace(_skill(home), claude / "cost-router.old-1-2000")
    (src.skill / ".DS_Store").write_bytes(b"junk")  # the run refuses, so only the recovery happens
    assert src.run(home).returncode == 2
    assert (_skill(home) / "install.py").is_file() and not (_skill(home) / "stale.txt").exists()


def test_a_run_killed_before_the_agents_were_replaced_is_completed_by_the_next(src, home, tmp_path):
    src.install(home)
    agent = home / ".claude" / "agents" / "Explore.md"
    old_agent = agent.read_bytes()
    shutil.copytree(_skill(home), tmp_path / "previous")
    src.release(2, ".claude/agents/Explore.md")
    src.install(home)
    new_agent = agent.read_bytes()
    # the killed run: new skill in place, previous copy not yet removed, agent not yet replaced
    agent.write_bytes(old_agent)
    shutil.move(tmp_path / "previous", home / ".claude" / "cost-router.old-4242-1")
    r = src.install(home)
    assert "Explore.md (kept existing" not in r.stdout
    assert agent.read_bytes() == new_agent != old_agent
    assert not list((home / ".claude").glob("cost-router.old-*"))


def test_two_installs_at_once_leave_one_consistent_copy(src, home):
    procs = [subprocess.Popen([sys.executable, str(src.skill / "install.py"), "--home", str(home)], env=_env(home),
                              stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True) for _ in range(2)]
    assert [p.communicate(timeout=120) and p.returncode for p in procs] == [0, 0]
    _consistent(src.module(), home)


def test_a_home_with_spaces_and_non_ascii_letters_on_an_ascii_console(src, tmp_path):
    home = tmp_path / "casa mea cu spații și ț"
    r = src.run(home, PYTHONIOENCODING="ascii")
    assert r.returncode == 0, r.stdout + r.stderr
    _no_traceback(r)
    assert src.run(home, "--verify", "--require-hooks").returncode == 0
    r = src.run(home, "--uninstall", PYTHONIOENCODING="ascii")
    assert r.returncode == 0, r.stderr


# ---- status file -------------------------------------------------------------------------------------------------

def _assert_status_shape(home: Path, tmp_path: Path) -> dict:
    raw = (home / ".claude" / STATUS).read_text(encoding="utf-8")
    data = json.loads(raw)
    assert set(data) == {"schema", "time", "outcome", "reason", "remedy"} and data["schema"] == 1
    assert data["outcome"] in ("ok", "refused", "failed", "not-installed")
    assert str(home) not in raw and str(tmp_path) not in raw and "\n" not in data["remedy"]
    return data


def test_a_manual_run_records_its_outcome(src, home, tmp_path):
    src.install(home)
    assert _assert_status_shape(home, tmp_path)["outcome"] == "ok"
    (src.skill / "SKILL.md").write_text("changed\n", encoding="utf-8")
    assert src.run(home).returncode == 2
    assert _assert_status_shape(home, tmp_path)["reason"] == "source-mismatch"
    src.install(home, "--uninstall")
    assert _assert_status_shape(home, tmp_path)["outcome"] == "not-installed"


def test_hook_driven_runs_without_an_opt_in_write_nothing(src, home):
    home.mkdir()
    src.install(home, "--session-start")
    src.install(home, "--self-update", "--source-ref", src.release_commit)
    assert list(home.rglob("*")) == []


@pytest.mark.parametrize("damage", ["not-pinned-install", "pin-invalid"])
def test_the_self_update_hook_records_why_it_cannot_update(src, home, tmp_path, monkeypatch, damage):
    src.install(home)
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")
    if damage == "pin-invalid":
        (_skill(home) / "release_pin.json").write_text("{", encoding="utf-8")
    else:
        (_skill(home) / "VERSION").write_text("unknown\nx\n", encoding="utf-8")
    assert _hook_module(home).update(home, now=5.0, url=src.work.as_uri()) == damage
    got = _assert_status_shape(home, tmp_path)
    assert got["outcome"] in ("failed", "refused") and got["reason"] == damage


def test_a_refused_newer_release_is_recorded_although_the_installed_one_is_repaired(src, home, tmp_path, monkeypatch):
    src.install(home)
    src.release(2, ".claude/skills/cost-router/SKILL.md")
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")
    mod = _hook_module(home)
    assert mod.update(home, now=1_000_000.0, url=src.work.as_uri()) == "updated"
    got = _assert_status_shape(home, tmp_path)
    assert got["outcome"] == "refused" and got["reason"] == "sig-no-trust"


def _accepting_hook(home, monkeypatch):
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")
    mod = _hook_module(home)
    monkeypatch.setattr(mod, "_rs", FakeSig())
    synced = []
    monkeypatch.setattr(mod._ss, "sync", lambda h, repo, tip, *a, **k: synced.append(tip) or {"status": "ok"})
    return mod, synced


@pytest.mark.parametrize("newer", [True, False])
def test_an_update_skipped_because_the_lock_is_held_is_not_reported_as_installed(src, home, tmp_path, monkeypatch,
                                                                                 newer):
    src.install(home)
    installed = src.release_commit
    wanted = src.release(2, ".claude/agents/Explore.md") if newer else installed
    mod, synced = _accepting_hook(home, monkeypatch)
    lock = home / ".claude" / "cost-router.lock"
    lock.write_text("1\n", encoding="utf-8")
    assert mod.update(home, now=1_000_000.0, url=src.work.as_uri()) == "lock-busy"
    assert mod.LAST_FOLLOW == ("lock-busy" if newer else "up-to-date")
    got = _assert_status_shape(home, tmp_path)
    assert (got["outcome"], got["reason"]) == ("failed", "lock-busy")
    assert _version(home) == installed and synced == [installed], "skills follow the installed release"
    lock.unlink()
    assert mod.update(home, now=1_010_000.0, url=src.work.as_uri()) == "updated"
    assert _version(home) == wanted and synced[-1] == wanted and _status(home)["reason"] == "up-to-date"


def test_an_uninstall_during_the_download_ends_the_update_without_a_report(src, home, monkeypatch):
    src.install(home)
    mod, synced = _accepting_hook(home, monkeypatch)
    real = mod._rp.fetch_verified

    def fetch(*a, **k):
        (home / ".claude" / "cost-router.disabled").write_text("x", encoding="utf-8")
        return real(*a, **k)

    monkeypatch.setattr(mod._rp, "fetch_verified", fetch)
    before = _status(home)
    assert mod.update(home, now=1_000_000.0, url=src.work.as_uri()) == "disabled"
    assert _status(home) == before and synced == []


def test_a_silent_installer_is_not_reported_as_an_update(src, home, monkeypatch):
    src.install(home)
    src.release(2, ".claude/agents/Explore.md")
    mod, synced = _accepting_hook(home, monkeypatch)
    real = subprocess.run

    def run(cmd, *a, **k):  # an installer that ends with 0 without saying that it installed something
        if str(cmd[1]).endswith("install.py"):
            return subprocess.CompletedProcess(cmd, 0, "", "")
        return real(cmd, *a, **k)

    monkeypatch.setattr(mod.subprocess, "run", run)
    assert mod.update(home, now=1_000_000.0, url=src.work.as_uri()) == "install-failed"
    assert _status(home)["outcome"] == "failed" and synced == [_version(home)]


def test_the_precise_reason_of_a_failed_installer_is_kept(src, home, tmp_path, monkeypatch):
    src.install(home)
    src.release(2, ".claude/agents/Explore.md")
    mod, _ = _accepting_hook(home, monkeypatch)
    _settings(home).write_text("{ // comment\n}", encoding="utf-8")
    assert mod.update(home, now=1_000_000.0, url=src.work.as_uri()) == "install-failed"
    assert _assert_status_shape(home, tmp_path)["reason"] == "settings-invalid"


def test_skills_are_not_synced_from_an_installed_commit_that_is_not_on_main(src, home, monkeypatch):
    _g(src.work, "checkout", "-q", "-b", "side")
    src.release(2, ".claude/agents/Explore.md")
    src.install(home)
    _g(src.work, "checkout", "-q", "main")
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")
    mod = _hook_module(home)
    synced = []
    monkeypatch.setattr(mod._ss, "sync", lambda *a, **k: synced.append(a) or {"status": "ok"})
    mod.update(home, now=1_000_000.0, url=src.work.as_uri())
    assert synced == [] and mod.LAST_SYNC == {"status": "not-on-main"}


def test_a_malformed_status_file_is_reported_and_replaced(src, home):
    src.install(home)
    (home / ".claude" / STATUS).write_text("{not json", encoding="utf-8")
    r = src.run(home, "--doctor")
    assert r.returncode == 1 and "status-file" in r.stdout
    _no_traceback(r)
    src.install(home)
    assert _status(home)["outcome"] == "ok"


GOOD_STATUS = {"schema": 1, "time": "2026-01-02T03:04:05Z", "outcome": "ok", "reason": "installed", "remedy": "x"}


@pytest.mark.parametrize("body", [
    "[" * 200_000, '{"schema":' * 200_000, " " * 1_000_000,
    json.dumps({**GOOD_STATUS, "time": "\x1b[31m2026-01-02T03:04:05Z"}),
    json.dumps({**GOOD_STATUS, "time": "2026-01-02T03:04:05Z\n"}),
    json.dumps({**GOOD_STATUS, "time": "\u0662026-01-02T03:04:05Z"}),
    json.dumps({**GOOD_STATUS, "schema": True}), json.dumps({**GOOD_STATUS, "remedy": "a\x1b[31mb"}), "\ud800"],
    ids=["deep-list", "deep-object", "huge", "escape-in-time", "newline-in-time", "other-digits", "bool-schema",
         "escape-in-remedy", "surrogate"])
def test_an_odd_status_file_is_malformed_and_never_raises(home, body):
    (home / ".claude").mkdir(parents=True)
    path = home / ".claude" / STATUS
    path.write_text(json.dumps(GOOD_STATUS), encoding="utf-8")
    assert RP.read_status(home) == (GOOD_STATUS, False)
    path.write_bytes(body.encode("utf-8", "surrogatepass"))
    assert RP.read_status(home) == (None, True)


# ---- doctor ------------------------------------------------------------------------------------------------------

def _doctor(src, home, **env):
    r = src.run(home, "--doctor", "--json", **env)
    _no_traceback(r)
    data = json.loads(r.stdout)
    assert r.returncode == (0 if data["healthy"] else 1)
    return data, {c["name"]: c for c in data["checks"]}


def test_doctor_is_healthy_after_an_install_and_changes_nothing(src, home, tmp_path):
    src.install(home)
    before = _tree(home), (home / ".claude" / STATUS).read_bytes()
    data, checks = _doctor(src, home)
    assert data["healthy"], data
    assert (_tree(home), (home / ".claude" / STATUS).read_bytes()) == before
    assert str(home) not in json.dumps(data)
    assert {"git", "ssh-keygen", "trust-anchor", "auto-refresh", "installed", "version", "hooks", "hook-scripts",
            "last-outcome"} <= set(checks)
    text = src.run(home, "--doctor")
    assert text.returncode == 0 and str(home) not in text.stdout


def test_doctor_names_each_problem_with_a_remedy(src, home):
    data, checks = _doctor(src, home)
    assert not data["healthy"] and not checks["installed"]["ok"] and checks["installed"]["remedy"]
    assert not home.exists(), "doctor creates nothing"
    src.install(home)
    (_skill(home) / "hook_enforce_route.py").unlink()
    (_skill(home) / "VERSION").write_text("unknown\nx\n", encoding="utf-8")
    data, checks = _doctor(src, home)
    for name in ("installed", "version", "hook-scripts"):
        assert not checks[name]["ok"] and checks[name]["remedy"], name
    assert "hook_enforce_route.py" in checks["hook-scripts"]["detail"]


def test_doctor_requires_the_trust_anchor_once_opted_in(src, home):
    src.install(home)
    data, checks = _doctor(src, home, COST_ROUTER_SELF_INSTALL="1")
    assert not data["healthy"] and not checks["trust-anchor"]["ok"]
    assert "allowed_signers" in checks["trust-anchor"]["remedy"]


def _installed_doctor(home):
    env = _env(home)
    env.pop("PYTHONDONTWRITEBYTECODE", None)
    return run_program([sys.executable, str(_skill(home) / "install.py"), "--home", str(home), "--doctor",
                        "--json"], env=env, capture_output=True, text=True, timeout=90)


@pytest.mark.parametrize("damage", ["missing", "broken"])
@pytest.mark.parametrize("lib", ["release_sig", "registry_compile", "release_pin"])
def test_doctor_of_a_damaged_installed_copy_reports_the_damage(src, home, lib, damage):
    src.install(home)
    path = _skill(home) / "lib" / f"{lib}.py"
    path.unlink() if damage == "missing" else path.write_text("def (\n", encoding="utf-8")
    r = _installed_doctor(home)
    _no_traceback(r)
    data = json.loads(r.stdout)
    checks = {c["name"]: c for c in data["checks"]}
    assert r.returncode == 1 and data["healthy"] is False and str(home) not in r.stdout
    assert f"lib/{lib}.py" in checks["installed"]["detail"] and checks["installed"]["remedy"]
    if lib == "release_sig":
        assert not checks["ssh-keygen"]["ok"] and not checks["trust-anchor"]["ok"]


def test_a_missing_library_is_one_line_for_install_and_verify_too(src, home):
    src.install(home)
    (src.skill / "lib" / "registry_compile.py").unlink()
    r = src.run(home)
    _no_traceback(r)
    assert r.returncode == 2 and "registry_compile.py" in r.stderr
    (_skill(home) / "lib" / "release_pin.py").unlink()
    r = run_program([sys.executable, str(_skill(home) / "install.py"), "--home", str(home), "--verify"],
                    env=_env(home), capture_output=True, text=True, timeout=90)
    _no_traceback(r)
    assert r.returncode == 1 and "release_pin.py" in r.stderr


DEEP = "[" * 200_000


@pytest.mark.parametrize("name", ["settings.json", "skills/cost-router/release_pin.json",
                                  "skills/cost-router/agents.sha256.json", "skills/cost-router/config.json",
                                  "skills/cost-router/pins.sha256.json", "skills/cost-router/VERSION"])
@pytest.mark.parametrize("body", [DEEP, "5", "\x00", "\xff"], ids=["deep", "number", "nul", "not-utf8"])
def test_doctor_survives_any_damaged_file(src, home, name, body):
    src.install(home)
    (home / ".claude" / name).write_bytes(body.encode("latin-1"))
    r = src.run(home, "--doctor", "--json")
    _no_traceback(r)
    data = json.loads(r.stdout)
    assert r.returncode == (0 if data["healthy"] else 1)
    if name != "skills/cost-router/agents.sha256.json":  # only records which agent files an install wrote
        assert not data["healthy"]


@pytest.mark.parametrize("hooks", ['{"PreToolUse": 5}', '{"PreToolUse": [{"matcher": "Agent|Task", "hooks": 5}]}',
                                   '{"PreToolUse": [5, null]}', '{"Other": 5}', "5"])
def test_doctor_survives_an_odd_hooks_section(src, home, hooks):
    src.install(home)
    _settings(home).write_text('{"hooks": %s}' % hooks, encoding="utf-8")
    r = src.run(home, "--doctor", "--json")
    _no_traceback(r)
    checks = {c["name"]: c for c in json.loads(r.stdout)["checks"]}
    assert r.returncode == 1 and not checks["hooks"]["ok"]


def test_deeply_nested_settings_stop_an_install_with_one_line(src, home):
    _settings(home).parent.mkdir(parents=True)
    _settings(home).write_text(DEEP, encoding="utf-8")
    r = src.run(home)
    _no_traceback(r)
    assert r.returncode == 1 and "settings.json" in r.stderr and _status(home)["reason"] == "settings-invalid"
    assert _settings(home).read_text(encoding="utf-8") == DEEP and not _skill(home).exists()


def test_doctor_from_the_installed_copy_writes_nothing_at_all(src, home):
    src.install(home)
    before = {p: p.stat().st_mtime_ns for p in home.rglob("*")}
    assert _installed_doctor(home).returncode == 0
    assert {p: p.stat().st_mtime_ns for p in home.rglob("*")} == before


# ---- skill sync --------------------------------------------------------------------------------------------------

SS = _load("skill_sync_robust", SKILL / "lib" / "skill_sync.py")
HOOK_SRC = _load("hook_robust_source", SKILL / "hook_self_update.py")


class Diverged:
    """origin: B (skill trees) then C (same skill trees, another file). The manifest says C, the release is B."""

    def __init__(self, tmp: Path, skills_differ: bool = False):
        self.origin = tmp / "origin"
        subprocess.run(["git", "init", "-q", "-b", "main", str(self.origin)], check=True)
        _g(self.origin, "config", "uploadpack.allowFilter", "true")
        self.put(".claude/skills/foo/SKILL.md", "foo\n")
        self.put(".claude/skills/foo/run.sh", "#!/bin/sh\n")
        self.put("other.txt", "1\n")
        _g(self.origin, "add", "-A")
        _g(self.origin, "update-index", "--chmod=+x", ".claude/skills/foo/run.sh")
        _g(self.origin, "commit", "-q", "-m", "b")
        self.b = _g(self.origin, "rev-parse", "HEAD")
        self.put("other.txt", "2\n")
        if skills_differ:
            self.put(".claude/skills/foo/SKILL.md", "foo newer\n")
        _g(self.origin, "add", "other.txt", ".claude/skills/foo/SKILL.md")
        _g(self.origin, "commit", "-q", "-m", "c")
        self.c = _g(self.origin, "rev-parse", "HEAD")
        probe = HOOK_SRC._probe_main(self.origin.as_uri(), tmp / "probe", 30.0)
        assert probe is not None and probe[1] == self.c
        self.probe = probe[0]
        self.home = tmp / "home"
        (self.home / ".claude" / "skills" / "foo").mkdir(parents=True)

    def put(self, rel: str, text: str) -> None:
        p = self.origin / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_text(text, encoding="utf-8", newline="")

    def sync(self, manifest_commit: str) -> dict:
        (self.home / ".claude" / SS.MANIFEST).write_text(
            json.dumps({"schema": 1, "commit": manifest_commit, "skills": {}}), encoding="utf-8")
        return SS.sync(self.home, self.probe, self.b, 30.0)

    def log(self) -> str:
        return (self.home / ".claude" / SS.LOG).read_text(encoding="utf-8")


def test_identical_skill_trees_are_rebased_on_the_partial_clone_the_hook_uses(tmp_path):
    d = Diverged(tmp_path)
    out = d.sync(d.c)
    assert out["status"] == "ok" and out["skills"] == ["foo"], d.log()
    assert "skills-rebased" in d.log()


def test_different_skill_trees_are_still_refused_on_a_partial_clone(tmp_path):
    d = Diverged(tmp_path, skills_differ=True)
    assert d.sync(d.c)["status"] == "rollback-refused"
    assert not (d.home / ".claude" / "skills" / "foo" / "SKILL.md").exists()


def test_an_unknown_manifest_commit_causes_no_fetch(tmp_path, monkeypatch):
    d = Diverged(tmp_path)
    real, fetched = SS._git, []

    def spy(repo, args, timeout, lazy=True):
        if "fetch" in args or lazy:
            fetched.append(list(args))
        return real(repo, args, timeout, lazy)

    monkeypatch.setattr(SS, "_git", spy)
    assert d.sync("1" * 40)["status"] == "rollback-refused"
    assert fetched == []


def test_git_messages_are_read_untranslated(tmp_path, monkeypatch):
    seen = []
    monkeypatch.setenv("LC_ALL", "de_DE.UTF-8")
    monkeypatch.setattr(SS.subprocess, "run", lambda cmd, **k: seen.append(k["env"]) or
                        subprocess.CompletedProcess(cmd, 0, b"", b""))
    SS._git(tmp_path, ["status"], 5)
    assert seen[0]["LC_ALL"] == "C"


@posix_only
def test_the_executable_bit_is_carried_over_and_repaired(tmp_path):
    d = Diverged(tmp_path)
    assert d.sync(d.b)["status"] == "ok"
    run_sh = d.home / ".claude" / "skills" / "foo" / "run.sh"
    plain = run_sh.with_name("SKILL.md")
    assert os.access(run_sh, os.X_OK) and not os.access(plain, os.X_OK)
    os.chmod(run_sh, 0o600)  # as an earlier sync left it
    assert d.sync(d.b)["status"] == "ok" and os.access(run_sh, os.X_OK)
    run_sh.write_text("old\n", encoding="utf-8")
    os.chmod(run_sh, 0o700)
    assert d.sync(d.b)["status"] == "ok"  # overwritten (first run for this file)
    assert stat.S_IMODE(run_sh.stat().st_mode) == 0o700, "an owner's narrower mode is not widened"


# ---- test helpers and bootstrap ----------------------------------------------------------------------------------

def test_a_missing_key_tool_fails_the_signature_tests_with_one_clear_message(tmp_path, monkeypatch):
    class NoTool:
        def git_exe(self):
            return "git"

        def ssh_keygen_exe(self, git=None):
            return None

    monkeypatch.setattr(sg, "load_sig", lambda name="x": NoTool())
    with pytest.raises(pytest.fail.Exception, match=r"ssh-keygen.*OpenSSH"):
        sg.make_key(tmp_path / "k")
    with pytest.raises(pytest.fail.Exception, match="ssh-keygen"):
        sg.raw_tag("a" * 40, "rel/1", "m\n", key=tmp_path / "k")


def _bootstrap_line() -> str:
    lines = [ln for ln in PROTOCOL.read_text(encoding="utf-8").splitlines() if ln.startswith("d=$(mktemp -d)")]
    assert len(lines) == 1
    return lines[0]


def test_the_bootstrap_uses_the_repository_the_hook_uses():
    assert f" {HOOK_SRC.REPO_URL} " in _bootstrap_line()


@pytest.mark.skipif(os.name == "nt" or shutil.which("bash") is None, reason="needs a POSIX bash")
@pytest.mark.parametrize("case", ["clone-fails", "installer-fails", "works"])
def test_the_bootstrap_never_stops_a_session_and_says_when_it_failed(tmp_path, case):
    bin_dir = tmp_path / "bin"
    bin_dir.mkdir()
    code = 1 if case == "installer-fails" else 0
    fake = ("#!/bin/sh\n" + ("exit 1\n" if case == "clone-fails" else
            'if [ "$1" = clone ]; then for a in "$@"; do d="$a"; done; mkdir -p "$d/.claude/skills/cost-router"; '
            f'echo "raise SystemExit({code})" > "$d/.claude/skills/cost-router/install.py"; fi\nexit 0\n'))
    (bin_dir / "git").write_text(fake, encoding="utf-8")
    os.chmod(bin_dir / "git", 0o755)
    env = _env(tmp_path, PATH=f"{bin_dir}{os.pathsep}{os.environ['PATH']}", TMPDIR=str(tmp_path))
    r = subprocess.run([shutil.which("bash"), "-c", _bootstrap_line()], env=env, capture_output=True, text=True,
                       timeout=60)
    assert r.returncode == 0
    failures = [ln for ln in r.stderr.splitlines() if ln.startswith("cost-router bootstrap failed")]
    assert len(failures) == (0 if case == "works" else 1), r.stderr
