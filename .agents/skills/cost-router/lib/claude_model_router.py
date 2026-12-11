"""claude_model_router.py — cost-aware Claude model + effort routing for Claude Code.

Decides which Claude model (fable / opus / sonnet / haiku) and effort level a task
should run on, from a task description and a token estimate, using the policy in
`04_CONFIG/claude_model_routing.json`.

This layer is distinct from the two routers that already exist:
  - `providers/model_tier_router.py` resolves the council's abstract light/standard/heavy
    tiers to a provider (protected core; untouched here).
  - `routing/agent_router.py` chooses an external *runtime* (codex, antigravity, ...).
This one answers a narrower question Claude Code can act on directly through subagent
frontmatter (`model:` / `effort:`), the `/model` and `/effort` commands and the Agent tool's
`model` parameter: *which Claude model should this piece of work run on, and what does it cost?*

Invariants:
  - policy is external JSON, never hardcoded;
  - no network calls, no provider imports;
  - an unclassified goal is reported as such (`confidence == "low"`) and routed to the
    policy default, never silently guessed into a cheaper tier;
  - risk floors and the verifier-independence rule are applied after classification and
    can only raise the tier, never lower it.
"""
from __future__ import annotations

import json
import re
import unicodedata
from dataclasses import asdict, dataclass, field
from pathlib import Path
from typing import Any, Mapping, Optional

ROOT = Path(__file__).resolve().parents[3]
DEFAULT_POLICY_PATH = ROOT / "04_CONFIG" / "claude_model_routing.json"

RISK_LEVELS = ("low", "medium", "high", "critical")


class ModelRoutingPolicyError(ValueError):
    pass


@dataclass(frozen=True)
class ModelPrice:
    input: float
    output: float
    cache_read: float
    cache_write_5m: float
    cache_write_1h: float


@dataclass(frozen=True)
class ModelSpec:
    alias: str
    model_id: str
    display: str
    tier_rank: int
    price: ModelPrice
    default_effort: str
    effort_levels: tuple[str, ...]
    notes: str


@dataclass(frozen=True)
class TaskClass:
    name: str
    model: str
    effort: str
    subagent: Optional[str]
    keywords: tuple[str, ...]
    rationale: str


@dataclass(frozen=True)
class CostEstimate:
    model: str
    input_tokens: int
    output_tokens: int
    cache_read_tokens: int
    cache_write_tokens: int
    usd: float


@dataclass(frozen=True)
class ModelRouteDecision:
    goal: str
    task_class: str
    confidence: str
    model: str
    model_id: str
    effort: str
    subagent: Optional[str]
    rationale: str
    applied_rules: tuple[str, ...]
    verifier_model: Optional[str]
    escalate_to: Optional[str]
    estimated_cost_usd: float
    cost_on_fable_usd: float
    savings_vs_fable_usd: float
    matched_keywords: tuple[str, ...] = field(default_factory=tuple)

    def to_dict(self) -> dict[str, Any]:
        return asdict(self)


