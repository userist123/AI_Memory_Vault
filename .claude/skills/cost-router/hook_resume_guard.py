#!/usr/bin/env python3
"""PreToolUse hook (matcher "SendMessage") for the cost-router skill: bounded subagent resumes, no message that carries
private work to an agent in the cloud (see keeps_it_here).

Measured 2026-10-14..16: workers and reviewers resumed with SendMessage for 3-5 rounds grew to
600k-900k context tokens, and every further call re-read all of it (78% of 1.9 B cache-read
tokens came from subagents). Owner rule: a subagent is resumed at most once; any further round
starts a NEW agent seeded with a <=40-line checkpoint (task, branch/PR, head SHA, findings to fix,
files, test commands).

For a SendMessage whose `to` names a subagent of this session (its transcript is
`<session>/subagents/agent-<id>.jsonl`, see lib/transcript_usage.py):
  - a second resume of the same agent is denied, with the checkpoint recipe in the reason;
  - a first resume of an agent whose context exceeds RESUME_WARN_TOKENS (150k; env
    COST_ROUTER_RESUME_MAX_TOKENS) is allowed with a warning suggesting a fresh agent.
Not a resume, so neither counted nor denied: a message to an agent that is still working (see still_running), and
anything that is not a subagent of this session (a teammate, another session, "main", an unknown name). A session
whose transcript exists without a subagents directory has no subagent to resume. When the transcript itself cannot be
found the message is counted by the named agent id, so a second resume is still denied instead of failing open. Every
call is left alone when COST_ROUTER_ENFORCE=0; "#direct" on the first line of the prompt lifts the limit of resumes, not
the privacy. Any error: no output, exit 0.
"""
from __future__ import annotations

import json
import os
import sys
import time
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent / "lib"))

RESUME_WARN_TOKENS = 150_000
MAX_RESUMES = 1
STOP = {"type": "shutdown_request"}
CHECKPOINT = ("start a NEW agent (Agent tool) seeded with a <=40-line checkpoint: task, branch/PR, head SHA,"
              " findings to fix, files, test commands")


def threshold() -> int:
    try:
        return max(1, int(os.environ.get("COST_ROUTER_RESUME_MAX_TOKENS", "") or RESUME_WARN_TOKENS))
    except ValueError:
        return RESUME_WARN_TOKENS


TAIL_BYTES = 256 * 1024
RUNNING_SECONDS = 15 * 60  # longer than any single tool call: an older open turn belongs to an agent that was stopped


def still_running(transcript) -> bool:
    """True when the agent's own transcript shows an open turn: its last message is a tool call or something it has
    not answered yet, written a short while ago. False when the turn is finished or when it cannot be told (no
    message, an unknown shape, an old file): the message then counts as a resume."""
    try:
        with open(transcript, "rb") as fh:
            info = os.fstat(fh.fileno())
            if time.time() - info.st_mtime > RUNNING_SECONDS:
                return False
            fh.seek(max(0, info.st_size - TAIL_BYTES))
            lines = fh.read().decode("utf-8", "replace").split("\n")  # a string may hold U+2028 raw
    except OSError:
        return False
    for line in reversed(lines):
        try:
            rec = json.loads(line)
        except (ValueError, RecursionError):
            continue  # the first line of the tail may be cut
        kind = rec.get("type") if isinstance(rec, dict) else None
        attachment = rec.get("attachment") if kind == "attachment" else None
        if isinstance(attachment, dict) and attachment.get("type") == "max_turns_reached":
            return False  # stopped by its turn limit: the open tool result will never be answered
        message = rec.get("message") if kind in ("user", "assistant") else None
        if not isinstance(message, dict):
            continue  # other attachments and progress records say nothing about the turn
        content = message.get("content")
        blocks = [b for b in content if isinstance(b, dict)] if isinstance(content, list) else []
        if kind == "assistant":
            return message.get("stop_reason") == "tool_use" or any(b.get("type") == "tool_use" for b in blocks)
        text = content if isinstance(content, str) else " ".join(str(b.get("text") or "") for b in blocks)
        return not rec.get("toolEndsTurn") and "[Request interrupted" not in text
    return False


