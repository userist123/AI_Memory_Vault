"""The lifecycle enum, the SQLite CHECK and the transition policy name the same states.

`Lifecycle` had nine states; the production schema's CHECK accepted eight. The
missing one was RECONSOLIDATING, which `learning/consolidation.py` assigns when
a canonical memory is challenged — so that write failed on a constraint no
caller could see, and only on databases that use the SQLite engine.

These tests hold the three definitions together, and prove the migration
recovers a database created before the state existed.
"""
from __future__ import annotations

import re
import sqlite3
import subprocess
import sys
import threading
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "03_IMPLEMENTATION" / "packages"))

CONTROLLER = REPO / "03_IMPLEMENTATION" / "packages" / "memory" / "controller.py"
ENGINE = REPO / "03_IMPLEMENTATION" / "packages" / "memory" / "storage" / "sqlite_engine.py"
POLICY = REPO / "03_IMPLEMENTATION" / "packages" / "lifecycle" / "policy.py"

from memory_controller.storage.sqlite_engine import SQLiteStorageEngine  # noqa: E402


def enum_states() -> set[str]:
    body = re.search(r"class Lifecycle\(str, enum\.Enum\):(.*?)\n\n", CONTROLLER.read_text(encoding="utf-8"), re.S)
    return {value for _, value in re.findall(r'^\s+(\w+)\s*=\s*"([^"]+)"', body.group(1), re.M)}


def schema_states() -> set[str]:
    check = re.search(r"CHECK\(lifecycle IN \(([^)]+)\)", ENGINE.read_text(encoding="utf-8"))
    return {value.strip().strip("'\"") for value in check.group(1).split(",")}


def policy_states() -> set[str]:
    body = re.search(r"class \w*State\w*\([^)]*\):(.*?)\n\n", POLICY.read_text(encoding="utf-8"), re.S)
    if not body:
        pytest.skip("the policy module no longer declares its states as an enum")
    return {value for _, value in re.findall(r'^\s+(\w+)\s*=\s*"([^"]+)"', body.group(1), re.M)}


def a_row(columns: list[str], lifecycle: str, note_id: str = "note-1") -> list[str]:
    defaults = {"id": note_id, "type": "knowledge", "lifecycle": lifecycle,
                "source_type": "execution", "confidence": "high", "verification": "unverified"}
    return [defaults.get(column, "x") for column in columns]


def test_the_schema_accepts_exactly_the_states_the_enum_declares():
    assert schema_states() == enum_states()


def test_the_declared_state_tuple_matches_the_ddl():
    """The tuple beside the DDL is what the migration reads; the two must agree."""
    assert set(SQLiteStorageEngine.LIFECYCLE_STATES) == schema_states()


def test_the_policy_knows_no_state_the_database_would_reject():
    assert policy_states() <= schema_states()


def test_a_reconsolidating_note_can_be_written():
    engine = SQLiteStorageEngine(":memory:")
    connection = engine._get_connection()
    columns = [row[1] for row in connection.execute("PRAGMA table_info(notes)")]
    statement = f"INSERT INTO notes ({', '.join(columns)}) VALUES ({', '.join('?' * len(columns))})"
    connection.execute(statement, a_row(columns, "RECONSOLIDATING"))
    assert connection.execute("SELECT COUNT(*) FROM notes").fetchone()[0] == 1


def test_an_invented_state_is_still_refused():
    """The CHECK must remain a constraint, not a formality."""
    engine = SQLiteStorageEngine(":memory:")
    connection = engine._get_connection()
    columns = [row[1] for row in connection.execute("PRAGMA table_info(notes)")]
    statement = f"INSERT INTO notes ({', '.join(columns)}) VALUES ({', '.join('?' * len(columns))})"
    with pytest.raises(sqlite3.IntegrityError):
        connection.execute(statement, a_row(columns, "TOTALLY_MADE_UP"))


def test_an_old_database_is_migrated_and_keeps_its_rows(tmp_path):
    """A database created before RECONSOLIDATING existed, reopened by today's engine."""
    db = tmp_path / "old.db"
    old_schema = SQLiteStorageEngine.SCHEMA.replace("'RECONSOLIDATING', ", "")
    assert "RECONSOLIDATING" not in old_schema

    connection = sqlite3.connect(db)
    connection.executescript(old_schema)
    columns = [row[1] for row in connection.execute("PRAGMA table_info(notes)")]
    statement = f"INSERT INTO notes ({', '.join(columns)}) VALUES ({', '.join('?' * len(columns))})"
    connection.execute(statement, a_row(columns, "ACTIVE", note_id="before-migration"))
    connection.commit()
    connection.close()

    engine = SQLiteStorageEngine(str(db))
    connection = engine._get_connection()

    assert connection.execute("SELECT COUNT(*) FROM notes").fetchone()[0] == 1, "the existing row survived"
    connection.execute(statement, a_row(columns, "RECONSOLIDATING", note_id="after-migration"))
    assert connection.execute("SELECT COUNT(*) FROM notes").fetchone()[0] == 2
    kept = connection.execute("SELECT lifecycle FROM notes WHERE id = 'before-migration'").fetchone()
    assert kept[0] == "ACTIVE", "the migrated row kept its state"
    leftovers = connection.execute(
        "SELECT name FROM sqlite_master WHERE name LIKE '%pre_lifecycle_migration%'").fetchall()
    assert leftovers == [], "the migration left its temporary table behind"


def test_the_migration_does_nothing_to_an_up_to_date_database(tmp_path):
    db = tmp_path / "current.db"
    engine = SQLiteStorageEngine(str(db))
    assert engine._migrate_lifecycle_check(engine._get_connection()) is False


