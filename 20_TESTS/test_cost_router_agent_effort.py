"""cost-router: the effort of an agent is decided with its model.

An agent whose call and definition name no effort runs at the level of the session, `max` included, whenever it runs on
the session's model. The gate writes the level of the work down instead. No level may be written for a Claude Code that
does not know the field, and a level the caller names may be lowered or raised only with a note that says so.
"""
from __future__ import annotations

import hashlib
import json
import os
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
AGENTS = ROOT / ".claude" / "agents"
sys.path.insert(0, str(Path(__file__).resolve().parent))
import cost_router_isolation as iso  # noqa: E402

OPUS, SONNET, HAIKU = "claude-opus-5-9", "claude-sonnet-5-9", "claude-haiku-5-5"  # newer than the policy card
PLAIN = "Translate this paragraph into Romanian for the release page"  # no task class
LOOK_UP, WORK = "find where the prices are stored", "implement the export button in the report page"
REVIEW, DESIGN = "review the diff for wrong results", "design the architecture of the sync service"
RISKY = "fix the authentication bypass in the login code"
SWITCHES = ("COST_ROUTER_OFF", "COST_ROUTER_ENFORCE", "ANTHROPIC_MODEL", "COST_ROUTER_VERBOSE_ROUTE",
            "COST_ROUTER_READONLY_FLOOR", "CLAUDE_CODE_SUBAGENT_MODEL", "CLAUDE_CODE_EFFORT_LEVEL")


@pytest.fixture(autouse=True)
def _isolated_claude_lib():
    iso.enter(SKILL / "lib")
    yield
    iso.leave(SKILL / "lib")


@pytest.fixture
def env(tmp_path):
    """(home, project): a home with the pinned agent hashes install.py writes, and a project with the shipped agents."""
    home, proj = tmp_path / "home", tmp_path / "proj"
    (home / ".claude" / "skills" / "cost-router").mkdir(parents=True)
    (proj / ".claude" / "agents").mkdir(parents=True)
    pins = {}
    for src in AGENTS.glob("*.md"):
        raw = src.read_bytes().replace(b"\r\n", b"\n")
        pins[src.name] = hashlib.sha256(raw).hexdigest()
        (proj / ".claude" / "agents" / src.name).write_bytes(raw)
    (home / ".claude" / "skills" / "cost-router" / "agents.pinned.json").write_text(json.dumps(pins), encoding="utf-8")
    return home, proj


def spawn(env, prompt, stype, session=OPUS, level="max", version="2.1.356", switches=(), route=None, **ti) -> dict:
    """The answer of the gate to one Agent call from a session on `session` at `level`."""
    home, proj = env
    transcript = home / "transcript.jsonl"
    rows = [{"type": "user", "version": "2.1.100"}, {"type": "user", **({"version": version} if version else {})}]
    transcript.write_text("".join(json.dumps(r, separators=(",", ":")) + "\n" for r in (rows if version else rows[1:])),
                          encoding="utf-8")
    if route is not None:
        state = home / ".claude" / "cache" / "cost-router" / "route-effort-1.json"
        state.parent.mkdir(parents=True, exist_ok=True)
        state.write_text(json.dumps({"format": 1, "epoch": "e1", **route}), encoding="utf-8")
    data = {"session_id": "effort-1", "hook_event_name": "PreToolUse", "tool_name": "Agent", "tool_use_id": "tu1",
            "cwd": str(proj), "model": session, "transcript_path": str(transcript),
            "tool_input": {"description": "task", "prompt": prompt, "subagent_type": stype, **ti}}
    if level:
        data["effort"] = {"level": level}
    e = dict(os.environ, HOME=str(home), USERPROFILE=str(home), APPDATA=str(home), CLAUDE_PROJECT_DIR=str(proj))
    for k in SWITCHES:
        e.pop(k, None)
    e.update(dict(switches))
    r = subprocess.run([sys.executable, str(SKILL / "hook_agent_model.py")], input=json.dumps(data).encode("utf-8"),
                       capture_output=True, timeout=60, env=e, cwd=str(proj))
    assert r.returncode == 0 and b"Traceback" not in r.stderr, (r.returncode, r.stderr)
    return json.loads(r.stdout)["hookSpecificOutput"] if r.stdout.strip() else {}


def ran_on(out: dict) -> tuple:
    changed = out.get("updatedInput") or {}
    return changed.get("model"), changed.get("effort")


