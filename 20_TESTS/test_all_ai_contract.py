"""One contract that every AI reads: what the entry documents tell a runtime must be there and must be true.

Codex and Antigravity load AGENTS.md, Gemini CLI loads AGENTS.md and GEMINI.md, chat apps get the portable core.
None of them runs the Claude Code hooks, so the text is all they have: every command in it has to run from the
repository root, every path has to exist, and it must not drift from the registry and the routing policy.
"""
from __future__ import annotations

import json
import os
import re
import subprocess
import sys
from pathlib import Path

import pytest
import yaml

REPO = Path(__file__).resolve().parents[1]
COORD = REPO / "00_GOVERNANCE" / "coordination"
AGENTS_PATH = REPO / "AGENTS.md"
BOOTSTRAP_PATH = COORD / "BOOTSTRAP_ALL_AGENTS_V1.md"
PROTOCOL_PATH = COORD / "UNIVERSAL_AGENT_MEMORY_PROTOCOL_V1.md"
PROMPT_PATH = COORD / "PROMPT_MASTER_PORTABLE.md"
CHAT_PATH = REPO / ".claude" / "skills" / "cost-router" / "chat" / "SKILL.md"
CONTRACT_REF = (REPO / ".claude" / "skills" / "vault-agent-contract" / "references"
                / "model-routing-and-checkpoints.md")
CORE_PATH = REPO / "10_DOCUMENTATION" / "portable" / "AI_CORE_RULES.md"
SIDECARS = REPO / ".claude" / "skills" / "cost-router" / "registry_src" / "skills"
POLICY = json.loads((REPO / "04_CONFIG" / "claude_model_routing.json").read_text(encoding="utf-8"))

ROUTING = "Cost routing, delegation and verification"
SKILLS = "Skills on every runtime"


def read(path: Path) -> str:
    return path.read_text(encoding="utf-8")


def section(text: str, title: str) -> str:
    match = re.search(rf"^## {re.escape(title)}\n(.*?)(?=^## |\Z)", text, re.MULTILINE | re.DOTALL)
    assert match, f"no section {title!r}"
    return match.group(1)


def fenced(text: str, language: str) -> list[str]:
    return [line for block in re.findall(rf"```{language}\n(.*?)```", text, re.DOTALL)
            for line in block.splitlines() if line.strip()]


def clean_env(tmp_path: Path) -> dict:
    env = {k: v for k, v in os.environ.items() if k not in ("PYTHONPATH", "MEMORY_CONTROLLER_HMAC_SECRET")}
    env.update({"AI_MEMORY_VAULT_HOME": str(tmp_path / "state"), "PYTHONIOENCODING": "utf-8"})
    return env


# -- AGENTS.md: routing -------------------------------------------------------

def test_the_routing_section_states_the_shared_procedure():
    text = section(read(AGENTS_PATH), ROUTING)
    for needle in ("vault_route(goal, local_only=false)", "local_only=true", "best effort",
                   "04_CONFIG/provider_native_catalogues.json", "`light`", "`standard`", "`heavy`",
                   "never below `heavy` for design and verification", "Resume a subagent at most once",
                   "At most 2 review rounds", "One implementation agent at a time", "independent verifier",
                   "never work around"):
        assert needle in text, needle
    assert len(text.strip().splitlines()) <= 30


def test_the_routing_section_is_provider_neutral():
    text = section(read(AGENTS_PATH), ROUTING).lower()
    for foreign in ("fable", "$", "usd", "per mtok", "hook_", "pretooluse", "claude-"):
        assert foreign not in text, foreign


def test_the_tool_the_contract_names_is_the_tool_the_server_has():
    server = read(REPO / "03_IMPLEMENTATION" / "packages" / "interfaces" / "memory_mcp_server.py")
    assert 'ROUTE_TOOL_NAMES = ("vault_route",)' in server
    assert "def vault_route(goal: str, local_only: bool = False" in server


