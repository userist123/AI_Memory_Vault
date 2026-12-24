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
thing ("the local storage bug"), a development habit ("run the tests locally") or a release step that waits
("do not push yet, keep it local"). `_described` and the `building` flag hold that line.

Words are best effort. The sure word is the mark #local, first or last on the first line of any text.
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
            "exposing submit submitting disclose hand pass passing give da dai dau dati",
    "post": "paste pasting lipi lipeste lipesti show arata arati post posting publish publishing sync syncing put "
            "putting pune puneti pui publica publici publicati publicat posta postezi sincroniza",
    "leave": "leave leaves leaving exit exits escape escapes plece iasa iese ies iesi",
    "reach": "go goes going reach reaches reaching get gets end ends",
    "use": "use uses using with via through on by call calling let lasa ask cu prin pe folosind apela apelezi",
    "cloud": "online saas hosted",
    "vendor": "provider providers vendor vendors openai chatgpt gpt anthropic google gemini claude copilot company net",
    "external": "external remote third outside",
    "service": "service services api apis server servers provider providers tool tools model models ai host site "
               "sites vendor vendors party parties call calls request requests llm llms endpoint endpoints website websites",
    "everywhere": "anywhere nowhere anyone anybody anything nobody elsewhere outside externally out nicaieri niciunde "
                  "nimanui nimeni nimic terti tertilor altundeva altcineva altcuiva somebody someone undeva somewhere "
                  "departe afara",
    "any": "any orice oricarui vreun vreunui vreo niciun niciunui nicio other another alt alta alte altui altor",
    "machine": "machine computer pc laptop device workstation premises prem gpu masina statia statie",
    "place": "building office house organization organisation company network firma firmei birou biroul casa retea "
             "reteaua organizatie organizatia companie compania institutie institutia spital spitalul hospital clinic",
    "own": "this my our the acest aceasta acesta acestui asta meu mea nostru noastra",
    "local": "local locally",
    "localish": "local locala locale locali localele",
    "model": "model models llm llms llama mistral qwen gemma ai inference compute hardware processing resources tools "
             "runtime worker agent",
    "keep": "keep keeps kept stay stays staying leave lasa lasati remain remains tine tineti tinem",
    "process": "process processing edit proofread handle analyze analyse analyzing summarize summarise summarizing translate do run work "
               "execute perform transcribe extract classify read review index search ruleaza rulati rulam ruleze executa "
               "executi lucreaza lucrati lucram lucrezi rezuma rezumati analizeaza analizati tradu traduce traduceti "
               "transcrie extrage clasifica citeste fa faci faceti facem face facut facuta indexeaza interpreteaza",
    "data": "data notes note file files document documents doc docs text texts content contents record records info "
            "information details detalii names numbers papers report reports letter letters contract contracts photo photos picture "
            "pictures recording recordings transcript transcripts interview interviul minutes scan scans scanurile "
            "conversation conversations message-history folder database archive asta astea acestea datele date pozele poze",
    "it": "it this them they these those that everything all totul tot asta astea aceasta acestea le l o ele",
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
    "fault": "merge mearge functioneaza porneste reuseste apare exista este e sunt are am se pot poate gaseste raspunde "
             "ajunge mai connect reach access sync open load log see find work works resolve ping longer",
    "is": "is are was were has have had does did there when if exista are daca cand",
    "breaks": "fails fail failing crashes crash happens appears breaks occurs works work reproduces reproducible bug slow "
              "apare crapa pica merge functioneaza intampla reproduce esueaza vad",
    "must": "must should may shall mustn't shouldn't allowed want let need trebuie voie vreau vrem vrea "
            "doresc lasa lasi permis",
    "devthing": "test tests suite server app build database migration migrations container docker project site emulator "
                "lint linter script pipeline branch backup copy copie folder repo repository environment stack service "
                "frontend backend cluster baza proiectul proiect containerul mediul benchmark benchmarks build buildul "
                "package pachetul fisier un",
    "message": "email emails mail mesaj mesajul message newsletter notification notifications sms reply invoice "
               "raspuns raspunsul emailul mailul mailuri emailuri notificare notificari factura invitatia invitation",
    "private": "private confidential sensitive privat privata private privati confidentiale confidentiala sensibile "
               "sensibil secret secreta secrete",
    "how": "how cum",
    "false": "false 0 no off none",
    "repeat": "twice again same ori aceeasi acelasi iar",
    # what the owner would not show to a stranger
    "material": "medical medic doctor health therapy patient patients bank tax taxes salary salaries payslip payslips "
                "payroll contract contracts diary letter letters photo photos will testament cv resume invoice invoices "
                "passport nda debts receipts receipt chitante chitantele loan divorce lawyer legal statements notes records "
                "customer's customers' client's clients' clientului clientilor poza poze pozele pozelor salariu salarii "
                "salariul impozit banca bancar bancare cont conturi personale jurnalul acte actele datorii datoriile "
                "buletinul pension passports avere sange personal personala",
    # the software that is worked on, what is done to it, and its way to others
    "dev": "code css html js sql nginx config port porturi portul bug bugs bugul branch repo repository codebase sqlite "
           "package pachetul docker endpoint endpoints library libraries fonts font cdn login cache app apps plugin "
           "installer importer component widget module modules function class backend frontend router hook hooks cod codul "
           "dependencies dependency adapter middleware rule rules regula regulile crawler scraper schema crud cli sdk "
           "linter regex build builds buildul functia functie clasa clase setarea",
    "soft": "page pages site website siteul pagina pagini paginii form formular formularul dashboard button butonul buton "
            "game joc jocul map harta feature player",
    "create": "implement implements build create add develop design code adauga adaugati creeaza construieste implementeaza "
              "implementati generate genereaza proiecteaza dezvolta make fa faci",
    "mend": "check turn disable enable fix repair write refactor run test tests debug update change move migrate review "
            "optimize explain find search continue configure setup deploy rename mock expose finish scrie scrieti repara "
            "repari rezolva ruleaza rulati testeaza explica cauta gaseste verifica modifica schimba muta configureaza "
            "optimizeaza expune continua termina refactorizeaza corecteaza lucreaza",
    "release": "push commit commits commitul commituri pr prs github gitlab deploy deploys deployment publish npm pypi "
               "branch branches branchul release staging artifacts artifact rebase diff",
    "yet": "yet inca deocamdata momentan until till pana before inainte",
    "user": "users user's users' utilizatorilor utilizatorului userilor visitors vizitatorilor",
    "handle": "add sort sorteaza sortez count numara compare compara check verifica list listeaza sum aduna organize organizeaza "
              "find extract look calculate calculeaza uita vezi",
    "work": "review analysis analyses summary work task job processing translation transcription comparison check audit reading "
            "analiza rezumat rezumatul lucru procesare procesarea prelucrare prelucrarea traducere transcriere comparatie "
            "verificare auditul revizie revizia revizuire revizuirea inferenta interpretare sarcina",
    "reading": "sum aduna count",
    "egress": "egress exfiltration",
    "see": "see sees seen read get have access vada vad vede citeasca primeasca",
    "modal": "must should shall may can will has need needs trebuie sa poate va ramane raman",
    "hosted": "self on ollama",
    "here": "local locally offline air device prem here aici",
    "option": "mode mod modul flag option optiune optiunea setting setare setarea support suport suportul feature toggle",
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
    "material": ("fluturas", "pacient", "scriso", "extrase", "extrasul", "factur", "declarati", "notit", "contractu", "contractel",
                 "medical", "pasapo", "testament"),
    "dev": ("test", "parser", "adapt", "script", "aplicat", "bibliote", "librar", "modulul", "hook", "migrar"),
    "handle": ("sort",),
    # work on a text, not on the software around it
    "reading": ("summar", "rezum", "translat", "tradu", "transcri", "extract", "extrag", "classif", "clasific", "analy", "analiz",
                "compar", "proces", "prelucr", "proofread", "sort", "numar", "calcul"),
}
_WORD_CLASSES: dict[str, frozenset[str]] = {}
for _name, _list in _WORDS.items():
    for _word in _list.split():
        _WORD_CLASSES[_word] = _WORD_CLASSES.get(_word, frozenset()) | {_name}
