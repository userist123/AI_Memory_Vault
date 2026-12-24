"""An accepted note update is never silently undone by another process (or a second engine on the same vault).

Before 2026-12-24 the only lock was a threading.RLock inside one controller: two processes read the same note, both
wrote, and the second write erased the first without an error (measured with
30_SCRIPTS/verification/lost_update_probe.py: 17 of 58 accepted updates lost with two processes).
Two engines on one folder stand in for two processes where the interleaving must be exact; the last test starts
real processes.
"""
from __future__ import annotations

import os
import subprocess
import sys
import threading
import time
import uuid
from pathlib import Path

import pytest

from memory_controller.authorizer import Principal
from memory_controller.controller import MemoryController, StorageEngine
from memory_controller.storage import file_engine
from memory_controller.storage.file_engine import FileStorageEngine
from memory_vault_fixture import make_vault

REPO = Path(__file__).resolve().parents[1]


@pytest.fixture(autouse=True)
def _hmac_secret(monkeypatch):
    monkeypatch.setenv("MEMORY_CONTROLLER_HMAC_SECRET", "test_secret_lost_updates_32bytes_long")


def _note(note_id, content="start", **extra):
    return {"id": note_id, "type": "knowledge", "category": "lost", "tags": [], "lifecycle": "CLASSIFIED",
            "created": "2026-12-24", "updated": "2026-12-24", "confidence": "high", "verification": "unverified",
            "relations": [], "content": content,
            "provenance": {"source_type": "user", "source_ref": "lost-update-test"}, **extra}


@pytest.fixture
def pair(tmp_path):
    """Two controllers on one vault, each with its own index and cache, and one shared note."""
    root = str(make_vault(tmp_path))
    nid = str(uuid.uuid4())
    FileStorageEngine(root).set(nid, _note(nid))
    return MemoryController(FileStorageEngine(root)), MemoryController(FileStorageEngine(root)), nid


def _fresh(ctl, nid):
    return FileStorageEngine(ctl.storage.vault_root).get(nid)


def test_a_write_based_on_an_old_copy_is_refused(pair):
    a, b, nid = pair
    read_by_b = b.storage.get(nid)
    a.update(Principal.AI_AGENT, nid, {"content": "start\nfrom a"})
    with pytest.raises(ValueError, match="changed since it was read"):
        b.update(Principal.AI_AGENT, nid, {"content": read_by_b["content"] + "\nfrom b"})
    assert _fresh(a, nid)["content"] == "start\nfrom a"


def test_after_the_refusal_a_reread_succeeds(pair):
    a, b, nid = pair
    b.storage.get(nid)
    a.update(Principal.AI_AGENT, nid, {"content": "start\nfrom a"})
    with pytest.raises(ValueError):
        b.update(Principal.AI_AGENT, nid, {"content": "start\nfrom b"})
    again = b.storage.get(nid)["content"]
    b.update(Principal.AI_AGENT, nid, {"content": again + "\nfrom b"})
    assert _fresh(a, nid)["content"] == "start\nfrom a\nfrom b"


def test_the_same_refused_call_stays_refused(pair):
    a, b, nid = pair
    b.storage.get(nid)
    a.update(Principal.AI_AGENT, nid, {"content": "start\nfrom a"})
    for _ in range(3):
        with pytest.raises(ValueError, match="changed since it was read"):
            b.update(Principal.AI_AGENT, nid, {"content": "start\nfrom b"})
    assert _fresh(a, nid)["content"] == "start\nfrom a"


def test_the_agents_tool_router_does_not_hide_an_old_copy(pair):
    from cognitive_core.tool_router import ToolRouter

    a, b, nid = pair
    old = b.storage.get(nid)["content"]
    a.update(Principal.AI_AGENT, nid, {"content": "start\nfrom a"})
    with pytest.raises(ValueError, match="changed since it was read"):
        ToolRouter(b).execute(Principal.AI_AGENT, "update", {"note_id": nid, "content": old + "\nfrom b"})
    assert _fresh(a, nid)["content"] == "start\nfrom a"


