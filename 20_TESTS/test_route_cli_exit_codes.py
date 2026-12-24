"""route_cli must report dispatch outcome through its exit code (E-02).

Fake executables on an isolated PATH are used; no real agent is ever invoked.
"""
from __future__ import annotations

import json
import os
import stat
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
PKGS = ROOT / "03_IMPLEMENTATION" / "packages"

pytestmark = [pytest.mark.fake_executable, pytest.mark.skipif(os.name == "nt", reason="fake executables are POSIX scripts")]

SCRIPT = "#!{python}\nimport sys\nsys.stdin.read()\n{body}\n"


def _fakes(tmp_path: Path, fail: tuple[str, ...] = ()) -> Path:
    bindir = tmp_path / "fakebin"
    bindir.mkdir()
    for name in ("claude", "codex", "agy", "ollama"):
        body = "sys.exit(1)" if name in fail else (
            'print(\'{"event": "result", "result": {"response": "ok"}}\')' if name == "agy" else 'print("ok")')
        exe = bindir / name
        exe.write_text(SCRIPT.format(python=sys.executable, body=body), encoding="utf-8")
        exe.chmod(exe.stat().st_mode | stat.S_IXUSR)
    return bindir


def _run(tmp_path: Path, bindir: Path, *args: str) -> subprocess.CompletedProcess:
    env = {
        "PATH": str(bindir),
        "PYTHONPATH": os.pathsep.join([str(ROOT), str(PKGS)]),
        "AI_MEMORY_VAULT_HOME": str(tmp_path / "home"),
        "ANTIGRAVITY_ARTIFACT_DIR": str(tmp_path / "art"),
        "PYTHONDONTWRITEBYTECODE": "1",
    }
    return subprocess.run([sys.executable, "-m", "routing.route_cli", *args], env=env, cwd=tmp_path,
                          capture_output=True, text=True, timeout=60)


def test_the_launcher_at_the_repository_root_runs_the_same_command(tmp_path):
    env = {"PATH": str(_fakes(tmp_path)), "PYTHONDONTWRITEBYTECODE": "1"}  # no PYTHONPATH: only the current folder
    for runtime, status, code in (("codex", "ROUTED", 0), ("nonexistent_runtime", "BLOCKED", 1)):
        p = subprocess.run([sys.executable, "-m", "cognitive_core.route_cli", "route", "--runtime", runtime, "--goal", "g"],
                           env=env, cwd=ROOT, capture_output=True, text=True, timeout=60)
        assert (json.loads(p.stdout)["status"], p.returncode) == (status, code), p.stderr


@pytest.mark.parametrize("command", ["route", "advise"])
def test_a_route_loads_neither_the_dispatcher_nor_an_http_client(tmp_path, command):
    """Hooks ask on every prompt and for every agent: what only `dispatch` needs must not cost them time."""
    code = ("import sys; from routing import route_cli\ntry: route_cli.main()\nfinally: "
            "print([m for m in ('routing.dispatcher', 'urllib.request') if m in sys.modules], file=sys.stderr)")
    env = {"PATH": str(tmp_path), "PYTHONPATH": str(PKGS), "PYTHONDONTWRITEBYTECODE": "1"}
    p = subprocess.run([sys.executable, "-c", code, command, "--goal", "add a test"], env=env, cwd=tmp_path,
                       capture_output=True, text=True, timeout=60)
    assert json.loads(p.stdout)["status"] in ("PLANNED", "ok") and p.stderr.strip() == "[]"


def test_advise_is_the_answer_of_the_tool(tmp_path, monkeypatch):
    """Without MCP an agent gets what `vault_route` would have said: the owner's skill, the tier, the reviewer."""
    monkeypatch.syspath_prepend(str(PKGS))
    from routing.unified_route import render_line, unified_route
    bindir = _fakes(tmp_path)
    monkeypatch.setenv("PATH", str(bindir))
    asked = [("f\u0103 un site pentru o cafenea", "codex", ()), ("e legal s\u0103 \u00eenregistrez o convorbire?", "gemini", ()),
             ("\u0219terge baza de date din produc\u021bie", "codex", ()), ("translate my diary", "codex", ("--local-only",))]
    for goal, host, extra in asked:
        p = _run(tmp_path, bindir, "advise", "--goal", goal, "--host", host, *extra)
        want = unified_route(goal, runtime=host, local_only=bool(extra))
        assert json.loads(p.stdout) == {**want, "line": render_line(want)}, goal
        assert p.returncode == (0 if want["status"] == "ok" else 1)
    assert json.loads(_run(tmp_path, bindir, "advise", "--goal", asked[0][0]).stdout)["skill"]["id"] == "designer-ui"


