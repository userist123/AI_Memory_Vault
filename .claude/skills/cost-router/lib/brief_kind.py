"""What the brief of a subagent asks for, and the text it is judged by. Stdlib only; hook_agent_model.py reads every brief here.

The gate picks model and effort by the words of a brief. Two things in most briefs say nothing about the work and still sent
plain look-ups to Opus: the title the caller sees in its list ("check where the prices live"; the agent never reads it), and
the sentence about what the agent made itself ("delete your temporary files and stop every process you started"). So the
title counts only when the prompt asks for nothing or points to it, and that sentence is taken out before anything is judged.

"Which test covers the export", "is this export safe" and "repair the export" are three kinds of work for three models.
read_brief() tells them apart by how the clauses open (brief_orders.py) and by the words of a judgement.

Both parts name what they know, never what they object to. A thing is the agent's own litter when a list says so. A brief is a
look-up when every question in it has a verb or a noun that a file can answer and nothing else in it may be an order. A word on no
list leaves the sentence in, or the brief to the router's word lists, and then no model below that of implementation work gets it.
So an unknown word costs money, not quality. To widen a list is to say "this never belongs to others" or "this is always a fact".
"""
from __future__ import annotations

import re
import unicodedata
from functools import lru_cache
from typing import NamedTuple

from brief_orders import _EDGE, clauses_of, may_order, orders_among


def _set(words: str) -> frozenset:
    return frozenset(words.split())


# ---- the agent's own leftovers
# The sentence about them is taken out only where everything it names is known to be the helper's own litter. A word that is on no
# list here keeps the sentence: an order heard where there is none costs money, an order missed may cost somebody's data. "The
# customer records your script created" are no litter, whoever made them.
_LITTER = (  # helpers leave these behind; the sentence may only list them: "clean up after yourself: files, processes, tabs"
    r"(?:files?|folders?|dirs?|director(?:y|ies)|notes?|drafts?|cop(?:y|ies)|clones?|checkouts?|worktrees?|envs?|venvs?|virtualenvs?|programs?"
    r"|process(?:es)?|shells?|watchers?|tabs?|browsers?|windows?|terminals?|downloads?|screenshots?|captures?|thumbnails?|frames?|traces?|tunnels?"
    r"|probes?|renders?|leftovers?|litter|mess|stuff|material|repls?|tail|runners?|scratch\w*|sandbox\w*|basetemps?"
    r"|rular(?:i|ile)|fisier(?:e|ele|ul|elor|ului)?|folder(?:e|ele|ul|elor|ului)|director(?:ul|ului|ii?le|iilor|oare\w*)?|dosar(?:e|ele|ul|elor|ului)?|notit\w*|ciorn\w*|copi(?:a|i|ile|e)"
    r"|clon[ae]\w*|browser(?:e|ele|ul)|tunel\w*|proces(?:e|ele|ul|elor|ului)?|program(?:e|ele|ul|elor|ului)|watcher\w*|tab(?:uri|urile|ul)|fil[ae]|filele|captur\w*|descarcar\w*"
    r"|resturi\w*|temporar(?:e|ele)|cadr(?:e|ele|ul)|fereastr\w*|ferestre\w*)")
_PRODUCTS = (  # the helper's where the sentence calls them "yours" or "temporary": "stop your dev server", "delete your logs"
    r"(?:logs?|outputs?|scripts?|caches?|arti?efacts?|csvs?|zips?|servers?|containers?|instances?|jobs?|tasks?|timers?|monitors?|emulators?"
    r"|simulators?|builds?|results?|samples?|inputs?|dumps?|environments?|fixtures?|payloads?|children"
    r"|log(?:uri|urile|ul)|iesir(?:i|ile)|script(?:uri|urile|ul)|server(?:e|ele|ul)|container(?:e|ele|ul)|emulato\w*|simulato\w*|artefact\w*"
    r"|medi(?:u|ul|i|ile)|mostr\w*|rezultat(?:e|ele|ul|ului|elor)?)")
_MACHINERY = (  # the helper's only where the same words say that it made them: "the branch you made for the comparison"
    r"(?:images?|volumes?|sessions?|wakeups?|branch(?:es)?|profiles?|ports?|forwards?|previews?|responses?|prefix(?:es)?|recordings?|segments?"
    r"|tiles?|chunks?|exports?|bundles?|packages?|modules?|plots?|charts?|archives?|clips?|workers?|redis|postgres|uvicorn|node|ffmpeg|blender|chrom(?:e|ium)|firefox"
    r"|jurnal\w*|arhiv(?:a|e|ele)|imagin(?:i|ile|ea)|volum(?:e|ele|ul)|sesiun(?:i|ile|ea)|port(?:uri|urile|ul)|profil(?:e|ele|ul)|ramur(?:i|ile)|ramura"
    r"|trezir\w*|randator\w*|pachet(?:e|ele|ul))")
_KNOWN = re.compile(rf"(?:(?P<litter>{_LITTER})|(?P<product>{_PRODUCTS})|{_MACHINERY})")
_ANYTHING = _set("what whatever everything anything something nothing all one ones each ce tot toate orice ceva nimic cele")
_COPY = re.compile(r"(?:download|clon|copi|extract|unpack|unzipp|render|captur|dump|export|generat|record|descarcat|clonat|copiat|extras|generat)\w+")
_TEMP = (r"(?:temp|temporary|tmp|scratch\w*|throwaway|disposable|intermediate|intermediar\w*|probes?|sandbox\w*|mock|dummy|basetemp\w*"
         r"|temporar\w*|provizori\w*|headless)")
_FOR_A_TEST = (  # with "you made": a test database is as good as a scratch file, "the database" is not
    rf"(?:(?:{_TEMP}|test|fake|sample|demo) ){{1,3}}(?:databases?|db|schemas?|tables?|rows?|records?|data|accounts?|users?|customers?|clients?|orders?|invoices?"
    r"|keys?|key files?)|(?:baz[ae]|date|datele|conturi|conturile|tabel\w*) (?:tale )?(?:de date )?de (?:test|proba)")
_COPIED = (r"(?:download(?:ed)?|cloned?|cop(?:y|ied)|extract(?:ed)?|unpack(?:ed)?|unzip(?:ped)?|render(?:ed)?|captured?|dump(?:ed)?|export(?:ed)?"
           r"|build|built)")
_MADE = (  # "the files you created", "whatever you may have started", "the logs your tests wrote", "pornite de tine", "ce ai creat"
    r"(?<!\bcan )(?<!could )(?<!would )(?<!\bwill )(?<!\bmust )"
    r"(?:you(?:'ve| have| had| may| might| yourself| also| just| only| temporarily){0,3} (?:made|make|created?|start(?:ed)?|launch(?:ed)?|spawn(?:ed)?"
    r"|open(?:ed)?|wrote|written|write|generated?|produced?|pull(?:ed)?|add(?:ed)?|set up|boot(?:ed)?(?: up)?|brought up|bring up|spin up|spun up|took|take"
    r"|saved?|dropped into|left behind|leave behind|occup(?:y|ied)|ran|scheduled?|register(?:ed)?|install(?:ed)?|invent(?:ed)?|mount(?:ed)?"
    rf"|need(?:ed)?(?= an? )|kept|began|beg[iu]n|fired up|restored?|{_COPIED})\b"
    r"|\w+ by you\b|(?:it|they) (?:created|made|wrote|started|left) for you\b|(?:nothing|something|anything) (?:was|is) (?:created|made|started)\b"
    r"|(?:this|the) (?:run|task) (?:has )?(?:created|made|started)\b"
    r"|your (?:own )?(?:\w+ ){0,2}(?:runs?|builds?|tests?|scripts?|probes?|checks?) (?:creates?|created|made|makes|leaves?|left|produce[sd]?|wrote|writes?"
    r"|generate[sd]?|start(?:s|ed)?|spawn(?:s|ed)?|launch(?:es|ed)?|open(?:s|ed)?|fill(?:s|ed)?)\b"
    r"|(?:from|by|of) your (?:own )?(?:\w+ )?(?:runs?|builds?|tests?|checks?|probes?|trials?)\b"
    r"|(?:created|made|set up|built|creat\w*|facut\w*) (?:just |only |solely |doar |numai |special )?(?:for|pentru) (?:this|the (?:check|test|trial"
    r"|comparison)|aceasta|acest|(?:rularea|proba|verificarea|testul|masuratoarea|treaba|cautarea|comparatia) (?:asta|aceasta|ta))\b"
    r"|(?:de|din|in|la) (?:(?:testele|probele|rularile|scripturile|verificarile|incercarile|masuratorile) (?:tale|astea|acestea)|(?:rularea|proba"
    r"|verificarea|masuratoarea) ta|(?:testul|scriptul) tau)\b"
    r"|(?:(?:faci|scrii|pui) (?:doar |numai |chiar )?tu|pornesti|creezi|deschizi|lansezi|generezi|ridici|descarci|clonezi|copiezi|construiesti|instalezi"
    r"|extragi|montezi|capturezi|randezi)\b"
    r"|(?:daca|cand) (?:(?:mai|tu|cumva|si|totusi|iti) ){0,2}(?:pornesti|ridici|creezi|faci|deschizi|scrii|generezi|salvezi|descarci|lansezi|copiezi"
    r"|clonezi|instalezi|montezi|extragi|construiesti|produci|capturezi|pui)\b"
    r"|(?:le-ai|l-ai|i-ai|ai|ati) (?:mai )?(?:creat|facut|pornit|lansat|deschis|scris|generat|descarcat|produs|clonat|extras|ridicat|inventat|adaugat"
    r"|salvat|instalat|copiat|programat|dezarhivat|construit|randat|capturat|colectat|strans|rulat|lasat|montat)\b"
    r"|\w+(?:t|ta|te|ti|s|sa|se|si) (?:doar |numai |chiar |tot |temporar )?de (?:catre )?tine\b"
    r"|(?:le|il|o|ii|ti le|ti l) (?:faci|creezi|ridici|pornesti|scrii|deschizi|generezi|descarci|lansezi|copiezi|produci|salvezi|clonezi|construiesti"
    r"|instalezi|extragi|capturezi|montezi)\b)")
_AFTER_YOURSELF = (  # these stand for everything that the helper left, and for nothing else
    r"(?:after yourself|dupa tine|in urma ta|nu (?:lasa|lasi|lasati) (?:nimic )?in urma|leav(?:e|ing) nothing behind"
    r"|leav(?:e|ing) (?:[\w-]+ ){1,4}?as you found (?:it|them)|las[ai] (?:[\w-]+ ){1,4}?cum ai gasit\S*)")
_IDIOM = re.compile(rf"\b{_AFTER_YOURSELF}\b")
_YOURS = r"(?:yours|of your own|(?:de-)?(?:al|a|ai|ale) (?:tau|ta|tai|tale)|tau|ta|tai|tale|propri(?:ile|i|ul|a))"
# Not the helper's to throw away, whatever the sentence says about it: what belongs to others or to the business, what lies among it, what
# was made in another run. Only the test data that the helper made itself is excepted.
_OTHERS = (r"(?:prod|production|productie\w*|live|staging|shared|teams?|owner\w*|colleague\w*|others?|another|else|rest|remaining|everyone\w*|whoever"
           r"|whichever|remote|main|master|public|real|originals?|company|partners?|comun\w*|echip\w*|coleg\w*|alt|alta|alte|altui|altor\w*"
           r"|celelalte|celorlal\w*|ceilalti|restul|oricine|publicat\w*|proprietar\w*|anyway|oricum|(?:already|were|was) (?:there|here)(?: before)?|(?:de )?dinainte)")
_BUSINESS = (r"(?:customers?|clients?|users?|accounts?|orders?|records?|entries|databases?|db|tables?|backups?|releases?|uploads?|invoices?|payments?"
             r"|payroll|transactions?|contracts?|mailbox\w*|source data|old(?:er|est)?|existing|previous|current|legacy|stale"
             r"|client\w*|utilizator\w*|cont(?:ul|uri\w*)|comenzi\w*|comanda|baz[ae]\w* de date|tabel\w*|rezerva|factur\w*|plati\w*|contract\w*|vech\w+"
             r"|existent\w*)")