def test_the_promotion_scan_does_not_overwrite_a_newer_confidence(pair, monkeypatch):
    from cognitive_core.tool_router import ToolRouter
    from cognitive_core.learning import LearningEngine

    a, b, nid = pair
    links = [{"relation": "related_to", "target": "knowledge", "target_id": str(uuid.uuid4())} for _ in range(3)]
    a.storage.set(nid, _note(nid, lifecycle="ACTIVE", confidence="low", relations=links))
    engine = LearningEngine(b, ToolRouter(b))
    real = b.storage.query

    def query_then_a_writes(*args, **kwargs):
        found = real(*args, **kwargs)
        a.storage.set(nid, _note(nid, lifecycle="ACTIVE", confidence="very_high", relations=links))
        real(*args, **kwargs)  # another search in this process refreshes its cache
        return found

    monkeypatch.setattr(b.storage, "query", query_then_a_writes)
    engine.promote_memories(Principal.AI_AGENT)
    assert _fresh(a, nid)["confidence"] == "very_high"


def test_a_proposed_relation_does_not_drop_one_added_meanwhile(pair, monkeypatch):
    from cognitive_core.reflection import ReflectionPipeline

    a, b, nid = pair
    target = str(uuid.uuid4())
    b.storage.set(target, _note(target))
    other = [{"relation": "related_to", "target": "knowledge", "target_id": str(uuid.uuid4())}]
    real = b.storage.get

    def a_writes_after_the_read(note_id):
        found = real(note_id)
        if note_id == target:
            a.storage.set(nid, _note(nid, relations=other))
            real(nid)  # another read in this process refreshes its cache
        return found

    monkeypatch.setattr(b.storage, "get", a_writes_after_the_read)
    assert ReflectionPipeline(b).propose_synapse(Principal.AI_AGENT, nid, target) is None
    assert _fresh(a, nid)["relations"] == other


def test_changes_to_different_fields_are_both_kept(pair):
    a, b, nid = pair
    b.storage.get(nid)
    a.update(Principal.AI_AGENT, nid, {"content": "new text"})
    b.update(Principal.AI_AGENT, nid, {"confidence": "low"})
    final = _fresh(a, nid)
    assert (final["content"], final["confidence"]) == ("new text", "low")


def test_expected_refuses_even_when_this_process_already_saw_the_new_text(pair):
    """The cache-based check cannot see a caller that read first and let the cache refresh later."""
    a, b, nid = pair
    old = b.storage.get(nid)["content"]
    a.update(Principal.AI_AGENT, nid, {"content": "start\nfrom a"})
    b.storage.get(nid)  # e.g. a search in between
    with pytest.raises(ValueError, match="changed since it was read"):
        b.update(Principal.AI_AGENT, nid, {"content": old + "\nfrom b"}, expected={"content": old})
    assert _fresh(a, nid)["content"] == "start\nfrom a"


def test_expected_that_matches_is_accepted(pair):
    a, _, nid = pair
    a.update(Principal.AI_AGENT, nid, {"content": "next"}, expected={"content": "start"})
    assert _fresh(a, nid)["content"] == "next"


def test_expected_works_on_the_in_memory_storage():
    ctl = MemoryController(StorageEngine())
    nid = str(uuid.uuid4())
    ctl.storage.set(nid, _note(nid))
    with pytest.raises(ValueError, match="changed since it was read"):
        ctl.update(Principal.AI_AGENT, nid, {"content": "x"}, expected={"content": "something else"})
    ctl.update(Principal.AI_AGENT, nid, {"content": "x"}, expected={"content": "start"})
    assert ctl.storage.get(nid)["content"] == "x"


def test_same_mtime_does_not_hide_another_writers_change(pair):
    """Two writes inside one clock tick used to look like one version to the cache."""
    a, b, nid = pair
    path = b.storage.id_to_path[nid]
    b.storage.get(nid)
    stamp = os.stat(path)
    a.storage.set(nid, _note(nid, "other"))  # same length as "start"
    os.utime(path, ns=(stamp.st_atime_ns, stamp.st_mtime_ns))
    assert b.storage.get(nid)["content"] == "other"