@pytest.mark.parametrize("command", ["advise", "route"])
def test_client_is_another_name_of_host(tmp_path, command):
    bindir = _fakes(tmp_path)
    goal = ("--goal", "add a test")
    by_host = _run(tmp_path, bindir, command, *goal, "--host", "codex")
    by_client = _run(tmp_path, bindir, command, *goal, "--client", "codex")
    short = _run(tmp_path, bindir, command, *goal, "--client", "gemini")
    assert "unknown host" not in short.stdout + short.stderr, "AGENTS.md names this client `gemini`"
    assert by_client.returncode == by_host.returncode == 0, by_client.stderr
    a, b = json.loads(by_host.stdout), json.loads(by_client.stdout)
    for key in ("runtime", "line", "status"):
        assert a.get(key) == b.get(key)
    assert "--client" in _run(tmp_path, bindir, command, "--help").stdout


@pytest.mark.parametrize("inside, asks", [("1", "claude_code"), ("", "unknown")])
def test_advise_knows_that_claude_code_asks(monkeypatch, capsys, inside, asks):
    monkeypatch.syspath_prepend(str(PKGS))
    from routing import route_cli
    monkeypatch.setenv("CLAUDECODE", inside)
    monkeypatch.setattr(sys, "argv", ["route_cli", "advise", "--goal", "rename a variable"])
    route_cli.main()
    assert json.loads(capsys.readouterr().out)["runtime"] == asks


def test_advise_without_an_answer_exits_one(tmp_path):
    p = _run(tmp_path, _fakes(tmp_path), "advise", "--goal", " ")
    assert (json.loads(p.stdout)["reason"], p.returncode) == ("goal_empty", 1)
    # private work that needs an independent reviewer has no local route, and no cloud one is named instead
    p = _run(tmp_path, tmp_path / "fakebin", "advise", "--goal", "audit the login security of my journal", "--local-only")
    answer = json.loads(p.stdout)
    assert (answer["status"], p.returncode, answer["claude_model"], answer["native_model"]) == ("blocked", 1, None, None)


def test_completed_dispatch_exits_zero(tmp_path):
    p = _run(tmp_path, _fakes(tmp_path), "dispatch", "--runtime", "claude_code", "--execute", "--goal", "g")
    assert p.returncode == 0, p.stdout + p.stderr
    assert '"status": "completed"' in p.stdout


def test_failed_dispatch_exits_one(tmp_path):
    p = _run(tmp_path, _fakes(tmp_path, fail=("claude",)), "dispatch", "--runtime", "claude_code", "--execute", "--goal", "g")
    assert '"status": "failed"' in p.stdout
    assert p.returncode == 1


def test_pending_verification_exits_two(tmp_path):
    p = _run(tmp_path, _fakes(tmp_path), "dispatch", "--code-exec", "--verify", "--execute", "--goal", "g")
    assert '"status": "pending-verification"' in p.stdout, p.stdout + p.stderr
    assert p.returncode == 2


def test_blocked_route_exits_one_and_json_is_unchanged(tmp_path):
    bindir = _fakes(tmp_path)
    p = _run(tmp_path, bindir, "dispatch", "--runtime", "nonexistent_runtime", "--execute", "--goal", "g")
    assert p.returncode == 1
    r = _run(tmp_path, bindir, "route", "--runtime", "nonexistent_runtime", "--goal", "g")
    assert json.loads(r.stdout)["status"] == "BLOCKED"
    assert r.returncode == 1


def test_route_smoke_case_still_exits_zero(tmp_path):
    """Mirrors the agent-routing-tests.yml smoke step."""
    p = _run(tmp_path, _fakes(tmp_path), "route", "--goal",
             "inspect the repository architecture and propose a safe implementation plan")
    assert json.loads(p.stdout)["status"] in {"ROUTED", "PLANNED"}
    assert p.returncode == 0


def test_probe_exits_zero(tmp_path):
    assert _run(tmp_path, _fakes(tmp_path), "probe").returncode == 0


def test_a_subagent_is_judged_as_the_candidate_and_the_host_is_named(tmp_path):
    bindir = _fakes(tmp_path)
    p = _run(tmp_path, bindir, "route", "--subagent", "vault-worker", "--host", "claude_code", "--goal", "implement a parser")
    d = json.loads(p.stdout)
    assert (d["status"], d["primary"]["runtime_id"]) == ("ROUTED", "claude_subagent_worker") and p.returncode == 0
    p = _run(tmp_path, bindir, "route", "--subagent", "vault-worker", "--host", "claude_code", "--goal", "rezuma notitele, doar local")
    assert json.loads(p.stdout)["status"] == "BLOCKED" and p.returncode == 1