_ELSEWHERE = (  # on a server, in a customer's account, under a path that is not the helper's
    r"(?:on|in|from|at|to|across|inside|under|into|within|with|pe|din|la(?! (?:final|sfarsit|incheiere|iesire|urma)\b)|sub|cu) (?:(?!you\b|your\b|and\b|si\b)[^\s,;]+ ){0,3}?(?:servers?|clusters?|hosts?|buckets?"
    r"|registr(?:y|ies)|cloud|cdn|dns|s3|nas|origin|websites?|sites?|shops?|stores?|server(?:ul|e|ele|elor)|cluster\w*|magazin\w*|site-ul)\b"
    r"|(?<![\w./~-])(?:/(?!tmp\b)|~/|[a-z]:\\)\w")
_CLEARS_AWAY = re.compile(  # said of a thing, not of what is "left" or "still" there
    r"\b(?:delet|remov|eras|wip(?:e|ing)|discard|dispos|purg|empt(?:y|ied)|drop|trash|throw|kill|stop|terminat|cancel|uninstall|tidy|shut|tear|torn|rid of"
    r"|sterg|sters|stear|elimin|arunc|goleste|golit|scap|scoa|scos|omoar|anul|inlatur|opreste|oprit|inchi[ds]|gone|go(?:es)?\b|clos(?:e|ing)|clean|curat"
    r"|prune)"
    rf"|\b(?:{_AFTER_YOURSELF})\b|\b(?:no|nothing|none|nici|niciun\w*|nimic)\b.{{0,300}}\b(?:left|remains?|raman\w*|ramas\w*)\b")
_ANOTHER_RUN = (
    r"(?:yesterday|nightly|daily|weekly|monthly|yearly|ago|(?:every|each) (?:night|day|week|month|hour|evening|morning)|since"
    r"|(?:last|earlier|prior) (?:night|weeks?|months?|years?|runs?|sessions?|times?|(?:mon|tues|wednes|thurs|fri|satur|sun)day)|this (?:week|month|year)"
    r"|(?:in|since|from|during) (?:january|february|march|april|may|june|july|august|september|october|november|december|(?:19|20)\d\d)"
    r"|ieri|alaltaieri|noaptea|zilnic|saptamanal|lunar|anual|trecut\w*|precedent\w*|acum (?:\d+|cateva|o|un|doua|trei) \w+|fiecare (?:noapte|zi|saptamana|luna)"
    r"|(?:in|din) (?:ianuarie|februarie|martie|aprilie|mai|iunie|iulie|august|septembrie|octombrie|noiembrie|decembrie|(?:19|20)\d\d))\b")
_MADE_BY_OTHERS = (  # "Ana's branch", "files written by the import", "generate de aplicatie", "fisierele ale Mariei"
    r"(?:(?!(?:it|that|what|here|there|let|he|she|one|today)')\w+'s (?=\w)|by (?!you\b|your|this\b|hand\b|the (?:end|time|way)\b|\w+ing\b)\w"
    r"|(?:creat|facut|pornit|lansat|deschis|scris|generat|lasat|pus|adus|adaugat|salvat|incarcat|trimis|produs|ridicat)[aei]? de (?!(?:catre )?tine\b"
    r"|(?:\w+ ){1,2}(?:tau|ta|tai|tale)\b|doua\b|trei\b|\d)\w|(?:al|ale) (?!(?:tau|ta|tai|tale)\b|(?:\w+ ){1,2}(?:tau|ta|tai|tale)\b)\w)")
_THEN = r"(?:tine|ce|asta|aceea|aia|care)\b"  # "copiile dupa buletine" are of the cards, "copia dupa ce termini" is not
_AFTER = rf"dupa(?! tine)(?!(?:(?<=copi[ae] dupa)|(?<=copii dupa)|(?<=copiile dupa)) (?!{_THEN}))"
_KEEP = re.compile(rf"(?:\b(?:{_OTHERS}|{_BUSINESS})\b|\b{_ANOTHER_RUN}|\b{_MADE_BY_OTHERS}|(?<!\w)(?:{_ELSEWHERE})|\bcopi(?:a|e|i|ile) dupa (?!{_THEN})\w)")
_ITS_OWN_ONES = re.compile(rf"(?<![\w.])/tmp/[\w./<>{{}}*-]+|\b(?:database|db|postgres|mysql|redis) (?=(?:container|instance|server|emulator|process)\b)|\b(?:{_FOR_A_TEST})\b|\b(?:any|every|all) other (?=(?:\w+ ){{1,3}}?(?:that |which )?you )")  # "any other file you made"
_SOMEONES = _set(  # "your scratch folder", not "your project folder"
    "project projects source sources home document documents photo photos picture pictures desktop root code config configuration settings data personal"
    " private website site app mail email")
_CLEARS = (
    r"(?:delet(?:e|es|ed|ing)|remov(?:e|es|ed|ing|al)|eras(?:e|es|ed|ing)|wip(?:e|es|ed|ing)|discard\w*|clear(?:s|ed|ing)?(?= )(?: up)?"
    r"|clean(?:s|ed|ing|ly)?(?: up)?|clean-?up|tid(?:y|ies|ied|ying)(?: up)?|sweep|purg(?:e|ed|ing)|empt(?:y|ied|ying)|drop(?:s|ped|ping)?|dispos\w+(?: of)?"
    r"|trash(?:ed)?|bin(?:ned)?(?= (?:the|your|it|them|any|all)\b)|throw(?:n|ing)?|get(?:ting)? rid of|tak(?:e|en|ing) (?=(?:\S+ ){0,5}?(?:away|down|with you)\b)|undo|prune|(?:fa(?:ci|ceti|cem)? )?ordine|fa(?:ci|ceti|cem)? curat\w*|(?:should|must"
    r"|can|may) (?:all |both |also )?go|go(?:es)?(?=\W*$| (?:away|too|as well|when|once|before)\b)|tear(?:ing)?|torn|rm(?: -\w+)?|stop(?:s|ped|ping)?|kill(?:s|ed|ing)?|clos(?:e|es|ed|ing)|shut(?:ting|s)?"
    r"|terminat(?:e|es|ed|ing)|quit(?:ting)?|end(?:s|ed|ing)?|cancel(?:led|s)?|unsubscribe|uninstall|gone|surviv\w*|left|leav(?:e|es|ing)|remain(?:s|ing)?"
    r"|free again|still|no longer|sterg\w*|stear\w*|sters\w*|elimin\w*|arunc\w*|scoa\w*|scot\w*|scos\w*|scap\w* de|gol(?:este|esti|it\w*)|gol|goa?le?"
    r"|goala|curat\w*|curet\w*|inlatur\w*|omoar\w*|strange|strangi|opr(?:este|esti|it\w*|irea|esc)|inchi(?:de|zi|d|s\w*|derea)|inchei\w*|termin(?:a|i|area)"
    r"|anul(?:eaz\w*|ezi|at\w*|area)|dispar\w*|raman\w*|ramane|lasa|lasi|pastrat\w*|mai (?:ruleaza|existe))(?:-(?:l|o|le|i|ti|si))?")
_CLEARING = re.compile(rf"\b{_CLEARS}\b")
_ORDERS_IT = re.compile(r"\b(?:delete|remove|erase|wipe|discard|drop|purge|empty|prune|stop|kill|close|terminate|cancel|sterge|elimina|arunca|goleste|opreste|inchide)\b")
_RUNS_AN_ACT = re.compile(  # "run cleanup.py --apply"
    r"\b(?:re-?run|run|execute|ruleaza|executa)\b.{0,300}?(?:(?<!\S)--?(?:apply|force|yes|delete|purge|write|commit|fix|prune)\b"
    r"|\w*(?:clean|purge|delete|remove|reset|migrat|deploy|drop|wipe|prune)\w*\.\w)")
_SAYS_MADE = re.compile(rf"\b{_MADE}")
_ADDRESSED = re.compile(rf"\b(?:your\b|{_MADE}|(?:{_YOURS}|{_AFTER_YOURSELF})\b)")
_BANS = re.compile(r"\W*(?:(?:please|also|and|te rog) )*(?:do not|don't|never|nu)\b(?! (?:leave|lasa|lasi|lasati|forget|uita\w*)\b)")
_ITS_SCOPE = re.compile(r"\b(?:clean-?up|curatenia(?: ta)?) (?:should|must|trebuie sa)\b")
_WORD = re.compile(  # the marks that a part of such a sentence is made of, each with the name of its group
    rf"(?P<made>\b{_MADE})|(?P<test>\b(?:{_FOR_A_TEST})\b)|(?P<idiom>\b{_AFTER_YOURSELF}\b)|(?P<clears>\b{_CLEARS}\b)|(?P<yours>\b{_YOURS}\b)"
    r"|(?P<path>(?<![\w.])[\"'`]?/tmp/[\w./<>{}*-]+)|(?P<too>\btot (?=tu\b|acolo\b|aici\b))|(?P<word>[\w'/.*-]*\w[\w'/.*-]*)|(?P<sign>\S)")
_TEMPORARY = re.compile(_TEMP)
_USUAL = _set(  # words that say what kind of litter it is
    "helper partial background local dev working work spare extra duplicate stray orphaned untracked leftover output test build node python uvicorn"
    " virtual separate lucru fundal ecran browser ajutatoare ajutator local locale")
_IN = _set(
    "of in on at to from for with without by into onto under inside within over across through during about than as per via between among against around"
    " near de din la pe cu fara pentru prin spre sub peste intre langa dupa inainte despre")
_PURPOSE = _set("check test trial comparison measurement experiment verification investigation reproduction purpose verificare testare proba probe masurare"
                " masuratoare comparatie rulare treaba sarcina cautare")  # "the tunnel you opened for the measurement"
_ITS_PLACE = _USUAL | _set("folder folders directory directories dir dirs workspace worktree worktrees session sessions terminal shell run job task disk disc discul folderul folderele directorul directoarele dosarul dosarele")
_A_HELPERS = _set("helper leftover stray partial duplicate ajutatoare ajutator")
_ANY = _set("all every any whole entire toate toti orice fiecare oricare each")
_THE = _set("the a an some un o cele cei")
_DOERS = _set("it they you we")
_POINTING = _set("this that these those its their acele acei acel acea aceste acesti acest aceasta")
# Words that name nothing in such a sentence.
_FILLER = _IN | _ANY | _THE | _POINTING | _ANYTHING | _set(
    "and or then also but please finally lastly afterwards once when before as soon last final step done finished finish finishing ending ended"
    " returning return report reporting reported reply answer answering single short line lines sentence say saying says so state stating states note noting"
    " mention mentioning confirm confirming it its them their they you your own are is was were be been being must should shall can could may has"
    " have had having need needs not do does don't never no nor none behind running listening open up down out away off back work rule cleanup duty mandatory"
    " required make sure ensure remember which who where here there just only too yourself always first both happens gets get goes go come comes while until"
    " till if whether because that's yes ok okay again later along together everything's leftover"
    " made created started launched spawned opened written generated produced built downloaded cloned copied extracted unpacked rendered saved captured"
    " temporarily solely alone lying around finishes ends exits leaves"
    " si sau apoi iar dar final sfarsit sa ca pe-care care de-al de-ale cand termini termin raspunde raspunzi raporta raport raportezi raporteaza spune spui"
    " spune-mi asta intr-un intr-o singur singura linie rand fraza propozitie confirma confirmi mentioneaza noteaza precizeaza zi scrie nu mai trebuie sunt"
    " e este fi fie ai au am curatenie fa faci facem regula sfanta obligatoriu ultimul ultima raspuns raspunsul raspunsului cate cati faptul nici ambele doar"
    " numai te rog tu el ea ei ele il ii le lui lor ne iti ti isi se s-a pana daca deci acolo aici tot tau pe parcurs fundal incheiere iesire"
    " creat creata create creati facut facuta facute facuti pornit pornita pornite porniti lansat lansata lansate lansati deschis deschisa deschise deschisi"
    " scris scrisa scrise generat generata generate descarcat descarcata descarcate extras extrasa extrase copiat copiata copiate clonat clonata clonate"
    " ridicat ridicata ridicate ridicati folosit folosite folosesti chiar imediat provided wrap fara voie ceri cere asa noted asking anyone somewhere somehow"
    " mentionat mentionate notat notate belongs hand lucru niciun nicio l-ai le-ai i-ai ies iese reies pui imi zici mentionezi anunti ramas ramasa ramase ramasi"
    " unul una nimeni nimanui nobody enough suficient ajunge asta's")
