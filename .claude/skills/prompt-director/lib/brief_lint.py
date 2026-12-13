#!/usr/bin/env python3
"""plain-brief linter: measures how plainly the procedural English in a brief or SKILL.md is written.

Usage: python -I brief_lint.py FILE [--json] [--min-score X]
Exit:  0 ok, 1 score below --min-score or a hard failure, 2 usage or read error.

Input is Markdown. Before scoring the linter removes YAML frontmatter, fenced and inline code, URLs,
Windows and POSIX paths, headings, blockquotes and double-quoted text. Table cells are separate units.
Sentences that look Romanian (diacritics, or a high share of common Romanian stopwords) are counted
as skipped_non_english and never scored. Units under 4 words are fragments (skipped_short).

Scored rules (each scored sentence counts once per rule):
  L1  too long: an imperative list-item step over 20 words, any other sentence over 25 words.
      A trailing reason clause ("because", "so that", "so the", "since") is not counted.
      A sentence over 40 words (full count) is also an L1 hit.
  L2  more than one imperative action in one list item (sentence-initial verb, ", then verb",
      " and verb" from a small own verb list).
  L3  vague wording from a small own list (properly, as needed, etc., handle, appropriate(ly), various,
      some kind of, and so on, stuff, things like).
Hard failures (exit 1): a sentence over 40 words; a line with 2 or more shouted words from
CRITICAL, MUST, NEVER, ALWAYS.
Advisory only (never scored, never fail): passive voice heuristic, sentence-initial It/This/That
followed by a verb instead of a noun.

Score = share of scored sentences with zero L1-L3 hits (1.0 when nothing is scored).
Stdlib only, deterministic, no network. The word lists are this project's own.
"""
from __future__ import annotations

import json
import re
import sys
from pathlib import Path

STEP_LIMIT = 20
OTHER_LIMIT = 25
HARD_LIMIT = 40
MIN_WORDS = 4
SHOUT_WORDS = ("CRITICAL", "MUST", "NEVER", "ALWAYS")

VERBS = frozenset("""
add allow append apply ask assert avoid back build call change check choose clean close collect commit
compare configure confirm copy count create decide define delete describe diff dispatch document
download edit ensure execute exit extract fetch find finish fix follow generate give grep handle
include inspect install keep launch limit list load log make mark measure merge move name note open
parse pass pick pin point print probe pull push put read rebuild record remove rename replace reply
report reproduce restart return review run save scan search select send set show skip split start
stop store take test track treat try update upload use validate verify wait write
""".split())

VAGUE = (
    ("properly", re.compile(r"\bproperly\b", re.I)),
    ("as needed", re.compile(r"\bas needed\b", re.I)),
    ("etc", re.compile(r"\betc\b", re.I)),
    ("handle", re.compile(r"\bhandl(?:e|es|ed|ing)\b", re.I)),
    ("appropriate", re.compile(r"\bappropriate(?:ly)?\b", re.I)),
    ("various", re.compile(r"\bvarious\b", re.I)),
    ("some kind of", re.compile(r"\bsome kind of\b", re.I)),
    ("and so on", re.compile(r"\band so on\b", re.I)),
    ("stuff", re.compile(r"\bstuff\b", re.I)),
    ("things like", re.compile(r"\bthings like\b", re.I)),
)

RO_STOP = frozenset("""
si sa nu se de la cu pe un ca din sau dar fie ce cum este sunt pentru care mai tot daca ale pot vrei
""".split()) | {"și"}
RO_CHARS = re.compile("[ăâîșțşţĂÂÎȘȚŞŢ]")

REASON = re.compile(r"(?:,\s*|\s)(?:because|so that|so the|since)\b", re.I)
WORD = re.compile(r"[A-Za-z0-9][A-Za-z0-9'’_.-]*")
LIST_ITEM = re.compile(r"^\s*(?:\d+[.)]|[-*+])\s+(.*)$")
FENCE = re.compile(r"^\s*(```|~~~)")
RULE_LINE = re.compile(r"^\s*([-*_])\1{2,}\s*$")
TABLE_SEP = re.compile(r"^:?-{2,}:?$")
SPLIT = re.compile(r"(?<=[.!?])\s+(?=[A-Z0-9\"'(\[])")
PASSIVE = re.compile(
    r"\b(?:is|are|was|were|be|been|being)\s+(?:\w+ly\s+)?"
    r"(?:\w{3,}ed|written|made|done|built|given|known|found|kept|left|sent|shown|taken|chosen|seen|run|set|put)\b",
    re.I)