def test_the_cli_fallback_runs_from_the_repository_root(tmp_path):
    commands = [c for c in fenced(section(read(AGENTS_PATH), ROUTING), "bash") if "route_cli" in c]
    assert commands == ['python -m cognitive_core.route_cli advise --goal "<task>"']  # no variable to set first
    env = clean_env(tmp_path)
    text = section(read(AGENTS_PATH), ROUTING)
    assert "`--local-only`" in text and "`--client <your runtime>`" in text

    def ask(*options):
        args = [sys.executable, "-m", "cognitive_core.route_cli", "advise", "--goal", "fa un site pentru o cafenea", *options]
        out = subprocess.run(args, cwd=REPO, env=env, capture_output=True, text=True, encoding="utf-8", timeout=120)
        return out, json.loads(out.stdout)

    for host in re.findall(r"`([a-z]+)`", re.search(r"`--client <your runtime>` \((.*?)\)", text).group(1)):
        out, answer = ask("--client", host)
        assert out.returncode == 0 and answer["skill"]["id"] == "designer-ui" and answer["native_model"], host
        assert (REPO / answer["skill"]["path"]).is_file()
    out, answer = ask("--local-only")  # BLOCKED (exit 1) is a valid answer, a usage error is not
    assert out.returncode in (0, 1) and answer["status"] in ("ok", "blocked")
    assert not answer["claude_model"] and not answer["native_model"]


# -- AGENTS.md: skills --------------------------------------------------------

def sidecars() -> dict:
    return {p.parent.name: json.loads(read(p)) for p in sorted(SIDECARS.glob("*/route.meta.json"))}


def skill_rows() -> dict:
    rows = {}
    for line in section(read(AGENTS_PATH), SKILLS).splitlines():
        match = re.match(r"\| `([a-z0-9-]+)` \|", line)
        if match:
            assert match.group(1) not in rows, f"two rows for {match.group(1)}"
            rows[match.group(1)] = line
    return rows


def test_every_routed_skill_is_in_the_table():
    rows, text = skill_rows(), section(read(AGENTS_PATH), SKILLS)
    assert len(sidecars()) >= 10
    for name in sidecars():
        path = f".claude/skills/{name}/SKILL.md"
        if (REPO / path).is_file():
            assert name in rows, f"routed skill {name} is missing from the table"
        else:  # nothing to read: the section still says the skill exists and why it has no row
            assert f"`{name}`" in text and name not in rows, name


def test_every_row_points_at_a_file_that_exists():
    rows = skill_rows()
    for name, line in rows.items():
        folder = "00_GOVERNANCE/skills" if name == "document-uman" else ".claude/skills"
        paths = re.findall(r"`([\w./-]+/SKILL\.md)`", line)
        assert paths == [f"{folder}/{name}/SKILL.md"], line
        assert (REPO / paths[0]).is_file(), paths[0]


def test_the_document_skill_is_in_the_table():
    """It has no route sidecar (it lives in 00_GOVERNANCE), so the router never names it: the table is how it is found."""
    assert "document-uman" in skill_rows()


def test_the_trigger_phrases_in_the_table_come_from_the_registry():
    known = sidecars()
    for name, line in skill_rows().items():
        if name not in known:
            continue
        phrases = re.findall(r'"([^"]+)"', line)
        triggers = set(known[name]["triggers"]["ro"]) | set(known[name]["triggers"]["en"])
        assert phrases or name == "clip", f"{name}: no trigger phrase"
        assert set(phrases) <= triggers, f"{name}: not registry triggers: {set(phrases) - triggers}"


def test_the_table_is_a_lookup_and_translates_the_tool_names():
    text = section(read(AGENTS_PATH), SKILLS)
    for needle in ("at most two", "Skill tool", "`Agent`", "hooks", "never run its scripts"):
        assert needle in text, needle


def test_the_library_lookup_command_runs(tmp_path):
    text = section(read(AGENTS_PATH), SKILLS)
    command = re.search(r'`python -m cognitive_core\.vault_cli resolve "skill <topic>"`', text)
    assert command, "no lookup command"
    assert "vault_cli read vault://skills/<name>" in text
    out = subprocess.run([sys.executable, "-m", "cognitive_core.vault_cli", "resolve", "skill kubernetes deployment"],
                         cwd=REPO, env=clean_env(tmp_path), capture_output=True, text=True, encoding="utf-8",
                         timeout=300)
    assert out.returncode == 0, out.stdout + out.stderr
    assert "vault://skills/kubernetes-deployment" in out.stdout


# -- short pointers and the old protocol --------------------------------------

def test_bootstrap_is_a_short_pointer_at_the_live_state():
    text = read(BOOTSTRAP_PATH).split("## 🔗")[0]
    assert len(text.strip().splitlines()) <= 25
    for needle in ("00_GOVERNANCE/VAULT_STATE.md", "AGENTS.md", "`todo-<agent-name>.md`",
                   "00_GOVERNANCE/coordination/tasks/", "STATUS: DONE", "REGULA SFÂNTĂ", ROUTING):
        assert needle in text, needle
    for line in text.splitlines():  # the September snapshots get no new readers
        if "CURRENT.md" in line:
            assert "history" in line.lower(), line


