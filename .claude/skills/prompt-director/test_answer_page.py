"""Runs lib/check_answer_page.mjs on the answer-page template with 3 independently computed cases.

Run: python -I test_answer_page.py
Skips with a clear message when node, playwright or a browser is unavailable (exit 2 from the checker).
The expected values in evals/answer_page/loan_cases.json are verified here by a month-by-month balance
simulation, a different method from the closed-form formula inside the page.
"""
from __future__ import annotations

import json
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path

SKILL = Path(__file__).resolve().parent
CHECK = SKILL / "lib" / "check_answer_page.mjs"
TEMPLATE = SKILL / "templates" / "answer_page.html"
CASES = SKILL / "evals" / "answer_page" / "loan_cases.json"
BAD = SKILL / "evals" / "answer_page" / "bad_page.html"
NODE = shutil.which("node")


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


@unittest.skipUnless(NODE, "node is not installed: answer-page checks skipped")
class AnswerPage(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        probe = run_check(TEMPLATE)
        if probe.returncode == 2:
            raise unittest.SkipTest("playwright or a browser is unavailable: " + probe.stderr.strip()[:200])

    def test_reference_cases_match_an_independent_simulation(self):
        for c in json.loads(CASES.read_text(encoding="utf-8")):
            i = c["inputs"]
            pay, total, interest = simulate(i["principal"], i["rate"], i["years"])
            e = c["expect"]
            self.assertAlmostEqual(e["out-payment"], pay, delta=0.005)
            self.assertAlmostEqual(e["out-total"], total, delta=0.5)
            self.assertAlmostEqual(e["out-interest"], interest, delta=0.5)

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

    def test_template_has_required_structure(self):
        t = TEMPLATE.read_text(encoding="utf-8")
        self.assertIn("default-src 'none'; style-src 'unsafe-inline'; script-src 'unsafe-inline'; img-src data:", t)
        self.assertIn('name="viewport"', t)
        self.assertNotRegex(t, r"(?:src|href)=[\"']https?:")


if __name__ == "__main__":
    unittest.main()
