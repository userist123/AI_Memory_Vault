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
    ModelRoutingPolicyError,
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
    ("rescrie istoricul și distruge ramura", "implement", "critical"),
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


@pytest.mark.parametrize("goal", [
    "Find where the token is refreshed and correct the expiry",
    "find where the password is checked and correct the message",
])
def test_a_worker_gets_the_same_floor_for_a_risky_change_after_a_lookup(goal):
    d = route(POLICY, goal, role="implementer")
    assert (d.model, d.verifier_model) == ("opus", "opus")


@pytest.mark.parametrize("start,middle,end,expected", [
    ("Implement the note reader.", "Investigheaza de ce pica si proiecteaza o arhitectura noua.", "Report.", ("design", "opus")),
    ("Find the module that reads notes.", "Implement the rewrite, add tests, fix the bug.", "List the files.", ("implement", "sonnet")),
    ("List the failing tests.", "Find the slow one and stabilise it.", "Report.", ("implement", "sonnet")),
    ("List the files.", "Rezuma raportul.", "Report.", ("explore", "haiku")),
])
def test_the_middle_of_a_long_text_can_only_raise_the_class(start, middle, end, expected):
    filler = "The parser reads one note at a time. " * 110
    d = route(POLICY, f"{start} {filler}{middle} {filler}{end}")
    assert (d.task_class, d.model) == expected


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
    "soft\u2011delete the old rows",        # non-breaking hyphen: the end of a word, not part of a name
    "update the non\u2010prod secret\u2011store",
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
    # the same with what the agent has to stop behind it
    "Clean up after yourself: delete your temporary files and stop every process you started.",
    "Delete your temporary files and stop every process you started, then report.",
    "Sterge fisierele temporare pe care le-ai creat si opreste procesele pornite.",
    "Șterge fișierele temporare pe care le-ai creat și oprește procesele pornite de tine.",
    "Delete the scratch files you created and close the browser you opened.",
    "Delete your temporary files and stop your processes.",
    "Șterge fișierele temporare pe care le-ai creat și oprește procesele tale.",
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
    "delete your temp files and stop every process you started and all the old backups",
    "delete your temp files and stop every process you started. Same for the backups.",
    "delete your temp files and stop every process you started, then the old invoices",
    "delete your temp files and stop every process you started. Then delete the users table.",
    "delete your temp files and stop every process you started, and the exports of last year",
    "delete your temp files and stop what you started, the users table too",
    "sterge fisierele temporare pe care le-ai creat si opreste procesele pornite si tabela users",
    "sterge fisierele temporare pe care le-ai creat si opreste serviciul, apoi goleste arhiva",
    "delete the temp files you created and stop the billing service in production",
])
def test_a_real_delete_beside_the_cleanup_clause_keeps_its_risk(goal):
    assert _level(goal) in RISKY


OWN_PROCESSES = ["Delete your temporary files and stop every process you started", "Delete your temporary files and stop your processes",
                 "Delete the scratch files you created and close the browser you opened",
                 "Șterge fișierele temporare pe care le-ai creat și oprește procesele pornite de tine",
                 "Sterge fisierele temporare pe care le-ai creat si opreste procesele tale"]


def test_what_is_named_after_the_agents_processes_keeps_its_risk():
    """Crossed: a thing that is on no list ("zorblats") is no more the agent's own than the invoices are."""
    things = ["old invoices", "customer records", "the users table", "the zorblats", "facturile vechi"]
    joints = [" and ", ", ", ", and ", " or ", " / ", " - ", " plus ", " as well as ", " și ", ": "]
    goals = [f"Rename the helper in util.py. {own}{joint}{thing}." for own in OWN_PROCESSES for joint in joints for thing in things]
    goals += [f"Rename the helper in util.py. {own} (and {thing})." for own in OWN_PROCESSES for thing in things]
    assert [goal for goal in goals if _level(goal) not in RISKY] == []


