#!/usr/bin/env python3
"""Specialist selection for the cost-router prompt hook (M6).

`select(prompt, task_class)` picks at most one specialist id (plus at most one overlay) from the compiled,
closed-set `registry.json` (lib/registry_compile.py). Pure string matching: no LLM, no embeddings, no network.

Contract (the prompt text is untrusted):
- text can only SELECT an id that already exists in the registry; it can never create one;
- the result is advisory and carries the registry's own tier/authority for display; this module returns no tool, no
  authority and no model, and the hook never feeds it into the route state, so text cannot lower a tier, add tools or
  change authority (it may only name a specialist whose registry floor is higher, which can only raise what is shown);
- any load/parse failure returns None (fail open: no hint). It never touches the Fable guard.

Registry source: the compiled `registry.json` when it is valid and matches the sidecars next to this file; otherwise
(a fresh clone, an interrupted install) the trusted sidecars next to this file are compiled in memory. Nothing is read
from the current directory and no registry file is written. An explicit `load(path)` never falls back: a gate that asks
for one file must be able to see that it is missing.

Order: literal trigger match (word-bounded, on the folded text and on the same text without Romanian clitics) ->
task_class compatibility (a class the policy does not know, i.e. "unclassified", is compatible with everything) ->
priority desc (an entry met only through its stems counts as STEM_ONLY_PRIORITY, and not at all next to a word of programming, _TECH) -> more trigger hits -> id. The first entry whose skill or agent file exists on this machine wins.
`select` ignores a refused trigger ("fara X", "nu vreau X"); `local_only_hits` (privacy) never does.
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
import os
import re
import unicodedata
from bisect import bisect_left, bisect_right
from operator import itemgetter
from pathlib import Path

REGISTRY = Path(__file__).resolve().parent.parent / "registry.json"
MAX_REGISTRY_BYTES = 64 * 1024  # a larger file is not the compiler's output (24 KB at most): ignore it
UNTRUSTED_PRIORITY_CAP = 10
STEM_ONLY_PRIORITY = 12  # a stem is a broad word ("impozit"): alone it gives way to every specialist named directly
_TECH = re.compile(  # folded text. Left out because people write them about their own case: "in cod" (the Labour Code), "un test de
    # alcoolemie", "sa comit", "did I commit", "how do I react", "a server in a restaurant"
    r"\b(?:caut[ai] in cod|cod(?:ul|ului)? sursa|[a-z0-9]+_[a-z0-9_]+|functi(?:a|ei) care (?:calculeaza|returneaza|verifica|trimite)"
    r"|scrie (?:un )?teste?|teste unitare|testeaza aplicati\w*|modulul(?:ui)?|formular(?:ul)? react|css|html|json|sql|api"
    r"|pagin(?:a|i) (?:de meniu|web)|pe server|serverul(?:ui)?|this repo|repository|app crash\w*|diff(?:-?ul)?|git|pull request"
    r"|bug(?:ul)?|codez|godot|unity)\b")
POLICY_CLASSES = ("explore", "summarize", "implement", "review", "design", "frontier")
ID_RE = re.compile(r"^[a-z0-9-]{1,40}$")
MAX_PROMPT = 8000  # only the head of the prompt is matched: bounded work, and pasted bulk is not the request


# Romanian legacy cedilla letters -> the correct comma-below ones (both then fold to plain s/t)
_CEDILLA = str.maketrans({"ş": "ș", "Ş": "Ș", "ţ": "ț", "Ţ": "Ț"})


def normalize(text: str) -> str:
    """NFKC, Unicode format chars (Cf: zero-width space/joiners, soft hyphen, bidi marks) removed, cedilla s/t mapped to
    comma-below, casefold, whitespace collapsed. Diacritics are KEPT (see fold)."""
    if isinstance(text, str) and text.isascii():
        return " ".join(text.casefold().split())  # same result: none of the other steps changes an ASCII character
    s = unicodedata.normalize("NFKC", str(text))
    s = "".join(c for c in s if unicodedata.category(c) != "Cf")
    return " ".join(s.translate(_CEDILLA).casefold().split())


def fold(text: str) -> str:
    """normalize() plus diacritics folded: 'Șterge', 'şterge' and 'sterge' compare equal."""
    s = normalize(text)
    if s.isascii():
        return s
    s = unicodedata.normalize("NFKD", s)
    s = "".join(c for c in s if not unicodedata.combining(c))
    return " ".join(unicodedata.normalize("NFKD", s).casefold().split())


# Look-alike letters (Cyrillic, Greek, IPA) -> ASCII, applied after NFKC by fold_strict: `dеploy` (Cyrillic e) and
# `аmcache` (Cyrillic a) compare equal to the ASCII words. Latin letters with diacritics are NOT touched here.
CONFUSABLES = str.maketrans({
    "а": "a", "в": "b", "е": "e", "ё": "e", "к": "k", "м": "m", "н": "h", "о": "o", "р": "p", "с": "c", "т": "t",
    "у": "y", "х": "x", "і": "i", "ї": "i", "ј": "j", "ѕ": "s", "ԁ": "d", "ԛ": "q", "ԝ": "w", "һ": "h", "ʏ": "y",
    "А": "A", "В": "B", "Е": "E", "Ё": "E", "К": "K", "М": "M", "Н": "H", "О": "O", "Р": "P", "С": "C", "Т": "T",
    "У": "Y", "Х": "X", "І": "I", "Ї": "I", "Ј": "J", "Ѕ": "S", "Ԁ": "D", "Ԛ": "Q", "Ԝ": "W", "Һ": "H",
    "α": "a", "β": "b", "ε": "e", "η": "n", "ι": "i", "κ": "k", "ν": "v", "ο": "o", "ρ": "p", "τ": "t", "υ": "u",
    "χ": "x", "ω": "w", "ϲ": "c", "ϳ": "j",
    "Α": "A", "Β": "B", "Ε": "E", "Ζ": "Z", "Η": "H", "Ι": "I", "Κ": "K", "Μ": "M", "Ν": "N", "Ο": "O", "Ρ": "P",
    "Τ": "T", "Υ": "Y", "Χ": "X", "Ϲ": "C",
    "ɡ": "g", "ı": "i", "ȷ": "j", "ɑ": "a", "ɩ": "i", "ʋ": "v",
})


def fold_strict(text: str) -> str:
    """fold() after NFKC and the CONFUSABLES map: the normalizer of the fable-executor brief checks (f)/(g)."""
    return fold(unicodedata.normalize("NFKC", str(text)).translate(CONFUSABLES))


_CACHE: dict = {}  # registry path -> entries: a prompt hook asks twice (hint, privacy scan) in one process


def load(path: Path | None = None) -> dict | None:
    """The registry as {id: entry}, or None when missing/invalid (fail open). With an explicit `path`: that file only."""
    if path is not None:
        return _read(Path(path))
    if REGISTRY not in _CACHE:
        compiled = _read(REGISTRY)
        if compiled is None or not _matches_sources(compiled):
            compiled = _compile_in_memory()
        _CACHE[REGISTRY] = compiled
    return _CACHE[REGISTRY]


def _sources() -> dict:
    """{id: sidecar path} of the trusted sidecars that ship next to this file."""
    base = REGISTRY.parent
    out = {p.parent.name: p for p in (base / "registry_src" / "skills").glob("*/route.meta.json")}
    out.update({p.stem: p for p in (base / "roles").glob("*.json")})
    return {i: p for i, p in out.items() if ".bak-" not in i}  # backups are not compiled either


def _matches_sources(compiled: dict) -> bool:
    """True when the trusted entries of `compiled` are the shipped sidecars, by name, and registry.hashes.json (written
    with it) records each sidecar as it is now. A tree without any sidecar has nothing to compare (or to compile), so
    its compiled file stands."""
    try:
        sources = _sources()
        if not sources:
            return True
        if {i for i, e in compiled.items() if not e.get("untrusted")} != set(sources):
            return False
        known = json.loads(REGISTRY.with_name("registry.hashes.json").read_text(encoding="utf-8"))["entries"]
        return all(known[i]["src_sha256"] == hashlib.sha256(
            p.read_bytes().replace(b"\r\n", b"\n").replace(b"\r", b"\n")).hexdigest() for i, p in sources.items())
    except Exception:
        return False


def _compile_in_memory() -> dict | None:
    """Trusted entries only, compiled from the sidecars next to this file; None on any failure."""
    try:
        src = Path(__file__).resolve().with_name("registry_compile.py")  # by path, never by sys.path
        spec = importlib.util.spec_from_file_location("cost_router_registry_compile_mem", src)
        mod = importlib.util.module_from_spec(spec)
        spec.loader.exec_module(mod)
        return _entries(mod.compile_trusted(REGISTRY.parent))
    except Exception:
        return None


def _read(p: Path) -> dict | None:
    try:
        if p.stat().st_size > MAX_REGISTRY_BYTES:
            return None
        return _entries(json.loads(p.read_text(encoding="utf-8")))
    except Exception:
        return None


def _entries(data) -> dict | None:
    """The {id: entry} view of a registry document, or None when its shape is wrong."""
    try:
        if not isinstance(data, dict) or data.get("schema_version") != 1 or not isinstance(data.get("entries"), list):
            return None
        out: dict = {}
        for e in data["entries"]:
            if not (isinstance(e, dict) and isinstance(e.get("id"), str) and ID_RE.match(e["id"])):
                return None
            if e["kind"] not in ("agent", "skill", "overlay", "external") or e["id"] in out:
                return None
            if not (isinstance(e.get("triggers"), list) and isinstance(e.get("priority"), int)
                    and isinstance(e.get("task_classes"), list)):
                return None
            out[e["id"]] = e
        return out
    except Exception:
        return None


# ---- matching ------------------------------------------------------------------------------------------------------

_WORD = frozenset("abcdefghijklmnopqrstuvwxyz0123456789")
STEM_SUFFIX_MAX = 6  # letters a declared stem may be followed by: "legislati" covers legislatia, legislatiei
# "repara-l" keeps its pronoun in every view: it says that the thing already named is what has to be repaired
# A chain of pronouns is read once, from its first one; a run of "-mi-mi-mi" would otherwise cost its length squared.
_CLITICS = re.compile(r"(?<=[a-z]{2})(?<!repara)(?<!repar)(?<!corecteaza)(?<!depaneaza)(?<!-mi)(?<!-ne)(?<!-le)(?<!-l)(?<!-i)(?<!-o)"
                      r"(?:-(?:mi|ne|le|l|i|o))+(?![a-z0-9-])")


def without_clitics(folded: str) -> str:
    """Match-only view of a folded text: "scrie-mi un prompt" also reads "scrie un prompt". Never part of fold(),
    which has to stay identical to registry_compile.fold and feeds the brief checks."""
    return _CLITICS.sub("", folded)


# A line that ends without a mark and is followed by an empty line, a list item or a capital letter ends a sentence.
_LINE_END = re.compile("(?<=[^\\s.!?,;:])[ \t]*\r?\n(?:[ \t]*\r?\n\\s*|[ \t]*(?=[*\u2022-]|\\d+[.)]|[A-Z\u0102\u00c2\u00ce\u0218\u021a\u015e\u0162]))")


def _views(folded: str) -> tuple:
    bare = without_clitics(folded) if "-" in folded else folded
    return (folded,) if bare == folded else (folded, bare)


def _spans(text: str, phrase: str, stem: bool = False):
    """(start, end) of every word-bounded occurrence of `phrase`; a stem may continue with a short ending."""
    start = text.find(phrase)
    while start >= 0:
        end = start + len(phrase)
        if stem:
            while end < len(text) and end - start - len(phrase) < STEM_SUFFIX_MAX and "a" <= text[end] <= "z":
                end += 1
        if (start == 0 or text[start - 1] not in _WORD) and (end == len(text) or text[end] not in _WORD):
            yield start, end
        start = text.find(phrase, start + 1)


def _phrases(entry: dict, key: str) -> list:
    return [t for t in entry.get(key) or () if isinstance(t, str) and t]


def _mentions(views: tuple, entry: dict) -> bool:
    """Any trigger or stem anywhere in the text, whatever stands around it: the privacy test."""
    return any(True for text in views for stem, key in ((False, "triggers"), (True, "stems"))
               for t in _phrases(entry, key) for _ in _spans(text, t, stem))


# "fara X", "nu vreau X", "without X", "no X" directly in front of a trigger: the owner rules it out. Another verb in
# between ("nu merge scriptul Blender") is a real request about X.
_NEGATED = re.compile(
    r"(?<![a-z0-9])(?:fara|without|no|not|never|nici|niciun|nicio"
    r"|nu(?: mai)?(?: (?:vreau|vrem|folosi|folosim|folositi|foloseste|fa|face|am nevoie de|avem nevoie de))?"
    r"|(?:don['\u2019]?t|do not)(?: (?:want|need|use|make|add))?)"
    r"(?: (?:un|o|niciun|nicio|vreun|vreo|a|an|any|the))? $")
# A trigger that states a condition is the subject of its question: "nu e legal sa ...", "not ready for production".
_STATE = re.compile(r"(?:e|este|is it|gata de|ready for) ")
# "there is no X", "we have no X": X is missing, which is often the reason for the request, not a refusal of X
_MISSING = re.compile(r"(?<![a-z0-9])(?:there(?:['\u2019]s| is| are| was| were)?|have|has|had) no(?: \w+)? $")
# "no X yet", "fara X nu putem lansa", "without X we can't launch": X is needed
_NEEDED = re.compile(r" yet(?![a-z])| nu (?:se )?(?:pot|poti|poate|putem|puteti)(?![a-z])| (?:we|i|you|it) can(?:['\u2019]t|not)(?![a-z])")

# Is the named thing itself being repaired? A repair verb counts where an order stands; "firma de reparatii",
# "bug tracker" or "un service care repara telefoane" only describe what the request is about.
_REPAIR = re.compile(
    r"(?:^|[.!?,;:)] ?|(?<![a-z0-9])(?:sa|te rog|please|si|and|to|apoi|then|you|hai|let['\u2019]?s|me|acum|now|just|doar|"
    r"intai|first|ok|rapid|quickly) )"
    r"(?:repar(?:a|ati)?|corect(?:eaza|ati)|depan(?:eaza|ati)|fix|debug)(?![a-z0-9])"
    r"|(?<![a-z0-9])sa (?P<it>(?:il|o|ii|le) )?(?:repar(?:i|am)?|corect(?:ezi|ez|am)|depan(?:ezi|ez|am))(?![a-z0-9])")
# After a repair verb: a pronoun, or nothing of its own ("repara-l", "fix it", "repara, te rog"). "fix the gaps" and
# "repara ce gasesti" repair something else.
_ITSELF = re.compile(
    r"-(?:l|o|i|le)(?![a-z0-9])| (?:it|them)(?![a-z0-9])| ?(?:$|[.!?,;:)\n])| (?:this|that) ?(?:$|[.!?,;:)\n])"
    r"| (?:acum|azi|rapid|repede|urgent|te rog|please|now|today|asap|apoi|then|pe|in|la|on|for|pentru|pana|before|inainte)"
    r"(?![a-z0-9])")
_FAULT = re.compile(
    r"(?<![a-z0-9])(?:bug|typo)(?:ul|uri|urile|s)? (?:in|din|la|pe|de pe|de la|on|with|from)(?: [^ .!?,;:]+){0,3} $")
_FAILS = re.compile(
    r"(?<![a-z0-9])(?:fail(?:s|ed|ing)?|broken|breaks|crash(?:es|ed|ing)?|errors?|bugs?|bug-?ul|"
    r"(?:not|doesn['\u2019]?t|won['\u2019]?t|isn['\u2019]?t) (?:work|working|load|loading|open|opening|show|showing|render|rendering)|"
    r"pica|crapa|stricat[ae]?|eroare|erori|eroarea|erorile|"
    r"nu (?:mai )?(?:merge|merg|functioneaza|porneste|raspunde|apare|se (?:mai )?(?:incarca|afiseaza|vede|vad|deschide)))(?![a-z0-9])")
# Work ordered on the thing itself: it is made, changed or judged, whatever else gets repaired on the way.
_WORK = re.compile(
    r"(?<![a-z0-9])(?:fa|faci|fac|facem|construieste|creeaza|implementeaza|adauga|scrie|proiecteaza|genereaza|realizeaza|"
    r"dezvolta|actualizeaza|verifica|analizeaza|evalueaza|revizuieste|pregateste|redacteaza|intocmeste|ruleaza|da|"
    r"vreau|vrem|doresc|am nevoie de|imi trebuie|build|make|create|add|write|implement|design|generate|develop|draft|"
    r"prepare|update|run|do|perform|check|review|analy[sz]e|assess|need|want|give)(?:-[a-z]+)*"
    r"(?: (?!(?:sa|to|fix|debug|repara?|corecteaza|depaneaza)(?![a-z0-9]))[^ .!?,;:]+){0,2} $"
    # what is missing from it gets repaired: "the gaps in our threat model"
    r"|(?<![a-z0-9])(?:gaps?|holes?|missing (?:parts?|pieces?)|lipsuri(?:le)?|goluri(?:le)?)(?: (?!(?:a|an) )[^ .!?,;:]+){0,3} $")
_INCOMPLETE = re.compile(r" (?:misses|lacks|omits|does not cover|nu acopera|omite)(?![a-z0-9])")
# After another repair, a thing counts only when it is asked for by itself: a sentence, a list item or a next step that
# opens with it ("2) threat model for the API", "then a landing page"), or a question about one ("do we need a ...?").
_ASKED = re.compile(
    r"(?:(?:^|[.!?:;] )(?P<item>[*-] |\d+[.)] )?(?:(?:and|also|si) )?|(?<![a-z0-9])(?=(?:then|next|after that|afterwards|separately|plus|apoi|dupa aceea|separat)[, ]))"
    r"(?P<next>(?:(?:then|next|now|after that|afterwards|separately|also|plus|apoi|acum|dupa aceea|separat),? )*)"
    r"(?P<article>(?:(?:a|an|un|o|another|alt|alta|new|nou|noua|inca un|inca o) )*)$")
# "fix these bugs: - the header - landing page": such a list names what to repair ("fix the CI, then: - ..." does not).
_THESE = re.compile(
    r"(?: all)?(?: of)? (?:these|those|(?:the )?following|this list|astea|acestea|aceste|urmatoarele|lista)(?![a-z0-9])"
    r"(?:(?! (?:then|apoi)(?![a-z0-9]))[^.!?:])*:")
# "Landing page for the launch" asks for one; "Landing page has no title" tells what is wrong with it.
_NOTHING_SAID = re.compile(r" ?(?:$|[.!?])|(?: [^ .!?,;:]+)? (?:for|with|about|pentru|cu|despre)(?![a-z0-9])")
_DEFINITE = re.compile(r"(?:-(?:ul|ului|uri|urile)|['\u2019]s)(?![a-z0-9])")
_THE = re.compile(r"(?<![a-z0-9])(?:the|this|that|these|those) $")
_WHY = re.compile(r"(?<![a-z0-9])(?:why|de ce)(?![a-z0-9])")
# A rule is kept or broken, never repaired: only what shows it on a screen is ("bannerul GDPR", "the GDPR page").
_RULES = ("gdpr",)
_SHOWS_RULE = re.compile(
    r"(?<![a-z0-9])(?:banner|buton|button|bifa|checkbox|casuta|caseta|pagina|page|fereastra|popup|pop-up|modal|link|formular|form|text|ecran)[a-z]*"
    r"(?: (?:de|despre|about|cu|with|care spune|care zice|that says|cookies?|for|pentru))* $")
_SHOWN_RULE = re.compile(r" (?:cookies? )?(?:banner|button|checkbox|page|popup|pop-up|modal|link|form|text|notice|screen)s?(?![a-z0-9])")
# A redesign is a question of looks only when the thing can be seen: "redesign the settings page", not "... the schema".
_LOOKS = ("redesign the", "refa designul", "un redesign")
_VISIBLE = re.compile(
    r"(?: (?!(?:of|for|in|from|behind|that|so)(?![a-z0-9]))[^ .!?,;:]+){0,3}? (?:(?:home|web)?page|(?:web)?site(?:-?ul(?:ui)?|-?uri(?:le|lor)?)?|"
    r"screen|dashboard(?:ul(?:ui)?)?|header|footer|menu|navbar|sidebar|button|card|form|modal|popup|logo|banner|layout|interface|"
    r"app|theme|widget|shop|storefront|ui|pagin(?:a|ii|ile|ilor)|ecran(?:ul(?:ui)?|e|ele|elor)?|meniu(?:l|lui)?|buton(?:ul|ului|ane|anele)?|"
    r"formular(?:ul|ului)?|interfat(?:a|ei)|interfetei|aplicati(?:e|a|ei)|magazin(?:ul|ului)?|portofoliu(?:l|lui)?)s?(?![a-z0-9])"
    r"(?! (?:architecture|backend|api|cache|caching|schema|logic|server|database|code|state|store|engine|validation|handler|service|"
    r"data|model|tests?)(?![a-z0-9]))")
_DESCRIBES = re.compile(r"(?<![a-z0-9])(?:care|unde|who|that|which|where|ce (?:trebuie |pot )?sa|cum sa) [^.!?,;:]*$")
_SENTENCE_END = re.compile(r"[.!?](?: |$)")
_WINDOW = 80  # characters looked at in front of a trigger


def _ruled_out(text: str, trigger: str, start: int, end: int) -> bool:
    """The owner refuses the thing this occurrence names, or "redesign the" is about something without a look."""
    if trigger in _LOOKS and not _VISIBLE.match(text, end):
        return True
    before = text[max(0, start - _WINDOW):start]
    m = _NEGATED.search(before)
    if not m or _STATE.match(trigger) or _MISSING.search(before) or text.startswith(" compliant", end):
        return False
    return not (m[0].startswith(("no ", "fara ", "without ")) and _NEEDED.match(text, end))


def _orders(text: str) -> list:
    """(end, itself) of every repair order; `itself` = it names no thing of its own to repair."""
    return [(m.end(), bool(m["it"] or _ITSELF.match(text, m.end()))) for m in _REPAIR.finditer(text)]


def _asked_for(text: str, trigger: str, repair: int, start: int, end: int) -> bool:
    """After another repair, ordered at `repair`: the thing named at start:end is a request of its own."""
    if _DEFINITE.match(text, end):
        return False
    stop = _SENTENCE_END.search(text, end)
    stop = stop.end() if stop else len(text)
    m = _ASKED.search(text, max(0, start - _WINDOW), start)
    # "apoi scena 3d" is "then THE 3d scene": the Romanian -a is an article, so such a trigger needs "o" in front
    if m and (m["article"] or not trigger.split()[0].endswith("a")):
        if m["item"] and _THESE.match(text, repair, start):
            return False
        return bool(m["article"] or m["next"] or _NOTHING_SAID.match(text, end)) and not _FAILS.search(text, m.start(), stop)
    opens = [e.end() for e in _SENTENCE_END.finditer(text, 0, start)]
    sentence = text[opens[-1]:stop] if opens else ""
    return sentence.rstrip().endswith("?") and not (_THE.search(text, max(0, start - 6), start) or _WHY.search(sentence) or _FAILS.search(sentence))


def _repaired(text: str, orders: list, trigger: str, start: int, end: int) -> bool:
    """The request repairs the thing named at start:end instead of working on it."""
    if not orders and not _FAULT.search(text, 0, start):
        return False
    before = text[max(0, start - _WINDOW):start]
    if trigger in _RULES:
        return bool(_FAULT.search(before) or _SHOWS_RULE.search(before) or _SHOWN_RULE.match(text, end))
    if _WORK.search(before) or _INCOMPLETE.match(text, end):
        return False
    if _FAULT.search(before):
        return True
    i = bisect_right(orders, start, key=itemgetter(0))
    if i:
        return not _asked_for(text, trigger, orders[i - 1][0], start, end)
    i = bisect_left(orders, end, key=itemgetter(0))
    if i == len(orders):
        return False
    after, itself = orders[i]
    between = text[max(end, after - _WINDOW):after]
    # "landing page pentru un atelier care vinde si repara biciclete": the verb belongs to the workshop
    if _DESCRIBES.search(between):
        return False
    return itself or bool(_FAILS.search(between)) or text.find(text[start:end], after, after + _WINDOW) >= 0


def _hits(views: tuple, entry: dict) -> int:
    """How many triggers of `entry` the request really uses. Not counted: an occurrence inside one of the entry's
    `except` phrases, a refused one, and hits that are all `weak` while the thing they name is only being repaired."""
    found, enough = set(), False
    weak = set(_phrases(entry, "weak"))
    for text in views:
        skip = [s for x in _phrases(entry, "except") for s in _spans(text, x)]
        orders = None
        for stem, key in ((False, "triggers"), (True, "stems")):
            for t in _phrases(entry, key):
                if t in found and enough:
                    continue
                for start, end in _spans(text, t, stem):
                    if any(a <= start and end <= b for a, b in skip) or _ruled_out(text, t, start, end):
                        continue
                    found.add(t)
                    if t in weak and not enough:
                        if orders is None:
                            orders = _orders(text)
                        enough = not _repaired(text, orders, t, start, end)
                    else:
                        enough = True
                    if enough:
                        break
    return len(found) if enough else 0


# ---- is the specialist here? ---------------------------------------------------------------------------------------

_BUILTIN_AGENTS = frozenset({"explore"})  # ships with the runtime: no file to look for
_AGENT_RE = re.compile(r"^[A-Za-z0-9_-]{1,60}$")
_MAX_PARENTS = 8


def _bases() -> list:
    """Folders that may hold `.claude/` or `.agents/`: the project (with its parents up to the repository root), the
    user's home and the tree this file runs from."""
    here = Path(os.environ.get("CLAUDE_PROJECT_DIR") or os.getcwd())
    out = []
    for p in (here, *here.parents)[:_MAX_PARENTS]:
        out.append(p)
        if (p / ".git").exists():
            break
    out.append(Path.home())
    own = REGISTRY.parent.parent.parent  # <base>/.claude/skills/cost-router/registry.json
    if own.name == ".claude":
        out.append(own.parent)
    return list(dict.fromkeys(out))


