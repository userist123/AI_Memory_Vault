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
from bisect import bisect_left
from dataclasses import asdict, dataclass, field
from functools import cached_property
from itertools import islice
from pathlib import Path
from typing import Any, Iterable, Iterator, Mapping, NamedTuple, Optional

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


# Endings of the order, question and first-person forms of a Romanian verb. Policy verbs name theirs: "repar+a".
_CONJUGATIONS = {
    "a": ("a", "i", "ati", "am", ""),
    "eaza": ("eaza", "ezi", "ati", "am", "ez", "eaz"),
    "este": ("este", "esti", "iti", "im", "esc", "i"),
    "ieste": ("ieste", "iesti", "iti", "im", "iesc", "i"),
    "e": ("e", "i", "eti", "em", ""),
}


def _order_forms(entry: str) -> Iterator[str]:
    """A word or phrase as it is, "stem+ending" as the written forms of that verb."""
    stem, plus, ending = fold_text(entry).partition("+")
    if not plus:
        yield stem
        return
    if ending not in _CONJUGATIONS:
        raise ModelRoutingPolicyError(f"order '{entry}' names an unknown ending")
    yield from (stem + e for e in _CONJUGATIONS[ending])
    if ending != "e":  # "hookul trebuie reparat"
        yield from (f"trebuie {stem}{'at' if 'a' in ending[:2] else 'it'}{agreement}" for agreement in ("", "a", "e"))
    if ending == "eaza":  # the infinitive is often a noun too ("lista"), so it needs its helper verb
        yield from (f"{helper} {stem}a" for helper in ("poti", "puteti"))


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


class _IntentRules:
    """Policy `rules.intent`: the words that qualify an order (see _decide_window)."""

    def __init__(self, raw: Mapping[str, Any]) -> None:
        def words(key: str) -> tuple[str, ...]:
            return tuple(fold_text(w) for w in raw.get(key, ()))

        self.implement_nouns = frozenset(words("implement_nouns"))
        self.review_nouns = frozenset(words("review_nouns"))
        self.diagnostic = words("diagnostic")
        self.rewording_verbs = frozenset(f for v in raw.get("rewording_verbs", ()) for f in _order_forms(v))
        self.code_verbs = self.rewording_verbs.union(f for v in raw.get("code_verbs", ()) for f in _order_forms(v))
        self.code_objects = words("code_objects")
        self.interface_objects = words("interface_objects")
        self.light_verbs = frozenset(words("light_verbs"))
        self.judgement = words("judgement")
        self.advice = words("advice")
        self.own_checks = frozenset(f for v in raw.get("own_checks", ()) for f in _order_forms(v))
        self.products = words("products")
        self.subsystems = words("subsystems")
        self.opinions = frozenset(words("opinions"))
        self.reviewed = (*self.code_objects, *words("reviewed"))

    def changes_its_object(self, order: str, at: int, text: str) -> bool:
        """"Shorten the function", "translate the menu": the order at `at` rewords a part of the program, not a text."""
        clause = " ".join(text[at:at + 80].split()[:5])
        return order in self.code_verbs and any(_has(o, text) for o in self.code_objects) \
            or order in self.rewording_verbs and any(_has(o, clause) for o in self.interface_objects)

    def only_asks_for_a_view(self, order: str, text: str) -> bool:
        """"What do you think about this idea": there is no piece of work to review."""
        return order in self.opinions and not self.names_work(text)

    def names_work(self, text: str) -> bool:
        """The text names a part of a program, a change of one or its security. "The file contract.pdf" is a document."""
        text = _DOCUMENT.sub(" ", text)
        return any(_has(o, text) for o in self.reviewed)


_DOCUMENT = re.compile(r"\b(?:(?:fisier\w*|files?|document\w*) )?[\w./-]{0,80}\w\.(?:pdf|docx?|odt|rtf|txt|xlsx?|pptx?|jpe?g|png)\b")


class _Pair(NamedTuple):
    """One entry of policy `rules.risk_pairs`: an action and an object that are a risk together."""
    level: str
    max_words_between: int
    action_first: bool
    not_across: frozenset  # words that keep the action from reaching the object ("drop the border from the table")
    only_across: frozenset  # one of these stands between ("replace the files on the server", not "the mock server")
    not_after: frozenset  # right before the object they make it something else ("push to force a refresh")
    not_before: frozenset  # right after the object they make it a description ("format the drive report")
    action_not_after: frozenset  # right before the action they make it another word ("in format sd", "nu merge pr-ul")