def test_a_note_created_by_another_process_is_not_overwritten_by_propose(pair):
    """b indexed the vault before the note existed; the owner may have attested it since."""
    a, b, _ = pair
    nid = str(uuid.uuid4())
    a.propose(Principal.HUMAN, _note(nid, "the owner's own words", lifecycle="REVIEW"))
    before = Path(a.storage.id_to_path[nid]).read_bytes()
    again = _note(nid, "an agent's words", lifecycle="REVIEW")
    again["provenance"] = {"source_type": "ai", "source_ref": "x"}
    with pytest.raises(ValueError, match="already exists"):
        b.propose(Principal.AI_AGENT, again)
    assert Path(a.storage.id_to_path[nid]).read_bytes() == before
    assert b.storage.get(nid)["content"] == "the owner's own words"


@pytest.mark.parametrize("change", ["another category", "file renamed"])
def test_propose_finds_an_existing_id_under_another_file_name(pair, change):
    a, b, _ = pair
    nid = str(uuid.uuid4())
    a.propose(Principal.HUMAN, _note(nid, "the owner's own words", lifecycle="REVIEW"))
    again = _note(nid, "second")
    if change == "file renamed":
        path = Path(a.storage.id_to_path[nid])
        path.rename(path.with_name("renamed by the owner.md"))
    else:
        again["category"] = "elsewhere"
    with pytest.raises(ValueError, match="already exists"):
        b.propose(Principal.HUMAN, again)
    assert _fresh(a, nid)["content"] == "the owner's own words"  # and the vault still opens


def test_a_note_cannot_take_over_the_file_of_another_note(pair):
    """File names hold 8 characters of the id; a changed category could land on somebody else's file."""
    a, _, _ = pair
    prefix = uuid.uuid4().hex[:8]
    owner, agent = (f"{prefix}-0000-4000-8000-00000000000{i}" for i in (1, 2))
    a.storage.set(owner, _note(owner, "the owner's decision", type="decision", category="mine"))
    a.storage.set(agent, _note(agent, "the agent's", type="decision", category="other"))
    with pytest.raises(ValueError, match="already holds another note"):
        a.update(Principal.AI_AGENT, agent, {"category": "mine"})
    assert _fresh(a, owner)["content"] == "the owner's decision"
    assert _fresh(a, agent)["content"] == "the agent's"


def test_a_review_record_does_not_replace_an_older_one(pair, monkeypatch):
    """Every process counted its review records from r2."""
    a, b, nid = pair
    monkeypatch.setattr(MemoryController, "_global_review_counter", 2)
    a.review(Principal.HUMAN, nid, "approve", comments="first review")
    monkeypatch.setattr(MemoryController, "_global_review_counter", 2)
    b.review(Principal.HUMAN, nid, "reject", comments="second review")
    engine = FileStorageEngine(a.storage.vault_root)
    comments = {(engine.get(i) or {}).get("review", {}).get("comments") for i in engine.id_to_path}
    assert {"first review", "second review"} <= comments


def test_a_busy_vault_refuses_the_write_after_a_bounded_wait(pair, monkeypatch):
    a, b, nid = pair
    monkeypatch.setattr(b.storage, "lock_timeout", 0.2)
    held, done = threading.Event(), threading.Event()

    def hold():
        with a.storage.write_lock():
            held.set()
            done.wait(10)

    holder = threading.Thread(target=hold)
    holder.start()
    try:
        assert held.wait(5)
        with pytest.raises(TimeoutError, match="nothing was written"):
            b.update(Principal.AI_AGENT, nid, {"content": "x"})
        assert b.storage.get(nid)["content"] == "start"  # reading never waits
    finally:
        done.set()
        holder.join()
    b.update(Principal.AI_AGENT, nid, {"content": "x"})
    assert _fresh(a, nid)["content"] == "x"


def test_waiting_threads_share_one_deadline(pair):
    """Threads of one controller used to wait for each other without a limit."""
    a, b, nid = pair
    a.storage.lock_timeout = b.storage.lock_timeout = 0.5
    held, done, waited = threading.Event(), threading.Event(), []

    def hold():
        a.storage.lock_timeout = 5
        with a.storage.write_lock():
            held.set()
            done.wait(20)

    def blocked():
        start = time.monotonic()
        with pytest.raises(TimeoutError):
            b.update(Principal.AI_AGENT, nid, {"content": "x"})
        waited.append(time.monotonic() - start)

    holder = threading.Thread(target=hold)
    holder.start()
    assert held.wait(5)
    threads = [threading.Thread(target=blocked) for _ in range(6)]
    [t.start() for t in threads]
    [t.join() for t in threads]
    done.set()
    holder.join()
    assert len(waited) == 6 and max(waited) < 1.5


