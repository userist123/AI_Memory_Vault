"""Fast capability matcher for the prompt-director intake hook (advisory only).

Reads the generated capabilities.json (lib/build_capabilities.py) and returns the owner's own skills / MCP servers /
agents that fit a prompt, at most five, best first, each with a score and the reason it matched. The result is INPUT
to the prompt compiler (SKILL.md section 6); it grants nothing and invokes nothing. Rules:

* the text is folded (lowercase, diacritics and cedilla forms removed, so 'ș', 's' and 'ş' are one letter) and
  split into word tokens; matching is by whole word, never by substring ('clip' does not fire on 'eclipse',
  'logo' does not fire on 'logout'); the raw form is matched too because folding is applied to both sides;
* a trigger word matches a prompt word when equal, or when the prompt word is the trigger plus a Romanian or English
  inflection suffix ('clip' -> clipuri, clipurile; 'lege' -> legea); a trailing '*' in a trigger is an explicit prefix;
* phrase triggers (owner overrides) outrank single words; phrases lifted from SKILL.md frontmatter count less;
* fenced code blocks, inline code and quoted lines (starting with '>') are ignored: pasted text is not the owner's
  request, so it never triggers a capability by itself;
* a negative phrase (owner override) never zeroes an entry: each distinct one that occurs subtracts NEG_PENALTY and
  its words stop counting as positive evidence ('o clipă' is not a 'clip'), so a real trigger elsewhere still wins;
  only a veto phrase (an owner hard rule from the overrides file) drops the entry outright;
* entries marked silent are scored (they may suppress a sibling) but never returned;
* the block names only skills and agents whose file exists on this machine (project, home, or next to this skill), so
  a registry written for another machine cannot promise a missing one. Whether an MCP server is connected cannot be
  known here (user config, plugins, connectors): its entry says so. The own-hook note is printed only when a loaded
  settings file really registers that hook. Looked up at every prompt, never stored in capabilities.json.
Fail-open: any error means no candidates.
"""
from __future__ import annotations

import json
import os
import re
import unicodedata
from pathlib import Path

THRESHOLD = 2.0
MAX_HINTS = 5
MAX_PROMPT_CHARS = 6000
MAX_BLOCK = 1200
NEG_PENALTY = 1.0
GAP = 2  # a phrase may have up to this many other words between its words ('taie in clipuri')
SUFFIXES = frozenset((
    "", "e", "i", "a", "u", "ul", "ui", "uri", "urile", "urilor", "le", "lor", "ele", "elor", "ile", "ilor", "ii",
    "ei", "ea", "ului", "lui", "ata", "atul", "ati", "at", "ul", "ilor", "s", "es", "ed", "er", "ers", "ing",
))
EXTERNAL_NOTE = "[external action: needs the owner's confirmation]"
MCP_NOTE = "[connection not checked]"
MAX_PARENTS = 8
MAX_SETTINGS_BYTES = 1024 * 1024
_CEDILLA = str.maketrans({"ş": "ș", "Ş": "Ș", "ţ": "ț", "Ţ": "Ț"})
_FENCE = re.compile(r"(```|~~~).*?(\1|\Z)", re.S)
_INLINE = re.compile(r"`[^`\n]*`")
_TOKEN = re.compile(r"[a-z0-9]+\*?")


def fold(text: str) -> str:
    """Lowercase, diacritics stripped, format chars removed (the same idea as the registry's fold)."""
    s = unicodedata.normalize("NFKC", str(text))
    s = "".join(c for c in s if unicodedata.category(c) != "Cf")
    s = unicodedata.normalize("NFKD", s.translate(_CEDILLA).casefold())
    return "".join(c for c in s if not unicodedata.combining(c))


def tokens(text: str) -> list[str]:
    return _TOKEN.findall(fold(text))


def owner_text(prompt: str) -> str:
    """The owner's own words: no fenced code, no inline code, no quoted ('>') lines."""
    text = _FENCE.sub(" ", str(prompt)[: MAX_PROMPT_CHARS * 3])
    text = _INLINE.sub(" ", text)
    kept = [ln for ln in text.splitlines() if not ln.lstrip().startswith(">")]
    return "\n".join(kept)[:MAX_PROMPT_CHARS]


