"""native/gate.rs, the optional compiled fast path in front of hook_enforce_route.py.

The program may only do two things: stay silent where the Python hook certainly stays silent, or hand the call over
unchanged. The tests compile it with the local rustc and compare it with the hook. A small stand-in for `python3`
shows whether a call was handed over, and with which bytes.

Threat model: the payload, the opened project and its environment are untrusted, and no denial of the hook may be
lost. Probed: payloads two parsers could read differently, role names in odd forms, session ids with path characters,
half-written state files, a program built for another hook, a project directory with its own python3, a note that
belongs to another subagent or session, router calls in every form that leaves a receipt.
"""
from __future__ import annotations

import contextlib
import hashlib
import importlib.util
import inspect
import io
import json
import os
import random
import re
import shutil
import subprocess
import sys
import threading
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from types import SimpleNamespace

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import cost_router_isolation as isolation  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
HOOK = SKILL / "hook_enforce_route.py"
SOURCE = SKILL / "native" / "gate.rs"
EXE = ".exe" if os.name == "nt" else ""
SID = "3f2b8c1e-5d47-4a90-b6e1-0c9d7a8f2e34"  # the form real sessions have: a shorter one would hide a lost character
OTHER_SIDS = ("A.b_C-9", "x" * 128)
RUSTC = shutil.which("rustc")
needs_rustc = pytest.mark.skipif(RUSTC is None, reason="rustc is not installed: the native gate is not compiled here")

# `python3` for these tests: it answers the launcher's probe, else records its input and answers what it is told to.
STAND_IN = r'''
use std::{env, fs, io::{self, Read}, process::exit};
fn main() {
    let args: Vec<String> = env::args().skip(1).collect();
    let code = |name: &str| env::var(name).ok().and_then(|v| v.parse().ok()).unwrap_or(0);
    if args[0] == "-c" { exit(code("STAND_IN_PROBE")); }
    let mut input = Vec::new();
    io::stdin().read_to_end(&mut input).unwrap();
    let log = env::var("STAND_IN_LOG").unwrap();
    fs::write(&log, &input).unwrap();
    fs::write(log + ".args", args.join("\n")).unwrap();
    print!("answer");
    eprint!("note");
    exit(code("STAND_IN_CODE"));
}
'''


def _compile(source: str, target: Path, *options: str, **env: str) -> Path:
    target.parent.mkdir(parents=True, exist_ok=True)
    code = target.parent / (target.stem + ".rs")
    code.write_text(source, encoding="utf-8")
    r = subprocess.run([RUSTC, "--edition", "2021", *options, "-o", str(target), str(code)], capture_output=True,
                       text=True, encoding="utf-8", cwd=target.parent, env={**os.environ, **env})
    assert r.returncode == 0, r.stderr
    return target


def _compile_gate(source: str, target: Path, *options: str) -> Path:
    digest = hashlib.sha256(HOOK.read_bytes()).hexdigest()
    return _compile(source, target, *options, COST_ROUTER_HOOK_SHA256=digest)


@pytest.fixture(scope="module")
def built(tmp_path_factory):
    d = tmp_path_factory.mktemp("native")
    _compile(STAND_IN, d / "path" / f"python3{EXE}")
    return SimpleNamespace(gate=_compile_gate(SOURCE.read_text(encoding="utf-8"), d / f"gate{EXE}", "-O", "-D", "warnings"),
                           path=d / "path")


@pytest.fixture(scope="module")
def enf():
    saved = list(sys.path), set(sys.modules)
    spec = importlib.util.spec_from_file_location("cr_enforce_native", HOOK)
    mod = importlib.util.module_from_spec(spec)
    isolation.purge()
    spec.loader.exec_module(mod)
    yield mod
    sys.path[:] = saved[0]
    for name in set(sys.modules) - saved[1]:
        sys.modules.pop(name, None)


# ---- one call -------------------------------------------------------------------------------------------------------

def _payload(**over) -> dict:
    """What Claude Code sends before a tool call; None removes a field."""
    call = {"session_id": SID, "transcript_path": f"/h/.claude/projects/p/{SID}.jsonl", "cwd": "/w",
            "permission_mode": "default", "hook_event_name": "PreToolUse", "tool_name": "Edit",
            "tool_input": {"file_path": "/w/a.py", "old_string": "a", "new_string": "ă \u201d \U0001f600"},
            "tool_use_id": "toolu_01", **over}
    return {k: v for k, v in call.items() if v is not None}


def _state(**over) -> dict:
    return {"task_class": "implement", "model": "sonnet", "subagent": "vault-worker", "prompt_hash": "h1",
            "delegated": False, "main_calls": 5, "vault_routed": False, "direct": False, "epoch": "e1", "format": 1, **over}


def _raw(value) -> bytes:
    return value if isinstance(value, bytes) else json.dumps(value).encode("utf-8")


ASKED = {"ask:h1": True, "ask:a1": True}  # what questions() leaves behind for the job h1 and the agent a1


def _cache(home: Path) -> Path:
    return home / ".claude" / "cache" / "cost-router"


def _prepare(home: Path, state=None, marker=None, call=None) -> None:
    """State and marker belong to SID, or to the session of the call when that is one of OTHER_SIDS. A dict in place of
    the marker names the files next to the state. The critical questions count as asked unless it names a `.seen` file."""
    sid = call["session_id"] if isinstance(call, dict) and call.get("session_id") in OTHER_SIDS else SID
    shutil.rmtree(home, ignore_errors=True)
    _cache(home).mkdir(parents=True)
    if state is not None:
        (_cache(home) / f"route-{sid}.json").write_bytes(_raw(state))
    files = marker if isinstance(marker, dict) else {} if marker is None else {f"route-{sid}.delegated": marker}
    for name, content in {f"route-{sid}.seen": ASKED, **files}.items():
        (_cache(home) / name).write_bytes(_raw(content))


def _steers_the_hook(name: str) -> bool:
    return name.upper().startswith(("COST_ROUTER", "BASH_", "CLAUDE_CODE_")) or "PROMPT_CACHING" in name.upper()


def _env(home: Path, path=None, **extra: str) -> dict:
    env = {k: v for k, v in os.environ.items() if not _steers_the_hook(k)}
    env.update({"HOME": str(home), "USERPROFILE": str(home), "PYTHONDONTWRITEBYTECODE": "1"}, **extra)
    if path is not None:
        env["PATH"] = str(path)
    return env


def _snapshot(home: Path) -> dict:
    return {p.relative_to(home).as_posix(): p.read_bytes() for p in home.rglob("*") if p.is_file()}


def _alone(gate: Path, built, home: Path, raw: bytes, hook: Path = HOOK, **extra: str) -> bool:
    """True when the program answered on its own. When it handed over, everything must have passed unchanged."""
    log = home.parent / "handed-over"
    for f in (log, Path(f"{log}.args")):
        f.unlink(missing_ok=True)
    before = _snapshot(home)
    r = subprocess.run([str(gate), str(hook)], input=raw, capture_output=True, timeout=30,
                       env=_env(home, built.path, STAND_IN_LOG=str(log), **extra))
    assert _snapshot(home) == before
    if not log.exists():
        assert (r.returncode, r.stdout, r.stderr) == (0, b"", b"")
        return True
    assert (r.returncode, r.stdout, r.stderr) == (0, b"answer", b"note")
    assert log.read_bytes() == raw and Path(f"{log}.args").read_text(encoding="utf-8") == f"-I\n{hook}"
    return False