_NONE: frozenset[str] = frozenset()


# Words whose misspelling would lose the whole order; a typo is one letter missing, doubled or swapped.
_KEY_WORDS = ("offline", "cloud", "local", "locally", "laptop", "calculator", "calculatorul", "internet", "nicaieri", "anywhere",
              "upload", "trimite", "computer", "machine", "confidential", "push", "commit", "parser")
_TYPOS = {typo: word for word in _KEY_WORDS for i in range(len(word))
          for typo in ((word[:i] + word[i + 1:],) if len(word) > 5 else ())
          + (word[:i] + word[i] + word[i:], word[:i] + word[i + 1:i + 2] + word[i] + word[i + 2:])
          if typo not in ("could", *_KEY_WORDS)}


@functools.lru_cache(maxsize=8192)
def _classes(word: str) -> frozenset[str]:
    found = _WORD_CLASSES.get(word, _NONE) | {name for name, stems in _STEMS.items() if word.startswith(stems)}
    return found - {"dev", "devthing"} if "material" in found else found  # "testamentul" is no test


_QUOTED = re.compile(r"(?<![\w\"])[\"`\u201c\u201e\u00ab][^\n\"`\u201c\u201d\u201e\u00ab\u00bb]{1,200}[\"`\u201d\u00bb](?!\w)")
_DRAFT = frozenset("write draft compose prepare scrie redacteaza pregateste compune formuleaza".split())
_FOR_THIS = {("for", "this"), ("for", "these"), ("pentru", "asta"), ("pentru", "astea"), ("la", "asta")}
_CHANGES = frozenset("change modify update delete remove touch schimba modifica muta sterge atinge".split())
_LOOKUP = frozenset("search answer explain look cauta explica raspunde".split())
_MINE = frozenset("my mea meu mei mele our noastre nostru".split())
_LOOSE_DATA = ("file", "fisier", "folder", "text")  # as often a part of the code as a document
_CHECKS = ("check", "verif", "test", "assert", "prove", "ensures", "dovedes")
_BRANDS = frozenset("gpt openai chatgpt anthropic claude gemini copilot".split())
_NAMED_AI = _BRANDS | {"ai", "llm", "llms"}
_AI = _NAMED_AI | frozenset("model models agent agents modele modelul modelele agenti".split())
_SHIPPED = ("build", "packag", "pachet", "artifact", "release", "deploy", "image", "container", "docker", "publi")
_DO = frozenset("run ruleaza rulati make fa faci code".split())  # "run an offline code review", not "fix the offline review"
_TOKEN = re.compile(r"#[a-z0-9]+|[a-z0-9]+(?:'[a-z]+|(?<=s)'(?=\s))?|[^\sa-z0-9'_%-]")  # a mark (#local) is never a word
_COMMA = ","


