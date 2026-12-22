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
from functools import cached_property
from itertools import islice
from pathlib import Path
from typing import Any, Iterable, Iterator, Mapping, Optional

ROOT = Path(__file__).resolve().parents[3]
DEFAULT_POLICY_PATH = ROOT / "04_CONFIG" / "claude_model_routing.json"

RISK_LEVELS = ("low", "medium", "high", "critical")


class ModelRoutingPolicyError(ValueError):
    pass


# -- text normaliser and matcher ---------------------------------------------
# Keywords, risk words and stems are all compared through fold_text() on both sides, so a spelling seen by
# one check cannot be missed by another.

# Characters nobody reads as a letter: zero-width ones and the trade marks, which NFKD would spell out ("tm").
_INVISIBLE = re.compile("[\u2120\u2122\u00ad\u034f\u061c\u115f\u1160\u180b-\u180f\u200b-\u200f\u202a-\u202e\u2060-\u206f"
                        "\ufe00-\ufe0f\ufeff\U000e0000-\U000e01ef]")
_COMBINING = re.compile("[\u0300-\u036f\u1ab0-\u1aff\u1dc0-\u1dff\u20d0-\u20ff]+")
# Letters NFKD leaves alone that read as a Latin one (Cyrillic, Greek, dotless i ...), and typographic marks.
_LOOKALIKES = str.maketrans(
    "\u0430\u0432\u0435\u043a\u043c\u043d\u043e\u0440\u0441\u0442\u0443\u0445\u0455\u0456\u0458\u0501\u051b\u051d\u04bb\u04cf"
    "\u03b1\u03b2\u03b5\u03b9\u03ba\u03bd\u03bf\u03c1\u03c4\u03c5\u03c7\u0131\u0251\u0261\u00f8\u0142\u0111",
    "abekmhopctyxsijdqwhl" "abeikvoptuxiagold",
) | dict.fromkeys(map(ord, "\u2018\u2019\u201a\u201b\u02bc\u2032"), "'") | dict.fromkeys(
    map(ord, "\u201c\u201d\u201e\u201f\u00ab\u00bb"), '"') | dict.fromkeys(
    map(ord, "\u2010\u2012\u2212"), "-") | dict.fromkeys(map(ord, "\u2013\u2014\u2015"), " - ")


def fold_text(text: str, invisible: str = "") -> str:
    """Lower case without diacritics (comma-below, cedilla and decomposed alike), look-alike letters as
    Latin, straight quotes, a dash between clauses told apart from a hyphen, single spaces; a line break stays
    one newline because a sentence can end there. `invisible` replaces zero-width characters (dropped by default)."""
    out = str(text).lower()
    if not out.isascii():
        out = _COMBINING.sub("", unicodedata.normalize("NFKD", _INVISIBLE.sub(invisible, out))).lower()
        if not out.isascii():
            out = out.translate(_LOOKALIKES)
    out = re.sub(r"\r\n?|[\v\f\x85\u2028\u2029]", "\n", out)
    out = re.sub(r" {2,}", " ", re.sub(r"[^\S\n ]+", " ", out))
    return re.sub(r" ?\n[ \n]*", "\n", out)


def _is_word(ch: str) -> bool:
    return ch.isalnum() or ch == "_"


def _spans(needle: str, text: str) -> Iterator[tuple[int, int]]:
    """Spans of `needle` in folded `text` at word boundaries on both ends. A hyphen is a boundary, so the
    Romanian article and pronoun forms match too ("bug-ul", "testele-lor")."""
    i = text.find(needle) if needle else -1
    while i >= 0:
        end = i + len(needle)
        if not (i and _is_word(needle[0]) and _is_word(text[i - 1])) and not (
                end < len(text) and _is_word(needle[-1]) and _is_word(text[end])):
            yield i, end
        i = text.find(needle, i + 1)


def _has(needle: str, text: str) -> bool:
    return next(_spans(needle, text), None) is not None


def _starts_a_word(stem: str, text: str) -> bool:
    i = text.find(stem)
    while i > 0 and text[i - 1].isalnum():
        i = text.find(stem, i + 1)
    return i >= 0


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

    @cached_property
    def folded_keywords(self) -> dict[str, tuple[str, ...]]:
        """A listed phrase is also known in the plural and negated ("root causes", "why doesn't")."""
        listed = _by_folded_form(self.keywords)
        phrases = {kw: spellings for kw, spellings in listed.items() if " " in kw or "-" in kw}
        return {kw + tail: spellings for tail in ("s", "n't", "nt") for kw, spellings in phrases.items()} | listed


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


