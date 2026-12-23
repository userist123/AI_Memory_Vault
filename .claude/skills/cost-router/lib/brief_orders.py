"""What the brief of a subagent orders, read from its words. Stdlib only; hook_agent_model.py asks it inside the Vault.

`Explore` looks things up on the cheapest model. So the gate has to tell "which script deletes the old users" from "delete
the old users", and "which test covers the vulnerability scanner" from "find the vulnerabilities". The text is cut into
clauses, and each one is judged by how it opens: with a question, a verb of looking, a ban, a word about the answer ("keep
it short"), or a verb that does something. Statements, nouns ("the deploy steps") and quotations order nothing: most briefs
have context, and a look-up refused for its context costs a whole round.

The words are folded (lower case, no diacritics) and looked up in sets; the few patterns run in time linear to the text.
"""
from __future__ import annotations

import json
import re


def _set(words: str) -> frozenset:
    return frozenset(words.split())


# ---- how a text is cut
_SENTENCE = re.compile(r"([.;!?](?=\s|$)|\n)")
_CLAUSE = re.compile(r"[,:](?=\s|$)|(?<=\s)(?:[-–—]{1,3}|&|[=-]>|→)(?=\s)|\(?\b(?:\d{1,2}|[a-z])\)(?=\s)"
                     r"|\((?=[a-z])"  # "find the empty ones (delete them)"; what else stands in brackets is no clause, see _clauses()
                     r"|\b(?:and|then|but|afterwards|after (?:that|this)|si|apoi|dar|iar|atunci(?! cand)|dupa (?:aia|aceea|asta|care))\b(?!-)")
_NEW_ORDER = (  # "where is the key and rotate it" is a question and an order; so is "... that never logged in and get rid of those"
    r"(?!\w+ (?:(?:up|down|out|off|away|rid of) )?(?:it|them|(?:all|each|both|every one) of (?:it|them|those|these)|the lot"
    r"|(?:those|these|all|both)(?=[.;:,!?)\n]|$| (?:too|also|as well|at once|now|right away|immediately|completely|permanently|for good)\b))\b|\w+-(?:l|o|le|i)\b)")
_WORD = r"(?<![\w-])[\w-]{1,40}"
_ONE_THING = re.compile(  # runs of words that belong together although commas and "and" stand in them
    # "who can create, edit or delete a project", "scripts that build and deploy it", "how to stop and delete a job"
    r"\b(?:(?:do(?! (?:it|this|that|so)\b)|does|did|can|could|would|should|may|might|will)(?! you\b)(?: [^\s,]+){1,3}|(?:poate|pot|putem)(?: [^\s,]+){1,3}"
    r"|(?:we|they|who|cine) [^\s,]+|(?:that|which) (?!\w*s\b|(?:the|an?|it|all|every\w*|each|our|your|this|these|no\w*|any\w*|you|we|they)\b)\w+"
    r"(?: [^\s,]+){0,2}|(?:how|when|where|whether|scripts?|jobs?|functions?|commands?|code|steps|used|ways?|able|allowed|permission|needs|has) to \w+"
    rf"(?: [^\s,]+){{0,2}})(?:, \w+){{0,6}},? (?:and|or|si|sau) {_NEW_ORDER}"
    # "do not edit files, run migrations or deploy anything"
    r"|\b(?:do not|don't|dont|never|nu|without|fara|no|cannot|can't)\b[^.;:!?\n]{1,200}?,? (?:or|nor|sau|nici) "
    rf"|\b(?:do not|don't|dont|never|nu|without|fara(?: sa)?) \w+(?:, \w+){{0,6}},? (?:and|si) {_NEW_ORDER}"
    # "build, test and deploy", "(production, deploy, delete, rotate)", "the steps of build and deploy"
    rf"|{_WORD}(?:, [\w-]{{1,40}})+,? (?:and|or|si|sau) [\w-]{{1,40}}(?![\w-]| \w)|{_WORD}(?:, [\w-]{{1,40}}){{2,}}(?![\w-]| \w)"
    r"|\b(?:of|for|about|between|during|like|words?|de|pentru|despre|intre|cuvintele) [\w-]{1,40} (?:and|or|si|sau)"
    r" (?P<other>[\w-]{1,40})(?![\w-]| (?:(?:up|down|out|off|away|rid of) )?(?:it|them|all|those|these|the|every\w*)\b)")
_A_LOOK = re.compile(r"\b(?:take|have) an? (?:\w+ )?(?:look|glance)(?= (?:at|over|through|into)\b)")
_A_LOOK_RO = re.compile(r"\barunc(?:a|i|ati) o (?:\w+ )?privire\b")  # nothing is thrown away
_MY_PLAN = re.compile(r"\W*(?:here(?:'s| is| are)|this is|asta e|acesta e|iata) (?:(?:my|our) (?!(?:tasks?|jobs?|assignments?|requests?|orders?"
                      r"|to-?dos?|goals?|missions?|instructions?|briefs?|work|wish(?:es)?|needs?)\b)\w+"
                      r"|(?:planul|ideea) (?:meu|mea|nostru|noastra))\b[^:]{0,60}:")
_ITEM = re.compile(r"\s*(?:\d{1,2}\s*$|[-*•]\s)")
_QUOTED = re.compile(r""""[^"\n]{1,300}"|`[^`\n]{1,300}`|[„“«][^„“”«»"\n]{1,300}[”“»"]|(?<!\w)'[^'\n]{2,300}'(?!\w)""")

# ---- what stands before the verb
_COURTESY = (r"(?:any chance )?(?:you|we) could|any chance|would you be able to|(?:can|could|would|will) (?:you|u)(?: mind)?|do you mind"
             r"|(?:is it|(?:would|might|could) it be) possible(?: for you)? to|is there (?:a|any) (?:way|chance) (?:you|we) (?:can|could)"
             r"|(?:what|how) about(?: (?:we|you))?|why (?:don't (?:you|we)|not)"
             r"|(?:poti|puteti|(?:ai|ati) putea|vrei|vreti|(?:ma|ne) ajuti|ajuta(?:ti)?-(?:ma|ne)|(?:ce|cum)[ -]ar fi|s-ar putea|se poate|(?:e"
             r"|ar fi) posibil) sa(?:-(?:mi|ne))?"
             r"|poti|puteti|(?:ai|ati) putea")
_ASKED_NICELY = re.compile(rf"\b(?:{_COURTESY})\b")
_OURS = re.compile(r"\b(?:(?:i|we) (?:want|need|have|must|should|would like|plan|intend|am going|are going)(?: to)?|i'd like to)\W*$")
_PREFIX = re.compile(
    rf"\W*(?:(?:{_COURTESY}|please|pls|kindly|te rog|va rog|rog|at the (?:very )?end|in the end|la (?:final|sfarsit|incheiere|urma)|in final|in cele din urma|hi|hello|hey|salut|buna|ok|okay|yes|da(?=,)|now|just|also|first|next|finally|only|so|therefore"
    r"|immediately|permanently|temporarily|quickly|safely|carefully|manually|completely|definitiv|temporar|repede|imediat(?! ce\b)|deci|asadar|asa ca"
    r"|acum|doar|numai|intai|mai(?! mult)|sa|imi|ne|tu|you (?:should|must|can|may|have to|need to)|(?:i|we) (?:want|need|would like) you to"
    r"|i'd like you to|let'?s|let us|help (?:me|us)(?: to)?|(?:remember|be sure|don't forget|do not forget|never forget) to"
    r"|(?:make sure|ensure)(?: that)? (?:you|we|to)|where (?:possible|needed|necessary|appropriate|applicable)|unde (?:se poate|e posibil|e cazul)"
    r"|(?:i|we) (?:want|need|have|must|should|would like|plan|intend|am going|are going)(?: to)?|i'd like to|(?:it's |it is )?time to"
    r"|(?:(?:nu|sa) uit(?:a|ati|i)|vreau|vrem|(?:ar )?trebui[ae]?|am nevoie|as (?:vrea|dori)|hai|haideti|vezi|ai grija|e timpul|asigura-te ca)"
    r" sa(?:-(?:mi|ne))?|asigura-te ca)\b\W*)*")
# "restart it now", "porneste din nou serviciul": they stand between a verb and its object
_ADVERBS = _set("temporar imediat acum definitiv complet direct repede intai again now also immediately permanently temporarily quickly safely"
                " carefully directly manually completely fully just simply please then")
_EDGE = "\"'`()[]{}<>*,.;:!?„“”«»‘’#"  # "close issue #88" names a number too

# ---- how a clause opens
_ASKS = _set("where what which who whom whose how why is are was were does did has had isn't aren't wasn't weren't doesn't didn't hasn't"
             " unde ce care cine cat cata cati cate exista avem")
_AUXILIARY = _set("do don't have haven't can can't could should will would may might must shall")
_SUBJECT = _set("we they i he she it the a an any anyone anybody there this that these those our my all someone people")
_BEFORE_A_QUESTION = _set("in on at from by for with of to under inside de din pe la cu pentru")
_CONDITION = _set("if when whenever once after before unless until while as daca cand dupa inainte cum imediat odata pana")
_ONCE = _set("termini terminati poti puteti apuci ajungi intri esti e sunt ai ati am au trec se vrei doresti zici spui ar")
_BANS = _set("don't dont not never no without avoid nu fara nici niciun nicio")
_NOTHING = _set("nothing none nobody no nimic nimeni")
_WITH = _set("with having have has had containing holding showing")
_READS = _set(
    "read show list quote explain describe summarize summarise find locate search grep look inspect cat view see know understand learn return"
    " report count compare check verify review audit confirm trace identify determine enumerate outline investigate study analyze analyse examine"
    " scan browse collect gather mention extract map name cite print diff skim flag document draw sketch clarify diagnose answer follow tell let"
    " note walk proofread spellcheck explore survey inventory crawl assess evaluate judge hunt probe interpret overview summary citi citit vad stiu"
    " stim stii sti stiti"
    " predict foresee anticipate prevede derive infer deduce calculate compute itemize itemise tabulate catalogue catalog classify categorize"
    " categorise characterize characterise measure"
    " observe monitor contrast distinguish detect discover spot track tally sum chart plot visualize visualise transcribe recap restate reason argue justify"
    " critique grade rate score research consult correlate reconstruct retrieve pinpoint quantify peek glance eyeball scour scrutinize scrutinise detail"
    " elaborate discuss illustrate indicate unpack dissect corroborate cross-reference ascertain gauge appraise advise validate profile time benchmark query"
    " vezi zi exista")
_READS_RO = tuple(
    "citest citeasc citeaz citez arat spui spune explic descri listeaz listez caut gaseas gases enumer insir rezum uita-t uitat inteleg inteleag identific extrag"
    " extrage parcurg analiz studi examin investig cercet adun determin afla afli afis mention preciz numar verific urmar compar raport notea descoper"
    " diagnost confirm anticipeaz clarific lamur raspun evalu strang potriv inventar calcul deduc estim clasific consult observ masoar masur evidenti"
    " puncteaz sintetiz schit desen"
    " ilustr specific indic detali justific argument interpret reformul sumariz confrunt transcri recapitul recomand suger propun cercet test".split())
_TO_ME = _set("me us mi ne")
_LIST = _set("list lists overview summary outline inventory description explanation count breakdown name names number numbers line lines path paths place"
             " places table map diagram report search grep review check pass comparison scan sweep read diff survey analysis trace lookup look idea"
             " picture sense walkthrough lista listei rezumat inventar descriere tabel harta numele numarul raport cautare verificare comparatie analiza"
             " trecere sinteza explicatie schema timeline cronologie")
_LOOKS_AGAIN = re.compile(r"re-?(?:check|verif|read|count|calculat|comput|confirm|examin|trac|evaluat|assess|visit|valid)\w*"
    r"|match (?:\S+ ){1,12}?(?:against|with)\b")
# Words about the answer or about how to look; whatever follows them orders nothing.
_HOW = _set(
    "include skip ignore keep use limit group sort order state assume focus stay exclude omit attach highlight separate treat consider be pay think"
    " wait try stick prefer restrict cover say provide produce output respond reply present rank split label mark remember watch mind expect spend"
    " draft propose suggest recommend estimate guess decide choose pick format begin end stop limit hold accept trust foloseste folosi ignora sari"
    " pastreaza lasa grupeaza sorteaza ordoneaza limiteaza incepe ramai evita marcheaza trateaza presupune alege propune sugereaza recomanda estimeaza"
    " omite tine scrie asteapta incearca mask redact hide shorten translate paraphrase"
    " double-check cross-check tick weigh bear base want need wish hope like aim err lean default timebox combine collapse condense trim dedupe deduplicate")
# "Add an option", "create the branch" change the project; "add a column for the owner", "create a table of the callers" do not.
_CHANGES = _set("add implement bump create build generate rename move install adauga creeaza genereaza redenumeste instaleaza pune")
_ALWAYS_CHANGE = _set("implement bump rename move install redenumeste instaleaza")
_ANSWER_PART = _LIST | _set(
    "column columns row rows note notes section sections heading headings bullet bullets link links reference references citation citations example"
    " examples score scores confidence percentage verdict reason reasons quote quotes snippet snippets excerpt excerpts chart timeline matrix ranking"
    " answer total totals word words sentence sentences paragraph sum hypothesis conclusion recommendation recommendations proposal draft estimate"
    " understanding title label on through aside coloana coloane rand randuri nota linii linia cale calea caile exemplu exemple sectiune concluzia"
    " concluzie scurt scurta raspuns raspunsul tabel tabelul fiecare accent ordine sursa sursele propozitie paragraf titlu procent intai")
