#!/usr/bin/env python3
"""SessionStart hook for the cost-router skill: keep the user-scope install current.

Registered by install.py in ~/.claude/settings.json (matcher startup|resume), so one install keeps
working and stays up to date in every project on the machine. At most once per THROTTLE_SECONDS it
(1) fetches the commit history of the vault's main (fixed REPO_URL; no trees or blobs), (2) FOLLOWS main: reads
release_pin.json AT the fetched tip and, if it is a newer release (trust model below), re-syncs the skill to it,
otherwise re-syncs to the release pinned in the installed release_pin.json (one shallow fetch of that commit, about
two seconds, every byte hash-verified); either way it runs the installed `install.py --self-update` on the verified
copy, which swaps the skill in atomically under a lock, refreshes agents the owner has not edited and re-merges the
hooks, then (3) syncs the OTHER installed skills from the same fetched tip (lib/skill_sync.py, own time budget).
Offline, slow or broken fetches leave the installed copy as it is. It prints nothing (SessionStart stdout would
become context), never blocks a session, stays under the 60 s hook timeout (one shared 55 s deadline) and always
exits 0. Nothing runs after `install.py --uninstall` (the disabled marker), and nothing at all unless the owner
opted in (default OFF since 2026-10-22): COST_ROUTER_SELF_INSTALL=1 or ~/.claude/cost-router.auto-refresh.

Trust model (HIGH-2 pin + hash; follow-main added 2026-12-02, owner decision): the install only ever moves to a
release whose bytes match a pin. Candidate pin = release_pin.json read from the fetched tip of main (CI on main
forces it to describe main's cost-router files). It is accepted only if it parses, its seq is HIGHER than the
installed one (equal = no-op, lower = refused: never a rollback) and its commit is the fetched tip or an ancestor of
it (checked in the fetched history, with no implicit fetch). Then the unchanged verified path runs: fetch exactly
that commit by SHA, write its blobs to a fresh staging dir, verify every byte against the pin, and only then run the
INSTALLED install.py with --source-root <staging> --release-pin <copy of the pin>. Fetched code is never executed
before verification (the pinned code runs later as the installed hooks). A refused or failed candidate falls back
to re-syncing the installed pin. No pin installed -> "no-pin"; a checkout/dirty install is never touched
("not-pinned-install"). Every outcome but a throttled or disabled run is recorded in ~/.claude/cost-router.status.json
(opted-in machines only), so a machine that stopped updating says why (`install.py --doctor`).
Signature gate (lib/release_sig.py, fail closed): after the seq and ancestry checks the candidate must also have an
annotated SSH-signed tag rel/<seq> that verifies against ~/.claude/trust/allowed_signers on this machine; any failure
sets LAST_FOLLOW to the sig-* code and the installed pin is re-synced as before. A missing or broken release_sig.py is
sig-unsupported, never a skipped check. The other skills sync from the VERIFIED release commit (the one just
installed, else the installed pin commit), never from main's unsigned tip.
Residual: the signature proves the release went through the local signing step, not that its content is benign. REPO_URL is fixed here (no environment
override); tests pass another URL to update() directly. Migration: a copy installed before 2026-10-22 has no gate;
re-run install.py once (or --uninstall) on every machine that registered this hook.
"""
from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path


def _load_pin_module():
    """lib/release_pin.py next to this file (stdlib only); None if the install is damaged."""
    try:
        import importlib.util
        path = Path(__file__).resolve().parent / "lib" / "release_pin.py"
        spec = importlib.util.spec_from_file_location("cost_router_release_pin", path)
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        return mod
    except Exception:
        return None


def _load_sync_module():
    """lib/skill_sync.py next to this file (stdlib only); None if absent (the sync is then skipped)."""
    try:
        import importlib.util
        path = Path(__file__).resolve().parent / "lib" / "skill_sync.py"
        spec = importlib.util.spec_from_file_location("cost_router_skill_sync", path)
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        return mod
    except Exception:
        return None


def _load_sig_module():
    """lib/release_sig.py next to this file (stdlib only). None if absent or broken: that is NEVER a reason to skip
    the signature check, the follow step then fails closed (sig-unsupported)."""
    try:
        import importlib.util
        path = Path(__file__).resolve().parent / "lib" / "release_sig.py"
        spec = importlib.util.spec_from_file_location("cost_router_release_sig", path)
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        return mod
    except Exception:
        return None


