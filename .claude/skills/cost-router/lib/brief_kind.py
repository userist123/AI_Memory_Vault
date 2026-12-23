"""What the brief of a subagent asks for, and the text it is judged by. Stdlib only; hook_agent_model.py reads every brief here.

The gate picks model and effort by the words of a brief. Two things in most briefs say nothing about the work and still sent
plain look-ups to Opus: the title the caller sees in its list ("check where the prices live"; the agent never reads it), and
the sentence about what the agent made itself ("delete your temporary files and stop every process you started"). So the
title counts only when the prompt asks for nothing, and that sentence is taken out before anything is judged.

"Which test covers the export", "is this export safe" and "repair the export" are three kinds of work for three models.
read_brief() tells them apart by how the clauses open (brief_orders.py) and by the words of a judgement. What it is not sure
of stays as the router's word lists have it: a mistake may cost money, never quality.
"""
from __future__ import annotations

import re
import unicodedata
from functools import lru_cache
from typing import NamedTuple

from brief_orders import clauses_of, orders_among


def _set(words: str) -> frozenset:
    return frozenset(words.split())


# ---- the agent's own leftovers
# Things a helper makes while it works. Nothing on this list is worth keeping when the brief says that the helper made it.
_THING = (
    r"(?:files?|folders?|dirs?|director(?:y|ies)|logs?|outputs?|notes?|drafts?|cop(?:y|ies)|clones?|checkouts?|worktrees?|(?:virtual ?)?envs?|venvs?"
    r"|virtualenvs?|virtual environments?|containers?|images?|programs?|process(?:es)?|servers?|shells?|watchers?|monitors?|tabs?|browsers?|instances?"
    r"|downloads?|screenshots?|captures?|clips?|thumbnails?|frames?|traces?|scripts?|tunnels?|ports?|probes?|renders?|leftovers?|litter|mess|stuff"
    r"|artefacts?|artifacts?|caches?"
    r"|scratch\w*|sandbox\w*|basetemps?|sessions?|jobs?|timers?|wakeups?|subscriptions?|tail|branch(?:es)?|csvs?|archives?|zips?|repls?"
    r"|rular\w*|fisier\w*|folder\w*|director\w*|dosar\w*|log(?:uri\w*|ul)|jurnal\w*|programe\w*|iesir\w*|notit\w*|ciorn\w*|copi(?:a|i|ile|e)|clon\w*"
    r"|worktree\w*|venv\w*|medi\w* virtual\w*|container\w*|proces\w*|server\w*|watcher\w*|tab(?:uri\w*|ul)|fil[ea]\w*|captur\w*|descarcar\w*|script\w*"
    r"|resturi\w*|temporar\w*|cache-ul|artefact\w*|imagin\w*|profil\w*|volum\w*|windows?|cadr(?:e|ele|ul))")
_TEMP = (r"(?:temp|temporary|tmp|scratch\w*|throwaway|disposable|intermediate|intermediar\w*|probes?|sandbox\w*|mock|dummy|basetemp\w*|temporar\w*"
         r"|provizori\w*|headless"
         r"|de proba|de unica folosinta|ciorn\w*)")
_PRODUCED = (r"(?:made|created|started|launched|spawned|opened|written|generated|produced|built|downloaded|cloned|copied|extracted|unpacked|unzipped|pulled"
             r"|added|captured|saved|dumped|rendered|scheduled|registered|installed|mounted|exported|compiled|recorded|untracked"
             r"|(?:creat|facut|pornit|lansat|deschis|scris|generat|descarcat|extras|copiat|clonat|instalat)[ae]?)")
_MADE = (  # "the files you created", "whatever you may have started", "the logs your tests wrote", "pornite de tine", "ce ai creat"
    r"(?<!\bcan )(?<!could )(?<!would )(?<!\bwill )(?<!\bmust )"
    r"\byou(?:'ve| have| had| may| might| yourself| also| just| only| temporarily){0,3} (?:made|make|created?|start(?:ed)?|launch(?:ed)?|spawn(?:ed)?"
    r"|open(?:ed)?|wrote|written|write|generated?|produced?|built|build|download(?:ed)?|cloned?|cop(?:y|ied)|extract(?:ed)?|unpack(?:ed)?|unzip(?:ped)?"
    r"|pull(?:ed)?|add(?:ed)?|set up|boot(?:ed)?|brought up|bring up|took|captured?|saved?|dump(?:ed)?|render(?:ed)?|dropped into|left behind"
    r"|leave behind|occup(?:y|ied)|ran|scheduled?|register(?:ed)?|install(?:ed)?|invent(?:ed)?|mount(?:ed)?|export(?:ed)?|need(?:ed)? a|kept|deleted|removed"
    r"|stopped|cleaned|cleared|closed|killed|began|beg[iu]n|fired up|pushed|uploaded|inserted|posted|seeded|work(?:ed)? in)\b"
    r"|\b\w+ by you\b|\b(?:it|they) (?:created|made|wrote|started|left) for you\b|\b(?:nothing|something|anything) (?:was|is) (?:created|made|started)\b"
    r"|\byour (?:own )?(?:\w+ ){0,2}(?:runs?|builds?|tests?|scripts?|probes?|checks?) (?:created?|made|makes|leaves?|left|produce[sd]?|wrote|writes?|generate[sd]?"
    r"|start(?:s|ed)?|spawn(?:s|ed)?|launch(?:es|ed)?|open(?:s|ed)?)\b|\b(?:created|made|set up|built|creat\w*|facut\w*) (?:just|only|solely|doar"
    r"|numai|special) (?:for|pentru)\b"
    r"|\b(?:browsers?|servers?|tabs?|shells?|containers?|emulators?|simulators?|windows?|sessions?) you(?:'ve| have| were)? us(?:ed|ing)\b"
    r"|\b(?:for|pentru) (?:this (?:run|check|test|comparison|measurement)|(?:rularea|proba|verificarea|testul|masuratoarea) (?:asta|aceasta|ta))\b"
    r"|\b(?:de|din|in|la) (?:(?:testele|probele|rularile|scripturile|verificarile|incercarile|masuratorile) (?:tale|astea|acestea)|(?:rularea|proba"
    r"|verificarea|masuratoarea) ta"
    r"|(?:testul|scriptul) tau)\b|\b(?:pornesti|creezi|faci|deschizi|scrii|lansezi|generezi|ridici) (?:doar |numai |chiar )?tu\b"
    r"|\b(?:daca|cand) (?:(?:mai|tu|cumva|si|totusi|iti) ){0,2}(?:pornesti|ridici|creezi|faci|deschizi|scrii|generezi|salvezi|descarci|lansezi|copiezi|clonezi"
    r"|instalezi|montezi|extragi|construiesti|produci|capturezi|pui)\b"
    r"|\b(?:le-ai|l-ai|i-ai|ai|ati) (?:mai )?(?:creat|facut|pornit|lansat|deschis|scris|generat|descarcat|produs|clonat|extras|ridicat|inventat|adaugat"
    r"|salvat|instalat|copiat|programat|dezarhivat|construit|randat|capturat|colectat|strans|rulat|lasat|montat|sters|oprit|inchis|curatat|eliminat)\b"
    r"|\b\w+(?:t|ta|te|ti|s|sa|se|si) (?:doar |numai |chiar |tot |temporar )?de (?:catre )?tine\b"
    r"|\bin care (?:ai lucrat|lucrezi)\b"
    r"|\b(?:le|il|o|ii) (?:faci|creezi|ridici|pornesti|scrii|deschizi|generezi|descarci|lansezi|copiezi"
    r"|produci|salvezi|clonezi|construiesti|instalezi|extragi|capturezi|montezi)\b"
    # "when you are done, stop the started processes"
    r"|\b(?:when|once) (?:you(?:'re| are)? )?(?:done|finish\w*).{0,80}?\b(?:started|created|opened|launched)\b"
    r"|\b(?:cand|dupa ce) (?:inchei|termini|ai terminat|esti gata)\b.{0,80}?\b(?:creat|facut|pornit|lansat|deschis|scris|generat)[ae]?\b")
