#!/usr/bin/env python3
"""The one way to ask the vault Agent Router: run_router() for the Agent hook, and a command for the main advisor.

    python -I <installed cost-router>/lib/vault_router.py route (--goal "<text>" | --goal-stdin) [--json]

run_router(root, goal, options, timeout) runs the vault's `routing.route_cli route` as a child (argv list, no shell,
cwd = the pinned root) and returns its JSON decision. The goal goes to standard input: it is no option, stands in no
process list of the child and has no length limit. The caller names a PINNED root: a project-local routing/route_cli.py
is never imported (-I: no cwd, no script dir, no PYTHON*).

The command takes the first pinned root of the installed config.json (route_state.pinned_vault_roots, the M2 trust
data) that is still a real directory (no link/junction, realpath equal to the stored string) with the router entry
point, never the current directory or the project. It waits 20 s and prints status, primary agent, verifier and
execute_via. The goal is never printed or logged here; `--goal-stdin` also keeps it out of the command line of this
script and off Windows' length limit.

Exit: 0 ROUTED/PLANNED, 3 not configured, 4 BLOCKED, 5 timeout / crash / unreadable decision, 2 usage.
Stdlib only; no network; no LLM.
"""
from __future__ import annotations

import json
import os
import subprocess
import sys
import tempfile
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))

TIMEOUT_SECONDS = 20.0
MAX_ANSWER = 1024 * 1024  # bytes; a decision has a few thousand
ROUTER_PACKAGES_REL = ("03_IMPLEMENTATION", "packages")
# -I ignores PYTHONPATH, so `-m routing.route_cli` could not be found: the child puts the pinned packages dir on
# sys.path itself and runs the module as __main__ (same behaviour as `python -m routing.route_cli`).
_ROUTER_RUNNER = ("import sys, runpy; sys.path.insert(0, sys.argv[1]); sys.argv = ['route_cli'] + sys.argv[2:]; "
                  "runpy.run_module('routing.route_cli', run_name='__main__', alter_sys=True)")


def pinned_root():
    """The first pinned vault root that still passes the M2 link/realpath check, else None."""
    import route_state
    for stored in route_state.pinned_vault_roots():
        try:
            path = Path(stored)
            if not path.is_dir() or route_state._is_link(path) or route_state.normalize_root(stored) != stored:
                continue
            if not Path(os.path.realpath(stored), *route_state.ROUTE_CLI_REL).is_file():
                continue
            return Path(os.path.realpath(stored))
        except Exception:
            continue
    return None


def _timeout() -> float:
    try:  # a test/ops knob that can only SHORTEN the limit
        v = float(os.environ.get("COST_ROUTER_VAULT_ROUTER_TIMEOUT", ""))
        if 0 < v < TIMEOUT_SECONDS:
            return v
    except ValueError:
        pass
    return TIMEOUT_SECONDS


def _kill_tree(proc) -> None:
    """Kill the router child AND everything it started."""
    try:
        if os.name == "nt":
            subprocess.run(["taskkill", "/T", "/F", "/PID", str(proc.pid)], stdin=subprocess.DEVNULL,
                           stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, timeout=3)
        else:
            import signal
            os.killpg(proc.pid, signal.SIGKILL)
    except Exception:
        pass
    try:
        proc.kill()
        proc.wait(timeout=2)
    except Exception:
        pass


def _clean(value, limit: int = 200):
    """One printable line: control characters, CR/LF and Unicode line separators become spaces."""
    if value is None:
        return None
    text = "".join(" " if not c.isprintable() else c for c in str(value))  # isprintable() is False for CR/LF, C0/C1, U+2028/9
    return " ".join(text.split())[:limit]


def run_router(root: Path, goal: str, options=(), timeout: float = TIMEOUT_SECONDS):
    """Returns (decision dict, None) or (None, short cause). Never raises; a cause never holds text of the goal."""
    try:
        return _run_router(root, goal, options, timeout)
    except Exception as exc:
        return None, type(exc).__name__