class ClaudeModelPolicy:
    def __init__(self, raw: Mapping[str, Any]) -> None:
        self.raw = raw
        self.models: dict[str, ModelSpec] = {}
        for alias, entry in raw.get("models", {}).items():
            try:
                p = entry["usd_per_mtok"]
                self.models[alias] = ModelSpec(
                    alias=alias,
                    model_id=entry["model_id"],
                    display=entry.get("display", alias),
                    tier_rank=int(entry["tier_rank"]),
                    price=ModelPrice(
                        input=float(p["input"]), output=float(p["output"]),
                        cache_read=float(p["cache_read"]),
                        cache_write_5m=float(p["cache_write_5m"]),
                        cache_write_1h=float(p["cache_write_1h"]),
                    ),
                    default_effort=entry.get("default_effort", "medium"),
                    effort_levels=tuple(entry.get("effort_levels", ())),
                    notes=entry.get("notes", ""),
                )
            except (KeyError, TypeError, ValueError) as exc:
                raise ModelRoutingPolicyError(f"model '{alias}' is malformed: {exc}") from exc
        if not self.models:
            raise ModelRoutingPolicyError("policy defines no models")

        # Historical model IDs remain priced for transcript reports, but are not routable.
        self.historical_models: dict[str, tuple[str, ModelPrice]] = {}
        for model_id, entry in raw.get("historical_models", {}).items():
            try:
                p = entry["usd_per_mtok"]
                alias = str(entry["alias"]).strip()
                if not model_id or not alias or model_id in {m.model_id for m in self.models.values()}:
                    raise ValueError("historical model ID and alias must be non-empty and IDs must be unique")
                self.historical_models[model_id] = (
                    alias,
                    ModelPrice(
                        input=float(p["input"]), output=float(p["output"]),
                        cache_read=float(p["cache_read"]),
                        cache_write_5m=float(p["cache_write_5m"]),
                        cache_write_1h=float(p["cache_write_1h"]),
                    ),
                )
            except (KeyError, TypeError, ValueError) as exc:
                raise ModelRoutingPolicyError(f"historical model '{model_id}' is malformed: {exc}") from exc

        self.task_classes: dict[str, TaskClass] = {}
        for name, entry in raw.get("task_classes", {}).items():
            model = entry.get("model")
            if model not in self.models:
                raise ModelRoutingPolicyError(f"task class '{name}' names unknown model '{model}'")
            effort = entry.get("effort")
            if effort not in self.models[model].effort_levels:
                raise ModelRoutingPolicyError(f"task class '{name}' effort '{effort}' not valid for {model}")
            self.task_classes[name] = TaskClass(
                name=name, model=model, effort=effort, subagent=entry.get("subagent"),
                keywords=tuple(k.lower() for k in entry.get("keywords", ())),
                rationale=entry.get("rationale", ""),
            )
        if not self.task_classes:
            raise ModelRoutingPolicyError("policy defines no task classes")

        self.default_model = raw.get("default_model")
        if self.default_model not in self.models:
            raise ModelRoutingPolicyError(f"default_model '{self.default_model}' is not a defined model")
        self.default_effort = raw.get("default_effort", self.models[self.default_model].default_effort)
        self.rules: Mapping[str, Any] = raw.get("rules", {})
        for risk, alias in self.rules.get("risk_floor", {}).items():
            if risk not in RISK_LEVELS or alias not in self.models:
                raise ModelRoutingPolicyError(f"risk_floor entry {risk}->{alias} is invalid")
        self.verifier_model = self.rules.get("verifier_model")
        if self.verifier_model is not None and self.verifier_model not in self.models:
            raise ModelRoutingPolicyError(f"verifier_model '{self.verifier_model}' is not a defined model")
        self.risk_keywords: dict[str, tuple[str, ...]] = {
            level: tuple(k.lower() for k in kws) for level, kws in self.rules.get("risk_keywords", {}).items()
        }
        for level in self.risk_keywords:
            if level not in RISK_LEVELS:
                raise ModelRoutingPolicyError(f"risk_keywords names unknown level '{level}'")
        self.escalation_order: tuple[str, ...] = tuple(self.rules.get("escalation_order", ()))
        for alias in self.escalation_order:
            if alias not in self.models:
                raise ModelRoutingPolicyError(f"escalation_order names unknown model '{alias}'")

    @classmethod
    def from_file(cls, path: Optional[Path] = None) -> "ClaudeModelPolicy":
        p = Path(path) if path is not None else DEFAULT_POLICY_PATH
        if not p.exists():
            raise FileNotFoundError(f"model routing policy not found: {p}")
        with p.open("r", encoding="utf-8") as fh:
            return cls(json.load(fh))

    # -- helpers -----------------------------------------------------------
    def rank(self, alias: str) -> int:
        return self.models[alias].tier_rank

    def higher_tier(self, alias: str) -> Optional[str]:
        """Next model up in escalation_order, or None at the top."""
        if alias not in self.escalation_order:
            return None
        i = self.escalation_order.index(alias)
        return self.escalation_order[i + 1] if i + 1 < len(self.escalation_order) else None

    def max_tier(self, a: str, b: str) -> str:
        return a if self.rank(a) >= self.rank(b) else b


