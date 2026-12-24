"""hook_enforce_route.py / install.py: the fable-executor guard fails CLOSED, plain route hints stay fail-open.

Threat model: a crash, a missing Python, a malformed JSON payload or a corrupt policy must never widen what the
fable-executor may run; an ordinary session must not be bricked by a hint-only failure.
"""
from __future__ import annotations

import importlib.util
import json
import os
import subprocess
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from cost_router_start import run as run_program  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
HOOK = SKILL / "hook_enforce_route.py"
INSTALL = SKILL / "install.py"
EXECUTOR = {"agent_type": "fable-executor", "agent_id": "a1", "session_id": "fc-1", "tool_name": "Bash",
            "tool_input": {"command": "git push origin main"}}
ORDINARY = {"session_id": "fc-2", "tool_name": "Bash", "tool_input": {"command": "git push origin main"}}

enf = None


@pytest.fixture(scope="module", autouse=True)
def _isolated_hook_module():
    global enf
    saved_path, saved_mods = list(sys.path), set(sys.modules)
    spec = importlib.util.spec_from_file_location("cr_enforce_fc", HOOK)
    enf = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(enf)
    yield
    sys.path[:] = saved_path
    for name in set(sys.modules) - saved_mods:
        sys.modules.pop(name, None)


def _env(home: Path) -> dict:
    env = dict(os.environ, HOME=str(home), USERPROFILE=str(home), APPDATA=str(home))
    for k in ("COST_ROUTER_OFF", "COST_ROUTER_ENFORCE", "CLAUDE_PROJECT_DIR", "PYTHONPATH"):
        env.pop(k, None)
    return env


def _run_hook(tmp_path, stdin: str, corrupt_policy: bool = False):
    home = tmp_path / "home"
    (home / ".claude" / "skills" / "cost-router").mkdir(parents=True, exist_ok=True)
    if corrupt_policy:
        (home / ".claude" / "skills" / "cost-router" / "policy.json").write_text("{ not json", encoding="utf-8")
    r = subprocess.run([sys.executable, "-I", str(HOOK)], input=stdin, capture_output=True, text=True, timeout=60,
                       env=_env(home), encoding="utf-8", cwd=str(tmp_path))
    verdict = None
    if r.stdout.strip():
        verdict = json.loads(r.stdout)["hookSpecificOutput"].get("permissionDecision")
    return r.returncode, verdict


# ---- in-process: the guard itself ---------------------------------------------------------------------------------

def test_exception_inside_the_guard_denies_for_the_executor(monkeypatch):
    def boom(*a, **k):
        raise RuntimeError("boom")
    monkeypatch.setattr(enf, "executor_bash_problem", boom)
    out = enf.executor_guard(dict(EXECUTOR, tool_input={"command": "git status"}))
    assert out and out["hookSpecificOutput"]["permissionDecision"] == "deny"


def test_exception_while_identifying_the_caller_denies_when_it_names_the_executor(monkeypatch):
    def boom(*a, **k):
        raise RuntimeError("boom")
    monkeypatch.setattr(enf, "is_fable_executor", boom)
    out = enf.executor_guard(dict(EXECUTOR))
    assert out and out["hookSpecificOutput"]["permissionDecision"] == "deny"
    assert enf.executor_guard(dict(ORDINARY)) is None  # an ordinary payload is still allowed


def test_exception_for_an_ordinary_session_allows(monkeypatch, capsys):
    def boom(*a, **k):
        raise RuntimeError("boom")
    monkeypatch.setattr(enf, "executor_guard", boom)
    monkeypatch.setattr(enf, "decide", boom)
    monkeypatch.setattr(sys, "stdin", __import__("io").StringIO(json.dumps(ORDINARY)))
    assert enf._entry() == 0
    assert capsys.readouterr().out.strip() == ""


def test_unexpected_exception_in_main_denies_the_executor(monkeypatch, capsys):
    def boom(*a, **k):
        raise RuntimeError("boom")
    monkeypatch.setattr(enf, "executor_guard", boom)
    monkeypatch.setattr(sys, "stdin", __import__("io").StringIO(json.dumps(EXECUTOR)))
    assert enf._entry() == 0
    out = json.loads(capsys.readouterr().out)
    assert out["hookSpecificOutput"]["permissionDecision"] == "deny"


# ---- through the hook process -------------------------------------------------------------------------------------

