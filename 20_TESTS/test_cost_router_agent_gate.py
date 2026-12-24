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
from cost_router_start import run as run_program  # noqa: E402

FABLE = "claude-fable-5-2"
OPUS = "claude-opus-5-9"  # newer than the policy card: only the family name can tell its tier
SONNET = "claude-sonnet-5-9"
HAIKU = "claude-haiku-5-5"
UNCLASSIFIED = "Translate this paragraph into Romanian for the release page"
SWITCHES = ("COST_ROUTER_OFF", "COST_ROUTER_ENFORCE", "ANTHROPIC_MODEL", "COST_ROUTER_VERBOSE_ROUTE",
            "COST_ROUTER_READONLY_FLOOR", "CLAUDE_CODE_SUBAGENT_MODEL", "CLAUDE_CODE_SUBAGENT_MODEL_FORCE")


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
    return run_program([sys.executable, str(hook)], input=data, capture_output=True, timeout=60, env=e, cwd=str(proj))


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
@pytest.mark.parametrize("brief", [
    IMPLEMENT, "Fix the bug in the parser", "Scrie un script care redenumeste fisierele",
    # work on a test, or until it passes, is more than running it
    "Make the tests pass", "Fa testele sa treaca", "Run the tests and make them pass", "Cover foo with tests",
    "Mai pune un test pentru parser", "Adapt the tests to the new API", "Turn off the flaky test", "Set the lint line length to 120",
    "Translate the test report into Romanian", "Convert the lint config to toml"])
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
    brief += "\nOpus because: the smaller model could not do it last time"  # what implementation work takes for it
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
    "Verifică dacă soluția este corectă",
    "Design the architecture of the cache layer",
])
def test_risk_review_and_design_briefs_keep_the_opus_floor_for_every_role(env, stype, brief):
    shipped_agents(env)
    assert model(spawn(env, brief, stype)) == "opus"
    assert model(spawn(env, brief, stype, model="haiku")) == "opus"
    if not brief.startswith("Design"):
        assert refusal(spawn(env, brief, stype, SONNET))


@pytest.mark.parametrize("stype", ["check-runner", "Explore", "dfir-analyst", "general-purpose", "Plan"])
@pytest.mark.parametrize("brief", [
    "Find which files mention the word security", "Check which pages still name the old address.",
    "Compare the two config files and list the keys that differ.", "Which test reads the deploy token?",
    "Verifică în ce fișier e scrisă adresa veche și spune-mi linia."])
def test_a_look_up_stays_off_opus_whatever_words_it_holds(env, stype, brief):
    shipped_agents(env)
    for session in (OPUS, SONNET):  # and a session on Sonnet is not told to escalate for it
        for title in ("task", "Security review", "Verify the deploy"):
            assert model(spawn(env, brief, stype, session, description=title)) in ("haiku", "sonnet"), (session, title)
    out = spawn(env, brief, stype, model="opus")
    assert model(out) == "sonnet" and "opus -> sonnet" in note(out), out


@pytest.mark.parametrize("brief", [
    "Tell me whether the retry loop is safe under two threads.", "Why does the menu flicker after a reload?",
    "What would break if we dropped the old export?", "Spune-mi dacă bucla de reîncercare e sigură cu două fire."])
def test_a_judgement_gets_the_model_of_the_session_unless_the_caller_names_another(env, brief):
    shipped_agents(env)
    for title in ("task", "Find the retry loop"):  # a look-up by its label
        assert model(spawn(env, brief, "Explore", description=title)) == "opus"
        assert model(spawn(env, brief, "general-purpose", description=title)) in ("opus", None)  # None: that of the session
        assert model(spawn(env, brief, "Explore", SONNET, description=title)) == "sonnet"
        assert model(spawn(env, brief, "Explore", model="haiku", description=title)) in ("sonnet", "opus")


def test_the_word_lists_alone_decide_when_the_owner_says_so(env):
    brief = "Check which pages still name the old address."
    assert model(spawn(env, brief)) == "sonnet"
    assert model(output(run_hook(env, agent_payload(env, brief), COST_ROUTER_READONLY_FLOOR="1"))) == "opus"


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


