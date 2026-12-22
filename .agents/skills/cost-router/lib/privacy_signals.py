"""Does the text of a request say that the work must stay on this machine?

One reading for every router (`unified_route`, `AgentRouter`), in English and Romanian. The answer can
only raise the privacy of a request: False means "not recognised", never "the cloud is allowed". A caller
that knows the work is private passes the explicit argument, which is the guarantee.

The text is cut into words, each word gets its classes (negation, hand-over verb, local model, ...), and
four ideas are looked for:
  nothing leaves       "do not upload the file anywhere", "datele nu pleaca de pe laptop"
  only this machine    "keep it on this computer", "proceseaza totul local"
  only a local model   "use ollama, nothing else", "doar cu un model local"
  no provider          "without any external service", "nu vreau cloud"
Every look-around has a fixed width, so the time is linear in the length of the text.

A sentence that can be read either way counts as private: a wrong "local" costs quality, a wrong "cloud"
cannot be taken back. What is not a request about data stays ordinary work: a feature ("implement offline
mode", "make the app work without internet"), a fault ("the upload to the cloud does not work"), a local
thing ("the local storage bug") or a development habit ("run the tests locally").
"""
from __future__ import annotations

import functools
import re
import unicodedata
from typing import Iterable

# -- text ---------------------------------------------------------------------


def fold(text: str) -> str:
    """Lowercase, no diacritics, single spaces.

    Invisible format characters are dropped and control characters become spaces, so neither can hide a
    word from a detector."""
    out = []
    for c in unicodedata.normalize("NFKD", text.lower()):
        category = unicodedata.category(c)
        if category == "Cf" or unicodedata.combining(c):
            continue
        out.append(" " if category in ("Cc", "Cs", "Zl", "Zp") else c)
    return " ".join("".join(out).replace("\u2019", "'").split())


# -- word classes ---------------------------------------------------------------
# Whole words, then stems ("trimi" covers trimite, trimiti, trimis, trimiterea).