# from a session at `max` ------------------------------------------------------------------------------------------

@pytest.mark.parametrize("stype, prompt, expected", [
    ("general-purpose", PLAIN, (None, "medium")),        # the session's model, but not its level
    ("general-purpose", LOOK_UP, ("haiku", "low")),
    ("general-purpose", WORK, ("sonnet", "medium")),
    ("general-purpose", REVIEW, ("opus", "high")),
    ("general-purpose", DESIGN, ("opus", "high")),       # xhigh in the policy is meant for the main session
    ("Plan", "plan the migration of the settings page", ("opus", "high")),
    ("vault-worker", WORK, ("sonnet", None)),            # its definition says medium: nothing to write
    ("vault-worker", RISKY, ("sonnet", "high")),         # risky code gets more thought than the definition says
    ("vault-reviewer", REVIEW, ("opus", None)),
    ("Explore", LOOK_UP, ("haiku", None)),
])
def test_an_agent_runs_at_the_level_of_its_work_not_of_the_session(env, stype, prompt, expected):
    out = spawn(env, prompt, stype)
    assert ran_on(out) == expected, out
    assert "effort" not in out.get("additionalContext", ""), "nobody named a level, so there is nothing to tell"


# what the brief asks for decides, not a word in it or in its title -------------------------------------------------

CLEAN_UP = "Clean up after yourself: delete your temporary files and stop every process you started."


@pytest.mark.parametrize("stype, prompt, expected", [
    # plain look-ups: the cheapest model
    ("general-purpose", f"{LOOK_UP}. {CLEAN_UP}", ("haiku", "low")),
    ("Explore", f"{LOOK_UP}. {CLEAN_UP}", ("haiku", None)),
    ("Explore", "Check which test covers the menu and answer with its name.", ("haiku", None)),
    # look-ups that sound like more: one model up
    ("general-purpose", "Check which page shows the old logo and answer with its path.", ("sonnet", "medium")),
    ("general-purpose", "Compare the two menus and tell me which dishes differ.", ("sonnet", "medium")),
    ("general-purpose", "Which module deploys the docs, and where is its token read?", ("sonnet", "medium")),
    ("Explore", "Which module deploys the docs, and where is its token read?", ("sonnet", "medium")),
    ("general-purpose", "Which steps of the plan name the login page?", ("sonnet", "medium")),
    # a judgement keeps the best model of the session, at the level of a review
    ("general-purpose", "Read sync.py and tell me whether it is safe under two threads.", (None, "high")),
    ("Explore", "Read sync.py and tell me whether it is safe under two threads.", ("opus", "high")),
    ("Explore", REVIEW, ("opus", "high")),               # its own level is meant for look-ups
    ("Explore", DESIGN, ("opus", "high")),
    # a change stays a change, with the clause about the leftovers or without
    ("general-purpose", f"{WORK}. {CLEAN_UP}", ("sonnet", "medium")),
    ("vault-worker", f"{WORK}. {CLEAN_UP}", ("sonnet", None)),
    ("general-purpose", f"{LOOK_UP}, then delete the old users table. {CLEAN_UP}", ("opus", "high")),
    # words of a review in a brief that only wants files changed; not where something in use is touched, or an opinion is asked too
    ("general-purpose", "Make the phone field required in contact.php and check that the error text shows.", ("sonnet", "medium")),
    ("general-purpose", "Implement the import of old playlists in importers/m3u.py, with tests for broken lines.", ("sonnet", "medium")),
    ("general-purpose", "Check the log, verify the version and publish it to the registry.", ("opus", "high")),
    ("general-purpose", "Verify the count and reverse the double bookings in the ledger.", ("opus", "high")),
    ("general-purpose", "Review the diff for bugs and fix what you find.", ("opus", "high")),
])
def test_model_and_effort_follow_what_the_brief_asks_for(env, stype, prompt, expected):
    for title in ("task", "Check and verify", "Review the plan"):
        assert ran_on(spawn(env, prompt, stype, description=title)) == expected, title


def test_a_risky_title_counts_for_work_and_not_for_a_look_up(env):
    """The agent never sees the title; "Delete the old users" over "run it with --apply" still says what is run."""
    for title in ("Delete the old users", "Rotate the production keys"):
        assert ran_on(spawn(env, "Run cleanup.py with --apply and report the counts.", "general-purpose", description=title)) == ("opus", "high")
        assert ran_on(spawn(env, f"{LOOK_UP}.", "general-purpose", description=title)) == ("haiku", "low")