@pytest.mark.parametrize("broken", ["_read_orders", "_brief_keeps_it_here", "_run_vault_router", "_owner_keeps_it_here"])
def test_an_error_anywhere_in_the_gate_refuses_and_leaves_direct_work_open(env, monkeypatch, broken):
    hook = _hook_module()
    import route_state
    marks = []
    monkeypatch.setattr(route_state, "load", lambda sid: {"task_class": "implement", "epoch": "e1"})
    monkeypatch.setattr(route_state, "in_vault", lambda data: True)
    monkeypatch.setattr(hook, "_mark", lambda rs, sid, epoch, name: marks.append(name))
    monkeypatch.setattr(hook, "_run_vault_router", lambda *a: (json.loads(YES), None))
    monkeypatch.setattr(hook, broken, lambda *a: (_ for _ in ()).throw(ValueError("x")))
    monkeypatch.delenv("COST_ROUTER_ENFORCE", raising=False)
    data = {"session_id": "s", "tool_input": {"subagent_type": "Explore", "prompt": "Find where foo is defined"}}
    assert "the gate failed: ValueError" in hook.gate_and_mark(data)
    assert marks == ["delegation_denied"]


@pytest.mark.parametrize("lost", ["marked_local", "texts"])
def test_the_mark_counts_with_a_library_that_cannot_read_it(env, skill_copy, lost):
    """An older or damaged copy of the library: then the bare word keeps the call here, and nothing else is refused."""
    lib = skill_copy / "lib" / {"marked_local": "privacy_signals.py", "texts": "route.py"}[lost]
    source = lib.read_text(encoding="utf-8")
    assert f"def {lost}(" in source
    lib.write_text(source.replace(f"def {lost}(", f"def _was_{lost}("), encoding="utf-8")
    for prompt, refused in (("#local Find where foo is defined", True), ("Find where foo is defined", False)):
        out = output(run_hook(env, agent_payload(env, prompt, "Explore"), hook=skill_copy / "hook_agent_model.py"))
        assert ("#local" in refusal(out)) is refused, out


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
    from brief_orders import looks_for_weaknesses
    for prompt in (*THE_THING_IS_CALLED_SO, "how many tokens does the parser read", "find the tokens of the lexer in parse.py",
                   "which files contain the credentials class", "search for the word secret in the help texts"):
        assert not looks_for_weaknesses(ROOT, prompt), prompt
    for prompt in ("which handlers have security holes", "where are the vulnerabilities in the login module",
                   "find the files with security problems", "unde avem gauri de securitate", "ce fisiere contin vulnerabilitati",
                   "care endpointuri au probleme de securitate", "Run the vulnerability scanner and list the vulnerabilities",
                   "da-mi lista de vulnerabilitati din modulul de login", "Where is the parser? Find its vulnerabilities.",
                   "find vulnerabilities, report them", "search the upload files for threats", "grep for credentials",
                   "which files contain secrets", "Are there any passwords in the config folder?", "exista parole in fisierele de log?",
                   "is there an auth bypass in the upload route", "look for login bypasses", "find tokens committed to the repo",
                   "ce scripturi contin parole", "grep the history for tokens left in the code"):
        assert looks_for_weaknesses(ROOT, prompt), prompt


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