class _Text:
    """The words of a request with their classes; punctuation is a token without classes."""

    def __init__(self, goal: str):
        words = _TOKEN.findall(fold(re.sub(r"\n\s*\n", " . ", goal)).replace("w/o ", "without ").replace(" - ", " , "))
        self.words = [_TYPOS.get(w, w) for w in words]
        self.kinds = [_classes(w) if w[0].isalnum() else _NONE for w in self.words]
        self.size = len(self.words)
        self.about_a_message = bool(self.having("message"))
        self.about_data = bool(self.having("data"))
        self._parts()
        self.sealed = any(self.says_private(i) for i in self.having("private"))
        papers = [i for i in self.having("material", "data") if self.is_material(i)]
        for i in papers:
            self.sentences[i].add("paper")
        self.material = bool(papers)
        self.drafted = any(self.word(i) in _DRAFT and any(self.has(j, "message") for j in self.ahead(i, 5))
                           for i in range(self.size))
        ordered = any(k & {"create", "mend", "yet"} and "dev" in k or "create" in k and k & {"soft", "option"} for k in self.sentences)
        self.released = any("release" in k for k in self.sentences) or any(
            self.word(i) == "ci" and self.word(i - 1) in ("in", "pe", "on", "the") for i in range(self.size))
        self.repository = not {"repo", "codebase", "repository"}.isdisjoint(self.words)
        self.building = not (self.material or self.sealed) and bool(
            ordered or self.released or self.repository)

    def _parts(self) -> None:
        """For every word the classes of its clause and of its sentence."""
        self.clauses, self.sentences = [], []
        clause: set[str] = set()
        sentence: set[str] = set()
        for word, kinds in zip(self.words, self.kinds):
            if not word[0].isalnum():
                clause = set()
                if word in ".;!?":
                    sentence = set()
            clause |= kinds
            sentence |= kinds
            self.clauses.append(clause)
            self.sentences.append(sentence)

    def says_private(self, i: int) -> bool:
        """ "it is confidential", "private: ..."; not "a private method", "case sensitive" or "the client secret"."""
        if self.word(i).startswith("secret") and self.word(i + 1) != ":" and self.word(i - 1) not in (
                "e", "este", "sunt", "is", "are"):
            return False
        return self.ends(i + 1) and self.word(i - 1) != "case"

    def is_material(self, i: int) -> bool:
        """Private papers of somebody, not a part of the software ("the invoice parser", "pagina de contracte")."""
        if not self.has(i, "material", "data"):
            return False
        mine = any(self.word(j) in _MINE for j in (i - 3, i - 2, i - 1, i + 1, i + 2))
        if not self.has(i, "material") and not (
                mine and self.has(i, "data") and not self.word(i).startswith(_LOOSE_DATA)):
            return False
        if self.word(i) == "cont" and self.word(i - 1) != "de":
            return False
        if not mine and (self.has(i - 1, "user") or self.has(i + 1, "user")):
            return False  # "users' photos", "pozele utilizatorilor"
        if any(self.has(j, "dev", "soft") for j in self.ahead(i, 2)):
            return False
        return mine or not self.clauses[i] & {"dev", "soft"}

    def word(self, i: int) -> str:
        return self.words[i] if 0 <= i < self.size else ""

    def has(self, i: int, *names: str) -> bool:
        return 0 <= i < self.size and not self.kinds[i].isdisjoint(names)

    def having(self, *names: str) -> list[int]:
        return [i for i, kinds in enumerate(self.kinds) if kinds and not kinds.isdisjoint(names)]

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

    def for_now(self, i: int) -> bool:
        return "yet" in self.clauses[i] or any(self.word(j) == "now" and self.word(j - 1) == "for" for j in self.ahead(i, 8))

    def cloudy(self, i: int) -> bool:
        """A place outside this machine: the cloud, a hosted service, an external provider."""
        if self.has(i, "cloud"):
            return not (self.word(i) == "hosted" and self.word(i - 1) == "self")
        if self.word(i) in ("network", "retea"):
            return self.word(i + 1) in ("access", "calls", "connection")
        if self.word(i) in ("api", "apis"):  # "don't use any API for this"
            return self.has(i - 1, "any") and (self.word(i + 1), self.word(i + 2)) in _FOR_THIS
        if self.has(i, "external"):
            near = [j for j in (i - 2, i - 1, i + 1, i + 2) if self.has(j, "service")]
            return bool(near) and not any(
                self.word(j).startswith(("librar", "depend", "packag", "asset", "font", "script")) for j in (i + 1, i + 2))
        return False

    def on_software(self, i: int) -> bool:
        """The text is about software and so is the sentence of `i`; "Fix the parser. Summarize the letter, no cloud" has both."""
        kinds = self.sentences[i]
        return self.building and (bool(kinds & {"dev", "soft", "release", "yet", "option", "devthing"})
                                  or not kinds & {"reading", "data"})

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
        if self.word(i) == "self" and self.word(i + 1) == "hosted":
            return next((j + 1 for j in (i + 2, i + 3) if self.has(j, "model")), 0)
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