_rp = _load_pin_module()
_ss = _load_sync_module()
_rs = _load_sig_module()
_HOME: Path | None = None  # the home of the running update(): the trust anchor lives under it (tests inject it)
SPARSE = _rp.SPARSE if _rp else ()  # the release file set lives in lib/release_pin.py
REPO_URL = "https://github.com/userist123/AI_Memory_Vault.git"
MIN_FALLBACK = 20.0  # below this much remaining time: no fallback re-sync and no skill sync
TOTAL_BUDGET = 55.0  # seconds for everything; the hook is registered with a 60 s timeout
LAST_FOLLOW = ""  # outcome of the follow-main step of the last update() (tests, diagnostics)
LAST_FAILURE = ""  # why the installer refused in the last update(): the code it printed, "" if it did not refuse
LAST_SYNC: dict = {}  # counters of the last skill sync
THROTTLE_SECONDS = 3600
STAMP = "cost-router.last-update"
DISABLED_MARKER = "cost-router.disabled"
OPT_IN_MARKER = "cost-router.auto-refresh"  # same opt-in as install.py (default OFF since 2026-10-22)


def _rm_readonly(func, path, _exc):
    os.chmod(path, 0o700)  # git marks pack files read-only; Windows refuses to delete them otherwise
    func(path)


def _git(args, timeout):
    git = _rp.git_exe() if _rp else None  # absolute path, never a git.exe from the current directory
    if git is None:
        raise OSError("git not found")
    return subprocess.run([git, *args], capture_output=True, text=True, timeout=timeout,
                          stdin=subprocess.DEVNULL, cwd=tempfile.gettempdir())


def _opted_in(home: Path) -> bool:
    return os.environ.get("COST_ROUTER_SELF_INSTALL", "").strip() == "1" or (home / ".claude" / OPT_IN_MARKER).exists()


def _status_reason(result: str) -> str:
    """The one code worth showing: a refused newer release or a refused skill sync outranks a successful re-sync."""
    if "install-failed" in (result, LAST_FOLLOW) and LAST_FAILURE:
        return LAST_FAILURE
    if result != "updated":
        return result
    if LAST_FOLLOW not in ("", "followed", "up-to-date"):
        return "main-pin-invalid" if LAST_FOLLOW == "pin-invalid" else LAST_FOLLOW
    return {"rollback-refused": "skill-sync-rollback-refused", "not-on-main": "not-on-main",
            "error": "skill-sync-error", "partial": "skill-sync-error"}.get(LAST_SYNC.get("status"), "up-to-date")


def update(home: Path, now: float | None = None, url: str | None = None) -> str:
    """Return what happened (for tests) and record it; never raises for an expected failure."""
    result = "update-error"
    try:
        result = _update(home, now, url)
    finally:
        if _rp is not None and result not in ("throttled", "disabled") and _opted_in(home):
            _rp.write_status(home, _status_reason(result), now)
    return result


def _on_main(probe, commit: str, left) -> bool:
    """Skills have no per-file pin, so they only follow a commit that is in main's fetched history: a locally
    installed pin from a side branch must not make the hook fetch that branch's skills."""
    try:
        _rp._run(["-C", str(probe[0]), "merge-base", "--is-ancestor", commit, probe[1]], min(5.0, left()),
                 lazy_fetch=False)
    except _rp.PinError:
        return False
    return True


