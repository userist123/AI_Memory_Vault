"""Equal scores share a rank, one order for ties on the whole path, and no empty answer from an inferred type.

A signal that matches nothing (the entity overlap is 0 for most notes) used to be ranked by note id
and fused with weight 0.8, so a random order decided which of the word matches were served.
"""
import pytest

from memory_controller.controller import Lifecycle, MemoryController, Principal, StorageEngine
from retrieval.context.candidate_generation import generate_candidates


@pytest.fixture(autouse=True)
def _hmac_secret(monkeypatch):
    monkeypatch.setenv("MEMORY_CONTROLLER_HMAC_SECRET", "test_secret_ties")


def _note(note_id, content, lifecycle=Lifecycle.ACTIVE.value, note_type="knowledge"):
    return {
        "id": note_id, "type": note_type, "lifecycle": lifecycle, "category": "test", "tags": [],
        "created": "2026-01-01", "updated": "2026-01-01",
        "provenance": {"source_type": "user", "source_ref": "unit"},
        "confidence": "medium", "verification": "verified", "relations": [], "content": content,
    }


def _controller(notes, **kw):
    storage = StorageEngine()
    for note in notes:
        storage.set(note["id"], note)
    return MemoryController(storage, **kw)


def _fused(notes, query):
    _, trace = generate_candidates(query, notes, len(notes))
    return {e["id"]: e["fused_score"] for e in trace.fused_ranking}


def test_notes_that_tie_in_every_signal_tie_in_the_fused_score():
    scores = _fused([_note(i, "gardening tips for a wet spring") for i in ("a", "m", "z")], "copper pipe")
    assert len(set(scores.values())) == 1


def test_a_note_id_does_not_change_the_score_of_a_match():
    """The same two texts under exchanged ids: the score follows the text."""
    filler = [_note(f"f{i:02d}", f"unrelated gardening text number {i}") for i in range(30)]
    strong, weak = "copper copper pipe soldering", "a pipe among many other words in the shed"
    one = _fused([_note("aaa", strong), _note("zzz", weak), *filler], "copper pipe")
    two = _fused([_note("zzz", strong), _note("aaa", weak), *filler], "copper pipe")
    assert (one["aaa"], one["zzz"]) == (two["zzz"], two["aaa"])


@pytest.mark.parametrize("ids", [("aaa", "zzz"), ("zzz", "aaa")])
def test_an_equally_good_note_is_ordered_the_same_in_the_trace_and_on_the_page(ids):
    ctl = _controller([_note(i, "the pump is primed with water") for i in ids])
    pack = ctl.search(Principal.HUMAN, "pump primed", page_size=2)
    assert [r["id"] for r in pack["results"]] == [e["id"] for e in pack["candidate_trace"]["fused_ranking"]]


def test_the_reranker_gets_the_candidates_in_the_order_of_the_trace():
    seen = []

    class Spy:
        k, model = 2, "spy"

        def score(self, query, documents):
            seen.extend(documents)
            return [0.0] * len(documents)

    ctl = _controller([_note(i, f"the pump is primed {i}") for i in ("aaa", "mmm", "zzz")])
    ctl.reranker = Spy()
    pack = ctl.search(Principal.HUMAN, "pump primed", page_size=3)
    order = [e["id"] for e in pack["candidate_trace"]["fused_ranking"]]
    assert len(seen) == 2 and [next(i for i in order if i in d) for d in seen] == order[:2]
    assert [r["id"] for r in pack["results"]] == order


def test_an_agent_gets_the_answer_when_the_inferred_type_has_no_note():
    """'errors' makes the classifier infer type=error; the only note on the subject is knowledge."""
    ctl = _controller([_note("n1", "pump errors come from a dry inlet"), _note("n2", "gardening in spring")])
    pack = ctl.search(Principal.AI_AGENT, "pump errors", page_size=5)
    assert "n1" in [r["id"] for r in pack["results"]]


def test_the_softer_type_filter_does_not_open_the_archive_to_an_agent():
    notes = [_note(f"n{i}", "pump errors come from a dry inlet", lifecycle=lc.value, note_type="error")
             for i, lc in enumerate(Lifecycle)]
    ctl = _controller(notes)
    served = {r["id"] for r in ctl.search(Principal.AI_AGENT, "pump errors archived history", page_size=20)["results"]}
    from memory_controller.controller import AGENT_LIFECYCLE_FLOOR
    floor = {getattr(x, "value", x) for x in AGENT_LIFECYCLE_FLOOR}
    allowed = {n["id"] for n in notes if n["lifecycle"] in floor}
    assert served and served <= allowed


def test_an_explicit_type_stays_a_hard_filter_for_an_agent():
    ctl = _controller([_note("n1", "pump errors come from a dry inlet")])
    assert ctl.search(Principal.AI_AGENT, "pump errors", page_size=5, types=["error"])["results"] == []


def test_a_repeated_agent_question_gets_the_same_page():
    """The cache kept the head of the list after the inferred type was moved first; the page is sorted by score."""
    from memory_controller.controller import load_agent_budget
    extra = load_agent_budget("ai_agent").max_notes + 5
    notes = [_note(f"k{i:02d}", f"pump inlet dry copper valve text {i}") for i in range(6)]
    notes += [_note(f"e{i:02d}", f"unrelated words about gardens {i}", note_type="error") for i in range(extra)]
    ctl = _controller(notes)
    first, second = (ctl.search(Principal.AI_AGENT, "errors of the pump inlet dry copper valve", page_size=5)
                     for _ in range(2))
    assert second["candidate_trace"]["source"] == "cache"
    assert [r["id"] for r in second["results"]] == [r["id"] for r in first["results"]]


def test_the_trace_records_the_rank_that_made_the_score():
    from retrieval.context.candidate_generation import BM25_WEIGHT, ENTITY_WEIGHT, RRF_K
    _, trace = generate_candidates("copper pipe", [_note(i, "gardening tips") for i in ("a", "m", "z")], 3)
    for entry in trace.fused_ranking:
        ranks = entry["signals"]
        expected = BM25_WEIGHT / (RRF_K + ranks["bm25"]) + ENTITY_WEIGHT / (RRF_K + ranks["entity"])
        assert entry["fused_score"] == pytest.approx(expected, abs=1e-6)