def is_present(entry: dict, bases: list) -> bool:
    """False only when the entry's skill or agent file is in none of `bases`. Kind "external" (a plugin) keeps its
    files elsewhere: unknown is not missing. Checked per prompt, never compiled in, so it cannot go stale."""
    if entry["kind"] == "external":
        return True
    agent = entry.get("subagent_type")
    if agent is not None:
        if not isinstance(agent, str) or not _AGENT_RE.match(agent):
            return False
        return agent.lower() in _BUILTIN_AGENTS or any(
            os.path.isfile(b / ".claude" / "agents" / f"{agent}.md") for b in bases)
    return any(os.path.isfile(b / d / "skills" / entry["id"] / "SKILL.md") for b in bases for d in (".claude", ".agents"))


def _compatible(entry: dict, task_class: str) -> bool:
    return task_class not in POLICY_CLASSES or task_class in entry["task_classes"]


def select(prompt: str, task_class: str, registry: dict | None = None) -> dict | None:
    """-> {"id", "kind", "overlay", "acceptance", "tier", "run_in"?} or None. Never raises.
    With an explicit `registry` the choice is made from the text alone, without looking for files on this machine."""
    try:
        reg = registry if registry is not None else load()
        if not reg:
            return None
        views = _views(fold(_LINE_END.sub(". ", str(prompt)[:MAX_PROMPT])))
        ranked: dict = {"overlay": [], "other": []}
        for e in reg.values():
            if e.get("selectable") is False:
                continue  # a gated entry (fable-executor): never selected by text, whatever triggers it carries
            if e["id"] == "cost-router" or not _compatible(e, task_class):
                continue  # the overlay "cost-router" is the router itself: naming it adds nothing
            h = _hits(views, e)
            if not h:
                continue
            untrusted = bool(e.get("untrusted"))
            prio = min(e["priority"], UNTRUSTED_PRIORITY_CAP) if untrusted else e["priority"]
            if e.get("stems") and not _hits(views, {**e, "stems": ()}):
                if any(_TECH.search(v) for v in views):
                    continue
                prio = min(prio, STEM_ONLY_PRIORITY)
            key = (-prio, untrusted, -h, e["id"])  # trusted entries win a priority tie
            ranked["overlay" if e["kind"] == "overlay" else "other"].append((key, e))
        bases = _bases() if registry is None and any(ranked.values()) else None

        def first(slot: str) -> dict | None:
            return next((e for _, e in sorted(ranked[slot], key=lambda r: r[0])
                         if bases is None or is_present(e, bases)), None)

        main, over = first("other"), first("overlay")
        lead = main or over
        if lead is None:
            return None
        return {"id": lead["id"], "kind": lead["kind"],
                "overlay": over["id"] if (main is not None and over is not None) else None,
                "acceptance": "" if lead.get("untrusted") else str(lead.get("acceptance") or "")[:200],
                "tier": list(lead.get("tier") or []), "subagent_type": lead.get("subagent_type")}
    except Exception:
        return None


def local_only_hits(prompt: str, registry: dict | None = None) -> list:
    """Ids of the trusted local_only (privacy) entries whose trigger appears in `prompt`, whatever the task class and
    whatever stands around the trigger: a negation or an `except` phrase never hides private material, and neither
    does a missing agent file. Used to keep the gated fable-executor off privacy work; scans the whole text with
    fold_strict. [] when the registry cannot be loaded (callers that need a guarantee check the registry themselves)."""
    try:
        reg = registry if registry is not None else load()
        if not reg:
            return []
        views = _views(fold_strict(str(prompt)))  # the WHOLE text (no MAX_PROMPT head), look-alikes folded (M12)
        return sorted(e["id"] for e in reg.values()
                      if e.get("privacy") == "local_only" and not e.get("untrusted") and _mentions(views, e))
    except Exception:
        return []


def spec_token(sel: dict | None) -> str:
    """`spec=<id>` or `spec=<id>+<overlay>`; empty when there is no selection."""
    if not sel:
        return ""
    return "spec=" + sel["id"] + ("+" + sel["overlay"] if sel.get("overlay") else "")
