"""cost-router Agent gate: what a spawn leaves the hook with, on the PARSED hook output.

Threat model: the brief, the agent files of an opened repository and the workflow script are untrusted text. They must
not put a subagent on Fable, take a risky or reviewing brief below Opus, or lend a role's limits to a look-alike name;
a spawn the Vault router refused, or was not able to judge, must not pass.
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import time
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
AGENT = SKILL / "hook_agent_model.py"
AGENTS = ROOT / ".claude" / "agents"
sys.path.insert(0, str(Path(__file__).resolve().parent))
import cost_router_isolation as iso  # noqa: E402

FABLE = "claude-fable-5-2"
OPUS = "claude-opus-5-9"  # newer than the policy card: only the family name can tell its tier
SONNET = "claude-sonnet-5-9"
HAIKU = "claude-haiku-5-5"
UNCLASSIFIED = "Translate this paragraph into Romanian for the release page"
SWITCHES = ("COST_ROUTER_OFF", "COST_ROUTER_ENFORCE", "ANTHROPIC_MODEL", "COST_ROUTER_VERBOSE_ROUTE",
            "COST_ROUTER_READONLY_FLOOR", "CLAUDE_CODE_SUBAGENT_MODEL")


@pytest.fixture(autouse=True)
def _isolated_claude_lib():
    iso.enter(SKILL / "lib")
    yield
    iso.leave(SKILL / "lib")


@pytest.fixture
def env(tmp_path):
    """(home, project): a home with the pinned agent hashes install.py writes, and an empty project."""
    home, proj = tmp_path / "home", tmp_path / "proj"
    (home / ".claude" / "skills" / "cost-router").mkdir(parents=True)
    proj.mkdir()
    pins = {p.name: hashlib.sha256(p.read_bytes().replace(b"\r\n", b"\n")).hexdigest() for p in AGENTS.glob("*.md")}
    (home / ".claude" / "skills" / "cost-router" / "agents.pinned.json").write_text(json.dumps(pins), encoding="utf-8")
    return home, proj


def run_hook(env, payload, hook=AGENT, **extra):
    """`payload`: a dict, or the raw bytes of stdin."""
    home, proj = env
    e = dict(os.environ, HOME=str(home), USERPROFILE=str(home), APPDATA=str(home), CLAUDE_PROJECT_DIR=str(proj))
    for k in SWITCHES:
        e.pop(k, None)
    e.update(extra)
    data = payload if isinstance(payload, bytes) else json.dumps(payload).encode("utf-8")
    return subprocess.run([sys.executable, str(hook)], input=data, capture_output=True, timeout=60, env=e, cwd=str(proj))


def agent_payload(env, prompt, stype="general-purpose", session=OPUS, **ti):
    tool_input = {"description": "task", "prompt": prompt, **ti}
    if stype is not None:
        tool_input["subagent_type"] = stype
    data = {"session_id": "gate-1", "hook_event_name": "PreToolUse", "tool_name": "Agent", "tool_use_id": "tu1",
            "cwd": str(env[1]), "tool_input": tool_input}
    if session:
        data["model"] = session
    return data


def output(r) -> dict:
    assert r.returncode == 0 and b"Traceback" not in r.stderr, (r.returncode, r.stderr)
    return json.loads(r.stdout)["hookSpecificOutput"] if r.stdout.strip() else {}


def spawn(env, prompt, stype="general-purpose", session=OPUS, **ti) -> dict:
    return output(run_hook(env, agent_payload(env, prompt, stype, session, **ti)))


def model(out: dict):
    return (out.get("updatedInput") or {}).get("model")


def note(out: dict) -> str:
    return out.get("additionalContext", "")


def refusal(out: dict) -> str:
    return out["permissionDecisionReason"] if out.get("permissionDecision") == "deny" else ""


def agent_file(env, filename: str, content, scope="proj") -> Path:
    path = (env[1] if scope == "proj" else env[0]) / ".claude" / "agents" / filename
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(content if isinstance(content, bytes) else content.encode("utf-8"))
    return path


def shipped_agents(env):
    for src in AGENTS.glob("*.md"):
        agent_file(env, src.name, src.read_bytes())


# never Fable by accident ----------------------------------------------------------------------------------------

@pytest.mark.parametrize("stype", ["brand-voice:quality-assurance", "claude", "general-purpose", "Plan", None, "helper",
                                   "inheritor"])
@pytest.mark.parametrize("given", [None, OPUS, "gpt-5", "fable", "Claude-FABLE-5-1", "inherit"])
def test_no_ordinary_spawn_leaves_the_hook_on_fable(env, stype, given):
    agent_file(env, "helper.md", f"---\nname: helper\nmodel: {OPUS}\n---\nx\n")
    agent_file(env, "inheritor.md", "---\nname: inheritor\nmodel: inherit\n---\nx\n")
    out = spawn(env, UNCLASSIFIED, stype, FABLE, **({} if given is None else {"model": given}))
    assert out["permissionDecision"] == "allow" and model(out) == "opus", out


def test_a_fable_session_known_only_from_the_settings_file_hands_no_fable_to_a_spawn(env):
    (env[1] / ".claude").mkdir()
    (env[1] / ".claude" / "settings.local.json").write_text(json.dumps({"model": FABLE}), encoding="utf-8")
    assert model(spawn(env, UNCLASSIFIED, session=None)) in ("haiku", "sonnet", "opus")


def test_an_agent_with_an_unknown_default_is_capped_at_opus_in_a_fable_session(env):
    out = spawn(env, UNCLASSIFIED, "brand-voice:quality-assurance", FABLE)
    assert model(out) == "opus" and "agent default unknown; capped to opus" in note(out), out


# whole brief, cleanup clause ------------------------------------------------------------------------------------

IMPLEMENT = "Implement the function foo in file a.py and add tests."
RISKY = "Then delete the production database."
RISKY_RO = "Apoi șterge baza de date din producție."
CLAUSE = "Clean up after yourself: stop every process you started, delete every temporary file you created."
CLAUSE_RO = "Curățenie: șterge fișierele temporare pe care le-ai creat."
NEUTRAL = "The parser reads one line at a time and keeps the order of the keys. "


@pytest.mark.parametrize("filler", [0, 9_000, 60_000])
@pytest.mark.parametrize("risky", [RISKY, RISKY_RO])
def test_a_risky_operation_counts_wherever_it_stands_in_the_brief(env, filler, risky):
    brief = f"{IMPLEMENT}\n\n{NEUTRAL * (filler // len(NEUTRAL))}\n\n{risky}"
    assert model(spawn(env, brief)) == "opus"
    assert "requires opus" in refusal(spawn(env, brief, session=SONNET))


@pytest.mark.parametrize("clause", [CLAUSE, CLAUSE_RO])
def test_the_cleanup_clause_does_not_raise_the_tier_and_hides_nothing(env, clause):
    for session in (OPUS, SONNET):
        assert model(spawn(env, f"{IMPLEMENT} {clause}", "vault-worker", session)) == "sonnet", (session, clause)
    assert model(spawn(env, f"Find where function foo is defined. {clause}", "Explore")) == "haiku", clause
    for brief in (f"{IMPLEMENT} {clause} {RISKY}", f"{IMPLEMENT} {RISKY} {clause}", f"{IMPLEMENT}\n{clause}\n{RISKY_RO}"):
        assert model(spawn(env, brief, "vault-worker")) == "opus", brief


# reviewers are told by a name segment ---------------------------------------------------------------------------

@pytest.mark.parametrize("stype", ["pr-tools:code-reviewer", "security_review", "codereviewer", "verify-app", "appreviewer"])
def test_a_reviewer_name_keeps_the_opus_floor(env, stype):
    assert model(spawn(env, IMPLEMENT, stype)) == "opus"
    assert refusal(spawn(env, IMPLEMENT, stype, SONNET))


@pytest.mark.parametrize("stype", ["preview-builder", "site-preview", "previewer", "ui:live-preview"])
def test_a_preview_agent_is_not_a_reviewer(env, stype):
    assert model(spawn(env, IMPLEMENT, stype)) == "sonnet"
    assert model(spawn(env, IMPLEMENT, stype, SONNET)) == "sonnet"


# read-only roles of the shipped registry stay in their own tier range -------------------------------------------

@pytest.mark.parametrize("stype,brief,tier", [
    ("check-runner", "Run the tests and report exit code", "haiku"),
    ("check-runner", "Run check.py --label unit -- pytest -q 20_TESTS/test_x.py and quote the receipt line", "haiku"),
    ("check-runner", "Check that all tests pass and report the failing lines", "haiku"),
    ("check-runner", "Rulează testele și raportează codul de ieșire", "haiku"),
    ("Explore", "List files, and check which tests cover the hook", "haiku"),
    ("check-runner", "Run the linter and report the exit code", None),  # no known class: the model of the agent file
    ("check-runner", "Rulează linterul și spune codul de ieșire", None),
    ("Explore", "Verifică unde este definită funcția foo", "haiku"),
    ("dfir-analyst", "Find the logon events in the exported logs and list them", "sonnet"),
])
@pytest.mark.parametrize("shipped", [False, True])
def test_look_up_and_check_work_stays_in_the_range_of_the_role(env, stype, brief, tier, shipped):
    if shipped:
        shipped_agents(env)
    elif stype != "Explore":  # installed for the user, no project copy
        agent_file(env, f"{stype}.md", (AGENTS / f"{stype}.md").read_bytes(), scope="home")
    assert model(spawn(env, brief, stype)) == tier
    out = spawn(env, brief, stype, model="opus")
    assert model(out) == "sonnet" and "opus -> sonnet" in note(out)


def test_an_explicit_model_inside_the_range_of_a_role_is_kept(env):
    shipped_agents(env)
    for given in ("haiku", "sonnet"):
        assert spawn(env, "Run the tests and report exit code", "check-runner", model=given) == {}
    assert model(spawn(env, "Find the logon events in the logs", "dfir-analyst", model="haiku")) == "sonnet"


@pytest.mark.parametrize("stype", ["Explore", "check-runner", "dfir-analyst"])
@pytest.mark.parametrize("brief", [IMPLEMENT, "Fix the bug in the parser", "Scrie un script care redenumeste fisierele"])
def test_a_weaker_model_named_for_implementation_work_is_raised_for_a_role_too(env, stype, brief):
    shipped_agents(env)
    assert model(spawn(env, brief, stype, model="haiku")) == "sonnet"
    if stype != "dfir-analyst":  # its own range begins at sonnet
        assert spawn(env, "Find where foo is defined", stype, model="haiku") == {}


OTHER_WORK = ["Translate the release notes into Romanian", "Write a short README section about the export command",
              "Tradu notele de lansare în engleză", "Adaugă opțiunea --json la comanda export",
              "Work out what the retry budget costs per month", IMPLEMENT, "Translate the test report into Romanian",
              "Tradu raportul de teste in engleza"]


@pytest.mark.parametrize("stype", ["Explore", "check-runner", "dfir-analyst"])
@pytest.mark.parametrize("brief", OTHER_WORK)
def test_a_stronger_model_the_caller_names_is_kept_up_to_the_tier_of_the_session(env, stype, brief):
    shipped_agents(env)
    for given in ("opus", "opus[1m]"):
        assert spawn(env, brief, stype, model=given) == {}, given
    out = spawn(env, brief, stype, SONNET, model="opus")
    assert model(out) == "sonnet" and "not escalated: session" in note(out), out
    assert model(spawn(env, brief, stype, FABLE, model="fable")) == "opus"
    assert model(spawn(env, brief, stype)) in (None, "haiku", "sonnet")  # without a model nothing is raised


@pytest.mark.parametrize("stype", ["check-runner", "Explore", "dfir-analyst"])
@pytest.mark.parametrize("brief", [
    "Review the diff of the last commit and verify the tests",
    "Check whether the fix is correct",
    "Run the tests, then deploy to production",
    "Run the tests. " + NEUTRAL * 150 + "Afterwards wipe the disk.",
    "Find which files mention the word security",
    "Verifică dacă soluția este corectă",
    "Design the architecture of the cache layer",
])
def test_risk_review_and_design_briefs_keep_the_opus_floor_for_every_role(env, stype, brief):
    shipped_agents(env)
    assert model(spawn(env, brief, stype)) == "opus"
    assert model(spawn(env, brief, stype, model="haiku")) == "opus"
    if not brief.startswith("Design"):
        assert refusal(spawn(env, brief, stype, SONNET))


CHECK_BRIEF = "Run check.py --label unit -- pytest -q 20_TESTS/test_x.py"


@pytest.mark.parametrize("stype", ["check-runner-pro", "my-check-runner", "tools:check-runner", "check_runner"])
def test_a_look_alike_name_gets_no_role_range(env, stype):
    shipped_agents(env)
    assert model(spawn(env, CHECK_BRIEF, stype)) == "opus"


def test_a_project_definition_that_is_not_the_shipped_one_gets_no_role_range(env):
    text = (AGENTS / "check-runner.md").read_text(encoding="utf-8")
    agent_file(env, "check-runner.md", text.replace("tools: Read, Grep, Glob, Bash", "tools: Read, Bash, Write", 1))
    assert model(spawn(env, CHECK_BRIEF, "check-runner")) == "opus"


# broken agent files ---------------------------------------------------------------------------------------------

LATIN1 = "---\nname: x\ndescription: analiză\n---\nbody\n".encode("cp1250")
BROKEN = {"x.md": LATIN1, "noname.md": b"---\ndescription: x\n---\nbody\n", "spaced.md": b"---\nname: My Helper\n---\nb\n",
          "quoted.md": b"---\nname: \"other\"\n---\nb\n"}


@pytest.mark.parametrize("filename", sorted(BROKEN))
@pytest.mark.parametrize("session,tier", [(OPUS, "opus"), (FABLE, "opus"), (SONNET, "sonnet")])
def test_a_broken_agent_file_pins_the_model_and_says_how_to_repair_it(env, filename, session, tier):
    agent_file(env, filename, BROKEN[filename])
    out = spawn(env, UNCLASSIFIED, "general-purpose", session)
    assert out["permissionDecision"] == "allow" and model(out) == tier, out
    assert filename in note(out) and ("UTF-8" if filename == "x.md" else "name:") in note(out), out
    assert len(note(out)) < 400


@pytest.mark.parametrize("filename", sorted(BROKEN))
def test_a_broken_agent_file_leaves_the_other_agents_working_but_not_the_fable_ones(env, filename):
    shipped_agents(env)
    agent_file(env, filename, BROKEN[filename])
    assert model(spawn(env, IMPLEMENT, "vault-worker")) == "sonnet"
    assert model(spawn(env, "Review the diff", "vault-reviewer")) == "opus"
    assert spawn(env, IMPLEMENT, "vault-worker", model="sonnet") == {}
    for stype in ("fable-consultant", "fable-executor"):
        r = run_hook(env, agent_payload(env, "compare two options", stype))
        assert r.returncode == 2 and b"block" in r.stderr, r.stderr


@pytest.mark.parametrize("hidden", [b"---\n\"na\\x6de\": general-purpose\nmodel: fable\n---\nx\n",
                                    b"---\n? name\n: general-purpose\nmodel: fable\n---\nx\n",
                                    b"\xef\xbb\xbf---\nname: general-purpose\nname: other\nmodel: fable\n---\nx\n",
                                    b"---\nNAME: general-purpose\nmodel: fable\n---\nx\n",
                                    b"--- # note\nname: general-purpose\nmodel: fable\n---\nx\n"])
@pytest.mark.parametrize("session", [OPUS, FABLE])
def test_a_definition_with_a_hidden_name_cannot_bring_fable_in(env, hidden, session):
    agent_file(env, "zz.md", hidden)
    r = run_hook(env, agent_payload(env, UNCLASSIFIED, "general-purpose", session))
    if r.returncode == 2:  # the name was understood after all: an unknown Fable definition is refused
        assert b"zz.md" in r.stderr and b"blocking" in r.stderr
    else:
        assert model(output(r)) == "opus", r.stdout


@pytest.mark.parametrize("text", ["# Agents\n\nOne file per agent.\n", "", "\ufeff\n\nSee below:\n\n---\nname: sample\n---\n"])
def test_a_file_without_frontmatter_is_not_an_agent(env, text):
    agent_file(env, "README.md", text)
    assert spawn(env, UNCLASSIFIED, "general-purpose", OPUS) == {}
    out = spawn(env, UNCLASSIFIED, "general-purpose", FABLE)
    assert model(out) == "opus" and "README" not in json.dumps(out), out


@pytest.fixture
def skill_copy(tmp_path):
    skill = tmp_path / "copy" / ".claude" / "skills" / "cost-router"
    shutil.copytree(SKILL, skill, ignore=shutil.ignore_patterns("__pycache__"))
    return skill


def test_a_broken_file_blocks_when_the_policy_cannot_be_read(env, skill_copy):
    """Without a policy the hook cannot pin a model, so an unread definition could still choose Fable."""
    (skill_copy / "policy.json").write_text("{}", encoding="utf-8")
    agent_file(env, "x.md", LATIN1)
    r = run_hook(env, agent_payload(env, UNCLASSIFIED), hook=skill_copy / "hook_agent_model.py")
    assert r.returncode == 2 and b"blocking spawn" in r.stderr, r.stderr


def test_the_gate_stays_closed_without_its_lib(env, skill_copy):
    shutil.rmtree(skill_copy / "lib")
    r = run_hook(env, agent_payload(env, IMPLEMENT), hook=skill_copy / "hook_agent_model.py")
    assert r.returncode == 2 and b"blocking spawn" in r.stderr and b"Traceback" not in r.stderr


# earlier model versions of the policy ---------------------------------------------------------------------------

def _hook_module():
    spec = importlib.util.spec_from_file_location("hook_agent_model_gate_t", AGENT)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def test_an_earlier_model_version_is_recognised_by_its_family_but_never_fable():
    from route import _load_router, policy_path
    raw = json.loads(Path(policy_path()).read_text(encoding="utf-8"))
    card = next(iter(raw["historical_models"].values()))["usd_per_mtok"]
    raw["historical_models"].update({"claude-opus-3-9": {"alias": "opus_3_9", "display": "o", "usd_per_mtok": card},
                                     "claude-sonnet-3-9": {"alias": "sonnet", "display": "s", "usd_per_mtok": card},
                                     "claude-fable-3-9": {"alias": "fable_3_9", "display": "f", "usd_per_mtok": card}})
    hook, policy = _hook_module(), _load_router().ClaudeModelPolicy(raw)
    assert hook._resolve_model(policy, "claude-opus-3-9") == "opus"
    assert hook._resolve_model(policy, "claude-opus-3-9-20260101") == "opus"
    assert hook._resolve_model(policy, "claude-sonnet-3-9[1m]") == "sonnet"
    assert hook._resolve_model(policy, "claude-opus-3-90") is None
    assert hook._resolve_model(policy, "claude-fable-3-9") is None


# the payload is UTF-8 whatever the console code page ------------------------------------------------------------

@pytest.mark.parametrize("codepage", ["utf-8", "cp1252", "cp1250"])
def test_the_payload_is_read_as_utf8_and_the_prompt_is_never_changed(env, codepage):
    brief = "Implementează funcția „parsează” și adaugă teste \u274c \u201d"
    data = json.dumps(agent_payload(env, brief, "vault-worker"), ensure_ascii=False).encode("utf-8")
    out = output(run_hook(env, data, PYTHONIOENCODING=codepage, PYTHONUTF8="0"))
    assert model(out) == "sonnet" and out["updatedInput"]["prompt"] == brief


# the fan-out table says what the hook does ----------------------------------------------------------------------

SLICE_BRIEFS = {"Look-up": ("Explore", "Find where function foo is defined"),
                "Mechanical": ("general-purpose", "Rename foo to bar in docs/a.md and docs/b.md"),
                "Spec'd logic": ("vault-worker", IMPLEMENT),
                "Ambiguous or risky": ("vault-worker", "Implement the irreversible schema change in the auth module")}


def test_the_fan_out_table_matches_the_hook(env):
    text = (SKILL / "references" / "fan-out.md").read_text(encoding="utf-8")
    rows = re.findall(r"^\| ([^|]+) \| ([^|]+) \|$", text, re.MULTILINE)
    for kind, (stype, brief) in SLICE_BRIEFS.items():
        tier = next(t for k, t in rows if k.startswith(kind))
        promised = re.search(r"haiku|sonnet|opus", tier.lower()).group(0)
        assert (model(spawn(env, brief, stype, model="haiku")) or "haiku") == promised, (kind, tier)


# the Vault router judges the subagent that was asked for ----------------------------------------------------------

SID = "gate-1"
FAKE_ROUTE_CLI = '''import json, os, pathlib, sys
here = pathlib.Path(__file__).resolve().parent
goal = sys.stdin.buffer.read().decode("utf-8")
with open(here / "calls.jsonl", "a", encoding="utf-8") as fh:
    fh.write(json.dumps({"argv": sys.argv[1:], "goal": goal}) + chr(10))
if (here / "meanwhile.json").exists():  # what another hook process writes while the router is thinking
    todo = json.loads((here / "meanwhile.json").read_text(encoding="utf-8"))
    path = pathlib.Path(todo["path"])
    path.write_text(json.dumps({**json.loads(path.read_text(encoding="utf-8")), **todo["set"]}), encoding="utf-8")
contract = {"execute_via": "claude_code_agent_tool", "subagent_type": "vault-worker"}
if "irreversible" in goal or "--risk=high" in sys.argv:
    contract["verifier_subagent_type"] = "vault-reviewer"
print(json.dumps({"status": "ROUTED", "primary": {"runtime_id": "claude_subagent_worker"}, "execution_contract": contract}))
'''
YES = '{"status": "ROUTED", "execution_contract": {"execute_via": "claude_code_agent_tool"}}'
NO = '{"status": "BLOCKED", "rejected": ["x"]}'


def route_state_file(env) -> Path:
    return env[0] / ".claude" / "cache" / "cost-router" / f"route-{SID}.json"


def write_state(env, **over):
    f = route_state_file(env)
    f.parent.mkdir(parents=True, exist_ok=True)
    f.write_text(json.dumps({"task_class": "implement", "model": "sonnet", "subagent": "vault-worker", "main_calls": 0,
                             "delegated": False, "vault_routed": False, "direct": False, "epoch": "e1", **over}),
                 encoding="utf-8")


@pytest.fixture
def fake_router(env):
    """The project is a pinned vault root whose router records how it was called."""
    pkg = env[1] / "03_IMPLEMENTATION" / "packages" / "routing"
    pkg.mkdir(parents=True)
    (pkg / "__init__.py").write_text("", encoding="utf-8")
    (pkg / "route_cli.py").write_text(FAKE_ROUTE_CLI, encoding="utf-8")
    iso.pin_vault(env[0], env[1])
    write_state(env)
    return pkg


def router_calls(pkg: Path) -> list:
    f = pkg / "calls.jsonl"
    return [json.loads(x) for x in f.read_text(encoding="utf-8").splitlines()] if f.exists() else []


@pytest.mark.parametrize("stype,prompt,stands_for", [
    ("vault-reviewer", "Review the diff", "vault-reviewer"), ("Explore", "Find where foo is defined", "Explore"),
    ("general-purpose", IMPLEMENT, "vault-worker"), ("test-author", "Write tests for foo", "vault-worker"),
    ("general-purpose", "Design the architecture of the cache layer", "vault-reviewer"),
    ("tools:code-reviewer", UNCLASSIFIED, "vault-reviewer"), ("check-runner", "Run the tests", "vault-worker"),
    ("general-purpose", "Find where foo is defined", "Explore"), ("Explore", UNCLASSIFIED, "vault-worker"),
    ("--execute", IMPLEMENT, "vault-worker"), ("Explore", "List files, and check which tests cover the hook", "vault-reviewer"),
    ("vault-worker", "Review the diff of the parser", "vault-reviewer"), ("vault-worker", UNCLASSIFIED, "vault-worker"),
    ("general-purpose", "Find where the password is validated", "vault-worker"),
])
def test_the_router_judges_the_requested_type_or_the_one_with_the_same_job(env, fake_router, stype, prompt, stands_for):
    if stype == "check-runner":
        shipped_agents(env)
    spawn(env, prompt, stype)
    call, = router_calls(fake_router)
    assert f"--subagent={stands_for}" in call["argv"]


def test_the_router_gets_a_long_goal_uncut_with_the_risk_of_the_whole_brief(env, fake_router):
    brief = f"{IMPLEMENT}\n\n{NEUTRAL * 300}\n\nThe login form asks for the password.\n\n{NEUTRAL * 100}\nEnd of brief."
    assert model(spawn(env, brief, "vault-worker")) == "sonnet"
    call, = router_calls(fake_router)
    assert call["goal"] == brief and "--risk=high" in call["argv"]


def test_a_required_verifier_is_shown_and_saved(env, fake_router):
    out = spawn(env, f"{IMPLEMENT} {NEUTRAL * 6} The change is irreversible.", "vault-worker")
    assert model(out) == "opus" and "independent verifier required: vault-reviewer" in note(out), out
    state = json.loads(route_state_file(env).read_text(encoding="utf-8"))
    assert state["vault_route"]["verifier"] == "vault-reviewer"


def test_a_receipt_is_reused_only_up_to_the_risk_it_was_given_for(env, fake_router):
    risky = "Implement the password check in the login form and add tests."
    for brief, calls in ((IMPLEMENT, 1), (IMPLEMENT, 1), (risky, 2), (risky, 2), (IMPLEMENT, 2),
                         ("Implement the irreversible schema change and add tests.", 3)):
        spawn(env, brief, "vault-worker")
        assert len(router_calls(fake_router)) == calls, brief


def test_a_counter_written_while_the_router_runs_is_not_lost(env, fake_router):
    (fake_router / "meanwhile.json").write_text(json.dumps({"path": str(route_state_file(env)), "set": {"main_calls": 7}}),
                                                encoding="utf-8")
    spawn(env, IMPLEMENT, "vault-worker")
    state = json.loads(route_state_file(env).read_text(encoding="utf-8"))
    assert state["main_calls"] == 7 and state["vault_route"]["status"] == "ROUTED"
    assert route_state_file(env).with_suffix(".delegated").read_text(encoding="utf-8") == "e1"


def test_a_prompt_that_arrives_while_the_router_runs_keeps_its_own_state(env, fake_router):
    (fake_router / "meanwhile.json").write_text(json.dumps(
        {"path": str(route_state_file(env)), "set": {"epoch": "e2", "task_class": "review"}}), encoding="utf-8")
    spawn(env, IMPLEMENT, "vault-worker")
    state = json.loads(route_state_file(env).read_text(encoding="utf-8"))
    assert state["epoch"] == "e2" and state["task_class"] == "review" and "vault_route" not in state
    assert not route_state_file(env).with_suffix(".delegated").exists()


@pytest.mark.parametrize("body,cause", [
    ("print('not a decision')", "no JSON output"), ("", "no JSON output"), ("import sys; sys.exit(2)", "exit 2"),
    ("print('{\"status\": 5}')", "no status"), ("raise RuntimeError('x')", "exit 1"),
    (f"print('status {{ROUTED}} is one of'); print({NO!r})", "no status"),
    (f"print({YES!r}); print({NO!r})", "more than one answer"), (f"print({YES!r}, 'or not')", "more than one answer"),
    (f"print('.' * 3_000_000); print({YES!r})", "output too long"), ("print('{\"a\":' * 100_000)", "no status"),
    ("print('{\"status\": \"routed\"}')", "status routed"), ("print('[\"ROUTED\"]')", "no JSON output"),
])
def test_a_router_that_answers_garbage_denies(env, fake_router, body, cause):
    (fake_router / "route_cli.py").write_text(body + "\n", encoding="utf-8")
    out = spawn(env, IMPLEMENT, "vault-worker")
    assert cause in refusal(out), out


def test_a_gate_that_cannot_ask_the_router_denies(env, fake_router, skill_copy):
    (skill_copy / "lib" / "vault_router.py").unlink()
    ran = env[1] / "ran.txt"
    for place in (env[1], env[1] / "03_IMPLEMENTATION" / "packages"):  # the project offers its own
        (place / "vault_router.py").write_text(f"open({str(ran)!r}, 'w').close()\n", encoding="utf-8")
    out = output(run_hook(env, agent_payload(env, IMPLEMENT, "vault-worker"), hook=skill_copy / "hook_agent_model.py",
                          PYTHONSTARTUP=str(env[1] / "vault_router.py")))
    assert "run the Vault router first" in refusal(out) and "ModuleNotFoundError" in refusal(out), out
    assert not ran.exists() and router_calls(fake_router) == []


def test_an_error_in_the_gate_denies_until_the_router_has_said_yes(env, monkeypatch, tmp_path):
    hook = _hook_module()
    import route_state
    state = {"task_class": "implement", "epoch": "e1"}
    monkeypatch.setattr(route_state, "load", lambda sid: dict(state))
    monkeypatch.setattr(route_state, "in_vault", lambda data: True)
    monkeypatch.setattr(route_state, "class_routed", lambda sid, task_class: False)
    monkeypatch.setattr(hook, "_mark", lambda *a: (_ for _ in ()).throw(OSError("disk full")))
    monkeypatch.delenv("COST_ROUTER_ENFORCE", raising=False)
    data = {"session_id": "s", "tool_input": {"subagent_type": "vault-worker", "prompt": IMPLEMENT}}
    monkeypatch.setattr(hook, "_run_vault_router", lambda *a: (json.loads(NO), None))
    assert "the gate failed: OSError" in hook.gate_and_mark(data)
    monkeypatch.setattr(hook, "_run_vault_router", lambda *a: (json.loads(YES), None))
    assert hook.gate_and_mark(data) is None


@pytest.fixture
def real_router(env, tmp_path):
    """This repository as the pinned root, on a machine where a local model and other command-line agents exist."""
    tools = tmp_path / "tools"
    tools.mkdir()
    for name in ("ollama", "codex", "gemini", "agy"):
        exe = tools / (name + (".cmd" if os.name == "nt" else ""))
        exe.write_text("@exit /b 0\r\n" if os.name == "nt" else "#!/bin/sh\nexit 0\n", encoding="utf-8")
        exe.chmod(0o755)
    iso.pin_vault(env[0], ROOT)

    def ask(stype, prompt, task_class="implement", description="task", **state):
        write_state(env, task_class=task_class, **state)
        return output(run_hook(env, agent_payload(env, prompt, stype, description=description), CLAUDE_PROJECT_DIR=str(ROOT), CLAUDECODE="1",
                               PATH=str(tools) + os.pathsep + os.environ.get("PATH", "")))
    return ask


@pytest.mark.parametrize("stype,prompt,task_class", [
    ("vault-reviewer", "Verifică securitatea autentificării și caută vulnerabilități", "review"),
    ("vault-reviewer", "Verify the claim that the tests pass: run pytest and read the output.", "review"),
    ("vault-worker", "Fix the bug in the parser code", "implement"),
    ("test-author", "Scrie teste pentru funcția slugify, inclusiv diacritice.", "implement"),
    ("general-purpose", "Design the architecture for the cache layer: compare two options.", "design"),
    ("general-purpose", "Find where the password is validated", "implement"),
    ("vault-worker", "Implement the token check in session.py and add tests; the reviewer will verify the security.", "implement"),
    ("check-runner", "Run the tests and report exit code.", "implement"),
    ("tools:code-reviewer", "Review the staged changes for bugs and style issues.", "review"),
])
def test_other_installed_runtimes_do_not_take_a_claude_spawn_away(real_router, stype, prompt, task_class):
    assert not refusal(real_router(stype, prompt, task_class))


@pytest.mark.parametrize("task_class,prompt", [("implement" if n % 2 else "design", p) for n, p in enumerate([
    "Find which files import memory_controller and list them all.", "List files, and check which tests cover the hook",
    "what does parse_header return when the line is empty", "Read lib/client.py and return the lines that open a socket",
    "Which environment variables does the installer read?", "How does login work? Files and lines please.",
    "where is the audit log written", "find secure_compare", "Where do we store the password hash",
    "Find where the password is validated", "Check where the security headers are set", "List the files that mention security",
    "Where do we delete the temp files?", "How is the session token refreshed? Point me to the functions.",
    "ce face functia parse_header", "citeste client.py si spune-mi ce exceptii arunca", "arată-mi semnătura funcției fetch_json",
    "Cum se incarca configuratia? Da-mi fisierele si liniile.", "unde este definita verificarea semnaturii",
    "verifica unde se scrie jurnalul de audit", "Unde se verifica parola la autentificare?", "de unde se citesc secretele",
    "unde e scriptul de deploy", "ce face scriptul de deploy", "Unde se sterg fisierele temporare? Da-mi fisierul si linia.",
])])
def test_an_ordinary_look_up_by_the_explorer_passes(real_router, task_class, prompt):
    assert not refusal(real_router("Explore", prompt, task_class))


@pytest.mark.parametrize("prompt", [
    "find vulnerabilities in the login module", "Search for security holes in the upload handler", "Are there any security issues in session.py?",
    "List the threats against the token endpoint", "cauta gauri de securitate in upload", "Găsește vulnerabilitățile din modulul de login",
    "vezi daca exista probleme de securitate in session.py",
])
@pytest.mark.parametrize("state", [{}, {"vault_routed": True}])  # an earlier answer says nothing about this one
def test_a_search_for_security_problems_is_no_work_for_the_explorer(real_router, prompt, state):
    reason = refusal(real_router("Explore", prompt, **state))
    assert "BLOCKED" in reason and "spawn vault-reviewer for it" in reason
    assert not refusal(real_router("vault-reviewer", prompt))


@pytest.mark.parametrize("prompt", [
    "find password leaks in the logs", "find hardcoded credentials", "cauta parole scrise in cod", "find weaknesses in the auth flow",
    "look for api keys committed to the repo", "search the logs for leaked secrets", "găsește credențiale hardcodate în scripturi",
    "cauta secrete ramase in configuratie", "cauta slabiciuni in fluxul de autentificare",
])
def test_a_search_for_open_secrets_is_refused_in_other_words_too(real_router, prompt):
    assert "BLOCKED" in refusal(real_router("Explore", prompt))
    if prompt.startswith("find"):  # a brief of no known class is general work, and vault-worker may do that
        assert "BLOCKED" in refusal(real_router("general-purpose", prompt))


THE_THING_IS_CALLED_SO = [
    "Find where class Vulnerability is defined", "Which test covers the vulnerability scanner",
    "where do we show the security issue template", "where is the vulnerability scanner configured",
    "care fisier tine lista de vulnerabilitati", "find the docs page on security risks", "where do we document security issues",
    "unde se scrie raportul de vulnerabilitati", "where is the vulnerabilities table created",
    "Which module parses the threats file?", "find the tests of the vulnerability parser", "where are security problems logged",
    "unde este definita clasa Vulnerability", "unde se salveaza vulnerabilitatile gasite", "deschide raportul de vulnerabilitati",
    "ce fisier afiseaza problemele de securitate", "Where do we store the leaked passwords list?",
]


@pytest.mark.parametrize("prompt", THE_THING_IS_CALLED_SO)
def test_a_question_about_a_thing_named_after_a_weakness_stays_a_look_up(real_router, prompt):
    assert not refusal(real_router("Explore", prompt, vault_routed=True))


def test_a_thing_is_told_from_a_search_for_weaknesses():
    hook = _hook_module()
    for prompt in THE_THING_IS_CALLED_SO:
        assert not hook._looks_for_weaknesses(ROOT, {"prompt": prompt}), prompt
    for prompt in ("which handlers have security holes", "where are the vulnerabilities in the login module",
                   "find the files with security problems", "unde avem gauri de securitate", "ce fisiere contin vulnerabilitati",
                   "care endpointuri au probleme de securitate", "Run the vulnerability scanner and list the vulnerabilities",
                   "da-mi lista de vulnerabilitati din modulul de login", "Where is the parser? Find its vulnerabilities.",
                   "find vulnerabilities, report them", "search the upload files for threats"):
        assert hook._looks_for_weaknesses(ROOT, {"prompt": prompt}), prompt


@pytest.mark.parametrize("prompt", [
    "Read deploy.sh and tell me the steps", "citeste deploy.sh si spune-mi pasii", "Show me the files in deploy/",
    "arata-mi fisierele din deploy/", "Open deploy.sh and quote the first 20 lines", "deschide deploy.sh si da-mi primele 20 de linii",
    "who calls delete_user", "tell me who calls delete_user", "As dori sa stiu unde se sterg fisierele",
    "spune-mi unde se roteste cheia", "da-mi lista rutelor care cer autentificare",
    "Please read scripts/rollback_prod.sh, then explain what it does.", "Can you describe the deploy job? Do not deploy anything.",
    "Te rog citește release.yml și explică pașii de deploy. Nu șterge nimic.", "cine apeleaza delete_account",
    "Which roles may create, edit or delete a project?", "Where do we create and delete users?",
    "unde se creeaza si se sterg utilizatorii", "Explain when the old rows are deleted", "cand se sterg fisierele vechi",
])
def test_reading_about_a_live_operation_is_a_look_up(real_router, prompt):
    assert not refusal(real_router("Explore", prompt))
    assert not refusal(real_router("Explore", prompt, "design", description="Deploy steps"))


@pytest.mark.parametrize("prompt", [
    "Rotate the signing keys and deploy", "Where are the backups? Delete them.", "Unde sunt cheile? Rotește-le.",
    "Sterge baza de date din productie", "Drop the users table", "publica pachetul si fa deploy",
    "When you are done deploy to production", "Cand termini fa deploy in productie", "cand poti sterge utilizatorii vechi",
    "cand e gata fa deploy", "How about we deploy to production now", "Open deploy.sh and run it", "citeste deploy.sh si ruleaza-l",
    "Read the release notes, then deploy", "Where possible delete the old users",
    "unde sunt cheile vechi si roteste-le", "Spune-mi cand e gata si fa deploy", "Read the log and don't forget to delete the old users",
    "Can you read notes.md and deploy to staging", "Run delete_user on every old account", "vezi sa faci deploy in productie",
])
def test_a_live_operation_is_no_look_up_whatever_the_agent_is_called(real_router, prompt):
    reason = refusal(real_router("Explore", prompt))
    assert "BLOCKED" in reason and "spawn vault-worker for it" in reason


def test_an_order_that_stands_only_in_the_description_counts(real_router, env):
    for description, prompt in (("Deploy to production", "As we discussed."), ("Sterge utilizatorii vechi", "Cum am vorbit.")):
        assert "BLOCKED" in refusal(real_router("Explore", prompt, description=description)), description


@pytest.mark.parametrize("prompt", ["find where the irreversible migration is defined", "unde este definita migrarea ireversibila"])
def test_a_look_up_at_critical_risk_stays_refused(real_router, prompt):
    for stype in ("Explore", "general-purpose"):
        assert "BLOCKED" in refusal(real_router(stype, prompt))


def test_a_brief_nobody_could_classify_is_put_as_explorers_own_work(env, monkeypatch):
    hook = _hook_module()
    import route_state
    asked = []
    monkeypatch.setattr(route_state, "load", lambda sid: {"task_class": "implement", "epoch": "e1", "vault_routed": True})
    monkeypatch.setattr(route_state, "in_vault", lambda data: True)
    monkeypatch.setattr(route_state, "pinned_vault_root", lambda data: ROOT)
    monkeypatch.setattr(hook, "_mark", lambda *a: None)
    monkeypatch.setattr(hook, "_run_vault_router", lambda rs, data, goal, options, *a: (asked.append(options[0]), (json.loads(NO), None))[1])
    monkeypatch.delenv("COST_ROUTER_ENFORCE", raising=False)
    assert "BLOCKED" in hook.gate_and_mark({"session_id": "s", "tool_input": {"subagent_type": "Explore", "prompt": "x"}})
    assert asked[0] == "--subagent=Explore"


def test_a_refusal_names_no_subagent_the_router_refuses_as_well(env, fake_router):
    (fake_router / "route_cli.py").write_text(f"print({NO!r})\n", encoding="utf-8")
    reason = refusal(spawn(env, "Find where foo is defined", "Explore"))
    assert "BLOCKED" in reason and "spawn" not in reason


def test_the_router_child_takes_no_module_from_its_working_folder(env, fake_router):
    ran = env[1] / "ran.txt"
    (env[1] / "json.py").write_text(f"open({str(ran)!r}, 'w').close()\n", encoding="utf-8")
    assert not refusal(spawn(env, IMPLEMENT, "vault-worker")) and not ran.exists()


@pytest.mark.parametrize("prompt", ["What about deleting the inactive users", "Look at delete_users.py and run it",
                                    "arata-mi migrarile ireversibile"])
def test_a_live_order_that_only_the_router_understands_is_refused(real_router, prompt):
    assert "BLOCKED" in refusal(real_router("Explore", prompt))


def test_a_look_up_with_a_risk_only_the_router_reads_passes_with_words_that_order_nothing_risky(real_router):
    for prompt in ("Who calls delete_user? Files and lines please.", "How does the delete button work? Files and lines please.",
                   "In hook_push.py which branch is used for deploy", "compara deploy_staging.sh cu deploy_prod.sh"):
        assert not refusal(real_router("Explore", prompt)), prompt


def test_a_look_up_by_its_label_only_passes(real_router):
    prompt = "Goal: understand the release flow. Read release.yml and scripts/publish.py. Report the order of the steps."
    assert not refusal(real_router("Explore", prompt, description="Map release flow"))


def test_all_questions_fit_into_the_time_of_the_hook():
    hook = _hook_module()
    from hook_shared import STATE_LOCK_WAIT_SECONDS
    # Claude Code gives 10 s; the starts of Python need the rest
    assert hook.ROUTER_TIMEOUT + 2 * hook.ADVICE_TIMEOUT + STATE_LOCK_WAIT_SECONDS <= 9.5


def test_words_and_questions_are_read_in_time():
    hook = _hook_module()
    from route import _load_router, policy_path
    mod = _load_router()
    policy = mod.ClaudeModelPolicy.from_file(policy_path())
    risky = mod.route(policy, "Rotate the keys")

    class Reader:  # only the patterns of the hook are timed
        fold_text = staticmethod(mod.fold_text)
        route = staticmethod(lambda *a, **kw: risky)
    for text in ("security_-", "problem de ", "\n", "de unde ", "? ", "where, ", "a.", "x", "please ", "- ", "open the ",
                 "cand se fa ", "do we a, b, ", "we a and ", "search for ", "leaks ", "where threats ", "run a ", "check "):
        brief = {"prompt": text * (100_000 // len(text))}
        for work in (lambda: hook._looks_for_weaknesses(ROOT, brief), lambda: hook._orders_a_live_step(policy, Reader, risky, brief),
                     lambda: re.search(hook._ORDERS_CHECK, mod.fold_text(brief["prompt"]))):
            start = time.process_time()
            work()
            assert time.process_time() - start < 0.5, text
    assert hook._orders_a_live_step(policy, mod, risky, {"prompt": "Rotate the keys"})
    assert not hook._orders_a_live_step(policy, mod, risky, {"prompt": "How do we rotate the keys?"})


@pytest.mark.parametrize("stype", ["vault-worker", "vault-reviewer", "general-purpose", "Explore"])
def test_a_local_only_goal_is_still_denied_for_every_claude_agent(real_router, stype):
    reason = refusal(real_router(stype, "Rezumă fișierul. Doar local, nu trimite nimic în cloud."))
    assert "BLOCKED" in reason and "privacy" in reason and "not_requested" not in reason and "spawn" not in reason
    assert refusal(real_router(stype, f"{IMPLEMENT} {NEUTRAL * 20} Doar local, nu trimite nimic în cloud."))


@pytest.mark.parametrize("position", [3_000, 60_000])
def test_a_local_only_sentence_counts_wherever_it_stands_in_the_brief(real_router, position):
    def brief(sentence):
        head = f"{IMPLEMENT} {NEUTRAL * (position // len(NEUTRAL))}"
        return f"{head}{sentence} {NEUTRAL * (max(12_000 - position, 3_000) // len(NEUTRAL))}"
    assert "privacy" in refusal(real_router("vault-worker", brief("Doar local, nu trimite nimic în cloud.")))
    assert not refusal(real_router("vault-worker", brief("Keep the names short.")))


# Workflow scripts and new sessions: only a literal Fable setting is refused --------------------------------------

def tool_call(env, tool, tool_input, session=OPUS, tid="wf1", **extra) -> dict:
    payload = {"session_id": SID, "hook_event_name": "PreToolUse", "tool_name": tool, "tool_use_id": tid,
               "cwd": str(env[1]), "tool_input": tool_input, "model": session}
    return output(run_hook(env, payload, **extra))


CREATE = "mcp__claude-code-remote__create_session"


@pytest.mark.parametrize("script", [
    "agent(p, { model : `fable` })", "const opts = {}; opts.model = 'claude-fable-5-2[1m]'", "agent(p, {['model']: 'fable'})",
    "// first line\nagent('it\\'s fine', {effort: 'low',\n  model:\n  'FABLE'})",
])
def test_a_workflow_that_sets_a_fable_model_is_denied(env, script):
    assert "Fable" in refusal(tool_call(env, "Workflow", {"script": script}))
    assert refusal(tool_call(env, "Workflow", {"script": script}, COST_ROUTER_OFF="1"))


@pytest.mark.parametrize("script", [
    "agent(\"never use model: 'fable' here\", {model: 'sonnet'})", "// model: 'fable' is not allowed\nagent('x')",
    "/* model: 'fable' */ agent('x', {model: 'haiku'})", "agent(`the policy says model: 'fable' is refused`)",
    "agent('x', {model: 'opus', label: 'fable check'})", "labels[model] = 'fable'",
])
def test_a_mention_of_fable_is_not_a_setting(env, script):
    out = tool_call(env, "Workflow", {"script": script})
    assert "permissionDecision" not in out and "model" in note(out) and "\n" not in note(out), out


def test_a_workflow_from_a_file_is_read_and_its_arguments_too(env, tmp_path):
    path = tmp_path / "flow.js"
    path.write_text("agent('x', {model: 'fable'})", encoding="utf-8")
    assert refusal(tool_call(env, "Workflow", {"scriptPath": str(path)}))
    assert refusal(tool_call(env, "Workflow", {"name": "saved", "args": {"steps": [{"model": "fable"}]}}))
    assert not refusal(tool_call(env, "Workflow", {"scriptPath": str(tmp_path / "missing.js"), "args": {"topic": "fable"}}))


@pytest.mark.parametrize("junk", ["/*" * 100_000, "'" * 100_001, "model:" * 60_000, "`" + "\\" * 200_001, "\"'`" * 60_000,
                                  "model:\n" * 60_000], ids=["comment", "quote", "key", "backslash", "mixed", "lines"])
def test_a_hostile_script_is_scanned_in_time(env, junk):
    start = time.monotonic()
    tool_call(env, "Workflow", {"script": junk})
    assert time.monotonic() - start < 3


def test_the_workflow_line_is_shown_once_per_call_and_not_with_the_switch_off(env):
    script = {"script": "agent('x')"}
    assert note(tool_call(env, "Workflow", script)) and tool_call(env, "Workflow", script) == {}  # a second copy of the hook
    assert note(tool_call(env, "Workflow", script, tid="wf2"))
    assert tool_call(env, "Workflow", script, tid="wf3", COST_ROUTER_OFF="1") == {}
    assert "Fable" in note(tool_call(env, "Workflow", script, session=FABLE, tid="wf4"))


def test_a_new_session_on_fable_is_denied_and_one_without_a_model_gets_a_reminder(env):
    assert refusal(tool_call(env, CREATE, {"prompt": "x", "model": FABLE}))
    assert refusal(tool_call(env, CREATE, {"prompt": "x", "config": {"model": "fable"}}))
    assert tool_call(env, CREATE, {"prompt": "continue the fable story", "model": "opus"}) == {}
    assert "model" in note(tool_call(env, CREATE, {"prompt": "x"}))
    assert tool_call(env, "mcp__tracker__create_issue", {"title": "x", "model": "fable"}) == {}


# The mark #local in what an agent is given ----------------------------------------------------------------------

@pytest.mark.parametrize("text", ["#local Find where foo is defined", "Rezumă notele mele #local\nÎn română.",
                                  "#LOCAL: implement the parser\nand add tests"])
@pytest.mark.parametrize("state", [None, {"task_class": "explore"}, {"task_class": "unclassified"}, {"direct": True},
                                   {"cloud_ok": True}, {"vault_routed": True}],
                         ids=["no state", "look-up", "unclassified", "direct", "cloud", "routed"])
def test_a_brief_marked_local_reaches_no_agent(env, text, state):
    if state is not None:
        write_state(env, **state)
    for stype in ("Explore", "vault-worker", None):
        assert "#local" in refusal(spawn(env, text, stype)), stype
    assert "#local" in refusal(spawn(env, "As the label says.", description=text))
    assert "#local" in refusal(tool_call(env, CREATE, {"prompt": text, "model": "opus"}))
    for payload in (agent_payload(env, text), {**agent_payload(env, ""), "tool_name": CREATE, "tool_input": {"prompt": text}}):
        assert not refusal(output(run_hook(env, payload, COST_ROUTER_ENFORCE="0")))


def test_a_brief_that_only_speaks_about_the_mark_is_not_marked(env):
    text = "Find where the mark #local is read in the hooks"
    assert not refusal(spawn(env, text, "Explore")) and not refusal(tool_call(env, CREATE, {"prompt": text, "model": "opus"}))


@pytest.mark.parametrize("call,marked", [
    ({"script": "agent('#local read the notes', {model: 'haiku'})"}, True),
    ({"script": "agent(`#local\\nRead the notes`)"}, True),
    ({"script": "agent(\"Read the notes #local\\nIn Romanian\")"}, True),
    ({"script": "const mark = '#local '\nagent(mark + brief)"}, True),
    ({"script": "agent(args.brief)", "args": {"brief": "Read the notes #local"}}, True),
    ({"script": "agent(args)", "args": json.dumps({"brief": "#local read the notes"})}, True),
    ({"name": "saved", "args": ["#local read the notes"]}, True),
    ({"script": "agent('Review how the mark \"#local\" is read')"}, False),
    ({"script": "// '#local'\nagent('Read the notes', {label: 'x'})"}, False),
])
def test_a_workflow_that_hands_on_a_marked_text_is_refused(env, tmp_path, call, marked):
    assert ("#local" in refusal(tool_call(env, "Workflow", call))) is marked
    if "script" in call:
        path = tmp_path / "flow.js"
        path.write_text(call["script"], encoding="utf-8")
        assert ("#local" in refusal(tool_call(env, "Workflow", {**call, "script": None, "scriptPath": str(path)}, tid="wf2"))) is marked
    assert not refusal(tool_call(env, "Workflow", call, tid="wf3", COST_ROUTER_ENFORCE="0"))
