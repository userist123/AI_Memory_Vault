#!/usr/bin/env python3
"""Install the owner's skills for one AI program on this computer and check them.

  install_skills.py                  what each program has now; writes nothing
  install_skills.py codex            the plan for one program; writes nothing
  install_skills.py codex --apply    carry the plan out, check it and say what is left for you

Programs: claude, codex, gemini, antigravity. The work is done by skill_manifest.py (the skills as they are in
the last commit: an edit that is not committed is not installed) and build_provider_skills.py (cost-router with that
program's own model names, from the files as they are now). Only that program's skills folder is written, never
through a link; a file it replaces is kept under ~/.claude/backups, nothing is deleted and no setting is changed:
commands that change settings are printed for you.

Exit codes: 0 in order, 1 something is refused or still not in place, 2 wrong usage, no Git history or a write
that failed (what was written before it, and where the old files are, is printed).
"""
from __future__ import annotations

import argparse
import datetime
import importlib.util
import json
import os
import re
import shutil
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import build_provider_skills as bps  # noqa: E402
import skill_manifest as sm  # noqa: E402

ROOT = Path(__file__).resolve().parents[2]
GUIDE = "10_DOCUMENTATION/procedures/INSTALL_FOR_AGENTS.md"
SERVER = "03_IMPLEMENTATION/packages/interfaces/memory_mcp_server.py"
OWN_INSTALLER = ".claude/skills/cost-router/install.py"
PACKAGER = "30_SCRIPTS/skills/build_provider_skills.py"
OWN = "cost-router"  # Claude Code: its own installer; the others: a package of build_provider_skills.py
IN_PLACE = ("identical", "eol-only", "extra-local-file", "junction")

# name: (title, runtime of the cost-router package, command, settings folder under the home directory)
PROGRAMS = {
    "claude": ("Claude Code", None, "claude", ".claude"),
    "codex": ("Codex", "codex", "codex", ".codex"),
    "gemini": ("Gemini CLI", "gemini_cli", "gemini", ".gemini"),
    "antigravity": ("Antigravity", "antigravity", "agy", ".gemini/config"),
}
CONNECT = {
    "claude": "claude mcp add --scope user vault-memory -- {server} --principal cloud_cli.claude_code",
    "codex": "codex mcp add vault-memory -- {server} --principal cloud_cli.codex",
    "gemini": "gemini mcp add -s user vault-memory {server} --principal cloud_cli.gemini_cli",
    "antigravity": "agy mcp add vault-memory -- {server} --principal cloud_cli.antigravity",
}
GLOBAL_FILE = {"codex": "~/.codex/AGENTS.md", "gemini": "~/.gemini/GEMINI.md", "antigravity": "~/.gemini/GEMINI.md"}


def quoted(path) -> str:
    text = str(path).replace("\\", "/")
    return f'"{text}"' if re.search(r"[^\w/.:-]", text) else text


def interpreter() -> str:
    """The Python that runs this script as the first word of a command: its short name when a shell finds the
    same one. Links are not followed: a virtual environment's Python is often a link to one without its packages."""
    for name in ("python", "python3"):
        found = shutil.which(name)
        if found and os.path.normcase(os.path.abspath(found)) == os.path.normcase(sys.executable):
            return name
    path = quoted(sys.executable)
    return f"& {path}" if os.name == "nt" and path.startswith('"') else path  # PowerShell needs the &


def missing_packages() -> list[str]:
    """What the memory server still needs from pip, at the versions the repository is tested with."""
    pins = dict(re.findall(r"^(mcp|pyyaml)==(\S+)", (ROOT / "requirements-memory-v6.txt").read_text(encoding="utf-8"), re.M))
    return [f"{package}=={pins[package]}" for package, module in (("mcp", "mcp"), ("pyyaml", "yaml"))
            if importlib.util.find_spec(module) is None]


def folder_of(program: str) -> Path:
    paths = json.loads(sm.DEFAULT_TARGETS_FILE.read_text(encoding="utf-8"))["paths"]
    return Path(paths[program].format(home=Path.home()))


def is_here(program: str) -> bool:
    _, _, command, settings = PROGRAMS[program]
    return shutil.which(command) is not None or (Path.home() / settings).is_dir()


def look(manifest: dict, program: str) -> tuple[list[str], dict[str, str]]:
    """(skills in place, {other skill: what is wrong with it})."""
    good, bad = [], {}
    for row in sm.verify(manifest, Path.home(), program)["results"]:
        name, status = row["skill"], row["status"]
        if name == OWN and program == "claude":
            if (folder_of(program) / OWN / "SKILL.md").is_file():  # it follows its own release, not the last commit
                good.append(name)
            else:
                bad[name] = "missing"
        elif name == OWN and status != "missing":
            lines: list[str] = []
            if bps.verify(PROGRAMS[program][1], folder_of(program), log=lines.append) == bps.EXIT_OK:
                good.append(name)
            else:
                bad[name] = "; ".join(line[8:] for line in lines if line.startswith("PROBLEM "))
        elif status in IN_PLACE:
            good.append(name)
        else:
            bad[name] = status
    return good, bad