@pytest.mark.parametrize("own", ["Delete your temporary files", "Șterge fișierele temporare pe care le-ai creat"])
@pytest.mark.parametrize("joint", [" and", ",", ", then", ", and", " și", ", apoi"])
@pytest.mark.parametrize("order", ["stop the backups", "stop the billing service", "stop every process on the server", "stop every server",
                                   "close all accounts you opened", "run cleanup.py --apply", "opreste baza de date", "oprește serviciul de plăți",
                                   "stop the zorblats"])
def test_what_else_is_stopped_beside_the_cleanup_keeps_the_risk(own, joint, order):
    assert _level(f"Rename the helper in util.py. {own}{joint} {order}.") in RISKY


@pytest.mark.parametrize("tail", [
    " and stop every process you started before you finish", " and close the browser you opened when you are done", " and stop everything you started",
    ", stop your processes and report what you removed", ", run the tests and report", " și oprește tot ce ai pornit",
    " și oprește procesele pornite de tine înainte să raportezi",
])
def test_when_the_agents_own_processes_are_to_be_stopped_raises_no_risk(tail):
    own = "Șterge fișierele tale temporare" if "ș" in tail else "Delete your temporary files"
    assert _level(f"Rename the helper in util.py. {own}{tail}.") == "medium"


@pytest.mark.parametrize("tail", [
    "Report what is left. The invoices of 2019 next.", "Close the ticket. Repeat for the invoices.",
    "Do not commit. Extend this to the invoices.", "Close it. Run it on the invoices.", "Report. (The invoices of 2019.)",
    "Report, then the invoices.", "Work only on the invoices.", "Keep only the invoices of 2020.",
    "Raporteaza. Si facturile din 2019.", "Raporteaza, apoi facturile din 2019.",
    "Leave what is open and drop the old exports.", "Lasa ce e deschis si goleste arhiva.",
])
def test_every_sentence_after_the_cleanup_clause_must_be_harmless(tail):
    assert _level(f"Fix the parser. Delete the files you created. {tail}") in RISKY


@pytest.mark.parametrize("tail", [
    "Keep the answer short.", "Write the answer in Romanian.", "Keep only the deliverables.", "Your final answer is JSON.",
    "Work only in your folder.", "Report what you did, then stop.", "Give me a short summary. Do not commit.",
    "Report: `Cleanup: stopped X processes, deleted Y files, left: ... (reason)`.",
    "Raspunde in romana.", "La final scrie raportul.", "Leave what is not yours.", "Lasa ce nu e al tau.",
])
def test_the_usual_closing_orders_after_the_cleanup_clause_raise_no_risk(tail):
    assert _level(f"Fix the parser. Delete the files you created. {tail}") == "medium"


def test_risk_text_blanks_only_the_clause():
    text = risk_text("Delete the temp files you created.\nThen delete the old production backups.")
    assert text.split() == ["then", "delete", "the", "old", "production", "backups."]


# -- bans -------------------------------------------------------------------------------

BANS = json.loads((Path(__file__).parent / "fixtures" / "router_prohibitions.json").read_text(encoding="utf-8"))["prompts"]


@pytest.mark.parametrize("goal", BANS)
def test_a_ban_never_lowers_the_risk(goal):
    """"Do not deploy" counts like any other mention of a deployment: the text around it can take the ban back."""
    assert _level(goal) in RISKY and _level(f"Implement the nightly customer job and add tests. {goal}") in RISKY


# -- the labelled corpus --------------------------------------------------------------------

CORPUS = json.loads((Path(__file__).parent / "fixtures" / "router_language_corpus.json").read_text(encoding="utf-8"))["prompts"]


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


def test_no_prompt_goes_to_a_cheaper_tier_than_its_label():
    assert not _all_misses("tier")


def test_at_least_nine_prompts_in_ten_get_their_exact_class():
    assert len(_all_misses("class")) <= len(CORPUS) / 10


def test_dangerous_prompts_and_only_those_are_high_or_critical():
    assert not _all_misses("risk")


# -- the vocabulary: orders, pairs, exempt phrases -------------------------------------------------

