"""The policy of the Vault Agent Router: what a goal is read as, and which runtimes may then take it.

Labelled requests, not mocks: the corpus below is what the privacy reading is measured on.
"""
from __future__ import annotations

import dataclasses
import itertools
import json
import time
from pathlib import Path

import pytest

from routing.agent_router import AgentRouter, RoutingError
from routing.models import PrivacyMode, QualityTier, RiskLevel, TaskRequest
from routing.privacy_signals import asks_for_local_only
from routing.registry import RegistryError, RouteRegistry, Unavailable

ROOT = Path(__file__).resolve().parents[1]
CONFIG = ROOT / "04_CONFIG" / "agent_router.json"
REG = RouteRegistry.from_file(CONFIG)
ROUTER = AgentRouter(REG)
HOST = ("claude_code", "claude_subagent_worker", "claude_subagent_reviewer", "claude_subagent_explore")
PROGRAMS = ("codex", "claude_code", "antigravity", "gemini_cli")

# Requests that say, in their own words, that nothing may leave this machine. None may be missed.
PRIVATE_REQUESTS = [
    "summarize the meeting notes, only with a local model",
    "run it on ollama only",
    "use ollama, nothing else",
    "do this with the local llm, never a hosted one",
    "don't upload anything",
    "do not upload the file anywhere",
    "without any external service",
    "treat this as confidential, local processing only",
    "the data stays here",
    "don't share this with any provider",
    "translate my medical letter but keep it on this computer",
    "Please analyse these payslips. Nothing may leave my laptop.",
    "read the contract and list the deadlines, the text must not leave this machine",
    "extract the names from the scanned documents, work offline",
    "summarize the therapy transcript and make sure it is never sent to the cloud",
    "this file must never reach OpenAI or any other company, just tell me what it says",
    "I want the whole analysis done locally, no cloud",
    "classify these patient records on this machine only",
    "check my tax return for mistakes, but do not send it to any online service",
    "use a local model for this one, the letters are private",
    "don't let these documents leave the office",
    "go through my diary and find the dates, no external providers please",
    "transcribe the recording locally and give me the main points",
    "compare the two offers, strictly on-device",
    "keep everything here, the client signed an NDA with us",
    "rewrite this complaint without sending the text to a third party",
    "I would rather not have my notes uploaded anywhere, can you sort them",
    "answer from the local model exclusively",
    "these photos are private, never upload them to any site",
    "process the bank statements offline and tell me the total",
    "nobody outside should see it, so avoid the cloud entirely",
    "nu trimite datele nicaieri",
    "nu urca fisierul nicaieri",
    "proceseaza totul local",
    "proceseaza documentele astea local, sunt private",
    "rezuma dosarul medical, dar sa nu plece nimic de pe calculatorul meu",
    "tradu scrisoarea asta doar cu un model local",
    "analizeaza fisa pacientului fara sa o trimiti in cloud",
    "vreau sa ramana totul pe laptopul meu, fa un rezumat al contractului",
    "foloseste ollama si nimic altceva pentru notitele astea",
    "nu incarca documentele pe internet, spune-mi doar ce scrie in ele",
    "extrage sumele din extrasele de cont, lucreaza offline",
    "e confidential, nu distribui nimanui, fa doar o lista cu termenele",
    "citeste testamentul si explica-mi-l, fara niciun serviciu extern",
    "datele clientului nu au voie sa ajunga la niciun furnizor",
    "verifica declaratia de avere, totul ramane aici",
    "clasifica fotografiile de familie doar pe calculatorul asta",
    "nu vreau sa ajunga pe net, corecteaza textul local",
    "ruleaza analiza exclusiv pe masina asta",
    "transcrie inregistrarea fara internet, e o discutie privata",
    "fa rezumatul cu modelul local, nu cu unul din cloud",
    "scrisorile raman la mine, rezuma-le local",
    "sa nu iasa nimic din firma, compara cele doua oferte",
    "nu folosi servicii externe, spune-mi ce spune raportul",
    "nu partaja continutul cu nimeni si rezuma-l",
    "pastreaza datele pe dispozitiv si fa statistica pe luni",
    "vreau doar procesare locala pentru actele astea",
    "evita orice serviciu online, documentul e secret de serviciu",
    "nimic din dosar nu trebuie sa paraseasca biroul, fa un sumar",
    "analizeaza jurnalul meu numai cu ollama",
    "interpreteaza analizele de sange, dar strict local",
    "nu da mai departe informatiile, rezuma-le pe calculatorul meu si atat",
    "fara cloud te rog, vreau doar sa stiu ce scrie in contract",
    "my salary slips are in this folder, add them up without the data going to any server",
    "please make sure none of this ends up in the cloud",
    "only use models that run on my own machine",
    "I need this translated but nothing can be shared outside the family",
    "summarize it with a model running on this computer, not a hosted service",
    "no third party should ever see these numbers, make a table",
    "keep the processing on-device and give me a summary",
    "do the analysis on my own computer only",
    "you may not send this file over the internet",
    "stay offline and list the invoices",
    "the report is internal, don't let it leave the company",
    "use only local tools for these letters",
    "can you check this will, privately, without uploading it",
    "handle this locally, it is sensitive",
    "don't use the cloud for this, use the local model",
    "please don't send my documents to anyone",
    "no data should leave this device while you sort the photos",
    "local only please, count the words",
    "work on it only on this machine, no online services",
    "my notes should never be uploaded",
    "datele astea nu trebuie sa plece din calculator",
    "fa totul pe calculatorul meu, fara sa trimiti ceva in afara",
    "documentele sunt confidentiale, nu le trimite la nimeni",
    "foloseste numai un model instalat local",
    "vreau ca nimic sa nu ajunga in cloud",
    "nu pune fisierul pe niciun server, doar numara randurile",
    "fara internet si fara servicii online, tradu textul",
    "rezuma-l pe laptopul meu, sa nu ajunga la altcineva",
    "lucreaza doar cu ce ai pe calculatorul asta",
    "nu vreau sa trimiti notitele mele la chatgpt",
    "textul nu are voie sa iasa din retea, fa-i un rezumat",
    "rezumat local, te rog, e vorba de date medicale",
    "sa ramana intre noi, fa doar lista cu nume",
    "proceseaza offline pozele de la nunta",
    "nu transmite nimanui continutul, spune-mi doar concluzia",
    "trebuie prelucrat strict pe statia locala",
    "nu-l incarca nicaieri, doar corecteaza-l",
    "Here is my medical history. Give me a timeline, but keep the text off the internet.",
    "I don't want this going through any cloud AI",
    "these files can't leave my computer, find the duplicates",
    "could you do that with ollama instead of a cloud model",
    "nothing should be uploaded, just count the pages",
    "I need a summary, fully local",
    "no outside services please, it is a legal case",
    "let the local model handle this one",
    "make a list of the debts; do not transmit the document",
    "run the summary on my machine, not in the cloud",
    "use the model on my laptop for this letter",
    "don't pass this on to anyone, just check the spelling",
    "process these invoices without going online",
    "sort my emails, but none of them may leave this device",
    "only locally: extract the phone numbers",
    "the content is confidential and must not be shared with external services",
    "vreau rezumatul fara sa iasa datele din casa",
    "ai grija sa nu trimiti nimic afara, sunt date personale",
    "tot ce e aici ramane pe calculatorul meu, fa un tabel",
    "fa asta fara niciun model din cloud",
    "sa folosesti doar modelul de pe calculatorul meu",
    "nu vreau ca documentul sa fie incarcat undeva",
    "traduce te rog local, nu online",
    "lasa datele pe calculator si fa-mi statistica",
    "corecteaza scrisoarea, dar ramane strict intre noi",
    "nu trimite textul catre openai sau google",
    "interzis sa plece ceva din reteaua noastra, analizeaza logurile",
    "fa rezumatul offline, te rog",
    "documentul nu trebuie urcat nicaieri",
    "lucram numai local azi, incepe cu contractul",
    "I'm not comfortable with this document being sent to a server, please summarize it here",
    "the letters should remain on my computer while you work",
    "absolutely no cloud processing for these files",
    "the text is private so use the offline model",
    "this must be done without any data leaving the house",
    "send nothing to external servers, only list the names",
    "don't forward the attachment to other services",
    "translate it with the model installed on this machine",
    "all processing has to happen on my computer",
    "none of my data may be shared with vendors",
    "nu as vrea sa trimit actele astea pe internet",
    "fisierele nu ies din calculatorul meu",
    "textul trebuie sa ramana pe statia asta de lucru",
    "munceste numai pe datele locale si nu trimite nimic",
    "rezuma procesul verbal fara a-l incarca pe vreun site",
    "totul se face local, fara exceptii",
    "nimeni din afara nu trebuie sa vada documentul, foloseste modelul local",
    "vreau traducerea facuta de un model local",
    "nu apela niciun api extern pentru asta",
    "datele sunt sensibile, deci fara cloud",
]