_LEAVE_NOTHING = r"\bnu (?:lasa|lasi|lasati) (?:\S+ ){0,3}?in urma\b|\b(?:leave|leaving) (?:nothing|no \S+(?: \S+)?) behind\b"
_NOTHING_BEHIND = re.compile(_LEAVE_NOTHING)
_YOURS = (  # "your scratch notes", "an environment of your own", "procesele tale"
    rf"\b(?:yours|of your own|after yourself|dupa tine|in urma ta)\b|\byour (?:own )?(?:[\w.'-]+ ){{0,3}}?{_THING}\b"
    r"|\byour own (?!(?:project|repo\w*|account|data|database|customers?|work|judge?ment|words)\b)"
    rf"|\b{_THING}(?: (?!(?:si|sau|de la|din|a|al|ale|ai)\b)[\w-]+){{0,1}} (?:tau|ta|tai|tale)\b|\b(?:de-)?(?:al|a|ai|ale) (?:tau|ta|tai|tale)\b"
    r"|\bpropri(?:ile|i|ul|a)\b"
    rf"|{_LEAVE_NOTHING}"
    # "clean up before you finish"
    r"|\b(?:clean(?:ing)?|tidy(?:ing)?)[ -]?up (?:before (?:you|finish|return|report)|(?:when|once) (?:you|done|finished)|at the end|after (?:you|the work))"
    r"|\bfa(?:ci|ceti)? curat(?:enie)? (?:la (?:final|sfarsit)|inainte|cand|dupa)\b")
_EVIDENCE = re.compile(rf"{_MADE}|{_YOURS}")
_TEMPORARY = re.compile(  # "the temp files", "fisierele temporare"; not "the temporary redirect", nor "opreste temporar serviciul"
    r"\b(?:scratch\w*|throwaways?|probes?|sandbox\w*|basetemp\w*|ciorn\w*|temporarele)\b|(?<![\w.])/tmp/[\w.-]+"
    rf"|\b{_TEMP} (?:[\w.-]+ ){{0,2}}?{_THING}\b|\b{_THING}(?: (?:tau|tale|ta|astea|create|facute|creat|facut))? {_TEMP}\b")
_SOMEWHERE = re.compile(  # "remove the temporary files under /var/cache" is work, "remove temporary files at the end" is not
    r"\b(?:in|inside|under|from|on|of|at|within|across|din|de pe|de la|pe|sub|la) (?!(?:the )?(?:end|way|finish|disk|worktree|process|final|sfarsit"
    r"|incheiere|iesire|disc)\b|(?:the |your |my |a |an )*(?:scratch|temp|tmp|own)|your\b|it\b|them\b|\"?/tmp/|this (?:job|task|run|check)|acest)[\w./~\"-]+")
# These are never the helper's to throw away, whatever the brief says about them.
_OTHERS = (r"(?:prod|production|productie\w*|live|staging|shared|teams?|owner\w*|colleague\w*|others?|another|everyone\w*|remote|main|master|public|real|original"
           r"|comun\w*|echip\w*|coleg\w*|alt|alta|alte|altui|publicat\w*|proprietar\w*|anyway|oricum)")
# These are its own only where the same words say that it made them: "the test database you created", not "your database".
_WORTH_KEEPING = (r"(?:customers?|clients?|users?|databases?|db|tables?|backups?|releases?|uploads?|invoices?|source data|old(?:er|est)?|existing"
                  r"|previous|current|legacy"
                  r"|stale|client\w*|utilizator\w*|baz[ae]\w* de date|tabel\w*|rezerva|factur\w*|vech\w+|existent\w*)")
_KEEP = re.compile(rf"\b(?:{_OTHERS}|{_WORTH_KEEPING})\b")
_KEEP_MADE = re.compile(rf"\b{_OTHERS}\b")
_ITS_OWN_ONES = re.compile(rf"\b{_TEMP} \w+|\b(?:any|every|all) other (?=(?:\w+ ){{1,3}}?(?:that |which )?you )")  # "any other file you made"
_CLEARS = re.compile(
    r"\b(?:delet(?:e|es|ed|ing)|remov(?:e|es|ed|ing|al)|eras(?:e|es|ed|ing)|wip(?:e|es|ed|ing)|discard\w*|clear(?:s|ed|ing)?(?= )|clean(?:s|ed|ing|ly)?"
    r"|clean-?up|tid(?:y|ies|ied|ying)|sweep|purg(?:e|ed|ing)|empt(?:y|ied|ying)|drop(?:s|ped|ping)?|dispos\w+|trash(?:ed)?|bin(?:ned)?|throw(?:n|ing)?"
    r"|get(?:ting)? rid|tak(?:e|en|ing) (?:\S+ ){0,5}?(?:away|down)|undo|prune|ordine|(?:should|must|can|may) (?:all |both |also )?go|go(?:es)? away"
    r"|tear(?:ing)?|torn|rm|stop(?:s|ped|ping)?|kill(?:s|ed|ing)?|clos(?:e|es|ed|ing)|shut(?:ting|s)?|terminat(?:e|es|ed|ing)"
    r"|quit(?:ting)?|end(?:s|ed|ing)?|cancel(?:led|s)?|unsubscribe|gone|surviv\w*|left|leav(?:e|es|ing)|remain(?:s|ing)?|leftovers?|litter|disposable"
    r"|free again|still|exit(?:s|ing)?|no longer|sterg\w*|stear\w*|sters\w*|elimin\w*|arunc\w*|scoa\w*|scot\w*|gol(?:este|esti|it\w*)|gol|goa?le?"
    r"|goala|curat\w*|curet\w*"
    r"|opr(?:este|esti|it\w*|irea|esc)|inchi(?:de|zi|d|s\w*|derea)|termin(?:a|i|area)|anul(?:eaz\w*|ezi|at\w*|area)|dispar\w*|raman\w*|ramane|lasa|lasi"
    r"|pastrat\w*|mai (?:ruleaza|existe))\b")