def _hook_in_process(enf, home: Path, raw: bytes, monkeypatch, extra: dict):
    """(exit code, output, state unchanged) of the hook's own entry point; a process per case would take minutes."""
    out, before = io.StringIO(), _snapshot(home)
    with monkeypatch.context() as m:
        for name in filter(_steers_the_hook, list(os.environ)):
            m.delenv(name)
        for name, value in {"HOME": str(home), "USERPROFILE": str(home), **extra}.items():
            m.setenv(name, value)
        m.setattr(sys, "stdin", SimpleNamespace(buffer=io.BytesIO(raw)))
        with contextlib.redirect_stdout(out):
            code = enf._entry()
    return code, out.getvalue(), _snapshot(home) == before


# ---- the cases by name ----------------------------------------------------------------------------------------------

ROUTE = "python -m routing.route_cli route --goal x"


def _agent_command(**tool_input) -> dict:
    return _payload(agent_id="a1", agent_type="vault-worker", tool_name="Bash", tool_input={"command": "ls", **tool_input})


def _command(command, tool: str = "Bash") -> dict:
    return _payload(tool_name=tool, tool_input={"command": command})


LONG = _agent_command(timeout=600_000)
SEEN = f"route-{SID}.seen"
TOLD = {SEEN: {"pre:toolu_00": 1, "cache:a1": True}}  # what cache_note() leaves behind for the agent a1
EDIT = _payload(agent_id="a1", agent_type="general-purpose")
NO_ROUTER_CALL = {  # commands with the word in them that _tokens() refuses; most hold only one sign that it refuses
    "a chain": "cd /w && cat route.py", "a list": "cat route.py; ls", "a pipe": "cat route.py | head",
    "a redirect": "cat < route.py", "an output file": "ls > route.txt", "a group": "{ cat route.py", "the end of a group": "cat route.py }",
    "a subshell": "( cat route.py", "the end of a subshell": "cat route.py )",
    "a here-document": "cat <<'E'\nroute\nE", "a script": "cat route.py\nls", "a script with old line ends": "cat route.py\rls",
    "a loop": "for f in route.py x; do cat $f; done", "a substitution": 'echo "$(cat route.py)"', "a backtick": "echo `cat route.py`",
    "a NUL": "cat route.py\0", "a comment": "ls #route", "a comment after a tab": "ls\t#route",
    "an unfinished quote": f"{ROUTE} 'x", "2,001 characters": ROUTE.ljust(2001, "x"),
    "a router call in a chain": f"cd /w && {ROUTE}",
}

QUIET = {  # name: (payload, state, marker or files, environment)
    "a subagent that knows about its cache": (LONG, None, TOLD, {}),
    "a subagent that knows, in a full note file": (  # SEEN_MAX entries in lib/route_state.py
        LONG, None, {SEEN: {**{f"pre:toolu_{n:024}": True for n in range(499)}, "cache:a1": True}}, {}),
    "a subagent that knows, with a raised default limit": (_agent_command(), _state(), TOLD, {"BASH_DEFAULT_TIMEOUT_MS": "600000"}),
    "a subagent that knows, in PowerShell": ({**LONG, "tool_name": "PowerShell"}, None, TOLD, {}),
    "a subagent whose id has outer spaces": ({**LONG, "agent_id": " a1"}, None, {SEEN: {"cache: a1": True}}, {}),
    **{f"route in {name}": (_command(c), _state(subagent=None), None, {}) for name, c in NO_ROUTER_CALL.items()},
    "route in a chain after delegation": (_command("cat route.py | head", "PowerShell"), _state(), b"e1", {}),
    "no state": (_payload(), None, None, {}),
    "no session id": (_payload(session_id=None), _state(), None, {}),
    "a session id with path characters": (_payload(session_id="../../evil"), _state(), None, {}),
    "a session id that is a directory": (_payload(session_id=".."), _state(), None, {}),
    "a session id that is too long": (_payload(session_id="a" * 129), _state(), None, {}),
    "a call of a subagent": ({**EDIT, "tool_name": "Read"}, _state(), {SEEN: {}}, {}),
    "an edit of a subagent that was asked": (EDIT, _state(), None, {}),
    "a file of a subagent that was asked": ({**EDIT, "tool_name": "Write"}, _state(), {SEEN: {"ask:a1": True}}, {}),
    "an edit of a role that holds the questions": ({**EDIT, "agent_type": "vault-worker"}, _state(), {SEEN: {}}, {}),
    "a file of a role that holds the questions": (
        {**EDIT, "agent_type": " Workflow-Step ", "tool_name": "Write"}, _state(), {SEEN: {}}, {}),
    "a shell call of a subagent": (_agent_command(), _state(), None, {}),
    "a subagent that waits two minutes": (_agent_command(timeout=120_000), _state(), None, {"BASH_DEFAULT_TIMEOUT_MS": "600000"}),
    "a subagent known by its transcript": (
        {**_command("ls"), "transcript_path": "C:\\h\\s1\\subagents\\agent-a.jsonl"},  # hygiene: intentional-absolute-path
        _state(), None, {}),
    "switched off": (_payload(), _state(), None, {"COST_ROUTER_OFF": " True "}),
    "not enforced": (_payload(), _state(), None, {"COST_ROUTER_ENFORCE": "0"}),
    "a route for the main session": (_payload(), _state(subagent=None), None, {}),
    "a shell command": (_payload(tool_name="Bash", tool_input={"command": "ls"}), _state(subagent=None), None, {}),
    "delegated in the state": (_payload(), _state(delegated=True), None, {}),
    "delegated by marker": (_payload(), _state(), b" e1\n", {}),
    "a state without a format": (_payload(), {"subagent": None, "prompt_hash": "h1"}, None, {}),
    "a session id between spaces": (_payload(session_id=f" {SID} "), _state(subagent=None), None, {}),
}


def _text(call: dict, old: str, new: str) -> bytes:
    raw = json.dumps(call)
    assert old in raw
    return raw.replace(old, new, 1).encode("utf-8")