class _RiskWords:
    """Policy `rules.risk_stems` and `rules.risk_pairs`. A word is tagged with a level (a stem that is a risk by
    itself) or with (pair, role): role 0 is the action of the pair, role 1 its object."""

    def __init__(self, rules: Mapping[str, Any]) -> None:
        self.words: dict[str, list[Any]] = {}
        self.stems: dict[str, list[Any]] = {}
        self.pairs: list[_Pair] = []
        for level, stems in rules.get("risk_stems", {}).items():
            for stem in stems:
                self._add(level, stem + "*", level)
        for i, pair in enumerate(rules.get("risk_pairs", ())):
            level = pair.get("level")
            if not pair.get("actions") or not pair.get("objects"):
                raise ModelRoutingPolicyError(f"risk pair {i} needs actions and objects")
            self.pairs.append(_Pair(level, int(pair.get("max_words_between", 3)), bool(pair.get("action_first")),
                                    *(frozenset(fold_text(w) for w in pair.get(key, ())) for key in _Pair._fields[3:])))
            for role, key in enumerate(("actions", "objects")):
                for word in pair[key]:
                    self._add(level, word, (i, role))
        self.lengths = sorted({len(stem) for stem in self.stems})
        self.exempt_phrases = tuple(fold_text(p) for p in rules.get("risk_exempt_phrases", ()))
        # "token count", "limita de token": an amount of the thing, not the thing. A phrase ("access token") keeps its risk.
        amounts = []
        for thing, around in rules.get("risk_amounts", {}).items():
            if not isinstance(around, Mapping):
                raise ModelRoutingPolicyError(f"risk amounts of '{thing}' need the words before and after it")
            before, after = ("|".join(re.escape(fold_text(w)) for w in around.get(side, ())) for side in ("before", "after"))
            word = re.escape(fold_text(thing)) + r"\w*"
            amounts += [rf"(?:{before}) {word}"] * bool(before) + [rf"{word}(?=[ -](?:{after})\b)"] * bool(after)
        self.amounts = re.compile(rf"\b(?:{'|'.join(amounts)})") if amounts else None

    def _add(self, level: Any, word: str, tag: Any) -> None:
        if level not in ("high", "critical"):
            raise ModelRoutingPolicyError(f"risk word '{word}' names invalid level '{level}'")
        text = fold_text(word)
        (self.stems if text.endswith("*") else self.words).setdefault(text.rstrip("*"), []).append(tag)

    def tags(self, word: str) -> tuple[Any, ...]:
        found = list(self.words.get(word, ()))
        for n in self.lengths:
            found += self.stems.get(word[:n], ()) if n <= len(word) else ()
        return tuple(found)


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
        floor_rule = self.rules.get("implementer_risk_floor") or {}
        self.live_stems = tuple(dict.fromkeys(f for k in floor_rule.get("never_for_stems", ()) if (f := fold_text(k))))
        self.orders: dict[str, str] = {}  # written form of an order -> its class; the class listed first keeps a form
        for name, entry in raw.get("task_classes", {}).items():
            for order in entry.get("orders", ()):
                for form in _order_forms(order):
                    self.orders.setdefault(form, name)
        self.intent = _IntentRules(self.rules.get("intent", {}))
        self.risk_words = _RiskWords(self.rules)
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
# Two readings of the same text. Keywords count wherever they stand. An ORDER is a policy verb or question opening
# found where the user can be asking for something; the first one decides. "find the build script" orders no build.
_READ_ONLY_CLASSES = ("explore", "summarize")
_SENTENCE_END = re.compile(r"[.!?;](?=\s|$)|\n")
_CLASS_WINDOW = (3000, 1500)  # class scoring reads the start and the end of a long text; risk reads all of it
_SENTENCE_REACH = 240  # characters read around a clause to judge it; a clean-up clause that needs more keeps its risk
# "run the end-to-end tests": a kind of test, not the scope of the work
_E2E = r"(?:end[- ]to[- ]end|e2e|cap[- ]coada)"
_E2E_TESTS = re.compile(rf"\b{_E2E}(?= (?:[\w-]+ )?(?:test|suite))|(\btest\w*(?:-\w+)?) {_E2E}\b")

def class_window(goal: str) -> str:
    """The start and the end of a long text: where an order stands. `lib/route.py` reads a privacy order there too."""
    head, tail = _CLASS_WINDOW
    return goal if len(goal) <= head + tail else goal[:head] + "\n" + goal[-tail:]


def _class_text(window: str) -> str:
    return _E2E_TESTS.sub(lambda m: m.group(1) or "", fold_text(window).strip())


# Where an order can start: text start, the end of a sentence or clause, a coordinator, a request opener.
_ORDER_BREAK = re.compile(
    r"[.!?;:](?=\s|$)|[\n,()\"*>|]| -+ |\b(?:and|then|or|but|plus|also|si|apoi|sau|dar|iar)\b(?!-)"
    r"|\b(?:please|pls|let's|lets|help me(?: to)?|(?:can|could|would|will) you|(?:you|we) (?:should|must)"
    r"|(?:i|we|you)(?: would|'d)? (?:want|need|like|have)(?: you| us)? to)\b"
    r"|\b(?:te rog|va rog|hai|haideti|sa|s(?=-))\b(?:-(?:mi|ti|l|i|o|le|ne|va|si)\b)?|(?=\btrebuie )"
)
_ORDER_FILLER = frozenset(
    "now just first next finally ok okay hey hi hello claude quickly acum intai mai doar repede rapid salut buna o le il ii "
    "imi iti ne se te ma mi frumos as am avem i we vreau".split())
_CLITIC = re.compile(r"-(?:mi|ti|l|i|o|le|ne|va|te)(?:-(?:l|i|o|le))?$")
_SECURITY = frozenset({"security", "threat", "vulnerability", "audit", "securitate", "vulnerabilitate", "amenințări", "amenintari"})
_LONGEST_ORDER = 5  # words in the longest policy order phrase
# An opener of a wish or a duty, what turns it into a question ("daca" does when it hangs on a word: "nu stiu daca"; at the
# start of a clause it is a condition), what keeps it a request ("poti sa-l muti?") and what only asks for a yes ("..., ok?").
_WISH = re.compile(r"(?:sa|s|we|i|you|trebuie)\b")
_CONDITION = re.compile(r"(?:^|[,:(]) ?(?:(?:and|but|si|iar|dar) )?(?:daca|if|when|cand)\b")
_WHETHER = re.compile(
    r"\b(?:(?:merita|crezi|credeti|whether|think|worth)|(?!(?:and|or|but|then|also|si|sau|dar|iar|apoi) )\w+ (?:daca|if))\b"
    r"[^\n.!?;:,]*$|^\W*(?:daca|if)\W*$")
_REQUEST = re.compile(
    r"\b(?:poti|puteti|putea|vrei|vreti|vreau|vrem|as (?:vrea|dori)|hai|haideti|ajuti|ajutati|rog|please"
    r"|(?:can|could|would|will) you|(?:want|need|like) you to)\b")