# -- cost ------------------------------------------------------------------

def estimate_cost(
    policy: ClaudeModelPolicy,
    model: str,
    input_tokens: int = 0,
    output_tokens: int = 0,
    cache_read_tokens: int = 0,
    cache_write_tokens: int = 0,
    cache_ttl: str = "5m",
) -> CostEstimate:
    if model not in policy.models:
        raise ModelRoutingPolicyError(f"unknown model '{model}'")
    for n, v in (("input", input_tokens), ("output", output_tokens),
                 ("cache_read", cache_read_tokens), ("cache_write", cache_write_tokens)):
        if v < 0:
            raise ValueError(f"{n}_tokens must be >= 0")
    p = policy.models[model].price
    write_rate = p.cache_write_1h if cache_ttl == "1h" else p.cache_write_5m
    usd = (
        input_tokens * p.input
        + output_tokens * p.output
        + cache_read_tokens * p.cache_read
        + cache_write_tokens * write_rate
    ) / 1_000_000
    return CostEstimate(model, input_tokens, output_tokens, cache_read_tokens, cache_write_tokens, round(usd, 6))


# -- classification ----------------------------------------------------------

_WORD = re.compile(r"[a-z][a-z\-]+")


def classify(policy: ClaudeModelPolicy, goal: str) -> tuple[Optional[TaskClass], tuple[str, ...]]:
    """Return the best-matching task class and the keywords that matched.

    Scoring: each matched keyword counts once; multi-word keywords count double (they are
    more specific). Ties are broken toward the *more capable* model, so an ambiguous goal
    never lands on a cheaper tier by accident. No match -> (None, ()).
    """
    text = " " + re.sub(r"\s+", " ", goal.lower()) + " "
    best: Optional[TaskClass] = None
    best_score = 0
    best_hits: tuple[str, ...] = ()
    for tc in policy.task_classes.values():
        hits = []
        for kw in tc.keywords:
            if " " in kw or "-" in kw:
                if kw in text:
                    hits.append(kw)
            elif re.search(rf"\b{re.escape(kw)}\b", text):
                hits.append(kw)
        if not hits:
            continue
        score = sum(2 if (" " in h or "-" in h) else 1 for h in hits)
        if score > best_score or (
            score == best_score and best is not None and policy.rank(tc.model) > policy.rank(best.model)
        ):
            best, best_score, best_hits = tc, score, tuple(hits)
    return best, best_hits


def classify_hits(tc: TaskClass, goal: str) -> tuple[str, ...]:
    """Keywords of one class that match `goal` (the matching rule of classify())."""
    text = " " + re.sub(r"\s+", " ", goal.lower()) + " "
    return tuple(
        kw for kw in tc.keywords
        if (kw in text if (" " in kw or "-" in kw) else re.search(rf"\b{re.escape(kw)}\b", text))
    )


def _kw_hit(kw: str, text: str) -> bool:
    if " " in kw or "-" in kw:
        return kw in text
    return re.search(rf"(?<![\w-]){re.escape(kw)}(?![\w-])", text) is not None


def detect_risk(policy: ClaudeModelPolicy, goal: str) -> tuple[str, tuple[str, ...]]:
    """Highest risk level whose keywords appear in the goal, with the matching keywords.

    Returns ("medium", ()) when nothing matches: the policy default, never "low" by silence.
    """
    text = " " + re.sub(r"\s+", " ", goal.lower()) + " "
    best, hits = "medium", ()
    for level in ("high", "critical"):
        found = tuple(k for k in policy.risk_keywords.get(level, ()) if _kw_hit(k, text))
        if found:
            best, hits = level, hits + found
    return best, hits


