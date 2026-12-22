#!/usr/bin/env python3
"""Pack the owner's skills for chat apps: claude.ai, ChatGPT, Gemini, Perplexity and the like.

A chat app has no hooks, helper agents or local folders, and it refuses things Claude Code accepts: a
header field outside the skill format, a long description, some file types. This script takes the
skills listed in `chat_packages.json`, keeps the files a chat can use, writes at the top of each one
what is different there, checks the limits of every app and packs:

  vault-skills.zip               all skills as one plugin (claude.ai, Perplexity, ChatGPT where it takes plugins)
  claude-chatgpt/<skill>.zip     one skill, its folder at the top of the ZIP
  gemini-perplexity/<skill>.zip  one skill, SKILL.md at the top of the ZIP
  project-files/<skill>.md       one skill in one file, for apps without skills
  project-files/_instructions.txt  what to paste as project instructions beside those files
  START_HERE.md, manifest.json   what to click; version, commit and sha256 of each file

Commands (stdlib only, no network):
  build_chat_packages.py --out DIR     write the packages into a new or empty folder
  build_chat_packages.py --check       write nothing; exit 1 and say what does not fit

Exit codes: 0 done, 1 a package breaks a limit or the list is out of date, 2 wrong usage.
"""
from __future__ import annotations

import argparse
import datetime
import hashlib
import io
import json
import re
import subprocess
import sys
import zipfile
from fnmatch import fnmatchcase
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import build_provider_skills as bps  # noqa: E402
import build_skill_pointers as pointers  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
CONFIG_REL = Path("30_SCRIPTS", "skills", "chat_packages.json")
GUIDE_REL = Path("10_DOCUMENTATION", "procedures", "INSTALL_FOR_CHAT.md")
RULES_REL = Path("10_DOCUMENTATION", "portable", "AI_CORE_RULES.md")
OWNER_REL = Path(".claude", "skills")

# The strictest limit of the four apps, from their help pages, read on 2026-12-22 (links in INSTALL_FOR_CHAT.md and here).
MAX_DESCRIPTION = 1024          # claude.ai, ChatGPT, Perplexity
MAX_QUALIFIED_NAME = 64         # ChatGPT, "plugin:skill": developers.openai.com/plugins/deploy/submission-errors
MAX_SKILL_FILES = 100           # Perplexity, one skill: its help page 13914413, how to use Computer skills
MAX_PLUGIN_SKILLS = 32          # Perplexity
MAX_PLUGIN_FILES = 1000         # Perplexity
MAX_BYTES = 20 * 1024 * 1024    # Perplexity, unpacked
MAX_INSTRUCTIONS = 8000         # Perplexity project instructions
FILE_TYPES = frozenset(         # the types packed here; Gemini accepts all of them and refuses types it does not list
    ".md .txt .csv .json .py .js .css .html .yaml .yml .docx .xlsx .pptx .pdf .png .jpg .jpeg .webp".split())

EXIT_OK, EXIT_PROBLEM, EXIT_USAGE = 0, 1, 2

NOTE = (
    "**Chat edition.** This skill was written for Claude Code on its owner's computer and may now run in a chat app "
    "without hooks, helper agents, local folders or vault tools. Where the text asks for something you do not have, do "
    "that step yourself in this conversation or say plainly that it was not done; never report it as done. \"The "
    "owner\" is the person you are talking to: answer in their language.",
)

INSTRUCTIONS = """\
The files of this project are skills: working methods of the person you are talking to. One file, one skill.

How to use them
1. Compare each request with the list below. If a line fits, open that file first, say in one short line which skill you use, and follow it. Two files at most. If none fits, answer normally.
2. They were written for an assistant with a terminal. Do each step yourself in this conversation, or say plainly that it was not done.
3. If you cannot open the file, say so. Do not work from what you remember of it.

Skills
{skills}

House rules
{rules}
"""


class PackageError(ValueError):
    pass


def sha256(raw: bytes) -> str:
    return hashlib.sha256(raw).hexdigest()


def load_config(root: Path = ROOT) -> dict:
    return json.loads((root / CONFIG_REL).read_text(encoding="utf-8"))


def _source(root: Path, name: str, entry: dict) -> Path:
    return root / entry.get("from", (OWNER_REL / name).as_posix())


def _named(path: str, text: str) -> bool:
    return re.search(rf"(?<![\w.-]){re.escape(path)}(?![\w-])", text) is not None