_ASKS_FOR_A_YES = re.compile(
    r"(?:,? ?\b(?:ok|okay|please|te rog|va rog|se poate|could you|can you)|, ?(?:da|bine|alright|yes|merge|poti|puteti|intelegi)) ?$")
_LONGEST_TAG = 16
# What stands right before the verb in "shall we move it?", "does it make sense to move it?", "not sure whether to move it".
_MAYBE = re.compile(r"\b(?:we|i|sa|(whether) (?:to|we|i)|(?:need|have|want|sense|help|idea|better|good|ok|okay|wise|safe|possible|time) to) (\w+)")


def _asks_whether(text: str, start: int, at: int, before: str, end: int) -> bool:
    """True when the order at `at`, opened by the words from `start` on, is only asked about: "ar trebui sa-l rescriem?",
    "do you think we should move it". `before` is what its sentence says up to `start`, `end` where the sentence stops."""
    if not _WISH.match(text, start):
        return False
    asked_for = _REQUEST.search(before + text[start:at])
    return bool(_WHETHER.search(before) or len(before) == _SENTENCE_REACH and not asked_for  # its beginning was not read
                or text[end:end + 1] == "?" and not asked_for
                and not _ASKS_FOR_A_YES.search(text, max(at, end - _LONGEST_TAG), end))


def _weighs_a_change(policy: "ClaudeModelPolicy", text: str, ends: list[int]) -> bool:
    at = 0
    for end in (*ends, len(text)):
        for m in _MAYBE.finditer(text, at, end):
            if (m[1] or text[end:end + 1] == "?") and policy.orders.get(m[2], "explore") not in _READ_ONLY_CLASSES:
                return True
        at = end + 1
    return False


def _find_orders(policy: "ClaudeModelPolicy", text: str) -> tuple[list[tuple[str, str, int]], bool]:
    """(task class, written form, start of its clause) of each order in `text`, in reading order, and whether `text` only
    asks about a piece of work that is more than reading."""
    found: list[tuple[str, str, int]] = []
    weighed = False
    if not policy.orders:
        return found, weighed
    ends = [m.start() for m in _SENTENCE_END.finditer(text)]
    openers = [(0, 0), *(m.span() for m in _ORDER_BREAK.finditer(text)), (len(text), 0)]
    for (start, at), (end, _e) in zip(openers, openers[1:]):
        words = text[at:min(end, at + 120)].split()
        while words:
            bare = [_CLITIC.sub("", words[0]), *words[1:_LONGEST_ORDER]]
            form = next((f for n in range(len(bare), 0, -1) for f in (" ".join([*words[:1], *bare[1:n]]), " ".join(bare[:n]))
                         if f in policy.orders), None)
            if form:
                if policy.intent.only_asks_for_a_view(form, text):
                    break
                cls, i = policy.orders[form], bisect_left(ends, at)
                before = text[max(ends[i - 1] + 1 if i else 0, start - _SENTENCE_REACH):start]
                if _asks_whether(text, start, at, before, ends[i] if i < len(ends) else len(text)):
                    weighed = weighed or cls not in _READ_ONLY_CLASSES
                elif cls not in _READ_ONLY_CLASSES or not _CONDITION.search(before):
                    found.append((cls, form, at))  # "daca lista e goala sa cauti in arhiva" tells what the program does
            elif bare[0] in policy.intent.light_verbs and any(f"{w} ".startswith(policy.intent.products) for w in words[1:5]):
                # a light verb orders a thing that gets built ("vreau o pagina"), not any noun ("make sure")
                found.append(("implement", words[0], at))
            elif words[0] in _ORDER_FILLER:
                words = words[1:]
                continue
            break
    return found, weighed or not found and _weighs_a_change(policy, text, ends)


_FIRST_WORD = re.compile(r"\w*")


def _keyword_hits(classes: Iterable[TaskClass], text: str, goal: str) -> dict[str, tuple[str, ...]]:
    """Class -> its keywords found in folded `text`, each once and in the spelling the user typed."""
    lowered, words, out = goal.lower(), set(re.findall(r"\w+", text)), {}
    for tc in classes:
        found = {next((s for s in spellings if _has(s, lowered)), spellings[0])
                 for folded, spellings in tc.folded_keywords.items()
                 if (head := _FIRST_WORD.match(folded)[0]) in words and (head == folded or _has(folded, text))}
        out[tc.name] = tuple(kw for kw in tc.keywords if kw in found)
    return out


def _count(hits: tuple[str, ...]) -> int:
    return sum(2 if (" " in h or "-" in h) else 1 for h in hits)


def _by_count(policy: "ClaudeModelPolicy", hits: Mapping[str, tuple[str, ...]]) -> Optional[str]:
    """The class with the most keywords; a tie goes to the more capable model."""
    return max((n for n in hits if hits[n]), default=None,
               key=lambda n: (_count(hits[n]), policy.rank(policy.task_classes[n].model)))


def _decide_class(policy: "ClaudeModelPolicy", goal: str) -> tuple[Optional[str], tuple[str, ...], Optional[str]]:
    """(class name or None, words that decided it, "intent:..." rule when it overruled the keyword count)."""
    window = class_window(goal)
    name, matched, rule = _decide_window(policy, window)
    if window == goal:
        return name, matched, rule
    # The middle of a long text can only raise the answer.
    def rank(n: Optional[str]) -> int:
        return policy.rank(policy.task_classes[n].model if n else policy.default_model)

    text = _class_text(goal)
    hits = _keyword_hits(policy.task_classes.values(), text, goal)
    whole = _by_count(policy, hits)
    if whole and (rank(whole) > rank(name) or name is None and rank(whole) == rank(name)):
        name, matched, rule = whole, hits[whole], f"intent:whole_text({name}->{whole})"
    if name in _READ_ONLY_CLASSES and "implement" in policy.task_classes and (
            change := _change_after_lookup(_blank(text, _cleanup_spans(text)))):
        return "implement", hits["implement"] or (change,), f"intent:change_after_lookup({name}->implement)"
    return name, matched, rule