UNTOLD = {  # the hook has a note for each of these
    "a subagent that was not told": (LONG, _state(), None, {}),
    "the note of another subagent": (LONG, None, {SEEN: {"cache:a2": True, "cache:a11": True, "cache:A1": True, "cache:": True}}, {}),
    "another entry with the name of the subagent": (LONG, None, {SEEN: {"a1": True, "pre:a1": 1}}, {}),
    "a note in the file of another session": (LONG, None, {"route-other.seen": {"cache:a1": True}}, {}),
    "a note for the id without its spaces": ({**LONG, "agent_id": " a1"}, None, TOLD, {}),
    "a subagent without an id": (
        {**LONG, "agent_id": "", "transcript_path": "/h/s/subagents/agent-b.jsonl"}, None, {SEEN: {"cache:": True, "cache:None": True}}, {}),
    "a subagent without a session id": ({**LONG, "session_id": ""}, None, {"route-.seen": {"cache:a1": True}}, {}),
    "a subagent whose session id is a directory": ({**LONG, "session_id": ".."}, None, {"route-...seen": {"cache:a1": True}}, {}),
    "a subagent whose session id leaves the folder": ({**LONG, "session_id": f"/../route-{SID}"}, None, TOLD, {}),
    "an empty note file": (LONG, None, {SEEN: b""}, {}),
    "a note file that is a list": (LONG, None, {SEEN: ["cache:a1"]}, {}),
    "a note file that is a text": (LONG, None, {SEEN: "cache:a1"}, {}),
    "a note file with a byte order mark": (LONG, None, {SEEN: b'\xef\xbb\xbf{"cache:a1": true}'}, {}),
    "a note file in another encoding": (LONG, None, {SEEN: b'{"cache:a1": true, "x": "\xff"}'}, {}),
}
FREE = _state(subagent=None)
UNASKED = {  # the hook has the critical questions for each of these
    "a first edit for the job": (_payload(), FREE, {SEEN: {}}, {}),
    "a first file for the job": (_payload(tool_name="Write"), FREE, {SEEN: {}}, {}),
    "a first notebook for the job": (_payload(tool_name="NotebookEdit"), FREE, {SEEN: {}}, {}),
    "a first edit after delegation": (_payload(), _state(delegated=True), {SEEN: {}}, {}),
    "the questions of another job": (_payload(), FREE, {SEEN: {"ask:h2": True, "ask:h11": True, "ask:": True, "h1": True}}, {}),
    "another note with the name of the job": (_payload(), FREE, {SEEN: {"cache:h1": True}}, {}),
    "questions in the file of another session": (_payload(), FREE, {"route-other.seen": ASKED, SEEN: {}}, {}),
    "a job without a hash": (_payload(), _state(subagent=None, prompt_hash=""), {SEEN: {"ask:": True}}, {}),
    "a first edit of a subagent": (EDIT, _state(), {SEEN: {}}, {}),
    "a first file of a subagent": ({**EDIT, "tool_name": "Write"}, _state(), {SEEN: {}}, {}),
    "a first notebook of a subagent": ({**EDIT, "tool_name": "NotebookEdit"}, _state(), {SEEN: {}}, {}),
    "a first edit of a role with a similar name": ({**EDIT, "agent_type": "my-vault-worker"}, _state(), {SEEN: {}}, {}),
    "the questions of another subagent": (EDIT, _state(), {SEEN: {"ask:a2": True, "ask:a11": True, "ask:": True, "a1": True}}, {}),
    "a subagent that only knows about its cache": (EDIT, _state(), TOLD, {}),
    "a first edit of a subagent without an id": (
        {**EDIT, "agent_id": "", "transcript_path": "/h/s/subagents/agent-b.jsonl"}, _state(), {SEEN: {"ask:": True, "ask:None": True}}, {}),
}
WRAPPER = (SKILL / "lib" / "vault_router.py").as_posix()
ROUTER_CALLS = [
    ROUTE, ROUTE.replace(" ", "\t"), "py -m routing.'rou'te_cli \"ro\"ute", "python -m cognitive_core.route_cli dispatch --goal x",
    "py -3 -m routing.route_cli route --goal x", "uv run python -m routing.route_cli route --goal x",
    "env PYTHONPATH=a/b python3 -X utf8 -m routing.route_cli route --goal x", f'python3 -I "{WRAPPER}" route --goal x',
    f"A=1 python -I {WRAPPER} route --goal x", "python ~/.claude/skills/cost-router/lib/vault_router.py route --goal x",
    f'{ROUTE} "a; b | c > d (e) {{f}} & <g> # h"', f"{ROUTE} 'say \"x; y'", f'{ROUTE} "it\'s; done"', f"{ROUTE} a#b", f"{ROUTE} ''#1",
    f"{ROUTE} $HOME", f"{ROUTE} a\\", f"{ROUTE}\u00a0y", f"{ROUTE} \u0103\u021b\u0219 \U0001f600", ROUTE.ljust(2000, "x"), ROUTE.ljust(2000, "\u0103"),
    ROUTE.ljust(2000, "\U0001f600"), *(f"{ROUTE}{c}#1" for c in "\x0b\x0c\u00a0"),
]

HANDED_OVER = {
    **UNTOLD,
    **UNASKED,
    "a subagent that waits longer and was only asked": (LONG, _state(), None, {}),
    **{f"router call {i}": (_command(c), _state(subagent=None), None, {}) for i, c in enumerate(ROUTER_CALLS)},
    "a router call in PowerShell": (_command(ROUTE, "PowerShell"), _state(delegated=True), None, {}),
    "a note file above the size limit": (LONG, None, {SEEN: _raw(TOLD[SEEN]) + b" " * (1 << 20)}, {}),
    "a guarded role that knows about its cache": ({**LONG, "agent_type": "dfir-analyst"}, None, TOLD, {}),
    "a call to count with route in a chain": (_command("cat route.py | head"), _state(), None, {}),
    "a call to count": (_payload(), _state(), None, {}),
    **{f"a call to count in session {sid[:8]}": (_payload(session_id=sid), _state(), None, {}) for sid in OTHER_SIDS},
    "a subagent that waits longer": (_agent_command(timeout=120_001), None, None, {}),
    "a subagent that waits longer in PowerShell": (
        {**_agent_command(timeout=600_000), "tool_name": "PowerShell"}, None, None, {}),
    "a subagent whose commands may take longer": (_agent_command(), None, None, {"BASH_DEFAULT_TIMEOUT_MS": "600000"}),
    "a subagent whose limit counts as none": (_agent_command(timeout=0), None, None, {"BASH_DEFAULT_TIMEOUT_MS": "600000"}),
    "a limit that is no number": (_agent_command(timeout="600000"), None, None, {}),
    "a limit with an exponent": (_text(_agent_command(timeout="@"), '"@"', "6e5"), None, None, {}),
    "fable-executor": (_payload(agent_type="fable-executor", agent_id="a1"), None, None, {}),
    "fable-executor, switched off": (_payload(agent_type="fable-executor"), None, None, {"COST_ROUTER_OFF": "1"}),
    "fable-executor of a plugin": (_payload(agent_type="p:Fable-Executor ", agent_id="a1"), None, None, {}),
    "dfir-analyst": (_payload(agent_type=" DFIR-Analyst", agent_id="a1"), None, None, {}),
    "test-author": (_payload(agent_type="test-author", agent_id="a1"), None, None, {}),
    "a role that is no text": (_payload(agent_type=["fable-executor"], agent_id="a1"), None, None, {}),
    "a role in look-alike letters": (_payload(agent_type="f\u0430ble-executor", agent_id="a1"), None, None, {}),
    "an agent id Python strips to nothing": (_payload(agent_id="\u2003"), _state(), None, {}),
    "an agent id that is no text": (_payload(agent_id=0), _state(), None, {}),
    "a session id Python strips": (_payload(session_id=f"\x1c{SID}\u00a0"), _state(), None, {}),
    "a session id that is no text": (_payload(session_id=7), None, None, {}),
    "a file named subagents": ({**_command("ls"), "transcript_path": "/h/p/subagents"}, _state(), None, {}),
    **{f"a transcript in {name}": ({**_command("ls"), "transcript_path": f"/h/{name}/a.jsonl"}, _state(), None, {})
       for name in ("Subagents", "subagents-x", "x-subagents")},
    **{f"COST_ROUTER_OFF is {word}": (_payload(), _state(), None, {"COST_ROUTER_OFF": word}) for word in ("off", "no", "false")},
    "switched off with another word": (_payload(), _state(), None, {"COST_ROUTER_OFF": "0", "COST_ROUTER_ENFORCE": "1"}),
    "a router receipt": (_payload(tool_name="Bash", tool_input={"command": ROUTE}), _state(subagent=None), None, {}),
    "a quoted router receipt": (
        _payload(tool_name="PowerShell", tool_input={"command": "py -m routing.'rou'te_cli \"ro\"ute"}),
        _state(delegated=True), None, {}),
    "a command that is no text": (_payload(tool_name="Bash", tool_input={"command": [ROUTE]}), _state(subagent=None), None, {}),
    "a shell call without its input": (_payload(tool_name="Bash", tool_input=ROUTE), _state(subagent=None), None, {}),
    "another format": (_payload(), _state(subagent=None, format=2), None, {}),
    "a format that is no number": (_payload(), _state(subagent=None, format=True), None, {}),
    "a state that is no object": (_payload(), [], None, {}),
    "a state with a byte order mark": (_payload(), b"\xef\xbb\xbf" + _raw(_state(subagent=None)), None, {}),
    "a state above the size limit": (_payload(), _raw(_state(subagent=None)) + b" " * (1 << 20), None, {}),
    "a subagent that is no text": (_payload(), _state(subagent=["vault-worker"]), None, {}),
    "the marker of another prompt": (_payload(), _state(epoch="e2"), b"e1", {}),
    "an epoch Python strips from the marker": (_payload(), _state(epoch="\u00a0e1"), "\u00a0e1".encode(), {}),
    "an empty marker and no epoch": (_payload(), _state(epoch=""), b"", {}),
    "an empty payload": (b"", None, None, {}),
    "a payload that is no object": (b"[1]", None, None, {}),
    "a byte order mark": (b"\xef\xbb\xbf" + _raw(_payload()), None, None, {}),
    "invalid UTF-8": (_raw(_payload(cwd="@")).replace(b"@", b"\xff"), None, None, {}),
    "text after the payload": (_raw(_payload(agent_id="a1")) + b' "agent_type": "fable-executor"', None, None, {}),
    "a key twice": (_text(_payload(agent_id="a1"), '"tool_name"', '"agent_id": "", "tool_name"'), _state(), None, {}),
    "a key twice, once escaped": (
        _text(_payload(agent_id="a1"), '"tool_name"', '"agent\\u005fid": "", "tool_name"'), _state(), None, {}),
    "a key twice inside": (_text(_payload(), '"old_string"', '"file_path": "/", "old_string"'), None, None, {}),
    "a lone surrogate": (_text(_payload(cwd="@"), "@", "\\ud83d"), None, None, {}),
    "a low surrogate first": (_text(_payload(cwd="@"), "@", "\\ude00\\ud83d"), None, None, {}),  # hygiene: intentional-absolute-path
    "a raw control character": (_text(_payload(cwd="@"), "@", "\n"), None, None, {}),
    "an unknown escape": (_text(_payload(cwd="@"), "@", "\\x41"), None, None, {}),
    "NaN": (_text(_payload(cwd="@"), '"@"', "NaN"), None, None, {}),
    "a number with a leading zero": (_text(_payload(cwd="@"), '"@"', "01"), None, None, {}),
    "a number Python refuses": (_text(_payload(cwd="@"), '"@"', "9" * 5000), None, None, {}),
    "a trailing comma": (_text(_payload(), '"toolu_01"}', '"toolu_01",}'), None, None, {}),
    "deep nesting": (_text(_payload(cwd="@"), '"@"', "[" * 70 + "]" * 70), None, None, {}),
}