def _missing(source: Path, taken: set[str], text: str) -> list[str]:
    """Files and folders of the source that the packed text names although the package leaves them out."""
    left = [p.relative_to(source).as_posix() for p in source.rglob("*")
            if p.is_file() and "__pycache__" not in p.parts]
    left = [rel for rel in left if rel not in taken]
    folders = {rel.rsplit("/", 1)[0] + "/" for rel in left if "/" in rel}
    folders = {f for f in folders if not any(rel.startswith(f) for rel in taken)}
    return sorted(c for c in {*left, *folders} if _named(c, text))


def _header(name: str, front: str, entry: dict) -> tuple[list[str], str]:
    """(header lines, description) with the fields of the skill format only: anything else fails an upload."""
    description = entry.get("description") or pointers.field_of(front, "description")
    extra = "" if entry.get("description") else pointers.field_of(front, "when_to_use")
    if extra:
        description = pointers.shorten(f"{description} {extra}", MAX_DESCRIPTION)
    lines = ["---", f"name: {name}", f"description: {json.dumps(description, ensure_ascii=False)}"]
    licence = pointers.field_of(front, "license")
    if licence:
        lines.append(f"license: {licence}")
    return [*lines, "---", ""], description


def note_of(entry: dict) -> str:
    if entry.get("note") is False:
        return ""
    lines = [*NOTE, *(f"- {item}" for item in entry.get("here", []))]
    if entry["absent"]:
        lines.append("- Named below but not in this package: " + ", ".join(f"`{p}`" for p in entry["absent"]) + ".")
    return "\n".join(f"> {line}" for line in lines) + "\n\n"


def pack(root: Path, name: str, entry: dict) -> tuple[dict[str, bytes], str, list[str]]:
    """({path in the package: content}, description, files the text names but the package leaves out)."""
    source = _source(root, name, entry)
    files: dict[str, bytes] = {}
    for path in sorted(source.rglob("*")):
        rel = path.relative_to(source).as_posix()
        if path.is_file() and any(fnmatchcase(rel, p) and rel.count("/") == p.count("/") for p in entry["files"]):
            files[rel] = path.read_bytes()
    for pattern in entry["files"]:
        if not any(fnmatchcase(rel, pattern) for rel in files):
            raise PackageError(f"{name}: no file matches {pattern!r}")
    for rel, origin in entry.get("add", {}).items():
        files[rel] = (root / origin).read_bytes()
    files = {rel: raw.replace(b"\r\n", b"\n") if rel.endswith((".md", ".py", ".csv", ".json")) else raw
             for rel, raw in files.items()}
    text = files["SKILL.md"].decode("utf-8-sig")
    front = bps._FRONT.match(text)
    if not front or pointers.field_of(front.group(1), "name") != name:
        raise PackageError(f"{name}: SKILL.md has no header with this name")
    header, description = _header(name, front.group(1), entry)
    body = text[front.end():].lstrip("\n")
    files["SKILL.md"] = ("\n".join(header) + "\n" + note_of(entry) + body).encode("utf-8")

    texts = "\n".join(raw.decode("utf-8") for rel, raw in files.items() if rel.endswith(".md") and rel != "SKILL.md")
    return files, description, _missing(source, set(files), body + "\n" + texts)


def problems_of(name: str, plugin: str, description: str, files: dict[str, bytes]) -> list[str]:
    """What an app would refuse in this skill."""
    found = []
    if not pointers._NAME.fullmatch(name) or len(f"{plugin}:{name}") > MAX_QUALIFIED_NAME:
        found.append(f"name {name!r} is not lower case with single hyphens, or too long")
    if not 0 < len(description) <= MAX_DESCRIPTION:
        found.append(f"description has {len(description)} characters, at most {MAX_DESCRIPTION} are accepted")
    if re.search(r"[<>]", description):
        found.append("description holds < or >")
    if len(files) > MAX_SKILL_FILES:
        found.append(f"{len(files)} files, at most {MAX_SKILL_FILES} are accepted")
    if sum(map(len, files.values())) > MAX_BYTES:
        found.append("over 20 MB unpacked")
    for rel in files:
        if Path(rel).suffix.lower() not in FILE_TYPES:
            found.append(f"file type not accepted everywhere: {rel}")
    return [f"{name}: {line}" for line in found]