def _decide_window(policy: "ClaudeModelPolicy", goal: str) -> tuple[Optional[str], tuple[str, ...], Optional[str]]:
    text = _class_text(goal)
    hits = _keyword_hits(policy.task_classes.values(), text, goal)
    counted = _by_count(policy, hits)
    asked = _blank(text, _cleanup_spans(text))
    orders, weighed = _find_orders(policy, asked)
    if weighed and not orders and counted in _READ_ONLY_CLASSES:
        return None, (), None  # "should we move the list to the left?" asks for a judgement, whatever it names
    first_sentence = _SENTENCE_END.search(text)
    if orders and orders[0][0] in _READ_ONLY_CLASSES and counted not in _READ_ONLY_CLASSES \
            and first_sentence and orders[0][2] >= first_sentence.end():
        orders = []  # a lookup named only further on ("It fails.\nList of errors: ...") can be pasted text
    if orders and orders[0][0] in _READ_ONLY_CLASSES and counted not in _READ_ONLY_CLASSES \
            and any(_has(w, text) for w in policy.intent.judgement):
        orders = []  # "which hook is safer to remove?" asks for a judgement, "search in it is broken" reports a fault
    lead, form, at = orders[0] if orders else (counted, "", 0)
    if lead is None or lead in _READ_ONLY_CLASSES and any(_has(w, text) for w in policy.intent.advice):
        return None, (), None  # "cum e organizat codul si ce ai schimba" looks something up, and then asks for a view

    intent, final = policy.intent, lead
    if lead in _READ_ONLY_CLASSES:
        # Its agent cannot write, so any sign of other work in the same prompt wins. The scope words are no such
        # sign: a lookup through the whole repository is a lookup.
        change = _change_after_lookup(asked)
        others = [cls for cls, f, _s in orders if cls not in _READ_ONLY_CLASSES and f not in _NOUN_OR_ORDER]
        if "implement" in policy.task_classes and (change or intent.changes_its_object(form, at, text)):
            others.append("implement")
        # What is looked for is no order: "cauta auditul de anul trecut", "find the build script", "unde se scrie jurnalul".
        named = counted if not orders else _by_count(policy, {
            n: tuple(h for h in found if fold_text(h) not in intent.review_nouns) for n, found in hits.items() if n != "frontier"})
        elsewhere = _WHERE_IT_HAPPENS.sub(" ", text)
        nouns = intent.implement_nouns.union(w for w in set(_WHERE_IT_HAPPENS.findall(text)) if not _has(w, elsewhere))
        only_nouns = named == "implement" and all(fold_text(h) in nouns for h in hits[named])
        if named and named not in _READ_ONLY_CLASSES and (not only_nouns or _relative_clause_spans(f" {text} ")):
            others.append(named)
        final = max(others, key=lambda n: policy.rank(policy.task_classes[n].model),
                    default=named if named in _READ_ONLY_CLASSES else lead)
        if final == "implement" and final != counted:
            return final, hits[final] or (change or form,), f"intent:change_after_lookup({counted}->implement)"
    elif lead == "review" and counted == "implement" and any(o[0] == "implement" for o in orders):
        final = counted  # "check the parser and fix the bug": the reviewer cannot write
    elif lead == "implement" and counted in ("review", "design", "frontier") and (
            counted != "review" or asked[:orders[0][2]].strip(" ,") or _SECURITY.intersection(hits[counted])
            or _names_a_review(policy, asked, orders)):
        final = counted  # a change verb can open a design or a review too ("create an architecture plan")
    elif orders and lead in ("implement", "review") and "frontier" in policy.task_classes and (
            _count(hits["frontier"]) > 1 or _names_many_parts(intent, text)):
        final = "frontier"
    elif orders and lead == "implement" and "design" in policy.task_classes and any(_has(d, text) for d in intent.diagnostic):
        final = "design"  # the cause is not known yet, whatever is to be done after it is
    matched = hits[final] or tuple(dict.fromkeys(f for c, f, _s in orders if c == final)) or (form,)
    return final, matched, None if final == counted else f"intent:main_order({counted}->{final})"


_WHERE_IT_HAPPENS = re.compile(r"\bunde se (\w+)")
_OF_THE_CHANGE = re.compile(r"(?:-\w+)*(?:(?: \w+){0,2} (?:it|that|if|whether|ca|daca)\b| ?(?:$|[.,;!\n]))")
_WHAT_IT_DOES = re.compile(r"\b(?:that|which|care)\b[^\n,.;:!?]*")


def _names_a_review(policy: "ClaudeModelPolicy", text: str, orders: list[tuple[str, str, int]]) -> bool:
    """True when a review word is left besides what the ordered thing does ("a script that validates ...") and the
    check of the agent's own change ("fix it and verify")."""
    checks = [(start, end) for _cls, form, at in orders if form in policy.intent.own_checks
              and _OF_THE_CHANGE.match(text, end := (start := max(at, text.find(form, at))) + len(form))]
    text = _WHAT_IT_DOES.sub(" ", _blank(text, checks))
    return any(_has(kw, text) for kw in policy.task_classes["review"].folded_keywords)


def _names_many_parts(intent: _IntentRules, text: str) -> bool:
    """A list of three or more parts of the system in the first sentence ("routerul, orchestratorul si hookurile")."""
    end = _SENTENCE_END.search(text)
    items = re.split(r", | si | and ", text[:end.start() if end else len(text)][:400])
    return bool(intent.subsystems) and 3 <= sum(
        any(w.startswith(intent.subsystems) for w in re.split(r"[ -]", item)) for item in items)