_WRITES_CODE = re.compile(r"(?:write|scrie) (?:(?:an?|the|some|new|missing|unit|regression|more|small|short|simple|un|o|niste) )*"
                          r"(?:tests?|script|code|function|module|class|patch|migration|config|hook|handler|teste|test|cod|functie|clasa|modul)\b"
                          r"(?! (?:names?|paths?|plans?|reports?|results?|lists?|summary|reviews?|coverage|ideas?|matrix)\b)"
                          r"|(?:create|make|add) (?:an? |new |another )*(?:table|index|view|trigger) (?:called |named )?"
                          r"(?!(?:of|with|that|which|for|on|in|from|about|by|to)\b)\w+ (?:in|on|to)\b")
_NAMES_A_FILE = r"(?!https?_?:)[\w./~-]*\w[./]\w[\w./-]*|readme|changelog|todo|makefile|dockerfile"
# "add a column to costs.xlsx", "trece asta in docs/instalare.md", "make en.json", "pull it into a constant"
_INTO_A_FILE = re.compile(
    r"(?:(?:write|save|put|add|store|dump|append|insert|export|copy|paste|scrie|salveaza|copiaza|adauga) (?:(?!wh\w+ |how |that |ce |care "
    r"|unde )\S+ ){1,8}?(?:to|into)"
    r"|(?:put|insert|append|save|pune|trece|baga|adauga|scrie|salveaza|muta) (?:(?!wh\w+ |how |that |ce |care |unde )\S+ ){1,8}?(?:in|la))"
    rf" (?:(?:the|a|file|fisierul) )*(?:{_NAMES_A_FILE})(?![\w-])"
    # "note every TODO in src/a.py" is a look-up, "noteaza hotararea in docs/decizii.md" is not
    r"|(?:note|log|record|noteaza) (?:\S+ ){1,8}?(?:in|into|la) [\w./~-]*\w\.(?:md|txt|docx?|odt|xlsx?|ods|csv)\b"
    r"|(?:in|la) (?:readme|changelog|todo) (?:pune|scrie|adauga|trece|noteaza)\b"
    rf"|(?:make|create|generate|build|write|save|fa|creeaza|genereaza|scrie|salveaza) (?:(?:the|a|new|file|fisierul|un) )*(?:{_NAMES_A_FILE})(?![\w-])"
    r"|(?:pull|extract|factor|split|break|lift|hoist|scoate|extrage) (?:\S+ ){1,8}?(?:into|in) (?:an? |its |their |the |new |own |separate |shared |common |un |o )*"
    r"(?:constants?|functions?|helpers?|modules?|class(?:es)?|files?|variables?|components?|methods?|hooks?|packages?|constanta|functie|modul|clasa|fisier)\b")
# Texts that are turned into others. They stay as they are when the brief wants the result in the answer.
_RESHAPES = _set("convert turn rewrite reword rephrase translate shorten sort order reorder rearrange format transform simplify polish proofread adapt restructure"
                 " ordoneaza sorteaza rescrie transforma converteste traduce scurteaza reformuleaza simplifica aranjeaza formateaza tradu traduceti")
_KEEPS_IT = re.compile(r"(?:save|store|commit) (?:it|them|the (?:file|result|template))\b|salveaza(?:-(?:l|o|le|i))?\b")
_FOR_THE_ANSWER = re.compile(
    r"\b(?:in|into) (?:your|the) (?:answer|reply|response|chat)\b|\b(?:give|paste|return|send|show|bring|hand)\w* (?:\S+ ){0,5}?(?:(?:back )?to me|back here|here)\b"
    r"|\bshown (?:only )?here\b|\bin (?:chat|raspuns)\b|\b(?:da|arata|scrie|trimite|lipeste)-?mi\b(?! (?:lista|numele|calea|caile|fisier\w*|diff\w*))"
    r"|\bfile (?:itself )?stays\b"
    r"|\b(?:leave|keep) (?:the |every |all |both )*(?:original |source )?(?:files?|workbooks?|documents?|sheets?|originals?)\b.{0,20}\b(?:is|are"
    r"|untouched|unchanged|alone)\b"
    r"|\b(?:do not|don't|dont|nu|without|fara sa) (?:edit|chang|modif|touch|rewrit|overwrit|rescri|schimb|ating)\w* (?:the |any |that "
    r"|this )*(?:files?|fisier\w*|document\w*|original\w*)\b")
# These change something as a rule only when the clause names something live.
_MILD = _set(
    "put add write create build make get give take save store paste copy rename move install open fetch load parse test reproduce simulate compile"
    " start leave set send post pull download run execute launch trigger switch bring generate prepare do have go work turn point change update pune ia"
    " deschide creeaza adauga genereaza pregateste copiaza")
# "add a section to the contact page" changes it, "add a section on the risks" does not
_ON_THE_PAGE = re.compile(
    r" (?:in|on|into|onto|under|below|above|pe|sub|din|la|to(?! the (?:page|file|line|source)s? (?:where|that|which|you|it)\b)) (?:(?:the|our|every|each|this) )?"
    r"(?:[\w-]+ ){0,2}?(?:pages?|site|website|shop|footer|header|menu|navbar|navigation|sidebar|homepage|forms?|banner|readme"
    r"|pagina|meniu\w*|formular\w*|subsol\w*|antet\w*|magazin\w*)\b")
_IN_THE_DATABASE = re.compile(
    r" (?:to|into|in|la|in) (?:(?:the|our) (?!(?:same|first|second|results?|output|summary|final|answer|report|markdown|comparison) )[\w-]+ (?:table"
    r"|database|db|schema)"
    r"|(?:the )?(?:database|db|schema)|tabela \w+|baza de date)\b")
_MAKES_NOTHING = _set("guess distinction point start effort assumption exception judgement judgment decision difference case attempt pass"
                      " mental educated rough best first clear careful quick good reasonable")
_REWORKS = re.compile(
    r"(?:put|take|bring|set) (?:\S+ ){1,4}?(?:in|into|to|out of) maintenance\b"
    r"|(?:give|make|set) (?:\S+ ){1,4}?(?:admin|root|owner|write|full) (?:rights|access|permissions?|role)\b"
    r"|(?:da|dati|dai|fa|faceti)(?:-(?:i|le|l|o))? (?:\S+ ){0,4}?(?:drepturi|acces) (?:de |la )"
    r"|(?:combine|merge|join|split) (?:\S+ ){0,3}?(?:files?|modules?|class(?:es)?|functions?|components?|branch(?:es)?|scripts?)\b"
    r"|(?:da|dati|dai) (?:jos|afara)\b|(?:sort|straighten|tidy|clean) (?:it|this|that|them|these|those|things|everything) (?:out|up)\b"
    r"|end (?:the|any|all|every\w*|each|that|this|those|their|his|her) (?:\S+ ){0,3}?(?:sessions?|subscriptions?|process(?:es)?|jobs?|tasks?|calls?"
    r"|contracts?|trials?|logins?)\b"
    r"|(?:lasa|leave) (?:\S+ ){1,4}?(?:gol|goala|goale|empty)\b|do something about\b|(?:deal with|take care of) (?:it|this|that|them|these|those)\b"
    r"|get (?:it|this|that|them) (?:working|fixed|done|sorted|running)\b"
    r"|(?:open|raise|create|submit|make|deschide|creeaza|fa) (?:an?|un|o|another) (?:\w+ ){0,2}?(?:pr|pull request|merge request)\b"
    r"|ocupa(?:-te|ti-va)\b|(?:hide|ascunde) (?:\S+ ){1,6}?(?:on|in|from|pe|din|de pe) (?:(?:the|our) )?(?:mobile?|phones?|desktop|tablets?|telefon\w*"
    r"|(?:\w+ )?(?:page|site|menu|pagina|meniu))\b")
# "make the tests pass", "get it to compile", but "make a pass over the tests"
_TILL_IT_WORKS = re.compile(r"(?:make|get|have) (?:it|them|this|that|the|all|these|those|every\w*|our|failing|unit|tests?) (?:\S+ ){0,5}?(?:to )?"
                            r"(?:pass|green|succeed|work|compile|build)\b(?! (?:over|through|on|in|for|at)\b)")
_FA_LOOKS = re.compile(r"\S+ (?:(?:o|un|niste|mici|scurt\w*|doar|si|repede) )*(?:abstractie|diferent\w*|deosebir\w*|legatura|referire|trimitere|suma|total\w*"
                       r"|top\w*|grep|comparatii|cautari|verificari|ce|cum|cat\w*|pasi|bilant\w*|statistic\w*|clasament\w*|grafic\w*|rezumat\w*|calcul\w*"
                       r"|get|request|curl|ping|cerere\w*|apel\w*|estimar\w*|socotea\w*|captur\w*|ide\w+|cunostinta|lumina)\b")
# The names of live operations. Alone, or before a thing of theirs, they are nouns: "deploy script", "release notes".
_ACTS = _set(
    "deploy redeploy release publish unpublish push launch reset restart reboot delete remove drop purge wipe destroy truncate erase rotate revoke"
    " disable enable migrate replace fix repair patch kill regenerate renew expire invalidate overwrite rewrite revert merge apply force nuke promote"
    " ship restore recreate backfill flush scale replay trigger dispatch cancel clear clean empty evict terminate suspend unlock block grant rollback"
    " rerun resend retag tag tidy pause unpause import sync swap evacuate anonymize anonymise reindex re-deploy re-run proceed")
_THINGS = _set(
    "step script job flow pipeline config configuration setting code route button target history path logic handler endpoint workflow process stage"
    " procedure command phase method page form permission operation request call event hook test check gate section block link icon menu dialog"
    " statement confirmation environment role version tag window schedule guide doc documentation checklist runbook playbook template notification"
    " policy loop counter timestamp date time status error failure issue problem warning message output report part note log key branch file attempt"
    " marker action rule flag option mode mechanism function helper service manager controller module class table column field queue worker strategy plan"
    " candidate day night week frequency count rate limit token email mail commit conflict of")
_DETERMINERS = _set("the a an it them all every each any our my your his her their its this that these those both one everything everyone anything"
                    " another whatever")
_NO_VERB = _set(
    "a an the this that these those it they we you he she i there here all both each every any some no none one two three in on at for with of to from by"
    " about into onto over under after before during through via per between across against around behind below beside besides beyond despite inside"
    " outside near since toward towards until till upon within without like as than except plus minus unlike and or but nor so yet because if when"
    " while although though whereas unless once whether only even also then now maybe perhaps probably again still already soon later earlier today"
    " yesterday tomorrow tonight sent wrote made took got ran broke gave saw found left lost built kept told brought went came said had half most"
    " much many more less few several such same other own last next second third given instead regardless apart both either neither thanks sorry goal"
    " task context scope limits result reason example step")
_ONLY_VERBS = _set(  # of these no thing is named: "release notes" and "import errors", but not "revoke permissions"
    "delete remove destroy revoke terminate truncate erase wipe overwrite unpublish suspend evict renew repair replace regenerate recreate restart reboot"
    " redeploy re-deploy invalidate anonymise anonymize unlock resend rerun re-run revert promote disable enable apply cancel kill rotate migrate nuke"
    " evacuate reindex unpause")
_PART_NAMES = _set(  # "the reject button", "encrypt function": a part of a screen or of a program is named after what it does
    "action button class code dialog endpoint error event failure flow form function gate handler helper history hook icon logic mechanism menu method mode"
    " operation option page path phase procedure reason request route screen stage state status step strategy url")
_ITS_VALUES = _set(  # "email address", "commit subjects": what a thing has
    "address amount author count date format hash id interval line list name number period rate size subject time timestamp title total type url")
_STATES = _set("is are was were has have had does doesn't did didn't isn't aren't wasn't broke breaks failed fails fail went goes took takes happened"
               " happens keeps kept stopped started seems looks worked needs e este sunt era erau au are")
_RELATIVE = _set("that which who where whose when if because since until while whatever whichever care ce unde cand daca cine cum")
_NO_RUN = _set("test tests testele teste check checks lint lintul linter linterul pytest grep rg ls cat find help --help -h --version --dry-run dry status"
               " --list --check search query-plan testul suite suita unit build typecheck tsc mypy ruff eslint benchmark benchmarks profiler")