_WORDS = {
    "neg": "not don't dont never no without cannot can't mustn't shouldn't nothing none nobody zero avoid nor "
           "nu fara nimic niciodata nici niciun nicio nimeni n evita evitati eviti interzis forbidden",
    "nothing": "nothing nimic",
    "only": "only just exclusively solely strictly purely entirely fully everything all "
            "doar numai exclusiv strict totul tot complet integral",
    "limit": "only exclusively solely strictly doar numai exclusiv strict",
    "send": "send sending sent share shared sharing transmit transmitted transmitting forward forwarding expose "
            "exposing submit submitting disclose hand pass passing give da dai dati",
    "post": "post posting publish publishing sync syncing put putting pune puneti pui publica publici publicati publicat posta postezi sincroniza",
    "leave": "leave leaves leaving exit exits escape escapes plece iasa iese ies",
    "reach": "go goes going reach reaches reaching get gets end ends",
    "use": "use uses using with via through on by call calling let lasa ask cu prin pe folosind apela apelezi",
    "cloud": "online saas hosted",
    "vendor": "provider providers vendor vendors openai chatgpt anthropic google gemini claude copilot company net",
    "external": "external remote third outside",
    "service": "service services api apis server servers provider providers tool tools model models ai host site "
               "sites vendor vendors party parties call calls request requests llm llms endpoint endpoints website websites",
    "everywhere": "anywhere nowhere anyone anybody anything nobody elsewhere outside externally out "
                  "nicaieri niciunde nimanui nimeni nimic altundeva altcineva altcuiva somebody someone undeva somewhere departe afara",
    "any": "any orice oricarui vreun vreunui vreo niciun niciunui nicio other another alt alta alte altui altor",
    "machine": "machine computer pc laptop device workstation premises prem masina statia statie",
    "place": "building office house organization organisation company network firma firmei birou biroul casa retea "
             "reteaua organizatie organizatia companie compania institutie institutia spital spitalul",
    "own": "this my our the acest aceasta acesta acestui asta meu mea nostru noastra",
    "local": "local locally",
    "localish": "local locala locale locali localele",
    "model": "model models llm llms ai inference compute hardware processing resources tools runtime worker agent",
    "keep": "keep keeps kept stay stays staying leave lasa lasati remain remains tine tineti tinem",
    "process": "process processing handle analyze analyse analyzing summarize summarise summarizing translate do run work "
               "execute perform transcribe extract classify read review index search "
               "ruleaza rulati rulam ruleze executa executi lucreaza lucrati lucram lucrezi rezuma rezumati analizeaza analizati "
               "tradu traduce traduceti transcrie extrage clasifica citeste fa faci faceti facem face facut facuta indexeaza interpreteaza",
    "data": "data notes note file files document documents doc docs text texts content contents record records info "
            "information report reports letter letters contract contracts photo photos picture pictures recording recordings "
            "transcript transcripts conversation conversations message-history folder database archive "
            "asta astea acestea datele date pozele poze",
    "it": "it this them these those that everything all totul tot asta astea aceasta acestea le l o ele",
    "filler": "use using run running with on via the a an my our any this it them is be done do work through by "
              "cu prin pe un o in la folosi foloseste folositi folosind ruleaza ruleze fie sa proceseaza lucreaza inferenta",
    "after": "for and or but on in with please because since so as if when this that instead then thanks here too always "
             "now only it no nothing without never not do don't are is must exclusively strictly my "
             "pentru si sau dar iar ca te va fara cu pe in din aici doar numai acum sunt este e nu sa te-rog exclusiv strict "
             "azi today nimic la contin contine fiindca deoarece",
    "sender": "app application form server script button page site website service job backup bot client module function "
              "program system widget endpoint worker plugin feature it "
              "aplicatia aplicatie formularul serverul scriptul butonul pagina site-ul siteul serviciul jobul backup backupul "
              "botul clientul modulul functia programul sistemul endpointul workerul pluginul ul",
    "product": "app application site website page game editor player feature client mode pwa widget map dashboard program plugin "
               "extension software tool product it aplicatia aplicatie aplicatiei site siteul site-ul pagina jocul joc editorul "
               "programul harta modul functia pluginul player playerul clientul",
    "works": "work works working run runs running function functions load loads open play start usable available "
             "mearga merge functioneze functioneaza porneasca ruleze ruleaza utilizabil disponibil deschida",
    "fault": "merge mearge functioneaza porneste reuseste apare exista este e sunt are am se pot poate gaseste raspunde ajunge mai "
             "connect reach access sync open load log see find work works resolve ping longer",
    "is": "is are was were has have had does did there when if exista are daca cand",
    "breaks": "fails fail failing crashes crash happens appears breaks occurs works work reproduces reproducible bug slow "
              "apare crapa pica merge functioneaza intampla reproduce esueaza vad",
    "must": "must should may shall mustn't shouldn't allowed want let need trebuie voie vreau vrem vrea "
            "doresc lasa lasi permis",
    "devthing": "test tests suite server app build database migration migrations container docker project site emulator lint "
                "linter script pipeline branch backup copy copie folder repo repository environment stack service frontend backend "
                "cluster baza proiectul proiect containerul mediul benchmark benchmarks package pachetul fisier un",
    "message": "email emails mail mesaj mesajul message newsletter notification notifications sms reply invoice "
               "raspuns raspunsul emailul mailul mailuri emailuri notificare notificari factura invitatia invitation",
    "private": "private confidential sensitive privat privata private privati confidentiale confidentiala sensibile sensibil",
    "how": "how cum",
    "false": "false 0 no off none",
    "repeat": "twice again same ori aceeasi acelasi iar",
}
_STEMS = {
    "send": ("upload", "trimi", "incarc", "urca", "urci", "urc", "transmi", "partaj", "impart", "distribu", "expedi",
             "divulg", "dezvalui"),
    "leave": ("plec", "pleac", "paras"),
    "reach": ("ajung", "ajunga"),
    "use": ("folos", "utiliz"),
    "cloud": ("cloud", "internet"),
    "vendor": ("furnizor",),
    "external": ("extern", "tert"),
    "service": ("servici", "server", "furnizor", "site", "model", "instrument", "apel", "unelt", "api"),
    "everywhere": ("exterior",),
    "machine": ("calculator", "laptop", "dispozitiv"),
    "model": ("model", "llm", "inferent", "procesar", "resurs", "unelt", "instrument", "agent", "ollama"),
    "keep": ("pastr", "raman", "ramin", "ramas"),
    "process": ("proces", "prelucr", "rezum", "analiz", "traduc"),
    # after a Romanian verb "local" is always an adverb ("proceseaza local pozele"): an adjective follows its noun
    "adverb_next": ("proceseaz", "procesat", "procesez", "prelucr", "rezuma", "analizeaz", "tradu", "ruleaz", "lucreaz", "transcri"),
    "data": ("fisier", "document", "notit", "dosar", "text", "continut", "contract", "raport", "scrisor", "inregistrar",
             "transcri", "conversati", "informati", "analize", "imagin"),
    "devthing": ("test", "server", "aplicat", "migr", "script"),
    "product": ("aplicat",),
}
_WORD_CLASSES: dict[str, frozenset[str]] = {}
for _name, _list in _WORDS.items():
    for _word in _list.split():
        _WORD_CLASSES[_word] = _WORD_CLASSES.get(_word, frozenset()) | {_name}