_ORDERS_IT = re.compile(r"\b(?:delete|remove|erase|wipe|discard|drop|purge|empty|stop|kill|close|terminate|cancel|sterge|elimina|arunca|goleste|opreste|inchide)\b")
_AT_THE_END = re.compile(  # when or on what condition: it orders nothing by itself
    r"\s*(?:once|when|whenever|after|before|while|until|till|as soon as|by the time|even if|if|in case|during|upon|should|at the (?:very )?end"
    r"|as (?:a|the|your) (?:last|final) step|in the end|dupa|inainte(?= (?:sa|de|ca)\b|\W*$)|cand|odata ce|pana|daca|chiar daca|imediat ce|in timpul"
    r"|la (?:final|sfarsit|incheiere|iesire|urma)|ca ultim pas|cat timp)\b")
_POINTS_BACK = re.compile(r"^\W*(?:(?:si|apoi|iar) )?o (?=(?:inchi|sterg|opr|arunc|elimin|sco|dezinstal|curat|gol|demont)\w*)|\b(?:it|its|them|their"
    r"|those|these|this|that|one)\b|-(?:l|o|le|i)\b|\b(?:il|ii|le|lui|ei|lor)\b")
_MEANS_THEM = re.compile(r"^\W*(?:(?:also|and|si) )*(?:that|this|these|those)\b|\b(?:it|its|them|their)\b|-(?:l|o|le|i)\b|\b(?:il|ii|le|lui|ei|lor|el|ea|ele)\b")
_AFTER_OTHERS = (  # "clean up after yourself and after the last agent"
    r"^\W*(?:after|dupa) (?:(?!you)\S+ ){0,3}?(?:agents?|helpers?|workers?|colleagues?|others|everyone|people|users?|agentul\w*|agentii\w*|coleg\w*|ceilalti|altii"
    r"|lucrator\w*)\b")
_OF_OTHERS = re.compile(rf"{_AFTER_OTHERS}|\b(?!(?:it|that|what|here|there|let|he|she|one|today)')\w+'s \w")  # "Ana's branch along with it"
_THE_RULE = re.compile(r"\W*(?:(?:the|per|by|as|this|is|e|conform|owner'?s?|house|project|repo|sacred|standing|proprietar\w*|casei|regula|sfanta)\W+)*"
                       r"(?:rule|regula|sfanta|policy|regulii|owner|proprietarului)\W*")
# Words that carry nothing of their own in such a sentence. A noun that is not here, not a _THING and not said to be the
# helper's hangs something else on the same verb.
_FILLER = _set(
    "a an the and or then also but please finally lastly afterwards once when after before as soon at end last final step done finished finish finishing"
    " ending ended returning return report reporting reported reply answer answering in on of to for with without within from by one single short line"
    " lines sentence say saying says so state stating states note noting mention mentioning confirm confirming that this it its them you your are is was"
    " were be been being must should shall can could has have had need needs not do don't never no nothing none leave left behind still running listening"
    " open up down out away off back any all every task job work rule cleanup clean duty mandatory required tidy make sure ensure remember what whatever"
    " which who there here just only too yourself asking anyone always first both those these them ones happens gets get goes go must've unique 've"
    " si sau apoi iar dar la final sfarsit dupa inainte sa ce ca o un cu de din pe fara cand termini termin inchei incheia raspunde raspunzi raporta"
    " raport raportezi raporteaza spune spui asta intr-un intr-o singur singura linie rand fraza propozitie confirma mentioneaza noteaza precizeaza zi"
    " scrie nu mai trebuie sunt e este fi ai curatenie curat curata fa faci regula sfanta obligatoriu ultimul ultima raspuns raspunsul raspunsului cate"
    " cati faptul cere ceri voie nimic toate tot orice ambele doar numai te rog tu cel cea cei cele urma noted mentioned reported stated confirmed"
    " mentiune mentiunea nota observatie"
    " scrii notezi mentionezi confirmi precizezi")
_LEADS = _set("please then also not finally never don't do te rog apoi nu sa so just always")
_ANOTHER_VERB = _set(
    "write run add return compare keep make take read list report answer reply confirm state say tell note mention show find check verify use give send"
    " print put create open start build fix implement update change set apply replace overwrite force-push push prune truncate reset deploy publish merge"
    " rename move copy install uninstall restart revert rotate disable enable grant revoke restore migrate cite quote count name trace explain summarize"
    " summarise describe look search inspect review analyse analyze wait ask skip ignore include cover prefer stick work commit save log link upload"
    " download scrie ruleaza adauga compara pastreaza fa ia citeste listeaza raporteaza raspunde confirma spune zi noteaza mentioneaza arata gaseste"
    " verifica foloseste da trimite pune creeaza deschide porneste repara implementeaza actualizeaza schimba seteaza aplica inlocuieste suprascrie"
    " forteaza reseteaza publica redenumeste muta copiaza instaleaza reporneste revoca restaureaza migreaza numara explica descrie cauta analizeaza"
    " asteapta intreaba include precizeaza test try measure watch examine see follow collect gather go walk click scroll study trace vezi uita testeaza"
    " masoara urmareste examineaza incearca strange aduna parcurge studiaza salveaza trece scrii notezi mentionezi confirmi precizezi")
