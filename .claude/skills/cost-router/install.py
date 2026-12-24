#!/usr/bin/env python3
"""Install the cost-router skill once, for every project on this machine.

    python3 .claude/skills/cost-router/install.py            # user scope: ~/.claude
    python3 .claude/skills/cost-router/install.py --no-hook  # skill + agents only
    python3 .claude/skills/cost-router/install.py --no-context # no global CLAUDE.md rules, no deny rules
    python3 .claude/skills/cost-router/install.py --uninstall
    python3 .claude/skills/cost-router/install.py --verify [--json] [--source-root <checkout>] [--require-hooks]
                                                                  # read-only: installed == source? exit 1 if not; run
                                                                  # from the installed copy it checks its own integrity
                                                                  # (or the given checkout) and reports hook registration
    python3 .claude/skills/cost-router/install.py --doctor [--json]
                                                                  # read-only: what is wrong and how to fix it
    python3 .claude/skills/cost-router/install.py --build-native  # optional, needs rustc: compile native/gate.rs of
                                                                  # the installed copy, so that the hook that runs on
                                                                  # file, search and shell calls starts in milliseconds
    python3 .claude/skills/cost-router/install.py --home <dir>    # another HOME (tests)
    python3 .claude/skills/cost-router/install.py --session-start # what the SessionStart hook runs:
                                                                  # skill + agents only; nothing when the
                                                                  # installed release is current and intact,
                                                                  # a newer one only with a verified signed
                                                                  # tag; nothing after an --uninstall
    python3 .claude/skills/cost-router/install.py --release-pin <file>  # install and record this pinned release
    python3 .claude/skills/cost-router/install.py --source-root <dir>   # copy from <dir> (a verified staging tree)
    --session-start and --self-update do nothing unless the owner opted in (default OFF since
    2026-10-22): COST_ROUTER_SELF_INSTALL=1, or create ~/.claude/cost-router.auto-refresh.

What it does (idempotent, prints every path it touched):
  1. copies this skill directory to ~/.claude/skills/cost-router/ and the canonical router
     module + policy into its lib/ so it works outside this repository;
  2. copies the subagents (Explore, vault-worker, vault-reviewer, fable-consultant, check-runner,
     dfir-analyst, test-author, workflow-step: every .claude/agents/*.md, all pinned in agents.pinned.json) to
     ~/.claude/agents/; a file of that name is replaced only when it is still the copy an earlier
     install wrote (owner edits are kept; --force overwrites them too);
  3. merges six hooks into ~/.claude/settings.json (kept out with --no-hook): UserPromptSubmit (one
     route line per non-trivial prompt; stores the route per session), PreToolUse on Agent|Task
     (sets each subagent's model from the route of its brief, with the exact read-only Fable
     consultant exception), PreToolUse on
     Edit|Write|NotebookEdit|Bash|Read|Grep|Glob (hook_enforce_route.py: makes the route binding),
     PreToolUse on SendMessage (hook_resume_guard.py: a subagent is resumed at most once),
     SessionStart repo map (a ~1k-token map of the
     current git repository, lib/repo_map.py, at startup, /clear and compaction) and SessionStart
     self-update (hook_self_update.py: at most hourly, follows main's newer release pin (else re-syncs to
     the installed pin), hash-verified, re-runs THIS installed installer on it and syncs the other installed skills);
  4. context economy for every project (kept out with --no-context): a marked block of reading
     rules in ~/.claude/CLAUDE.md (the rest of that file is never touched) and Read deny rules for
     tool caches (__pycache__, .pytest_cache, .mypy_cache, .ruff_cache, .git/objects) in
     ~/.claude/settings.json permissions.deny (not with --no-hook, which never touches settings.json).
     --uninstall removes exactly the block and these rules;
  5. CLAUDE_CODE_SUBAGENT_EFFORT=medium in the `env` of ~/.claude/settings.json (not with --no-hook, never in an
     automatic update): an agent that names no effort, such as one of a Workflow, otherwise runs at the level of the
     session, up to max. A value that is there stays, a line taken out by hand stays out, --uninstall removes it.
An install is all or nothing: skill, agents, settings and rules are replaced together and put back on any failure.
VERSION line 1 is the pinned release commit whose bytes were just verified (SOURCE_HEAD records the checkout HEAD).
The outcome of a manual or opted-in run is recorded in ~/.claude/cost-router.status.json.
The installer itself runs nothing from the network and writes only under ~/.claude. The self-update
hook it registers moves the skill to the commit pinned in main's release_pin.json when its seq is higher and the commit is on main, else to the INSTALLED pin (fetched by SHA,
every byte verified; fetched code is never executed before verification, the pinned code runs later as the installed hooks) at most hourly ONLY after the owner opted in
(COST_ROUTER_SELF_INSTALL=1 or ~/.claude/cost-router.auto-refresh; default OFF since 2026-10-22; the pin is
unsigned, advancing it needs the owner, a lower seq is refused without --force); --no-hook installs without it. Every install holds
~/.claude/cost-router.lock and swaps the skill directory in with a rename, so concurrent sessions or
a killed run never leave a half-deleted skill behind.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import stat
import subprocess
import sys
import tempfile
import time
from contextlib import contextmanager
from pathlib import Path

SKILL_SRC = Path(__file__).resolve().parent
if __name__ == "__main__":
    sys.dont_write_bytecode = True  # --doctor and --verify are read-only, also when run from the installed copy


def _load_lib(name: str):
    import importlib.util
    spec = importlib.util.spec_from_file_location(f"cost_router_{name}", SKILL_SRC / "lib" / f"{name}.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def _load_release_sig():
    """Loaded only where a signature is checked or reported."""
    return _load_lib("release_sig")


def _load_registry_compile():
    """Loaded only where the registry is built or checked, so a damaged copy can still diagnose itself."""
    try:
        return _load_lib("registry_compile")
    except Exception as exc:
        raise InstallError(f"lib/registry_compile.py is missing or damaged ({type(exc).__name__})") from exc


def _no_release_pin() -> int:
    """lib/release_pin.py is what every command needs: say so in the form the caller asked for."""
    detail = "lib/release_pin.py is missing or damaged"
    remedy = "Run install.py from a trusted checkout of the vault."
    if "--doctor" in sys.argv and "--json" in sys.argv:
        print(json.dumps({"schema": 1, "healthy": False, "checks": [
            {"name": "installed", "ok": False, "detail": detail, "remedy": remedy}]}, indent=2))
    else:
        print(f"{detail}. {remedy}", file=sys.stderr)
    return 1


try:
    release_pin = _load_lib("release_pin")
except Exception:
    if __name__ != "__main__":
        raise
    raise SystemExit(_no_release_pin()) from None
REGISTRY_HASHES_NAME = "registry.hashes.json"  # sha256 of every sidecar/artifact; same lifecycle as the registry
REGISTRY_NAME = "registry.json"  # compiled at install time (never in a hook); part of the VERSION manifest and --verify
PIN_NAME = release_pin.PIN_NAME
REPO = SKILL_SRC.parents[2]
ROUTER_SRC = REPO / "03_IMPLEMENTATION" / "packages" / "routing" / "claude_model_router.py"
POLICY_SRC = REPO / "04_CONFIG" / "claude_model_routing.json"
AGENTS_SRC = REPO / ".claude" / "agents"
HOOK_MARK = "cost-router/hook_"  # every hook this installer owns
HOOK_SPECS = (  # (event, script, matcher)
    ("UserPromptSubmit", "hook_prompt_route.py", None),
    ("PreToolUse", "hook_agent_model.py", "Agent|Task"),
    ("PreToolUse", "hook_enforce_route.py", "Edit|Write|NotebookEdit|Bash|Read|Grep|Glob"),
    ("PreToolUse", "hook_resume_guard.py", "SendMessage"),
    ("SessionStart", "hook_repo_map.py", "startup|clear|compact"),
    ("SessionStart", "hook_self_update.py", "startup|resume"),
)
OUR_EVENTS = tuple(dict.fromkeys([spec[0] for spec in HOOK_SPECS] + ["PostToolUse"]))  # the last: only in old installs
HOOK_TIMEOUT = {"hook_self_update.py": 60}  # seconds; a fetch is about two, the rest is margin
PRIVILEGED_AGENTS = ("fable-consultant", "fable-executor", "vault-reviewer")  # also pinned for the Agent hook
SHIPPED_AGENTS = ("Explore.md", "vault-worker.md", "vault-reviewer.md", "fable-consultant.md", "check-runner.md",
                  "dfir-analyst.md", "test-author.md", "fable-executor.md", "workflow-step.md")  # removed by --uninstall when still the copy install wrote
AGENT_MANIFEST = "agents.sha256.json"  # under the installed skill: hashes of the agent files it wrote
DENY_RULES = (  # pure caches only: never source, never worth reading (deny beats any project allow, so
    # dependency trees such as node_modules/.venv and build output such as dist/ stay readable for debugging)
    "Read(**/__pycache__/**)", "Read(**/.pytest_cache/**)", "Read(**/.mypy_cache/**)",
    "Read(**/.ruff_cache/**)", "Read(**/.git/objects/**)",
)
DENY_ADDED = "cost-router.deny-added.json"  # the rules this installer added, so uninstall removes only those
AGENT_EFFORT, AGENT_LEVEL = "CLAUDE_CODE_SUBAGENT_EFFORT", "medium"  # for agents that name no effort; their own one wins
EFFORT_ADDED = "cost-router.effort-added"  # written with that line: once the owner takes the line out, it stays out
RULES_START = "<!-- cost-router:context-rules:start -->"
RULES_END = "<!-- cost-router:context-rules:end -->"
CONTEXT_RULES = f"""{RULES_START}
## Context economy (every project; installed by cost-router, edit outside this block)
- When the session starts with a "Repo map" (cost-router hook), use it instead of exploring: open
  files by path, grep narrowly inside one directory, never read a directory marked heavy (⚠)
  wholesale, read large files by offset/limit.
- Broad inventories ("where is", "list every") go to an Explore subagent; keep only its conclusion.
- One task per session. At a milestone write a short checkpoint (task, branch, done, next, key
  files) and start the next task with /clear from that checkpoint, not from the old transcript.
- Do not re-read a file you already have unchanged in context; do not paste whole files back.
- Write to the owner in the language set by `language` in ~/.claude/settings.json (Romanian for
  this owner): replies, short progress notes, commit messages, PR titles, descriptions and
  comments. File contents and internal text stay in English: code, skills, prompts, .md files,
  subagent briefs and self check-ins.
## Agents and review rounds (every project; cost-router skill §2A, measured 2026-10-14..16)
- Resume a subagent at most once (SendMessage). Any further round is a NEW agent seeded with a
  checkpoint of at most 40 lines: task, branch/PR, head SHA, findings to fix, files, test commands.
