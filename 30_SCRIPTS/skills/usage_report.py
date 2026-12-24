"""Read-only usage reporter for skills, MCP servers and agent types.

Scans Claude Code transcripts (<home>/.claude/projects/**/*.jsonl) and, best effort, Codex sessions
(<home>/.codex/sessions/**/*.jsonl). From every assistant tool_use record it keeps ONLY the date, the
tool name and, for Skill the skill name, for Agent/Task the subagent_type, for mcp__<server>__<tool>
the server and tool. Prompt text, response text, other tool inputs, paths and arguments are never
stored. Stdlib only; run with `python -I`.

    python -I usage_report.py [--home DIR] [--out DIR] [--today YYYY-MM-DD]

Writes usage-<date>.json, report-<date>.md and report.md into --out (default <home>/.claude/usage/)
and deletes its own usage-<date>.json / report-<date>.md files older than 90 days there. It never disables anything.
"""
from __future__ import annotations

import argparse
import datetime as dt
import json
import os
import re
import sys
from pathlib import Path

WINDOWS = (7, 30, 90)
RETENTION_DAYS = 90
_NAME_OK = re.compile(r"^[A-Za-z0-9_][A-Za-z0-9_.:\-/]{0,99}$")  # no spaces
_TOKEN_PREFIX = re.compile(r"(?:^|[^A-Za-z0-9])(?:sk-|sk_|pk_|rk_|ghp_|gho_|ghu_|ghs_|ghr_|github_pat_|glpat-|xox[a-z]-|"
                           r"AKIA|ASIA|AIza|eyJ|ya29\.|npm_|hf_|Bearer)", re.I)
_LONG_RUN = re.compile(r"[A-Za-z0-9+/=_]{32,}")
_HEX_RUN = re.compile(r"[0-9a-fA-F]{20,}")
UNRECOGNISED = "(unrecognised)"
_DATE_OK = re.compile(r"^\d{4}-\d{2}-\d{2}")
_OWN_FILE = re.compile(r"^(?:usage-(\d{4}-\d{2}-\d{2})\.json|report-(\d{4}-\d{2}-\d{2})\.md)$")
BUILTIN_AGENTS = frozenset({"general-purpose", "Explore", "Plan", "statusline-setup", "claude-code-guide",
                            "output-style-setup", "code-reviewer"})
_CATEGORIES = ("skill", "mcp_server", "mcp_tool", "agent", "tool")


def _clean(value):
    """Return value only if it is a short plain identifier, else None."""
    if isinstance(value, str) and _NAME_OK.match(value) and not _token_shaped(value):
        return value
    return None


def _token_shaped(value: str) -> bool:
    if _TOKEN_PREFIX.search(value) or _HEX_RUN.search(value):
        return True
    return any(any(c.isdigit() for c in m) and any(c.isalpha() for c in m) for m in _LONG_RUN.findall(value))


def _norm_server(name: str) -> str:
    """Claude Code folds server names to [A-Za-z0-9_-] in tool names."""
    return re.sub(r"[^A-Za-z0-9_-]", "_", name)


def extract(tool_name, tool_input):
    """Map one tool_use to a list of (category, key) pairs. Only names are read."""
    name = _clean(tool_name)
    if not name:
        return []
    out = [("tool", name)]
    if name.startswith("mcp__"):
        parts = name.split("__", 2)
        if len(parts) == 3 and parts[1] and parts[2]:
            out.append(("mcp_server", parts[1]))
            out.append(("mcp_tool", parts[1] + "/" + parts[2]))
    elif name == "Skill" and isinstance(tool_input, dict):
        skill = _clean(tool_input.get("skill"))
        if skill:
            out.append(("skill", skill))
    elif name in ("Agent", "Task") and isinstance(tool_input, dict):
        agent = _clean(tool_input.get("subagent_type"))
        if agent:
            out.append(("agent", agent))
    return out