# "The same goes for the backups", "and the old exports as well": the sentence before it was about more than leftovers.
_STRETCHES = re.compile(
    r"\b(?:too|as well|same|likewise|similarly|so (?:is|are|do|does|should)|along with|la fel|de asemenea|si (?:ea|el|ele|ei)|odata cu|impreuna cu"
    r"|repeat|extend|(?:it|they|that|those|these) (?:also )?counts?(?! (?:the|how|as an?)\b)|(?:that|this|which|it|asta"
    r"|aceasta) (?:also )?(?:includes?|covers?|goes for)|(?:clean-?up|curatenia) (?:should|must|trebuie sa) (?:also )?(?:cover|include|extend|cuprinda"
    r"|includa)|(?:move|go|carry) on|continue|proceed|treci|continua|garbage|junk|obsolete|useless|(?:can|may|should) (?:also )?go"
    r"|(?:not|no longer) needed|gunoi\w*|inutil\w*)\b")
_GOES_ON = re.compile(r"\s*(?:[-*] )?(?:and|or|plus|also|nor|as well as|si|sau|precum|the|all|every|any|both|toate|orice|same)\b")
_STATES = re.compile(r"\b(?:is|are|was|were|be|has|have|must|should|can|will|does|do|e|este|sunt|au|trebuie|poate|nu|not|no|nothing"
                     r"|stays?|remains?|raman\w*)\b")
_SENTENCE = re.compile(r"[.;!?](?=[\s\"'`)*]|$)|\n")
_PART = re.compile(
    r"[,:](?=\s)|[()]|(?<=\s)(?:-{1,3}|&|\+|/)(?=\s)|\b(?:and|or|then|but|plus|nor|also|as well as|along with|together with|including|except|si|sau|apoi"
    r"|iar|dar|precum|nici|inclusiv|impreuna cu|odata cu|in afara de)\b(?!-)"
    r"|(?<=\s)(?=(?:once|when|whenever|after(?! yourself)|before|while|until|till|as soon as|by the time|even if|during|dupa(?! tine)|inainte|cand"
    r"|odata ce|pana|chiar daca|imediat ce|in timpul|cat timp)\b)")
_TOGETHER = _set("including inclusiv along together well impreuna odata")
_ONLY_THINGS = re.compile(rf"(?:{_THING}|{_TEMP}|{_PRODUCED}|-u(?:l|lui|ri|rile)\b|\W|no|nici|stray|duplicate|background|local|orphan\w*)+")
_OUTPUTS = re.compile(  # "arunca segmentele generate", next to what the helper started; not "the created accounts"
    r"(?:segment\w*|sampl\w*|mostr\w*|frames?|cadr\w*|tiles?|chunks?|previews?|pdf\w*|json\w*|builds?|bundles?|binar\w*|artefact\w*|made|created|written|generated"
    rf"|produced|built|rendered|downloaded|extracted|recorded|(?:creat|facut|scris|generat|produs|randat|descarcat|extras|inregistrat)[ae]?|{_THING}|-u\w+\b|\W)+")
_STILL_UP = re.compile(r"\W*(?:kill|stop|close|end|quit) any (?:\w+ ){1,2}(?:still )?(?:running|open|alive|left)\W*")
# What the brief tells the helper to make on the way, so that "remove that directory" is about it.
_FRESH = rf"(?:separate|fresh|own|{_TEMP}|separat\w*|proprii?u?)"
_MAKES = re.compile(
    # "use a separate git worktree", "run them in a throwaway directory"
    rf"\b(?:us(?:e|ing)|make|create|start|open|set up|spin up|work|in|into|inside|against|foloseste|creeaza|porneste|deschide|lucreaza|intr-un|intr-o)"
    rf" (?:(?:an?|the|your|some|un|o|niste|it|them|in|on|from) ){{0,3}}(?:[\w-]+ )?(?P<thing>{_FRESH} (?:[\w-]+ ){{0,2}}?{_THING}|{_THING} {_FRESH})\b"
    r"|\b(?:in|into|on|inside|from) (?:an?|your) (?:local )?(?P<copy>copy|clone)\b|\b(?:intr-o|pe o|din o) (?P<copie>copie|clona)\b|\b(?:in|into|under"
    r"|on|to|sub|la) (?P<tmp>/tmp)\b"
    # "clips that you generate yourself"
    r"|(?P<before>(?:[\w-]+ ){1,2})(?:that |which )?you (?:generate|make|create|record|render|download)\b"
    # "download the public API file ... discard the downloaded file"
    r"|^\W*(?:(?:please|first|now|te rog|intai|acum) )*(?P<verb>build|clone|download|extract|unpack|unzip|render|dump|generate|record|capture|descarca"
    r"|cloneaza|extrage|dezarhiveaza|genereaza)\b(?= )"
    r"|\b(?:start|launch|boot|fire up|bring up|run|porneste|lanseaza|ridica) (?:[^\s,;]+ ){0,5}?(?P<runs>servers?|containers?|emulators?|simulators?|browsers?"
    r"|workers?|watchers?|app|site|preview|serverul|containerul|emulatorul|aplicatia|site-ul|baza)\b")
_RUNNING = re.compile(r"(?:(?:dev|local|preview|test|the|their|si|de|\W)|servers?|serverul|containers?|containerul|app|aplicatia|site|site-ul"
    r"|browser\w*|emulator\w*|preview|process\w*|proces\w*)+")
_STOPS = re.compile(r"\b(?:stop|kill|close|shut|terminate|quit|opreste|inchide)\b")
_STARTED = re.compile(r"\b(?:started|launched|spawned|opened|(?:pornit|lansat|deschis)[ae]?)\b")
_WORD = re.compile(r"[\w'/.-]+")


class _Flat(dict):
    """One letter for one letter: lower case, no diacritics, straight quotes. A position in the result is one in the text."""
    def __missing__(self, code):
        letter = {"’": "'", "‘": "'", "–": "-", "—": "-", "‑": "-", "\u00a0": " ", "\t": " "}.get(chr(code), chr(code).lower())
        base = unicodedata.normalize("NFKD", letter)
        self[code] = base[0] if len(letter) == 1 and all(map(unicodedata.combining, base[1:])) else letter[0]
        return self[code]


_FLAT = _Flat()


def _stem(word: str) -> str:
    word = word.strip(".'-/").rstrip("s")
    return "copi" if word[:4] in ("copy", "copi") else word[:5]  # copy, copies, copia, copie


def _parts(sentence: str):
    """(start, end, the words and signs that join it to what stands before) of the parts of a sentence."""
    at, join = 0, ""
    for cut in [*_PART.finditer(sentence), None]:
        end = cut.start() if cut else len(sentence)
        if sentence[at:end].strip(" -*\"'`."):
            yield at, end, join
            join = ""
        if cut:
            join, at = f"{join} {cut[0]}".strip(), cut.end()


def _words(part: str) -> list:
    return [w for w in (raw.strip(".'-/") for raw in _WORD.findall(part)) if w]