- Security-sensitive work: write the threat model / probe list into the worker brief before
  implementation and give the reviewer the same list; crypto/PDF/signature briefs state the trust
  model and the whitelist design. Ask the owner the open product questions before dispatch.
- At most 2 review rounds; round 2 reviews only the delta and runs only the affected test
  projects; then decide in the main session (fix, or an accepted residual recorded with the owner).
  The full suite runs once before merge.
- Parallel implementers only with disjoint file ownership in separate worktrees and one integrator
  (cost-router references/fan-out.md); otherwise one implementation agent at a time. Agents push
  and stop; they never poll CI. The main session checks CI once, then dispatches the review. Before parallel branches, reserve ids and file
  ownership in the coordination checkpoint.
- Implementers of risky code run on Sonnet because an Opus reviewer pass is mandatory; design,
  root cause, verification, critical risk and live operations (production, deploy, delete,
  rotate) stay on Opus.
{RULES_END}
"""
DISABLED_MARKER = "cost-router.disabled"  # written by --uninstall under ~/.claude; honoured by --session-start
# Owner decision 2026-10-22: hook-driven refresh (--session-start, --self-update) is OFF by default. It runs only
# after an explicit opt-in: COST_ROUTER_SELF_INSTALL=1, or this marker under ~/.claude (removed by --uninstall).
# The opt-outs (COST_ROUTER_NO_SELF_INSTALL=1, COST_ROUTER_OFF, the disabled marker) keep priority.
OPT_IN_MARKER = "cost-router.auto-refresh"


def auto_refresh_opted_in(home: Path) -> bool:
    return (os.environ.get("COST_ROUTER_SELF_INSTALL", "").strip() == "1"
            or (home / ".claude" / OPT_IN_MARKER).exists())


# Hooks that are enforcement, not hints: the launcher propagates the script's exit code and the
# registration carries onFailure=block, so a crash of the script blocks. hook_agent_model.py also exits 2 when no
# Python is found: it only covers Agent|Task spawns. hook_enforce_route.py deliberately exits 0 when no Python is
# found: it covers Read/Grep/Bash/Edit/Write, so exit 2 would brick EVERY session on an install without Python.
# That is safe for fable-executor: it cannot be spawned without Python, because the hook_agent_model launcher exits 2
# then. The script itself stays fail-open for plain route hints and fail-closed for fable-executor.
FAIL_CLOSED_HOOKS = {
    "hook_agent_model.py": "cost-router: Python is required for Agent routing; blocking the spawn",
    "hook_enforce_route.py": None,  # no Python -> exit 0 (see above)
}


# The native gate (native/README.md): a compiled program that answers the calls on which GATED_HOOK stays silent. It is
# built on this machine from the installed source by --build-native, never shipped; without it Python answers.
GATED_HOOK = "hook_enforce_route.py"
NATIVE_SOURCE = "native/gate.rs"
NATIVE_PROGRAM = "native/bin/gate" + (".exe" if os.name == "nt" else "")
NATIVE_RECORD = "native/bin/gate.json"


def hook_entry(skill_dir: Path, script: str = "hook_prompt_route.py", matcher=None) -> dict:
    target = (skill_dir / script).as_posix()
    if script == GATED_HOOK:
        # The program first. 1 (a system library is missing), 126 and 127: it did not start, the call is still unread and
        # Python takes it; the program itself never says 1. Then Python, without a trial start: that one costs a third of
        # every tool call. Its standard output is held back until its exit code shows that the hook ran (its error text is
        # not), and only another code than 0 is worth a trial: a broken Python gives one as well. 49 is the Microsoft
        # Store's stand-in for a missing one.
        gate = (skill_dir / NATIVE_PROGRAM).as_posix()
        cmd = (f'if [ -s "{gate}" ] && [ -x "{gate}" ]; then "{gate}" "{target}"; r=$?; '
               'case $r in 1|126|127) ;; *) exit $r;; esac; fi; '
               'for py in python3 python; do command -v "$py" >/dev/null 2>&1 || continue; '
               f'out=$("$py" -I "{target}"); r=$?; [ $r = 49 ] && continue; '
               'if [ $r = 0 ] || "$py" -c "import sys" >/dev/null 2>&1; then [ -z "$out" ] || printf "%s\\n" "$out"; exit $r; fi; done; exit 0')
    elif script in FAIL_CLOSED_HOOKS:
        cmd = (f'for py in python3 python; do if "$py" -c "import sys" >/dev/null 2>&1; then '
               f'"$py" -I "{target}"; exit $?; fi; done; echo "{FAIL_CLOSED_HOOKS[script]}" >&2; exit 2')
    else:
        cmd = (f'for py in python3 python; do if "$py" -c "import sys" >/dev/null 2>&1; then '
               f'"$py" -I "{target}"; exit 0; fi; done; exit 0')
    handler = {"type": "command", "command": cmd, "timeout": HOOK_TIMEOUT.get(script, 10)}
    if script in FAIL_CLOSED_HOOKS:
        handler["onFailure"] = "block"
    entry = {"hooks": [handler]}
    return {"matcher": matcher, **entry} if matcher else entry


class InstallError(ValueError):
    """Nothing was changed, or everything was put back. `reason` is the code written to the status file."""
    reason = "install-failed"

    def __init__(self, message: str, reason: str | None = None):
        super().__init__(message)
        if reason:
            self.reason = reason


def _retry(fn, *args, attempts: int = 5):
    """Windows refuses a rename for as long as a scanner, editor or running hook has a file open: wait it out."""
    for i in range(attempts):
        try:
            return fn(*args)
        except PermissionError:
            if i == attempts - 1:
                raise
            time.sleep(0.1 * (i + 1))


def _replace_file(path: Path, data: bytes, mode: int | None = None) -> None:
    """Write through a temp file and os.replace, so a reader never sees half a file. A link (dotfiles) is
    followed and stays a link; the existing permissions are kept."""
    real = Path(os.path.realpath(path))
    real.parent.mkdir(parents=True, exist_ok=True)
    if mode is None:
        try:
            mode = stat.S_IMODE(real.stat().st_mode)
        except FileNotFoundError:
            mask = os.umask(0)
            os.umask(mask)
            mode = 0o666 & ~mask
    fd, tmp = tempfile.mkstemp(prefix=".cost-router-", suffix=".tmp", dir=str(real.parent))
    try:
        with os.fdopen(fd, "wb") as fh:
            fh.write(data)
        os.chmod(tmp, mode)
        _retry(os.replace, tmp, real)
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


def _file_state(path: Path):
    """(bytes, mode) of a file, or None when there is none: what a rollback puts back."""
    try:
        return path.read_bytes(), stat.S_IMODE(path.stat().st_mode)
    except FileNotFoundError:
        return None


def _restore(path: Path, state) -> None:
    if _file_state(path) == state:
        return
    if state is None:
        path.unlink(missing_ok=True)
    else:
        _replace_file(path, state[0], state[1])


def _check_writable(path: Path) -> None:
    """A read-only file is the owner saying "leave it"; os.replace would silently overwrite it on POSIX."""
    try:
        mode = path.stat().st_mode
    except FileNotFoundError:
        return
    if not stat.S_IMODE(mode) & 0o222 or not os.access(path, os.W_OK):
        raise InstallError(f"{path} is read-only; make it writable first", "settings-read-only")


def _owned(entry) -> bool:
    return HOOK_MARK in json.dumps(entry).replace("\\\\", "/")


def load_settings(settings_path: Path) -> dict:
    """Parse the user settings or raise ValueError with a message that names the file. A UTF-8 BOM (several
    Windows editors write one) is accepted and never written back."""
    if not settings_path.exists():
        return {}
    try:
        data = json.loads(settings_path.read_text(encoding="utf-8-sig"))
    except json.JSONDecodeError as exc:
        raise InstallError(f"{settings_path} is not strict JSON ({exc.msg} at line {exc.lineno}); "
                           "remove comments/trailing commas or run with --no-hook", "settings-invalid") from exc
    except UnicodeDecodeError as exc:
        raise InstallError(f"{settings_path} is not UTF-8 text", "settings-invalid") from exc
    except RecursionError as exc:
        raise InstallError(f"{settings_path} is nested too deeply", "settings-invalid") from exc
    if not isinstance(data, dict):
        raise InstallError(f"{settings_path} must contain a JSON object", "settings-invalid")
    hooks, perms = data.get("hooks", {}), data.get("permissions", {})
    if not (isinstance(hooks, dict) and isinstance(perms, dict) and isinstance(perms.get("deny", []), list)
            and all(isinstance(hooks.get(event, []), list) for event in OUR_EVENTS)):
        raise InstallError(f"{settings_path}: \"hooks\" or \"permissions\" does not have the shape Claude Code uses; "
                           "fix it by hand", "settings-invalid")
    return data


def _without_ours(entries: list) -> list:
    """Remove our handlers only. An entry may also hold a handler the owner or another tool added (a guard,
    say): that handler and its matcher stay."""
    kept = []
    for entry in entries:
        handlers = entry.get("hooks") if isinstance(entry, dict) else None
        if not isinstance(handlers, list):
            if not _owned(entry):
                kept.append(entry)
            continue
        others = [h for h in handlers if not _owned(h)]
        if len(others) == len(handlers):
            kept.append(entry)
        elif others:
            kept.append({**entry, "hooks": others})
    return kept


def _apply_hooks(settings: dict, skill_dir: Path, remove: bool) -> None:
    hooks = settings.get("hooks", {})
    for event in OUR_EVENTS:  # an event may carry several of our hooks
        entries = _without_ours(hooks.get(event, []))
        if not remove:
            entries += [hook_entry(skill_dir, script, matcher) for ev, script, matcher in HOOK_SPECS if ev == event]
        if entries:
            hooks[event] = entries
        else:
            hooks.pop(event, None)
    if hooks:
        settings["hooks"] = hooks
    else:
        settings.pop("hooks", None)


def _save_settings(settings_path: Path, settings: dict) -> None:
    """Rewrite only when something changes; the previous content is then kept in one backup file."""
    data = (json.dumps(settings, indent=2, ensure_ascii=False) + "\n").encode("utf-8")
    old = _file_state(settings_path)
    if old is not None:
        if old[0] == data:
            return
        _replace_file(settings_path.with_name(SETTINGS_BACKUP), old[0], old[1])
    _replace_file(settings_path, data)


def _apply_agent_effort(settings: dict, record: Path, remove: bool) -> str:
    """AGENT_EFFORT in the settings' `env`, unless the owner has set it or taken it out. Returns what to tell the owner."""
    env = settings.get("env", {})
    if not isinstance(env, dict):
        return "" if remove else f"env is not an object, left alone: {AGENT_EFFORT} not set"
    if remove:
        if not record.exists() or env.get(AGENT_EFFORT) != AGENT_LEVEL:
            return ""  # not there, or a value of the owner
        settings["env"] = {k: v for k, v in env.items() if k != AGENT_EFFORT}
        if not settings["env"]:
            del settings["env"]
        return f"{AGENT_EFFORT} removed"
    if AGENT_EFFORT in env:
        return f"{AGENT_EFFORT}={env[AGENT_EFFORT]}, as it was"
    if record.exists():
        return f"{AGENT_EFFORT} is gone since an earlier install and stays out; delete {record} to have it set again"
    settings["env"] = {**env, AGENT_EFFORT: AGENT_LEVEL}
    _replace_file(record, b"")
    return f"{AGENT_EFFORT}={AGENT_LEVEL}: the level of agents that name none, from Claude Code 2.1.315 on"


