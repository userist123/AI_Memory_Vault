"""Per-session route state of the Antigravity cost-router hook.

`hook_antigravity.py` writes the route of the current prompt to
~/.gemini/config/cache/cost-router/route-<session_id>.json at PreInvocation and reads it at PreToolUse.
Stdlib only. Every function here swallows its own errors: a broken state file must never block a tool
call. The lock and the atomic write come from hook_shared.py, which the Claude edition has too.

`delegated` and `vault_routed` are monotonic within one prompt: each is a separate marker file
(route-<sid>.delegated, route-<sid>.vault_routed) that a concurrent counter write of the JSON can
never clear. load() ORs them in; only reset() (a new non-trivial prompt) removes them. Each marker
holds the `epoch` (a random nonce reset() puts in the state) of the prompt that set it; a marker
whose content differs from the current epoch is void, so a marker reset() could not delete never
leaks into the next prompt. reset() also prunes cache files older than CACHE_MAX_AGE_SECONDS.
"""
from __future__ import annotations

import json
import os
import re
import sys
import time
import uuid
from pathlib import Path
from typing import Optional

if str(Path(__file__).resolve().parent) not in sys.path:
    sys.path.insert(0, str(Path(__file__).resolve().parent))
from hook_shared import Locked, disabled_by_env, short_lock  # noqa: E402,F401
from hook_shared import read_text as _read_text  # noqa: E402
from hook_shared import write_json as _write_json  # noqa: E402

VAULT_GATED_CLASSES = {"implement", "review", "design", "frontier"}
DIRECT_MARK = "#direct"
FREE_MAIN_CALLS = 3  # one-minute work stays in the main session
MARKERS = ("delegated", "vault_routed")
CACHE_MAX_AGE_SECONDS = 7 * 86400
STATE_FORMAT = 1  # written by save(); a state with another number is unknown, one without the field predates it


def state_dir() -> Path:
    return Path.home() / ".gemini" / "config" / "cache" / "cost-router"


def state_path(session_id) -> Optional[Path]:
    sid = str(session_id or "").strip()
    if not sid or not re.fullmatch(r"[A-Za-z0-9_.-]{1,128}", sid) or sid in {".", ".."}:
        return None
    return state_dir() / f"route-{sid}.json"


def marker_path(session_id, name: str) -> Optional[Path]:
    path = state_path(session_id)
    return None if path is None or name not in MARKERS else path.with_suffix("." + name)


def mark(session_id, name: str) -> bool:
    """Set a monotonic flag for the current prompt. Returns False on any error."""
    path = marker_path(session_id, name)
    if path is None:
        return False
    state = load(session_id)
    epoch = str((state or {}).get("epoch") or "")
    if not epoch:
        return False  # no current prompt to attach the flag to
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(epoch, encoding="utf-8")
        return True
    except Exception:
        return False


def _marker_valid(session_id, name: str, epoch: str) -> bool:
    try:
        path = marker_path(session_id, name)
        return bool(epoch) and path is not None and _read_text(path).strip() == epoch
    except Exception:
        return False


def load(session_id) -> Optional[dict]:
    path = state_path(session_id)
    if path is None:
        return None
    try:
        data = json.loads(_read_text(path))
    except (OSError, ValueError):
        return None
    if not isinstance(data, dict) or data.get("format", STATE_FORMAT) != STATE_FORMAT:
        return None
    epoch = str(data.get("epoch") or "")
    for name in MARKERS:
        data[name] = bool(data.get(name)) or _marker_valid(session_id, name, epoch)
    return data


def prune_cache(keep: Optional[Path] = None, max_age: float = CACHE_MAX_AGE_SECONDS) -> None:
    """Best effort: delete route-* files older than max_age seconds. Never raises. A state under the owner's typed #local
    stays: only the owner ends that, not a pause."""
    try:
        cutoff = time.time() - max_age
        for path in state_dir().glob("route-*"):
            try:
                if keep is not None and path.stem == keep.stem:
                    continue
                if path.is_file() and path.stat().st_mtime < cutoff \
                        and not (path.suffix == ".json" and _read_json(path, {}).get("local_mark") is True):
                    path.unlink()
            except Exception:
                continue
    except Exception:
        pass