def keeps_it_here(data: dict, to: str, state: dict) -> str:
    """Why this message may not leave the machine, "" when it may: the work is private, or the message carries #local.
    A report always goes through: to the main session, or from a subagent (its call carries `agent_id`)."""
    if data.get("agent_id") or to.split(" [", 1)[0].strip().lower() == "main":
        return ""
    from privacy_signals import marked_local  # noqa: E402
    from route import texts  # noqa: E402
    given = data.get("tool_input")
    if isinstance(given, dict):
        given = {key: value for key, value in given.items() if key != "to"}  # a name is no text
    if state.get("local_only") is True:
        why, end = "the owner wants this work to stay on this machine", ("; if that is a misreading or over, the owner"
                                                                      " writes #cloud as the first word of a prompt")
    elif any(map(marked_local, texts(given))):
        why, end = "#local in this message keeps its content on this machine", ""
    else:
        return ""
    return (f"cost-router: {why}, and the agent it is for runs on a cloud model. Send it nothing but the message"
            f" {json.dumps(STOP)}, which ends it: use a model on this machine (lib/local_llm.py) without opening the private"
            f" files here, or ask the owner{end}.")


def decide(data: dict):
    """Return (decision, reason) with decision in {"deny", "warn"}, or None to stay silent."""
    import route_state  # noqa: E402
    import transcript_usage  # noqa: E402
    if route_state.enforcement_disabled():
        return None
    tool_input = data.get("tool_input") if isinstance(data.get("tool_input"), dict) else {}
    to = str(tool_input.get("to") or "")
    if tool_input == {"to": tool_input.get("to"), "message": STOP}:  # it carries no work and ends the agent: no resume
        return None
    sid = data.get("session_id")
    state = route_state.load(sid) or {}
    if private := keeps_it_here(data, to, state):
        return "deny", private
    found = transcript_usage.resolve_subagent(data.get("transcript_path"), to)
    if found is None:
        path = data.get("transcript_path")
        d = transcript_usage.subagents_dir(path) if path else None
        if d is not None and (d.is_dir() or os.path.isfile(path)):
            return None  # the session's subagents are known (maybe none) and `to` is not one of them
        # Audit B LOW-6: the transcript cannot be resolved -> count by the named agent id instead of failing
        # open, so a second resume of the same id is still denied (owner override: #direct).
        bare = to.split(" [", 1)[0].strip()
        aid = bare[len("agent-"):] if bare.startswith("agent-") else bare
        if not aid or aid.lower() == "main":
            return None
        found = (aid, None)
    agent_id, transcript = found
    if transcript is not None and still_running(transcript):
        return None
    if state.get("direct"):
        return None
    tokens = transcript_usage.context_tokens(transcript) if transcript is not None else 0
    size = f"~{tokens // 1000}k context tokens" if tokens else "unknown size"
    tid = str(data.get("tool_use_id") or "")
    key = "resume:" + tid
    replay = bool(tid) and route_state.seen_event(sid, key, record=False)  # this id was already recorded
    done = route_state.resume_count(sid, agent_id)
    if replay:
        done = max(0, done - 1)  # exclude the resume this very call already counted
    if done >= MAX_RESUMES:
        return "deny", (f"cost-router: subagent {agent_id} was already resumed {done}x ({size}); a subagent is"
                        f" resumed at most once. Instead {CHECKPOINT}. Owner override: #direct on the first line of the prompt.")
    if not replay:
        route_state.record_resume(sid, agent_id)
        if tid:
            route_state.seen_event(sid, key)
    if tokens and tokens > threshold():
        return "warn", (f"cost-router: subagent {agent_id} carries {size} (> {threshold() // 1000}k); every call of"
                        f" this resume re-reads all of it. Prefer to {CHECKPOINT}.")
    return None


def main() -> int:
    try:  # COST_ROUTER_OFF=1: equal-arm benchmarks / owner kill switch; no output, no state
        import route_state as _rs  # noqa: E402
        if _rs.disabled_by_env():
            return 0
    except Exception:
        pass
    try:
        data = _rs.read_payload()
        if data.get("tool_name") != "SendMessage":
            return 0
        from route import is_shadowed  # noqa: E402
        if is_shadowed(Path(__file__)):
            return 0
        result = decide(data)
    except Exception:
        return 0
    if not result:
        return 0
    decision, reason = result
    if decision == "deny":
        out = {"hookEventName": "PreToolUse", "permissionDecision": "deny", "permissionDecisionReason": reason}
    else:  # a warning only: the normal permission flow decides
        out = {"hookEventName": "PreToolUse", "additionalContext": reason}
    print(json.dumps({"hookSpecificOutput": out}))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