def _by_folded_form(keywords: Any) -> dict[str, tuple[str, ...]]:
    """Folded form -> the spellings the policy lists for it, so one word is counted once."""
    out: dict[str, tuple[str, ...]] = {}
    for kw in keywords:
        out[fold_text(kw)] = out.get(fold_text(kw), ()) + (str(kw).lower(),)
    return out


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
        self.folded_risk = {level: _by_folded_form(kws) for level, kws in self.risk_keywords.items()}
        # Word-start stems of live operations; the verbs among them are the ones a brief can negate.
        floor_rule = self.rules.get("implementer_risk_floor") or {}
        self.live_stems = tuple(dict.fromkeys(f for k in floor_rule.get("never_for_stems", ()) if (f := fold_text(k))))
        verbs = "|".join(re.escape(k) for k in self.live_stems if re.fullmatch(r"(?!prod)[a-z][a-z-]*", k))
        self.prohibition = re.compile(_prohibition(verbs)) if verbs else None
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
_CLASS_WINDOW = (3000, 1500)  # class scoring reads the start and the end of a long text; risk reads all of it
# "run the end-to-end tests": a kind of test, not the scope of the work
_E2E = r"(?:end[- ]to[- ]end|e2e|cap[- ]coada)"
_E2E_TESTS = re.compile(rf"\b{_E2E}(?= (?:[\w-]+ )?(?:test|suite))|(\btest\w*(?:-\w+)?) {_E2E}\b")

def _class_window(goal: str) -> str:
    head, tail = _CLASS_WINDOW
    return goal if len(goal) <= head + tail else goal[:head] + "\n" + goal[-tail:]


def _class_text(window: str) -> str:
    return _E2E_TESTS.sub(lambda m: m.group(1) or "", fold_text(window).strip())


def _keyword_hits(tc: TaskClass, text: str, goal: str) -> tuple[str, ...]:
    """Keywords of one class found in folded `text`, each once and in the spelling the user typed."""
    lowered = goal.lower()
    found = {next((s for s in spellings if _has(s, lowered)), spellings[0])
             for folded, spellings in tc.folded_keywords.items() if _has(folded, text)}
    return tuple(kw for kw in tc.keywords if kw in found)


def _count(hits: tuple[str, ...]) -> int:
    return sum(2 if (" " in h or "-" in h) else 1 for h in hits)


def _decide_class(policy: "ClaudeModelPolicy", goal: str) -> tuple[Optional[str], tuple[str, ...], Optional[str]]:
    """(class name or None, words that decided it, "intent:..." rule when it overruled the keyword count)."""
    goal = _class_window(goal)
    text = _class_text(goal)
    hits = {name: _keyword_hits(tc, text, goal) for name, tc in policy.task_classes.items()}
    counted = max((n for n in hits if hits[n]), default=None,
                  key=lambda n: (_count(hits[n]), policy.rank(policy.task_classes[n].model)))
    if counted in _READ_ONLY_CLASSES and "implement" in policy.task_classes:
        change = _change_after_lookup(_blank(text, _cleanup_spans(text)))
        if change:
            return "implement", hits["implement"] or (change,), f"intent:change_after_lookup({counted}->implement)"
    return counted, hits[counted] if counted else (), None


def _change_after_lookup(text: str) -> Optional[str]:
    """The first change order standing where a second order can start ("... si rezolv-o", "and correct it").
    Explore and summarize run on a read-only agent, so such a prompt is not theirs."""
    for m in _ORDER_START.finditer(text):
        word, clitic, after = m["verb"], m["clitic"], text[m.end("clitic"):m.end("clitic") + 60]
        if _NO_CHANGE.match(word + clitic + after):
            continue
        # "corecteaz-o": the verb loses its last vowel before the pronoun
        if (word in _CHANGE_ORDERS or clitic == "-o" and word + "a" in _CHANGE_ORDERS or _WITH_ITS_OBJECT.fullmatch(word + clitic)
                or word in _NOUN_OR_ORDER and not _NOUN_AHEAD.match(after)):
            return word
        if word in _LIGHT_ORDERS and not _READ_ONLY_PRODUCT.match(clitic + after):
            return word
    return None


def classify(policy: ClaudeModelPolicy, goal: str) -> tuple[Optional[TaskClass], tuple[str, ...]]:
    """Return the best-matching task class and the words that matched.

    Each matched keyword counts once; multi-word keywords count double (they are more specific). Ties are
    broken toward the *more capable* model, so an ambiguous goal never lands on a cheaper tier by accident.
    A lookup that goes on to order a change is an implementation. No match -> (None, ()).
    """
    name, hits, _rule = _decide_class(policy, goal)
    return (policy.task_classes[name] if name else None), hits