SIDE = "notes_pre_lifecycle_migration"
OLD_SCHEMA = SQLiteStorageEngine.SCHEMA.replace("'RECONSOLIDATING', ", "")

#: Opens the store like production does, but the process ends, as if killed, when the n-th SQL statement starts.
KILLED_AT = """
import os, sqlite3, sys
sys.path.insert(0, sys.argv[1])
from memory_controller.storage.sqlite_engine import SQLiteStorageEngine
real, seen = sqlite3.connect, [0]
def trace(_statement):
    seen[0] += 1
    if seen[0] == int(sys.argv[3]):
        os._exit(9)
def connect(*args, **kwargs):
    connection = real(*args, **kwargs)
    connection.set_trace_callback(trace)
    return connection
sqlite3.connect = connect
SQLiteStorageEngine(sys.argv[2])
"""


def _fill(db, schema, ids, table="notes", mark="x"):
    connection = sqlite3.connect(db)
    connection.execute("PRAGMA journal_mode=WAL")  # as the engine creates its files
    connection.executescript(schema)
    columns = [row[1] for row in connection.execute("PRAGMA table_info(notes)")]
    for note_id in ids:
        row = [mark if column == "category" else value for column, value in zip(columns, a_row(columns, "ACTIVE", note_id))]
        connection.execute(f"INSERT INTO notes ({', '.join(columns)}) VALUES ({', '.join('?' * len(columns))})", row)
    if table != "notes":
        connection.execute(f"ALTER TABLE notes RENAME TO {table}")
    connection.commit()
    connection.close()


def _state(db):
    connection = SQLiteStorageEngine(str(db))._get_connection()
    ids = {row[0]: row[1] for row in connection.execute("SELECT id, category FROM notes")}
    names = {row[0] for row in connection.execute("SELECT name FROM sqlite_master")}
    schema = connection.execute("SELECT sql FROM sqlite_master WHERE name = 'notes'").fetchone()[0]
    return ids, names, schema


def test_a_process_killed_at_any_statement_of_the_migration_loses_no_note(tmp_path):
    ids = {f"n{i}" for i in range(20)}
    for statement in range(1, 100):
        db = tmp_path / f"{statement}.db"
        _fill(db, OLD_SCHEMA, ids)
        done = subprocess.run([sys.executable, "-B", "-c", KILLED_AT, str(REPO / "03_IMPLEMENTATION" / "packages"),
                               str(db), str(statement)], capture_output=True, text=True)
        assert done.returncode in (0, 9), done.stderr
        kept, names, schema = _state(db)
        assert set(kept) == ids, f"killed at statement {statement}"
        assert SIDE not in names and "RECONSOLIDATING" in schema
        if done.returncode == 0:
            break
    assert done.returncode == 0 and statement > 10, "the kills must cover the whole migration"


@pytest.mark.parametrize("notes_table", ["missing", "empty", "with newer notes"])
def test_notes_hidden_by_an_earlier_interrupted_migration_come_back(tmp_path, notes_table):
    """What the previous, not atomic migration left behind when it was killed."""
    db = tmp_path / "hidden.db"
    _fill(db, OLD_SCHEMA, ["a", "b"], table=SIDE, mark="old")
    if notes_table != "missing":
        connection = sqlite3.connect(db)
        for name in ("lifecycle", "type", "source_type", "superseded_by"):
            connection.execute(f"DROP INDEX idx_notes_{name}")
        connection.commit()
        connection.close()
        _fill(db, SQLiteStorageEngine.SCHEMA, ["b", "c"] if notes_table == "with newer notes" else [], mark="new")
    kept, names, _ = _state(db)
    assert kept == ({"a": "old", "b": "new", "c": "new"} if notes_table == "with newer notes" else {"a": "old", "b": "old"})
    assert SIDE not in names


def test_the_rebuilt_table_keeps_its_indexes(tmp_path):
    db = tmp_path / "old.db"
    _fill(db, OLD_SCHEMA, ["a"])
    _, names, _ = _state(db)
    assert {n for n in names if n.startswith("idx_")} == set(re.findall(r"idx_\w+", SQLiteStorageEngine.SCHEMA))


def test_a_row_that_does_not_fit_stops_the_migration_and_deletes_nothing(tmp_path):
    db = tmp_path / "odd.db"
    _fill(db, OLD_SCHEMA.replace("'knowledge', ", "'knowledge', 'invented_type', "), ["a"])
    connection = sqlite3.connect(db)
    connection.execute("UPDATE notes SET type = 'invented_type'")
    connection.commit()
    connection.close()
    with pytest.raises(sqlite3.IntegrityError):
        SQLiteStorageEngine(str(db))
    connection = sqlite3.connect(db)
    assert connection.execute("SELECT id FROM notes").fetchall() == [("a",)]
    connection.close()


def test_several_first_starts_at_once_migrate_one_store(tmp_path):
    ids = {f"n{i}" for i in range(200)}
    for attempt in range(5):
        db = tmp_path / f"{attempt}.db"
        _fill(db, OLD_SCHEMA, ids)
        barrier, errors = threading.Barrier(4), []

        def start():
            barrier.wait()
            try:
                SQLiteStorageEngine(str(db)).close()
            except Exception as exc:  # reported below, a thread would swallow it
                errors.append(repr(exc))

        threads = [threading.Thread(target=start) for _ in range(4)]
        for thread in threads:
            thread.start()
        for thread in threads:
            thread.join()
        assert errors == []
        assert set(_state(db)[0]) == ids