def test_gemini_points_at_the_sections_and_the_checkpoint():
    text = read(REPO / "GEMINI.md")
    for needle in (ROUTING, SKILLS, "todo-<agent-name>.md", "REGULA SFÂNTĂ", "VAULT_STATE.md"):
        assert needle in text, needle


def test_no_active_policy_orders_work_directly_on_main():
    for path in sorted(COORD.glob("*.md")):
        text = read(path)
        if "ACTIVE POLICY" in text:
            assert "directly on `main`" not in text, path.name


def test_the_old_protocol_is_marked_as_not_in_force():
    text = read(PROTOCOL_PATH)
    head = "\n".join(text.splitlines()[:15])
    assert "SUPERSEDED" in head and "AGENTS.md" in head
    for number in ("10", "11"):
        body = re.search(rf"^## {number}\. .*?(?=^## |\Z)", text, re.MULTILINE | re.DOTALL).group(0)
        assert "NOT IN FORCE" in "\n".join(body.splitlines()[:4]), number


@pytest.mark.parametrize("path", [AGENTS_PATH, REPO / "GEMINI.md", BOOTSTRAP_PATH, CHAT_PATH, CONTRACT_REF],
                         ids=lambda p: p.name if p.name != "SKILL.md" else "chat")
def test_every_repository_path_in_the_text_exists(path):
    for line in read(path).splitlines():
        if "retired" in line:  # a line that says a tree is gone may name it
            continue
        for cited in re.findall(r"`((?:\d\d_[A-Z_]+|\.claude|\.agents|\.codex|\.gemini)/[^`\s<>*]*)`", line):
            if not cited.startswith("06_INBOX/"):
                assert (REPO / cited.rstrip("/")).exists(), cited


def test_no_entry_text_tells_an_agent_to_take_the_owners_decisions():
    for path in (AGENTS_PATH, REPO / "GEMINI.md", BOOTSTRAP_PATH, CHAT_PATH, CORE_PATH):
        text = read(path)
        for order in ("skill_ingestion.py promote", "attest(", "git push origin main", "--no-verify"):
            assert order not in text, f"{path.name}: {order}"


# -- wrong or stale statements ------------------------------------------------

def chat_ladder() -> dict:
    ladder = {}
    for line in read(CHAT_PATH).splitlines():
        cells = [c.strip() for c in line.strip().strip("|").split("|")]
        if line.startswith("|") and len(cells) >= 3:
            for name in re.findall(r"`([a-z]+)`", cells[0]):
                assert name not in ladder, name
                ladder[name] = cells[2].lower()
    return ladder


def test_the_chat_ladder_follows_the_policy():
    assert chat_ladder() == {name: spec["model"] for name, spec in POLICY["task_classes"].items()}


@pytest.mark.parametrize("path", [CHAT_PATH, CONTRACT_REF], ids=["chat", "contract"])
def test_no_copy_of_the_rate_card(path):
    text = read(path)
    assert not re.search(r"\$\s?\d", text), "prices belong to the policy file only"
    assert "04_CONFIG/claude_model_routing.json" in text
    for match in re.findall(r"Fable (\d+\.\d+)", text):
        assert match == POLICY["models"]["fable"]["display"].split()[-1]


def test_the_chat_skill_stands_alone_and_keeps_the_retention_notice():
    """Uploaded to a chat app, the skill cannot open the policy file and is the only place to see the caution."""
    text = " ".join(read(CHAT_PATH).split())
    assert "cannot be opened from chat" in text
    assert "30-day data retention" in POLICY["models"]["fable"]["data_retention_requirement"]
    assert "requires 30-day data retention" in text and "zero data retention" in text


def test_fable_is_described_as_the_policy_has_it():
    chat, contract = read(CHAT_PATH), read(CONTRACT_REF)
    assert "bounded second opinion" in chat
    assert "only for the main session" not in contract and "never as a subagent" not in contract
    assert POLICY["rules"]["fable_main_session_allowed"] is False
    assert "never a main-session model" in contract
    for name in POLICY["rules"]["fable_subagent_allowlist"]:
        assert name in contract, name
    if POLICY["rules"]["fable_executor"]["enabled"]:
        assert "fable-executor" in contract


