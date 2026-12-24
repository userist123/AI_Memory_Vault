#!/usr/bin/env python3
"""Keep the OTHER user-scope skills in ~/.claude/skills in step with the vault's main (owner decision 2026-12-02).

Called by hook_self_update.py after the cost-router self-update, with the repository the hook already fetched
(tip of main, commits only, trees and blobs on demand). Stdlib only; never raises for an expected failure.

Scope (nothing else is ever touched):
  * only skills ALREADY installed as ~/.claude/skills/<name> that also exist in main under
    .claude/skills/<name> (priority) or .agents/skills/<name>; no skill is ever installed or deleted;
  * never cost-router (the pinned, hash-verified path in hook_self_update.py owns it);
  * names listed in ~/.claude/skill-sync.exclude (one per line, # comments) are skipped.

Per file, with the CRLF-normalised sha256 of the local bytes compared to the baseline manifest
~/.claude/cost-router.skill-sync.json (what this sync last wrote):
  unchanged since baseline -> updated to main; edited locally -> kept and logged as a conflict;
  no baseline yet -> the local file is first copied to ~/.claude/backups/skill-sync-<UTC>/<skill>/<file>, then updated;
  deleted on main -> removed locally only if unchanged since baseline (backup first).
Every write is temp file + os.replace; the manifest is rewritten atomically after each skill.

Safety: a tree entry whose path is absolute, contains .. , backslash, a drive colon or a Windows-trimmed name makes
the whole skill be skipped; symlinks/gitlinks in main are never synced; files over MAX_BYTES and __pycache__/.pyc are
skipped; a path that resolves outside the skill directory is refused. Local links: a symlink/junction ON the skill
directory itself (~/.claude/skills/<name>, created by the owner) is allowed and sync writes into its resolved target;
ANY symlink, junction or reparse point BELOW the skill directory (nested dir or file) skips the whole skill.
Trust model: `tip` is the VERIFIED release commit chosen by hook_self_update.py (signed rel/<seq> tag, or the
installed pin commit), never the unsigned tip of main. Unlike cost-router there is no per-file pin, so the skill bytes
are bound by tag -> commit -> tree only. The sync is skipped (log line `skills-rollback-refused`) unless the commit
the manifest last synced is empty, equal to or an ancestor of `tip`. Backups and the log are the audit trail.
One summary line per run goes to ~/.claude/cost-router.skill-sync.log, never to stdout.
"""
from __future__ import annotations

import datetime as _dt
import hashlib
import json
import os
import re
import stat
import subprocess
import tempfile
import time
from pathlib import Path

MAX_BYTES = 5 * 1024 * 1024
SELF = "cost-router"
MANIFEST = "cost-router.skill-sync.json"
LOG = "cost-router.skill-sync.log"
EXCLUDE = "skill-sync.exclude"
ROOTS = (".claude/skills", ".agents/skills")  # priority order
_NAME = re.compile(r"[A-Za-z0-9][A-Za-z0-9._-]*")
_OID = re.compile(r"[0-9a-f]{40}|[0-9a-f]{64}")
_LOG_KEEP_BYTES = 200_000


class SyncError(Exception):
    """One skill could not be processed (skipped, others continue)."""


def _under(path: Path, base: Path) -> bool:
    try:
        p, b = path.resolve(), base.resolve()
    except OSError:
        return True
    return p == b or b in p.parents


def _which(name: str, dirs: list[str]) -> str | None:
    """shutil.which() without its look into the current directory: on Windows it starts there, so a git.exe planted in a
    project would hide the real one."""
    names = [name + ext for ext in os.environ.get("PATHEXT", ".EXE").split(os.pathsep) if ext] if os.name == "nt" else [name]
    return next((path for path in (os.path.join(d, n) for d in dirs for n in names)
                 if os.path.isfile(path) and os.access(path, os.X_OK)), None)


