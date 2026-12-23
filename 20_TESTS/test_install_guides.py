"""The two install guides say what the programs really do.

`INSTALL_FOR_AGENTS.md` is carried out by an AI with a shell, `INSTALL_FOR_CHAT.md` by a person in a chat app. A path,
flag, skill or example answer in them that is no longer true would be followed all the same, so each one is compared
here with the code, the lists and the router.
"""
from __future__ import annotations

import json
import re
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "30_SCRIPTS" / "skills"))
sys.path.insert(0, str(ROOT / "03_IMPLEMENTATION" / "packages"))
import build_chat_packages as chat  # noqa: E402
import install_skills as ins  # noqa: E402
from routing.unified_route import unified_route  # noqa: E402

FOLDER = "10_DOCUMENTATION/procedures"
AGENTS = (ROOT / FOLDER / "INSTALL_FOR_AGENTS.md").read_text(encoding="utf-8")
CHAT = (ROOT / FOLDER / "INSTALL_FOR_CHAT.md").read_text(encoding="utf-8")
CONFIG = chat.load_config()
COLUMNS = ("claude", "codex", "gemini", "antigravity")  # the order of the table in section 2
PROGRAMS = {  # what a command in a guide names -> the file that reads its flags
    "install_skills.py": "30_SCRIPTS/skills/install_skills.py",
    "build_chat_packages.py": "30_SCRIPTS/skills/build_chat_packages.py",
    "cost-router/install.py": ".claude/skills/cost-router/install.py",
    "recall_cli.py": "03_IMPLEMENTATION/packages/interfaces/recall_cli.py",
    "route_cli.py": "03_IMPLEMENTATION/packages/routing/route_cli.py",
}


def _rows(text: str, header: str) -> list[list[str]]:
    """The body of the table whose header line is `header`."""
    lines = text[text.index("\n" + header + "\n") + 1:].split("\n\n", 1)[0].splitlines()
    return [[cell.strip() for cell in line.strip("|").split("|")] for line in lines[2:]]


def _section(text: str, start: str) -> str:
    return re.search(rf"^## {re.escape(start)}.*?(?=^## |\Z)", text, re.M | re.S).group(0)


def _block() -> str:
    """The text for the global file. It has a heading of its own, so `_section` would cut it."""
    return re.search(r"^## 3\. Block for every folder.*?```text\n(.*?)```", AGENTS, re.M | re.S).group(1)


# -- agents ----------------------------------------------------------------------------------------

@pytest.mark.parametrize("text", [AGENTS, CHAT], ids=["agents", "chat"])
def test_every_repository_path_exists(text):
    start = r"(?<![\w/~.<-])((?:\d\d_[A-Z]+|cognitive_core|\.claude|\.agents|\.codex|\.gemini)/[\w./-]*[\w-])"
    paths = set(re.findall(start, text.replace("<VAULT>/", "")))
    assert paths and not [p for p in paths if not (ROOT / p).exists()]


def test_every_flag_exists_in_the_program_it_is_given_to():
    given = set()
    for line in re.sub(r"\n\s+--", " --", AGENTS + CHAT).splitlines():  # a command may go on in the next line
        for name in PROGRAMS:
            for call in re.findall(rf"{re.escape(name)}\"?((?:\s[^`#]*)?)", line):
                given |= {(name, flag) for flag in re.findall(r"(?<!\S)--[a-z][a-z-]+", call)}
    source = {name: (ROOT / path).read_text(encoding="utf-8") for name, path in PROGRAMS.items()}
    assert not [(name, flag) for name, flag in sorted(given) if f'"{flag}"' not in source[name]]
    assert {("install_skills.py", "--apply"), ("cost-router/install.py", "--doctor"), ("cost-router/install.py", "--uninstall"),
            ("recall_cli.py", "--init-secret"), ("route_cli.py", "--goal"), ("build_chat_packages.py", "--out")} <= given
    for flag in ("--no-hook", "--build-native"):  # named in a sentence, not in a command
        assert f"`{flag}`" in AGENTS and f'"{flag}"' in source["cost-router/install.py"]