def one_file(name: str, description: str, entry: dict, files: dict[str, bytes]) -> str:
    """The skill as a single text for an app without skills. What it leaves out is said before the text asks for it."""
    body = bps._FRONT.sub("", files["SKILL.md"].decode("utf-8"), count=1).strip()
    rest = sorted(set(files) - {"SKILL.md", *entry["one_file"]})
    left = (f"> **Not in this text:** {', '.join(rest)}. Work from what is here. Only if one of them is really needed, ask the "
            f"person for it: they are in `claude-chatgpt/{name}.zip` of the packages.\n\n") if rest else ""
    parts = [f"# Skill: {name}\n\nUse when: {description}\n\n{left}{body}\n"]
    for rel in entry["one_file"]:
        text = bps._FRONT.sub("", files[rel].decode("utf-8"), count=1).strip()
        parts.append(f"\n---\n\n# File `{rel}` of this skill\n\n{text}\n")
    return "".join(parts)


def short_rules(root: Path = ROOT) -> str:
    text = (root / RULES_REL).read_text(encoding="utf-8")
    return re.search(r"<!-- BEGIN SHORT FORM -->\n(.*?)\n<!-- END SHORT FORM -->", text, re.S).group(1)


def instructions(root: Path, config: dict) -> str:
    lines = "\n".join(f"- {name}.md: {entry['short']}" for name, entry in sorted(config["skills"].items()))
    return INSTRUCTIONS.format(skills=lines, rules=short_rules(root))


def plugin_of(config: dict, version: str, packed: dict[str, dict[str, bytes]]) -> dict[str, bytes]:
    """One plugin folder: `.claude-plugin/plugin.json` for Claude and Perplexity, `plugin.json` for ChatGPT."""
    about = config["plugin"]
    base = {"name": about["name"], "version": version, "description": about["description"],
            "author": {"name": "userist123"}}
    listing = "\n".join(f"- `{name}`: {config['skills'][name]['short']}" for name in sorted(packed))
    readme = (f"# {about['displayName']}\n\n{about['description']}\n\nVersion {version}. Each skill starts by itself when "
              f"a request fits its description; you can also name it (\"use designer-ui\").\n\n{listing}\n")
    files = {
        ".claude-plugin/plugin.json": _json({**base, "displayName": about["displayName"]}),
        "plugin.json": _json({"$schema": "https://agent-plugins.org/schemas/1.0.0/plugin.schema.json", **base}),
        "README.md": readme.encode("utf-8"),
    }
    for name, content in packed.items():
        files.update({f"skills/{name}/{rel}": raw for rel, raw in content.items()})
    return files


def _json(data: dict) -> bytes:
    return (json.dumps(data, ensure_ascii=False, indent=2) + "\n").encode("utf-8")


def zip_bytes(files: dict[str, bytes], folder: str = "") -> bytes:
    """A ZIP that depends only on its content: fixed date, fixed order."""
    out = io.BytesIO()
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for rel in sorted(files):
            info = zipfile.ZipInfo(folder + rel, date_time=(1980, 1, 1, 0, 0, 0))
            info.compress_type, info.external_attr, info.create_system = zipfile.ZIP_DEFLATED, 0o644 << 16, 3
            archive.writestr(info, files[rel])
    return out.getvalue()


def _git(root: Path, *args: str) -> str:
    done = subprocess.run(["git", "-C", str(root), *args], capture_output=True, text=True, encoding="utf-8", timeout=60)
    return done.stdout.strip() if done.returncode == 0 else ""


def version_of(root: Path, config: dict) -> str:
    """The day and minute of the last change of anything that is packed: apps look for a higher number."""
    places = [CONFIG_REL, Path(__file__).resolve().relative_to(ROOT)]
    for name, entry in config["skills"].items():
        places += [_source(root, name, entry).relative_to(root), *map(Path, entry.get("add", {}).values())]
    stamp = _git(root, "log", "-1", "--format=%ct", "--", *(p.as_posix() for p in places))
    if not stamp:
        raise PackageError("no Git history to take the version from: pass --version")
    day = datetime.datetime.fromtimestamp(int(stamp), datetime.timezone.utc)
    return f"{day.year}.{day.month * 100 + day.day}.{day.hour * 100 + day.minute}"