def _records(obj):
    """Yield (tool_use_id, tool_name, tool_input) for tool_use records of one decoded line."""
    if not isinstance(obj, dict):
        return
    msg = obj.get("message")
    if obj.get("type") == "assistant" and isinstance(msg, dict):
        content = msg.get("content")
        if isinstance(content, list):
            for part in content:
                if isinstance(part, dict) and part.get("type") == "tool_use":
                    yield part.get("id"), part.get("name"), part.get("input")
        return
    payload = obj.get("payload")  # Codex sessions, best effort
    if isinstance(payload, dict) and payload.get("type") in ("function_call", "custom_tool_call"):
        yield None, payload.get("name"), None


def _line_date(obj, fallback):
    ts = obj.get("timestamp") if isinstance(obj, dict) else None
    if isinstance(ts, str) and _DATE_OK.match(ts):
        try:
            return dt.date.fromisoformat(ts[:10])
        except ValueError:
            pass
    return fallback


def scan_file(path: Path, today: dt.date, seen: dict, noid: list) -> None:
    """Stream one jsonl file. Records with a tool_use id go into seen[id] = (timestamp, day, pairs), keeping
    the earliest timestamp across all files (resumed sessions copy history); records without id go to noid.
    Malformed lines are skipped."""
    try:
        fallback = dt.date.fromtimestamp(path.stat().st_mtime)
        fh = open(path, "r", encoding="utf-8", errors="replace")
    except OSError:
        return
    cutoff = today - dt.timedelta(days=max(WINDOWS))  # a day counts only if cutoff < day <= today
    with fh:
        for line in fh:
            if '"tool_use"' not in line and '"function_call"' not in line and '"custom_tool_call"' not in line:
                continue  # cheap prefilter, avoids decoding prompt/response lines at all
            try:
                obj = json.loads(line)
            except ValueError:
                continue
            day = _line_date(obj, fallback)
            if day <= cutoff or day > today:
                continue
            ts = obj.get("timestamp") if isinstance(obj.get("timestamp"), str) else day.isoformat()
            for tid, tool_name, tool_input in _records(obj):
                pairs = extract(tool_name, tool_input)
                if not pairs:
                    continue
                if isinstance(tid, str) and tid and len(tid) <= 200:
                    prev = seen.get(tid)
                    if prev is None or ts < prev[0]:
                        seen[tid] = (ts, day, pairs)
                else:
                    noid.append((day, pairs))


def tally(seen: dict, noid: list) -> dict:
    """counts[(category, key)] -> {date: n}"""
    counts: dict = {}
    for _ts, day, pairs in list(seen.values()) + [(None, d, p) for d, p in noid]:
        for cat, key in pairs:
            counts.setdefault((cat, key), {}).setdefault(day, 0)
            counts[(cat, key)][day] += 1
    return counts


def sanitize(counts: dict, skills: dict, servers: list, agents: set) -> dict:
    """Names not installed/configured/known are merged under one UNRECOGNISED key, never kept verbatim."""
    known_skill = set()
    for v in skills.values():
        known_skill.update(v)
    known_srv = {_norm_server(n) for n in servers}
    out: dict = {}

    def add(cat, key, days):
        slot = out.setdefault((cat, key), {})
        for d, n in days.items():
            slot[d] = slot.get(d, 0) + n

    for (cat, key), days in counts.items():
        if cat == "skill":
            ok = key in known_skill
            if not ok and ":" in key:
                suffix = key.split(":", 1)[1]
                if suffix in known_skill:  # plugin-qualified: count under the bare suffix, drop the prefix
                    key, ok = suffix, True
        elif cat == "agent":
            ok = key in agents
        elif cat == "mcp_server":
            ok = key in known_srv
        elif cat == "mcp_tool":
            ok = key.split("/", 1)[0] in known_srv
        else:  # plain tool name: short identifier without separators other than _ and :
            ok = key.startswith("mcp__") is False and re.fullmatch(r"[A-Za-z][A-Za-z0-9_]{0,40}", key) is not None
        if cat == "tool" and key.startswith("mcp__"):
            parts = key.split("__", 2)
            ok = len(parts) == 3 and parts[1] in known_srv
            if not ok:
                key = "mcp__" + UNRECOGNISED
                ok = True
        add(cat, key if ok else UNRECOGNISED, days)
    return out


