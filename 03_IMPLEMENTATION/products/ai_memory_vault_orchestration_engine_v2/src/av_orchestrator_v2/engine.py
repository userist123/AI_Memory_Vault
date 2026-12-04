"""Durable, dependency-aware parallel task coordination for AI Memory Vault."""
from __future__ import annotations

import json
import re
import sqlite3
import time
import uuid
from dataclasses import dataclass
from enum import Enum
from pathlib import Path, PurePosixPath
from typing import Iterable


class TaskStatus(str, Enum):
    PENDING = "PENDING"
    RUNNING = "RUNNING"
    COMPLETE = "COMPLETE"
    FAILED = "FAILED"


_VERIFIED_EVIDENCE = {"CODE_VERIFIED", "TEST_VERIFIED", "RUNTIME_VERIFIED", "CI_VERIFIED"}


@dataclass(frozen=True)
class TaskSpec:
    task_id: str
    title: str
    agent: str
    description: str
    dependencies: tuple[str, ...] = ()
    owned_paths: tuple[str, ...] = ()


@dataclass(frozen=True)
class ClaimedTask:
    task_id: str
    title: str
    agent: str
    description: str
    dependencies: tuple[str, ...]
    owned_paths: tuple[str, ...]
    baseline_sha: str
    lease_token: str
    lease_expires_at: float


@dataclass(frozen=True)
class TaskSnapshot:
    task_id: str
    status: TaskStatus
    worker_id: str | None
    baseline_sha: str
    evidence_level: str | None
    evidence_ref: str | None
    integration_audit_ref: str | None