def _update(home: Path, now: float | None, url: str | None) -> str:
    global LAST_FOLLOW, LAST_FAILURE, LAST_SYNC, _HOME
    url = url or REPO_URL
    LAST_FOLLOW, LAST_FAILURE, LAST_SYNC = "", "", {}
    _HOME = home
    claude = home / ".claude"
    if (claude / DISABLED_MARKER).exists():
        return "disabled"
    stamp = claude / STAMP
    now = time.time() if now is None else now
    try:
        age = now - float(stamp.read_text(encoding="utf-8").strip() or 0)
        if -60 <= age < THROTTLE_SECONDS:  # a stamp further in the future (clock moved back) is stale
            return "throttled"
    except (OSError, ValueError):
        pass
    if (_rp.git_exe() if _rp else shutil.which("git")) is None:
        return "no-git"
    skill = claude / "skills" / "cost-router"
    if _rp is None or not (skill / _rp.PIN_NAME).is_file():
        return "no-pin"  # fail closed: without a trusted pin there is nothing to verify against
    try:
        pin_bytes = (skill / _rp.PIN_NAME).read_bytes()  # read once: validate and hand over exactly these bytes
        pin = _rp.parse_pin(pin_bytes)
    except (OSError, _rp.PinError):
        return "pin-invalid"
    try:
        installed_ref = (skill / "VERSION").read_text(encoding="utf-8").splitlines()[0].strip()
    except (OSError, ValueError, IndexError):
        installed_ref = ""
    if installed_ref != pin["commit"]:
        return "not-pinned-install"  # a checkout/dirty/unknown install is the owner's; never roll it back
    claude.mkdir(parents=True, exist_ok=True)
    stamp.write_text(f"{now:.0f}\n", encoding="utf-8")  # one attempt per window, even if it fails
    deadline = time.monotonic() + TOTAL_BUDGET

    def left() -> float:
        return deadline - time.monotonic()

    tmp = Path(tempfile.mkdtemp(prefix="cost-router-update-"))
    result = "fetch-failed"
    release_commit = pin["commit"]  # the commit the other skills follow: the installed (verified) release
    try:
        probe = _probe_main(url, tmp / "main", min(12.0, left()))
        candidate = None
        if probe is None:
            LAST_FOLLOW = "fetch-failed"
        else:
            candidate = _follow_candidate(probe[0], probe[1], pin, left)
        targets = ([candidate] if candidate else []) + [(pin_bytes, pin)]
        for i, (raw, target) in enumerate(targets):
            if i > 0 and left() < MIN_FALLBACK:  # no time to re-sync the installed pin safely: leave it as it is
                break
            try:
                result = _install_pinned(home, skill, url, raw, target, installed_ref, tmp / f"t{i}", left)
            except subprocess.TimeoutExpired:
                result = "timeout"
            if candidate is not None and i == 0:
                LAST_FOLLOW = "followed" if result == "updated" else result
                if result == "updated":
                    release_commit = target["commit"]  # signed (follow_candidate) AND installed byte-for-byte
                if result in ("updated", "lock-busy", "disabled"):  # another run or the owner is in charge: no retry
                    break
            else:
                break
        if result == "disabled":
            return result  # uninstalled meanwhile: the skills are no longer ours to sync either
        _log_follow(home, pin, candidate, now)
        if probe is not None and _ss is not None and left() >= MIN_FALLBACK:
            try:  # never the unsigned tip (probe[1]): only a release commit that passed the signature gate
                if _on_main(probe, release_commit, left):
                    LAST_SYNC = _ss.sync(home, probe[0], release_commit, min(12.0, left() - 1), now)
                else:
                    LAST_SYNC = {"status": "not-on-main"}
            except Exception:
                LAST_SYNC = {"status": "error"}
        return result
    finally:
        if sys.version_info >= (3, 12):
            shutil.rmtree(tmp, onexc=_rm_readonly)
        else:
            shutil.rmtree(tmp, onerror=_rm_readonly)