def test_the_connect_commands_are_the_ones_the_installer_prints():
    server = f"<PYTHON> <VAULT>/{ins.SERVER}"
    assert not [program for program, command in ins.CONNECT.items() if "\n" + command.format(server=server) + "\n" not in AGENTS]


def test_the_table_of_programs_follows_the_installer():
    rows = {row[0]: row[1:] for row in _rows(AGENTS, "| | Claude Code | Codex | Gemini CLI | Antigravity |")}
    targets = json.loads((ROOT / "30_SCRIPTS/skills/skill_targets.json").read_text(encoding="utf-8"))
    assert tuple(ins.PROGRAMS) == COLUMNS
    assert rows["Skills folder"] == [f"`{targets['paths'][p].format(home='~')}`" for p in COLUMNS]
    assert rows["Instructions for every folder"][1:] == [f"`{ins.GLOBAL_FILE[p]}`" for p in COLUMNS[1:]]
    assert rows["See the tools"] == [f"`{ins.PROGRAMS[p][2]} mcp list`" for p in COLUMNS]
    count = len(targets["installs"]["codex"])
    assert f"`{count} of {count} skills in place.`" in AGENTS


def test_the_block_for_every_folder_is_complete_by_itself():
    block = _block()
    for needed in ("vault_route", "local_only=true", "--local-only", "UNVERIFIED", "not worked around", "Skill tool"):
        assert needed in block, needed
    assert len(block) < 2000  # it is loaded in every session


def test_the_command_of_the_block_gives_an_answer(tmp_path):
    """An agent in another folder has only this command when its program has no tools."""
    command = re.search(r'python "<VAULT>/cognitive_core/route_cli\.py" (.+)', _block()).group(1)
    words = command.replace('"<task>"', "GOAL").split()
    assert words[0] == "advise" and "GOAL" in words
    names = {"codex": "codex", "gemini": "gemini_cli", "antigravity": "antigravity"}  # as 04_CONFIG/agent_router.json has them
    for host in names:  # "your own program instead of codex"
        argv = [host if w == "codex" else "fă un site pentru o cafenea" if w == "GOAL" else w for w in words]
        for private in ([], ["--local-only"]):  # the flag the block names for private work
            r = subprocess.run([sys.executable, str(ROOT / "cognitive_core" / "route_cli.py"), *argv, *private], cwd=tmp_path,
                               capture_output=True, timeout=60)
            answer = json.loads(r.stdout.decode("utf-8"))
            assert (r.returncode, answer["runtime"], answer["skill"]["id"]) == (0, names[host], "designer-ui")
            assert bool(answer["native_model"]) is not bool(private)


def test_the_example_answers_are_the_routers_own():
    rows = _rows(AGENTS, "| The owner says | Skill | Tier | Review | What you do |")
    assert len(rows) >= 6
    told = {goal: (skill.strip("`"), tier.strip("`"), review) for goal, skill, tier, review, _ in rows}
    real = {}
    for goal in told:
        answer = unified_route(goal.strip("`"), runtime="codex")
        real[goal] = ((answer["skill"] or {"id": "none"})["id"], answer["tier"], "yes" if answer["verify"]["required"] else "no")
    assert told == real


def test_the_owners_part_is_a_prompt_that_waits_for_a_yes():
    prompt = re.search(r"```text\n(.*?)```", AGENTS, re.S).group(1)
    assert f"{FOLDER}/INSTALL_FOR_AGENTS.md" in prompt and "wait for my yes" in prompt


def test_the_stale_message_in_the_guide_is_the_one_the_hook_prints():
    hook = (ROOT / ".claude/skills/cost-router/hook_agent_model.py").read_text(encoding="utf-8")
    start = "registered user-scope Agent hook is stale ("
    assert f"cost-router: {start}" in hook
    row = next(line for line in _section(AGENTS, "6. ").splitlines() if start in line)
    command = "python .claude/skills/cost-router/install.py"
    assert command in hook and f"`{command}`" in row and f"`{command}`" in _section(AGENTS, "5. ")