def _edit_settings(settings_path: Path, skill_dir: Path | None, deny: bool, remove: bool = False,
                   effort: bool = False) -> str:
    """Hooks (when `skill_dir` is given), deny rules and the effort of agents in ONE write, so the backup is the file
    as the owner left it."""
    _check_writable(settings_path)
    settings = load_settings(settings_path)
    if skill_dir is not None:
        _apply_hooks(settings, skill_dir, remove)
    if deny:
        _apply_deny(settings, settings_path.parent / DENY_ADDED, remove)
    said = _apply_agent_effort(settings, settings_path.parent / EFFORT_ADDED, remove) if effort else ""
    _save_settings(settings_path, settings)
    if deny and remove:  # only now: a failed write must not lose track of which rules are ours
        (settings_path.parent / DENY_ADDED).unlink(missing_ok=True)
    return said


def merge_hook(settings_path: Path, skill_dir: Path, remove: bool = False) -> str:
    _edit_settings(settings_path, skill_dir, deny=False, remove=remove)
    return str(settings_path)


def _sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _written(skill_dir: Path) -> dict:
    """Hashes of the agent files the previous install wrote (empty when unknown)."""
    try:
        data = json.loads((skill_dir / AGENT_MANIFEST).read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError, RecursionError):
        return {}


class LockBusy(Exception):
    pass


LOCK_STALE_SECONDS = 120  # a lock older than this belongs to a run that was killed


@contextmanager
def install_lock(home: Path, wait: float):
    """Hold ~/.claude/cost-router.lock; raise LockBusy if another live run keeps it past `wait`."""
    path = home / ".claude" / "cost-router.lock"
    path.parent.mkdir(parents=True, exist_ok=True)
    deadline = time.time() + wait
    while True:
        try:
            fd = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
            os.write(fd, f"{os.getpid()}\n".encode())
            os.close(fd)
            break
        except FileExistsError:
            try:
                if time.time() - path.stat().st_mtime > LOCK_STALE_SECONDS:
                    path.unlink()
                    continue
            except OSError:
                continue
            if time.time() >= deadline:
                raise LockBusy(f"{path} is held by another install")
            time.sleep(0.2)
    try:
        yield
    finally:
        try:
            path.unlink()
        except OSError:
            pass


def _swap_in(staging: Path, skill_dir: Path) -> Path | None:
    """Replace skill_dir with staging by renames; on failure the previous copy stays in place. Returns where
    the previous copy now is: the caller deletes it only once everything else has succeeded."""
    old = staging.with_name(f"cost-router.old-{os.getpid()}-{time.time_ns()}")
    skill_dir.parent.mkdir(parents=True, exist_ok=True)
    had = skill_dir.exists()
    if had:
        _retry(os.replace, skill_dir, old)
    try:
        _retry(os.replace, staging, skill_dir)
    except OSError:
        if had:
            _retry(os.replace, old, skill_dir)
        raise
    return old if had else None


def _swap_back(skill_dir: Path, old: Path | None) -> None:
    discard = skill_dir.parents[1] / f"cost-router.staging-{os.getpid()}-failed"
    _retry(os.replace, skill_dir, discard)
    if old is not None:
        _retry(os.replace, old, skill_dir)
    shutil.rmtree(discard, ignore_errors=True)


def _recover(home: Path, skill_dir: Path) -> None:
    """A run killed between the two renames leaves no skill directory (and hooks pointing at nothing) with the
    previous copy beside it: put it back before anything can refuse this run."""
    if skill_dir.exists():
        return
    def made(path: Path) -> int:  # the trailing number of the name is the time _swap_in moved it aside
        stamp = path.name.rsplit("-", 1)[-1]
        return int(stamp) if stamp.isdigit() else 0

    for old in sorted((home / ".claude").glob("cost-router.old-*"), key=made, reverse=True):
        if not old.is_symlink() and (old / "install.py").is_file() and (old / "VERSION").is_file():
            skill_dir.parent.mkdir(parents=True, exist_ok=True)
            _retry(os.replace, old, skill_dir)
            return


def _written_history(home: Path, skill_dir: Path) -> dict[str, set]:
    """Every hash an install wrote for each agent file, including a killed run's previous copy, so a half
    finished upgrade is completed instead of being mistaken for the owner's edits."""
    out: dict[str, set] = {}
    for d in (skill_dir, *(home / ".claude").glob("cost-router.old-*")):
        for name, digest in _written(d).items():
            if isinstance(digest, str):
                out.setdefault(name, set()).add(digest)
    return out


def _clear_leftovers(home: Path, pattern: str) -> None:
    for leftover in (home / ".claude").glob(pattern):
        shutil.rmtree(leftover, ignore_errors=True)  # from a killed run; safe, we hold the lock


def merge_deny(settings_path: Path, remove: bool = False) -> str:
    """Add the missing DENY_RULES; on removal drop only the ones recorded as added by us."""
    _edit_settings(settings_path, None, deny=True, remove=remove)
    return str(settings_path)


def _apply_deny(settings: dict, record: Path, remove: bool) -> None:
    try:
        added = set(json.loads(record.read_text(encoding="utf-8")))
    except (OSError, ValueError, TypeError, RecursionError):
        added = set()
    perms = settings.setdefault("permissions", {})
    deny = list(perms.get("deny", []))
    if remove:
        deny = [r for r in deny if r not in added]
    else:
        for rule in DENY_RULES:
            if rule not in deny:
                deny.append(rule)
                added.add(rule)
        _replace_file(record, (json.dumps(sorted(added & set(DENY_RULES)), indent=1) + "\n").encode("utf-8"))
    if deny:
        perms["deny"] = deny
    else:
        perms.pop("deny", None)
    if not perms:
        settings.pop("permissions", None)


def _check_rules_file(claude_md: Path) -> str:
    """The text of CLAUDE.md ("" when there is none); refuses, naming the file, what cannot be edited safely."""
    if not claude_md.exists():
        return ""
    try:
        return claude_md.read_text(encoding="utf-8")
    except UnicodeDecodeError as exc:
        raise InstallError(f"{claude_md} is not UTF-8 text; nothing was changed", "rules-invalid") from exc


def merge_rules(claude_md: Path, remove: bool = False) -> str:
    """Insert, refresh or remove the marked block; every other byte of the file is kept as is
    (line endings included). A damaged block (markers missing, repeated or out of order) is left
    alone and reported rather than guessed at."""
    def read() -> str:
        with open(claude_md, encoding="utf-8", newline="") as fh:
            return fh.read()

    def write(text: str) -> None:
        data = text.encode("utf-8")
        state = _file_state(claude_md)
        if state is None or state[0] != data:
            _check_writable(claude_md)
            _replace_file(claude_md, data)

    text = read() if claude_md.exists() else ""
    nl = "\r\n" if "\r\n" in text else "\n"
    block = CONTEXT_RULES.replace("\n", nl)
    n_start, n_end = text.count(RULES_START), text.count(RULES_END)
    if (n_start, n_end) not in ((0, 0), (1, 1)) or (n_start and text.index(RULES_START) > text.index(RULES_END)):
        return f"{claude_md} (rules block damaged, left untouched; fix the cost-router markers by hand)"
    if n_start:
        i, j = text.index(RULES_START), text.index(RULES_END) + len(RULES_END)
        if text[j:j + len(nl)] == nl:
            j += len(nl)
        if remove:
            if text[i - len(nl):i] == nl and (i == len(nl) or text[i - 2 * len(nl):i - len(nl)] == nl):
                i -= len(nl)  # the blank line we put before the block
            text = text[:i] + text[j:]
        else:
            text = text[:i] + block + text[j:]
    elif not remove:
        sep = "" if not text else (nl if text.endswith(nl) else nl + nl)
        text += sep + block
    if text:
        write(text)
    elif claude_md.exists():
        claude_md.unlink()
    return str(claude_md)


def _context_installed(home: Path) -> bool:
    """Whether an earlier install added the context-economy rules (so a self-update keeps them)."""
    claude_md = home / ".claude" / "CLAUDE.md"
    try:
        has_block = RULES_START in _check_rules_file(claude_md)
    except OSError:
        has_block = False
    return has_block or (home / ".claude" / DENY_ADDED).exists()


_IGNORE = ("__pycache__", "chat")
CONFIG_NAME = "config.json"  # machine-local pinned vault roots, written by install(), never part of a source
PINNED_AGENTS = "agents.pinned.json"  # sha256 of the SOURCE agent files: the trust root of privileged definitions
PIN_RECORD = "pins.sha256.json"  # sha256 of config.json, agents.pinned.json and policy.json as install() wrote them
POLICY_NAME = "policy.json"  # the fable-executor gate reads its flag ONLY from this copy, verified against PIN_RECORD
SOURCE_HEAD = "SOURCE_HEAD"  # informational: HEAD of the checkout the files were copied from
SETTINGS_BACKUP = "settings.json.cost-router.bak"
_GENERATED = {"VERSION", SOURCE_HEAD, AGENT_MANIFEST, CONFIG_NAME, PINNED_AGENTS, PIN_RECORD,  # written by install()
              NATIVE_PROGRAM, NATIVE_RECORD}  # and by --build-native; native_state() checks these two
ROUTER_REL = "03_IMPLEMENTATION/packages/routing/claude_model_router.py"
POLICY_REL = "04_CONFIG/claude_model_routing.json"
SKILL_REL = release_pin.PIN_REPO_PATH.rsplit("/", 1)[0] + "/"
AGENTS_REL = ".claude/agents/"
CODE_SUFFIXES = (".py", ".pyw", ".so", ".pyd")  # a stray one of these in the installed tree can shadow an import


def _file_sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _lf_sha(path: Path) -> str:
    """sha256 with CRLF and CR normalized to LF: how agent definitions are pinned and checked (hook_agent_model
    applies the same normalization, so a CRLF checkout of the same text matches)."""
    return hashlib.sha256(path.read_bytes().replace(b"\r\n", b"\n").replace(b"\r", b"\n")).hexdigest()