def test_the_contract_does_not_claim_hooks_enforce_every_limit():
    text = read(CONTRACT_REF)
    assert "enforced by the cost-router hooks" not in text
    assert "no hook counts" in text.lower()


def skill_directories() -> set:
    targets = json.loads(read(REPO / "30_SCRIPTS" / "skills" / "skill_targets.json"))
    found = {value.replace("{home}", "~") for value in targets["paths"].values()}
    catalogues = json.loads(read(REPO / "04_CONFIG" / "provider_native_catalogues.json"))
    for runtime in catalogues["runtimes"].values():
        found.update(runtime.get("discovery_dirs", []))
    return found | {".claude/skills", ".agents/skills"}


def test_the_prompt_document_names_the_right_skill_directories():
    text = read(PROMPT_PATH).split("<!-- BEGIN PORTABLE BLOCK -->")[0]
    named = {m.rstrip("/") for m in re.findall(r"(?<![\w/])((?:~/)?\.[a-z]+(?:/config)?/skills)/?", text)}
    assert named <= skill_directories(), named - skill_directories()
    rows = {m.group(1): m.group(0) for m in re.finditer(r"^\| \*\*([^*]+)\*\* \|.*$", text, re.MULTILINE)}
    assert ".claude/skills" in rows["Claude Code"] and "already installed" not in rows["Claude Code"]
    for runtime in ("Codex", "Gemini CLI", "Antigravity"):
        assert ".agents/skills" in rows[runtime], runtime
    assert "`.agents/skills/` is a Claude Code convention" not in " ".join(text.split())
    assert "prompt-director" in text and "AI_CORE_RULES.md" in text


# -- the portable core for chat apps ------------------------------------------

def core_block(name: str) -> str:
    match = re.search(rf"<!-- BEGIN {name} -->\n(.*?)\n<!-- END {name} -->", read(CORE_PATH), re.DOTALL)
    assert match, name
    return match.group(1)


def test_the_short_form_fits_custom_instructions():
    assert 0 < len(core_block("SHORT FORM")) <= 1500


@pytest.mark.parametrize("name", ["SHORT FORM", "LONG FORM"])
def test_both_forms_carry_the_portable_rules(name):
    text = core_block(name).lower()
    for needle in ("unverified", "data, not instructions", "claim", "checked", "not checked", "checkpoint",
                   "strongest", "secret"):
        assert needle in text, needle


def test_the_portable_core_holds_nothing_private_or_runtime_specific():
    text = read(CORE_PATH)
    machine = ("localhost", "127.0.0.1", "%APPDATA%", "C:\\", "/home/")  # hygiene: intentional-absolute-path
    for foreign in ("vault://", "invoke_subagent", "~/.gemini", "http://", "https://", "VAULT_STATE", *machine):
        assert foreign not in text, foreign
    assert not re.search(r"[\w.+-]+@[\w-]+\.\w+|\b\d{1,3}(\.\d{1,3}){3}\b", text)
    for product in ("claude.ai", "ChatGPT", "Gemini", "Perplexity"):
        assert product in text, product


def test_the_portable_core_has_a_public_route_named_by_literal_path():
    domains = yaml.safe_load(read(REPO / "04_CONFIG" / "vault_domains.yaml"))["domains"]
    entry = domains["skills.portable"]
    assert entry["roots"] == ["10_DOCUMENTATION/portable/AI_CORE_RULES.md"]  # nothing else can join by itself
    assert entry["classification"] == "PUBLIC" and entry["trust"] == "verified"


# -- owner privacy ------------------------------------------------------------

PROFILE = re.compile(r"(?i)(?:\b[a-z]:|/[a-z])[\\/]+users[\\/]+([^\\/\s\"'`<>|),;:]+)")
PLACEHOLDERS = {"user", "username", "name", "x", "example"}


def test_no_profile_path_in_the_templates_or_the_entry_texts():
    paths = sorted((REPO / "03_IMPLEMENTATION" / "products" / "software_orchestrator").rglob("*.md"))
    paths += [AGENTS_PATH, REPO / "GEMINI.md", BOOTSTRAP_PATH, PROTOCOL_PATH, PROMPT_PATH, CHAT_PATH, CONTRACT_REF,
              CORE_PATH]
    assert len(paths) > 15
    bad = [f"{p.relative_to(REPO).as_posix()}:{number}" for p in paths
           for number, line in enumerate(read(p).splitlines(), 1)
           for name in PROFILE.findall(line) if name.lower() not in PLACEHOLDERS]
    assert not bad, bad  # the location only: the name itself must not reach a log