def test_every_printed_router_command_names_the_program_with_client():
    """A command with `--host` in it does not get through in every program."""
    for name, text in (("guide", AGENTS), ("AGENTS.md", (ROOT / "AGENTS.md").read_text(encoding="utf-8"))):
        assert "--client" in text and "--host" not in text, name


def test_the_guide_says_how_to_go_back():
    part = _section(AGENTS, "5. ")
    assert "`python .claude/skills/cost-router/install.py --force`" in part and "Without `--force`" in part


def test_a_contract_goes_to_the_legal_skill_and_a_contract_test_does_not():
    for goal in ("analizeaza contractul asta de inchiriere", "verifica contractul de munca",
                 "verifica contractul de inchiriere", "ce spun clauzele contractului"):
        assert (unified_route(goal, runtime="codex")["skill"] or {}).get("id") == "analist-juridic", goal
    other = unified_route("review the contract tests of the api", runtime="codex")["skill"]
    assert (other or {}).get("id") != "analist-juridic"


# -- chat ------------------------------------------------------------------------------------------

def test_every_chat_skill_has_an_example_and_every_other_one_a_place():
    rows = _rows(CHAT, "| Skill | Scrii, de exemplu | Primești |")
    assert sorted(row[0].strip("`") for row in rows) == sorted(CONFIG["skills"])
    assert all(row[1] and row[2] for row in rows)
    left_out = _section(CHAT, "5. ")
    assert not [name for name in CONFIG["not_in_chat"] if f"`{name}`" not in left_out]


def test_the_files_the_chat_guide_names_are_in_the_packages():
    built, problems = chat.build(ROOT, "1.0.0")
    assert problems == []
    folders = {name.split("/")[0] for name in built if "/" in name}
    assert set(re.findall(r"`(claude-chatgpt|gemini-perplexity|project-files)/", CHAT)) == folders
    assert f"`{CONFIG['plugin']['name']}.zip`" in CHAT and "`project-files/_instructions.txt`" in CHAT
    first = re.search(r"Pe Free începe cu (.*?)\.\n", CHAT, re.S).group(1)
    names = re.findall(r"`([\w-]+\.md)`", first)
    assert len(names) == 5 and not [n for n in names if f"project-files/{n}" not in built]
    assert "House rules" in built["project-files/_instructions.txt"].decode("utf-8") and "„House rules”" in CHAT


def test_the_chat_guide_can_be_read_without_the_repository():
    """It is packed as START_HERE.md: a relative link would lead nowhere there."""
    links = re.findall(r"\]\(([^)]+)\)", CHAT)
    assert len(links) >= 8 and all(link.startswith("https://") for link in links)
    assert "de lângă acest fișier" not in CHAT


# -- they are found, and they fit ------------------------------------------------------------------

@pytest.mark.parametrize("page, named", [
    ("README.md", ("AGENTS", "CHAT")),
    ("README.en.md", ("AGENTS", "CHAT")),
    ("AGENTS.md", ("AGENTS", "CHAT")),
    ("10_DOCUMENTATION/procedures/Connecting_Every_AI_To_The_Vault.md", ("AGENTS", "CHAT")),
    ("10_DOCUMENTATION/portable/AI_CORE_RULES.md", ("CHAT",)),
    ("30_SCRIPTS/skills/README.md", ("AGENTS", "CHAT")),
])
def test_the_places_people_read_first_lead_to_the_guides(page, named):
    text = (ROOT / page).read_text(encoding="utf-8")
    assert not [name for name in named if f"INSTALL_FOR_{name}.md" not in text]


@pytest.mark.parametrize("text, word", [(AGENTS, "section"), (CHAT, "secțiunea")], ids=["agents", "chat"])
def test_every_section_a_guide_sends_to_exists(text, word):
    asked = set(re.findall(rf"{word} (\d)", text))
    assert asked and not [n for n in asked if not re.search(rf"^## {n}\. ", text, re.M)]
