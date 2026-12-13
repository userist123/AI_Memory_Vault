"""Runs lib/check_answer_page.mjs on the answer-page template with 3 independently computed cases.

Run: python -I test_answer_page.py
Skips with a clear message when node, playwright or a browser is unavailable (exit 2 from the checker).
The expected values in evals/answer_page/loan_cases.json are verified here by a month-by-month balance
simulation, a different method from the closed-form formula inside the page.
"""
from __future__ import annotations

import http.server
import json
import shutil
import subprocess
import sys
import tempfile
import threading
import unittest
from pathlib import Path

SKILL = Path(__file__).resolve().parent
CHECK = SKILL / "lib" / "check_answer_page.mjs"
TEMPLATE = SKILL / "templates" / "answer_page.html"
CASES = SKILL / "evals" / "answer_page" / "loan_cases.json"
BAD = SKILL / "evals" / "answer_page" / "bad_page.html"
NODE = shutil.which("node")

GOOD_CSP = ("default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:; "
            "base-uri 'none'; form-action 'none'")


def mini_page(csp=GOOD_CSP, head_extra="", out_expr="String(x)"):
    """A small valid page: one slider 0..10, one output whose data-value is computed by out_expr(x)."""
    meta = f'<meta http-equiv="Content-Security-Policy" content="{csp}">' if csp else ""
    return f"""<!doctype html>
<html lang="ro"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
{meta}<title>t</title>{head_extra}</head>
<body><input type="range" id="x" min="0" max="10" step="1" value="5"><output id="out-y"></output>
<script>
var i = document.getElementById("x"), o = document.getElementById("out-y");
function r() {{ var x = Number(i.value), v = {out_expr};
  o.setAttribute("data-value", String(v)); o.textContent = isFinite(v) ? String(v) + " lei" : "—"; }}
i.addEventListener("input", r); r();
</script></body></html>"""


def failed_names(result):
    return {c["name"] for c in json.loads(result.stdout)["checks"] if not c["ok"]}


def run_check(page, *extra):
    return subprocess.run([NODE, str(CHECK), str(page), *extra], capture_output=True, text=True,
                          encoding="utf-8", timeout=180)


def simulate(principal, rate, years):
    """Find the monthly payment by bisection on the final balance, then total and interest."""
    n, r = years * 12, rate / 100 / 12
    lo, hi = 0.0, principal * 2
    for _ in range(200):
        mid = (lo + hi) / 2
        bal = principal
        for _ in range(n):
            bal = bal * (1 + r) - mid
        lo, hi = (mid, hi) if bal > 0 else (lo, mid)
    return mid, mid * n, mid * n - principal

class StaticFiles(unittest.TestCase):
    """Checks that need neither node nor a browser, so this suite never runs zero tests."""

    def test_reference_cases_match_an_independent_simulation(self):
        for c in json.loads(CASES.read_text(encoding="utf-8")):
            i = c["inputs"]
            pay, total, interest = simulate(i["principal"], i["rate"], i["years"])
            e = c["expect"]
            self.assertAlmostEqual(e["out-payment"], pay, delta=0.005)
            self.assertAlmostEqual(e["out-total"], total, delta=0.5)
            self.assertAlmostEqual(e["out-interest"], interest, delta=0.5)

    def test_template_has_required_structure(self):
        t = TEMPLATE.read_text(encoding="utf-8")
        self.assertIn("default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:", t)
        self.assertIn('name="viewport"', t)
        self.assertNotRegex(t, r"(?:src|href)=[\"']https?:")

    def test_bad_page_uses_a_blocked_host(self):
        self.assertIn("blocked.invalid", BAD.read_text(encoding="utf-8"))

    def test_template_csp_has_base_uri_and_form_action(self):
        t = TEMPLATE.read_text(encoding="utf-8")
        self.assertIn("base-uri 'none'", t)
        self.assertIn("form-action 'none'", t)


