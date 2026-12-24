#!/usr/bin/env python3
"""Registry doctor: asserts that skill folders, capabilities.json, route sidecars and MCP config agree.

    python registry_doctor.py [--skill-dir <prompt-director>] [--repo-root <vault>] [--home [<dir>]] [--strict-route-meta]

Stdlib only, read-only. Exit 0 = clean (warnings may still print), 1 = at least one mismatch, with a list.

Checks (E = error, W = warning):
  E duplicate registry id; E registry does not parse; E capabilities.json stale versus its overrides.
  E skill folder (<repo>/.claude/skills/*/SKILL.md, plus <home>/.claude/skills with --home) that has neither a
    registry entry nor an entry in capabilities.overrides.json "exclude" (excluded = documented, intentional; cost-router
    is excluded on purpose: it speaks through its own hook line and a test pins that it is never a candidate).
  A home-only skill is accepted when the local registry cache lists it. E a name that is both excluded and listed; E registry skill entry with no folder in repo or home (needs --home,
    because user-scope skills live only there).
  W/E route sidecar: a skill folder in the repo without cost-router/registry_src/skills/<name>/route.meta.json is a
    WARNING by default (documented default: no sidecar = cost-router does not route the skill by text; the
    prompt-director registry still lists it), unless cost-router/registry_src/not_routed.json names it with a reason
    (then it is information). --strict-route-meta makes it an error. A sidecar without a folder is an error.
  E mcp:* entry with no configured server, only with --home (reads names from ~/.claude.json incl. claudeAiMcpEverConnected and the repo .mcp.json;
    never values). claude.ai connectors are matched by name ("claude.ai Figma" -> figma). Report-only for local config.
  I .agents/skills holds vendored library skills (hundreds): counted, never required in the registry.
"""
from __future__ import annotations

import argparse
import json
import re
import sys
from pathlib import Path

SKILL_DIR = Path(__file__).resolve().parent.parent


def _skill_folders(root: Path) -> set[str]:
    out = set()
    if root.is_dir():
        for d in root.iterdir():
            if d.is_dir() and not d.name.startswith((".", "_")) and (d / "SKILL.md").is_file():
                out.add(d.name)
    return out


def _norm(name: str) -> str:
    name = name.lower()
    name = re.sub(r"^(plugin:[^:]+:|claude\.ai\s+)", "", name)
    return re.sub(r"[^a-z0-9]+", "-", name).strip("-")


def configured_mcp_names(repo_root: Path | None, home: Path | None) -> set[str]:
    """Server NAMES only (never commands, args, env or headers) from ~/.claude.json and the repo .mcp.json."""
    names: set[str] = set()
    files = []
    if repo_root:
        files.append(repo_root / ".mcp.json")
    if home:
        files += [home / ".claude.json", home / ".claude" / "settings.json"]
    for f in files:
        try:
            doc = json.loads(f.read_text(encoding="utf-8"))
        except (OSError, ValueError):
            continue
        stack = [doc]
        while stack:
            cur = stack.pop()
            if isinstance(cur, dict):
                servers = cur.get("mcpServers")
                if isinstance(servers, dict):
                    names.update(_norm(k) for k in servers)
                ever = cur.get("claudeAiMcpEverConnected")  # claude.ai connectors: a list of names
                if isinstance(ever, list):
                    names.update(_norm(x) for x in ever if isinstance(x, str))
                stack.extend(v for v in cur.values() if isinstance(v, (dict, list)))
            elif isinstance(cur, list):
                stack.extend(v for v in cur if isinstance(v, (dict, list)))
    return names


