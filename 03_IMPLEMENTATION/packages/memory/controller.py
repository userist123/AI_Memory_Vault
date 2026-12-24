# controller.py
"""Full Memory Controller implementation with authorizer, validation, provenance, cache, audit logging.
"""
import enum
from typing import Any, Dict, Optional, List
import os
import json
from datetime import datetime, timezone, timedelta

# Core imports
import hashlib
import threading
import time
from .authorizer import Authorizer, DefaultAuthorizer, Principal, Operation
from .validation.schema import validate_frontmatter
from .validation.provenance import validate_provenance
from .validation.supersession import SupersessionEnforcer

# Canonical lifecycle authority -- the single source of truth for every
# lifecycle transition in the runtime. See lifecycle/policy.py.
from . import policy as lifecycle_policy
from .audit.logger import audit_event, error_details
from .cache import Cache
from .storage.write_lock import write_lock_of

# Security utilities
from .security import sanitize_query, check_path_traversal, detect_cache_poisoning, check_query_size
from .security.pagination_token import PaginationToken, MissingHMACSecretError, InvalidPaginationTokenError

# Context components
from .context.query_classifier import QueryClassifier
from .context.retrieval import RetrievalEngine
from .context.candidate_generation import generate_candidates
from .context.relevance_scoring import RelevanceScorer
from .context.progressive_disclosure import ProgressiveDisclosure
from .context.budget import ContextBudget, load_agent_budget, BudgetExceededError
from .context.pack_builder import ContextPackBuilder
from .data_router import MemoryDataRouter
from .financial_search import MultiLayeredFinancialSearchEngine, FinancialEntityResolver
from .planning import Planner, ActivePlan
from .plan_complexity_analyzer import PlanComplexityAnalyzer, PlanComplexity, ExecutionMode
from .council_budget_controller import CouncilBudgetController, CouncilTier, CouncilBudgetDecision
import uuid
from observability.retrieval_trace import (
    RetrievalTrace,
    RetrievalTraceCollector,
    SafeTraceCollectorProxy,
    TraceEvent,
    ExclusionReason,
    InclusionReason,
    SCHEMA_VERSION,
)

class StorageEngine:
    def __init__(self):
        self.store: Dict[str, Dict[str, Any]] = {}
    def get(self, note_id: str) -> Optional[Dict[str, Any]]:
        return self.store.get(note_id)
    def set(self, note_id: str, data: Dict[str, Any]) -> None:
        self.store[note_id] = data.copy()
    def delete(self, note_id: str) -> None:
        self.store.pop(note_id, None)
    def query(self, intent: str, lifecycle: List[str] = None, types: List[str] = None) -> List[Dict[str, Any]]:
        """Return notes filtered by lifecycle and type, excluding RAW notes.

        The `intent` argument is currently unused but kept for future extensibility.
        """
        results = list(self.store.values())
        # Exclude RAW notes from normal queries
        results = [n for n in results if n.get('lifecycle') != Lifecycle.RAW.value]
        if lifecycle:
            results = [n for n in results if n.get('lifecycle') in lifecycle]
        if types:
            results = [n for n in results if n.get('type') in types]
        return results

    def all_notes(self) -> List[Dict[str, Any]]:
        """Return graph-readable notes through the storage abstraction."""
        return [n.copy() for n in self.store.values()
                if n.get('lifecycle') != Lifecycle.RAW.value]

class Lifecycle(str, enum.Enum):
    RAW = "RAW"
    CLASSIFIED = "CLASSIFIED"
    NORMALIZED = "NORMALIZED"
    REVIEW = "REVIEW"
    VERIFIED = "VERIFIED"
    ACTIVE = "ACTIVE"
    RECONSOLIDATING = "RECONSOLIDATING"
    SUPERSEDED = "SUPERSEDED"
    ARCHIVED = "ARCHIVED"

#: What an AI agent sees when it asks for no lifecycle in particular. ARCHIVED
#: notes and notes with no lifecycle at all are excluded: they are the vault's
#: history and its unclassified backlog, not what it stands behind.
AGENT_LIFECYCLE_FLOOR = (Lifecycle.ACTIVE, Lifecycle.REVIEW)

_ALLOWED_PROVENANCE_SOURCE_TYPES = {
    Principal.AI_AGENT: {"execution", "ai", "inference", "unknown"},
    Principal.HUMAN: {"user", "official", "execution", "experience", "inference", "import", "unknown"},
    Principal.ADMIN: {"user", "official", "execution", "experience", "ai", "inference", "import", "unknown"},
}

_PERMITTED_CREATION_LIFECYCLES = {
    Lifecycle.RAW.value,
    Lifecycle.CLASSIFIED.value,
    Lifecycle.NORMALIZED.value,
    Lifecycle.REVIEW.value,
}

#: Optional override for how many NEW nodes a query may gain from expansion.
#:
#: `None` keeps the shipped contract: total candidates capped at
#: min(2*seeds, 20), asserted by test_graph_expansion.py as a context-budget
#: guarantee. That contract is now unreachable in production — r004 raised the
#: lexical candidate limit to 200, so min(400, 20) - 200 is negative and every
#: query expands exactly nothing while reporting "ok". Two independently
#: correct changes cancelling each other.
#:
#: Resolving that is an owner decision between two real constraints, not a
#: constant to flip in passing, so the default is unchanged and the override
#: exists for measurement.
GRAPH_EXPANSION_BUDGET = None


class GraphExpansionDegraded(RuntimeError):
    """Graph expansion was requested but did not actually run.

    `search()` degrades gracefully by design: a missing store, an empty graph
    or a traversal error leaves a status in the trace and returns the
    unexpanded ranking. That is right for production and wrong for an
    experiment, where it makes the graph-on arm silently identical to
    graph-off and turns "no significant difference" into a statement about
    nothing. Pass `strict_graph_expansion=True` to make it fail loudly.
    """


# r024 WP-1 Phase B — ranking arms over the graph-off path.
#
# Phase A (07_EVALUATION/r024_wp1_ranking/PHASE_A_ATTRIBUTION.md) found 100%
# of held-out losses were `ranked_out`: candidate_generation.py's fused_score
# (BM25 + entity RRF) is computed and recorded in the trace, then never read
# again -- RelevanceScorer re-scores from scratch with a formula that is 50%
# `confidence`, an epistemic metadata field carrying no relation to the
# query. Each arm changes exactly one thing about how the already-computed
# signals are combined into a ranking key; none recomputes overlap or
# confidence a second time (see RelevanceScorer.score_components()), and none
# removes confidence from the returned note or the trace -- only from the
# sort key.
RANKING_ARM_BASELINE = "baseline"          # production default: unchanged
RANKING_ARM_FUSED_SCORE = "fused_score"    # A1: rank by fused_score, not RelevanceScorer
RANKING_ARM_NO_CONFIDENCE = "no_confidence"          # A2: overlap_ratio only
RANKING_ARM_CONFIDENCE_TIEBREAK = "confidence_tiebreak"  # A3: confidence breaks ties only
RANKING_ARM_FUSED_PLUS_TIEBREAK = "fused_plus_tiebreak"  # A4: A1 + confidence as tie-break
RANKING_ARMS = frozenset({
    RANKING_ARM_BASELINE,
    RANKING_ARM_FUSED_SCORE,
    RANKING_ARM_NO_CONFIDENCE,
    RANKING_ARM_CONFIDENCE_TIEBREAK,
    RANKING_ARM_FUSED_PLUS_TIEBREAK,
})


def _ranking_key_fn(arm, initial_score_map, fused_score_map, components_map):
    """Returns a sort key function for `sorted(notes, key=..., reverse=True)`.

    Every key ends in the note id so ties break deterministically and
    identically across arms -- only the leading component(s) differ, which
    is what "two arms identical in everything but the variable under test"
    requires.
    """
    if arm == RANKING_ARM_FUSED_SCORE:
        return lambda n: (fused_score_map.get(n.get('id'), 0.0), n.get('id', ''))
    if arm == RANKING_ARM_NO_CONFIDENCE:
        return lambda n: (
            components_map.get(n.get('id'), {}).get('overlap_ratio', 0.0),
            n.get('id', ''),
        )
    if arm == RANKING_ARM_CONFIDENCE_TIEBREAK:
        return lambda n: (
            components_map.get(n.get('id'), {}).get('overlap_ratio', 0.0),
            components_map.get(n.get('id'), {}).get('confidence', 0.0),
            n.get('id', ''),
        )
    if arm == RANKING_ARM_FUSED_PLUS_TIEBREAK:
        return lambda n: (
            fused_score_map.get(n.get('id'), 0.0),
            components_map.get(n.get('id'), {}).get('confidence', 0.0),
            n.get('id', ''),
        )
    # RANKING_ARM_BASELINE or anything unrecognized: the production default,
    # byte-for-byte the pre-r024 sort key.
    return lambda n: (initial_score_map.get(n.get('id'), 0), n.get('id', ''))


MAX_NOTE_CONTENT = 20_000

#: A-05: the ontology slot notes (01_ARCHITECTURE/ontology/slots/, ids `slot-NN-name`,
#: `type: ontology_definition`) are written only by the manifest-gated ingestion scripts.
ONTOLOGY_SLOT_ID_PREFIX = "slot-"
ONTOLOGY_SLOT_TYPE = "ontology_definition"
ONTOLOGY_SLOT_WRITERS = (
    "30_SCRIPTS/ingestion/merge_candidate_concepts.py",
    "30_SCRIPTS/ingestion/promote_candidate_concept.py",
    "30_SCRIPTS/ingestion/purge_rejected_rows.py",
    "30_SCRIPTS/ingestion/apply_row_disposition.py",
    "30_SCRIPTS/ingestion/promote_verified_batch.py",  # slot rewrite only behind --update-slots
)


def _is_ontology_slot(note_id: Any, note: Optional[Dict[str, Any]] = None) -> bool:
    if isinstance(note_id, str) and note_id.startswith(ONTOLOGY_SLOT_ID_PREFIX):
        return True
    return isinstance(note, dict) and note.get("type") == ONTOLOGY_SLOT_TYPE


class NoteChangedError(ValueError):
    """The note is no longer what the caller read; nothing was written. Read it again, then retry."""