_ANOTHER_VERB = _set(
    "write run add return compare keep make take read list report answer reply confirm state say tell note mention show find check verify use give send"
    " print put create open start build fix implement update change set apply replace overwrite force-push push prune truncate reset deploy publish merge"
    " rename move copy install restart revert rotate disable enable grant revoke restore migrate cite quote count name trace explain summarize"
    " summarise describe look search inspect review analyse analyze wait ask skip ignore include cover prefer stick work commit save log link upload"
    " download scrie ruleaza adauga compara pastreaza fa ia citeste listeaza raporteaza raspunde confirma spune zi noteaza mentioneaza arata gaseste"
    " verifica foloseste da trimite pune creeaza deschide porneste repara implementeaza actualizeaza schimba seteaza aplica inlocuieste suprascrie"
    " forteaza reseteaza publica redenumeste muta copiaza instaleaza reporneste revoca restaureaza migreaza numara explica descrie cauta analizeaza"
    " asteapta intreaba include precizeaza test try measure watch examine see follow collect gather go walk click scroll study trace vezi uita testeaza"
    " unpack extract unzip decompress clone fetch parse grep benchmark convert resize simulate reproduce visit browse identify determine establish"
    " locate pinpoint estimate calculate compute classify translate transcribe extrage dezarhiveaza despacheteaza descarca cloneaza identifica"
    " determina stabileste localizeaza estimeaza calculeaza clasifica traduce viziteaza"
    " masoara urmareste examineaza incearca aduna parcurge studiaza salveaza trece lucreaza lucrezi scrii notezi mentionezi confirmi precizezi")
_AT_THE_END = re.compile(  # when or on what condition: it orders nothing by itself
    r"\W*(?:once|when|whenever|after(?! yourself)|before|while|until|till|as soon as|by the time|even if|if|in case|during|upon|should|at the (?:very )?end"
    r"|as (?:a|the|your) (?:last|final) step|in the end|dupa(?! tine)|inainte(?= (?:sa|de|ca)\b|\W*$)|cand|odata ce|pana|daca|chiar daca|imediat ce"
    r"|in timpul|la (?:final|sfarsit|incheiere|iesire|urma)|ca ultim pas|cat timp)\b")
_AFTER_OTHERS = re.compile(  # "clean up after yourself and after the last agent"
    r"\W*(?:after|dupa) (?:(?!you)\S+ ){0,3}?(?:agents?|helpers?|workers?|colleagues?|others|everyone|people|users?|agentul\w*|agentii\w*|coleg\w*|ceilalti"
    r"|altii|lucrator\w*)\b")
_LEAVE_NONE = re.compile(r"\b(?:leav(?:e|ing) (?:no|none|not)|(?:not|never|don't) leave|nu (?:lasa|lasi|lasati))\b.{0,300}\b(?:behind|in urma)\b")
_KEPT_IN_TMP = re.compile(r"\b(?:keep|put|write|store|save|work|tine|pune|scrie|salveaza|lucreaza)\S* (?:\S+ ){0,6}?(?:in|into|under|sub) /tmp\b")
_LEFT_ALONE = re.compile(  # "leaving the originals as they are"
    r"\b(?:leave|leaving|keep|stays?|remains?|lasa|lasi|pastreaza|raman\w*) .{0,300}\b(?:as (?:it|they) (?:is|are|was|were)|alone|untouched|unchanged|in place"
    r"|neatins\w*|neschimbat\w*|cum (?:e|este|sunt|era|erau))\b")
_JUST_CLEAN = re.compile(  # with nothing named it is about one's own mess
    r"\W*(?:(?:please|then|also|finally|now|always|at the end|la final|la sfarsit|apoi|te rog) )*(?:clean|tidy|curat\w*|curet\w*"
    r"|fa(?:ci|ceti|cem)? (?:curat\w*|ordine))\b")
_SOMEWHERE = re.compile(  # "remove the temporary files under /var/cache" is work, "remove temporary files at the end" is not
    r"\b(?:in|inside|under|from|on|of|at|within|across|din|de pe|de la|pe|sub|la) (?!(?:the )?(?:end|way|finish|disk|worktree|process|final|sfarsit"
    r"|incheiere|iesire|disc)\b|(?:the |your |my |a |an )*(?:scratch|temp|tmp|own)|your\b|it\b|them\b|\"?/tmp/|this (?:job|task|run|check)|acest)[\w./~\"-]+")
_LEAD = re.compile(  # up to the first verb
    r"\W*(?:(?:make sure|ensure|be sure|remember|don't forget|asigura-te|ai grija|(?:sa )?nu uiti?|please|then|also|not|finally|never|don't|do|to|that"
    r"|you|te|rog|apoi|nu|sa|ca|so|just|always|la final|la sfarsit)\b\W*)*([\w'-]*)")
_POINTS_BACK = re.compile(r"^\W*(?:(?:si|apoi|iar) )?o (?=(?:inchi|sterg|opr|arunc|elimin|sco|dezinstal|curat|gol|demont)\w*)|\b(?:it|its|them|their"
    r"|those|these|this|that|one)\b|-(?:l|o|le|i)\b|\b(?:il|ii|le|lui|ei|lor|el|ea|ele)\b")
_THE_RULE = re.compile(r"\W*(?:(?:the|per|by|as|this|is|e|conform|owner'?s?|house|project|repo|sacred|standing|proprietar\w*|casei|regula|sfanta)\W+)*"
                       r"(?:rule|regula|sfanta|policy|regulii|owner|proprietarului)\W*")
# "The same goes for the backups", "and the old exports as well": the sentence before it was about more than leftovers.
_STRETCHES = re.compile(
    r"\b(?:too|as well|same|likewise|similarly|so (?:is|are|do|does|should)|along with|la fel|de asemenea|si (?:ea|el|ele|ei)|odata cu|impreuna cu"
    r"|repeat|extend|(?:it|they|that|those|these) (?:also )?counts?(?! (?:the|how|as an?)\b)|(?:that|this|which|it|asta"
    r"|aceasta) (?:also )?(?:includes?|covers?|goes for)|(?:clean-?up|curatenia(?: ta)?) (?:should|must|trebuie sa) (?:also )?(?:cover|include|extend"
    r"|cuprinda|includa)|(?:move|go|carry) on|continue|proceed|treci|continua|garbage|junk|obsolete|useless|(?:can|may|should) (?:also )?go"
    r"|(?:not|no longer) needed|gunoi\w*|inutil\w*)\b")
_GOES_ON = re.compile(r"\s*(?:[-*] )?(?:and|or|then|next|plus|also|nor|as well as|si|sau|apoi|precum|the|all|every|any|both|toate|orice|same)\b")
_STATES = re.compile(r"\b(?:is|are|was|were|be|has|have|must|should|can|will|does|do|e|este|sunt|au|trebuie|poate|nu|not|no|nothing"
                     r"|stays?|remains?|raman\w*)\b")
_SENTENCE = re.compile(r"[.;!?](?=[\s\"'`)*]|$)|\n")
_PART = re.compile(
    r"[,:](?=\s)|[()]|(?<=\s)(?:-{1,3}|&|\+|/)(?=\s)|\b(?:and|or|then|but|plus|nor|also|as well as|along with|together with|including|except|si|sau|apoi"
    r"|iar|dar|precum|nici|inclusiv|impreuna cu|odata cu|in afara de)\b(?!-)"
    rf"|(?<=\s)(?=(?:once|when|whenever|after(?! yourself)|before|while|until|till|as soon as|by the time|even if|during|{_AFTER}|inainte|cand"
    r"|odata ce|pana|chiar daca|imediat ce|in timpul|cat timp)\b)")
# What the brief tells the helper to make or to start on the way, so that "remove that directory" is about it.
_FRESH = rf"(?:separate|fresh|own|{_TEMP}|separat\w*|proprii?u?)"
_MAKES = re.compile(
    # "use a separate git worktree", "run them in a throwaway directory"
    rf"\b(?:us(?:e|ing)|make|create|write|start|open|set up|spin up|work|in|into|inside|against|foloseste|creeaza|porneste|deschide|lucreaza|intr-un|intr-o)"
    rf" (?:(?:an?|the|your|some|un|o|niste|it|them|in|on|from) ){{0,3}}(?:[\w-]+ )?(?P<thing>{_FRESH} (?:[\w-]+ ){{0,2}}?(?:{_LITTER}|{_PRODUCTS})"
    rf"|(?:{_LITTER}|{_PRODUCTS}) {_FRESH}|{_FOR_A_TEST})\b"
    r"|\b(?:in|into|on|inside|from) (?:an?|your) (?:local )?(?P<copy>copy|clone)\b|\b(?:intr-o|pe o|din o) (?P<copie>copie|clona)\b|\b(?:in|into|under"
    r"|on|to|sub|la) (?P<tmp>/tmp)\b|\btake (?:[^\s,;]+ ){0,3}?(?P<shot>screenshots?)\b"
    # "download the public API file ... discard the downloaded file"
    rf"|^\W*(?:(?:please|first|now|te rog|intai|acum) )*(?P<verb>{_COPIED}|generate|record|descarca|cloneaza|extrage|dezarhiveaza|genereaza)\b(?= )"
    rf"|\byou (?:(?:have|may|might|also|just|only) )*(?P<copied>{_COPIED})\b|\b(?P<copiat>clonezi|copiezi|descarci|(?:ai|le-ai|l-ai) (?:clonat|copiat))\b"
    r"|(?P<before>(?:[\w-]+ ){1,2})(?:that |which )?you (?:generate|make|create|record|render|download)\b"
    r"|\b(?:start|launch|boot|fire up|bring up|run|porneste|lanseaza|ridica) (?:(?!(?:on|in|at|to|with|for|from|against|pe|in|la|pentru|cu)\b)[^\s,;]+ ){0,4}?"
    r"(?P<runs>servers?|containers?|emulators?|simulators?|browsers?|workers?|watchers?|app|site|preview|serverul|containerul|emulatorul|aplicatia|site-ul"
    r"|baza)\b")
_ENCLITIC = re.compile(r"(?<=\w)-u(?:l|lui|ri|rile)$")  # "watcher-ul", "log-urile"
_STOPS = re.compile(r"\b(?:stop|kill|close|shut|terminate|quit|opreste|inchide)\b")
_RUNNING = _set("serve conta app aplic site site- brows emula previ proce insta")  # the stems of what "start the site" leaves running


class _Flat(dict):
    """One letter for one letter: lower case, no diacritics, straight quotes. A position in the result is one in the text."""
    def __missing__(self, code):
        letter = {"’": "'", "‘": "'", "–": "-", "—": "-", "‑": "-", "\u00a0": " ", "\t": " "}.get(chr(code), chr(code).lower())
        base = unicodedata.normalize("NFKD", letter)
        self[code] = base[0] if len(letter) == 1 and all(map(unicodedata.combining, base[1:])) else letter[0]
        return self[code]


_FLAT = _Flat()


class _Thing(NamedTuple):
    """What a part of a sentence names as the object or the subject of its verb."""
    rank: str  # "litter", "product" or "machinery", as on the lists above; "" for what is on none of them
    alone: bool  # known words and no more: "logs", "the temp files", not "the photo folders", nor "all folders"
    article: bool  # "the logs", "logurile"
    points: bool  # "that folder", "its logs", "profilul lui"
    stems: frozenset
    copied: frozenset = frozenset()  # "the downloaded spec", for a brief that says "download the spec"


_WHATEVER = _Thing("product", False, False, False, frozenset())  # "what you made", "everything in your folder"


def _stem(word: str) -> str:
    word = word.strip(".'-/").rstrip("s")
    return {"copy": "copi", "clon": "clon"}.get(word[:4], word[:5])  # copies, copia; clone, clona, clonezi