def classify_hits(tc: TaskClass, goal: str) -> tuple[str, ...]:
    """Keywords of one class that match `goal` (the matching rule of classify())."""
    window = _class_window(goal)
    return _keyword_hits(tc, _class_text(window), window)


# -- risk ---------------------------------------------------------------------
# Read from the WHOLE text: a critical operation is as critical on page three of a brief.

# "Do not commit, do not push, do not deploy.", "- nu sterge nimic": live operations that the brief plainly rules out.
# Set aside only when a whole sentence or list item is nothing but such prohibitions: negated verbs, bare or with a
# universal object. One more word on either side ("admins: do not delete", "it starts and does not delete", "... by
# hand"), an exception right after it, or the same operation under another name elsewhere, and the risk stays.
# What the rest of the text orders is judged on its own words.
_ITEM = r"(?:[*-]|\d+[.)]) "
_LABEL = (r"(?:(?:the|our|my|hard|ground|general|strict|owner|owner's|project|repo|repository|working|safety|other) ){0,2}+"
          r"(?:constraints?|rules?|restrictions?|limits|boundaries|important|notes?|safety"
          r"|reguli|regula|restrictii|constrangeri|limite|atentie|nota)(?: \([^()\n]{0,40}\))?")
_HEADING = (rf"(?:{_LABEL}|(?:context|background|tasks?|goals?|steps|scope|files|requirements|deliverables?|acceptance(?: criteria)?|output"
            r"|report|plan|instructions|what to do|to ?do|checklist|sarcina|pasi|cerinte|fisiere|raport|instructiuni|ce ai de facut)(?: \d+)?)")
_NOT = (r"(?:(?:you )?(?:must|should|may) not|do not|don't|dont|never|(?:sa )?nu)"
        r"(?: (?:ever|run|do|make|a|an|any|fa|face|faci|faceti|da|dai|dati|un|vreun|niciun)\b){0,4}+ ")
_ALSO_RULED_OUT = ("commit|push|merge|tag|rebase|edit|modify|change|write|rename|move|touch|upload|add|remove|overwrite"
                   "|amend|revert|reset|comit|modific|schimb|scri|cre|mut|redenum|instal|adaug|elimin|suprascri")
_UNIVERSAL = r"(?: (?:anything(?: at all)?|any files?|files|nimic|fisiere|niciun fisier|nici un fisier)\b)?+"


def _prohibition(verbs: str) -> str:
    """Pattern of one sentence made of negated `verbs` only. "never deletes" describes, it does not order; "do not
    merge, rebase and push" may mean "rebase and push instead", so only an "or" list is read as all negated."""
    verb = rf"(?:{verbs}|{_ALSO_RULED_OUT})\w*+(?<!s)(?<!ed)(?<!ing)(?!-){_UNIVERSAL}"
    clause = rf"{_NOT}{verb}(?:(?:, {verb}){{0,8}}+,? (?:or|nor|sau|nici) {verb}|(?: ?/ ?{verb}){{1,8}}+)?+"
    return (rf"(?<!\S)\**(?:{_LABEL}\**:\** )?(?:(?:please|te rog|va rog),? )?{clause}(?:[,;]? (?:(?:and|si) )?{clause}){{0,12}}+"
            r"(?:,? (?:please|te rog|va rog|thanks|thank you|multumesc)\b)?\**")


