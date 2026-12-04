"""Command-line interface for the AI Memory Vault Orchestration Engine V2."""
from __future__ import annotations

import argparse
import json
from dataclasses import asdict
from pathlib import Path

from .engine import OrchestrationEngine, TaskSpec


def _load_plan(path: Path) -> tuple[str, str, list[TaskSpec]]:
    data = json.loads(path.read_text(encoding="utf-8"))
    tasks = [TaskSpec(task_id=item["task_id"], title=item["title"], agent=item["agent"],
                      description=item["description"], dependencies=tuple(item.get("dependencies", [])),
                      owned_paths=tuple(item.get("owned_paths", []))) for item in data["tasks"]]
    return data["plan_id"], data["baseline_sha"], tasks


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(prog="av-orchestrator-v2", description="Parallel-first task orchestration engine")
    parser.add_argument("--ledger", default=".av-orchestrator/ledger.sqlite3", help="SQLite execution ledger")
    sub = parser.add_subparsers(dest="command", required=True)
    plan = sub.add_parser("register", help="validate and register a JSON execution plan")
    plan.add_argument("plan_file")
    claim = sub.add_parser("claim", help="atomically claim the next dependency-ready task")
    claim.add_argument("worker_id")
    status = sub.add_parser("status", help="show a task snapshot")
    status.add_argument("task_id")
    events = sub.add_parser("events", help="show immutable task event history")
    events.add_argument("task_id")
    barrier = sub.add_parser("barrier", help="check whether every task passed independent verification")
    barrier.add_argument("--plan-id", default="default")
    sub.add_parser("recover", help="recover expired worker leases")
    return parser


def main(argv: list[str] | None = None) -> int:
    args = build_parser().parse_args(argv)
    engine = OrchestrationEngine(args.ledger)
    if args.command == "register":
        plan_id, baseline, tasks = _load_plan(Path(args.plan_file))
        engine.register_plan(baseline, tasks, plan_id=plan_id)
        print(json.dumps({"registered": True, "plan_id": plan_id, "baseline_sha": baseline, "task_count": len(tasks)}))
    elif args.command == "claim":
        task = engine.claim(args.worker_id)
        print(json.dumps(asdict(task) if task else {"claimed": None}, default=str, indent=2))
    elif args.command == "status":
        snapshot = engine.status(args.task_id)
        print(json.dumps({**asdict(snapshot), "status": snapshot.status.value}, indent=2))
    elif args.command == "events":
        print(json.dumps(engine.events(args.task_id), indent=2))
    elif args.command == "barrier":
        ready = engine.barrier_ready(args.plan_id)
        print(json.dumps({"plan_id": args.plan_id, "integration_barrier_open": ready}))
        return 0 if ready else 2
    elif args.command == "recover":
        print(json.dumps({"recovered_task_ids": engine.recover_expired_leases()}))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