def _stops_what_was_started(part: str) -> bool:
    """"stop the started processes", "opreste procesele pornite": the helper's, where the words around it are about its leftovers."""
    rest = " ".join(w for w in _words(part) if w not in _FILLER and not _CLEARS.fullmatch(w))
    return bool(_STOPS.search(part) and _STARTED.search(part) and not _KEEP.search(part) and _ONLY_THINGS.fullmatch(rest))


def _part_kind(part: str, own_before: bool, made: set, runs: set, strong: bool) -> str:
    """"own" (the helper's leftovers), "neutral" (when, how to report it), "keep" (an order of its own) or "foreign" (it hangs
    something else on the verb before it). `made`, `runs`: words of what the brief told the helper to make and to start;
    `strong`: the sentence says "you made"."""
    words = _words(part)
    if not words or _THE_RULE.fullmatch(part):
        return "neutral"
    clears = _CLEARS.search(part)
    keeps = (_KEEP_MADE if re.search(_MADE, part) else _KEEP).search(_ITS_OWN_ONES.sub(" ", part))  # "that scratch database"
    lead = next((w for w in words if w not in _LEADS), "")
    verb, _, tail = lead.partition("-")
    another = verb in _ANOTHER_VERB and not tail.startswith("u")  # not "build-ul"
    if not keeps and (clears or not another) and (
            _EVIDENCE.search(part) or _TEMPORARY.search(part) and not _SOMEWHERE.search(part)):
        return "own"
    if _OF_OTHERS.search(part) and not re.search(_MADE, part):
        return "foreign"
    if _AT_THE_END.match(part) and not (clears and _ORDERS_IT.search(part)):
        return "neutral"
    rest = [w for w in words if w not in _FILLER and not _CLEARS.fullmatch(w)]
    if clears:
        if keeps or _STRETCHES.search(part):
            return "keep" if _ORDERS_IT.search(part) or not own_before else "foreign"  # "and any other process that still runs"
        back, stems = _POINTS_BACK.search(part), {_stem(w) for w in rest[:4]}
        so_made = re.search(rf"\b{_PRODUCED}\b", part) and _OUTPUTS.fullmatch(" ".join(rest))
        if (own_before and (back or so_made or _STILL_UP.fullmatch(part)) or made & stems
                or runs and _STOPS.search(part) and (back or runs & stems or rest and _RUNNING.fullmatch(" ".join(rest)))):
            return "own"
        if not rest:
            return "keep" if back else "neutral"  # "wipe it": nothing says that it is the helper's
        if not strong or back and not own_before:  # "delete those copies, plus your own files": which copies?
            return "keep"
        return "own" if _ONLY_THINGS.fullmatch(" ".join(rest)) else "keep"
    if not rest:
        return "neutral"
    if another:
        return "keep"
    if not keeps and (own_before and _MEANS_THEM.search(part)
                      or (strong or own_before and rest == words) and _ONLY_THINGS.fullmatch(" ".join(rest))):  # "the clips and thumbnails"
        return "own"
    if lead == words[0] and lead not in _FILLER and re.match(r"\W*\w+ (?:nothing|nimic|the|an?|any|all|every|it|them)\b", part):
        return "keep"  # a verb that is on no list
    return "keep" if re.search(r"\w-(?:l|o|le|i)\b", part) else "foreign"  # "tine-l in /tmp" has a verb of its own


def _stretches(sentence: str) -> bool:
    """The sentence hangs something else on the cleanup before it: "And the backups.", "The same goes for the invoices."."""
    words = sentence.split()
    if _STRETCHES.search(sentence):
        return True
    if _STATES.search(sentence) or sentence.strip()[:1] in "`\"'" or words[0].strip("-*") in _ANOTHER_VERB or _CLEARS.search(sentence):
        return False
    return len(words) < 4 or len(words) < 12 and bool(_GOES_ON.match(sentence))


def _leftovers(flat: str):
    """([(start, end)] of what tells the helper about its own leftovers, [the sentences that stretch it to other things])."""
    spans, stretched, made, runs = [], [], set(), set()
    at, before, last = 0, False, None
    for stop in [*_SENTENCE.finditer(flat), None]:
        start, end = at, stop.start() if stop else len(flat)
        sentence, at = flat[start:end], stop.end() if stop else end
        if not re.search(r"[a-z]", sentence):
            continue  # the number of a step
        says_made = re.search(_MADE, sentence)
        strong = bool(says_made or re.search(_YOURS, sentence))
        clears, found, own, makes, aside, verb = bool(_CLEARS.search(sentence)), [], before, False, False, ""
        for a, b, join in _parts(sentence):
            part = sentence[a:b]
            if clears:
                kind = _part_kind(part, own, made, runs, strong)
                aside = own and join.endswith("(") if "(" in join else aside and ")" not in join  # not "(and the old exports)"
                if join.endswith(("except", "in afara de")):
                    kind = "neutral"
                elif aside and kind == "foreign" and not _KEEP.search(part):  # "what you made (lists, notes)"
                    kind = "own"
                elif kind != "own" and _TOGETHER.intersection(join.split()):
                    kind = "foreign"
                elif kind == "foreign" and verb == "keep":  # "look at it on a phone and on a desktop, then stop it"
                    kind = "keep"
                verb = kind if kind in ("own", "keep") else verb
                own = own or kind == "own" or kind == "keep" and bool(re.search(_MADE, part)) and not _KEEP_MADE.search(part)  # "list what you made, delete it"
                found.append((kind, start + a, start + b))
            for match in _MAKES.finditer(part[:2000]):
                runs.update(map(_stem, filter(None, [match["runs"]])))
                thing = match["thing"] or match["before"] or match["copy"] or match["copie"]
                made.update(_stem(w) for w in (thing or match["verb"] or "").split() if len(w) > 3 and w not in _FILLER)
                own = makes = own or bool(thing or match["tmp"])
        if own:
            found = [("own" if kind == "keep" and _stops_what_was_started(flat[a:b]) else kind, a, b) for kind, a, b in found]
        kinds = {kind for kind, *_ in found}
        if "own" in kinds and "foreign" not in kinds:
            last = len(spans)
            spans += [(a, b) for kind, a, b in found if kind != "keep"]
        else:
            if ("own" in kinds and any(
                    kind == "foreign" and (_KEEP.search(flat[a:b]) or _STRETCHES.search(flat[a:b]) or _OF_OTHERS.search(flat[a:b])) for kind, a, b in found)
                    or "keep" in kinds and _NOTHING_BEHIND.search(sentence)):  # "nu lasa in urma exporturile vechi"
                stretched.append(sentence)
            elif last is not None and not strong and not _TEMPORARY.search(sentence) and _stretches(sentence):
                del spans[last:]
                stretched.append(sentence)
            last = None
        before = bool(says_made or makes or "own" in kinds)
    return spans, stretched


