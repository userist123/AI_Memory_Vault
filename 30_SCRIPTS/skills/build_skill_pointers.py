#!/usr/bin/env python3
"""Project the owner's Claude skills into `.agents/skills`, where the other runtimes look.

A pointer is not a copy: it carries the name, the trigger description, the path of the source of
truth, what Claude's tool names mean elsewhere and what is missing there. `skill_targets.json` lists
the projected skills (`pointers`, each with what it needs) and the others (`no_pointer`, with a reason).

Commands (stdlib only, no network):
  build_skill_pointers.py            write missing and stale pointers and `.agents/skills.json`
  build_skill_pointers.py --check    write nothing; exit 1 if one is missing, stale or left over

`.agents/skills.json` hides from Antigravity every skill folder that is not the owner's: not in a list of
`skill_targets.json` and not named as reviewed in `04_CONFIG/vault_domains.yaml`.

Only owner skills are projected. A destination this script did not write (other files, an import, a
link) or another skill with the name of an owner skill, projected or not, stops the whole run before
anything is written (exit 3). So does an owner skill that is in neither list (exit 2). Nothing is ever
deleted.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import build_provider_skills as bps  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
TARGETS_REL = Path("30_SCRIPTS", "skills", "skill_targets.json")
DOMAINS_REL = Path("04_CONFIG", "vault_domains.yaml")
MANIFEST_REL = Path(".agents", "skills.json")
MARKER = "generated-by: 30_SCRIPTS/skills/build_skill_pointers.py"
MAX_DESCRIPTION = 1024  # the limit of the shared skill format; longer ones are dropped by some clients
_NAME = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")

EXIT_OK, EXIT_PROBLEM, EXIT_USAGE, EXIT_CONFLICT = 0, 1, 2, 3

TOOL_NAMES = (
    ("Skill tool, `/name`", "open that skill's SKILL.md and follow it"),
    ("`Read`, `Grep`, `Glob`", "your file reading and search tools"),
    ("`Write`, `Edit`", "your file editing or patch tool"),
    ("`Bash`, `PowerShell`", "your shell tool"),
    ("`Agent` or `Task` tool, subagent", "your helper agent tool, when you have one"),
    ("`WebSearch`, `WebFetch`", "your web tools"),
    ("`AskUserQuestion`", "ask the owner in the chat"),
    ("`TodoWrite`, `TaskCreate`", "your plan or to-do list"),
    ("`mcp__server__tool`, `ToolSearch`", "that tool of the MCP server `server`, if it is connected"),
)

NOT_HERE = (
    "Claude Code hooks do not run from this pointer: what a hook would do there, do by instruction.",
    "Claude subagent names (`vault-worker`, `vault-reviewer`, `Explore`) and model names (`opus`, `sonnet`, "
    "`haiku`, `fable`) are not yours: use your own helper agent and model tiers. Without a helper agent, "
    "do the step yourself and say it had no independent review.",
)


class PointerError(ValueError):
    pass


def field_of(front: str, key: str) -> str:
    """One text field of a frontmatter block as YAML reads it: plain, quoted or block scalar, over
    one or more lines, without a trailing ` # comment`; empty when it is not there."""
    lines = front.splitlines()
    start = next((i for i, line in enumerate(lines) if line.startswith(f"{key}:")), None)
    if start is None:
        return ""
    parts = [lines[start][len(key) + 1:].strip()]
    for more in lines[start + 1:]:
        if more.strip() and not more.startswith((" ", "\t")):
            break
        parts.append(more.strip())
    text = "\n".join(parts)
    if text[:1] in (">", "|"):
        text = " ".join(parts[1:])
    elif text[:1] == '"':
        text = json.JSONDecoder(strict=False).raw_decode(text)[0]
    elif quoted := re.match(r"'((?:[^']|'')*)'", text):
        text = quoted.group(1).replace("''", "'")
    else:
        text = re.sub(r"(?:^|(?<=\s))#.*", "", text)
    return " ".join(text.split())


def description_of(front: str) -> str:
    return field_of(front, "description")


def shorten(text: str, limit: int = MAX_DESCRIPTION) -> str:
    if len(text) <= limit:
        return text
    head = text[:limit]
    cut = head.rfind(". ")
    if cut > limit // 2:
        return head[:cut + 1]
    return head[:limit - 4].rsplit(" ", 1)[0] + " ..."


def render(name: str, source: Path, needs: list[str]) -> str:
    raw = source.read_bytes().replace(b"\r\n", b"\n")
    front = bps._FRONT.match(raw.decode("utf-8-sig"))
    description = description_of(front.group(1)) if front else ""
    if not description:
        raise PointerError(f"{name}: the source has no frontmatter description")
    if bps.skill_name_of(source) != name:
        raise PointerError(f"{name}: the source declares another name")
    lines = [
        "---",
        f"name: {name}",
        f"description: {json.dumps(shorten(description), ensure_ascii=False)}",
        "---",
        "",
        f"<!-- {MARKER}; do not edit. source-sha256: {hashlib.sha256(raw).hexdigest()} -->",
        "",
        f"# {name} (pointer)",
        "",
        f"Source of truth: `.claude/skills/{name}/SKILL.md`, read it before acting. This file only points to it.",
        "",
        "Paths are relative to the repository root, and the files that skill mentions (references, scripts, data)",
        f"are under `.claude/skills/{name}/`. If the source is not there, say the skill is unavailable instead of",
        "working from this summary.",
        "",
        "## Tool names used in that file",
        "",
        "| It says | Here |",
        "|---|---|",
        *(f"| {theirs} | {ours} |" for theirs, ours in TOOL_NAMES),
        "",
        "## Not available on this runtime",
        "",
        *(f"- {item}" for item in (*NOT_HERE, *needs)),
        "",
    ]
    return "\n".join(lines)


def reviewed_skills(root: Path) -> set[str]:
    """Folders of the skills written in this vault (domain `skills.reviewed`), read without a YAML library.

    Only the form the file has is read (one double-quoted path per line). Anything else stops the run: a path
    that is not understood would hide the owner's skill."""
    rel = DOMAINS_REL.as_posix()
    if not (root / DOMAINS_REL).is_file():
        raise PointerError(f"{rel}: missing, so the reviewed skills are unknown")
    lines = [line.rstrip() for line in (root / DOMAINS_REL).read_text(encoding="utf-8").splitlines()]
    lines = [line for line in lines if line and not line.lstrip().startswith("#")]
    if "  skills.reviewed:" not in lines:
        raise PointerError(f"{rel}: no domain skills.reviewed")
    block = lines[lines.index("  skills.reviewed:") + 1:]
    end = next((i for i, line in enumerate(block) if not line.startswith("    ")), len(block))
    block, rest = block[:end], block[end:]
    if (rest and not re.match(r"(?: {2})?[\w.]+:", rest[0])) or "    roots:" not in block:
        raise PointerError(f"{rel}: skills.reviewed is not in the expected form")
    found = set()
    for line in block[block.index("    roots:") + 1:]:
        if re.match(r" {4}\w+:", line):
            break  # the next key of the domain
        item = re.fullmatch(r' {4,}- "\.agents/skills/([^/"]+)/SKILL\.md"(?: +#.*)?', line)
        if not item:
            raise PointerError(f"{rel}: skills.reviewed holds a line this script cannot read: {line.strip()!r}")
        found.add(item.group(1))
    if not found:
        raise PointerError(f"{rel}: skills.reviewed names no skill")
    return found


