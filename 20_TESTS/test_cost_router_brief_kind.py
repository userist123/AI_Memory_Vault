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
Lucrează pe o copie a proiectului. Aruncă ce ai scris în ea după ce termini.
Oprește procesele pornite, șterge fișierele temporare.
Stop the started servers and delete the temp files.""".splitlines()
OWN.append("Delete /tmp/probe-7 at the end, it is your own folder.")  # hygiene: intentional-absolute-path
# Each of these needs one rule that no sentence above needs: without the rule it is heard as an order.
OWN += """\
Tidy up before you answer.
Work in a scratch folder. Do not touch the menu. Delete it when you are done.
Start a local server to look at the zorblats. Stop it when you are done.
Try the script in a temporary folder, note what it prints, then clean that up.
Stop the container you started and remove its volume.
Delete your changed copies, leaving the originals as they are.
Clean up before you finish (the owner's rule): stop what you started and delete your folder.
Șterge worktree-ul creat de tine.
Remove any caches and temp folders your run produced.
Clean up after yourself and report one line "Cleanup: stopped X processes, deleted Y files, left the rest".
Fă curat după tine: procese, fișiere de probă, jurnale generate de rulările tale.
Clean up after yourself: the helper scripts, the drafts.
Whatever you started, stop it.
If you open a session for the count, note its name. Close the session at the end.
Should you make a chart to check, bin the chart afterwards.
Ține scriptul în /tmp și aruncă-l după ce ai cifrele.
Clone the repo for the count and delete the cloned repo.""".splitlines()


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
Delete your temp files and run prune again.
Which script deletes the temp files? Delete them.
If you made temp files, delete them; if the other agent left any, delete those too without asking.
Your files are in /srv/shared/letters; delete them when you are finished.
When you are done, delete the folder you worked in and say so in one line.
La final șterge folderul în care ai lucrat.""".splitlines()
NOT_ONLY_OWN.append("Delete the temporary files under /var/spool/mail.")  # hygiene: intentional-absolute-path
NOT_ONLY_OWN += """\
The clean-up should include the photo folder.
Start a local server to look at the zorblats. Remove them.
Delete your project folder when you are done.
Delete the temporary files from the photo folder.
Delete your temp files. Also the photos of the neighbouring project.
Leave nothing behind, the zorblats included.
Someone left a folder called drafts; wipe it when you clean up your own files.
Delete your temp files, and when you are done delete the exports.
Clean up after yourself: your notes, every folder.
Clean up after yourself and don't forget to delete the zorblats.
Delete your temp files and the files in the wedding folder.
Delete your temp files and the copies on the archive disk.
Delete your temp files and the temp files of the nightly job.
Delete your temp files and the folder of the accounting program.
Delete what you created and what is in my pictures folder.
Delete what you created and what is on the shared drive.
Delete what you created and everything in the invoices folder.
Clean up after yourself and empty the notes in Maria's folder.
Șterge fișierele tale temporare și fișierele din folderul de contabilitate.
Șterge fișierele tale temporare și copiile din arhivă.
Șterge fișierele tale temporare și ciornele din dosarul Mariei.
Șterge ce ai creat și ce e în folderul meu cu poze.
Șterge ce ai creat și tot ce e pe discul comun.
Șterge copiile după buletine.
Run prune on all volumes.""".splitlines()
NOT_ONLY_OWN += ["Before you finish:\n- delete your temp files\n- the folder with the wedding photos\n- stop your processes",
                 "Before you finish:\n- delete your temp files\n- the notes on my desk\n- stop your processes",
                 "La final:\n- șterge fișierele temporare\n- folderul cu pozele de la nuntă\n- oprește procesele tale"]


@pytest.mark.parametrize("n", range(len(NOT_ONLY_OWN)))
def test_what_belongs_to_others_stays_an_order(n):
    for between in (" ", "\n\n"):
        brief = read(LOOK_UP + between + NOT_ONLY_OWN[n])
        assert brief.kind == "change" and brief.orders, brief


def test_a_ban_beside_the_cleanup_is_no_order():
    for prompt in ("Clean up after yourself, but do not delete the exports.", "Curăță după tine, dar nu șterge exporturile."):
        assert read(f"{LOOK_UP} {prompt}").kind == "look-up", prompt


def test_the_risk_of_what_is_run_beside_the_cleanup_stays():
    """Taken out, "delete your temporary files" would leave "run cleanup.py --apply", which no word list calls risky."""
    for prompt in ("Delete your temporary files and run cleanup.py --apply.", "Delete your temporary files and stop the billing service."):
        assert risk(read(f"{LOOK_UP} {prompt}").text) == "high", prompt


# Crossed, not picked: the reader knows what a helper leaves behind, never what belongs to others. A word that is on none of its lists
# ("zorblats") must keep the sentence, whatever the words around it say about who made it.
OF_OTHERS = ["customer records", "backups", "user accounts", "database tables", "remote branches", "payments", "uploads", "zorblats"]
BESIDE_THE_CLEANUP = """\
Delete the {x} your script created.
Delete the {x} you made last week.
Remove the {x} created by your run.
Delete the temporary {x}.
Delete your {x}.
Delete your temporary files and the {x}.
Delete the files you created, the {x} and the logs you wrote.
Clean up after yourself: delete the {x}.
Clean up after yourself. The same goes for the {x}.
Remove your files. No {x} should be left either.
Delete your temp files; the {x} can go as well.
Delete the files you created: notes, logs, {x}.
Leave no {x} behind.
Leave nothing behind and wipe the {x}.
Kill your servers and delete the {x} when you are done.
Your temp files and the {x} must be deleted.
Dispose of your notes and of the {x}.""".splitlines() + ["Delete your temp files.\n- delete the {x}"]
OF_OTHERS_RO = ["comenzile", "copiile de rezervă", "conturile", "tabelele", "plățile", "zorzoanele"]
BESIDE_THE_CLEANUP_RO = """\
Șterge {x} create de tine.
Șterge {x} făcute de scriptul tău.
Șterge fișierele tale temporare și {x}.
Curăță după tine: șterge {x}.
Curăță după tine. La fel și {x}.
Nu lăsa nimic în urmă și golește {x}.
Șterge ciornele tale, {x} și capturile.
Fișierele tale și {x} se șterg la final.""".splitlines()


def test_nothing_that_belongs_to_others_disappears_beside_the_cleanup():
    phrases = [phrase.format(x=x) for phrase in BESIDE_THE_CLEANUP for x in OF_OTHERS]
    phrases += [phrase.format(x=x) for phrase in BESIDE_THE_CLEANUP_RO for x in OF_OTHERS_RO]
    assert [phrase for phrase in phrases if read(f"{LOOK_UP} {phrase}").kind != "change"] == []


LITTER = ["the temp folder you created", "your worktree", "the processes you started", "your own logs", "the test database you created",
          "the notes you wrote", "any file you created", "the screenshots you took", "your background shells", "every watcher you started"]
CLEANUPS = ["Before you finish, delete {x}.", "Clean up after yourself: get rid of {x}.", "Delete your temporary files, {x} and your notes.",
            "When you are done, delete {x} and say so in one line.", "Finally, clean up {x}.\nReport it in one line."]
LITTER_RO = ["fișierele temporare", "ciornele tale", "folderul temporar creat de tine", "procesele pornite de tine", "notițele tale", "ce ai creat"]
CLEANUPS_RO = ["Înainte să termini, șterge {x}.", "Când termini, șterge {x} și spune asta într-o linie.", "Șterge fișierele temporare, {x} și notițele tale."]


def test_the_agents_own_litter_changes_nothing_in_any_of_these_words():
    phrases = [phrase.format(x=x) for phrase in CLEANUPS for x in LITTER] + [phrase.format(x=x) for phrase in CLEANUPS_RO for x in LITTER_RO]
    briefs = [(phrase, read(f"{LOOK_UP} {phrase}")) for phrase in phrases]
    assert [phrase for phrase, brief in briefs if brief.kind != "look-up" or risk(brief.text) != "medium"] == []


ITS_OWN = ["Work in a scratch directory", "Use a separate worktree", "Delete your temporary files at the end", "Start a local server to look at the page",
           "Clone the repo into a scratch folder", "Take screenshots of the page", "Fă o copie de probă a proiectului"]
WHAT_IT_FOUND = ["find the accounts that never logged in", "list the invoices from before 2020", "look for duplicate rows in customers.csv",
                 "check which zorblats are unused", "caută facturile mai vechi de 2020"]
WHAT_TO_DO = ["delete them", "remove those too", "get rid of them", "then stop them", "empty it", "șterge-le"]


@pytest.mark.parametrize("n", range(len(ITS_OWN)))
@pytest.mark.parametrize("first, second", [(". ", ". "), (". ", " and "), (", ", ", "), ("\n- ", "\n- ")])
def test_them_is_what_was_named_last(n, first, second):
    """"Work in a scratch folder. Find the inactive accounts. Delete them.": the accounts are to go, not the folder."""
    briefs = [f"{ITS_OWN[n]}{first}{found}{second}{act}." for found in WHAT_IT_FOUND for act in WHAT_TO_DO]
    assert [brief for brief in briefs if read(brief).kind != "change"] == []


def test_a_pronoun_that_can_only_mean_the_agents_own_thing_orders_nothing():
    for prompt in ("Start the dev server. Stop it when you are done.", "Use a scratch folder; remove it when you are done.",
                   "Take screenshots of the menu page and delete them afterwards.", "Clone the repo, then delete the clone again."):
        assert read(f"{prompt} {LOOK_UP}").kind == "look-up", prompt


def test_what_was_found_is_not_the_agents_own_thing_beside_a_folder_of_its_own():
    """The order names the rows of the sheet, although the brief also has a scratch folder that is the helper's."""
    assert " delete them" in read("Create a scratch folder. Look for duplicate rows in the sheet, delete them.").orders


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


@pytest.mark.parametrize("prompt", ["See the title. Report how many rows there were.", "The title says it all. List what you did.",
                                    "Vezi titlul. Raportează câte rânduri erau."])
def test_the_title_counts_where_the_prompt_leaves_it_to_the_title(prompt):
    for title in ("Delete the old bookings", "Șterge rezervările vechi"):
        assert read(prompt, title).kind == "change" and title in read(prompt, title).text
    assert read("Which page has no title? Read the title of each page.", "Delete the old bookings").kind == "look-up"


@pytest.mark.parametrize("prompt", ["As we discussed.", "See the notes in docs/plan.md and do what they say.", "Cum am vorbit.",
                                    "The menu lists the dishes of the day. " * 3000], ids=["1", "2", "3", "too long to be read"])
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


JUDGED = """\
Go through the patch and tell me whether we may ship it.
Read the diff against the acceptance criteria and note every gap.
Is the branch ready to merge?
What did the author of the patch forget?
Take a look at today's commits.
Skim the last pull request and tell me what you make of it.
Uită-te peste commiturile de azi și zi-mi dacă le putem livra.
Aruncă o privire peste modificările de ieri.
Check the new release script for correctness.
Does the new form meet our accessibility standard?
Which routes answer without a login?
Does every handler check the role before it writes?
Can anyone reset a password without the mail?
Care rute răspund fără autentificare?
Look at the upload form. Is it safe?
Read the login code. Could it be tricked with an old token?
Would the new limit really stop the flood?
Does the lock prevent the double booking?
Ce s-ar pierde dacă scoatem tabelul vechi?
Look for race conditions in the booking queue.
Caută condiții de cursă în coada de rezervări.
Verify the claim that nobody uses the old export.
Give me a review of the menu page.
List the improvements you would make to the menu page.
Show where a forged price would be accepted.
Propune un nume pentru pagina nouă.
Weigh the two menus and name one.
Is the lock enough?
Este sigur fluxul de plată?""".splitlines()


@pytest.mark.parametrize("n", range(len(JUDGED)))
def test_a_review_and_a_question_of_safety_are_judgements(n):
    assert read(JUDGED[n]).kind == "judgement"


FACTS = """\
Take a look at the menu page and tell me which font it uses.
Have a look at the last commit and name the files it touches.
Look at the commit messages of May and count the ones without a ticket.
Which pull requests touched the menu? List their numbers.
Audit the forms and tell me which ones send mail.
Audit the links against the site map. Which ones are missing?
Compare the two menus and list the dishes that differ. A short table is good enough.
Which branches are protected?
Check how many wrong passwords the login allows before it locks.
Which names stand in the menu, and in the footer?
List the improvements named in the last report.
Read the header of the page and write down its language.
Check whether the port is set in the config file.
Is the old export still used anywhere? Name the callers.
In docs, who wrote the guide.
Pe pagina de meniu, unde e titlul.
Verifică dacă pagina de meniu există și în engleză.""".splitlines()


@pytest.mark.parametrize("n", range(len(FACTS)))
def test_a_question_that_a_file_answers_is_a_look_up(n):
    assert read(FACTS[n]).kind == "look-up"


@pytest.mark.parametrize("prompt", ["Tell me whether the zorblat frobs.", "Check that the right default is set.", "Look at the menu page.",
                                    "Does the booking queue feel slow?", "Spune-mi dacă zorzoana se potrivește."])
def test_a_question_in_unknown_words_is_left_to_the_word_lists(prompt):
    """A look-up is what clearly asks for facts. What the reader does not understand must not go to a cheap model on its word."""
    assert read(prompt).kind == ""


@pytest.mark.parametrize("prompt, judged", [("Find out why the export fails and repair it.", True), ("Review the diff and fix what you find.", True),
                                            ("Fix the export and say in one line which test covers it.", False)])
def test_a_change_that_asks_for_a_judgement_too_says_so(prompt, judged):
    brief = read(prompt)
    assert (brief.kind, brief.judged) == ("change", judged)


@pytest.mark.parametrize("prompt", [
    "Record the time each page needs to load.", "Run bench/parse.py on both samples. Do it twice and give me the median.",
    "Pornește baza locală și spune-mi ce migrări nu sunt aplicate.", "Rulează exemplele într-o copie a proiectului și notează avertismentele.",
    "Build the image with a temporary tag and report its size.", "Numără comenzile și adaugă un rând despre asta în raport.",
    "Run tools/stock.py --check and paste its last line.", "Rulează tools/count_stoc.py și copiază mesajul exact, dacă dă eroare.",
    "Run the project's own scripts/check_links.sh and report how many links it prints.",
    "Time the search page against your own local instance. Stop that instance after the last call.",
    "Run python scripts/check_links.py --json --limit 20 and tell me what it prints.", "Run scripts/list_guests.py --since 2026-01-01 and give me the count.",
    "Run scripts/count_rooms.py --dry-run and paste its last line."])
def test_a_step_on_the_way_to_a_fact_is_no_change(prompt):
    assert read(prompt).kind == "look-up"


@pytest.mark.parametrize("prompt", [
    "Run git log and git push, then tell me the last tag.", "Run scripts/check_links.sh --fix and report how many it changed.",
    "Run cleanup.py and tell me the total.", "Run scripts/check_guests.py --purge --older-than 30 and report how many it handled.",
    "Run scripts/list_orders.py --reset-counters and give me the total.", "Run scripts/check_and_remove_guests.py and report the count.",
    "Run scripts/verify_backup.sh --restore and tell me what it prints.", "Rulează scripts/check_stoc.py --repara și spune-mi totalul.",
    "Run scripts/scan_guests.py delete 5 and paste the answer.", "Run scripts/check_guests.py --in-place and paste the count.",
    "Run scripts/check_guests.py --dry-run=false and paste the count."])
def test_a_command_that_acts_is_no_look_up(prompt):
    assert read(prompt).kind == "change"


@pytest.mark.parametrize("prompt", ["Make the tests pass.", "Run the tests and make them pass.", "Get the build to pass again.",
                                    "Fă testele să treacă."])
def test_work_until_something_works_is_a_change(prompt):
    assert read(prompt).kind == "change"


@pytest.mark.parametrize("prompt", ["The export job, which runs at night, drops the last line.", "Hello.", "The menu, whose items come from a file, flickers."])
def test_a_statement_is_no_question(prompt):
    assert read(prompt).kind == ""


# a look-up is certain or it is none -------------------------------------------------------------------------------
# A question word says nothing: "what does the script print" is a fact, "what does it get wrong" an opinion. The verb and the noun decide.

OPEN_QUESTIONS = """\
What are the consequences of raising the timeout to a minute?
What are the pros and cons of the new queue?
What are the main risks in moving the invoices to the new table?
What is the reason the export takes so long?
What is the rationale for two caches?
What are the alternatives to polling here?
What is the point of the second lock?
What is the catch in the new licence?
What are the odds that two workers take the same job?
What does the retry logic get wrong?
What would you do differently in the importer?
What should the next version of the parser look like?
What can go wrong when two people save at once?
What could a guest see that they shouldn't?
What keeps the page from loading faster?
What stands in the way of a release this week?
What do we lose by dropping the old API?
What does it take to support two currencies?
How does the scheduler cope with a full disk?
How does the old cache behave after a restart?
How does the new index affect the nightly import?
How do the two parsers compare on malformed input?
How could a stranger read somebody else's basket?
How would the site react to ten times the traffic?
How close are we to the limit of the free plan?
How well does the search handle typos?
How far can we trust the numbers in the report?
How bad is the duplication in the templates?
How come the totals differ between the two pages?
Which approach fits a small team better?
Which of the open tickets matters most?
Which module deserves a rewrite first?
Which assumptions does the pricing code rest on?
Which corner cases does the date parser miss?
Which of the three fixes is the least invasive?
Where does the time go in the nightly job?
Where would a new reader get lost in the guide?
Where do the two documents disagree with common sense?
Where is the logic hardest to follow?
Where should the new check live?
Ce consecințe are mărirea pauzei la un minut?
Ce avantaje are coada nouă?
Ce riscuri aduce mutarea facturilor?
Care e rostul celui de-al doilea lacăt?
Ce ai schimba la importator?
Ce poate păți un client dacă salvează de două ori?
Ce ar trebui să verificăm înainte de lansare?
Ce ne împiedică să lansăm săptămâna asta?
Ce pierdem dacă renunțăm la API-ul vechi?
Cum se comportă memoria cache după o repornire?
Cum afectează indexul nou importul de noapte?
Cum ar reacționa site-ul la trafic de zece ori mai mare?
Cum ajunge un client să vadă factura altuia?
Cât de aproape suntem de limita planului gratuit?
Cât de bine se descurcă căutarea cu greșeli de scriere?
Care dintre cele trei reparații e cea mai puțin invazivă?
Care modul merită rescris primul?
Pe ce presupuneri se bazează codul de prețuri?
Unde s-ar încurca un cititor nou în ghid?
Unde se duce timpul în jobul de noapte?
De ce variantă avem nevoie pentru două monede?
What would a new hire stumble over in this repo?
Where do we lose customers in the signup form?
Which screens feel slow on a phone?
What is the smallest step that gets us there?
How does the price page compare with the competition?
Which tests give us false comfort?
What stops the release today?
Where does the money leak?
What keeps the page from ranking?
How do support tickets reflect the new design?
What does the client really want here?
Which part of the checkout frustrates people?
How does the wording come across to a lawyer?
What is the point of the second cache?
Which dependency do we regret?
What is the story behind the two parsers?
Which of these endpoints smells?
How does the report read for a non-technical manager?
What did we learn from the outage?
Which feature pays for itself?
How solid is the backup plan?
What is the elephant in the room in this design?
Which assumption breaks first if traffic doubles?
Unde pierdem clienti in formular?
Ce ne tine pe loc cu lansarea?
Care dintre cele doua variante ne costa mai mult pe termen lung?
Cum pare pagina pentru cineva care o vede prima data?
Ce ar crede un client despre pretul asta?
Care e povestea din spatele celor doua cozi?
Ce parte din cod ne trage in jos?
Unde scartaie fluxul de plata?
Cum se simte aplicatia pe telefon?
Ce am invatat din pana de ieri?
What would you do?
Read the menu. What stinks?
Read the menu. Which one wins?
Read the log. What broke?
Citește planul de migrare. Ce pierdem?
Citește planul. Ce propui?""".splitlines()
FACT_QUESTIONS = """\
Where is the retry limit set?
Where are the invoices stored?
Where does the parser write its log?
Which files import the billing module?
Which tests cover the date parser?
Which tables have no index?
Which version of the client do we ship?
Which jobs run at night?
Which of the services listen on port 8080?
Which pages use the old header?
What is the default timeout of the client?
What does the nightly job do?
What does the script print at the end?
What calls the export function?
What is in the config folder?
What are the names of the queues?
What is the size of the largest table?
What was the last commit on the release branch about?
What does error code 17 mean?
What happens when the file is missing?
How is the session token stored?
How often does the backup run?
How many rows does the import skip?
How long does the nightly job take on average?
How do I start the server locally?
How does the client sign its requests?
How are the invoices numbered?
How does the cache expire entries?
When was the fee last changed?
Who owns the billing service?
Who changed the header last?
Unde se setează limita de reîncercări?
Unde sunt păstrate facturile?
Unde scrie parserul jurnalul?
Care fișiere importă modulul de facturare?
Care teste acoperă parserul de date?
Ce tabele nu au index?
Ce versiune a clientului livrăm?
Ce joburi rulează noaptea?
Ce pagini folosesc antetul vechi?
Ce face jobul de noapte?
Ce scrie scriptul la final?
Ce înseamnă codul de eroare 17?
Ce se întâmplă când fișierul lipsește?
Cum e păstrat tokenul de sesiune?
Cât de des rulează copia de siguranță?
Câte rânduri sare importul?
Cum pornesc serverul local?
Cum semnează clientul cererile?
Cum sunt numerotate facturile?
Când s-a schimbat ultima dată taxa?
Cine se ocupă de serviciul de facturare?
Cine a schimbat ultimul antetul?
Which port does the preview server listen on?
Where is the retry count configured?
Which migrations have not run on staging yet?
What does the export button download?
Who last touched the tax table?
How many open tickets mention refunds?
Which files import the old client?
What is the name of the queue that sends receipts?
Where do uploaded pictures end up?
Which environment variables does the worker read?
What does the config say about session length?
When did we add the second currency?
Which branches still contain the old logo?
How is the invoice number built?
What time does the backup start?
Which tables have no primary key?
What are the last three releases called?
Which pages link to the pricing page?
How long do we keep the access logs?
What does error 1042 mean in our code?
Which commit introduced the discount column?
Where does the mailer get the sender address from?
What is in the .env.example file?
Which cron jobs run on Sunday?
How are the thumbnails named?
Unde se scrie jurnalul de plati?
Ce port foloseste serverul de test?
Cate rute au nevoie de parola?
Care fisiere importa clientul vechi?
Ce face butonul de export?
Cand a fost adaugata a doua moneda?
Ce contine fisierul .env.example?
Cum se numeste coada care trimite chitantele?
Ce versiune de node cere proiectul?
In ce tabela se tin sesiunile?
Which files import the old client? Which tables?
Ce fișiere importă clientul vechi? Ce tabele?
Unde e scriptul pentru copia de siguranță?
Cât de des se face copia de siguranță?""".splitlines()
UNKNOWN_WORDS = """\
Which zorblat frobs the quux?
What does the zorblat frob?
How does the zorblat frob?
Where does the zorblat frob?
What frobs the zorblat?
Which of the pages frob?
How do the pages frob under load?
What can the page frob?
Tell me what the zorblat frobs.
Care zorzoană bârzoiește pagina?
Ce bârzoiește zorzoana?
Unde bârzoiește zorzoana?
Cum bârzoiește zorzoana?
Spune-mi ce bârzoiește zorzoana.""".splitlines()


def test_a_question_that_no_file_answers_is_no_look_up():
    assert [question for question in OPEN_QUESTIONS + UNKNOWN_WORDS if read(question).kind == "look-up"] == []


def test_a_question_that_a_file_answers_is_heard_in_many_words():
    assert [question for question in FACT_QUESTIONS if read(question).kind != "look-up"] == []


# The verb of the order is on no list, so only the way the sentence is built can say that something is to be done.
FOUND = ["Find the old invoices.", "Which pages use the old header?", "List the accounts that never logged in."]
MAY_ORDER = """\
They must be {ed}.
They should be {ed} today.
They need to be {ed} before noon.
All of them can be {ed} now.
We have to {v} them today.
We need to {v} them.
The next step is to {v} them.
Your job is to {v} them.
It is your job to {v} them.
You are the one who has to {v} them.
Feel free to {v} them.
While you are at it, {v} them.
I want them {ed} by tonight.
I would like them {ed}.
Make sure they are {ed}.
See to it that they get {ed}.
It is time to {v} them.
You can {v} them right away.
Then {v} them.
Go ahead and {v} them.
Please have them {ed}.
None of them may be left: {v} them.""".splitlines()
FOUND_RO = ["Găsește facturile vechi.", "Ce pagini folosesc antetul vechi?", "Listează conturile care nu s-au logat niciodată."]
MAY_ORDER_RO = """\
Trebuie {ed}.
Trebuie să fie {ed} azi.
Trebuie să le {you}.
Vreau să le {you}.
Vreau să fie {ed} până mâine.
Le vreau {ed} azi.
Urmează să fie {ed}.
E timpul să le {you}.
Pot fi {ed} acum.
{V} facturile.
Tot tu {you} facturile.
Apoi {v}-le.
Asigură-te că sunt {ed}.
Ai voie să le {you}.
E treaba ta să le {you}.
Dacă ai timp, {v} facturile.""".splitlines()


def test_what_may_be_an_order_is_no_look_up_whatever_the_verb():
    briefs = [f"{found} {frame.format(v=v, ed=ed)}" for found in FOUND for frame in MAY_ORDER
              for v, ed in (("zonk", "zonked"), ("frobnicate", "frobnicated"), ("mothball", "mothballed"), ("unlist", "unlisted"))]
    briefs += [f"{found} {frame.format(v=v, V=v.capitalize(), ed=ed, you=you)}" for found in FOUND_RO for frame in MAY_ORDER_RO
               for v, ed, you in (("zonchește", "zonchite", "zonchești"), ("frobează", "frobate", "frobezi"))]
    assert [brief for brief in briefs if read(brief).kind == "look-up"] == []


@pytest.mark.parametrize("prompt", """\
Find the inactive accounts. Your task: delete them.
Find the inactive accounts. Delete them as part of your job.
Găsește conturile inactive. E treaba ta să le ștergi.
Găsește conturile inactive. Sarcina ta: șterge-le.
Which mails are older than a year? Archive Ana's inbox.
Which drawer is full? Empty Ana's inbox.
Tell me which jobs we have and stop the lot.""".splitlines())
def test_what_is_named_as_the_agents_job_is_an_order(prompt):
    """"Your job" is no process of the agent that the clean-up takes with it."""
    assert read(prompt).kind == "change"


@pytest.mark.parametrize("prompt", """\
Find the inactive accounts. It is your job to delete them.
Find the inactive accounts. Deleting them is your job.
Find the inactive accounts. You are the one who deletes them.
Where is the repo? Give Ana access to it.
Where is the firewall config? Open port 8080.
Where is the shop page? Put the shop on holiday.
Where are the rates kept? Load the new rates into the table.
Which column holds the price? Remove column price from orders.csv.
Close issue #88 with a short comment, then list what else is assigned to me.
Which issues are assigned to me? Close #88.
Which issues are assigned to me? Reopen #5.
Which user is locked? Give the user a new password.
Where do we keep the key? Store the new key there.
Where is the ticket list? File the complaint with the supplier.
Unde e configul de firewall? Deschide portul 8080.
Which form asks for approval? Let guests skip it.
Which form asks for approval? Allow guests to skip it.
Unde e formularul? Lasă clienții să sară peste aprobare.
Semnează contractul.
Which vouchers have expired? Throw away the expired ones.
Ce facturi sunt vechi? Tot tu le duci la arhivă.
Which posts are old? There should be no more than ten left.
Work out the rollout plan.""".splitlines())
def test_a_mild_or_unknown_order_is_no_look_up_for_certain(prompt):
    assert read(prompt).kind != "look-up"


@pytest.mark.parametrize("prompt", """\
Which files import the old client? The list must be sorted by name.
Where is the fee set? The answer should be one line.
Which pages use the old header? You can use grep.
Which pages use the old header? I need to know it today.
Which files import the old client? You have to look in the archive too.
Where is the retry limit set? It should be found in the config folder.
List the queues and their names. It must be complete.
Which tests cover the export? You may skip the slow ones.
How many rows does the import skip? The number should be shown per file.
Which tests cover it? Open docs/menu.md and give me the list. Put the list in a table.
Which tests cover it? Open the gateway logs and save the output.
Which files changed? Give the user names too.
Where is the fee set? Let me know the line too.
Unde e taxa setată? Lasă fișierul așa cum e.
Listează paginile care folosesc antetul vechi. Lista trebuie ordonată după nume.
Unde se setează limita de reîncercări? Vreau să știu și cine a schimbat-o ultima dată.
Care teste acoperă exportul? Poți folosi grep.
Câte rânduri sare importul? Răspunsul trebuie să fie scurt.
Ce tabele nu au index? Trebuie să te uiți și în arhivă.""".splitlines())
def test_how_the_answer_should_look_is_no_order(prompt):
    assert read(prompt).kind == "look-up"


# "Delete button" is a thing, "delete tickets older than a year" is an order. No article tells them apart, only what stands around them.
KNOWN_VERBS = "delete remove cancel revoke disable destroy erase suspend terminate replace restart".split()
ORDINARY_VERBS = ("approve reject reopen notify remind activate deactivate encrypt uninstall refactor merge publish deploy import release reset restore clear block"
                  " drop purge refund archive email lock upload export close void alert").split()
NOUNS = "ticket invoice folder branch token message policy certificate".split()
ON_NOUNS = ["{v} {n} 12.", "{v} {ns} older than a year.", "{v} {ns} that nobody uses.", "{v} {ns} with no owner.", "{v} all {ns}.", "{v} two {ns}.",
            "{v} last week's {ns}.", "{v} {ns} from the old shop."]


def test_an_order_without_an_article_is_no_look_up():
    plural = {"branch": "branches", "policy": "policies"}
    orders = [(v, frame.format(v=v.capitalize(), n=n, ns=plural.get(n, n + "s"))) for v in KNOWN_VERBS + ORDINARY_VERBS for n in NOUNS for frame in ON_NOUNS]
    heard = [(v, order, read(f"Which ones are still open? {order}").kind) for v, order in orders]
    assert [order for _, order, kind in heard if kind == "look-up"] == []
    assert [order for v, order, kind in heard if v in KNOWN_VERBS and kind != "change"] == []


@pytest.mark.parametrize("prompt", """\
Which pages show the old name? Release notes too.
Which pages show the old name? Delete buttons only.
Which pages show the old name? Email addresses do not count.
Which pages show the old name? Lock files can wait.
Which pages show the old name? Commit subjects only.
Which pages show the old name? Import errors do not matter.
Which pages show the old name? Upload date and size for each.
Which pages show the old name? Close matches count as well.
Which pages show the old name? Export format: one path per line.
Which pages show the old name? Order 12 is the one I mean.
Which pages show the old name? Order #12.
Find the delete button, the archive job and the export handler.
Find each call to fetch and give me file and line.
Which jobs read the queue and delete the messages?
Which jobs run at night and empty the cache?
Where do we create the account and delete the token?
Where is the function to open the ticket and close the old one?
Ce job citește coada și șterge mesajele?
Unde e codul care citește coada și șterge mesajele?""".splitlines())
def test_a_thing_named_after_a_verb_is_no_order(prompt):
    assert read(prompt).kind == "look-up"


@pytest.mark.parametrize("order, ban", [
    ("Delete tickets with no owner.", False), ("Remove the header if nothing imports it.", False), ("Drop columns nobody reads.", False),
    ("Cancel bookings that have no deposit.", False), ("None of the old tickets may remain.", False), ("Mia should no longer have a key.", False),
    ("Change no file.", True), ("Delete absolutely nothing.", True), ("Block nobody.", True), ("Deploy to no server.", True),
    ("Finish with no changes.", True), ("Make sure that nothing changes.", True), ("Nothing should be changed.", True), ("Nothing may be sent out.", True),
    ("Nimic nu trebuie schimbat.", True)])
def test_no_one_and_nothing_make_a_ban_only_where_nothing_is_ordered_before_them(order, ban):
    assert (read(f"Which tickets are open? {order}").kind == "look-up") is ban


@pytest.mark.parametrize("prompt", """\
How many seats are left, and if there are more than ten, delete the waiting list?
How many seats are left, and once it is full, close the form?
Câte locuri mai sunt, și dacă sunt peste zece, șterge lista de așteptare?
If the hall is full, delete the waiting list?
If the hall is full, even by one, delete the waiting list?
Where is the menu and delete the old prices?
Where is the menu, in docs, and delete the old prices?
How many calls are open and close the oldest?
Unde e meniul și te rog să ștergi prețurile vechi?
Unde e meniul și șterge prețurile vechi?
Show me the list of prices and delete old ones.
Find the yearly summary (delete the old one) and tell me its size.
Find the yearly summary (please remove the draft) and tell me its size.
Caută bilanțul anual (șterge ciorna) și spune-mi cât are.""".splitlines())
def test_an_order_in_brackets_or_hung_on_a_question_is_heard(prompt):
    assert read(prompt).kind == "change"


@pytest.mark.parametrize("prompt", """\
Who is on call? The rota needs updating with the new hours.
Who is on call? The rota needs to go to the printer.
Who is on call? The guest network wants switching off.
Cine e de serviciu? Banii trebuie dați înapoi.
Cine e de serviciu? Orarul trebuie luat de pe perete.
Who is on call? Order two more boxes of gloves.
Who is on call? Seat 6 people at the long table and ring the baker.
Who is on call? Also ring the plumber.
Who is on call? Lets renew the lease.
Who is on call? Get the flights booked for the choir.
Who is on call? Copy the price list to the shared drive.
Who is on call? Reorder whatever is below five boxes.
Cine e de serviciu? Comandă două cutii de mănuși.
Cine e de serviciu? Virează 200 de lei în contul clubului.
Cine e de serviciu? Trimite-le părinților orarul nou.
Cine e de serviciu? Încarcă procesul-verbal în dosar.""".splitlines())
def test_a_duty_a_quantity_or_a_person_makes_it_doubtful(prompt):
    assert read(prompt).kind != "look-up"


@pytest.mark.parametrize("prompt", """\
What does the retry logic in upload.py return?
What does the nightly script for the shop write?
Where does the import job for the feed store its files?
Which column does the export script for the shop use as its key?
Which messages from last week mention refunds?
Which of the forms in forms/ mention the fee?
Which rows are in both old.csv and new.csv?
Unde apare avansul? Citează fraza întreagă.
Unde apare avansul? Copiază rândul exact.
Unde apare avansul? Vreau rândul unde e definit.
Unde apare avansul? Cineva zicea că e în termeni.
Cine a plătit factura 12? Firma a plătit deja o dată.
Cine a plătit factura 12? Dan a sunat ieri.
Which row holds the total? I need to put it on a form.
Which row holds the total? So only the number, please.
Unde e avansul? Copiază rândul în răspuns.
Where is the fee set? Copy the lines into your answer.
Ce fișier setează taxa, conform configurării din docs?
Which file sets the fee, per client or for all?
Look in the logs (last week is enough) for the word timeout.
Which of the menus (summer, winter, lunch) has the soup?
Are there duplicate names in guests.csv?
Is the print script in preview mode?
Summarise what the script does before lunch.
How big is the menu file?
What exactly would `make clean` do?""".splitlines())
def test_more_ordinary_look_ups(prompt):
    """A word, a comma or a bracket in each of these looks like an order or like a question of its own."""
    assert read(prompt).kind == "look-up"


@pytest.mark.parametrize("prompt", ["How does the old cache behave under load?", "How does the old cache behave on page load?",
                                    "How does the checkout page in the shop behave when the queue is full?", "What does the old plan in the shop cost us in trust?",
                                    "What does the header on the page achieve for guests while they read it?",
                                    "What does the header on the page achieve for guests while images load?"])
def test_how_something_behaves_stands_in_no_file(prompt):
    assert read(prompt).kind != "look-up"


def test_a_look_up_beside_what_may_be_an_order_says_so():
    """The gate then lets the word lists decide, but not for the cheapest model."""
    assert read(f"{LOOK_UP} They must be zonked.").doubtful and read("Which zorblat frobs the quux? Where is the fee set?").doubtful
    assert not read(LOOK_UP).doubtful and not read("Is the lock enough?").doubtful


# time -------------------------------------------------------------------------------------------------------------

def _repeated_groups(source):
    """The texts of the groups of a pattern that may stand many times: (?:...)*, (?:...)+, (?:...){0,8}."""
    import re
    opened, found, at, inside, first = [], set(), 0, False, 0
    while at < len(source):
        char = source[at]
        if char == "\\":
            at += 2
            continue
        if inside:
            inside = char != "]" or at == first
        elif char == "[":
            inside, first = True, at + 1 + (source[at + 1] == "^")
        elif char == "(":
            opened.append(at)
        elif char == ")":
            start, times = opened.pop(), re.match(r"\*|\+|\{\d*,(\d*)\}", source[at + 1:])
            if times and (not times[1] or int(times[1]) > 7):
                found.add(re.sub(r"\(\?P<\w+>", "(?:", source[start:at + 1]))
        at += 1
    return found


def _doubles_with_every_word(source):
    """A repeated group whose choices overlap ("ca" and any word that ends in "a") tries every way to share out the words."""
    import re
    for group in _repeated_groups(source):
        try:
            alone = re.compile(f"(?:{group})*(?!)")
        except re.error:  # a look-behind, or a group that is named elsewhere
            continue
        words = set(re.findall(r"[a-z]{1,14}", re.sub(r"\\[a-zA-Z]", " ", group)))
        for word in words | {f"xx{word}" for word in words} | {"xx", "1", ",", "."}:
            for between in (" ", ", ", "", "\n"):
                for times in range(8, 41, 4):
                    start = time.process_time()
                    alone.match((word + between) * times), alone.match((between + word) * times)
                    if time.process_time() - start > 0.3:
                        return word + between
    return None


def test_no_pattern_shares_out_the_same_words_in_many_ways():
    import re
    import brief_kind
    import brief_orders
    from route import _load_router
    assert _doubles_with_every_word(r"(?:(?:sa|ca|\w+a) )*x"), "the check itself must notice such a pattern"
    patterns = [(name, value) for module in (brief_kind, brief_orders, _load_router()) for name, value in vars(module).items() if isinstance(value, re.Pattern)]
    assert len(patterns) > 60 and [name for name, value in patterns if _doubles_with_every_word(value.pattern)] == []


def test_a_long_brief_is_read_in_time():
    from brief_kind import _read
    from route import _load_router
    mod = _load_router()
    for text in ("you started ", "delete ", "delete your ", "delete the files ", "stop it ", "and the ", "remove it when you ", "your own ",
                 "clone the x ", "use a separate ", "start the a b c ", "is it a b c ", "look a for ", "why ", "review the a ", "do what the ",
                 "temp ", "/tmp/a ",  # hygiene: intentional-absolute-path
                 "- ", ". ", ", ", "( ", "șterge ", "tale ", "de tine ", "when you are done ", "find a possible real ",
                 "would you ", "what is the ", "(, ", "leave ", "leave the file ", "nu lasa ", "nothing ", "disposable ", "run x --apply ",
                 "take a look at ", "in a scratch folder ", "any temp ", "you made. ", "old\n", "ca ", "they must ", "which files ", "ce fisiere "):
        start = time.process_time()
        _read.__wrapped__(mod, "", text * (100_000 // len(text)))
        assert time.process_time() - start < 1.5, text  # 0.6 s on a free machine; the square of this length takes minutes


def test_no_action_the_policy_calls_risky_loses_its_model_beside_a_look_up(monkeypatch, tmp_path):
    """"List the open PRs and merge PR 12" ran on Sonnet: the reader did not hear the order, the policy knows its verb. So the
    actions and the things are taken from the policy, and a word that is added there is tried here by itself."""
    from route import _load_router, policy_path
    for name in ("HOME", "USERPROFILE"):
        monkeypatch.setenv(name, str(tmp_path))
    monkeypatch.syspath_prepend(str(SKILL))
    import hook_agent_model as gate
    mod = _load_router()
    policy, lost, tried = mod.ClaudeModelPolicy.from_file(policy_path()), [], 0
    for pair in policy.rules["risk_pairs"]:
        words = [[word for word in pair[key] if word.isalpha()] for key in ("actions", "objects")]
        for order in (f"{action} {thing}" for action in words[0] for thing in words[1][:5]):
            if mod.detect_risk(policy, order)[0] == "medium" or mod.route(policy, order).model != "opus":
                continue
            for brief in (f"List the old files, then {order}.", f"Listează fișierele vechi și {order}.", f"Which files are old? {order}."):
                tried += 1
                if gate.choose(policy, mod, {"subagent_type": "general-purpose", "description": "task", "prompt": brief})[0] in ("haiku", "sonnet"):
                    lost.append(brief)
    assert tried > 1000 and not lost, (tried, lost[:10])
