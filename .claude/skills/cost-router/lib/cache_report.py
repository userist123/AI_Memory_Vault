"""What a session paid for its prompt cache, read from its transcripts. Started by hand; changes nothing, prints no content.

    python cache_report.py [session]     a session id, the path of a transcript, or nothing: the newest of this folder

It answers where the money went, what was written a second time because a cache had ended during a wait, and what a
five-minute cache would have cost the main session (the setting `promptCacheTtl`; on a subscription it is one hour).
Prices come from the policy. A subscription counts its limits in its own way: read the dollars as a comparison.
"""
from __future__ import annotations

import json
import os
import re
import statistics
import sys
from collections import Counter
from datetime import datetime
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from transcript_usage import agent_files, estimate_cost_usd  # noqa: E402

FIVE_MINUTES, ONE_HOUR = 300, 3600
NO_TOOL = "a person or a notice"


def _time(record: dict) -> float:
    try:
        return datetime.fromisoformat(str(record.get("timestamp")).replace("Z", "+00:00")).timestamp()
    except (ValueError, OverflowError, OSError):
        return 0.0


def _split(usage: dict) -> dict:
    def n(source, key) -> int:
        value = int(source.get(key) or 0)
        if not 0 <= value < 10**12:
            raise ValueError("not a number of tokens")
        return value

    written, by_life = n(usage, "cache_creation_input_tokens"), usage.get("cache_creation") or {}
    hour = n(by_life, "ephemeral_1h_input_tokens")
    return {"input_tokens": n(usage, "input_tokens"), "cache_read_input_tokens": n(usage, "cache_read_input_tokens"),
            "cache_creation_5m_input_tokens": max(0, written - hour), "cache_creation_1h_input_tokens": hour,
            "output_tokens": n(usage, "output_tokens")}


def requests(path) -> list:
    """One entry per request, in order: model, effort, tokens, context, when it was sent, and what the agent waited for.
    It was sent when the agent had been given the last thing; an answer is recorded in several pieces with one id."""
    rows, by_id, began, waits, given = [], {}, {}, Counter(), 0.0

    def take(record: dict) -> None:
        nonlocal waits, given
        kind = record.get("type")
        message = record.get("message") if kind in ("assistant", "user") else {}
        if kind not in ("assistant", "user", "attachment"):
            return
        at, blocks = _time(record), message.get("content")
        blocks = [b for b in blocks if isinstance(b, dict)] if isinstance(blocks, list) else []
        if kind != "assistant":
            given = max(given, at)
            for b in blocks:
                if b.get("type") == "tool_result" and b.get("tool_use_id") in began:
                    name, start = began.pop(b["tool_use_id"])
                    waits[name] = max(waits[name], at - start)
            return
        began.update({b.get("id"): (str(b.get("name")), at) for b in blocks if b.get("type") == "tool_use"})
        if message.get("usage") is None or message.get("model") == "<synthetic>":
            return
        tokens, row = _split(message["usage"]), by_id.get(message.get("id"))
        if row is None:
            level = record.get("perTurnEffort") or record.get("effort")
            row = by_id[message.get("id")] = {"model": message.get("model"), "start": given or at,
                                              "effort": level if isinstance(level, str) else "",
                                              "waited_for": max(waits, key=waits.get) if waits else NO_TOOL}
            rows.append(row)
            waits, given = Counter(), 0.0
        row.update(tokens=tokens, context=sum(tokens.values()) - tokens["output_tokens"])

    with open(path, encoding="utf-8", errors="replace") as fh:
        for line in fh:
            try:
                take(json.loads(line))
            except (AttributeError, TypeError, ValueError, OverflowError, RecursionError):
                continue  # half a line, or a record of a shape that is not known here
    return rows


def rewritten(rows: list) -> list:
    """(row, tokens, was the cache too old?) for each request that found its conversation gone from the cache. A context
    that shrank was compacted, and another model has a cache of its own: neither is a loss of this kind."""
    lost, life = [], FIVE_MINUTES
    for before, row in zip(rows, rows[1:]):
        if before["tokens"]["cache_creation_1h_input_tokens"]:
            life = ONE_HOUR
        elif before["tokens"]["cache_creation_5m_input_tokens"]:
            life = FIVE_MINUTES
        read, known = row["tokens"]["cache_read_input_tokens"], min(before["context"], row["context"])
        if row["model"] == before["model"] and row["context"] >= 0.8 * before["context"] and read < 0.9 * known:
            lost.append((row, known - read, row["start"] - before["start"] >= life - 10))
    return lost