_NONE: frozenset[str] = frozenset()


@functools.lru_cache(maxsize=8192)
def _classes(word: str) -> frozenset[str]:
    found = {name for name, stems in _STEMS.items() if word.startswith(stems)}
    return _WORD_CLASSES.get(word, _NONE) | found


_TOKEN = re.compile(r"[a-z0-9]+(?:'[a-z]+)?|[^\sa-z0-9'_-]")
_COMMA = ","


class _Text:
    """The words of a request with their classes; punctuation is a token without classes."""

    def __init__(self, goal: str):
        self.words = _TOKEN.findall(fold(goal))
        self.kinds = [_classes(w) if w[0].isalnum() else _NONE for w in self.words]
        self.size = len(self.words)
        self.about_a_message = any("message" in k for k in self.kinds)
        self.private = any("private" in k for k in self.kinds)

    def word(self, i: int) -> str:
        return self.words[i] if 0 <= i < self.size else ""

    def has(self, i: int, *names: str) -> bool:
        return 0 <= i < self.size and any(n in self.kinds[i] for n in names)

    def stop(self, i: int, comma: bool = True) -> bool:
        """The end of the text or of the clause (with `comma=False`: of the sentence)."""
        if not 0 <= i < self.size:
            return True
        w = self.words[i]
        return not w[0].isalnum() and (comma or w != _COMMA)

    def ahead(self, i: int, width: int, comma: bool = True) -> Iterable[int]:
        for j in range(i + 1, min(i + 1 + width, self.size)):
            if self.stop(j, comma):
                return
            yield j

    def behind(self, i: int, width: int, comma: bool = True) -> Iterable[int]:
        for j in range(i - 1, max(i - 1 - width, -1), -1):
            if self.stop(j, comma):
                return
            yield j

    def ends(self, i: int) -> bool:
        """Position `i` ends the phrase, so the word before it is not an adjective of something else."""
        return self.stop(i) or self.has(i, "after")

    # -- readings shared by the four ideas --

    def told(self, i: int) -> bool:
        """The negation at `i` is an order or a rule, not the description of a fault or of a product."""
        w, before, after = self.word(i), self.word(i - 1), self.word(i + 1)
        if before == "sa" or self.has(i - 1, "must") or w in ("mustn't", "shouldn't"):
            return True
        if w in ("not", "no", "n") and self.has(i - 1, "is") and after not in ("to", "allowed"):
            return False
        if w == "nu" and self.has(i - 1, "sender"):
            return False
        if after in ("only", "doar", "numai", "longer") and w in ("not", "nu", "no"):
            return False
        return not (w in ("nu", "can't", "cannot", "not") and self.has(i + 1, "fault"))

    def cloudy(self, i: int) -> bool:
        """A place outside this machine: the cloud, a hosted service, an external provider."""
        if self.has(i, "cloud"):
            return not (self.word(i) == "hosted" and self.word(i - 1) == "self")
        if self.has(i, "external"):
            near = [j for j in (i - 2, i - 1, i + 1, i + 2) if self.has(j, "service")]
            return bool(near) and not self.word(i + 2).startswith(("librar", "depend", "packag"))
        return False

    def feature(self, i: int) -> bool:
        """Just before `i` stands what a product does: "the app works ...", "aplicatia sa mearga ..."."""
        back = list(self.behind(i, 8))
        works = [j for j in back if self.has(j, "works")]
        return any(self.has(j, "product") or self.word(j) in ("make", "let", "that", "which", "care", "to")
                   for w in works for j in back if j < w)

    def local_model(self, i: int) -> int:
        """The position after a phrase that names a local model and starts at `i`, or 0."""
        if self.word(i) == "ollama":
            return i + 1
        if self.word(i) == "on" and self.word(i + 1) in ("device", "prem", "premises"):
            return i + 2
        if self.word(i) in ("local", "offline"):
            for j in (i + 1, i + 2):
                if self.has(j, "model"):
                    return j + 1
        for j in (i + 1, i + 2):  # "modelul local", "un model instalat local"
            if self.has(i, "model") and self.has(j, "localish"):
                return j + 1
        return 0