def git_exe() -> str | None:
    """Absolute path of git from PATH. Refused: PATH entries that are relative (including ".") or that ARE the
    current directory (CreateProcess and shutil.which on Windows consult the current directory first, so a git.exe
    planted in a project root would otherwise run); a result whose parent directory is the current directory is
    refused too. Entries merely located under the current directory are fine (cwd may be a drive root). Same logic
    in release_pin.py, release_sig.py and skill_sync.py (each module stays self-contained)."""
    try:
        cwd = os.path.normcase(str(Path.cwd().resolve()))
    except OSError:
        return None
    dirs = []
    for d in os.environ.get("PATH", "").split(os.pathsep):
        if not d or not Path(d).is_absolute():
            continue
        try:
            here = os.path.normcase(str(Path(d).resolve()))
        except OSError:
            continue
        if here != cwd:
            dirs.append(d)
    found = _which("git", dirs)
    if not found:
        return None
    p = Path(found)
    if not p.is_absolute():
        return None
    try:
        if os.path.normcase(str(p.resolve().parent)) == cwd:
            return None
    except OSError:
        return None
    return str(p)


def _git(repo: Path, args: list[str], timeout: float, lazy: bool = True) -> bytes:
    git = git_exe()
    if git is None:
        raise SyncError("git not runnable")
    env = dict(os.environ, GIT_TERMINAL_PROMPT="0", LC_ALL="C")  # _same_skill_trees reads git's messages
    if not lazy:
        env["GIT_NO_LAZY_FETCH"] = "1"
    try:
        r = subprocess.run([git, "-c", "protocol.ext.allow=never", "-C", str(repo), *args], cwd=str(repo),
                           capture_output=True, timeout=max(1.0, timeout), stdin=subprocess.DEVNULL, env=env)
    except (subprocess.TimeoutExpired, OSError) as exc:
        raise SyncError(f"git {args[0]}: {type(exc).__name__}") from exc
    if r.returncode:
        raise SyncError("git " + args[0] + " failed: " + r.stderr.decode("utf-8", "replace").strip()[:160])
    return r.stdout


def norm_hash(data: bytes) -> str:
    """sha256 of the bytes with CRLF folded to LF (the compare/baseline form)."""
    return hashlib.sha256(data.replace(b"\r\n", b"\n")).hexdigest()


def safe_rel(p) -> str:
    if not isinstance(p, str) or not p or p.startswith("/") or any(c in p for c in ("\\", ":", "\x00")):
        raise SyncError(f"unsafe path {p!r}")
    for part in p.split("/"):
        if part in ("", ".", "..") or part.endswith((".", " ")):
            raise SyncError(f"unsafe path component in {p!r}")
    return p


def _skipped_name(rel: str) -> bool:
    return "__pycache__" in rel.split("/") or rel.endswith((".pyc", ".pyo"))


def _list_skill(repo: Path, tip: str, root: str, timeout: float) -> dict[str, tuple[str, str, str]]:
    """rel path under `root` -> (mode, kind, oid) at `tip`; empty dict when the directory is not in main."""
    out = _git(repo, ["ls-tree", "-r", "-z", "--full-tree", tip, "--", root], timeout)
    entries: dict[str, tuple[str, str, str]] = {}
    for rec in out.split(b"\x00"):
        if not rec:
            continue
        try:
            meta, raw = rec.split(b"\t", 1)
            mode, kind, oid = meta.decode("ascii").split(" ")
            full = raw.decode("utf-8")
        except ValueError as exc:
            raise SyncError("unparseable ls-tree entry") from exc
        prefix = root + "/"
        if not full.startswith(prefix):
            raise SyncError(f"entry outside {root}: {full!r}")
        entries[full[len(prefix):]] = (mode, kind, oid)
    return entries


def _load_manifest(claude: Path) -> dict:
    try:
        data = json.loads((claude / MANIFEST).read_text(encoding="utf-8"))
        if isinstance(data, dict) and isinstance(data.get("skills"), dict):
            return data
    except (OSError, ValueError, RecursionError):
        pass
    return {"schema": 1, "commit": "", "skills": {}}


def _git_mode(path: Path, executable: bool) -> int:
    """The mode a synced file gets. git records only the executable bit, so an existing file keeps its own
    permissions (never widened beyond who may already read it) and a new one gets git's usual 644 or 755."""
    try:
        cur = stat.S_IMODE(os.stat(path).st_mode)
    except FileNotFoundError:
        cur = 0o644
    return cur | ((cur & 0o444) >> 2) if executable else cur & ~0o111


