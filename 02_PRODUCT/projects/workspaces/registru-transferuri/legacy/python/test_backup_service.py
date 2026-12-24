"""Copia de rezervă conține și ce s-a scris ultima dată, iar restaurarea chiar readuce datele.

Rulare: python -m pytest legacy/python/test_backup_service.py
"""
import sqlite3
import sys
from contextlib import closing
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).parent))

from database.db import DatabaseManager  # noqa: E402
from services.backup_service import BackupService  # noqa: E402


@pytest.fixture
def registry(tmp_path):
    db = DatabaseManager(str(tmp_path / "transferuri.db"))
    yield db, BackupService(str(db.db_path), str(tmp_path / "backups"))
    db.close()


def _add(db, nr):
    data = dict.fromkeys(("src_institutie", "src_pc_nume", "src_medium", "pers_nume", "pers_autorizatie",
                          "transfer_medium", "dst_institutie"), "proba")
    db.insert_transfer({**data, "nr": nr, "status": "activ"}, "Operator")


def _numbers(path):
    with closing(sqlite3.connect(path)) as conn:
        assert conn.execute("PRAGMA integrity_check").fetchone()[0] == "ok"
        return {r[0] for r in conn.execute("SELECT nr FROM transferuri")}


def test_backup_of_an_open_registry_has_the_last_transfer(registry):
    db, service = registry
    _add(db, "T-1")
    path = Path(service.create_backup())
    assert _numbers(path) == {"T-1"}
    assert [p.name for p in path.parent.iterdir()] == [path.name]  # un singur fișier, fără -wal sau .partial


def test_restore_brings_back_the_data_and_keeps_what_was_there(registry):
    db, service = registry
    _add(db, "T-1")
    backup = service.create_backup()
    _add(db, "T-2")
    safety = service.restore_backup(backup)
    assert {t["nr"] for t in db.get_all_transfers()} == {"T-1"}  # văzut din aplicația deschisă
    assert db.verify_audit_chain()[0]
    _add(db, "T-3")  # registrul se poate scrie în continuare
    assert _numbers(db.db_path) == {"T-1", "T-3"}
    assert _numbers(safety) == {"T-1", "T-2"}


@pytest.mark.parametrize("damage", ["not_a_database", "another_database", "other_columns", "cut_in_half", "missing", "itself"])
def test_a_bad_file_is_refused_and_changes_nothing(registry, tmp_path, damage):
    db, service = registry
    for i in range(50):
        _add(db, f"T-{i}")
    before = {t["nr"] for t in db.get_all_transfers()}
    bad = tmp_path / "bad.db"
    if damage == "not_a_database":
        bad.write_bytes(b"text" * 5000)
    elif damage == "another_database":
        with closing(sqlite3.connect(bad)) as conn:
            conn.execute("CREATE TABLE altceva (x)")
    elif damage == "other_columns":
        with closing(sqlite3.connect(bad)) as conn:
            for table in BackupService.REQUIRED_TABLES:
                conn.execute(f"CREATE TABLE {table} (x)")
    elif damage == "cut_in_half":
        whole = Path(service.create_backup()).read_bytes()
        bad.write_bytes(whole[: len(whole) // 2])
    elif damage == "itself":
        bad = db.db_path
    with pytest.raises((ValueError, FileNotFoundError)):
        service.restore_backup(str(bad))
    assert {t["nr"] for t in db.get_all_transfers()} == before


def test_the_oldest_backups_are_rotated_but_never_the_chosen_one(registry):
    db, service = registry
    service.max_backups = 3
    _add(db, "T-1")
    first = service.create_backup()
    for _ in range(2):
        service.create_backup()
    safety = Path(service.restore_backup(first))
    assert Path(first).exists()
    service.create_backup()
    assert len(service.list_backups()) == 3 and safety.exists()


def test_a_damaged_registry_can_be_restored(tmp_path):
    db = DatabaseManager(str(tmp_path / "transferuri.db"))
    _add(db, "T-1")
    service = BackupService(str(db.db_path), str(tmp_path / "backups"))
    backup = service.create_backup()
    for i in range(200):
        _add(db, f"X-{i}")
    db.close()
    raw = bytearray(db.db_path.read_bytes())
    raw[8192:40960] = b"\xff" * (40960 - 8192)
    db.db_path.write_bytes(raw)
    kept = Path(service.restore_backup(backup))
    assert (kept / "transferuri.db").read_bytes() == bytes(raw)  # ce era stricat rămâne pentru recuperare
    assert _numbers(db.db_path) == {"T-1"}


def test_a_failed_restore_says_where_the_data_is(registry, monkeypatch):
    db, service = registry
    _add(db, "T-1")
    backup = service.create_backup()
    db.conn.execute("BEGIN IMMEDIATE")  # altcineva scrie: baza e blocată
    connect = sqlite3.connect
    monkeypatch.setattr(sqlite3, "connect", lambda *a, **k: connect(*a, **{**k, "timeout": 0.05}))
    monkeypatch.setattr(BackupService, "BUSY_SECONDS", 0.5)
    with pytest.raises(RuntimeError, match="inainte_de_restaurare_"):
        service.restore_backup(backup)
    db.conn.rollback()
    assert {t["nr"] for t in db.get_all_transfers()} == {"T-1"}