def _log_follow(home: Path, pin: dict, candidate, now: float) -> None:
    """One line per refused signature check in ~/.claude/cost-router.update.log (200 KB cap); never stdout."""
    if not LAST_FOLLOW.startswith("sig-"):
        return
    try:
        import datetime as _dt
        ts = _dt.datetime.fromtimestamp(now, _dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
        path = home / ".claude" / "cost-router.update.log"
        try:
            prev = path.read_text(encoding="utf-8")
        except (OSError, ValueError):
            prev = ""
        text = prev + f"{ts} self-update installed={pin['seq']} follow={LAST_FOLLOW}\n"
        if len(text) > 200_000:
            text = text[-200_000:]
            text = text[text.find("\n") + 1:]
        path.write_text(text, encoding="utf-8")
    except Exception:
        pass


def _probe_main(url: str, repo: Path, timeout: float):
    """Fetch main's commit history (no trees, no blobs: they come on demand) into `repo`; (repo, tip) or None."""
    if _rp is None:
        return None
    try:
        _rp._run(["init", "-q", str(repo)], min(5, timeout))
        _rp._run(["-C", str(repo), "remote", "add", "origin", url], min(5, timeout))
        _rp._run(["-C", str(repo), "-c", "core.autocrlf=false", "fetch", "-q", "--no-tags", "--filter=tree:0",
                  "origin", "main"], timeout)
        tip = _rp._run(["-C", str(repo), "rev-parse", "FETCH_HEAD^{commit}"], 5).decode().strip()
        return (repo, tip) if _rp._HEX40.fullmatch(tip) else None
    except _rp.PinError:
        return None


def _follow_candidate(repo: Path, tip: str, installed_pin: dict, left=lambda: 60.0):
    """(pin bytes, pin) of main's release if it is a newer release on main, else None; sets LAST_FOLLOW."""
    global LAST_FOLLOW
    try:  # every read is bounded by the shared deadline (release_pin._run floors a timeout at 1 s)
        if left() < 2:
            raise _rp.PinError("out of time")
        raw = _rp._run(["-C", str(repo), "cat-file", "blob", f"{tip}:{_rp.PIN_REPO_PATH}"], min(10.0, left()))
        cand = _rp.parse_pin(raw)
    except _rp.PinError:
        LAST_FOLLOW = "pin-invalid"
        return None
    if cand["seq"] == installed_pin["seq"]:
        LAST_FOLLOW = "up-to-date"
        return None
    if cand["seq"] < installed_pin["seq"]:
        LAST_FOLLOW = "rollback-refused"
        return None
    try:  # the pinned commit must be in the history fetched from main; never fetch it implicitly here
        if left() < 2:
            raise _rp.PinError("out of time")
        _rp._run(["-C", str(repo), "merge-base", "--is-ancestor", cand["commit"], tip], min(10.0, left()),
                 lazy_fetch=False)
    except _rp.PinError:
        LAST_FOLLOW = "not-on-main"
        return None
    if _rs is None:  # a missing or broken release_sig.py must never mean "no check": fail closed
        LAST_FOLLOW = "sig-unsupported"
        return None
    try:
        ok, code = _rs.verify_release(repo, cand, left, home=_HOME)
    except Exception:
        ok, code = False, "sig-unsupported"
    if not ok:
        LAST_FOLLOW = code  # no candidate: the installed pin is re-synced as before
        return None
    return raw, cand


def _install_pinned(home: Path, skill: Path, url: str, pin_bytes: bytes, pin: dict, installed_ref: str, work: Path,
                    left) -> str:
    """The verified path: fetch pin['commit'] by SHA, check every byte, run the INSTALLED installer on it.
    "updated" only when the installer says it installed: it also exits 0 when it skipped the run."""
    global LAST_FAILURE
    staging = work / "staging"
    fetch_t = min(20.0, left() - 15)
    if fetch_t < 1.0 or left() < 20.0:  # not enough time for fetch + installer inside the shared deadline
        return "timeout"
    try:  # fetch <=20 s + installer <=15 s; the probe and the sync share the same 55 s deadline
        _rp.fetch_verified(url, pin, staging, fetch_t)
    except _rp.FetchError:
        return "fetch-failed"
    except _rp.PinError:
        return "verify-failed"
    pin_copy = work / "pin" / _rp.PIN_NAME  # the installer reads this copy, not the swappable installed file
    pin_copy.parent.mkdir(parents=True)
    pin_copy.write_bytes(pin_bytes)
    installer = skill / "install.py"
    if not installer.is_file():
        return "install-failed"
    if left() < 5.0:
        return "timeout"
    r = subprocess.run([sys.executable, str(installer), "--home", str(home), "--self-update",
                        "--source-ref", pin["commit"], "--expect-installed", installed_ref,
                        "--source-root", str(staging),
                        "--release-pin", str(pin_copy)],
                       capture_output=True, text=True, encoding="utf-8", errors="replace",
                       timeout=min(15.0, left()), stdin=subprocess.DEVNULL)
    said = re.findall(r"^outcome: ([a-z0-9-]+)$", r.stdout, re.M)[-1:]
    if r.returncode == 0 and said == ["installed"]:
        return "updated"
    if r.returncode == 0 and said in (["lock-busy"], ["disabled"]):
        return said[0]
    if not LAST_FAILURE and said and said[0] in _rp.REASONS and _rp.REASONS[said[0]][0] != "ok":
        LAST_FAILURE = said[0]  # the first refusal explains the run better than a failed fallback after it
    return "install-failed"


def main() -> int:
    if os.environ.get("COST_ROUTER_OFF", "").strip().lower() in ("1", "true", "yes", "on"):
        return 0  # same switch as lib/route_state.disabled_by_env(); the only lib file this hook loads is lib/release_pin.py
    if os.environ.get("COST_ROUTER_NO_SELF_INSTALL", "").strip() == "1":
        return 0  # isolation (tests, benchmark children, owner opt-out): no git, no network, no write under ~/.claude
    if not _opted_in(Path.home()):
        return 0  # default OFF (owner, 2026-10-22): no remote fetch without an explicit opt-in
    try:
        sys.stdin.read()
    except Exception:
        pass
    try:
        update(Path.home())
    except Exception:
        pass
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
