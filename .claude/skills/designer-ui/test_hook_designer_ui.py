"""Tests for hook_designer_ui.py. Run: python -I test_hook_designer_ui.py (from any directory)."""
import importlib.util
import json
import subprocess
import sys
import time
import unittest
from pathlib import Path

HOOK = Path(__file__).resolve().with_name("hook_designer_ui.py")
spec = importlib.util.spec_from_file_location("hook_designer_ui", HOOK)
mod = importlib.util.module_from_spec(spec)
spec.loader.exec_module(mod)

FIRES = [
    "Fă-mi un landing page",
    "Vreau un site pentru cafenea",
    "vreau o pagina pentru evenimentul de caritate",
    "landing page cu factura pdf descarcabila pentru firma",
    "fa-mi un site de prezentare pentru cabinet",
    "Fă un dashboard pentru vânzări cu grafice",
    "dashboard modern pentru vânzări, te rog",
    "Dashboard-ul arată urât, refă-l",
    "am nevoie de un portofoliu personal",
    "proiectează un onboarding scurt pentru aplicație",
    "build a dashboard for our warehouse team",
    "redesign the API settings page",
    "textul iese din chenar pe telefon",
    "titlul e ok, dar textul lung depaseste cardul",
    "paletă de culori pentru aplicația de rețete",
    "magazin online de haine, simplu",
    # an app or a screen is being built: naming its server side, its data or documents changes nothing
    "Fa-mi o aplicatie mobila pentru sala de fitness, cu backend si login",
    "Vreau un dashboard cu vanzarile din baza SQL",
    "Fa un dashboard pentru firma cu date din API-ul nostru",
    "Construieste o aplicatie web pentru programari, server in Python",
    "Vreau o interfata pentru aplicatia mea Python",
    "Vreau un ecran de aplicatie care arata datele din server",
    "Fa o interfata de upload documente pentru clienti",
    "Fa-mi un portofoliu cu proiectele mele in Python",
    "vreau un magazin online cu backend in Python",
    "Vreau sa-mi faci si mie un dashboard cu date din API",
    "Build a clean dashboard with data from our API",
    "Fă o aplicație web care generează facturi PDF",
    "Dezvoltă o aplicație web cu API în Python",
    "Implementeaza un dashboard cu endpoint-uri REST",
    # the same requests with the verb in another form
    "Hai sa facem un dashboard cu date din API",
    "Ajuta-ma sa fac o aplicatie web cu server in Python",
    "Poti sa imi construiesti o aplicatie web cu server Python?",
    "Hai să construim un dashboard cu date din API",
    "Îmi poți face un dashboard cu date din API?",
    "Am nevoie sa creezi un dashboard cu date din API",
    "Poti crea o aplicatie web cu API?",
    "Trebuie sa facem o interfata pentru server",
    "Vreau sa proiectezi un dashboard peste API-ul nostru",
    "We are building a dashboard with data from our API",
    "Help me with creating a web dashboard backed by our API",
    # whom or what it is for, or what it is written in, comes before the thing
    "Fa pentru firma mea o aplicatie web cu server Python",
    "Fa-mi in Python o aplicatie web pentru programari",
    "Fa-mi, te rog, un dashboard cu date din API",
    "Un dashboard cu date din API, te rog",
    "Construieste backend-ul si interfata pentru o aplicatie de programari",
    "Fa un API si un dashboard",
    "proiecteaza ecranul de login al aplicatiei",
]
SILENT = [
    "Repară endpointul API al dashboard-ului Grafana care dă 500",
    "Scrie un script Python care pune text în JSON, un rând per card bancar",
    "Actualizează documentul de onboarding pentru angajați",
    "Fă documentul de onboarding pentru angajați",
    "analizeaza portofoliul de actiuni din ultimul an",
    "fa un document Word cu oferta",
    "textul din capitolul doi e prea lung. Scoate paragraful despre cum se plateste cu un card",
    "ce ora e acum la Londra",
    "vreau sa repari endpointul API al dashboard-ului Grafana",
    "schimba query-ul SQL din dashboard",
    "Fa un script Python pentru dashboard",
    "Creeaza o interfata API pentru plati",
    "Fa un document despre interfata aplicatiei",
    "Fa un dashboard in Excel cu vanzarile",
    "Fa un formular PDF pentru inscrieri",
    # server-side work around something that has a screen
    "Fa un script Python pentru un dashboard",
    "Fa un script care deschide un dashboard din API",
    "Scrie in Python un endpoint pentru un dashboard",
    "Ce face dashboard-ul din Grafana cand pica un server?",
    "Vreau sa verifici dashboard-ul, API-ul da eroare",
    "Vreau sa verifici API-ul si dashboard-ul",
    "Am un dashboard si API-ul da eroare",
    "Vreau sa mut dashboard-ul pe alt server",
    "Improve dashboard server performance",
    "Make the dashboard query faster",
    "Create unit tests covering dashboard server code",
    "",
]
MACHINE_TAGS = ("task-notification", "agent-message", "teammate-message", "child-session-event", "webhook-payload", "wake",
                "cross-session", "scheduled-task", "system-reminder", "command-name", "command-message", "command-args",
                "local-command")


def run(raw: bytes) -> subprocess.CompletedProcess:
    return subprocess.run([sys.executable, "-I", str(HOOK)], input=raw, capture_output=True, timeout=20)


class DesignerHookTests(unittest.TestCase):
    def test_design_requests_fire(self):
        for p in FIRES:
            with self.subTest(p=p):
                self.assertTrue(mod.is_design_request(p))

    def test_other_work_is_silent(self):
        for p in SILENT:
            with self.subTest(p=p):
                self.assertFalse(mod.is_design_request(p))

    def test_turns_the_owner_did_not_type_are_silent(self):
        for tag in MACHINE_TAGS:
            with self.subTest(tag=tag):
                self.assertFalse(mod.is_design_request(f'<{tag} from="x"> fa-mi un landing page'))
        self.assertFalse(mod.is_design_request("[Subagent hand-back] landing page gata"))

    def test_output_contract(self):
        r = run(json.dumps({"prompt": FIRES[0]}).encode("utf-8"))
        self.assertEqual(r.returncode, 0, r.stderr)
        out = json.loads(r.stdout.decode("utf-8"))["hookSpecificOutput"]
        self.assertEqual(out["hookEventName"], "UserPromptSubmit")
        self.assertIn("designer-ui", out["additionalContext"])

    def test_bad_input_never_fails(self):
        for raw in (b"", b"not json", b"[]", b'{"prompt": null}', b'{"prompt": 5}', b"\xff\xfe\x00"):
            with self.subTest(raw=raw):
                r = run(raw)
                self.assertEqual((r.returncode, r.stdout.strip(), r.stderr.strip()), (0, b"", b""))

    def test_a_huge_prompt_is_fast(self):
        for filler in ("text " * 50000, "fa un " * 40000, "dashboard " * 25000, "vreau api " * 25000, "text" + " " * 200000,
                       "website " + "fa-" * 70000, "website " + "make-build-" * 20000, "website " + "fa-mi, " * 30000,
                       "website fa " + "x" * 200000, "website poti " + "sa " * 70000, "website fa" + " " * 200000,
                       "website " + "fa in python un " * 13000, "website " + ("fa" + " " * 400) * 500):
            with self.subTest(filler=filler[:24]):
                t = time.perf_counter()
                mod.is_design_request(filler)
                self.assertLess(time.perf_counter() - t, 1.0)


if __name__ == "__main__":
    unittest.main(verbosity=1)