def work(manifest: dict, program: str, apply: bool, log) -> bool:
    """Print the plan of one program, or carry it out. False when something was refused."""
    home, runtime = Path.home(), PROGRAMS[program][1]
    plan, refused, _ = sm.plan_repair(manifest, home, program)
    plan = [item for item in plan if (program, item["skill"]) != ("claude", OWN)]
    refused = [item for item in refused if (program, item["skill"]) != ("claude", OWN)]
    skills: dict[str, list[dict]] = {}
    for item in plan:
        skills.setdefault(item["skill"], []).append(item)
    for name, items in skills.items():
        old = [i["file"] for i in items if i["action"] == "replace"]
        log(f"  {name}: {len(items)} file(s)" + (f", replaces {', '.join(old)}" if old else ""))
    for item in refused:
        log(f"  {item['skill']}: REFUSED, {item['reason']}")
    if apply and plan:
        stamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
        _, backup = sm.apply_repair(manifest, ROOT, home, plan, stamp)
        if backup:
            log(f"  the replaced files are kept in {backup}")
    if not runtime:
        return not refused
    folder = folder_of(program)
    try:  # the other skills were checked the same way: nothing is written through a link or in place of a file
        sm._check_links_below(home, [*sm._root_parts(folder, home), OWN])
    except sm.ManifestError as exc:
        log(f"  {OWN}: REFUSED, {exc}")
        return False
    lines: list[str] = []
    code = bps.install(runtime, folder, apply=apply, log=lines.append)
    writes = sum(line.startswith(("create ", "upgrade ")) for line in lines)
    if code == bps.EXIT_OK:
        if writes:
            log(f"  {OWN}: {writes} file(s)")
        return not refused
    for line in lines:
        if not line.startswith(("create ", "upgrade ", "unchanged ")):
            log(f"  {OWN}: {line.strip()}")
    if any("--force" in line for line in lines):
        log(f"  {OWN}: only if the owner agrees to replace the edited files: {interpreter()} {quoted(ROOT / PACKAGER)}"
            f" install --runtime {runtime} --dest {quoted(folder)} --apply --force")
    return False


def by_reason(bad: dict[str, str]) -> list[str]:
    groups: dict[str, list[str]] = {}
    for name, why in bad.items():
        groups.setdefault(why, []).append(name)
    return [f"  {why}: {', '.join(names)}" for why, names in groups.items()]


def left_for_you(program: str, log) -> None:
    title, python = PROGRAMS[program][0], interpreter()
    server = f"{quoted(sys.executable)} {quoted(ROOT / SERVER)}"
    steps = []
    if program == "claude":
        steps.append(["cost-router, its hooks and helper agents have their own installer. It registers hooks in your Claude "
                      "Code settings, so start it yourself:", f"{python} {quoted(ROOT / OWN_INSTALLER)}"])
    connect = [f"{python} {quoted(ROOT / 'cognitive_core/recall_cli.py')} --init-secret",
               CONNECT[program].format(server=server)]
    if missing_packages():
        connect.insert(0, f"{python} -m pip install {' '.join(missing_packages())}")
    steps.append(["Connect the router and the memory for every folder, once:", *connect])
    if program in GLOBAL_FILE:
        steps.append([f"Add the \"Block for every folder\" of {GUIDE} to {GLOBAL_FILE[program]}, so that {title} "
                      "uses them outside this repository too."])
    steps.append([f"Start {title} again; a running session does not see new skills."])
    log("Left for you:" + (" (commands for PowerShell; in Git Bash leave out the \"& \" at the start)"
                           if python.startswith("& ") else ""))
    for number, (text, *commands) in enumerate(steps, 1):
        log(f"  {number}. {text}")
        for command in commands:
            log(f"     {command}")


def main(argv=None, log=print) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("program", nargs="?", choices=PROGRAMS, help="without it: what each program has now")
    ap.add_argument("--apply", action="store_true", help="write the files; without it only the plan is shown")
    a = ap.parse_args(argv)
    if a.apply and not a.program:
        ap.error("--apply needs the name of one program")
    try:
        manifest = sm.build_manifest(ROOT, "HEAD", sm.DEFAULT_TARGETS_FILE)
        if not a.program:
            for program, (title, *_) in PROGRAMS.items():
                if not is_here(program):
                    log(f"{program:12} {title}: not on this computer")
                    continue
                good, bad = look(manifest, program)
                log(f"{program:12} {title}: {len(good)} of {len(good) + len(bad)} skills in place in {folder_of(program)}")
                for line in by_reason(bad):
                    log(f"{'':11}{line}")
            return 0
        log(f"{PROGRAMS[a.program][0]}, {folder_of(a.program)}:")
        fine = work(manifest, a.program, a.apply, log)
        if not a.apply:
            log("Nothing written. Add --apply to do it.")
            return 0 if fine else 1
        good, bad = look(manifest, a.program)
        log("\n".join([f"{len(good)} of {len(good) + len(bad)} skills in place.", *by_reason(bad)]))
        left_for_you(a.program, log)
        waits_for_owner = {OWN} if a.program == "claude" else set()
        return 0 if fine and not set(bad) - waits_for_owner else 1
    except sm.ApplyFailed as exc:
        log(f"install_skills: {exc}")
        log(f"{len(exc.done)} file(s) were written before that; run it again to finish."
            + (f" The replaced ones are kept in {exc.backup_dir}" if exc.backup_dir else ""))
        return 2
    except (sm.ManifestError, bps.PackageError, OSError, ValueError, KeyError) as exc:
        log(f"install_skills: {exc}")
        return 2


if __name__ == "__main__":
    for stream in (sys.stdout, sys.stderr):  # redirected on Windows they refuse a folder such as "Ștefan"
        stream.reconfigure(encoding="utf-8", errors="replace")
    raise SystemExit(main())