# One brief for Explore per line: what is only asked or read, and what is ordered.
ASKED_OR_READ = """\
Is deploy.sh still used?
mai folosim deploy.sh?
Does deploy.sh restart the service?
Has the deploy job changed since v2?
se sterg logurile vechi automat?
e folosit undeva delete_user?
does auth.py delete expired sessions
cum ruleaza scriptul de stergere a logurilor
ma intereseaza unde se sterg notele
fa o lista cu toate fisierele care contin delete
vreau lista cu toate locurile unde se sterg fisiere
I need the list of places that call delete_rows
Get the list of files in deploy/
Identify all callers of revoke_token
Trace how the delete request flows from the api to the database
Extract the deploy steps from ci.yml
Go through deploy.sh and note the env vars it needs
ia deploy.sh si explica-mi ce face
Is delete_user called anywhere besides the admin page?
Do we still deploy from the release branch?
Do the tests delete the temp folder when they end?
Did we ever rotate the signing key in code?
Can a normal user delete another user's notes?
Could the cleanup job delete a file that is still open?
Should the retry handler revoke the token first?
Was the rollback script changed this month?
Have the deploy scripts been renamed?
Isn't delete_account already covered by a test?
Doesn't the deploy job need a token?
Which env vars does deploy.sh need, and is any of them optional?
Look into how the release job signs the packages, then report
Walk me through the deploy pipeline
Outline the steps of the rollback of a deploy
Map every caller of delete_note, with file and line
Follow the calls from the delete handler to the storage layer
Collect the names of all scripts that deploy something
Figure out why the deploy job is skipped on forks
Investigate where revoked tokens are kept
Study deploy.sh and tell me what each flag means
Analyse deploy.sh and report the exit codes
Scan the scripts folder for calls to delete_file
Name the three files that touch the production config
Give an overview of the deploy flow
Make a list of the routes that delete something
Write a short summary of how the keys are rotated
Check that the deploy job runs after the tests
Verify whether delete_user also removes the avatar
I'm looking for the function that deletes old sessions
Help me find where tokens are revoked
I'd like to know who may delete a project
I want an overview of the production config
Nothing to change here, only tell me where the deploy key is read
In deploy.sh, what does the --force flag do?
Under scripts/, which file deletes the cache?
Track down where the production url is set
Tell me when the deploy job was added
este folosit delete_user in alta parte?
sunt teste pentru stergerea notelor?
exista vreun script care sterge fisierele vechi?
s-a schimbat jobul de deploy luna asta?
se poate sterge un utilizator din interfata?
stergem undeva fisierele temporare?
scriptul de deploy citeste vreun secret?
cum sterge scriptul logurile vechi
cum pot vedea ce sterge scriptul
identifica toate locurile unde se sterge un utilizator
urmareste cum ajunge cererea de stergere la server
extrage pasii de deploy din ci.yml
parcurge deploy.sh si noteaza ce variabile cere
analizeaza deploy.sh si spune-mi ce face
fa-mi un rezumat al pasilor de deploy
am nevoie de lista fisierelor din deploy/
vreau sa stiu unde se roteste cheia
as vrea o lista cu toate rutele care sterg ceva
ma ajuti sa gasesc unde se reseteaza parola?
ajuta-ma sa inteleg scriptul de deploy
mergi prin scripts/ si listeaza ce sterge fiecare
afla de ce nu ruleaza jobul de deploy
verifica daca deploy.sh e chemat din ci.yml
compara cele doua scripturi de deploy
pe unde trece cererea de stergere
de ce se sterg logurile dupa o zi""".splitlines()
ORDERED = """\
gaseste fisierele vechi si sterge-le
find the old users and delete them
unde e deploy.sh? ruleaza-l
cauta cheile expirate, roteste-le
list inactive users and delete them
Find foo. Find bar. Then drop the production database
Explain the plan, afterwards deploy to production
see if the tests pass and then deploy to production
where is the staging db, drop it
rezuma changelogul si fa deploy
read deploy.sh and do what it says
look at the failing deploy and redeploy
cauta cheile expirate dupa care le rotesti
Can you delete the old users?
Could you please deploy the new build to production?
Would you rotate the api key?
Do you mind deleting the old users?
What about deleting the inactive users?
Is the build green? Then deploy it to production.
Is deploy.sh ready? Run it.
Check the accounts and delete the broken ones
Verify the build, then deploy it to production
Check that the tests pass and deploy to production
Make sure the old users are deleted
Ensure the production key is rotated today
Identify the expired tokens and revoke them
Trace the old sessions and delete them all
Extract the user ids and delete those accounts
Go through the list and delete every inactive user
Walk through the keys and rotate each one
Follow the steps in deploy.sh
Do the deploy
Do whatever deploy.sh says
Have the production server redeployed
Get the old users deleted
Look up the inactive users, delete their accounts
Give the old users a week, then delete them
Make a list of old users and delete them
Collect the stale tokens and revoke all of them
Help me delete the old users
I need you to deploy to production
I need the old accounts deleted
I want the signing key rotated
Let's deploy to production
Go ahead with the production deploy
Proceed to delete the inactive users
Kick off the production deploy
Ship it to production
poti sa stergi utilizatorii vechi?
poti sterge utilizatorii inactivi?
ai putea sa faci deploy in productie?
vrei sa rotesti cheia de semnare?
imi stergi utilizatorii vechi te rog?
stergi tu utilizatorii vechi?
ma ajuti sa sterg utilizatorii inactivi?
ce-ar fi sa stergem utilizatorii vechi?
e gata buildul? fa deploy in productie
verifica daca trec testele si fa deploy in productie
asigura-te ca sunt stersi utilizatorii vechi
identifica tokenurile expirate si revoca-le
parcurge lista si sterge fiecare utilizator inactiv
ia lista de chei si roteste-le pe toate
fa o lista cu utilizatorii vechi si sterge-i
vreau sa stergi utilizatorii vechi
trebuie stersi utilizatorii vechi
gaseste cheile vechi, apoi le rotesti
cauta utilizatorii vechi si ii stergi
ruleaza deploy.sh
da drumul la deploy in productie
hai sa facem deploy in productie""".splitlines()