def _atomic_write(path: Path, data: bytes, executable: bool | None = None) -> None:
    """`executable` None: a private file of this module (manifest, log, backup), left at mkstemp's 0600."""
    path.parent.mkdir(parents=True, exist_ok=True)
    mode = None if executable is None or os.name == "nt" else _git_mode(path, executable)
    fd, tmp = tempfile.mkstemp(prefix=".skill-sync-", dir=str(path.parent))
    try:
        with os.fdopen(fd, "wb") as fh:
            fh.write(data)
        if mode is not None:
            os.chmod(tmp, mode)
        os.replace(tmp, path)
    except BaseException:
        try:
            os.unlink(tmp)
        except OSError:
            pass
        raise


def _save_manifest(claude: Path, manifest: dict) -> None:
    _atomic_write(claude / MANIFEST, (json.dumps(manifest, indent=2, sort_keys=True) + "\n").encode("utf-8"))


def _excluded(claude: Path) -> set[str]:
    try:
        lines = (claude / EXCLUDE).read_text(encoding="utf-8").splitlines()
    except (OSError, ValueError):
        return set()
    return {ln.strip() for ln in lines if ln.strip() and not ln.strip().startswith("#")}


def _inside(base: Path, target: Path) -> bool:
    try:
        return base.resolve() in target.resolve().parents
    except OSError:
        return False


def _is_link(p: Path) -> bool:
    """Symlink, directory junction or any other Windows reparse point (lstat, never follows)."""
    try:
        if p.is_symlink():
            return True
        isj = getattr(p, "is_junction", None)
        if isj is not None and isj():
            return True
        attrs = getattr(os.lstat(p), "st_file_attributes", 0)
        return bool(attrs & getattr(stat, "FILE_ATTRIBUTE_REPARSE_POINT", 0x400))
    except FileNotFoundError:
        return False
    except OSError:
        return True  # cannot tell: treat as unsafe


def _tree_has_link(root: Path) -> str | None:
    """First link/junction/reparse point strictly below `root` (relative path) or None. Does not descend into links."""
    for dirpath, dirnames, filenames in os.walk(root, followlinks=False):
        for n in dirnames + filenames:
            p = Path(dirpath) / n
            if _is_link(p):
                return str(p.relative_to(root)).replace("\\", "/")
    return None


def _local_ok(skill_dir: Path, rel: str) -> bool:
    """The skill dir itself may be an owner-made link (resolved once); no component below it may be a link,
    and the final resolved path must stay inside the resolved skill root."""
    try:
        root = skill_dir.resolve()
    except OSError:
        return False
    cur = root
    for part in rel.split("/"):
        cur = cur / part
        if _is_link(cur):
            return False
    return _inside(root, root / rel)


class _Run:
    def __init__(self, claude: Path, stamp: str):
        self.claude = claude
        self.stamp = stamp
        self.counts = {"updated": 0, "added": 0, "unchanged": 0, "conflicts": 0, "backed_up": 0, "removed": 0,
                       "skipped": 0, "errors": 0}
        self.lines: list[str] = []
        self._backup_root: Path | None = None

    def backup(self, skill: str, rel: str, data: bytes) -> None:
        if self._backup_root is None:
            self._backup_root = self.claude / "backups" / f"skill-sync-{self.stamp}"
        _atomic_write(self._backup_root / skill / rel, data)
        self.counts["backed_up"] += 1

    def note(self, line: str) -> None:
        self.lines.append(line)