# -- the four ideas -------------------------------------------------------------

def _nothing_leaves(t: _Text) -> bool:
    for i in range(t.size):
        if t.has(i, "send", "post"):
            neg = next((j for j in t.behind(i, 7) if t.has(j, "neg")), None)
            if neg is not None and _not_handed_over(t, neg, i):
                return True
        elif t.has(i, "leave", "reach"):
            neg = next((j for j in t.behind(i, 7) if t.has(j, "neg")), None)
            if neg is not None and _does_not_leave(t, neg, i):
                return True
    return False


def _not_handed_over(t: _Text, neg: int, verb: int) -> bool:
    if t.has(neg, "nothing") and t.word(neg + 1) != "nu":  # "nothing may be sent", not "nothing happens when I send"
        return t.word(neg + 2) == "to" or not any(t.has(k, "is", "breaks", "fault") for k in range(neg + 1, verb))
    if not t.told(neg) or (t.word(verb - 1) == "se" and t.word(verb - 2) != "sa"):
        return False
    weak = not t.has(verb, "send")  # publish, post, sync: also words of ordinary releases
    last = verb
    for j in t.ahead(verb, 10, comma=False):
        if t.word(j) == _COMMA:
            if not t.has(j + 1, "send", "post"):
                break
            continue
        if t.has(j, "everywhere") and not (weak and t.word(j) in ("anything", "nimic", "out")):
            return True
        if t.cloudy(j) or (t.has(j, "vendor") and not weak) or (
                t.has(j, "service", "place") and (t.has(j - 1, "any") or t.word(j - 1) in ("a", "un"))):
            return True
        last = j
    if weak or t.about_a_message:
        return False
    if last == verb:  # "confidential, do not share"; "my notes should never be uploaded"
        return t.private or (t.has(neg - 1, "must") and any(t.has(j, "data") for j in t.behind(neg, 4)))
    if any(t.has(j, "repeat") for j in range(verb + 1, last + 1)):
        return False
    named = [j for j in range(verb + 1, last + 1) if t.has(j, "data", "it")]
    return bool(named) and named[-1] == last and last - verb <= 5


def _does_not_leave(t: _Text, neg: int, verb: int) -> bool:
    nothing = t.has(neg, "nothing") or any(t.has(j, "nothing") for j in t.behind(verb, 7))
    ruled = t.word(neg - 1) == "sa" or t.word(neg) in ("interzis", "forbidden") or any(t.has(j, "must") for j in range(max(neg - 3, 0), verb))
    about_data = nothing or any(t.has(j, "data", "it") and t.word(j) != "that" for j in t.behind(neg, 4))
    if not (ruled or about_data):
        return False
    for j in t.ahead(verb, 8):
        if t.has(j, "everywhere", "vendor") or t.cloudy(j) or (t.has(j - 1, "any") and t.has(j, "service", "place")):
            return True
        if t.has(verb, "leave") and (t.has(j, "machine", "place") or t.word(j) in ("aici", "here")):
            return True
    return nothing and t.has(verb, "leave") and t.stop(verb + 1)


