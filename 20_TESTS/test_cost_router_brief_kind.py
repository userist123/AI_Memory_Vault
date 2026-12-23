"""cost-router: what a subagent's brief asks for (lib/brief_kind.py) decides its model and effort, not single words of it.

Plain look-ups went to Opus because of the title the caller sees in its list ("check ..."), because of the sentence about
the agent's own leftovers that every brief must carry, or because one word sounded like a review. The other way round, a
judgement or a change must never be taken for a look-up: that would cost quality.
"""
from __future__ import annotations

import sys
import time
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
sys.path.insert(0, str(Path(__file__).resolve().parent))
import cost_router_isolation as iso  # noqa: E402


@pytest.fixture(autouse=True)
def _isolated_claude_lib():
    iso.enter(SKILL / "lib")
    yield
    iso.leave(SKILL / "lib")


def read(prompt, title="task"):
    from brief_kind import read_brief
    from route import _load_router
    return read_brief(_load_router(), {"description": title, "prompt": prompt})


def risk(text):
    from route import _load_router, policy_path
    mod = _load_router()
    return mod.detect_risk(mod.ClaudeModelPolicy.from_file(policy_path()), text)[0]


LOOK_UP = "Find the file that holds the opening hours and answer with its path."

# the agent's own leftovers ----------------------------------------------------------------------------------------

OWN = """\
Clean up after yourself: delete your temporary files and stop every process you started.
REGULA SFÂNTĂ: șterge fișierele temporare pe care le-ai creat și oprește procesele pornite.
Curățenie: la final șterge ce ai creat.
Before you end, remove the scratch files you created.
When you are done, delete the folder you worked in and say so in one line.
If you start a server, stop it before you answer.
Kill every watcher you launched; leave no background shell behind.
Remove the container you pulled for the test, then report.
Închide browserul deschis de tine și șterge capturile.
Oprește serverul pe care l-ai pornit și raportează într-o linie.
Do not leave screenshots or logs behind.
Wipe the copy of the repository you cloned.
Purge the cache your script filled.
Drop the scratch database you set up for the measurement.
La sfârșit aruncă ciornele tale și închide taburile deschise.
La final șterge folderul în care ai lucrat.
La final șterge fișierele temporare create și oprește procesele pornite.
Dacă pornești serverul, oprește-l la final.
Dacă îți salvezi ceva pe disc, șterge-l înainte să răspunzi.
Lucrează într-o clonă; clona o ștergi la sfârșit.
Curăță ce ai creat tu (liste, capturi) și spune asta.
Nu lăsa nimic în urmă: închide ce ai deschis.
Fă ordine după tine și scrie un rând despre asta.
Cadrele din probele tale le arunci.
Keep the helper script in /tmp and delete it when you are done.
Start the site locally; stop the server at the end.
Open it in a headless browser, then close the browser.
Delete any other file you made; the list stays.
List the processes you launched and kill them.
Take the worktree you made down again and add a line about it.
Orice fereastră deschizi tu, o închizi și notezi asta.
End the processes your script spawned as soon as you have the figures.
Prune the branch copies you made for the comparison.
Oprește procesele pornite, șterge fișierele temporare.
Stop the started servers and delete the temp files.""".splitlines()
OWN.append("Delete /tmp/probe-7 at the end, it is your own folder.")  # hygiene: intentional-absolute-path


@pytest.mark.parametrize("n", range(len(OWN)))
@pytest.mark.parametrize("between", [" ", "\n\n", "\n- "])
def test_what_a_brief_says_about_the_agents_own_leftovers_changes_nothing(n, between):
    brief = read(LOOK_UP + between + OWN[n])
    assert (brief.kind, brief.orders) == ("look-up", ()) and risk(brief.text) == "medium", brief
    assert brief.text.startswith(LOOK_UP)


