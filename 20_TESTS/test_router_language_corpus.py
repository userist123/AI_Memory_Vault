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
    text = risk_text("Delete the temp files you created. Then delete the old production backups.")
    assert text.split() == ["then", "delete", "the", "old", "production", "backups."]


# -- bans -------------------------------------------------------------------------------

BANS = json.loads((Path(__file__).parent / "fixtures" / "router_prohibitions.json").read_text(encoding="utf-8"))["prompts"]


@pytest.mark.parametrize("goal", BANS)
def test_a_ban_never_lowers_the_risk(goal):
    """"Do not deploy" counts like any other mention of a deployment: the text around it can take the ban back."""
    assert _level(goal) in RISKY and _level(f"Implement the nightly customer job and add tests. {goal}") in RISKY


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
@pytest.mark.parametrize("size,limit_ms", [(2_048, 15), (200_000, 200)])
def test_routing_time(sample, size, limit_ms):
    """The work grows with the length of the text, not with its square (that would take minutes at 200,000 characters).
    Processor time, with a margin: a busy or slower machine must not turn this red."""
    goal = (sample * (size // len(sample) + 1))[:size]

    def once() -> float:
        start = time.process_time()
        route(POLICY, goal)
        return (time.process_time() - start) * 1000

    assert min(once() for _ in range(7)) < limit_ms