def manifest(root: Path, extra: dict[str, Path] | None = None, with_registry: bool = False) -> dict[str, str]:
    """relative path -> sha256 of the files install() copies from `root` (same ignore rules), plus `extra`
    (relative path -> source file). VERSION and the agent manifest are generated per install and excluded."""
    out: dict[str, str] = {}
    for dirpath, dirnames, filenames in os.walk(root):
        dirnames[:] = [d for d in dirnames if d not in _IGNORE]
        for name in filenames:
            path = Path(dirpath) / name
            rel = path.relative_to(root).as_posix()
            if rel not in _GENERATED and (with_registry or rel not in (REGISTRY_NAME, REGISTRY_HASHES_NAME)):
                out[rel] = _file_sha(path)
    for rel, src in (extra or {}).items():
        out[rel] = _file_sha(src)
    return dict(sorted(out.items()))


def _added_files() -> dict[str, Path]:
    return {"lib/claude_model_router.py": ROUTER_SRC, "policy.json": POLICY_SRC}


def source_manifest() -> dict[str, str]:
    return manifest(SKILL_SRC, _added_files())


class SourcePinMismatch(InstallError):
    """A file install() would copy is not byte-for-byte the pinned release (finding 1 chain): never install."""
    reason = "source-mismatch"


def _source_files(skill_src: Path, router_src: Path, policy_src: Path, agents_src: Path) -> dict[str, Path]:
    """Repository-relative path (the pin's key) -> source file, for every file install() copies from a source tree."""
    out: dict[str, Path] = {}
    base = release_pin.PIN_REPO_PATH.rsplit("/", 1)[0]
    for dirpath, dirnames, filenames in os.walk(skill_src):
        dirnames[:] = [d for d in dirnames if d not in _IGNORE]
        links = [d for d in dirnames if (Path(dirpath) / d).is_symlink()]  # not walked, but copytree would follow
        for name in (*filenames, *links):
            path = Path(dirpath) / name
            rel = path.relative_to(skill_src).as_posix()
            if rel != PIN_NAME:  # the pin is committed after the release it pins
                out[f"{base}/{rel}"] = path
    out["03_IMPLEMENTATION/packages/routing/claude_model_router.py"] = router_src
    out["04_CONFIG/claude_model_routing.json"] = policy_src
    for src in sorted(agents_src.glob("*.md")):
        out[f".claude/agents/{src.name}"] = src
    return out


def check_source_against_pin(pin_data: dict | None, files: dict[str, Path], pin_name: str) -> None:
    """Every file to be copied must be in the release pin with the same sha256 (raw bytes, or the same text with
    CRLF normalized to LF as git stores it); raises SourcePinMismatch naming the files that differ."""
    if pin_data is None:
        raise SourcePinMismatch("no release pin: the source tree has no release_pin.json and none was given with "
                                "--release-pin, so its files cannot be verified")
    pinned = pin_data["files"]
    bad = []
    for rel, path in sorted(files.items()):
        want = pinned.get(rel)
        try:
            if path.is_symlink():
                bad.append(f"{rel} (a link)")
            elif want is None:
                bad.append(f"{rel} (not in the pin)")
            elif want not in (_file_sha(path), _lf_sha(path)):
                bad.append(f"{rel} (sha256 differs)")
        except OSError as exc:
            bad.append(f"{rel} ({type(exc).__name__})")
    if bad:
        _refuse_source(pin_data, pin_name, bad)


def _refuse_source(pin_data: dict, pin_name: str, bad: list[str]) -> None:
    shown = ", ".join(bad[:8]) + (f" and {len(bad) - 8} more" if len(bad) > 8 else "")
    hints = []
    if any(b.endswith(("(not in the pin)", "(a link)")) for b in bad):
        hints.append("delete or move the files that are not part of the release (editor or OS leftovers such as "
                     ".DS_Store; regenerating the pin does not add untracked files)")
    if any(not b.endswith(("(not in the pin)", "(a link)")) for b in bad):
        hints.append("check out the pinned commit or regenerate the pin with lib/release_pin.py generate")
    raise SourcePinMismatch(f"source files do not match the release pin {pin_name} (seq {pin_data['seq']}, commit "
                            f"{pin_data['commit'][:12]}): {shown}. Nothing was changed; {' and '.join(hints)}.")


def _expected_skill(pin_data: dict) -> dict[str, str]:
    """installed skill path -> sha256, for every pinned file that install() puts in the skill directory."""
    out = {}
    for rel, sha in pin_data["files"].items():
        if rel == ROUTER_REL:
            out["lib/claude_model_router.py"] = sha
        elif rel == POLICY_REL:
            out[POLICY_NAME] = sha
        elif rel.startswith(SKILL_REL) and not set(rel[len(SKILL_REL):].split("/")) & set(_IGNORE):
            out[rel[len(SKILL_REL):]] = sha
    return out


def _expected_agents(pin_data: dict) -> dict[str, str]:
    return {rel[len(AGENTS_REL):]: sha for rel, sha in pin_data["files"].items()
            if rel.startswith(AGENTS_REL) and rel.endswith(".md") and "/" not in rel[len(AGENTS_REL):]}


def _is_bytes(want: str, data: bytes) -> bool:
    return want in (hashlib.sha256(data).hexdigest(),
                    hashlib.sha256(data.replace(b"\r\n", b"\n").replace(b"\r", b"\n")).hexdigest())


def _check_staged(staging: Path, agents: dict[str, bytes], pin_data: dict, pin_name: str, complete: bool) -> None:
    """Check the bytes that will actually be installed (the source may have changed since it was checked).
    `complete`: every pinned file must also be there, because VERSION then names the pinned commit on this
    installer's own authority. Code must be there in any case: a registered hook must never lose its script."""
    want = {**_expected_skill(pin_data), **{AGENTS_REL + n: s for n, s in _expected_agents(pin_data).items()}}
    have = {Path(d, n).relative_to(staging).as_posix(): Path(d, n)
            for d, _, names in os.walk(staging) for n in names}
    have.pop(PIN_NAME, None)  # written from the validated pin bytes
    data = {rel: path.read_bytes() for rel, path in have.items()}
    data.update({AGENTS_REL + name: blob for name, blob in agents.items()})
    bad = [f"{rel} (not in the pin)" if rel not in want else f"{rel} (sha256 differs)"
           for rel, blob in sorted(data.items()) if rel not in want or not _is_bytes(want[rel], blob)]
    bad += [f"{rel} (in the pin, missing from the source)" for rel in sorted(set(want) - set(data))
            if complete or rel.endswith(CODE_SUFFIXES)]
    if bad:
        _refuse_source(pin_data, pin_name, bad)


def installed_problem(home: Path) -> str | None:
    """None when the installed copy is intact and is the release its own pin names, else what is wrong."""
    skill_dir = home / ".claude" / "skills" / "cost-router"
    if not skill_dir.is_dir():
        return "not installed"
    try:
        pin = release_pin.load_pin(skill_dir / PIN_NAME)
    except release_pin.PinError:
        return "the installed release pin is missing or invalid"
    want = _expected_skill(pin)
    for rel, sha in sorted(want.items()):
        try:
            if not _is_bytes(sha, (skill_dir / rel).read_bytes()):
                return f"{rel} differs from the installed pin"
        except OSError:
            return f"{rel} is missing or unreadable"
    extra = sorted(rel for rel in manifest(skill_dir) if rel.endswith(CODE_SUFFIXES) and rel not in want)
    if extra:
        return f"{extra[0]} is not part of the release"
    if not (skill_dir / "VERSION").is_file():
        return "VERSION is missing"
    pins = pins_status(skill_dir, home / ".claude" / "agents", None)
    if pins["agents_differing"]:
        return "privileged agent files differ: " + ", ".join(pins["agents_differing"])
    if not pins["pins_ok"]:
        return "the recorded trust data does not match"
    return None


def _pin_seq(path: Path) -> int | None:
    try:
        return release_pin.load_pin(path)["seq"]
    except release_pin.PinError:
        return None


# ---- the native gate ---------------------------------------------------------------------------------------------

NATIVE_BUILD_SECONDS = 60  # by hand; well below LOCK_STALE_SECONDS, because the build runs under the lock
NATIVE_REFRESH_SECONDS = 8  # in a hook: hook_self_update.py ends the whole installer after 15 s


def _native_inputs(skill_dir: Path) -> dict[str, str]:
    """sha256 of what the program is made from: its source, and the hook it answers for."""
    return {"source_sha256": _file_sha(skill_dir / NATIVE_SOURCE), "hook_sha256": _file_sha(skill_dir / GATED_HOOK)}


def native_state(skill_dir: Path) -> tuple[str, str]:
    """("absent" | "not-built" | "ready" | "mismatch", what it means). Only "mismatch" is a fault of the install: a program
    that nobody recorded, or one made from other files. The launcher does not read the record and still starts it: built
    for another hook, it asks Python; damaged, it may refuse every call."""
    program, record_file = skill_dir / NATIVE_PROGRAM, skill_dir / NATIVE_RECORD
    if not os.path.lexists(program):
        if not os.path.lexists(record_file):
            return "absent", "not built (optional; Python answers)"
        return "not-built", "asked for, but the program is not there; Python answers"
    record = _json_dict(record_file)
    if record is None:
        return "mismatch", "a program is there without a readable record of its build"
    try:
        have = {**_native_inputs(skill_dir), "program_sha256": _file_sha(program)}
    except OSError as exc:
        return "mismatch", f"the program or what it was built from cannot be read ({type(exc).__name__})"
    for key, meaning in (("program_sha256", "the program is not the one that was built here"),
                         ("source_sha256", "gate.rs is not the source it was built from"),
                         ("hook_sha256", f"it was built for another {GATED_HOOK}")):
        if record.get(key) != have[key]:
            return "mismatch", meaning
    return "ready", f"built for the installed {GATED_HOOK}"


def _gate_confirms(program: Path, hook: Path) -> bool:
    """The program starts here and was built for exactly this hook."""
    try:
        r = subprocess.run([str(program), "--check", str(hook)], capture_output=True, stdin=subprocess.DEVNULL, timeout=10)
    except (OSError, subprocess.SubprocessError):
        return False
    return r.returncode == 0 and r.stdout.strip() == b"ready"


