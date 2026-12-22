"""build_chat_packages.py: the owner's skills as files a chat app accepts and can use.

Every package is built in memory from this repository. What must hold: each app's limits, a header with the fields of
the skill format only, a note that says what is different in a chat, no file named that is not there, and one entry
in `chat_packages.json` for every owner skill."""
from __future__ import annotations

import copy
import io
import json
import os
import re
import subprocess
import sys
import zipfile
from pathlib import Path

import pytest
import yaml

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "30_SCRIPTS" / "skills"))
import build_chat_packages as chat  # noqa: E402

CONFIG = chat.load_config()
SKILLS = sorted(CONFIG["skills"])
HEADER_FIELDS = {"name", "description", "license"}


@pytest.fixture(scope="module")
def built():
    out, problems = chat.build(ROOT, "2026.1222.1200")
    assert problems == []
    return out


def _zip(raw: bytes) -> dict[str, bytes]:
    with zipfile.ZipFile(io.BytesIO(raw)) as archive:
        assert archive.testzip() is None
        return {name: archive.read(name) for name in archive.namelist()}


def _header(raw: bytes) -> dict:
    return yaml.safe_load(raw.decode("utf-8").split("---", 2)[1])


# -- the packages --------------------------------------------------------------------------------

def test_every_app_gets_its_files(built):
    expected = {f"{folder}/{name}.zip" for folder in ("claude-chatgpt", "gemini-perplexity") for name in SKILLS}
    expected |= {f"project-files/{name}.md" for name in SKILLS}
    expected |= {"vault-skills.zip", "project-files/_instructions.txt", "START_HERE.md", "manifest.json"}
    assert set(built) == expected


@pytest.mark.parametrize("name", SKILLS)
def test_a_single_skill_opens_the_way_each_app_wants_it(built, name):
    for_claude = _zip(built[f"claude-chatgpt/{name}.zip"])
    for_gemini = _zip(built[f"gemini-perplexity/{name}.zip"])
    assert {f"{name}/{rel}": raw for rel, raw in for_gemini.items()} == for_claude
    head = _header(for_gemini["SKILL.md"])
    assert head["name"] == name and set(head) <= HEADER_FIELDS
    assert 0 < len(head["description"]) <= 1024 and not re.search("[<>]", head["description"])
    assert len(for_gemini) <= 100 and {Path(rel).suffix for rel in for_gemini} <= chat.FILE_TYPES
    assert not [rel for rel in for_gemini if "hook" in rel or "__pycache__" in rel or rel.startswith("/") or ".." in rel]


@pytest.mark.parametrize("name", SKILLS)
def test_the_body_is_the_owners_text_below_a_note_about_chat(built, name):
    packed = _zip(built[f"gemini-perplexity/{name}.zip"])["SKILL.md"].decode("utf-8").split("---", 2)[2]
    source = chat._source(ROOT, name, CONFIG["skills"][name]) / "SKILL.md"
    body = source.read_text(encoding="utf-8-sig").split("---", 2)[2].strip()
    assert packed.strip().endswith(body)
    note = packed[:packed.index(body)]
    if CONFIG["skills"][name].get("note") is False:
        assert not note.strip()  # written for chat from the start
    else:
        assert "Chat edition." in note and "never report it as done" in note
        assert all(line.startswith(">") for line in note.strip().splitlines())
        assert all(item in note for item in CONFIG["skills"][name]["here"])


def test_a_skill_that_asks_for_every_task_has_a_narrower_description_in_a_chat(built):
    """prompt-director compiles every task on the computer; in a chat it would hand over prompts instead of the work."""
    for name in SKILLS:
        said = _header(_zip(built[f"gemini-perplexity/{name}.zip"])["SKILL.md"])["description"]
        assert "every task" not in said and "message is a task" not in said, name
        assert "description" not in CONFIG["skills"][name] or said == CONFIG["skills"][name]["description"]
    ordinary = {"designer-ui": "landing", "creative-web-director": "belongs to `designer-ui`"}
    for name, words in ordinary.items():  # both build sites: only one of them takes an ordinary page
        assert words in _header(_zip(built[f"gemini-perplexity/{name}.zip"])["SKILL.md"])["description"]


def test_the_chat_edition_of_the_router_works_with_other_models(built):
    text = _zip(built["gemini-perplexity/cost-router.zip"])["SKILL.md"].decode("utf-8")
    assert "claude.ai" not in text and "name only models that the app's own selector shows" in text