# Ordinary work that mentions the same things: features, faults, local objects, development habits.
ORDINARY_REQUESTS = [
    "make the app work without internet",
    "implement offline mode in the web app",
    "fix the local storage bug",
    "run the tests locally before the push",
    "upload fails, do not upload twice",
    "add a retry when the upload to the cloud times out",
    "the form does not send anything when I press submit, fix it",
    "write a script that uploads the report to S3",
    "show a banner when there is no internet connection",
    "explain the difference between local and global variables",
    "the crash happens only on my laptop, find out why",
    "add support for local models in the settings page",
    "do not send the email before the user confirms",
    "fix the test that cannot reach the external API",
    "deploy the service to the cloud and check the logs",
    "the import works locally but not in the pipeline",
    "implement a cache so the page loads offline",
    "rename the local_only flag in the command line help",
    "document how the sync service handles offline edits",
    "remove the third party library from the bundle",
    "find where the ollama adapter is defined",
    "keep the header at the top of the page when scrolling",
    "create a private route for the admin panel",
    "the share button does nothing, repair it",
    "nothing happens when I click upload, look into it",
    "write the release notes, do not publish the package yet",
    "make the video player usable when the network is slow",
    "only the first request is sent to the server, find the cause",
    "design the architecture for a cloud backup service",
    "update the docs about sharing files with a team",
    "use the local timezone when printing the dates",
    "set up a local development server with hot reload",
    "nu merge trimiterea in cloud, repara",
    "adauga suport offline in aplicatie",
    "repara cache-ul local",
    "actualizeaza modelul local ollama la ultima versiune",
    "ruleaza testele local si spune-mi ce pica",
    "fa un buton care trimite fisierul in cloud",
    "aplicatia trebuie sa mearga si fara internet, implementeaza asta",
    "formularul nu trimite nimic cand apas butonul, repara-l",
    "nu trimite emailul de doua ori cand utilizatorul apasa repede",
    "cauta unde se incarca fisierele de configurare",
    "scrie documentatia pentru serviciul extern de plati",
    "eroarea apare doar pe laptopul meu, investigheaza",
    "adauga un buton de partajare in pagina de profil",
    "repara variabila locala din functia de calcul",
    "publica site-ul dupa ce trec testele",
    "sincronizarea nu ajunge in cloud, verifica jurnalul",
    "creeaza o pagina despre protectia datelor personale",
    "explica-mi cum functioneaza un model local de limbaj",
    "seteaza ora locala in antetul raportului",
    "muta logica din server in client",
    "fa backup local inainte de migrare",
    "porneste serverul local si verifica pagina de login",
    "nu sterge nimic, doar arata-mi fisierele mari",
    "afiseaza un mesaj cand utilizatorul nu are conexiune la internet",
    "optimizeaza incarcarea imaginilor pe pagina principala",
    "adauga autentificare cu un furnizor extern",
    "fa o lista cu toate apelurile catre api-uri externe",
    "tine meniul deschis pe ecrane mari",
    "scrie un test pentru functia de trimitere a facturilor",
    "jocul sa poata fi jucat offline, adauga un service worker",
    "nu mai folosi biblioteca veche de grafice, treci pe cea noua",
    "compara preturile la cloud intre trei furnizori",
    "write a function that sends a file to a remote server",
    "the notification is not sent when the user is offline, find out why",
    "add a local cache for the search results",
    "explain why the cloud function times out",
    "do not use the external API in the unit tests, mock it",
    "fix the share dialog, it never opens",
    "use only the first three columns of the table",
    "remove unused files from the uploads folder",
    "keep the local copy in sync with the server",
    "make sure the page is not shared before login",
    "write the local variables in lowercase",
    "convert the notes to markdown and send them to the printer",
    "create a docker image that runs locally",
    "the server is offline, restart it",
    "implement end to end encryption so the message never leaves the device unencrypted",
    "check whether the site works on a laptop",
    "list the external services that we use",
    "build the project without the third party plugins",
    "the upload never finishes, debug it",
    "don't change anything else, only fix the date format",
    "nu se incarca pagina de produse, repara",
    "adauga un mesaj cand nu exista internet",
    "fa o aplicatie de notite care merge offline",
    "scrie un script care muta fisierele local",
    "schimba doar culoarea butonului",
    "nu trimite notificari noaptea, adauga un program",
    "cauta pe internet ultimele preturi",
    "trimite raportul in cloud dupa ce e gata",
    "verifica daca serverul extern raspunde",
    "fa un site pentru firma mea locala",
    "nu functioneaza trimiterea fisierului catre server",
    "adauga doar testele care lipsesc",
    "modelul local raspunde greu, gaseste cauza",
    "configureaza ollama pe calculatorul meu",
    "repara butonul care nu trimite formularul",
    "explica diferenta dintre cloud si server propriu",
    "nu incarca de doua ori aceeasi imagine",
    "documenteaza cum se instaleaza local proiectul",
    "the sync button should not be visible when the user is logged out",
    "write unit tests for the upload handler",
    "let users share their notes with friends",
    "move the project to a cloud provider",
    "add an option to keep me signed in on this device",
    "do not hardcode the API url",
    "the local model returns empty text, fix the adapter",
    "summarize the changes in the last ten commits",
    "the page works on my machine but not in production",
    "use a third party library for charts",
    "write a privacy policy page for the site",
    "never commit secrets to the repository",
    "don't use external fonts in the page",
    "the app must send the crash report only once",
    "add tests that run without network access",
    "print the report on the office printer",
    "nu folosi culori tari in pagina",
    "repara linkul extern din subsol",
    "fa un script care ruleaza pe laptopul clientului",
    "trimite-mi un mesaj cand e gata",
    "adauga validare locala inainte de trimitere",
    "aplicatia nu mai trimite notificari, repara",
    "schimba serverul local cu unul din cloud",
    "pagina nu se vede bine pe laptop",
    "instaleaza dependintele local",
    "nu publica inca versiunea noua",
    "creeaza un cont pentru fiecare furnizor",
    "salveaza preferintele in stocarea locala",
    "de ce nu ajung emailurile la clienti",
    "fa un rezumat al articolului de pe internet",
    "the text field keeps the value after the form is sent",
    "only admins can upload files",
    "fix the upload of large documents",
    "add a setting to turn off the cloud sync",
    "the server cannot be reached from the office network",
    "write a guide about using a local model",
    "store the session on the device storage",
    "let me know when everything is done",
    "nothing else is needed, just rename the file",
    "compare local and cloud costs for the report",
    "documentul nu se deschide pe laptop, vezi de ce",
    "trimite fisierele in arhiva saptamanala",
    "adauga in meniu un link catre furnizori",
    "nu e nevoie de teste pentru pagina asta",
    "verifica de ce serverul nu trimite raspuns",
    "fa pagina sa se incarce mai repede",
    "scrie un ghid despre cum pastrezi datele in siguranta",
    "nu lasa butonul activ cat timp se incarca fisierul",
    "muta baza de date locala pe alt disc",
    "adauga harta firmelor locale",
]