def _writers(nid):
    from cognitive_core.closed_loop_learning import ClosedLoopLearner
    from cognitive_core.consolidation import Consolidator

    def withdraw(ctl):
        learner = ClosedLoopLearner(ctl.storage)
        learner.register_memory(nid)
        return lambda: learner._execute_withdrawal(nid, Principal.AI_AGENT, 0.1, "test")

    def rollback(ctl):
        record = withdraw(ctl)
        learner = record.__closure__[[c for c in record.__code__.co_freevars].index("learner")].cell_contents
        done = record()
        return lambda: learner.rollback_mutation(done.mutation_id)

    return {
        "set": lambda ctl: lambda: ctl.storage.set(nid, _note(nid, "x")),
        "delete": lambda ctl: lambda: ctl.storage.delete(nid),
        "withdraw": withdraw,
        "rollback": rollback,
        "challenge": lambda ctl: lambda: Consolidator(ctl, None).challenge(nid, {"why": "test"}),
        "resolve": lambda ctl: lambda: Consolidator(ctl, None).resolve_challenge(nid),
    }


@pytest.mark.parametrize("writer", ["set", "delete", "withdraw", "rollback", "challenge", "resolve"])
def test_every_writer_waits_for_the_vault_lock(pair, writer):
    a, b, nid = pair
    act = _writers(nid)[writer](b)
    b.storage.lock_timeout = 0.1
    before = Path(a.storage.id_to_path[nid]).read_bytes()
    held, done = threading.Event(), threading.Event()

    def hold():
        with a.storage.write_lock():
            held.set()
            done.wait(10)

    holder = threading.Thread(target=hold)
    holder.start()
    try:
        assert held.wait(5)
        with pytest.raises(TimeoutError):
            act()
        assert Path(a.storage.id_to_path[nid]).read_bytes() == before
    finally:
        done.set()
        holder.join()


@pytest.mark.parametrize("writer", ["withdraw", "rollback", "challenge", "resolve"])
def test_the_lock_is_already_held_while_a_writer_reads(pair, monkeypatch, writer):
    """Locking only the write would still let another process write between the read and the write."""
    a, b, nid = pair
    act = _writers(nid)[writer](b)
    a.storage.lock_timeout = 0.05
    real, free = b.storage.get, []

    def get(note_id):
        def try_to_write():
            try:
                with a.storage.write_lock():
                    free.append(True)
            except TimeoutError:
                free.append(False)

        other = threading.Thread(target=try_to_write)
        other.start()
        other.join()
        return real(note_id)

    monkeypatch.setattr(b.storage, "get", get)
    act()
    assert free and not any(free)


def test_the_lock_leaves_no_file_in_the_vault(pair):
    a, _, _ = pair
    root = Path(a.storage.vault_root)
    before = sorted(root.rglob("*"))
    with a.storage.write_lock():
        pass
    assert sorted(root.rglob("*")) == before


def test_the_lock_is_reentrant_and_released_after_an_error(pair):
    a, b, nid = pair
    with a.storage.write_lock():
        a.storage.set(nid, _note(nid, "inside"))
        b.storage.set(nid, _note(nid, "second engine, same thread"))
    with pytest.raises(RuntimeError):
        with a.storage.write_lock():
            raise RuntimeError("boom")
    b.update(Principal.AI_AGENT, nid, {"confidence": "low"})


def test_a_file_briefly_open_elsewhere_does_not_fail_the_write(pair, monkeypatch):
    a, _, nid = pair
    real, calls = os.replace, []

    def busy_twice(src, dst):
        calls.append(dst)
        if len(calls) <= 2:
            raise PermissionError(13, "Access is denied")
        return real(src, dst)

    monkeypatch.setattr(file_engine.os, "replace", busy_twice)
    a.update(Principal.AI_AGENT, nid, {"content": "written"})
    assert len(calls) == 3
    assert _fresh(a, nid)["content"] == "written"