def _nothing_leaves(t: _Text) -> Iterable[int]:
    for i in t.having("send", "post", "leave", "reach", "see", "egress"):
        if t.has(i, "send", "post"):
            neg = next((j for j in t.behind(i, 7) if t.has(j, "neg")), None)
            if neg is None and t.word(i + 1) == "nothing" and any(
                    t.cloudy(j) or t.has(j, "everywhere") for j in t.ahead(i + 1, 5)):
                yield i  # "send nothing to external servers"
            if neg is not None and _not_handed_over(t, neg, i) and not _waits(t, i) and not _not_this_work(t, i):
                yield i
        elif t.has(i, "leave", "reach"):
            neg = next((j for j in t.behind(i, 7) if t.has(j, "neg")), None)
            if neg is not None and _does_not_leave(t, neg, i) and not _waits(t, i):
                yield i
        if t.has(i, "see") and _shown_to_nobody(t, i):
            yield i
        if t.has(i, "egress") and any(t.has(j, "neg") for j in t.behind(i, 3)):
            yield i


def _shown_to_nobody(t: _Text, verb: int) -> bool:
    """ "nobody may see the photos", "nu vreau sa vada nimeni pozele", "no provider may read this"."""
    before = list(t.behind(verb, 8))
    around = [*before, *t.ahead(verb, 5)]
    if not any(t.has(j, "must") or t.word(j) == "sa" and t.has(j + 1, "neg") for j in before) or not any(
            t.has(j, "neg") for j in before):
        return False
    if t.on_software(verb):  # who sees what is mostly the design of the program, but never what a provider sees of the code
        first = min(j for j in before if t.has(j, "neg"))
        return any(j > first and (t.word(j) in _NAMED_AI or t.has(j, "vendor", "external")) for j in before) and any(
            t.has(j, "data", "material") or t.word(j).startswith(("repo", "cod")) for j in t.ahead(verb, 5))
    return (any(t.word(j) in ("nobody", "nimeni", "anyone", "anybody") or t.word(j) in _AI
                or t.has(j, "vendor", "external") for j in around)
            and any(t.has(j, "data", "material") or t.word(j) in ("this", "asta", "these", "astea") or t.word(j) in _MINE
                    for j in around))


def _waits(t: _Text, i: int) -> bool:
    """A step of the release ("do not push the build yet") or of the network setup, in a text about software."""
    if not t.on_software(i):
        return False
    if t.word(i).startswith("expos") and not t.clauses[i] & {"data", "it"}:
        return True
    ahead = list(t.ahead(i, 8))
    if any(t.word(j) in _NAMED_AI for j in ahead) or any(t.has(j, "everywhere") for j in ahead) and any(
            t.word(j).startswith(("cod", "sourc", "surs")) for j in ahead):
        return False  # "do not push and do not send the code to OpenAI", "... the code to anyone"
    outside = next((j for j in ahead if t.cloudy(j) or t.has(j, "vendor")), None)
    if outside is not None and not any(t.word(j).startswith(_SHIPPED) for j in range(i, outside)):
        return False  # only a build or a package goes to the cloud as a release step
    return "release" in t.clauses[i] or t.for_now(i)


def _not_this_work(t: _Text, verb: int) -> bool:
    """What a program sends, or a message that is only written: "write the email but do not send it to anyone"."""
    if not (t.material or t.sealed) and any(
            t.word(j) in ("from", "din") and any(t.has(k, "dev") for k in t.ahead(j, 2)) for j in t.ahead(verb, 9)):
        return True  # "do not send analytics to third parties from the app"
    if t.sealed or any(t.cloudy(j) or t.has(j, "vendor") for j in t.ahead(verb, 8)):
        return False
    if t.word(verb).startswith(("send", "sent", "trimi", "forward", "expedi", "post")) and t.drafted:
        return not any(t.has(j, "data", "material") for j in t.ahead(verb, 4))
    return not t.material and any(t.word(j) in ("pe", "by", "via", "prin", "on") and t.has(j + 1, "message") for j in t.ahead(verb, 6))


