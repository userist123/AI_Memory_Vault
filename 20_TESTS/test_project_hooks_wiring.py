"""The hook configuration of every runtime registers what we expect, points at files that exist, and the Claude
command lines run.

A hook that is removed, renamed or misquoted fails silently: the program just carries on without it. So the registered
set is written out here, and every change to a configuration file has to change this list too.
"""
from __future__ import annotations

import json
import os
import re
import subprocess
from pathlib import Path

import pytest

from test_cost_router_skill import _find_bash

ROOT = Path(__file__).resolve().parents[1]
CONFIGS = {
    "claude": ".claude/settings.json",
    "codex": ".codex/hooks.json",
    "gemini": ".gemini/settings.json",
    "antigravity": ".agents/hooks.json",
}
ROUTER = ".claude/skills/cost-router"
GUARD = ".claude/skills/agent-integrity-guard"
ADAPTER = ".agents/hooks/vault_hook.py"
ANTIGRAVITY = ".agents/skills/cost-router/hook_antigravity.py"

EXPECTED = {  # runtime -> (event, script)
    "claude": [
        ("SessionStart", f"{ROUTER}/install.py"),
        ("SessionStart", f"{ROUTER}/hook_repo_map.py"),
        ("UserPromptSubmit", f"{ROUTER}/hook_prompt_route.py"),
        ("PreToolUse", f"{ROUTER}/hook_agent_model.py"),
        ("PreToolUse", f"{ROUTER}/hook_enforce_route.py"),
        ("PreToolUse", f"{ROUTER}/hook_resume_guard.py"),
        ("PreToolUse", f"{GUARD}/hook_guard.py"),
        ("PostToolUse", f"{ROUTER}/hook_agent_usage.py"),
        ("PostToolUse", f"{GUARD}/hook_scan_output.py"),
    ],
    "codex": [(e, ADAPTER) for e in ("SessionStart", "UserPromptSubmit", "PreToolUse")],
    "gemini": [(e, ADAPTER) for e in ("SessionStart", "BeforeAgent", "BeforeTool")],
    "antigravity": [(e, ANTIGRAVITY) for e in ("SessionStart", "PreInvocation", "PreToolUse")],
}
NOT_REGISTERED = {  # hook scripts that no configuration of this repository names, and why
    f"{ROUTER}/hook_self_update.py": "user scope only: cost-router/install.py registers it for an installed copy",
    ".claude/skills/animatie-3d/hook_animatie3d.py": "opt-in prompt hint of one skill, for whoever uses that skill",
    ".claude/skills/designer-ui/hook_designer_ui.py": "opt-in prompt hint of one skill, for whoever uses that skill",
    ".claude/skills/prompt-director/hook_prompt_intake.py": "opt-in prompt hint of one skill, for whoever uses it",
    ".claude/skills/clips-kitty/hook_block_autopublish.py": "belongs to a tool only a computer running Clips Kitty has",
}
CLAUDE_MATCHERS = {  # a narrowed matcher switches a hook off as surely as removing it
    f"{ROUTER}/hook_agent_model.py": "Agent|Task",
    f"{ROUTER}/hook_agent_usage.py": "Agent|Task",
    f"{ROUTER}/hook_enforce_route.py": "Edit|Write|NotebookEdit|Bash|Read|Grep|Glob",
    f"{ROUTER}/hook_resume_guard.py": "SendMessage",
    f"{ROUTER}/hook_repo_map.py": "startup|clear|compact",
    f"{ROUTER}/install.py": "startup|resume",
}
# Exit code of the command line when its script exits 2: these two pass it on (the call is blocked), the rest are
# hints and always exit 0. Without any Python only the model check blocks.
PASSES_EXIT_CODE = {f"{ROUTER}/hook_agent_model.py", f"{ROUTER}/hook_enforce_route.py"}
BLOCKS_WITHOUT_PYTHON = {f"{ROUTER}/hook_agent_model.py"}


def load(runtime: str) -> dict:
    """event -> entries, whatever the runtime wraps around them."""
    data = json.loads((ROOT / CONFIGS[runtime]).read_text(encoding="utf-8"))
    if runtime != "antigravity":
        return data["hooks"]
    events: dict = {}
    for group in data.values():  # one named group per plugin
        for event, entries in group.items():
            events.setdefault(event, []).extend(entries)
    return events


def handlers(events: dict):
    for event, entries in events.items():
        for entry in entries:
            for handler in entry.get("hooks", [entry]):
                yield event, entry.get("matcher"), handler


def scripts(command: str) -> set[str]:
    """The Python files a command line names, relative to the repository."""
    found = set()
    for token in re.findall(r"[\w./-]+\.py\b", command.replace("\\", "/")):
        start = min((i for i in (token.find(".claude/"), token.find(".agents/")) if i >= 0), default=0)
        found.add(token[start:])
    return found


def commands(handler: dict) -> list[str]:
    return [handler[k] for k in ("command", "commandWindows") if handler.get(k)]


def registered(events: dict) -> list[tuple[str, str]]:
    out = []
    for event, _, handler in handlers(events):
        named = set().union(*[scripts(c) for c in commands(handler)])
        out += [(event, s) for s in named] or [(event, f"no script: {commands(handler)}")]
    return sorted(out)


def missing_scripts(events: dict, root: Path) -> list[str]:
    return sorted({s for _, s in registered(events) if not (root / s).is_file()})