def test_a_file_that_stays_locked_fails_loudly_and_leaves_nothing_behind(pair, monkeypatch):
    a, _, nid = pair
    monkeypatch.setattr(file_engine, "REPLACE_WAIT", 0.1)

    def always_busy(src, dst):
        raise PermissionError(13, "Access is denied")

    with monkeypatch.context() as patch:
        patch.setattr(file_engine.os, "replace", always_busy)
        with pytest.raises(PermissionError):
            a.update(Principal.AI_AGENT, nid, {"content": "never"})
    path = Path(a.storage.id_to_path[nid])
    assert not list(path.parent.glob(".tmp_*"))
    assert a.storage.get(nid)["content"] == "start"


def test_a_note_briefly_unreadable_is_not_reported_missing(pair, monkeypatch):
    a, b, nid = pair
    a.update(Principal.AI_AGENT, nid, {"content": "changed"})  # b must read the file again
    real, calls = open, []

    def busy_once(path, *args, **kwargs):
        if str(path) == b.storage.id_to_path[nid] and not calls:
            calls.append(path)
            raise PermissionError(13, "Access is denied")
        return real(path, *args, **kwargs)

    monkeypatch.setattr(file_engine, "open", busy_once, raising=False)
    assert b.storage.get(nid)["content"] == "changed"
    assert calls


@pytest.fixture
def legacy(pair):
    """A note in the old folders, where the file name follows the category (a note of the content tree keeps its file)."""
    a, _, _ = pair
    nid = str(uuid.uuid4())
    a.storage.set(nid, _note(nid, type="decision"))
    assert os.path.basename(a.storage.id_to_path[nid]).startswith("lost_")
    return a, nid


@pytest.mark.parametrize("operation", ["rename", "delete"])
def test_an_old_file_held_open_never_leaves_two_notes_with_one_id(legacy, monkeypatch, operation):
    a, nid = legacy
    note, old = a.storage.get(nid), a.storage.id_to_path[nid]
    monkeypatch.setattr(file_engine, "REPLACE_WAIT", 0.05)


    def held_open(real):
        def change(path, *args, **kwargs):
            if os.path.normcase(path) == os.path.normcase(old):
                raise PermissionError(13, "in use", path)
            return real(path, *args, **kwargs)
        change.__name__ = real.__name__
        return change

    for name in ("remove", "replace"):  # an open file can be neither deleted nor moved on Windows
        monkeypatch.setattr(os, name, held_open(getattr(os, name)))
    with pytest.raises(PermissionError):
        a.storage.set(nid, {**note, "category": "elsewhere"}) if operation == "rename" else a.storage.delete(nid)
    monkeypatch.undo()
    assert _fresh(a, nid)["category"] == "lost" and a.storage.get(nid)["category"] == "lost"


def test_an_old_file_briefly_held_open_is_still_removed(legacy, monkeypatch):
    a, nid = legacy
    note, old, tries = a.storage.get(nid), a.storage.id_to_path[nid], []

    def busy_twice(real):
        def change(path, *args, **kwargs):
            if os.path.normcase(path) == os.path.normcase(old) and len(tries) < 2:
                tries.append(path)
                raise PermissionError(13, "in use", path)
            return real(path, *args, **kwargs)
        return change

    for name in ("remove", "replace"):
        monkeypatch.setattr(os, name, busy_twice(getattr(os, name)))
    a.storage.set(nid, {**note, "category": "elsewhere"})
    assert len(tries) == 2
    assert not os.path.exists(old) and _fresh(a, nid)["category"] == "elsewhere"


class _Killed(BaseException):
    """Stands for the end of the process: no `except Exception` or `except OSError` may tidy up after it."""


@pytest.mark.parametrize("step", range(3))  # the last one is not reached: the rename completes
def test_a_process_killed_during_a_rename_leaves_a_vault_that_opens(legacy, monkeypatch, step):
    """Stopped before each change of a file name on disk: always exactly one file with the id, old or new."""
    a, nid = legacy
    note, done = a.storage.get(nid), []

    def stops_at(real):
        def change(*args, **kwargs):
            if len(done) >= step:
                raise _Killed
            done.append(args)
            return real(*args, **kwargs)
        return change

    for name in ("remove", "replace"):
        monkeypatch.setattr(os, name, stops_at(getattr(os, name)))
    try:
        a.storage.set(nid, {**note, "category": "elsewhere", "content": "new text"})
        killed = False
    except _Killed:
        killed = True
    monkeypatch.undo()
    assert killed == (step < 2)
    seen = _fresh(a, nid)  # raises on two files with one id
    assert (seen["category"], seen["content"]) == (
        (note["category"], note["content"]) if killed else ("elsewhere", "new text"))
    again = MemoryController(FileStorageEngine(a.storage.vault_root))
    again.storage.set(nid, {**again.storage.get(nid), "category": "third"})  # and the note can be renamed again
    assert _fresh(a, nid)["category"] == "third"