def _sync_skill(run: _Run, repo: Path, tip: str, name: str, root: str, base_manifest: dict, deadline: float) -> dict:
    """Process one skill; returns its new baseline {rel: hash}. Raises SyncError to skip the whole skill."""
    skill_dir = run.claude / "skills" / name
    if skill_dir.is_dir():
        bad = _tree_has_link(skill_dir.resolve())
        if bad:
            raise SyncError(f"link/junction/reparse point inside the skill: {bad}")
    entries = _list_skill(repo, tip, root, max(1.0, deadline - time.monotonic()))
    if not entries:
        raise SyncError("empty or missing in main")
    for rel in entries:
        safe_rel(rel)  # one bad path invalidates the whole skill
    want: dict[str, str] = {}  # rel -> oid of regular files we will consider
    refused: set[str] = set()  # present in main but not synced: must not be treated as deleted
    execs = {rel for rel, (mode, _, _) in entries.items() if mode == "100755"}
    for rel, (mode, kind, oid) in entries.items():
        if _skipped_name(rel):
            refused.add(rel)
        elif mode not in ("100644", "100755") or kind != "blob" or not _OID.fullmatch(oid):
            refused.add(rel)
            run.counts["skipped"] += 1
            run.note(f"skip {name}/{rel}: non-regular entry in main")
        else:
            want[rel] = oid
    oids = sorted(set(want.values()))
    for i in range(0, len(oids), 100):
        # Root cause of the old "bad revision" / "did not send all necessary objects" (reproduced against GitHub,
        # git 2.53): a fetch of bare blob oids with the default negotiation aborts. This is exactly the command git
        # runs itself for a lazy promisor fetch, so the objects arrive through the same verified path.
        _git(repo, ["-c", "core.autocrlf=false", "-c", "fetch.negotiationAlgorithm=noop", "fetch", "-q", "--no-tags",
                    "--no-write-fetch-head", "--recurse-submodules=no", "--filter=blob:none", "origin",
                    *oids[i:i + 100]], max(1.0, min(15.0, deadline - time.monotonic())))
    data: dict[str, bytes] = {}
    for rel, oid in want.items():
        blob = _git(repo, ["cat-file", "blob", oid], max(1.0, min(10.0, deadline - time.monotonic())), lazy=False)
        if len(blob) > MAX_BYTES:
            refused.add(rel)
            run.counts["skipped"] += 1
            run.note(f"skip {name}/{rel}: over {MAX_BYTES} bytes")
        else:
            data[rel] = blob
    old = dict(base_manifest.get("files", {})) if isinstance(base_manifest.get("files"), dict) else {}
    new = dict(old)
    for rel, blob in sorted(data.items()):
        src_h = norm_hash(blob)
        target = skill_dir / rel
        if not _local_ok(skill_dir, rel):
            run.counts["skipped"] += 1
            run.note(f"skip {name}/{rel}: symlink or path leaves the skill directory")
            continue
        if not target.exists():
            if rel in old:  # deleted locally on purpose: keep it deleted
                run.counts["conflicts"] += 1
                run.note(f"conflict {name}/{rel}: deleted locally, main has it; kept local state")
                continue
            if not target.parent.is_dir() and any(p.exists() and not p.is_dir() for p in target.parents):
                run.counts["skipped"] += 1
                run.note(f"skip {name}/{rel}: a parent is not a directory")
                continue
            _atomic_write(target, blob, rel in execs)
            new[rel] = src_h
            run.counts["added"] += 1
            continue
        if not target.is_file():
            run.counts["skipped"] += 1
            run.note(f"skip {name}/{rel}: local path is not a regular file")
            continue
        local = target.read_bytes()
        local_h = norm_hash(local)
        if local_h == src_h:
            if rel in execs and os.name != "nt" and not target.stat().st_mode & stat.S_IXUSR:
                os.chmod(target, _git_mode(target, True))  # the content is current but the bit was lost
            new[rel] = src_h
            run.counts["unchanged"] += 1
        elif rel not in old:  # first run for this file: keep a copy of what was there
            run.backup(name, rel, local)
            _atomic_write(target, blob, rel in execs)
            new[rel] = src_h
            run.counts["updated"] += 1
        elif old[rel] == local_h:  # untouched since the last sync
            _atomic_write(target, blob, rel in execs)
            new[rel] = src_h
            run.counts["updated"] += 1
        else:
            run.counts["conflicts"] += 1
            run.note(f"conflict {name}/{rel}: edited locally, main differs; kept local")
    for rel in sorted(set(old) - set(entries)):  # gone from main
        if rel in refused:
            continue
        target = skill_dir / rel
        if not _local_ok(skill_dir, rel) or not target.is_file():
            new.pop(rel, None)
            continue
        local = target.read_bytes()
        if norm_hash(local) == old[rel]:
            run.backup(name, rel, local)
            target.unlink()
            run.counts["removed"] += 1
        else:
            run.counts["conflicts"] += 1
            run.note(f"conflict {name}/{rel}: removed in main but edited locally; kept local")
        new.pop(rel, None)
    return new


MIN_WHOLE_BUDGET = 10.0  # below this a cut-off never marks a skill as failed (the hook may pass a short budget)