_SENTENCE_REACH = 240  # characters read on each side of a sentence; past them the risk stays
_MOST_EXEMPT = 40  # sentences judged per text, more than any brief holds; past them the risk stays and time is bounded
_ENDED = re.compile(r"[.!?][*)]*[ \n]\Z")
_CLOSED = re.compile(r"[.!][*)]*(?=\s|\Z)|\s*\Z")
_BETWEEN = re.compile(rf"[.!]?[\s*)]*(?:{_ITEM})?")
_ITEM_LINE = re.compile(_ITEM)
_LABEL_LINE = re.compile(rf"(?:^|\n)[#* ]*{_LABEL}[:.* ]*\n\Z")
_HEADING_LINE = re.compile(rf"(?:^|\n)[#* ]*{_HEADING}[:* ]*\n\Z")
# An item without a full stop ends where the next line starts with an order; a bare noun there may be its sublist, and
# "read", "run" or "test" is a noun as well unless a small word follows.
_NEXT_ORDER = re.compile(
    rf"\**\n(?:{_ITEM})?\**(?:{_NOT}|(?:run|test|check|review|report|list|note|commit|change|update|read|write|work|fix|return|make|finish|answer)"
    r" (?:the|an?|all|only|it|them|in|on|with|every|each|what|back|to|your|any|pytest|tests?)\b|(?:keep|stop|reply|add|ensure|verify"
    r"|implement|follow|stay|explain|ruleaza|raporteaza|opreste|pastreaza|lucreaza|respecta|verifica|testeaza|raspunde|citeste|scrie"
    r"|adauga|implementeaza|repara|noteaza) )"
)
# What gives the operation back: right after it an exception, a condition, the other objects or another way ...
_NEXT = rf"[.!]?[\s*)#]*(?:{_ITEM})?\**(?:(?:and|but|then|so|also|si|dar|iar|apoi|ci) )?"
_GIVEN_BACK = re.compile(
    rf"{_NEXT}(?:except\w*|with (?:\w+ ){{0,3}}exception|that is|apart|aside|besides|excluding|unless|until|till|at least|not (?:before|until|yet)"
    r"|yet|for now|later|tomorrow|only|just|if|when|once|after|as soon as|wait|instead|otherwise|else|or|use|let|leave|actually|yes"
    r"|no,? wait|sorry|correction|edit:|however|still|but|(?:all )?(?:the )?(?:others?|rest|remaining)|every(?:thing|one|body) else"
    r"|decat|in ?afara|cu (?:o )?(?:singura )?excepti\w*|mai putin|doar|numai|abia|cel putin|deocamdata|inca|maine|mai tarziu|pana|daca"
    r"|cand|dupa|imediat ce|asteapta|altfel|in schimb|sau|ori|dar|insa|foloseste|folositi|folosim|lasa|de fapt|totusi|scuze|pardon"
    r"|corectie|ba|in rest|(?:pe |toate |toti )?(?:ceilalti|celelalte|celalalt|cealalta|altii|altele|restul))(?!\w)"
)
# ... unless it only says what the agent edits or when it reports ...
_AND_REPORT = re.compile(
    rf"{_NEXT}(?:let (?:me|us) know\b|(?:only|just|doar|numai) (?:edit|touch|change|modify|read|report|work|write|create|return|answer"
    r"|modifica|citeste|scrie|raporteaza|editeaza|atinge)\b|(?:if|when|once|after|as soon as|daca|cand|dupa|imediat ce) [^,.!?;:\n]{1,80}, "
    r"(?:then |atunci |apoi )?(?:please |te rog )?(?:report|stop|tell|say|ask|note|let (?:me|us) know|reply|return"
    r"|raporteaza|opreste|spune|intreaba|anunta|scrie)\b)"
)
# ... or anywhere a withdrawal, or the same operation under a name that is no risk word by itself.
_TAKEN_BACK = re.compile(
    r"\b(?:never ?mind|scratch that|changed my mind|on second thoughts?|kidding|go ahead|anyway|no longer appl(?:y|ies)"
    r"|(?:disregard|ignore|forget) (?:that|this|the (?:above|previous|last|rules?))|razgand\w*|ba da|glumesc|da-i drumul|las-o balta"
    r"|nu mai (?:e|este|sunt) valabil[aei]?)\b"
)
_BY_ANOTHER_NAME = (
    (re.compile(r"delet|sterg|purg|wipe|destroy"),
     re.compile(r"\b(?:remov(?:e|es|ing)|eras(?:e|es|ing)|truncat(?:e|es|ing)|get rid|(?:clear|empty|drop|flush) (?:the|all|them|it|out|every|old)"
                r"|golest[ei]|golim|elimin[aiu]?|scoate(?:-i|-l|-le|-o)?|scoti|arunc[aio]?|curata-\w+)\b")),
    (re.compile(r"deploy|release|publi|migrat|lans"),
     re.compile(r"\b(?:ship(?:s|ping|ped)?|roll(?:s|ing|ed)? (?:it |them |this )?out|rollout|go(?:es|ing)? live|(?:the|our|to|in|on|pe) live|proceed"
                r"|livreaz[ai]|livrezi|lanseaz[ai](?:-\w+| in\b)|publica-\w+)\b")),
)
# Romanian drops the subject: "nu sterge nimic" on its own is an order only after another one; it may as well be the
# fault reported ("it deletes nothing").
_LONE_NU = re.compile(r"\**nu (?:(?!\bnu\b).)*")
_MAKE = (r"implementeaza|adauga|scrie|creeaza|construieste|genereaza|refactorizeaza|redenumeste|actualizeaza|documenteaza|fa|vreau"
         r"|implement|add|write|create|build|refactor|rename|update|document")