def _not_handed_over(t: _Text, neg: int, verb: int) -> bool:
    if t.has(neg, "nothing") and t.word(neg + 1) != "nu":  # "nothing may be sent", not "nothing happens when I send"
        return t.word(neg + 2) == "to" or not any(t.has(k, "is", "breaks", "fault") for k in range(neg + 1, verb))
    passive = t.word(verb - 1) == "se" and t.word(verb - 2) != "sa"  # a fault, unless it is about private papers
    if not any(t.has(j, "material") for j in t.behind(neg, 4)) if passive else not t.told(neg):
        return False
    weak = not t.has(verb, "send")  # publish, post, sync: also words of ordinary releases
    last = verb
    for j in t.ahead(verb, 10, comma=False):
        if t.word(j) == _COMMA:
            if not t.has(j + 1, "send", "post"):
                break
            continue
        if (t.has(j, "everywhere") and not (weak and t.word(j) in ("anything", "nimic", "out"))) or t.word(j) == "net":
            return True
        if t.cloudy(j) or (t.has(j, "vendor") and not weak) or (
                t.has(j, "service", "place") and (t.has(j - 1, "any") or t.word(j - 1) in ("a", "un"))):
            return True
        if t.word(j) in (_BRANDS if t.word(verb).startswith(("past", "lip")) else () if weak else _NAMED_AI):
            return True
        last = j
    if weak or t.about_a_message:
        return False
    if last == verb:  # "confidential, do not share"; "my notes should never be uploaded"
        return t.sealed or (t.has(neg - 1, "must") and any(t.has(j, "data", "material") for j in t.behind(neg, 4)))
    if any(t.has(j, "repeat") for j in range(verb + 1, last + 1)):
        return False
    named = [j for j in range(verb + 1, last + 1) if t.has(j, "data", "it") or t.has(j, "material") and t.material]
    return bool(named) and named[-1] == last and last - verb <= 5


def _does_not_leave(t: _Text, neg: int, verb: int) -> bool:
    nothing = t.has(neg, "nothing") or any(t.has(j, "nothing") for j in t.behind(verb, 7))
    ruled = t.word(neg - 1) == "sa" or t.word(neg) in ("interzis", "forbidden") or any(t.has(j, "must") for j in range(max(neg - 3, 0), verb))
    code = t.has(verb, "leave") and any(t.word(j) in ("code", "cod", "codul") for j in t.behind(neg, 4))
    about_data = nothing or code or t.sealed or (t.material and t.has(verb, "leave")) or (t.word(neg) == "none" and t.has(neg + 2, "it")) or any(
        t.has(j, "data", "it", "material") and t.word(j) != "that" for j in t.behind(neg, 4))
    if not (ruled or about_data):
        return False
    for j in t.ahead(verb, 8):
        if t.has(j, "everywhere", "vendor") or t.cloudy(j) or (t.has(j - 1, "any") and t.has(j, "service", "place")):
            return True
        if t.has(verb, "leave") and (t.has(j, "machine", "place") or t.word(j) in ("aici", "here")):
            return True
    return nothing and t.has(verb, "leave") and t.stop(verb + 1)


def _only_this_machine(t: _Text) -> Iterable[int]:
    for i in t.having("keep", "machine", "place", "here", "localish"):
        offline = t.word(i) == "offline"
        here = t.word(i) == "locally" or (
            (offline or t.word(i) == "local") and (t.ends(i + 1) or t.has(i - 1, "adverb_next")))
        all_offline = (offline and t.has(i - 1, "only") and t.ends(i + 1) and not t.building and not any(
            t.has(j, "is", "works", "product") and t.word(j) != "it" for j in t.behind(i, 6)))
        on_device = t.word(i - 1) == "on" and t.word(i) in ("device", "prem") and t.ends(i + 1)
        labelled = t.word(i - 1) in (":", "=") and t.word(i - 2) in ("privacy", "confidentialitate")
        if ((t.has(i, "keep") and _kept_here(t, i))
                or (here and (_worked_here(t, i) or _alone(t, i)))
                or all_offline
                or (on_device and _worked_here(t, i - 1))
                or (t.has(i, "machine", "place") and (_only_on(t, i) or _worked_on(t, i)))
                or (t.word(i) == "air" and t.word(i + 1) == "gapped" and t.ends(i + 2))
                or _work_here(t, i) or _papers_here(t, i)
                or (labelled and (offline or t.has(i, "localish")))):
            if not _stays_in_the_repository(t, i):
                yield i


def _stays_in_the_repository(t: _Text, i: int) -> bool:
    """ "lasa totul local, nu da push", "keep this here for now" beside work on software; named documents stay private."""
    if t.word(i) in ("offline", "air") or not t.on_software(i) or not (t.released or t.for_now(i)):
        return False
    clause = list(t.behind(i, 3))[::-1] + [i, *t.ahead(i, 3)]
    if t.stop(clause[0] - 1, comma=False) and clause[-1] + 2 < t.size and all(
            t.has(j, "localish", "limit", "only") or t.word(j) in ("please", "te", "rog") for j in clause):
        return False  # a label in front of the work: "local only: ...", "doar local, ..."
    elsewhere = not t.sentences[i] & {"release", "yet"} and not t.for_now(i)  # then "on this computer" is an order of its own
    return not any(t.word(j) in _AI or t.word(j) in ("us", "noi") or elsewhere and t.has(j, "machine")
                   or t.has(j, "data") and not t.word(j).startswith(_LOOSE_DATA)
                   for j in (*t.behind(i, 6), i, *t.ahead(i, 6)))


