"""hook_enforce_route.py tells each subagent once how long it may wait for its shell commands.

Claude Code keeps the conversation of a subagent cached for five minutes. A test run that holds it longer makes the next
request write everything again. A command that reaches its `timeout` is not lost: it goes on in the background. So the
note asks for shorter waits, and nothing here may change, refuse or approve a call.
"""
from __future__ import annotations

import json
import os
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

import pytest

HOOK = Path(__file__).resolve().parents[1] / ".claude" / "skills" / "cost-router" / "hook_enforce_route.py"
SID = "5a1e0c77-1111-4222-8333-444455556666"


def _call(**over) -> dict:
    return {"session_id": SID, "transcript_path": f"/h/p/{SID}.jsonl", "agent_id": "a50085eebc925321f",
            "agent_type": "vault-worker", "tool_name": "Bash", "tool_use_id": "toolu_01", "cwd": "/w",
            "tool_input": {"command": "python -m pytest", "timeout": 600_000}, **over}


def _hook(home: Path, call: dict, **env: str):
    clean = {k: v for k, v in os.environ.items() if not k.upper().startswith(("COST_ROUTER", "BASH_", "CLAUDE_CODE_"))
             and "PROMPT_CACHING" not in k.upper()}
    r = subprocess.run([sys.executable, "-I", str(HOOK)], input=json.dumps(call).encode("utf-8"), capture_output=True, timeout=30,
                       env={**clean, "HOME": str(home), "USERPROFILE": str(home), "PYTHONDONTWRITEBYTECODE": "1", **env})
    assert (r.returncode, r.stderr) == (0, b"")
    return json.loads(r.stdout)["hookSpecificOutput"] if r.stdout else None


def test_each_subagent_is_told_once(tmp_path):
    out = _hook(tmp_path, _call())
    assert set(out) == {"hookEventName", "additionalContext"}, "a note, no decision and no changed input"
    for said in ("ends five minutes after", "240 seconds together", "Skip no check", "before your final answer"):
        assert said in out["additionalContext"]
    assert _hook(tmp_path, _call(tool_use_id="toolu_02")) is None
    assert _hook(tmp_path, _call(agent_id="another")) == out
    assert _hook(tmp_path, _call(session_id="another-session")) == out


def test_agents_known_only_by_their_transcript_are_told_one_by_one(tmp_path):
    told = [_hook(tmp_path, _call(agent_id=None, transcript_path=path)) is not None for path in (
        "/h/p/s/subagents/agent-a.jsonl", "/h/p/s/subagents/agent-a.jsonl",
        "C:\\h\\p\\s\\subagents\\agent-b.jsonl")]  # hygiene: intentional-absolute-path
    assert told == [True, False, True]


def test_a_batch_of_calls_brings_one_note(tmp_path):
    with ThreadPoolExecutor(6) as pool:
        answers = list(pool.map(lambda n: _hook(tmp_path, _call(tool_use_id=f"toolu_{n}")), range(6)))
    assert sum(a is not None for a in answers) == 1


TOLD = {
    "PowerShell": (_call(tool_name="PowerShell"), {}),
    "a raised default limit": (_call(tool_input={"command": "ls"}), {"BASH_DEFAULT_TIMEOUT_MS": "600000"}),
    "an agent without a role": (_call(agent_type=""), {}),
    "a cache of five minutes by choice": (_call(), {"CLAUDE_CODE_SUBAGENT_PROMPT_CACHE_TTL": "5m", "ENABLE_PROMPT_CACHING_1H": "1"}),
    "a cache of five minutes by force": (_call(), {"CLAUDE_CODE_SUBAGENT_PROMPT_CACHE_TTL": "1h", "FORCE_PROMPT_CACHING_5M": "1"}),
    "a life that Claude Code does not know": (_call(), {"CLAUDE_CODE_SUBAGENT_PROMPT_CACHE_TTL": "2h"}),
}
SILENT = {
    "the main session": (_call(agent_id=None, agent_type=None), {}),
    "another tool": (_call(tool_name="Read"), {}),
    "a wait of two minutes": (_call(tool_input={"command": "ls", "timeout": 120_000}), {}),
    "a call without a limit": (_call(tool_input={"command": "ls"}), {}),
    "a short call of a guarded role": (_call(agent_type="dfir-analyst", tool_input={"command": "ls"}), {}),
    "a command in the background": (_call(tool_input={"command": "ls", "timeout": 600_000, "run_in_background": True}), {}),
    "a limit that is no number": (_call(tool_input={"command": "ls", "timeout": "soon"}), {}),
    "a cache that lives an hour": (_call(), {"CLAUDE_CODE_SUBAGENT_PROMPT_CACHE_TTL": "1h"}),
    "a cache of an hour for all": (_call(), {"ENABLE_PROMPT_CACHING_1H": "1"}),
    "no cache at all": (_call(), {"DISABLE_PROMPT_CACHING": "1", "FORCE_PROMPT_CACHING_5M": "1"}),
    "commands that would be stopped, not moved": (_call(), {"CLAUDE_CODE_DISABLE_BACKGROUND_TASKS": "1"}),
    "switched off": (_call(), {"COST_ROUTER_OFF": "1"}),
    "not enforced": (_call(), {"COST_ROUTER_ENFORCE": "0"}),
}


@pytest.mark.parametrize("name", TOLD)
def test_every_kind_of_subagent_is_told(tmp_path, name):
    call, env = TOLD[name]
    assert "additionalContext" in _hook(tmp_path, call, **env)


@pytest.mark.parametrize("name", SILENT)
def test_every_other_call_passes_in_silence(tmp_path, name):
    call, env = SILENT[name]
    assert _hook(tmp_path, call, **env) is None


@pytest.mark.parametrize("role", ["dfir-analyst", "fable-executor"])
def test_a_refused_command_stays_refused_and_the_note_comes_later(tmp_path, role):
    network = _call(agent_type=role, tool_input={"command": "curl https://example.com", "timeout": 600_000})
    assert _hook(tmp_path, network)["permissionDecision"] == "deny"
    out = _hook(tmp_path, _call(agent_type=role, tool_input={"command": "ls", "timeout": 600_000}))
    assert "additionalContext" in out and "permissionDecision" not in out