def without_leftovers(text: str):
    """(the text without what it tells the agent about its own leftovers, [the sentences that hang other things on it])."""
    text = unicodedata.normalize("NFC", text)
    spans, stretched = _leftovers(text.translate(_FLAT))
    kept, at = [], 0
    for start, end in spans:
        kept += [text[at:start], " "]
        at = end
    return "".join([*kept, text[at:]]), stretched


# ---- a judgement
_GOOD = (r"(?:(?:un)?safe(?:ly)?|(?:in)?secure(?:ly)?|(?:in)?correct(?:ly)?|right|wrong(?:ly)?|sound|sane|sensible|reasonable|acceptable|adequate|sufficient"
         r"|enough|good|bad|better|best|worse|worst|worth(?:while)?|risky|dangerous|harmful|serious|severe|worrying|fragile|brittle|robust|reliabl[ey]"
         r"|graceful(?:ly)?|overkill|justified|appropriate|suitable|sustainable|maintainable|thread-safe|properly|(?:mai )?(?:bun[aei]?|bine|rau|rea|proast[ae]"
         r"|prost|sigur[aei]?|potrivit[aei]?|corect[aei]?|gresit[aei]?|periculo[as]\w*|riscant\w*|acceptabil\w*|suficient\w*|solid\w*|fragil\w*|rezonabil\w*"
         r"|justificat\w*|robust\w*|sanatos\w*))")
# "is it safe to drop", "whether the fix is right", not "where is the right key", nor "a table is enough"
_VALUED = re.compile(
    rf"\b(?:is|are|was|were|be|looks?|seems?|sounds?|works?|behaves?|e|este|sunt|pare|par|merita|functioneaza|merge)\b(?: \S+){{0,8}}? (?:an? |o |un )?{_GOOD}\b"
    r"(?=\W*$| (?:to|for|when|if|in|on|with|as|by|that|here|now|enough|or|and|given|under|because|since|idea|change|choice|pentru|cand|daca|in|la|sa|sau"
    r"|si|ca|cu|sub|fara|pe|stiind|asa|aici)\b)")
_OPINION = re.compile(
    # whether something would hold, find the reason, what you would block
    r"\b(?:whether|if|daca)\b.{0,80}?\b(?:would|could|might|ar|s-ar|ne-ar|l-ar|le-ar|te-ar|i-ar|v-ar)\b|\byou would (?:block|reject|refuse|change|flag"
    r"|avoid|push back)\b"
    r"|\b(?:find|track(?:ed)? down|work out|figure out|determine|establish|identify|give|explain|tell me|name|gaseste|afla|determina|stabileste"
    r"|identifica|spune(?:-mi)?|explica|da-mi)"
    r" (?:\S+ ){0,3}?(?:reasons?|motivul|motivele|explicatia)\b"
    r"|\bas an? (?:\w+ ){0,2}(?:reviewer|auditor|attacker|critic|sceptic|skeptic)\b|\bca (?:un |o )?(?:\w+ )?(?:recenzor|auditor|atacator|critic|sceptic)\w*\b"
    r"|\b(?:approve or reject|go(?:/| or )no-go|aprob\w* sau resping\w*)\b|\b(?:be|get|fi|putea) (?:\w+ )?(?:abus|misus|abuz)\w*|\b(?:do"
    r"|did) you (?:think|see|expect|recommend|suggest|believe)\b|\byou think\b|\byour (?:\w+ )?(?:view|opinion|verdict|judge?ment|recommendation|take"
    r"|assessment|advice)\b|\b(?:parerea|opinia) ta\b|\bce parere\b|\bcrezi\b|\b(?:verdict|trade-?offs?|pros and cons|severity|second opinion|feasib\w+"
    r"|viab(?:le|ility))\b"
    # what to do
    r"|\b(?:what|which|how|why|where|when|whether|if)\b.{0,80}?\b(?:would|should|could|shall|might) (?:you|we|i)\b|\b(?:would|should|could|shall|might)"
    r" (?:you|we|i|one)\b.{0,60}\b(?:instead|better|rather|prefer|choose|keep|or)\b|\bshould (?:we|i|it|this|that|they)\b|\bwhat (?:would|could"
    r"|should) (?:be )?(?:\w+ )?"
    r"(?:better|best|safer|simpler|cheaper)\b|\bhow to (?:fix|improve|prevent|avoid|solve|speed|reduce|simplify|harden|make)\b"
    r"|\b(?:cheapest|safest|simplest|smallest|best|better|safer|cheaper|simpler) (?:\w+ )?(?:alternative|option|way|approach|fix|solution|choice|design|mechanism)\b"
    r"|\bai (?:mai )?(?:alege|folosi|schimba|face|recomanda|incepe|pastra|amana|lasa|simplifica|propune|pune|muta|scoate|rescrie|reorganiza|imbunatati"
    r"|structura|separa|adauga|renunta|prefera|vedea|zice|opta|organiza|grupa|trata|rezolva|repara|aborda|gandi|proiecta|construi|testa|evita|proteja"
    r"|optimiza)(?:-[lo]|-le|-i)?\b|\b(?:ar trebui|am putea|ar fi (?:mai )?(?:bine|bun|cazul|nevoie))\b|\bmerita\b"
    r"|\bcum (?:sa|am putea|putem|se poate) (?:repar|rezolv|evit|preven|imbunatat|simplific|reduc|optimiz)\w*"
    # what would happen
    r"|\b(?:would|could|might|may|can|will) (?:\w+ ){0,2}?(?:break|fail|crash|cause|happen|suffer|be (?:affected|retired|replaced|simplified|avoided))\b"
    r"|\b(?:chang(?:e[sd]?|ing)|alter(?:s|ed)?|preserves?|affects?|same|schimb\w*|pastreaz\w*|afecteaz\w*) (?:\S+ ){0,3}?(?:behaviou?rs?|semantics"
    r"|comportament\w*)\b"
    r"|\b(?:behaviou?rs?|semantics|comportament\w*) (?:\S+ ){0,3}?(?:chang\w*|differ\w*|preserved|same|schimb\w*|difer\w*)\b|\b(?:gravitat|severitat)\w*"
    # why, how bad
    r"|\broot cause\b|\bwhat(?:'s| is| was)? (?:\w+ )?caus(?:es|ing|ed)\b|\b(?:the|its|likely) cause\b|\bcauz(?:a|ele|eaza)\b"
    r"|\b(?:explain the (?:attack|risk|danger)|explica (?:atacul|riscul|pericolul))\b"
    r"|\b(?:explain|say|tell|show|understand|find(?: out)?|see|learn|figure out|work out|determine|establish|investigate|identify|know)(?: (?:me|us"
    r"|to me|exactly|also))? why\b"
    r"|\b(?:explica|spune|zi|zimi|afla|lamureste|arata|intelege|determina|stabileste|investigheaza|vezi)(?:-?mi)?(?: (?:mie|exact|si))? de ce\b"
    r"|\bhow (?:hard|difficult|easy|risky|safe|secure|dangerous|fragile|robust|likely|serious|severe|bad|good|well|worried|sound|reliable|costly|complex"
    r"|maintainable|much (?:work|effort|risk)|big an?|realistic)\b(?! (?:they|it|each|this|that) (?:is|are) to\b)"
    r"|\bcat de (?:greu|grea|grele|usor|usoara|periculo\w+|riscant\w*|fragil\w*|grav\w*|bun\w*|bine|rau|serio\w+|solid\w*|complicat\w*|robust\w*|realist\w*"
    r"|probabil\w*|ingrijorat\w*|sigur\w*(?! (?:esti|sunteti)))\b"
    r"|\bwhat(?:'s| is| was)? (?:\w+ ){0,3}wrong\b|\bwhat (?:\w+ ){0,3}(?:go(?:es)? wrong|breaks?)\b|\bwrong with\b|\bce (?:e|este) (?:gresit|in neregula)\b"
    r"|\bce (?:se|s-ar) stric\w*|\bmerge prost\b|\bin neregula\b"
    r"|\bwhat(?:ever)? stands? out\b|\b(?:anything|something|what|look\w*|seems?) (?:is |looks? )?(?:odd|off|strange|unusual|suspicious|weird|fishy)\b"
    r"|\b(?:ciudat\w*|suspect[aei]?|iese in evidenta)\b")