def _work_here(t: _Text, i: int) -> bool:
    """ "offline code review", "analiza offline a ...", "procesare 100% locala", "strictly local work"."""
    gapped = t.word(i) == "air" and t.word(i + 1) == "gapped"
    offline = gapped or t.word(i) == "offline"
    if not (offline or t.has(i, "localish")) or t.feature(i):
        return False
    if t.on_software(i) and not offline:
        return False
    software = t.on_software(i) or not t.material and bool(t.clauses[i] & {"dev", "soft", "product", "devthing"})
    built = [j for j in t.behind(i, 4) if software and t.has(j, "create", "mend") and t.word(j) not in _DO]
    end = i + 1 + gapped
    between = t.has(end, "limit") or offline and not t.stop(end) and not t.has(end, "option")
    after = next((j for j in (end, end + 1) if t.has(j, "work") and (j == end or between)), 0)
    if after and not built and not t.has(after + 1, "dev", "soft", "product", "devthing", "is", "breaks"):
        return offline and not software or t.ends(after + 1) or t.word(after + 1) == "of" or t.has(i - 1, "only")
    return (t.ends(end) or offline and t.word(end) in ("a", "al", "of")) and any(t.has(j, "work") for j in t.behind(i, 3)) \
        and not any(t.has(j, "neg", "is") for j in t.behind(i, 3)) and all(t.has(j, "work") for j in built)


def _papers_here(t: _Text, i: int) -> bool:
    """Private papers and a word for "here" in one sentence, however loosely it is worded."""
    if "paper" not in t.sentences[i]:
        return False
    if t.has(i, "machine"):  # "sorteaza pozele pe laptop"
        prep = _on_own(t, i)
        more = any(t.has(j, "handle", "process") for j in t.ahead(i, 4))  # "... si sorteaza pozele din el"
        return prep >= 0 and any(t.has(j, "handle", "process") and (more or not _makes_a_folder(t, j)) for j in t.behind(prep, 5))
    named = (t.word(i) in ("locally", "offline")
             or t.has(i, "localish") and any(t.has(j, "work") for j in t.behind(i, 2))
             or t.word(i) == "local" and t.ends(i + 1)
             or t.word(i) == "air" and t.word(i + 1) == "gapped"
             or t.word(i) == "device" and t.word(i - 1) == "on" and t.ends(i + 1)
             or t.sealed and t.word(i) in ("here", "aici") and t.ends(i + 1) and any(t.has(j, "process") for j in t.behind(i, 3)))
    return named and not t.feature(i) and not t.has(i - 1, "is", "fault") \
        and not any(t.has(j, "neg") for j in t.behind(i, 3)) \
        and not ("create" in t.sentences[i] and t.sentences[i] & {"dev", "soft"})


def _makes_a_folder(t: _Text, verb: int) -> bool:
    """ "fa un folder pe pc cu toate pozele" puts papers somewhere, it does not read them."""
    return t.word(verb) in _DO and any(t.word(j).startswith(("folder", "director")) for j in t.ahead(verb, 3))


def _kept_here(t: _Text, verb: int) -> bool:
    if t.word(verb + 1) in ("cont", "seama", "minte") or any(t.has(j, "neg") for j in t.behind(verb, 2)):
        return False
    def names_data(j: int) -> bool:
        if t.has(j, "it") and t.has(j + 1, "machine", "place"):
            return False  # the "this" of "on this device"
        return t.has(j, "data", "it", "material") or t.word(j) in ("thing", "work", "processing")

    named = any(names_data(j) for j in t.behind(verb, 4)) or any(  # "my bank data, which must stay on this machine"
        t.word(j) in ("which", "care") and t.word(j - 1) == _COMMA and any(t.has(k, "data", "material") for k in t.behind(j - 1, 3))
        for j in t.behind(verb, 4))
    for j in t.ahead(verb, 9):
        if named and t.word(j) in ("locally", "aici", "here", "offline", "local") and t.ends(j + 1) \
                and not (t.word(j + 1) == "in" and t.building):  # "tine cheia local in .env"
            return True
        if named and t.has(j, "machine") and t.word(j + 1) not in ("storage", "memory", "id", "list", "settings") \
                and (t.material or not (t.has(j - 1, "user") or t.has(j + 1, "user"))):  # "all data stays on the user's device"
            return True
        if (t.material or t.sealed) and named and t.word(j) in ("there", "acolo") and t.ends(j + 1):
            return True
        if t.word(j) in ("us", "noi") and t.word(j - 1) in ("between", "intre"):
            return True
        if t.word(j) in ("mine", "noi") and t.word(j - 1) == "la" and (named or any(names_data(k) for k in t.ahead(j, 3))):
            return True
        if t.word(j + 1) == "out" and t.cloudy(j):
            return True
        if named and t.word(j) in ("off", "from") and any(t.cloudy(k) for k in (j + 1, j + 2)):
            return True
        if t.word(j) == "from" and any(t.word(k) in _NAMED_AI and t.ends(k + 1) for k in (j + 1, j + 2)):
            return True  # "keep the code away from chatgpt"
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
            if t.has(j, "work") and t.on_software(j) and t.has(j - 1, "create", "mend") and t.word(j - 1) not in _DO:
                return False  # "adauga procesare offline in aplicatie"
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