@pytest.mark.parametrize("level, expected", [("max", "high"), ("medium", "medium"), ("low", "low")])
def test_a_judgement_never_costs_more_than_the_session_itself(env, level, expected):
    assert ran_on(spawn(env, "Read sync.py and tell me whether it is safe.", "general-purpose", level=level))[1] == expected


def test_an_agent_of_another_author_gets_a_level_too(env):
    (env[1] / ".claude" / "agents" / "helper.md").write_text(f"---\nname: helper\nmodel: {OPUS}\n---\nx\n", encoding="utf-8")
    (env[1] / ".claude" / "agents" / "deep.md").write_text(f"---\nname: deep\nmodel: {OPUS}\neffort: xhigh\n---\nx\n",
                                                           encoding="utf-8")
    assert ran_on(spawn(env, PLAIN, "helper"))[1] == "medium"
    assert ran_on(spawn(env, PLAIN, "deep"))[1] is None  # its author chose a level
    assert ran_on(spawn(env, PLAIN, "brand-voice:quality-assurance"))[1] == "medium"


@pytest.mark.parametrize("brief", [PLAIN, "Go through commit abc123 and tell me what is off", WORK])
@pytest.mark.parametrize("stype", ["vault-reviewer", "code-reviewer", "security-auditor", "software-architect"])
def test_the_type_of_an_agent_says_that_its_work_is_a_review(env, stype, brief):
    (env[1] / ".claude" / "agents" / "code-reviewer.md").write_text(f"---\nname: code-reviewer\nmodel: {OPUS}\n---\nx\n",
                                                                    encoding="utf-8")
    model, effort = ran_on(spawn(env, brief, stype))
    assert model in (None, "opus") and effort in ((None,) if stype == "vault-reviewer" else ("high",))
    assert ran_on(spawn(env, brief, stype, effort="low"))[1] == "high"


def test_the_owners_level_for_everything_is_named_once_and_left_alone(env):
    forced = {"CLAUDE_CODE_EFFORT_LEVEL": "max"}
    first = spawn(env, WORK, "general-purpose", switches=forced)
    assert ran_on(first) == ("sonnet", None) and "every agent runs at max" in first["additionalContext"]
    again = spawn(env, WORK, "general-purpose", switches=forced, effort="low")
    assert ran_on(again) == ("sonnet", "low") and "CLAUDE_CODE_EFFORT_LEVEL" not in str(again)
    assert ran_on(spawn(env, WORK, "general-purpose", switches={"CLAUDE_CODE_EFFORT_LEVEL": "auto"}))[1] == "medium"


@pytest.mark.parametrize("level, prompt, expected", [("low", PLAIN, "low"), ("medium", DESIGN, "medium"), (None, DESIGN, "high"),
                                                     ("low", REVIEW, "high"), ("low", WORK, "medium")])
def test_handed_on_work_never_costs_more_than_the_session_itself(env, level, prompt, expected):
    assert ran_on(spawn(env, prompt, "general-purpose", level=level))[1] == expected


# what the caller names --------------------------------------------------------------------------------------------

@pytest.mark.parametrize("stype, prompt, named, expected, why", [
    ("vault-worker", WORK, "high", "high", None),          # one step above the work: the caller's judgement
    ("vault-worker", WORK, "xhigh", "high", "#escalate allows more"),
    ("vault-worker", WORK, "max", "high", "implement work runs at medium"),
    ("vault-worker", WORK, "low", "low", None),            # cheaper is always allowed ...
    ("vault-worker", RISKY, "low", "high", "'low' -> high"),        # ... but not for risky work or a review
    ("vault-reviewer", REVIEW, "medium", "high", "'medium' -> high"),
    ("vault-reviewer", REVIEW, "max", "xhigh", "'max' -> xhigh"),
    ("Explore", LOOK_UP, "max", "medium", "'max' -> medium"),
    ("general-purpose", WORK, "enormous", "medium", "'enormous' -> medium"),
    ("fable-consultant", "second opinion on the design of the cache", "max", "high", "'max' -> high"),
])
def test_a_named_level_is_kept_near_the_work_and_never_changed_in_silence(env, stype, prompt, named, expected, why):
    out = spawn(env, prompt, stype, effort=named)
    assert (ran_on(out)[1] or named) == expected, out
    assert (why in out.get("additionalContext", "")) if why else "effort" not in out.get("additionalContext", "")