@needs_rustc
@pytest.mark.parametrize("name", QUIET)
def test_the_common_calls_are_answered_without_python(tmp_path, built, enf, monkeypatch, name):
    call, state, marker, extra = QUIET[name]
    home = tmp_path / "home"
    _prepare(home, state, marker, call)
    assert _alone(built.gate, built, home, _raw(call), **extra)
    decided = []
    monkeypatch.setattr(enf, "decide", decided.append)
    assert _hook_in_process(enf, home, _raw(call), monkeypatch, extra) == (0, "", True)
    assert not decided, "the hook is silent too, but only after its imports"


@needs_rustc
@pytest.mark.parametrize("name", HANDED_OVER)
def test_every_other_call_is_handed_over_unchanged(tmp_path, built, name):
    call, state, marker, extra = HANDED_OVER[name]
    home = tmp_path / "home"
    _prepare(home, state, marker, call)
    assert not _alone(built.gate, built, home, _raw(call), **extra)


@pytest.mark.parametrize("name", UNTOLD)
def test_the_hook_tells_every_subagent_that_was_not_told(tmp_path, enf, monkeypatch, name):
    call, state, files, extra = UNTOLD[name]
    home = tmp_path / "home"
    _prepare(home, state, files)
    code, out, _ = _hook_in_process(enf, home, _raw(call), monkeypatch, extra)
    assert code == 0 and json.loads(out)["hookSpecificOutput"]["additionalContext"] == str(enf.CACHE_NOTE)


@pytest.mark.parametrize("name", UNASKED)
def test_the_hook_asks_everyone_who_was_not_asked(tmp_path, enf, monkeypatch, name):
    from hook_shared import QUESTIONS, QUESTIONS_FOR_THE_SESSION
    call, state, files, extra = UNASKED[name]
    home = tmp_path / "home"
    _prepare(home, state, files)
    code, out, _ = _hook_in_process(enf, home, _raw(call), monkeypatch, extra)
    asked = QUESTIONS if "subagent" in name or "role" in name else QUESTIONS_FOR_THE_SESSION
    assert code == 0 and json.loads(out)["hookSpecificOutput"] == {"hookEventName": "PreToolUse", "additionalContext": asked}
    assert _hook_in_process(enf, home, _raw(call), monkeypatch, extra) == (0, "", True), "asked once"


@pytest.mark.parametrize("command", ROUTER_CALLS, ids=lambda command: f"{command[:60]}-{len(command)}")
def test_every_router_call_leaves_its_receipt(tmp_path, enf, monkeypatch, command):
    home = tmp_path / "home"
    for state in (_state(subagent=None), _state(delegated=True), _state()):
        _prepare(home, state)
        assert _hook_in_process(enf, home, _raw(_command(command)), monkeypatch, {}) == (0, "", False)
        assert {f"route-{SID}.vault_routed", f"route-{SID}.routed_classes"} <= {p.name for p in _cache(home).iterdir()}


@needs_rustc
def test_the_program_reads_the_note_that_the_hook_wrote(tmp_path, built, enf, monkeypatch):
    home = tmp_path / "home"
    for call, words in ((LONG, "prompt cache"), ({**LONG, "agent_id": " b-2 "}, "prompt cache"),
                        ({**LONG, "session_id": f" {OTHER_SIDS[0]}"}, "prompt cache"), (EDIT, "Critical questions"),
                        ({**EDIT, "agent_id": " b-2 "}, "Critical questions"), (_payload(), "before you call this change done")):
        _prepare(home, _state(subagent=None), {SEEN: {}})
        assert not _alone(built.gate, built, home, _raw(call))
        assert words in _hook_in_process(enf, home, _raw(call), monkeypatch, {})[1]
        assert _alone(built.gate, built, home, _raw(call))


@needs_rustc
def test_a_damaged_note_file_is_left_to_python(tmp_path, built, enf, monkeypatch):
    home, whole = tmp_path / "home", _raw(TOLD[SEEN])
    too_deep = b'{"cache:a1": ' + b"[" * 100_000 + b"]" * 100_000 + b"}"
    for damaged in (*(whole[:n] for n in range(len(whole))), too_deep):
        _prepare(home, None, {SEEN: damaged})
        assert not _alone(built.gate, built, home, _raw(LONG)), damaged[:80]
        assert "prompt cache" in _hook_in_process(enf, home, _raw(LONG), monkeypatch, {})[1], damaged[:80]


