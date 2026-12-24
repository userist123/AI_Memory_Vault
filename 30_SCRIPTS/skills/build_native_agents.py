#!/usr/bin/env python3
"""Project the cost-router's roles into the agent files Codex and Gemini CLI read.

Sources: `.claude/skills/cost-router/roles/*.json` (tier, effort, authority), the instructions in
`.claude/agents/<name>.md`, and the model names of `04_CONFIG/provider_native_catalogues.json`. Results:
`.codex/agents/<name>.toml` and `.gemini/agents/<name>.md`.

Commands (stdlib only, no network):
  build_native_agents.py            write missing and stale files
  build_native_agents.py --check    write nothing; exit 1 if a file is missing, stale or left over

Not projected: overlays (they are briefs, not agents), the consultant tier (its rules belong to Claude Code),
and `local_only` roles, whose material must not go to another cloud. A file this script did not write stops the run
before anything is written (exit 3). Nothing is ever deleted.
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
ROLES_REL = Path(".claude", "skills", "cost-router", "roles")
AGENTS_REL = Path(".claude", "agents")
CATALOGUE_REL = Path("04_CONFIG", "provider_native_catalogues.json")
MARKER = "generated-by: 30_SCRIPTS/skills/build_native_agents.py"

EXIT_OK, EXIT_PROBLEM, EXIT_USAGE, EXIT_CONFLICT = 0, 1, 2, 3

GEMINI_TOOLS = {
    "Read": ("read_file", "read_many_files", "list_directory"),
    "Grep": ("grep_search",),
    "Glob": ("glob",),
    "Bash": ("run_shell_command",),
    "Write": ("write_file",),
    "Edit": ("replace",),
}
_NAME = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")
_ON_MODEL = re.compile(r" on (?:Haiku|Sonnet|Opus)\b")


class AgentError(ValueError):
    pass


def load_roles(root: Path) -> list[dict]:
    """The projected roles: {name, summary, acceptance, effort, tier, tools, writes, body}."""
    out = []
    for path in sorted((root / ROLES_REL).glob("*.json")):
        role = json.loads(path.read_text(encoding="utf-8"))
        tiers = set(role["tier"].values())
        if role["kind"] != "agent" or "fable" in tiers or role["privacy"] == "local_only":
            continue
        name = role["id"]
        if not _NAME.fullmatch(name) or name != path.stem:
            raise AgentError(f"{path.name}: the id must be the file name, in lower case with hyphens")
        writes = role["authority"]["write"] != "none"
        if not writes and {"Write", "Edit"} & set(role["tools"]):
            raise AgentError(f"{path.name}: a role without write authority lists a write tool")
        text = (root / AGENTS_REL / f"{role['subagent_type']}.md").read_text(encoding="utf-8")
        front = re.match(r"---\n.*?\n---\n(.*)", text, re.S)
        if front is None:
            raise AgentError(f"{role['subagent_type']}.md has no front matter")
        body = front.group(1).strip().replace("the installed copy: `~/.claude/", "in this repository: `.claude/")
        body = body.replace("~/.claude/skills/", ".claude/skills/")
        out.append({"name": name, "source": f"{role['subagent_type']}.md", "summary": _ON_MODEL.sub("", role["summary"]),
                    "acceptance": role["acceptance"], "effort": role["effort"], "tier": role["tier"]["default"],
                    "tools": role["tools"], "writes": writes, "body": body})
    if not out:
        raise AgentError("no role to project")
    return out


def instructions(role: dict, limit: str) -> str:
    lines = [
        f"You are the role `{role['name']}` of the AI Memory Vault. `AGENTS.md` applies to you in full.",
        "`Read`, `Grep`, `Glob`, `Bash`, `Edit` and `Write` below mean your own tools for reading, searching, running",
        "commands and editing. You start no agent of your own.",
    ]
    if not role["writes"]:
        lines.append(limit)
    return "\n".join([*lines, "", role["body"], "", f"Done when: {role['acceptance']}", ""])


def codex_file(role: dict, model: str) -> str:
    text = instructions(role, "You change no file. Your sandbox is read-only: a check that has to write (a cache, a "
                              "receipt) needs the owner's\napproval; without it, report the check as not run.")
    if "'''" in text:
        raise AgentError(f"{role['name']}: the instructions contain ''' and cannot stand in a TOML literal")
    lines = [
        f"# {MARKER} from {ROLES_REL.as_posix()}/{role['name']}.json and {AGENTS_REL.as_posix()}/{role['source']}",
        f"name = {json.dumps(role['name'])}",
        f"description = {json.dumps(role['summary'], ensure_ascii=False)}",
        f"model = {json.dumps(model)}",
        f"model_reasoning_effort = {json.dumps(role['effort'])}",
    ]
    if not role["writes"]:
        lines.append('sandbox_mode = "read-only"')
    return "\n".join(lines) + f"\ndeveloper_instructions = '''\n{text}'''\n"


def gemini_file(role: dict, model: str) -> str:
    tools = [native for tool in role["tools"] for native in GEMINI_TOOLS[tool]]
    return "\n".join([
        "---",
        f"# {MARKER} from {ROLES_REL.as_posix()}/{role['name']}.json and {AGENTS_REL.as_posix()}/{role['source']}",
        f"name: {role['name']}",
        f"description: {json.dumps(role['summary'], ensure_ascii=False)}",
        f"model: {model}",
        "tools:",
        *(f"  - {tool}" for tool in tools),
        "---",
        "",
        instructions(role, "You change no file, and you do not use the shell tool to change one."),
    ])


def render(root: Path) -> dict[Path, str]:
    """{relative path: text} of every file this script owns."""
    runtimes = json.loads((root / CATALOGUE_REL).read_text(encoding="utf-8"))["runtimes"]
    out = {}
    for role in load_roles(root):
        for runtime, folder, suffix, build in (("codex", ".codex", ".toml", codex_file),
                                               ("gemini_cli", ".gemini", ".md", gemini_file)):
            model = runtimes[runtime]["tier_map"][role["tier"]]
            if model not in runtimes[runtime]["native_models"]:
                raise AgentError(f"{runtime}: {model} is not in native_models")
            out[Path(folder, "agents", role["name"] + suffix)] = build(role, model)
    return out


def survey(root: Path, wanted: dict[Path, str]) -> tuple[list[Path], list[Path], list[Path]]:
    """(missing or stale, files of somebody else in the way, generated files no role asks for any more)."""
    stale, foreign, left = [], [], []
    for rel, text in wanted.items():
        path = root / rel
        if path.is_symlink() or (path.exists() and not path.is_file()):
            foreign.append(rel)
        elif not path.exists():
            stale.append(rel)
        elif (found := path.read_bytes().decode("utf-8", "replace").replace("\r\n", "\n")) != text:
            (stale if MARKER in found else foreign).append(rel)
    for folder in sorted({rel.parent for rel in wanted}):
        for path in sorted((root / folder).glob("*")):
            rel = path.relative_to(root)
            if rel not in wanted and path.is_file() and MARKER in path.read_text(encoding="utf-8", errors="replace"):
                left.append(rel)
    return stale, foreign, left


def main(argv=None) -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--check", action="store_true", help="write nothing, exit 1 on drift")
    parser.add_argument("--root", type=Path, default=ROOT, help="repository to work on")
    options = parser.parse_args(argv)
    try:
        wanted = render(options.root)
    except (AgentError, KeyError, OSError, ValueError) as exc:
        print(f"native agents: {type(exc).__name__}: {exc}", file=sys.stderr)
        return EXIT_USAGE
    stale, foreign, left = survey(options.root, wanted)
    for rel in foreign:
        print(f"CONFLICT  {rel.as_posix()} was not written by this script")
    for rel in left:
        print(f"LEFT OVER {rel.as_posix()}: no role asks for it any more, delete it")
    if foreign:
        return EXIT_CONFLICT
    for rel in stale:
        print(f"{'STALE    ' if options.check else 'WRITTEN  '} {rel.as_posix()}")
        if not options.check:
            (options.root / rel).parent.mkdir(parents=True, exist_ok=True)
            (options.root / rel).write_bytes(wanted[rel].encode("utf-8"))
    print(f"native agents: {len(wanted)} files, {len(stale)} {'stale' if options.check else 'written'}, {len(left)} left over")
    return EXIT_PROBLEM if left or (options.check and stale) else EXIT_OK


if __name__ == "__main__":
    raise SystemExit(main())
