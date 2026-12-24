#!/usr/bin/env python3
"""Generate capabilities.json: the owner's skills, MCP servers and agents the prompt compiler can pick from.

    python build_capabilities.py [--skill-dir <prompt-director>] [--skills-dir <dir>] [--agents-dir <dir>] [--check [--strict]]

Defaults: skill-dir = the folder above this file, skills-dir = its parent (.claude/skills), agents-dir = ../agents.
Inputs (nothing else is read, so the output is deterministic: same inputs, same bytes):
  * every <skills-dir>/<name>/SKILL.md frontmatter (name, description, when_to_use) and every <agents-dir>/<name>.md;
  * capabilities.overrides.json: hand-written owner rules (why-line, risk, triggers RO/EN, negative triggers,
    veto = owner hard rules that drop the entry, own_hook, silent, suppressed_by, notes) and the MCP servers,
    which have no SKILL.md.
Every override entry is always in the registry (a skill that lives only in user scope still needs its triggers); the
frontmatter only adds weak phrases and supplies entries for skills/agents that have no override yet. Plugin and
marketplace skills (synced/, anything listed in overrides "exclude") are never included. The committed file is built
from the vault tree; `--check` re-verifies it (parses, overrides hash matches; `--strict` also demands byte equality
with a fresh build, which only holds on the vault layout).
"""
from __future__ import annotations

import argparse
import codecs
import hashlib
import json
import re
import sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from capability_match import fold  # noqa: E402

SCHEMA = 1
CAP_NAME = "capabilities.json"
OVERRIDES_NAME = "capabilities.overrides.json"
KINDS = ("skill", "mcp", "agent")
RISKS = ("read", "local-write", "external-action")
_ENTRY_KEYS = {"why", "risk", "own_hook", "silent", "priority", "phrases", "words", "negative", "veto", "suppressed_by", "note"}
_TOP_KEYS = {"schema", "comment", "exclude", "entries"}
MAX_WHY, MAX_NOTE, MAX_FM_PHRASES = 72, 80, 10
MAX_FM_BYTES = 65536
_QUOTED = re.compile(r"[\"“]([^\"”<>\\/]{3,40})[\"”]")


def parse_frontmatter(path: Path) -> dict:
    """name / description / when_to_use from a SKILL.md or agent .md; folded block scalars ('>-', '|') supported."""
    with path.open("rb") as fh:  # frontmatter is untrusted data: read a bounded head only
        # incremental, non-final: a multibyte char cut by the read limit is not an error; invalid bytes still raise
        lines = codecs.getincrementaldecoder("utf-8-sig")().decode(fh.read(MAX_FM_BYTES), final=False).splitlines()
    out: dict[str, str] = {}
    if not lines or lines[0].strip() != "---":
        return out
    key = None
    for line in lines[1:]:
        if line.strip() == "---":
            break
        m = re.match(r"^([A-Za-z_][\w-]*):\s*(.*)$", line)
        if m and not line.startswith((" ", "\t")):
            key, val = m.group(1), m.group(2).strip()
            if val in (">", ">-", "|", "|-", ">+", "|+"):
                val = ""
            out[key] = val
        elif key and line.startswith((" ", "\t")):
            out[key] = (out.get(key, "") + " " + line.strip()).strip()
    def unquote(v: str) -> str:
        return v[1:-1] if len(v) >= 2 and v[0] == v[-1] and v[0] in "\"'" else v
    return {k: unquote(out[k]) for k in ("name", "description", "when_to_use") if k in out}


def _fm_phrases(fm: dict) -> list[list[str]]:
    seen: list[list[str]] = []
    for field in ("description", "when_to_use"):
        for m in _QUOTED.finditer(fm.get(field, "")):
            toks = _toks(m.group(1))
            if toks and len("".join(toks)) >= 4 and toks not in seen and len(toks) <= 5:
                seen.append(toks)
    return seen[:MAX_FM_PHRASES]


def _toks(text: str) -> list[str]:
    return re.findall(r"[a-z0-9]+\*?", fold(text))


def _first_sentence(text: str) -> str:
    text = re.split(r"(?<=[.!?])\s", text.strip(), maxsplit=1)[0]
    return (text[: MAX_WHY - 1].rstrip() + "…") if len(text) > MAX_WHY else text