def _only_a_local_model(t: _Text) -> Iterable[int]:
    for i in t.having("model", "local", "here", "hosted"):
        end = t.local_model(i)
        if not end and not t.has(i, "local"):
            continue
        stands = t.ends(end or i + 1) or t.has(end, "modal") or t.word(i) == "locally" or t.word(i - 1) in ("doar", "numai") \
            or (t.word(end) == "to" and t.has(end + 1, "process") or t.word(i - 1) == "have" and t.has(end, "process")) and (
                t.sealed or t.material or t.has(i - 1, "limit"))
        if ((stands and _limited_before(t, i)) or _limited_after(t, end or i + 1)
                or (end and (stands or t.word(i - 1) in ("let", "ask") or t.word(i - 2) in ("let", "ask")) and _chosen(t, i))):
            if end or not (_stays_in_the_repository(t, i) or any(t.has(j, "devthing") for j in t.behind(i, 3))):
                yield i


def _limited_before(t: _Text, i: int) -> bool:
    for j in t.behind(i, 6):
        if t.has(j, "only") or (t.word(j) == "but" and t.word(j - 1) == "nothing"):
            if t.word(j - 1) in ("not", "nu"):  # "not only locally"
                return False
            return not any(t.has(k, "breaks", "devthing") and not t.has(k, "process") for k in t.behind(j, 3))
        if not t.has(j, "filler", "use", "process"):
            return False
    return False


def _limited_after(t: _Text, end: int) -> bool:
    """ "local only", "ollama, nothing else"; not `local_only=False` and not "a local_only flag"."""
    j = end + 1 if t.word(end) == _COMMA else end
    if t.word(j) in ("and", "si"):
        j += 1
    if any(t.word(k) in ("nothing", "nimic") and t.word(k + 1) in ("else", "altceva")
           for k in (j, *t.ahead(end - 1, 9, comma=False))):
        return True
    if j != end or not t.has(j, "limit"):
        return False
    if t.word(j + 1) in ("=", ":") and t.has(j + 2 + (t.word(j + 2) in ('"', "'")), "false"):
        return False
    return t.ends(j + 1)


def _chosen(t: _Text, i: int) -> bool:
    """ "with a local model", "rezuma cu ollama"."""
    if t.word(i - 1) in ("with", "cu", "have") and any(t.has(j, "process") for j in t.ahead(i, 4, comma=False)):
        return True  # "with ollama, summarize the letters"
    for j in t.behind(i, 4):
        if t.has(j, "use") or (t.word(j) == "de" and t.has(j - 1, "process")):
            if any(t.has(k, "neg", "how") or t.word(k) in ("about", "despre") for k in t.behind(j, 2)):
                return False
            return t.word(i) != "ollama" or t.sealed or any(t.has(k, "process") for k in (*t.behind(j, 10), i + 2))
        if not t.has(j, "filler", "own"):
            return False
    return False


def _no_provider(t: _Text) -> Iterable[int]:
    for i in t.having("neg"):
        if not t.told(i):
            continue
        for j in t.ahead(i, 7):
            if not t.cloudy(j) and not (j == i + 1 and t.word(j) in _BRANDS and t.ends(j + 1) and not t.on_software(j)):
                continue  # "fara chatgpt pentru contractul asta"; in software "without openai" is a design
            named_one = t.has(j, "external") and any(t.word(k) == "the" for k in range(i, j))
            offline_notice = t.word(i) == "no" and t.word(j + 1) in ("connection", "access", "error")
            fault = any(t.word(k) in ("reach", "connect", "conecta", "conecteaza") for k in range(i, j)) \
                and not any(t.has(k, "must") for k in range(max(i - 2, 0), j))
            fault = fault or t.word(i + 1) in _CHANGES or any(
                t.has(k, "breaks") and not t.has(k, "process") for k in t.behind(i, 5))
            if not (named_one or offline_notice or fault or t.feature(i) or _limits_the_software(t, j)):
                yield i
            break


def _limits_the_software(t: _Text, place: int) -> bool:
    """What the code, its tests or a search may use: "no external calls in the tests", "nu folosi internetul, cauta in repo"."""
    if not (t.material or t.sealed) and any(
            t.word(j) in ("in", "din", "from") and any(t.has(k, "dev", "soft") for k in t.ahead(j, 2)) for j in t.ahead(place, 6)):
        return True  # "no external service in the page"
    if not t.on_software(place):
        lookup = any(t.word(j) in _LOOKUP for j in t.ahead(place, 6, comma=False)) and t.cloudy(place)
        return lookup and not t.word(place).startswith("cloud") and not t.material and not t.about_data
    if any(t.word(j) in _AI or t.word(j).startswith("proces") for j in range(place - 3, place + 4)):
        return False
    after = place + 2 if t.word(place + 1) == "ul" else place + 1  # "cloud-ul"
    if not t.word(place).startswith("internet") and any((t.word(j), t.word(j + 1)) in _FOR_THIS for j in (after, after + 1)):
        return False
    return not (t.word(place).startswith("cloud") and (t.ends(after) or t.has(after, "only"))
                and not ("release" in t.clauses[place] or t.for_now(place)) and "create" not in t.sentences[place])