_LAST_ORDER = r"(?:^|[.!?\n] ?)(?:please |te rog |va rog |acum |now |apoi |then )?(?:{})\b[^.!?\n]*[.!?]?[*)]*[ \n]\Z"
_MAKE_ORDER = re.compile(_LAST_ORDER.format(_MAKE))
_ANY_ORDER = re.compile(_LAST_ORDER.format(_MAKE + "|fix|repair|correct|test|run|make|change|return|report|reply|repara|corecteaza|testeaza|ruleaza"))
_FAULT_NEXT = re.compile(rf"{_NEXT}(?:repar|corect|depan|rezolv|fix|vezi|verific|afl|gases|de ce|ce |why|what|find|check)")


def _stands_alone(text: str, start: int) -> bool:
    """Whether the prohibition at `start` opens a sentence or a list item that nothing above it governs."""
    line = text.rfind("\n", 0, start) + 1
    item = _ITEM_LINE.fullmatch(text, line, start)
    if start - line > 1 and not item:
        return bool(_ENDED.search(text, max(line, start - 6), start))
    if not line or _LABEL_LINE.search(text, max(0, line - 120), line):
        return True
    if not item:
        return bool(_ENDED.search(text, max(0, line - 6), line))
    intro = text.rfind(":\n", 0, line)  # the list, or a line wrapped inside it, can hang on what a line with a colon says
    if intro >= 0 and not _HEADING_LINE.search(text, max(0, intro - 120), intro + 2):
        return False
    for _ in range(_MOST_EXEMPT):  # up to the line above the list
        above = text.rfind("\n", 0, line - 1) + 1
        if not _ITEM_LINE.match(text, above):
            break
        if not above:
            return True
        line = above
    else:
        return False
    if _HEADING_LINE.search(text, max(0, line - 120), line):
        return True
    return bool(_ENDED.search(text, max(0, line - 6), line) and _ANY_ORDER.search(text, max(0, line - _SENTENCE_REACH), line))


# "delete every temporary file you created": the agent's own leftovers, a clause every brief carries. The object
# may hold only these harmless words, must name files, and each part of it must say that they are temporary or
# made by the agent. "Your files" and "the files it created" can be anybody's data.
_CLEANUP_FILES = r"(?:files?|folders?|logs?|outputs?|screenshots?|leftovers?|artifacts?|fisierele|fisiere|folderele|logurile|resturile)"
_CLEANUP_ALL = r"(?:the|all|any|every|each|toate|orice)"
_CLEANUP_CLAUSE = re.compile(
    r"\b(?:delete|remove|sterge|stergi|stergeti)"
    rf"(?P<what>(?:(?:, ?| ?/ ?| )(?:{_CLEANUP_FILES}|{_CLEANUP_ALL}|of|and|or|your|own|temp|temporary|scratch|collected"
    r"|untracked|unused|you|have|that|which|created|made|generated|produced|left|behind|before|finishing|finish|when|done"
    r"|directly|si|sau|temporare|proprii|colectate|tale|pe|care|le-ai|creat|facut|generat|la|final)(?![\w-]))++)"
    r"(?P<end>[.;!)](?=\s|$)|, ?|(?=\n)|$)"
)
_CLEANUP_PART = re.compile(rf"(?:, ?| ?/ ?| )(?:(?:and|or|si|sau) )?(?={_CLEANUP_ALL}\b)")
_CLEANUP_ITEM = re.compile(r"[,/]|\b(?:and|or|si|sau)\b")
_CLEANUP_MADE = re.compile(r"\b(?:you(?: have)? (?:created|made|generated|produced|left behind)|le-ai (?:creat|facut|generat))\b")
_CLEANUP_TEMP = re.compile(r"\b(?:temp|temporary|scratch|temporare)\b")
_CLEANUP_OWNER = re.compile(r"\b(?:your|own|tale|proprii)\b")
_CLEANUP_LABEL = re.compile(r"\b(?:clean[ -]?up(?: after yourself)?|curatenie(?: la final)?|regula sfanta): ?[^\n]*$")
_CLEANUP_NEXT = r"(?:(?:and |then |si |apoi )*(?:stop|close|report|run|return|opreste|inchide|raporteaza|ruleaza)\b)"
_CLEANUP_NEXT_ORDER = re.compile(
    rf" ?(?:$|{_CLEANUP_NEXT}(?![^\n.!?;]*(?:,|\b(?:and|then|si|apoi)) (?:{_CLEANUP_ALL}|tabela|tabelele|baza)\b))")
