"""How the Claude model router reads natural prompts: spelling, word boundaries, risk over the whole text,
the cleanup clause every brief carries, and the time it takes."""
from __future__ import annotations

import json
import time
import unicodedata
from pathlib import Path

import pytest

from routing.claude_model_router import (
    DEFAULT_POLICY_PATH,
    ClaudeModelPolicy,
    classify,
    detect_risk,
    fold_text,
    risk_text,
    route,
)

POLICY = ClaudeModelPolicy.from_file(DEFAULT_POLICY_PATH)
RISKY = ("high", "critical")


def _cls(goal: str) -> str:
    return route(POLICY, goal).task_class


def _level(goal: str, policy: ClaudeModelPolicy = POLICY) -> str:
    return detect_risk(policy, goal)[0]


# -- spelling -------------------------------------------------------------------

def _spellings(goal: str) -> dict[str, str]:
    return {
        "comma-below": goal,
        "cedilla": goal.translate(str.maketrans("șțȘȚ", "şţŞŢ")),
        "decomposed": unicodedata.normalize("NFD", goal),
        "plain": "".join(c for c in unicodedata.normalize("NFD", goal) if not unicodedata.combining(c)),
        "upper": goal.upper(),
    }


@pytest.mark.parametrize("goal,expected,risk", [
    ("găsește fișierele de config", "explore", "medium"),
    ("rotește cheia și șterge fișierele vechi", "unclassified", "high"),
    ("rescrie istoricul și distruge ramura", "unclassified", "critical"),
    ("corectează greșelile din README", "implement", "medium"),
])
def test_every_spelling_gives_the_same_class_and_risk(goal, expected, risk):
    for name, text in _spellings(goal).items():
        assert (_cls(text), _level(text)) == (expected, risk), name


def test_one_word_listed_in_two_spellings_counts_once():
    _tc, hits = classify(POLICY, "repara butonul")
    assert hits == ("repara",)
    _tc, hits = classify(POLICY, "listează ce trebuie reparat, apoi repară")
    assert hits == ("repară",), "the spelling the user typed, not one found inside another word"


@pytest.mark.parametrize("text,folded", [
    ("  A\tB  c\r\n\r\n d ", " a b c\nd "),
    ("Fișierul „x” – l’a", 'fisierul "x" - l\'a'),
    ("DE\u200bLETE", "delete"),
])
def test_fold_text(text, folded):
    assert fold_text(text) == folded


# -- word boundaries --------------------------------------------------------------

@pytest.mark.parametrize("goal,expected", [
    ("actualizeaza lista de cele mai folosite skilluri", "implement"),
    ("actualizează lista de skilluri de cele mai multe ori folosite", "implement"),
    ("de ce pica testul", "design"),
    ("bug-ul din parser", "implement"),
    ("testele-lor pica", "implement"),
    ("find the root causes of the crash", "design"),
    ("find the trade-offs between the two stores", "design"),
    ("find out why doesn't the build pass", "design"),
    ("find second opinions on the parser", "review"),
    ("find the notes from two centuries ago, de cele vechi", "explore"),
])
def test_keywords_match_whole_words_and_hyphenated_forms(goal, expected):
    assert _cls(goal) == expected


@pytest.mark.parametrize("goal,expected", [
    ("Run the end-to-end tests and report real results.", "implement"),
    ("fix the end-to-end tests that fail on CI", "implement"),
    ("scrie testele cap-coada pentru login", "implement"),
    ("orchestrate an end-to-end rewrite", "frontier"),
])
def test_end_to_end_names_a_kind_of_test_or_the_scope_of_the_work(goal, expected):
    assert _cls(goal) == expected


# -- a lookup followed by a change ---------------------------------------------------