def diagnose(skill_dir: Path, repo_root: Path, home: Path | None = None, strict_route_meta: bool = False,
             mcp_names: set[str] | None = None) -> tuple[list[str], list[str], list[str]]:
    """(errors, warnings, info). Pure: only reads files."""
    errors: list[str] = []
    warnings: list[str] = []
    info: list[str] = []
    reg_path = skill_dir / "capabilities.json"
    try:
        doc = json.loads(reg_path.read_text(encoding="utf-8"))
        entries = doc["entries"]
        assert isinstance(entries, list)
    except (OSError, ValueError, KeyError, AssertionError) as exc:
        return [f"capabilities.json does not parse as a registry: {exc}"], [], []
    try:
        ov = json.loads((skill_dir / "capabilities.overrides.json").read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        return [f"capabilities.overrides.json unreadable: {exc}"], [], []
    exclude = set(ov.get("exclude") or [])

    ids: list[str] = [str(e.get("id")) for e in entries]
    cache_ids: set[str] = set()
    if home:  # skills that only exist on the owner's PC are covered by the local cache (lib/local_registry.py)
        try:
            cache = json.loads((home / ".claude" / "prompt-director.capabilities.json").read_text(encoding="utf-8"))
            cache_ids = {str(e.get("id")) for e in cache.get("entries", [])}
        except (OSError, ValueError):
            info.append("no local registry cache found; user-scope skills are checked against the shipped registry only")
    seen: set[str] = set()
    for i in ids:
        if i in seen:
            errors.append(f"duplicate registry entry: {i}")
        seen.add(i)

    sys.path.insert(0, str(Path(__file__).resolve().parent))
    import build_capabilities as bc  # noqa: E402
    stale = bc.check(skill_dir)
    if stale:
        errors.append(f"registry freshness: {stale}")

    repo_skills_dir = repo_root / ".claude" / "skills"
    repo_skills = _skill_folders(repo_skills_dir)
    home_skills = _skill_folders(home / ".claude" / "skills") if home else set()
    for name in sorted(repo_skills | home_skills):
        where = "repo" if name in repo_skills else "home"
        if name in exclude:
            if f"skill:{name}" in seen:
                errors.append(f"skill {name} is both excluded and listed in the registry")
            continue
        if f"skill:{name}" not in seen and not (where == "home" and f"skill:{name}" in cache_ids):
            errors.append(f"skill folder without a registry entry ({where}): {name}")
    for ident in sorted(seen):
        kind, _, name = ident.partition(":")
        if kind == "skill" and home and name not in repo_skills | home_skills:
            errors.append(f"registry entry without a skill folder in repo or home: {ident}")
    if "cost-router" in repo_skills | home_skills and "cost-router" not in exclude and "skill:cost-router" not in seen:
        errors.append("cost-router is neither listed nor excluded")  # unreachable via the loop above, kept explicit
    info.append(f"documented exclusions: {', '.join(sorted(exclude)) or 'none'}")

    meta_root = repo_skills_dir / "cost-router" / "registry_src" / "skills"
    sidecars = {d.name for d in meta_root.iterdir() if (d / "route.meta.json").is_file()} if meta_root.is_dir() else set()
    # a sidecar may belong to a user-scope skill (e.g. agent-bridge): it is orphaned only if home was checked too
    for name in sorted(sidecars - repo_skills - home_skills if home else set()):
        errors.append(f"route.meta.json without a skill folder: {name}")
    try:
        not_routed = json.loads((meta_root.parent / "not_routed.json").read_text(encoding="utf-8"))["skills"]
        not_routed = {k for k, why in not_routed.items() if isinstance(why, str) and why.strip()}
    except (OSError, ValueError, KeyError, AttributeError):
        not_routed = set()
    if not_routed & repo_skills:
        info.append(f"not routed by text, with a reason: {', '.join(sorted(not_routed & repo_skills))}")
    missing_meta = sorted(repo_skills - sidecars - not_routed)
    for name in missing_meta:
        (errors if strict_route_meta else warnings).append(f"skill without route.meta.json (cost-router does not route it by text): {name}")

    agents_dir = repo_root / ".agents" / "skills"
    if agents_dir.is_dir():
        info.append(f".agents/skills: {len(_skill_folders(agents_dir))} vendored library skills (not registry material)")

    if home:
        names = mcp_names if mcp_names is not None else configured_mcp_names(repo_root, home)
        for ident in sorted(seen):
            kind, _, name = ident.partition(":")
            if kind == "mcp" and not any(_norm(name) in n for n in names):
                errors.append(f"mcp entry without a configured server: {ident}")
    return errors, warnings, info


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--skill-dir", type=Path, default=SKILL_DIR)
    ap.add_argument("--repo-root", type=Path)
    ap.add_argument("--home", nargs="?", const=Path.home(), type=Path, help="also check ~/.claude/skills and MCP config")
    ap.add_argument("--strict-route-meta", action="store_true")
    a = ap.parse_args(argv)
    root = a.repo_root or a.skill_dir.parents[2]
    errors, warnings, info = diagnose(a.skill_dir, root, a.home, a.strict_route_meta)
    for m in info:
        print(f"info: {m}")
    for m in warnings:
        print(f"warn: {m}")
    for m in errors:
        print(f"ERROR: {m}")
    print(f"registry doctor: {len(errors)} error(s), {len(warnings)} warning(s)")
    return 1 if errors else 0


if __name__ == "__main__":
    raise SystemExit(main())