# What follows can still stretch the delete ("The users table too.", "- the backups", "Users table."): it starts
# like a list item, points back, or is too short to be a sentence of its own.
_CLEANUP_GOES_ON = re.compile(
    rf"(?:\s|[*>-] |\d+[.)] )*(?!{_CLEANUP_NEXT})(?:(?:then|next|after that|afterwards|apoi|dupa aceea|pe urma)[,:]? )?"
    rf"(?:(?:{_CLEANUP_ALL}|and|or|both|plus|si|sau|precum|tot|toti|tabela|tabelele|baza)\b"
    r"|[^\n.!?;]*\b(?:too|also|as well|same|likewise|including|even|la fel|asemenea|inclusiv|de asemenea)\b"
    r"|(?:[^\s.!?;]+ ?){1,3}(?:[.!?;\n]|$))"
)
_LIST_BELOW = re.compile(r"\n(?:[*>-]|\d+[.)]) ")
_IN_LIST = re.compile(r"(?:^|\n)(?:[*>-]|\d+[.)]) $")

# A keyword ends at a word end that is not a hyphenated name ("security-reviewer"), article forms excepted.
_NAME_TAIL = re.compile(r"-(?!(?:ul|ului|uri|urile|urilor|le|lor|l|o|a|i)\b)\w")


def _blank(text: str, spans: Iterable[tuple[int, int]]) -> str:
    parts, at = [], 0
    for start, end in spans:
        parts += text[at:start], " " * (end - start)
        at = end
    return "".join(parts) + text[at:]


def _negated_spans(policy: ClaudeModelPolicy, text: str) -> list[tuple[int, int]]:
    """Prohibitions that are plainly in force. Those that follow each other are judged as one: what gives back the
    last of them gives back all."""
    if not policy.prohibition or not any(w in text for w in ("not ", "n't ", "dont ", "never ", "nu ")) or _TAKEN_BACK.search(text):
        return []
    runs: list[list[tuple[int, int]]] = []
    for m in islice(policy.prohibition.finditer(text), _MOST_EXEMPT):
        start, end = m.span()
        closed = _CLOSED.match(text, end) or (
            _NEXT_ORDER.match(text, end) and _ITEM_LINE.fullmatch(text, text.rfind("\n", 0, start) + 1, start))
        if closed and _stands_alone(text, start):
            if not runs or not _BETWEEN.fullmatch(text, runs[-1][-1][1], start):
                runs.append([])
            runs[-1].append((start, end))
    runs = [run for run in runs if not _given_back(text, run)]
    if not runs:
        return []
    rest = _blank(text, (span for run in runs for span in run))
    rest = _blank(rest, _cleanup_spans(rest))
    renamed = [kind for kind, names in _BY_ANOTHER_NAME if names.search(rest)]
    return [span for run in runs if not any(kind.search(text, run[0][0], run[-1][1]) for kind in renamed) for span in run]


def _given_back(text: str, run: list[tuple[int, int]]) -> bool:
    start, end = run[0][0], run[-1][1]
    if _GIVEN_BACK.match(text, end) and not _AND_REPORT.match(text, end):
        return True
    return bool(len(run) == 1 and _LONE_NU.fullmatch(text, start, end) and (
        _FAULT_NEXT.match(text, end) or not _MAKE_ORDER.search(text, max(0, start - _SENTENCE_REACH), start)))


def _cleanup_spans(text: str) -> Iterator[tuple[int, int]]:
    for m in islice(_CLEANUP_CLAUSE.finditer(text), _MOST_EXEMPT):
        what, after = m["what"], text[m.end():m.end() + _SENTENCE_REACH]
        if not re.search(rf"\b{_CLEANUP_FILES}\b", what):
            continue
        if not all(_CLEANUP_MADE.search(p) or all(_CLEANUP_TEMP.search(i) for i in _CLEANUP_ITEM.split(p))
                   for p in _CLEANUP_PART.split(what) if p):
            continue
        if not (_CLEANUP_MADE.search(what) or _CLEANUP_OWNER.search(what)):
            reach = max(0, m.start() - _SENTENCE_REACH)
            if not _CLEANUP_LABEL.search(text[max(reach, text.rfind("\n", reach, m.start()) + 1):m.start()]):
                continue
        if _LIST_BELOW.match(after) and not _IN_LIST.search(text[max(0, m.start() - 6):m.start()]):
            continue  # "delete your temp files" as the head of a list
        if _CLEANUP_NEXT_ORDER.match(after) if m["end"].startswith(",") else not _CLEANUP_GOES_ON.match(after):
            yield m.span()