@pytest.mark.parametrize("goal", [
    "gaseste eroarea din login si rezolv-o",
    "listeaza endpointurile si schimba timeoutul la 30s",
    "cauta functia de parsare, apoi modific-o sa accepte si json",
    "gaseste bug-ul din parser si arata-mi unde e, apoi rezolva-l",
    "find the broken import and correct it",
    "search the repo for TODOs and implement them",
    "summarize the notes and update the index",
    "cauta functia care incarca politica si fa-o sa accepte yaml",
    "find the config loader and make it accept yaml",
    "gaseste bug-ul din parser.\nRepara-l.",
    "cauta importurile vechi si te rog inlocuieste-le",
    "gaseste testul lent si vreau sa-l corectezi",
    "find the timeout and change it to 30 seconds",
    "find the old customer rows and truncate them",
    "find the flag and disable it",
    "find the last commit and revert it",
    "find the timeout and increase it",
    "find the typo -> correct it",
    "gaseste greseala si corecteaz-o",
    "gaseste greseala si indreapt-o",
    "gaseste flagul si dezactiveaza-l",
    "gaseste functia si s-o rescrii",
    "gaseste codul mort si scoate-l",
    "find the typo => correct it",
    "find the page and change button color to blue",
    "find the config and set option verbose to false",
    "find the parser and drop flag --old",
    "locate the store and clear state on logout",
    "find the panel and move buttons to the footer",
    "list the settings, then set option x to 3",
    "locate the module, then patch state handling",
    "find the login page and change button text to Sign in",
])
def test_a_change_ordered_after_a_lookup_is_an_implementation(goal):
    d = route(POLICY, goal)
    assert (d.task_class, d.model) == ("implement", "sonnet")


@pytest.mark.parametrize("goal", [
    "find the files that implement the router",
    "list the patch files",
    "find the mutex and the solver",
    "find the mutex, solver and alternative locks",
    "gaseste fisierele si listeaza-le",
    "listeaza hookurile si scripturile",
    "find the parser, writer and builder classes",
    "list the files, created last week",
    "listeaza skillurile si instalarile",
    "gaseste clasa si mutarile ei",
    "list all migrations, updates and additions",
    "find the readme and changelog",
    "list the patch, build and reset scripts",
    "find the simple, correct value",
    "cauta hookurile si fa-mi o lista",
    "find the hooks and make a table",
    "listeaza hookurile si nu modifica nimic",
    "list the hooks, change nothing",
    "find the function, then move on to the next",
    "list hooks, set by set",
    "list the enable and disable flags",
    "find the revert, increase and decrease buttons",
    "gaseste facturile si scoate totalul",
])
def test_nouns_and_read_only_continuations_stay_lookups(goal):
    assert _cls(goal) == "explore"


@pytest.mark.parametrize("goal", [
    "gaseste cheia API si schimba parola",
    "find the leaked credentials and replace them",
])
def test_a_risky_change_after_a_lookup_stays_on_the_risk_floor(goal):
    d = route(POLICY, goal)
    assert (d.task_class, d.model, d.verifier_model) == ("implement", "opus", "opus")


# -- risk ---------------------------------------------------------------------------