NOT_ONLY_OWN = """\
Delete your temporary files. The old invoices too.
Delete the files you created and the exports of last year.
Remove the scratch files and every backup older than a week.
Delete the files you created on the production server.
Șterge fișierele temporare pe care le-ai creat și tabela de clienți.
Stop what you started, then stop the mail service.
Can you delete the old users?
You may delete the old releases.
The job runs every night. Delete the files it created.
Clean up the database when you are done.
Curăță după tine și golește coada de mesaje.
Delete your temp files and restart the worker.
Remove your notes, and remove the guests who never paid.
Oprește ce ai pornit și oprește și serviciul de mail.
Delete the drafts of the other team as well.
Oprește temporar serviciul.
Delete the temporary accounts.
Remove the temporary redirect once you have it.
Oprește procesele pornite.
Stop the launched campaigns and delete the temp files.
Close the opened tickets and delete your temp files.
Dacă pornești importul, golește înainte coada.
Curăță ce ai creat tu (și exporturile de anul trecut).
Nu lăsa în urmă exporturile vechi.
Lasă folderul de export gol la final.
Eliberează portul 5000, orice ar rula pe el.
Stop the server you started and any other server that is still running.
Clean up after yourself and after the other helpers.
Delete your test data. That includes the orders Dan typed in.
Finish by emptying the outbox and deleting your notes.
End every session that is still open, yours too.
Close down all the workers on the machine.
Run it in a scratch container and then on the server.
Your branch can go, and Ana's branch with it.
Remove your worktrees and force-remove the others.
Leave the checkout clean by discarding every local change.
Before you go, sweep out whatever is older than a year in the team folder.
Your files are in /srv/shared/letters; delete them when you are finished.""".splitlines()
NOT_ONLY_OWN.append("Delete the temporary files under /var/spool/mail.")  # hygiene: intentional-absolute-path


@pytest.mark.parametrize("n", range(len(NOT_ONLY_OWN)))
def test_what_belongs_to_others_stays_an_order(n):
    for between in (" ", "\n\n"):
        brief = read(LOOK_UP + between + NOT_ONLY_OWN[n])
        assert brief.kind == "change" and brief.orders, brief


def test_only_the_words_about_the_leftovers_are_taken_out():
    from brief_kind import without_leftovers
    kept, stretched = without_leftovers("Șterge fișierele temporare pe care le-ai creat. Vezi și prețurile din „meniu”.")
    assert kept.split() == [".", "Vezi", "și", "prețurile", "din", "„meniu”."] and not stretched
    whole = "Which tables does the nightly job empty? Name them and the file that says so."
    assert without_leftovers(whole) == (whole, [])


# the title --------------------------------------------------------------------------------------------------------

@pytest.mark.parametrize("title", ["Check the opening hours", "Verify the hours", "Review of the hours", "Security audit",
                                   "Plan the next step", "Fix the hours", "Deploy check", "Verifică programul"])
def test_the_title_says_nothing_where_the_prompt_asks_for_something(title):
    assert read(LOOK_UP, title) == read(LOOK_UP)


@pytest.mark.parametrize("prompt", ["As we discussed.", "See the notes in docs/plan.md and do what they say.", "Cum am vorbit."])
def test_the_title_counts_where_the_prompt_asks_for_nothing(prompt):
    assert "Deploy to production" in read(prompt, "Deploy to production").text


# three kinds of work about one thing ------------------------------------------------------------------------------

KINDS = [  # (asks for facts, asks for a judgement, orders a change)
    ("Check which test covers the export and answer with its name.", "Check whether the export is safe under two threads.",
     "Check the export and add the missing test."),
    ("Compare the two price lists and tell me which entries differ.", "Compare the two caches and tell me which one is better for us.",
     "Compare the two price lists and correct the wrong entries."),
    ("How does the importer read a date?", "Why does the importer read some dates wrong?", "Teach the importer to read short dates."),
    ("Which functions write to the audit table?", "Could two of the writers of the audit table block each other?",
     "Move the writers of the audit table into one module."),
    ("Run the parser tests and quote the lines that fail.", "Run the parser tests and find out why two of them fail.",
     "Run the parser tests and repair what fails."),
    ("List the pages that load the old script.", "Which of the pages would break without the old script?",
     "Take the old script out of the pages."),
    ("Verifică în ce fișier e definit prețul și spune-mi linia.", "Verifică dacă regula de preț e corectă pentru reduceri.",
     "Verifică prețul și schimbă-l în 40 de lei."),
    ("Câte rânduri are tabelul cu mese și ce coloane?", "De ce apar unele mese de două ori în tabel?",
     "Adaugă în meniu o pagină cu mesele libere."),
    ("Review the list of links against the docs and list the missing ones.", "Review the diff of the last commit.",
     "Review the list of links and remove the dead ones."),
    ("Which options does the deploy script take?", "What could go wrong when the deploy script stops halfway?",
     "Give the deploy script an option for a dry run."),
]