def risk_text(policy: ClaudeModelPolicy, goal: str, invisible: str = "") -> str:
    """The folded text that risk is read from: all of `goal` minus directly negated live operations ("do not
    deploy", "nu sterge") and the clause telling an agent to delete its OWN temporary files.

    For callers that look for risk words themselves (the agent gate). It errs toward risk: "do not hesitate to
    delete production", "do not deploy before the tests" and "delete your temp files and the users table" come
    back unchanged."""
    text = fold_text(goal, invisible)
    text = _blank(text, _negated_spans(policy, text))
    return _blank(text, _cleanup_spans(text))


def _risk_readings(policy: ClaudeModelPolicy, goal: str) -> list[str]:
    """A zero-width character may hide inside a word or stand between two: both readings count."""
    fillers = ("", " ") if _INVISIBLE.search(goal) else ("",)
    return [f" {risk_text(policy, goal, filler)} ".replace("\n", " ") for filler in fillers]


def _names_risk(keyword: str, text: str) -> bool:
    """A phrase matches as it is, whatever follows ("drop tables", "force-pushed", "rm -rfv"); a single word
    only as a whole word."""
    if " " in keyword or "-" in keyword:
        return keyword in text
    return any(text[s - 1] != "-" and not _NAME_TAIL.match(text, e) for s, e in _spans(keyword, text))


def _scan_risk(policy: ClaudeModelPolicy, texts: list[str]) -> tuple[str, tuple[str, ...]]:
    best, hits = "medium", ()
    for level in ("high", "critical"):
        found = tuple(spellings[0] for folded, spellings in policy.folded_risk.get(level, {}).items()
                      if any(_names_risk(folded, t) for t in texts))
        if found:
            best, hits = level, hits + found
    return best, hits


def detect_risk(policy: ClaudeModelPolicy, goal: str) -> tuple[str, tuple[str, ...]]:
    """Highest risk level whose words appear in the goal, with the matching words.

    Returns ("medium", ()) when nothing matches: the policy default, never "low" by silence.
    """
    return _scan_risk(policy, _risk_readings(policy, goal))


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
    "correct", "adjust", "ajust", "alter", "rotat", "reset", "resolv", "rezolv", "solv", "extend", "extind",
)
_CHANGE_WORDS = frozenset({"add", "make", "fa", "set", "put", "drop", "wipe", "kill", "push", "merge", "sterge"})
# A second order in the same prompt: exact forms that address the agent, never a noun or a participle built on the
# same stem ("the writer", "created last week", "instalarile"). Kept apart from the prefixes above, which guard a
# downgrade and may be generous.
_ORDER_START = re.compile(
    r"(?:(?:\b(?:and|then|also|please|si|apoi|rog|sa|s(?=-o\b))\b(?!-[a-z]+-)(?:-(?:mi|ti|l|i|o|le|ne|va)\b)?|[,;.!?)]|[-=]>) |\n(?:[-*] )?)"
    r"(?=(?P<verb>[a-z]+)(?P<clitic>(?:-(?:mi|ti|l|i|o|le|ne|va))*)(?![\w-]))"
)
_CHANGE_ORDERS = frozenset(
    "add adjust apply create delete deploy edit implement insert install migrate modify optimize optimise overwrite refactor "
    "activeaza activezi dezactiveaza dezactivezi indreapta indrepti mareste maresti micsoreaza micsorezi "
    "purge remove rename repair replace resolve rewrite rotate solve truncate write fix "
    "adauga adaugi actualizeaza actualizezi ajusteaza ajustezi aplica aplici construieste construiesti corecteaza corectezi "
    "creeaza creezi elimina elimini extinde extinzi implementeaza implementezi inlocuieste inlocuiesti instaleaza instalezi "
    "modifica modifici modific muta muti optimizeaza optimizezi redenumeste redenumesti refactorizeaza refactorizezi repara "
    "repari rescrie rescrii reseteaza resetezi rezolva rezolvi rezolv roteste rotesti schimba schimbi schimb scrie scrii "
    "sterge stergi".split())
# Also nouns or adjectives: an order unless the clause ends there or a list or compound goes on.
_NOUN_OR_ORDER = frozenset("alter build change clear correct decrease disable drop enable extend increase kill merge move patch push reset "
                            "revert set tweak update upgrade wipe".split())