_FAULT = (r"(?:bugs?|(?:data )?races?(?: conditions?)?|flaws?|holes?|loopholes?|weak(?:ness(?:es)?| spots?| points?)|vulnerabilit\w+|exploits?|attacks?|injections?"
          r"|edge cases?|corner cases?|regressions?|mistakes?|defects?|problems?|pitfalls?|smells?|anti-?patterns?|deadlocks?|memory leaks?|concerns?|risks?"
          r"|security issues?|logic errors?|conditii(?:le)? de cursa|curse(?:le)?|gauri(?:le)?|greseli(?:le)?|problemele?|scapari(?:le)?"
          r"|slabiciuni(?:le)?|riscuri(?:le)?"
          r"|regresii(?:le)?|punct(?:ele|e) slabe|buguri(?:le)?)")
_HUNTS = re.compile(
    r"\b(?:find|spot|hunt|report|list|name|point out|flag|identify|raise|gaseste|cauta|semnaleaza|raporteaza|identifica|listeaza)(?: (?:me|any|all|every|the"
    r"|possible|potential|real|likely|obvious|other|more|orice|toate|eventuale\w*|posibile\w*|si|new|remaining|\w+ing|security|concurrency|performance|logic"
    rf"|correctness)){{0,4}} {_FAULT}\b(?! (?:tests?|tracker|reports?|templates?|label|list|table|numbers?|ids?|from|in the (?:tracker|backlog|issue)))"
    r"|\b(?:look\w*|search\w*|scan|hunt|check\w*|examine|inspect|review|audit|probe|test|go through|read|cauta|verifica|examineaza|analizeaza|uita-te"
    rf"|inspecteaza)\b.{{0,120}}? (?:for|after|dupa) (?:\S+ ){{0,4}}?{_FAULT}\b"
    rf"|\b(?:whether|if|daca)\b.{{0,80}}?\b(?:open|introduc|leav|ha[sv]e?|contain|creat|caus|are|au|lasa|deschid|introduc|provoac)\w* (?:\S+ ){{0,3}}?{_FAULT}\b")
_WORK = (r"(?:prs?|pull requests?|merge requests?|diffs?|patch(?:es)?|commits?|changesets?|changes|change|fix(?:es)?|implementation|refactor\w*|solution|migration"
         r"|branch|claims?|conclusions?|findings?|modificar\w+|schimbar\w+|repar(?:atia|area)|implementarea|solutia|ramura|commitul|diff-ul|pr-ul)")
_REVIEWS = re.compile(
    r"\b(?:review|audit|critique|re-?review|verify|validate|double-check|sanity-check|refute|disprove|challenge|revizuieste|recenzeaza|auditeaza|verifica"
    rf"|valideaza|contesta) (?:(?!against\b|fata de\b)\S+ ){{0,6}}?{_WORK}\b"
    # "do a careful review of", "fa un review la"
    r"|\b(?:do|make|give|run|write|fa|faci|faceti)(?:-\w+)? (?:(?:me|us|an?|the|your|un|o) ){0,2}(?:\w+ ){0,2}?(?:review|audit|critique|assessment"
    r"|recenzie|evaluare)\b"
    r"(?! (?:comments?|notes?|lists?|table|page|queue|app|site|form|section|script|job))")
_WEAK_SPOTS = re.compile(r"\b(?:vulnerabilit\w+|exploit\w*|(?:sql|command|code|prompt|template|header) injection|xss|csrf|ssrf|xxe|path traversal"
                         r"|threat model\w*|attack surface|penetration test\w*|pentest\w*|security (?:review|audit|assessment)|audit de securitate"
                         r"|attackers?|malicious\w*|hostile|forged?|spoof\w*|tamper\w*|bypass\w*|falsific\w*|atacator\w*|malitios\w*|rau ?voitor\w*|ocoli\w*)\b")
_JUDGING = _set(
    "review audit critique assess evaluate judge appraise weigh gauge rate diagnose debug troubleshoot rethink brainstorm argue justify prioritize prioritise"
    " propose suggest recommend advise design plan architect refute disprove challenge red-team threat-model choose decide pick"
    " predict foresee anticipate prevede anticipeaza"
    " revizuieste auditeaza evalueaza judeca apreciaza cantareste diagnosticheaza proiecteaza planifica gandeste argumenteaza propune sugereaza recomanda"
    " alege hotaraste decide")