# -- intent guard ------------------------------------------------------------
# "find the files that implement the router" names an implement keyword but asks for a lookup.
# Keyword detection (classify) is unchanged; route() downgrades implement -> explore only when ALL hold:
#   1. the prompt starts with a read-only verb;
#   2. EVERY implement-keyword match lies inside a relative clause (that/which/who/care/ce right after
#      a noun phrase), within its first three words, and the clause ends at the next delimiter;
#   3. no class other than explore/summarize matches a keyword.
# Anything else keeps main's class, so a change request is never moved away from implement.
_READ_ONLY_CLASSES = ("explore", "summarize")
_READ_ONLY_START = re.compile(
    r"^[\s\"'`(\[]*(?:find|locate|list|show|where is|which|search|grep|inspect|gaseste|cauta|"
    r"unde e|unde este|arata|listeaza|care)(?![\w-])"
)
_REL_PRONOUNS = frozenset({"that", "which", "who", "whom", "care", "ce"})
# a word before the pronoun that is not a noun phrase: the pronoun is then not a relative one
_NOT_A_NOUN = frozenset({
    "find", "locate", "list", "show", "search", "grep", "inspect", "is", "e", "este", "and", "or", "then", "to",
    "please", "also", "i", "you", "we", "they", "it", "si", "sau", "apoi", "sa", "nu", "ca", "daca", "if", "so",
    "but", "dar", "not", "now", "just", "can", "will", "should", "must", "do", "does", "unde", "where",
})
_CLAUSE_END = frozenset({
    "and", "or", "then", "also", "but", "so", "plus", "please", "now", "after", "before", "afterwards",
    "si", "sau", "apoi", "dar", "iar", "acum", "dupa",
})
# Words that can start a change request even when they are not implement keywords ("modify it",
# "schimb-o", "delete the old ones"); folded, matched as a word prefix (stems) or exactly (short words).
_CHANGE_STEMS = (
    "fix", "repar", "modif", "schimb", "chang", "delet", "sterg", "remov", "edit", "updat", "actualiz",
    "renam", "redenum", "rewrit", "rescri", "replac", "inlocu", "patch", "creat", "creez", "adaug", "writ",
    "scri", "implement", "refactor", "migr", "apply", "aplic", "build", "construi", "insert", "elimin",
    "corect", "optimi", "upgrad", "instal", "deploy", "move", "mut", "overwrit", "supraescri", "tweak",
    "adjust", "ajust", "alter", "rotat", "reset", "resolv", "rezolv", "solv", "extend", "extind",
)
_CHANGE_WORDS = frozenset({"add", "make", "fa", "set", "put", "drop", "wipe", "kill", "push", "merge", "sterge"})
# ALLOWLIST of what may follow a relative clause: closing punctuation, or exactly one of these read-only
# continuations (folded text, optional surrounding punctuation). Any other tail keeps main's class.
_TAIL_PUNCT = r"[\s.,;:!?)\]\"'`-]*"
_READ_ONLY_TAIL = re.compile(
    rf"^{_TAIL_PUNCT}(?:and list them|and show them|(?:and )?then summari[sz]e them|and explain them|"
    rf"si listeaza-le|si arata-le|(?:si )?apoi rezuma-le){_TAIL_PUNCT}$"
)
_REL_WINDOW = 3  # an implement keyword must be one of the first words of its relative clause
_REL_MAX_WORDS = 6


def _fold(text: str) -> str:
    """Lowercase and drop diacritics, so Romanian with and without diacritics is read identically."""
    return "".join(c for c in unicodedata.normalize("NFKD", text.lower()) if not unicodedata.combining(c))


def _keyword_spans(kw: str, text: str) -> list[tuple[int, int]]:
    """Character spans of `kw` in `text`, with the same boundary rules as classify()."""
    if " " in kw or "-" in kw:
        return [(m.start(), m.end()) for m in re.finditer(re.escape(kw), text)]
    return [(m.start(), m.end()) for m in re.finditer(rf"\b{re.escape(kw)}\b", text)]