_TEST_SYSTEM = re.compile(r"\b(?:test|unit) (?:db|databases?|servers?|env\w*|sites?|data|accounts?|clusters?|instances?|systems?|shop)\b")
_ONLY_STARTS = re.compile(  # "start the dev server", "build it into a throwaway directory": a step on the way to the answer
    r"(?:run|start|launch|boot|open|fire up|spin up|bring up|porneste|lanseaza|ruleaza|deschide) (?:(?!(?:on|in|to|at|against|from|into|for|with|and|pe|la"
    r"|din|cu)\b)\S+ ){0,4}?(?:(?:dev|development|local|test|preview|demo) (?:server|build|instance|copy)"
    r"|emulator|simulator|storybook|debugger|(?:serverul|site-ul|aplicatia|baza(?: de date)?|containerul"
    r"|containerele) (?:\S+ ){0,2}?(?:de (?:dezvoltare|test|proba)|local\w*)|emulatorul|(?:app|application|site|server|service|aplicatia"
    r"|serverul) (?:locally|local))\b"
    r"|(?:build|clone|check|unpack|extract|unzip|copy|download|export|render|install|restore|import|load|run|put|save|write|dump) (?:\S+ ){1,8}?(?:in"
    r"|into|to|inside|under)"
    r" (?:an?|your|the) (?:\w+ )?(?:separate|fresh|own|temp|temporary|tmp|throwaway|scratch|disposable|sandbox|copy|clone)\b"
    r"|(?:clone|cloneaza) (?:(?:the|this|our|that) )?(?:\S+ )?(?:repo|repository|project|repo-ul|depozitul|proiectul)\b(?! (?:to|onto|on|pe)\b)"
    r"|(?:build|tag|run|start) (?:\S+ ){1,8}?with an? (?:temp|temporary|throwaway|scratch) (?:tag|name)\b"
    r"|(?:make|create|put|write|keep|save|clone|build|install|work|pune|tine|scrie|salveaza|fa|creeaza|cloneaza|lucreaza)(?:-(?:l|o|le"
    r"|i))? (?:\S+ ){0,6}?(?:in|into|under|to|on|sub|pe) /tmp\b"
    # "ruleaza make build intr-o copie a proiectului", "construieste imaginea cu un tag temporar"
    r"|(?:construieste|cloneaza|copiaza|descarca|extrage|dezarhiveaza|instaleaza|restaureaza|importa|incarca|exporta|ruleaza|porneste|pune|salveaza|fa(?:-[ol])?)"
    r" (?:\S+ ){0,8}?(?:intr-un|intr-o|in|cu un|cu o) (?:copie|clona|(?:\w+ )?(?:separat|temporar|propri|provizori)\w*|\w+ de (?:proba|unica folosinta))\b")
_ACTING = (r"(?:remov|delet|purg|fix|appl(?:y|ies)|clean|drop|reset|updat|send|push|sync|migrat|write|writing|insert|publish|deploy|kill|stop|restart|repair"
           r"|wipe|eras|prun|rotat|revok|renam|mov(?:e|ing)|merg|sterg|trimit|actualiz|repar)")
_SHAPES_THE_ANSWER = (
    r"json|csv|table|tsv|markdown|md|verbose|v|vv|quiet|q|silent|summary|short|long|limit|n|max|min|top|head|tail|format|sort|by|group|group-by|since|until|from|to"
    r"|before|after|days|hours|day|month|year|date|output|out|o|help|h|path|paths|root|dir|directory|file|files|input|in|i|config|c|dry-run|check|list|all|strict"
    r"|repo|branch|rev|ref|commit|lang|language|encoding|color|no-color|stats|total|count|depth|include|exclude|pattern|filter|only|name|id|report|read-only|readonly")
_ONLY_LOOKS = re.compile(  # "run git ls-files", "run `make -n` at most", "ruleaza openssl doar de citire"
    r"(?:request|fetch|get|load|open|call|hit) (?:\S+ ){1,6}?(?:(?:with|via|using|cu) curl|(?:from|on|at|de pe) localhost)\b"
    r"|(?:re-?)?(?:run|execute|use|try|rule?az\w*|rulezi|execut\w*) (?:(?:(?:the|a|also|just|only|doar|numai|command|comanda|plain|simple|quick|own"
    r"|existing|script|scriptul|\w+'s) )*"
    # a program whose name says that it looks: "scripts/count_tracks.py", with no other flag than those that only shape its answer
    r"(?:(?:python3?|py|bash|sh|node)[ _])?[\w./-]*?(?<![\w-])(?:count|list|check|scan|show|print|measure|bench|verify|validate|inspect)[_-](?!in\b|out\b)"
    rf"(?![\w-]*{_ACTING})[\w-]+\.(?:py|sh|js|mjs|ts|rb|ps1)\b(?!.*[ _]--?(?!(?:{_SHAPES_THE_ANSWER})(?![a-z-]|=(?:false|no|off|0)\b))[a-z])(?!.* {_ACTING})"
    r"|(?:(?:the|a|also|just|only|doar|numai|command|comanda|plain|simple|quick) )*"
    r"(?:git[ _](?:log|show|diff|status|ls-files|ls-tree|grep|blame|reflog|shortlog|rev-parse|rev-list|describe|cat-file)|ripgrep|head|tail|wc|stat|du|df|ps"
    r"|which|tree|jq|sed_-n|make_-n|dig|nslookup|sha\d+sum|md5sum|cksum|cloc|coverage|strings|exiftool|ffprobe|mediainfo|pdfinfo|pdftotext"
    r"|ping)(?:_[^\s&|;<>$]*)?(?![\w&|;<>$-])|.*\b(?:read-only|read only|(?:doar|numai) (?:de |in )?citire)\b)")
_A_TEST = re.compile(r"\b(?:tests?|specs?|suite|teste|testele|testul|lint\w*|bench(?:marks?)?)\b|\btest_\w|\w_test\b")
_A_PROGRAM = re.compile(r"\b(?:scripts?|jobs?|pipelines?|workflows?|migrations?|deploy\w*|commands?|playbook|procedure|seed\w*|import\w*"
                        r"|scriptul|jobul|comanda|migrarea|migrarile|procedura)\b")
_ONLY_SHOWS = re.compile(r"--dry-run\b|\bdry run\b|--help\b|--check\b|--list\b")
_SQL = re.compile(r"\b(?:run|execute|ruleaza|executa) (?:an? |the |un )?(?:sql )?(?:update|delete|drop|truncate|alter|insert)\b")
_A_COMMAND = re.compile(  # "run git log and git push": the second one stands without a verb of its own
    r"(?:git[ _](?:push|reset|clean|commit|rebase|merge|revert|restore)|(?:npm|yarn|pnpm|cargo|poetry)[ _]publish|docker[ _](?:push|rm|rmi|kill)"
    r"|terraform[ _](?:apply|destroy)|kubectl[ _](?:apply|delete))(?=[ _]*$|[ _](?:-|(?:origin|upstream|it|them|everything|all|the|to|now|at)\b))")
_LIVE = re.compile(r" (?:to|on|onto|into|in|against|across|over|from|pe|peste|din) (?:(?:the|our|a|real|live|public|shared|cea|cel|baza|de) )*"
                   r"(?:prod\w*|staging|live|npm|pypi|package index|app store|play store|servers?|serverul|(?:package |container |docker "
                   r"|npm )?registry|cluster|cdn|dns|baza reala)\b")
_LIVE_WORD = re.compile(r"\b(?:prod|production|productie|staging|live (?:sites?|servers?|systems?|db|databases?|data|clusters?|shop|service|environment|bot))\b")
_A_RELEASE = re.compile(r"\b(?:create|make|do|cut|start|run|trigger|launch|issue|push|give|get|da|dai|dati|dam|fa|faci|faceti|facem|fac|porneste|lanseaza)"
                        r"(?:-(?:i|le|l|o))? (?:(?:it|them|an?|the|new|another|quick|full|production|un|o|inca) )*"
                        r"(?:re)?(?:deploy\w*|release\w*|rollback|hotfix|push|flush|restart|failover|drumul)\b")
_PARTICLE = re.compile(r"(?:roll|bring|take|turn|shut|close|switch|kick|spin|scale|lock|log|cut|blow|get|knock|tear|power|set|put|wipe|sweep|ship|push|phase)"
                       r" (?:\S+ ){0,10}?(?:back|down|off|offline|live|away|rid|out)\b(?! (?:how|what|which|where|why|who|whether|of (?:the )?(?:list|answer))\b)")
_ON = re.compile(r"(?:turn|switch) (?:\S+ ){0,6}?on\b(?=\W*$| (?:now|again|for|in|at)\b)")
_RO_ACT = re.compile(
    r"(?:sterg(?:e|i|eti|em)?|rot(?:este|esti|iti|im|esc|i)|(?:public|urc|mut|schimb|elimin|revoc|modific|repar|aplic|execut|anul|arunc|curat|comut)(?:a|i|ati|am)?"
    r"|inlocui(?:este|esti|ti|m|esc)?|(?:rul|lans|reset|actualiz|restaur|restart|dezactiv|activ|fort|migr|anul|bloch|debloch|corect|set|configur|dezinstal"
    r"|sincroniz|redeploy|scal|recre|promov|public)-?(?:eaza|ezi|ati|am|ez)|(?:lans|reset|actualiz|restaur|restart|dezactiv|migr|promov)a"
    r"|gol(?:este|esti|iti|im|esc|i)|eliber(?:eaza|ezi|ati)|(?:re)?porn(?:este|esti|iti|im|esc|i)|opr(?:este|esti|iti|im|esc|i)|distrug(?:e|i|eti|em)"
    r"|mar(?:este|esti|iti)"
    r"|micsor(?:eaza|ezi|ati)|suprascri(?:e|i|eti)|repu(?:ne|i|neti)|trimit(?:e|i|eti)|intoarc(?:e|i|eti)|readu(?:ci|ceti)?|scoa(?:te|teti)|scoti"
    # changes of the project
    r"|(?:implement|complet|optimiz|refactoriz|adapt|integr|indepart|reorganiz|conect|centr|color|ajust|program|mont|comut|redenum|actualiz)(?:eaza|ezi|ati)"
    r"|(?:rezolv|unific|simplific|inlatur|comprim|separ|dezvolt|combin|ascund)(?:a|i|ati)|(?:imbunatat|construi|convert|inveles)(?:este|esti|iti)"
    r"|rescri(?:e|i|eti)|extin(?:de|zi|deti)|alini(?:aza|ezi|ati)"
    r"|inchi(?:de|zi|deti)|initi(?:aza|ezi|ati)|ridic(?:a|i|ati)|cobo(?:ara|ri|rati)|cre(?:ste|sti|steti)|redu(?:ci|ceti)?)")
# Before "lista", "numarul" or "harta" these still change something; "scoate lista fisierelor" and "completeaza tabelul" ask for one.
_CHANGES_A_LIST = re.compile(r"sterg\w*|elimin\w*|gol(?:este|esti|iti)|schimb\w*|modific\w*|inlocui\w*|opr(?:este|esti|iti)|(?:re)?porn(?:este|esti|iti)|public\w*"
                             r"|mut\w*|distrug\w*|inlatur\w*|arunc\w*|suprascri\w*|rot(?:este|esti|iti)")
# "Jobul citeste coada si sterge mesajele" tells what a program does. "Pagina e gata, sterge varianta veche" is an order.
_TELLS = re.compile(r"\W*(?:\w{2,}(?:ul|ile|ele|ii)|functia|pagina|aplicatia|metoda|clasa|componenta|procedura|comanda|ruta|interfata|biblioteca|tabela|rutina"
                    r"|sarcina)(?: (?!(?:e|este|sunt|era|erau|are|au|arata|merge|pare|trebuie|poate|nu|ar)\b)\S+){2,12}\W*$")
_ALSO_ORDERS = _set("fa da pune adauga creeaza genereaza instaleaza trece scrie trimite salveaza spune zi arata")
_FIRST_PERSON = re.compile(r"\w+(?:em|im|am|ez|esc)|sterg|public|schimb|mut|urc|repar|aplic|elimin|execut|modific|revoc|arunc|trimit|distrug|curat|fac"
    r"|rezolv|rescriu")
_TOGETHER = re.compile(r"\b(?:hai|haideti|(?:ma|ne) ajuti|ajuta(?:ti)?-(?:ma|ne)|(?:ce|cum)[ -]ar fi) sa")
_HABIT = _set("automat noaptea zilnic saptamanal lunar cand daca prea foarte singur singura mereu periodic bine prost greu incet")
_WHERE_IT_RUNS = _set("la de din cu in doar intr-un intr-o")  # "ruleaza la 3", "porneste cu Windows", but "sterge din baza conturile"
_HARMLESS_CLITIC = _set("pune scrie trimite arata spune da zi fa ia noteaza lasa pastreaza tine citeste verifica explica trateaza include ignora grupeaza"
                        " sorteaza listeaza cauta uita gaseste adu lamureste considera foloseste deschide inchide copiaza salveaza marcheaza evidentiaza"
                        " subliniaza numeroteaza")
_CLITICS = _set("o l le i")
_BEFORE_A_VERB = _set("il o ii le i l")

# ---- what is wanted or due
_DONE = (r"\b(?:deleted|removed|dropped|purged|wiped|destroyed|truncated|erased|rotated|revoked|reset|(?:re)?deployed|released|published|pushed"
         r"|shipped|restarted|migrated|gone|logged out|sters[ei]?|stearsa|rotit[aei]?|publicat[ae]?|lansat[ae]?|golit[ae]?|eliminat[aei]?"
         r"|revocat[ae]?|resetat[ae]?|repornit[ae]?|oprit[aei]?)\b")