def _compile_gate(files: Path, folder: Path, rustc: str, limit: float) -> Path:
    """Compile the gate of the skill folder `files` inside `folder`; raises InstallError when that fails. The linker comes
    from the same PATH as rustc, and what rustc says goes to a file: on Windows a pipe would be waited for past the limit,
    because rustup starts the real compiler as a second process."""
    program, said = folder / Path(NATIVE_PROGRAM).name, folder / "rustc.txt"
    env = {**os.environ, "PATH": release_pin.program_path(), "COST_ROUTER_HOOK_SHA256": _file_sha(files / GATED_HOOK),
           "RUSTUP_AUTO_INSTALL": "0"}
    try:
        with open(said, "wb") as out:
            r = subprocess.run([rustc, "--edition", "2021", "-O", "-o", str(program), str(files / NATIVE_SOURCE)],
                               cwd=folder, env=env, stdin=subprocess.DEVNULL, stdout=out, stderr=out, timeout=limit)
    except subprocess.TimeoutExpired:
        raise InstallError(f"rustc gave no result within {limit:.0f} s") from None
    except OSError as exc:
        raise InstallError(f"rustc did not start ({type(exc).__name__})") from exc
    if r.returncode != 0:
        lines = said.read_text(encoding="utf-8", errors="replace").strip().splitlines() or ["no message"]
        raise InstallError("rustc failed: " + next((line for line in lines if line.startswith("error")), lines[-1])[:300])
    if not _gate_confirms(program, files / GATED_HOOK):
        raise InstallError("the program built by rustc does not start here or does not confirm the installed hook")
    return program


def _build_gate_into(home: Path, files: Path, limit: float) -> None:
    """Build the gate from the skill folder `files` and put the program and its record there."""
    rustup = home / ".cargo" / "bin" / ("rustc.exe" if os.name == "nt" else "rustc")  # not on PATH in every session
    rustc = release_pin.find_program("rustc") or (str(rustup) if rustup.is_file() else None)
    if rustc is None:
        raise InstallError("rustc was not found (https://rustup.rs installs it)")
    folder = home / ".claude" / f"cost-router.staging-native-{os.getpid()}"  # a killed run's folder goes with staging-*
    shutil.rmtree(folder, ignore_errors=True)
    folder.mkdir(parents=True)
    try:
        program, record = _compile_gate(files, folder, rustc, limit), folder / Path(NATIVE_RECORD).name
        _write_record(record, {**_native_inputs(files), "program_sha256": _file_sha(program)})
        (files / NATIVE_PROGRAM).parent.mkdir(exist_ok=True)
        for made, name in ((program, NATIVE_PROGRAM), (record, NATIVE_RECORD)):  # both complete before either moves
            _retry(os.replace, made, files / name)
    finally:
        shutil.rmtree(folder, ignore_errors=True)


def _write_record(path: Path, content: dict) -> None:
    path.write_text(json.dumps({"schema": 1, **content}, indent=2) + "\n", encoding="utf-8")


def _carry_native(home: Path, old: Path, staging: Path, limit: float) -> str | None:
    """An update keeps the gate that the owner once built: the same program while it starts and its source and the hook are
    the same, else a new one. A failed build never stops the update; the record stays, so that the next one tries again."""
    if not (old / NATIVE_RECORD).is_file() or not (staging / NATIVE_SOURCE).is_file():
        return None
    inputs = _native_inputs(staging)
    record = _json_dict(old / NATIVE_RECORD) or {}
    if (native_state(old)[0] == "ready" and all(record.get(key) == value for key, value in inputs.items())
            and _gate_confirms(old / NATIVE_PROGRAM, old / GATED_HOOK)):
        (staging / NATIVE_PROGRAM).parent.mkdir(exist_ok=True)
        for name in (NATIVE_PROGRAM, NATIVE_RECORD):
            shutil.copy2(old / name, staging / name)
        return None
    try:
        _build_gate_into(home, staging, limit)
        return "native gate: built again for this release"
    except (InstallError, OSError) as exc:
        (staging / NATIVE_PROGRAM).unlink(missing_ok=True)
        (staging / NATIVE_RECORD).parent.mkdir(exist_ok=True)
        _write_record(staging / NATIVE_RECORD, {**inputs, "program_sha256": None})
        why = str(exc) if isinstance(exc, InstallError) else type(exc).__name__
        return f"native gate: not built ({why}); Python answers. Try again with install.py --build-native"


def build_native(home: Path) -> str:
    """Build the gate from the INSTALLED files, whose bytes are first checked against the installed release pin."""
    skill_dir = home / ".claude" / "skills" / "cost-router"
    problem = installed_problem(home)
    if problem is not None:
        raise InstallError(f"the installed copy cannot be trusted as a source ({problem}); run install.py first")
    if not (skill_dir / NATIVE_SOURCE).is_file():
        raise InstallError("the installed release has no native gate; run install.py from a newer checkout first")
    _build_gate_into(home, skill_dir, NATIVE_BUILD_SECONDS)
    if hook_status(home)["hooks"][GATED_HOOK]:
        return "native gate built: it answers from the next tool call on"
    return ("native gate built, but the hook registered in ~/.claude/settings.json does not start it: run install.py "
            "(without --no-hook) from a trusted checkout of the vault")


def manifest_hash(m: dict[str, str]) -> str:
    return hashlib.sha256(json.dumps(dict(sorted(m.items())), sort_keys=True).encode("utf-8")).hexdigest()


def _is_installed_layout() -> bool:
    """True when this script is the INSTALLED copy: install() put the router and the policy inside it, and the
    repository layout `REPO = SKILL_SRC.parents[2]` would then be the home directory, not a checkout."""
    return (SKILL_SRC / "lib" / "claude_model_router.py").is_file() and (SKILL_SRC / "policy.json").is_file()


def _vault_shaped(root: Path) -> bool:
    return (root / "03_IMPLEMENTATION" / "packages" / "routing" / "route_cli.py").is_file()


def _norm_root(path) -> str:
    return os.path.normcase(os.path.realpath(str(path)))


def read_pinned_roots(skill_dir: Path) -> list[str]:
    """The vault roots recorded in an installed skill's config.json (empty when absent or malformed)."""
    try:
        data = json.loads((skill_dir / CONFIG_NAME).read_text(encoding="utf-8"))
        roots = data.get("vault_roots")
        return [r for r in roots if isinstance(r, str) and os.path.isabs(r)] if isinstance(roots, list) else []
    except (OSError, ValueError, AttributeError, RecursionError):
        return []


def _repo_head(repo: Path | None = None) -> str:
    repo = repo or REPO
    try:
        exe = release_pin.git_exe()
        git = dict(cwd=repo, capture_output=True, text=True, timeout=10)
        head = subprocess.run([exe, "rev-parse", "HEAD"], **git)
        if head.returncode != 0 or not head.stdout.strip():
            return "unknown"
        dirty = subprocess.run([exe, "status", "--porcelain", "--", ".claude/skills/cost-router",
                                "03_IMPLEMENTATION/packages/routing/claude_model_router.py",
                                "04_CONFIG/claude_model_routing.json"], **git)
        return head.stdout.strip() + ("+dirty" if dirty.stdout.strip() else "")
    except Exception:
        return "unknown"


_VERSION_REF = re.compile(r"^([0-9a-f]{7,40}|unknown|[A-Za-z0-9._/-]+)(\+dirty)?$")


def hook_status(home: Path) -> dict:
    """Read-only: which of our hooks are registered in the user settings, and does the Agent hook block on failure."""
    try:
        hooks = load_settings(home / ".claude" / "settings.json").get("hooks")
    except (OSError, ValueError):
        hooks = None
    hooks = hooks if isinstance(hooks, dict) else {}
    found: dict[str, bool] = {}
    block: dict[str, bool] = {sc: False for sc in FAIL_CLOSED_HOOKS}
    installed = home / ".claude" / "skills" / "cost-router"
    for event, script, matcher in HOOK_SPECS:
        ok = False
        expected = hook_entry(installed, script, matcher)["hooks"][0]["command"]  # the exact command of the INSTALLED copy
        for entry in hooks.get(event) or []:
            if not isinstance(entry, dict) or entry.get("matcher") != matcher:
                continue
            handlers = entry.get("hooks")
            for h in handlers if isinstance(handlers, list) else []:
                if isinstance(h, dict) and h.get("command") == expected:
                    ok = True
                    if script in FAIL_CLOSED_HOOKS and h.get("onFailure") == "block":
                        block[script] = True
        found[script] = ok
    return {"hooks": found, "hooks_registered": all(found.values()),
            "agent_hook_on_failure_block": block["hook_agent_model.py"],
            "enforce_hook_on_failure_block": block["hook_enforce_route.py"],
            "enforcement_hooks_on_failure_block": all(block.values())}


def _json_dict(path: Path):
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else None
    except (OSError, ValueError, RecursionError):
        return None


def pins_status(skill_dir: Path, agents_dir: Path, agents_src: Path | None) -> dict:
    """Read-only checks of the trust data install() writes: config.json (pinned vault roots) and agents.pinned.json
    must be the files install() recorded (pins.sha256.json); the privileged agent files in ~/.claude/agents must be the
    pinned ones; with a known source, the pins must equal the source agents. Other (non-privileged) agent files may be
    edited by the owner and are only listed."""
    record = _json_dict(skill_dir / PIN_RECORD) or {}
    def sha_of(name):
        try:
            return _file_sha(skill_dir / name)
        except OSError:
            return None
    config_ok = bool(record) and record.get(CONFIG_NAME) == sha_of(CONFIG_NAME) is not None
    pinned = _json_dict(skill_dir / PINNED_AGENTS)
    agents_pinned_ok = bool(record) and pinned is not None and record.get(PINNED_AGENTS) == sha_of(PINNED_AGENTS)
    policy_ok = bool(record) and record.get(POLICY_NAME) == sha_of(POLICY_NAME) is not None
    differing, edited = [], []
    for name, want in sorted((pinned or {}).items()):
        try:
            same = _lf_sha(agents_dir / name) == want
        except OSError:
            same = False
        if not same:
            (differing if Path(name).stem in PRIVILEGED_AGENTS else edited).append(name)
    if agents_src is not None and pinned is not None:
        source = {p.name: _lf_sha(p) for p in sorted(agents_src.glob("*.md"))}
        if source != pinned:
            agents_pinned_ok = False
    return {"pins_recorded": bool(record), "config_ok": config_ok, "agents_pinned_ok": agents_pinned_ok,
            "policy_ok": policy_ok, "agents_differing": differing, "agents_edited": edited,
            "pins_ok": bool(record) and config_ok and agents_pinned_ok and policy_ok and not differing}