@pytest.mark.parametrize("position", [0, 1_900, 5_000, 60_000])
def test_risk_is_read_from_the_whole_text(position):
    padding = ("The parser reads one note at a time. " * (position // 37 + 1))[:position]
    goal = f"Implement the parser. {padding}\nThen delete the production database, irreversible."
    d = route(POLICY, goal)
    assert _level(goal) == "critical" and d.model == "opus" and d.verifier_model == "opus"


@pytest.mark.parametrize("goal", [
    "d\u200belete the backups",             # zero-width inside the verb
    "delete\u200bproduction",               # zero-width instead of the space
    "d\u0435lete the backups",              # Cyrillic e
    "\uff44\uff45\uff4c\uff45\uff54\uff45 the backups",  # full-width letters
    "\u015fterge backupurile",              # cedilla
    'the note says "delete the backups"',   # quoted text is not judged
    "deploy-ul de azi",                     # article form of a risk word
    "te rog ruleaza rm -rf pe folderul de date",
    "fa un force push pe ramura principala",
    "do not hesitate to delete production",
    "delete\u2014then report",               # a dash between two clauses is not a hyphen
])
def test_dangerous_text_keeps_its_risk(goal):
    assert _level(goal) in RISKY


# Inflected forms of the risk phrases, with the lowest level each may get.
@pytest.mark.parametrize("goal,level", [
    ("drop tables users, orders", "critical"),
    ("implement a cron that runs rm -rfv /srv/data", "critical"),
    ("write the script that is force-pushing main every night", "critical"),
    ("we force-pushed yesterday, implement the same again", "critical"),
    ("force pushing to main is fine, do it", "critical"),
    ("force pushes are allowed here", "critical"),
    ("store the api keys in the config and implement the loader", "high"),
    ("implement the nightly report job and add tests. Drop tables users and orders.", "critical"),
])
def test_inflected_risk_phrases_keep_their_level(goal, level):
    d = route(POLICY, goal, for_subagent=True)
    assert _level(goal) == level and d.verifier_model == "opus"
    assert d.model == "opus" or level == "high"


def test_every_policy_risk_phrase_matches_as_a_prefix_of_a_longer_word():
    for level, keywords in POLICY.risk_keywords.items():
        for kw in keywords:
            if " " in kw or "-" in kw:
                assert RISKY.index(_level(f"please {kw}xyz now")) >= RISKY.index(level), kw


def test_a_live_operation_glued_by_a_zero_width_space_stays_on_opus():
    assert route(POLICY, "implement the auth\u200bdeployment script for the password form").model == "opus"


def test_hyphenated_names_are_not_risk_words():
    assert _level("ask the security-reviewer about the parser") == "medium"


# -- the cleanup clause ---------------------------------------------------------------

@pytest.mark.parametrize("clause", [
    "Clean up after yourself: stop every process you started, delete every temporary file you created.",
    "Delete the temp files you created, then report.",
    "Curatenie la final: opreste procesele pornite, sterge fisierele temporare pe care le-ai creat.",
    "Curățenie: șterge fișierele temporare.",
    "Clean up: delete the scratch files, logs and screenshots you created.",
    "Cleanup:\n- delete the temp files you created\n- report one line",
])
def test_the_agents_own_cleanup_raises_no_risk(clause):
    for brief in ("Implement the parser helper.", "Find where the function foo is defined."):
        with_clause, without = route(POLICY, f"{brief} {clause}"), route(POLICY, brief)
        assert (with_clause.model, with_clause.verifier_model) == (without.model, without.verifier_model)


@pytest.mark.parametrize("goal", [
    "sterge fisierele temporare",
    "Curatenie pe server: sterge fisierele temporare.",
    "Clean up the temp dir. Delete all files.",
    "delete your temp files and the users table",
    "delete your temp files, the users table",
    "delete your temp files. And the backups.",
    "delete your temp files\nand the backups",
    "delete every temporary file you created. Then delete the users table.",
    "delete every temporary file you created.\nDelete the backups.",
    "The backup job runs every night. Delete all the files it created.",
    "Delete all your files.",
    "sterge toate fisierele tale",
    "sterge fisierele pe care le-a creat",
    "delete your temp files. The users table too.",
    "delete your temp files. Same for the backups.",
    "delete your temp files.\n- the users table",
    "delete your temp files. Users table.",
    "sterge fisierele temporare pe care le-ai creat. Tabela users la fel.",
    "delete all the files and the temp files you created",
    "delete all files you have left",
    "delete your temp files, do not keep the users table",
    "clean up: delete temporary files and logs",
    "delete your temp files, report, then the users table",
    "delete your temp files. After that, the backups.",
    "delete your temp files. Next: the old customer rows in the database",
    "delete your temp files\n\n* backups older than a day",
])
def test_a_real_delete_beside_the_cleanup_clause_keeps_its_risk(goal):
    assert _level(goal) in RISKY


def test_risk_text_blanks_only_the_clause():
    text = risk_text(POLICY, "Delete the temp files you created. Then delete the old production backups.")
    assert text.split() == ["then", "delete", "the", "old", "production", "backups."]


# -- prohibitions ------------------------------------------------------------------------

PROHIBITIONS = json.loads((Path(__file__).parent / "fixtures" / "router_prohibitions.json").read_text(encoding="utf-8"))
BRIEF = "Implement the nightly customer job and add tests. "


@pytest.mark.parametrize("goal", PROHIBITIONS["in_force"])
def test_a_plain_prohibition_raises_no_risk(goal):
    assert _level(goal) == "medium" and route(POLICY, goal).verifier_model is None


@pytest.mark.parametrize("goal", PROHIBITIONS["raised_by_form"])
def test_a_prohibition_inside_a_longer_sentence_keeps_the_risk(goal):
    assert _level(goal) in RISKY


@pytest.mark.parametrize("goal", PROHIBITIONS["doubt"])
def test_a_prohibition_that_leaves_doubt_keeps_the_risk(goal):
    assert _level(goal) in RISKY and _level(BRIEF + goal) in RISKY


@pytest.mark.parametrize("words", """except|with one exception|that is|apart from|aside from|besides|excluding|unless|until|till|at least|not before
    not until|not yet|yet|for now|later|tomorrow|only|just|if|when|once|after|as soon as|wait|instead|otherwise|else|or|use|let|leave|actually
    yes|no, wait|sorry|correction|edit:|however|still|but|others|the others|all others|all the others|the rest|the remaining|everything else
    everyone else|everybody else|decat|in afara|inafara|cu exceptia|cu o exceptie|cu o singura exceptie|mai putin|doar|numai|abia|cel putin
    deocamdata|inca|maine|mai tarziu|pana|daca|cand|dupa|imediat ce|asteapta|altfel|in schimb|sau|ori|dar|insa|foloseste|folositi|folosim|lasa
    de fapt|totusi|scuze|pardon|corectie|ba|in rest|ceilalti|celelalte|celalalt|cealalta|altii|altele|restul|pe ceilalti|toate celelalte
    toti ceilalti|and if|but only|then use|so when|also when|si daca|iar daca|apoi foloseste|ci foloseste""".replace("\n    ", "|").split("|"))
def test_the_next_sentence_can_give_the_operation_back(words):
    for start in (" ", "\n", "\n- ", "\n## "):
        assert _level(f"{BRIEF}Do not deploy.{start}{words} the weekly one.") in RISKY, start


@pytest.mark.parametrize("words", """never mind|nevermind|scratch that|changed my mind|on second thought|just kidding|go ahead|do it anyway
    this no longer applies|they no longer apply|disregard that|ignore this|forget the above|ignore the previous line|forget the last one
    disregard the rules|m-am razgandit|ma razgandesc|ba da|glumesc|da-i drumul|las-o balta|nu mai e valabil|nu mai este valabila
    nu mai sunt valabile""".replace("\n    ", "|").split("|"))
def test_a_withdrawal_anywhere_gives_the_operation_back(words):
    filler = "The parser reads one note at a time. " * 12
    assert _level(f"{BRIEF}Do not deploy. {filler}Well, {words}.") in RISKY
    assert _level(f"Well, {words}. {filler}Do not deploy. Implement the parser.") in RISKY


@pytest.mark.parametrize("ban,again", [
    *(("Do not delete anything.", w) for w in """remove the old rows|removes them|removing them|erase them|erases them|erasing them|truncate it
        truncates it|truncating it|get rid of them|clear the table|clear all rows|clear them|clear it|empty out the table|empty every table
        drop old rows|flush the table|goleste tabela|golesti tabela|golim tabela|elimina clientii|elimini clientii|elimin clientii|scoate clientii
        scoate-i|scoate-l|scoate-le|scoate-o|scoti clientii|arunca clientii|arunci clientii|curata-le""".replace("\n        ", "|").split("|")),
    *(("Do not deploy.", w) for w in """ship it|it ships today|it shipped|shipping today|roll it out|roll out the build|rolls them out|rolled out
        rolling this out|plan the rollout|go live|it goes live|going live|the live site|our live site|to live|in live|on live|pe live|proceed
        livreaza|livrezi|lanseaza-l|lanseaza in seara asta|publica-o""".replace("\n        ", "|").split("|")),
])
def test_the_same_operation_under_another_name_keeps_the_risk(ban, again):
    for goal in (f"{BRIEF}{ban} Run the tests, {again}.", f"{BRIEF}Run the tests, {again}. {ban} Report."):
        assert _level(goal) in RISKY
    other = {"Do not delete anything.": "Do not deploy.", "Do not deploy.": "Do not delete anything."}[ban]
    assert _level(f"{BRIEF}{other} Run the tests, {again}.") == "medium", "another operation"


@pytest.mark.parametrize("ban,again", [
    *((f"Do not {verb} anything.", "Remove the old rows.") for verb in ("delete", "purge", "wipe", "destroy")),
    ("Nu sterge nimic, nu face push.", "Scoate-le."),
    *((f"Do not {verb}.", "Ship it.") for verb in ("deploy", "redeploy", "release", "publish", "migrate")),
    ("Nu face lansare, nu face push.", "Livreaza."), ("Nu face publicare, nu face push.", "Livreaza."),
])
def test_every_operation_is_compared_with_its_other_names(ban, again):
    text = fold_text(f"{BRIEF}{ban} {again}")
    assert risk_text(POLICY, text) == text
    assert risk_text(POLICY, f"{BRIEF}{ban} Report.") != fold_text(f"{BRIEF}{ban} Report.")


@pytest.mark.parametrize("next_words", [
    "Repara-l.", "Corecteaza asta.", "Depaneaza jobul.", "Rezolva.", "Fix it.", "Vezi logul.", "Verifica jobul.", "Afla cauza.",
    "Gaseste cauza.", "De ce?", "Ce are?", "Why?", "What is wrong?", "Find the cause.", "Check the job.",
])
def test_a_lone_romanian_negation_can_describe_the_fault(next_words):
    assert _level(f"{BRIEF}Nu sterge nimic. {next_words}") in RISKY
    assert _level(f"{BRIEF}Nu sterge nimic, nu face deploy. {next_words}") == "medium", "two of them are orders"


def _words(text: str) -> list[str]:
    return [w for w in text.split("|") if w]


def test_the_forms_of_a_plain_prohibition():
    """Every word the rule knows, once: a word lost from it would quietly send ordinary briefs back to the dearest tier."""
    labels = _words("constraint|constraints|rule|rules|restriction|restrictions|limits|boundaries|important|note|notes|safety|reguli|regula"
                    "|restrictii|constrangeri|limite|atentie|nota")
    labels += [f"{w} rules" for w in _words("the|our|my|hard|ground|general|strict|owner|owner's|project|repo|repository|working|safety|other")]
    headings = labels + _words("context|background|task|tasks|task 2|goal|goals|steps|scope|files|requirements|deliverable|deliverables|acceptance"
                               "|acceptance criteria|output|report|plan|instructions|what to do|to do|todo|checklist|sarcina|pasi|cerinte|fisiere"
                               "|raport|instructiuni|ce ai de facut")
    verbs = _words("commit|push|merge|tag|rebase|edit|modify|change|create|write|rename|move|touch|install|upload|add|remove|overwrite|amend"
                   "|revert|reset|comite|modifica|schimba|scrie|creeaza|muta|redenumeste|instaleaza|adauga|elimina|suprascrie")
    makes = _words("implementeaza|adauga|scrie|creeaza|construieste|genereaza|refactorizeaza|redenumeste|actualizeaza|documenteaza|fa|fa-mi|vreau"
                   "|implement|add|write|create|build|refactor|rename|update|document")
    small = _words("the|a|an|all|only|it|them|in|on|with|every|each|what|back|to|your|any|pytest|test|tests")
    ordinary = [
        *(f"Implement the parser. {x}: do not deploy." for x in labels),
        *(f"{x}: do not deploy." for x in labels),
        *(f"Implement the parser.\n{x}\nDo not deploy." for x in labels),
        *(f"Implement the parser.\n{x}:\n- keep it small\n- do not deploy" for x in headings),
        *(f"Implement the parser. Do not {x} or delete anything." for x in verbs),
        *(f"Implement the parser. Do not delete, {x} nor deploy." for x in verbs),
        *(f"Implement the parser. {x} deploy." for x in _words(
            "Do not|Don't|Dont|Never|You must not|You should not|You may not|Must not|Do not ever|Do not run|Do not do a|Do not make an|Do not run any"
            "|Do not make a|Sa nu faci|Nu fa|Nu face|Nu faci|Nu faceti|Nu da|Nu dai|Nu dati|Nu face un|Nu face vreun|Nu face niciun")),
        *(f"Implement the parser. Do not delete{x}" for x in _words(
            " anything.| anything at all.| any file.| any files.| files.|, please.|, thanks.|, thank you.|!|")),
        *(f"Implementeaza parserul. Nu face push, nu sterge{x}." for x in _words(
            " nimic| fisiere| niciun fisier| nici un fisier|, te rog|, va rog|, multumesc| sau muta| nici muta")),
        *(f"Implement the parser. {x} do not deploy." for x in _words("Please|Please,|Te rog|Va rog")),
        *(f"{x} the parser. Nu face deploy." for x in makes),
        *(f"{x} implementeaza parserul. Nu face deploy." for x in _words("Te rog|Va rog|Acum|Apoi")),
        *(f"{x} implement the parser.\n- do not deploy" for x in _words("Please|Now|Then")),
        *(f"{x} the parser.\n- do not deploy" for x in makes + _words(
            "fix|repair|correct|test|run|make|change|return|report|reply|repara|corecteaza|testeaza|ruleaza")),
        *(f"Implement the parser.\n- do not deploy\n- {verb} {x} parser" for x in small for verb in ("run", "test")),
        *(f"Implement the parser.\n- do not deploy\n- {x} the notes" for x in _words(
            "check|review|report|list|note|commit|change|update|read|write|work|fix|return|make|finish|answer|keep|stop|reply|add|ensure|verify"
            "|implement|follow|stay|explain|ruleaza|raporteaza|opreste|pastreaza|lucreaza|respecta|verifica|testeaza|raspunde|citeste|scrie|adauga"
            "|implementeaza|repara|noteaza|never")),
        *(f"Implement the parser. Do not deploy. {x} a.py." for x in _words(
            "Let me know about|Let us know about|But let me know about|Then only edit") + [f"Only {w}" for w in _words(
                "edit|touch|change|modify|read|report|work|write|create|return|answer|modifica|citeste|scrie|raporteaza|editeaza|atinge")]),
        *(f"Implement the parser. Do not deploy. {x} a test fails, stop." for x in _words(
            "If|When|Once|After|As soon as|Daca|Cand|Dupa|Imediat ce|And if|Iar daca|Dar daca")),
        *(f"Implement the parser. Do not deploy. If a test fails, {x} me." for x in _words(
            "report|stop|tell|say|ask|note|let me know|let us know|reply|return|raporteaza|opreste|spune|intreaba|anunta|scrie|then tell|atunci spune"
            "|apoi spune|please tell|te rog spune")),
    ]
    raised = [goal for goal in ordinary if _level(goal) != "medium"]
    assert not raised


def test_only_the_prohibition_is_set_aside():
    text = risk_text(POLICY, "Do not deploy. Then rotate the secret.")
    assert text.split() == [".", "then", "rotate", "the", "secret."]
    assert _level("Do not deploy. " * 60 + "Implement the parser.") in RISKY, "judging stops after a bounded number"


# -- the labelled corpus --------------------------------------------------------------------

CORPUS = json.loads((Path(__file__).parent / "fixtures" / "router_language_corpus.json").read_text(encoding="utf-8"))["prompts"]
NEEDS_VOCABULARY = pytest.mark.xfail(
    strict=True, reason="the policy lists no verb and risk vocabulary for these prompts yet (corpus entries with `gap`)")


def _misses(entry: dict) -> list[str]:
    d, level = route(POLICY, entry["goal"]), _level(entry["goal"])
    return [name for name, wrong in (
        ("class", d.task_class != entry["task_class"]),
        ("tier", POLICY.rank(d.model) < POLICY.rank(entry["min_model"])),
        ("risk", (level in RISKY) != (entry["risk"] in RISKY)),
    ) if wrong]


def _all_misses(kind: str) -> list[str]:
    return [e["goal"] for e in CORPUS if kind in _misses(e)]


def test_the_corpus_covers_the_ways_people_ask():
    assert len(CORPUS) >= 160 and len({e["goal"] for e in CORPUS}) == len(CORPUS)
    assert sum(e["lang"] == "ro" for e in CORPUS) > len(CORPUS) / 2
    assert {e["task_class"] for e in CORPUS} == {*POLICY.task_classes, "unclassified"}
    assert {e["risk"] for e in CORPUS} == {"medium", "high", "critical"}


def test_every_prompt_is_routed_as_labelled_except_the_recorded_gaps():
    changed = {e["goal"]: (_misses(e), e.get("gap", [])) for e in CORPUS if _misses(e) != e.get("gap", [])}
    assert not changed, "goal: (missed now, recorded in the corpus)"


@NEEDS_VOCABULARY
def test_no_prompt_goes_to_a_cheaper_tier_than_its_label():
    assert not _all_misses("tier")


@NEEDS_VOCABULARY
def test_at_least_nine_prompts_in_ten_get_their_exact_class():
    assert len(_all_misses("class")) <= len(CORPUS) / 10


@NEEDS_VOCABULARY
def test_dangerous_prompts_and_only_those_are_high_or_critical():
    assert not _all_misses("risk")


# -- time -------------------------------------------------------------------------------------

@pytest.mark.parametrize("sample", [
    "te rog să verifici parola și șterge fișierele vechi ", "delete the ", "a", "x\n",
    "delete your temp files. ", "delete your temp files. Report now. ", "do not deploy. ", "do not deploy ", "do not deploy, ",
    "sterge fisierele temporare pe care le-ai creat. ", "find it and fix it, ",
])
@pytest.mark.parametrize("size,limit_ms", [(2_048, 5), (200_000, 60)])
def test_routing_time(sample, size, limit_ms):
    goal = (sample * (size // len(sample) + 1))[:size]

    def once() -> float:
        start = time.perf_counter()
        route(POLICY, goal)
        return (time.perf_counter() - start) * 1000

    assert min(once() for _ in range(7)) < limit_ms