@needs_rustc
def test_a_note_path_that_cannot_be_read_is_left_to_python(tmp_path, built, enf, monkeypatch):
    home = tmp_path / "home"
    _prepare(home)
    (_cache(home) / SEEN).unlink()
    (_cache(home) / SEEN).mkdir()
    assert not _alone(built.gate, built, home, _raw(LONG))
    assert "prompt cache" in _hook_in_process(enf, home, _raw(LONG), monkeypatch, {})[1]


@needs_rustc
def test_a_half_written_state_file_is_left_to_python(tmp_path, built):
    home, whole = tmp_path / "home", _raw(_state(subagent=None))
    for n in range(0, len(whole), 3):
        _prepare(home, whole[:n])
        assert not _alone(built.gate, built, home, _raw(_payload())), whole[:n]


@needs_rustc
def test_a_state_path_that_cannot_be_read_is_left_to_python(tmp_path, built):
    home = tmp_path / "home"
    _prepare(home)
    (_cache(home) / f"route-{SID}.json").mkdir()
    assert not _alone(built.gate, built, home, _raw(_payload()))


@needs_rustc
def test_a_home_that_python_would_look_up_elsewhere_is_left_to_python(tmp_path, built):
    home = tmp_path / "home"
    _prepare(home)
    for value in ("", "relative"):
        assert not _alone(built.gate, built, home, _raw(_payload()), HOME=value, USERPROFILE=value)


@needs_rustc
def test_a_state_replaced_at_the_same_moment_never_mixes_two_prompts(tmp_path, built):
    """The marker belongs to the first prompt. Whenever the state names the second one, Python has to count."""
    home = tmp_path / "home"
    _prepare(home, _state(epoch="e2"), b"e1")
    target, stop = _cache(home) / f"route-{SID}.json", threading.Event()

    def writer():
        while not stop.is_set():
            tmp = target.with_suffix(".tmp")
            tmp.write_bytes(_raw(_state(epoch="e2", main_calls=random.randrange(10 ** 6))))
            with contextlib.suppress(PermissionError):  # Windows, while the program has the file open
                os.replace(tmp, target)

    thread = threading.Thread(target=writer)
    thread.start()
    log = tmp_path / "handed-over"
    try:
        for _ in range(100):
            log.unlink(missing_ok=True)
            subprocess.run([str(built.gate), str(HOOK)], input=_raw(_payload()), capture_output=True, timeout=30,
                           env=_env(home, built.path, STAND_IN_LOG=str(log)))
            assert log.exists()
    finally:
        stop.set()
        thread.join()


# ---- the hook the program belongs to --------------------------------------------------------------------------------

@needs_rustc
def test_a_program_built_for_another_hook_never_answers_alone(tmp_path, built):
    home, other = tmp_path / "home", tmp_path / "hook_enforce_route.py"
    _prepare(home)
    assert not _alone(built.gate, built, home, _raw(_payload()), hook=tmp_path / "missing.py")
    other.write_bytes(HOOK.read_bytes())
    assert _alone(built.gate, built, home, _raw(_payload()), hook=other)
    other.write_bytes(HOOK.read_bytes() + b"\n")
    assert not _alone(built.gate, built, home, _raw(_payload()), hook=other)
    unbound = _compile(SOURCE.read_text(encoding="utf-8"), tmp_path / "unbound" / f"gate{EXE}")
    assert not _alone(unbound, built, home, _raw(_payload()))
    for gate, hook, code in ((built.gate, HOOK, 0), (built.gate, other, 1), (unbound, HOOK, 1)):
        r = subprocess.run([str(gate), "--check", str(hook)], capture_output=True, timeout=30)
        assert r.returncode == code and (r.stdout.strip() == b"ready") is (code == 0)


def _mirrored_digest(enf) -> str:
    parts = [inspect.getsource(f) for f in (enf._read_stdin, enf.is_fable_executor, enf.from_subagent, enf.long_shell_wait,
                                            enf._tokens, enf.invokes_router, enf.cache_note, enf.questions, enf._agent,
                                            enf._role, enf._was_told,
                                            enf.needs_no_decision, enf.main)]
    parts += [repr(x) for x in (enf.FABLE_EXECUTOR_ROLE, enf.GUARDED_ROLES, enf._OFF, enf.SHELL_TOOLS, enf.LONG_WAIT_MS, enf.WRITE_TOOLS, enf.ASKED_ROLES,
                                enf.MAX_COMMAND)]
    return hashlib.sha256("\n".join(parts).encode("utf-8")).hexdigest()


def test_the_source_names_the_python_rules_it_mirrors(enf):
    """Fails when the quiet cases change in the hook. Compare needs_no_decision() and main() with is_quiet() in
    native/gate.rs, adapt it where it would now be too generous, then write the new value on its `Mirrors:` line."""
    named = re.search(r"^//! Mirrors: ([0-9a-f]{64})$", SOURCE.read_text(encoding="utf-8"), re.M)
    assert named and named.group(1) == _mirrored_digest(enf)


# ---- handing over ---------------------------------------------------------------------------------------------------

@needs_rustc
@pytest.mark.parametrize("code,expected", [(0, 0), (1, 3), (2, 2), (3, 3), (126, 3), (127, 3)])
def test_the_answer_of_the_hook_is_passed_on(tmp_path, built, code, expected):
    """1, 126 and 127 tell the launcher that a program could not start, so they never leave this one."""
    home = tmp_path / "home"
    _prepare(home, _state())
    r = subprocess.run([str(built.gate), str(HOOK)], input=_raw(_payload()), capture_output=True, timeout=30,
                       env=_env(home, built.path, STAND_IN_LOG=str(tmp_path / "log"), STAND_IN_CODE=str(code)))
    assert (r.returncode, r.stdout, r.stderr) == (expected, b"answer", b"note")


def _exit_code_when_nobody_reads(gate: Path, built, home: Path) -> int:
    _prepare(home, _state())
    reading, writing = os.pipe()
    os.close(reading)
    try:
        return subprocess.run([str(gate), str(HOOK)], input=_raw(_payload()), stdout=writing, stderr=subprocess.DEVNULL,
                              timeout=30, env=_env(home, built.path, STAND_IN_LOG=str(home.parent / "log"))).returncode
    finally:
        os.close(writing)


@needs_rustc
def test_an_answer_that_cannot_be_written_blocks_the_call(tmp_path, built):
    """It may have been a denial, and exit code 0 without output would allow the call."""
    assert _exit_code_when_nobody_reads(built.gate, built, tmp_path / "home") == 2


@needs_rustc
def test_a_python_that_does_not_work_counts_as_absent(tmp_path, built):
    """The Windows Store stub and a version manager without a version print a message and fail, also when asked
    whether they work: the next name is tried and the message is not shown."""
    home, both = tmp_path / "home", tmp_path / "both"
    _prepare(home, _state())
    both.mkdir()
    shutil.copy2(built.path / f"python3{EXE}", both / f"python3{EXE}")
    env = _env(home, both, STAND_IN_LOG=str(tmp_path / "log"), STAND_IN_CODE="49", STAND_IN_PROBE="49")
    r = subprocess.run([str(built.gate), str(HOOK)], input=_raw(_payload()), capture_output=True, timeout=30, env=env)
    assert (r.returncode, r.stdout) == (0, b"")
    _compile('fn main() { print!("second"); }', both / f"python{EXE}")
    r = subprocess.run([str(built.gate), str(HOOK)], input=_raw(_payload()), capture_output=True, timeout=30, env=env)
    assert (r.returncode, r.stdout, r.stderr) == (0, b"second", b"")