class OrchestrationEngine:
    """SQLite-backed task ledger with atomic claims and exclusive path leases."""

    def __init__(self, ledger_path: str | Path, *, lease_seconds: int = 900):
        if lease_seconds < 0:
            raise ValueError("lease_seconds must be >= 0")
        self.ledger_path = Path(ledger_path)
        self.ledger_path.parent.mkdir(parents=True, exist_ok=True)
        self.lease_seconds = lease_seconds
        self._initialize()

    def _connect(self) -> sqlite3.Connection:
        conn = sqlite3.connect(self.ledger_path, timeout=30, isolation_level=None)
        conn.row_factory = sqlite3.Row
        conn.execute("PRAGMA foreign_keys = ON")
        conn.execute("PRAGMA busy_timeout = 30000")
        return conn

    def _initialize(self) -> None:
        with self._connect() as conn:
            conn.execute("PRAGMA journal_mode = WAL")
            conn.executescript("""
                CREATE TABLE IF NOT EXISTS plans (
                    plan_id TEXT PRIMARY KEY,
                    baseline_sha TEXT NOT NULL,
                    created_at REAL NOT NULL
                );
                CREATE TABLE IF NOT EXISTS tasks (
                    task_id TEXT PRIMARY KEY,
                    plan_id TEXT NOT NULL REFERENCES plans(plan_id),
                    title TEXT NOT NULL,
                    agent TEXT NOT NULL,
                    description TEXT NOT NULL,
                    dependencies_json TEXT NOT NULL,
                    owned_paths_json TEXT NOT NULL,
                    status TEXT NOT NULL,
                    worker_id TEXT,
                    lease_token TEXT,
                    lease_expires_at REAL,
                    evidence_level TEXT,
                    evidence_ref TEXT,
                    integration_audit_ref TEXT,
                    created_at REAL NOT NULL,
                    updated_at REAL NOT NULL
                );
                CREATE TABLE IF NOT EXISTS events (
                    event_id INTEGER PRIMARY KEY AUTOINCREMENT,
                    task_id TEXT NOT NULL REFERENCES tasks(task_id),
                    event_type TEXT NOT NULL,
                    actor TEXT NOT NULL,
                    payload_json TEXT NOT NULL,
                    created_at REAL NOT NULL
                );
                CREATE INDEX IF NOT EXISTS idx_tasks_status ON tasks(status, created_at);
                CREATE INDEX IF NOT EXISTS idx_events_task ON events(task_id, event_id);
            """)

    @staticmethod
    def _validate_path(path: str) -> str:
        if not isinstance(path, str) or not path or "\\" in path:
            raise ValueError(f"unsafe path: {path!r}")
        raw_parts = path.rstrip("/").split("/")
        candidate = PurePosixPath(path)
        if (candidate.is_absolute() or any(part in ("", ".", "..") for part in raw_parts)
                or ":" in raw_parts[0] or "\x00" in path):
            raise ValueError(f"unsafe path: {path!r}")
        normalized = candidate.as_posix()
        return normalized + ("/" if path.endswith("/") and not normalized.endswith("/") else "")

    @staticmethod
    def _paths_overlap(left: str, right: str) -> bool:
        l = left.rstrip("/")
        r = right.rstrip("/")
        return l == r or l.startswith(r + "/") or r.startswith(l + "/")

    @staticmethod
    def _validate_dag(tasks: list[TaskSpec]) -> None:
        by_id = {task.task_id: task for task in tasks}
        if len(by_id) != len(tasks):
            raise ValueError("duplicate task_id")
        for task in tasks:
            if (not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,63}", task.task_id or "")
                    or not task.agent or not task.title or not task.description):
                raise ValueError("safe task_id, title, agent and description are required")
            if len(set(task.dependencies)) != len(task.dependencies):
                raise ValueError(f"duplicate dependencies for {task.task_id}")
            missing = set(task.dependencies) - by_id.keys()
            if missing:
                raise ValueError(f"unknown dependencies for {task.task_id}: {sorted(missing)}")
            if task.task_id in task.dependencies:
                raise ValueError("dependency cycle detected")
        visiting: set[str] = set()
        visited: set[str] = set()

        def visit(task_id: str) -> None:
            if task_id in visiting:
                raise ValueError("dependency cycle detected")
            if task_id in visited:
                return
            visiting.add(task_id)
            for dependency in by_id[task_id].dependencies:
                visit(dependency)
            visiting.remove(task_id)
            visited.add(task_id)

        for task_id in by_id:
            visit(task_id)

    def register_plan(self, baseline_sha: str, tasks: Iterable[TaskSpec], *, plan_id: str = "default") -> None:
        task_list = list(tasks)
        if not re.fullmatch(r"[0-9a-fA-F]{40}|[0-9a-fA-F]{64}", baseline_sha or ""):
            raise ValueError("baseline_sha must be a full Git commit SHA")
        if not re.fullmatch(r"[A-Za-z0-9][A-Za-z0-9._-]{0,63}", plan_id or "") or not task_list:
            raise ValueError("safe plan_id and at least one task are required")
        self._validate_dag(task_list)
        normalized: list[TaskSpec] = []
        for task in task_list:
            paths = tuple(self._validate_path(path) for path in task.owned_paths)
            normalized.append(TaskSpec(task.task_id, task.title, task.agent, task.description,
                                       tuple(task.dependencies), paths))
        now = time.time()
        with self._connect() as conn:
            conn.execute("BEGIN IMMEDIATE")
            try:
                if conn.execute("SELECT 1 FROM plans WHERE plan_id=?", (plan_id,)).fetchone():
                    raise ValueError(f"plan already exists: {plan_id}")
                conn.execute("INSERT INTO plans VALUES (?, ?, ?)", (plan_id, baseline_sha, now))
                for task in normalized:
                    conn.execute("""INSERT INTO tasks
                        (task_id,plan_id,title,agent,description,dependencies_json,owned_paths_json,status,created_at,updated_at)
                        VALUES (?,?,?,?,?,?,?,?,?,?)""",
                        (task.task_id, plan_id, task.title, task.agent, task.description,
                         json.dumps(task.dependencies), json.dumps(task.owned_paths), TaskStatus.PENDING.value, now, now))
                    self._event(conn, task.task_id, "TASK_REGISTERED", "orchestrator", {"baseline_sha": baseline_sha})
                conn.commit()
            except Exception:
                conn.rollback()
                raise

    def _event(self, conn: sqlite3.Connection, task_id: str, event_type: str, actor: str, payload: dict) -> None:
        conn.execute("INSERT INTO events(task_id,event_type,actor,payload_json,created_at) VALUES (?,?,?,?,?)",
                     (task_id, event_type, actor, json.dumps(payload, sort_keys=True), time.time()))

    def claim(self, worker_id: str) -> ClaimedTask | None:
        if not worker_id:
            raise ValueError("worker_id is required")
        now = time.time()
        with self._connect() as conn:
            conn.execute("BEGIN IMMEDIATE")
            try:
                expired = conn.execute("SELECT task_id,worker_id FROM tasks WHERE status=? AND lease_expires_at<=?",
                                        (TaskStatus.RUNNING.value, now)).fetchall()
                for stale in expired:
                    conn.execute("UPDATE tasks SET status=?,worker_id=NULL,lease_token=NULL,lease_expires_at=NULL,updated_at=? WHERE task_id=?",
                                 (TaskStatus.PENDING.value, now, stale["task_id"]))
                    self._event(conn, stale["task_id"], "LEASE_EXPIRED_RECOVERED", "recovery-manager", {"previous_worker": stale["worker_id"]})
                rows = conn.execute("""SELECT t.*, p.baseline_sha FROM tasks t JOIN plans p USING(plan_id)
                    WHERE t.status=? ORDER BY t.created_at,t.task_id""", (TaskStatus.PENDING.value,)).fetchall()
                active_paths = []
                for active in conn.execute("SELECT owned_paths_json FROM tasks WHERE status=?", (TaskStatus.RUNNING.value,)):
                    active_paths.extend(json.loads(active["owned_paths_json"]))
                for row in rows:
                    dependencies = json.loads(row["dependencies_json"])
                    if dependencies:
                        placeholders = ",".join("?" for _ in dependencies)
                        completed = conn.execute(f"SELECT COUNT(*) AS n FROM tasks WHERE task_id IN ({placeholders}) AND status=?",
                                                  (*dependencies, TaskStatus.COMPLETE.value)).fetchone()["n"]
                        if completed != len(dependencies):
                            continue
                    paths = json.loads(row["owned_paths_json"])
                    if any(self._paths_overlap(path, active) for path in paths for active in active_paths):
                        continue
                    token = str(uuid.uuid4())
                    expires = now + self.lease_seconds
                    conn.execute("UPDATE tasks SET status=?,worker_id=?,lease_token=?,lease_expires_at=?,updated_at=? WHERE task_id=? AND status=?",
                                 (TaskStatus.RUNNING.value, worker_id, token, expires, now, row["task_id"], TaskStatus.PENDING.value))
                    self._event(conn, row["task_id"], "TASK_CLAIMED", worker_id, {"lease_expires_at": expires, "baseline_sha": row["baseline_sha"]})
                    conn.commit()
                    return ClaimedTask(row["task_id"], row["title"], row["agent"], row["description"],
                                       tuple(dependencies), tuple(paths), row["baseline_sha"], token, expires)
                conn.commit()
                return None
            except Exception:
                conn.rollback()
                raise

    def renew_lease(self, task_id: str, worker_id: str, lease_token: str, *, extension_seconds: int | None = None) -> float:
        extension = self.lease_seconds if extension_seconds is None else extension_seconds
        if extension <= 0:
            raise ValueError("lease extension must be > 0")
        now = time.time()
        expires = now + extension
        with self._connect() as conn:
            conn.execute("BEGIN IMMEDIATE")
            row = conn.execute("SELECT status,worker_id,lease_token,lease_expires_at FROM tasks WHERE task_id=?", (task_id,)).fetchone()
            if not row or row["status"] != TaskStatus.RUNNING.value:
                conn.rollback()
                raise ValueError("task is not running")
            if row["worker_id"] != worker_id or row["lease_token"] != lease_token:
                conn.rollback()
                raise PermissionError("worker or lease token mismatch")
            if row["lease_expires_at"] is None or row["lease_expires_at"] <= now:
                conn.rollback()
                raise PermissionError("task lease expired")
            conn.execute("UPDATE tasks SET lease_expires_at=?,updated_at=? WHERE task_id=?", (expires, now, task_id))
            self._event(conn, task_id, "LEASE_RENEWED", worker_id, {"lease_expires_at": expires})
            conn.commit()
        return expires

    def complete(self, task_id: str, worker_id: str, *, verified_by: str,
                 evidence_level: str, evidence_ref: str, integration_audit_ref: str,
                 integration_audit: dict, lease_token: str) -> None:
        if evidence_level not in _VERIFIED_EVIDENCE or not evidence_ref.strip() or not integration_audit_ref.strip():
            raise ValueError("independent verification and integration audit evidence are required")
        if not verified_by or verified_by == worker_id:
            raise ValueError("independent verifier must differ from implementing worker")
        now = time.time()
        with self._connect() as conn:
            conn.execute("BEGIN IMMEDIATE")
            row = conn.execute("SELECT t.*,p.baseline_sha AS plan_baseline_sha FROM tasks t JOIN plans p USING(plan_id) WHERE t.task_id=?", (task_id,)).fetchone()
            if not row or row["status"] != TaskStatus.RUNNING.value:
                conn.rollback()
                raise ValueError("task is not running")
            if row["worker_id"] != worker_id or not lease_token or row["lease_token"] != lease_token:
                conn.rollback()
                raise PermissionError("worker or lease token mismatch")
            if row["lease_expires_at"] is not None and row["lease_expires_at"] <= now:
                conn.rollback()
                raise PermissionError("task lease expired")
            if (not isinstance(integration_audit, dict)
                    or integration_audit.get("baseline_sha") != row["plan_baseline_sha"]
                    or integration_audit.get("clean") is not True
                    or integration_audit.get("ownership_valid") is not True
                    or not isinstance(integration_audit.get("changed_files"), list)
                    or not re.fullmatch(r"[0-9a-fA-F]{40}|[0-9a-fA-F]{64}", str(integration_audit.get("head_sha", "")))
                    or integration_audit_ref != f"worktree-audit:{integration_audit.get('head_sha')}"):
                conn.rollback()
                raise ValueError("integration audit report is invalid or does not match the plan baseline")
            conn.execute("UPDATE tasks SET status=?,evidence_level=?,evidence_ref=?,integration_audit_ref=?,worker_id=NULL,lease_token=NULL,lease_expires_at=NULL,updated_at=? WHERE task_id=?",
                         (TaskStatus.COMPLETE.value, evidence_level, evidence_ref, integration_audit_ref, now, task_id))
            self._event(conn, task_id, "TASK_VERIFIED_COMPLETE", verified_by,
                        {"implementer": worker_id, "evidence_level": evidence_level, "evidence_ref": evidence_ref,
                         "integration_audit_ref": integration_audit_ref, "integration_audit": integration_audit})
            conn.commit()

    def fail(self, task_id: str, worker_id: str, lease_token: str, reason: str) -> None:
        if not reason.strip():
            raise ValueError("failure reason is required")
        with self._connect() as conn:
            conn.execute("BEGIN IMMEDIATE")
            row = conn.execute("SELECT status,worker_id,lease_token,lease_expires_at FROM tasks WHERE task_id=?", (task_id,)).fetchone()
            if not row or row["status"] != TaskStatus.RUNNING.value:
                conn.rollback()
                raise ValueError("task is not running")
            if row["worker_id"] != worker_id or not lease_token or row["lease_token"] != lease_token:
                conn.rollback()
                raise PermissionError("worker or lease token mismatch")
            if row["lease_expires_at"] is None or row["lease_expires_at"] <= time.time():
                conn.rollback()
                raise PermissionError("task lease expired")
            conn.execute("UPDATE tasks SET status=?,worker_id=NULL,lease_token=NULL,lease_expires_at=NULL,updated_at=? WHERE task_id=?",
                         (TaskStatus.FAILED.value, time.time(), task_id))
            self._event(conn, task_id, "TASK_FAILED", worker_id, {"reason": reason})
            conn.commit()

    def retry(self, task_id: str, *, authorized_by: str) -> None:
        with self._connect() as conn:
            conn.execute("BEGIN IMMEDIATE")
            row = conn.execute("SELECT status FROM tasks WHERE task_id=?", (task_id,)).fetchone()
            if not row or row["status"] != TaskStatus.FAILED.value:
                conn.rollback()
                raise ValueError("only failed tasks can be retried")
            if not authorized_by:
                conn.rollback()
                raise ValueError("authorized_by is required")
            conn.execute("UPDATE tasks SET status=?,updated_at=? WHERE task_id=?",
                         (TaskStatus.PENDING.value, time.time(), task_id))
            self._event(conn, task_id, "TASK_REQUEUED", authorized_by, {})
            conn.commit()

    def recover_expired_leases(self) -> list[str]:
        now = time.time()
        with self._connect() as conn:
            conn.execute("BEGIN IMMEDIATE")
            rows = conn.execute("SELECT task_id,worker_id FROM tasks WHERE status=? AND lease_expires_at<=?",
                                (TaskStatus.RUNNING.value, now)).fetchall()
            recovered = [row["task_id"] for row in rows]
            for row in rows:
                conn.execute("UPDATE tasks SET status=?,worker_id=NULL,lease_token=NULL,lease_expires_at=NULL,updated_at=? WHERE task_id=?",
                             (TaskStatus.PENDING.value, now, row["task_id"]))
                self._event(conn, row["task_id"], "LEASE_EXPIRED_RECOVERED", "recovery-manager", {"previous_worker": row["worker_id"]})
            conn.commit()
            return recovered

    def plan_id_for_task(self, task_id: str) -> str:
        with self._connect() as conn:
            row = conn.execute("SELECT plan_id FROM tasks WHERE task_id=?", (task_id,)).fetchone()
        if not row:
            raise KeyError(task_id)
        return row["plan_id"]

    def status(self, task_id: str) -> TaskSnapshot:
        with self._connect() as conn:
            row = conn.execute("SELECT t.*,p.baseline_sha FROM tasks t JOIN plans p USING(plan_id) WHERE task_id=?", (task_id,)).fetchone()
        if not row:
            raise KeyError(task_id)
        return TaskSnapshot(task_id, TaskStatus(row["status"]), row["worker_id"], row["baseline_sha"],
                            row["evidence_level"], row["evidence_ref"], row["integration_audit_ref"])

    def events(self, task_id: str) -> list[dict]:
        with self._connect() as conn:
            rows = conn.execute("SELECT event_type,actor,payload_json,created_at FROM events WHERE task_id=? ORDER BY event_id", (task_id,)).fetchall()
        return [{"event_type": row["event_type"], "actor": row["actor"],
                 "payload": json.loads(row["payload_json"]), "created_at": row["created_at"]} for row in rows]

    def barrier_ready(self, plan_id: str = "default") -> bool:
        with self._connect() as conn:
            rows = conn.execute("SELECT status FROM tasks WHERE plan_id=?", (plan_id,)).fetchall()
        return bool(rows) and all(row["status"] == TaskStatus.COMPLETE.value for row in rows)