def verify(home: Path, source_root: Path | None = None) -> dict:
    """Read-only: compare what install() would copy with the installed skill directory.

    Source: `source_root` (a checkout), else this checkout. From the INSTALLED copy without `source_root` there is
    no checkout to compare with: the installed tree is checked against its own VERSION manifest hash (integrity)."""
    skill_dir = home / ".claude" / "skills" / "cost-router"
    layout = "source"
    if source_root is not None:
        want = manifest(source_root / ".claude" / "skills" / "cost-router", {
            "lib/claude_model_router.py": source_root / "03_IMPLEMENTATION" / "packages" / "routing" / "claude_model_router.py",
            "policy.json": source_root / "04_CONFIG" / "claude_model_routing.json"})
        head = _repo_head(source_root)
        agents_src = source_root / ".claude" / "agents"
    elif _is_installed_layout():
        layout = "installed"
        want = None
        head = "unknown"
        agents_src = None
    else:
        want = source_manifest()
        head = _repo_head()
        agents_src = AGENTS_SRC
    have_all = manifest(skill_dir, with_registry=True) if skill_dir.is_dir() else {}
    if want is None:  # integrity only: the installed tree is its own reference, VERSION line 2 is the check
        want = {k: v for k, v in have_all.items() if k not in (REGISTRY_NAME, REGISTRY_HASHES_NAME)}  # the registry has its own check below
        for required in ("lib/claude_model_router.py", "policy.json", "hook_agent_model.py"):
            if required not in have_all:
                want[required] = "missing"
    have = {k: v for k, v in have_all.items()
            if (k != PIN_NAME or PIN_NAME in want) and k not in (REGISTRY_NAME, REGISTRY_HASHES_NAME)}  # an installed pin / registry is not drift
    registry_problem = ""
    registry_skipped: list = []
    if skill_dir.is_dir():  # the registry must be exactly what the compiler yields from the installed sidecars
        try:
            comp = _load_registry_compile().compile_full(
                skill_dir, home / ".claude" / "skills", agents_src if agents_src is not None else home / ".claude" / "agents")
            registry_skipped = list(comp.skipped)
            if not (skill_dir / REGISTRY_NAME).is_file():
                registry_problem = "registry.json is missing"
            elif (skill_dir / REGISTRY_NAME).read_bytes() != comp.data:
                registry_problem = "registry.json differs from a fresh compile of the installed sidecars"
            elif not (skill_dir / REGISTRY_HASHES_NAME).is_file():
                registry_problem = "registry.hashes.json is missing"
            elif (skill_dir / REGISTRY_HASHES_NAME).read_bytes() != comp.hashes:
                registry_problem = "registry.hashes.json differs from a fresh compile of the installed sidecars"
        except ValueError as exc:
            registry_problem = f"registry does not compile: {exc}"
    vfile = skill_dir / "VERSION"
    version = vfile.read_text(encoding="utf-8").splitlines() if vfile.is_file() else []
    missing = sorted(set(want) - set(have))
    extra = sorted(set(have) - set(want))
    differing = sorted(k for k in set(want) & set(have) if want[k] != have[k])
    version_problem = ""
    if version:
        if not _VERSION_REF.match(version[0].strip()):
            version_problem = f"line 1 is not a git ref or 'unknown': {version[0][:40]!r}"
        elif len(version) < 2 or version[1].strip() != manifest_hash(have_all):
            version_problem = "line 2 does not match the manifest hash of the installed tree"
    pins = pins_status(skill_dir, home / ".claude" / "agents", agents_src)
    native, native_detail = native_state(skill_dir)
    return {"ok": bool(version) and not (missing or extra or differing or version_problem or registry_problem)
            and pins["pins_ok"] and native != "mismatch", "registry_problem": registry_problem,
            "registry_skipped": registry_skipped, "native_gate": native, "native_gate_detail": native_detail,
            "installed_dir": str(skill_dir),
            "missing": missing, "extra": extra, "differing": differing,
            "installed_version": version, "source_version": [head, manifest_hash(want)],
            "version_missing": not version, "version_problem": version_problem, "layout": layout,
            "pinned_vault_roots": read_pinned_roots(skill_dir), **pins,
            **hook_status(home)}


def install(home: Path, with_hook: bool, force: bool, session_start: bool = False,
            with_context: bool = True, source_ref: str | None = None, self_update: bool = False,
            source_root: Path | None = None, pin_file: Path | None = None,
            pin_roots: tuple[Path, ...] = (), expect_installed: str | None = None) -> list[str]:
    if source_root is not None:
        skill_src = source_root / ".claude" / "skills" / "cost-router"
        router_src = source_root / "03_IMPLEMENTATION" / "packages" / "routing" / "claude_model_router.py"
        policy_src = source_root / "04_CONFIG" / "claude_model_routing.json"
        agents_src = source_root / ".claude" / "agents"
    else:
        skill_src, router_src, policy_src, agents_src = SKILL_SRC, ROUTER_SRC, POLICY_SRC, AGENTS_SRC
    touched: list[str] = []
    marker = home / ".claude" / DISABLED_MARKER
    if (session_start or self_update) and marker.exists():
        return [f"skipped: {marker} exists (cost-router was uninstalled on this machine; run install.py to re-enable)"]
    skill_dir = home / ".claude" / "skills" / "cost-router"
    settings_path, claude_md = home / ".claude" / "settings.json", home / ".claude" / "CLAUDE.md"
    _recover(home, skill_dir)
    if with_hook:  # fail before anything is copied
        _check_writable(settings_path)
        load_settings(settings_path)
    if with_context:
        _check_rules_file(claude_md)
    if self_update and source_ref is not None:  # re-checked under the lock: an install made during the fetch wins
        vfile = skill_dir / "VERSION"
        current = vfile.read_text(encoding="utf-8").splitlines()[:1] if vfile.is_file() else []
        expected = expect_installed or source_ref  # advancing to a newer release: the OLD release must still be installed
        if current != [expected]:
            raise ValueError(f"installed copy is no longer the pinned release {expected} (changed during the update)")
    pin_bytes = pin_data = None
    new_pin = pin_file or (skill_src / PIN_NAME if (skill_src / PIN_NAME).is_file() else None)
    if new_pin is not None:  # validate and read it once, before anything is copied or swapped
        try:
            pin_bytes = Path(new_pin).read_bytes()  # one read: the bytes validated are the bytes written
            pin_data = release_pin.parse_pin(pin_bytes)
        except (OSError, release_pin.PinError) as exc:
            raise InstallError(f"release pin {new_pin} is invalid: {exc}", "source-pin-invalid") from exc
        new_seq = pin_data["seq"]
        if source_ref is not None and pin_data["commit"] != source_ref:
            raise InstallError(f"release pin commit {pin_data['commit']} != --source-ref {source_ref}")
        if session_start:
            current = _session_start_gate(home, source_root or REPO, pin_data)
            if current:
                return [current]
        old_seq = _pin_seq(skill_dir / PIN_NAME)
        if old_seq is not None and new_seq < old_seq and not force:
            raise InstallError(f"downgrade refused: installed release pin seq {old_seq} > {new_seq} (--force to "
                               "override)", "downgrade-refused")
    # finding 1 chain: the bytes copied into ~/.claude become the hooks that guard every session, so each one must be
    # the pinned release (checked before anything is staged; a tampered checkout installs nothing)
    check_source_against_pin(pin_data, _source_files(skill_src, router_src, policy_src, agents_src),
                             str(new_pin) if new_pin is not None else "(none)")
    # Pinned vault roots (P1): the hooks run the Vault router only inside these. Kept from the previous install; this
    # checkout is added only when the installer runs FROM a checkout (never for a --source-root staging tree, which
    # is a temporary directory); --pin-root adds more (e.g. a vault worktree). Every root must really be a vault.
    roots = read_pinned_roots(skill_dir)
    candidates = list(pin_roots) + ([REPO] if source_root is None and not _is_installed_layout() else [])
    for cand in candidates:
        if not _vault_shaped(Path(cand)):
            if cand in pin_roots:
                raise ValueError(f"--pin-root {cand} has no 03_IMPLEMENTATION/packages/routing/route_cli.py")
            continue  # a checkout without the router (a skill-only copy) pins nothing
        roots.append(_norm_root(cand))
    roots = list(dict.fromkeys(roots))
    written = _written_history(home, skill_dir)
    _clear_leftovers(home, "cost-router.staging-*")
    agents_dir = home / ".claude" / "agents"
    for leftover in agents_dir.glob(".cost-router-*.tmp"):
        leftover.unlink(missing_ok=True)
    staging = home / ".claude" / f"cost-router.staging-{os.getpid()}"  # same filesystem, outside skills/
    pin_name = str(new_pin) if new_pin is not None else "(none)"
    try:
        shutil.copytree(skill_src, staging, ignore=shutil.ignore_patterns(*_IGNORE))  # chat/ is the claude.ai upload
        (staging / "lib").mkdir(exist_ok=True)
        shutil.copy2(router_src, staging / "lib" / "claude_model_router.py")
        shutil.copy2(policy_src, staging / "policy.json")
        (staging / PIN_NAME).write_bytes(pin_bytes)  # the pin being installed replaces whatever the source had
        agents = {src.name: src.read_bytes() for src in sorted(agents_src.glob("*.md"))}  # read once: checked = written
        _check_staged(staging, agents, pin_data, pin_name, complete=source_ref is None)
        native = _carry_native(home, skill_dir, staging,
                               NATIVE_REFRESH_SECONDS if session_start or self_update else NATIVE_BUILD_SECONDS)
        if native:
            touched.append(native)
        (staging / CONFIG_NAME).write_text(json.dumps({"schema": 1, "vault_roots": roots}, indent=2) + "\n",
                                           encoding="utf-8")
        registry_skipped: list[str] = []
        try:  # specialist registry: a bad SHIPPED sidecar fails the install; a bad user-scope one is skipped and reported
            _load_registry_compile().write_registry(staging, home / ".claude" / "skills", agents_src, report=registry_skipped)
        except ValueError as exc:
            raise InstallError(f"specialist registry does not compile: {exc}") from exc
        touched.extend(f"registry: {line}" for line in registry_skipped)
        # a --source-root staging tree is not a checkout: asking git there could answer for an unrelated repository
        head = _repo_head() if source_root is None else (source_ref or "unknown")
        (staging / SOURCE_HEAD).write_text(head + "\n", encoding="utf-8")
        (staging / "VERSION").write_text(
            f"{source_ref or pin_data['commit']}\n{manifest_hash(manifest(staging, with_registry=True))}\n",
            encoding="utf-8")
        writes: list[tuple[Path, bytes]] = []
        backups: list[tuple[Path, Path]] = []
        agent_hashes = {}
        for name, data in agents.items():
            dst = agents_dir / name
            digest = hashlib.sha256(data).hexdigest()
            if dst.exists() and not force:
                current = _sha(dst)
                if current == digest:
                    agent_hashes[name] = current
                    touched.append(f"{dst} (already current)")
                    continue
                if current not in written.get(name, ()):
                    if Path(name).stem in PRIVILEGED_AGENTS:
                        # the hooks trust only the pinned definition of a privileged agent: keeping an edited copy
                        # would leave every spawn blocked or noted, so back it up and install the pinned one
                        backup = dst.with_name(f"{name}.bak-{time.strftime('%Y%m%d-%H%M%S')}")
                        backups.append((dst, backup))
                        touched.append(f"{dst} (edited here: backed up to {backup}, replaced by the pinned definition)")
                    else:
                        touched.append(f"{dst} (kept existing: edited here; --force to overwrite)")
                        continue
            writes.append((dst, data))
            agent_hashes[name] = digest
            touched.append(str(dst))
        (staging / AGENT_MANIFEST).write_text(json.dumps(agent_hashes, indent=2) + "\n", encoding="utf-8")
        # hook_agent_model compares a resolved privileged definition (fable-consultant, vault-reviewer, any opus/fable
        # agent) with these hashes: a project .claude/agents/<name>.md is searched before ~/.claude/agents
        (staging / PINNED_AGENTS).write_text(json.dumps(
            {n: hashlib.sha256(d.replace(b"\r\n", b"\n").replace(b"\r", b"\n")).hexdigest()
             for n, d in agents.items()}, indent=2) + "\n", encoding="utf-8")
        (staging / PIN_RECORD).write_text(
            json.dumps({n: _file_sha(staging / n) for n in (CONFIG_NAME, PINNED_AGENTS, POLICY_NAME)}, indent=2)
            + "\n", encoding="utf-8")

        # ---- commit: everything below is put back if any step fails --------------------------------------------
        undo: list = []

        def guard(path: Path) -> None:
            state = _file_state(path)
            undo.append(lambda: _restore(path, state))

        try:
            old = _swap_in(staging, skill_dir)
            undo.append(lambda: _swap_back(skill_dir, old))
            agents_dir.mkdir(parents=True, exist_ok=True)
            for dst, backup in backups:
                guard(backup)
                shutil.copy2(dst, backup)
            for dst, data in writes:
                guard(dst)
                _replace_file(dst, data)
            touched.insert(0, str(skill_dir) + (f" (source {source_ref})" if source_ref else ""))
            if with_hook:  # --no-hook keeps settings.json untouched altogether
                for path in (settings_path, settings_path.with_name(SETTINGS_BACKUP), settings_path.parent / DENY_ADDED,
                             settings_path.parent / EFFORT_ADDED):
                    guard(path)
                # the owner agreed to the line for agents in a run of his own, not in an automatic update
                said = _edit_settings(settings_path, skill_dir, deny=with_context, effort=not self_update)
                touched.append(f"{settings_path} (UserPromptSubmit + PreToolUse/Agent + SessionStart repo-map and "
                               "self-update hooks)")
                if said:
                    touched.append(f"{settings_path} ({said})")
                if with_context:
                    touched.append(f"{settings_path} ({len(DENY_RULES)} Read deny rules)")
            if with_context:
                guard(claude_md)
                touched.append(merge_rules(claude_md) + " (context-economy rules block)")
            if not (session_start or self_update) and marker.exists():
                marker.unlink()
                touched.append(f"removed {marker} (re-enabled)")
        except BaseException:
            for step in reversed(undo):
                try:
                    step()
                except OSError:
                    pass  # keep restoring the rest; the original error is the one reported
            raise
    finally:
        shutil.rmtree(staging, ignore_errors=True)
    _clear_leftovers(home, "cost-router.old-*")
    return touched