def _only_this_machine(t: _Text) -> bool:
    for i in range(t.size):
        if t.has(i, "keep") and _kept_here(t, i):
            return True
        here = t.word(i) == "locally" or (
            t.word(i) in ("local", "offline") and (t.ends(i + 1) or t.has(i - 1, "adverb_next")))
        if here and (_worked_here(t, i) or _alone(t, i)):
            return True
        if t.has(i, "machine", "place") and (_only_on(t, i) or _worked_on(t, i)):
            return True
        if t.word(i) == "air" and t.word(i + 1) == "gapped" and t.ends(i + 2):
            return True
    return False


def _kept_here(t: _Text, verb: int) -> bool:
    if t.word(verb + 1) in ("cont", "seama", "minte") or any(t.has(j, "neg") for j in t.behind(verb, 2)):
        return False
    def names_data(j: int) -> bool:
        if t.has(j, "it") and t.has(j + 1, "machine", "place"):
            return False  # the "this" of "on this device"
        return t.has(j, "data", "it") or t.word(j) in ("thing", "work", "processing")

    named = any(names_data(j) for j in t.behind(verb, 4))
    for j in t.ahead(verb, 9):
        if named and (t.word(j) in ("locally", "aici", "here", "offline") or t.word(j) == "local") and t.ends(j + 1):
            return True
        if named and t.has(j, "machine") and t.word(j + 1) not in ("storage", "memory", "id", "list", "settings"):
            return True
        if t.word(j) in ("us", "noi") and t.word(j - 1) in ("between", "intre"):
            return True
        if named and t.word(j - 1) == "la" and t.word(j) in ("mine", "noi"):
            return True
        if named and t.word(j) in ("off", "from") and any(t.cloudy(k) for k in (j + 1, j + 2)):
            return True
        named = named or names_data(j)
    return False


def _on_own(t: _Text, place: int) -> int:
    """The preposition of "on this machine", "pe laptopul meu"; -1 when it is not such a phrase."""
    if t.word(place + 1) in ("storage", "screen", "screens", "memory", "id", "list", "settings"):
        return -1
    prep = next((j for j in t.behind(place, 4) if t.word(j) in ("on", "pe", "in")), -1)
    owned = any(t.has(j, "own") and t.word(j) != "the" for j in (*range(prep + 1, place), place + 1))
    return prep if prep >= 0 and (owned or t.word(prep) == "pe" or t.has(prep + 1, "own")) else -1


def _worked_on(t: _Text, place: int) -> bool:
    """ "summarize it on my laptop"; not "the site runs on my laptop"."""
    prep = _on_own(t, place)
    if not t.has(place, "machine") or prep < 0 or not any(
            t.has(j, "own") and t.word(j) != "the" for j in (*range(prep + 1, place), place + 1)):
        return False
    back = list(t.behind(prep, 5))
    if any(t.has(j, "model") for j in back) and any(t.has(j, "use") and not t.has(j, "own") for j in back):
        return True  # "use the model on my laptop"
    return _worked_here(t, prep) and not any(t.has(j, "breaks") and not t.has(j, "process") for j in t.behind(prep, 6))


def _worked_here(t: _Text, here: int) -> bool:
    """ "process the file locally", "lucreaza offline"; not "run the tests locally"."""
    between = []
    for j in t.behind(here, 9):
        if t.has(j, "process"):
            before = list(t.behind(j, 3))
            if any(t.has(k, "neg", "how") for k in before) or t.feature(here):
                return False
            return not any(t.has(k, "devthing") for k in between)
        between.append(j)
    return False