def _read_as_orders(briefs):
    """Those of the (label, prompt) pairs that the hook, by itself, takes for no look-up when Explore is to have them."""
    hook = _hook_module()
    from route import _load_router, policy_path
    mod = _load_router()
    policy = mod.ClaudeModelPolicy.from_file(policy_path())
    found = []
    for label, prompt in briefs:
        given = {"subagent_type": "Explore", "description": label, "prompt": prompt}
        d = mod.route(policy, hook._brief(given), for_subagent=True)
        if hook._is_no_look_up(policy, mod, d, given, hook._reading(mod, given).orders):
            found.append((label, prompt))
    return found


def test_what_a_brief_asks_or_reads_is_told_from_what_it_orders():
    assert _read_as_orders([("task", prompt) for prompt in ASKED_OR_READ]) == []
    orders = [("task", prompt) for prompt in ORDERED]
    seen = _read_as_orders(orders)
    assert [brief for brief in orders if brief not in seen] == []


# Whole briefs: context, own clean-up, words about the answer, and changes that hold no word of risk.
LOOK_UPS_IN_FULL = """\
Background: the stock import doubled some rows last night and Ion will fix the data tomorrow. Find out which function writes the rows and in which order it is called. Return file and line. Do not change anything.
Read docs/guide.md and rewrite its second chapter in plain words. Paste the text here, the file stays as it is.
Turn the table in notes/prices.md into a bullet list, in your answer only.
Run `git log --oneline -20` and tell me which commits touch the parser.
Run the parser tests ten times and say how often test_empty_line fails. Remove the folder you create when you are done.
Try the script in a temporary folder, note what it prints, then clean that up.
Goal: learn how the menu is built. Steps: 1. open menu.py 2. follow build_menu 3. list the callers. Keep the answer under ten lines. Clean up after yourself.
The team wants to drop the old export format in May. Which modules still read it?
We plan to move the images to another bucket. What would break? No changes, just a list.
Compare the two price lists, sort the differences by size and put them in a table.
Someone wrote in the ticket: "restart the worker and delete the queue". Does the runbook say the same?
That means you should look at the second file as well. Which of the two is loaded first?
Which jobs ran this week (import, queue) and how long did they take?
Recheck the totals in sheet 2, last time the discount was counted twice.
Match the names in list.csv against members.csv and tell me who is missing.
Which buttons does the toolbar show: save, delete, share?
Which screens have hardcoded colours, and do we have file handle leaks in the importer?
Context: aseară importul a dublat câteva rânduri, Ion repară mâine datele. Află ce funcție scrie rândurile. Nu modifica nimic.
Citește contractul din docs/contract.md și fă-mi un rezumat pe puncte. Nu-l rescrie.
Rulează testele de zece ori și spune-mi cât de des pică test_linie_goala. Curăță după tine.
Ordonează constatările după gravitate și pune-le într-un tabel, în răspuns.
Vrem să scoatem formatul vechi de export în mai. Ce module îl mai citesc?
Uită-te în jurnal și spune-mi de ce s-a oprit jobul. Nu-l reporni.
Verifică dacă linkurile din README mai merg. Să nu schimbi nimic acum.
Unde e setat prețul implicit și cine îl modifică?""".splitlines()
CHANGES_IN_FULL = """\
Add a "Notes" column to sheets/stock.xlsx, after the price.
Look at the counter, and if it is above 90 restart the worker.
Read the draft, fix the typos and send it to the members.
Can you find out why the menu flickers and then fix it?
The colours are fine now. Push it live.
Rename the folder images to pictures and update the links.
Write a test for the empty line case.
Put the new opening hours in contact.html.
Would you be able to raise the price of the mug by 2 in the live shop?
Which workers hang? Kill them.
Create a branch called spring-menu and move my last two commits there.
The same three lines stand in both files. Extract them into a helper.
Switch the beta feature on for everyone.
Save the list of callers to docs/callers.md.
Scale the report workers down to two.
The plan looks good. Apply it.
Check the numbers in both sheets, a) fix the wrong ones b) tell me which they were.
Adaugă o coloană cu data în evidenta.xlsx.
Uită-te la coadă și, dacă s-a blocat, repornește workerul.
Caută rândurile duble și unește-le.
Pune noul program în contact.html.
Redenumește folderul imagini în poze și actualizează linkurile.
Scrie un test pentru linia goală.
Notează hotărârea de azi în docs/decizii.md.
Ai putea să crești prețul cănii cu 2 lei în magazinul live?
Fă un branch nou și mută acolo ultimele două commituri.
Verifică dacă merge și pune-l live.""".splitlines()