def _change_after_lookup(text: str) -> Optional[str]:
    """The first change order standing where a second order can start ("... si rezolv-o", "and correct it").
    Explore and summarize run on a read-only agent, so such a prompt is not theirs."""
    for m in _ORDER_START.finditer(text):
        word, clitic, after = m["verb"], m["clitic"], text[m.end("clitic"):m.end("clitic") + 60]
        if _NO_CHANGE.match(word + clitic + after):
            continue
        # "corecteaz-o": the verb loses its last vowel before the pronoun
        if (word in _CHANGE_ORDERS or clitic == "-o" and word + "a" in _CHANGE_ORDERS or _WITH_ITS_OBJECT.fullmatch(word + clitic)
                or word in _NOUN_OR_ORDER and not (_NOUN_AHEAD.match(after) or _NAMES_A_CONTROL.match(word + after))):
            return word
        if word in _LIGHT_ORDERS and not _READ_ONLY_PRODUCT.match(clitic + after):
            return word
        if (clitic in _PRONOUNS or _PRONOUN_AHEAD.match(after)) and not _ONLY_LOOKS.match(word):
            return word  # an unknown verb done to what was found ("and stabilise it", "si adu-le pe verde")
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
    window = class_window(goal)
    return _keyword_hits((tc,), _class_text(window), window)[tc.name]


# -- risk ---------------------------------------------------------------------
# Read from the WHOLE text: a critical operation is as critical on page three of a brief.

# "Do not deploy" raises the risk like every other mention of a deployment. Whether a ban is lifted, limited or quoted
# somewhere else in the brief, or only describes a fault ("Nu sterge nimic. Repara-l."), cannot be read from words.
#
# "delete every temporary file you created": the agent's own leftovers, a clause every brief carries. The object
# may hold only these harmless words, must name files, and each part of it must say that they are temporary or
# made by the agent. "Your files" and "the files it created" can be anybody's data.
_CLEANUP_FILES = r"(?:files?|folders?|logs?|outputs?|screenshots?|leftovers?|artifacts?|fisierele|fisiere|folderele|logurile|resturile)"
_CLEANUP_ALL = r"(?:the|all|any|every|each|toate|orice)"
_CLEANUP_PART = re.compile(rf"(?:, ?| ?/ ?| )(?:(?:and|or|si|sau) )?(?={_CLEANUP_ALL}\b)")
_CLEANUP_ITEM = re.compile(r"[,/]|\b(?:and|or|si|sau)\b")
_CLEANUP_AND = re.compile(r",? (?:and|si)$")
_CLEANUP_MADE = re.compile(r"\b(?:you(?: have)? (?:created|made|generated|produced|left behind)|le-ai (?:creat|facut|generat))\b")
_CLEANUP_TEMP = re.compile(r"\b(?:temp|temporary|scratch|temporare)\b")
_CLEANUP_OWNER = re.compile(r"\b(?:your|own|tale|proprii)\b")
_CLEANUP_LABEL = re.compile(r"\b(?:clean[ -]?up(?: after yourself)?|curatenie(?: la final)?|regula sfanta): ?[^\n]*$")
_CLEANUP_REPORT = r"(?:answer|reply|report|summary|raspuns(?:ul)?|raport(?:ul)?|rezumat(?:ul)?)"
_CLEANUP_NEXT = (
    r"(?:(?:and |then |si |apoi |la final |finally )*(?:(?:stop|close|report|run|return|answer|reply|opreste|inchide|raporteaza"
    r"|ruleaza|returneaza|raspunde)\b"
    rf"|(?:write|give|keep|scrie|da|pastreaza)(?: (?:me|the|your|a|an|un|o|final|short|scurt))* {_CLEANUP_REPORT}\b"
    rf"|(?:your|the) (?:final )?{_CLEANUP_REPORT} (?:is|must|should)\b|(?:raspunsul|raportul) (?:final )?(?:e|este|trebuie)\b"
    r"|(?:keep only|pastreaza doar|lasa doar) (?:the |your )?(?:deliverables|livrabilele)\b"
    r"|(?:work|write|lucreaza|scrie) (?:only|doar|numai) (?:in|inside)\b"
    r"|(?:ask|intreaba)(?: me| us|-ma)? (?:if|when|before|daca|cand|inainte)\b"
    r"|(?:leave (?:what|whatever|everything else)|lasa (?:ce|restul))\b"
    r"|(?:do not|don't|never|nu)(?: (?:face|faci|mai))? (?:commit|push|touch|modify|modifica|atinge)\b))")
# "... and stop every process you started": the other half of that clause. It is told from "stop the backups" by its object, and
# from "... you started and old invoices" by what comes after it.
_CLEANUP_STOPS = (
    r"(?:stop|close|opreste|inchide) (?:(?:the|all|any|every|each|your|own|toate|orice) ){0,3}(?:background )?"
    r"(?:(?:process(?:es)?|programs?|servers?|shells?|browsers?|tabs?|watchers?|terminals?|procesele|proces|programele|serverele|serverul|browserul|browserele"
    r"|taburile|tab-urile|terminalele) (?:(?:that |which )?you(?: have|'ve| had)? (?:started|opened|launched|spawned)"
    r"|(?:pe care (?:le-ai|l-ai) )?(?:pornit|deschis|lansat)[ae]?(?: de tine)?)"
    r"|(?:everything|anything|whatever|all) (?:that )?you(?: have|'ve| had)? (?:started|opened|launched|spawned)"
    r"|(?:tot|orice) ce ai (?:pornit|deschis|lansat)"
    r"|(?<=your )process(?:es)?|(?<=your own )process(?:es)?|procesele (?:tale|proprii))"
    r"(?: (?:before (?:you |your )?(?:finish|end|report|stop|leave|return|reply|answer|final)\w*|when (?:you(?: are|'re)? )?(?:done|finish(?:ed)?|ready)"
    r"|at the end|afterwards|once done|la final|la sfarsit|cand (?:termini|ai terminat|esti gata)|dupa ce (?:termini|ai terminat)"
    r"|inainte (?:sa|de a) (?:termin|inchei|raspun|raport)\w*))?"
    r"(?=[.;!](?:\s|$)|\n|$|,? (?:(?:and|then|si|apoi) ){0,2}(?:report|say|tell me|mention|raporteaza|spune|mentioneaza|noteaza)\b)")
