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
    python3 .claude/skills/cost-router/install.py --home <dir>    # another HOME (tests)
    python3 .claude/skills/cost-router/install.py --session-start # what the SessionStart hook runs:
                                                                  # skill + agents only, and nothing at
                                                                  # all after an --uninstall (marker file)
    python3 .claude/skills/cost-router/install.py --release-pin <file>  # install and record this pinned release
    python3 .claude/skills/cost-router/install.py --source-root <dir>   # copy from <dir> (a verified staging tree)
    --session-start and --self-update do nothing unless the owner opted in (default OFF since
    2026-10-22): COST_ROUTER_SELF_INSTALL=1, or create ~/.claude/cost-router.auto-refresh.

What it does (idempotent, prints every path it touched):
  1. copies this skill directory to ~/.claude/skills/cost-router/ and the canonical router
     module + policy into its lib/ so it works outside this repository;
  2. copies the subagents (Explore, vault-worker, vault-reviewer, fable-consultant, check-runner,
     dfir-analyst, test-author: every .claude/agents/*.md, all pinned in agents.pinned.json) to
     ~/.claude/agents/; a file of that name is replaced only when it is still the copy an earlier
     install wrote (owner edits are kept; --force overwrites them too);
  3. merges seven hooks into ~/.claude/settings.json (kept out with --no-hook): UserPromptSubmit (one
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
     --uninstall removes exactly the block and these rules.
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
import subprocess
import sys
import time
from contextlib import contextmanager
from pathlib import Path

SKILL_SRC = Path(__file__).resolve().parent


def _load_release_pin():
    import importlib.util
    spec = importlib.util.spec_from_file_location("cost_router_release_pin", SKILL_SRC / "lib" / "release_pin.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


release_pin = _load_release_pin()


def _load_registry_compile():
    import importlib.util
    spec = importlib.util.spec_from_file_location("cost_router_registry_compile", SKILL_SRC / "lib" / "registry_compile.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


registry_compile = _load_registry_compile()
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
    ("PostToolUse", "hook_agent_usage.py", "Agent|Task"),
    ("SessionStart", "hook_repo_map.py", "startup|clear|compact"),
    ("SessionStart", "hook_self_update.py", "startup|resume"),
)
HOOK_TIMEOUT = {"hook_self_update.py": 60}  # seconds; a fetch is about two, the rest is margin
PRIVILEGED_AGENTS = ("fable-consultant", "fable-executor", "vault-reviewer")  # also pinned for the Agent hook
SHIPPED_AGENTS = ("Explore.md", "vault-worker.md", "vault-reviewer.md", "fable-consultant.md", "check-runner.md",
                  "dfir-analyst.md", "test-author.md", "fable-executor.md")  # removed by --uninstall when still the copy install wrote
AGENT_MANIFEST = "agents.sha256.json"  # under the installed skill: hashes of the agent files it wrote
DENY_RULES = (  # pure caches only: never source, never worth reading (deny beats any project allow, so
    # dependency trees such as node_modules/.venv and build output such as dist/ stay readable for debugging)
    "Read(**/__pycache__/**)", "Read(**/.pytest_cache/**)", "Read(**/.mypy_cache/**)",
    "Read(**/.ruff_cache/**)", "Read(**/.git/objects/**)",
)
DENY_ADDED = "cost-router.deny-added.json"  # the rules this installer added, so uninstall removes only those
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


# Hooks that are enforcement, not hints: the launcher propagates the script's exit code (`exit $?`) and the
# registration carries onFailure=block, so a crash of the script blocks. hook_agent_model.py also exits 2 when no
# Python is found: it only covers Agent|Task spawns. hook_enforce_route.py deliberately exits 0 when no Python is
# found: it covers Read/Grep/Bash/Edit/Write, so exit 2 would brick EVERY session on an install without Python.
# That is safe for fable-executor: it cannot be spawned without Python, because the hook_agent_model launcher exits 2
# then. The script itself stays fail-open for plain route hints and fail-closed for fable-executor.
FAIL_CLOSED_HOOKS = {
    "hook_agent_model.py": "cost-router: Python is required for Agent routing; blocking the spawn",
    "hook_enforce_route.py": None,  # no Python -> exit 0 (see above)
}


def hook_entry(skill_dir: Path, script: str = "hook_prompt_route.py", matcher=None) -> dict:
    target = (skill_dir / script).as_posix()
    if script in FAIL_CLOSED_HOOKS:
        cmd = (f'for py in python3 python; do if "$py" -c "import sys" >/dev/null 2>&1; then '
               f'"$py" -I "{target}"; exit $?; fi; done; '
               + (f'echo "{FAIL_CLOSED_HOOKS[script]}" >&2; exit 2' if FAIL_CLOSED_HOOKS[script] else "exit 0"))
    else:
        cmd = (f'for py in python3 python; do if "$py" -c "import sys" >/dev/null 2>&1; then '
               f'"$py" -I "{target}"; exit 0; fi; done; exit 0')
    handler = {"type": "command", "command": cmd, "timeout": HOOK_TIMEOUT.get(script, 10)}
    if script in FAIL_CLOSED_HOOKS:
        handler["onFailure"] = "block"
    entry = {"hooks": [handler]}
    return {"matcher": matcher, **entry} if matcher else entry


def _owned(entry) -> bool:
    return HOOK_MARK in json.dumps(entry).replace("\\\\", "/")


def load_settings(settings_path: Path) -> dict:
    """Parse the user settings or raise ValueError with a message that names the file."""
    if not settings_path.exists():
        return {}
    try:
        data = json.loads(settings_path.read_text(encoding="utf-8"))
    except json.JSONDecodeError as exc:
        raise ValueError(f"{settings_path} is not strict JSON ({exc.msg} at line {exc.lineno}); "
                         "remove comments/trailing commas or run with --no-hook") from exc
    if not isinstance(data, dict):
        raise ValueError(f"{settings_path} must contain a JSON object")
    return data


def merge_hook(settings_path: Path, skill_dir: Path, remove: bool = False) -> str:
    settings = load_settings(settings_path)
    hooks = settings.setdefault("hooks", {})
    for event in dict.fromkeys(spec[0] for spec in HOOK_SPECS):  # an event may carry several of our hooks
        entries = [e for e in hooks.get(event, []) if not _owned(e)]
        if not remove:
            entries += [hook_entry(skill_dir, script, matcher) for ev, script, matcher in HOOK_SPECS if ev == event]
        if entries:
            hooks[event] = entries
        else:
            hooks.pop(event, None)
    if not hooks:
        settings.pop("hooks", None)
    settings_path.parent.mkdir(parents=True, exist_ok=True)
    settings_path.write_text(json.dumps(settings, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return str(settings_path)


def _sha(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _written(skill_dir: Path) -> dict:
    """Hashes of the agent files the previous install wrote (empty when unknown)."""
    try:
        data = json.loads((skill_dir / AGENT_MANIFEST).read_text(encoding="utf-8"))
        return data if isinstance(data, dict) else {}
    except (OSError, ValueError):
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


def _swap_in(staging: Path, skill_dir: Path) -> None:
    """Replace skill_dir with staging by renames; on failure the previous copy stays in place."""
    old = staging.with_name(f"cost-router.old-{os.getpid()}")
    skill_dir.parent.mkdir(parents=True, exist_ok=True)
    if skill_dir.exists():
        os.replace(skill_dir, old)
    try:
        os.replace(staging, skill_dir)
    except OSError:
        if old.exists():
            os.replace(old, skill_dir)
        raise
    shutil.rmtree(old, ignore_errors=True)


def merge_deny(settings_path: Path, remove: bool = False) -> str:
    """Add the missing DENY_RULES; on removal drop only the ones recorded as added by us."""
    settings = load_settings(settings_path)
    record = settings_path.parent / DENY_ADDED
    try:
        added = set(json.loads(record.read_text(encoding="utf-8")))
    except (OSError, ValueError, TypeError):
        added = set()
    perms = settings.setdefault("permissions", {})
    deny = list(perms.get("deny", []))
    if remove:
        deny = [r for r in deny if r not in added]
        record.unlink(missing_ok=True)
    else:
        for rule in DENY_RULES:
            if rule not in deny:
                deny.append(rule)
                added.add(rule)
        record.write_text(json.dumps(sorted(added & set(DENY_RULES)), indent=1) + "\n", encoding="utf-8")
    if deny:
        perms["deny"] = deny
    else:
        perms.pop("deny", None)
    if not perms:
        settings.pop("permissions", None)
    settings_path.parent.mkdir(parents=True, exist_ok=True)
    settings_path.write_text(json.dumps(settings, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    return str(settings_path)


def merge_rules(claude_md: Path, remove: bool = False) -> str:
    """Insert, refresh or remove the marked block; every other byte of the file is kept as is
    (line endings included). A damaged block (markers missing, repeated or out of order) is left
    alone and reported rather than guessed at."""
    def read() -> str:
        with open(claude_md, encoding="utf-8", newline="") as fh:
            return fh.read()

    def write(text: str) -> None:
        claude_md.parent.mkdir(parents=True, exist_ok=True)
        with open(claude_md, "w", encoding="utf-8", newline="") as fh:
            fh.write(text)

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
        has_block = RULES_START in claude_md.read_text(encoding="utf-8")
    except OSError:
        has_block = False
    return has_block or (home / ".claude" / DENY_ADDED).exists()


_IGNORE = ("__pycache__", "chat")
CONFIG_NAME = "config.json"  # machine-local pinned vault roots, written by install(), never part of a source
PINNED_AGENTS = "agents.pinned.json"  # sha256 of the SOURCE agent files: the trust root of privileged definitions
PIN_RECORD = "pins.sha256.json"  # sha256 of config.json, agents.pinned.json and policy.json as install() wrote them
POLICY_NAME = "policy.json"  # the fable-executor gate reads its flag ONLY from this copy, verified against PIN_RECORD
_GENERATED = {"VERSION", AGENT_MANIFEST, CONFIG_NAME, PINNED_AGENTS, PIN_RECORD}  # written by install(), not part of the source manifest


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


class SourcePinMismatch(ValueError):
    """A file install() would copy is not byte-for-byte the pinned release (finding 1 chain): never install."""


def _source_files(skill_src: Path, router_src: Path, policy_src: Path, agents_src: Path) -> dict[str, Path]:
    """Repository-relative path (the pin's key) -> source file, for every file install() copies from a source tree."""
    out: dict[str, Path] = {}
    base = release_pin.PIN_REPO_PATH.rsplit("/", 1)[0]
    for dirpath, dirnames, filenames in os.walk(skill_src):
        dirnames[:] = [d for d in dirnames if d not in _IGNORE]
        for name in filenames:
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
        if want is None:
            bad.append(f"{rel} (not in the pin)")
            continue
        try:
            if path.is_symlink():
                bad.append(f"{rel} (a link)")
                continue
            if want not in (_file_sha(path), _lf_sha(path)):
                bad.append(f"{rel} (sha256 differs)")
        except OSError as exc:
            bad.append(f"{rel} ({type(exc).__name__})")
    if bad:
        shown = ", ".join(bad[:8]) + (f" and {len(bad) - 8} more" if len(bad) > 8 else "")
        raise SourcePinMismatch(f"source files do not match the release pin {pin_name} (seq {pin_data['seq']}, "
                                f"commit {pin_data['commit'][:12]}): {shown}. Nothing was changed; check out the "
                                "pinned commit or regenerate the pin with lib/release_pin.py generate")


def _pin_seq(path: Path) -> int | None:
    try:
        return release_pin.load_pin(path)["seq"]
    except release_pin.PinError:
        return None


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
    except (OSError, ValueError, AttributeError):
        return []


def _repo_head(repo: Path | None = None) -> str:
    repo = repo or REPO
    try:
        git = dict(cwd=repo, capture_output=True, text=True, timeout=10)
        head = subprocess.run(["git", "rev-parse", "HEAD"], **git)
        if head.returncode != 0 or not head.stdout.strip():
            return "unknown"
        dirty = subprocess.run(["git", "status", "--porcelain", "--", ".claude/skills/cost-router",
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
    except ValueError:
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
            for h in entry.get("hooks") or []:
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
    except (OSError, ValueError):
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
            comp = registry_compile.compile_full(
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
    return {"ok": bool(version) and not (missing or extra or differing or version_problem or registry_problem)
            and pins["pins_ok"], "registry_problem": registry_problem, "registry_skipped": registry_skipped,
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
    if with_hook:
        load_settings(home / ".claude" / "settings.json")  # fail before anything is copied
    skill_dir = home / ".claude" / "skills" / "cost-router"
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
            raise ValueError(f"release pin {new_pin} is invalid: {exc}") from exc
        new_seq = pin_data["seq"]
        if source_ref is not None and pin_data["commit"] != source_ref:
            raise ValueError(f"release pin commit {pin_data['commit']} != --source-ref {source_ref}")
        old_seq = _pin_seq(skill_dir / PIN_NAME)
        if old_seq is not None and new_seq < old_seq and not force:
            raise ValueError(f"downgrade refused: installed release pin seq {old_seq} > {new_seq} (--force to override)")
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
    written = _written(skill_dir)
    staging = home / ".claude" / f"cost-router.staging-{os.getpid()}"  # same filesystem, outside skills/
    for leftover in (*(home / ".claude").glob("cost-router.staging-*"), *(home / ".claude").glob("cost-router.old-*")):
        shutil.rmtree(leftover, ignore_errors=True)  # from a killed run; safe, we hold the lock
    shutil.copytree(skill_src, staging, ignore=shutil.ignore_patterns(*_IGNORE))  # chat/ is the claude.ai upload
    (staging / "lib").mkdir(exist_ok=True)
    shutil.copy2(router_src, staging / "lib" / "claude_model_router.py")
    shutil.copy2(policy_src, staging / "policy.json")
    if pin_bytes is not None:
        (staging / PIN_NAME).write_bytes(pin_bytes)  # the pin being installed replaces whatever the source had
    (staging / CONFIG_NAME).write_text(json.dumps({"schema": 1, "vault_roots": roots}, indent=2) + "\n",
                                       encoding="utf-8")
    registry_skipped: list[str] = []
    try:  # specialist registry: a bad SHIPPED sidecar fails the install; a bad user-scope one is skipped and reported
        registry_compile.write_registry(staging, home / ".claude" / "skills", agents_src, report=registry_skipped)
    except ValueError as exc:
        raise ValueError(f"specialist registry does not compile: {exc}") from exc
    touched.extend(f"registry: {line}" for line in registry_skipped)
    (staging / "VERSION").write_text(
        f"{source_ref or _repo_head()}\n{manifest_hash(manifest(staging, with_registry=True))}\n", encoding="utf-8")
    agents_dir = home / ".claude" / "agents"
    agents_dir.mkdir(parents=True, exist_ok=True)
    agent_hashes = {}
    for src in sorted(agents_src.glob("*.md")):
        dst = agents_dir / src.name
        if dst.exists() and not force:
            current = _sha(dst)
            if current == _sha(src):
                agent_hashes[src.name] = current
                touched.append(f"{dst} (already current)")
                continue
            if written.get(src.name) != current:
                if src.stem in PRIVILEGED_AGENTS:
                    # the hooks trust only the pinned definition of a privileged agent: keeping an edited copy would
                    # leave every spawn blocked or noted, so back it up and install the pinned one
                    backup = dst.with_name(f"{dst.name}.bak-{time.strftime('%Y%m%d-%H%M%S')}")
                    shutil.copy2(dst, backup)
                    touched.append(f"{dst} (edited here: backed up to {backup}, replaced by the pinned definition)")
                else:
                    touched.append(f"{dst} (kept existing: edited here; --force to overwrite)")
                    continue
        shutil.copy2(src, dst)
        agent_hashes[src.name] = _sha(dst)
        touched.append(str(dst))
    (staging / AGENT_MANIFEST).write_text(json.dumps(agent_hashes, indent=2) + "\n", encoding="utf-8")
    # hook_agent_model compares a resolved privileged definition (fable-consultant, vault-reviewer, any opus/fable
    # agent) with these hashes: a project .claude/agents/<name>.md is searched before ~/.claude/agents
    (staging / PINNED_AGENTS).write_text(
        json.dumps({src.name: _lf_sha(src) for src in sorted(agents_src.glob("*.md"))}, indent=2) + "\n", encoding="utf-8")
    (staging / PIN_RECORD).write_text(
        json.dumps({n: _file_sha(staging / n) for n in (CONFIG_NAME, PINNED_AGENTS, POLICY_NAME)}, indent=2) + "\n",
        encoding="utf-8")
    try:
        _swap_in(staging, skill_dir)
    finally:
        shutil.rmtree(staging, ignore_errors=True)
    touched.insert(0, str(skill_dir) + (f" (source {source_ref})" if source_ref else ""))
    if with_hook:
        touched.append(merge_hook(home / ".claude" / "settings.json", skill_dir)
                       + " (UserPromptSubmit + PreToolUse/Agent + SessionStart repo-map and self-update hooks)")
    if with_context:
        if with_hook:  # --no-hook keeps settings.json untouched altogether
            touched.append(merge_deny(home / ".claude" / "settings.json") + f" ({len(DENY_RULES)} Read deny rules)")
        touched.append(merge_rules(home / ".claude" / "CLAUDE.md") + " (context-economy rules block)")
    if not (session_start or self_update) and marker.exists():
        marker.unlink()
        touched.append(f"removed {marker} (re-enabled)")
    return touched


def uninstall(home: Path) -> list[str]:
    touched: list[str] = []
    skill_dir = home / ".claude" / "skills" / "cost-router"
    written = _written(skill_dir)
    if skill_dir.exists():
        shutil.rmtree(skill_dir)
        touched.append(f"removed {skill_dir}")
    for name in SHIPPED_AGENTS:
        p = home / ".claude" / "agents" / name
        if p.exists() and _sha(p) in {_sha(AGENTS_SRC / name), written.get(name)}:
            p.unlink()
            touched.append(f"removed {p}")
    settings = home / ".claude" / "settings.json"
    if settings.exists():
        touched.append(merge_hook(settings, skill_dir, remove=True) + " (hook removed)")
        touched.append(merge_deny(settings, remove=True) + " (deny rules removed)")
    if (home / ".claude" / "CLAUDE.md").exists():
        touched.append(merge_rules(home / ".claude" / "CLAUDE.md", remove=True) + " (rules block removed)")
    opt_in = home / ".claude" / OPT_IN_MARKER
    if opt_in.exists():
        opt_in.unlink()
        touched.append(f"removed {opt_in} (auto-refresh opt-in)")
    marker = home / ".claude" / DISABLED_MARKER
    marker.parent.mkdir(parents=True, exist_ok=True)
    marker.write_text("cost-router uninstalled; the SessionStart hook will not reinstall it. Delete this file or run install.py to re-enable.\n", encoding="utf-8")
    touched.append(f"wrote {marker} (SessionStart will not reinstall)")
    return touched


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
    ap.add_argument("--verify", action="store_true", help="read-only: compare the installed skill with this source; exit 1 on any difference")
    ap.add_argument("--json", action="store_true", help="with --verify: print a JSON object")
    ap.add_argument("--require-hooks", action="store_true",
                    help="with --verify: also exit 1 unless every hook is registered and the enforcement hooks (Agent model + enforce route) have onFailure=block")
    a = ap.parse_args(argv)
    if (a.session_start or a.self_update) and (os.environ.get("COST_ROUTER_NO_SELF_INSTALL", "").strip() == "1"
                            or os.environ.get("COST_ROUTER_OFF", "").strip().lower() in ("1", "true", "yes", "on")):
        return 0  # isolation / kill switch (COST_ROUTER_OFF: every hook is inert) (benchmark children): no output, no writes, never touches --home
    if (a.session_start or a.self_update) and not auto_refresh_opted_in(a.home):
        return 0  # default OFF (owner, 2026-10-22): a session start never rewrites ~/.claude without an opt-in
    if a.session_start:
        a.no_hook = True
        a.no_context = True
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
        print(f"skipped: {exc}" if quiet else f"not installed: {exc}", file=sys.stdout if quiet else sys.stderr)
        return 0 if quiet else 1
    except SourcePinMismatch as exc:
        print(f"not installed: {exc}", file=sys.stderr)
        return 2
    except ValueError as exc:
        print(f"not installed: {exc}", file=sys.stderr)
        return 1
    print("\n".join(touched) or "nothing to do")
    if not a.uninstall:
        print("\nDone. New sessions in every project load the skill; type /cost-router to invoke it by hand."
              + ("" if a.no_hook else " Each non-trivial prompt now gets a one-line route hint, each session"
                 " starts with a map of its repository. Automatic refresh (at most hourly) is OFF until you opt in:"
                 " create ~/.claude/cost-router.auto-refresh or set COST_ROUTER_SELF_INSTALL=1."))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