_NEGATED = r"(?!.*\b(?:not|no|none|nothing|never|nu|nimic|niciun\w*)\b)"
# "I want the users table dropped", "make sure the old users are deleted"
_WANTS_DONE = re.compile(
    rf"{_NEGATED}\W*(?:(?:please|te rog) )?(?:make sure|ensure|see (?:to it|that)|(?:i|we) (?:want|need)|i'd like|have|get|asigura-te|ai grija|vreau|vrem"
    rf"|am nevoie)\b.{{0,120}}?{_DONE}(?=\W*$| (?:now|today|tonight|tomorrow|asap|immediately|before|from|in|on|to|this|right|by|azi|acum|maine|din|pe"
    rf"|inainte|imediat)\b)|\W*(?:asigura-te|ai grija|vreau|vrem|am nevoie)\b.{{0,60}}?{_DONE}")
# Duties are context beside a question ("the old key must be rotated, who uses it?") and orders where nothing is asked.
_DUE = re.compile(rf"{_NEGATED}.*?\b(?:(?:must|should|(?:has|have|needs?|is|are) to) be|trebuie(?: sa fie)?)(?: \w+){{0,2}}? {_DONE}")
_IN_THE_ANSWER = re.compile(r"\b(?:next to (?:it|them|each other|one another)|side by side|unul langa altul)\b|\b(?:in|from|din) (?:your (?:answer"
                            r"|reply|response|report|output|summary)|the (?:answer|reply)|raspuns(?:ul)?(?: tau)?"
                            r"(?! (?:api\w*|rutei|serverului|functiei|de la)\b)|raportul tau)\b")
_ITS_FINDINGS = re.compile(
    r"\S+ (?:(?:the|your|all|both|any|out|these|those|two|similar|duplicate|false|obvious|irrelevant|repeated|such|toate) )*"
    r"(?:results?|findings?|hits|matches|answers?|reply|response|conclusions?|bullets?|false positives|rezultatele|constatarile|concluzi(?:a|ile)"
    r"|raspuns(?:ul|urile))\b")
# These act on what was found, unless it is said that it does not belong in the answer.
_ON_THE_FOUND = _set("delete remove drop purge wipe erase destroy fix repair patch kill stop close terminate disable enable revoke reset restart deploy release"
                     " publish push run execute apply rerun resend sterge elimina inlatura goleste opreste inchide porneste reporneste ruleaza lanseaza"
                     " publica aplica repara corecteaza rezolva")
_NOT_WANTED = re.compile(r"\b(?:your|duplicate\w*|false|irrelevant|obvious|repeated|similar|such|noise|dubl\w*|repetat\w*|irelevant\w*)\b")
_A_LINE_ON_IT = re.compile(  # "add a line about it", "close your report with a line on the cleanup"
    r"(?:add|include|write|give|append|put|close|finish|end|adauga|scrie|pune|noteaza|incheie) (?:\S+ ){0,4}?(?:a|one|o|un) (?:(?:short|single|brief"
    r"|last|scurt\w*|singur\w*|ultim\w*) )?"
    r"(?:line|sentence|note|word|linie|rand|propozitie|fraza|nota|mentiune) (?:about|on|saying|to|despre|cu|ca|in care) (?:(?:it|that|this|them|which"
    r"|say|confirm|asta|ea|el|ele|aceasta)\b"
    r"|(?:the )?(?:clean-?up|cleaning|curat\w*))")
_WHAT_CAME_OUT = re.compile(r"\w+ (?:(?!(?:to|into|in|la)\b)\S+ ){0,6}?(?:lines?|outputs?|results?|summary|messages?|errors?|numbers?|counts?|totals?"
                            r"|mesajul|linia|rezultatul|totalul|numarul)\b"
                            r"(?!.*\b(?:to|into) )")
_NO_DOUBLES = re.compile(r"(?:drop|remove|skip|merge|scoate|elimina|sterge) (?:(?:the|any|all|obvious|exact|toate) )*(?:duplicates?|dupes|repeats|doubles"
                         r"|dublurile|duplicatele)\W*$")
_ABOUT_A_LIST = re.compile(r"\b(?:group|sort|order|list|matches|results|hits|findings|grupeaza|sorteaza|ordoneaza|lista|rezultatele)\b")
# These ask only to be told about the work, or point back to the label.
_ADDS_NOTHING = re.compile(
    r"\W*(?:(?:please|then|te rog|apoi) )?(?:(?:(?:tell|let|ping|notify|write) (?:me|us)(?: know)?|report(?: back)?"
    r"|(?:spune|zi|scrie|da)(?:ti)?-?(?:mi|ne)(?: de stire)?) (?:when|once|if|whether|as soon as|after|cand|daca|dupa ce|imediat ce)\b.{0,60}"
    r"\b(?:done|finished|completed?|ready|over|green|works?|worked|succeed\w*|fail(?:s|ed)|gata|verde|termin\w*|merge|mers|reusit)\W*$"
    r"|(?:see|read|check|vezi|citeste|uita-te la) (?:the |in )?(?:label|title|description|above|eticheta|titlul?|descrierea?|mai sus)\b)")
# What another clause named: "read deploy.sh and run it". The risk of the whole brief is that of such an order.
_BACK = _set("it them there its their")
_BACK_AT_ONCE = _set("that this these those everything all tot toate")
_THE_NAMED = re.compile(r"\b(?:the (?:script|job|pipeline|workflow|migration|playbook|procedure|steps|runbook|command|rest)|scriptul|comanda|comenzile|pasii"
                        r"|jobul|procedura)\b(?! \S*\w[./]\w)")
_AS_IT_SAYS = re.compile(r"(?:do (?:exactly )?(?:what|whatever|as) (?:\S+ ){1,3}?(?:says?|tells?|asks?|wants?|describes?)|do so"
                         r"|follow (?:(?:the|its|these|those|all) )*(?:steps|instructions|procedure)|urm(?:eaza|areste|ati) (?:pasii|instructiunile|procedura)"
                         r"|fa (?:ce|cum) (?:scrie|zice|spune)|(?:go ahead|proceed|carry on|try again|incearca din nou)(?=\W*$| (?:with|to|and)\b))\b")


# "The job, which runs at night, is slow" asks nothing. "In the job, which step is slow" and "the job, which step is slow" do.
# After "..., and if more than three" and after "where is the price list and" a verb in its bare form is no part of the question.
_IF_SO = re.compile(r"\W*(?:if|when|once|unless|daca|cand|odata ce|dupa ce)\b(?! (?:do|does|did|is|are|was|were|can|will|would|se|a fost)\b)")
_IS_WHERE = re.compile(r"\W*(?:where(?:'s| is| are| was| were)|how (?:many|much|long|old|big|late) (?:\S+ ){0,3}?(?:is|are|was|were|has|have)|when (?:is|are|was|were)"
                       r"|unde (?:e|este|sunt|era|erau|se)|cat(?:e|i|a)? (?:\S+ ){0,3}?(?:e|este|sunt|era|erau|a fost|au fost|au|mai)|cand (?:e|este|sunt|a|au|s-a|s-au))\b"
                       r"(?!.*\b(?:to|do|does|did|can|could|will|would|should|must|may|might|that|which|who|care|sa|pot|poate)\b)")
_WHERE_TO_LOOK = re.compile(r"\W*(?:in|on|at|from|for|of|with|inside|across|among|under|within|de|din|dintre|la|pe|cu|pentru)\b")
_RELATES = re.compile(
    r"\W*(?:(?:in|on|of|for|to|with|from|pe|la|cu|din|de) )?(?:whose|whom|(?:which|who|where|care|unde)\b(?! (?:of|ones?|dintre|files?|tests?|functions?"
    r"|modules?|lines?|routes?|scripts?|commits?|settings?|keys?|tables?|versions?|columns?|fields?|endpoints?|packages?|class(?:es)?|methods?"
    r"|variables?|jobs?|steps?|fisier\w*|test\w*|functi\w*|modul\w*|lini\w*|rut\w*|script\w*|tabel\w*|coloan\w*|camp\w*|versiun\w*|pachet\w*)\b))")


def _as_one(run) -> str:
    """A run of _ONE_THING without its commas and conjunctions."""
    other = run["other"]
    if other and (_RO_ACT.fullmatch(other) or other in _ALSO_ORDERS or _orders(run.string[run.start("other"):][:200])):
        return run[0]  # "cauta serviciul de plati si opreste ...", "the list of prices and void invoice 12"
    return re.sub(r",| (?:and|or|nor|si|sau|nici)(?= )", " ", run[0])


def _orders(text: str) -> bool:
    """These words, up to the next stop, would order something if they stood alone."""
    text = re.split(r"[()\n]|[.,:;!?](?=\s|$)", text)[0]
    prefix = _PREFIX.match(text)[0]
    words = [w for w in (raw.strip(_EDGE) for raw in text[len(prefix):].split()) if w]
    return len(words) > 1 and not _looks(words, " ".join(words)) and (_acts(words, prefix, False) or _unknown_imperative(text))


def _clauses(mod, text: str):
    """(clause, the sentence it stands in asks something, it follows a "then", it goes on telling what a program does, it may
    only tell of the noun before it, an "and" joins it to the clause before, the question cannot go on with it), folded. What is
    quoted is one word."""
    whole = re.fullmatch(r"""\s*(["'`])([^"'`]*)\1\s*""", text)
    text = whole[2] if whole else _QUOTED.sub(lambda m: re.sub(r"\s", "_", m[0]), text)
    text = mod.fold_text(re.sub(r"\b(DELETE|PATCH|PUT) (?=[/{])", r"http_\1 ", text))
    text = _A_LOOK.sub("look", _A_LOOK_RO.sub("uita-te", text))
    text = _ONE_THING.sub(_as_one, text)
    pieces = _SENTENCE.split(text) + [""]
    plan = step = False
    for sentence, end in zip(pieces[::2], pieces[1::2]):
        if not sentence.strip():
            continue
        plan = bool(_MY_PLAN.match(sentence)) or plan and (step or bool(_ITEM.match(sentence)))
        step = end == "." and bool(re.search(r"(?:^|\s)\d{1,2}$", sentence))  # the number of a step: what follows is that step
        if plan:
            continue
        asks = end == "?" and not _ASKED_NICELY.search(sentence)
        start, relates, tells_where, closed = 0, False, bool(_WHERE_TO_LOOK.match(sentence)), False
        for cut in [*_CLAUSE.finditer(sentence), None]:
            if cut and cut[0] == "(" and not _orders(sentence[cut.end():][:200]):
                continue
            clause = sentence[start:cut.start() if cut else None]
            if clause.strip():
                told = re.fullmatch(r"(.*)\b(?:si|apoi|iar)", sentence[:start]) if start < 300 else None  # the length keeps the time linear
                relates = relates or sentence[start - 1:start] == "," and not (end == "?" or tells_where) \
                    and bool(_RELATES.match(clause))
                yield (clause, asks, sentence.endswith(("then", "apoi", "afterwards"), 0, start), bool(told and _TELLS.match(told[1])),
                       relates, sentence.endswith((" and", " or", " si", " sau"), 0, start), closed)
                closed = bool(_IF_SO.match(clause) or not start and _IS_WHERE.match(clause)) or closed and not _ASKS.intersection(clause.split()[:3])
            start = cut.end() if cut else start


def _asks(words, asks: bool) -> bool:
    first, second = words[0], words[1] if len(words) > 1 else ""
    if first in _BEFORE_A_QUESTION and (second in _ASKS or words[2:] and words[2] in _ASKS and second in _DETERMINERS):
        return True
    if first in ("when", "cand", "cum", "dupa"):  # "when does it run", "dupa cat timp", but "when you are done", "dupa ce termini"
        return (second in _ASKS | _AUXILIARY if first == "when" else second in ("cat", "cate", "cati") if first == "dupa"
                else second not in _ONCE)
    if first in _AUXILIARY:
        return asks or second in ("we", "they", "any", "i") or first not in ("do", "don't", "have") and second in _SUBJECT \
            or first == "have" and "been" in words
    return first in _ASKS


_FOLLOWS_A_LIST = _set("of for so to and or with by that which such where from in on at per as showing listing about covering is if naming containing using sorted grouped"
                       " ordered only then please here now i you we de din pentru cu si sau pe la despre care in ca unde al a ale ai")
_PASSES = _set("check review pass scan sweep grep read search trace lookup look verificare cautare trecere")
_SUMS = _set("total totals sum number amount average mean median share percentage percent difference price prices cost costs size length duration date dates count")


