#!/usr/bin/env python3
"""Validate the orchestrator agent set. Exit code 0 = ok, 1 = failures.

Checks: the 12 agent files, frontmatter keys (only name, description, tools, model), tool values, the model
of each role (opus for review, security and architecture, sonnet for the rest, never inherit; a project that
wants another model says so in scripts/agent_models.json, e.g. {"qa-engineer": "opus"}), no Agent tool, no
Edit/Write for the read-only agents, CLAUDE.md doc references, and that the project itself defines no hooks
(they come from cost-router).
It deliberately does NOT check that docs hold non-placeholder content: the template docs are
placeholders by design; that check belongs to the gates in CLAUDE.md.
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
AGENTS = ROOT / ".claude" / "agents"
REQUIRED = [
    "product-analyst", "software-architect", "ui-ux-designer", "backend-developer",
    "frontend-developer", "mobile-developer", "qa-engineer", "security-engineer",
    "devops-engineer", "release-engineer", "documentation-engineer", "code-reviewer",
]
KNOWN_TOOLS = {
    "Read", "Edit", "Write", "Grep", "Glob", "Bash", "NotebookEdit", "WebFetch", "WebSearch",
    "TodoWrite", "Agent", "Task", "BashOutput", "KillShell",
}
MODELS = {"haiku", "sonnet", "opus"}  # no "inherit": it takes whatever model the session happens to run
EXPECTED_MODEL = dict.fromkeys(REQUIRED, "sonnet")
EXPECTED_MODEL.update(dict.fromkeys(("code-reviewer", "security-engineer", "software-architect"), "opus"))
ALLOWED_KEYS = {"name", "description", "tools", "model"}
NO_WRITE = {"code-reviewer", "security-engineer"}

errors = []


def err(msg):
    errors.append(msg)


def parse(path):
    text = path.read_text(encoding="utf-8")
    m = re.match(r"---\r?\n(.*?)\r?\n---\r?\n", text, re.S)
    if not m:
        return None
    fm = {}
    for line in m.group(1).splitlines():
        if ":" in line and not line.startswith(" "):
            k, v = line.split(":", 1)
            fm[k.strip()] = v.strip()
    return fm


def apply_overrides(path):
    if not path.exists():
        return
    try:
        table = json.loads(path.read_text(encoding="utf-8-sig"))
    except ValueError as exc:
        err(f"scripts/{path.name}: invalid JSON ({exc})")
        return
    if not isinstance(table, dict):
        err(f"scripts/{path.name}: must be an object of role: model")
        return
    for role, model in table.items():
        if role in EXPECTED_MODEL and isinstance(model, str) and model in MODELS:
            EXPECTED_MODEL[role] = model
        else:
            err(f"scripts/{path.name}: {role!r}: {model!r} is not a known role with a model in {sorted(MODELS)}")


apply_overrides(ROOT / "scripts" / "agent_models.json")

found = {p.stem: p for p in AGENTS.glob("*.md")}
for name in REQUIRED:
    if name not in found:
        err(f"missing agent file: {name}.md")
for name in found:
    if name not in REQUIRED:
        err(f"unexpected agent file: {name}.md")

for name, path in sorted(found.items()):
    fm = parse(path)
    if fm is None:
        err(f"{name}: no YAML frontmatter")
        continue
    extra = sorted(set(fm) - ALLOWED_KEYS)
    if extra:
        err(f"{name}: frontmatter keys not allowed: {extra} (allowed: {sorted(ALLOWED_KEYS)})")
    if fm.get("name") != name:
        err(f"{name}: frontmatter name {fm.get('name')!r} does not match filename")
    if not fm.get("description"):
        err(f"{name}: empty description")
    tools = [t.strip() for t in fm.get("tools", "").split(",") if t.strip()]
    if not tools:
        err(f"{name}: no tools listed")
    for t in tools:
        if t not in KNOWN_TOOLS:
            err(f"{name}: unknown tool {t!r}")
    if "Agent" in tools or "Task" in tools:
        err(f"{name}: must not have the Agent tool")
    if name in NO_WRITE and ({"Edit", "Write", "NotebookEdit"} & set(tools)):
        err(f"{name}: must not have Edit/Write")
    if name in EXPECTED_MODEL and fm.get("model") != EXPECTED_MODEL[name]:
        err(f"{name}: model {fm.get('model')!r}, expected {EXPECTED_MODEL[name]!r}")

claude_md = ROOT / "CLAUDE.md"
if not claude_md.exists():
    err("CLAUDE.md missing")
else:
    refs = set(re.findall(r"docs/[A-Za-z0-9_]+\.md", claude_md.read_text(encoding="utf-8")))
    for ref in sorted(refs):
        if not (ROOT / ref).exists():
            err(f"CLAUDE.md references missing file: {ref}")

for settings_name in ("settings.json", "settings.local.json"):
    settings = ROOT / ".claude" / settings_name
    if not settings.exists():
        continue
    raw = settings.read_text(encoding="utf-8")
    try:
        data = json.loads(raw)
    except ValueError as exc:
        err(f".claude/{settings_name}: invalid JSON ({exc})")
        continue
    if (isinstance(data, dict) and "hooks" in data) or '"hooks"' in raw:
        err(f".claude/{settings_name}: defines hooks; hooks must come from the global cost-router install")

if errors:
    print("FAIL")
    for e in errors:
        print(" -", e)
    sys.exit(1)
print(f"OK: {len(found)} agents valid, CLAUDE.md references resolve, no project hooks")
