import os
import shutil
import sqlite3
import time
from contextlib import closing
from datetime import datetime
from pathlib import Path


class BackupService:
    """Copii ale bazei de date făcute cu mecanismul SQLite, nu prin copierea fișierului.

    Baza lucrează în modul WAL: ultimele înregistrări stau în fișierul "-wal", deci o copie simplă a fișierului .db
    le pierde fără nicio eroare, iar în timpul unei scrieri poate ieși inconsistentă.
    """

    BUSY_SECONDS = 10
    REQUIRED_TABLES = {"transferuri", "audit_log", "operatori"}

    def __init__(self, db_path: str, backup_dir: str = "backups", max_backups: int = 30):
        self.db_path = Path(db_path)
        self.backup_dir = Path(backup_dir)
        self.backup_dir.mkdir(exist_ok=True)
        self.max_backups = max_backups

    def create_backup(self) -> str:
        path = self._copy_live_database("transferuri_backup")
        self._rotate_backups()
        return str(path)

    def restore_backup(self, backup_path: str) -> str:
        """Pune copia în locul datelor curente. Întoarce copia de siguranță a datelor de dinainte."""
        source = Path(backup_path)
        if source.exists() and self.db_path.exists() and source.samefile(self.db_path):
            raise ValueError("Fișierul ales este chiar baza de date curentă.")
        columns = self._check(source)
        # Alt nume decât copiile obișnuite, ca rotația să nu o șteargă.
        try:
            current = self._check(self.db_path)
            safety = self._copy_live_database("inainte_de_restaurare")
        except (ValueError, sqlite3.DatabaseError):
            current, safety = None, self._copy_damaged_files()  # tocmai atunci e nevoie de restaurare
        if current is not None and columns != current:
            safety.unlink()
            raise ValueError("Copia de rezervă are altă structură decât registrul curent (altă versiune a aplicației).")
        try:
            with closing(self._open_read_only(source)) as src, closing(sqlite3.connect(self.db_path)) as dst:
                self._copy_all(src, dst)
        except (sqlite3.Error, TimeoutError) as e:
            raise RuntimeError(f"Restaurarea nu a reușit: {e}. Datele de dinainte sunt și în {safety}") from e
        return str(safety)

    @classmethod
    def _copy_all(cls, src: sqlite3.Connection, dst: sqlite3.Connection) -> None:
        """Connection.backup() reîncearcă la nesfârșit o bază ocupată; aici renunță după BUSY_SECONDS."""
        deadline = time.monotonic() + cls.BUSY_SECONDS

        def give_up(_status, remaining, total):  # 0 din 0 = încă nu a putut începe
            if (remaining or not total) and time.monotonic() > deadline:
                raise TimeoutError("baza de date este folosită de alt program")

        src.backup(dst, progress=give_up)

    def _copy_damaged_files(self) -> Path:
        folder = self.backup_dir / f"baza_deteriorata_{datetime.now():%Y%m%d_%H%M%S_%f}"
        folder.mkdir()
        for suffix in ("", "-wal", "-shm"):
            part = Path(f"{self.db_path}{suffix}")
            if part.exists():
                shutil.copy2(part, folder / part.name)
        return folder

    def _copy_live_database(self, prefix: str) -> Path:
        if not self.db_path.exists():
            raise FileNotFoundError("Baza de date nu există.")
        stamp = datetime.now().strftime("%Y%m%d_%H%M%S_%f")
        final = self.backup_dir / f"{prefix}_{stamp}.db"
        partial = final.with_suffix(".partial")
        try:
            with closing(sqlite3.connect(self.db_path)) as src, closing(sqlite3.connect(partial)) as dst:
                self._copy_all(src, dst)
                dst.execute("PRAGMA journal_mode=DELETE")  # copia rămâne un singur fișier
            self._check(partial)
            os.replace(partial, final)
        finally:
            partial.unlink(missing_ok=True)
        return final

    @staticmethod
    def _open_read_only(path: Path) -> sqlite3.Connection:
        return sqlite3.connect(f"{path.resolve().as_uri()}?mode=ro", uri=True)

    def _check(self, path: Path) -> dict:
        """Refuză un fișier stricat sau străin; întoarce coloanele tabelelor registrului."""
        if not path.exists():
            raise FileNotFoundError("Copia de rezervă nu există.")
        try:
            with closing(self._open_read_only(path)) as conn:
                result = conn.execute("PRAGMA integrity_check").fetchone()[0]
                tables = {r[0] for r in conn.execute("SELECT name FROM sqlite_master WHERE type='table'")}
                columns = {t: {r[1] for r in conn.execute(f"PRAGMA table_info({t})")} for t in self.REQUIRED_TABLES}
        except sqlite3.DatabaseError as e:
            raise ValueError(f"Copia de rezervă nu poate fi citită: {e}") from e
        if result != "ok" or not self.REQUIRED_TABLES <= tables:
            raise ValueError("Copia de rezervă este deteriorată sau nu aparține registrului.")
        return columns

    def _rotate_backups(self):
        backups = sorted(self.backup_dir.glob("transferuri_backup_*.db"), key=lambda p: p.stat().st_mtime)
        while len(backups) > self.max_backups:
            oldest = backups.pop(0)
            oldest.unlink()

    def list_backups(self):
        return sorted(self.backup_dir.glob("transferuri_backup_*.db"), reverse=True)