def _is_change_word(word: str) -> bool:
    return word in _CHANGE_WORDS or word.rstrip("s") in _CHANGE_WORDS or any(word.startswith(st) for st in _CHANGE_STEMS)


def _words(fragment: str) -> list[str]:
    return re.findall(r"[^\W_][\w'-]*", fragment)


def _relative_clause_spans(text: str) -> list[tuple[int, int, str]]:
    """(start, window end, text after the clause) of each relative clause in folded `text`.

    The window covers the first words of the clause; the clause itself runs to the next delimiter,
    a clause-ending word or the word cap, and the third item is everything after it.
    """
    words = [(m.group(), m.start(), m.end()) for m in re.finditer(r"[^\W_][\w'-]*|[^\w\s]", text)]
    spans = []
    for i, (w, _s, _e) in enumerate(words):
        if w not in _REL_PRONOUNS or i == 0:
            continue
        prev = words[i - 1][0]
        if not re.fullmatch(r"[^\W_][\w'-]*", prev) or prev in _NOT_A_NOUN or prev in _REL_PRONOUNS:
            continue
        # the pronoun must directly follow the noun phrase (only whitespace between)
        if text[words[i - 1][2]:words[i][1]].strip():
            continue
        taken = []
        for ww, ss, ee in words[i + 1:]:
            if not re.fullmatch(r"[^\W_][\w'-]*", ww) or ww in _CLAUSE_END or len(taken) >= _REL_MAX_WORDS:
                break
            taken.append((ss, ee))
        if taken:
            clause = text[taken[0][0]:taken[-1][1]]
            # a second change word inside the clause is a second imperative ("adds users fix it")
            if sum(1 for cw in _words(clause) if _is_change_word(cw)) > 1:
                continue
            spans.append((taken[0][0], taken[min(_REL_WINDOW, len(taken)) - 1][1], text[taken[-1][1]:]))
    return spans


def _read_only_relative_clause(policy: "ClaudeModelPolicy", goal: str, impl: TaskClass) -> Optional[TaskClass]:
    """The explore class when `goal` is a lookup whose only implement keywords sit in relative clauses."""
    explore = policy.task_classes.get("explore")
    if explore is None or impl.name != "implement":
        return None
    text = " " + re.sub(r"\s+", " ", _fold(goal)).strip() + " "
    if not _READ_ONLY_START.match(text.strip()):
        return None
    clauses = _relative_clause_spans(text)
    matches = [sp for kw in impl.keywords for sp in _keyword_spans(_fold(kw), text)]
    if not matches or not clauses:
        return None
    if not all(any(cs <= s and e <= ce for cs, ce, _t in clauses) for s, e in matches):
        return None
    # nothing that could be a change request may follow the clause: only closing punctuation or one
    # full match of the anchored read-only continuations (allowlist)
    for _cs, _ce, tail in clauses:
        if re.fullmatch(r"[\s.,;:!?)\]\"'`-]*", tail):
            continue
        if _READ_ONLY_TAIL.fullmatch(tail):
            continue
        return None
    for tc in policy.task_classes.values():
        if tc.name in _READ_ONLY_CLASSES or tc.name == impl.name:
            continue
        if any(_keyword_spans(_fold(kw), text) for kw in tc.keywords):
            return None
    return explore


# -- routing ---------------------------------------------------------------