def with_five_minutes(rows: list) -> list:
    """The same requests with a cache that lives five minutes: after a longer wait everything is written, never read."""
    out = []
    for before, row in zip([None, *rows], rows):
        t = dict(row["tokens"])
        t["cache_creation_5m_input_tokens"] += t.pop("cache_creation_1h_input_tokens")
        if before and row["start"] - before["start"] > FIVE_MINUTES:
            t["cache_creation_5m_input_tokens"] += t["cache_read_input_tokens"]
            t["cache_read_input_tokens"] = 0
        out.append({**row, "tokens": t})
    return out


def report(session: Path, policy: dict) -> str:
    def usd(rows, *keys) -> float:
        return sum(estimate_cost_usd(r["model"], {k: r["tokens"].get(k) for k in keys or r["tokens"]}, policy) or 0 for r in rows)

    def again(lost, why="") -> str:
        dollars = sum(usd([{**r, "tokens": {key: n}}]) * sign for r, n, _ in lost for key, sign in (
            (f"cache_creation_{'1h' if r['tokens']['cache_creation_1h_input_tokens'] else '5m'}_input_tokens", 1),
            ("cache_read_input_tokens", -1)))
        tools = ", ".join(f"{name} {n}" for name, n in Counter(r["waited_for"] for r, _, _ in lost).most_common(5))
        return f"{len(lost):4} times  ${dollars:7.2f}  {why or tools}"

    main = requests(session)
    agents = [rows for f in agent_files(session) if (rows := requests(f))]
    lines = []
    for name, group in (("main session", main), (f"{len(agents)} subagents", [r for rows in agents for r in rows])):
        total = usd(group)
        parts = {"written": ("cache_creation_5m_input_tokens", "cache_creation_1h_input_tokens", "input_tokens"),
                 "output": ("output_tokens",), "read again": ("cache_read_input_tokens",)}
        lines.append(f"{name:16} {len(group):5} requests  ${total:7.2f}  "
                     + "  ".join(f"{k} {100 * usd(group, *v) / total:.0f}%" for k, v in parts.items() if total))
    lines += ["", "Written a second time because the cache had ended during a wait (for which tool; its approval counts too):"]
    groups = (("main session", rewritten(main)), ("subagents", [x for rows in agents for x in rewritten(rows)]))
    lines += [f"{name:16} {again([x for x in lost if x[2]])}" for name, lost in groups]
    other = [x for _, lost in groups for x in lost if not x[2]]
    if other:
        lines.append(f"{'cache still good':16} {again(other, '(tools, model or settings had changed)')}")
    if agents:
        first = [rows[0]["tokens"] for rows in agents]
        read = statistics.median(t["cache_read_input_tokens"] for t in first)
        new = statistics.median(sum(t.values()) - t["cache_read_input_tokens"] - t["output_tokens"] for t in first)
        lines += ["", f"A subagent starts with {new:,.0f} tokens written and {read:,.0f} read (median)."]
    if any(r["tokens"]["cache_creation_1h_input_tokens"] for r in main):
        waits = sum(b["start"] - a["start"] > FIVE_MINUTES for a, b in zip(main, main[1:]))
        lines += ["", f"With `promptCacheTtl` \"5m\" the main session would have cost ${usd(with_five_minutes(main)):.2f}"
                      f" instead of ${usd(main):.2f} ({waits} waits of more than five minutes)."]
    unknown = sorted({str(r["model"]) for rows in (main, *agents) for r in rows if estimate_cost_usd(r["model"], {}, policy) is None})
    if unknown:
        lines += ["", f"Without a price in the policy, so counted as nothing: {', '.join(unknown)}"]
    return "\n".join(lines)


def find_session(name: str = "") -> Path | None:
    """The transcript with this session id or path; without a name the newest session of the current folder."""
    try:
        projects = Path(os.environ.get("CLAUDE_CONFIG_DIR") or Path.home() / ".claude") / "projects"
        if not name:
            found = [f for f in (projects / re.sub(r"[^A-Za-z0-9]", "-", os.getcwd())).glob("*.jsonl") if f.is_file()]
            return max(found, key=lambda f: f.stat().st_mtime, default=None)
        by_id = re.fullmatch(r"[A-Za-z0-9_-]{1,128}", name)
        found = projects.glob(f"*/{name}.jsonl") if by_id else [Path(name)]
        return next((f for f in found if f.suffix.lower() == ".jsonl" and f.is_file()), None)
    except (OSError, ValueError):
        return None


def main(argv: list) -> int:
    if len(argv) > 1 or argv and argv[0].startswith("-"):
        print(__doc__, file=sys.stderr)
        return 64
    session = find_session(*argv)
    if session is None:
        print(f"no transcript: {ascii(argv[0][:200]) if argv else 'the current folder has no session'}", file=sys.stderr)
        return 1
    from route import policy_path  # noqa: E402
    print(report(session, json.loads(Path(policy_path()).read_text(encoding="utf-8"))))
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