def _alone(t: _Text, i: int) -> bool:
    """ "offline: summarize ..." - the word is a clause of its own."""
    start = i - 1 if t.word(i - 1) in ("stay", "ramai", "ramaneti", "strict", "strictly") else i
    return t.stop(start - 1) and t.ends(i + 1) and t.size > 1 and t.word(start - 1) != ":"


def _only_on(t: _Text, place: int) -> bool:
    """ "only on this machine", "doar cu ce ai pe calculatorul asta"; not "it crashes only on my laptop"."""
    prep = _on_own(t, place)
    if prep < 0:
        return False
    limit = next((j for j in (place + 1, place + 2) if t.has(j, "limit") or t.word(j) == "atat"), None)
    if limit is None:
        for j in t.behind(prep, 6):
            if t.has(j, "limit") or t.word(j) == "just":
                limit = j
                break
            if not (t.has(j, "filler", "use", "process", "model", "it") or t.word(j) in ("what", "you", "have", "ce", "ai", "de", "that")):
                break
    return limit is not None and not any(t.has(j, "breaks") for j in t.behind(min(limit, prep), 6))


def _only_a_local_model(t: _Text) -> bool:
    for i in range(t.size):
        end = t.local_model(i)
        if not end and not t.has(i, "local"):
            continue
        stands = t.ends(end or i + 1) or t.word(i) == "locally" or t.word(i - 1) in ("doar", "numai")
        if stands and _limited_before(t, i):
            return True
        if _limited_after(t, end or i + 1):
            return True
        if end and (stands or t.word(i - 1) in ("let", "ask") or t.word(i - 2) in ("let", "ask")) and _chosen(t, i):
            return True
    return False


def _limited_before(t: _Text, i: int) -> bool:
    for j in t.behind(i, 6):
        if t.has(j, "only") or (t.word(j) == "but" and t.word(j - 1) == "nothing"):
            return not any(t.has(k, "breaks", "devthing") and not t.has(k, "process") for k in t.behind(j, 3))
        if not t.has(j, "filler", "use", "process"):
            return False
    return False


def _limited_after(t: _Text, end: int) -> bool:
    """ "local only", "ollama, nothing else"; not `local_only=False` and not "a local_only flag"."""
    j = end + 1 if t.word(end) == _COMMA else end
    if t.word(j) in ("and", "si"):
        j += 1
    if t.word(j) in ("nothing", "nimic") and t.word(j + 1) in ("else", "altceva"):
        return True
    if j != end or not t.has(j, "limit"):
        return False
    if t.word(j + 1) in ("=", ":") and t.has(j + 2 + (t.word(j + 2) in ('"', "'")), "false"):
        return False
    return t.ends(j + 1)


def _chosen(t: _Text, i: int) -> bool:
    """ "with a local model", "rezuma cu ollama"."""
    for j in t.behind(i, 4):
        if t.has(j, "use") or (t.word(j) == "de" and t.has(j - 1, "process")):
            if any(t.has(k, "neg", "how") or t.word(k) in ("about", "despre") for k in t.behind(j, 2)):
                return False
            return t.word(i) != "ollama" or any(t.has(k, "process") for k in t.behind(j, 10))
        if not t.has(j, "filler", "own"):
            return False
    return False


def _no_provider(t: _Text) -> bool:
    for i in range(t.size):
        if not t.has(i, "neg") or not t.told(i):
            continue
        for j in t.ahead(i, 7):
            if not t.cloudy(j):
                continue
            named_one = t.has(j, "external") and any(t.word(k) == "the" for k in range(i, j))
            offline_notice = t.word(i) == "no" and t.word(j + 1) in ("connection", "access", "error")
            fault = any(t.word(k) in ("reach", "connect", "conecta", "conecteaza") for k in range(i, j)) \
                and not any(t.has(k, "must") for k in range(max(i - 2, 0), j))
            if not (named_one or offline_notice or fault or t.feature(i)):
                return True
            break
    return False


def asks_for_local_only(goal: str) -> bool:
    """True when the text itself says that the work must stay on this machine (English or Romanian)."""
    t = _Text(goal)
    return _nothing_leaves(t) or _only_this_machine(t) or _only_a_local_model(t) or _no_provider(t)