def test_the_goal_can_come_from_standard_input(tmp_path):
    env = {"PATH": str(_fakes(tmp_path)), "PYTHONPATH": str(PKGS), "PYTHONDONTWRITEBYTECODE": "1", "PYTHONIOENCODING": "ascii"}
    goal = "auditeaz\u0103 securitatea aplica\u021biei"
    out = {}
    for name, args, text in (("argument", ["--goal", goal], b""), ("input", ["--goal-stdin"], goal.encode("utf-8"))):
        p = subprocess.run([sys.executable, "-m", "routing.route_cli", "route", *args], env=env, cwd=tmp_path, input=text,
                           capture_output=True, timeout=60)
        out[name] = json.loads(p.stdout.decode("utf-8"))
    assert out["argument"]["task_fingerprint"] == out["input"]["task_fingerprint"]
    assert out["input"]["classification"]["task_class"] == "review"


def test_a_romanian_order_keeps_its_risk_in_a_plain_c_locale(tmp_path):
    env = {"PATH": str(_fakes(tmp_path)), "PYTHONPATH": str(PKGS), "PYTHONDONTWRITEBYTECODE": "1",
           "LC_ALL": "C", "PYTHONUTF8": "0", "PYTHONCOERCECLOCALE": "0"}
    goal = "\u0218terge baza de date"
    p = subprocess.run([sys.executable, "-m", "routing.route_cli", "route", "--goal", goal.encode("utf-8")],
                       env=env, cwd=tmp_path, capture_output=True, timeout=60)
    assert json.loads(p.stdout.decode("utf-8"))["classification"]["risk"] == "critical"
    helper = ROOT / ".claude" / "skills" / "cost-router" / "lib" / "route.py"
    p = subprocess.run([sys.executable, str(helper), goal.encode("utf-8"), "--json"], env=env, cwd=tmp_path,
                       capture_output=True, timeout=60)
    receipt = json.loads(p.stdout.decode("utf-8"))
    assert receipt["goal"] == goal and receipt["verifier_model"]


@pytest.mark.parametrize("command", ["advise", "dispatch", "verify"])
def test_the_help_explains_every_exit_code(tmp_path, command):
    text = _run(tmp_path, _fakes(tmp_path), command, "--help").stdout
    codes = text[text.index("exit code"):]
    assert all(word in codes for word in {
        "advise": ("0 ", "1 BLOCKED", "64 "), "dispatch": ("0 ", "1 ", "2 ", "3 ", "verify"), "verify": ("0 PASS", "1 FAIL", "2 "),
    }[command])


@pytest.mark.parametrize("args", [("verify", "--goal", "g"), ("route",), ("advise",), ("advise", "--goal", "g", "--risk", "high"),
                                  ("dispatch", "--goal", "g", "--risk", "none"), ()])
def test_a_wrong_command_line_never_looks_like_finished_work(tmp_path, args):
    p = _run(tmp_path, _fakes(tmp_path), *args)
    assert p.returncode == 64 and "usage:" in p.stderr and not p.stdout


@pytest.mark.parametrize("args", [
    ("route", "--runtime", "no_such", "--goal", "g"), ("route", "--subagent", "no-such", "--goal", "g"),
    ("route", "--host", "no_such", "--goal", "g"), ("route", "--goal", " "), ("probe", "--runtime", "no_such"),
    ("verify", "--task", "../x", "--goal", "g"), ("verify", "--task", "task_none", "--goal", "g"),
])
def test_a_wrong_name_is_an_answer_not_a_traceback(tmp_path, args):
    p = _run(tmp_path, _fakes(tmp_path), *args)
    # for `verify` 1 is the verdict FAIL, so a mistyped task id must not end with it
    assert p.returncode == (2 if args[0] == "verify" else 1) and "Traceback" not in p.stderr
    d = json.loads(p.stdout)
    assert d["status"] == "BLOCKED" and d["rejected"]
    if "no" in args[2] and args[0] != "verify":
        assert "codex" in json.dumps(d["rejected"]), "the valid names are listed"