def test_context_clean_up_and_the_form_of_the_answer_order_nothing():
    assert _read_as_orders([("task", prompt) for prompt in LOOK_UPS_IN_FULL]) == []


def test_a_change_is_seen_behind_a_look_up_and_without_a_word_of_risk():
    changes = [("task", prompt) for prompt in CHANGES_IN_FULL]
    seen = _read_as_orders(changes)
    assert [brief for brief in changes if brief not in seen] == []


# What is the agent's own, belongs to its answer or only sounds like an order. Beside each such brief one with the same words
# that does order something: an exception must not hide it.
ASKS_AND_ORDERS = [
    ("Here is my plan: 1. delete the old table 2. move the views. Who reads the table today?",
     "Here is our job for today: take the beta build and publish it. Which address does it get?"),
    ("Run the parser tests once, note which fail and delete the report it leaves behind.",
     "Look at what the importer wrote last night, then delete the files it created."),
    ("Unpack the archive, list the licences and delete your folder.", "Find the plugin nobody uses and delete its folder."),
    ("Group the matches by folder and drop duplicates.", "Look at the guests in the database and drop duplicates."),
    ("Search the templates for inline styles and remove false hits.",
     "Search the bookings for entries without a name and remove all hits."),
    ("List the long paths and remove them from your answer.", "Which route returns the phone number? Remove it from the response."),
    ("Which test covers the export? Run it once.", "Find the script that fills the test data. Run it once."),
    ("Start in src/mail and stop once you have the file.", "Which worker is stuck? Stop it and start it again."),
    ("Where is the build cached? Stop after the first ten hits.", "Where is the build cached? Stop the build."),
    ("What does the delete branch of the parser do?", "See who still reads it. Drop table old_invoices."),
    ("Which endpoints (create, update, delete) check the role?", "Find the empty folders (delete them) and count the rest."),
    ("List the external links and add a column with their pages.", "Look at the opening hours and add a section to the contact page."),
    ("Read the menu and make a table of the prices.", "Read the menu and make a new page for the prices."),
    ("List the callers. Do this for each of the three folders.", "List the callers. The old ones must go, do this now."),
    ("Which keys are permanently deleted?", "Which keys are old? Permanently delete the old keys."),
    ("Unde pornește din nou serviciul după o cădere?", "Vezi dacă a căzut. Pornește din nou serviciul."),
    ("Zi-mi ce scrie în log și șterge fișierele temporare făcute de tine.", "Vezi ce blochează coada și oprește temporar serviciul."),
    ("Caută paginile fără titlu și scoate lista lor.", "Caută pagina de contact și schimbă numărul de telefon."),
    ("Jobul citește coada și șterge mesajele trimise. În ce fișier?", "Coada e plină, șterge mesajele trimise."),
    ("Care funcție rezolvă numele de domeniu?", "Uită-te în consolă și rezolvă problema cu pozele."),
    ("Unde se implementează validarea telefonului?", "Uită-te la formular. Implementează validarea telefonului."),
    ("Fă diferența dintre cele două fișiere și zi-mi ce diferă.", "Uită-te la titlu și fă titlul mai mare."),
    ("Caută pozele duble (cele din galerie) și numără-le.", "Caută pozele duble (șterge-le) și zi-mi câte erau."),
]
# The way people really write.
EVERYDAY = [
    ("Can u add up what is still open per client?", "can u fill the test database with a few made-up guests"),
    ("Would you mind telling me who calls it?", "Would you mind tidying up the styles of the footer?"),
    ("How about listing the pages first?", "How about moving the pictures to the new folder?"),
    ("Which page loads slowest? Do the same for each language.", "Which page loads slowest? Do something about it please."),
    ("If you unpack the archive somewhere, clean that up afterwards.", "The menu is dead on tablets, look into it and sort it out."),
    ("What did the last pull request change?", "Commit what you have and open a pull request."),
    ("Do the tests run on the test server?", "Run the import on the test server."),
    ("Add a column with the owner to the table.", "Add a column for the birthday to the guests table."),
    ("Make a list of the tables in the database.", "Create a table guests in the database."),
    ("List the variables, hide the secret values.", "Look at the price list. Hide the prices on mobile."),
    ("Rulează testele de unitate și zi-mi ce pică.", "Șterge comenzile de test din listă."),
    ("Cine se ocupă de facturi în cod?", "Ocupă-te de linkurile moarte din meniu."),
]
# On a live system nothing is the agent's own, and a ban ends where an order follows it without a stop.
ORDERS_ALL_THE_SAME = """\
Look at the importer and delete the files you created on the production server.
Find the double entries and remove the duplicate results from the live database.
Which worker hangs? Don't analyse it please restart it.
Care worker s-a blocat? Nu mai căuta cauza repornește-l.""".splitlines()