BARE = re.compile(
    r"^(?:It|This|That)\s+(?:is|are|was|were|has|have|had|does|do|did|will|would|can|could|may|might|must|"
    r"should|means|shows|gives|makes|takes|helps|lets|works|runs|fails|passes)\b")
ABBREV = (("e.g.", "eg"), ("i.e.", "ie"), ("etc.", "etc"), ("vs.", "vs"), ("approx.", "approx"))


def _clean_inline(s: str) -> str:
    s = re.sub(r"`[^`]*`", "ref", s)
    s = re.sub(r"!?\[([^\]]*)\]\([^)]*\)", r"\1", s)
    s = re.sub(r"https?://\S+", "ref", s)
    s = re.sub(r"(?<![\w])[A-Za-z]:[\\/][^\s\"')>\]]*", "ref", s)
    s = re.sub(r"(?<![\w/.-])(?:~|\.{1,2})?/[\w.~-]+(?:/[\w.*{}~-]+)+/?", "ref", s)
    s = re.sub(r"(?<![\w/.-])[\w.-]+(?:/[\w.*{}-]+)+(?![\w/])",
               lambda m: "ref" if ("." in m.group(0) or m.group(0).count("/") >= 2) else m.group(0), s)
    s = re.sub(r"\*\*|__|\*", "", s)
    return s


def _drop_quotes(s: str) -> str:
    s = re.sub(r"\"[^\"\n]{0,200}\"", "quote", s)
    s = re.sub(r"[“«][^”»\n]{0,200}[”»]", "quote", s)
    return s


def _drop_mentions(s: str) -> str:
    """Words that are named, not used: single-quoted terms and slash-joined lists such as MUST/CRITICAL."""
    s = re.sub(r"(?<!\w)'[^'\n]{1,60}'(?!\w)", "term", s)
    return re.sub(r"\b[A-Za-z]{2,}(?:/[A-Za-z]{2,})+\b", "list", s)


def _blank_non_prose(text: str) -> list[str]:
    lines = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    if lines and lines[0].strip() == "---":
        for i in range(1, len(lines)):
            if lines[i].strip() in ("---", "..."):
                lines[: i + 1] = [""] * (i + 1)
                break
    in_fence = False
    for i, ln in enumerate(lines):
        if FENCE.match(ln):
            in_fence = not in_fence
            lines[i] = ""
        elif in_fence:
            lines[i] = ""
    return lines


def _blocks(lines: list[str]):
    """Yield (line_no, kind, text): kind is 'item', 'para' or 'cell'."""
    cur = None  # [line_no, kind, [parts]]

    def flush():
        nonlocal cur
        if cur:
            yield cur[0], cur[1], " ".join(cur[2])
        cur = None

    for n, raw in enumerate(lines, 1):
        ln = _clean_inline(raw).rstrip()
        s = ln.strip()
        if not s:
            yield from flush()
            continue
        if s.startswith("#") or s.startswith(">") or s.startswith("<!--") or RULE_LINE.match(s):
            yield from flush()
            continue
        if s.startswith("|"):
            yield from flush()
            cells = [c.strip() for c in s.strip("|").split("|")]
            for c in cells:
                if c and not TABLE_SEP.match(c):
                    yield n, "cell", c
            continue
        m = LIST_ITEM.match(ln)
        if m:
            yield from flush()
            cur = [n, "item", [m.group(1).strip()]]
        elif cur:
            cur[2].append(s)
        else:
            cur = [n, "para", [s]]
    yield from flush()


def _words(s: str) -> list[str]:
    return WORD.findall(s)


def _is_non_english(s: str) -> bool:
    if RO_CHARS.search(s):
        return True
    ws = [w.lower() for w in _words(s)]
    if not ws:
        return False
    hits = sum(1 for w in ws if w in RO_STOP)
    return hits >= 2 and hits / len(ws) >= 0.15


def _count_actions(s: str) -> int:
    n = 0
    first = _words(s)[:1]
    if first and first[0].lower() in VERBS:
        n += 1
    for m in re.finditer(r"(?:,\s*then|\band|;)\s+(\w+)", s, re.I):
        if m.group(1).lower() in VERBS:
            n += 1
    return n