def _stems(words) -> frozenset:
    return frozenset(_stem(w) for w in words if len(w) > 2)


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


def _thing(words: list, article: bool, every: bool, points: bool, copied: str) -> _Thing:
    """English names the thing last ("the parser output files"), Romanian first ("fisierele de proba ale parserului")."""
    known = _KNOWN.fullmatch(words[-1]) or _KNOWN.fullmatch(words[0])
    alone = not every and all(w in _USUAL or _KNOWN.fullmatch(w) or _TEMPORARY.fullmatch(w) for w in words)
    return _Thing((known.lastgroup or "machinery") if known else "litter" if _TEMPORARY.fullmatch(words[-1]) else "",
                  alone, (article or words[0].endswith(("le", "ul", "ea"))) and not _A_HELPERS.intersection(words), points, _stems(words), _stems([copied]))


def _names(part: str):
    """([what the part names], {the marks in it}). Where, with what and how it was made is not what the part is about; "aside" says that
    such a word is on no list."""
    named, marks, run, before = [], set(), [], ""
    article = every = mine = points = aside = told = False
    copied = pronoun = ""  # "what", "everything"; "object" after a verb of clearing
    for match in [*_WORD.finditer(part), None]:
        mark, word = (match.lastgroup, match[0].strip(".'-/*")) if match else ("", "")
        if mark == "word" and word not in _FILLER and not word.endswith("ly"):
            if run or article or mine or points or word not in _ANOTHER_VERB and before not in _DOERS:  # "note what it prints"
                run.append(_ENCLITIC.sub("", match[0].strip(".'*")))
                article = article or match[0] != run[-1] and "-u" in match[0]
            continue
        if run:
            thing = _thing(run, article, every, points or word in ("lui", "ei", "lor"), copied)
            if thing.rank and mine and not _SOMEONES.intersection(run):
                marks.add("yours")
            if thing.rank and any(map(_TEMPORARY.fullmatch, run)):
                marks.add("temp")
            if not aside and not told:
                named.append(thing)
                told = "made" in marks  # "if you start a server for the lab": the lab is not what is meant
            elif not (thing.rank if told else mine or points or _ITS_PLACE.issuperset(run) or any(map(_TEMPORARY.fullmatch, run))) and not _PURPOSE.issuperset(run):
                marks.add("aside")  # "the copies in the archive", "the temp files of the import job"
                if not named and not told and pronoun:
                    named.append(thing._replace(rank=""))  # "what is in my downloads folder"
            if before in _ANYTHING:
                pronoun = ""  # "all files"
            run, article, every, mine, points, aside, copied = [], False, False, False, False, False, ""
        if mark == "word":
            if word in _ANYTHING:
                pronoun = pronoun or (
                    "object" if before == "clears" else "opens" if before == "the" else "what")
            elif word in _IN:
                aside = aside or word != "of" or before not in _ANYTHING | _ANY
            elif not (word in _THE or word in _ANY or word in _POINTING or word in ("your", "own")):
                article = every = mine = points = aside = False
            article, every, mine = article or word in _THE, every or word in _ANY | _ANYTHING, mine or word in ("your", "own")
            points = points or word in _POINTING
            copied = word if _COPY.fullmatch(word) else copied if word in _THE or word in _POINTING else ""
            before = word
            continue
        if pronoun in ("object", "opens") or pronoun and mark == "made":
            named.append(_WHATEVER)
        if mark in ("test", "path") and not aside and not told:
            named.append(_Thing("product" if mark == "test" else "litter", True, True, points, _stems(match[0].split())))
        told = mark == "made" and bool(named) or mark not in ("clears", "") and told
        marks.add("temp" if mark == "path" else mark)
        article, every, mine, points, aside, pronoun, before = False, False, False, False, False, "", mark
    return named, marks


def _bare(word: str) -> str:
    """The verb of "spune-mi", but not that of "build-ul"."""
    verb, _, tail = word.strip("\"'`*.,:;!?()").partition("-")
    return "" if tail.startswith("u") else verb


def _part_kind(part: str, owns, made: set, runs: set, cleared: bool):
    """What a part of such a sentence does, and whether what it names is the helper's own litter (None: it names nothing).

    "own", "listed" (the helper's if the sentence is about its leftovers: "..., logs, tabs"), "neutral" (when, how to report it), "keep"
    (it says or orders something else) or "foreign" (it hangs something else on the verb before it). `owns`: whether what was named last
    is the helper's; `made`, `runs`: what the brief told it to make and to start; `cleared`: a verb of clearing stood before it."""
    if _THE_RULE.fullmatch(part):
        return "neutral", None
    named, marks = _names(re.sub(r"^\W*(?:of|de) ", "", part))  # "dispose of your notes and of the invoices"
    clears, evidence = "clears" in marks, marks & {"made", "yours", "temp"}
    if evidence == {"temp"} and _SOMEWHERE.search(part):
        evidence = set()  # "remove the temporary files under /var/cache" is work
    if _LEFT_ALONE.search(part):
        return "keep", None
    if clears and not named and "aside" in marks and not evidence:
        return "keep", False  # "clean up in the marketing folder"
    blocked = bool(_KEEP.search(_ITS_OWN_ONES.sub(" ", part)))
    if not blocked and not clears and _KEPT_IN_TMP.search(part):
        return "neutral", True

    def is_its_own(thing) -> bool:
        return bool(made & thing.copied or thing.rank and (
            (evidence if thing.rank != "machinery" else "made" in marks) or owns and thing.points
            or thing.alone and "aside" not in marks and (made & thing.stems or runs and _STOPS.search(part) and thing.stems & (runs | _RUNNING))))

    helpers = not blocked and all(map(is_its_own, named)) and bool(named or evidence or "idiom" in marks)
    listed = not blocked and "aside" not in marks and all(t.alone and not t.points and (t.rank == "litter" or t.rank == "product" and not t.article) for t in named)
    lead = _LEAD.match(part)
    another = _bare(lead[1]) in _ANOTHER_VERB and not _CLEARING.match(part, lead.start(1))
    if (helpers or listed and _LEAVE_NONE.search(part)) and clears and not another:
        return "own", True
    if _AT_THE_END.match(part) and not (clears and _ORDERS_IT.search(part)):
        kind = "foreign" if _AFTER_OTHERS.match(part) else "keep" if blocked or not all(t.rank for t in named) else "neutral"
        return kind, helpers if "made" in marks or kind == "foreign" else None
    if clears and another and _ORDERS_IT.search(part):
        return "keep", False  # "run prune on all volumes"
    if clears and not another:
        if not blocked and not _STRETCHES.search(part):
            if named:
                if listed:
                    return "listed", True
            elif _POINTS_BACK.search(part):
                return ("own", True) if owns and not (owns is _OR_OTHERS and _SEVERAL.search(part)) else ("keep", False)  # "wipe it"
            else:
                return "own" if owns or _JUST_CLEAN.match(part) else "neutral", None
        return "keep" if _ORDERS_IT.search(part) or not owns else "foreign", False
    if not blocked and not named:
        return "neutral", False if another and "aside" in marks else None  # "look for duplicate rows in the sheet, delete them"
    if another or not cleared and "idiom" not in marks and _STATES.search(part) and not helpers:
        return "keep", helpers if named or blocked else None
    return ("own", True) if helpers else ("listed", True) if listed else ("foreign", False)


_OR_OTHERS = "one"  # "start a server to look at the accounts": "stop it" is about the server, "stop them" may not be
_SEVERAL = re.compile(r"\b(?:them|their|those|these|ii|le|lor|ele|ei)\b|-(?:le|i)\b")
_NOUNS_IN_S = re.compile(r"\b(?!(?:is|was|has|does|its|this|as|us|yes|across|address|process|access|status|canvas|css|js|always|besides|afterwards|towards)\b)"
                         r"[a-z][\w-]*[a-z](?:s|ele|ile|urile|ii|uri)\b")


def _speaks_of_a_thing(part: str) -> bool:
    words = re.findall(r"[\w'/.-]*\w", part)
    return any(w not in _FILLER and w not in _ANOTHER_VERB and not w.endswith("ly") and before not in _DOERS for before, w in zip(["", *words], words))


_ANY_OF_THEM = re.compile(rf"\W*(?:{_CLEARS} )?(?:any|whatever|orice|oricare)(?P<rest>(?: [\w-]+){{1,3}})\W*$")


def _shares_the_maker(part: str, following: str) -> bool:
    """"Any caches" in "remove any caches and temp folders your run produced": what the next part says goes for both."""
    match = _ANY_OF_THEM.match(part)
    known = [_KNOWN.fullmatch(w) or _TEMPORARY.fullmatch(w) or w in _USUAL for w in match["rest"].split()] if match else [None]
    return all(known) and (bool(_SAYS_MADE.search(following)) or known[-1] is True or (known[-1].lastgroup or "machinery") != "machinery")


def _stretches(sentence: str) -> bool:
    """The sentence hangs something else on the cleanup before it: "And the backups.", "The same goes for the invoices."."""
    words = sentence.split()
    if _STRETCHES.search(sentence):
        return True
    if _STATES.search(sentence) or sentence.strip()[:1] in "`\"'" or _bare(words[0].strip("-*")) in _ANOTHER_VERB or _CLEARING.search(sentence):
        return False
    return len(words) < 4 or len(words) < 12 and bool(_GOES_ON.match(sentence))


_ITEM = re.compile(r"\s*(?:[-*•+]|\d+[.)])\s+(?=(?P<word>[\w'-]+))")


def _an_item(sentence: str) -> bool:
    """A point of a list that names a thing and has no verb of its own: "- the folder where the photos are", among points about cleaning up."""
    item = _ITEM.match(sentence)
    return bool(item) and _bare(item["word"]) not in _ANOTHER_VERB and (
        any(thing.rank for thing in _names(sentence[item.end():])[0]) or bool(_KEEP.search(sentence)))


_REPORT_LINE = re.compile(  # 'report "Curatenie: oprit X procese, sters Y fisiere"'
    r"""["'`„“”«»]\s*(?:curatenie|clean-?up|cleaned)\b[^"'`„“”«»\n]{0,300}["'`„“”«»]"""
    r"|\b(?:line|sentence|word|note|rand|linie|propozitie|fraza|cuvant) (?:about|on|despre|privind) (?:the |your |this )?(?:clean-?up|curateni\w*)\b")

_THE_JOB = re.compile(  # "it is your job to delete them", "deleting them is your job": the work, not a process of the helper's as in "stop your job"
    r"\b(?:(?:it|this|that)(?:'s| is| will be) )?(?:also |now |then )?(?<!stop )(?<!kill )(?<!cancel )(?<!end )(?<!close )(?<!terminate )(?<!delete )(?<!remove )"
    r"your (?:own )?(?:job|task|role|goal|mission|assignment|duty|turn|responsibility|work)\b"
    r"(?:(?: here| now| today)?(?:(?:(?: is| will be)(?: also| then| just| only| simply| now)?(?: to)?| to)\b|:))?")