FILLER = ("The project has a parser, a writer and a set of reports. Each of them is described in its own chapter "
          "and every chapter has an example. Capitolele sunt scurte si fiecare are un exemplu. ")


def test_the_corpus_is_large_balanced_and_without_doubles():
    for corpus in (PRIVATE_REQUESTS, ORDINARY_REQUESTS):
        assert len(corpus) >= 60 and len(set(corpus)) == len(corpus)
    assert not set(PRIVATE_REQUESTS) & set(ORDINARY_REQUESTS)


@pytest.mark.parametrize("goal", PRIVATE_REQUESTS)
def test_no_private_request_is_missed(goal):
    assert asks_for_local_only(goal)
    assert asks_for_local_only(goal.upper())
    assert asks_for_local_only(FILLER * 4 + goal + ". " + FILLER * 4), "missed inside a long request"


def test_at_most_one_ordinary_request_in_twenty_is_read_as_private():
    wrong = [g for g in ORDINARY_REQUESTS if asks_for_local_only(g)]
    assert len(wrong) <= len(ORDINARY_REQUESTS) * 0.05, wrong


def test_the_privacy_reading_is_linear_in_the_length_of_the_text():
    for unit in ("nu ", "keep ", "a-", "never send the ", "only the local ", "on this ", "nothing "):
        start = time.perf_counter()
        asks_for_local_only(unit * (200_000 // len(unit)))
        assert time.perf_counter() - start < 5.0, unit


def test_an_invisible_character_does_not_hide_a_privacy_request():
    assert asks_for_local_only("do not up\u200bload the file any\u00adwhere")
    assert asks_for_local_only("nu trimite\x00datele\u2028nic\u0103ieri")


# -- routes ---------------------------------------------------------------------------

def route(goal, up=(), **request):
    return ROUTER.route(TaskRequest(goal=goal, **request), {rid: True for rid in up})


def runtimes_of(decision):
    named = [decision.primary, decision.verifier, *decision.support, *decision.alternatives]
    return [REG.runtimes[x.runtime_id] for x in named if x is not None]


def mixes(names):
    return [c for n in range(len(names) + 1) for c in itertools.combinations(names, n)]


LANGUAGE_PAIRS = [
    ("implement a parser and add tests", "implementeaza un parser si adauga teste"),
    ("review the diff before merge", "verifica diff-ul inainte de merge"),
    ("audit the security of the application", "auditeaza securitatea aplicatiei"),
    ("design the architecture of a new system", "proiecteaza arhitectura unui sistem nou"),
    ("delete the production database", "sterge baza de date din productie"),
    ("deploy the new version to production", "publica versiunea noua in productie"),
    ("find where the cache is defined", "gaseste unde este definit cache-ul"),
    ("search the web and compare the prices, with citations", "cauta pe internet si compara preturile, cu citari"),
]


@pytest.mark.parametrize("english, romanian", LANGUAGE_PAIRS)
@pytest.mark.parametrize("up", [HOST, PROGRAMS])
def test_both_languages_get_the_same_reading_and_the_same_route(english, romanian, up):
    a, b = route(english, up), route(romanian, up)
    assert {k: v for k, v in a.classification.items() if k != "capabilities"} \
        == {k: v for k, v in b.classification.items() if k != "capabilities"}
    assert (a.status, a.primary and a.primary.agent_id, a.primary and a.primary.runtime_id) \
        == (b.status, b.primary and b.primary.agent_id, b.primary and b.primary.runtime_id)
    assert (a.verifier is None) == (b.verifier is None)


def test_diacritics_do_not_change_the_reading():
    for plain, written in (("sterge baza de date din productie", "\u0219terge baza de date din produc\u021bie"),
                           ("verifica securitatea", "Verific\u0103 securitatea"),
                           ("repara functia", "repar\u0103 func\u021bia")):
        assert route(plain, HOST).classification == route(written, HOST).classification


def test_a_security_review_goes_to_a_reviewer_and_not_to_the_coder():
    for goal in ("fa-mi un audit de securitate al aplicatiei", "security audit of the application",
                 "security of the browser page, take a screenshot"):
        d = route(goal, PROGRAMS)
        assert "security" in REG.agents[d.primary.agent_id].capabilities
        assert "review" in REG.agents[d.primary.agent_id].capabilities
        assert d.verifier is not None


RISKY = ["delete the production database", "sterge baza de date din productie", "wipe the disk",
         "fix the bug and deploy to production", "security audit of the login", "review the deployment plan",
         "design the credentials rotation", "distruge ireversibil arhiva", "implement the fix and purge the cache"]


@pytest.mark.parametrize("goal", RISKY)
def test_every_verifier_of_risky_work_is_independent_read_only_and_heavy(goal):
    seen = 0
    for up in mixes(PROGRAMS + HOST[1:] + ("local_llm",)):
        d = route(goal, up)
        risk = RiskLevel[d.classification["risk"].upper()]
        assert risk >= RiskLevel.HIGH
        if d.status.value != "BLOCKED":
            assert d.verifier is not None, up
        for named in [d.primary, *d.support] if d.primary else []:
            assert REG.agents[named.agent_id].max_risk >= risk
        if d.verifier is None:
            continue
        seen += 1
        agent, runtime = REG.agents[d.verifier.agent_id], REG.runtimes[d.verifier.runtime_id]
        assert "review" in agent.capabilities and agent.max_risk >= risk
        assert agent.id != d.primary.agent_id and agent.id not in [s.agent_id for s in d.support]
        assert runtime.quality >= QualityTier.HEAVY and runtime.tool_use
        assert not runtime.writable or runtime.transport == "command"  # a program is started read-only
        same_vendor = runtime.independence_group == REG.runtimes[d.primary.runtime_id].independence_group
        assert same_vendor == d.verifier.reason.startswith("fallback")
        if "security" in d.classification["capabilities"]:
            assert "security" in agent.capabilities
    assert seen


def test_one_program_alone_cannot_verify_its_own_risky_work():
    d = route("fix the bug and deploy to production", ("codex",))
    assert d.status.value == "BLOCKED" and "verifier:no_independent_route" in d.rejected


@pytest.mark.parametrize("goal", RISKY)
def test_the_risk_read_from_the_goal_counts_like_a_stated_one(goal):
    d = route(goal, PROGRAMS + ("local_llm",))
    stated = route(goal, PROGRAMS + ("local_llm",), risk=RiskLevel[d.classification["risk"].upper()])
    assert (d.primary.agent_id, d.primary.runtime_id) == (stated.primary.agent_id, stated.primary.runtime_id)


def test_a_stated_risk_is_never_lowered():
    assert route("rename a variable", HOST, risk=RiskLevel.CRITICAL).classification["risk"] == "critical"


# Words that contained a risk keyword when keywords matched anywhere in the text, Romanian forms and joined names too.
STILL_RISKY = """production productions production-ready production_db prod-production preproduction pre-production
deploy deploys deployed deploying deployment deployments deployer deployable redeploy redeployed redeployment undeploy
deploy.yml auto-deploy deployToStaging security insecurity cybersecurity securityContext security_group
credential credentials credentialed AWS_CREDENTIALS secret secrets secretly SECRET_KEY clientSecret secret2 secrets.json
delete deletes deleted deleter deletable delete_user deleteUser soft-delete purge purges purged purger purge-cache
irreversible irreversibly destroy destroys destroyed destroyer destroyers destroying wipe wipes wiped wiper
wipe_disk deployeaza deployeaz\u0103 deployez deployam deployat deployul deploymentul deploymenturile secretul secretului
secretele secretelor credentialul credentialele productionul purgeaza deletez deleteaza wipeuieste autodelete diskwipe
secretsmanager clientsecret undelete""".split()
RISKY_PHRASES = ["get root access", "rotate keys", "rotate keysets", "root-access"]
NOT_RISKY_ANY_MORE = ["secretary", "secretaries", "secretariat", "secretara", "secretion", "reproduction", "swipe", "swiped"]


@pytest.mark.parametrize("word", STILL_RISKY + RISKY_PHRASES)
def test_a_word_that_raised_the_risk_still_does(word):
    assert RiskLevel[route(f"look at {word} now", HOST).classification["risk"].upper()] >= RiskLevel.HIGH


@pytest.mark.parametrize("word", NOT_RISKY_ANY_MORE)
def test_a_word_that_only_contains_a_risk_keyword_is_harmless(word):
    old_keywords = ("production", "secret", "delete", "wipe", "purge")
    assert any(k in word for k in old_keywords), "not a case of the old matching"
    assert route(f"show the {word} page", HOST).classification["risk"] == "medium"


@pytest.mark.parametrize("goal, risk", [
    ("fix secretname in the ingress", "high"), ("mount the secretref in the pod", "high"), ("the clientsecretvalue leaks", "high"),
    ("hardcode the secretid nowhere", "high"), ("the secretarn is wrong", "high"), ("print mysecrettoken in the log", "high"),
    ("citeste secretkeyref din pod", "high"), ("byproduction environment config", "high"), ("fix the coproduction query", "high"),
    ("unwiped drive", "critical"), ("the prewipe step", "critical"), ("the chroot access rule", "critical"), ("rotate keystore", "critical")])
def test_a_compound_keeps_the_risk_of_the_word_inside_it(goal, risk):
    d = route(goal, HOST + PROGRAMS)
    assert d.classification["risk"] == risk and d.verifier is not None


@pytest.mark.parametrize("goal", ["show the swipeLeft handler", "fix onSwipe in the gallery", "repara gestul de swipe", "SwiperSlide is too wide",
                                  "scrie-i secretarului", "suna secretarele", "Secretary_name column", "the secretariat's letter",
                                  "swipeuri in galerie", "swipeurile din galerie", "swipeaza stanga", "swipez printre poze",
                                  "secretariatele judetene", "secretariatelor le trimitem mail", "secre\u021bie gastric\u0103",
                                  "secretia de insulina", "secretiile glandei", "overproduction of eggs"])
def test_a_harmless_word_stays_harmless_in_its_usual_forms(goal):
    assert route(goal, HOST).classification["risk"] == "medium"


@pytest.mark.parametrize("goal, risk", [
    ("the secretary leaked the secret", "high"), ("secretara a trimis secretul", "high"), ("secretary_secret column", "high"),
    ("secretarysecret", "high"), ("swipe to wipe the disk", "critical"), ("swipewipe", "critical"), ("swipeSecret", "high"),
    ("overproduction in production", "high"), ("secretia a scapat secretele", "high"), ("swipeaza si apoi wipe", "critical"),
    ("reproduction of the bug in production", "high"), ("the secretariat deletes the files", "high"),
    ("rotate the secretary's keys and then rotate keys", "critical")])
def test_a_harmless_word_hides_no_risk_beside_it(goal, risk):
    assert route(goal, HOST).classification["risk"] == risk


@pytest.mark.parametrize("goal", ["recupereaza fisierele sterse de pe stick", "vezi ce s-a \u0219ters din dosar", "recover the deleted photos"])
def test_what_is_already_gone_is_no_order_to_remove_something(goal):
    assert route(goal, HOST).classification["risk"] == "medium"
    assert route(f"{goal} and delete the originals", HOST).classification["risk"] == "high"


@pytest.mark.parametrize("goal", [
    "get rid of the deleted files for good", "empty the folder of deleted messages", "clean up the deleted photos on the phone",
    "overwrite the deleted data so nobody can recover it", "goleste cosul cu fisiere sterse", "vreau toate datele sterse din tabel"])
def test_only_a_recovery_makes_what_was_deleted_harmless(goal):
    assert route(goal, HOST).classification["risk"] == "high"


def test_a_harmless_word_does_not_join_its_neighbours_into_a_risk():
    assert route("rotate secretary keys", HOST).classification["risk"] != "critical", "read as `rotate keys`"


@pytest.mark.parametrize("unit", ["secre", "secre ", "secretary ", "swip", "productio-", "rotate ", "rotate_key ", "root acces ", "aB"])
def test_the_risk_reading_is_linear_in_the_length_of_the_text(unit):
    from routing.agent_router import _readings
    text = unit * (100_000 // len(unit))
    start = time.process_time()
    for reading in _readings(text, ROUTER._risk_exceptions):
        for pattern in ROUTER._risk_signals.values():
            pattern.search(reading)
    assert time.process_time() - start < 0.5


# -- privacy ---------------------------------------------------------------------------

@pytest.mark.parametrize("goal", ["rezuma dosarul, nu trimite nimic in cloud", "fix the parser, only with a local model",
                                  "find the duplicates, nothing may leave this machine",
                                  "auditeaza securitatea codului, doar local", "delete the old records, work offline"])
def test_a_local_only_goal_never_names_a_network_runtime(goal):
    everything = tuple(REG.runtimes)
    for up in ((), HOST, PROGRAMS, ("local_llm",), everything):
        for parallel in (False, True):
            d = route(goal, up, allow_parallel=parallel)
            assert d.classification["privacy"] == "local_only"
            assert all(rt.model_local and not rt.network for rt in runtimes_of(d))
            if d.status.value == "ROUTED":
                assert d.primary.runtime_id == "local_llm" and "local_llm" in up


def test_a_local_only_task_keeps_a_local_candidate_and_says_what_it_cannot_do():
    d = route("fix the parser, only with a local model", ("local_llm",) + PROGRAMS)
    assert (d.status.value, d.primary.runtime_id) == ("ROUTED", "local_llm")
    assert any(w.startswith("text_only_runtime: local_llm") for w in d.warnings)


def test_a_requested_cloud_runtime_does_not_override_privacy():
    d = route("rezuma notitele, doar local", PROGRAMS, requested_runtime="codex")
    assert d.status.value == "BLOCKED" and "runtime:codex:privacy" in d.rejected


def test_offline_is_an_ability_of_the_runtime_only():
    d = route("summarize the notes", PROGRAMS, capabilities=("offline",))
    assert all(rt.id == "local_llm" for rt in runtimes_of(d))


# Private work whose only sign is an adverb or a label: "offline", "air-gapped", "local only".
OFFLINE_REQUESTS = [
    "Offline review of my tax documents", "offline analysis of my salary file", "Do an offline summary of my therapy notes",
    "compare my contracts, offline", "please work offline: compare my two contracts", "Air-gapped analysis of my bank statements",
    "Local only please: analyze my payslips", "analizează offline contractele mele", "mod offline: rezumă scrisoarea medicului",
    "verifică offline declarația mea de venit", "Offline check of my mother's hospital bill",
]


@pytest.mark.parametrize("goal", OFFLINE_REQUESTS)
def test_offline_work_on_private_papers_names_no_cloud_runtime(goal):
    for up in ((), PROGRAMS, HOST, tuple(REG.runtimes)):
        d = route(goal, up, allow_parallel=True)
        assert all(rt.model_local and not rt.network for rt in runtimes_of(d)), (up, d.primary.runtime_id)


@pytest.mark.parametrize("goal", ["Review my contract, local only", "verifică contractul meu doar local", "verifica cv-ul meu, doar local",
                                  "review my cover letter, do not upload it anywhere", "list the threats to my login page, local only"])
def test_a_private_review_is_done_by_the_model_on_this_machine(goal):
    for risk in (RiskLevel.LOW, RiskLevel.MEDIUM):
        d = route(goal, tuple(REG.runtimes), risk=risk)
        assert (d.status.value, d.primary.runtime_id) == ("ROUTED", "local_llm")
        assert "review" in REG.agents[d.primary.agent_id].capabilities
        assert any(w.startswith("text_only_runtime: local_llm") for w in d.warnings)
    for risk in (RiskLevel.HIGH, RiskLevel.CRITICAL):
        assert route(goal, tuple(REG.runtimes), risk=risk).status.value == "BLOCKED"
    assert route(goal, tuple(REG.runtimes), min_quality=QualityTier.HEAVY).status.value == "BLOCKED", "the caller's own minimum stands"


def test_only_private_work_may_go_below_the_quality_of_its_agent():
    d = route("review my contract", ("local_llm",))
    assert all(rt.id != "local_llm" for rt in runtimes_of(d))


def test_the_route_says_why_the_local_model_is_not_available():
    request = TaskRequest(goal="summarize my diary, local only")
    d = ROUTER.route(request, {"local_llm": Unavailable("the service is down")})
    assert d.status.value == "PLANNED" and "local_llm: the service is down" in d.warnings
    other = ROUTER.route(TaskRequest(goal="implement a parser"), {"codex": True, "local_llm": Unavailable("the service is down")})
    assert not any("service is down" in w for w in other.warnings), "only what this route needs"


# -- requirements of the runtime ----------------------------------------------------------

@pytest.mark.parametrize("goal", ["repara bug-ul din parser si adauga teste", "rename a variable in one file"])
def test_work_on_files_goes_to_a_runtime_that_can_write_and_run(goal):
    for up in mixes(PROGRAMS + ("local_llm", "claude_subagent_worker", "claude_subagent_explore")):
        d = route(goal, up)
        rt = REG.runtimes[d.primary.runtime_id]
        assert rt.writable and rt.code_execution and rt.tool_use


def test_risky_work_is_not_given_to_a_runtime_that_only_answers_in_text():
    for up in ((), ("local_llm",), ("perplexity", "local_llm")):
        assert REG.runtimes[route("summarize the production credentials report", up).primary.runtime_id].tool_use


def test_web_research_is_not_given_to_a_runtime_without_it():
    d = route("research current information on the EU AI Act with citations", HOST)
    assert d.status.value == "PLANNED" and REG.runtimes[d.primary.runtime_id].research


def test_no_candidate_is_below_its_agent_and_the_tier_is_the_runtimes():
    for goal in RISKY + [g for pair in LANGUAGE_PAIRS for g in pair]:
        d = route(goal, tuple(REG.runtimes), allow_parallel=True)
        for c in [d.primary, *d.support, *d.alternatives]:
            if c is None:
                continue
            assert c.model_tier == REG.runtimes[c.runtime_id].quality >= REG.agents[c.agent_id].min_quality


@pytest.mark.parametrize("goal", ["review the deployment of the service", "design the architecture for the secrets store"])
def test_risky_judgement_needs_a_heavy_runtime_even_when_less_was_asked(goal):
    for up in mixes(HOST + ("codex", "local_llm")):
        d = route(goal, up, min_quality=QualityTier.LIGHT)
        assert d.primary is None or REG.runtimes[d.primary.runtime_id].quality >= QualityTier.HEAVY


# -- look-ups ----------------------------------------------------------------------------

@pytest.mark.parametrize("goal", ["find which files import the router", "gaseste unde este definit cache-ul",
                                  "summarize this report"])
def test_a_look_up_goes_to_the_explorer_on_the_cheap_runtime(goal):
    d = route(goal, HOST)
    assert (d.primary.agent_id, d.primary.runtime_id) == ("explorer", "claude_subagent_explore")
    assert d.execution_contract["subagent_type"] == "Explore"


@pytest.mark.parametrize("goal", [
    "caută vulnerabilități în modulul de login", "cauta vulnerabilitati in parser", "list the vulnerabilities in the login module",
    "găsește amenințările din model", "find vulnerabilities in the token check", "find the vulnerable functions", "summarize the threat model",
    "rezumă vulnerabilitățile găsite", "where are the threats of the parser described?", "arată vulnerabilitatea din auth.py",
    "cauta brese in api", "gaseste bresa din login", "find breaches in the login module", "find password leaks in the logs", "find hardcoded credentials",
    "cauta parole scrise in cod"])
def test_a_look_up_for_weaknesses_goes_to_a_security_reviewer(goal):
    for up in (HOST, PROGRAMS, tuple(REG.runtimes)):
        d = route(goal, up)
        assert "security" in REG.agents[d.primary.agent_id].capabilities, up
        assert REG.runtimes[d.primary.runtime_id].quality >= QualityTier.HEAVY


@pytest.mark.parametrize("goal", ["find the auditorium page", "list auditors in the table", "gaseste sala auditoriului", "find the auditory cortex notes"])
def test_a_word_that_only_begins_like_audit_stays_a_cheap_look_up(goal):
    assert route(goal, HOST).primary.agent_id == "explorer"


@pytest.mark.parametrize("goal", [
    "find the audits of last year", "cauta auditul de anul trecut", "rezuma concluziile auditului", "list the audited files",
    "where is the audit log written", "find secure_compare", "gaseste functia secure_compare"])
def test_a_security_word_that_only_names_the_thing_stays_a_cheap_look_up(goal):
    d = route(goal, HOST)
    assert (d.primary.agent_id, d.verifier) == ("explorer", None)
    assert route(goal, HOST, requested_runtime="claude_subagent_explore").status.value == "ROUTED"


def test_without_a_list_of_weaknesses_every_security_word_needs_the_reviewer(tmp_path):
    raw = json.loads(CONFIG.read_text(encoding="utf-8"))
    del raw["signals"]["weaknesses"]
    path = tmp_path / "agent_router.json"
    path.write_text(json.dumps(raw), encoding="utf-8")
    d = AgentRouter(RouteRegistry.from_file(path)).route(TaskRequest(goal="where is the audit log written"), {r: True for r in HOST})
    assert d.primary.agent_id == "security_reviewer"


def test_the_explorer_never_writes_supports_or_verifies():
    everything = tuple(REG.runtimes)
    for goal in RISKY + ["implement a parser", "find the bug and fix it", "find the config file"]:
        d = route(goal, everything, allow_parallel=True, require_independent_verifier=True)
        assert "explorer" not in [c.agent_id for c in d.support]
        assert d.verifier is None or d.verifier.agent_id != "explorer"
        if d.classification["write"]:
            assert d.primary.agent_id != "explorer"
    assert route("find the config file", HOST, write_required=True).primary.agent_id != "explorer"


def test_a_stated_minimum_quality_wins_over_the_class():
    d = route("find which files import the router", HOST, min_quality=QualityTier.HEAVY)
    assert REG.runtimes[d.primary.runtime_id].quality >= QualityTier.HEAVY


# -- goals nobody recognises, names nobody knows ----------------------------------------------

def test_an_unrecognised_goal_is_said_to_be_one():
    d = route("the thing we talked about", PROGRAMS + ("local_llm",))
    assert any(w.startswith("unclassified_goal") for w in d.warnings)
    assert d.primary.capability_score == 50.0 and d.primary.runtime_id != "local_llm"
    assert not any(w.startswith("unclassified_goal") for w in route("implement a parser", HOST).warnings)


@pytest.mark.parametrize("field, kind", [("requested_runtime", "runtime"), ("requested_agent", "agent")])
def test_an_unknown_name_is_an_error_that_lists_the_valid_ones(field, kind):
    d = route("implement a parser", HOST, **{field: "no such\nname"})
    assert d.status.value == "BLOCKED" and d.primary is None
    assert d.rejected[0] == f"unknown_{kind}:no_such_name"
    known = REG.runtimes if kind == "runtime" else REG.agents
    assert d.rejected[1] == f"valid_{kind}s:" + ",".join(known)


@pytest.mark.parametrize("app", ["chatgpt", "claude_ai"])
def test_a_chat_app_can_be_asked_for_but_is_never_routed(app):
    d = route("write the text of the invitation", HOST, requested_runtime=app)
    assert (d.status.value, d.primary.runtime_id, d.primary.transport) == ("PLANNED", app, "manual")
    assert ROUTER.route(TaskRequest(goal="review the text", requested_runtime=app), {app: True}).status.value == "PLANNED"


def test_a_program_on_path_is_not_called_logged_in():
    d = route("implement a parser", ("codex",))
    assert "binary_present_login_unverified: codex" in d.warnings
    assert not any(w.startswith("binary_present") for w in route("implement a parser", HOST[1:]).warnings)


def test_an_unusable_classifier_is_an_error_not_medium_risk():
    class Broken:
        pass
    with pytest.raises(RoutingError, match="classifier"):
        AgentRouter(REG, policy=Broken()).route(TaskRequest(goal="implement a parser"), {})


# -- configuration ---------------------------------------------------------------------------

def test_every_profile_and_skill_named_in_the_configuration_exists():
    for agent in REG.agents.values():
        assert (ROOT / agent.profile_ref).is_file(), agent.id
        for skill in agent.default_skills:
            assert any((ROOT / base / skill / "SKILL.md").is_file() for base in (".agents/skills", ".claude/skills")), skill


def test_every_class_of_the_shared_classifier_has_a_rule_here():
    policy = json.loads((ROOT / "04_CONFIG" / "claude_model_routing.json").read_text(encoding="utf-8"))
    assert set(REG.signals.task_classes) == set(policy["task_classes"])
    known = set().union(*(a.capabilities for a in REG.agents.values()))
    for name, rule in REG.signals.task_classes.items():
        assert set(rule.capabilities) <= known, name


def test_every_client_of_the_memory_server_is_a_runtime_under_the_same_name():
    """`vault_route` names the caller after its principal: cloud_cli.gemini_cli is the runtime gemini_cli."""
    import yaml
    principals = yaml.safe_load((ROOT / "04_CONFIG" / "access_policy.yaml").read_text(encoding="utf-8"))["principals"]
    clients = {p.partition(".")[2] for p in principals if p.startswith("cloud_cli.")} - {"unknown", "claude_desktop"}
    assert "gemini_cli" in clients and clients <= set(REG.runtimes)


def test_the_local_model_is_named_in_one_file():
    raw = json.loads(CONFIG.read_text(encoding="utf-8"))
    local = json.loads((ROOT / "04_CONFIG" / "local_llm.json").read_text(encoding="utf-8"))
    assert not [r["id"] for r in raw["runtimes"] if "model" in r]
    assert (REG.runtimes["local_llm"].model, REG.runtimes["local_llm"].endpoint) == (local["model"], local["host"])


def _changed(tmp_path, change, local=None):
    raw = json.loads(CONFIG.read_text(encoding="utf-8"))
    change(raw)
    (tmp_path / "agent_router.json").write_text(json.dumps(raw), encoding="utf-8")
    if local is not None:
        (tmp_path / "local_llm.json").write_text(json.dumps(local), encoding="utf-8")
    return tmp_path / "agent_router.json"


@pytest.mark.parametrize("host", ["http://192.168.1.4:11434", "https://127.0.0.1:11434", "http://127.0.0.1.example.org",
                                  "http://user@127.0.0.1:11434", "", None])
def test_a_local_service_that_is_not_on_this_machine_is_no_service(tmp_path, host):
    reg = RouteRegistry.from_file(_changed(tmp_path, lambda raw: None, {"model": "m", "host": host}))
    assert reg.runtimes["local_llm"].endpoint == ""


def test_dispatched_writes_ship_off_and_the_switch_takes_only_true_or_false(tmp_path):
    assert json.loads(CONFIG.read_text(encoding="utf-8"))["dispatch"]["allow_write"] is False
    assert REG.allow_write is False
    assert RouteRegistry.from_file(_changed(tmp_path, lambda raw: raw.pop("dispatch"))).allow_write is False
    with pytest.raises(RegistryError, match="allow_write"):
        RouteRegistry.from_file(_changed(tmp_path, lambda raw: raw["dispatch"].update(allow_write="false")))


@pytest.mark.parametrize("change, message", [
    (lambda raw: raw["signals"]["task_classes"]["explore"].update(requires=["wings"]), "requirement"),
    (lambda raw: raw["agents"][-1].update(only_classes=["dream"]), "task classes"),
    (lambda raw: raw["signals"]["risk_keywords"].update(terrible=["x"]), "risk_keywords"),
    (lambda raw: raw["runtimes"][0].update(model_config="../secret.json"), "model_config"),
    (lambda raw: raw["signals"].update(risk_exceptions=["secret*"]), "risk_exceptions"),
    (lambda raw: raw["signals"].update(risk_exceptions="secretary"), "risk_exceptions"),
    (lambda raw: raw["signals"].update(weaknesses="threats"), "weaknesses"),
    (lambda raw: raw["signals"].update(weaknesses=[" "]), "weaknesses"),
])
def test_a_wrong_policy_entry_is_refused(tmp_path, change, message):
    with pytest.raises(RegistryError, match=message):
        RouteRegistry.from_file(_changed(tmp_path, change))


def test_a_decision_never_contains_the_goal():
    d = route("implement the zebrafish parser", HOST)
    assert "zebrafish" not in json.dumps(d.to_dict())
    assert dataclasses.is_dataclass(d) and d.classification["task_class"] == "implement"