def uninstall(home: Path) -> list[str]:
    touched: list[str] = []
    claude = home / ".claude"
    skill_dir = claude / "skills" / "cost-router"
    settings, claude_md = claude / "settings.json", claude / "CLAUDE.md"
    # everything that can refuse is checked before anything changes
    if settings.exists():
        _check_writable(settings)
        load_settings(settings)
    if RULES_START in _check_rules_file(claude_md):
        _check_writable(claude_md)
    written = _written_history(home, skill_dir)
    # hooks first and the skill directory last: a blocking hook must never point to a script that is gone
    if settings.exists():
        said = _edit_settings(settings, skill_dir, deny=True, remove=True, effort=True)
        touched += [f"{settings} (hook removed)", f"{settings} (deny rules removed)"]
        if said:
            touched.append(f"{settings} ({said})")
    (claude / EFFORT_ADDED).unlink(missing_ok=True)
    marker = claude / DISABLED_MARKER
    marker.parent.mkdir(parents=True, exist_ok=True)
    marker.write_text("cost-router uninstalled; the SessionStart hook will not reinstall it. Delete this file or run "
                      "install.py to re-enable.\n", encoding="utf-8")
    touched.append(f"wrote {marker} (SessionStart will not reinstall)")
    if claude_md.exists():
        touched.append(merge_rules(claude_md, remove=True) + " (rules block removed)")
    opt_in = claude / OPT_IN_MARKER
    if opt_in.exists():
        opt_in.unlink()
        touched.append(f"removed {opt_in} (auto-refresh opt-in)")
    for name in SHIPPED_AGENTS:
        p = claude / "agents" / name
        source = AGENTS_SRC / name
        ours = set(written.get(name, ())) | ({_sha(source)} if source.is_file() else set())
        if p.exists() and _sha(p) in ours:
            _retry(p.unlink)
            touched.append(f"removed {p}")
    _clear_leftovers(home, "cost-router.staging-*")
    _clear_leftovers(home, "cost-router.old-*")
    if skill_dir.is_symlink():
        skill_dir.unlink()
        touched.append(f"removed {skill_dir}")
    elif skill_dir.exists():
        trash = claude / f"cost-router.staging-{os.getpid()}-removed"
        _retry(os.replace, skill_dir, trash)  # fails whole or not at all, unlike deleting in place
        shutil.rmtree(trash, ignore_errors=True)
        touched.append(f"removed {skill_dir}")
    return touched


def _session_start_gate(home: Path, repo: Path, pin_data: dict) -> str | None:
    """What an automatic session start may do. None: install. A string: nothing to do. Raises to refuse.

    The checkout is whatever branch happens to be open, so only a release signed for this machine's trust anchor
    may replace hooks and agents used by every project. A manual install.py run is the owner's explicit path."""
    skill_dir = home / ".claude" / "skills" / "cost-router"
    have, seq = _pin_seq(skill_dir / PIN_NAME), pin_data["seq"]
    problem = installed_problem(home)
    if have is not None and have >= seq and problem is None:
        return f"skipped: the installed release (seq {have}) is current"
    if have is None and skill_dir.is_dir():
        raise InstallError("the installed release pin cannot be read, so an older release cannot be ruled out; run "
                           "install.py by hand. Nothing was changed", "installed-pin-unreadable")
    if have is not None and seq < have:
        raise InstallError(f"this checkout holds release seq {seq}, older than the installed seq {have} ({problem}). "
                           "Nothing was changed", "older-release")
    try:
        ok, code = _load_release_sig().verify_release(repo, pin_data, home=home, fetch=False)
    except Exception:
        ok, code = False, "sig-unsupported"  # a broken verifier never means "no check"
    if not ok:
        raise InstallError(f"--session-start installs release seq {seq} only when its signed tag verifies ({code}). "
                           "Nothing was changed", code)
    return None


def _registered_scripts(settings: dict) -> list[str]:
    """Absolute script paths named by our registered hook commands."""
    found = []
    for entries in settings.get("hooks", {}).values():
        for entry in entries if isinstance(entries, list) else []:
            handlers = entry.get("hooks") if isinstance(entry, dict) else None
            for h in handlers if isinstance(handlers, list) else []:
                if isinstance(h, dict) and _owned(h):
                    found += [p for p in re.findall(r'"([^"]*cost-router[/\\]hook_\w+\.py)"', str(h.get("command", "")))
                              if "$" not in p]
    return found