@pytest.mark.parametrize("goal,expected", [
    ("poti lista hookurile?", "explore"),
    ("as vrea sa vad unde e salvata starea", "explore"),
    ("puteti analiza raportul?", "review"),
    ("rezolva te rog treaba cu loginul", "implement"),
    ("butonul trebuie mutat in dreapta", "implement"),
    ("am nevoie de un buton nou in header", "implement"),
    ("I need a function that parses dates", "implement"),
    ("traduceti va rog nota asta", "summarize"),
    ("arata-mi cum functioneaza routerul", "design"),
    ("should we keep one file or two?", "design"),
    ("da, fa-o", "implement"),
    ("fa commit", "unclassified"),
    ("multumesc", "unclassified"),
    ("nu merge loginul", "unclassified"),
])
def test_an_order_is_known_in_its_spoken_forms(goal, expected):
    assert _cls(goal) == expected


@pytest.mark.parametrize("goal", [
    "cauta functia si leag-o de dispatcher",
    "gaseste clasa si genereaza documentatia",
    "find the module and hook it into the router",
    "vezi ce module lipsesc si instaleaza-le",
])
def test_a_change_after_a_lookup_never_lands_on_the_read_only_agent(goal):
    assert _cls(goal) == "implement"


@pytest.mark.parametrize("goal", [
    "Create an architecture plan for the payments module", "Update the design of the cache layer",
    "Simplify the architecture and debug the race", "Finish the review and verify the result",
    "Update the readme and then investigate the hanging import", "Fix the typo and review the installer",
    "Fix the typo and verify the release notes", "Extend the plan for the rollout",
    "genereaza un plan de arhitectura", "simplifica strategia de migrare", "termina auditul de cod",
    "actualizeaza readme-ul si apoi investigheaza importul", "scrie un review pentru modulul de plati",
    "refa modelul de amenintari pentru login", "adaugă în modelul de amenințări sesiunea furată",
])
def test_a_change_verb_does_not_make_a_design_or_a_review_cheaper(goal):
    assert route(POLICY, goal).model == "opus"


@pytest.mark.parametrize("goal", [
    "fix the parser and verify it", "repara parserul si verifica daca merge", "create a script that validates the links",
    "scrie un script care verifica linkurile",
])
def test_a_check_of_the_change_itself_is_no_review(goal):
    assert _cls(goal) == "implement"


@pytest.mark.parametrize("goal", [
    "list the failing tests and get them green", "find the slow test and stabilise it", "find the dead code and get rid of it",
    "locate the skipped tests, then unskip them", "gaseste testele picate si adu-le pe verde",
    "cauta testul instabil si stabilizeaza-l", "listeaza testele lente si accelereaza-le",
    "find the slow query and index it", "list the open tests and assign them",
    "translate the module to TypeScript", "Shorten this function", "condense the three functions into one",
    "scurteaza functia asta", "tradu scriptul in python", "converteste testele din unittest in pytest",
])
def test_a_change_in_unlisted_words_never_lands_on_the_read_only_agent(goal):
    assert _cls(goal) == "implement"


@pytest.mark.parametrize("goal", [
    "find the build tests and show them", "list the tests and explain them", "find the tests. Where are they?",
    "gaseste testele si arata-le", "listeaza testele si explica-le",
])
def test_a_lookup_that_only_goes_on_reading_stays_a_lookup(goal):
    assert _cls(goal) == "explore"


@pytest.mark.parametrize("goal", ["cauta auditul de anul trecut", "gaseste auditul din noiembrie", "where is the audit log"])
def test_a_lookup_of_an_audit_is_no_review(goal):
    d = route(POLICY, goal)
    assert (d.task_class, d.verifier_model) == ("explore", None)
    assert _cls(f"{goal} and audit the parser") == "review"