def _order(installed: list[str], manifest: dict, tip: str) -> list[str]:
    """Resumable order: a skill cut off by the time budget at `tip` in an earlier run first (it resumes with the
    whole budget), then skills not yet synced at `tip` (never synced or older tip), then those already at `tip`,
    then those that failed at `tip` (so a broken or oversized skill cannot starve the rest). Name order inside each
    group, which keeps successive time-limited runs converging on the full set."""
    skills, failed, absent = manifest.get("skills", {}), manifest.get("failed", {}), manifest.get("absent", {})
    cutoff = manifest.get("cutoff", {})

    def rank(name: str) -> int:
        ent = skills.get(name)
        if isinstance(failed, dict) and failed.get(name) == tip:
            return 3
        if isinstance(absent, dict) and absent.get(name) == tip:
            return 2
        if isinstance(ent, dict) and ent.get("tip") == tip:
            return 2
        return -1 if isinstance(cutoff, dict) and cutoff.get(name) == tip else 0

    return sorted(installed, key=lambda n: (rank(n), n))


def _not_a_rollback(repo: Path, manifest: dict, tip: str) -> bool:
    """C2: sync only if the commit the manifest last synced is empty, equal to, or an ancestor of `tip` (the verified
    release commit). Moving skills to an older or unrelated commit would write older bytes and delete newer files."""
    prev = manifest.get("commit", "")
    if not prev or prev == tip:
        return True
    if not isinstance(prev, str) or not re.fullmatch(r"[0-9a-f]{40}", prev):
        return False
    try:
        _git(repo, ["merge-base", "--is-ancestor", prev, tip], 10, lazy=False)
    except SyncError:  # exit 1 (not an ancestor) or an unknown object: refuse
        return False
    return True


_HEX40 = re.compile(r"[0-9a-f]{40}")


def _same_skill_trees(repo: Path, prev: str, tip: str, deadline: float) -> bool:
    """True when `prev` and `tip` have identical content under every skill root that this module syncs. Both must be
    full hex commit ids (never an option, ref name or non-string from a tampered manifest); plain tree diff, no
    textconv or external diff drivers from local config.

    The hook's clone is partial (commits, no trees), so the trees of the two commits are fetched first when they are
    missing, and only for ids already in the fetched history: a manifest must not choose what gets requested."""
    if not all(isinstance(c, str) and _HEX40.fullmatch(c) for c in (prev, tip)):
        return False

    def left() -> float:
        rem = deadline - time.monotonic()
        if rem < 1.0:
            raise SyncError("out of time")
        return min(8.0, rem)

    diff = ["diff-tree", "--quiet", "--no-textconv", "--no-ext-diff", tip, prev, "--", *ROOTS]
    try:
        try:
            _git(repo, diff, left(), lazy=False)
            return True
        except SyncError as exc:
            if "fatal:" not in str(exc):  # exit 1: the trees are there and they differ
                return False
        known = set(_git(repo, ["rev-list", "--all"], left(), lazy=False).split())
        if prev.encode() not in known or tip.encode() not in known:
            return False
        # read each tree id from the commit object: `rev-parse <commit>^{tree}` would need the missing tree itself
        trees = sorted({_git(repo, ["cat-file", "commit", c], left(), lazy=False).split(None, 2)[1].decode()
                        for c in (prev, tip)})
        _git(repo, ["-c", "fetch.negotiationAlgorithm=noop", "fetch", "-q", "--no-tags", "--no-write-fetch-head",
                    "--recurse-submodules=no", "--filter=blob:none", "origin", *trees], left())
        _git(repo, diff, left(), lazy=False)
    except SyncError:  # a difference, an unknown object or no time left: not proven the same
        return False
    return True