def _plan_manifest(root: Path, keep: set[str], write: dict, stale: list, conflicts: list) -> None:
    """The exclude list of `.agents/skills.json`; a file with anything else in it is somebody else's."""
    agents, target, rel = root / ".agents" / "skills", root / MANIFEST_REL, MANIFEST_REL.as_posix()
    linked = [p for p in (root / ".agents", agents, target) if bps.is_link(p)]
    if linked:
        conflicts.append(f"{rel}: {linked[0].name} is a link; nothing is written through a link")
        return
    current = target.read_bytes().replace(b"\r\n", b"\n") if target.exists() else None
    if current is not None:
        try:
            old = json.loads(current)
        except ValueError:
            old = None
        if not isinstance(old, dict) or set(old) != {"exclude"}:
            conflicts.append(f"{rel}: holds something this script did not write")
            return
    if conflicts:  # nothing is written; the conflict is the thing to report
        return
    others = [p.name for p in agents.glob("*") if p.name not in keep
              and ((p / "SKILL.md").is_file() or any(p.glob("*/SKILL.md")))]
    # the domain file is needed only where there is something that could be hidden
    excluded = sorted(set(others) - reviewed_skills(root)) if others else []
    if current is None and not excluded:
        return
    wanted = (json.dumps({"exclude": excluded}, indent=1) + "\n").encode("utf-8")
    if current != wanted:
        stale.append(f"{'missing' if current is None else 'stale'} {rel}")
        write[target] = wanted