def _tok_match(trig: str, word: str) -> bool:
    if trig.endswith("*"):
        return word.startswith(trig[:-1])
    if word == trig:
        return True
    return len(trig) >= 4 and word.startswith(trig) and word[len(trig):] in SUFFIXES


def _phrase_spans(phrase: list[str], words: list[str]) -> list[list[int]]:
    """The word positions of every occurrence of `phrase` (one list of indices per occurrence)."""
    n = len(words)
    first = phrase[0]
    spans = []
    for i in range(n):
        if not _tok_match(first, words[i]):
            continue
        pos, hit = i, [i]
        for t in phrase[1:]:
            for j in range(pos + 1, min(n, pos + 2 + GAP)):
                if _tok_match(t, words[j]):
                    pos = j
                    hit.append(j)
                    break
            else:
                break
        else:
            spans.append(hit)
    return spans


def _phrase_hits(phrase: list[str], words: list[str]) -> bool:
    return bool(_phrase_spans(phrase, words))


def _veto_hit(veto, veto_words: list[str]) -> bool | None:
    """True when a veto phrase occurs; None when the veto field is malformed (the caller fails closed)."""
    if veto is None:
        return False
    if not isinstance(veto, (list, tuple)) or not all(isinstance(v, (list, tuple)) and v
                                                      and all(isinstance(t, str) and t for t in v) for v in veto):
        return None
    return any(_phrase_hits(list(v), veto_words) for v in veto)


def score_entry(entry: dict, words: list[str], veto_words: list[str] | None = None) -> tuple[float, list[str]]:
    """(score, matched triggers). A veto phrase drops the entry (it is checked against `veto_words`, the tokens of
    the RAW prompt, default `words`; a malformed veto field fails closed); each distinct negative phrase present
    subtracts NEG_PENALTY and masks its words."""
    hit = _veto_hit(entry.get("veto"), words if veto_words is None else veto_words)
    if hit is None or hit:
        return 0.0, []
    s, why = 0.0, []
    masked: set[int] = set()
    for neg in sorted({tuple(n) for n in entry.get("negative") or () if n}):
        spans = _phrase_spans(list(neg), words)
        if spans:
            s -= NEG_PENALTY
            for sp in spans:
                masked.update(sp)
    if masked:
        words = ["" if i in masked else w for i, w in enumerate(words)]
    for ph in entry.get("phrases") or ():
        if _phrase_hits(ph, words):
            s += 3.0
            why.append(" ".join(ph))
    for ph in entry.get("fm_phrases") or ():
        if _phrase_hits(ph, words):
            s += 1.5
            why.append(" ".join(ph))
    seen = set()
    for w in entry.get("words") or ():
        if w not in seen and any(_tok_match(w, x) for x in words):
            seen.add(w)
            s += 1.0
            why.append(w)
    return s, why


_CACHE: dict = {}


def load(path) -> dict:
    p = Path(path)
    key = str(p)
    st = p.stat()
    sig = (st.st_mtime_ns, st.st_size)
    hit = _CACHE.get(key)
    if hit and hit[0] == sig:
        return hit[1]
    data = json.loads(p.read_text(encoding="utf-8"))
    if not isinstance(data, dict) or not isinstance(data.get("entries"), list):
        raise ValueError("capabilities.json has no entries")
    _CACHE[key] = (sig, data)
    return data


def bases() -> list[Path]:
    """Folders that may hold `.claude/` or `.agents/`: the project with its parents up to the repository root, then the
    user's home."""
    here = Path(os.environ.get("CLAUDE_PROJECT_DIR") or os.getcwd())
    out = []
    for p in (here, *here.parents)[:MAX_PARENTS]:
        out.append(p)
        if (p / ".git").exists():
            break
    return list(dict.fromkeys([*out, Path.home()]))


def is_present(entry: dict, roots: list[Path]) -> bool:
    """False only for a skill or agent whose file is in none of the known folders."""
    kind, name = entry["kind"], entry["name"]
    if kind == "skill":
        own = Path(__file__).resolve().parents[2]  # the folder that holds this skill and its siblings
        extra = os.environ.get("PROMPT_DIRECTOR_SKILLS_DIR")
        dirs = [own, *([Path(extra)] if extra else []), *(r / d / "skills" for r in roots for d in (".claude", ".agents"))]
        return any(os.path.isfile(d / name / "SKILL.md") for d in dirs)
    if kind == "agent":
        extra = os.environ.get("PROMPT_DIRECTOR_AGENTS_DIR")
        dirs = [*([Path(extra)] if extra else []), *(r / ".claude" / "agents" for r in roots)]
        return any(os.path.isfile(d / f"{name}.md") for d in dirs)
    return True


