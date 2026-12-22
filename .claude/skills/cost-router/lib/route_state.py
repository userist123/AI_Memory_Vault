"""Per-session route state shared by the cost-router hooks.

The UserPromptSubmit hook writes the route of the current prompt to
~/.claude/cache/cost-router/route-<session_id>.json; the PreToolUse hooks read it to make the route
binding (hook_enforce_route.py) and to mark delegation (hook_agent_model.py). Stdlib only. Every
function here swallows its own errors: a broken state file must never block a tool call.

`delegated`, `vault_routed` and `delegation_denied` (the Agent gate refused a spawn) are monotonic
within one prompt: each is a separate marker file (route-<sid>.delegated, ...) that a concurrent counter write of the JSON can
never clear. load() ORs them in and save() leaves them out; only reset() (a new prompt) removes
them. Each marker holds the `epoch` (a random nonce reset() puts in the state) of the prompt that
set it; a marker whose content differs from the current epoch is void, so a marker reset() could
not delete never leaks into the next prompt. reset() also prunes cache files older than
CACHE_MAX_AGE_SECONDS.

A load/change/save goes inside `state_lock()`, so parallel tool calls lose no count.
"""
from __future__ import annotations

import json
import os
import re
import sys
import time
import uuid
from contextlib import contextmanager
from pathlib import Path
from typing import Optional

VAULT_GATED_CLASSES = {"implement", "review", "design", "frontier"}
DIRECT_MARK = "#direct"
FREE_MAIN_CALLS = 3  # one-minute work stays in the main session
MARKERS = ("delegated", "vault_routed", "delegation_denied")
CACHE_MAX_AGE_SECONDS = 7 * 86400
STATE_FORMAT = 1  # written by save(); a state with another number is unknown, one without the field predates it


def read_payload() -> dict:
    """The hook input on stdin as a dict; {} when it is JSON but not an object. ValueError when it is not JSON.
    Read as bytes: the harness writes UTF-8 whatever code page Python picks for stdin (cp1252 on Windows), and one
    undecodable byte must not cost the whole payload."""
    stream = getattr(sys.stdin, "buffer", None)
    if stream is None:  # a text stream put in place of stdin
        text = sys.stdin.read().removeprefix("\ufeff")
    else:
        text = stream.read().removeprefix(b"\xef\xbb\xbf").decode("utf-8", "replace")
    data = json.loads(text)
    return data if isinstance(data, dict) else {}


def state_dir() -> Path:
    return Path.home() / ".claude" / "cache" / "cost-router"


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
        return bool(epoch) and path is not None and path.read_text(encoding="utf-8").strip() == epoch
    except Exception:
        return False


def load(session_id) -> Optional[dict]:
    path = state_path(session_id)
    if path is None:
        return None
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    if not isinstance(data, dict) or type(data.get("format", STATE_FORMAT)) is not int \
            or data.get("format", STATE_FORMAT) != STATE_FORMAT:
        return None
    epoch = str(data.get("epoch") or "")
    for name in MARKERS:
        data[name] = bool(data.get(name)) or _marker_valid(session_id, name, epoch)
    return data


def prune_cache(keep: Optional[Path] = None, max_age: float = CACHE_MAX_AGE_SECONDS) -> None:
    """Best effort: delete route-* files older than max_age seconds. Never raises."""
    try:
        cutoff = time.time() - max_age
        for path in state_dir().glob("route-*"):
            try:
                if keep is not None and path.stem == keep.stem:
                    continue
                if path.is_file() and path.stat().st_mtime < cutoff:
                    path.unlink()
            except Exception:
                continue
    except Exception:
        pass


def reset(session_id, state: dict) -> bool:
    """Replace the state for a new prompt. A fresh epoch voids every marker of the previous prompt
    even when deleting it fails; deletion is only tidiness. The new prompt has its own budget: no main-session call
    is counted yet and a refused dispatch is forgotten. A follow-up passes the state it continues: `delegated` stays
    true in it, because the session is still integrating what the subagent returned and a second spawn for the same
    task would only cost more (`vault_routed` likewise); new_state() has both false. Old cache files are pruned."""
    state = dict(state)
    state["epoch"] = uuid.uuid4().hex
    state["main_calls"] = 0
    with state_lock(session_id):
        for name in MARKERS:
            path = marker_path(session_id, name)
            wanted, state[name] = name != "delegation_denied" and bool(state.get(name)), False
            try:
                if path is None:
                    continue
                if wanted:
                    path.parent.mkdir(parents=True, exist_ok=True)
                    path.write_text(state["epoch"], encoding="utf-8")
                else:
                    path.unlink()
            except Exception:
                pass  # void anyway: its content is the old epoch
        ok = save(session_id, state)
    prune_cache(keep=state_path(session_id))
    return ok