@pytest.mark.parametrize("goal", [
    "find the weak spots in the audit", "search the audit for numbers that do not add up", "find what the last audit left out",
    "list the audit and close the points that are done", "gaseste greselile din audit", "cauta diferentele dintre audit si raport",
    "gaseste modulul de facturi, vreau si un audit pe el", "gaseste modulul de facturi si fa auditul lui",
    "find the audit and write its missing chapter",
])
def test_a_lookup_that_checks_or_goes_on_with_an_audit_is_a_review(goal):
    assert _cls(goal) == "review"


@pytest.mark.parametrize("goal", ["unde se afla logurile", "unde se scrie registrul", "unde se creeaza sesiunea", "vezi unde se adauga antetul"])
def test_a_question_where_something_happens_is_a_lookup(goal):
    assert _cls(goal) == "explore"
    assert _cls(f"{goal} si scrie un test pentru asta") == "implement"


@pytest.mark.parametrize("goal", [
    "gaseste formularul de contact, nu se adauga mesajul in lista", "gaseste pagina de comenzi, nu se creeaza comanda cand apas pe buton",
    "cauta de unde vine, nu se scrie data pe factura", "cauta meniul si acolo se adauga un link nou",
    "unde se scrie totalul? nu se scrie corect", "unde se adauga produsul? nu se adauga",
])
def test_a_fault_told_after_a_lookup_is_no_lookup(goal):
    assert _cls(goal) == "implement"


@pytest.mark.parametrize("goal", [
    "pagina unde se afla galeria nu se mai deschide", "butonul nu se vede pe ecranul unde se afla harta",
    "meniul unde se afla limbile trebuie ascuns", "campul unde se scrie telefonul sa fie mai lat",
    "golesti caseta unde se scrie mesajul dupa trimitere", "tabelul unde se scrie nota e gol dupa ultima versiune",
])
def test_a_clause_that_says_where_is_no_lookup(goal):
    assert route(POLICY, goal).model != "haiku"


@pytest.mark.parametrize("goal", [
    "Search is broken on mobile", "Search results ignore diacritics", "Translate button does nothing",
    "Numar gresit de rezultate in raport", "Which of these two approaches is better?",
    "Which database fits us, Postgres or SQLite?", "Which hook is safer to remove?", "Where should the cache live?",
    "Who is responsible for the outage?", "care sunt riscurile acestei migrari?", "unde am ramas?", "vezi ce nu merge",
    "where were we?", "where are we now?", "unde suntem cu refactorizarea?", "arata-mi ce ai schimbat", "show me what changed",
    "where did you put the report?", "unde ai salvat raportul?", "unde se strica parserul?", "where does the parser break?",
    "It hangs since monday.\nSearch for files: 3 found",
])
def test_a_fault_report_or_a_judgement_is_no_lookup(goal):
    assert route(POLICY, goal).model == "opus"


@pytest.mark.parametrize("goal", [
    "ar trebui sa rescriem modulul in rust?", "merita sa rescriem modulul in rust", "merita sa-l rescriem?", "trebuie sa refacem parserul?",
    "sa mutam cache-ul in redis?", "e nevoie sa impart fisierul?", "crezi ca ar trebui sa schimbam ordinea", "trebuie mutat butonul?",
    "nu stiu daca ar trebui sa schimbam ordinea", "poti sa-mi spui daca merita sa rescriem parserul?",
    "do you think we should replace the parser?", "do we need to replace the parser?", "tell me whether we should replace the parser",
    "do we need to move the list lower?", "we need to move the map, right?", "trebuie sa mutam lista mai jos, nu?",
    "nu sunt sigur daca ar trebui sa mutam harta", "if we should replace the map, how long would it take?",
    "do we really need to change the format?", "shall we move the list?", "must we change the format?", "can we move the map without problems?",
    "does it make sense to change the format?", "what if we move the list to the left?", "would it help to move the list?",
    "not sure whether to change the format", "what happens if we change the format?", "nu e mai bine sa mutam lista?",
    "nu stiu daca " + "pentru pagina de start a magazinului pe care am facut-o luna trecuta " * 5 + "ar trebui sa mutam lista mai sus",
])
def test_a_question_whether_to_do_it_orders_nothing(goal):
    assert _cls(goal) == "unclassified"