def hook_commands(roots: list[Path]) -> str:
    """The UserPromptSubmit hook commands of the project and user settings files, as one text; '' when there are none."""
    out = []
    for f in (r / ".claude" / n for r in roots for n in ("settings.json", "settings.local.json")):
        try:
            if f.stat().st_size <= MAX_SETTINGS_BYTES:
                groups = json.loads(f.read_text(encoding="utf-8-sig"))["hooks"]["UserPromptSubmit"]
                out += [json.dumps(h, ensure_ascii=False) for g in groups for h in g["hooks"]]
        except Exception:
            continue  # no such file, or no such hook in it
    return "\n".join(out).replace("\\\\", "/")


def match(prompt: str, data: dict, limit: int = MAX_HINTS, veto_text: str | None = None, present=None) -> list[dict]:
    """Top `limit` non-silent candidates above the threshold, best first: entry fields plus score and reason.
    `present(entry)` false drops the entry before ranking, so it neither takes a place nor suppresses a sibling.
    Triggers are scored on the owner's own words; vetoes are checked on the raw prompt (code, fences, quotes and,
    via `veto_text`, pasted text included) so a quoted or code-wrapped forbidden target still vetoes."""
    words = tokens(owner_text(prompt))
    if not words:
        return []
    raw = str(prompt)[: MAX_PROMPT_CHARS * 3]
    if veto_text:
        raw += " " + str(veto_text)[: MAX_PROMPT_CHARS * 3]
    veto_words = tokens(raw)
    scored = []
    for e in data["entries"]:
        s, why = score_entry(e, words, veto_words)
        if s >= THRESHOLD and (present is None or e.get("silent") or present(e)):
            scored.append((s + 0.1 * float(e.get("priority") or 0), e["id"], e, s, why))
    scored.sort(key=lambda t: (-t[0], t[1]))
    hit_ids = {t[1] for t in scored}
    out, seen = [], set()
    for _rank, ident, e, s, why in scored:
        if e.get("silent") or ident in seen:
            continue
        if any(x in hit_ids for x in e.get("suppressed_by") or ()):
            continue
        seen.add(ident)
        out.append(dict(e, score=round(s, 1), reason=", ".join(why[:3])))
        if len(out) >= limit:
            break
    return out


_STRUCT = str.maketrans({c: " " for c in "[];()"})


def _plain(text) -> str:
    """Text for the block with the block's own delimiters removed, so it cannot fake a second entry or note."""
    return " ".join(str(text).translate(_STRUCT).split())


def format_block(cands: list[dict]) -> str:
    """The compact candidate block appended to the intake context (English, fact-like, no commands)."""
    parts = []
    for e in cands:
        part = f"{e['kind']} {e['name']} ({_plain(e['why'])})"
        if e.get("own_hook"):
            part += " [own hook line also present]"
        if e["kind"] == "mcp":
            part += " " + MCP_NOTE
        if e.get("risk") == "external-action":
            part += " " + EXTERNAL_NOTE
        if e.get("note"):
            part += f" [{_plain(e['note'])}]"
        parts.append(part)
    head = ("prompt-director (capabilities): candidates matched on the owner's own words - advisory input for the "
            "compiler, which may drop or add entries from capabilities.json - ")
    out = head
    for n, part in enumerate(parts):
        trial = out + ("; " if n else "") + part
        if len(trial) > MAX_BLOCK:
            break  # whole entries only: never cut through an entry or lose its external-action marker
        out = trial
    return out if out != head else ""


def candidates_block(prompt: str, path, veto_text: str | None = None) -> str:
    """The block for `prompt`, or '' (no match, missing/bad registry, any error)."""
    try:
        roots = bases()
        found = match(prompt, load(path), veto_text=veto_text, present=lambda e: is_present(e, roots))
        if any(e.get("own_hook") for e in found):
            commands = hook_commands(roots)
            found = [dict(e, own_hook=f"/{e['name']}/" in commands) if e.get("own_hook") else e for e in found]
        return format_block(found) if found else ""
    except Exception:
        return ""