def save(session_id, state: dict) -> bool:
    """Atomic write (temp file + os.replace in the same directory). Returns False on any error. A flag that load()
    read from a marker file is not copied into the JSON, where it would outlive the marker's prompt."""
    epoch = str(state.get("epoch") or "")
    out = {**state, "format": STATE_FORMAT}
    for name in MARKERS:
        if out.get(name) and _marker_valid(session_id, name, epoch):
            out[name] = False
    return _write_json(state_path(session_id), out)


def _session_json(session_id, suffix: str) -> Optional[Path]:
    path = state_path(session_id)
    return None if path is None else path.with_suffix(suffix)


def _read_json(path: Optional[Path], default):
    try:
        value = json.loads(path.read_text(encoding="utf-8")) if path is not None else default
        return value if isinstance(value, type(default)) else default
    except Exception:
        return default


def _write_json(path: Optional[Path], value) -> bool:
    """Atomic JSON write. On Windows os.replace raises PermissionError while another hook process holds
    the target, so it is retried with a short backoff (10 ms * 2**i, up to 8 tries, 0.3 s in total);
    the temp file is always removed on failure."""
    if path is None:
        return False
    tmp = None
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        tmp = path.with_name(path.name + f".{uuid.uuid4().hex[:8]}.tmp")
        tmp.write_text(json.dumps(value), encoding="utf-8")
        waited = 0.0
        for i in range(8):
            try:
                os.replace(tmp, path)
                return True
            except PermissionError:
                delay = min(0.01 * 2 ** i, 0.3 - waited)
                if i == 7 or delay <= 0:
                    raise
                time.sleep(delay)
                waited += delay
    except Exception:
        pass
    if tmp is not None:
        try:
            tmp.unlink(missing_ok=True)
        except Exception:
            pass
    return False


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


def set_session_model(session_id, model) -> bool:
    """The session's main model (SessionStart payload `model`); session-level, kept across prompts."""
    if not model or not isinstance(model, str):
        return False
    return _write_json(_session_json(session_id, ".session_model"), {"model": model[:80]})


def session_model(session_id) -> Optional[str]:
    value = _read_json(_session_json(session_id, ".session_model"), {}).get("model")
    return value if isinstance(value, str) and value else None


def _settings_model(path) -> Optional[str]:
    try:
        value = json.loads(Path(path).read_text(encoding="utf-8")).get("model")
    except Exception:
        return None
    return value.strip()[:80] if isinstance(value, str) and value.strip() else None


def resolve_session_model_ex(session_id, data: Optional[dict] = None, transcript_path=None):
    """(model, source) with source in {payload, transcript, stored, env, settings, none}. Precedence: (1) hook payload
    `model`; (2) last assistant `message.model` in the transcript tail (wins over a stale stored value); (3) stored
    session_model, only when the transcript has none; (4) env ANTHROPIC_MODEL; (5) `model` of .claude/settings.local.json,
    .claude/settings.json (project) then ~/.claude/settings.json (read-only); (6) (None, "none"). A `settings` value is
    only a GUESS (the real model may come from --model or /model): escalation decisions treat `settings`/`none` as
    unknown (fail closed, R5). Never raises; stores a payload/transcript-derived value."""
    try:
        data = data if isinstance(data, dict) else {}
        found = data.get("model") if isinstance(data.get("model"), str) and data.get("model").strip() else None
        if found:
            set_session_model(session_id, found)
            return found.strip()[:80], "payload"
        path = transcript_path or data.get("transcript_path")
        if path:  # the transcript's last assistant model is ground truth: it wins over a stored (stale) value
            try:
                from transcript_usage import last_assistant_model  # noqa: E402
                found = last_assistant_model(path)
            except Exception:
                found = None
            if found:
                set_session_model(session_id, found)
                return found, "transcript"
        stored = session_model(session_id)
        if stored:
            return stored, "stored"
        env_model = os.environ.get("ANTHROPIC_MODEL", "").strip()
        if env_model:  # Claude Code's own env override, below --model but above the settings files
            return env_model[:80], "env"
        proj = project_dir(data)
        for f in (proj / ".claude" / "settings.local.json", proj / ".claude" / "settings.json",
                  Path.home() / ".claude" / "settings.json"):
            found = _settings_model(f)
            if found:
                return found, "settings"  # not stored: a settings default is only a guess, re-read each time
    except Exception:
        return None, "none"
    return None, "none"