def _to_the_reader(t: _Text, i: int) -> bool:
    """ "do not send them", "nu o trimite": an order to who does the work; "it must never send ..." is a rule for a program."""
    neg = next((j for j in t.behind(i, 3) if t.has(j, "neg")), None)
    if neg is None or t.has(neg, "nothing"):
        return False
    if t.word(neg - 1) == "sa":  # "..., sa nu ajunga in cloud"
        return t.has(i, "leave", "reach") and t.stop(neg - 2)
    return t.has(i, "send", "post") and not any(t.has(j, "must") for j in t.behind(neg, 10))


def _described(t: _Text, i: int) -> bool:
    """The words at `i` tell what the software does or offers; they are not an order about this work."""
    around = [*t.behind(i, 8, comma=False), i, *t.ahead(i, 8, comma=False)]
    phone = any(t.word(j).startswith(("phone", "telefon", "browser")) and not t.word(j + 1).startswith("number") and t.word(j - 1) != "de"
                or t.word(j - 1) == "the" and t.word(j) == "device" for j in around)
    ordered = _to_the_reader(t, i)
    users = [j for j in t.behind(i, 14, comma=False) if t.has(j, "user")]
    if users and (phone or t.on_software(i) and not ordered and not any(t.word(j - 1) in _MINE for j in users)):
        return True
    if t.material or t.sealed:
        return False
    # "should save the file locally, not to the cloud": the short clause has the subject of the one before it
    start = i - 1 if t.has(i, "neg") and t.stop(i - 1) and t.word(i + 1) in ("to", "in", "on", "pe") else i
    for j in t.behind(start, 14):
        w = t.word(j)
        part = (t.has(j, "dev", "soft") and not w.startswith(("cod", "repo")) or t.has(j, "sender") and w not in ("it", "ul")) \
            and not t.has(i, "leave")  # "the code must not leave our network" is an order, "the app must not send" a design
        if part and any(t.word(k) in ("must", "should", "shall", "trebuie") for k in t.ahead(j, 3)):
            return True
        if w in ("that", "which", "care") and any(t.has(k, "dev", "soft", "option") for k in (j - 1, j - 2)):
            return True
        if not t.on_software(i):
            continue
        if w in ("if", "when", "whether", "cand", "daca") and not (  # "when you read the logs do not send them"
                ordered and (t.word(j + 1) in ("you", "te") or t.word(j + 1).endswith(("sti", "ezi")))) or (
                w in ("that", "ca") and any(t.word(k).startswith(_CHECKS) for k in (j - 1, j - 2))):
            return True
        if part and any(t.has(k, "modal") and t.word(k - 1) not in ("fara", "vreau") for k in t.ahead(j, 3) if k < i):
            return True
    near = {n for j in (*t.behind(i, 6), i, *t.ahead(i, 3)) for n in t.kinds[j]}
    return t.on_software(i) and "option" in near and bool(t.clauses[i] & {"create", "mend"})


_ENDS_OF_A_LINE = frozenset(("#local", "#cloud", "#direct", "#escalate"))
_IDEAS = (_nothing_leaves, _only_this_machine, _only_a_local_model, _no_provider)


def marked_local(text: str) -> bool:
    """The owner's sure word: #local as the first or the last word of the first line (other marks may stand beside it)."""
    words = next((line for line in map(fold, text.splitlines()) if line), "").split()
    for line in (words, reversed(words)):
        for word in line:
            word = word.rstrip(".,:;!")
            if word == "#local":
                return True
            if word not in _ENDS_OF_A_LINE:
                break
    return False


def asks_for_local_only(goal: str) -> bool:
    """True when the text itself says that the work must stay on this machine (English or Romanian)."""
    goal = str(goal or "")
    if marked_local(goal):
        return True
    t = _Text(goal)
    if t.building and _QUOTED.search(goal):  # a quoted order is the subject of the work
        t = _Text(_QUOTED.sub(" quoted ", goal))
    return any(not _described(t, i) for idea in _IDEAS for i in idea(t))


def without_private_orders(goal: str) -> str:
    """What is left of a text without the clauses that read as private, "" when that is nothing: for work that the owner
    has opened with the mark #cloud, of which the routers know nothing."""
    kept = []
    for sentence in re.split(r"(?<=[.!?;])\s+|\n+", str(goal or "")):
        if asks_for_local_only(sentence):
            clauses = re.split(r"(?<=,)\s+|\s+(?=(?:and|but|si|\u0219i|dar)\s)", sentence)
            sentence = " ".join(clause for clause in clauses if not asks_for_local_only(clause))
        kept.append(sentence)
    rest = " ".join(filter(None, kept))
    return "" if asks_for_local_only(rest) else rest.strip()