# After a comma as after "and": "delete your temporary files, stop the billing service" keeps the risk of its words.
_CLEANUP_ACTS = (
    rf" ?(?:(?:and|then|finally|si|apoi|la final) )*(?!{_CLEANUP_STOPS})(?:stop|close|run|opreste|inchide|ruleaza)\b"
    r"(?! (?:(?:the|all|its|your|full|unit|toate) )*(?:tests?|checks?|test suite|suite|lint(?:er)?|testele|suita|verificarile)\b)")
_CLEANUP_CLAUSE = re.compile(  # (?=(?P<what>...))(?P=what): the longest run of these words, never a shorter one
    r"\b(?:delete|remove|sterge|stergi|stergeti)"
    rf"(?=(?P<what>(?:(?:, ?| ?/ ?| )(?:{_CLEANUP_FILES}|{_CLEANUP_ALL}|of|and|or|your|own|temp|temporary|scratch|collected"
    r"|untracked|unused|you|have|that|which|created|made|generated|produced|left|behind|before|finishing|finish|when|done"
    r"|directly|si|sau|temporare|proprii|colectate|tale|pe|care|le-ai|creat|facut|generat|la|final)(?![\w-]))+))(?P=what)"
    rf"(?P<end>[.;!)](?=\s|$)|, ?(?!{_CLEANUP_ACTS})|(?=\n)|$|(?P<order>(?= {_CLEANUP_STOPS})))"
)
# In the same paragraph every sentence must be such an order, and none may take the delete up again.
_CLEANUP_NEXT_ORDER = re.compile(
    rf" ?{_CLEANUP_NEXT}(?! (?:it|this|them) (?:on|for)\b)(?!.*"
    r"\b(?:drop|empty|clear|truncate|erase|goleste|golesti|dropeaza|elimina|scoate"
    r"|move on|go on|continue|proceed|treci|continua|same|likewise|also|too|as well|la fel|asemenea)\b)")
# "left: ... (reason)" is a gap to fill in, not the end of a sentence
_CLEANUP_NEXT_SENTENCE = re.compile(
    r"(?:(?<! \.\.\.)|(?! ?\())(?<=[.!?;])[`\"')]*(?: |$)|[!?;]|,? \b(?:and |si )?(?:then|next|after that|apoi|dupa aceea)\b[,:]?(?= )")
_CLEANUP_LIST_GOES_ON = re.compile(rf"[^\n.!?;]*(?:,|\b(?:and|si)) (?:{_CLEANUP_ALL}|tabela|tabelele|baza)\b")
# What follows can still stretch the delete ("The users table too.", "- the backups", "Users table."): it starts
# like a list item, points back, or is too short to be a sentence of its own.
_CLEANUP_GOES_ON = re.compile(
    rf"(?:\s|[*>-] |\d+[.)] )*(?!{_CLEANUP_NEXT})(?:(?:then|next|after that|afterwards|apoi|dupa aceea|pe urma)[,:]? )?"
    rf"(?:(?:{_CLEANUP_ALL}|and|or|both|plus|si|sau|precum|tot|toti|tabela|tabelele|baza)\b"
    r"|[^\n.!?;]*\b(?:too|also|as well|same|likewise|including|even|la fel|asemenea|inclusiv|de asemenea)\b"
    r"|(?:[^\s.!?;]+ ?){1,3}(?:[.!?;\n]|$))"
)
_PARAGRAPH_REACH = 2000  # and of the paragraph the clause stands in
_MOST_EXEMPT = 12  # clauses judged per text, more than any brief holds; past them the risk stays and time is bounded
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


def _sentences_after(rest: str) -> Iterator[str]:
    """One by one: the first that is no such order ends the reading."""
    at = 0
    for m in _CLEANUP_NEXT_SENTENCE.finditer(rest):
        yield rest[at:m.start()]
        at = m.end()
    yield rest[at:]


def _cleanup_spans(text: str) -> Iterator[tuple[int, int]]:
    for m in islice(_CLEANUP_CLAUSE.finditer(text), _MOST_EXEMPT):
        what, after = m["what"], text[m.end():m.end() + _SENTENCE_REACH]
        if m["order"] is not None:
            what = _CLEANUP_AND.sub("", what)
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
        paragraph_end = text.find("\n", m.end(), m.end() + _PARAGRAPH_REACH)
        rest = text[m.end():paragraph_end if paragraph_end >= 0 else m.end() + _PARAGRAPH_REACH]
        comma = m["end"].startswith(",") or m["order"] is not None
        if rest.strip():
            harmless = (len(rest) < _PARAGRAPH_REACH
                        and all(_CLEANUP_NEXT_ORDER.match(part) for part in _sentences_after(rest) if part.strip())
                        and not (comma and _CLEANUP_LIST_GOES_ON.match(rest)))
        else:
            harmless = not after.strip() if comma else not _CLEANUP_GOES_ON.match(after)
        if harmless:
            yield m.span()


