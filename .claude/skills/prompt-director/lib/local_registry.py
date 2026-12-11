"""Pick the capability registry the hook should use: the shipped capabilities.json, or a local cache.

The shipped capabilities.json is built in the vault. The owner's PC has extra skills and agents, so its installed
sources hash differently. This module computes the source hash of the INSTALLED sources (skills dir = parent of the
skill dir, agents dir = ../agents of that, or the env overrides below). Equal to the shipped hash -> shipped file.
Otherwise a cache outside the skill folder (default ~/.claude/prompt-director.capabilities.json, so skill sync never
sees a conflict) is used, rebuilt with the same builder and the same overrides when missing or when its source_hash
differs or it was made by other builder code (builder_hash). Written atomically (temp + os.replace). Hard time budget; on any error or timeout: the shipped file.
Never raises, never blocks the prompt. Vetoes live in the overrides and are copied into every build, so they win
in the cache exactly as in the shipped file.

Env overrides (tests, unusual layouts): PROMPT_DIRECTOR_SKILLS_DIR, PROMPT_DIRECTOR_AGENTS_DIR, PROMPT_DIRECTOR_CACHE;
PROMPT_DIRECTOR_LOCAL=0 disables the local cache.
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
import os
import sys
import tempfile
import threading
from pathlib import Path

BUDGET_SECONDS = 1.5
CACHE_NAME = "prompt-director.capabilities.json"


def _shipped_hash(shipped: Path) -> str:
    doc = json.loads(shipped.read_text(encoding="utf-8"))
    return str(doc.get("source_hash", ""))


def _builder_hash(builder: Path, schema: int) -> str:
    """Identity of the builder code: a cache built by other builder code (e.g. before vetoes were copied) is stale."""
    h = hashlib.sha256()
    h.update(builder.read_bytes())
    h.update(b"|schema=" + str(schema).encode("ascii"))
    return h.hexdigest()  # overrides bytes are already part of source_hash


def _cache_valid(cache: Path, want_source: str, want_builder: str, schema: int) -> bool:
    try:
        doc = json.loads(cache.read_text(encoding="utf-8"))
        return (isinstance(doc, dict) and doc.get("schema") == schema and isinstance(doc.get("entries"), list)
                and doc.get("source_hash") == want_source and doc.get("builder_hash") == want_builder)
    except Exception:
        return False


def _write_atomic(target: Path, data: bytes) -> None:
    target.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp = tempfile.mkstemp(prefix=target.name + ".", suffix=".tmp", dir=str(target.parent))
    try:
        with os.fdopen(fd, "wb") as fh:
            fh.write(data)
        os.replace(tmp, target)
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


def _resolve(skill_dir: Path, skills_dir, agents_dir, cache) -> Path:
    shipped = skill_dir / "capabilities.json"
    lib = skill_dir / "lib"
    sys.path.insert(0, str(lib))
    try:  # load the builder that ships next to this skill (not whatever module of that name is already imported)
        spec = importlib.util.spec_from_file_location("pd_local_build_capabilities", lib / "build_capabilities.py")
        bc = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(bc)
    finally:
        sys.path.remove(str(lib))
    d_sk, d_ag = bc.default_dirs(skill_dir)
    skills_dir = Path(skills_dir or os.environ.get("PROMPT_DIRECTOR_SKILLS_DIR") or d_sk)
    agents_dir = Path(agents_dir or os.environ.get("PROMPT_DIRECTOR_AGENTS_DIR") or d_ag)
    cache = Path(cache or os.environ.get("PROMPT_DIRECTOR_CACHE") or Path.home() / ".claude" / CACHE_NAME)
    overrides = skill_dir / bc.OVERRIDES_NAME
    want = bc.installed_source_hash(skills_dir, agents_dir, overrides)
    if want == _shipped_hash(shipped):
        return shipped
    want_builder = _builder_hash(lib / "build_capabilities.py", bc.SCHEMA)
    if _cache_valid(cache, want_source=want, want_builder=want_builder, schema=bc.SCHEMA):
        return cache
    data = bc.build(skills_dir, agents_dir, overrides)
    doc = json.loads(data.decode("utf-8"))
    if doc.get("source_hash") != want:
        return shipped  # sources changed while building; use the shipped file this time
    doc["builder_hash"] = want_builder
    data = (bc._canon(doc) + chr(10)).encode("utf-8")
    _write_atomic(cache, data)
    return cache


def registry_path(skill_dir, skills_dir=None, agents_dir=None, cache=None, budget: float = BUDGET_SECONDS) -> Path:
    """Path of the registry to use. Always returns the shipped file on error or when over `budget` seconds."""
    skill_dir = Path(skill_dir)
    shipped = skill_dir / "capabilities.json"
    if os.environ.get("PROMPT_DIRECTOR_LOCAL") == "0":  # kill switch: shipped file only
        return shipped
    box: list[Path] = []

    def work():
        try:
            box.append(_resolve(skill_dir, skills_dir, agents_dir, cache))
        except BaseException:
            pass

    t = threading.Thread(target=work, daemon=True)
    t.start()
    t.join(budget)
    return box[0] if box and not t.is_alive() else shipped