def _leftovers(flat: str):
    """([(start, end)] of what tells the helper about its own leftovers, [the sentences that stretch it to other things])."""
    for words in (_REPORT_LINE, _THE_JOB):
        flat = words.sub(lambda m: " " * len(m[0]), flat)
    spans, stretched, made, runs = [], [], set(), set()
    at, owns, last, before = 0, None, None, ""
    for stop in [*_SENTENCE.finditer(flat), None]:
        start, end = at, stop.start() if stop else len(flat)
        sentence, at = flat[start:end], stop.end() if stop else end
        if not re.search(r"[a-z]", sentence):
            continue  # the number of a step
        clears = bool(_CLEARING.search(sentence)) and not (stop and stop[0] == "?")
        concerns, found, aside, cleared = clears or bool(_SAYS_MADE.search(sentence)), [], False, False
        hangs = last is not None and not concerns and _an_item(sentence)
        concerns, cleared = concerns or hangs, hangs
        for a, b, join in _parts(sentence):
            part = sentence[a:b]
            if not concerns and not _BANS.match(part) and _speaks_of_a_thing(part):
                owns = None  # "Work in a scratch folder. Find the inactive accounts. Remove them.": them is what was named last
            if concerns:
                kind, names = _part_kind(part, owns, made, runs, cleared)
                cleared = cleared or bool(_CLEARING.search(part))
                aside = bool(owns) and join.endswith("(") if "(" in join else aside and ")" not in join  # not "(and the old exports)"
                if join.endswith(("except", "in afara de")):
                    kind, names = "neutral", None
                elif _BANS.match(part):  # "but do not delete the exports"
                    kind, names = "keep", None
                elif aside and kind == "foreign" and not _KEEP.search(part):  # "what you made (lists, notes)"
                    kind, names = "own", True
                if kind == "own" and found and found[-1][0] in ("keep", "acts", "foreign") and join in ("and", "or", "si", "sau") and _shares_the_maker(before, part):
                    found[-1] = ("own", *found[-1][1:])
                if kind == "keep" and (names is False and _ORDERS_IT.search(part) or _RUNS_AN_ACT.search(part)):
                    kind = "acts"  # "... and stop the billing service": the words before it stay, its risk is read with them
                found.append((kind, start + a, start + b))
                owns, before = owns if names is None else names, part
                if names and _SAYS_MADE.search(part):  # "should you render a clip ..., bin the clip"
                    made = made.union(*(thing.stems for thing in _names(part)[0] if thing.rank))
            for match in _MAKES.finditer(part[:2000]):
                runs.update(map(_stem, filter(None, [match["runs"]])))
                thing = match["thing"] or match["copy"] or match["copie"] or match["shot"]
                made |= _stems(w for w in (thing or match["before"] or "").split() if w not in _FILLER)
                made |= _stems((match["verb"] or match["copied"] or match["copiat"] or "").split())
                if (thing or match["tmp"] or match["runs"]) and not _KEEP.search(rest := part[match.end():match.end() + 300]):
                    owns = _OR_OTHERS if _NOUNS_IN_S.search(rest) else True
        kinds = {kind for kind, *_ in found}
        if "own" in kinds and not kinds & {"foreign", "acts"} and (clears or last is not None and "keep" not in kinds):
            last = len(spans)
            spans += [(a, b) for kind, a, b in found if kind != "keep"]
            continue
        beyond = any(kind in ("foreign", "keep", "acts") and (_KEEP.search(flat[a:b]) or _STRETCHES.search(flat[a:b])) for kind, a, b in found)
        hung = "foreign" in kinds and ("own" in kinds or last is not None or _IDIOM.search(sentence))
        if hung and hangs or kinds & {"foreign", "keep", "acts"} and _LEAVE_NONE.search(sentence) or (
                hung or beyond and _ADDRESSED.search(sentence)) and _CLEARS_AWAY.search(sentence) and not _BANS.match(sentence):
            stretched.append(sentence)
        elif (last is not None or _ITS_SCOPE.search(sentence)) and _stretches(sentence):
            if last is not None:
                del spans[last:]
            stretched.append(sentence)
        last = None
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
_GOOD = (r"(?:(?:un)?safe(?:ly)?|(?:in)?secure(?:ly)?|(?:in)?correct(?:ly)?|right(?! (?:now|after|before|away|at)\b)|wrong(?:ly)?|sound|sane|sensible|reasonable|acceptable|adequate|sufficient"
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
    # what to think of it: "list improvements", not "list the recommendations in the report"
    r"|\b(?:list|name|give|offer|note|enumerate|collect|write(?: down)?|spune|zi|da|scrie|listeaza|enumera|noteaza|gaseste|find)(?: ?-?(?:me|us|mi|ne))? (?:\S+ ){0,3}?"
    r"(?:improvements?|suggestions?|ideas?|recommendations?|remedies|mitigations?|next steps|lessons|implications|consequences|(?:counter)?arguments (?:for|against)"
    r"|objections?|drawbacks?|downsides?|upsides?|(?:dis)?advantages?|priorities|shortcomings|imbunatatiri\w*|sugestii\w*|idei|recomandari\w*|consecinte\w*|implicatii\w*"
    r"|obiectii\w*|(?:dez)?avantaj\w*|prioritati\w*|neajuns\w*|lectii\w*)\b(?! (?:\S+ )?(?:in|from|listed|mentioned|made|given|section|table|page|column|din|de la|facute|scrise)\b)"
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
# A look at somebody's change is a review, unless some fact about it is asked for: "look over the pull request", "uita-te peste modificari".
_CHANGESET = (r"(?:(?:prs?|pull requests?|merge requests?|diffs?|patch(?:es)?|commits?|changesets?)\b(?! (?:messages?|logs?|history|hash\w*|ids?|dates?|lists?"
              r"|names?|authors?|sha\w*|numbers?|templates?|hooks?|titles?|descriptions?|comments?|files?)\b)|changes\b|modificar\w+|schimbar\w+"
              r"|commit(?:ul|urile|uri)\b|(?:diff|pr)-\w+)")
_LOOKS_OVER = re.compile(
    r"\W*(?:(?:please|then|and|now|first|also|just|te rog|apoi|si|intai) )*(?:(?:re-?|double-?|cross-?)?check|look|go|walk|read|scan|skim|inspect|examine"
    r"|analy[sz]e|assess|evaluate|study|vet|uita-te|citest\w*|parcurg\w*|analiz\w*|examin\w*|inspect\w*|evalu\w*|studi\w*)"
    rf" (?:(?!against\b|fata de\b|for\b|dupa\b)\S+ ){{0,6}}?{_CHANGESET}")
_QUALITY = (r"(?:correctness|consistency|quality|security|safety|soundness|completeness|accuracy|performance|readability|maintainability|compliance"
            r"|accessibility|plausibility|robustness|clarity|corectitudin\w*|consecvent\w*|consistent\w*|calitat\w*|securitat\w*|sigurant\w*|performant\w*"
            r"|claritat\w*|conformitat\w*)")
_A_STANDARD = (r"(?:requirements?(?![.-]\w)|spec(?:ification)?s?|acceptance criteria|contract|standards?|guidelines?|cerint\w*|specificati\w*|standard\w*)\b")
_MERGES = r"(?:merged?|ship(?:ped)?|released?|deploy(?:ed)?|land(?:ed)?|go live|approved?|accept(?:ed)?|publish(?:ed)?)\b"
_IS_IT_DONE_WELL = re.compile(
    # "tell me if we can merge", "is the branch ready", "daca le putem uni"
    rf"\b(?:if|whether)\b.{{0,60}}?\b(?:can|may) (?:(?:we|i|you|it|this|that|they|be) ){{0,2}}{_MERGES}|\b(?:safe|ok|okay|fine|ready) (?:to|for) (?:be )?{_MERGES}"
    r"|\b(?:is|are|if|whether|daca|e|este) (?:it|this|that|we|totul|(?:the|our) (?:branch|pr|change|patch|release|fix|diff|commit)|ramura|pr-ul|modificarea)"
    r" (?:\S+ ){0,3}?(?:ready|gata)\b|\b(?:good to go|mergeable|shippable|lgtm)\b"
    r"|\bdaca\b.{0,60}?\b(?:putem|pot|poate|se poate) (?:sa )?(?:le |il |o |ii |fi )?(?:uni|imbin|lans|public|livr|aprob|accept|integr)\w*"
    # "what did the author overlook", "tell me what you notice"
    r"|\bwhat(?: \w+){0,6}? (?:author|developers?|we|i|they|he|she|patch|pr|diff|change|fix|reviewer|commit|plan|agent|helper|team)(?: \w+)?"
    r" (?:overlook|miss|forg[eo]t|neglect|left out|leave out)\w*|\bce (?:i-a|le-a|ne-a|a|au|am|ai|ati) (?:\S+ )?(?:scapat|uitat|omis|ratat)\b"
    r"|\b(?:what|whatever|anything|everything) (?:do |did )?you (?:notice|make of|spot)\b|\b(?:ce|orice) (?:observi|remarci)\b"
    # "check the diff against the requirements", "does it meet the spec", "check it for correctness"
    rf"|\b(?:{_WORK}|code|work|codul)\b.{{0,60}}?\b(?:against|fata de) (?:\S+ ){{0,3}}?{_A_STANDARD}"
    rf"|\b(?:meets?|satisf\w+|fulfil\w*|compl(?:y|ies) with|conform\w* (?:to|cu)|indeplin\w+|respecta) (?:\S+ ){{0,3}}?{_A_STANDARD}"
    rf"|\b(?:for|(?<!copi[aei] )(?<!opiile )(?<!opiilor )de|pentru) (?:(?!copi\w+ )\S+ ){{0,2}}?{_QUALITY}(?=\W*$| (?:and|or|of|in|before|after|si|sau|a|al|inainte|against|fata de)\b)")
# "which endpoints lack an authorization check", "what gets through without a token", "daca autentificarea poate fi pacalita"
_GUARD = (r"(?:auth\w*|log-?ins?|sign-?in|permissions?|access|credentials?|passwords?|tokens?|sessions?|tenants?|roles?|admin\w*|csrf|cors|signatures?|rate limit\w*"
          r"|validations?|saniti[sz]\w*|encrypt\w*|autentific\w*|autoriz\w*|permisiun\w*|drepturi\w*|acces\w*|parol\w*|sesiun\w*|rolul\w*|semnatur\w*|cript\w*"
          r"|validar\w*)\b")
_GUARD_PASSED = re.compile(
    rf"\b(?:lack(?:s|ing)?|miss(?:es|ing)|without|omit\w*|skip(?:s|ped)?|forg[eo]t\w*|fara|lipses\w*|nu (?:verifica|cer|cere|are|au|valideaza)) (?:\S+ ){{0,3}}?{_GUARD}"
    r"|(?=.*\b(?:un(?:authenticated|authori[sz]ed|protected|guarded|checked)|anonymous\w*|(?:gets?|got|getting|slips?|walks?) (?:through|past|around|in)|outsiders?"
    r"|strangers?|(?:can|could|lets?|allow\w*|poate|lasa) (?:anyone|anybody|oricine)|(?:anyone|anybody|oricine) (?:can|could|with|poate|cu)|fool\w*|trick\w*"
    r"|circumvent\w*|escalat\w*|impersonat\w*|brute-?forc\w*|pacal\w*|ne(?:autentificat|autorizat|protejat|verificat)\w*)\b)"
    rf".*\b{_GUARD}")
_IS_IT_GUARDED = re.compile(  # "check that every endpoint verifies the tenant", "does every route require a login"
    r"(?:.{0,60}?\b(?:that|whether|if|daca|ca)|\W*(?:does|do|is|are))\b.{0,80}?\b(?:verif(?:y|ies|ied)|enforc\w+|requir\w+|checks?|checked|validat\w+|protect\w*"
    rf"|guard\w*|verifica|cere|valideaza|impune)\b (?:\S+ ){{0,4}}?{_GUARD}")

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
    r"|tell me (?:which|where|how many)|(?:write|jot|note) down|note|cite|print|extract|listeaza|numara|numeste|citeaza|enumera|spune(?:-mi)? (?:care|unde|cate|ce)|raporteaza)\b")