def _run_router(root: Path, goal: str, options, timeout: float):
    pkgs = str(Path(root, *ROUTER_PACKAGES_REL))
    env = {k: v for k, v in os.environ.items() if not k.upper().startswith("PYTHON")}
    cmd = [sys.executable, "-I", "-c", _ROUTER_RUNNER, pkgs, "route", "--goal-stdin", *options]
    kw = {"start_new_session": True} if os.name != "nt" else {}  # POSIX: own process group, so killpg reaches grandchildren
    # Files without a name, not pipes: neither a full pipe nor a grandchild that holds the handle can outlive the
    # timeout, and nothing stays on the disk.
    with tempfile.TemporaryFile() as goal_file, tempfile.TemporaryFile() as answer:
        goal_file.write(goal.encode("utf-8", errors="replace"))
        goal_file.seek(0)
        proc = subprocess.Popen(cmd, cwd=str(root), env=env, shell=False, stdin=goal_file, stdout=answer,
                                stderr=subprocess.DEVNULL, **kw)
        try:
            returncode = proc.wait(timeout=timeout)
        except subprocess.TimeoutExpired:
            _kill_tree(proc)
            return None, f"timeout {timeout:g}s"
        except BaseException:  # an interrupted caller leaves no router behind
            _kill_tree(proc)
            raise
        answer.seek(0)
        raw = answer.read(MAX_ANSWER + 1)
    if len(raw) > MAX_ANSWER:
        return None, "output too long"
    out = raw.decode("utf-8", errors="replace")
    start = out.find("{")
    decision, rest = None, ""
    if start >= 0:
        try:
            decision, end = json.JSONDecoder().raw_decode(out[start:])
            rest = out[start + end:].strip()
        except (ValueError, RecursionError):
            pass
    # the JSON status wins whatever the exit code: route_cli exits 1 on BLOCKED
    if isinstance(decision, dict) and isinstance(decision.get("status"), str):
        return (None, "more than one answer") if rest else (decision, None)
    if returncode:
        return None, f"exit {returncode}"
    return None, "no JSON output" if start < 0 else "no status"


def summarize(decision: dict) -> dict:
    primary = decision.get("primary") if isinstance(decision.get("primary"), dict) else {}
    verifier = decision.get("verifier") if isinstance(decision.get("verifier"), dict) else {}
    contract = decision.get("execution_contract") if isinstance(decision.get("execution_contract"), dict) else {}
    return {"status": _clean(decision.get("status"), 20),
            "primary": _clean(primary.get("agent_id")),
            "primary_runtime": _clean(primary.get("runtime_id")),
            "verifier": _clean(verifier.get("agent_id")),
            "execute_via": _clean(contract.get("execute_via"))}


def _typed(arg: str) -> str:
    """An argument as the UTF-8 it was typed in: under LC_ALL=C Python hands over broken letters, and with them a
    Romanian order such as "Șterge baza de date" would lose its risk."""
    try:
        return os.fsencode(arg).decode("utf-8")
    except UnicodeError:
        return arg


def main(argv=None) -> int:
    import argparse  # the hook imports this file for every agent and has no use for it
    ap = argparse.ArgumentParser(prog="vault_router.py", description=__doc__.splitlines()[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    r = sub.add_parser("route", help="ask the vault Agent Router for a decision")
    g = r.add_mutually_exclusive_group(required=True)
    g.add_argument("--goal")
    g.add_argument("--goal-stdin", action="store_true", help="read the goal from standard input (UTF-8)")
    r.add_argument("--json", action="store_true")
    args = ap.parse_args(argv)
    root = pinned_root()
    if root is None:
        print("vault_router: no pinned vault root is configured (re-run install.py with --pin-root)")
        return 3
    goal = sys.stdin.buffer.read().decode("utf-8", errors="replace") if args.goal_stdin else _typed(args.goal)
    decision, err = run_router(root, goal, timeout=_timeout())
    if err:
        print("vault_router: " + ("router timed out" if err.startswith("timeout") else f"router produced no decision ({err})"))
        return 5
    info = summarize(decision)
    status = str(info["status"]).upper()
    if status not in ("ROUTED", "PLANNED", "BLOCKED"):
        print(f"vault_router: unexpected status {status[:20]}")
        return 5
    if args.json:
        print(json.dumps(info, ensure_ascii=True))
    else:
        print(f"status: {status}")
        print(f"primary: {info['primary'] or '-'}" + (f" ({info['primary_runtime']})" if info["primary_runtime"] else ""))
        print(f"verifier: {info['verifier'] or '-'}")
        print(f"execute_via: {info['execute_via'] or '-'}")
    return 4 if status == "BLOCKED" else 0


if __name__ == "__main__":
    sys.exit(main())