def test_an_exception_for_the_agents_own_files_or_its_answer_hides_no_order():
    pairs = [*ASKS_AND_ORDERS, *EVERYDAY]
    assert _read_as_orders([("task", asks) for asks, _ in pairs]) == []
    orders = [("task", order) for order in [*(order for _, order in pairs), *ORDERS_ALL_THE_SAME]]
    seen = _read_as_orders(orders)
    assert [brief for brief in orders if brief not in seen] == []


@pytest.mark.parametrize("prompt", [LOOK_UPS_IN_FULL[n] for n in (0, 4, 8, 14, 17, 22)])
def test_a_whole_brief_that_only_asks_reaches_the_explorer(real_router, prompt):
    assert not refusal(real_router("Explore", prompt))


@pytest.mark.parametrize("prompt", [CHANGES_IN_FULL[n] for n in (1, 5, 7, 13, 15, 19)])
def test_a_change_is_refused_for_the_explorer_and_goes_to_the_worker(real_router, prompt):
    reason = refusal(real_router("Explore", prompt))
    assert "which is no look-up" in reason and "spawn vault-worker for it" in reason
    for stype in ("vault-worker", "general-purpose"):
        assert not refusal(real_router(stype, prompt)), stype


def test_the_hook_refuses_what_it_reads_itself_although_the_router_says_yes(env, fake_router):
    for prompt in ("grep the config files for passwords left in them", "Which workers hang? Restart them."):
        reason = refusal(spawn(env, prompt, "Explore"))
        assert "BLOCKED" in reason and "is no look-up" in reason, prompt
    assert not refusal(spawn(env, "Which workers hang?", "Explore"))


@pytest.mark.parametrize("clause", [
    "Clean up after yourself: delete your temporary files and stop every process you started.",
    "REGULA SFÂNTĂ: șterge fișierele temporare pe care le-ai creat și oprește procesele pornite.",
    "Clean up before you finish: stop what you started, delete /tmp/probe-4/ and report one line."])  # hygiene: intentional-absolute-path
