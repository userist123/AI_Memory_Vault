"""cost-router: four critical questions for whoever is about to change a file, and the end of a look-up route.

Every hook runs as its own process with HOME in a temporary directory.
"""
from __future__ import annotations

import json
import os
import re
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from cost_router_start import run as run_program  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
AGENTS = ROOT / ".claude" / "agents"
SID = "test-session-1"
CHANGE = "implement the bounded change in the parser module and add tests"
LOOK_UP = "unde e fisierul cu preturile modelelor"
EDIT = {"file_path": "/w/a.py", "old_string": "a", "new_string": "b"}
FULL, SHORT = "Critical questions.", "cost-router: before you call this change done"


def _constant(name: str) -> str:
    """Read from the source: importing hook_shared here would leave it to the other tests of this process."""
    scope: dict = {}
    source = (SKILL / "lib" / "hook_shared.py").read_text(encoding="utf-8")
    found = re.search(rf'^{name} = (?:""".*?"""|\(\n.*?"\)$)', source, re.M | re.S)
    assert found, f"{name} is written differently now"
    exec(found.group(0), scope)  # noqa: S102  (a literal of this repository)
    return scope[name]


@pytest.fixture
def home(tmp_path):
    (tmp_path / "home").mkdir()
    return tmp_path / "home"


def _hook(name: str, home: Path, payload: dict, **extra: str) -> str:
    env = {k: v for k, v in os.environ.items() if not k.startswith("COST_ROUTER")}
    env.update({"HOME": str(home), "USERPROFILE": str(home), "CLAUDE_PROJECT_DIR": str(ROOT)}, **extra)
    r = run_program([sys.executable, str(SKILL / f"hook_{name}.py")], input=json.dumps({"session_id": SID, **payload}),
                    capture_output=True, text=True, encoding="utf-8", timeout=60, env=env)
    assert r.returncode == 0, r.stderr
    return r.stdout


def _owner(home: Path, prompt: str) -> None:
    _hook("prompt_route", home, {"prompt": prompt})


def _call(home: Path, tool: str = "Edit", tool_input=None, agent: str = "", role: str = "general-purpose", **extra: str) -> str:
    """The text a call gets from the hook: a note, "refused: ..." or nothing."""
    who = {"agent_id": agent, "agent_type": role} if agent else {}
    out = _hook("enforce_route", home, {"hook_event_name": "PreToolUse", "tool_name": tool,
                                        "tool_input": tool_input or (EDIT if tool != "Bash" else {"command": "ls"}), **who}, **extra)
    if not out.strip():
        return ""
    answer = json.loads(out)["hookSpecificOutput"]
    if answer.get("permissionDecision") == "deny":
        return "refused: " + answer["permissionDecisionReason"]
    assert set(answer) == {"hookEventName", "additionalContext"}, "a note decides nothing about the permission"
    return answer["additionalContext"]


def _state(home: Path) -> dict:
    return json.loads((home / ".claude" / "cache" / "cost-router" / f"route-{SID}.json").read_text(encoding="utf-8"))


# ---- the roles ------------------------------------------------------------------------------------------------------

def test_the_roles_that_change_files_hold_the_questions():
    asked = {p.stem for p in AGENTS.glob("*.md") if FULL in p.read_text(encoding="utf-8")}
    assert asked == {"vault-worker", "workflow-step", "fable-executor"}
    for role in asked:
        assert _constant("QUESTIONS") in (AGENTS / f"{role}.md").read_text(encoding="utf-8"), f"{role}: another wording"
    source = (SKILL / "hook_enforce_route.py").read_text(encoding="utf-8")
    silent = re.search(r"^ASKED_ROLES = \((.*?)\)$", source, re.M).group(1)
    assert set(re.findall(r'"([\w-]+)"', silent)) == asked | {"test-author"}, "a role hears them from its definition or from the hook"


@pytest.mark.parametrize("name", ["QUESTIONS", "QUESTIONS_FOR_THE_SESSION"])
def test_the_questions_ask_for_the_same_four_answers(name):
    text = _constant(name)
    positions = [text.index(word) for word in ("USED", "SEEN", "LOST", "PROVEN")]
    assert positions == sorted(positions) and "build the version that has a good one" in text
    assert len(text) < 1000, "it goes to every agent that changes a file"


def test_the_workers_of_codex_and_gemini_hold_them_too():
    for path in (ROOT / ".codex" / "agents" / "vault-worker.toml", ROOT / ".gemini" / "agents" / "vault-worker.md"):
        assert _constant("QUESTIONS").replace('"', '\\"') in path.read_text(encoding="utf-8") \
            or _constant("QUESTIONS") in path.read_text(encoding="utf-8"), path.name


# ---- a subagent -----------------------------------------------------------------------------------------------------

@pytest.mark.parametrize("tool", ["Edit", "Write", "NotebookEdit"])
def test_a_subagent_is_asked_with_its_first_change_only(home, tool):
    _owner(home, CHANGE)
    assert _call(home, "Bash", agent="a1") == "", "looking around is no change"
    assert _call(home, tool, agent="a1") == _constant("QUESTIONS")
    assert [_call(home, t, agent="a1") for t in ("Edit", "Write", "Bash")] == ["", "", ""]
    assert _call(home, tool, agent="a2") == _constant("QUESTIONS"), "each agent answers for its own work"