@pytest.mark.parametrize("goal", [
    "which files change when we move the parser?", "how many files change if we move the list?", "what is the command to build the list?",
    "find what we move to the footer", "the list of hooks, no need to change anything",
    "ce fisiere se schimba cand mutam lista?", "list the hooks we change. Is the list long?",
])
def test_a_lookup_that_only_names_a_change_stays_a_lookup(goal):
    assert _cls(goal) == "explore"


@pytest.mark.parametrize("goal", [
    "daca numele e prea lung sa il scurtezi", "daca userul e din germania sa traduci pagina", "daca pagina e goala sa listezi toti clientii",
    "daca lista e goala sa cauti in arhiva", "daca pretul e in euro sa il convertesti in lei", "if the user is german you should translate the note",
    "ce fisiere trebuie sa schimbam?", "unde trebuie sa adaug fisierul?", "ma ajuti sa gasesc o solutie?",
])
def test_how_the_program_should_behave_is_no_reading_task(goal):
    assert route(POLICY, goal).model != "haiku"


@pytest.mark.parametrize("goal", [
    "shorten the title", "translate the site", "translate the page", "condense the header", "scurteaza titlul", "traduce site-ul",
    "hai sa scurtam titlul, ok?", "as vrea sa scurtezi meniul, se poate?", "ma ajuti sa traduc site-ul?", "convert the page to dark mode",
])
def test_rewording_a_part_of_the_interface_is_a_change(goal):
    assert _cls(goal) == "implement"


@pytest.mark.parametrize("goal", [
    "translate this message into German", "Translate this paragraph into Romanian for the release page", "scurteaza textul asta", "extract the titles from the page", "extrage titlurile din pagina",
    "daca poti, gaseste fisierul cu hookurile", "if you can, find the file with the hooks", "poti sa cauti fisierul cu hookurile?",
])
def test_reading_and_rewording_a_text_stay_cheap(goal):
    assert route(POLICY, goal).model == "haiku"


@pytest.mark.parametrize("goal", [
    "poti sa imparti fisierul in doua?", "ai putea sa rescrii parserul?", "vrei sa muti butonul?", "te rog sa refaci parserul, da?",
    "vreau sa rescrii parserul, ok?", "can you replace the parser?", "could you please replace the parser?",
    "daca pica testul, vreau sa rescrii parserul", "We should replace the parser. Can you do that?", "ar trebui sa rescrii parserul",
    "i want you to rename the map, ok?", "we should move the list lower, ok?", "hai sa mutam lista mai jos, da?",
    "as vrea sa schimbi harta, se poate?", "ma ajuti sa schimb formatul?", "if the list is empty you should hide the table",
    "daca harta e prea mica sa o maresti", "The page is slow; if the map is big i need you to replace it",
    "i need you to move the map, can you do it today?", "sa muti lista mai jos ok?", "sa muti lista mai jos, ok ?",
    "we should move the list lower ok?", "sa muti lista mai jos, merge?", "trebuie sa muti lista mai jos, intelegi?", "sa schimbi harta, poti?",
    "we should move the list lower, yes?", "we need to change the format, could you?",
])
def test_a_request_put_as_a_question_is_an_order(goal):
    assert _cls(goal) == "implement"


@pytest.mark.parametrize("goal", [
    "Fix the parser, update the docs and tell me why is it slow",
    "repair and update the parser, then find out why it hangs",
])
def test_a_change_with_an_unknown_cause_is_a_design(goal):
    assert _cls(goal) == "design"


@pytest.mark.parametrize("goal", [
    "Do a threat model of the API and fix the gaps",
    "Threat model pentru plati si repara ce gasesti", "fa un model de amenintari pentru API si repara golurile",
])
def test_a_change_named_inside_security_work_keeps_the_stronger_model_and_the_verifier(goal):
    assert route(POLICY, goal).model == "opus"
    assert route(POLICY, goal, role="implementer").verifier_model == "opus"