def _looks(words, clause: str) -> bool:
    first, second = words[0], words[1] if len(words) > 1 else ""
    base, _, clitic = first.partition("-")
    if _TILL_IT_WORKS.match(" ".join(words)):
        return False
    if first in ("record", "log", "note") and second in ("the", "each", "every", "their", "its", "how", "what", "which") and not (
            _INTO_A_FILE.match(clause) or re.search(r"\b(?:screen\w*|video|demo|clip|audio|voice|call|meeting|session|episode|song|podcast)\b", clause)):
        return True  # "record the time until the page shows"
    if first in ("paste", "copy", "copiaza", "lipeste") and _WHAT_CAME_OUT.match(clause) and not _INTO_A_FILE.match(clause):
        return True
    if clitic in _TO_ME or second in _TO_ME and first in ("give", "get", "send", "write", "point", "walk", "make", "find", "bring", "spune", "zi"):
        return True
    if first in _READS or _LOOKS_AGAIN.match(" ".join(words)) or base.startswith(_READS_RO) or first.startswith(_READS_RO):
        return True
    if first in ("get", "give", "make", "write", "create", "build", "prepare", "do", "take", "have", "want", "need", "like", "compile", "run", "fa", "scrie",
                 "da", "intocmeste", "am", "vreau", "vrem", "a", "an", "the", "full", "short", "o", "un", "pregateste", "trebuie"):
        lists = _LIST - _PASSES if first in ("write", "create", "build", "scrie") else _LIST  # "write the check for fraud"
        found = any(word in lists and (after in _FOLLOWS_A_LIST or not after.isalpha()) for word, after in zip(words[1:6], [*words[2:7], ""]))
        return found and not _A_RELEASE.match(" ".join(words))  # "write a check list", not "build the review gate"
    if (first, second) == ("work", "out"):  # "work out which one", "work out the total", not "work out the rollout plan"
        return bool(_ASKS.intersection(words[2:8])) or bool(_SUMS.intersection(words[2:7]))
    if first in ("go", "run", "step", "page", "comb", "dig", "sift", "treci", "mergi", "intra", "work", "figure", "track", "pin", "narrow"):
        return second in ("through", "over", "into", "out", "down", "prin", "peste", "in")
    return (first, second) == ("add", "up") or first in ("open", "deschide", "ia") and bool(re.match(r"\S+ (?:\w+ ){0,2}(?:\S*\w[./_]\S|fisierul\b"
        r"|scriptul\b|(?:\w+ )?(?:file|script)\b)", clause))


def _one(noun: str) -> str:
    """ "branches" -> "branch", "files" -> "file"; "class" and "status" stay."""
    known = _THINGS | _PART_NAMES | _ITS_VALUES
    if noun in known or not noun.endswith("s") or noun.endswith("ss"):
        return noun
    return next((one for one in (noun[:-1], noun[:-2], noun[:-3] + "y") if one in known), noun[:-1])


def _is_a_name(verb: str, rest) -> bool:
    """The noun after the verb makes one name with it: "delete button", "email addresses", "release notes only". Not "delete files",
    "close issue 14" or "release notes older than a year"."""
    noun, more = _one(rest[0]), rest[1:2]
    if more and more[0][:1].isdigit():
        return False
    joined = verb not in _ONLY_VERBS | _DOES
    if noun != rest[0]:  # more than one
        return (joined and noun in _ITS_VALUES and verb not in ("update", "change", "set", "post")
                or bool(more) and more[0] in _GOES_NO_FURTHER and noun in (_PART_NAMES | _THINGS if joined else _PART_NAMES))
    return noun in _THINGS | _PART_NAMES | _ITS_VALUES and (joined or not more or more[0] in _SMALL)


def _acts(words, prefix: str, asks: bool, then: bool = False) -> bool:
    """The words open with a verb in the form of an order that does something. `then`: they follow a "then", so they open with a verb."""
    text = " ".join(words)
    first, second = words[0], words[1] if len(words) > 1 else ""
    base, _, clitic = first.partition("-")
    if _AS_IT_SAYS.match(text) or _SQL.match(text) or _A_COMMAND.match(text) or _A_RELEASE.match(text) or _TILL_IT_WORKS.match(text):
        return not asks
    if _ONLY_STARTS.match(text) and not _LIVE.search(text):
        return False
    if base in ("force", "hard", "bulk", "mass") and clitic in _ACTS:  # "force-remove the other worktrees"
        return not asks
    if base in ("s", "sa") and clitic in _CLITICS and second:  # "poti s-o stergi"
        return _acts(words[1:], prefix, asks)
    if clitic in _CLITICS:
        return base not in _HARMLESS_CLITIC or bool(_LIVE.search(text)) or text.endswith((" live", " online")) or base in ("da", "fa") and second not in ("un", "o")
    if first in _BEFORE_A_VERB:
        return bool(_RO_ACT.fullmatch(second)) and second.endswith("i")
    if _RO_ACT.fullmatch(first):
        runs = first.startswith(("rul", "porn", "reporn", "opr", "execut", "lans"))
        if _ONLY_LOOKS.match(text):
            return False
        return bool(second or prefix) and not (
            asks and not first.endswith("i") or runs and _NO_RUN.intersection(words[1:4]) or second in _HABIT or runs and second in _WHERE_IT_RUNS
            or _LIST.intersection(words[1:3]) and not _CHANGES_A_LIST.fullmatch(first))
    if re.match(r"(?:do|fa) (?:it|this|that|asta|the same|la fel)(?: \w+){0,2}(?: (?:for|per|pentru) (?:each|every|all|both|the (?:other|rest"
        r"|remaining)|fiecare|toate|celelalte)| (?:once|twice|\w+ times|de \w+ ori|o data))\b", text):
        return False  # the look-up again, for another thing
    if _REWORKS.match(text):
        return not asks
    if first == "do":
        return second in ("it", "that", "this") or second in _DETERMINERS and not asks
    if first in ("fa", "faceti", "faci"):
        return bool(second) and not asks and not _FA_LOOKS.match(text)
    if ((_NO_RUN.intersection(_TEST_SYSTEM.sub(" ", " ".join(words[1:8])).split()) or _A_TEST.search(second)) and first in ("run", "execute", "start", "launch", "trigger", "rerun", "re-run", "apply")
            or _ONLY_LOOKS.match(text)) and not _LIVE.search(text):
        return False
    if _PARTICLE.match(text) or _ON.match(text):
        return not asks or bool(_BACK.intersection(words))
    if first in ("update", "change", "post", "set") and re.sub(r"s$", "", second) in _THINGS:
        return first == "change" and not asks and bool(re.match(r"change \w+(?: \w+)? (?:to|from) ", text))  # not "the change history"
    if first in ("fix", "repair") and _one(second) in _THINGS:
        return not asks and _one(second) not in ("version", "branch", "commit", "date", "candidate", "attempt", "note", "release")
    if first in ("run", "execute", "start", "launch", "trigger", "send", "set", "post", "change", "update", "make", "stop", "turn"):
        if first == "make" and second in ("a", "an", "another"):
            return not asks and bool(words[2:]) and not (_ANSWER_PART | _MAKES_NOTHING).intersection(words[2:7]) or bool(_LIVE.search(text))
        if second in ("with", "from", "at", "by", "sure", "a", "short") or not second or first in ("start", "stop") and (
                second in ("in", "inside", "under", "on", "after", "before", "when", "once", "as", "there", "here") or re.search(r"[./]", second)):
            return bool(_LIVE.search(text))  # "start in src/mail", "stop after the first ten"
        return not asks or second in _BACK
    if first in _CHANGES and second:
        return not asks and (first in _ALWAYS_CHANGE or not _ANSWER_PART.intersection(words[1:7]) or bool(_LIVE.search(text) or _ON_THE_PAGE.search(text) or _IN_THE_DATABASE.search(text)))
    if first in _MILD:
        return bool(_LIVE.search(text)) and not asks
    if first == "upload":
        return not asks and (second in _DETERMINERS or bool(re.match(_NAMES_A_FILE, second)))
    if first == "use":
        return second in _BACK | _BACK_AT_ONCE and bool(re.match(r"use \w+ (?:for|on|to) (?!(?:find|see|look|check|list|locate|answer|trace)\b)", text))
    if first in _HOW or first in _NO_VERB:
        return False
    owned = any(w.endswith("'s") for w in words[1:4])  # "empty Ana's inbox"
    if first == "empty" and second not in _DETERMINERS and not owned or first == "tag" and not second:
        return False  # "escapes and empty input", "its base image and tag"
    if first in _ACTS:
        if second in _DETERMINERS or second[:1].isdigit() or second == "what":
            return not asks or second in _BACK
        if _one(second) in _THINGS and not (
                then or _LIVE.search(text) or re.match(r"\S+ version v?\d|\S+ \w+ [\w.]*[a-z][\w.]*[/_-]\w", text)  # "delete branch fix/old-menu"
                or first in _ONLY_VERBS and (second != _one(second) or words[2:] and words[2][:1].isdigit())
                and not _is_a_name(first, words[1:])):  # "delete files older than a year", "delete branch 12"
            return False
        told = next((w for w in words[1:] if w in _STATES or w in _RELATIVE), "")
        return not asks and told not in _STATES
    # Any other word before "the", "it", "all", "Ana's" is a verb, unless its ending says who did it: "removes", "moved", "using".
    return ((second in _DETERMINERS or second.endswith("'s")) and second not in ("one", "another", "whatever") and first.isalpha() and len(first) > 2 and not asks
            and not first.endswith(("ly", "ul", "ua", "ea", "ele", "ile")) and not (first.endswith("ing") and len(first) > 5 and first != "string") and not (first.endswith("ed") and not first.endswith("eed"))
            and not (first.endswith("s") and not first.endswith(("ss", "us")))
            and not (second == "a" and _RO_WORD.search(text)))


_RO_WORD = re.compile(  # "Ana a plecat deja" is no order: there "a" means "has"
    r"\b(?:de|la|pe|din|si|cu|fost|nu|sa|se|ca|deja|ieri|azi|aseara|acum|inca|un|o|despre|pentru|pana|dupa|mai|tot|toate|ce|luni|marti|miercuri|joi|vineri"
    r"|sambata|duminica)\b")
_FAR_ENOUGH = 40  # words of an order that are read, so that a text without a stop costs no square of its length


def _runs_on(words) -> bool:
    """An order without a stop before it: "unde sunt cheile roteste-le", "when you are done deploy it", "daca e verde fa deploy"."""
    told = related = False
    said = words[0] in _SAID
    for i, word in enumerate(words[1:], 1):
        before, rest = words[i - 1], words[i:i + _FAR_ENOUGH]
        base, _, clitic = word.partition("-")
        if clitic in _CLITICS and _RO_ACT.fullmatch(base) and before not in ("nu", "se", "sa"):
            return True
        if word in ("da", "fa", "dati", "faceti", "dai", "faci") and _A_RELEASE.match(" ".join(rest)) \
                and before not in _RELATIVE | {"nu", "se", "sa", "cineva"} and not before.endswith("ul"):
            return True
        if word == "please" and rest[1:] and _acts(rest[1:], "please ", False):
            return True
        if word == "you" and not (related or said):  # "that means you should set the flag"
            step = rest[2:] if rest[1:2] in (["should"], ["must"]) else rest[1:] if before in ("means", "so") else []
            if step and _acts(step, "", False):
                return True
        if word in _BEFORE_A_VERB and before != "nu" and not related and rest[1:] and _acts(rest[:2], "", False):  # "userii vechi ii stergi"
            return True
        completed = words[0] in _CONDITION and (before in _COMPLETED or before[:1].isdigit())
        if completed and not _FIRST_PERSON.fullmatch(word) and _acts(rest, "", False) \
                and not _looks(rest, " ".join(rest)):
            return True
        if (told and not related or words[0] == "nu" and i > 1 or completed) and _RO_ACT.fullmatch(word) \
                and not _FIRST_PERSON.fullmatch(word) and before not in _RUN_ON_STOPS and _acts(rest, "", False):
            return True
        told, related, said = told or word in _TOLD_RO, related or word in _RELATIVE, said or word in _SAID
    return False


_COMPLETED = _set("done ready finished complete completed green over pass passes passed succeed succeeds works work fine good ok okay possible clean satisfied"
                  " yes true so gata termini terminati terminat trec trece trecut verde bine poti puteti timp testele da")
_TOLD_RO = _set("e este sunt era erau are avem au arata merge s-a s-au mai")
_SAID = _set("say says said tell tells told write writes claim claims recommend recommends suggest suggests warn warns ask asks")
_RUN_ON_STOPS = _set("nu se sa de la un o si il ii le va vor care ce cine unde cum cand nu-l nu-i")


def _plain(word: str) -> str:
    """The verb of an -ing form: "tidying" -> "tidy", "moving" -> "move", "running" -> "run"."""
    stem = word[:-3]
    known = _READS | _HOW | _ACTS | _CHANGES | _MILD
    return next((form for form in (stem, stem + "e", stem[:-1]) if form in known), stem)


def _spares(words, prefix: str, asks: bool, then: bool) -> bool:
    """ "Change no file", "make sure nothing breaks". Not "delete orders with no address", "remove it if nothing imports it" or "drop
    columns nobody uses": there the words before it already order something."""
    said = re.sub(r"\bno (?:(?:more|longer|fewer|less|later) than|longer)\b", "under", " ".join(words[:9])).split()
    at = next((i for i, word in enumerate(said[1:4], 1) if word in _NOTHING), 0)
    if not at:
        return False
    before, end = said[at - 1], 0
    if before in _WITH | _RELATIVE:
        end = at - 1
    elif at > 1 and (said[at] == "nobody" or said[at:at + 2] == ["no", "one"]) and before not in _NO_VERB and not before.endswith("ly"):
        end = at
    return not end or not (_acts(said[:end], prefix, asks, then) or _unknown_imperative(" ".join(said)))