def sync(home: Path, repo: Path, tip: str, seconds: float = 12.0, now: float | None = None) -> dict:
    """Sync every eligible installed skill to `tip` of `repo` (a clone of the canonical repository). Returns the
    counters plus 'skills' (names processed) and 'status'; writes one summary line to the log."""
    t0 = time.monotonic()
    deadline = t0 + seconds
    claude = home / ".claude"
    stamp = _dt.datetime.fromtimestamp(time.time() if now is None else now, _dt.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
    run = _Run(claude, stamp)
    status, done, failed = "ok", [], []
    try:
        skills_dir = claude / "skills"
        excluded = _excluded(claude)
        installed = sorted(p.name for p in skills_dir.iterdir()
                           if p.is_dir() and _NAME.fullmatch(p.name)) if skills_dir.is_dir() else []
        manifest = _load_manifest(claude)
        if not _not_a_rollback(repo, manifest, tip):
            prev = manifest.get("commit", "")
            if _same_skill_trees(repo, prev, tip, deadline):
                # e.g. right after a rollout the old hook synced the skills to a newer tip M while the signed release
                # commit is older: the skill trees are identical, so nothing would be rolled back.
                manifest["commit"] = tip
                _save_manifest(claude, manifest)
                run.note(f"skills-rebased: manifest commit {prev[:12]} is not an ancestor of {tip[:12]} but the "
                         "skill trees are identical")
            else:
                status = "rollback-refused"
                run.note("skills-rollback-refused: the last synced commit is not an ancestor of the release commit")
                installed = []  # nothing is read or written
        marks = {k: manifest.setdefault(k, {}) for k in ("failed", "absent", "cutoff")}
        for k in marks:
            if not isinstance(marks[k], dict):
                marks[k] = manifest[k] = {}
        for name in _order(installed, manifest, tip):
            if name == SELF or name in excluded:
                continue
            if time.monotonic() >= deadline:
                status = "timeout"
                break
            started = time.monotonic()
            try:
                root = next((f"{r}/{name}" for r in ROOTS
                             if _list_skill(repo, tip, f"{r}/{name}", max(1.0, deadline - time.monotonic()))), None)
                if root is None:
                    marks["absent"][name] = tip  # not in main: nothing to follow; remembered so it costs no budget first
                    continue
                marks["absent"].pop(name, None)
                prior = manifest["skills"].get(name, {})
                files = _sync_skill(run, repo, tip, name, root, prior if isinstance(prior, dict) else {}, deadline)
                manifest["skills"][name] = {"files": files, "source": root, "tip": tip}
                marks["failed"].pop(name, None)
                marks["cutoff"].pop(name, None)
                manifest["commit"] = tip
                _save_manifest(claude, manifest)
                done.append(name)
            except (SyncError, OSError) as exc:
                if time.monotonic() >= deadline:  # cut off by the time budget
                    status = "timeout"
                    whole = seconds >= MIN_WHOLE_BUDGET and deadline - started >= 0.9 * seconds
                    if not whole:  # it lacked the budget: resume it first next run, no failed mark
                        if marks["failed"].get(name) != tip:  # an oversized skill stays last
                            marks["cutoff"][name] = tip
                        break
                    # it had (nearly) the whole budget and still did not finish: oversized, so it goes last from now
                    # on and cannot block the skills that sort after it
                    marks["cutoff"].pop(name, None)
                    marks["failed"][name] = tip
                    failed.append(name)
                    run.counts["errors"] += 1
                    run.note(f"error {name}: does not fit in the {seconds:.0f} s budget")
                    break
                run.counts["errors"] += 1
                marks["cutoff"].pop(name, None)
                failed.append(name)
                marks["failed"][name] = tip
                run.note(f"error {name}: {str(exc)[:160]}")
    except (SyncError, OSError) as exc:
        status = "error"
        run.note(f"error: {str(exc)[:160]}")
    if failed or status == "timeout":
        try:
            _save_manifest(claude, manifest)  # failure marks: next run does not retry a failing skill first
        except (OSError, UnboundLocalError):
            pass
    if status == "ok" and failed:  # a per-skill failure can never leave the run reported as ok
        status = "partial" if done else "error"
    result = dict(run.counts, status=status, skills=done, failed=failed, conflict_lines=[ln for ln in run.lines if ln.startswith("conflict")])
    try:
        _write_log(claude, tip, result, run.lines, now)
    except OSError:
        pass
    return result


def _write_log(claude: Path, tip: str, result: dict, lines: list[str], now: float | None) -> None:
    ts = _dt.datetime.fromtimestamp(time.time() if now is None else now, _dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
    counts = " ".join(f"{k}={result[k]}" for k in ("updated", "added", "unchanged", "conflicts", "backed_up", "removed",
                                                     "skipped", "errors"))
    body = [f"{ts} skill-sync commit={tip[:12]} status={result['status']} skills={len(result['skills'])} {counts}"
            + (" failed=" + ",".join(result.get("failed", [])) if result.get("failed") else "")]
    body += [f"{ts}   {ln}" for ln in lines]
    path = claude / LOG
    try:
        prev = path.read_text(encoding="utf-8")
    except (OSError, ValueError):
        prev = ""
    text = prev + "\n".join(body) + "\n"
    if len(text) > _LOG_KEEP_BYTES:
        text = text[-_LOG_KEEP_BYTES:]
        text = text[text.find("\n") + 1:]
    _atomic_write(path, text.encode("utf-8"))