def test_the_plugin_is_one_folder_with_every_skill(built):
    files = _zip(built["vault-skills.zip"])
    assert {name.split("/")[0] for name in files} == {"vault-skills"}
    assert [name for name in files if name.endswith("plugin.json")] == [
        "vault-skills/.claude-plugin/plugin.json", "vault-skills/plugin.json"]
    about = json.loads(files["vault-skills/.claude-plugin/plugin.json"])
    assert about["name"] == "vault-skills" and not about["name"].startswith(("claude", "anthropic"))
    assert about["version"] == "2026.1222.1200" == json.loads(files["vault-skills/plugin.json"])["version"]
    assert {name.split("/")[2] for name in files if name.startswith("vault-skills/skills/")} == set(SKILLS)
    # a chat app ignores or refuses these
    assert not [name for name in files if re.match(r"vault-skills/(bin|hooks|agents|commands|\.mcp)", name)]
    for name in SKILLS:
        single = _zip(built[f"gemini-perplexity/{name}.zip"])
        assert {rel: files[f"vault-skills/skills/{name}/{rel}"] for rel in single} == single
    assert len(files) <= 1000 and sum(map(len, files.values())) <= 20 * 1024 * 1024


@pytest.mark.parametrize("name", SKILLS)
def test_the_one_file_edition_holds_what_it_promises(built, name):
    text = built[f"project-files/{name}.md"].decode("utf-8")
    entry, packed = CONFIG["skills"][name], _zip(built[f"gemini-perplexity/{name}.zip"])
    assert text.startswith(f"# Skill: {name}\n") and "\n---\nname:" not in text
    for rel in entry["one_file"]:
        assert f"# File `{rel}` of this skill" in text
    rest = set(packed) - {"SKILL.md", *entry["one_file"]}
    left = re.findall(r"^> \*\*Not in this text:\*\* (.*)$", text, re.M)
    assert len(left) == bool(rest)
    if rest:  # said before the skill's own text asks for one of them, with the place where they are
        named, advice = left[0].split(". Work from what is here.")
        assert set(named.split(", ")) == rest and f"claude-chatgpt/{name}.zip" in advice
        assert text.index("Not in this text") < text.index("\n# ", 10)


def test_the_project_instructions_name_every_skill_and_fit_everywhere(built):
    text = built["project-files/_instructions.txt"].decode("utf-8")
    assert len(text) <= 8000
    assert re.findall(r"^- (\S+)\.md: ", text, re.M) == SKILLS
    assert chat.short_rules() in text and len(re.findall(r"^\d\. ", chat.short_rules(), re.M)) == 8


def test_the_guide_and_the_checksums_travel_with_the_packages(built):
    page = built["START_HERE.md"].decode("utf-8")
    guide = (ROOT / chat.GUIDE_REL).read_text(encoding="utf-8")
    assert page.startswith("# ") and guide.startswith("---\n") and guide.endswith("\n---\n\n" + page)
    manifest = json.loads(built["manifest.json"])
    assert manifest["sha256"] == {rel: chat.sha256(raw) for rel, raw in sorted(built.items()) if rel != "manifest.json"}


def test_the_same_sources_give_the_same_bytes(built):
    again, problems = chat.build(ROOT, "2026.1222.1200")
    assert problems == [] and again == built


def test_a_later_change_gets_a_higher_version(monkeypatch):
    found = []
    for stamp in (1767225540, 1767225600, 1790812740, 1790812800, 1798761600):  # minute, day, month and year changes
        monkeypatch.setattr(chat, "_git", lambda *a, stamp=stamp: str(stamp))
        version = chat.version_of(ROOT, CONFIG)
        assert re.fullmatch(r"(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)", version)
        found.append(tuple(map(int, version.split("."))))
    assert found == sorted(set(found))
    monkeypatch.setattr(chat, "_git", lambda *a: "")
    with pytest.raises(chat.PackageError, match="--version"):
        chat.version_of(ROOT, CONFIG)


# -- a wrong list or an oversized skill stops the build --------------------------------------------

def _problems(monkeypatch, change) -> list[str]:
    config = copy.deepcopy(CONFIG)
    change(config)
    monkeypatch.setattr(chat, "load_config", lambda root=ROOT: config)
    return chat.build(ROOT, "1.0.0")[1]