class MemoryController:
    _global_review_counter = 2
    def __init__(
        self,
        storage: StorageEngine,
        authorizer: Authorizer = None,
        index: Optional[Any] = None,
        enable_graph_expansion: bool = False,
        synapse_store: Optional[Any] = None,
        strict_graph_expansion: bool = False,
        graph_expansion_budget: Optional[int] = None,
        ranking_arm: Optional[str] = None,
        classifier_filter_arm: Optional[str] = None,
        enable_spreading_activation: bool = False,
        enable_cognitive_core: bool = False,
        enable_working_memory: bool = False,
        enable_global_workspace: bool = False,
        enable_reasoning: bool = False,
        enable_executive: bool = False,
        reranker: Any = None,
    ):
        self.storage = storage
        #: Cross-encoder reranker (retrieval/reranker.py). None = OFF, the
        #: production default; controller_factory sets it only when
        #: AI_MEMORY_VAULT_RERANKER_URL is configured.
        self.reranker = reranker
        self.authorizer = authorizer or DefaultAuthorizer()
        self.cache = Cache()
        self.supersession_enforcer = SupersessionEnforcer(self.storage)
        self._thread_lock = threading.RLock()
        # Initialize pipeline components
        self.query_classifier = QueryClassifier()
        self.retrieval_engine = RetrievalEngine(storage, cache=self.cache)
        self.scorer = RelevanceScorer()
        self.pack_builder = ContextPackBuilder()
        self.data_router = MemoryDataRouter()
        self.financial_search_engine = MultiLayeredFinancialSearchEngine(self.storage)
        self.data_router.register("read", self._read_impl)
        self.data_router.register("cognitive_read", self._cognitive_read_impl)
        self.data_router.register("search", self._search_impl)
        self.planner = Planner()
        self.complexity_analyzer = PlanComplexityAnalyzer()
        self.council_budget = CouncilBudgetController()
        self.enable_cognitive_core = bool(enable_cognitive_core)
        self.enable_working_memory = bool(enable_working_memory)
        self.enable_global_workspace = bool(enable_global_workspace)
        self.enable_reasoning = bool(enable_reasoning)
        self.enable_executive = bool(enable_executive)
        self.working_memory: Optional["WorkingMemory"] = None
        self.global_workspace: Optional["GlobalWorkspace"] = None
        self.reasoning_engine: Optional["ReasoningEngine"] = None
        self.executive: Optional["Executive"] = None
        self._in_reasoning_synthesize = False
        self._in_executive_loop = False
        # Counter for generating review note IDs (r2, r3, ...)
        self._review_counter = 2
        # Graph expansion configuration (r009)
        self.index = index
        self.enable_graph_expansion = bool(enable_graph_expansion)
        self.enable_spreading_activation = bool(enable_spreading_activation)
        #: When true, a degraded expansion raises instead of falling back to
        #: the unexpanded ranking. Off in production, mandatory for any
        #: measurement that compares a graph arm against a baseline.
        self.strict_graph_expansion = bool(strict_graph_expansion)
        self.graph_expansion_budget = graph_expansion_budget
        self.synapse_store = synapse_store
        if self.synapse_store is None and self.index is not None:
            try:
                from graph.synapse_store import SynapseStore
                self.synapse_store = SynapseStore.from_index(self.index)
            except Exception:
                self.synapse_store = None
        #: r024 WP-1 Phase B ranking arm (None/'baseline' = production
        #: default, unchanged). See RANKING_ARMS and _ranking_key() below.
        #: Off by default, per the brief's requirement that every Phase B
        #: change stays behind a flag until measurement justifies flipping
        #: it -- this constructor default and search()'s per-call default
        #: are the flag. Only affects the graph-OFF ranking branch; graph
        #: expansion's own scoring (lines ~563, ~575) is untouched, per
        #: "do not touch graph expansion. It is measured and off."
        self.ranking_arm = ranking_arm
        #: r025 WP-9 Phase B classifier-filter arm (None/'hard' = production
        #: default, unchanged: the classifier's inferred lifecycle/type
        #: filters are applied as hard exclusions in storage.query(), same
        #: as every explicit caller-supplied filter). Off by default, per
        #: requirement 3. See CLASSIFIER_FILTER_ARMS and RetrievalEngine.retrieve().
        self.classifier_filter_arm = classifier_filter_arm

    def _rerank_fused(self, query: str, notes: List[Dict[str, Any]], fused_score_map: Dict[str, float],
                      candidate_trace: Dict[str, Any]) -> Dict[str, float]:
        """Reorder the top-K candidates by the cross-encoder; fail closed to fused order.

        Only ``notes`` (already gated by storage.query and the classifier arm)
        are sent or reordered, so no note can enter that production would not
        have ranked. The top K by the production key (fused_score, id) get
        scores ``RERANK_SCORE_BASE - position``; every other note keeps its
        fused score (< 1), so it stays below and in production order.
        """
        from retrieval.reranker import DEFAULT_RERANK_K, RERANK_SCORE_BASE, rerank_text, validate_scores
        k = int(getattr(self.reranker, 'k', DEFAULT_RERANK_K) or DEFAULT_RERANK_K)
        by_id = {n.get('id'): n for n in notes if n.get('id')}
        top_ids = sorted(by_id, key=lambda i: (fused_score_map.get(i, 0.0), i), reverse=True)[:k]
        info: Dict[str, Any] = {'k': k, 'candidates': len(top_ids)}
        if not top_ids:
            info['status'] = 'no_candidates'
            candidate_trace['reranker'] = info
            return fused_score_map
        started = time.perf_counter()
        try:
            scores = validate_scores(
                self.reranker.score(query, [rerank_text(by_id[i]) for i in top_ids]), len(top_ids))
        except Exception as exc:  # noqa: BLE001 - any reranker failure keeps the measured production order
            info.update(status='error', error=type(exc).__name__,
                        ms=round((time.perf_counter() - started) * 1000.0, 1))
            candidate_trace['reranker'] = info
            return fused_score_map
        order = sorted(range(len(top_ids)), key=lambda j: (-scores[j], j))
        reranked = dict(fused_score_map)
        for pos, j in enumerate(order):
            reranked[top_ids[j]] = RERANK_SCORE_BASE - pos
        # The reranker's own scores, so a tool that displays a score shows one that
        # agrees with the served order (memory_access.search).
        info['scores'] = {top_ids[j]: round(scores[j], 6) for j in order}
        info.update(status='ok', model=str(getattr(self.reranker, 'model', 'unknown')),
                    ms=round((time.perf_counter() - started) * 1000.0, 1),
                    moved=sum(1 for pos, j in enumerate(order) if j != pos))
        candidate_trace['reranker'] = info
        return reranked

    # The cognitive-core classes are imported where they are built, not at module level:
    # `executive`, `reasoning`, `recall`, ... import this module at their top, so any
    # module-level import of them here is a cycle that breaks whenever one of them is
    # imported first (`20_TESTS/test_cognitive_core_import_order.py`).
    def _get_working_memory(self, capacity: int = 10) -> "WorkingMemory":
        if self.working_memory is None:
            from cognitive_core.working_memory import WorkingMemory
            self.working_memory = WorkingMemory(capacity=capacity)
        return self.working_memory

    def _get_global_workspace(self, max_slots: int = 5) -> "GlobalWorkspace":
        if self.global_workspace is None:
            from cognitive_core.global_workspace import GlobalWorkspace
            self.global_workspace = GlobalWorkspace(max_slots=max_slots)
        return self.global_workspace

    def _get_reasoning_engine(self) -> "ReasoningEngine":
        if self.reasoning_engine is None:
            from cognitive_core.reasoning import ReasoningEngine
            self.reasoning_engine = ReasoningEngine(self)
        return self.reasoning_engine

    def _get_executive(self) -> "Executive":
        if self.executive is None:
            from cognitive_core.executive import Executive
            self.executive = Executive(self)
        return self.executive

    def _is_hub_node(self, node_id: str) -> bool:
        """Return True if node degree > 10 (hub cap constraint)."""
        if not self.synapse_store or not node_id:
            return False
        out_edges = self.synapse_store.neighbors(node_id)
        if len(out_edges) > 10:
            return True
        out_neighbors = {s.target_id for s in out_edges}
        in_neighbors = {s.source_id for s in self.synapse_store.all() if s.target_id == node_id}
        return len(out_neighbors | in_neighbors) > 10

    def _refuse_ontology_slot(self, operation: str, note_id: Any,
                              *notes: Optional[Dict[str, Any]]) -> None:
        """A-05 (Option A of CONTROLLER_SLOT_PATH.md): no principal may archive, supersede,
        update, propose, attest, review or promote an ontology slot through the controller, nor
        reconsolidate it through `learning.consolidation.Consolidator`. Reads are untouched.

        A slot is a note whose id starts with ``slot-`` or whose ``type`` is
        ``ontology_definition``; `notes` are the stored note and/or the incoming data,
        so neither a uuid id nor a changed type gets round the rule.
        """
        candidates = [n for n in notes if isinstance(n, dict)] or [None]
        if any(_is_ontology_slot(note_id, n) for n in candidates):
            raise PermissionError(
                f"{operation} refused on ontology slot '{note_id}': the controller never writes "
                "an ontology slot, for any principal. Slots are changed only by the "
                "manifest-gated script writers: " + ", ".join(ONTOLOGY_SLOT_WRITERS)
            )

    def storage_diagnostics(self) -> Dict[str, Any]:
        """Read-only copy of the storage engine's index load report (D-01).

        ``{"scanned", "indexed", "skipped": [{"path", "reason", "exception"}]}``;
        engines without a load report (the in-memory StorageEngine) report nothing
        skipped. No note content is ever included.
        """
        report = getattr(self.storage, "load_report", None)
        if not isinstance(report, dict):
            n = len(getattr(self.storage, "store", {}) or {})
            return {"scanned": n, "indexed": n, "skipped": []}
        return {
            "scanned": report.get("scanned", 0),
            "indexed": report.get("indexed", 0),
            "skipped": [dict(s) for s in report.get("skipped", [])],
        }

    def _check_auth(self, principal: Principal, operation: Operation) -> None:
        if not self.authorizer.is_allowed(principal, operation):
            raise PermissionError(f"{principal.value} not allowed to perform {operation.value}")
    def query(self, principal: Principal, lifecycles: Optional[List[Lifecycle]] = None, types: Optional[List[str]] = None) -> List[Dict[str, Any]]:
        self._check_auth(principal, Operation.READ)
        results = list(self.storage.store.values())
        if lifecycles:
            results = [n for n in results if n.get('lifecycle') in lifecycles]
        if types:
            results = [n for n in results if n.get('type') in types]
        return results

    def _validate_note(self, note: Dict[str, Any]) -> None:
        content = note.get("content")
        if isinstance(content, str) and len(content) > MAX_NOTE_CONTENT:
            raise ValueError(f"maximum note content is {MAX_NOTE_CONTENT} characters")
        validation_note = {k: v for k, v in note.items() if k != "content"}
        validate_frontmatter(validation_note)
        # Only validate provenance if present to allow notes without provenance in tests
        validate_provenance(validation_note['provenance'])
        # Transition validation
        old_note = self.storage.get(note.get('id', ''))
        if old_note:
            old_lifecycle = Lifecycle(old_note.get('lifecycle'))
            new_lifecycle = Lifecycle(note.get('lifecycle'))
            if old_lifecycle != new_lifecycle:
                # Structural rewrite of the lifecycle field with no owning
                # operation. The transition table lives in the canonical
                # authority (lifecycle/policy.py), never here.
                _structural = lifecycle_policy.evaluate(
                    lifecycle_policy.TransitionRequest(
                        mutation=lifecycle_policy.Mutation.STRUCTURAL_REWRITE,
                        from_state=old_lifecycle,
                        to_state=new_lifecycle,
                        principal=lifecycle_policy.PrincipalRole.ADMIN,
                        verification=note.get('verification'),
                    )
                )
                if not _structural.allowed:
                    raise ValueError(_structural.reason)

    def read(self, principal: Principal, note_id: str, include_provenance: bool = False) -> Dict[str, Any]:
        return self.data_router.dispatch(
            source="read",
            principal=principal.value,
            handler_kwargs={
                "principal": principal,
                "note_id": note_id,
                "include_provenance": include_provenance,
            },
        )

    def _read_impl(self, principal: Principal, note_id: str, include_provenance: bool = False) -> Dict[str, Any]:
        try:
            self._check_auth(principal, Operation.READ)
            check_path_traversal(note_id)
            # Retrieve note (use storage directly; cache is for search results)
            note = self.storage.get(note_id)
            if not note:
                raise ValueError(f"Note {note_id} not found")
            if note.get('lifecycle') != Lifecycle.ACTIVE:
                raise ValueError("Only ACTIVE notes are readable via public API")
            # Apply progressive disclosure based on requested level (default metadata)
            budget = ContextBudget({})
            pd = ProgressiveDisclosure(budget)
            disclosure_level = 'metadata' if not hasattr(self, 'default_disclosure') else self.default_disclosure
            # Define hierarchy of disclosure levels for degradation
            hierarchy = ['full', 'sections', 'snippet', 'metadata']
            if disclosure_level not in hierarchy:
                disclosure_level = 'metadata'
            # Helper to perform disclosure based on level
            def _disclose(level):
                if level == 'metadata':
                    return pd.metadata_only([note])
                elif level == 'snippet':
                    return pd.snippet([note])
                elif level == 'sections':
                    return pd.sections([note], "")
                elif level == 'full':
                    return pd.full_document([note])
                else:
                    return pd.metadata_only([note])
    
            disclosed = _disclose(disclosure_level)
            import json
            usage = sum(len(json.dumps(item, default=str)) for item in disclosed)
            # Enforce hard budget
            budget.check_budget(usage)
            # Soft budget graceful degradation
            while usage > budget.soft_context_budget and disclosure_level != 'metadata':
                # downgrade to next lower level
                current_index = hierarchy.index(disclosure_level)
                disclosure_level = hierarchy[current_index + 1]
                disclosed = _disclose(disclosure_level)
                usage = sum(len(json.dumps(item, default=str)) for item in disclosed)
            # If still exceeds soft after reaching metadata, apply compression on content if present
            if usage > budget.soft_context_budget:
                from .context.compression import summarize_note
                compressed = []
                for item in disclosed:
                    if isinstance(item, dict) and 'content' in item:
                        item = item.copy()
                        item['content'] = summarize_note(item, max_chars=budget.soft_context_budget // 2)
                    compressed.append(item)
                disclosed = compressed
                usage = sum(len(json.dumps(item, default=str)) for item in disclosed)
            # Ensure minimal provenance retained for each result
            for res in disclosed:
                prov = note.get('provenance', {})
                res.setdefault('provenance', {})
                res['provenance'].setdefault('source_type', prov.get('source_type'))
                res['provenance'].setdefault('source_ref', prov.get('source_ref'))
            # Build context pack
            pack = self.pack_builder.build(
                request_id="read", agent_id=principal.value, budget={}, results=disclosed,
                disclosure_level=disclosure_level, minimal_provenance=None, next_page_token=None, audit_ref=None
            )
            audit_event('read', principal, note_id, success=True)
            return pack
        except Exception as e:
            audit_event('read', principal, note_id, success=False, details=error_details(e))
            raise

    # Cognitive Core retrieval — extends read() to include REVIEW notes.
    # Does NOT modify the existing read() contract (P0 preserved).
    _COGNITIVE_ELIGIBLE = {Lifecycle.ACTIVE, Lifecycle.REVIEW}

    def cognitive_read(self, principal: Principal, note_id: str) -> Dict[str, Any]:
        return self.data_router.dispatch(
            source="cognitive_read",
            principal=principal.value,
            handler_kwargs={
                "principal": principal,
                "note_id": note_id,
            },
        )

    def _cognitive_read_impl(self, principal: Principal, note_id: str) -> Dict[str, Any]:
        """Read a note for cognitive operations. Returns ACTIVE and REVIEW notes.
        REVIEW notes are tagged with _cognitive_unverified=True.
        RAW and other restricted lifecycle states are excluded.
        """
        try:
            self._check_auth(principal, Operation.READ)
            check_path_traversal(note_id)
            note = self.storage.get(note_id)
            if not note:
                raise ValueError(f"Note {note_id} not found")
            lc = note.get('lifecycle')
            if lc not in {lv.value for lv in self._COGNITIVE_ELIGIBLE}:
                raise ValueError(f"Note {note_id} not eligible for cognitive retrieval (lifecycle={lc})")
            result = note.copy()
            if lc == Lifecycle.REVIEW.value:
                result['_cognitive_unverified'] = True
            pack = self.pack_builder.build(
                request_id="cognitive_read", agent_id=principal.value, budget={},
                results=[result], disclosure_level='full',
                minimal_provenance=None, next_page_token=None, audit_ref=None,
                allow_unverified=(
                    principal in {Principal.HUMAN, Principal.ADMIN}
                    or lc == Lifecycle.ACTIVE.value
                    or (
                        principal == Principal.AI_AGENT
                        and isinstance(result.get("provenance"), dict)
                        and result.get("provenance", {}).get("source_type") == "inference"
                    )
                ),
            )
            audit_event('cognitive_read', principal, note_id, success=True)
            return pack
        except Exception as e:
            audit_event('cognitive_read', principal, note_id, success=False, details=error_details(e))
            raise

    def search(
        self,
        principal: Principal,
        query: str,
        page_size: int = 10,
        page_token: Optional[str] = None,
        lifecycles: Optional[List[Lifecycle]] = None,
        types: Optional[List[str]] = None,
        enable_graph_expansion: Optional[bool] = None,
        strict_graph_expansion: Optional[bool] = None,
        graph_expansion_budget: Optional[int] = None,
        ranking_arm: Optional[str] = None,
        classifier_filter_arm: Optional[str] = None,
        enable_spreading_activation: Optional[bool] = None,
        enable_cognitive_core: Optional[bool] = None,
        enable_working_memory: Optional[bool] = None,
        enable_global_workspace: Optional[bool] = None,
        enable_reasoning: Optional[bool] = None,
        enable_executive: Optional[bool] = None,
    ) -> Dict[str, Any]:
        return self.data_router.dispatch(
            source="search",
            principal=principal.value,
            handler_kwargs={
                "principal": principal,
                "query": query,
                "page_size": page_size,
                "page_token": page_token,
                "lifecycles": lifecycles,
                "types": types,
                "enable_graph_expansion": enable_graph_expansion,
                "strict_graph_expansion": strict_graph_expansion,
                "graph_expansion_budget": graph_expansion_budget,
                "ranking_arm": ranking_arm,
                "classifier_filter_arm": classifier_filter_arm,
                "enable_spreading_activation": enable_spreading_activation,
                "enable_cognitive_core": enable_cognitive_core,
                "enable_working_memory": enable_working_memory,
                "enable_global_workspace": enable_global_workspace,
                "enable_reasoning": enable_reasoning,
                "enable_executive": enable_executive,
            },
        )

    def _search_impl(
        self,
        principal: Principal,
        query: str,
        page_size: int = 10,
        page_token: Optional[str] = None,
        lifecycles: Optional[List[Lifecycle]] = None,
        types: Optional[List[str]] = None,
        enable_graph_expansion: Optional[bool] = None,
        strict_graph_expansion: Optional[bool] = None,
        graph_expansion_budget: Optional[int] = None,
        ranking_arm: Optional[str] = None,
        classifier_filter_arm: Optional[str] = None,
        enable_spreading_activation: Optional[bool] = None,
        enable_cognitive_core: Optional[bool] = None,
        enable_working_memory: Optional[bool] = None,
        enable_global_workspace: Optional[bool] = None,
        enable_reasoning: Optional[bool] = None,
        enable_executive: Optional[bool] = None,
    ) -> Dict[str, Any]:
        """Execute a full search pipeline and return a Context Pack."""
        target_id = "unknown_query"
        try:
            # Determine disclosure level early for token validation
            disclosure_level = getattr(self, 'default_disclosure', 'metadata')
            # Check query size (hard boundary)
            check_query_size(query)
            # Sanitize query
            sanitized = sanitize_query(query)
            # An AI agent that asks for nothing in particular gets the notes the
            # vault stands behind. Until r0xx every entry point -- the MCP
            # server, recall_cli, tool_router -- passed no lifecycle at all, so
            # an agent's search covered 569 ARCHIVED notes (including ones
            # archived precisely because their provenance did not hold up) and
            # 148 notes carrying no lifecycle. Measured on the v3 benchmark
            # before this default was added: the floor costs 1 case out of 130
            # (38 -> 37 context recall). Principal.HUMAN is unfiltered -- the
            # owner can see everything -- and an explicit `lifecycles` argument
            # always wins, so benchmarks and migrations are unaffected.
            if lifecycles is None and principal == Principal.AI_AGENT:
                lifecycles = list(AGENT_LIFECYCLE_FLOOR)
                agent_floor_applied = True
            else:
                agent_floor_applied = False

            # Compute fingerprint of current sanitized query
            query_fp = hashlib.sha256(sanitized.encode()).hexdigest()
            target_id = query_fp
            # Load budget for this agent
            budget = load_agent_budget(principal.value)
            disclosure_level = getattr(self, 'default_disclosure', 'metadata')

            # Initialize versioned retrieval trace collector (OBS-001)
            trace_id = str(uuid.uuid4())
            corpus_ver = getattr(self, "corpus_version", "10224498c")
            index_ver = str(getattr(self.index, "version", len(getattr(self.index, "notes", {})))) if getattr(self, "index", None) else "unknown"
            config_ver = str(getattr(self, "ranking_arm", "1.0.0"))
            trace_collector = SafeTraceCollectorProxy(
                RetrievalTraceCollector(
                    trace_id=trace_id,
                    query_hash=query_fp,
                    corpus_version=corpus_ver,
                    index_version=index_ver,
                    config_version=config_ver,
                )
            )
            trace_collector.start_stage("query_validation")
            trace_collector.record_event(TraceEvent.QUERY_RECEIVED, {"fingerprint": query_fp[:16]})
            trace_collector.record_event(TraceEvent.QUERY_SANITIZED)
            trace_collector.end_stage("query_validation")

            # Cognitive Core planning & complexity analysis
            active_enable_cognitive_core = (
                enable_cognitive_core
                if enable_cognitive_core is not None
                else getattr(self, 'enable_cognitive_core', False)
            )
            if active_enable_cognitive_core:
                plan = self.planner.create_plan(sanitized, [])
                plan_complexity = self.complexity_analyzer.analyze(plan)
                council_decision = self.council_budget.decide(
                    sanitized,
                    complexity=plan_complexity.council_complexity,
                    require_review=plan_complexity.require_review,
                )
                if council_decision.tier == CouncilTier.NONE:
                    tier_max_notes = min(page_size, 3)
                    tier_tokens = 600
                    tier_bytes = 8192
                elif council_decision.tier == CouncilTier.LIGHT:
                    tier_max_notes = min(page_size, 5)
                    tier_tokens = 1200
                    tier_bytes = 16384
                elif council_decision.tier == CouncilTier.STANDARD:
                    tier_max_notes = min(page_size, 5)
                    tier_tokens = 2500
                    tier_bytes = 32768
                else:  # HIGH_RISK
                    tier_max_notes = min(page_size, 5)
                    tier_tokens = 2500
                    tier_bytes = 32768
            # Classify query. r025 WP-9: lifecycle_filters/target_types are
            # EITHER entirely the classifier's own inference OR entirely a
            # caller's explicit override (the block below replaces the list
            # wholesale, never merges) -- so one boolean per dimension fully
            # captures the distinction Phase B's arms need. RAW exclusion is
            # unconditional in storage.query() regardless of this flag and
            # is never in scope for any arm below; only the classifier's
            # OWN inferred lifecycle/type filters are ever softened.
            trace_collector.start_stage("classification")
            classified = self.query_classifier.classify(sanitized)
            classified['lifecycle_filters_source'] = 'inferred' if classified.get('lifecycle_filters') else 'none'
            classified['target_types_source'] = 'inferred' if classified.get('target_types') else 'none'
            if lifecycles is not None:
                classified['lifecycle_filters'] = [l.value if isinstance(l, Lifecycle) else l for l in lifecycles]
                classified['lifecycle_filters_source'] = 'explicit'
            if types is not None:
                classified['target_types'] = types
                classified['target_types_source'] = 'explicit'
            trace_collector.set_query_class(classified.get('intent', 'general'))
            trace_collector.end_stage("classification")

            # Handle pagination token decoding if provided
            offset = 0
            if page_token:
                payload = PaginationToken.decode(page_token)
                if payload.get('query_fp') != query_fp:
                    raise InvalidPaginationTokenError('Token query fingerprint does not match current request')
                if payload.get('agent_id') != principal.value:
                    raise InvalidPaginationTokenError('Token principal does not match current request')
                # Validate lifecycle filters binding
                token_lifecycles = payload.get('lifecycles', [])
                req_lifecycles = [l.value if isinstance(l, Lifecycle) else l for l in (lifecycles or [])]
                if token_lifecycles != req_lifecycles:
                    raise InvalidPaginationTokenError('Token lifecycle filters do not match current request')
                # Validate type filters binding
                token_types = payload.get('types', [])
                req_types = types or []
                if token_types != req_types:
                    raise InvalidPaginationTokenError('Token type filters do not match current request')
                # Validate disclosure binding
                if payload.get('disclosure') != disclosure_level:
                    raise InvalidPaginationTokenError('Token disclosure level does not match current request')
                # Validate page size binding
                if payload.get('page_size') != page_size:
                    raise InvalidPaginationTokenError('Token page size does not match current request')
                offset = payload.get('offset', 0)
            
            # Retrieval -- `sanitized` drives candidate selection (BM25 + entity
            # overlap over notes already filtered by lifecycle/type/RAW; see
            # RetrievalEngine.retrieve() / candidate_generation.py).
            trace_collector.start_stage("policy_and_retrieval")
            try:
                if hasattr(self.storage, "store") and isinstance(self.storage.store, dict):
                    all_storage_notes = list(self.storage.store.values())
                elif hasattr(self.storage, "all_notes") and callable(self.storage.all_notes):
                    all_storage_notes = self.storage.all_notes()
                else:
                    all_storage_notes = []

                allowed_lcs_set = set(classified.get("lifecycle_filters") or [])
                allowed_types_set = set(classified.get("target_types") or [])

                raw_excluded: List[str] = []
                floor_excluded: List[str] = []
                lifecycle_excluded: List[str] = []
                type_excluded: List[str] = []

                is_small_storage = len(all_storage_notes) <= 20
                allowed_lcs_norm = {str(x).upper() for x in allowed_lcs_set}
                allowed_types_norm = {str(x).lower() for x in allowed_types_set}
                floor_lcs_norm = [l.value.upper() for l in AGENT_LIFECYCLE_FLOOR]

                for snote in all_storage_notes:
                    sn_id = snote.get("id")
                    if not sn_id:
                        continue
                    sn_lc = snote.get("lifecycle")
                    sn_type = snote.get("type")

                    sn_lc_norm = str(sn_lc).upper() if sn_lc else ""
                    sn_type_norm = str(sn_type).lower() if sn_type else ""

                    if sn_lc_norm == "RAW":
                        raw_excluded.append(sn_id)
                        if is_small_storage:
                            trace_collector.record_decision(
                                sn_id, "EXCLUDED", ExclusionReason.RAW_EXCLUDED, "storage_policy",
                                {"lifecycle": sn_lc}
                            )
                    elif agent_floor_applied and sn_lc_norm not in floor_lcs_norm:
                        floor_excluded.append(sn_id)
                        if is_small_storage:
                            trace_collector.record_decision(
                                sn_id, "EXCLUDED", ExclusionReason.AGENT_LIFECYCLE_FLOOR_EXCLUDED, "storage_policy",
                                {"lifecycle": sn_lc, "floor": [l.value for l in AGENT_LIFECYCLE_FLOOR]}
                            )
                    elif allowed_lcs_norm and sn_lc_norm not in allowed_lcs_norm:
                        lifecycle_excluded.append(sn_id)
                        if is_small_storage:
                            trace_collector.record_decision(
                                sn_id, "EXCLUDED", ExclusionReason.LIFECYCLE_FILTERED, "storage_policy",
                                {"lifecycle": sn_lc, "allowed": list(allowed_lcs_set)}
                            )
                    elif allowed_types_norm and sn_type_norm not in allowed_types_norm:
                        type_excluded.append(sn_id)
                        if is_small_storage:
                            trace_collector.record_decision(
                                sn_id, "EXCLUDED", ExclusionReason.TYPE_FILTERED, "storage_policy",
                                {"type": sn_type, "allowed": list(allowed_types_set)}
                            )

                if raw_excluded:
                    trace_collector.record_bulk_exclusion(
                        ExclusionReason.RAW_EXCLUDED, "storage_policy", len(raw_excluded), raw_excluded,
                        {"lifecycle": "RAW"}
                    )
                if floor_excluded:
                    trace_collector.record_bulk_exclusion(
                        ExclusionReason.AGENT_LIFECYCLE_FLOOR_EXCLUDED, "storage_policy", len(floor_excluded), floor_excluded,
                        {"floor": [l.value for l in AGENT_LIFECYCLE_FLOOR]}
                    )
                if lifecycle_excluded:
                    trace_collector.record_bulk_exclusion(
                        ExclusionReason.LIFECYCLE_FILTERED, "storage_policy", len(lifecycle_excluded), lifecycle_excluded,
                        {"allowed": list(allowed_lcs_set)}
                    )
                if type_excluded:
                    trace_collector.record_bulk_exclusion(
                        ExclusionReason.TYPE_FILTERED, "storage_policy", len(type_excluded), type_excluded,
                        {"allowed": list(allowed_types_set)}
                    )
            except Exception:
                pass

            trace_collector.record_event(TraceEvent.POLICY_FILTERED, {
                "lifecycles": classified.get("lifecycle_filters", []),
                "types": classified.get("target_types", []),
                "agent_floor_applied": agent_floor_applied,
            })

            candidate_trace: Dict[str, Any] = {}
            candidate_trace['agent_lifecycle_floor_applied'] = agent_floor_applied
            candidate_trace['reranker'] = {
                'status': 'disabled' if self.reranker is None else 'not_applicable',
            }
            candidate_trace['lifecycles_requested'] = [
                getattr(l, 'value', str(l)) for l in (lifecycles or [])
            ]
            # Surface corrupt/unreadable note files so an error is distinguishable
            # from an empty result (never raises into the search path).
            try:
                _skip = getattr(self.storage, "skip_report", None)
                _rep = _skip() if callable(_skip) else {"skipped_corrupt": 0, "skipped_paths": []}
                candidate_trace['skipped_corrupt'] = int(_rep.get("skipped_corrupt", 0))
                candidate_trace['skipped_paths'] = list(_rep.get("skipped_paths", []))
            except Exception:
                candidate_trace['skipped_corrupt'] = 0
                candidate_trace['skipped_paths'] = []
            active_classifier_filter_arm = (
                classifier_filter_arm if classifier_filter_arm is not None
                else getattr(self, 'classifier_filter_arm', None)
            )
            # The owner has an unfiltered view unless an explicit lifecycle/type
            # constraint was supplied. Classifier inference must not hide the
            # owner's archived history.
            if (
                classifier_filter_arm is None
                and principal == Principal.AI_AGENT
                and lifecycles is None
                and types is None
            ):
                from retrieval.context.retrieval import CLASSIFIER_FILTER_ARM_BOOST
                active_classifier_filter_arm = CLASSIFIER_FILTER_ARM_BOOST
            # With a reranker the retrieval cache is bypassed (query_fp=None
            # disables both its read and its write): a hit stores only the
            # head of the pre-rerank order and would serve it unreranked.
            notes = self.retrieval_engine.retrieve(
                classified, principal, None if self.reranker is not None else query_fp,
                disclosure_level, budget,
                offset=offset, query=sanitized, trace_sink=candidate_trace,
                classifier_filter_arm=active_classifier_filter_arm,
            )

            # Owner historical view: when there is no explicit lifecycle/type
            # constraint and the classifier inferred no such constraint either,
            # search the canonical non-RAW corpus directly. This is intentionally
            # owner-only and does not change the production HARD classifier arm.
            if (
                principal == Principal.HUMAN
                and lifecycles is None
                and types is None
                and not classified.get("lifecycle_filters")
                and not classified.get("target_types")
            ):
                try:
                    owner_pool = [
                        note for note in all_storage_notes
                        if str(note.get("lifecycle", "")).upper() != Lifecycle.RAW.value
                    ]
                    owner_limit = max(page_size, int(getattr(budget, "max_notes", page_size) * 40))
                    notes, owner_trace = generate_candidates(sanitized, owner_pool, owner_limit)
                    candidate_trace.update(owner_trace.to_dict())
                    candidate_trace["owner_historical_view"] = True
                except Exception:
                    # Keep the normal retrieval result if the optional owner view
                    # cannot be constructed; never bypass the hard storage policy.
                    candidate_trace["owner_historical_view"] = False

            try:
                trace_collector.record_event(TraceEvent.CANDIDATES_GENERATED, {
                    "candidates_considered": candidate_trace.get("candidates_considered", 0),
                    "candidate_limit": candidate_trace.get("candidate_limit"),
                })
                trace_comp_limit = max(25, page_size * 3)

                for gen_name, gen_list in candidate_trace.get("per_generator", {}).items():
                    gen_ids = [entry.get("id") for entry in gen_list[:trace_comp_limit] if isinstance(entry, dict) and entry.get("id")]
                    trace_collector.record_generator_candidates(gen_name, gen_ids)

                fused_all = candidate_trace.get("fused_ranking", [])
                fused_comp = fused_all[:trace_comp_limit]
                comp_ids = {entry.get("id") for entry in fused_comp if entry.get("id")}

                for n_id, sig_scores in candidate_trace.get("raw_scores_by_signal", {}).items():
                    if n_id in comp_ids:
                        for sig_name, sig_val in sig_scores.items():
                            trace_collector.record_raw_score(n_id, sig_name, sig_val)

                trace_collector.set_fused_rank(fused_comp)
                trace_collector.record_event(TraceEvent.CANDIDATES_MERGED, {
                    "merged_count": len(fused_all),
                    "competitive_count": len(fused_comp),
                })

                cut_candidates = candidate_trace.get("cut_candidates", [])
                if cut_candidates:
                    trace_collector.record_bulk_exclusion(
                        ExclusionReason.CANDIDATE_LIMIT_CUT, "candidate_generation", len(cut_candidates),
                        [c.get("id") for c in cut_candidates[:5] if isinstance(c, dict)],
                        {"candidate_limit": candidate_trace.get("candidate_limit")},
                    )
            except Exception:
                pass
            trace_collector.end_stage("policy_and_retrieval")

            # Score relevance of initial retrieved notes. Confidence stays in
            # the returned note/trace regardless of ranking arm (r024 WP-1
            # requirement 3) -- score() is unchanged and still runs; only the
            # SORT KEY below may use a different combination of the same
            # components (see RelevanceScorer.score_components()).
            trace_collector.start_stage("scoring")
            initial_scored = self.scorer.score(sanitized, notes)
            initial_score_map = {s['id']: float(s['score']) for s in initial_scored if s.get('id')}
            try:
                for snote in notes[:trace_comp_limit]:
                    sn_id = snote.get('id')
                    if sn_id:
                        trace_collector.record_verdict(sn_id, "verification", snote.get("verification", "unverified"))
                        trace_collector.record_verdict(sn_id, "lifecycle", snote.get("lifecycle", "unknown"))
                        trace_collector.record_verdict(sn_id, "confidence", snote.get("confidence", "unknown"))
                        if snote.get("provenance"):
                            trace_collector.record_verdict(sn_id, "source_type", snote.get("provenance", {}).get("source_type", "unknown"))
            except Exception:
                pass
            trace_collector.end_stage("scoring")

            # Optional graph expansion stage (r009)
            is_expansion_enabled = (
                enable_graph_expansion
                if enable_graph_expansion is not None
                else getattr(self, 'enable_graph_expansion', False)
            )
            candidate_trace['graph_expansion_enabled'] = bool(is_expansion_enabled)
            is_spreading_enabled = (
                enable_spreading_activation
                if enable_spreading_activation is not None
                else getattr(self, 'enable_spreading_activation', False)
            )
            candidate_trace['spreading_activation_enabled'] = bool(is_spreading_enabled)

            active_enable_working_memory = (
                enable_working_memory
                if enable_working_memory is not None
                else getattr(self, 'enable_working_memory', False)
            )
            candidate_trace['working_memory_enabled'] = bool(active_enable_working_memory)

            active_enable_global_workspace = (
                enable_global_workspace
                if enable_global_workspace is not None
                else getattr(self, 'enable_global_workspace', False)
            )
            candidate_trace['global_workspace_enabled'] = bool(active_enable_global_workspace)

            active_enable_reasoning = (
                enable_reasoning
                if enable_reasoning is not None
                else getattr(self, 'enable_reasoning', False)
            )
            candidate_trace['reasoning_enabled'] = bool(active_enable_reasoning)

            active_enable_executive = (
                enable_executive
                if enable_executive is not None
                else getattr(self, 'enable_executive', False)
            )
            candidate_trace['executive_enabled'] = bool(active_enable_executive)

            if active_enable_executive and not getattr(self, '_in_executive_loop', False):
                try:
                    self._in_executive_loop = True
                    exec_instance = self._get_executive()
                    # Annotation only: the parsed intent goes into the trace and
                    # nothing downstream reads it, so this flag cannot change
                    # what search() returns. Measured on benchmark v3 it scored
                    # 0 wins and 0 losses against baseline -- which was settled
                    # before the run, not discovered by it. Anything that wants
                    # to claim the executive helps retrieval has to consume this
                    # value first.
                    candidate_trace['executive_intent'] = exec_instance._parse_intent(sanitized)
                    candidate_trace['executive_is_annotation_only'] = True
                finally:
                    self._in_executive_loop = False

            # r024 WP-1 Phase B ranking arm, validated on held-out and
            # flipped by r025 WP-8: dev showed A1 (fused_score) recovering
            # 3/8 context-recall losses (0.000->0.375); held-out confirmed
            # it at the pre-registered threshold (4/27->6/27 measurable
            # cases, +2, meeting the ">=2 cases" bar committed in
            # WP8_PREREGISTRATION.md before this measurement ran). Default
            # is now RANKING_ARM_FUSED_SCORE. A caller can still force the
            # pre-r025 behaviour via `ranking_arm=RANKING_ARM_BASELINE`
            # (instance constructor or per-call) for comparison/rollback.
            # Only affects the graph-OFF branch immediately below; graph
            # expansion's own scoring is untouched (out of scope, r024).
            active_ranking_arm = ranking_arm if ranking_arm is not None else getattr(self, 'ranking_arm', None)
            active_ranking_arm = active_ranking_arm or RANKING_ARM_FUSED_SCORE
            candidate_trace['ranking_arm'] = active_ranking_arm

            if not is_expansion_enabled:
                candidate_trace['spreading_activation_enabled'] = False
                candidate_trace['graph_expansion_status'] = 'disabled'
                candidate_trace['graph_seed_ids'] = []
                candidate_trace['graph_seed_weights'] = {}
                candidate_trace['graph_edges_traversed'] = []
                candidate_trace['graph_activation'] = {}
                candidate_trace['graph_survived_filters_ids'] = []
                candidate_trace['graph_expanded_ids'] = []
                candidate_trace['graph_hub_nodes_skipped'] = []
                # Rank notes deterministically by score (or, under a Phase B
                # arm, by a different combination of the same components --
                # see _ranking_key_fn()).
                if active_ranking_arm == RANKING_ARM_BASELINE:
                    key_fn = _ranking_key_fn(active_ranking_arm, initial_score_map, {}, {})
                else:
                    fused_score_map = {
                        e.get('id'): float(e.get('fused_score', 0.0))
                        for e in (candidate_trace.get('fused_ranking') or [])
                        if isinstance(e, dict) and e.get('id')
                    }
                    if self.reranker is not None and active_ranking_arm == RANKING_ARM_FUSED_SCORE:
                        fused_score_map = self._rerank_fused(sanitized, notes, fused_score_map, candidate_trace)
                    components_map = {
                        c['id']: c for c in self.scorer.score_components(sanitized, notes) if c.get('id')
                    }
                    key_fn = _ranking_key_fn(active_ranking_arm, initial_score_map, fused_score_map, components_map)
                notes = sorted(notes, key=key_fn, reverse=True)
            else:
                seed_ids = [n.get('id') for n in notes if n.get('id')]
                seed_weights = {s_id: initial_score_map.get(s_id, 0.0) for s_id in seed_ids}
                candidate_trace['graph_seed_ids'] = list(seed_ids)
                candidate_trace['graph_seed_weights'] = dict(seed_weights)

                expanded_notes: List[Dict[str, Any]] = []
                hub_nodes_skipped: List[str] = []
                edges_traversed: List[Dict[str, Any]] = []
                activation: Dict[str, float] = {}
                survived_filter_ids: List[str] = []

                has_valid_index = (
                    self.index is not None and (
                        not hasattr(self.index, 'notes') or len(self.index.notes) > 0
                    )
                )

                if self.synapse_store is None or not has_valid_index:
                    candidate_trace['graph_expansion_status'] = 'degraded_missing_store'
                elif len(self.synapse_store.all()) == 0:
                    candidate_trace['graph_expansion_status'] = 'degraded_zero_edges'
                else:
                    try:
                        seen_ids = set(seed_ids)
                        # Budget for NEW nodes, not a cap on the total. The
                        # previous form was min(2*len(notes), 20) - len(notes),
                        # which r004 silently zeroed: once the candidate limit
                        # rose to 200, min(400, 20) - 200 is negative, so every
                        # query expanded exactly nothing while reporting "ok".
                        # Two independently correct changes cancelling each
                        # other, visible only by running the thing.
                        _budget = graph_expansion_budget
                        if _budget is None:
                            _budget = getattr(self, 'graph_expansion_budget', None)
                        if _budget is None:
                            _budget = GRAPH_EXPANSION_BUDGET
                        if _budget is None:
                            max_total_candidates = min(2 * len(notes), 20)
                            max_new_expansions = max(0, max_total_candidates - len(notes))
                        else:
                            max_new_expansions = int(_budget)
                        decay = 0.5
                        max_per_seed_contrib = 1.0
                        # D-02: neighbours reached but dropped only because they are
                        # already seeds, so a no-op can say why it was a no-op.
                        neighbours_already_seeded = 0

                        if max_new_expansions > 0:
                            allowed_lcs = None
                            if lifecycles is not None:
                                allowed_lcs = {l.value if isinstance(l, Lifecycle) else l for l in lifecycles}
                            elif 'lifecycle_filters' in classified and classified['lifecycle_filters']:
                                allowed_lcs = set(classified['lifecycle_filters'])

                            allowed_types = None
                            if types is not None:
                                allowed_types = set(types)
                            elif 'target_types' in classified and classified['target_types']:
                                allowed_types = set(classified['target_types'])

                            # Traverse 1 hop along neighbors of seeds
                            for s_id in seed_ids:
                                s_weight = seed_weights.get(s_id, 0.0)
                                # Hub cap check for seed node
                                if self._is_hub_node(s_id):
                                    if s_id not in hub_nodes_skipped:
                                        hub_nodes_skipped.append(s_id)
                                    continue

                                for syn in self.synapse_store.neighbors(s_id):
                                    t_id = syn.target_id
                                    if not t_id or t_id == s_id:
                                        continue
                                    if not is_spreading_enabled and t_id in seed_ids:
                                        neighbours_already_seeded += 1
                                        continue

                                    # Hub cap check for target node
                                    if self._is_hub_node(t_id):
                                        if t_id not in hub_nodes_skipped:
                                            hub_nodes_skipped.append(t_id)
                                        continue

                                    w = getattr(syn, 'weight', 0.4)
                                    # Base activation propagation from scored seed
                                    delta = (s_weight if s_weight > 0 else 0.5) * w * decay
                                    delta = min(delta, max_per_seed_contrib)
                                    activation[t_id] = activation.get(t_id, 0.0) + delta
                                    if hasattr(syn, 'activations'):
                                        syn.activations += 1
                                    edges_traversed.append({
                                        'source': s_id,
                                        'target': t_id,
                                        'relation': getattr(syn, 'relation', 'related_to'),
                                        'weight': round(w, 4),
                                        'contribution': round(delta, 4),
                                    })

                            if is_spreading_enabled and max_new_expansions > 0:
                                # Multi-hop spreading activation (hop 2 propagation)
                                for t1_id, t1_score in list(activation.items()):
                                    if self._is_hub_node(t1_id):
                                        continue
                                    for syn2 in self.synapse_store.neighbors(t1_id):
                                        t2_id = syn2.target_id
                                        if not t2_id or t2_id == t1_id:
                                            continue
                                        if not is_spreading_enabled and t2_id in seed_ids:
                                            continue
                                        if self._is_hub_node(t2_id):
                                            if t2_id not in hub_nodes_skipped:
                                                hub_nodes_skipped.append(t2_id)
                                            continue
                                        w2 = getattr(syn2, 'weight', 0.4)
                                        delta2 = t1_score * w2 * decay
                                        delta2 = min(delta2, max_per_seed_contrib * 0.5)
                                        if delta2 > 1e-4:
                                            activation[t2_id] = activation.get(t2_id, 0.0) + delta2
                                            if hasattr(syn2, 'activations'):
                                                syn2.activations += 1
                                            edges_traversed.append({
                                                'source': t1_id,
                                                'target': t2_id,
                                                'relation': getattr(syn2, 'relation', 'related_to'),
                                                'weight': round(w2, 4),
                                                'contribution': round(delta2, 4),
                                                'hop': 2,
                                            })

                            # Filter expanded candidate targets (P0 Security Invariant)
                            candidate_expansions = []
                            for t_id, act_score in sorted(activation.items(), key=lambda x: (-x[1], x[0])):
                                if t_id in seen_ids:
                                    if t_id in seed_ids:
                                        neighbours_already_seeded += 1
                                    continue

                                t_note = self.storage.get(t_id)
                                if not t_note or not isinstance(t_note, dict):
                                    continue

                                # 1. RAW exclusion
                                if t_note.get('lifecycle') == Lifecycle.RAW.value:
                                    continue

                                # 2. Lifecycle filter enforcement
                                if allowed_lcs is not None and t_note.get('lifecycle') not in allowed_lcs:
                                    continue

                                # 3. Target type filter enforcement
                                if allowed_types is not None and t_note.get('type') not in allowed_types:
                                    continue

                                # 4. Principal authorization & security classification
                                sec = t_note.get('classification') or t_note.get('security')
                                if sec and principal == Principal.AI_AGENT:
                                    if str(sec).lower() in {'restricted', 'classified', 'secret', 'top_secret', 'admin_only'}:
                                        continue

                                seen_ids.add(t_id)
                                survived_filter_ids.append(t_id)
                                candidate_expansions.append((t_note, act_score, t_id))

                            # Stable deterministic tie-break: sort by (-activation, target_id)
                            candidate_expansions.sort(key=lambda item: (-item[1], item[2]))
                            selected = candidate_expansions[:max_new_expansions]
                            expanded_notes = [item[0] for item in selected]

                        # D-02: "ok" only when something was actually expanded. The
                        # no-op statuses keep the "ok" prefix (expansion ran, nothing
                        # degraded) but say why nothing was added. Budget and
                        # semantics are unchanged; only the label is truthful.
                        if expanded_notes:
                            candidate_trace['graph_expansion_status'] = 'ok'
                        elif max_new_expansions <= 0:
                            candidate_trace['graph_expansion_status'] = 'ok_noop_budget_zero'
                        elif neighbours_already_seeded and not survived_filter_ids:
                            candidate_trace['graph_expansion_status'] = 'ok_noop_all_neighbours_seeded'
                        else:
                            candidate_trace['graph_expansion_status'] = 'ok_noop_no_eligible_neighbours'
                        candidate_trace['graph_expansion_budget_resolved'] = max_new_expansions
                    except Exception:
                        candidate_trace['graph_expansion_status'] = 'degraded_corrupt_data'
                        expanded_notes = []

                _strict = (
                    strict_graph_expansion
                    if strict_graph_expansion is not None
                    else getattr(self, 'strict_graph_expansion', False)
                )
                _status = candidate_trace.get('graph_expansion_status', '')
                if _strict and str(_status).startswith('degraded'):
                    raise GraphExpansionDegraded(
                        f"graph expansion requested but degraded: {_status}. "
                        "The unexpanded ranking would have been returned, making "
                        "this arm indistinguishable from the baseline."
                    )

                candidate_trace['graph_edges_traversed'] = edges_traversed
                candidate_trace['graph_activation'] = activation
                candidate_trace['graph_survived_filters_ids'] = survived_filter_ids
                candidate_trace['graph_expanded_ids'] = [n.get('id') for n in expanded_notes if n.get('id')]

                # Checked AFTER the field is populated. A first attempt placed
                # this before the assignment and read the empty initialiser, so
                # it fired on every query — a false alarm in the very guard
                # meant to catch false results.
                if _strict and str(_status).startswith('ok') and not candidate_trace['graph_expanded_ids']:
                    raise GraphExpansionDegraded(
                        f"graph expansion reported {_status} but expanded no nodes; "
                        f"seeds={len(candidate_trace.get('graph_seed_ids') or [])}, "
                        "so this arm is identical to the baseline"
                    )
                candidate_trace['graph_hub_nodes_skipped'] = hub_nodes_skipped
                try:
                    trace_collector.record_graph_contribution({
                        "status": candidate_trace.get("graph_expansion_status", "disabled"),
                        "seed_ids": candidate_trace.get("graph_seed_ids", []),
                        "expanded_ids": candidate_trace.get("graph_expanded_ids", []),
                        "hub_nodes_skipped": candidate_trace.get("graph_hub_nodes_skipped", []),
                        "edges_traversed_count": len(candidate_trace.get("graph_edges_traversed", [])),
                    })
                    for h_id in hub_nodes_skipped:
                        trace_collector.record_decision(h_id, "EXCLUDED", ExclusionReason.GRAPH_HUB_SKIPPED, "graph_expansion")
                    trace_collector.record_event(TraceEvent.GRAPH_EXPANDED, {
                        "expanded_count": len(candidate_trace.get("graph_expanded_ids", []))
                    })
                except Exception:
                    pass

                if expanded_notes:
                    all_notes = list(notes) + expanded_notes
                    full_scored = self.scorer.score(sanitized, all_notes)
                    full_score_map = {s['id']: float(s['score']) for s in full_scored if s.get('id')}
                    # Deterministic total ordering: sort by (-combined_score, id)
                    notes = sorted(
                        all_notes,
                        key=lambda n: (
                            full_score_map.get(n.get('id'), 0.0) + activation.get(n.get('id'), 0.0),
                            n.get('id', '')
                        ),
                        reverse=True
                    )
                else:
                    notes = sorted(notes, key=lambda n: (initial_score_map.get(n.get('id'), 0), n.get('id', '')), reverse=True)

            if active_enable_working_memory:
                wm = self._get_working_memory(capacity=page_size)
                wm_admissions = [(n, initial_score_map.get(n.get('id'), 0.5)) for n in notes if n.get('id')]
                wm.admit(wm_admissions)
                notes = wm.get_active_context()
                candidate_trace['working_memory_active_count'] = len(notes)

            if active_enable_global_workspace:
                gw = self._get_global_workspace(max_slots=page_size)
                from cognitive_core.global_workspace import WorkspaceProposal
                for n in notes:
                    n_id = n.get('id')
                    if not n_id:
                        continue
                    score = initial_score_map.get(n_id, 0.5)
                    prop = WorkspaceProposal(
                        agent_id=str(n_id),
                        content=n,
                        coherence_score=score,
                        action_type="retrieval",
                    )
                    gw.submit_proposal(prop)
                broadcast = gw.compete_and_broadcast()
                candidate_trace['global_workspace_broadcast'] = broadcast
                if broadcast and broadcast.get("coalition"):
                    coalition_ids = set(broadcast.get("coalition", []))
                    winning_notes = [n for n in notes if n.get('id') in coalition_ids]
                    other_notes = [n for n in notes if n.get('id') not in coalition_ids]
                    if winning_notes:
                        notes = winning_notes + other_notes

            # Apply progressive disclosure
            trace_collector.start_stage("pagination")
            pd = ProgressiveDisclosure(budget)
            allow_quarantined = principal in {Principal.HUMAN, Principal.AI_AGENT, Principal.ADMIN}
            if disclosure_level == 'metadata':
                disclosed = pd.metadata_only(notes, allow_unverified=allow_quarantined)
            elif disclosure_level == 'snippet':
                disclosed = pd.snippet(notes, allow_unverified=allow_quarantined)
            elif disclosure_level == 'sections':
                disclosed = pd.sections(notes, sanitized, allow_unverified=allow_quarantined)
            else:
                disclosed = pd.full_document(notes, allow_unverified=allow_quarantined)
            # Pagination slicing
            total = len(disclosed)
            effective_page_size = min(page_size, tier_max_notes) if active_enable_cognitive_core else page_size
            end = min(offset + effective_page_size, total)
            page_results = disclosed[offset:end]

            try:
                pagination_cut_ids: List[str] = []
                comp_cutoff = max(20, end + 10)
                for p_idx, p_note in enumerate(disclosed):
                    if p_idx < offset or p_idx >= end:
                        pn_id = p_note.get("id")
                        if pn_id:
                            pagination_cut_ids.append(pn_id)
                            # Record detailed individual decision for runner-up candidates or small batches
                            if p_idx < comp_cutoff or len(disclosed) <= 20:
                                trace_collector.record_decision(
                                    pn_id, "EXCLUDED", ExclusionReason.PAGINATION_CUT, "pagination",
                                    {"position": p_idx + 1, "offset": offset, "page_size": effective_page_size}
                                )
                if pagination_cut_ids:
                    trace_collector.record_bulk_exclusion(
                        ExclusionReason.PAGINATION_CUT, "pagination", len(pagination_cut_ids),
                        pagination_cut_ids[:5],
                        {"offset": offset, "page_size": effective_page_size}
                    )
            except Exception:
                pass
            trace_collector.end_stage("pagination")

            if active_enable_reasoning and not getattr(self, '_in_reasoning_synthesize', False):
                try:
                    self._in_reasoning_synthesize = True
                    re_engine = self._get_reasoning_engine()
                    reasoning_res = re_engine.synthesize(principal, page_results, sanitized)
                    # Annotation only, like `executive_intent` above: the
                    # synthesis is recorded and never consumed, so its 0/0
                    # result on benchmark v3 says nothing about the module.
                    candidate_trace['reasoning_is_annotation_only'] = True
                    candidate_trace['reasoning_synthesis'] = reasoning_res.get('synthesis')
                    candidate_trace['reasoning_mode'] = reasoning_res.get('mode')
                finally:
                    self._in_reasoning_synthesize = False
            next_token = None
            if end < total:
                payload = {
                    'offset': end,
                    'query_fp': hashlib.sha256(sanitized.encode()).hexdigest(),
                    'agent_id': principal.value,
                    'page_size': page_size,
                    # Bind lifecycle filters (as list of values)
                    'lifecycles': [l.value if isinstance(l, Lifecycle) else l for l in (lifecycles or [])],
                    # Bind type filters
                    'types': types or [],
                    # Bind disclosure level
                    'disclosure': disclosure_level,
                    'expiration': int((datetime.now(timezone.utc) + timedelta(minutes=10)).timestamp())
                }
                secret = os.getenv('MEMORY_CONTROLLER_HMAC_SECRET')
                if not secret:
                    raise MissingHMACSecretError('HMAC secret not configured')
                token_obj = PaginationToken(payload, secret.encode())
                next_token = token_obj.encode()
            # Build context pack
            pack_budget = {
                'soft': min(budget.soft_context_budget, tier_bytes),
                'hard': min(budget.hard_context_budget, tier_bytes),
                'soft_tokens': int(tier_tokens * 0.75),
                'hard_tokens': tier_tokens,
                'max_notes': tier_max_notes,
            } if active_enable_cognitive_core else {
                'soft': budget.soft_context_budget,
                'hard': budget.hard_context_budget,
            }
            trace_collector.start_stage("context_pack")
            try:
                pack = self.pack_builder.build(
                    request_id='search',
                    agent_id=principal.value,
                    budget=pack_budget,
                    results=page_results,
                    disclosure_level=disclosure_level,
                    minimal_provenance=None,
                    next_page_token=next_token,
                    audit_ref=None,
                    # REVIEW/unverified results may be returned only as explicitly
                    # quarantined data; the egress gate keeps them out of the
                    # trusted model context while preserving lifecycle visibility.
                    allow_unverified=(principal in {Principal.HUMAN, Principal.AI_AGENT, Principal.ADMIN}),
                )
            except BudgetExceededError:
                # Preserve the canonical egress envelope even when the final
                # representation cannot fit the requested hard budget. The
                # data router must be able to validate this safe empty pack.
                fallback_hard_tokens = int(pack_budget.get('hard_tokens', budget.hard_token_budget))
                fallback_soft_tokens = int(pack_budget.get('soft_tokens', budget.soft_token_budget))
                pack = {
                    'requestId': 'search',
                    'agentId': principal.value,
                    'budget': {
                        **pack_budget,
                        'soft_tokens': fallback_soft_tokens,
                        'hard_tokens': fallback_hard_tokens,
                    },
                    'disclosureLevel': disclosure_level,
                    'results': [],
                    'reduction': {
                        'verified_first': True,
                        'items_reduced': 0,
                        'items_rejected_unverified': 0,
                        'tokens_saved': 0,
                        'net_tokens_saved': 0,
                        'cost_saved': 0.0,
                        'latency_saved_ms': 0.0,
                        'tokenizer_mode': 'fallback',
                    },
                }
            pack['next_page_token'] = next_token

            try:
                final_res_ids = {r.get("id") for r in pack.get("results", []) if isinstance(r, dict) and r.get("id")}
                for p_note in page_results:
                    pn_id = p_note.get("id")
                    if pn_id and pn_id not in final_res_ids:
                        trace_collector.record_decision(
                            pn_id, "EXCLUDED", ExclusionReason.BUDGET_EXCEEDED, "context_pack",
                            {"budget": pack_budget}
                        )
                trace_collector.record_event(TraceEvent.CONTEXT_PACKED, {
                    "result_count": len(pack.get("results", [])),
                })
            except Exception:
                pass
            trace_collector.end_stage("context_pack")

            # Structured per-query candidate-generation trace (requirement:
            # query -> candidates considered -> per-generator scores -> fused
            # score -> what actually entered the final context). IDs and
            # scores only -- no note content -- matching the data-minimization
            # convention already used by observability/memory_trace.py.
            candidate_trace['final_context_ids'] = [r.get('id') for r in pack.get('results', [])]
            candidate_trace['graph_final_context_ids'] = [
                cid for cid in candidate_trace['final_context_ids']
                if cid in candidate_trace.get('graph_expanded_ids', [])
            ]
            if active_enable_cognitive_core:
                candidate_trace['cognitive_core'] = {
                    'enabled': True,
                    'plan_complexity': {
                        'step_count': plan_complexity.step_count,
                        'execution_mode': plan_complexity.execution_mode.value,
                        'council_complexity': plan_complexity.council_complexity,
                        'require_review': plan_complexity.require_review,
                        'retrieval_steps': plan_complexity.retrieval_steps,
                        'verification_steps': plan_complexity.verification_steps,
                        'destructive_steps': plan_complexity.destructive_steps,
                    },
                    'council_decision': {
                        'tier': council_decision.tier.value,
                        'run_retrieval': council_decision.run_retrieval,
                        'run_verifier': council_decision.run_verifier,
                        'reason': council_decision.reason,
                        'should_dispatch': council_decision.should_dispatch,
                    },
                    'allocated_token_budget': tier_tokens,
                    'allocated_max_results': tier_max_notes,
                }
            else:
                candidate_trace['cognitive_core'] = {
                    'enabled': False,
                }
            pack['candidate_trace'] = candidate_trace

            try:
                token_estimate = pack_budget.get("soft_tokens", 0) if isinstance(pack_budget, dict) else 0
                retrieval_trace_obj = trace_collector.finalize(
                    final_notes=pack.get("results", []),
                    token_estimate=token_estimate,
                    result_link=f"pack://{query_fp[:16]}",
                )
                pack["retrieval_trace"] = retrieval_trace_obj.to_dict()
            except Exception as trace_err:
                trace_collector.trace.status = f"degraded_telemetry_error: {str(trace_err)}"
                pack["retrieval_trace"] = trace_collector.trace.to_dict()

            audit_event('search', principal, target_id, success=True, details={'page_size': page_size, 'offset': offset})
            return pack
        except Exception as e:
            audit_event('search', principal, target_id, success=False, details=error_details(e))
            raise

    def search_financial(
        self,
        principal: Principal = Principal.AI_AGENT,
        query: str = "",
        symbol: Optional[str] = None,
        symbols: Optional[List[str]] = None,
        asset_symbol: Optional[str] = None,
        category: Optional[str] = None,
        asset_classes: Optional[List[str]] = None,
        min_confidence: Optional[str] = None,
        confidence_min: Optional[str] = None,
        verification_state: Optional[str] = None,
        verification_states: Optional[List[str]] = None,
        date_from: Optional[str] = None,
        date_to: Optional[str] = None,
        types: Optional[List[str]] = None,
        lifecycles: Optional[List[Lifecycle]] = None,
        page_size: int = 10,
        limit: Optional[int] = None,
        page_token: Optional[str] = None,
        disclosure_level: Optional[str] = None,
    ) -> Dict[str, Any]:
        """Execute high-precision multi-layered financial search pipeline.
        
        Preserves all P0-P18 invariants, context budgets, and HMAC pagination security.
        """
        self._check_auth(principal, Operation.SEARCH)
        effective_disclosure = disclosure_level or getattr(self, 'default_disclosure', 'metadata')
        result = self.financial_search_engine.execute_search(
            principal=principal,
            query=query,
            symbol=symbol,
            symbols=symbols,
            asset_symbol=asset_symbol,
            category=category,
            asset_classes=asset_classes,
            min_confidence=min_confidence,
            confidence_min=confidence_min,
            verification_state=verification_state,
            verification_states=verification_states,
            date_from=date_from,
            date_to=date_to,
            types=types,
            lifecycles=lifecycles,
            page_size=page_size,
            limit=limit,
            page_token=page_token,
            disclosure_level=effective_disclosure,
        )
        return result

    @property
    def _mutation_lock(self):
        """One writer at a time: in the whole vault when the storage has a write lock, else in this controller."""
        return write_lock_of(self.storage, self._thread_lock)

    def _storage_method(self, name: str) -> Any:
        """A method only the file storage has, or None. Looked up on the class: a mock has every attribute."""
        return getattr(self.storage, name) if callable(getattr(type(self.storage), name, None)) else None

    def _refuse_taken_place(self, note_id: str, note: Dict[str, Any]) -> None:
        """The index of this process does not know a note another process created after it was built."""
        taken = self._storage_method('taken')
        if taken and taken(note_id, note):
            raise ValueError(
                f"Note '{note_id}' already exists (written by another process); propose() never overwrites. "
                "Use update()."
            )

    def _new_review_record(self, review: Dict[str, Any]) -> Dict[str, Any]:
        """A review record under a free id: the counter restarts in every process, the records do not."""
        is_taken = self._storage_method('taken')
        rescan = True  # one walk through the vault is enough: this runs under the write lock
        while True:
            record = {'id': f"r{MemoryController._global_review_counter}", 'review': review}
            MemoryController._global_review_counter += 1
            taken = is_taken(record['id'], record, rescan=rescan) if is_taken else self.storage.get(record['id']) is not None
            rescan = False
            if not taken:
                return record

    def propose(self, principal: Principal, note_data: Dict[str, Any]) -> str:
        with self._mutation_lock:
            note_id = note_data.get('id', 'unknown')
            try:
                self._check_auth(principal, Operation.PROPOSE)
                if not note_data.get('id'):
                    raise ValueError('Note must include an id')
                check_path_traversal(note_id)
                existing = self.storage.get(note_id)
                self._refuse_ontology_slot('propose', note_id, note_data, existing)
                # A-08: a proposal creates a note; it never replaces one. An existing
                # id (any lifecycle) used to be overwritten silently, provenance and
                # all. Changes to an existing note go through update().
                # `get()` returns None for an indexed file it can no longer read, so the
                # index is consulted too: a corrupt note is still not a free id.
                indexed = note_id in (getattr(self.storage, 'id_to_path', None) or {})
                if existing is not None or indexed:
                    raise ValueError(
                        f"Note '{note_id}' already exists; propose() never overwrites. Use update()."
                    )

                if note_data.get('verification') == 'verified':
                    raise ValueError("Verification status 'verified' cannot be set via propose. Use attest() instead.")

                # Build note using canonical defaults and overlay caller data
                now_date = datetime.now(timezone.utc).date().isoformat()
                defaults = {
                    'type': 'knowledge',
                    'category': 'test',  # free‑text allowed
                    'tags': [],
                    'created': now_date,
                    'updated': now_date,
                    'provenance': {
                        'source_type': 'user' if principal in {Principal.HUMAN, Principal.ADMIN} else 'inference',
                        'source_ref': 'generated',
                    },
                    'confidence': 'high',
                    'verification': 'unverified',
                    'relations': [],
                    'lifecycle': Lifecycle.RAW.value,
                }
                # Start with defaults
                note = defaults.copy()
                # Overlay all provided fields
                note.update(note_data)
                # Merge provenance specially to allow partial overrides
                prov = defaults['provenance'].copy()
                prov.update(note_data.get('provenance', {}))
                note['provenance'] = prov
                # Ensure id remains note_id
                note['id'] = note_id

                if note.get('verification') == 'verified':
                    raise ValueError("Verification status 'verified' cannot be set via propose. Use attest() instead.")

                # Validate provenance source_type against principal allowlist
                source_type = note['provenance'].get('source_type', 'unknown')
                allowed_sources = _ALLOWED_PROVENANCE_SOURCE_TYPES.get(principal, {"unknown"})
                if source_type not in allowed_sources:
                    raise ValueError(f"Principal '{principal.value}' is not permitted to claim provenance source_type '{source_type}'")

                # Validate lifecycle at creation (AI_AGENT cannot inject escalated lifecycles like ACTIVE)
                lifecycle_val = note.get('lifecycle')
                if isinstance(lifecycle_val, Lifecycle):
                    lifecycle_val = lifecycle_val.value
                    note['lifecycle'] = lifecycle_val
                # Canonical lifecycle authority (lifecycle/policy.py) is the single
                # source of truth for creation states. The legacy message text is
                # preserved so existing callers/tests keep matching on it.
                _creation_decision = lifecycle_policy.evaluate(
                    lifecycle_policy.TransitionRequest(
                        mutation=lifecycle_policy.Mutation.CREATE,
                        to_state=lifecycle_val,
                        principal=principal,
                    )
                )
                if not _creation_decision.allowed:
                    # The permitted list is derived from the authority rather than
                    # restated here, so this message can never drift from the policy.
                    _permitted = ", ".join(
                        sorted(s.value for s in lifecycle_policy.permitted_creation_states(principal))
                    ) or "none"
                    raise ValueError(
                        f"Principal '{principal.value}' cannot set lifecycle to '{lifecycle_val}' at creation. "
                        f"Permitted creation states: {_permitted}. "
                        f"[policy: {_creation_decision.reason}]"
                    )

                # Force server timestamps if not explicitly provided
                note['created'] = note_data.get('created', now_date)
                note['updated'] = note_data.get('updated', now_date)

                self._validate_note(note)
                self._refuse_taken_place(note_id, note)
                # Store the full note (including possible extra fields like content)
                self.storage.set(note_id, note)
                self.cache.invalidate_by_event('memory_updated')
                if hasattr(self, 'financial_search_engine') and self.financial_search_engine is not None:
                    self.financial_search_engine.index_note(note)
                audit_event('propose', principal, note_id, success=True)
                return note_id
            except Exception as e:
                audit_event('propose', principal, note_id, success=False, details=error_details(e))
                raise

    def review(self, principal: Principal, note_id: str, decision: str, comments: Optional[str] = None) -> None:
        with self._mutation_lock:
            try:
                self._check_auth(principal, Operation.REVIEW)
                check_path_traversal(note_id)
                note = self.storage.get(note_id)
                if not note:
                    raise ValueError('Note not found')
                self._refuse_ontology_slot('review', note_id, note)
                _review_decision = lifecycle_policy.evaluate(
                    lifecycle_policy.TransitionRequest(
                        mutation=lifecycle_policy.Mutation.REVIEW,
                        from_state=note['lifecycle'],
                        to_state=Lifecycle.REVIEW,
                        principal=principal,
                        verification=note.get('verification'),
                    )
                )
                if not _review_decision.allowed:
                    raise ValueError(
                        f'Only RAW/CLASSIFIED/NORMALIZED/REVIEW notes can be reviewed '
                        f'[policy: {_review_decision.reason}]'
                    )
                if decision not in {'agree', 'approve', 'reject'}:
                    # Keep original strict set but allow 'agree' for compatibility
                    raise ValueError('Decision must be approve or reject')
                # Update original note lifecycle to REVIEW (if not already)
                note['lifecycle'] = Lifecycle.REVIEW
                self.storage.set(note_id, note)
                # Create a separate review record note
                review_note = self._new_review_record(
                    {'by': principal.value, 'decision': decision, 'comments': comments})
                self.storage.set(review_note['id'], review_note)
                self.cache.invalidate_by_event('memory_updated')
                audit_event('review', principal, note_id, success=True, details={'decision': decision})
            except Exception as e:
                audit_event('review', principal, note_id, success=False, details={'decision': decision, **error_details(e)})
                raise

    def promote(self, principal: Principal, note_id: str) -> None:
        with self._mutation_lock:
            try:
                self._check_auth(principal, Operation.PROMOTE)
                check_path_traversal(note_id)
                note = self.storage.get(note_id)
                if not note:
                    raise ValueError('Note not found')
                self._refuse_ontology_slot('promote', note_id, note)
                _promote_decision = lifecycle_policy.evaluate(
                    lifecycle_policy.TransitionRequest(
                        mutation=lifecycle_policy.Mutation.PROMOTE,
                        from_state=note['lifecycle'],
                        to_state=Lifecycle.ACTIVE,
                        principal=principal,
                        verification=note.get('verification'),
                    )
                )
                if not _promote_decision.allowed:
                    raise ValueError(
                        f'Only REVIEW notes can be promoted [policy: {_promote_decision.reason}]'
                    )
                # An owner attestation reaches ACTIVE only on the body that was attested. A missing
                # hash (an attestation made before the binding existed) is refused too: re-attest.
                if (str(note.get('verification') or '') in self._ATTESTED_STATES
                        and str(note.get('verification_source') or '') in self._OWNER_ATTESTERS
                        and note.get('attested_content_sha256') != self._content_sha256(note)):
                    raise ValueError('Promotion refused: the content differs from what the owner attested '
                                     '(or the attestation predates content binding); re-attest the note')
                note['lifecycle'] = Lifecycle.ACTIVE
                self.storage.set(note_id, note)
                self.cache.invalidate_by_event('memory_updated')
                audit_event('promote', principal, note_id, success=True)
            except Exception as e:
                audit_event('promote', principal, note_id, success=False, details=error_details(e))
                raise

    @staticmethod
    def _refuse_stale_write(note_id: str, note: Dict[str, Any], updates: Dict[str, Any],
                            read_before: Optional[Dict[str, Any]]) -> None:
        """Refuse to replace a field that changed after the caller read it; other fields still merge."""
        stale = sorted(k for k in updates if read_before is not None and k in read_before.keys() | note.keys()
                       and read_before.get(k) != note.get(k) and updates[k] != note.get(k))
        if stale:
            raise NoteChangedError(f"Note '{note_id}' changed since it was read ({', '.join(stale)}); "
                                   "nothing was written. Read it again, then retry.")

    def update(self, principal: Principal, note_id: str, updates: Optional[Dict[str, Any]] = None,
               expected: Optional[Dict[str, Any]] = None, **kwargs) -> None:
        """Change fields of a note.

        ``expected`` holds fields as the caller read them; the update is refused (NoteChangedError) when one of
        them is different now. Pass it whenever the new value is computed from the old one. Without it, only a
        change made by another process is noticed, and only while nothing else in this process (a search, for
        example) has read the note again in between.
        """
        with self._mutation_lock:
            try:
                self._check_auth(principal, Operation.UPDATE)
                check_path_traversal(note_id)
                if updates is None:
                    updates = {}
                if kwargs:
                    updates = {**updates, **kwargs}
                last_read = self._storage_method('last_read')
                read_before = last_read(note_id) if last_read else None
                # peek: a refused update must stay refused when it is repeated without a new read
                note = (self._storage_method('peek') or self.storage.get)(note_id)
                self._refuse_ontology_slot('update', note_id, note, updates)
                if not note:
                    raise ValueError('Note not found')
                changed = sorted(k for k, v in (expected or {}).items() if note.get(k) != v)
                if changed:
                    raise NoteChangedError(f"Note '{note_id}' changed since it was read ({', '.join(changed)}); "
                                           "nothing was written. Read it again, then retry.")
                self._refuse_stale_write(note_id, note, updates, read_before)
                immutable = {'id', 'lifecycle'}
                for k in immutable:
                    if k in updates and updates[k] != note.get(k):
                        raise ValueError(f'Field {k} is immutable')

                # Reject verification='verified' via update for all principals
                if updates.get('verification') == 'verified':
                    raise ValueError("Verification status 'verified' cannot be escalated via update. Use attest() instead.")

                # Reject changes to provenance.source_type (immutable post-creation for all principals)
                if 'provenance' in updates and isinstance(updates['provenance'], dict):
                    if 'source_type' in updates['provenance']:
                        new_st = updates['provenance']['source_type']
                        old_st = note.get('provenance', {}).get('source_type')
                        if new_st != old_st:
                            raise ValueError(f"Field provenance.source_type is immutable post-creation (existing: '{old_st}', attempted: '{new_st}')")

                merged_updates = dict(updates)
                if 'provenance' in updates and isinstance(updates['provenance'], dict) and isinstance(note.get('provenance'), dict):
                    merged_updates['provenance'] = {**note['provenance'], **updates['provenance']}
                merged_note = {**note, **merged_updates, 'updated': datetime.now(timezone.utc).date().isoformat()}
                self._validate_note(merged_note)

                if principal == Principal.AI_AGENT and note.get('lifecycle') == Lifecycle.ACTIVE:
                    disallowed = set(updates.keys()) - {'relations', 'confidence', 'verification', 'valid_until'}
                    if disallowed or updates.get('verification') == 'verified':
                        raise PermissionError('AI_AGENT cannot update ACTIVE notes: content and structural fields are immutable to AI agents')
                if note['lifecycle'] != Lifecycle.ACTIVE:
                    if principal == Principal.AI_AGENT and note['lifecycle'] in {Lifecycle.RAW, Lifecycle.CLASSIFIED, Lifecycle.NORMALIZED}:
                        # An owner attestation covers the content the owner read. attest() works on
                        # any lifecycle, so without this an agent could rewrite an attested note
                        # that review/promote then carries into ACTIVE as verified
                        # (20_TESTS/test_attested_note_content_binding.py). Same allowance as on an
                        # ACTIVE note.
                        if str(note.get('verification') or 'unverified') not in {'unverified', 'inferred'}:
                            disallowed = set(updates.keys()) - {'relations', 'confidence', 'verification', 'valid_until'}
                            if disallowed:
                                raise PermissionError(
                                    'AI_AGENT cannot change the content of an attested note: only relations, '
                                    f'confidence, verification and valid_until (attempted: {sorted(disallowed)})')
                    else:
                        raise ValueError('Updates not permitted for this lifecycle and principal')

                old_valid_until = note.get('valid_until')
                new_valid_until = updates.get('valid_until')
                has_valid_until_changed = 'valid_until' in updates and old_valid_until != new_valid_until

                note.update(updates)
                # An agent changing the verification of an owner-attested note withdraws that
                # attestation: the owner's stamp must not stay on a state the owner did not set.
                if (principal == Principal.AI_AGENT and 'verification' in updates
                        and str(note.get('verification_source') or '') in self._OWNER_ATTESTERS):
                    for stamp in ('verification_source', 'last_verified', 'attested_content_sha256'):
                        note.pop(stamp, None)
                # Force server updated timestamp
                now_date = datetime.now(timezone.utc).date().isoformat()
                note['updated'] = now_date

                self._validate_note(note)
                self.storage.set(note_id, note)
                self.cache.invalidate_by_event('memory_updated')
                if hasattr(self, 'financial_search_engine') and self.financial_search_engine is not None:
                    self.financial_search_engine.index_note(note)

                if has_valid_until_changed:
                    audit_event('valid_until_update', principal, note_id, success=True, 
                                details={'old_valid_until': old_valid_until, 'new_valid_until': new_valid_until})
                else:
                    audit_event('update', principal, note_id, success=True)
            except Exception as e:
                audit_event('update', principal, note_id, success=False, details=error_details(e))
                raise

    #: Principals whose attestation the content binding protects (the ATTEST matrix: HUMAN, ADMIN).
    _OWNER_ATTESTERS = frozenset({Principal.HUMAN.value, Principal.ADMIN.value})
    _ATTESTED_STATES = frozenset({"verified", "partially_verified"})

    @staticmethod
    def _content_sha256(note: Dict[str, Any]) -> str:
        """SHA-256 of a note body with CRLF/CR normalised to LF, the text an owner attests."""
        body = str(note.get("content") or "").replace(chr(13) + chr(10), chr(10)).replace(chr(13), chr(10))
        return hashlib.sha256(body.encode("utf-8")).hexdigest()

    def attest(self, principal: Principal, note_id: str, verification_reason: str, evidence_reference: str, verification_state: str = "verified", expected_content_sha256: Optional[str] = None) -> None:
        with self._mutation_lock:
            try:
                self._check_auth(principal, Operation.ATTEST)
                check_path_traversal(note_id)
                if not verification_reason or not verification_reason.strip():
                    raise ValueError("Attestation requires a non-empty verification_reason")
                if not evidence_reference or not evidence_reference.strip():
                    raise ValueError("Attestation requires a non-empty evidence_reference")

                note = self.storage.get(note_id)
                if not note:
                    raise ValueError('Note not found')
                self._refuse_ontology_slot('attest', note_id, note)

                # Bind the attestation to the text the owner read: when the caller passes the hash of
                # what was read, a body changed in between is refused (20_TESTS/test_attested_note_content_binding.py).
                content_sha256 = self._content_sha256(note)
                if expected_content_sha256 is not None and expected_content_sha256 != content_sha256:
                    raise ValueError('Attestation refused: the note content changed since it was read '
                                     f'(expected {expected_content_sha256[:12]}, found {content_sha256[:12]})')

                previous_state = note.get('verification', 'unverified')
                if previous_state == verification_state and note.get('attested_content_sha256') == content_sha256:
                    return

                now_date = datetime.now(timezone.utc).date().isoformat()
                note['verification'] = verification_state
                note['verification_source'] = principal.value
                note['last_verified'] = now_date
                note['attested_content_sha256'] = content_sha256
                note['updated'] = now_date

                self._validate_note(note)
                self.storage.set(note_id, note)
                self.cache.invalidate_by_event('memory_updated')

                audit_event('attest', principal, note_id, success=True, details={
                    'attested_by': principal.value,
                    'reason': verification_reason,
                    'evidence_reference': evidence_reference,
                    'previous_verification_state': previous_state,
                    'new_verification_state': verification_state
                })
            except Exception as e:
                audit_event('attest', principal, note_id, success=False, details={
                    'attested_by': principal.value,
                    'reason': verification_reason if 'verification_reason' in locals() else '',
                    'evidence_reference': evidence_reference if 'evidence_reference' in locals() else '',
                    **error_details(e)
                })
                raise

    def archive(self, principal: Principal, note_id: str, reason: str) -> None:
        with self._mutation_lock:
            try:
                self._check_auth(principal, Operation.ARCHIVE)
                check_path_traversal(note_id)
                note = self.storage.get(note_id)
                self._refuse_ontology_slot('archive', note_id, note)
                if not note:
                    raise ValueError('Note not found')
                _archive_decision = lifecycle_policy.evaluate(
                    lifecycle_policy.TransitionRequest(
                        mutation=lifecycle_policy.Mutation.ARCHIVE,
                        from_state=note.get('lifecycle'),
                        to_state=Lifecycle.ARCHIVED,
                        principal=principal,
                        verification=note.get('verification'),
                    )
                )
                if not _archive_decision.allowed:
                    raise ValueError(f'Archive denied [policy: {_archive_decision.reason}]')
                previous_lifecycle = note.get('lifecycle')
                previous_lifecycle = getattr(previous_lifecycle, 'value', previous_lifecycle)
                note['lifecycle'] = Lifecycle.ARCHIVED
                note['archive_reason'] = reason
                self.storage.set(note_id, note)
                self.cache.invalidate_by_event('memory_updated')
                audit_event('archive', principal, note_id, success=True, details={
                    'reason': reason,
                    'previous_lifecycle': previous_lifecycle,
                    'new_lifecycle': Lifecycle.ARCHIVED.value,
                })
            except Exception as e:
                audit_event('archive', principal, note_id, success=False, details={'reason': reason, **error_details(e)})
                raise

    def supersede(self, principal: Principal, old_id: str, new_id: str, evidence: str = "") -> None:
        with self._mutation_lock:
            try:
                self._check_auth(principal, Operation.SUPERSEDE)
                check_path_traversal(old_id)
                check_path_traversal(new_id)
                self._refuse_ontology_slot('supersede', old_id, self.storage.get(old_id))
                self._refuse_ontology_slot('supersede', new_id, self.storage.get(new_id))

                # 1. Validate invariants
                self.supersession_enforcer.validate_supersession(principal, old_id, new_id)
                
                old_note = self.storage.get(old_id)
                new_note = self.storage.get(new_id)

                # Canonical lifecycle authority gates the predecessor's retirement.
                _supersede_decision = lifecycle_policy.evaluate(
                    lifecycle_policy.TransitionRequest(
                        mutation=lifecycle_policy.Mutation.SUPERSEDE,
                        from_state=old_note.get("lifecycle"),
                        to_state=Lifecycle.SUPERSEDED,
                        principal=principal,
                        verification=old_note.get("verification"),
                    )
                )
                if not _supersede_decision.allowed:
                    raise ValueError(f"Supersession denied [policy: {_supersede_decision.reason}]")

                # Keep original state for atomic rollback on failure
                old_note_orig = old_note.copy()
                new_note_orig = new_note.copy()

                now_date = datetime.now(timezone.utc).date().isoformat()
                
                # Prepare updates for OLD note (only allowed field modifications to keep content intact)
                old_note["lifecycle"] = Lifecycle.SUPERSEDED.value
                old_note["superseded_by"] = new_id
                old_note["updated"] = now_date
                
                # Add reciprocal relation in OLD note
                if not any(r.get("target_id") == new_id and r.get("relation") == "replaced_by" for r in old_note.get("relations", [])):
                    old_note.setdefault("relations", []).append({
                        "relation": "replaced_by",
                        "target": new_note.get("type", "knowledge"),
                        "target_id": new_id
                    })
                    
                # Prepare updates for NEW note
                new_note["supersedes"] = old_id
                new_note["updated"] = now_date
                
                # Add reciprocal relation in NEW note
                if not any(r.get("target_id") == old_id and r.get("relation") == "replaces" for r in new_note.get("relations", [])):
                    new_note.setdefault("relations", []).append({
                        "relation": "replaces",
                        "target": old_note.get("type", "knowledge"),
                        "target_id": old_id
                    })
                    
                # Transactional atomic persistence
                try:
                    self.storage.set(old_id, old_note)
                    try:
                        self.storage.set(new_id, new_note)
                    except Exception as e:
                        # Rollback first set operation on failure
                        self.storage.set(old_id, old_note_orig)
                        raise e
                except Exception as e:
                    raise ValueError(f"Atomic supersession write failed: {str(e)}")
                    
                self.cache.invalidate_by_event('memory_updated')
                
                # Audit logging: supersede operation and archive_superseded
                audit_event('supersede', principal, new_id, success=True, details={'old_id': old_id, 'evidence': evidence})
                audit_event('archive_superseded', principal, old_id, success=True, details={'new_id': new_id})
            except Exception as e:
                audit_event('supersede', principal, new_id, success=False, details={'old_id': old_id, 'evidence': evidence, **error_details(e)})
                raise

    def prune_synapses(
        self,
        edges_to_prune: Any,
        run_id: Optional[str] = None,
        dry_run: bool = False,
        reason: str = "audit_rejection",
    ) -> Any:
        """Prunes specific edges from the controller's synapse store transactionally."""
        if self.synapse_store is None:
            raise RuntimeError("SynapseStore not initialized on MemoryController")
        return self.synapse_store.prune_specific_edges(
            edges_to_prune, run_id=run_id, dry_run=dry_run, reason=reason
        )

    def rollback_synapses(self, run_id: str) -> Any:
        """Rolls back a prune operation on the controller's synapse store."""
        if self.synapse_store is None:
            raise RuntimeError("SynapseStore not initialized on MemoryController")
        return self.synapse_store.rollback_prune(run_id=run_id)



# Export singleton -- built lazily, on first access to `controller` or
# `_storage_engine` (PEP 562), not at import. Importing this module used to scan
# `_vault_root` on every import. No production module reads the singleton (only
# tests and 80_ARCHIVE scratch do); production builds its own controller over the
# real vault (recall_cli, memory_mcp_server). The root is unchanged:
# 03_IMPLEMENTATION/packages, which is NOT the vault root -- notes it writes land
# in the gitignored 03_IMPLEMENTATION/packages/01_KNOWLEDGE/ (D-06). Tests that
# assign `controller` / `_storage_engine` on the module keep working: an assigned
# attribute is found before __getattr__ is consulted.
_vault_root = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
_SINGLETON_LOCK = threading.Lock()


def __getattr__(name: str):
    if name not in ("controller", "_storage_engine"):
        raise AttributeError(f"module {__name__!r} has no attribute {name!r}")
    with _SINGLETON_LOCK:
        g = globals()
        if "_storage_engine" not in g:
            g["_storage_engine"] = FileStorageEngine(_vault_root)
        if "controller" not in g:
            g["controller"] = MemoryController(g["_storage_engine"])
        return g[name]


# Cognitive core modules wired in production path behind explicit flags (OFF by
# default) -- WorkingMemory, GlobalWorkspace/WorkspaceProposal, ReasoningEngine,
# Executive -- are imported inside the methods that build them (see `_get_executive`).
# They used to be imported here, at the bottom, which only broke the cycle when this
# module was imported first: `import cognitive_core.executive` (or reasoning, recall,
# orchestrator, ...) as the first import failed with "partially initialized module".
# Every annotation above that names one of them stays a string: Python 3.11 evaluates
# a return annotation when the `def` runs (`20_TESTS/test_controller_late_imports.py`).
from graph.plasticity import PlasticityEngine

# Late import, used by the lazy singleton above (resolved at call time).
from .storage.file_engine import FileStorageEngine