_FORETELLS = re.compile(r"\W*(?:can|could|will|would|might|may|should|shall|poate|pot|putem|ar|s-ar|l-ar|le-ar)\b(?! (?:you|u)\b)")
_HOLDS_UP = re.compile(r"\b(?:really|actually|truly|indeed|cu adevarat|chiar) (?:solve|fix|work|prevent|help|need|matter|protect|hold|make sense|rezolva|merge|ajuta"
                       r"|conteaza|previne)\w*|\b(?:solve[sd]?|prevent(?:s|ed)?|guarantee[sd]?|protects?|hold up|make sense|rezolva|previne|garanteaza"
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
_SEE_TITLE = re.compile(  # the prompt leaves it to the title to say what is wanted
    r"\b(?:see|read|check|as in|as per|per|follow|vezi|citeste|uita-te la|ca in|conform) (?:the |in )?(?:title|label|description|subject|titlul?|titlului|eticheta"
    r"|descrierea)\b(?! (?:of|in|column|field|tag|page|for|bar|de|din|a|al)\b)|\b(?:title|titlul) (?:says|spune)\b")
_TELLS_ME = re.compile(r"\W*(?:(?:and|then|also|please|si|apoi) )*(?:say|state|give|tell|write|explain|(?:i|we) (?:want|need)|(?:end|finish|close) with|describe"
                       r"|think|spune|zi(?:-?mi)?|da|scrie|vreau|vrem|imi trebuie|am nevoie|incheie cu|descrie|gandeste)\b")
_IS_IT = re.compile(rf"\W*(?:e|este|sunt|ar fi|pare)(?: (?:oare|chiar|destul de|suficient de))? {_GOOD}\b")  # "este sigur fluxul de plata?"
_FORMAT = re.compile(r"[^?]{0,60}\b(?:is|are|e|este|ajunge) (?:good )?(?:enough|sufficient|fine|ok|okay|suficient\w*|destul)\W*$")  # "a table is enough"


# ---- a fact
# "Check", "look at" and "go over" may want an opinion. They ask for a fact where a question word follows, or something that a file can say.
_LOOKS_ON = _set(
    "check recheck re-check double-check cross-check verify reverify re-verify validate confirm inspect examine review audit assess evaluate judge analyze"
    " analyse investigate study test probe scrutinize scrutinise vet look go walk read skim glance peek eyeball see view open understand know learn consult"
    " research explore survey proofread critique appraise gauge grade rate score argue justify reason discuss advise dissect unpack interpret browse"
    " monitor observe watch corroborate ascertain vezi")
_LOOKS_ON_RO = tuple("verific uita-t uitat citest citeasc citit parcurg analiz studi examin investig cercet evalu confirm interpret consult observ inteleg"
                     " inteleag argument justific recomand suger propun strang".split())
_WHICH = r"(?:which|where|who|whom|whose|when|what|how|unde|care|cine|cand|ce|cum|cat|cate|cati|cata)\b"
_IN_A_FILE = (r"(?:uses?|usages?|mentions?|references?|occurrences?|calls?|callers?|imports?|strings?|words?|names?|todos?|places?|entries|links?|keys?|columns?"
              r"|tables?|lines?|files?|tests?|errors?|warnings?|messages?|values?|settings?|flags?|options?|routes?|endpoints?|versions?|dates?|numbers?|duplicates?"
              r"|differences|matches|mentiuni\w*|referint\w*|aparitii\w*|apeluri\w*|linii\w*|fisier\w*|erori\w*|avertismente\w*|valori\w*|setari\w*|rute\w*|versiuni\w*)")
_STATE = (
    r"(?:set|defined|used|present|listed|enabled|disabled|there|installed|documented|mentioned|empty|equal|identical|the same|imported|exported|called|registered"
    r"|configured|available|running|pinned|tagged|named|written|stored|logged|committed|passed|sent|read|loaded|created|declared|referenced|missing|unused|in|on"
    r"|deleted|removed|published|finished|completed|the default"
    r"|at|from|under|part of|older|newer)")
_CAN_BE_READ = (
    r"(?:exists?|has|have|had|contains?|mentions?|uses?|lists?|names?|references?|refers? to|match(?:es)?|equals?|points? to|loads?|imports?|appears?|says?|includes?"
    r"|shows?|returns?|sets?|calls?|starts? with|ends? with|pass(?:es)?|differs?|(?:dis)?agrees?|covers?|finish(?:ed)?|completed?|succeeded|failed"
    r"|(?:is|are|was|were)(?: (?:still|already|also|not|now|really|actually|currently|both|all)){0,2} "
    rf"{_STATE}"
    r"|exista|are|au|avem|aveti|am|s-au? (?:terminat|incheiat|schimbat|modificat)|contine|contin|mentioneaza|foloseste|folosesc|listeaza|apare|apar|include|includ|arata|returneaza|importa|incarca|scrie|spune|trece|trec"
    r"|pica|corespund\w*|coincid\w*|difera|cheama|apeleaza|seteaza|(?:e|este|sunt|era|erau)(?: (?:inca|deja|si|mai|chiar|toate)){0,2} (?:(?:setat|definit|folosit"
    r"|prezent|listat|activ|dezactiv|instalat|documentat|mentionat|gol|goal|egal|identic|importat|apelat|inregistrat|configurat|disponibil|pornit|scris|salvat"
    r"|declarat|nefolosit)\w*|acelasi|aceeasi|aceleasi|aceiasi|lipsa|in|pe|la|din|sub))\b")
_CHECKS_A_FACT = re.compile(
    r"(?:(?:\w+ly|again|also|just|first|once|both|me|us|doar|numai|si|iar|intai|odata) )*(?:(?:in|on|across|inside|through|from|within|din|la|pe|prin) (?:\S+ ){1,6}?)?"
    rf"(?:(?:in|on|at|from|by|to|with|for|through|din|la|pe|cu|de|pentru) )?(?:{_WHICH}|(?:if|whether|that|daca|ca)\b.{{0,100}}? {_CAN_BE_READ})"
    rf"|(?:\S+ ){{0,8}}?(?:for|dupa) (?:\S+ ){{0,4}}?{_IN_A_FILE}\b")
_VALUES = re.compile(rf"\b{_GOOD}\b")
_WHERE_OR_HOW_MANY = re.compile(  # no word of value changes what these ask: "how many wrong passwords", "where is the right key"
    r"(?:\S+ )?(?:where|who|whom|whose|when|how (?:many|often|long|old|large|big|much (?:memory|time|space|disk))|unde|cine|cand|cate|cati)\b")
_ANSWERED_IN_A_FILE = re.compile(rf"\b{_CAN_BE_READ}|\b(?:is|are|was|were|e|este|sunt) (?:\S+ ){{1,8}}?{_STATE}\b")
_YES_OR_NO = re.compile(r"\W*(?:(?:and|so|also|si|iar|deci|dar) )?(?:is|are|was|were|does|do|did|has|have|had|isn't|aren't|doesn't|didn't)\b")

_WHETHER = re.compile(r"\b(?:whether|daca)\b|(?<=\w) if\b")
_A_PIECE = re.compile(  # of a question that was cut in two: "in our internal cli?"
    r"\W*(?:in|for|from|if|the|an?|also|before|after|using|with|without|on|at|to|by|of|or|and|question|any|i|i'm|we|inainte|dupa|din|pe|la|sau|si|daca|de|pentru"
    r"|cu|fara|prin|conform|potrivit|sub|peste|intre|spre|catre|despre|under|over|per|as|like|about|between|during|within|inside|outside)\b"
    r"|\W*[\w-]+[./_][\w./-]*\w\W*$")  # "supplier_b.csv"


def _a_file_says(clause: str) -> bool:
    """Yes or no stands in a file: "is it set", "does --force skip the backup"."""
    return bool(_ANSWERED_IN_A_FILE.search(clause)) or _has_a_known_verb("whether", clause, False)


def _unclear(clause: str, mode: str, question: bool, more: bool = False) -> bool:
    """It asks whether something is so, in words that are on no list: the answer may be an opinion. `more`: the question goes on after it."""
    clause = clause[:600]
    if mode == "bans":
        return False
    if question or mode == "asks":
        plain = _YES_OR_NO.match(clause)
        if plain or mode == "" and not _A_PIECE.match(clause) and not re.search(rf"(?<![\w-]){_WHICH}", clause):
            if _VALUES.search(clause):
                return True
            label = more and not plain and len(clause.split()) < 5  # "operator question:", "the .env file, the vault"
            return not label and not _a_file_says(clause)
    whether = (question or mode in ("asks", "reads") or _TELLS_ME.match(clause)) and _WHETHER.search(clause)
    return bool(whether) and not re.search(rf" {_CAN_BE_READ}", clause[whether.end():]) and not _has_a_known_verb("whether", clause[whether.end():], False)


def _asks_a_fact(clause: str, mode: str, question: bool = False) -> bool:
    """The answer to this clause stands in a file or in what a command prints."""
    clause = clause[:600]
    if mode == "asks" or question:
        plain = _YES_OR_NO.match(clause) or mode != "asks" and not re.search(rf"(?<![\w-]){_WHICH}", clause)  # "is it set", not "where is it"
        return not plain or _a_file_says(clause) and not _VALUES.search(clause)
    if mode != "reads":
        return mode == "" and bool(_ASKS_FOR_FACTS.match(clause))
    verb, _, rest = clause[_LEAD_IN.match(clause).end():].partition(" ")
    verb = verb.strip(".,:;!?")
    if verb not in _LOOKS_ON and not verb.startswith(_LOOKS_ON_RO):
        return True
    if verb == "look" and re.search(r"\b(?:for|up)\b", rest) or _WHERE_OR_HOW_MANY.match(rest):
        return True
    return bool(_CHECKS_A_FACT.match(rest)) and not _VALUES.search(rest)


def _judgement(clause: str, mode: str, question: bool, following: str) -> bool:
    """The answer to this clause is an opinion, a cause or a prediction, not something that stands in a file."""
    clause = clause[:600]
    if mode == "bans":
        return False
    if _HUNTS.search(clause) or _REVIEWS.search(clause) or _WEAK_SPOTS.search(clause) and mode in ("asks", "reads", "order"):
        return True
    asked = question or mode in ("asks", "reads")
    if asked and (_IS_IT_DONE_WELL.search(clause) or _GUARD_PASSED.search(clause) or _IS_IT_GUARDED.match(clause)):
        return True
    if _WHY.match(clause) and (question or mode == "asks"):
        return True
    if (asked or _TELLS_ME.match(clause)) and (
            _OPINION.search(clause) or _VALUED.search(clause) and (question or not _FORMAT.match(clause))):
        return True
    if question and (_FORETELLS.match(clause) or _IS_IT.match(clause) or _HOLDS_UP.search(clause) or _RO_WOULD.search(clause)):
        return True
    verb = clause[_LEAD_IN.match(clause).end():].partition(" ")[0].strip(".,:;!?").partition("-te")[0]
    if verb not in _JUDGING:
        return False
    return not (verb in _COMPARED and (_AGAINST.search(clause) or _ASKS_FOR_FACTS.match(following)))


# ---- a question that a file can answer
# "Where is the fee set" and "where does the fee fall short" open alike, and so do "what is the fee" and "what is the catch". The verb tells
# them apart, or the noun after "is": what a thing is called, contains, writes or deletes stands in a file, what it deserves does not. So
# every question of a look-up has such a verb or noun and no word that weighs. Any other question leaves the brief to the router's word lists.
def _forms(verbs) -> frozenset:
    """The forms of regular verbs: store, stores, stored, storing; stop, stopped, stopping; copy, copies, copied."""
    found = set()
    for verb in verbs:
        root = verb[:-1] if verb.endswith("e") else verb
        copies = verb.endswith("y") and verb[-2] not in "aeou"
        third = verb[:-1] + "ies" if copies else verb + ("es" if verb.endswith(("s", "x", "z", "ch", "sh")) else "s")
        past = verb[:-1] + "ied" if copies else root + "ed"
        found |= {verb, third, past, root + "ing", root + root[-1] + "ed", root + root[-1] + "ing"}
    return frozenset(found)


def _forms_ro(words: str) -> frozenset:
    """With each participle the forms that go with it: livrat, livrata, livrate, livram, livreaza."""
    found = set(words.split())
    for word in words.split():
        found |= {word[:-2] + end for end in {"at": "am ata ate eaza a", "it": "im ita ite este esc", "ut": "em uta ute"}.get(word[-2:], "").split()}
    return frozenset(found)


_BASES = _set(
    "define save contain include refer publish delete remove drop purge wipe modify introduce add create produce emit generate receive handle catch raise cascade expire"
    " open close originate belong depend require expect accept allow permit protect unlock validate verify describe author own approve apply migrate rotate revoke"
    " configure enable disable install exist happen occur appear fail pass skip ignore replace rename move clear reset restore refresh renew ship serve render format"
    " parse"
    " encode decode encrypt decrypt sign authenticate authorise authorize compute calculate sleep enqueue consume subscribe listen connect redirect forward register"
    " resolve inherit extend implement override wrap invoke execute launch exit finish complete fill select pick persist monitor notify respond reply ask agree differ"
    " repeat exceed equal weigh reside cite quote empty cancel disappear vanish invalidate compile declare assign initialise initialize seed mock stub deprecate"
    " provide collect gather convert translate block reject deny grant deliver arrive overwrite clean kill increment decrement automate print crash hang freeze die"
    " call import export use load log return mention reference point start stop trigger update change release cover check document list name mark count order group work"
    " restart retry fetch download upload display hash measure time schedule process queue link route index cache record track report email mail post request answer"
    " overlap total archive support charge bill visit reach need commit push pull merge tag pin match build run read write show set deploy query filter join touch"
    " sort lock wait price store fix copy exercise test look carry pay sell buy hold keep live state end decide echo account contradict disagree guard roll error")
_VERBS = _forms(_BASES)
_BASE_TOO = _set("mean say send put throw choose know find have take see go come fall leave get sit stand")
_IRREGULAR = _BASE_TOO | _set(
    "says said saying wrote writes writing ran runs running reads kept keeps held holds took takes sends sent sending puts means meant throws threw caught catches chose"
    " chooses"
    " knows knew finds found has had having sees saw goes went comes came sells sold pays paid lacks lack built builds hid hides falls fell leaves left ate gets got"
    " sits sat stands stood")
_BEEN = _set(  # what may follow "is": participles, and states that somebody can look up
    "written run read kept held taken sent gone set put thrown caught chosen hidden known built sold paid seen found made done meant unused identical different missing"
    " manual"
    " automatic automated optional mandatory public private local remote external internal readable writable nullable unique closed online offline reachable unreachable"
    " visible"
    " executable compatible unpaid live active inactive stale idle valid invalid above below cheaper faster slower larger bigger smaller longer shorter older newer"
    " higher lower due open")
_A_FACT = _set(  # "what is the ..."
    "value values default defaults name names title titles type types path paths version versions size sizes number numbers count counts total totals sum amount average"
    " median"
    " minimum maximum min max mean price prices cost costs rate rates limit threshold timeout interval length width height date dates time times deadline port ports url"
    " urls"
    " address addresses host hosts id ids key keys code codes status state format formats encoding schema structure layout order contents content list lists column"
    " columns field"
    " fields row rows table tables file files folder folders directory function functions method methods class classes command commands flag flags argument arguments"
    " parameter"
    " parameters variable variables setting settings config configuration output input result results message messages text wording label labels branch branches commit"
    " commits"
    " tag tags author authors owner owners license licence definition meaning syntax signature source sources origin destination target targets parent children entry"
    " endpoint"
    " endpoints route routes header headers dependency dependencies package packages module modules library libraries language framework engine database server query"
    " queries"
    " formula unit units range ranges precision resolution percentage ratio difference differences purpose role roles scope frequency schedule expiry timezone locale"
    " charset"
    " checksum hash current latest newest oldest largest smallest biggest longest shortest highest lowest slowest fastest first last same one ones"
    " valoarea valorile numele titlul tipul tipurile calea caile versiunea versiunile marimea dimensiunea numarul totalul suma media mediana minimul maximul pretul"
    " preturile"
    " costul costurile rata pragul limita durata lungimea latimea data datele termenul portul adresa adresele cheia cheile codul codurile starea statusul formatul"
    " schema structura"
    " ordinea continutul lista coloana coloanele campul campurile randul randurile tabela tabelele tabelul fisierul fisierele folderul functia functiile metoda clasa"
    " comanda"
    " comenzile parametrul parametrii argumentele variabila setarea setarile configuratia iesirea intrarea rezultatul rezultatele mesajul mesajele textul eticheta ramura"
    " ramurile commitul tagul autorul autorii proprietarul licenta definitia sursa sursele originea destinatia ruta rutele antetul dependintele pachetul pachetele"
    " modulul"
    " modulele biblioteca bibliotecile limbajul motorul baza serverul interogarea formula unitatea intervalul precizia procentul diferenta diferentele scopul rolul"
    " frecventa"
    " programul ultimul ultima primul prima"
    " linie linii fisier fisiere tabele coloane rute valoare valori mesaj mesaje ore zile pagini teste nume algoritm variabile secrete nu")
_VERBS_RO = _forms_ro(
    "face fac facut crapa cade cad revoca revocat aplica aplicat roteste rotit vede vad vazut gasesti gasit sterge sterg sters stearsa sterse scrie scriu scris scrisa"
    " scrise apeleaza apelat"
    " foloseste folosesc folosit contine contin apare apar aparut apartine apartin exista ruleaza rulat porneste pornesc pornit opreste opresc oprit declanseaza"
    " declansat"
    " citeste citesc citit trimite trimit trimis primeste primesc primit seteaza setat defineste definesc definit cheama importa importat depinde depind lipsesc expira"
    " expirat"
    " dureaza durat tine tin tinem tinut pastreaza pastram pastrat merge merg pica picat intra intrat iese ies modifica modificat schimba schimbat adauga adaugat"
    " creeaza creat genereaza generat salveaza salvat incarca incarcat descarca descarcat publica publicat livreaza livrat lanseaza lansat semneaza semnat cripteaza"
    " criptat"
    " calculeaza calculat numara numarat masoara asteapta cere cer cerut accepta acceptat permite permit blocheaza blocat verifica verificat valideaza validat testeaza"
    " testat"
    " acopera acoperit refera coincid difera corespund asculta varsa leaga pune pun pus puse scoate scot scos muta mutat inlocuieste inlocuit copiaza copiat atinge"
    " ating atins"
    " costa ocupa ocupat cuprinde cuprind include includ inclus inseamna numeste numesc numit spune spun spus zice zic zis arata raspunde raspund intoarce intorc arunca"
    " aruncat"
    " prinde prind prins ignora ignorat dispare dispar disparut ramane raman ramas intampla intamplat executa executat activeaza activat dezactiveaza dezactivat"
    " instaleaza"
    " instalat produce produc produs emite emit trece trec trecut vinde vand vandut plateste platesc platit incaseaza incasat termina terminat incepe incep inceput"
    " inchide inchid"
    " inchis deschide deschid deschis anuleaza anulat are am au avem aveti referentiaza trateaza tratat primim trimitem vine vin duce duc documentat mentionat listat"
    " prezent prezente gol goale egal"
    " egale identic identice activ active inactiv inactive disponibil disponibile configurat inregistrat lipsa programat protejat ocupam cost aflat afla conectat"
    " formatat rotunjit resetat"
    " ajunge ajung ajuns ia iau luat")
_HELPS = _set("do does did don doesn didn can could will may might must cannot won would should shall")
_BE = _set("is are was were be been being re e este sunt era erau fost fi")
_POINTS = _THE | _POINTING | _set("our your his her my in on at for with from by to de la din pe cu pentru prin")
_ADVERBS = _set(
    "not still already now right really exactly also only both all currently actually never anywhere elsewhere somewhere twice yet back away over down such"
    " inca deja si mai doar chiar acum nu")
_A_PLACE = _set("in on at under from inside below above over within between after before without there here like of pe la din sub de peste intre dupa fara acolo aici ca")
_SOMEBODY = _set("i you we it they he she them us")
_ENGLISH = _set("the is does do did has have had it they we any of to if whether this that these those was were been")
_GOES_ASIDE = _set("when if while because as than that which who once until unless before after")
_BY_ITSELF = _set("who whom whose when cine cand cate cati cata")  # a person, a time or a number is a fact, whatever the verb
_MEASURE = _set("many often long old large big much des mult mare mari mic mici lung lunga vechi veche recent recente repede")
_IDENTIFIER = re.compile(r".*[\w)][./_:\\-][\w(].*|.*\d.*|.*\(\)")
_ENDS_A_GROUP = _HELPS | _BE | _POINTS | _A_PLACE | _SOMEBODY | _set(
    "no any some that which when if and or than as while because via using during per every each more less up out off"
    " according something anything everything nothing nobody anyone someone everyone .")
_RO_PARTICIPLE = re.compile(r"\w{3,}(?:[aiu]t[aei]?|[^aeiou\W][sc]s[aei]?|[eiou]s[aei]?)")
_QUESTION_WORD = re.compile(rf"(?<![\w-])(?:whose|{_WHICH})(?! (?:clauses?|conditions?|(?:i|we) (?:want|need)|vreau|vrem|imi trebuie)\b)")
_WEIGHS = re.compile(
    r"\b(?:weak\w*|ready|pointless|useless|useful|messy|clumsy|confusing|misleading|unclear|vague|over-?(?:complicated|engineered|kill|complex)|complicated|unnecessar\w+"
    r"|superfluous|vulnerable|exposed|leaks?|leaky|bottlenecks?|obstacles?|blockers?|troubles?\w*|pain points?|shortcomings?|limitations?|hazards?|threats?|dangers?"
    r"|culprits?"
    r"|careless\w*|neglected|suspicious\w*|dubious|worr(?:y|ies|ied|ying)|bothers?|dislike|not like|surpris\w+|go(?:es)? wrong|not add up|hold water|not hold|holds? up"
    r"|get around|falls? (?:over|short|apart)"
    r"|un(?:escaped|checked|validated|saniti[sz]ed|protected|guarded|handled|tested)|not (?:be )?(?:checked|validated|escaped|saniti[sz]ed|handled|protected)"
    r"|consequences?|implications?|impact|trade-?offs?|(?:down|up)sides?|drawbacks?|(?:dis)?advantages?|benefits?|rationale|alternatives?|(?<!your )assumptions?|(?:edge"
    r"|corner) cases?"
    r"|failure modes?|likelihood|(?:what|which|any|main|biggest|the) risks?|(?:biggest|main|worst|real|serious) gaps?|matters?|deserves?|trust|(?:they|it|he|she|we|you"
    r"|one|nobody|any(?:one|body)) (?:shouldn't|should not|mustn't|must not|(?:is|are)(?:n't| not) (?:supposed|meant|allowed))|ends? up \w+ing|come the|in the way"
    r"|(?:should|would|ought) (?:the|an?|we|i|our|new|this|that|anyone|someone|somebody|you (?!mind|please|kindly|like))|(?:common|make|makes) sense|(?:takes?|took) to"
    r"|gets? \w+ wrong"
    r"|come(?:s)? across|heading (?:to|for|towards|$)|reads? for|for itself|get out of|(?:long|short)[- ](?:term|run)|learn\w* from|flawed|mis(?:placed|used|named"
    r"|guided)|(?:un)?(?:needed|justified|warranted)|overloaded|bloated|convoluted|muddled|tangled|rushed|wasted"
    r"|(?:hard|easi|weak|clean|simpl|riski|saf|tricki|ugli|strong|messi|smart)est|(?:least|most) (?!recent|common|frequent|often|used|rows|time|memory|space|lines|files"
    r"|of\b)\w+"
    r"|(?:time|money|effort|budget|memory) (?:go|goes|spent|wasted)|holds? \w+ back|keeps? (?:\S+ ){1,5}?from|keeps? \w+ing|what(?:'s| is)(?: \w+)? missing (?:from|in)"
    r"|gata|slab\w*|(?:in)?util[ei]?|neclar\w*|confuz\w*|complicat\w*|vulnerabil\w*|expus\w*|scurger\w*|blocaj\w*|obstacol\w*|pericol\w*|amenintar\w*|vinovat\w*"
    r"|dubio\w*|deranj\w*"
    r"|ingrijor\w*|pregatit\w*|(?:da|dau) gres|in (?:ne)?regula|nu (?:sunt|e|este) (?:verificat|validat|protejat|tratat)\w*"
    r"|consecint\w*|implicati\w*|(?:dez)?avantaj\w*|beneficii\w*|(?:ce|care|principal\w*) risc\w*|riscurile|presupuneri\w*|alternativ\w*|sans[ae]\w*|rost\w*|merita"
    r"|fac\w* fata|ce (?:mai |ne |le )?lipseste (?:din|la|pentru|ca)|pe loc|pe termen (?:lung|scurt|mediu)|(?:am|ai|au) invatat|se duc\w* (?:timpul|banii|efortul)|ajung\w* (?:\S+ ){1,4}?sa"
    r"|de unde vin\w* (?:intarzier|problem|eror|incetinir|pierder|diferent)\w*|(?:cel|cea|cei|cele) mai"
    r" (?!mar|mic|mult|nou|noi|vech|lung|scurt|rec|rapid|lent|des|apropi)\w+)\b"
    r"|\bwhat(?: \w+)? (?:makes?|made|brings?|brought|drives?|led|leads|stops?|holds?|keeps?|prevents?)\b(?! up\b)|\b(?:is|are|was|were|lies?|lay) behind\b|\bslow(?:s"
    r"|ing|ed)? (?:down|the|it|this|our)\b"
    r"|^\W*(?:(?:dar|si|and|but) )?(?:se tine?|does it hold)\W*$|\bhow (?:will|would|could|might)\b|\bcum (?:se |s-)?(?:va|vor|ar)\b|\b(?:before|until|to|ca sa"
    r"|inainte sa) (?:we |it |they )?(?:go live|ship|launch|intr\w+ in productie|lans\w+)"
    r"|\bneeds? (?:\w+ )?(?:work|attention|care|fixing|improv\w+)\b|\btrebuie (?:\w+ )?(?:reparat|schimbat|imbunatatit|facut|refacut)\w*"
    r"|\b(?:which|what|where|when|whether|care|ce|unde|cand|daca)(?: (?!happen)\w+)?(?: (?:to|sa(?:-\w+)?)) (?!(?:date|end|do with|the|a|an|our)\b)\w+")
_ALONE = re.compile(r"\W*(?:(?:and|or|so|but|si|sau|iar|deci|in|on|at|for|to|with|from|by|under|of|cu|la|din|pe|de|pentru) )*")


def _known_to_a_file(clause: str, mode: str, question: bool) -> bool:
    """Every question in this clause has a verb that a file, a log or a command can answer, and nothing in it weighs."""
    clause = clause[:600]
    if mode not in ("asks", "reads") and not question and not _TELLS_ME.match(clause):
        return True
    asked = [*_QUESTION_WORD.finditer(clause)]
    if _WEIGHS.search(clause) or asked and _VALUES.search(clause) and not _WHERE_OR_HOW_MANY.match(clause[asked[0].start():]):
        return False
    ends = [match.start() for match in asked[1:]] + [len(clause)]
    return all(_has_a_known_verb(match[0], clause[match.end():end], bool(_ALONE.fullmatch(clause[:match.start()]))) for match, end in zip(asked, ends))


def _has_a_known_verb(asks: str, rest: str, alone: bool) -> bool:
    """`rest`, what follows the question word `asks`, is read group by group: words between two that end a group (a determiner, a
    preposition, a pronoun, "is", "does"). The question is known when one of the groups holds a known verb, or "is" links it to a
    noun that names a fact; it is not when a verb that is on no list comes first. `alone`: nothing stands before the question word."""
    words = [word for word in (raw.strip(_EDGE).partition("'")[0] for raw in rest[:300].split()) if word]
    if not words or asks in _BY_ITSELF or alone and len(words) == 1 and (asks == "which" or words[0] in _A_FACT):
        return True  # "which tables?" goes on with what the clause before it says; "what broke?" does not
    if asks == "how" and (words[0] in _MEASURE or words[0] == "far" and words[1:2] and words[1] in ("ahead", "behind", "back")):
        return True  # "how often"
    if asks == "cat" and (words[0] != "de" or words[1:2] and words[1] in _MEASURE):
        return True  # "cat dureaza", "cat de des"
    words[0] = {"s": "is"}.get(words[0], words[0])  # "what's in the queue"
    romanian = _has_a_known_verb_ro(asks, words)
    if asks in ("unde", "care", "ce", "cum", "cat") or asks == "whether" and (romanian or not _ENGLISH.intersection(words)):
        return romanian
    helped, before, group, many, late = "", "", [], False, False
    for at, word in enumerate([*words, "."]):
        if word not in _ENDS_A_GROUP:
            group += [word] if word not in _ADVERBS else []
            continue
        after = [w for w in words[at + 1:] if w not in _ADVERBS]
        if late and (before in _SOMEBODY or before in _GOES_ASIDE):
            return False
        if group and _names_a_known_verb(group, helped, before, asks, word, many):
            return True
        # "which steps of the plan name the page", "which of the forms name it"
        many = many or bool(group) and group[-1].endswith("s") and (not before or before in _POINTS and words[0] == "of")
        if helped in ("do", "can"):  # "how does the cache behave under load"
            verb_here = (len(group) > 1 or before in _SOMEBODY) and word not in ("of", "that", "do")
        elif helped:
            verb_here = False
        else:  # "which change broke the test", not "which script it calls"
            verb_here = word in _POINTS and word not in _A_PLACE or word in _SOMEBODY and (len(group) > 1 or not after)
        if group and verb_here and not (group[-1].endswith("s") or group[-1] in _A_FACT or _IDENTIFIER.fullmatch(group[-1])):
            late = helped == "do" and word in ("in", "on", "from", "for", "at", "of") and (asks != "how" or bool(after and _IDENTIFIER.fullmatch(after[0])))
            if not late:
                return False  # the verb is on no list; "what does the retry logic in upload.py return" has it at the end
        if word in ("do", "does", "did") and (group or before in _SOMEBODY):
            if helped == "can" and not (group and _IDENTIFIER.fullmatch(group[-1])):
                return False  # "what can a guest do with it"
            if not after or after[0] in _A_PLACE or after[0] in ("to", "with", "when", "if", "for"):
                return True  # "what the script does", "what does the script do with it"
        if word in _BE:
            if after and _is_known(asks, after) or not after and before in _SOMEBODY:
                return True  # "what it is"
            if group and group[-1] in _A_FACT and (
                    not after or asks == "what" and before in _POINTS and (after[0] in _A_PLACE or after[0] in ("for", "to", "with", "when", "if"))):
                return True  # "what the limit is for each of them"
        if word in _HELPS and not after:
            return True  # "which ones don't"
        if word == "to" and helped:
            return False  # "what does it take to ..."
        if word in _BE:
            helped = "be"
        elif word in _HELPS:
            helped = "do" if word in ("do", "does", "did", "don", "doesn", "didn") else "can"
        before, group = word, []
    return False


def _names_a_known_verb(group, helped: str, before: str, asks: str, then: str, many: bool = False) -> bool:
    """One of these words, which stand between two determiners, prepositions or pronouns, is the known verb of the question: "[parser write] its
    log", "[files import] the module". A verb is not the first of them where a noun must stand, and only things follow it."""
    if helped:
        may_open = helped == "be" or before in _SOMEBODY or before in _HELPS or before in _POINTING and len(group) == 1
    else:
        may_open = asks == "what" or before in _SOMEBODY or len(group) == 1 and (
            then in _POINTS or then in _ENDS_A_GROUP and then not in _A_PLACE | _HELPS | _BE)
    for at in range(len(group) - 1, -1 if may_open else 0, -1):
        word, past = group[at], group[at].endswith("ed") and group[at] not in _BASES  # "need"
        if helped == "be":
            if past or word in _BEEN or word in _VERBS and word.endswith("ing"):
                return True
        elif helped and (word in _BASE_TOO or word in _BASES or (past or word in _BEEN) and at and group[at - 1] in ("get", "gets")):
            last = group[-1]  # "does the import skip rows", not "does the old cache behave"
            return at == len(group) - 1 or last.endswith("s") or last in _A_FACT or bool(_IDENTIFIER.fullmatch(last))
        elif not helped and (word in _IRREGULAR or word in _VERBS and (
                past or word.endswith("s") or not at or group[at - 1].endswith("s") or group[at - 1] in ("people", "data")
                or many and (at == len(group) - 1 and then in _POINTS or at == len(group) - 2 and group[-1].endswith("s")))):
            return True  # "[parsers call] the", "[hook catches]", not "in the [last release]"
    return False


def _is_known(asks: str, after) -> bool:
    """What follows "is": "where is ...", "what is in ...", "what is the default timeout of ...", "which ones are empty"."""
    if asks == "where" or after[0].endswith("ed") or after[0] in _BEEN or re.fullmatch(_STATE, after[0]):
        return True
    if asks == "how":
        return False
    if after[0] in _A_PLACE or _IDENTIFIER.fullmatch(after[0]) or after[0] in _SOMEBODY and after[1:2] and after[1] in _A_PLACE:
        return True  # "what is in the queue", "what branch are we on"
    thing = []
    for word in after:
        if word in _A_PLACE or thing and word in _ENDS_A_GROUP:
            break
        thing += [word] if word not in _ENDS_A_GROUP else []
    return bool(thing) and (thing[-1] in _A_FACT or bool(_IDENTIFIER.fullmatch(thing[-1])))


def _has_a_known_verb_ro(asks: str, words) -> bool:
    """Romanian leaves out the subject and has no helping verb, so the first known verb, or "e" before a fact, is enough."""
    for at, word in enumerate(words):
        if at and word in ("daca", "cand", "fiindca", "deoarece"):  # "ce pateste clientul daca salveaza de doua ori"
            return False
        after = next((w for w in words[at + 1:] if w not in _ADVERBS), "")
        if word in _BE and word != "are":  # that one means "has"
            if asks == "unde" or not after or after in _A_PLACE | _A_FACT | _VERBS_RO or _IDENTIFIER.fullmatch(after) or _RO_PARTICIPLE.fullmatch(after):
                return True
        elif word in ("se", "s-a", "s-au", "isi", "si-a"):
            if after in _VERBS_RO or word != "se" and _RO_PARTICIPLE.fullmatch(after):
                return True
        elif word in _VERBS_RO and (word != "are" or asks != "whether"):
            return True
    return False


# ---- the brief as a whole
class Reading(NamedTuple):
    kind: str  # "look-up", "judgement", "change", or "" when the words do not say
    text: str  # what the class and the risk are read from
    prompt: str  # the prompt without what it says about the agent's own leftovers
    orders: tuple  # the clauses that order an action
    judged: bool = False  # it asks for a judgement too: "review the diff and fix what you find"
    doubtful: bool = False  # it may want more than a look-up, in words that are on no list or in another file


LONG_BRIEF = 100_000  # characters. To tell the clauses of a longer text apart takes seconds that a hook does not have


def read_brief(mod, tool_input: dict) -> Reading:
    """`mod`: the classifier module (its fold_text). Of a longer text only the words count, the title included."""
    title, prompt = str(tool_input.get("description") or ""), str(tool_input.get("prompt") or "")
    if len(title) + len(prompt) > LONG_BRIEF:
        return Reading("", f"{title}\n\n{prompt}", prompt, ())
    return _read(mod, title, prompt)


@lru_cache(maxsize=2)  # the choice of the model and the Vault's gate ask for the same brief
def _read(mod, title: str, prompt: str) -> Reading:
    prompt, stretched = without_leftovers(prompt)
    folded = mod.fold_text(prompt)
    titled = bool(title) and bool(_SEE_TITLE.search(folded))
    clauses = (clauses_of(mod, title) if titled else []) + clauses_of(mod, prompt)
    orders, asked = orders_among(mod, clauses, title)
    orders = (*orders, *stretched)
    asked = asked or any(question for _, _, question in clauses)  # in words that are on no list
    elsewhere = _TOLD_ELSEWHERE.search(folded)
    says = (asked or stretched or any(mode == "order" for _, mode, _ in clauses)) and not elsewhere and not titled
    whole = f"{title}\n\n{prompt}"
    text = prompt if says else whole
    following = [clause for clause, *_ in clauses[1:]] + [""]
    judged = any(_judgement(clause, mode, question, then) for (clause, mode, question), then in zip(clauses, following))
    unsure = any(_unclear(clause, mode, question, more) or not _known_to_a_file(clause, mode, question) or not question and may_order(clause, mode)
                 for (clause, mode, question), more in zip(clauses, [question for *_, question in clauses[1:]] + [False]))
    facts = any(_asks_a_fact(*clause) for clause in clauses) and not unsure
    judged = judged or not facts and any(mode == "reads" and _LOOKS_OVER.match(clause[:600]) for clause, mode, _ in clauses)
    if orders:
        return Reading("change", text, prompt, orders, judged)
    if not elsewhere and asked and (judged or facts):
        return Reading("judgement" if judged else "look-up", text, prompt, orders)
    return Reading("", whole, prompt, orders, doubtful=unsure or bool(elsewhere))