def load_overrides(path: Path) -> dict:
    ov = json.loads(path.read_text(encoding="utf-8"))
    if not isinstance(ov, dict) or set(ov) - _TOP_KEYS:
        raise ValueError(f"{path.name}: top-level keys must be within {sorted(_TOP_KEYS)}")
    if ov.get("schema") != SCHEMA:
        raise ValueError(f"{path.name}: schema must be {SCHEMA}")
    for ident, e in (ov.get("entries") or {}).items():
        kind, _, name = ident.partition(":")
        if kind not in KINDS or not name:
            raise ValueError(f"{path.name}: bad id {ident!r} (want kind:name, kind in {KINDS})")
        if not isinstance(e, dict) or set(e) - _ENTRY_KEYS:
            raise ValueError(f"{path.name}: {ident}: keys must be within {sorted(_ENTRY_KEYS)}")
        if not isinstance(e.get("why"), str) or not e["why"] or len(e["why"]) > MAX_WHY:
            raise ValueError(f"{path.name}: {ident}: 'why' must be 1..{MAX_WHY} chars")
        if len(e.get("note", "")) > MAX_NOTE:
            raise ValueError(f"{path.name}: {ident}: 'note' over {MAX_NOTE} chars")
        if e.get("risk") not in RISKS:
            raise ValueError(f"{path.name}: {ident}: risk must be one of {RISKS}")
        for k in ("phrases", "words", "negative", "veto", "suppressed_by"):
            if not isinstance(e.get(k, []), list) or not all(isinstance(x, str) and x for x in e.get(k, [])):
                raise ValueError(f"{path.name}: {ident}: {k} must be a list of non-empty strings")
        for k in ("veto", "negative"):  # an entry without word tokens ("...") would silently never fire
            for x in e.get(k, []):
                if not _toks(x):
                    raise ValueError(f"{path.name}: {ident}: {k} entry {x!r} has no word tokens")
    return ov


def _entry(ident: str, ov: dict | None, fm: dict) -> dict:
    kind, _, name = ident.partition(":")
    ov = ov or {}
    why = ov.get("why") or _first_sentence(fm.get("description", "")) or name
    return {
        "id": ident, "kind": kind, "name": name, "why": why,
        "risk": ov.get("risk", "local-write"),
        "own_hook": bool(ov.get("own_hook", False)),
        "silent": bool(ov.get("silent", False)),
        "priority": int(ov.get("priority", 0)),
        "phrases": [t for t in (_toks(p) for p in ov.get("phrases", [])) if t],
        "words": sorted({w for w in (" ".join(_toks(x)) for x in ov.get("words", [])) if w and " " not in w}),
        "fm_phrases": _fm_phrases(fm),
        "negative": [t for t in (_toks(p) for p in ov.get("negative", [])) if t],
        "veto": [t for t in (_toks(p) for p in ov.get("veto", [])) if t],
        "suppressed_by": sorted(ov.get("suppressed_by", [])),
        "note": ov.get("note", ""),
    }


def _discover(skills_dir: Path | None, agents_dir: Path | None, exclude: set[str]) -> dict[str, dict]:
    found: dict[str, dict] = {}
    if skills_dir and skills_dir.is_dir():
        for d in sorted(skills_dir.iterdir(), key=lambda p: p.name):
            if d.name in exclude or d.name.startswith((".", "_")) or not (d / "SKILL.md").is_file():
                continue
            found[f"skill:{d.name}"] = parse_frontmatter(d / "SKILL.md")
    if agents_dir and agents_dir.is_dir():
        for f in sorted(agents_dir.glob("*.md"), key=lambda p: p.name):
            if f.stem in exclude:
                continue
            found[f"agent:{f.stem}"] = parse_frontmatter(f)
    return found


def _canon(obj) -> str:
    return json.dumps(obj, sort_keys=True, ensure_ascii=False, separators=(",", ":"))


def gather(skills_dir: Path | None, agents_dir: Path | None, overrides: Path) -> tuple[dict, dict, list[str]]:
    """(overrides, frontmatter per registry id, sorted ids): everything the registry is derived from."""
    ov = load_overrides(overrides)
    exclude = set(ov.get("exclude") or [])
    found = _discover(skills_dir, agents_dir, exclude)
    ov_entries = ov.get("entries") or {}
    fm_used, ids = {}, []
    for ident in sorted(set(found) | set(ov_entries)):
        kind, _, name = ident.partition(":")
        if name in exclude:
            continue
        fm_used[ident] = {} if kind == "mcp" else found.get(ident, {})
        ids.append(ident)
    return ov, fm_used, ids