def test_process_executor_is_denied_and_ordinary_is_allowed(tmp_path):
    assert _run_hook(tmp_path, json.dumps(EXECUTOR)) == (0, "deny")
    assert _run_hook(tmp_path, json.dumps(ORDINARY)) == (0, None)


@pytest.mark.parametrize("raw", ['{"agent_type": "fable-executor", "tool_name": "Bash", "tool_input": {"command": "git push"',
                                 '{"agent_type":"fable-executor",,}',
                                 '{"agent_type": "plugin:fable-executor" NOT JSON'])
def test_malformed_payload_naming_the_executor_denies(tmp_path, raw):
    assert _run_hook(tmp_path, raw) == (0, "deny")


@pytest.mark.parametrize("raw", ["", "not json at all", '{"tool_name": "Bash", "tool_input": ', "[1, 2]", "null",
                                 '{"agent_type": "vault-worker", "oops": '])
def test_malformed_payload_of_an_ordinary_caller_is_allowed(tmp_path, raw):
    assert _run_hook(tmp_path, raw) == (0, None)


def test_non_dict_payload_naming_the_executor_denies(tmp_path):
    assert _run_hook(tmp_path, '["agent_type: fable-executor"]') == (0, "deny")


def test_corrupt_policy_never_widens_the_executor(tmp_path):
    assert _run_hook(tmp_path, json.dumps(EXECUTOR), corrupt_policy=True) == (0, "deny")
    assert _run_hook(tmp_path, json.dumps(ORDINARY), corrupt_policy=True) == (0, None)


# ---- install.py: registration template and --verify ---------------------------------------------------------------

def _install_run(home: Path, *args):
    return run_program([sys.executable, str(INSTALL), "--home", str(home), *args], capture_output=True, text=True,
                       timeout=120, env=_env(home), encoding="utf-8", cwd=str(home))


def test_registration_template_is_fail_closed_for_both_enforcement_hooks():
    spec = importlib.util.spec_from_file_location("cr_install_fc", INSTALL)
    inst = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(inst)
    for script in ("hook_agent_model.py", "hook_enforce_route.py"):
        h = inst.hook_entry(Path("/s"), script, "x")["hooks"][0]
        assert h["onFailure"] == "block"
        if script == "hook_agent_model.py":  # spawns need Python: no Python -> block
            assert 'exit $?; fi; done;' in h["command"]
            assert h["command"].endswith("exit 2") and ">&2" in h["command"]
        else:  # covers Read/Bash/...: no Python must not brick every session; fable-executor cannot spawn without it
            assert "exit $r; fi; done; exit 0" in h["command"] and "exit 2" not in h["command"]
    assert "onFailure" not in inst.hook_entry(Path("/s"), "hook_prompt_route.py")["hooks"][0]


def _drop_on_failure(home: Path, script: str):
    settings = home / ".claude" / "settings.json"
    data = json.loads(settings.read_text(encoding="utf-8"))
    hit = 0
    for entry in data["hooks"]["PreToolUse"]:
        for h in entry["hooks"]:
            if script in h["command"]:
                h.pop("onFailure", None)
                hit += 1
    assert hit == 1
    settings.write_text(json.dumps(data), encoding="utf-8")


def test_verify_requires_onfailure_block_on_the_enforce_route_hook(tmp_path):
    home = tmp_path / "home"
    home.mkdir()
    r = _install_run(home)
    assert r.returncode == 0, r.stdout + r.stderr
    installed = home / ".claude" / "skills" / "cost-router" / "install.py"
    ok = run_program([sys.executable, str(installed), "--home", str(home), "--verify", "--json", "--require-hooks"],
                     capture_output=True, text=True, env=_env(home), encoding="utf-8", cwd=str(home))
    rep = json.loads(ok.stdout)
    assert ok.returncode == 0 and rep["enforce_hook_on_failure_block"] is True and rep["agent_hook_on_failure_block"]
    _drop_on_failure(home, "hook_enforce_route.py")
    bad = run_program([sys.executable, str(installed), "--home", str(home), "--verify", "--json", "--require-hooks"],
                      capture_output=True, text=True, env=_env(home), encoding="utf-8", cwd=str(home))
    rep = json.loads(bad.stdout)
    assert bad.returncode == 1 and rep["hooks_registered"] is True
    assert rep["enforce_hook_on_failure_block"] is False and rep["agent_hook_on_failure_block"] is True