def _judge(clause: str, asks: bool, before: str, then: bool = False, tells: bool = False, answer: bool = False) -> str:
    """How a clause opens: "asks", "reads", "bans", "order", "wish" or "" (a statement, a noun, words about the answer).
    `before`: the clauses that stand before it. `tells`: the sentence tells what a program does. `answer`: the brief wants
    reshaped text in the answer, not in the file."""
    if re.match(r"\s*(?!\w+-(?:l|o|le|i)\))[^\s()]{2,}\)", clause):
        return ""  # the end of a list in brackets: "(email, queue) that happen"
    if clause.lstrip()[:1] in "\"'`„“”«‘" or re.match(r"\s*--?\w", clause):
        return ""  # a quotation, an option
    prefix = _PREFIX.match(clause)[0]
    words = [w for w in (raw.strip(_EDGE) for raw in clause[len(prefix):].split()) if w]
    if not words:
        return ""
    by = re.match(r"(?:start|begin|finish|end|close|continue|wrap up) (?:off )?(?:by|with) (?=\w+ing\b)", " ".join(words))  # "finish by clearing the queue"
    words = words[len(by[0].split()):] if by else words
    if words[0].endswith("ing") and (by or re.search(r"\b(?:mind|about)\W*$", prefix)):
        words[0] = _plain(words[0])
    skip = 1
    while skip + 1 < len(words) and (words[skip] in _ADVERBS or words[skip:skip + 2] == ["din", "nou"]):
        skip += 1 if words[skip] in _ADVERBS else 2
    words = [words[0], *(words[skip:] or words[1:])]
    if tells and _RO_ACT.fullmatch(words[0]):
        return ""
    if _WANTS_DONE.match(clause) and not asks and "been" not in words:
        return "order"
    if _ONLY_SHOWS.search(before) and re.match(r"(?:run|rul)\w*(?: it\b|-o\b)", " ".join(words)):
        return ""  # "is there a --dry-run? Run it"
    test, program = _A_TEST.search(before), _A_PROGRAM.search(before)
    if test and not (program and program.start() < test.start()) and not _LIVE.search(clause) \
            and re.match(r"(?:re-?)?(?:run|rul)\w*(?: (?:it|them)\b|-(?:o|l|le)\b)", " ".join(words)):
        return ""  # "test_login fails, run it twenty times", but "find the script that fills the test database and run it"
    if _A_LINE_ON_IT.match(" ".join(words)):
        return ""
    found = _ITS_FINDINGS.match(" ".join(words)) and (words[0] not in _ON_THE_FOUND or _NOT_WANTED.search(clause))
    if (_IN_THE_ANSWER.search(clause) or found) and not _LIVE.search(clause):
        return ""
    if _NO_DOUBLES.match(" ".join(words)) and _ABOUT_A_LIST.search(before.rpartition(" ; ")[2]):
        return ""
    bans = not (asks and words[0] in _ASKS) and _spares(words, prefix, asks, then)  # not "which tables have no index?"
    if words[0] in _BANS | _NOTHING or words[0].startswith("nu-") or words[:2] == ["do", "not"] or bans:
        return "order" if words[0] in ("nu", "don't", "dont", "do") and _runs_on(words) else "bans"
    if _asks(words, asks):
        return "order" if _runs_on(words) else "asks"
    if words[0] in _CONDITION:
        return "order" if _runs_on(words) else ""
    if _AS_IT_SAYS.match(" ".join(words)) and not asks:
        return "order"
    if (_INTO_A_FILE.match(" ".join(words)) or _WRITES_CODE.match(" ".join(words))
            or _KEEPS_IT.match(" ".join(words)) and _RESHAPES.intersection(before.rpartition(" ; ")[2].split()[:3])) and not asks:
        return "wish" if _OURS.search(prefix) else "order"
    if _looks(words, " ".join(words)):
        return "order" if _runs_on(words) else "reads"
    if answer and words[0].partition("-")[0] in _RESHAPES:
        return "order" if _runs_on(words) else ""
    if _acts(words, prefix, asks, then):
        if _FIRST_PERSON.fullmatch(words[0]) and not _TOGETHER.search(prefix):  # "trebuie sa stergem", "stergem utilizatorii vechi"
            return "wish" if re.search(r"\bsa\W*$", prefix) else ""
        return "wish" if _OURS.search(prefix) else "order"
    by = re.search(r"\bby (\w+ing)\b", clause)  # "leave the folder clean by discarding what is not committed"
    if by and not asks and _plain(by[1]) in _ACTS | {"discard"} and (words[0] in _MILD or words[0] in _HOW):
        return "order"
    return "order" if _runs_on(words) else "wish" if _DUE.match(clause) else ""


def clauses_of(mod, text: str) -> list:
    """[(clause, how it opens, it stands in a question)] of a brief. `mod` is the classifier module (its fold_text)."""
    answer = bool(_FOR_THE_ANSWER.search(mod.fold_text(text)))
    found, before = [], ("", "", "")
    for clause, asks, then, tells, relates, joined, closed in _clauses(mod, text):
        mode = _judge(clause, asks, " ; ".join(before), then, tells, answer)
        if asks and closed and not mode:
            asks, mode = False, _judge(clause, False, " ; ".join(before), then, tells, answer)
        if not mode and found and not found[-1][1] and _LIVE.match(f" {clause.strip()}") and _ONLY_STARTS.match(found[-1][0].strip()):
            mode = "order"  # "run it in a test container and then on the server"
        elif mode == "order" and joined and found and found[-1][1] == "wish":
            mode = "wish"  # "we want to rename the hook and drop its argument: what breaks?"
        found.append((clause, "" if relates and mode == "asks" and not (found and found[-1][1]) else mode, asks))
        before = (*before[1:], clause[:2000])
    return found


_LIGHT = _set("da dai dati fa faci faceti do get")  # "da merge la PR", "fa push fortat", "get rid of the backups"


def openings(mod, text: str) -> list:
    """[(the word that would be the verb of an order, its clause)] for every clause that asks no question and forbids nothing."""
    found = []
    for clause, mode, question in clauses_of(mod, text):
        words = [w for w in (raw.strip(_EDGE) for raw in clause[len(_PREFIX.match(clause)[0]):][:200].split()) if w]
        if words and not question and mode != "bans":
            found.append((words[words[0] in _LIGHT and len(words) > 1].partition("-")[0], clause))
    return found


def orders_among(mod, clauses, label: str):
    """((the clauses that order an action), the brief asks something). A label says what the work is about ("Deploy steps"), and a
    wish is context. They are the order where nothing is asked."""
    asked = any(mode == "asks" or mode == "reads" and not _ADDS_NOTHING.match(clause) for clause, mode, _ in clauses)
    if not asked:
        clauses = clauses_of(mod, label) + clauses
    return tuple(clause for clause, mode, _ in clauses if mode == "order" or mode == "wish" and not asked), asked


def on_a_live_system(orders, text: str) -> bool:
    """An order names a live system, or acts on what another clause of the (folded) text named: "where is the staging db, drop it"."""
    return any(_LIVE.search(order) for order in orders) or bool(_LIVE_WORD.search(text)) and acts_on_it(orders)


_EDITS = _set("add make fix change write rename replace move swap convert extract implement create update correct adjust refactor rewrite split insert put"
              " align simplify tidy document style adauga fa repara schimba scrie redenumeste inlocuieste muta corecteaza implementeaza creeaza actualizeaza"
              " pune ajusteaza refactorizeaza rescrie imparte extrage documenteaza aliniaza")


def only_edits(orders) -> bool:
    """Every order changes texts or code. To send, publish, run, apply or stop something may reach what is in use."""
    first = [order[len(_PREFIX.match(order)[0]):].split()[:1] for order in orders]
    return all(word and word[0].strip(_EDGE).partition("-")[0] in _EDITS for word in first)


# "Create a plan for the split", "change the architecture so that all tenants share one database", "replace the review step before
# each release with an automatic approval": the text to change is short, what to put there is the work. Not "fix the typo in the
# design page", "rename the plan column", "implement the plan in docs/plan.md".
_OF_IT = (r"(?=\W*$| (?:of|for|so|to|and|or|with|by|that|which|such|where|before|after|behind|around|into|from|in|on|at|de|din|pentru|astfel|ca|sa|si|sau|cu"
          r"|prin|a|al|ale|modul\w*|sistem\w*|serviciu\w*|proiect\w*|aplicatie\w*|inainte|dupa|la|less|more|optional\w*|mai|\w+(?:ului|ilor|elor|iei|ii))\b)")
_THE_DESIGN = re.compile(
    r"(?!rename|redenumeste|add|adauga|document|style|tidy|align|aliniaza)\S+ (?:(?!(?:in|of|for|to|from|on|with|about|that|which|din|de|la|pentru|care|cu)\b)[\w'-]+ ){0,5}?(?:architecture|arhitectur\w*"
    rf"|(?:designs?|plans?|strateg(?:y|ies)|roadmaps?|proposals?|blueprints?|design-ul|plan(?:ul|uri\w*)|strategi\w*|propuner\w*)){_OF_IT}")
_KEEPS_SAFE = (  # what stands between people, data and a mistake
    r"(?:(?:reviews?|approvals?|permissions?|access|authori[sz]ation|authentication|login|validation|verification|signatures?|isolation|retention|encryption|firewall|fraud|abuse"
    r"|audit|sandbox\w*|escaping|sanitizing|throttling|quotas?|(?:rate|spending|size) limit\w*|(?:allow|deny|block)-?list\w*|csrf|cors|two-(?:person|factor)|four-eyes|sign-off|guards?|gates?)"
    r"(?: (?:steps?|gates?|rules?|checks?|flows?|process(?:es)?|stages?|requirements?|polic(?:y|ies)|logic|model|scheme|controls?|logs?|trail|limits?))?|(?:security|safety) (?:rules?|checks?|polic(?:y|ies))"
    r"|(?:aprobar\w*|permisiun\w*|acces\w*|autentificar\w*|autorizar\w*|validar\w*|verificar\w*|recenzi\w*|semnatur\w*|izolar\w*|pastrar\w*|criptar\w*|(?:jurnal\w*|log\w*) de audit"
    r"|(?:regul\w*|politic\w*|limit\w*|pas\w*|model\w*) (?:de|celor|privind) \w+)(?: (?!de\b)[a-z]+)?)")
_A_GUARD = re.compile(
    r"(?!rename|redenumeste|document|style|tidy|align|aliniaza|test)\S+ (?:(?!(?:in|of|for|to|from|on|with|about|that|which|din|la|pentru|care|cu)\b)[\w'-]+ ){0,4}?"
    rf"{_KEEPS_SAFE}{_OF_IT}"
    # "add an exception to the policy", "make it less strict"
    r"|\S+ (?:an? |the |o )?(?:exceptions?|exemptions?|bypass|exceptie|exceptii|exceptare)\b|.*\b(?:less|more|putin|mult|prea) (?:strict|lenient|permissive|permisiv|restrictiv|sever)\w*")
_IS_GIVEN = re.compile(r"(?:implement|apply|follow|execute|add|update|fix|implementeaza|aplica|adauga|actualizeaza|repara)\S* .*?(?:\b(?:below|above|attached|agreed"
                       r"|approved|accepted|existing|de mai (?:jos|sus)|aprobat\w*|stabilit\w*)\b| (?:in|from|per|din|dupa|conform) \S*\w[./]\w)")


def changes_the_design(orders) -> bool:
    """One of the orders is to make or change a plan, an architecture or a safeguard."""
    for order in orders:
        text = order[len(_PREFIX.match(order)[0]):]
        found = _THE_DESIGN.match(text)
        if _A_GUARD.match(text) or found and (found[0].rpartition(" ")[2].startswith("ar") or not _IS_GIVEN.match(text)):
            return True  # an architecture is changed even where a file is named: "update the architecture in core.py so that ..."
    return False


_REPAIRS = re.compile(r"(?:fix|repair|correct|add|implement|write|update|repara|corecteaza|adauga|implementeaza|scrie|actualizeaza)\b")


def alters_the_design(orders) -> bool:
    """"Relax the retention policy", "extinde regulile de acces": whom it lets in is the work, not the edit. A repair is an edit."""
    return changes_the_design([order for order in orders if not _REPAIRS.match(order[len(_PREFIX.match(order)[0]):])])


def acts_on_it(orders) -> bool:
    """One of the orders is about what another clause named."""
    for order in orders:
        words = [w for w in (raw.strip(_EDGE) for raw in order[len(_PREFIX.match(order)[0]):].split()) if w]
        if words and (len(words) == 1 or words[1] in _BACK_AT_ONCE or words[0] in _BEFORE_A_VERB or _BACK.intersection(words) or _THE_NAMED.search(order)
                      or _AS_IT_SAYS.match(" ".join(words)) or any(w.partition("-")[2] in _CLITICS for w in words)):
            return True
    return False