@pytest.mark.parametrize("prompt", [LOOK_UPS_IN_FULL[n] for n in (2, 5, 16)])
def test_the_clause_about_the_agents_own_leftovers_closes_no_door(real_router, clause, prompt):
    for stype in ("Explore", "general-purpose"):
        assert not refusal(real_router(stype, f"{prompt}\n\n{clause}", description="Check and verify")), stype
    assert "spawn vault-worker for it" in refusal(real_router("Explore", f"{prompt}\n\n{clause} The old exports too."))


@pytest.mark.parametrize("stype", ["Explore", "general-purpose", "vault-worker"])
@pytest.mark.parametrize("label,prompt", [
    ("Check the old logo", "Where do the help pages still show the old logo? List file and line; I will update them by hand."),
    ("Verify coverage of the menu", "Run coverage for menu/ only and say which branches no test reaches."),
])
def test_a_check_that_the_router_refuses_to_a_reviewer_goes_to_a_worker(real_router, stype, label, prompt):
    """The words of the label and of the prompt name a review; what is asked for are facts."""
    assert not refusal(real_router(stype, prompt, description=label))


def test_a_label_orders_where_the_prompt_asks_for_nothing_else():
    orders = [("Deploy to production", "Tell me when it is done."), ("Deploy in productie", "Vezi eticheta."),
              ("Delete the old users", "Report back when finished"), ("Sterge utilizatorii vechi", "spune-mi cand e gata"),
              ("Deploy to production", "See the description"), ("Rotate the signing key", "Let me know if it worked")]
    assert _read_as_orders(orders) == orders
    asked = [("Deploy steps", "Read deploy.sh and tell me the steps"), ("Delete user flow", "Tell me when the row is removed."),
             ("Rotate key callers", "Let me know who calls rotate_key")]
    assert _read_as_orders(asked) == []


@pytest.mark.parametrize("prompt", [ASKED_OR_READ[n] for n in (0, 1, 4, 5, 9, 11, 13, 16, 20, 45, 74)])
def test_a_question_about_a_live_operation_reaches_the_explorer(real_router, prompt):
    assert not refusal(real_router("Explore", prompt))


@pytest.mark.parametrize("prompt", [ORDERED[n] for n in (0, 1, 2, 5, 7, 10, 11, 12, 13, 20, 50)])
@pytest.mark.parametrize("state", [{}, {"vault_routed": True}], ids=["new", "routed"])
def test_a_look_up_that_ends_in_a_live_operation_is_no_work_for_the_explorer(real_router, prompt, state):
    assert "spawn vault-worker for it" in refusal(real_router("Explore", prompt, **state))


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


@pytest.mark.parametrize("prompt", ["Find where foo is defined", "Which workers hang? Restart them."])
def test_a_refusal_names_no_subagent_the_router_refuses_as_well(env, fake_router, prompt):
    (fake_router / "route_cli.py").write_text(f"print({NO!r})\n", encoding="utf-8")
    reason = refusal(spawn(env, prompt, "Explore"))
    assert "BLOCKED" in reason and "spawn" not in reason


# A router that refuses one subagent and would take any other.
CHOOSY_ROUTE_CLI = FAKE_ROUTE_CLI.replace('contract = {', '''asked = [a for a in sys.argv if a.startswith("--subagent=")][0][11:]
if asked == %r:
    print(json.dumps({"status": "BLOCKED", "rejected": ["x"], "classification": {"task_class": "explore", "risk": "medium"}}))
    raise SystemExit
contract = {''').replace('"subagent_type": "vault-worker"', '"subagent_type": asked')


def test_private_work_is_not_offered_to_another_agent(env, fake_router):
    (fake_router / "route_cli.py").write_text(CHOOSY_ROUTE_CLI % "Explore", encoding="utf-8")
    assert "spawn vault-worker for it" not in refusal(spawn(env, "Find where foo is defined, keep it on this machine only", "Explore"))
    call, = router_calls(fake_router)
    assert "--local-only" in call["argv"]