def _plan(root: Path) -> tuple[dict[Path, bytes], list[str], list[str]]:
    """(files to write, what --check reports, conflicts that stop the run)."""
    config = json.loads((root / TARGETS_REL).read_text(encoding="utf-8"))
    pointers, unprojected = config["pointers"], config["no_pointer"]
    agents = root / ".agents" / "skills"
    write: dict[Path, bytes] = {}
    stale: list[str] = []
    conflicts: list[str] = []
    for name in sorted(pointers):
        if not _NAME.fullmatch(name):
            raise PointerError(f"not a skill name: {name!r}")
    for md in sorted((root / ".claude" / "skills").glob("*/SKILL.md")):
        if md.parent.name not in pointers and md.parent.name not in unprojected:
            raise PointerError(f"{md.parent.name}: in neither list of {TARGETS_REL.as_posix()} (pointers, no_pointer)")

    declared: dict[str, list[Path]] = {}
    for found, paths in bps.scan_skill_names([agents, root / ".codex" / "skills"]).items():
        declared.setdefault(found.casefold(), []).extend(paths)

    for name in sorted(unprojected):
        for other in declared.get(name.casefold(), []):
            if other == (agents / name).resolve() and MARKER.encode() in (other / "SKILL.md").read_bytes():
                continue  # our own pointer from before; reported as left over below
            conflicts.append(f"{os.path.relpath(other, root)}: takes the name of the owner skill {name!r}")

    for name, needs in sorted(pointers.items()):
        folder, target = agents / name, agents / name / "SKILL.md"
        rel = f".agents/skills/{name}"
        linked = [p for p in (root / ".agents", agents, folder, target) if bps.is_link(p)]
        if linked:
            conflicts.append(f"{rel}: {linked[0].name} is a link; nothing is written through a link")
            continue
        for other in declared.get(name.casefold(), []):
            if other != folder.resolve():
                conflicts.append(f"{rel}: another skill is also called {name!r}: {os.path.relpath(other, root)}")
        current = None
        if folder.exists():
            extra = sorted(p.name for p in folder.iterdir() if p.name != "SKILL.md") if folder.is_dir() else [name]
            if extra:
                conflicts.append(f"{rel}: holds files this script did not write: {', '.join(extra)}")
                continue
            if target.exists():
                current = target.read_bytes()
                if MARKER.encode() not in current:
                    conflicts.append(f"{rel}: holds a different skill (not written by this script)")
                    continue
        wanted = render(name, root / ".claude" / "skills" / name / "SKILL.md", needs).encode("utf-8")
        if current is None:
            stale.append(f"missing {rel}/SKILL.md")
        elif current.replace(b"\r\n", b"\n") != wanted:
            stale.append(f"stale {rel}/SKILL.md")
        else:
            continue
        write[target] = wanted

    for md in sorted(agents.glob("*/SKILL.md")):
        if md.parent.name not in pointers and MARKER.encode() in md.read_bytes():
            stale.append(f"left over .agents/skills/{md.parent.name}/SKILL.md (no longer projected: remove it by hand)")
    ours = {*pointers, *unprojected, *(n for names in config.get("installs", {}).values() for n in names)}
    _plan_manifest(root, ours, write, stale, conflicts)
    return write, stale, conflicts


def main(argv=None, log=print) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--check", action="store_true", help="write nothing; fail on a missing or stale pointer")
    ap.add_argument("--root", default=str(ROOT), help="vault root (default: the one that holds this script)")
    a = ap.parse_args(argv)
    try:
        write, stale, conflicts = _plan(Path(a.root).resolve())
    except (OSError, ValueError, KeyError) as exc:
        log(f"build_skill_pointers: {exc}")
        return EXIT_USAGE
    for line in conflicts:
        log(f"CONFLICT {line}")
    if conflicts:
        log("Nothing written.")
        return EXIT_CONFLICT
    if a.check:
        for line in stale:
            log(line)
        return EXIT_PROBLEM if stale else EXIT_OK
    for target, content in write.items():
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(content)
    for line in stale:
        log(line if line.startswith("left over") else "wrote " + line.split(" ", 1)[1])
    return EXIT_OK


if __name__ == "__main__":
    raise SystemExit(main())