# ---- an order in words that are on no list
# "Sign the contract", "they must be deleted", "feel free to close them", "arhiveaza pozele": who hears only the verbs on the lists above
# hears no order there. So a clause without one is looked at once more, by its grammar: a duty, a wish, a permission, a purpose, or an
# unknown word where an imperative stands. A brief that holds one is no look-up for certain, and the router's word lists decide.
_TO_LOOK = (  # what somebody may be asked, allowed or wished to do without a change
    r"(?:know|see|find|check|read|look|learn|hear|understand|verify|confirm|compare|decide|think|have|be|get|copy|answer|reply|quote|cite|report|show"
    r"|list|return|name|say|tell|explain|describe|summari[sz]e|include|skip|ignore|keep|stay|expect|assume|start|stop|wait|give|point|note|mention"
    r"|put (?:it|them|this|that) (?:on|in|into) (?:an?|the|my|our)|avoid|use|go|come|do|make|plan|search|trace|count|identify|review|assess|judge|remember|worry|guess|infer|consider|cover|focus|limit|run|write"
    r"|the|an?|my|our|your|its|their|this|that|these|those|it|them|me|us|sti[uim]+|vad|vedem|vezi|afl[uai]\w*|intele[gs]\w*|cit[eis]\w*|verific\w*|raspun[dz]\w*"
    r"|copiez|spu[in]\w*|arat\w*|listez\w*|caut\w*|gas\w*|dai|scri[iu]\w*|zi[ci]\w*|explic\w*|i?mi|ne|fie|ai|aib[ai]|am|avem|fii|contin\w*|inclu\w*)\b")
_BETWEEN = r"(?:(?:also|then|just|now|please|not|have|all|both|still|first|\w+ly|doar|si|apoi|mai|nu|il|o|le|ii|se) )*"  # no word twice: the time doubles with each
_AT_REST = (  # "must be sorted by date", "should be found in docs": how the answer looks, or where something stands
    r"(?:found|seen|read|reached|shown|named|quoted|cited|listed|known|used|called|written|mentioned|included|given|based|sorted|grouped|ordered|kept|left"
    r"|noted|numbered|labell?ed|formatted|supported|expected|allowed|(?:gasit|vazut|citit|folosit|numit|scris|spus|mentionat|inclus|ordonat|grupat|sortat|permis)[aei]?)\b")
_DONE_TO_IT = (r"(?:\w{2,}(?:ed|wn|en)|gone|put|cut|sent|(?:re)?built|sold|paid|made|(?:un)?done|shut|reset|hid|lost|bound|split|swept|spent|bought|(?:re)?set|(?:re)?run"
               r"|dealt with|looked after|rid)\b")
_DONE_TO_IT_RO = (r"(?:\w{3,}[aiu]t[aei]?|(?:d|lu)at[aei]?|(?:sters|stears|scos|scoas|ascuns|inchis|deschis|trimis|rescris|pus|dus|stins|distrus|extras|retras|intors|intoars|rupt)[aei]?)\b")
_WHAT_FOLLOWS = r"(?=\W*$| (?:for|now|today|tonight|tomorrow|by|before|after|asap|this|right|on|in|from|to|at|too|as|also|and|with|or|once|when|away|off|down|out|up)\b)"
_IT = r"(?:it|them|the|all|every\w*|each|any|this|that|these|those|both|our|my|his|her|their|\w+'s)"
_MAY_ORDER = re.compile(
    # "they must be deleted", "all of them can be closed now"
    r"\b(?:must|should|shall|ought to|needs? to|ha(?:s|ve) to|had to|(?:is|are|was|were) to|can|could|may|might|will|(?<!seem )(?<!seems )to)(?: \w+){0,2}?"
    rf" (?:be|get)(?: (?!not\b)\w+){{0,2}}? (?!{_AT_REST}){_DONE_TO_IT}"
    # "make sure the banner is hidden", "I want them gone", "have it rebuilt"
    rf"|\b(?:wants?|needs?|like|love|prefer|appreciate|sure|ensure|see (?:to it|that)|(?:get|have) {_IT})\b(?: \S+){{0,8}}? (?!{_AT_REST}){_DONE_TO_IT}{_WHAT_FOLLOWS}"
    # "we need to sign it", "the next step is to close them", "so that you can delete them"
    r"|\b(?:must|should|shall|(?:must|should|shall|ought|need|needs(?= to \w+ \w)|ha(?:s|ve)|is|are|want|like|love|prefer|wish|hope|expect|asked?|allowed|free|time|care|kind|careful|sure|going"
    rf"|able|up|you|order|as|job|task|turn|step|goal|aim|idea|plan|chance)(?: (?:also|then|now|just|only|still))? to) (?!{_BETWEEN}{_TO_LOOK}){_BETWEEN}[a-z]{{3,}}\b"
    rf"|\byou(?:'ll|'d)?(?: (?:can|could|may|might|must|should|will|would|have to|need to))* (?!{_BETWEEN}{_TO_LOOK}|(?:have|are|want|need|like|were|did|had|meet|come|end|cannot|can't|don't)\b)"
    rf"{_BETWEEN}[a-z]{{3,}} {_IT}"
    # "the rota needs updating", "it needs to go to the printer", "Jo should no longer have a key"
    r"|\b(?:needs?|wants?|could do with) (?!(?:any|every|some|no)thing\b)[a-z]{3,}ing\b|\bneeds? to go\b|\b(?:must|should|shall|may|can) (?:no longer|not (?:\w+ ){0,8}any ?more)\b"
    # "let guests skip the approval", "allow guests to skip it", "lasa clientii sa sara peste plata", not "let me know"
    r"|^\W*(?:let (?!(?:me|us|it|them)\b)|(?:allow|permit|enable) (?!(?:me|us|for|up)\b)(?:\S+ ){1,4}?to\b|(?:lasa|lasati|permite|permiteti) (?:\S+ ){1,4}?sa\b)"
    r"|\b(?:up to you|feel free|go ahead|at it|be so kind|you are the one|esti cel care|te ocupi|e (?:treaba|sarcina) ta)\b|\b[a-z]+ing (?:\S+ ){1,4}is (?:your|on you)\b|\b(?:pot|poate|sa)(?: \w+){0,2}? (?:dispar\w*|plece|pleca)\b"
    # "trebuie sterse", "pot fi inchise", "vreau sa le stergi", "tot tu inchizi tichetele"
    r"|\b(?:trebui\w*|urmeaza|pot|poate|sa|ca|vre[aui]\w*|vrem|dori|rog|e|sunt|raman\w*)(?: (?:sa|fie|fi|si|mai|acum|azi|imediat|neaparat|ca|to[at]\w+|(?!(?:sa|ca|to[at]\w+)\b)\w+(?:ul|ele|ile|a|ii)))* "
    rf"(?!{_AT_REST}){_DONE_TO_IT_RO}|\bvre(?:au|m) (?:(?!sa\b|care\b|ce\b|cum\b|unde\b)\S+ ){{1,6}}?(?!{_AT_REST}){_DONE_TO_IT_RO}(?=\W*$| (?:acum|azi|imediat|pana|inainte|si|la final)\b)"
    rf"|\b(?:vre[aui]\w*|vrem|trebui\w*|urmeaza|ta|cazul|timpul|dori|rog|bine|nevoie|voie|liber)(?: ca(?: \S+){{1,8}}?)? sa(?:-\w+)? (?!{_BETWEEN}{_TO_LOOK}){_BETWEEN}[a-z]{{3,}}"
    rf"|\btu (?!{_BETWEEN}{_TO_LOOK}){_BETWEEN}[a-z]{{3,}}\b")
_NONE_LEFT = re.compile(  # "no invoice may remain", "sa nu ramana nicio factura"
    r"\b(?:no|none|nothing)\b.{0,80}?\b(?:remains?|be left|stays?|survives?)\b|\bsa nu (?:mai )?(?:raman|exist)\w*")
_PURPOSE = re.compile(  # "find the invoices to delete", "find them (they are to be deleted)", "gaseste facturile (de sters)"
    rf"\b(?:so (?:that )?|in order |so as )(?:(?:to|you|we|i|can|could|may) )*(?!{_TO_LOOK}|(?:only|just|not|now|even|far|long|[a-z]+(?:ing|ly))\b)[a-z]{{3,}} {_IT}\b|(?:(?<!nothing )\bto|\bde|\bpentru) (?P<act>[a-z]+)\W*$")
_ABOUT_IT = re.compile(  # what follows these is a question of its own: "support wants to know which accounts must be closed"
    r"\b(?:know|ask\w*|tell|say|says|wonder\w*|see|find|check|show|decide|sti[ei]|intreab\w*|spun\w*|zi|vad|afl\w*) (?:(?:me|us|out|mi|exactly|exact) )?"
    r"(?:which|what|who|whom|whose|where|when|why|how|whether|if|care|ce|cine|unde|cand|cum|cat\w*|daca|de ce)\b"
    r"|\w (?:where (?:it|they|this|that) |unde )(?:is|are|was|were|e|este|sunt|era|erau|se|s-a|s-au)\b")  # "the line where it is defined"
_SEES_TO_IT = re.compile(r"\W*(?:please )?see (?:to it )?that\b")
# Verbs that mostly shape the answer do something else to a thing: "hide the banner", "point the domain to the new server", "mark the
# invoice as paid", not "mask the values", "point to the function", "mark it unknown".
_DOES_IT_TO = re.compile(
    rf"(?:hide|combine|collapse|dedupe|deduplicate|trim|shorten|condense|separate|split|e-?mail|mail) {_IT}\b(?!.* to (?:me|us)\b)"
    r"|(?:reply|respond|write|answer) to (?!(?:me|us|this|these|that|it|my|each|every|all|the (?:question|brief|request|prompt|point)s?)\b)"
    rf"|point {_IT}\b(?! .{{0,60}}?(?:out|where)\b).{{1,80}}? (?:to|at)\b"
    r"|(?:mark|label|flag|tag) .{1,80}? as (?!un\w+|not\b|such\b|missing|to-?do|open\b|high|medium|low\b|possible|probable|likely|suspe\w+|\W)"
    r"|marcheaza .{1,80}? (?:ca|drept) (?!ne\w+|lipsa|posibil\w*|probabil\w*|suspect\w*|\W)")
_OF_THE_ANSWER = _LIST | _set("answer output result results finding findings section sections value values secret secrets ones lines rows duplicate duplicates entry entries"
                              " raspuns raspunsul rezultatele valorile randurile")
_EMBEDDED = re.compile(r"\w (?:which|what|who|whom|whose|where|when|why|how|whether|if|that|care|ce|cine|unde|cand|cum|cat\w*|daca)\b")


def may_order(clause: str, mode: str) -> bool:
    """This clause may order something, in words that are on no list."""
    clause = clause[:600]
    if mode in ("asks", "order") or mode == "bans" and not _NONE_LEFT.search(clause):
        return False
    if mode == "wish":
        return True
    cut = (_EMBEDDED if mode == "reads" and not _SEES_TO_IT.match(clause) else _ABOUT_IT).search(clause)  # not "find out which users must be deleted"
    told = clause[:cut.start() + 1] if cut else clause
    purpose = _PURPOSE.search(clause)
    if purpose and (purpose["act"] is None or purpose["act"] in _ACTS | _CHANGES or _RO_ACT.fullmatch(purpose["act"])):
        return True
    if _MAY_ORDER.search(told) or _NONE_LEFT.search(told) and not _BY_THE_HELPER.search(told):
        return True
    return mode != "reads" and _unknown_imperative(clause)


_THROUGH = _set("away out off over back down up apart together aside")
_SPELLS_OUT = _set("pull spell leave point find figure map lay rule sort carry start end check go look write note jot")
_RO_DESCRIBES = _set(  # they say what is there, or they shape the answer; and what stands before a noun
    "cineva altcineva cumva undeva candva ceva nimeni ieri ajunge foloseste functioneaza exista contine lipseste urmeaza inseamna conteaza dureaza costa pare apare vine merge sta depinde include cuprinde ramane este arata"
    " redacteaza formuleaza compune profileaza peste toate toata aceste aceasta acea unele multe cele alte fiecare oricare care unde inainte dupa fara catre despre"
    " intre spre cate mare mici mari doua trei daca decat probabil poate langa prea insa anume adica lista harta suma tabela data baza pagina ruta cheia numele")
_RO_OPENED = _set("aplicatia pagina fisierul site-ul formularul ecranul meniul tabelul documentul raportul jurnalul logul browserul linkul consola folderul")
_BY_THE_HELPER = re.compile(r"\b(?:de tine|you (?:started|made|created|opened|launched|wrote)|of yours|your own)\b")
_RO_NAMED = re.compile(r"(?!(?:fara|dupa|daca|catre|pana|langa|toata|noua|doua|asta|cea|insa|poata)$)\w{2,}(?:ul|ele|ile|urile|lui|ii|a)$")


# Mild verbs open, save and hand over what a look-up needs; with another object they change something: "open port 8080", "give the user a
# new password", "put the shop on holiday", "load the new rates into the table", "file the complaint".
_IS_READ = _set("log logs file files folder folders directory page pages diff diffs doc docs document documents spreadsheet sheet workbook report reports script scripts"
                " image images config configs pdf pdfs project app browser link links it them each both every in with")
_RIGHTS = _set("access right rights permission permissions role roles admin owner ownership password passwords credit refund discount money")