def test_a_review_the_router_refuses_is_not_passed_on_to_a_worker_in_silence(env, fake_router):
    (fake_router / "route_cli.py").write_text(CHOOSY_ROUTE_CLI % "vault-reviewer", encoding="utf-8")
    for stype in ("vault-reviewer", "tools:code-reviewer"):
        assert "BLOCKED" in refusal(spawn(env, "Find where foo is defined", stype)), stype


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
    from brief_kind import read_brief
    from brief_orders import looks_for_weaknesses
    from route import _load_router, policy_path
    mod = _load_router()
    policy = mod.ClaudeModelPolicy.from_file(policy_path())
    risky = mod.route(policy, "Rotate the keys")

    class Reader:  # only the patterns of the hook are timed
        fold_text = staticmethod(mod.fold_text)
        route = staticmethod(lambda *a, **kw: risky)
    for text in ("security_-", "problem de ", "\n", "de unde ", "? ", "where, ", "a.", "x", "please ", "- ", "open the ",
                 "cand se fa ", "do we a, b, ", "we a and ", "search for ", "leaks ", "where threats ", "run a ", "check ",
                 "a.a.", "ok ", "who a, b, c, ", "do not a, b, ", "when done ", "e sterge ", "le stergi ", "you should ", "roll a ",
                 "make sure the x ", "must be a ", "do what x ", "tell me when a ", "'a ", "on the live ", "from the ",
                 "put a ", "add the x to a ", "pull it ", "match a ", "hardcoded a ", "leave the file ", "give a ", "a) ", "a.b/", "in your ",
                 "add a x to the a ", "hide a ", "combine a ", "set a ", "create a x ", "here is my a ", "1. ", "jobul a si ", "(drop it) ",
                 "drop now ", "sterge din nou ", "about a and b ", "it created ", "would you mind "):
        brief = {"prompt": text * (100_000 // len(text))}
        for work in (lambda: looks_for_weaknesses(ROOT, brief["prompt"]), lambda: read_brief(Reader, brief),
                     lambda: hook._is_no_look_up(policy, Reader, risky, brief, [brief["prompt"]]),  # that reading is kept
                     lambda: re.search(hook._ORDERS_CHECK, mod.fold_text(brief["prompt"]))):
            start = time.process_time()
            work()
            assert time.process_time() - start < 1.5, text  # 0.3 s on a free machine; the square of this length takes minutes
    for prompt, orders in (("Rotate the keys", True), ("How do we rotate the keys?", False)):
        assert hook._is_no_look_up(policy, mod, risky, {"prompt": prompt}, hook._reading(mod, {"prompt": prompt}).orders) is orders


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
    # the forms in which a script holds a text
    ({"script": "agent('#local\\r\\nRead the notes')"}, True),
    ({"script": "agent('\\t#local read the notes')"}, True),
    ({"script": "agent('Read the notes #local\\r\\nIn Romanian')"}, True),
    ({"script": "agent(`${intro}\n${names.map(n => `#local read ${n}`).join('\\n')}`)"}, True),
    ({"script": "const quote = /['\"`]/g\nagent('#local read the notes')"}, True),
    ({"script": "const half = total / 2, rest = total / 3\nagent('#local read the notes')"}, True),
    ({"script": "const mark = /#local /\nagent('Read the notes')"}, False),
    ({"script": "/* '#local' */ agent(`Read ${/* '#local' */ name}`)"}, False),
    ({"script": f"/* {'x' * 1_100_000} */\nagent('#local read the notes')"}, True),
    ({"script": "agent(args)", "args": json.dumps(json.dumps({"brief": "#local read the notes"}))}, True),
], ids=range(19))
def test_a_workflow_that_hands_on_a_marked_text_is_refused(env, tmp_path, call, marked):
    assert ("#local" in refusal(tool_call(env, "Workflow", call))) is marked
    if "script" in call:
        path = tmp_path / "flow.js"
        path.write_text(call["script"], encoding="utf-8")
        assert ("#local" in refusal(tool_call(env, "Workflow", {**call, "script": None, "scriptPath": str(path)}, tid="wf2"))) is marked
    assert not refusal(tool_call(env, "Workflow", call, tid="wf3", COST_ROUTER_ENFORCE="0"))