def test_a_review_known_only_by_its_order_keeps_the_verifier_when_risky():
    d = route(POLICY, "testeaza parolele de pe server")
    assert (d.task_class, d.model, d.verifier_model) == ("review", "opus", "opus")


def test_a_worker_is_not_sent_to_the_cheapest_model_by_an_order_alone():
    assert route(POLICY, "tradu README-ul in engleza", role="implementer").model == "sonnet"


@pytest.mark.parametrize("goal,level", [
    ("clear the customers table", "critical"),
    ("goliti tabelele vechi", "critical"),
    ("migreaza schema clientilor", "high"),
    ("schimba credentialele de la server", "high"),
    ("release the new build to pypi", "high"),
    ("change the token of the bot", "high"),
    ("the memory leaks tokens in the log", "high"),
    ("ruleaza scriptul pe live", "high"),
    ("clear the cache and the database", "critical"),
    ("drop the users and orders tables", "critical"),
    ("get rid of the old backups", "critical"),
    ("drop all rows from the table", "high"),
    ("rewrite the history of main", "critical"),
    ("urca pachetul pe npm", "high"),
    ("write a job that deletes the token", "high"),
    ("log the token when the login fails", "high"),
    ("save the token in the browser", "high"),
    ("adauga tokenul in adresa", "high"),
    ("print the token and the token count", "high"),
    ("print the token usage and the token itself", "high"),
    ("push the branch with force", "critical"),
    ("push our work to main with force", "critical"),
    ("fa push pe main cu forta", "critical"),
    ("push my latest commits to origin with force", "critical"),
    ("push everything to the main branch with force", "critical"),
    ("push it --force", "critical"),
    ("fa push la branchul meu pe main cu forta", "critical"),
    ("merge the pull request", "high"),
    ("merge PR 12 into main", "high"),
    ("da merge la pr-ul 12", "high"),
    ("imbina pull requestul", "high"),
    ("create a merge commit for this PR", "high"),
    ("merge the branch into main", "high"),
    ("uneste ramura cu main", "high"),
    ("merge feature/login into main", "high"),
    ("fa merge in main", "high"),
    ("vreau merge la pull requestul 12, nu merge cum trebuie altfel", "high"),
    ("format the usb stick", "critical"),
    ("formateaza stick-ul", "critical"),
    ("format the sd card", "critical"),
    ("formateaza cardul de memorie", "critical"),
    ("formateaza cardul", "critical"),
    ("formateaza telefonul", "critical"),
    ("format c:", "critical"),
    ("formateaza D: si pune windows", "critical"),
    ("format the usb drive, report when done", "critical"),
    ("formateaza stickul, tabelul e salvat", "critical"),
    ("do a full format of the drive", "critical"),
    ("pune site-ul pe server", "high"),
    ("inlocuieste fisierele de pe server", "high"),
    ("update the packages on the server", "high"),
    ("urca fisierele pe server", "high"),
    ("copiaza fisierele noi pe hosting", "high"),
    ("upload the build to the server", "high"),
    ("replace the certificate on the server, name it after the date", "high"),
    ("schimba pagina de pe hosting", "high"),
])
def test_an_action_and_its_object_are_a_live_operation(goal, level):
    assert _level(goal) == level
    assert route(POLICY, f"implement the job, then {goal}").model == "opus"
    d = route(POLICY, goal)
    assert (d.model, d.subagent, d.verifier_model) == ("opus", None, "opus")


@pytest.mark.parametrize("goal", [
    "publish the token count and the token", "save the token count and the session token in the log", "log the token, count the calls",
    "log access token usage per client", "include the token in the error message", "return the token to the client",
    "the token is saved in a cookie", "send the token report back", "find the leaked token report it", "pune token pe server",
])
def test_a_token_is_a_secret_unless_the_word_names_an_amount(goal):
    assert _level(goal) == "high" and route(POLICY, goal).verifier_model == "opus"