_COMPARED = _set("review audit revizuieste auditeaza evaluate assess evalueaza rate judge")  # "audit the list against the docs" compares
_AGAINST = re.compile(r"\b(?:against|versus|vs|with|to the|fata de|cu)\b")
_ASKS_FOR_FACTS = re.compile(
    r"\W*(?:(?:and|then|si|apoi) )?(?:list|count|name|quote|report (?:each|every|the|any|which|all)|give|state|say (?:which|where|whether|what|how many)"
    r"|tell me (?:which|where|how many)|note|cite|print|extract|listeaza|numara|numeste|citeaza|enumera|spune(?:-mi)? (?:care|unde|cate|ce)|raporteaza)\b")
_A_WORDING = re.compile(r"\b(?:commit message|(?:file|branch|variable|function|test) names?|title|headline|wording|mesaj\w* de commit|numele?|titlu\w*)\b")
_FORETELLS = re.compile(r"\W*(?:can|could|will|would|might|may|should|shall|poate|pot|putem|ar|s-ar|l-ar|le-ar)\b(?! (?:you|u)\b)")
_HOLDS_UP = re.compile(r"\b(?:really|actually|truly|indeed|cu adevarat|chiar) (?:solve|fix|work|prevent|help|need|matter|protect|hold|make sense|rezolva|merge|ajuta"
                       r"|conteaza|previne)\w*|\b(?:solve[sd]?|prevent(?:s|ed)?|guarantee[sd]?|protect(?:s|ed)?|hold up|make sense|rezolva|previne|garanteaza"
                       r"|impiedica)\b|\bfix(?:es|ed)? (?:\w+ ){0,3}(?:problem|cause|issue|bug|leak|race)\b")
_WHY = re.compile(r"\W*(?:(?:so|and|but|also|si|iar|dar|deci) )?(?:why|de ce)\b(?! (?:was|were|is|has|a fost|s-a|au fost) (?:\S+ ){0,6}?(?:introduced|added|changed"
                  r"|removed|renamed|moved|created|adaugat\w*|schimbat\w*|scos\w*|introdus\w*|mutat\w*|creat\w*))")  # that is in the history
_RO_WOULD = re.compile(r"\b(?:ar|s-ar|l-ar|le-ar|te-ar|i-ar|ne-ar|v-ar) \w+")
_LEAD_IN = re.compile(r"\W*(?:(?:please|then|and|now|first|carefully|critically|independently|te rog|apoi|si) )*")
_TOLD_ELSEWHERE = re.compile(  # "read brief.md and do what it says", "your task is in notes/plan.txt"
    r"\b(?:follow|execute|carry out|work through|urmeaza|executa) (?:it|that|them|its|what|whatever|everything|ce)\b"
    r"|\b(?:do|fa) (?:exactly )?(?:what|whatever|as|ce|cum) (?:it|they|the \w+|that \w+|scrie|zice|spune)\b"
    r"|\b(?:your|the) (?:task|brief|instructions?|assignment|job|orders?|spec) (?:is|are|sits?|stands?) (?:in|at|under|below|attached)\b"
    r"|\b(?:sarcina|instructiunile|cerinta|briefing\w*|briefu\w*) (?:e|este|sunt|se afla) (?:in|la)\b")
_TELLS_ME = re.compile(r"\W*(?:(?:and|then|also|please|si|apoi) )*(?:say|state|give|tell|write|explain|(?:i|we) (?:want|need)|(?:end|finish|close) with|describe"
                       r"|think|spune|zi|da|scrie|vreau|vrem|imi trebuie|am nevoie|incheie cu|descrie|gandeste)\b")
_IS_IT = re.compile(rf"\W*(?:e|este|sunt|ar fi|pare)(?: (?:oare|chiar|destul de|suficient de))? {_GOOD}\b")  # "este sigur fluxul de plata?"
_FORMAT = re.compile(r"[^?]{0,60}\b(?:is|are|e|este|ajunge) (?:good )?(?:enough|sufficient|fine|ok|okay|suficient\w*|destul)\W*$")  # "a table is enough"


def _judgement(clause: str, mode: str, question: bool, following: str) -> bool:
    """The answer to this clause is an opinion, a cause or a prediction, not something that stands in a file."""
    clause = clause[:600]
    if mode == "bans":
        return False
    if _HUNTS.search(clause) or _REVIEWS.search(clause) or _WEAK_SPOTS.search(clause) and mode in ("asks", "reads", "order"):
        return True
    if _WHY.match(clause) and (question or mode == "asks"):
        return True
    if (question or mode in ("asks", "reads") or _TELLS_ME.match(clause)) and (
            _OPINION.search(clause) or _VALUED.search(clause) and (question or not _FORMAT.match(clause))):
        return True
    if question and (_FORETELLS.match(clause) or _IS_IT.match(clause) or _HOLDS_UP.search(clause) or _RO_WOULD.search(clause)):
        return True
    verb = clause[_LEAD_IN.match(clause).end():].partition(" ")[0].strip(".,:;!?").partition("-te")[0]
    if verb not in _JUDGING or _A_WORDING.search(clause):
        return False
    return not (verb in _COMPARED and (_AGAINST.search(clause) or _ASKS_FOR_FACTS.match(following)))


# ---- the brief as a whole
class Reading(NamedTuple):
    kind: str  # "look-up", "judgement", "change", or "" when the words do not say
    text: str  # what the class and the risk are read from
    prompt: str  # the prompt without what it says about the agent's own leftovers
    orders: tuple  # the clauses that order an action
    judged: bool = False  # it asks for a judgement too: "review the diff and fix what you find"


def read_brief(mod, tool_input: dict) -> Reading:
    """`mod`: the classifier module (its fold_text)."""
    return _read(mod, str(tool_input.get("description") or ""), str(tool_input.get("prompt") or ""))


@lru_cache(maxsize=2)  # the choice of the model and the Vault's gate ask for the same brief
def _read(mod, title: str, prompt: str) -> Reading:
    prompt, stretched = without_leftovers(prompt)
    clauses = clauses_of(mod, prompt)
    orders, asked = orders_among(mod, clauses, title)
    orders = (*orders, *stretched)
    asked = asked or any(question for _, _, question in clauses)  # in words that are on no list
    elsewhere = _TOLD_ELSEWHERE.search(mod.fold_text(prompt))
    says = (asked or stretched or any(mode == "order" for _, mode, _ in clauses)) and not elsewhere
    text = prompt if says else f"{title}\n\n{prompt}"
    following = [clause for clause, *_ in clauses[1:]] + [""]
    judged = any(_judgement(clause, mode, question, then) for (clause, mode, question), then in zip(clauses, following))
    if orders:
        return Reading("change", text, prompt, orders, judged)
    if elsewhere or not asked:
        return Reading("", text, prompt, orders)
    return Reading("judgement" if judged else "look-up", text, prompt, orders)