def test_a_rename_whose_second_step_fails_is_undone(legacy, monkeypatch):
    a, nid = legacy
    note, old = a.storage.get(nid), a.storage.id_to_path[nid]
    monkeypatch.setattr(file_engine, "REPLACE_WAIT", 0.05)
    replace = os.replace

    def no_new_text(source, target, *args, **kwargs):
        if os.path.basename(source).startswith(".tmp_"):
            raise PermissionError(13, "in use", target)
        return replace(source, target, *args, **kwargs)

    monkeypatch.setattr(os, "replace", no_new_text)
    with pytest.raises(PermissionError):
        a.storage.set(nid, {**note, "category": "elsewhere"})
    monkeypatch.undo()
    assert os.path.exists(old) and a.storage.id_to_path[nid] == old
    assert a.storage.get(nid)["category"] == "lost" and _fresh(a, nid)["category"] == "lost"
    assert not [f for f in os.listdir(os.path.dirname(old)) if f.startswith(".tmp_")]


def test_a_new_file_held_open_leaves_one_whole_note(legacy, monkeypatch):
    """Something opens the note right after the move: neither the rewrite nor the move back is possible."""
    a, nid = legacy
    note = a.storage.get(nid)
    monkeypatch.setattr(file_engine, "REPLACE_WAIT", 0.05)
    replace, moved = os.replace, []

    def held_open(source, target, *args, **kwargs):
        if moved:
            raise PermissionError(13, "in use", source)
        replace(source, target, *args, **kwargs)
        moved.append(target)

    monkeypatch.setattr(os, "replace", held_open)
    with pytest.raises(PermissionError):
        a.storage.set(nid, {**note, "category": "elsewhere"})
    monkeypatch.undo()
    assert a.storage.id_to_path[nid] == moved[0]
    assert a.storage.get(nid) == note and _fresh(a, nid)["category"] == "lost"
    assert not [f for f in os.listdir(os.path.dirname(moved[0])) if f.startswith(".tmp_")]
    a.storage.set(nid, {**note, "category": "elsewhere"})
    assert _fresh(a, nid)["category"] == "elsewhere"


def test_a_category_that_changes_only_in_case_keeps_the_note(legacy):
    a, nid = legacy
    a.storage.set(nid, {**a.storage.get(nid), "category": "Lost"})  # one and the same file on Windows
    assert a.storage.get(nid)["category"] == "Lost"
    assert _fresh(a, nid)["category"] == "Lost"


def test_own_new_notes_are_not_reported_as_duplicates(tmp_path):
    ctl = MemoryController(FileStorageEngine(str(make_vault(tmp_path))))
    before = ctl.storage.skip_report()["skipped_corrupt"]
    for _ in range(3):
        ctl.propose(Principal.HUMAN, _note(str(uuid.uuid4()), lifecycle="RAW"))
    assert ctl.storage.skip_report()["skipped_corrupt"] == before


def test_a_new_review_record_scans_the_vault_once(pair, monkeypatch):
    a, _, _ = pair
    monkeypatch.setattr(MemoryController, "_global_review_counter", 1)
    for n in range(1, 13):
        a.storage.set(f"r{n}", {"id": f"r{n}", "review": {}})
    walks, scan = [], FileStorageEngine._folder_files
    monkeypatch.setattr(FileStorageEngine, "_folder_files", lambda self, folder: walks.append(folder) or scan(self, folder))
    assert a._new_review_record({})["id"] == "r13"
    assert len(walks) == len(file_engine.CANONICAL_FOLDERS)