@pytest.mark.parametrize("role", ["vault-worker", "workflow-step"])
def test_a_role_that_holds_the_questions_hears_them_once(home, role):
    _owner(home, CHANGE)
    assert _call(home, agent="a1", role=role) == ""


def test_the_proof_of_a_test_author_is_its_red_run(home):
    _owner(home, CHANGE)
    target = {"file_path": str(ROOT / "20_TESTS" / "test_new.py"), "content": "x"}
    assert _call(home, "Write", target, agent="a1", role="test-author") == ""


def test_an_agent_without_a_known_role_is_asked(home):
    _owner(home, CHANGE)
    assert _call(home, agent="a1", role="") == _constant("QUESTIONS")
    assert _call(home, agent="a2", role="plugin:vault-worker") == _constant("QUESTIONS")


# ---- the main session -----------------------------------------------------------------------------------------------

@pytest.mark.parametrize("prompt", [CHANGE + " #direct", "wie viel", "ce mai faci tu azi"])
def test_the_session_is_asked_once_for_each_job_of_the_owner(home, prompt):
    _owner(home, prompt)
    assert _call(home) == _constant("QUESTIONS_FOR_THE_SESSION")
    assert _call(home) == ""
    _owner(home, "continua")
    assert _call(home) == "", "the same job"
    _owner(home, "repara butonul de salvare din formular #direct")
    assert _call(home) == _constant("QUESTIONS_FOR_THE_SESSION"), "another job"


def test_a_refused_edit_does_not_use_the_questions_up(home):
    _owner(home, CHANGE)
    assert [_call(home, "Bash") for _ in range(3)] == ["", "", ""]
    refused = _call(home)
    assert refused.startswith("refused: ") and SHORT not in refused
    _owner(home, "#direct")
    assert _call(home) == _constant("QUESTIONS_FOR_THE_SESSION")


def test_a_note_for_the_memory_is_no_change_to_ask_about(home):
    _owner(home, CHANGE + " #direct")
    for path in ("/h/.claude/projects/p/memory/note.md", "/r/00_GOVERNANCE/coordination/tasks/todo-claude-x.md"):
        assert _call(home, "Edit", {**EDIT, "file_path": path}) == ""
        assert _call(home, "Edit", {**EDIT, "file_path": path}, agent="a1") == ""
    assert _call(home).startswith(SHORT)


@pytest.mark.parametrize("switch", [{"COST_ROUTER_OFF": "1"}, {"COST_ROUTER_ENFORCE": "0"}])
def test_the_switches_of_the_owner_silence_the_questions(home, switch):
    _owner(home, CHANGE + " #direct")
    assert _call(home, **switch) == "" and _call(home, agent="a1", **switch) == ""


def test_a_session_that_the_router_does_not_know_is_left_alone(home):
    assert _call(home) == "" and _call(home, agent="a1") == ""


# ---- a look-up that became work ------------------------------------------------------------------------------------

def test_an_edit_after_a_look_up_is_not_refused(home):
    """The look-up route names an agent that changes no file: to insist on it would block the work for nothing."""
    _owner(home, LOOK_UP)
    assert _state(home)["subagent"] == "Explore"
    assert [_call(home, "Bash") for _ in range(3)] == ["", "", ""]
    assert _call(home, "Bash").startswith("refused: "), "the look-up itself still goes to its agent"
    assert _call(home).startswith(SHORT)
    assert _state(home)["subagent"] is None
    assert [_call(home, "Bash") for _ in range(3)] == ["", "", ""], "and neither is the work after it"


def test_an_edit_on_the_route_of_a_change_is_still_refused(home):
    _owner(home, CHANGE)
    for _ in range(3):
        _call(home, "Bash")
    assert _call(home).startswith("refused: ")


@pytest.mark.parametrize("first,then", [(LOOK_UP, "repara"), ("cauta toate butoanele care nu merg", "repara-le"),
                                        ("cauta de unde vine textul din subsol", "schimba-l"),
                                        (LOOK_UP, "sterge-le"), (LOOK_UP, "fa asta"), (LOOK_UP, "da fa-o"), (LOOK_UP, "go for it"), (LOOK_UP, "do it"),
                                        (LOOK_UP, "go ahead"), (LOOK_UP, "commit"), (LOOK_UP, "commit si push"),
                                        (LOOK_UP, "ok push"), (LOOK_UP, "da"), (LOOK_UP, "Yes."), (LOOK_UP, "varianta 1")])
def test_a_short_order_after_a_look_up_is_new_work(home, first, then):
    _owner(home, first)
    assert _state(home)["subagent"] == "Explore"
    _owner(home, then)
    assert _state(home)["subagent"] is None
    assert not any(_call(home, "Bash") for _ in range(6))


@pytest.mark.parametrize("then", ["continua", "ok", "Continua.", "si restul?", "/clear", "ok continua", "go on", "super",
                                  "next", "mai departe", "detaliaza", "vezi si docs", "multumesc mult", "Mul\u021bumesc!"])
def test_a_short_message_that_goes_on_with_a_look_up_keeps_its_route(home, then):
    _owner(home, LOOK_UP)
    _owner(home, then)
    assert _state(home)["subagent"] == "Explore"


def test_a_short_order_after_a_change_keeps_the_route_of_the_change(home):
    _owner(home, CHANGE)
    _owner(home, "repara-le")
    assert _state(home)["subagent"] == "vault-worker"