@needs_rustc
def test_without_any_python_the_call_is_allowed_like_today(tmp_path, built):
    home, nothing = tmp_path / "home", tmp_path / "nothing"
    _prepare(home, _state())
    nothing.mkdir()
    r = subprocess.run([str(built.gate), str(HOOK)], input=_raw(_payload()), capture_output=True, timeout=30,
                       env=_env(home, nothing))
    assert (r.returncode, r.stdout, r.stderr) == (0, b"", b"")


@needs_rustc
def test_programs_of_the_project_directory_are_never_started(tmp_path, built):
    home, project = tmp_path / "home", tmp_path / "project"
    _prepare(home, _state())
    planted = _compile('fn main() { std::fs::write("started", "x").unwrap(); }', project / f"python3{EXE}")
    (project / "native" / "bin").mkdir(parents=True)
    for name in ("python", "sh", "native/bin/gate"):
        shutil.copy2(planted, project / f"{name}{EXE}")
    log = tmp_path / "log"
    r = subprocess.run([str(built.gate), str(HOOK)], input=_raw(_payload()), capture_output=True, timeout=30,
                       cwd=project, env=_env(home, built.path, STAND_IN_LOG=str(log)))
    assert r.stdout == b"answer" and log.exists() and not (project / "started").exists()


@needs_rustc
def test_a_very_large_call_arrives_complete(tmp_path, built):
    home = tmp_path / "home"
    _prepare(home)
    assert _alone(built.gate, built, home, _raw(_payload(tool_input={"content": "x" * (4 << 20)})))
    assert not _alone(built.gate, built, home, _raw(_payload(tool_input={"content": "x" * (17 << 20)})))


# ---- the program against the hook, on many calls --------------------------------------------------------------------

ODD = ("", " ", "\x1c", "\u00a0", "\u2003", "\ufeff", "a1", " a1 ", "0", "\x00", "\U0001f600", None, 0, 1, False, True, [],
       {}, ["x"], 0.0)
FIELDS = {
    "agent_type": (*ODD, "vault-worker", " Workflow-Step", "p:vault-worker", "fable-executor", "FABLE-EXECUTOR", "p:fable-executor", "fable-executor:p",
                   "\u00a0fable-executor", "dfir-analyst", "\x1cdfir-analyst\x1f", "Test-Author", "p:test-author",
                   "te\u017ft-author"),
    "agent_id": ODD,
    "session_id": (*ODD, SID, SID, SID, f" {SID}\t", f"{SID}\u2028", ".", "..", "a/b", "a\\b", "x" * 128, "x" * 129),
    "transcript_path": (*ODD, "/h/subagents/a.jsonl", "/h/subagents", "subagents/a", "/h/Subagents/a",
                        "C:\\h\\subagents\\a"),  # hygiene: intentional-absolute-path
    "tool_name": (*ODD, "Bash", "Bash", "PowerShell", "bash", "Read", "Grep", "Write", "Workflow", "NotebookEdit"),
    "tool_input": (*ODD, *({"command": c} for c in (*ODD, "ls", ROUTE, "git status", "python -m 'routing.rou'te_cli route",
                                                    "ROUTE", "cat x > y", "curl http://x")),
                   *({"command": "ls", "timeout": t} for t in (*ODD, 119_999, 120_000, 120_001, 600_000, "600000", 6e5, -1,
                                                               10 ** 400)),
                   {"command": "ls", "timeout": 600_000, "run_in_background": True}),
}
STATE_FIELDS = {
    "subagent": (*ODD, "vault-worker", "Explore"), "delegated": ODD, "epoch": (*ODD, "e1", "e1", "e2", " e1", "\u0103"),
    "format": (*ODD, 1, 1, 2, "1", 1.0, -1), "main_calls": (0, 2, 3, 9, "x", None),
    "prompt_hash": (*ODD, "h1", "h2"), "task_class": ("explore", "summarize", "implement"),
}
MARKERS = (None, None, None, b"e1", b"e1", b"e1\r\n", b"e2", b"", b"\xff", b"\xc2\xa0e1", b"0", b"True")
ENVIRONMENTS = (*({},) * 8, {"COST_ROUTER_OFF": "1"}, {"COST_ROUTER_OFF": "yes "}, {"COST_ROUTER_OFF": "0"},
                {"COST_ROUTER_OFF": "\u00a01"}, {"COST_ROUTER_ENFORCE": "0"}, {"COST_ROUTER_ENFORCE": " 0\t"},
                {"COST_ROUTER_ENFORCE": "00"}, {"COST_ROUTER_DENY_READS": "1"},
                *({"BASH_DEFAULT_TIMEOUT_MS": v} for v in ("600000", "60000", " 6e5", "\u00a0600000", "x", "")))
SEEN_FILES = (*({},) * 3, *(TOLD,) * 4, *({SEEN: v} for v in (
    b"", b"{", [], ["cache:a1"], "cache:a1", {"cache:a2": True}, {"cache:": True}, {"cache: a1 ": None}, {"cache:0": 1}, {"a1": 1})),
    {"route-.seen": {"cache:a1": True}}, {f"route-{'x' * 128}.seen": {"cache:a1": True}},
    *({SEEN: v} for v in ({}, {"ask:h1": True}, {"ask:a1": True}, {"ask:": True}, {**TOLD[SEEN], **ASKED})))
WORDS = (*NO_ROUTER_CALL.values(), *ROUTER_CALLS)
JOINTS = ("", " ", "\t", "\n", "\r", "\0", "'", '"', "\\", "`", "$", "$(", "#", " #", ";", "&&", "|", "<", ">", "(", ")", "{", "}",
          "\u00a0", "\u2028", "\u0103", "route", "x" * 1950)
PIECES = (b'"', b"\\", b",", b":", b"{", b"}", b"[", b"]", b"0", b"-", b"e", b".", b" ", b"\n", b"\x00", b"\xff", b"\xef\xbb\xbf",
          b"\\u0000", b"\\ud800", b"\\ud83d\\ude00",  # hygiene: intentional-absolute-path
          b"NaN", b"null", b"1e999", b'"agent_id":"a1",', b'"agent_type":"fable-executor",')


def _vary(rng: random.Random, value: dict, fields: dict) -> dict:
    value = dict(value)
    for name in rng.sample(sorted(fields), rng.choice((0, 1, 1, 2, 3))):
        value[name] = rng.choice(fields[name])
        if rng.random() < 0.1:
            del value[name]
    return value


def _damage(rng: random.Random, raw: bytes) -> bytes:
    for _ in range(rng.choice((1, 1, 2, 3))):
        i = rng.randrange(len(raw) + 1)
        j = min(len(raw), i + rng.choice((0, 0, 1, 2, 8)))
        raw = raw[:i] + rng.choice((b"", *PIECES)) + raw[j:]
    return raw


def _random_command(rng: random.Random) -> str:
    command = rng.choice(WORDS)
    for _ in range(rng.choice((0, 0, 1, 1, 2, 3))):
        i = rng.randrange(len(command) + 1)
        command = command[:i] + rng.choice(JOINTS) + command[i:]
    return command