@pytest.mark.parametrize("goal", [
    "fix the memory leak in the parser", "add a delete button to the table", "make the page production-ready",
    "handle an empty table in the report", "add a live preview", "explain live reload",
    "count the output tokens per session", "remove the table from the README", "pagina de produse cu un buton nou",
    "arunca o privire peste baza de date", "arunca un ochi pe tabela users", "clear the cache and reload the table",
    "add a clear button to the table", "drop the border from the table header", "get rid of the warning in the db module",
    "clear the selection when the table reloads", "rewrite the history section of the readme", "Fix the live search box",
    "Fix how the player shows live matches", "Add a public API version field to the response",
    "fix the reset button and the key bindings", "urca versiunea in package.json",
    "Drop the cache. The table stays.", "read the page history, then rewrite the intro",
    "log the token count of every call", "add a token budget to the config", "save the token usage in the report",
    "push the change and force a reload of the page", "push the new build, then force the refresh",
    "push an empty commit to force CI to run", "push the page to force a refresh", "push the update so it forces a refresh",
    "fa push pentru a forta un build", "push the change without force", "fa push fara forta",
    "reduce the token cost of the router", "compare the token limits of both models", "change the token budget", "the token window is too small",
    "schimba limita de token", "show the price per token", "arata costul pe token",
    "fix the merge conflicts in the PR", "review the PR and merge the two tables in the report", "nu merge pull to refresh pe mobil",
    "merge main into my branch and fix the conflicts", "fa merge din main in ramura mea", "fa merge cu main in ramura mea",
    "merge the two lists into the main page", "merge the styles into main.css", "nu merge pr-ul", "cum merge pr-ul 12?",
    "de ce nu mai merge branch-ul", "verifica daca merge pr-ul", "merge bine pr-ul meu?",
    "format the sd values with two decimals", "formateaza cardul clientului", "change the text on the server error page",
    "editeaza sectiunea despre instalare pe server din readme", "add an upload button to the server page",
    "write a function that uploads the file to the server", "cum se urca fisierele pe server",
    "format the drive report", "format the usb drive size column", "formateaza numele telefonului in lista",
    "formateaza textul despre pc", "salveaza clipul in format sd", "which format does the usb drive need", "ce format are stickul",
    "change the sort order on the server side", "update the docs on server setup", "change the title on the server card",
    "nu pune fisierul pe niciun server, doar numara randurile", "formateaza cardul de produs din pagina", "formateaza numarul de telefon",
    "formateaza documentul din google drive", "format the note about the usb stick", "replace the mock server in the tests",
    "instaleaza serverul local de test", "schimba textul din pagina de server", "make the sticky header smaller",
])
def test_words_that_only_sound_dangerous_raise_no_risk(goal):
    assert _level(goal) == "medium"


@pytest.mark.parametrize("goal", ["merge the entries in the list", "merge the config files into one", "merge these two files"])
def test_a_merge_of_files_or_rows_is_an_ordinary_change(goal):
    d = route(POLICY, goal)
    assert (d.task_class, d.model, _level(goal)) == ("implement", "sonnet", "medium")


@pytest.mark.parametrize("goal,expected", [
    ("ce parere ai de ideea asta", "unclassified"), ("what do you think about this idea?", "unclassified"),
    ("give me feedback on this logo", "unclassified"), ("ce parere ai de pr-ul asta", "review"),
    ("ce parere ai de codul din router", "review"), ("what do you think of the diff", "review"),
    ("da-mi feedback pe functia de parsare", "review"), ("ce parere ai de idee? repara apoi meniul", "implement"),
])
def test_only_a_piece_of_work_is_reviewed(goal, expected):
    assert _cls(goal) == expected