def test_a_file_repaired_after_the_index_was_built_is_seen(pair):
    a, _, _ = pair
    root, nid = a.storage.vault_root, str(uuid.uuid4())
    other = str(uuid.uuid4())
    a.storage.set(other, _note(other, category="model"))
    good = Path(a.storage.id_to_path[other]).read_text(encoding="utf-8")
    owner = Path(root) / "01_ARCHITECTURE" / "knowledge" / "owner.md"
    owner.write_text("---\nid: [broken\n---\ntext\n", encoding="utf-8")
    b = MemoryController(FileStorageEngine(root))
    report = b.storage.load_report
    assert [e["path"] for e in report["skipped"]] == ["01_ARCHITECTURE/knowledge/owner.md"]
    owner.write_text(good.replace(other, nid), encoding="utf-8")
    with pytest.raises(ValueError, match="already exists"):
        b.propose(Principal.HUMAN, _note(nid, lifecycle="RAW"))
    assert report["skipped"] == [] and report["scanned"] == report["indexed"]
    assert _fresh(b, nid) is not None  # and the vault still opens


def test_a_file_that_stays_broken_is_reported_once(pair):
    a, _, _ = pair
    (Path(a.storage.vault_root) / "01_ARCHITECTURE" / "knowledge" / "owner.md").write_text("no id here\n", encoding="utf-8")
    for _ in range(3):
        a.storage.taken("nobody", _note("nobody"))
    assert len(a.storage.load_report["skipped"]) == 1


@pytest.mark.skipif(os.name != "nt", reason="the named mutex exists only on Windows")
def test_an_interrupted_wait_does_not_keep_the_lock(pair):
    a, _, _ = pair
    lock = file_engine.lock_for(a.storage.vault_root)
    kernel = lock._processes._k

    class Interrupted:
        def __getattr__(self, name):
            return getattr(kernel, name)

        def WaitForSingleObject(self, handle, ms):  # Ctrl+C arrives when the wait has already succeeded
            kernel.WaitForSingleObject(handle, ms)
            raise KeyboardInterrupt

    lock._processes._k = Interrupted()
    try:
        with pytest.raises(KeyboardInterrupt):
            with a.storage.write_lock():
                pass
    finally:
        lock._processes._k = kernel
    probe = ("import sys; sys.path[:0] = sys.argv[2:]\n"
             "from memory_controller.storage.write_lock import lock_for\n"
             "with lock_for(sys.argv[1]).hold(1): print('free')")
    done = subprocess.run([sys.executable, "-c", probe, a.storage.vault_root, *[p for p in sys.path if p]],
                          capture_output=True, text=True, timeout=60)
    assert done.stdout.strip() == "free", done.stderr[-500:]


def test_a_lock_the_system_denies_says_that_nothing_was_written(pair, monkeypatch):
    a, _, nid = pair
    lock = file_engine.lock_for(a.storage.vault_root)

    def denied(timeout):
        raise PermissionError(5, "access denied")

    monkeypatch.setattr(lock._processes, "acquire", denied)
    with pytest.raises(PermissionError, match="nothing was written"):
        a.update(Principal.AI_AGENT, nid, {"content": "x"})
    assert _fresh(a, nid)["content"] == "start"


def test_withdrawal_rollback_keeps_what_others_changed_since(pair):
    from cognitive_core.closed_loop_learning import ClosedLoopLearner

    a, b, nid = pair
    engine = ClosedLoopLearner(a.storage)
    engine.register_memory(nid)
    record = engine._execute_withdrawal(nid, Principal.AI_AGENT, 0.1, "test")
    assert _fresh(a, nid)["status"] == "withdrawn"
    changed = b.storage.get(nid)
    b.storage.set(nid, {**changed, "content": "corrected by the owner"})
    assert engine.rollback_mutation(record.mutation_id)
    final = _fresh(a, nid)
    assert final["content"] == "corrected by the owner"
    assert "status" not in final and "withdrawn_at" not in final
    assert (final["confidence"], final["verification"]) == ("high", "unverified")


@pytest.mark.parametrize("processes", [2, 4])
def test_real_processes_lose_nothing(processes):
    probe = REPO / "30_SCRIPTS" / "verification" / "lost_update_probe.py"
    run = subprocess.run([sys.executable, str(probe), "--processes", str(processes), "--updates", "15"],
                         capture_output=True, text=True, timeout=400)
    assert run.returncode == 0, run.stdout + run.stderr
