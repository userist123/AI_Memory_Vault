"""Probe: do accepted note updates survive when several processes write the same note?

Each process reads a note, appends one line and calls ``MemoryController.update()``, K times. The vault is a temporary
folder; the real vault is never touched. "Lost" = updates accepted without an error whose line is missing at the end.
Before the vault write lock (2026-12-24) it lost 17 of 58 accepted updates with two processes; 20_TESTS/
test_no_lost_note_updates.py runs it with two and four (08_RESEARCH/RETRIEVAL/BOOK_FINDINGS_BY_PROJECT_2026-12-24.md, section 2).

Usage: python 30_SCRIPTS/verification/lost_update_probe.py [--processes 2] [--updates 40]
Exit code: 0 nothing lost, 3 something lost, anything else: the probe itself did not run.
"""
from __future__ import annotations

import argparse
import random
import subprocess
import sys
import tempfile
import time
from pathlib import Path

REPO = Path(__file__).resolve().parents[2]
sys.path[:0] = [str(REPO), str(REPO / "03_IMPLEMENTATION" / "packages")]
NOTE_ID = "11111111-1111-4111-8111-111111111111"


def _controller(vault: Path):
    import memory_controller.audit.logger as audit
    from memory_controller.controller import MemoryController
    from memory_controller.storage.file_engine import FileStorageEngine

    audit._logger_instance = audit.AuditLogger(str(vault / f"audit_{time.time_ns()}.jsonl"))
    return MemoryController(FileStorageEngine(str(vault)))


def _write(vault: Path, name: str, updates: int) -> None:
    from memory_controller.authorizer import Principal

    controller = _controller(vault)
    (vault / f"ready_{name}").touch()
    while not (vault / "go").exists():
        time.sleep(0.005)
    accepted, last = 0, ""
    for i in range(updates):
        time.sleep(random.uniform(0, 0.05))  # without it the writers fall into step and one of them is refused every time
        try:
            note = controller.storage.get(NOTE_ID)
            controller.update(Principal.AI_AGENT, NOTE_ID, {"content": note["content"] + f"\n{name}-{i}"})
            accepted += 1
        except Exception as exc:  # noqa: BLE001 - a refusal is a result of the probe
            last = repr(exc)[:160]
    print(f"{accepted}|{last}")


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--processes", type=int, default=2)
    parser.add_argument("--updates", type=int, default=40)
    parser.add_argument("--worker", nargs=2, metavar=("VAULT", "NAME"), help=argparse.SUPPRESS)
    args = parser.parse_args()
    if args.worker:
        _write(Path(args.worker[0]), args.worker[1], args.updates)
        return 0
    with tempfile.TemporaryDirectory(prefix="lost_update_") as folder:
        vault = Path(folder)
        _controller(vault).storage.set(NOTE_ID, {
            "id": NOTE_ID, "type": "knowledge", "lifecycle": "CLASSIFIED", "category": "test", "tags": [],
            "created": "2026-12-24", "updated": "2026-12-24", "confidence": "high", "verification": "unverified",
            "provenance": {"source_type": "user", "source_ref": "probe"}, "relations": [], "content": "start"})
        names = [f"p{i}" for i in range(args.processes)]
        workers = [subprocess.Popen([sys.executable, __file__, "--updates", str(args.updates), "--worker", folder, n],
                                    stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True) for n in names]
        deadline = time.monotonic() + 120
        while not all((vault / f"ready_{n}").exists() for n in names) and time.monotonic() < deadline:
            time.sleep(0.05)
        (vault / "go").touch()
        accepted, writers = 0, 0
        for name, worker in zip(names, workers):
            out, err = worker.communicate(timeout=300)
            if worker.returncode:
                print(err[-2000:], file=sys.stderr)
                return 2
            count, last = out.strip().splitlines()[-1].split("|", 1)
            accepted += int(count)
            writers += int(count) > 0
            print(f"{name}: accepted {count} of {args.updates}" + (f", last refusal {last}" if last else ""))
        body = _controller(vault).storage.get(NOTE_ID)["content"]
        present = sum(1 for line in body.splitlines() if line.startswith("p"))
        print(f"accepted {accepted}, present {present}, lost without an error {accepted - present}")
        if accepted > present:
            return 3
        if writers < len(names):
            print("not every process got a write in: this run says nothing about writers that take turns", file=sys.stderr)
            return 2
        return 0


if __name__ == "__main__":
    raise SystemExit(main())