def resolve_session_model(session_id, data: Optional[dict] = None, transcript_path=None) -> Optional[str]:
    """The session's main model (display/advisory use); see resolve_session_model_ex for the source."""
    return resolve_session_model_ex(session_id, data, transcript_path)[0]


def set_last_route_sig(session_id, sig) -> bool:
    """Session-level (class, model, subagent) signature of the last emitted/persisted route."""
    return _write_json(_session_json(session_id, ".last_route_sig"), {"sig": str(sig)[:200]})


def last_route_sig(session_id) -> Optional[str]:
    value = _read_json(_session_json(session_id, ".last_route_sig"), {}).get("sig")
    return value if isinstance(value, str) and value else None


def resume_count(session_id, agent_id: str) -> int:
    try:
        return int(_read_json(_session_json(session_id, ".resumes"), {}).get(agent_id, 0))
    except (TypeError, ValueError):
        return 0


LOCK_STALE_SECONDS = 10.0  # a lock file older than this belongs to a hook process that was killed
LOCK_WAIT_SECONDS = 3.0
STATE_LOCK_WAIT_SECONDS = 0.3  # a tool call waits for this long at most


class _Locked:
    """Exclusive O_CREAT|O_EXCL lock file next to `path` for a read-modify-write across hook processes.
    A stale lock (killed holder) is broken after LOCK_STALE_SECONDS; `acquired` is False on timeout."""

    def __init__(self, path: Path, wait: float = LOCK_WAIT_SECONDS):
        self.lock = path.with_name(path.name + ".lock")
        self.wait = wait
        self.fd = None
        self.acquired = False

    def __enter__(self):
        deadline = time.monotonic() + self.wait
        try:
            self.lock.parent.mkdir(parents=True, exist_ok=True)
        except OSError:
            return self
        while True:
            try:
                self.fd = os.open(str(self.lock), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                self.acquired = True
                return self
            except (FileExistsError, PermissionError) as exc:  # Windows: PermissionError while a delete is pending
                if os.name != "nt" and not isinstance(exc, FileExistsError):
                    return self  # a directory we may not write to: waiting changes nothing
                try:
                    if time.time() - self.lock.stat().st_mtime > LOCK_STALE_SECONDS:
                        self.lock.unlink(missing_ok=True)
                        continue
                except OSError:
                    pass
            except OSError:
                return self
            if time.monotonic() >= deadline:
                return self
            time.sleep(0.003)

    def __exit__(self, *exc):
        if self.fd is not None:
            try:
                os.close(self.fd)
            except OSError:
                pass
            try:
                self.lock.unlink(missing_ok=True)
            except OSError:
                pass
        return False


_HELD: set = set()  # lock paths this process already holds, so that reset() can run inside a caller's lock


@contextmanager
def _short_lock(path: Optional[Path]):
    """Best effort: hold the lock of `path`, or go on without it after STATE_LOCK_WAIT_SECONDS. For state whose
    loss costs a miscounted call; budgets use _Locked and fail when the lock cannot be had."""
    if path is None or path in _HELD:
        yield
        return
    with _Locked(path, STATE_LOCK_WAIT_SECONDS):
        _HELD.add(path)
        try:
            yield
        finally:
            _HELD.discard(path)


def state_lock(session_id):
    """Context manager around a load/change/save of the route state (see _short_lock)."""
    return _short_lock(state_path(session_id))


def record_resume(session_id, agent_id: str) -> bool:
    """Increment the resume counter of one subagent. Read-modify-write under a cross-process lock, so
    concurrent hook processes never lose an increment (audit B LOW-6); False when the lock or write fails."""
    path = _session_json(session_id, ".resumes")
    if path is None:
        return False
    with _Locked(path) as lk:
        if not lk.acquired:
            return False
        counts = _read_json(path, {})
        try:
            counts[agent_id] = int(counts.get(agent_id, 0)) + 1
        except (TypeError, ValueError):
            counts[agent_id] = 1
        return _write_json(path, counts)


def reserve_fable_executor(session_id, max_per_session: int):
    """Take one fable-executor slot for this session: (True, count after) when count < max_per_session, else
    (False, count). Read-modify-write under the same cross-process lock as the resume counter, so concurrent Agent
    hooks never exceed the budget. Fails closed: (False, -1) when the session id, the lock or the write fails."""
    path = _session_json(session_id, ".fable_executor")
    if path is None or type(max_per_session) is not int or max_per_session < 1:
        return False, -1
    with _Locked(path) as lk:
        if not lk.acquired:
            return False, -1
        count = 0
        if path.exists():
            try:  # a corrupted or foreign counter never reopens the budget
                data = json.loads(path.read_text(encoding="utf-8"))
                count = data["count"]
                if type(count) is not int:
                    return False, -1
            except Exception:
                return False, -1
        if count < 0:
            return False, -1
        if count >= max_per_session:
            return False, count
        if not _write_json(path, {"count": count + 1, "ts": int(time.time())}):
            return False, -1
        return True, count + 1


SPAWNS_MAX = 64


def record_spawn(session_id, epoch: str, tier: str, stype: str, writer: bool) -> bool:
    """Append one real spawn the Agent hook ALLOWED (its resolved tier, the prompt epoch, whether the agent can write)
    to route-<sid>.spawns, under the same cross-process lock as the resume counter (no lost append under concurrent
    hooks). Bounded to the last SPAWNS_MAX entries. False when the session id, the lock or the write fails.
    Evidence for the fable-executor gate (condition d). It lives in the user cache like every route state: a project
    file cannot create it, but a same-user process (or the main session itself) can edit it (residual, threat E1)."""
    path = _session_json(session_id, ".spawns")
    if path is None or not isinstance(epoch, str) or not epoch:
        return False
    with _Locked(path) as lk:
        if not lk.acquired:
            return False
        data = _read_json(path, {})
        items = data.get("spawns") if isinstance(data, dict) else None
        items = [e for e in items if isinstance(e, dict)] if isinstance(items, list) else []
        items.append({"epoch": epoch, "tier": str(tier or "")[:16], "stype": str(stype or "")[:64],
                      "writer": bool(writer), "ts": int(time.time())})
        return _write_json(path, {"spawns": items[-SPAWNS_MAX:]})


def spawns(session_id) -> list:
    """The recorded real spawns of this session (oldest first); [] when missing or corrupt."""
    data = _read_json(_session_json(session_id, ".spawns"), {})
    items = data.get("spawns") if isinstance(data, dict) else None
    return [e for e in items if isinstance(e, dict)] if isinstance(items, list) else []


SEEN_MAX = 500
USAGE_MAX = 200


def seen_get(session_id, key: str):
    """Value stored for an idempotency key of this session, or None when the key is unseen."""
    return _read_json(_session_json(session_id, ".seen"), {}).get(str(key))


def seen_event(session_id, key: str, value=True, record: bool = True) -> bool:
    """Idempotency marker: True when (session_id, key) was already recorded, else record it (with
    `value`, bounded to the last SEEN_MAX keys) and return False. Missing/corrupt state counts as
    unseen. record=False only peeks. Lives in a sidecar file (route-<sid>.seen) so reset() of the
    per-prompt state cannot clear it. A failed write degrades to 'unseen' (fail open)."""
    path = _session_json(session_id, ".seen")
    if path is None:
        return False
    key = str(key)
    if not record:
        return key in _read_json(path, {})
    with _short_lock(path):
        seen = _read_json(path, {})
        if key in seen:
            return True
        seen[key] = value
        while len(seen) > SEEN_MAX:
            seen.pop(next(iter(seen)))
        _write_json(path, seen)
    return False


def record_agent_usage(session_id, entry: dict) -> bool:
    """Append one per-subagent usage entry as one JSON line to route-<sid>.agent_usage.jsonl.
    Append-only on purpose: no read-modify-write, so parallel hooks cannot lose or tmp-leak entries;
    a single small O_APPEND write is atomic enough for this purpose."""
    path = _session_json(session_id, ".agent_usage.jsonl")
    if path is None:
        return False
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        prefix = ""
        if path.exists() and path.stat().st_size:  # a torn last line (crash mid-write) must not swallow this entry
            with path.open("rb") as fh:
                fh.seek(-1, os.SEEK_END)
                prefix = "" if fh.read(1) == b"\n" else "\n"
        with path.open("a", encoding="utf-8") as fh:
            fh.write(prefix + json.dumps(entry) + "\n")
        return True
    except Exception:
        return False


def agent_usage(session_id) -> list:
    """Recorded entries (last USAGE_MAX); corrupt lines are skipped."""
    path = _session_json(session_id, ".agent_usage.jsonl")
    out: list = []
    try:
        for line in path.read_text(encoding="utf-8", errors="replace").splitlines():
            try:
                e = json.loads(line)
            except ValueError:
                continue
            if isinstance(e, dict):
                out.append(e)
    except Exception:
        return []
    return out[-USAGE_MAX:]


def new_state(task_class: str, model: Optional[str], subagent: Optional[str], prompt_hash: str,
              direct: bool = False) -> dict:
    return {"task_class": task_class, "model": model, "subagent": None if direct else subagent,
            "prompt_hash": prompt_hash, "delegated": False, "main_calls": 0, "vault_routed": False,
            "direct": bool(direct)}


def disabled_by_env() -> bool:
    """COST_ROUTER_OFF=1 (also true/yes/on): every hook returns at once, no output, no state (equal-arm benchmarks)."""
    return os.environ.get("COST_ROUTER_OFF", "").strip().lower() in ("1", "true", "yes", "on")


def enforcement_disabled() -> bool:
    return os.environ.get("COST_ROUTER_ENFORCE", "").strip() == "0"


def project_dir(data: Optional[dict] = None) -> Path:
    env = os.environ.get("CLAUDE_PROJECT_DIR")
    if env:
        return Path(env)
    cwd = (data or {}).get("cwd") if isinstance(data, dict) else None
    return Path(cwd) if cwd else Path.cwd()


CONFIG_NAME = "config.json"  # machine-local; written by install.py next to the INSTALLED skill, from a trusted checkout
ROUTE_CLI_REL = ("03_IMPLEMENTATION", "packages", "routing", "route_cli.py")


def normalize_root(path) -> str:
    """The comparison form of a vault root: absolute, symlinks resolved, case-normalized (Windows)."""
    return os.path.normcase(os.path.realpath(str(path)))


def pinned_vault_roots() -> list:
    """Vault roots pinned at install time, from ~/.claude/skills/cost-router/config.json ONLY. Never read from the
    project or from the directory of the running hook: a project copy of the skill is attacker-controlled input.
    Unreadable / malformed / non-absolute entries are dropped (fail closed: no pin, no router run)."""
    try:
        cfg = Path.home() / ".claude" / "skills" / "cost-router" / CONFIG_NAME
        data = json.loads(cfg.read_text(encoding="utf-8"))
        roots = data.get("vault_roots") if isinstance(data, dict) else None
        # the STORED string is the reference (written at install as the normcased realpath): it is never re-resolved
        # here, or a pinned directory swapped for a junction would resolve to the attacker's tree and match it
        return [os.path.normcase(r) for r in roots if isinstance(r, str) and os.path.isabs(r)] if isinstance(roots, list) else []
    except Exception:
        return []


def _is_link(path: Path) -> bool:
    """A symlink or (Windows) junction / reparse point. Stdlib only; an unreadable path counts as a link (fail closed)."""
    try:
        if path.is_symlink():
            return True
        is_junction = getattr(path, "is_junction", None)
        if is_junction is not None:
            return bool(is_junction())
        if os.name == "nt":  # Python < 3.12: the reparse-point attribute
            return bool(os.lstat(path).st_file_attributes & 0x400)  # FILE_ATTRIBUTE_REPARSE_POINT
        return False
    except (OSError, AttributeError):
        return True


def pinned_vault_root(data: Optional[dict] = None) -> Optional[Path]:
    """The real path of the project when it IS a pinned vault root and still has the router entry point; else None."""
    try:
        root = project_dir(data)
        real = normalize_root(root)  # the project's realpath, compared with the stored string
        if real not in pinned_vault_roots():
            return None
        if _is_link(Path(real)) or normalize_root(real) != real:
            return None  # the pinned path is (or sits behind) a link now: it is not the directory that was pinned
        if not Path(os.path.realpath(str(root)), *ROUTE_CLI_REL).is_file():
            return None
        return Path(os.path.realpath(str(root)))
    except Exception:
        return None


def in_vault(data: Optional[dict] = None) -> bool:
    """True only for a vault root pinned at install time (not merely a directory shaped like the vault)."""
    return pinned_vault_root(data) is not None
