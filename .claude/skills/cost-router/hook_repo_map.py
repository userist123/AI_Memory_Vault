#!/usr/bin/env python3
"""SessionStart hook for the cost-router skill: inject a compact map of the current repository.

Runs at startup only by default (COST_ROUTER_REPO_MAP=always: also after /clear and compaction; compaction otherwise gets one state line), so the agent knows what the project holds
without exploring it (see lib/repo_map.py; about 1k tokens, cached by HEAD). Silent outside a
git repository. When the last install or update of the user-scope copy was refused or failed, one line in front
of the map says so. Any internal error exits 0 with no output: this hook must never block a session.
"""
from __future__ import annotations

import json
import os
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent / "lib"))


def state_line(session_id, transcript_path=None) -> str:
    """One line (<200 chars) of cost-router state for the context after a compaction; '' if absent. It counts the agents;
    their cost would mean reading every transcript and is in hook_agent_usage.py --report."""
    try:
        import route_state  # noqa: E402
        state = route_state.load(session_id)
        if not state:
            return ""
        from transcript_usage import agent_files  # noqa: E402
        known = isinstance(transcript_path, str) and transcript_path and Path(transcript_path).is_file()
        agents = f" subagents={len(agent_files(transcript_path))}" if known else ""
        return (f"cost-router: route class={state.get('task_class')} model={state.get('model')} "
                f"main_calls={state.get('main_calls', 0)}{agents}")[:199]
    except Exception:
        return ""


def max_chars() -> int:
    """Map size cap: env COST_ROUTER_REPO_MAP_MAX_CHARS, default 1500."""
    try:
        return max(500, int(os.environ.get("COST_ROUTER_REPO_MAP_MAX_CHARS", "") or 1500))
    except ValueError:
        return 1500


def install_warning() -> str:
    """One line (at most 160 characters) when the last install or update of the user-scope copy was refused or
    failed: the old copy keeps answering, which looks exactly like an up-to-date one. '' otherwise. Another program
    can write the status file, so only a known outcome, a plain reason code and a printable remedy are shown."""
    try:
        import re
        from release_pin import read_status  # noqa: E402
        status, _malformed = read_status(Path.home())
        if not status or status["outcome"] not in ("refused", "failed"):
            return ""
        reason, remedy = status["reason"], status["remedy"]
        if not re.fullmatch(r"[a-z0-9-]{1,40}", reason) or not remedy.isprintable():
            return ""
        return f"cost-router: last install/update {status['outcome']} ({reason}). {remedy}"[:160]
    except Exception:
        return ""


def _emit(text: str) -> None:  # ASCII JSON: \u escapes survive a cp1252 stdout (Windows Git Bash)
    if text:
        print(json.dumps({"hookSpecificOutput": {"hookEventName": "SessionStart", "additionalContext": text}}))


def main() -> int:
    try:  # COST_ROUTER_OFF=1: equal-arm benchmarks / owner kill switch; no output, no state
        import route_state as _rs  # noqa: E402
        if _rs.disabled_by_env():
            return 0
    except Exception:
        pass
    try:
        data = _rs.read_payload()
    except Exception:  # no or unreadable input: the map needs none
        data = {}
    try:
        from route import is_shadowed  # noqa: E402
        if is_shadowed(Path(__file__)):
            return 0
        if data.get("session_id"):
            try:  # stores the session's model: hook_enforce_route.py only advises when it is not above the route
                _rs.resolve_session_model(data.get("session_id"), data, data.get("transcript_path"))
            except Exception:
                pass
        source = data.get("source")
        first = source in (None, "", "startup")
        always = os.environ.get("COST_ROUTER_REPO_MAP", "").strip().lower() == "always"
        lines = [install_warning() if first else ""]
        if os.environ.get("COST_ROUTER_NO_REPO_MAP", "").strip() != "1":
            if first or always:  # clear/resume: no map by default
                from repo_map import get_map  # noqa: E402
                cwd = os.environ.get("CLAUDE_PROJECT_DIR") or data.get("cwd") or "."
                lines.append(get_map(Path(cwd), max_chars()))
            if source == "compact":  # the map is usually still in the prefix: one state line only
                lines.append(state_line(data.get("session_id"), data.get("transcript_path")))
        _emit("\n".join(x for x in lines if x))
    except Exception:
        return 0
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