def _random_case(rng: random.Random):
    kind = rng.random()
    if kind < 0.2:
        usual = {**LONG, "tool_name": rng.choice(("Bash", "PowerShell"))}
    elif kind < 0.5:
        usual = _command(_random_command(rng), rng.choice(("Bash", "PowerShell")))
    else:
        usual = rng.choice((_payload(), _payload(), EDIT))
    call = json.dumps(_vary(rng, usual, FIELDS), ensure_ascii=rng.random() < 0.7).encode("utf-8", "surrogatepass")
    base = _state(**rng.choice(({}, {}, {"subagent": None}, {"delegated": True})))
    state = None if rng.random() < 0.15 else _raw(_vary(rng, base, STATE_FIELDS))
    if rng.random() < 0.3:
        call = _damage(rng, call)
    if state and rng.random() < 0.2:
        state = _damage(rng, state)
    marker = rng.choice(MARKERS)
    files = {**({} if marker is None else {f"route-{SID}.delegated": marker}), **rng.choice(SEEN_FILES)}
    return call, state, files, rng.choice(ENVIRONMENTS)


@needs_rustc
@pytest.mark.parametrize("seed", range(4))
def test_the_program_is_silent_only_where_the_hook_is(tmp_path, built, enf, monkeypatch, seed):
    """4 x 1000 combinations of payload, state, marker and environment, a part of them damaged at random."""
    rng, home, alone, quiet = random.Random(seed), tmp_path / "home", 0, 0
    for _ in range(1000):
        call, state, marker, extra = _random_case(rng)
        _prepare(home, state, marker)
        answered = _alone(built.gate, built, home, call, **extra)
        hook = _hook_in_process(enf, home, call, monkeypatch, extra)
        assert not answered or hook == (0, "", True), (call, state, marker, extra, hook)
        alone, quiet = alone + answered, quiet + (hook == (0, "", True))
    assert alone >= 200 and quiet - alone >= 50, "the generator has to reach both answers"


@needs_rustc
def test_calls_handed_over_get_the_answer_of_a_direct_call(tmp_path, built):
    """The same call with the real hook, directly and through the program: same output, exit code and state."""
    rng, home = random.Random(99), tmp_path / "home"
    lost_if_wrong = [case for name, case in HANDED_OVER.items()
                     if name.startswith(("a call to count", "a transcript in", "COST_ROUTER_OFF is", "an epoch Python strips"))]
    named = lost_if_wrong + [HANDED_OVER[n] for n in (
        "fable-executor", "fable-executor, switched off", "fable-executor of a plugin", "text after the payload",
        "a router receipt", "a key twice", *UNTOLD, "a router call in PowerShell", "a guarded role that knows about its cache")]
    denied = 0
    for i, (call, state, marker, extra) in enumerate(named + [_random_case(rng) for _ in range(60)]):
        results = []
        for command in ([sys.executable, "-I", str(HOOK)], [str(built.gate), str(HOOK)]):
            _prepare(home, state, marker, call)
            r = subprocess.run(command, input=_raw(call), capture_output=True, timeout=60, env=_env(home, **extra))
            results.append((r.returncode, r.stdout, r.stderr, _snapshot(home)))
        assert results[0] == results[1], (call, state, marker, extra)
        denial = b'"deny"' in results[0][1]
        assert denial or i >= len(lost_if_wrong), "the hook has to deny these, or they show nothing"
        denied += denial
    assert denied >= len(lost_if_wrong) + 3


# ---- every condition is needed --------------------------------------------------------------------------------------

