"""The agent files of Codex and Gemini CLI are the cost-router's roles, in those runtimes' terms (build_native_agents.py)."""
from __future__ import annotations

import json
import re
import shutil
import sys
import tomllib
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "30_SCRIPTS" / "skills"))
import build_native_agents as bna  # noqa: E402

RUNTIMES = json.loads((REPO / bna.CATALOGUE_REL).read_text(encoding="utf-8"))["runtimes"]
ROLES = {p.stem: json.loads(p.read_text(encoding="utf-8")) for p in (REPO / bna.ROLES_REL).glob("*.json")}
PROJECTED = {"check-runner", "explore", "test-author", "vault-reviewer", "vault-worker"}


def codex_agents():
    return {p.stem: tomllib.loads(p.read_text(encoding="utf-8")) for p in (REPO / ".codex" / "agents").glob("*.toml")}


def gemini_agents():
    out = {}
    for path in (REPO / ".gemini" / "agents").glob("*.md"):
        front, body = re.match(r"---\n(.*?)\n---\n(.*)", path.read_text(encoding="utf-8"), re.S).groups()
        lines = [line for line in front.splitlines() if not line.startswith("#")]
        entry = {k: v.strip().strip('"') for k, v in (line.split(":", 1) for line in lines if not line.startswith(" "))}
        entry["tools"] = [line.strip(" -") for line in lines if line.startswith("  - ")]
        out[path.stem] = {**entry, "body": body}
    return out


def test_the_committed_files_are_what_the_roles_say(capsys):
    assert bna.main(["--check"]) == 0, capsys.readouterr().out


def test_which_roles_are_projected():
    assert set(codex_agents()) == set(gemini_agents()) == PROJECTED
    for name in set(ROLES) - PROJECTED:
        role = ROLES[name]
        assert role["kind"] != "agent" or role["tier"]["max"] == "fable" or role["privacy"] == "local_only", name


@pytest.mark.parametrize("name", sorted(PROJECTED))
def test_model_effort_and_authority_follow_the_role(name):
    role, codex, gemini = ROLES[name], codex_agents()[name], gemini_agents()[name]
    tier = role["tier"]["default"]
    assert codex["model"] == RUNTIMES["codex"]["tier_map"][tier]
    assert gemini["model"] == RUNTIMES["gemini_cli"]["tier_map"][tier]
    assert codex["model_reasoning_effort"] == role["effort"]
    assert codex["name"] == gemini["name"] == name and codex["description"] == gemini["description"]
    read_only = role["authority"]["write"] == "none"
    assert (codex.get("sandbox_mode") == "read-only") is read_only
    assert (not {"write_file", "replace"} & set(gemini["tools"])) is read_only
    assert gemini["tools"] and "*" not in gemini["tools"], "without a list Gemini CLI gives an agent every tool"
    assert set(gemini) == {"name", "description", "model", "tools", "body"}, "an unknown key makes the file invalid"


def test_a_codex_helper_without_a_role_has_the_everyday_model_and_level():
    config = tomllib.loads((REPO / ".codex" / "config.toml").read_text(encoding="utf-8"))
    assert config["agents"] == {"default_subagent_model": RUNTIMES["codex"]["tier_map"]["sonnet"],
                                "default_subagent_reasoning_effort": "medium"}


def test_gemini_thinks_at_the_level_of_each_role():
    """By scope, not `agents.overrides`: Gemini CLI 0.74.1 drops that one for a role whose model is an alias."""
    settings = json.loads((REPO / ".gemini" / "settings.json").read_text(encoding="utf-8"))
    wanted = [{"match": {"overrideScope": name},
               "modelConfig": {"generateContentConfig": {"thinkingConfig": {
                   "thinkingLevel": ROLES[name]["effort"].upper()}}}}
              for name in sorted(PROJECTED)]
    assert settings["modelConfigs"] == {"customOverrides": wanted}
    assert {ROLES[name]["effort"] for name in PROJECTED} <= {"low", "medium", "high"}


def test_the_text_fits_the_runtimes():
    for agents, key in ((codex_agents(), "developer_instructions"), (gemini_agents(), "body")):
        for name, agent in agents.items():
            text = agent["description"] + agent[key]
            assert not re.search(r"\b(?:haiku|sonnet|opus|fable)\b", text, re.I), name
            assert "~/.claude" not in text and "AGENTS.md" in text and ROLES[name]["acceptance"] in text


@pytest.fixture
def root(tmp_path):
    for rel in (bna.ROLES_REL, bna.AGENTS_REL):
        shutil.copytree(REPO / rel, tmp_path / rel)
    (tmp_path / "04_CONFIG").mkdir()
    shutil.copy(REPO / bna.CATALOGUE_REL, tmp_path / bna.CATALOGUE_REL)
    return tmp_path


def run(root, *args):
    return bna.main(["--root", str(root), *args])


def test_check_writes_nothing_and_sees_every_kind_of_drift(root):
    assert run(root, "--check") == 1 and not (root / ".codex").exists()
    assert run(root) == 0 and run(root, "--check") == 0
    worker = root / ".codex" / "agents" / "vault-worker.toml"
    worker.write_bytes(worker.read_bytes().replace(b"\n", b"\r\n"))
    assert run(root, "--check") == 0, "a Windows checkout is not drift"
    worker.write_text(worker.read_text(encoding="utf-8").replace("gpt-", "gpt-x"), encoding="utf-8")
    assert run(root, "--check") == 1
    assert run(root) == 0 and run(root, "--check") == 0
    source = root / bna.AGENTS_REL / "vault-worker.md"
    source.write_text(source.read_text(encoding="utf-8") + "\nOne more rule.\n", encoding="utf-8")
    assert run(root, "--check") == 1
    (root / bna.ROLES_REL / "vault-worker.json").unlink()
    assert run(root) == 1 and worker.exists(), "a left-over file is reported, not deleted"


def test_a_file_of_somebody_else_stops_the_run_before_anything_is_written(root):
    mine = root / ".gemini" / "agents" / "explore.md"
    mine.parent.mkdir(parents=True)
    mine.write_text("my own agent\n", encoding="utf-8")
    assert run(root) == 3
    assert mine.read_text(encoding="utf-8") == "my own agent\n" and not (root / ".codex").exists()


@pytest.mark.parametrize("change", [
    {"tools": ["Read", "Write"]}, {"id": "Other Name"}, {"subagent_type": "missing"}, {"tier": {"default": "none"}},
])
def test_a_broken_role_stops_the_run(root, change):
    path = root / bna.ROLES_REL / "vault-reviewer.json"
    path.write_text(json.dumps({**json.loads(path.read_text(encoding="utf-8")), **change}), encoding="utf-8")
    assert run(root) == 2 and not (root / ".codex").exists()