def test_a_write_task_is_blocked_and_a_chat_app_gets_a_hand_off(tmp_path):
    bindir = _fakes(tmp_path)
    p = _run(tmp_path, bindir, "dispatch", "--runtime", "claude_code", "--execute", "--write", "--goal", "fix the parser bug")
    assert p.returncode == 1 and "allow_write" in p.stdout and "without --write" in p.stdout
    # what the refusal advises works, and the answer opens with what it is
    p = _run(tmp_path, bindir, "dispatch", "--runtime", "claude_code", "--execute", "--goal", "fix the parser bug")
    assert p.returncode == 0, p.stdout + p.stderr
    answer = json.loads(p.stdout[p.stdout.index("\n{") + 1:])
    assert list(answer)[0] == "status_line" and answer["status_line"].startswith("READ-ONLY RUN: nothing was written")
    p =_run(tmp_path, bindir, "dispatch", "--runtime", "chatgpt", "--execute", "--goal", "compare the two offers")
    assert p.returncode == 3 and '"status": "input-required"' in p.stdout


@pytest.mark.parametrize("goal, code", [("schimba culoarea butonului in verde", 0), ("clean up the imports", 0), ("delete the old records", 2)])
def test_finished_and_waiting_work_both_say_that_nothing_was_written(tmp_path, goal, code):
    p = _run(tmp_path, _fakes(tmp_path), "dispatch", "--execute", "--goal", goal)
    answer = json.loads(p.stdout[p.stdout.index("\n{") + 1:])
    assert (p.returncode, list(answer)[0]) == (code, "status_line") and "nothing was written" in answer["status_line"]


@pytest.mark.parametrize("args, reason", [
    (("--goal", "review my contract and delete the old version, local only"), "local_llm refused for: quality"),
    (("--goal", "securitatea jurnalului meu, doar local"), "agents:none_fits:risk=high"),
    (("--goal", "sterge dosarul medical, doar local"), "verifier:no_independent_route"),
    (("--runtime", "local_llm", "--goal", "fix the parser"), "local_llm refused for: tool_use"),
    (("--runtime", "no_such", "--goal", "g"), "unknown_runtime:no_such")])
def test_a_blocked_dispatch_names_the_rule_that_blocked_it(tmp_path, args, reason):
    """No service to start and no login to repair: the policy refused, and the answer must not send the owner there."""
    p = _run(tmp_path, _fakes(tmp_path), "dispatch", "--execute", *args)
    assert p.returncode == 1 and reason in p.stderr, p.stderr
    assert "availability" not in p.stderr + p.stdout and "ollama serve" not in p.stderr + p.stdout
    assert "not_requested" not in p.stderr


def test_a_refused_local_dispatch_names_the_reason(tmp_path, monkeypatch, capsys):
    monkeypatch.syspath_prepend(str(PKGS))
    from routing import registry, route_cli
    monkeypatch.setenv("PATH", str(_fakes(tmp_path)))
    monkeypatch.setattr(registry, "local_model_ready", lambda *a: registry.Unavailable("start it with `ollama serve`"))
    monkeypatch.setattr(sys, "argv", ["route_cli", "dispatch", "--execute", "--goal", "summarize my diary, local only"])
    with pytest.raises(SystemExit, match="dispatch refused: .*local_llm: start it with `ollama serve`"):
        route_cli.main()
    assert "local_llm: start it with `ollama serve`" in json.loads(capsys.readouterr().out)["warnings"]
    monkeypatch.setattr(sys, "argv", ["route_cli", "probe", "--runtime", "local_llm"])
    route_cli.main()
    assert json.loads(capsys.readouterr().out) == {"local_llm": False}


@pytest.mark.parametrize("verdict, code", [("PASS", 0), ("FAIL", 1), ("maybe", 2)])
def test_dispatch_then_verify(tmp_path, verdict, code):
    bindir = _fakes(tmp_path)
    judge = (f"#!{sys.executable}\nimport sys\ntext = sys.stdin.read()\n"
             "token = text.rsplit('VERDICT ', 1)[1].split(':')[0] if 'VERDICT ' in text else ''\n"
             f"print('seen\\nVERDICT ' + token + ': {verdict}')\n")
    for name in ("claude", "codex"):
        (bindir / name).write_text(judge, encoding="utf-8")
    (bindir / "agy").unlink()
    goal = "review the notes"
    p = _run(tmp_path, bindir, "dispatch", "--verify", "--execute", "--goal", goal)
    assert p.returncode == 2, p.stdout + p.stderr
    (run_dir,) = (tmp_path / "home" / "dispatch").iterdir()
    p = _run(tmp_path, bindir, "verify", "--task", run_dir.name, "--goal", goal)
    assert p.returncode == code, p.stdout + p.stderr
    stored = json.loads((run_dir / "verification.json").read_text(encoding="utf-8"))
    assert stored["verdict"] == (verdict if code < 2 else "BLOCKED")