def source_hash(ov: dict, fm_used: dict) -> str:
    return hashlib.sha256(_canon({"overrides": ov, "frontmatter": fm_used}).encode("utf-8")).hexdigest()


def installed_source_hash(skills_dir: Path | None, agents_dir: Path | None, overrides: Path) -> str:
    """The source_hash a fresh build would carry (reads only frontmatter heads; no registry is built)."""
    ov, fm_used, _ids = gather(skills_dir, agents_dir, overrides)
    return source_hash(ov, fm_used)


def build(skills_dir: Path | None, agents_dir: Path | None, overrides: Path) -> bytes:
    """capabilities.json bytes. Override entries are always present; frontmatter enriches or adds new skills/agents."""
    ov, fm_used, ids = gather(skills_dir, agents_dir, overrides)
    ov_entries = ov.get("entries") or {}
    entries = [_entry(ident, ov_entries.get(ident), fm_used[ident]) for ident in ids]
    doc = {
        "schema": SCHEMA,
        "overrides_hash": hashlib.sha256(_canon(ov).encode("utf-8")).hexdigest(),
        "source_hash": source_hash(ov, fm_used),
        "entries": entries,
    }
    return (_canon(doc) + "\n").encode("utf-8")


def default_dirs(skill_dir: Path) -> tuple[Path, Path]:
    return skill_dir.parent, skill_dir.parent.parent / "agents"


def write(skill_dir: Path, skills_dir: Path | None = None, agents_dir: Path | None = None) -> Path:
    d_sk, d_ag = default_dirs(skill_dir)
    data = build(skills_dir or d_sk, agents_dir or d_ag, skill_dir / OVERRIDES_NAME)
    out = skill_dir / CAP_NAME
    out.write_bytes(data)
    return out


def check(skill_dir: Path, skills_dir: Path | None = None, agents_dir: Path | None = None, strict: bool = False) -> str:
    """'' when capabilities.json exists, parses, and matches its overrides (strict: equals a fresh build); else the problem."""
    path = skill_dir / CAP_NAME
    if not path.is_file():
        return "capabilities.json is missing"
    try:
        have = path.read_bytes()
        doc = json.loads(have.decode("utf-8"))
        if not isinstance(doc, dict) or not isinstance(doc.get("entries"), list) or doc.get("schema") != SCHEMA:
            return "capabilities.json does not parse as a registry"
        ov = load_overrides(skill_dir / OVERRIDES_NAME)
        want_hash = hashlib.sha256(_canon(ov).encode("utf-8")).hexdigest()
        if doc.get("overrides_hash") != want_hash:
            return "capabilities.json is stale: capabilities.overrides.json changed since it was generated"
        have_ids = {e.get("id") for e in doc["entries"]}
        missing = sorted(set(ov.get("entries") or {}) - have_ids)
        if missing:
            return f"capabilities.json lacks override entries: {', '.join(missing)}"
        if strict:
            d_sk, d_ag = default_dirs(skill_dir)
            want = build(skills_dir or d_sk, agents_dir or d_ag, skill_dir / OVERRIDES_NAME)
            if want != have:
                return "capabilities.json differs from a fresh build of its sources"
    except (OSError, ValueError) as exc:
        return f"capabilities registry does not build: {exc}"
    return ""


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--skill-dir", type=Path, default=Path(__file__).resolve().parent.parent)
    ap.add_argument("--skills-dir", type=Path)
    ap.add_argument("--agents-dir", type=Path)
    ap.add_argument("--check", action="store_true", help="exit 1 when capabilities.json is missing, broken or stale")
    ap.add_argument("--strict", action="store_true", help="with --check: demand byte equality with a fresh build")
    a = ap.parse_args(argv)
    if a.check:
        problem = check(a.skill_dir, a.skills_dir, a.agents_dir, a.strict)
        print("capabilities: ok" if not problem else f"capabilities: {problem}")
        return 1 if problem else 0
    out = write(a.skill_dir, a.skills_dir, a.agents_dir)
    print(f"capabilities: {len(json.loads(out.read_text(encoding='utf-8'))['entries'])} entries -> {out}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