def risk_text(goal: str, invisible: str = "") -> str:
    """The folded text that risk is read from: all of `goal` minus the clause telling an agent to delete its OWN
    temporary files.

    For callers that look for risk words themselves (the agent gate). It errs toward risk: "do not deploy" and
    "delete your temp files and the users table" come back unchanged."""
    text = fold_text(goal, invisible)
    return _blank(text, _cleanup_spans(text))


# A typographic hyphen reads as "-" ("force\u2011push") and as the end of a word ("soft\u2011delete").
_TYPOGRAPHIC_HYPHEN = re.compile("[\u2010\u2011]")


def _risk_readings(goal: str) -> Iterator[str]:
    """A zero-width character may hide inside a word or stand between two: every reading counts."""
    readings = [(goal, ""), (goal, " ")] if _INVISIBLE.search(goal) else [(goal, "")]
    if _TYPOGRAPHIC_HYPHEN.search(goal):
        readings.append((_TYPOGRAPHIC_HYPHEN.sub(" ", goal), ""))
    return (f" {risk_text(*reading)} ".replace("\n", " ") for reading in readings)


def _without_exempt_phrases(words: _RiskWords, text: str) -> str:
    """`text` minus phrases that only sound dangerous ("memory leak"), unless the thing at risk follows at once
    ("the memory leaks tokens")."""
    for phrase in words.exempt_phrases:
        if phrase in text:
            text = _blank(text, [span for span in _spans(phrase, text)
                                 if not ((after := _NEXT_WORD.match(text, span[1])) and words.tags(after[1]))])
    return text


_NEXT_WORD = re.compile(r" (?:(?:the|all|our|your|every) )?([^\W_]+)")
_RISK_TOKEN = re.compile(r"[^\W_]+|[.!?;](?=\s)")


def _names_risk(keyword: str, text: str, things: str) -> bool:
    """A phrase matches as it is, whatever follows ("drop tables", "force-pushed", "rm -rfv"); a single word
    only as a whole word that names no amount (`things`)."""
    if " " in keyword or "-" in keyword:
        return keyword in text
    return any(things[s - 1] != "-" and not _NAME_TAIL.match(things, e) for s, e in _spans(keyword, things))


def _scan_risk(policy: ClaudeModelPolicy, texts: Iterable[str]) -> tuple[str, tuple[str, ...], bool]:
    """(level, words that raised it, True when a live operation was named)."""
    found: dict[str, dict[str, None]] = {"high": {}, "critical": {}}
    live = False
    for text in texts:
        text = _without_exempt_phrases(policy.risk_words, text)
        things = policy.risk_words.amounts.sub(lambda m: " " * len(m[0]), text) if policy.risk_words.amounts else text
        for level, hits in found.items():
            hits.update((spellings[0], None) for folded, spellings in policy.folded_risk.get(level, {}).items()
                        if _names_risk(folded, text, things))
        live = _scan_words(policy.risk_words, things, found) or live or any(_starts_a_word(k, text) for k in policy.live_stems)
        if found["critical"]:
            break  # another reading cannot raise it further
    level = "critical" if found["critical"] else "high" if found["high"] else "medium"
    return level, (*found["high"], *found["critical"]), live


def _scan_words(words: _RiskWords, text: str, found: dict[str, dict[str, None]]) -> bool:
    """Add the stems and the action + object pairs of one text to `found`; True when there was a pair."""
    tokens = _RISK_TOKEN.findall(text) if words.words or words.stems else []
    tagged = {word: tags for word in set(tokens) if (tags := words.tags(word)) or word in ".!?;"}
    paired = False
    last: dict[Any, tuple[int, str]] = {}  # (pair, role) -> where it was named last in this sentence
    for at, word in [(i, w) for i, w in enumerate(tokens) if w in tagged]:
        if not tagged[word]:
            last.clear()
        for tag in tagged[word]:
            if isinstance(tag, str):
                found[tag][word] = None
                continue
            pair, role = tag
            rule = words.pairs[pair]
            if (rule.not_after if role else rule.action_not_after).intersection(tokens[at - 1:at]):
                continue
            other = last.get((pair, 1 - role))
            if other and at - other[0] <= rule.max_words_between + 1 and (role == 1 or not rule.action_first) \
                    and not (rule.not_across and _is_cut_off(tokens[other[0] + 1:at], rule.not_across)) \
                    and not (rule.only_across and rule.only_across.isdisjoint(tokens[other[0] + 1:at])) \
                    and not (rule.not_before and _only_describes(tokens, tagged, text, at, tag, rule.not_before)):
                found[rule.level][f"{other[1]} {word}"] = None
                paired = True
            last[tag] = (at, word)
    return paired


def _only_describes(tokens: list[str], tagged: Mapping[str, Any], text: str, at: int, tag: Any, not_before: frozenset) -> bool:
    """True when the object at `at`, with the objects of the same pair that follow it, only describes the next word: "the
    usb drive report", "the server side". A comma between them ends that ("format the drive, report when done")."""
    while at + 1 < len(tokens) and tag in tagged.get(tokens[at + 1], ()):
        at += 1
    following = tokens[at + 1:at + 2]
    return bool(not_before.intersection(following)) and any(f"{tokens[at]}{joint}{following[0]}" in text for joint in " -./_")


_DETERMINERS = frozenset("the all our your every any toate toata tot orice".split())


def _is_cut_off(between: list[str], not_across: frozenset[str]) -> bool:
    """True when the words between an action and an object show that the action is done to something else: "drop the
    border from the table", "clear the cache and reload the table" (but not "clear the cache and the table")."""
    for i, word in enumerate(between):
        rest = between[i + 1:]
        if word in not_across or word in ("and", "or", "si", "sau") and len(rest) > (word in ("and", "or")) \
                and rest[0] not in _DETERMINERS:
            return True
    return False