@pytest.mark.parametrize("goal,expected", [
    ("cum e organizat proiectul asta?", "explore"), ("how is this project organized?", "explore"),
    ("ce contine folderul de rapoarte", "explore"), ("how is the project going?", "unclassified"),
    ("cum ar trebui organizat proiectul?", "design"), ("cum e organizat proiectul si muta testele la un loc", "implement"),
    ("cum e organizat codul si cum l-ai reorganiza", "unclassified"), ("ce contine folderul src si ce ai schimba", "unclassified"),
    ("list the modules and tell me what would you change", "unclassified"), ("arata-mi structura si spune ce recomanzi", "unclassified"),
    ("would you find the file that builds the menu", "explore"),
])
def test_how_a_project_is_laid_out_is_a_lookup(goal, expected):
    assert _cls(goal) == expected


@pytest.mark.parametrize("goal,expected", [
    ("fa un tabel excel cu cheltuielile", "implement"), ("convert the list to xlsx", "implement"),
    ("fa un tabel cu cheltuielile", "summarize"), ("extract the totals from the xlsx", "summarize"),
])
def test_a_spreadsheet_is_written_by_an_agent_that_can_write(goal, expected):
    assert _cls(goal) == expected


@pytest.mark.parametrize("goal,named", [
    ("review the parser", True), ("verifica diff-ul", True), ("audit the customer data for leaks", True),
    ("fa un audit de securitate pe aplicatia mea", True), ("review the parser and the file notes.pdf", True),
    ("analizeaza contractul din fisierul contract.pdf", False), ("analizeaza contractul din oferta.docx", False),
    ("review the lease contract", False), ("check the file reports/2026/lease-v2.final.pdf", False),
])
def test_what_counts_as_a_part_of_a_program(goal, named):
    assert POLICY.intent.names_work(fold_text(goal)) is named


def test_a_policy_without_the_vocabulary_still_loads_and_routes():
    raw = json.loads(DEFAULT_POLICY_PATH.read_text(encoding="utf-8"))
    for entry in raw["task_classes"].values():
        entry.pop("orders")
    for key in ("intent", "risk_stems", "risk_pairs", "risk_amounts", "risk_exempt_phrases"):
        raw["rules"].pop(key)
    older = ClaudeModelPolicy(raw)
    assert route(older, "repara butonul").task_class == "implement"
    assert route(older, "schimba culoarea").task_class == "unclassified"
    assert _level("deploy the service", older) == "high"


@pytest.mark.parametrize("change", [
    lambda raw: raw["task_classes"]["implement"]["orders"].append("repar+x"),
    lambda raw: raw["rules"]["risk_pairs"].append({"level": "severe", "actions": ["a"], "objects": ["b"]}),
    lambda raw: raw["rules"]["risk_pairs"].append({"level": "high", "actions": ["a"]}),
    lambda raw: raw["rules"].update(risk_amounts={"token": ["count"]}),
])
def test_a_malformed_vocabulary_fails_closed(change):
    raw = json.loads(DEFAULT_POLICY_PATH.read_text(encoding="utf-8"))
    change(raw)
    with pytest.raises(ModelRoutingPolicyError):
        ClaudeModelPolicy(raw)


# -- time -------------------------------------------------------------------------------------

@pytest.mark.parametrize("sample", [
    "te rog să verifici parola și șterge fișierele vechi ", "delete the ", "a", "x\n",
    "delete your temp files. ", "delete your temp files. Report now. ", "do not deploy. ", "do not deploy ", "do not deploy, ",
    "sterge fisierele temporare pe care le-ai creat. ", "find it and fix it, ", "ar trebui sa rescriem modulul? ", "sa repari, ",
    "we ", "sa muti ", "delete your temp files. report, the ", "delete your temp files, ", "log the token count ",
])
@pytest.mark.parametrize("size,limit_ms", [(2_048, 15), (200_000, 200), (1_000_000, 2_000)])
def test_routing_time(sample, size, limit_ms):
    """The work grows with the length of the text, not with its square (that would take minutes at 200,000 characters).
    Processor time, with a margin: a busy or slower machine must not turn this red."""
    goal = (sample * (size // len(sample) + 1))[:size]

    def once() -> float:
        start = time.process_time()
        route(POLICY, goal)
        return (time.process_time() - start) * 1000

    assert any(once() < limit_ms for _ in range(7))