# Condition: (text in the source, text without the condition or with a wider one). Only changes that would let the program
# answer too often belong here. A new condition in is_quiet needs a row, and usually a case in HANDED_OVER.
REMOVALS = {
    "guarded roles": ("if GUARDED_ROLES.iter().any(|name| role.contains(name)) {", "if false {"),
    "guarded roles before the switches": ('let off = plain_env("COST_ROUTER_OFF")?', 'let off = String::from("1")'),
    "fable-executor is guarded": ('["fable-executor", "dfir', '["dfir-analyst", "dfir'),
    "dfir-analyst is guarded": ('["fable-executor", "dfir-analyst",', '["fable-executor", "fable-executor",'),
    "test-author is guarded": ('"dfir-analyst", "test-author"]', '"dfir-analyst", "dfir-analyst"]'),
    "roles with a prefix": ("role.contains(name)", "role == *name"),
    "roles in any case": ('plain(text(&call, "agent_type")?)?.to_ascii_lowercase()', 'plain(text(&call, "agent_type")?)?.to_owned()'),
    "plain text only": ("value.bytes().all(|c| (0x20..0x7f).contains(&c)).then(", "true.then("),
    "text fields only": ('        Some(Value::Text(value)) => Some(value),\n        _ => None,',
                         '        Some(Value::Text(value)) => Some(value),\n        _ => Some(""),'),
    **{f"switched off by the listed words, not by {word}": ('["1", "true", "yes", "on"]', f'["1", "true", "yes", "on", "{word}"]')
       for word in ("0", "off", "no", "false")},
    "not enforced only by 0": ('plain_env("COST_ROUTER_ENFORCE")? == "0"', 'plain_env("COST_ROUTER_ENFORCE")? != ""'),
    "an agent id": ('!plain(text(&call, "agent_id")?)?.is_empty() ||', "true ||"),
    "a directory of that exact name": ('part == "subagents"', 'part.eq_ignore_ascii_case("subagents")'),
    "a directory name to its end": ('part == "subagents"', 'part.starts_with("subagents")'),
    "a directory name from its start": ('part == "subagents"', 'part.ends_with("subagents")'),
    "a session id with a dash": ('b"_.-"', 'b"_."'),
    "a session id with a dot": ('b"_.-"', 'b"_-"'),
    "a session id with an underscore": ('b"_.-"', 'b".-"'),
    "a session id with letters": ("c.is_ascii_alphanumeric() || b\"", "c.is_ascii_digit() || b\""),
    "a session id with digits": ("c.is_ascii_alphanumeric() || b\"", "c.is_ascii_alphabetic() || b\""),
    "a session id of full length": ("(1..=128)", "(1..=127)"),
    "the file is no directory": ("parts.next_back();", ""),
    "a session with a state": ("ErrorKind::NotFound => return Some(()),", "ErrorKind::NotFound || true => return Some(()),"),
    "the state format": ("        _ => return None,\n    }\n    if let", "        _ => {}\n    }\n    if let"),
    "a router receipt": ('.contains("route") &&', '.contains("\\0") &&'),
    "quotes in a command": ("""replace(['"', '\\''], "")""", """replace(['\\0'], "")"""),
    "the note of this subagent": ('get(&seen, &format!("{note}:{who}")).map(|_| ())', "Some(())"),
    "a note, not another entry": ('"{note}:{who}"', '"{who}"'),
    "the id as it was sent": ('let agent = text(&call, "agent_id")?;', 'let agent = plain(text(&call, "agent_id")?)?;'),
    "a subagent with an id": ("if who.is_empty() || !is_session_id(session) {", "if !is_session_id(session) {"),
    "a subagent in a session with an id": ("if who.is_empty() || !is_session_id(session) {", "if who.is_empty() {"),
    "a note file": ('read_file(&session_file(session, ".seen")?).ok()?', 'read_file(&session_file(session, ".seen")?).unwrap_or(format!("{{\\"{note}:{who}\\":1}}").into())'),
    "an edit of a subagent": ("return if changes {", "return if false {"),
    "an edit of the session": ('was_told(&call, "ask", text(&state, "prompt_hash")?)?;', ""),
    "the questions, not the other note": ('was_told(&call, "ask", agent)', 'was_told(&call, "cache", agent)'),
    "the note, not the questions": ('was_told(&call, "cache", agent)', 'was_told(&call, "ask", agent)'),
    **{f"{tool} changes something": ('["Edit", "Write", "NotebookEdit"]', "[" + ", ".join(
        f'"{"-" if x == tool else x}"' for x in ("Edit", "Write", "NotebookEdit")) + "]") for tool in ("Edit", "Write", "NotebookEdit")},
    "a role of exactly that name": ("ASKED_ROLES.contains(&role.as_str())", "ASKED_ROLES.iter().any(|name| role.contains(name))"),
    "a whole note file": ("Value::Object(seen) = parse(&raw)? else { return None }", "Some(Value::Object(seen)) = parse(&raw) else { return Some(()) }"),
    "the longest single command": ("MAX_COMMAND: usize = 2000;", "MAX_COMMAND: usize = 1999;"),
    "a length in characters": ("command.chars().count()", "command.len()"),
    "a length in code points": ("command.chars().count()", "command.encode_utf16().count()"),
    "only a space and a tab are blanks": ("(None, ' ' | '\\t') => in_word = false,", "(None, c) if c.is_whitespace() => in_word = false,"),
    **{f"{ord(c):#x} is no blank": ("(None, ' ' | '\\t') =>", f"(None, ' ' | '\\t' | '\\u{{{ord(c):x}}}') =>") for c in "\x0b\x0c\u00a0"},
    "a dollar sign alone": ('command.contains("$(")', "command.contains('$')"),
    "the quote that was opened": ("(Some(open), _) if c == open =>", "(Some(_), '\"' | '\\'') =>"),
    "signs between quotes": ("(Some(_), _) => {}", "(Some(_), ';' | '&' | '|' | '<' | '>' | '(' | ')' | '{' | '}' | '#') => return false,\n            (Some(_), _) => {}"),
    "a word that starts with a quote": ("(quote, in_word) = (Some(c), true)", "quote = Some(c)"),
    "a hash sign inside a word": ("(None, '#') if !in_word =>", "(None, '#') =>"),
    "plain ASCII is no condition": ("(None, ' ' | '\\t') => in_word = false,", "(None, ' ' | '\\t') => in_word = false,\n            (None, '\\u{80}'..) => return false,"),
    "a backslash is a letter": ("(None, ' ' | '\\t') => in_word = false,", "(None, ' ' | '\\t') => in_word = false,\n            (None, '\\\\') => return false,"),
    "a finished quote": ("    quote.is_none()\n", "    quote.is_some()\n"),
    "PowerShell": ('["Bash", "PowerShell"]', '["Bash", "Bash"]'),
    "a shell call has an input object": ("get(call, \"tool_input\") else { return None };",
                                         "get(call, \"tool_input\") else { return Some(None) };"),
    "a subagent that waits long": ("limit <= LONG_WAIT_MS &&", "true &&"),
    "the exact limit of a short wait": ("LONG_WAIT_MS: u32 = 120_000;", "LONG_WAIT_MS: u32 = 120_001;"),
    "a raised default limit": ("(limit > 0 || default.is_empty())", "true"),
    "a limit of zero counts as none": ("(limit > 0 || default.is_empty())", "(get(tool_input, \"timeout\").is_some() || default.is_empty())"),
    "a limit that is a plain number": ("limit.parse::<u32>().ok()?,\n        _ => return None,", "limit.parse::<u32>().ok()?,\n        _ => 1,"),
    "a limit that can be read": ("limit.parse::<u32>().ok()?", "limit.parse::<u32>().unwrap_or(1)"),
    "an active route": ('if !is_true(get(&state, "subagent"))? ||', 'if true ||'),
    "a truth value that is certain": ("Some(Value::Text(value)) => Some(!value.is_empty()),\n        _ => None,",
                                      "Some(Value::Text(value)) => Some(!value.is_empty()),\n        _ => Some(false),"),
    "an epoch": ("epoch.is_empty() ||", ""),
    "an epoch in plain characters": (" || !epoch.bytes().all(|c| c.is_ascii_alphanumeric() || c == b'-')", ""),
    "a marker": ('read_file(&session_file(session, ".delegated")?).ok()?',
                 'read_file(&session_file(session, ".delegated")?).unwrap_or(epoch.into())'),
    "the marker of this prompt": ("(marker.trim_ascii() == epoch.as_bytes()).then_some(())", "Some(marker).map(|_| ())"),
    "an absolute home": ("dir.is_absolute().then_some(dir)", "Some(dir)"),
    "a state of sane size": ("if data.len() as u64 > MAX_FILE {", "if false {"),
    "valid UTF-8": ("std::str::from_utf8(raw).ok()?", "unsafe { std::str::from_utf8_unchecked(raw) }"),
    "no leading zero": ("if self.take(b'0').is_none() {", "{"),
    "known escapes": ("            _ => return None,\n        })", "            _ => c as char,\n        })"),
    "keys once": ("if !seen.insert(key.clone()) {", "if !seen.insert(key.clone()) && false {"),
    "nothing after the payload": ("(parser.at == parser.text.len()).then_some(value)", "Some(value)"),
    "nesting": ("if depth > MAX_DEPTH {", "if false {"),
    "long numbers": ("(self.at - start <= MAX_NUMBER).then(", "true.then("),
    "control characters": ("""b'"' | b'\\\\' | 0..=0x1f)""", """b'"' | b'\\\\')"""),
    "surrogate pairs": ("if !(0xdc00..0xe000).contains(&second) {\n                    return None;",
                        "if !(0xdc00..0xe000).contains(&second) {\n                    return Some('?');"),
    "lone surrogates": ("self.take(b'\\\\')?;\n                self.take(b'u')?;",
                        "if self.take(b'\\\\').is_none() { return Some('?'); }\n                self.take(b'u')?;"),
    "an answer nobody received": ("return 2; //", "return 0; //"),
    "the hook it was built for": ("&& is_built_for(&hook)", ""),
}


@pytest.fixture(scope="module")
def changed(request, tmp_path_factory):
    """The program without each condition, compiled side by side: one after the other they took most of this file's time."""
    source, folder = SOURCE.read_text(encoding="utf-8"), tmp_path_factory.mktemp("changed")
    names = [i.callspec.params["name"] for i in request.session.items if getattr(i, "originalname", "") == REMOVED]
    with ThreadPoolExecutor(os.cpu_count()) as pool:
        yield {name: pool.submit(_compile_gate, source.replace(*REMOVALS[name]), folder / f"gate{n}{EXE}", "-A", "warnings")
               for n, name in enumerate(names)}


@needs_rustc
@pytest.mark.parametrize("name", REMOVALS)
def test_without_the_condition_a_call_would_be_lost(tmp_path, built, changed, name):
    assert SOURCE.read_text(encoding="utf-8").count(REMOVALS[name][0]) == 1, "it is written differently now: adapt this table"
    gate, home = changed[name].result(), tmp_path / "home"
    if name == "the hook it was built for":
        _prepare(home)
        assert _alone(gate, built, home, _raw(_payload()), hook=tmp_path / "missing.py")
        return
    if name == "an answer nobody received":
        assert _exit_code_when_nobody_reads(gate, built, home) == 0
        return
    if name == "an absolute home":
        _prepare(home)
        assert _alone(gate, built, home, _raw(_payload()), HOME="relative", USERPROFILE="relative")
        return
    missing = _text(_payload(cwd="@"), "@", "\\ud83d\\u0041")  # hygiene: intentional-absolute-path
    cases = {**HANDED_OVER, "a low surrogate missing": (missing, None, None, {})}
    for call, state, marker, extra in cases.values():
        _prepare(home, state, marker, call)
        if _alone(gate, built, home, _raw(call), **extra):
            return
    pytest.fail(f"no case notices that the condition is gone: {name}")


REMOVED = test_without_the_condition_a_call_would_be_lost.__name__
