"""A note the pack builder would reject at egress must not take a page slot.

Such notes pass the lifecycle floor and rank at the top; the builder then drops
them for having no provenance, and the page used to come back short or empty while
showable notes stood just below the cut. The rule is now applied before the cut,
with the true reason in the trace (it used to say BUDGET_EXCEEDED).
"""
from __future__ import annotations

import os
import sys
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "03_IMPLEMENTATION" / "packages"))
os.environ.setdefault("MEMORY_CONTROLLER_HMAC_SECRET", "x" * 40)

from memory_controller.authorizer import Principal  # noqa: E402
from memory_controller.controller import MemoryController, lacks_provenance  # noqa: E402
from memory_controller.storage.sqlite_engine import SQLiteStorageEngine  # noqa: E402
from retrieval.vault_index import VaultIndex  # noqa: E402

QUERY = "lifecycle floor retrieval policy"
# BM25 saturates term frequency and penalises length, so the "strong" note is the short exact
# match and the "weak" one carries the terms once under sixty filler words. Among tied fused
# scores the id breaks the tie, so the eligible note is named to sort last.
STRONG = "lifecycle floor retrieval policy"
WEAK = "retrieval policy " + " ".join(f"filler{i}" for i in range(60))


def note(nid: str, lifecycle: str, verification: str, content: str, provenance=None) -> dict:
    n = {
        "id": nid, "type": "knowledge", "category": "egress-test", "tags": [],
        "created": "2026-10-10", "updated": "2026-10-10", "lifecycle": lifecycle,
        "verification": verification, "confidence": "high", "relations": [], "content": content,
    }
    if provenance is not None:
        n["provenance"] = provenance
    return n


def controller_with(notes):
    storage = SQLiteStorageEngine(":memory:")
    for n in notes:
        storage.set(n["id"], n)  # straight into storage: propose() would (rightly) refuse a note without provenance
    return MemoryController(storage=storage, index=VaultIndex([]), enable_graph_expansion=False)


def decisions(pack: dict) -> dict:
    return (pack.get("retrieval_trace") or {}).get("decisions") or {}


# --- the page --------------------------------------------------------------------

def test_provenance_less_notes_no_longer_empty_the_page():
    """The R3-004 shape: the eight best-matching notes have no provenance; the one weaker note does."""
    notes = [note(f"review-{i}", "REVIEW", "verified", STRONG) for i in range(8)]
    notes.append(note("zz-active", "ACTIVE", "verified", WEAK, {"source_type": "execution", "source_ref": "this test"}))
    ctrl = controller_with(notes)
    pack = ctrl.search(Principal.AI_AGENT, QUERY, page_size=5)

    fused = [e["id"] for e in pack["candidate_trace"]["fused_ranking"]]
    assert fused[-1] == "zz-active" and fused[:5] == [f"review-{i}" for i in range(5)], (
        f"the fixture must rank the showable note outside the page, or this proves nothing: {fused}")
    # On the unfixed controller this exact fixture returns [].
    ids = [r.get("id") for r in pack["results"]]
    assert ids == ["zz-active"], f"the one showable note must be on the page; got {ids}"

    trace = pack["candidate_trace"]
    assert len(trace["provenance_missing_ids"]) == 8
    reasons = {nid: d.get("reason_code") for nid, d in decisions(pack).items() if nid.startswith("review-")}
    assert set(reasons.values()) == {"PROVENANCE_MISSING"}, reasons
    assert "BUDGET_EXCEEDED" not in {d.get("reason_code") for d in decisions(pack).values()}, \
        "the old mislabel must be gone: nothing here exceeded any budget"