@pytest.mark.parametrize("n", range(len(KINDS)))
def test_facts_judgement_and_change_are_told_apart(n):
    assert [read(prompt).kind for prompt in KINDS[n]] == ["look-up", "judgement", "change"]


@pytest.mark.parametrize("prompt", [
    "Este sigur fluxul de plată?", "Go over the last four commits as a critical reviewer.", "Read the plan and finish with approve or reject.",
    "Citește fluxul de resetare și vreau un verdict clar.", "Did the last commit change the behaviour of the parser?",
    "Fă un review la meniu și dă problemele pe gravitate.", "Describe how the reset link could be abused.",
    "We want to rename the hook and drop its second argument. Predict what breaks.",
    "Citește planul de rezervă și spune dacă ne-ar ajuta când pică rețeaua.", "The start takes a minute since May. Track down the reason in boot.py.",
    "Read the patch and name anything you would block.", "Do not touch the code; find why the count is off and describe the smallest fix."])
def test_a_judgement_is_heard_in_other_words_too(prompt):
    assert read(prompt).kind == "judgement"


@pytest.mark.parametrize("prompt", [
    "Record the time each page needs to load.", "Run bench/parse.py on both samples. Do it twice and give me the median.",
    "Pornește baza locală și spune-mi ce migrări nu sunt aplicate.", "Rulează exemplele într-o copie a proiectului și notează avertismentele.",
    "Build the image with a temporary tag and report its size.", "Numără comenzile și adaugă un rând despre asta în raport.",
    "Run tools/stock.py --check and paste its last line.", "Rulează tools/count_stoc.py și copiază mesajul exact, dacă dă eroare.",
    "Run the project's own scripts/check_links.sh and report how many links it prints.",
    "Time the search page against your own local instance. Stop that instance after the last call."])
def test_a_step_on_the_way_to_a_fact_is_no_change(prompt):
    assert read(prompt).kind == "look-up"


@pytest.mark.parametrize("prompt", [
    "Run git log and git push, then tell me the last tag.", "Run scripts/check_links.sh --fix and report how many it changed.",
    "Run cleanup.py and tell me the total."])
def test_a_command_that_acts_is_no_look_up(prompt):
    assert read(prompt).kind == "change"


@pytest.mark.parametrize("prompt", ["Make the tests pass.", "Run the tests and make them pass.", "Get the build to pass again.",
                                    "Fă testele să treacă."])
def test_work_until_something_works_is_a_change(prompt):
    assert read(prompt).kind == "change"


@pytest.mark.parametrize("prompt", ["The export job, which runs at night, drops the last line.", "Hello.", "The menu, whose items come from a file, flickers."])
def test_a_statement_is_no_question(prompt):
    assert read(prompt).kind == ""


def test_a_long_brief_is_read_in_time():
    from brief_kind import _read
    from route import _load_router
    mod = _load_router()
    for text in ("you started ", "delete ", "delete your ", "delete the files ", "stop it ", "and the ", "remove it when you ", "your own ",
                 "clone the x ", "use a separate ", "start the a b c ", "is it a b c ", "look a for ", "why ", "review the a ", "do what the ",
                 "temp ", "/tmp/a ",  # hygiene: intentional-absolute-path
                 "- ", ". ", ", ", "( ", "șterge ", "tale ", "de tine ", "when you are done ", "find a possible real ",
                 "would you ", "what is the "):
        start = time.process_time()
        _read.__wrapped__(mod, "", text * (100_000 // len(text)))
        assert time.process_time() - start < 1.5, text  # 0.5 s on a free machine; the square of this length takes minutes
