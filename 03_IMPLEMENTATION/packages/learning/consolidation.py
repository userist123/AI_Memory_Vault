import uuid
import datetime
from typing import List, Dict, Any, Optional
from memory_controller.controller import MemoryController
from memory_controller.authorizer import Principal
from memory_controller.core import Lifecycle
from memory_controller.audit.logger import audit_event
from lifecycle import policy as lifecycle_policy
from .tool_router import ToolRouter

class Consolidator:
    """
    BRAIN-10: Memory Consolidation & Reconsolidation Routine.
    Periodically scans ephemeral REVIEW lessons and synthesizes them into concrete knowledge.
    Implements Memory Reconsolidation: allows canonical memories to become volatile (RECONSOLIDATING)
    when challenged by conflicting evidence, preserving lineage history while permitting plastic updates.
    """
    def __init__(self, memory_controller: MemoryController, tool_router: ToolRouter):
        self.controller = memory_controller
        self.router = tool_router

    def challenge(self, note_id: str, conflicting_evidence: Dict[str, Any], principal: Optional[Principal] = None) -> Optional[Dict[str, Any]]:
        """
        Invoked when VerifierAgent or CriticAgent detects conflicting evidence against a canonical memory.
        Transitions the note from CANONICAL/ACTIVE to RECONSOLIDATING, preserving version history.
        """
        with self.controller._mutation_lock:
            return self._challenge_locked(note_id, conflicting_evidence, principal or Principal.AI_AGENT)

    def _challenge_locked(self, note_id: str, conflicting_evidence: Dict[str, Any], caller_principal: Principal) -> Optional[Dict[str, Any]]:
        note = self.controller.storage.get(note_id)
        if not note:
            return None
        # An ontology slot is never reconsolidated through the controller (A-05, R-01).
        self.controller._refuse_ontology_slot('challenge', note_id, note)

        current_lifecycle = note.get("lifecycle")
        if current_lifecycle not in [Lifecycle.ACTIVE.value, Lifecycle.VERIFIED.value, "CANONICAL"]:
            return None

        # Canonical lifecycle authority. Reconsolidation rewrites settled
        # memory, so it is gated exactly like any other lifecycle mutation --
        # this closes the documented bypass where challenge()/resolve_challenge()
        # wrote straight to storage with no authorization and no policy.
        _decision = lifecycle_policy.evaluate(
            lifecycle_policy.TransitionRequest(
                mutation=lifecycle_policy.Mutation.RECONSOLIDATE_CHALLENGE,
                # "CANONICAL" is a legacy alias for ACTIVE in this path.
                from_state=(Lifecycle.ACTIVE.value if current_lifecycle == "CANONICAL" else current_lifecycle),
                to_state=Lifecycle.RECONSOLIDATING.value,
                principal=caller_principal,
                verification=note.get("verification"),
            )
        )
        if not _decision.allowed:
            audit_event(
                operation="reconsolidation_challenge",
                principal=caller_principal,
                target_id=note_id,
                success=False,
                details={"error": _decision.reason, "previous_lifecycle": current_lifecycle},
            )
            raise lifecycle_policy.LifecycleViolation(
                f"Reconsolidation challenge denied [policy: {_decision.reason}]"
            )

        previous_version = {
            "content": note.get("content"),
            "timestamp": note.get("updated", datetime.datetime.now(datetime.timezone.utc).isoformat()),
            "lifecycle": current_lifecycle
        }
        
        note["previous_version"] = previous_version
        note["lifecycle"] = Lifecycle.RECONSOLIDATING.value
        note["conflicting_evidence"] = conflicting_evidence
        note["updated"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
        
        self.controller.storage.set(note_id, note)
        
        audit_event(
            operation="reconsolidation_challenge",
            principal=caller_principal,
            target_id=note_id,
            success=True,
            details={
                "previous_lifecycle": current_lifecycle,
                "new_lifecycle": Lifecycle.RECONSOLIDATING.value,
                "conflicting_evidence": conflicting_evidence
            }
        )
        return note

    def resolve_challenge(self, note_id: str, resolved_node: Optional[Dict[str, Any]] = None, principal: Optional[Principal] = None) -> Dict[str, Any]:
        """
        Resolves a reconsolidation challenge after FormalReflexion or SelfRefine critique.
        Returns the node to ACTIVE/CANONICAL if resolved, or REVIEW/VOLATILE if unresolved.
        """
        with self.controller._mutation_lock:
            return self._resolve_locked(note_id, resolved_node, principal or Principal.AI_AGENT)

    def _resolve_locked(self, note_id: str, resolved_node: Optional[Dict[str, Any]], caller_principal: Principal) -> Dict[str, Any]:
        note = self.controller.storage.get(note_id)
        if not note:
            raise ValueError(f"Note with ID {note_id} not found")
        self.controller._refuse_ontology_slot('resolve_challenge', note_id, note, resolved_node)

        if note.get("lifecycle") != Lifecycle.RECONSOLIDATING.value:
            return note

        # Resolving back to ACTIVE is a semantic rewrite of settled memory and
        # is gated by the canonical authority exactly like the challenge above.
        _target_state = Lifecycle.ACTIVE.value if resolved_node else Lifecycle.REVIEW.value
        _decision = lifecycle_policy.evaluate(
            lifecycle_policy.TransitionRequest(
                mutation=lifecycle_policy.Mutation.RECONSOLIDATE_RESOLVE,
                from_state=Lifecycle.RECONSOLIDATING.value,
                to_state=_target_state,
                principal=caller_principal,
                verification=note.get("verification"),
            )
        )
        if not _decision.allowed:
            audit_event(
                operation="reconsolidation_resolved",
                principal=caller_principal,
                target_id=note_id,
                success=False,
                details={"error": _decision.reason, "attempted_lifecycle": _target_state},
            )
            raise lifecycle_policy.LifecycleViolation(
                f"Reconsolidation resolve denied [policy: {_decision.reason}]"
            )

        if resolved_node:
            note["content"] = resolved_node.get("content", note.get("content"))
            note["relations"] = resolved_node.get("relations", note.get("relations", []))
            note["lifecycle"] = Lifecycle.ACTIVE.value
            note["conflicting_evidence"] = None
        else:
            note["lifecycle"] = Lifecycle.REVIEW.value
            
        note["updated"] = datetime.datetime.now(datetime.timezone.utc).isoformat()
        self.controller.storage.set(note_id, note)
        
        audit_event(
            operation="reconsolidation_resolved",
            principal=caller_principal,
            target_id=note_id,
            success=True,
            details={
                "resolved": bool(resolved_node),
                "final_lifecycle": note.get("lifecycle")
            }
        )
        return note

    def consolidate_lessons(self, principal: Principal) -> Optional[str]:
        """
        Finds multiple 'lesson' nodes in REVIEW lifecycle and attempts to consolidate them.
        Returns the ID of the new consolidated knowledge node, if any.
        """
        # Consolidation is a maintenance operation over canonical storage,
        # not a model-facing retrieval. Going through search would apply the
        # model egress trust gate and hide REVIEW/unverified lessons before this
        # routine has a chance to consolidate them.
        storage = getattr(self.controller, "storage", None)
        query = getattr(storage, "query", None)
        results = (
            query(intent="lesson", lifecycle=[Lifecycle.REVIEW.value], types=["lesson"])
            if callable(query) else []
        )

        # Compatibility for lightweight controller doubles that do not expose
        # a usable storage query; production uses canonical storage above.
        if not isinstance(results, list):
            pack = self.controller.search(principal, "lesson", page_size=20)
            results = pack.get("results", []) if isinstance(pack, dict) else []

        lessons_to_consolidate = [
            node for node in results
            if isinstance(node, dict)
            and node.get("type") == "lesson"
            and node.get("lifecycle") == Lifecycle.REVIEW.value
        ]

        if len(lessons_to_consolidate) < 2:
            return None
            
        combined_content = "Consolidated Knowledge:\n"
        source_refs = []
        relations = []
        
        for lesson in lessons_to_consolidate:
            combined_content += f"- {lesson.get('content', '')[:100]}...\n"
            source_refs.append(lesson.get("id"))
            rel = {
                "relation": "derived_from",
                "target": lesson.get("type", "lesson")
            }
            lesson_id = lesson.get("id")
            if lesson_id:
                try:
                    uuid.UUID(str(lesson_id))
                    rel["target_id"] = str(lesson_id)
                except (ValueError, TypeError, AttributeError):
                    pass
            relations.append(rel)
            
        new_id = str(uuid.uuid4())
        
        consolidated_node = {
            "id": new_id,
            "type": "knowledge",
            "lifecycle": Lifecycle.REVIEW.value,
            "category": "consolidated-knowledge",
            "tags": ["consolidated", "lessons"],
            "confidence": "medium",
            "verification": "unverified",
            "provenance": {
                "source_type": "inference",
                "source_ref": ", ".join(source_refs) if source_refs else "consolidated-lessons"
            },
            "content": combined_content,
            "relations": relations
        }
        
        from .reflection import SelfRefine
        passed, refined_node = SelfRefine.refine_memory(consolidated_node)
        if not passed:
            return None

        # Propose through ToolRouter
        self.router.execute(principal, "propose", {"note_data": refined_node})
        
        # Archive old lessons through ToolRouter
        for lesson in lessons_to_consolidate:
            try:
                self.router.execute(principal, "archive", {
                    "note_id": lesson["id"],
                    "reason": "Consolidated into knowledge node"
                })
            except Exception:
                pass
                    
        return new_id
