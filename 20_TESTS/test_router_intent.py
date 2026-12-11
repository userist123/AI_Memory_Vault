"""Intent guard of the Claude model router: a read-only request whose only implement keywords sit
in a relative clause ("find the files that implement the router") is explore work, and nothing else
moves. The golden file holds route() of origin/main for a 150-prompt corpus."""
from __future__ import annotations

import json
import unicodedata
from pathlib import Path

import pytest

from routing.claude_model_router import DEFAULT_POLICY_PATH, ClaudeModelPolicy, route

POLICY = ClaudeModelPolicy.from_file(DEFAULT_POLICY_PATH)
GOLDEN = json.loads((Path(__file__).parent / "fixtures" / "router_corpus_main.json").read_text(encoding="utf-8"))["entries"]

# The only prompts allowed to leave implement: read-only verb first, every implement keyword in a
# relative clause, no other non-read-only class keyword.
EXPECTED_DOWNGRADES = {
    "find the files that implement the router",
    "find the files that implement the router.",
    "Find the files that implement the router",
    "list the classes that implement Router",
    "show the functions that update the cache",
    "inspect the handlers that add headers",
    "find the scripts that migrate the data",
    "find files that refactor the config",
    "list the modules that rename files",
    "list functions that write files",
    "găsește fișierele care implementează routerul",
    "gaseste fisierele care implementeaza routerul",
    "caută funcțiile care actualizează cache-ul",
    "cauta functiile care actualizeaza cache-ul",
    "arată modulele care creează fișiere temporare",
    "arata modulele care creeaza fisiere temporare",
    "find the files that implement the router and then summarize them",
    "find all places that add a test and list them",
}


def _strip(text: str) -> str:
    return "".join(c for c in unicodedata.normalize("NFKD", text) if not unicodedata.combining(c))


def _cls(goal: str, **kw) -> str:
    return route(POLICY, goal, **kw).task_class


@pytest.mark.parametrize("goal,expected", [
    ("find the files that implement the router", "explore"),
    ("implement the router fix", "implement"),
    ("review the implementation", "review"),
    ("găsește fișierele care implementează routerul", "explore"),
    ("implementează reparația routerului", "implement"),
])
def test_required_intent_cases(goal, expected):
    assert _cls(goal) == expected


def test_downgrade_set_is_exactly_the_expected_one():
    moved = {e["goal"] for e in GOLDEN
             if e["main"]["task_class"] == "implement" and _cls(e["goal"]) != "implement"}
    assert moved == EXPECTED_DOWNGRADES


@pytest.mark.parametrize("variant,kwargs", [
    ("main", {}), ("main_high", {"risk": "high"}),
    ("main_subagent", {"for_subagent": True}), ("main_implementer", {"role": "implementer"}),
])
def test_corpus_matches_main_except_the_downgrades(variant, kwargs):
    for entry in GOLDEN:
        goal, main = entry["goal"], entry[variant]
        now = json.loads(json.dumps(route(POLICY, goal, **kwargs).to_dict()))  # tuples -> lists, as in the golden
        now.pop("goal")
        if goal in EXPECTED_DOWNGRADES and variant != "main_implementer":
            assert main["task_class"] == "implement" and now["task_class"] == "explore", goal
            assert now["model"] in ("haiku", "opus"), goal  # risk floor may still raise it
            continue
        assert now == main, f"{variant}: {goal!r} changed"


def test_worker_spawns_are_never_downgraded():
    for goal in EXPECTED_DOWNGRADES:
        assert _cls(goal, role="implementer") == "implement"


@pytest.mark.parametrize("goal", [
    "find the bug and rewrite the parser",
    "locate the bug and solve it",
    "find the bug in the parser - fix it",
    "find the bug & fix it",
    "Find the null-deref bug in parse.py - fix it and run pytest",
    "găsește bug-ul și repară-l",
    "list everything that needs fixing, then fix it",
    "find the files that implement the router and fix them",
    "find the files that implement the router, then rename them",
    "find the file that has the bug fix it",
    "find the bug that crashes the parser and fix it",
    "gaseste fisierele care implementeaza routerul si actualizeaza-le",
    # round-1 review: change verbs that are not keywords, or a second imperative in run-on text
    "găsește fișierul care implementează routerul, apoi modifică-l",
    "arată funcția care scrie logul și modific-o",
    "găsește clasa care implementează routerul. Schimb-o.",
    "find the place that adds users fix it",
    "list modules that add headers update the docs",
    "show the files that implement the router; delete the old ones",
    "găsește fișierul care implementează routerul, apoi șterge-l",
])
def test_change_requests_stay_implement(goal):
    assert _cls(goal) == "implement"
    assert _cls(_strip(goal)) == "implement"


def test_every_main_implement_outside_the_downgrades_stays_implement():
    for e in GOLDEN:
        if e["main"]["task_class"] == "implement" and e["goal"] not in EXPECTED_DOWNGRADES:
            assert _cls(e["goal"]) == "implement", e["goal"]


def test_diacritics_do_not_change_the_class():
    for e in GOLDEN:
        goal = e["goal"]
        if _strip(goal) != goal:
            assert _cls(goal) == _cls(_strip(goal)), goal


def test_risk_floor_survives_the_downgrade():
    for risky in ("find the files that implement the production deploy", "găsește fișierele care implementează autentificare"):
        d = route(POLICY, risky)
        assert d.model == "opus", risky
    d = route(POLICY, "find the files that implement the router", risk="high")
    assert d.task_class == "explore" and d.model == "opus" and d.subagent is None


@pytest.mark.parametrize("goal", [
    "find the files that implement the router and list them",
    "find the files that implement the router, then summarize them",
    "find the files that implement the router and show them",
    "find the files that implement the router and explain them.",
    "găsește fișierele care implementează routerul și listează-le",
    "găsește fișierele care implementează routerul și arată-le",
    "gaseste fisierele care implementeaza routerul apoi rezumă-le",
    "find the files that implement the router.",
    "find the files that implement the router?",
])
def test_read_only_continuations_still_explore(goal):
    assert _cls(goal) == "explore"
    assert _cls(_strip(goal)) == "explore"


@pytest.mark.parametrize("goal", [
    "find the files that implement the router and rewire them",
    "find the files that implement the router and port them to rust",
    "find the files that implement the router, then rewire them",
    "find the files that implement the router and harmonize them",
    "găsește fișierele care implementează routerul și portează-le în rust",
])
def test_unknown_tails_stay_implement(goal):
    """The tail is an allowlist: an unknown verb after the clause keeps main's class."""
    assert _cls(goal) == "implement"
    assert _cls(_strip(goal)) == "implement"


@pytest.mark.parametrize("goal", [
    "find the class that implements auth, then change it to use OAuth",
    "find the class that implements the router. Change it.",
    "find the file that implements the router then edit it",
    "find the function that writes the log and modify it",
])
def test_inflected_verb_prompts_are_left_to_main(goal):
    """No implement keyword matches (main already routes these as explore); the guard must not fire."""
    assert "intent:read_only_relative_clause" not in " ".join(route(POLICY, goal).applied_rules)