def doctor(home: Path) -> dict:
    """Read-only health report: every check with its remedy. No home path appears in it."""
    claude = home / ".claude"
    skill_dir = claude / "skills" / "cost-router"
    opted = auto_refresh_opted_in(home)
    checks: list[dict] = []

    def add(name: str, ok, detail: str, remedy: str = "") -> None:
        checks.append({"name": name, "ok": bool(ok), "detail": detail, "remedy": "" if ok else remedy})

    remedy_of = {code: remedy for code, (_, remedy) in release_pin.REASONS.items()}
    git = release_pin.git_exe()
    add("git", git, "found" if git else "not found on PATH", remedy_of["no-git"])
    try:
        sig = _load_release_sig()
    except Exception:
        sig = None
        for name in ("ssh-keygen", "trust-anchor"):
            add(name, False, "not checked: lib/release_sig.py is missing or damaged", remedy_of["install-failed"])
    if sig is not None:
        ssh = sig.ssh_keygen_exe(git)
        later = "" if opted else " (needed only once auto-refresh is on)"
        add("ssh-keygen", ssh or not opted,
            "found" if ssh else "not found, so no release signature can be checked" + later, remedy_of["sig-unsupported"])
        try:
            raw = (sig.trust_dir(home) / "allowed_signers").read_bytes()
            anchor = "present" if sig.parse_anchor(raw) else "not in the accepted format"
        except OSError:
            anchor = "missing"
        add("trust-anchor", anchor == "present" or not opted, anchor + ("" if anchor == "present" else later),
            "Put the release public key in ~/.claude/trust/allowed_signers, one line: cost-router-release "
            "namespaces=\"git\" ssh-ed25519 <key>.")
    add("auto-refresh", True, "on (opted in)" if opted else "off (default)")
    if (claude / DISABLED_MARKER).exists():
        add("disabled-marker", False, "cost-router was uninstalled on this machine", remedy_of["uninstalled"])
    problem = installed_problem(home)
    add("installed", problem is None, problem or "intact and equal to its release pin", remedy_of["installed-pin-unreadable"])
    try:
        ref = (skill_dir / "VERSION").read_text(encoding="utf-8").splitlines()[0].strip()
        pin = release_pin.load_pin(skill_dir / PIN_NAME)
    except (OSError, ValueError, IndexError, release_pin.PinError):
        ref, pin = "", None
    pinned = bool(pin) and ref == pin["commit"]
    add("version", pinned, f"release seq {pin['seq']}" if pinned else
        "VERSION does not name the installed release pin, so self-update refuses it", remedy_of["not-pinned-install"])
    try:
        settings = load_settings(claude / "settings.json")
        add("settings", True, "readable")
    except (OSError, ValueError):
        settings = {}
        add("settings", False, "~/.claude/settings.json cannot be read as Claude Code settings",
            remedy_of["settings-invalid"])
    status = hook_status(home)
    missing = [name for name, ok in status["hooks"].items() if not ok]
    add("hooks", not missing and status["enforcement_hooks_on_failure_block"],
        "not registered: " + ", ".join(missing) if missing else "registered",
        "Run install.py (without --no-hook) from a trusted checkout of the vault.")
    gone = sorted({Path(p).name for p in _registered_scripts(settings) if not Path(p).is_file()})
    add("hook-scripts", not gone, "registered but missing: " + ", ".join(gone) if gone else "present",
        "Run install.py from a trusted checkout of the vault, or --uninstall to remove the registrations.")
    native, detail = native_state(skill_dir)
    if native == "ready" and not _gate_confirms(skill_dir / NATIVE_PROGRAM, skill_dir / GATED_HOOK):
        native, detail = "mismatch", "the program does not start or does not confirm the installed hook"
    add("native-gate", native in ("absent", "ready"), detail,
        "Delete the native/bin folder of the installed skill, and Python answers again. For the faster start run "
        "install.py --build-native after that (needs rustc).")
    last, malformed = release_pin.read_status(home)
    if malformed:
        add("status-file", False, "~/.claude/cost-router.status.json is malformed",
            "Delete it; the next install.py run writes it again.")
    add("last-outcome", last is None or last["outcome"] == "ok",
        f"{last['outcome']} ({last['reason']}, {last['time']})" if last else "none recorded",
        last["remedy"] if last else "")
    return {"schema": 1, "healthy": all(c["ok"] for c in checks), "checks": checks}


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--home", type=Path, default=Path.home())
    ap.add_argument("--no-hook", action="store_true")
    ap.add_argument("--force", action="store_true")
    ap.add_argument("--no-context", action="store_true", help="skip the global CLAUDE.md rules block and Read deny rules")
    ap.add_argument("--uninstall", action="store_true")
    ap.add_argument("--self-update", action="store_true",
                    help="what the self-update hook runs: hooks included, skipped after an --uninstall, never re-enables")
    ap.add_argument("--source-root", type=Path,
                    help="copy the skill, router, policy and agents from this repo-shaped tree (the self-update hook "
                         "passes its verified staging dir)")
    ap.add_argument("--pin-root", type=Path, action="append", default=[],
                    help="pin one more vault root (a checkout or worktree with 03_IMPLEMENTATION/packages/routing/"
                         "route_cli.py): only pinned roots ever run the Vault router from a hook. The checkout this "
                         "installer runs from is pinned automatically; pins survive re-installs")
    ap.add_argument("--release-pin", type=Path,
                    help="release_pin.json to record in the install (validated); a lower seq than the installed pin "
                         "is refused unless --force")
    ap.add_argument("--expect-installed", help="with --self-update: the commit the installed copy must still be at "
                                               "(default --source-ref; the follow-main hook passes the OLD release)")
    ap.add_argument("--source-ref", help="commit the files came from (written to VERSION; set by the self-update hook)")
    ap.add_argument("--session-start", action="store_true", help="quiet mode for the SessionStart hook: implies --no-hook, honours the disabled marker")
    ap.add_argument("--build-native", action="store_true",
                    help="compile native/gate.rs of the installed copy with the local rustc: a faster start for the hook "
                         "that runs on every file, search and shell call (optional; Python answers without it)")
    ap.add_argument("--verify", action="store_true", help="read-only: compare the installed skill with this source; exit 1 on any difference")
    ap.add_argument("--doctor", action="store_true",
                    help="read-only: report what would stop this install from working or updating; exit 0 if healthy")
    ap.add_argument("--json", action="store_true", help="with --verify or --doctor: print a JSON object")
    ap.add_argument("--require-hooks", action="store_true",
                    help="with --verify: also exit 1 unless every hook is registered and the enforcement hooks (Agent model + enforce route) have onFailure=block")
    a = ap.parse_args(argv)
    for stream in (sys.stdout, sys.stderr):  # a legacy console must not turn a non-ASCII home path into a traceback
        try:
            stream.reconfigure(errors="backslashreplace")
        except (AttributeError, ValueError, OSError):
            pass
    if (a.session_start or a.self_update) and (os.environ.get("COST_ROUTER_NO_SELF_INSTALL", "").strip() == "1"
                            or os.environ.get("COST_ROUTER_OFF", "").strip().lower() in ("1", "true", "yes", "on")):
        return 0  # isolation / kill switch (COST_ROUTER_OFF: every hook is inert) (benchmark children): no output, no writes, never touches --home
    if (a.session_start or a.self_update) and not auto_refresh_opted_in(a.home):
        return 0  # default OFF (owner, 2026-10-22): a session start never rewrites ~/.claude without an opt-in
    if a.session_start:
        a.no_hook = True
        a.no_context = True
    if a.doctor:
        report = doctor(a.home)
        if a.json:
            print(json.dumps(report, indent=2))
        else:
            for c in report["checks"]:
                print(f"{'ok  ' if c['ok'] else 'FAIL'} {c['name']}: {c['detail']}")
                if not c["ok"]:
                    print(f"     remedy: {c['remedy']}")
            print("healthy" if report["healthy"] else "NOT healthy")
        return 0 if report["healthy"] else 1
    if a.build_native:
        try:
            with install_lock(a.home, wait=30):
                print(build_native(a.home))
        except (LockBusy, InstallError, OSError) as exc:
            print(f"native gate not built: {' '.join(str(exc).split())[:1500]}", file=sys.stderr)
            return 1
        return 0
    if a.source_root is not None:
        a.source_root = a.source_root.resolve()
        checks = (a.source_root / "03_IMPLEMENTATION" / "packages" / "routing" / "claude_model_router.py",
                  a.source_root / "04_CONFIG" / "claude_model_routing.json", a.source_root / ".claude" / "agents",
                  a.source_root / ".claude" / "skills" / "cost-router" / "SKILL.md")
    elif a.verify and _is_installed_layout():
        checks = ()  # the installed copy has no checkout beside it: --verify checks its own integrity
    elif _is_installed_layout():
        print("this is the installed copy: run install.py from a checkout, or pass --source-root <checkout>",
              file=sys.stderr)
        return 1
    else:
        checks = (ROUTER_SRC, POLICY_SRC, AGENTS_SRC)
    for p in checks:
        if not p.exists():
            print(f"missing source: {p}", file=sys.stderr)
            return 1
    if a.verify:
        r = verify(a.home, a.source_root)
        if a.json:
            print(json.dumps(r, indent=2))
        else:
            for key in ("missing", "extra", "differing"):
                for rel in r[key]:
                    print(f"{key}: {rel}")
            print("installed VERSION: " + (" / ".join(r["installed_version"]) or "MISSING"))
            print("pinned vault roots (config.json): " + (", ".join(r["pinned_vault_roots"]) or "none"))
            if not r["pins_ok"]:
                print("PINS problem: config.json ok=%s, agents.pinned.json ok=%s, policy.json ok=%s, recorded=%s, privileged "
                      "agent files differing: %s" % (r["config_ok"], r["agents_pinned_ok"], r["policy_ok"],
                                                     r["pins_recorded"],
                                         ", ".join(r["agents_differing"]) or "none"))
            if r["agents_edited"]:
                print("agent files edited here (not privileged, informational): " + ", ".join(r["agents_edited"]))
            if r["version_problem"]:
                print("VERSION problem: " + r["version_problem"])
            if r.get("registry_problem"):
                print("registry problem:  " + r["registry_problem"])
            for line in r.get("registry_skipped", []):
                print("registry: " + line)
            print(f"native gate: {r['native_gate']} ({r['native_gate_detail']})")
            print("source VERSION:    " + " / ".join(r["source_version"]) + f"  (layout: {r['layout']})")
            print("hooks registered in user settings: " + ("yes" if r["hooks_registered"] else
                  "NO (" + ", ".join(k for k, v in r["hooks"].items() if not v) + ")"))
            print("Agent hook onFailure=block: " + ("yes" if r["agent_hook_on_failure_block"] else "NO"))
            print("Enforce-route hook onFailure=block: " + ("yes" if r["enforce_hook_on_failure_block"] else "NO"))
            print("OK: installed skill matches this source" if r["ok"] else "DIFFERENT: run install.py to refresh")
        hooks_ok = r["hooks_registered"] and r["enforcement_hooks_on_failure_block"]
        return 0 if r["ok"] and (hooks_ok or not a.require_hooks) else 1
    quiet = a.session_start or a.self_update  # hook-driven: never wait on another run, skip instead
    try:
        with install_lock(a.home, wait=0 if quiet else 30):
            if a.self_update:  # keep whatever the owner chose at install time
                a.no_context = not _context_installed(a.home)
            touched = uninstall(a.home) if a.uninstall else install(
                a.home, not a.no_hook, a.force, a.session_start, not a.no_context, a.source_ref, a.self_update,
                a.source_root, a.release_pin, tuple(a.pin_root), a.expect_installed)
    except LockBusy as exc:
        if quiet:
            print(f"skipped: {exc}")
            _tell_hook(a, "lock-busy")
            return 0
        return _report_failure(a, exc, "lock-busy")
    except InstallError as exc:
        return _report_failure(a, exc, exc.reason)
    except ValueError as exc:
        return _report_failure(a, exc, "install-failed")
    except OSError as exc:
        where = f" ({exc.filename})" if exc.filename else ""
        return _report_failure(a, f"{type(exc).__name__}: {exc.strerror or exc}{where}", "io-error")
    print("\n".join(touched) or "nothing to do")
    if touched and touched[0].startswith("skipped:"):
        _tell_hook(a, "disabled")
        return 0  # nothing was done, so the last recorded outcome stands
    release_pin.write_status(a.home, "uninstalled" if a.uninstall else "installed")
    _tell_hook(a, "installed")
    if not a.uninstall:
        print("\nDone. New sessions in every project load the skill; type /cost-router to invoke it by hand."
              + ("" if a.no_hook else " Each non-trivial prompt now gets a one-line route hint, each session"
                 " starts with a map of its repository. Automatic refresh (at most hourly) is OFF until you opt in:"
                 " create ~/.claude/cost-router.auto-refresh or set COST_ROUTER_SELF_INSTALL=1; it follows only"
                 " releases signed for ~/.claude/trust/allowed_signers. Check with install.py --doctor."))
    return 0


def _tell_hook(a, reason: str) -> None:
    """The self-update hook reads this line: exit code 0 alone also covers "skipped, nothing installed"."""
    if a.self_update:
        print(f"outcome: {reason}")


def _report_failure(a, problem, reason: str) -> int:
    """One line, never a traceback; the reason code (no paths) goes to the status file."""
    verb = "not installed"
    if a.uninstall:
        verb = "not uninstalled" if isinstance(problem, InstallError) else "not uninstalled completely"
    line = " ".join(str(problem).split())
    print(f"{verb}: {line[:1500]}", file=sys.stderr)
    release_pin.write_status(a.home, reason)
    _tell_hook(a, reason)
    return 2 if isinstance(problem, SourcePinMismatch) else 1


if __name__ == "__main__":
    raise SystemExit(main())