def _implementer_deferral(policy: ClaudeModelPolicy, task_class: str, risk: str, floor: Optional[str],
                          goal: str) -> bool:
    """True when the risk floor moves from an implementation worker to its mandatory verifier.

    Policy `rules.implementer_risk_floor` = {"classes", "max_risk", "never_for_stems"}. Needs a
    verifier model at or above the floor and security work to require one; the risk must not exceed
    max_risk (critical stays on the floor) and no live-operation stem may appear in the goal. A stem
    matches at the start of a word with no right boundary ("delet" hits deleting, deletion;
    "deploy" hits deployment; "production" hits production-db), so an inflected form keeps Opus.
    """
    rule = policy.rules.get("implementer_risk_floor") or {}
    if not floor or not rule or task_class not in rule.get("classes", ()):
        return False
    max_risk = rule.get("max_risk", "high")
    if max_risk not in RISK_LEVELS or RISK_LEVELS.index(risk) > RISK_LEVELS.index(max_risk):
        return False
    if not (policy.verifier_model and policy.rules.get("security_requires_independent_verifier")
            and policy.rank(policy.verifier_model) >= policy.rank(floor)):
        return False
    text = " " + re.sub(r"\s+", " ", goal.lower()) + " "
    stems = [str(k).lower() for k in rule.get("never_for_stems", ())]
    return not any(re.search(rf"(?<![^\W_]){re.escape(k)}", text) for k in stems if k)