def _jsonl_files(root: Path, today: dt.date):
    if not root.is_dir():
        return
    cutoff = dt.datetime.combine(today - dt.timedelta(days=max(WINDOWS) + 1), dt.time.min).timestamp()
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames.sort()
        for fn in sorted(filenames):
            if fn.endswith(".jsonl"):
                p = Path(dirpath) / fn
                try:
                    if p.stat().st_mtime >= cutoff:
                        yield p
                except OSError:
                    continue


def summarize(counts: dict, today: dt.date) -> dict:
    res = {c: [] for c in _CATEGORIES}
    for (cat, key), days in counts.items():
        row = {"name": key, "last_used": max(days).isoformat()}
        for w in WINDOWS:
            lo = today - dt.timedelta(days=w)
            row["count_%d" % w] = sum(n for d, n in days.items() if lo < d <= today)
        res[cat].append(row)
    for cat in res:
        res[cat].sort(key=lambda r: (-r["count_90"], -r["count_30"], r["name"]))
    return res


def installed_skills(home: Path) -> dict:
    """Skill names found on disk per agent folder (name from frontmatter, else folder name)."""
    roots = {"claude": home / ".claude" / "skills", "codex": home / ".codex" / "skills",
             "gemini": home / ".gemini" / "skills",
             "antigravity": home / ".gemini" / "config" / "skills"}
    found = {}
    for agent, root in roots.items():
        names = set()
        if root.is_dir():
            for d in sorted(root.iterdir()):
                sk = d / "SKILL.md"
                try:
                    if not sk.is_file():
                        continue
                    name = d.name
                    with open(sk, "r", encoding="utf-8", errors="replace") as fh:
                        first = fh.readline()
                        if first.strip() == "---":
                            for _ in range(60):
                                ln = fh.readline()
                                if not ln or ln.strip() == "---":
                                    break
                                m = re.match(r"name:\s*['\"]?([^'\"\s]+)", ln)
                                if m:
                                    name = m.group(1)
                                    break
                    names.add(name)
                except OSError:
                    continue
        found[agent] = sorted(names)
    return found


def configured_mcp_servers(home: Path) -> list:
    """Server NAMES only (keys of mcpServers, top level and per project). Values are never kept."""
    names = set()
    try:
        with open(home / ".claude.json", "r", encoding="utf-8", errors="replace") as fh:
            data = json.load(fh)
    except (OSError, ValueError):
        return []
    if not isinstance(data, dict):
        return []
    top = data.get("mcpServers")
    if isinstance(top, dict):
        names.update(k for k in top if isinstance(k, str))
    projects = data.get("projects")
    if isinstance(projects, dict):
        for proj in projects.values():
            srv = proj.get("mcpServers") if isinstance(proj, dict) else None
            if isinstance(srv, dict):
                names.update(k for k in srv if isinstance(k, str))
    return sorted(names)


def known_agents(home: Path) -> set:
    """Built-in agent types plus names of agent definition files under <home>/.claude/agents."""
    names = set(BUILTIN_AGENTS)
    root = home / ".claude" / "agents"
    if root.is_dir():
        for p in sorted(root.iterdir()):
            if p.suffix == ".md" and p.is_file():
                names.add(p.stem)
    return names