def test_the_gate_does_not_hide_review_notes_the_agent_may_see():
    """Counter-test: with provenance present, the same REVIEW notes are returned (quarantined, not dropped)."""
    prov = {"source_type": "official", "source_ref": "statute"}
    notes = [note(f"review-{i}", "REVIEW", "verified", STRONG, prov) for i in range(5)]
    notes.append(note("active-ok", "ACTIVE", "verified", WEAK, prov))
    ctrl = controller_with(notes)
    pack = ctrl.search(Principal.AI_AGENT, QUERY, page_size=5)
    ids = {r.get("id") for r in pack["results"]}
    assert len(ids) == 5 and any(i.startswith("review-") for i in ids), ids
    assert pack["candidate_trace"]["provenance_missing_ids"] == []


def test_the_owner_is_gated_by_the_same_provenance_rule():
    """Provenance is required on every model-facing result, whoever asks; the owner's extra right is the quarantine view."""
    notes = [note("no-prov", "ACTIVE", "verified", STRONG)]
    ctrl = controller_with(notes)
    pack = ctrl.search(Principal.HUMAN, QUERY, page_size=5)
    assert pack["results"] == []
    assert pack["candidate_trace"]["provenance_missing_ids"] == ["no-prov"]


def test_the_pages_after_the_first_repeat_nothing_and_skip_nothing():
    prov = {"source_type": "execution", "source_ref": "t"}
    notes = [note(f"a-{i}", "REVIEW", "verified", STRONG) for i in range(4)]
    notes += [note(f"n-{i}", "ACTIVE", "verified", STRONG, prov) for i in range(8)]
    ctrl = controller_with(notes)
    first = ctrl.search(Principal.AI_AGENT, QUERY, page_size=5)
    second = ctrl.search(Principal.AI_AGENT, QUERY, page_size=5, page_token=first["next_page_token"])
    ids = [[r["id"] for r in page["results"]] for page in (first, second)]
    assert [len(x) for x in ids] == [5, 3], ids
    assert sorted(ids[0] + ids[1]) == [f"n-{i}" for i in range(8)], ids
    assert not second.get("next_page_token")


PROVENANCES = [{}, {"provenance": None}, {"provenance": "text"}, {"provenance": []}, {"provenance": {}},
               {"provenance": {"source_type": "x", "source_ref": "y"}}, {"source_ref": "doc-1"}, {"source_ref": ""}]
STATUSES = [None, "", "verified", "VERIFIED_SOURCE", "unverified", "inferred", 5, {"status": "safe"}, {"status": None}, {}]


def test_the_rule_agrees_with_the_pack_builder_itself():
    """The rule is written twice; this fails as soon as one of the two is changed alone."""
    differ = []
    for extra in PROVENANCES:
        for status in STATUSES:
            item = {"id": "a", "type": "knowledge", "lifecycle": "ACTIVE", "verification": status, **extra}
            pack = controller_with([]).pack_builder.build(
                request_id="t", agent_id="ai_agent", budget={}, results=[dict(item)], disclosure_level="metadata",
                minimal_provenance=None, next_page_token=None, audit_ref=None, allow_unverified=True)
            if lacks_provenance(item) == bool(pack["results"]):
                differ.append((extra, status))
    assert not differ, differ


@pytest.mark.parametrize("level", ["metadata", "snippet", "full"])
@pytest.mark.parametrize("principal", list(Principal))
def test_no_caller_and_no_level_gets_a_short_page_while_showable_notes_remain(principal, level):
    """Every rejection that depends on the note alone is settled before the cut, for every caller allowed to search."""
    prov = {"source_type": "execution", "source_ref": "t"}
    notes = [note(f"a-{i}", "ACTIVE", "verified", STRONG) for i in range(6)]
    notes += [note(f"b-{i}", "ACTIVE", "unverified", STRONG, prov) for i in range(6)]
    notes += [note(f"n-{i}", "ACTIVE", "verified", STRONG, prov) for i in range(6)]
    ctrl = controller_with(notes)
    ctrl.default_disclosure = level
    try:
        pack = ctrl.search(principal, QUERY, page_size=5)
    except PermissionError:
        pytest.skip("this caller may not search")
    ids = [r["id"] for r in pack["results"]]
    assert len(ids) == 5 and not any(i.startswith("a-") for i in ids), ids