def route(
    policy: ClaudeModelPolicy,
    goal: str,
    *,
    input_tokens: int = 20_000,
    output_tokens: int = 4_000,
    risk: str = "medium",
    requested_model: Optional[str] = None,
    for_subagent: bool = False,
    role: Optional[str] = None,
) -> ModelRouteDecision:
    """Route one piece of work. `role` is the spawn's job when the caller knows it: "implementer"
    (a worker subagent: routed as implement whatever its brief says) or "reviewer" (never below
    the verifier model). None classifies from the text alone."""
    if risk not in RISK_LEVELS:
        raise ValueError(f"risk must be one of {RISK_LEVELS}")
    if role not in (None, "implementer", "reviewer"):
        raise ValueError("role must be None, 'implementer' or 'reviewer'")
    if requested_model is not None and requested_model not in policy.models:
        raise ModelRoutingPolicyError(f"requested model '{requested_model}' is not in the policy")
    if requested_model == "fable" and policy.rules.get("fable_main_session_allowed") is False:
        raise ModelRoutingPolicyError(
            "Fable is reserved for the read-only fable-consultant subagent; main-session routing stays on Opus"
        )

    applied: list[str] = []
    detected, risk_hits = detect_risk(policy, goal)
    if RISK_LEVELS.index(detected) > RISK_LEVELS.index(risk):
        applied.append(f"risk_detected:{detected}({', '.join(risk_hits[:3])})")
        risk = detected
    tc, hits = classify(policy, goal)
    if tc is None:
        task_class = "unclassified"
        confidence = str(policy.rules.get("unclassified_confidence", "low"))
        model, effort, subagent = policy.default_model, policy.default_effort, None
        rationale = "No task-class keyword matched; routed to the policy default rather than guessed cheaper."
        applied.append("unclassified->default")
    else:
        if role != "implementer":
            lookup = _read_only_relative_clause(policy, goal, tc)
            if lookup is not None:
                applied.append("intent:read_only_relative_clause(implement->explore)")
                tc = lookup
                hits = classify_hits(tc, goal)
        task_class, confidence = tc.name, "high" if len(hits) > 1 else "medium"
        model, effort, subagent, rationale = tc.model, tc.effort, tc.subagent, tc.rationale

    # A worker spawn is implementation work whatever words its brief uses ("the reviewer will verify..."):
    # a class pricier than implement (review, design, frontier, unclassified) is routed as implement;
    # a cheaper one (explore, summarize) keeps its cheaper model.
    impl = policy.task_classes.get("implement")
    if role == "implementer" and impl is not None and task_class != "implement"             and policy.rank(model) > policy.rank(impl.model):
        tc = impl
        applied.append(f"role:implementer({task_class}->implement)")
        task_class, model, effort, subagent, rationale = tc.name, tc.model, tc.effort, tc.subagent, tc.rationale

    # Risk floor can only raise the tier. Exception (owner rule 2026-10-16): an implementation worker
    # on risky *code* stays on its class model when an independent verifier at or above the floor is
    # mandatory afterwards; the floor then binds the verifier and the main-session design, not the
    # worker. A live operation (production, deploy, delete, rotate ...) is never deferred: a review
    # after the fact cannot undo it.
    floor = policy.rules.get("risk_floor", {}).get(risk)
    deferred = _implementer_deferral(policy, task_class, risk, floor, goal)
    deferred_min = model if deferred else None  # risky code: never below the implementer class model
    if deferred:
        applied.append(f"risk_floor_deferred_to_verifier:{risk}->{floor}")
        levels = policy.models[model].effort_levels
        if "high" in levels and levels.index(effort) < levels.index("high"):
            effort = "high"
            applied.append(f"risk_effort:{risk}->high")
        floor = None
    if floor and policy.rank(floor) > policy.rank(model):
        applied.append(f"risk_floor:{risk}->{floor}")
        model = floor
        # The class subagent is pinned to a cheaper model: the risky work stays in the main session.
        subagent = None
    if floor:
        # A class whose own model already meets the floor (review -> vault-reviewer on Opus) keeps
        # its subagent: verification runs in a fresh context, not in the main transcript. Either
        # way the effort is one where edge cases get looked at.
        levels = policy.models[model].effort_levels
        if "high" in levels and levels.index(effort) < levels.index("high"):
            effort = "high"
            applied.append(f"risk_effort:{risk}->high")

    # Generic routing never assigns Fable; the explicit consultant exception lives in the Agent hook.
    if for_subagent and policy.rules.get("fable_never_for_subagents") and model == "fable":
        applied.append("fable_never_for_subagents->opus")
        model = "opus"

    # Explicit request wins over classification but still cannot go below the risk floor.
    if requested_model is not None:
        if floor and policy.rank(requested_model) < policy.rank(floor):
            applied.append(f"requested:{requested_model} rejected below risk floor {floor}")
        elif deferred_min and policy.rank(requested_model) < policy.rank(deferred_min):
            applied.append(f"requested:{requested_model} rejected below {deferred_min} on risky code")
        else:
            applied.append(f"requested:{requested_model}")
            model = requested_model
            if effort not in policy.models[model].effort_levels:
                effort = policy.models[model].default_effort

    # Independent verifier: high/critical risk and security work always get one, on the policy's
    # verifier model (Opus, the vault-reviewer subagent, in a fresh context). A review-class task
    # is itself the verification, so it gets none. Fable is never a verifier.
    verifier: Optional[str] = None
    is_security = bool(risk_hits) or any(k in hits for k in ("security", "threat", "vulnerability", "audit", "securitate", "vulnerabilitate"))
    if role == "reviewer" and policy.verifier_model and policy.rank(model) < policy.rank(policy.verifier_model):
        applied.append(f"role:reviewer->{policy.verifier_model}")
        model = policy.verifier_model
    needs_verifier = task_class != "review" and role != "reviewer" and (
        RISK_LEVELS.index(risk) >= RISK_LEVELS.index("high")
        or (is_security and policy.rules.get("security_requires_independent_verifier"))
    )
    if needs_verifier and policy.verifier_model:
        verifier = policy.verifier_model
        applied.append(f"independent_verifier->{verifier}")

    escalate_to = policy.higher_tier(model)
    if for_subagent and escalate_to == "fable":
        escalate_to = None  # the main session, not a subagent, would take that step
    if escalate_to == "fable" and task_class != "frontier":
        escalate_to = None  # generic routing never escalates to the read-only Fable consultant

    est = estimate_cost(policy, model, input_tokens, output_tokens)
    on_fable = estimate_cost(policy, "fable", input_tokens, output_tokens)
    return ModelRouteDecision(
        goal=goal,
        task_class=task_class,
        confidence=confidence,
        model=model,
        model_id=policy.models[model].model_id,
        effort=effort,
        subagent=subagent if for_subagent or subagent else None,
        rationale=rationale,
        applied_rules=tuple(applied),
        verifier_model=verifier,
        escalate_to=escalate_to,
        estimated_cost_usd=est.usd,
        cost_on_fable_usd=on_fable.usd,
        savings_vs_fable_usd=round(on_fable.usd - est.usd, 6),
        matched_keywords=hits,
    )