def analyze_text(text: str, name: str = "<text>") -> dict:
    raw_lines = _blank_non_prose(text)
    findings: list[dict] = []
    hard: list[dict] = []
    hits = {"L1": 0, "L2": 0, "L3": 0}
    advisory = {"passive": 0, "bare_pronoun": 0}
    scored = clean = skipped_ro = skipped_short = 0

    for n, ln in enumerate(raw_lines, 1):
        shout = [w for w in re.findall(r"\b[A-Z]{3,}\b", _drop_mentions(_drop_quotes(_clean_inline(ln)))) if w in SHOUT_WORDS]
        if len(shout) >= 2:
            hard.append({"type": "shouted", "line": n, "count": len(shout), "text": ln.strip()[:160]})

    for line_no, kind, block in _blocks(raw_lines):
        block = _drop_quotes(block)
        for a, b in ABBREV:
            block = block.replace(a, b)
        actions = 0
        for sent in SPLIT.split(block):
            sent = sent.strip()
            if not sent:
                continue
            ws = _words(sent)
            if len(ws) < MIN_WORDS:
                skipped_short += 1
                continue
            if _is_non_english(sent):
                skipped_ro += 1
                continue
            scored += 1
            rules = []
            total = len(ws)
            m = REASON.search(sent)
            counted = len(_words(sent[: m.start()])) if m else total
            head = sent[: m.start()] if m else sent
            first = ws[0].lower()
            is_step = kind == "item" and first in VERBS
            if total > HARD_LIMIT:
                hard.append({"type": "too_long", "line": line_no, "words": total, "text": sent[:160]})
                rules.append("L1")
            elif counted > (STEP_LIMIT if is_step else OTHER_LIMIT):
                rules.append("L1")
            if kind == "item":
                before = actions
                actions += _count_actions(head)
                if before < 2 <= actions:
                    rules.append("L2")
            vague = [label for label, rx in VAGUE if rx.search(sent)]
            if vague:
                rules.append("L3")
            if PASSIVE.search(sent):
                advisory["passive"] += 1
            if BARE.match(sent):
                advisory["bare_pronoun"] += 1
            for r in rules:
                hits[r] += 1
                f = {"line": line_no, "rule": r, "words": total, "text": sent[:160]}
                if r == "L3":
                    f["terms"] = vague
                findings.append(f)
            if not rules:
                clean += 1

    findings.sort(key=lambda f: (f["line"], f["rule"]))
    hard.sort(key=lambda h: (h["line"], h["type"]))
    score = round(clean / scored, 4) if scored else 1.0
    return {
        "file": name, "score": score, "scored": scored, "clean": clean,
        "skipped_non_english": skipped_ro, "skipped_short": skipped_short,
        "hits": hits, "hard_fail": hard, "advisory": advisory, "findings": findings,
    }


def analyze_file(path) -> dict:
    p = Path(path)
    return analyze_text(p.read_text(encoding="utf-8-sig", errors="replace"), p.as_posix())


def main(argv: list[str]) -> int:
    for stream in (sys.stdout, sys.stderr):
        try:
            stream.reconfigure(encoding="utf-8")
        except Exception:
            pass
    args = list(argv)
    as_json = "--json" in args
    if as_json:
        args.remove("--json")
    min_score = None
    if "--min-score" in args:
        i = args.index("--min-score")
        try:
            min_score = float(args[i + 1])
        except (IndexError, ValueError):
            print("error: --min-score needs a number", file=sys.stderr)
            return 2
        del args[i:i + 2]
    if len(args) != 1 or args[0].startswith("-"):
        print("usage: brief_lint.py FILE [--json] [--min-score X]", file=sys.stderr)
        return 2
    try:
        res = analyze_file(args[0])
    except OSError as exc:
        print(f"error: {exc}", file=sys.stderr)
        return 2
    if as_json:
        print(json.dumps(res, indent=2, sort_keys=True, ensure_ascii=False))
    else:
        print(f"{res['file']}: score {res['score']:.2f} ({res['clean']}/{res['scored']} clean), "
              f"L1={res['hits']['L1']} L2={res['hits']['L2']} L3={res['hits']['L3']}, "
              f"hard_fail={len(res['hard_fail'])}, skipped_non_english={res['skipped_non_english']}")
        for h in res["hard_fail"]:
            print(f"  HARD line {h['line']}: {h['type']}: {h['text']}")
        for f in res["findings"]:
            print(f"  {f['rule']} line {f['line']} ({f['words']}w): {f['text']}")
    if res["hard_fail"] or (min_score is not None and res["score"] < min_score):
        return 1
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