@unittest.skipUnless(NODE, "node is not installed: answer-page checks skipped")
class AnswerPage(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        probe = run_check(TEMPLATE)
        if probe.returncode == 2:
            raise unittest.SkipTest("playwright or a browser is unavailable: " + probe.stderr.strip()[:200])

    def test_template_passes_all_checks_and_writes_screenshots(self):
        out = Path(tempfile.mkdtemp(prefix="pb-shots-"))
        try:
            r = run_check(TEMPLATE, "--cases", str(CASES), "--out", str(out))
            self.assertEqual(r.returncode, 0, r.stdout[-2000:] + r.stderr)
            d = json.loads(r.stdout)
            self.assertTrue(d["ok"])
            self.assertGreaterEqual(d["passed"], 15)
            self.assertTrue((out / "desktop.png").is_file() and (out / "phone.png").is_file())
        finally:
            shutil.rmtree(out, ignore_errors=True)

    def test_wrong_expected_value_fails(self):
        d = Path(tempfile.mkdtemp(prefix="pb-cases-"))
        try:
            cases = json.loads(CASES.read_text(encoding="utf-8"))
            cases[0]["expect"]["out-payment"] += 5
            f = d / "wrong.json"
            f.write_text(json.dumps(cases), encoding="utf-8")
            self.assertEqual(run_check(TEMPLATE, "--cases", str(f)).returncode, 1)
        finally:
            shutil.rmtree(d, ignore_errors=True)

    def test_bad_page_fails_on_csp_network_and_console(self):
        r = run_check(BAD)
        self.assertEqual(r.returncode, 1)
        failed = {c["name"] for c in json.loads(r.stdout)["checks"] if not c["ok"]}
        self.assertTrue({"csp meta present", "zero console errors", "zero network requests besides the file"} <= failed)

    def test_usage_errors_exit_2(self):
        self.assertEqual(run_check(SKILL / "nope.html").returncode, 2)
        self.assertEqual(subprocess.run([NODE, str(CHECK)], capture_output=True).returncode, 2)

    def write_page(self, html):
        d = Path(tempfile.mkdtemp(prefix="pb-page-"))
        self.addCleanup(shutil.rmtree, d, ignore_errors=True)
        f = d / "page.html"
        f.write_text(html, encoding="utf-8")
        return f

    def test_mini_page_with_strict_csp_passes(self):
        r = run_check(self.write_page(mini_page()))
        self.assertEqual(r.returncode, 0, r.stdout[-1500:] + r.stderr)

    def test_foreign_script_without_csp_is_aborted_and_fails(self):
        hits = []

        class H(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                hits.append(self.path)
                self.send_response(200)
                self.send_header("Content-Type", "application/javascript")
                self.end_headers()
                self.wfile.write(b"document.title='LOADED';")

            def log_message(self, *a):
                pass

        srv = http.server.HTTPServer(("127.0.0.1", 0), H)
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        self.addCleanup(srv.server_close)
        self.addCleanup(srv.shutdown)
        page = self.write_page(mini_page(csp="", head_extra=f'<script src="http://127.0.0.1:{srv.server_port}/x.js"></script>'))
        r = run_check(page)
        self.assertEqual(r.returncode, 1)
        self.assertEqual(hits, [], "the foreign request reached the server instead of being aborted")
        self.assertIn("zero network requests besides the file", failed_names(r))
        self.assertIn("csp meta present", failed_names(r))

    def test_infinity_at_a_slider_edge_fails(self):
        r = run_check(self.write_page(mini_page(out_expr="1 / (10 - x)")))
        self.assertEqual(r.returncode, 1)
        self.assertIn("slider x=max", failed_names(r))

    def test_dash_without_data_value_is_bad(self):
        page = mini_page(out_expr="x").replace('o.setAttribute("data-value", String(v)); ', "")
        r = run_check(self.write_page(page))
        self.assertEqual(r.returncode, 1)
        self.assertIn("slider x=min", failed_names(r))

    def test_dash_with_a_finite_data_value_is_bad(self):
        page = mini_page(out_expr="x").replace('isFinite(v) ? String(v) + " lei" : "—"', '"—"')
        r = run_check(self.write_page(page))
        self.assertEqual(r.returncode, 1)
        self.assertIn("slider x=min", failed_names(r))

    def test_output_text_2014_is_a_valid_value(self):
        page = mini_page(out_expr="2014").replace('isFinite(v) ? String(v) + " lei" : "—"', 'String(v)')
        r = run_check(self.write_page(page))
        self.assertEqual(r.returncode, 0, r.stdout)

    def test_websocket_is_mocked_never_reaches_a_server_and_fails(self):
        import socket
        lsn = socket.socket()
        lsn.bind(("127.0.0.1", 0))
        lsn.listen(5)
        lsn.settimeout(0.2)
        self.addCleanup(lsn.close)
        accepted = []
        stop = threading.Event()

        def accept_loop():
            while not stop.is_set():
                try:
                    c, _ = lsn.accept()
                    accepted.append(1)
                    c.close()
                except OSError:
                    pass

        t = threading.Thread(target=accept_loop, daemon=True)
        t.start()
        self.addCleanup(stop.set)
        port = lsn.getsockname()[1]
        page = mini_page(csp="", head_extra=f'<script>new WebSocket("ws://127.0.0.1:{port}/w");</script>')
        r = run_check(self.write_page(page))
        stop.set()
        t.join(1)
        self.assertEqual(r.returncode, 1)
        self.assertEqual(accepted, [], "the WebSocket reached the local listener")
        self.assertIn("zero WebSocket connections", failed_names(r))

    def test_csp_rejects_a_bare_host_source(self):
        r = run_check(self.write_page(mini_page(csp=GOOD_CSP.replace("img-src data:", "img-src data: example.com"))))
        self.assertEqual(r.returncode, 1)
        self.assertIn("csp meta present", failed_names(r))

    def test_page_that_navigates_away_still_gets_a_json_report(self):
        page = mini_page(head_extra='<script>addEventListener("input", function () {'
                                    ' location.href = "http://blocked.invalid/away"; });</script>')
        r = run_check(self.write_page(page))
        self.assertEqual(r.returncode, 1)
        report = json.loads(r.stdout)
        self.assertFalse(report["ok"])

    def test_csp_rejects_wildcard_and_remote_sources(self):
        for csp in (GOOD_CSP.replace("img-src data:", "img-src *"),
                    GOOD_CSP.replace("script-src 'unsafe-inline'", "script-src 'unsafe-inline' https:"),
                    GOOD_CSP.replace("style-src 'unsafe-inline'", "style-src 'unsafe-inline' http://cdn.example"),
                    GOOD_CSP.replace("style-src 'unsafe-inline'", "style-src data: 'unsafe-inline'")):
            r = run_check(self.write_page(mini_page(csp=csp)))
            self.assertEqual(r.returncode, 1, csp)
            self.assertIn("csp meta present", failed_names(r), csp)

    def test_csp_requires_base_uri_and_form_action_none(self):
        for csp in (GOOD_CSP.replace("; base-uri 'none'", ""),
                    GOOD_CSP.replace("; form-action 'none'", ""),
                    GOOD_CSP.replace("form-action 'none'", "form-action 'self'")):
            r = run_check(self.write_page(mini_page(csp=csp)))
            self.assertEqual(r.returncode, 1, csp)
            self.assertIn("csp meta present", failed_names(r), csp)


if __name__ == "__main__":
    unittest.main()