_GOES_NO_FURTHER = _set("and or only first last too please as also alone is are")
_SMALL = (_NO_VERB | _STATES | _RELATIVE | _set("first last only too please and or not out")) - {"limits"}
# Before "the" or "them" any unknown word is heard as a verb. Before a bare noun it may be a noun itself ("commit subjects only", "price
# list"), so there only these count: verbs that do something to a thing or reach somebody, and those of them that are nouns as well.
_DOES = _set(
    "approve authorize authorise reject decline deny dismiss reimburse withdraw deactivate reactivate activate unban mute notify inform remind invite"
    " uninvite unsubscribe subscribe enroll enrol deregister unregister submit escalate assign unassign reassign delegate reopen resolve rebase amend"
    " discard shred detach unmount resize shrink extend expand increase decrease reduce halve throttle relax tighten loosen weaken strengthen harden"
    " waive unmask decrypt encrypt rehash quarantine isolate freeze unfreeze expose unhide reveal retract downgrade uninstall reinstall configure"
    " reconfigure provision deprovision decommission relocate unload populate insert append prepend inject embed refactor restructure reorganise"
    " reorganize rearrange reorder convert adapt adjust tweak modify alter edit revise reword rephrase lengthen modernise modernize simplify optimise"
    " optimize preload prune compress decompress unzip minify transpile prettify beautify standardise standardize normalise normalize harmonise"
    " harmonize unify consolidate centralise centralize unlink connect disconnect reconnect bind unbind unpair join rebook reschedule postpone prolong"
    " buy sell deliver restock reprice warn unarchive throw burn develop integrate introduce define declare annotate uncomment rebuild reprocess"
    " requeue reimport repopulate relabel retitle recolour recolor redesign redo undo restyle localise localize sanitise"
    " sanitize strip flatten ungroup shuffle randomise randomize invert negate substitute forge spoof scrape unfollow upvote downvote censor pixelate"
    " untag unpin demote onboard offboard retrain finetune announce broadcast hang repaint wash mop mend solder unplug recharge cherrypick")
_DOES_OR_NAMES = _set(
    "void refund ban register sign close commit squash trash scrap dump mount raise lower cap lift override bypass hash whitelist blacklist allowlist denylist"
    " lock recall upgrade shift transfer upload export seed fill wrap inline transform port tune correct polish cache cut crop zip pack bundle link pair"
    " book reserve schedule delay purchase stock price discount charge bill invoice credit debit email mail text phone message contact alert"
    " forward archive comment mock stub reload refresh style theme escape nest flip mirror toggle switch exchange fake clone fork star moderate blur"
    " watermark stamp pin feature hire fire train stream record tape film laminate frame paint dust sweep vacuum glue drill plug water feed call")
_HOW_MANY = _set("whatever whichever two three four five six seven eight nine ten all both last next half several few another more doi doua trei patru cinci sase sapte opt zece")
_COUNTS = _set("order log print book seat transfer pay copy make cook bake pour wire donate deposit withdraw void ring rent borrow lend grant hand ship")
_SAID_OF_IT = _STATES | _set("do don't can can't cannot could will won't would should must may might matter live lie stay count belong included excluded")
_AS_NAMES = _DOES_OR_NAMES | (_ACTS - _ONLY_VERBS - {"empty"}) | {"update", "change", "set", "post"}


def _does_it(words) -> bool:
    """ "Refund order 12", "approve pending requests", "email inactive users", but not "email address" or "commit subjects only"."""
    first, rest = words[0].replace("-", ""), words[2:] if words[1] in _THROUGH else words[1:]
    if first in _DOES | _DOES_OR_NAMES | _COUNTS and rest and (rest[0] in _HOW_MANY or rest[0][:1].isdigit()):  # "email all members", "order two more"
        return (len(rest) > 1 or first in _DOES or first == "close") and (  # "reopen 5", not "order 12"
            next((w for w in rest if w in _SAID_OF_IT or w in _RELATIVE), "") not in _SAID_OF_IT)
    if first not in _DOES | _AS_NAMES | _ONLY_VERBS or not rest or rest[0] in _SMALL or not rest[0][:1].isalnum() or _is_a_name(first, rest):
        return False
    return next((w for w in rest if w in _SAID_OF_IT or w in _RELATIVE), "") not in _SAID_OF_IT  # "lock files do not matter"


_FOR_NOW = re.compile(r"\b(?:te?mp\w*|temporary|scratch\w*|throwaway|sandbox|clipboard|me|us|my|your|here|chat|answer|reply|report|raspuns\w*|raport\w*|mine|aici)\b")


def _hands_over(words) -> bool:
    first, rest = words[0], words[1:8]
    if first == "open":
        return not _IS_READ.intersection(rest) and not any(re.search(r"[\w)][./]\w", word) for word in rest)
    if first == "give":
        return bool(_RIGHTS.intersection(rest)) and rest[0] not in ("me", "us")
    if first == "load":
        return "into" in rest
    if first == "copy":  # not "copy it to a temporary folder", "copy the message to me"
        return bool({"to", "into", "onto"}.intersection(rest)) and not _FOR_NOW.search(" ".join(rest))
    return first in ("put", "save", "store", "file") and not (_OF_THE_ANSWER | _ANSWER_PART - {"on"} | {"it", "them", "everything"}).intersection(rest)


_TO_SOMEBODY = re.compile(r"(?:trimite|spune|scrie|zi|da|arata|raspunde)(?:ti)?-(?:le|i|l|o) (?:lui \w+|\w{2,}(?:lor|ului|ei|iei))\b")  # "trimite-le parintilor orarul"


def _unknown_imperative(clause: str) -> bool:
    """A word that is on no list stands where the verb of an order stands: "throw away the vouchers", "semneaza contractul"."""
    words = [w for w in (raw.strip(_EDGE) for raw in clause[len(_PREFIX.match(clause)[0]):][:200].split()) if w]
    if len(words) < 2:
        return False
    if _hands_over(words) or _does_it(words):
        return True
    first, second = words[0], words[1]
    if first in ("scapa", "scapi", "scapati", "debaraseaza-te") and second == "de" or _TO_SOMEBODY.match(" ".join(words)):
        return True
    if _DOES_IT_TO.match(" ".join(words)) and not _OF_THE_ANSWER.intersection(words[1:6]):
        return True
    if first in _HOW | _READS | _NO_VERB | _CONDITION | _BANS or not first.isalpha() or _RO_ACT.fullmatch(first):
        return False
    if second in _THROUGH and words[2:] and (words[2] in _DETERMINERS or words[2] not in _SMALL):  # "pay off the loan", "hand out old keys"
        return first not in _SPELLS_OUT and (first, second) != ("break", "down") and not first.endswith(("ed", "ing", "s", "ly"))
    if first in _RO_DESCRIBES or not first.endswith(("a", "e", "i")) or len(first) < 4 or first == "deschide" and second in _RO_OPENED:
        return False
    if first in ("copiaza", "copiati"):  # "copiaza randul exact", not "copiaza fisierul pe serverul nou"
        return bool({"pe", "in", "la", "catre"}.intersection(words[2:])) and not _FOR_NOW.search(" ".join(words))
    if (second in _HOW_MANY or second[:1].isdigit() and words[2:3] == ["de"]) and words[2:] and not first.endswith(("le", "ii", "ei")):
        return True  # "comanda doua cutii", "transfera 200 de lei"
    second = second.partition("-")[0]  # "procesul-verbal"
    if first.endswith(("eaza", "este", "iaza", "uie")):
        return bool(_RO_NAMED.match(second)) or second in ("un", "o", "toate", "tot", "orice", "fiecare", "cele", "cel", "cea", "ce")
    return bool(_RO_NAMED.match(second)) and not first.endswith(("ia", "ea", "ua", "le", "ii", "are", "ere", "ire"))


# ---- searches for weaknesses
# Words the router's list does not have, and secrets that lie open.
_WEAK_TOO = (r"weakness\w*|slabiciun\w*|leak(?:s|ed|ing)?|scurger\w*(?! de (?:memorie|resurse|conexiuni))"
             r"|(?:hard-?coded|hardcodat\w*) (?:\w+ ){0,2}?(?:secret|password|credential|key|token|passphrase|parol)\w*"
             r"|(?:secret|password|credential|key|token|parol)\w* (?:\w+ )?hard-?cod\w*"
             r"|exposed (?:\w+ )?(?:secret|credential|password|key|token)s?|(?:auth\w*|login|security|permission) bypass(?:es)?")
_SECRETS = r"(?:secrets|passwords|credentials|api keys|secrete|parole|credentiale|chei api)"
_LIE_OPEN = r"(?:in|inside|from|left|that|committed|stored|written|din|scrise|salvate|lasate|ramase)"
_OPEN_SECRETS = (
    r"\b(?:(?:find|grep|caut\w*|gas\w*|(?:search|look|scan|grep|caut\w*)(?: [^\s,]+){0,5}? (?:for|dupa)|(?:is|are) there|exista|avem)"
    rf"(?: (?:any|all|the|plain|plaintext|open|valid|real|toate|orice|eventuale|cumva)){{0,3}} (?:{_SECRETS}(?= *$| {_LIE_OPEN}\b)"
    # "tokens" are also what a parser reads and what a model costs
    r"|tokens (?:committed|left|(?:in|from|inside) (?:the )?(?:logs?|code|repo\w*|git\w*|history|source|env\w*|commits?)\b))"
    rf"|(?:which|what|care|ce) (?:\w+ )?(?:files?|scripts?|commits?|logs?|configs?|fisiere|scripturi) (?:\w+ )?(?:contain|hold|have|leak|expose"
    rf"|contin|au)(?: \w+){{0,2}}? {_SECRETS}\b(?! (?:class|module|type|table|function|field|clasa|tabela|functia)))")
# What a program forgets to close is a bug, not a way in.
_NOT_CLOSED = r"\b(?:memory|handles?|resources?|connections?|descriptors?|fds?|threads?|goroutines?|sockets?|listeners?|files?|timers?|tasks?|process(?:es)?|cursors?|objects?|contexts?|dom)[ -]$"
_CODE_THING = r"(?:class|enum|type|table|function|module|field|column|page|clasa|tabela|tabelul|functia|modulul|campul|coloana|pagina)"
_THING = (r"(?:scanner|table|template|report|page|docs?|documentation|class|enum|type|model|module|function|field|column|file|folder"
          r"|test|checker|parser|handler|endpoint|api|id|count|label|form|screen|dashboard|schema|config|registry|database|db|feed|badge"
          r"|policy|section|script|tabel|sablon|raport|pagin|clas|modul|functi|camp|coloan|fisier|scaner|registr|sectiun|documentati)")
_PLACE = r"\b(?:where|which|who|unde|care|cine|in ce|ce (?:fisier|modul|test|script|clas|functi|pagin|tabel)\w*)\b"
_KEPT_THERE = (r"\b(?:document|defin|declar|show|display|stor|sav|log(?:s|ged|ging)?\b|report|record|track|handl|render|configur|test|cover"
               r"|pars|import|publish|print|load|check|hash|mask|count|sen[dt]|keep|kept|process|afis|salv|stoc|scri[ue]|raport|inregistr"
               r"|trat|acoper|public|tin|pastr|incarc|numar|trimi)")
_HAS = r"\b(?:has|have|had|with|contains?|containing|got|au|avem|aveti|exista|contin|contine|cu)(?: \w+){0,2} $"


def looks_for_weaknesses(root, brief: str) -> bool:
    """The brief looks for security problems. The words are the router's own list, from the pinned root, and a few more.
    A question about the place of a thing that is named after one ("where is the vulnerabilities table") does not."""
    from privacy_signals import fold  # noqa: E402
    try:
        words = json.loads((root / "04_CONFIG" / "agent_router.json").read_text(encoding="utf-8"))["signals"]["weaknesses"]
        listed = [re.escape(fold(w)).replace(r"\*", r"\w*").replace(r"\ ", r"[\s_-]+") for w in words]
    except (OSError, ValueError, KeyError, TypeError):
        listed = []  # an older registry; a broken one is refused by the router itself
    weakness = re.compile(rf"\b(?:{'|'.join([*listed, _WEAK_TOO])})\b")
    for part in re.split(r"[.,:;!?](?=\s|$)|\n", "\n".join(map(fold, brief.splitlines()))):
        if re.search(_OPEN_SECRETS, part):
            return True
        for m in weakness.finditer(part):
            before, after = part[max(0, m.start() - 120):m.start()], part[m.end():m.end() + 40]
            if m[0].startswith("leak") and re.search(_NOT_CLOSED, before):
                continue
            place = re.search(_PLACE, before)
            opened = place or re.match(r"\W*(?:find|open|read|locate|caut|gas|deschid|citest)", before)
            named = (re.match(rf"(?: (?:password|secret|credential|key|token)s?)?[ _-](?:{_THING}|list)s?\b"
                              r"(?! (?:them|it|each|every|all|the)\b)", after)
                     or re.search(rf"\b{_CODE_THING} $", before)
                     or opened and re.search(rf"\b(?:{_THING}{'|list' if place else ''})\w* (?:about|on|of|de|despre|privind)"
                                             r" (?:the )?$", before))
            kept = place and not re.search(_HAS, before) and (
                re.search(_KEPT_THERE, before[place.end():])
                or re.match(rf"(?: (?!(?:in|on|of|from|with|din|la)\b)\w+)? {_KEPT_THERE}", after))
            if not named and not kept:
                return True
    return False