def build(root: Path = ROOT, version: str | None = None) -> tuple[dict[str, bytes], list[str]]:
    """({path under the output folder: content}, problems)."""
    config = load_config(root)
    owned = {p.parent.name for p in (root / OWNER_REL).glob("*/SKILL.md")}
    listed, left = set(config["skills"]), set(config["not_in_chat"])
    problems = [f"{name}: in neither list of {CONFIG_REL.as_posix()} (skills, not_in_chat)"
                for name in sorted(owned - listed - left)]
    problems += [f"{name}: in both lists" for name in sorted(listed & left)]
    problems += [f"{name}: listed as not_in_chat but there is no such skill" for name in sorted(left - owned)]
    version = version or version_of(root, config)
    plugin = config["plugin"]["name"]
    packed: dict[str, dict[str, bytes]] = {}
    out: dict[str, bytes] = {}
    for name, entry in sorted(config["skills"].items()):
        files, description, missing = pack(root, name, entry)
        problems += problems_of(name, plugin, description, files)
        problems += [f"{name}: the text names {rel}, which is not packed; add it to `files` or `absent`"
                     for rel in missing if not any(fnmatchcase(rel, p) for p in entry["absent"])]
        problems += [f"{name}: `absent` holds {p!r}, but the text names no such missing file"
                     for p in entry["absent"] if not any(fnmatchcase(rel, p) for rel in missing)]
        packed[name] = files
        out[f"claude-chatgpt/{name}.zip"] = zip_bytes(files, folder=f"{name}/")
        out[f"gemini-perplexity/{name}.zip"] = zip_bytes(files)
        out[f"project-files/{name}.md"] = one_file(name, description, entry, files).encode("utf-8")

    folder = plugin_of(config, version, packed)
    if len(packed) > MAX_PLUGIN_SKILLS or len(folder) > MAX_PLUGIN_FILES or sum(map(len, folder.values())) > MAX_BYTES:
        problems.append(f"{plugin}: over the limits of one plugin (32 skills, 1000 files, 20 MB)")
    out[f"{plugin}.zip"] = zip_bytes(folder, folder=f"{plugin}/")

    text = instructions(root, config)
    if len(text) > MAX_INSTRUCTIONS:
        problems.append(f"_instructions.txt has {len(text)} characters, at most {MAX_INSTRUCTIONS} are accepted")
    out["project-files/_instructions.txt"] = text.encode("utf-8")
    guide = (root / GUIDE_REL).read_text(encoding="utf-8")
    out["START_HERE.md"] = bps._FRONT.sub("", guide, count=1).lstrip("\n").encode("utf-8")
    out["manifest.json"] = _json({"version": version, "commit": _git(root, "rev-parse", "HEAD") or None,
                                  "sha256": {rel: sha256(raw) for rel, raw in sorted(out.items())}})
    return out, problems


def main(argv=None, log=print) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    group = ap.add_mutually_exclusive_group(required=True)
    group.add_argument("--out", type=Path, help="new or empty folder for the packages, outside the repository")
    group.add_argument("--check", action="store_true", help="write nothing; say what does not fit")
    ap.add_argument("--version", help="version of the plugin (default: the last change in Git)")
    a = ap.parse_args(argv)
    if a.out:
        target = a.out.resolve()
        if target == ROOT or ROOT in target.parents:
            log("build_chat_packages: choose a folder outside the repository")
            return EXIT_USAGE
        if target.exists() and (not target.is_dir() or any(target.iterdir())):
            log(f"build_chat_packages: {target} is not an empty folder; nothing written")
            return EXIT_USAGE
    try:
        out, problems = build(ROOT, a.version)
    except (OSError, ValueError, KeyError, AttributeError) as exc:
        log(f"build_chat_packages: {type(exc).__name__}: {exc}")
        return EXIT_PROBLEM
    for line in problems:
        log(line)
    if problems:
        log("Nothing written.")
        return EXIT_PROBLEM
    if a.check:
        return EXIT_OK
    for rel, raw in out.items():
        path = target / rel
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_bytes(raw)
    skills = sorted(p.stem for p in (target / "claude-chatgpt").glob("*.zip"))
    log(f"{len(skills)} skills packed into {target}: {', '.join(skills)}")
    log("Next: open START_HERE.md there.")
    return EXIT_OK


if __name__ == "__main__":
    for stream in (sys.stdout, sys.stderr):  # redirected on Windows they refuse a folder such as "Ștefan"
        stream.reconfigure(encoding="utf-8", errors="replace")
    raise SystemExit(main())