_NOUN_AHEAD = re.compile(
    r"(?:-[a-z]+)*(?: ?(?:[.,;:!?)\n]|$)| (?:and|or|by|value|version|one|script|file|log|note|step|histor|set|list|folder|target|config"
    r"|system|command|job|date|time ?stamp|order|request|entr|hook|flag|option|switch|button|state)[a-z]*\b)"
)
_WITH_ITS_OBJECT = re.compile(r"scoa?t[ei]-(?:l|o|i|le)")  # "scoate-l" takes it out, "scoate totalul" reads it out
_LIGHT_ORDERS = frozenset(("make", "put", "fa", "faci", "pune", "pui"))
_READ_ONLY_PRODUCT = re.compile(
    r"(?:-(?:mi|ne|ti|va))?(?: (?:sure|me|us|a|an|the|un|o|short|brief|scurt|scurta|mic|mica))*"
    r" (?:sure|list|table|summar|overview|inventor|report|map|lista|tabel|rezumat|sumar|inventar|raport|comparat)"
)
# a change verb that changes nothing
_NO_CHANGE = re.compile(r"[a-z]+ (?:nothing|nimic|no)\b|move on\b")
# ALLOWLIST of what may follow a relative clause: closing punctuation, or exactly one of these read-only
# continuations (folded text, optional surrounding punctuation). Any other tail keeps main's class.
_TAIL_PUNCT = r"[\s.,;:!?)\]\"'`-]*"
_READ_ONLY_TAIL = re.compile(
    rf"^{_TAIL_PUNCT}(?:and list them|and show them|(?:and )?then summari[sz]e them|and explain them|"
    rf"si listeaza-le|si arata-le|(?:si )?apoi rezuma-le){_TAIL_PUNCT}$"
)
_REL_WINDOW = 3  # an implement keyword must be one of the first words of its relative clause
_REL_MAX_WORDS = 6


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
    if explore is None or impl.name != "implement" or len(goal) > sum(_CLASS_WINDOW):
        return None
    text = " " + fold_text(goal).replace("\n", " ").strip() + " "
    if not _READ_ONLY_START.match(text.strip()):
        return None
    clauses = _relative_clause_spans(text)
    matches = [sp for kw in impl.folded_keywords for sp in _spans(kw, text)]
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
        if any(_has(kw, text) for kw in tc.folded_keywords):
            return None
    return explore


# -- routing ---------------------------------------------------------------

def _implementer_deferral(policy: ClaudeModelPolicy, task_class: str, risk: str, floor: Optional[str],
                          texts: list[str]) -> bool:
    """True when the risk floor moves from an implementation worker to its mandatory verifier.

    Policy `rules.implementer_risk_floor` = {"classes", "max_risk", "never_for_stems"}. Needs a
    verifier model at or above the floor and security work to require one; the risk must not exceed
    max_risk (critical stays on the floor) and no live-operation stem may appear in the risk texts. A stem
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
    return not any(_starts_a_word(k, t) for k in policy.live_stems for t in texts)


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
    risk_texts = _risk_readings(policy, goal)
    detected, risk_hits = _scan_risk(policy, risk_texts)
    if RISK_LEVELS.index(detected) > RISK_LEVELS.index(risk):
        applied.append(f"risk_detected:{detected}({', '.join(risk_hits[:3])})")
        risk = detected
    named, hits, intent_rule = _decide_class(policy, goal)
    tc = policy.task_classes[named] if named else None
    if tc is None:
        task_class = "unclassified"
        confidence = str(policy.rules.get("unclassified_confidence", "low"))
        model, effort, subagent = policy.default_model, policy.default_effort, None
        rationale = "No task-class keyword matched; routed to the policy default rather than guessed cheaper."
        applied.append("unclassified->default")
    else:
        if intent_rule:
            applied.append(intent_rule)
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
    if role == "implementer" and impl is not None and task_class != "implement" \
            and policy.rank(model) > policy.rank(impl.model):
        tc = impl
        applied.append(f"role:implementer({task_class}->implement)")
        task_class, model, effort, subagent, rationale = tc.name, tc.model, tc.effort, tc.subagent, tc.rationale

    # Risk floor can only raise the tier. Exception (owner rule 2026-10-16): an implementation worker
    # on risky *code* stays on its class model when an independent verifier at or above the floor is
    # mandatory afterwards; the floor then binds the verifier and the main-session design, not the
    # worker. A live operation (production, deploy, delete, rotate ...) is never deferred: a review
    # after the fact cannot undo it.
    floor = policy.rules.get("risk_floor", {}).get(risk)
    # A risky lookup that also orders a change keeps the floor: what it changes is only known once it is found.
    found_first = bool(intent_rule) and intent_rule.startswith("intent:change_after_lookup") and role != "implementer"
    deferred = not found_first and _implementer_deferral(policy, task_class, risk, floor, risk_texts)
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
