"""Two runs of the program must not write over each other's review records."""
import subprocess
import sys
from pathlib import Path

from memory_controller.controller import Lifecycle, MemoryController, Principal
from memory_controller.storage.file_engine import FileStorageEngine

ROOT = Path(__file__).resolve().parents[1]
FIRST, SECOND = "11111111-1111-4111-8111-111111111111", "22222222-2222-4222-8222-222222222222"

RUN = """
import sys
from memory_controller.controller import MemoryController, Principal
from memory_controller.storage.file_engine import FileStorageEngine
MemoryController(FileStorageEngine(sys.argv[1])).review(Principal.HUMAN, sys.argv[2], decision=sys.argv[3])
"""


def _note(note_id):
    return {"id": note_id, "type": "knowledge", "category": "test", "lifecycle": Lifecycle.REVIEW, "content": "x",
            "verification": "unverified", "provenance": {"source_type": "user", "source_ref": "test"},
            "created": "2026-01-01T00:00:00Z", "updated": "2026-01-01T00:00:00Z", "tags": []}


def _reviews(vault):
    engine = FileStorageEngine(str(vault))
    notes = [engine.get(note_id) for note_id in _ids(vault)]
    return sorted((n["review"]["note_id"], n["review"]["decision"]) for n in notes if n and "review" in n)


def _ids(vault):
    for path in Path(vault).rglob("*.md"):
        for line in path.read_text(encoding="utf-8").splitlines():
            if line.startswith("id: "):
                yield line[4:].strip().strip("'\"")
                break


def test_reviews_of_two_separate_runs_are_both_kept(tmp_path):
    vault = tmp_path / "vault"
    vault.mkdir()
    engine = FileStorageEngine(str(vault))
    for note_id in (FIRST, SECOND):
        engine.set(note_id, _note(note_id))
    for note_id, decision in ((FIRST, "approve"), (SECOND, "reject")):
        path = [str(ROOT / "03_IMPLEMENTATION"), str(ROOT / "03_IMPLEMENTATION" / "packages")]
        code = f"import sys; sys.path[:0] = {path!r}\n" + RUN
        done = subprocess.run([sys.executable, "-X", "utf8", "-c", code, str(vault), note_id, decision],
                              capture_output=True, text=True, timeout=120, cwd=tmp_path)
        assert done.returncode == 0, done.stderr
    assert _reviews(vault) == [(FIRST, "approve"), (SECOND, "reject")]


def test_a_note_reviewed_twice_keeps_both_decisions(tmp_path):
    vault = tmp_path / "vault"
    vault.mkdir()
    controller = MemoryController(FileStorageEngine(str(vault)))
    controller.storage.set(FIRST, _note(FIRST))
    one = controller.review(Principal.HUMAN, FIRST, decision="reject", comments="first look")
    two = controller.review(Principal.ADMIN, FIRST, decision="approve")
    assert one != two
    record = controller.storage.get(one)["review"]
    assert (record["note_id"], record["by"], record["decision"], record["comments"]) == (FIRST, "human", "reject", "first look")
    assert controller.storage.get(two)["review"]["decision"] == "approve"
