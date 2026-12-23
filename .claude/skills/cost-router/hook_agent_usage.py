#!/usr/bin/env python3
"""What the agents of a session cost, read from the transcripts Claude Code keeps of them. Started by hand; changes nothing.

    python hook_agent_usage.py --report [session]     a session id, the path of a transcript, or nothing: the newest
                                                      session of the current folder

Every agent counts: resumed ones, those in the background, those of a workflow. No description, brief or answer is printed.
"""
import sys

if __name__ == "__main__" and len(sys.argv) < 2:  # it once was a hook, and an old registration may still start it
    sys.exit(0)

import json  # noqa: E402
from collections import Counter  # noqa: E402
from pathlib import Path  # noqa: E402

sys.path.insert(0, str(Path(__file__).resolve().parent / "lib"))
from cache_report import find_session, requests  # noqa: E402
from transcript_usage import agent_files, estimate_cost_usd  # noqa: E402

ROWS = 20  # printed per table; the sums take everything
META_BYTES = 64 * 1024


def _name(value, width: int) -> str:
    """A name out of a transcript, fit to print: one line, no control characters, never longer than its column."""
    text = "".join(c if c.isprintable() else "?" for c in str(value)[:width + 1])
    return text if len(text) <= width else text[:width - 1] + "~"


def _agent_type(transcript: Path) -> str:
    """The type in the file beside the transcript; "unknown" without a usable one. A link is not followed."""
    meta = transcript.with_suffix(".meta.json")
    try:
        if meta.is_symlink() or not meta.is_file():
            return "unknown"
        with meta.open("rb") as fh:
            kind = json.loads(fh.read(META_BYTES).decode("utf-8-sig")).get("agentType")
    except (OSError, ValueError, AttributeError, RecursionError):
        return "unknown"
    return kind if isinstance(kind, str) and kind.strip() else "unknown"


def _tally(row: dict, policy: dict) -> Counter:
    t = row["tokens"]
    usd = estimate_cost_usd(row["model"], t, policy)
    return Counter(requests=1, read=t["cache_read_input_tokens"], output=t["output_tokens"],
                   written=t["input_tokens"] + t["cache_creation_5m_input_tokens"] + t["cache_creation_1h_input_tokens"],
                   usd=usd or 0, unpriced=usd is None)


def _table(title: str, rows: list) -> list:
    """The rows (name, tally) with the highest cost, then one line for the rest together."""
    rows = sorted(rows, key=lambda r: (r[1]["usd"], r[1]["written"] + r[1]["read"] + r[1]["output"]), reverse=True)
    if len(rows) > ROWS:
        rest = Counter()
        for _, tally in rows[ROWS:]:
            rest.update(tally)
        rows = [*rows[:ROWS], (f"{len(rows) - ROWS} more", rest)]
    lines = ["", f"{title:<56}{'requests':>9}{'written':>15}{'read again':>16}{'output':>14}{'dollars':>13}"]
    for name, t in rows:
        usd = f"{'>' if t['unpriced'] else ''}{t['usd']:,.4f}" if t["usd"] or not t["unpriced"] else "unpriced"
        lines.append(f"{name:<56}{t['requests']:>9,}{t['written']:>15,}{t['read']:>16,}{t['output']:>14,}{usd:>13}")
    return lines


def report(session: Path, policy: dict) -> str:
    files = agent_files(session)
    if not files:
        return f"session {_name(session.stem, 60)}: no agents"
    agents, silent, models, types, total, unpriced = [], 0, {}, {}, Counter(), set()
    for path in files:
        try:
            rows = requests(path)
        except OSError:
            rows = []
        silent += not rows
        kind, own, whole = _agent_type(path), {}, Counter()
        for row in rows:
            model, tally = str(row["model"]), _tally(row, policy)
            ran = f"{_name(model, 40)} {_name(row['effort'], 12)}".rstrip()
            unpriced |= {model} if tally["unpriced"] else set()
            for group, key in ((own, ran), (models, ran), (types, kind)):
                group.setdefault(key, Counter()).update(tally)
            whole.update(tally)
        total.update(whole)
        main = max(own, key=lambda m: (own[m]["usd"], own[m]["requests"]), default="-")
        more = f" +{len(own) - 1}" if len(own) > 1 else ""
        agents.append((f"{_name(kind, 24):<25}{_name(main, 27)}{more}", whole))

    lines = [f"session {_name(session.stem, 60)}: {len(files)} agents, {total['requests']:,} requests"]
    lines += _table("Agents with the highest cost", agents)
    lines += _table("By model and effort", [(_name(m, 54), t) for m, t in models.items()])
    lines += _table("By agent type", [(_name(k, 54), t) for k, t in types.items()])
    lines += _table("Sum", [("all agents", total)])
    lines += ["", "Dollars are list prices from the policy; a subscription counts its limits in its own way. Written includes new input."]
    if silent:
        lines.append(f"Agents without a readable request: {silent}")
    if unpriced:
        names = ", ".join(_name(m, 40) for m in sorted(unpriced)[:5]) + (f" and {len(unpriced) - 5} more" if len(unpriced) > 5 else "")
        lines.append(f"Without a price in the policy, not in the dollars: {names}")
    return "\n".join(lines)


def main(argv: list) -> int:
    names = [a for a in argv if a != "--report"]
    if "--report" not in argv or len(names) > 1 or names and names[0].startswith("-"):
        print(__doc__, file=sys.stderr)
        return 64
    session = find_session(*names)
    if session is None:
        print(f"no transcript: {ascii(names[0][:200]) if names else 'the current folder has no session'}", file=sys.stderr)
        return 1
    from route import policy_path  # noqa: E402
    try:
        policy = json.loads(Path(policy_path()).read_text(encoding="utf-8"))
    except (OSError, ValueError):
        policy = {}  # then every model is named as unpriced
    if hasattr(sys.stdout, "reconfigure"):
        sys.stdout.reconfigure(errors="replace")  # a console code page has no sign for every letter of a name
    print(report(session, policy))
    return 0


if __name__ == "__main__":
    raise SystemExit(main(sys.argv[1:]))