def detect_risk(policy: ClaudeModelPolicy, goal: str) -> tuple[str, tuple[str, ...]]:
    """Highest risk level whose words appear in the goal, with the matching words.

    Returns ("medium", ()) when nothing matches: the policy default, never "low" by silence.
    """
    return _scan_risk(policy, _risk_readings(goal))[:2]


# -- intent guard ------------------------------------------------------------
# "find the files that implement the router" names an implement keyword but asks for a lookup.
# Keyword detection (classify) is unchanged; route() downgrades implement -> explore only when ALL hold:
#   1. the prompt starts with a read-only verb;
#   2. EVERY implement-keyword match lies inside a relative clause (that/which/who/care/ce right after
#      a noun phrase), within its first three words, and the clause ends at the next delimiter;
#   3. no class other than explore/summarize matches a keyword.
# Anything else keeps the class of _decide_window, which reads a lookup before a noun like "tests" as a lookup too.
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
    r"(?:(?:\b(?:and|then|also|please|si|apoi|rog|sa|s(?=-o\b))\b(?!-[a-z]+-)(?:-(?:mi|ti|l|i|o|le|ne|va)\b)?|[,;.!?)]|[-=]>) "
    r"|\n(?:[-*] )?)"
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
                            "revert set tweak update upgrade wipe port split support handle".split())
_NOUN_AHEAD = re.compile(
    r"(?:-[a-z]+)*(?: ?(?:[.,;:!?)\n]|$)| (?:and|or|by|value|version|one|script|file|log|note|step|histor|set|list|folder|target|config"
    r"|system|command|job|date|time ?stamp|order|request|entr|hook)[a-z]*\b)"
)
# "the enable and disable flags"; not for the other verbs: "change button color to blue" is an order
_NAMES_A_CONTROL = re.compile(r"(?:decrease|disable|enable|increase|revert) (?:flag|option|switch|button|state)[a-z]*\b")
_WITH_ITS_OBJECT = re.compile(r"scoa?t[ei]-(?:l|o|i|le)")  # "scoate-l" takes it out, "scoate totalul" reads it out
_LIGHT_ORDERS = frozenset(("make", "put", "fa", "faci", "pune", "pui"))
_READ_ONLY_PRODUCT = re.compile(
    r"(?:-(?:mi|ne|ti|va))?(?: (?:sure|me|us|a|an|the|un|o|short|brief|scurt|scurta|mic|mica))*"
    r" (?:sure|list|table|summar|overview|inventor|report|map|lista|tabel|rezumat|sumar|inventar|raport|comparat)"
)
_PRONOUNS = frozenset(("-l", "-o", "-i", "-le"))
_PRONOUN_AHEAD = re.compile(r" (?:rid of )?(?:it|them)\b")
_ONLY_LOOKS = re.compile(
    r"(?:show|tell|explain|describe|print|sort|group|rank|list|count|open|see|check|review|verify|compare|summar|quote|report|collect"
    r"|translat|extract|classif|arat|spune|explic|descri|vezi|cites|citi|numar|compar|rezum|ordon|grup|verific|analiz|traduc|extrag"
    r"|clasific|noteaz|afis|insir|enumer)\w{0,4}$"
    r"|(?:is|are|was|were|does|do|did|can|could|will|would|should|has|have|if|whether|when|where|what|who|why|how|that|which|because"
    r"|as|of|for|in|on|with|from|to|by|like|before|after|using|read|return|give|put|make|note|leave|keep|zi|da|pune|pui|fa|faci"
    r"|lasa|tradu)$"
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
                          live: bool) -> bool:
    """True when the risk floor moves from an implementation worker to its mandatory verifier.

    Policy `rules.implementer_risk_floor` = {"classes", "max_risk", "never_for_stems"}. Needs a
    verifier model at or above the floor and security work to require one; the risk must not exceed
    max_risk (critical stays on the floor) and no live operation may be named: a risk pair or a live stem. A stem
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
    return not live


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
    detected, risk_hits, live = _scan_risk(policy, _risk_readings(goal))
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
    # a cheaper one (explore, summarize) keeps its cheaper model when its keywords say so, not by an order alone.
    impl = policy.task_classes.get("implement")
    if role == "implementer" and impl is not None and task_class != "implement" \
            and (policy.rank(model) > policy.rank(impl.model) or intent_rule):
        tc = impl
        applied.append(f"role:implementer({task_class}->implement)")
        task_class, model, effort, subagent, rationale = tc.name, tc.model, tc.effort, tc.subagent, tc.rationale

    # Risk floor can only raise the tier. Exception (owner rule 2026-10-16): an implementation worker
    # on risky *code* stays on its class model when an independent verifier at or above the floor is
    # mandatory afterwards; the floor then binds the verifier and the main-session design, not the
    # worker. A live operation (production, deploy, delete, rotate ...) is never deferred: a review
    # after the fact cannot undo it.
    floor = policy.rules.get("risk_floor", {}).get(risk)
    # Risky work that is an implementation only by its order, not by its keywords, keeps the floor: after a lookup,
    # for one, what it changes is only known once it is found.
    deferred = not intent_rule and _implementer_deferral(policy, task_class, risk, floor, live)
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
    # another class than the one with these words won
    named_in = _class_text(class_window(goal)) if intent_rule and task_class not in _READ_ONLY_CLASSES else ""
    is_security = bool(risk_hits or _SECURITY.intersection(hits)) or any(_has(k, named_in) for k in _SECURITY)
    if role == "reviewer" and policy.verifier_model and policy.rank(model) < policy.rank(policy.verifier_model):
        applied.append(f"role:reviewer->{policy.verifier_model}")
        model = policy.verifier_model
    # A review known only by its order ("testeaza ...") may go on to a change, so there the risk keeps its verifier.
    needs_verifier = (task_class != "review" or bool(intent_rule)) and role != "reviewer" and (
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