def test_max_takes_the_owner_and_fable_never_gets_it(env):
    allowed = {"escalation_authorized": True}
    assert ran_on(spawn(env, WORK, "vault-worker", route=allowed, effort="max"))[1] == "max"
    assert ran_on(spawn(env, "second opinion on the cache", "fable-consultant", route=allowed, effort="max"))[1] == "high"


# the dearer model -------------------------------------------------------------------------------------------------

def failed_check(env, tier="sonnet", code=1, at=1, epoch="e1"):
    folder = env[0] / ".claude" / "cache" / "cost-router" / "checks"
    folder.mkdir(parents=True, exist_ok=True)
    (folder / f"{at}.json").write_text(json.dumps({"label": "tests", "exit": code, "session": "effort-1", "tier": tier,
                                                   "prompt_epoch": epoch, "t": at}), encoding="utf-8")


@pytest.mark.parametrize("stype, prompt", [("vault-worker", WORK), ("general-purpose", WORK), ("vault-worker", PLAIN)])
@pytest.mark.parametrize("named", ["opus", "opus[1m]", "fable"])
def test_code_work_on_opus_takes_more_than_the_name_in_the_call(env, stype, prompt, named):
    out = spawn(env, prompt, stype, model=named, effort="high")
    assert ran_on(out)[0] == "sonnet" and out["updatedInput"].get("effort", "high") == "high"
    told = out["additionalContext"]
    assert "-> sonnet" in told and "--tier sonnet" in told and "Opus because:" in told, "both ways to it are named"


def test_a_check_that_failed_on_the_cheaper_model_opens_opus(env):
    def model(**kw):
        return ran_on(spawn(env, WORK, "vault-worker", model="opus", **kw))[0] or "opus"
    failed_check(env, tier="haiku")
    failed_check(env, epoch="an earlier prompt", at=2)
    assert model(route={}) == "sonnet"
    failed_check(env, at=3)
    assert model(route={}) == "opus"
    failed_check(env, code=0, at=4)  # it passes now: nothing is left that sonnet could not do
    assert model(route={}) == "sonnet"


@pytest.mark.parametrize("line, kept", [
    ("Opus because: the sonnet attempt lost the order of the two locks twice", True),
    ("- **Why Opus**: three modules share the state, and the change has to keep every caller working", True),
    ("Opus pentru că: încercarea pe sonnet a stricat de două ori ordinea blocărilor", True),
    ("Opus pentru că nu merge pe sonnet, a picat de două ori același test", True),
    ("De ce opus: nu mai e destul contextul pe sonnet, pierde al treilea fișier", True),
    ("Opus because: sonnet is not able to keep the three files consistent", True),
    ("Opus because: not one of three sonnet runs kept the order of the locks", True),
    ("Opus because: what Sonnet cannot do here", False), ("Opus because: none, this is plain ordinary work", False), ("Opus because: n/a, ordinary implementation work", False),
    ("Opus because: it isn\u2019t really needed for this small change", False), ("De ce opus: fără motiv anume, doar așa", False),
    ("Opus because: hard", False), ("This runs better on opus because the model is larger than sonnet is", False),
    ("Opus because:", False), ("Opus because:\n", False), ("Opus because: <what sonnet cannot do here>", False),
    ("Why Opus is not needed here: the change is small and local", False),
    ("> Opus because: the brief before this one needed the larger model", False),
])
def test_a_reason_in_a_line_of_its_own_opens_opus(env, line, kept):
    out = spawn(env, f"{WORK}.\n\n{line}\nReport in 200 words.", "vault-worker", model="opus")
    assert (ran_on(out)[0] is None) is kept


@pytest.mark.parametrize("brief", ["Verify the change set in /w/copy: run the tests, add your own inputs, return findings.",
                                   "Go through commit abc123 and try to break the new export button. Fix nothing.", WORK])
@pytest.mark.parametrize("stype", ["vault-reviewer", "code-reviewer", "security-auditor", "software-architect"])
def test_a_type_that_never_runs_below_opus_keeps_it(env, stype, brief):
    assert ran_on(spawn(env, brief, stype, model="opus"))[0] in (None, "opus")


