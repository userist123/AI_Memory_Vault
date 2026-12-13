"""Tests for lib/render_mermaid.mjs (offline Mermaid render with a JSON report).

Run: python -I test_mermaid.py
The render tests skip when MERMAID_HOME (default E:/tools/mermaid) has no mermaid install, or when node,
playwright or a browser is missing (exit 2). The missing-home test always runs: with no Mermaid the tool
exits 2 and tells the agent to deliver Mermaid source only.
"""
from __future__ import annotations

import json
import os
import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

SKILL = Path(__file__).resolve().parent
RENDER = SKILL / "lib" / "render_mermaid.mjs"
NODE = shutil.which("node")
HOME = Path(os.environ.get("MERMAID_HOME", r"E:/tools/mermaid"))
HAVE_MERMAID = (HOME / "node_modules" / "mermaid" / "dist" / "mermaid.min.js").is_file()

FLOW = """flowchart LR
  A[Încărcare date] --> B[Verificare sumă]
  B --> C[Șablon răspuns]
  C --> D[Țintă lunară]
  D --> E[Rezultat final]
"""
LABELS = {"Încărcare date", "Verificare sumă", "Șablon răspuns", "Țintă lunară", "Rezultat final"}


def render(src_text, env_home=None, *extra):
    d = Path(tempfile.mkdtemp(prefix="pb-mmd-"))
    src = d / "d.mmd"
    src.write_text(src_text, encoding="utf-8")
    env = dict(os.environ)
    if env_home is not None:
        env["MERMAID_HOME"] = str(env_home)
    r = subprocess.run([NODE, str(RENDER), str(src), "--out", str(d / "out"), *extra], capture_output=True,
                       text=True, encoding="utf-8", env=env, timeout=180)
    return r, d


@unittest.skipUnless(NODE, "node is not installed")
class RenderMermaid(unittest.TestCase):
    def test_missing_mermaid_home_exits_2_and_says_source_only(self):
        r, d = render(FLOW, Path(tempfile.gettempdir()) / "pb-no-such-mermaid-home")
        self.addCleanup(shutil.rmtree, d, ignore_errors=True)
        self.assertEqual(r.returncode, 2)
        self.assertIn("source only", r.stderr.lower())
        self.assertFalse((d / "out").exists())

    def test_usage_error_exits_2(self):
        self.assertEqual(subprocess.run([NODE, str(RENDER)], capture_output=True).returncode, 2)

    @unittest.skipUnless(HAVE_MERMAID, "mermaid is not installed under MERMAID_HOME")
    def test_five_node_romanian_diagram_renders_offline(self):
        r, d = render(FLOW)
        self.addCleanup(shutil.rmtree, d, ignore_errors=True)
        if r.returncode == 2:
            self.skipTest("playwright or a browser is unavailable: " + r.stderr.strip()[:200])
        self.assertEqual(r.returncode, 0, r.stdout[-1500:] + r.stderr)
        rep = json.loads(r.stdout)
        self.assertTrue(rep["parse_ok"])
        self.assertEqual(rep["node_count"], 5)
        self.assertEqual(set(rep["labels"]), LABELS)
        self.assertEqual(rep["blocked_requests"], [], "the render tried to reach beyond local files")
        svg = (d / "out" / "diagram.svg").read_text(encoding="utf-8")
        self.assertTrue(svg.lstrip().startswith("<svg"))
        for word in " ".join(LABELS).split():  # the SVG splits a label into one tspan per word
            self.assertIn(word, svg)
        self.assertEqual(json.loads((d / "out" / "report.json").read_text(encoding="utf-8")), rep)

    @unittest.skipUnless(HAVE_MERMAID, "mermaid is not installed under MERMAID_HOME")
    def test_syntax_error_reports_parse_failure(self):
        r, d = render("flowchart LR\n  A[ --> -->\n")
        self.addCleanup(shutil.rmtree, d, ignore_errors=True)
        if r.returncode == 2:
            self.skipTest("playwright or a browser is unavailable")
        self.assertEqual(r.returncode, 1)
        self.assertFalse(json.loads(r.stdout)["parse_ok"])


if __name__ == "__main__":
    unittest.main()