def hook_scripts() -> set[str]:
    patterns = (".claude/skills/*/hook_*.py", ".agents/hooks/*.py", ".agents/skills/cost-router/hook_*.py")
    return {p.relative_to(ROOT).as_posix() for pattern in patterns for p in ROOT.glob(pattern)}


@pytest.mark.parametrize("runtime", sorted(CONFIGS))
def test_registered_hooks_are_the_expected_ones(runtime):
    assert registered(load(runtime)) == sorted(EXPECTED[runtime])


@pytest.mark.parametrize("runtime", sorted(CONFIGS))
def test_every_registered_script_exists(runtime):
    assert missing_scripts(load(runtime), ROOT) == []


def test_every_hook_script_is_registered_or_has_a_reason_not_to_be():
    used = {s for runtime in CONFIGS for _, s in registered(load(runtime))}
    assert sorted(hook_scripts() - used - set(NOT_REGISTERED)) == [], "add it to a configuration or give a reason"
    assert sorted(set(NOT_REGISTERED) - (hook_scripts() - used)) == [], "stale reason: gone, or registered now"


def test_claude_matchers():
    seen = {s: matcher for _, matcher, h in handlers(load("claude")) for s in scripts(h["command"])}
    assert {s: seen.get(s) for s in CLAUDE_MATCHERS} == CLAUDE_MATCHERS


@pytest.mark.parametrize("runtime", ["antigravity", "codex", "gemini"])
def test_adapter_commands_name_the_event_and_runtime_they_are_registered_for(runtime):
    for event, _, handler in handlers(load(runtime)):
        for command in commands(handler):
            assert set(re.findall(r"--event (\w+)", command)) == {event}, command
            if runtime != "antigravity":
                assert set(re.findall(r"--runtime (\w+)", command)) == {runtime}, command


# --- the Claude command lines, run through bash ------------------------------------------------------------------

STUB = """import os, pathlib, sys
pathlib.Path(__file__ + ".ran").write_text("ran", encoding="utf-8")
sys.exit(int(os.environ.get("STUB_EXIT", "0")))
"""


def claude_wrappers() -> list:
    """(event, script, command) of every Claude hook except the integrity guard's: that one is only checked for
    registration and existence."""
    return [pytest.param(event, script, h["command"], id=f"{event}-{Path(script).stem}")
            for event, _, h in handlers(load("claude")) for script in scripts(h["command"])
            if not script.startswith(GUARD + "/")]


def run_wrapper(tmp_path: Path, event: str, script: str, command: str, **env) -> tuple[int, bool, str]:
    """Run `command` in a throw-away project whose script is a stub: what is tested is the command line."""
    bash = _find_bash()
    if not bash:
        pytest.skip("Functional bash interpreter not available on this platform")
    project, home = tmp_path / "project", tmp_path / "home"
    stub = project / script
    stub.parent.mkdir(parents=True, exist_ok=True)
    home.mkdir(exist_ok=True)
    stub.write_text(STUB, encoding="utf-8")
    full = dict(os.environ, CLAUDE_PROJECT_DIR=project.as_posix(), HOME=str(home), USERPROFILE=str(home),
                APPDATA=str(home), COST_ROUTER_NO_SELF_INSTALL="1", **env)
    r = subprocess.run([bash, "-c", command], input=json.dumps({"hook_event_name": event, "session_id": "wiring"}),
                       cwd=project, env=full, capture_output=True, text=True, encoding="utf-8", errors="replace",
                       timeout=60)
    return r.returncode, Path(f"{stub}.ran").exists(), r.stderr


@pytest.mark.parametrize("event, script, command", claude_wrappers())
def test_claude_command_runs_its_script(tmp_path, event, script, command):
    code, ran, stderr = run_wrapper(tmp_path, event, script, command)
    assert (code, ran) == (0, True), stderr


@pytest.mark.parametrize("event, script, command", claude_wrappers())
def test_claude_command_exit_code_when_the_script_blocks(tmp_path, event, script, command):
    code, ran, stderr = run_wrapper(tmp_path, event, script, command, STUB_EXIT="2")
    assert (code, ran) == (2 if script in PASSES_EXIT_CODE else 0, True), stderr


@pytest.mark.parametrize("event, script, command", claude_wrappers())
def test_claude_command_exit_code_without_python(tmp_path, event, script, command):
    empty = tmp_path / "no-programs"
    empty.mkdir()
    code, ran, stderr = run_wrapper(tmp_path, event, script, command, PATH=str(empty))
    assert (code, ran) == (2 if script in BLOCKS_WITHOUT_PYTHON else 0, False), stderr


# --- the checks can fail ------------------------------------------------------------------------------------------

def test_a_removed_or_renamed_hook_is_reported(tmp_path):
    (tmp_path / ".claude").mkdir()
    (tmp_path / ".claude" / "a.py").write_text("", encoding="utf-8")
    one = {"PreToolUse": [{"hooks": [{"command": 'python "$CLAUDE_PROJECT_DIR/.claude/a.py"'}]}]}
    two = {"PreToolUse": [{"hooks": [{"command": 'python "${CLAUDE_PROJECT_DIR}/.claude/b.py"'}]}]}
    assert registered(one) == [("PreToolUse", ".claude/a.py")]
    assert registered({}) != registered(one)
    assert missing_scripts(one, tmp_path) == [] and missing_scripts(two, tmp_path) == [".claude/b.py"]
    assert registered({"Stop": [{"hooks": [{"command": "echo"}]}]}) == [("Stop", "no script: ['echo']")]