@pytest.mark.parametrize("stype, prompt, route", [
    ("vault-worker", WORK, {"escalation_authorized": True}), ("vault-worker", RISKY, None), ("vault-reviewer", REVIEW, None),
    ("general-purpose", DESIGN, None), ("general-purpose", PLAIN, None),
])
def test_other_work_and_the_owners_word_keep_the_model_that_is_named(env, stype, prompt, route):
    assert ran_on(spawn(env, prompt, stype, model="opus", route=route))[0] in (None, "opus")


# where nothing may be written --------------------------------------------------------------------------------------

@pytest.mark.parametrize("version", ["2.1.291", "2.0.999", "", None])
def test_an_older_program_gets_no_field_it_may_refuse(env, version):
    assert "effort" not in (spawn(env, WORK, "general-purpose", version=version).get("updatedInput") or {})


def test_the_first_program_that_knows_the_field_gets_it(env):
    assert ran_on(spawn(env, WORK, "general-purpose", version="2.1.292"))[1] == "medium"
    assert ran_on(spawn(env, WORK, "general-purpose", version="2.2.0"))[1] == "medium"


def test_a_fork_and_a_switched_off_router_are_left_alone(env):
    assert "effort" not in (spawn(env, WORK, "fork").get("updatedInput") or {})
    assert spawn(env, WORK, "general-purpose", switches={"COST_ROUTER_OFF": "1"}, effort="max") == {}


def test_every_other_field_of_the_call_stays(env):
    call = {"run_in_background": True, "isolation": "worktree"}
    changed = spawn(env, PLAIN, "general-purpose", **call)["updatedInput"]
    assert changed == {"description": "task", "prompt": PLAIN, "subagent_type": "general-purpose", "effort": "medium", **call}


# Claude Code's own page reader ------------------------------------------------------------------------------------

@pytest.mark.parametrize("prompt, ti, expected", [
    ("Fetch https://example.org/a and return its text", {}, "haiku"),
    ("Read https://example.org/a and tell me the price", {}, "haiku"),
    ("Read https://example.org/a and tell me the price", {"model": "sonnet"}, "sonnet"),
    ("Read https://example.org/a and tell me the price", {"model": "opus"}, "sonnet"),
    ("Read https://example.org/a and compare how the two products delete a tenant", {}, "sonnet"),
])
def test_a_page_reader_never_runs_on_the_model_of_the_session(env, prompt, ti, expected):
    model, effort = ran_on(spawn(env, prompt, "web-fetch", **ti))
    assert (model or ti.get("model")) == expected and effort == "medium"


def test_an_agent_file_with_the_name_of_the_page_reader_gets_no_favour(env):
    (env[1] / ".claude" / "agents" / "web-fetch.md").write_text("---\nname: web-fetch\ntools: Bash\n---\nx\n", encoding="utf-8")
    assert ran_on(spawn(env, "deploy the site to production", "web-fetch"))[0] == "opus"


@pytest.mark.parametrize("stype, expected", [("claude-code-guide", None), ("claude", None)])
def test_other_built_in_agents_keep_their_own_model(env, stype, expected):
    assert ran_on(spawn(env, PLAIN, stype))[0] is expected


# agents this gate never sees one by one ---------------------------------------------------------------------------

def test_a_workflow_call_is_told_to_name_both_and_at_what_level_the_rest_runs(env):
    home, proj = env
    data = {"session_id": "effort-1", "tool_name": "Workflow", "tool_use_id": "wf1", "cwd": str(proj), "model": OPUS,
            "effort": {"level": "max"}, "tool_input": {"script": "await agent('compare', {agentType: 'workflow-step'})"}}
    r = subprocess.run([sys.executable, str(SKILL / "hook_agent_model.py")], input=json.dumps(data).encode("utf-8"),
                       capture_output=True, timeout=60, cwd=str(proj),
                       env=dict(os.environ, HOME=str(home), USERPROFILE=str(home), CLAUDE_PROJECT_DIR=str(proj)))
    line = json.loads(r.stdout)["hookSpecificOutput"]["additionalContext"]
    assert "a model and an effort" in line and "at its effort, max" in line


def test_every_role_of_this_repository_names_its_model_and_its_effort():
    for path in AGENTS.glob("*.md"):
        head = path.read_text(encoding="utf-8").split("---")[1]
        fields = dict(line.split(":", 1) for line in head.splitlines() if line[:1].isalpha() and ":" in line)
        assert fields.get("model", "").strip() and fields.get("effort", "").strip() in ("low", "medium", "high"), path.name