@pytest.mark.parametrize("change, said", [
    (lambda c: c["not_in_chat"].pop("clip"), "clip: in neither list"),
    (lambda c: c["not_in_chat"].update({"unslop": "x"}), "unslop: in both lists"),
    (lambda c: c["not_in_chat"].update({"gone": "x"}), "gone: listed as not_in_chat but there is no such skill"),
    (lambda c: c["skills"]["designer-ui"]["absent"].pop(), "designer-ui: the text names scripts/build_modules.py"),
    (lambda c: c["skills"]["unslop"]["absent"].append("other.md"), "unslop: `absent` holds 'other.md'"),
    (lambda c: c["skills"]["unslop"]["files"].append("scripts/*.mjs"), "unslop: file type not accepted everywhere: scripts/"),
])
def test_a_list_that_is_out_of_date_is_named(monkeypatch, change, said):
    found = _problems(monkeypatch, change)
    assert [line for line in found if line.startswith(said)], found


def test_a_pattern_without_files_stops_the_build(monkeypatch):
    with pytest.raises(chat.PackageError, match="no file matches 'nothing/"):
        _problems(monkeypatch, lambda c: c["skills"]["unslop"]["files"].append("nothing/*.md"))


@pytest.mark.parametrize("name, description, files, said", [
    ("ok", "x" * 1025, {"SKILL.md": b""}, "description has 1025 characters"),
    ("ok", "", {"SKILL.md": b""}, "description has 0 characters"),
    ("ok", "a <b> c", {"SKILL.md": b""}, "description holds < or >"),
    ("ok", "x", {f"{i}.md": b"" for i in range(101)}, "101 files"),
    ("ok", "x", {"a.exe": b""}, "file type not accepted everywhere: a.exe"),
    ("ok", "x", {"a.md": b"0" * (20 * 1024 * 1024 + 1)}, "over 20 MB"),
    ("Not-ok", "x", {"SKILL.md": b""}, "is not lower case"),
    ("a" * 60, "x", {"SKILL.md": b""}, "or too long"),
])
def test_each_limit_is_checked(name, description, files, said):
    assert any(said in line for line in chat.problems_of(name, "vault-skills", description, files))
    assert chat.problems_of("ok", "vault-skills", "x" * 1024, {"SKILL.md": b""}) == []


# -- the command ---------------------------------------------------------------------------------

def _run(*argv):
    lines: list[str] = []
    return chat.main(list(argv), log=lines.append), "\n".join(lines)


def test_check_writes_nothing(monkeypatch):
    monkeypatch.setattr(Path, "write_bytes", lambda *a: pytest.fail("--check wrote a file"))
    assert _run("--check", "--version", "1.0.0") == (0, "")


def test_out_writes_the_packages_only_to_an_empty_folder_outside_the_repository(tmp_path, built):
    target = tmp_path / "packages"
    code, text = _run("--out", str(target), "--version", "2026.1222.1200")
    assert code == 0 and "START_HERE.md" in text
    assert {p.relative_to(target).as_posix(): p.read_bytes() for p in target.rglob("*") if p.is_file()} == built
    code, text = _run("--out", str(target))
    assert code == 2 and "not an empty folder" in text
    code, text = _run("--out", str(ROOT / "chat-packages"))
    assert code == 2 and "outside the repository" in text and not (ROOT / "chat-packages").exists()


def test_a_romanian_folder_works_when_the_output_is_redirected_on_windows(tmp_path):
    target = tmp_path / "\u0218tefan"
    done = subprocess.run([sys.executable, str(ROOT / "30_SCRIPTS/skills/build_chat_packages.py"), "--out", str(target),
                           "--version", "1.0.0"], capture_output=True, env={**os.environ, "PYTHONIOENCODING": "cp1252"}, timeout=60)
    assert done.returncode == 0 and str(target) in done.stdout.decode("utf-8"), done.stderr
    assert (target / "vault-skills.zip").is_file()


def test_a_problem_writes_nothing(tmp_path, monkeypatch):
    config = copy.deepcopy(CONFIG)
    config["not_in_chat"].pop("clip")
    monkeypatch.setattr(chat, "load_config", lambda root=ROOT: config)
    code, text = _run("--out", str(tmp_path / "p"), "--version", "1.0.0")
    assert code == 1 and "Nothing written." in text and not (tmp_path / "p").exists()