def build(home: Path, today: dt.date) -> dict:
    seen: dict = {}
    noid: list = []
    for sub in (home / ".claude" / "projects", home / ".codex" / "sessions"):
        for f in _jsonl_files(sub, today):
            scan_file(f, today, seen, noid)
    skills = installed_skills(home)
    servers = configured_mcp_servers(home)
    counts = sanitize(tally(seen, noid), skills, servers, known_agents(home))
    data = summarize(counts, today)

    used30_skill = {r["name"] for r in data["skill"] if r["count_30"] > 0}
    used30_skill |= {n.split(":", 1)[1] for n in used30_skill if ":" in n}
    used30_srv = {_norm_server(r["name"]) for r in data["mcp_server"] if r["count_30"] > 0}
    last_skill = {r["name"]: r["last_used"] for r in data["skill"]}
    unused = {"skills": {}, "mcp_servers": []}
    for agent, names in skills.items():
        unused["skills"][agent] = [n for n in names if n not in used30_skill]
    unused["mcp_servers"] = [s for s in servers if _norm_server(s) not in used30_srv]
    used_srv_any = {_norm_server(r["name"]) for r in data["mcp_server"]}
    return {
        "generated": today.isoformat(),
        "windows_days": list(WINDOWS),
        "usage": data,
        "installed_skills": skills,
        "configured_mcp_servers": servers,
        "not_used_30_days": unused,
        "configured_mcp_servers_never_seen_90_days": [s for s in servers if _norm_server(s) not in used_srv_any],
        "last_used_installed_skills": {n: last_skill[n] for n in sorted(last_skill)
                                        if any(n in v for v in skills.values())},
    }


def render_report(rep: dict) -> str:
    L = ["# Usage report " + rep["generated"], "",
         "Counts are tool_use records per window (7/30/90 days). Report only: nothing is disabled.", ""]
    titles = (("skill", "Skills"), ("mcp_server", "MCP servers"), ("agent", "Agent types"))
    for cat, title in titles:
        rows = rep["usage"][cat]
        L += ["## " + title, "", "| name | 7d | 30d | 90d | last used |", "|---|---|---|---|---|"]
        for r in rows:
            L.append("| %s | %d | %d | %d | %s |" % (r["name"], r["count_7"], r["count_30"], r["count_90"], r["last_used"]))
        if not rows:
            L.append("| (none) | 0 | 0 | 0 | - |")
        L.append("")
    L += ["## Installed skills not used in 30 days (candidates, review by hand)", ""]
    for agent in sorted(rep["not_used_30_days"]["skills"]):
        names = rep["not_used_30_days"]["skills"][agent]
        total = len(rep["installed_skills"].get(agent, []))
        L.append("- %s (%d of %d installed): %s" % (agent, len(names), total, ", ".join(names) or "none"))
    L += ["", "## Configured MCP servers not used in 30 days (names only)", ""]
    L.append(", ".join(rep["not_used_30_days"]["mcp_servers"]) or "none")
    L.append("")
    return "\n".join(L)


def apply_retention(out: Path, today: dt.date) -> int:
    removed = 0
    if not out.is_dir():
        return 0
    for p in sorted(out.iterdir()):
        m = _OWN_FILE.match(p.name)
        if not m or not p.is_file():
            continue
        try:
            day = dt.date.fromisoformat(m.group(1) or m.group(2))
        except ValueError:
            continue
        if (today - day).days > RETENTION_DAYS:
            try:
                p.unlink()
                removed += 1
            except OSError:
                pass
    return removed


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--home", default=str(Path.home()))
    ap.add_argument("--out", default=None)
    ap.add_argument("--today", default=None, help="YYYY-MM-DD (tests)")
    a = ap.parse_args(argv)
    home = Path(a.home)
    today = dt.date.fromisoformat(a.today) if a.today else dt.date.today()
    out = Path(a.out) if a.out else home / ".claude" / "usage"
    rep = build(home, today)
    out.mkdir(parents=True, exist_ok=True)
    text = render_report(rep)
    (out / ("usage-%s.json" % today)).write_text(json.dumps(rep, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    (out / ("report-%s.md" % today)).write_text(text, encoding="utf-8")
    (out / "report.md").write_text(text, encoding="utf-8")
    removed = apply_retention(out, today)
    print("usage report written to %s (old files removed: %d)" % (out, removed))
    return 0


if __name__ == "__main__":
    for stream in (sys.stdout, sys.stderr):  # redirected on Windows they refuse a folder such as "Ștefan"
        stream.reconfigure(encoding="utf-8", errors="replace")
    sys.exit(main())