def reset(session_id, state: dict) -> bool:
    """Replace the state for a new prompt. A fresh epoch voids every marker of the previous prompt
    even when deleting it fails; deletion is only tidiness. Old cache files are pruned."""
    state = dict(state)
    state["epoch"] = uuid.uuid4().hex
    with short_lock(state_path(session_id)):
        for name in MARKERS:
            path = marker_path(session_id, name)
            if path is not None:
                try:
                    path.unlink()
                except Exception:
                    pass  # void anyway: its content is the old epoch
        ok = save(session_id, state)
    prune_cache(keep=state_path(session_id))
    return ok


def save(session_id, state: dict) -> bool:
    """Atomic write. Returns False on any error."""
    return _write_json(state_path(session_id), {**state, "format": STATE_FORMAT})


def _session_json(session_id, suffix: str) -> Optional[Path]:
    path = state_path(session_id)
    return None if path is None else path.with_suffix(suffix)


def _read_json(path: Optional[Path], default):
    try:
        value = json.loads(_read_text(path)) if path is not None else default
        return value if isinstance(value, type(default)) else default
    except Exception:
        return default


def add_routed_class(session_id, task_class) -> bool:
    """Session-level route receipt cache: the Vault router ran for this task class in this session.
    Unlike the per-prompt markers, reset() keeps it; prune_cache() drops it with the session."""
    if not task_class:
        return False
    path = _session_json(session_id, ".routed_classes")
    classes = _read_json(path, [])
    if task_class in classes:
        return True
    return _write_json(path, sorted(set(classes) | {str(task_class)}))


def class_routed(session_id, task_class) -> bool:
    return bool(task_class) and task_class in _read_json(_session_json(session_id, ".routed_classes"), [])


def resume_count(session_id, agent_id: str, current_step_idx: Optional[int] = None) -> int:
    try:
        data = _read_json(_session_json(session_id, ".resumes"), {})
        if current_step_idx is not None:
            step_key = f"{agent_id}:{current_step_idx}"
            if step_key in data.get("_steps", {}):
                return max(0, int(data.get(agent_id, 0)) - 1)
        return int(data.get(agent_id, 0))
    except (TypeError, ValueError):
        return 0


def record_resume(session_id, agent_id: str, step_idx: Optional[int] = None) -> bool:
    """Increment the resume counter of one subagent, once per step. Read-modify-write under a cross-process lock,
    so parallel hook processes lose no increment; False when the lock or the write fails."""
    path = _session_json(session_id, ".resumes")
    if path is None:
        return False
    with Locked(path) as lock:
        if not lock.acquired:
            return False
        counts = _read_json(path, {})
        if step_idx is not None:
            steps = counts.get("_steps") if isinstance(counts.get("_steps"), dict) else {}
            if f"{agent_id}:{step_idx}" in steps:
                return True
            counts["_steps"] = {**steps, f"{agent_id}:{step_idx}": True}
        try:
            counts[agent_id] = int(counts.get(agent_id, 0)) + 1
        except (TypeError, ValueError):
            counts[agent_id] = 1
        return _write_json(path, counts)


def new_state(task_class: str, model: Optional[str], subagent: Optional[str], prompt_hash: str,
              direct: bool = False) -> dict:
    return {"task_class": task_class, "model": model, "subagent": None if direct else subagent,
            "prompt_hash": prompt_hash, "delegated": False, "main_calls": 0, "vault_routed": False,
            "direct": bool(direct)}


def enforcement_disabled() -> bool:
    return os.environ.get("COST_ROUTER_ENFORCE", "").strip() == "0"


def project_dir(data: Optional[dict] = None) -> Path:
    env = os.environ.get("CLAUDE_PROJECT_DIR")
    if env:
        return Path(env)
    if isinstance(data, dict):
        wpaths = data.get("workspacePaths")
        if isinstance(wpaths, list) and wpaths and isinstance(wpaths[0], str) and wpaths[0].strip():
            return Path(wpaths[0].strip())
        cwd = data.get("cwd")
        if cwd:
            return Path(cwd)
    return Path.cwd()


def in_vault(data: Optional[dict] = None) -> bool:
    try:
        return (project_dir(data) / "03_IMPLEMENTATION" / "packages" / "routing" / "route_cli.py").is_file()
    except Exception:
        return False
