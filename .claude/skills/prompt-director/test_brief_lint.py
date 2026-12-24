"""Tests for lib/brief_lint.py (plain-brief linter) and the per-file score ratchet.

Run: python -I test_brief_lint.py            (unittest)
     python -I test_brief_lint.py --update   (ratchet evals/brief_lint_baseline.json up; new files are added; never lowers)

Fixtures live in evals/brief_lint/. The ratchet test lints every repo-owned SKILL.md and fails when a
file's score drops below its baseline; files not yet in the baseline are exempt. It is skipped when the
skill runs outside a vault checkout (installed copy under ~/.claude/skills).
"""
from __future__ import annotations

import importlib.util
import json
import subprocess
import sys
import unittest
from pathlib import Path

SKILL = Path(__file__).resolve().parent
FIX = SKILL / "evals" / "brief_lint"
BASELINE = SKILL / "evals" / "brief_lint_baseline.json"
LIB = SKILL / "lib" / "brief_lint.py"
REPO = SKILL.parents[2]
EPS = 1e-9


def _load():
    spec = importlib.util.spec_from_file_location("pd_brief_lint", LIB)
    mod = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mod
    spec.loader.exec_module(mod)
    return mod


def _cli(*args):
    return subprocess.run([sys.executable, "-I", "-X", "utf8", "-B", str(LIB), *map(str, args)],
                          capture_output=True, text=True, encoding="utf-8", timeout=60)


def repo_skill_files() -> list[Path]:
    out = []
    for pattern in (".claude/skills/*/SKILL.md", "00_GOVERNANCE/skills/*/SKILL.md"):
        out.extend(sorted(REPO.glob(pattern)))
    return out


def rel(p: Path) -> str:
    return p.relative_to(REPO).as_posix()


class LintFixtures(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.m = _load()

    def run_fix(self, name):
        return self.m.analyze_file(FIX / name)

    def test_good_is_clean_and_frontmatter_is_stripped(self):
        r = self.run_fix("good.md")
        self.assertEqual(r["hard_fail"], [])
        self.assertEqual(r["scored"], 5)
        self.assertEqual(r["clean"], 5)
        self.assertEqual(r["score"], 1.0)

    def test_reason_clause_is_exempt_from_the_length_count(self):
        r = self.m.analyze_text("1. Stop the job now because the disk is almost full and the next write would corrupt the archive and the log.")
        self.assertEqual(r["hits"]["L1"], 0)

    def test_bad_hits_every_scored_rule(self):
        r = self.run_fix("bad.md")
        self.assertEqual(r["scored"], 5)
        self.assertEqual(r["hits"], {"L1": 2, "L2": 1, "L3": 2})
        self.assertEqual(r["clean"], 1)
        self.assertAlmostEqual(r["score"], 0.2, places=6)

    def test_bad_hard_fails(self):
        r = self.run_fix("bad.md")
        kinds = sorted(h["type"] for h in r["hard_fail"])
        self.assertEqual(kinds, ["shouted", "too_long"])
        self.assertTrue(all("line" in h for h in r["hard_fail"]))

    def test_step_limit_is_20_and_other_limit_is_25(self):
        step = "1. " + " ".join(["Run"] + ["word"] * 20) + "."  # 21 words
        other = " ".join(["The"] + ["word"] * 24) + "."  # 25 words
        other26 = " ".join(["The"] + ["word"] * 25) + "."  # 26 words
        self.assertEqual(self.m.analyze_text(step)["hits"]["L1"], 1)
        self.assertEqual(self.m.analyze_text(other)["hits"]["L1"], 0)
        self.assertEqual(self.m.analyze_text(other26)["hits"]["L1"], 1)

    def test_romanian_is_skipped_and_counted(self):
        r = self.run_fix("romanian.md")
        self.assertEqual(r["skipped_non_english"], 2)
        self.assertEqual(r["scored"], 1)

    def test_code_paths_and_urls_are_not_words(self):
        r = self.run_fix("code_heavy.md")
        self.assertEqual(r["hard_fail"], [])
        self.assertEqual(r["scored"], 2)
        self.assertEqual(r["clean"], 2)

    def test_table_cells_are_separate_units(self):
        r = self.run_fix("table.md")
        self.assertEqual(r["scored"], 4)
        self.assertEqual(r["clean"], 3)
        self.assertEqual(r["hits"]["L3"], 1)
        self.assertAlmostEqual(r["score"], 0.75, places=6)

    def test_shouted_needs_two_words_on_one_line(self):
        self.assertEqual(self.m.analyze_text("You MUST run the check first.")["hard_fail"], [])
        r = self.m.analyze_text("You MUST run it and NEVER skip it.")
        self.assertEqual([h["type"] for h in r["hard_fail"]], ["shouted"])

    def test_shouted_words_in_mentions_are_ignored(self):
        mentions = [
            "Claude prompting best practices: be explicit, give the why, no shouted MUST/CRITICAL, positive",
            "Avoid shouted words such as `MUST` and `NEVER` in a brief.",
            "Avoid shouted words such as 'MUST' and 'NEVER' in a brief.",
            "Lists like ALWAYS/NEVER/MUST/CRITICAL are mentioned here.",
        ]
        for line in mentions:
            self.assertEqual(self.m.analyze_text(line)["hard_fail"], [], line)

    def test_skill_md_line_about_shouting_is_not_a_hard_fail(self):
        text = (SKILL / "SKILL.md").read_text(encoding="utf-8")
        line = next(ln for ln in text.splitlines() if "no shouted MUST/CRITICAL" in ln)
        self.assertEqual(self.m.analyze_text(line)["hard_fail"], [])

    def test_real_shouted_line_still_hard_fails(self):
        r = self.m.analyze_text("You MUST run it, it is CRITICAL, and you NEVER skip it.")
        self.assertEqual([h["type"] for h in r["hard_fail"]], ["shouted"])

    def test_advisory_passive_and_bare_pronoun(self):
        r = self.m.analyze_text("The file was deleted by the script.\n\nIt is slow in this case.")
        self.assertGreaterEqual(r["advisory"]["passive"], 1)
        self.assertGreaterEqual(r["advisory"]["bare_pronoun"], 1)
        self.assertEqual(r["hits"], {"L1": 0, "L2": 0, "L3": 0})

    def test_empty_input_scores_one(self):
        r = self.m.analyze_text("")
        self.assertEqual((r["scored"], r["score"]), (0, 1.0))

    def test_deterministic(self):
        a = json.dumps(self.run_fix("bad.md"), sort_keys=True)
        b = json.dumps(self.run_fix("bad.md"), sort_keys=True)
        self.assertEqual(a, b)


class LintCli(unittest.TestCase):
    def test_exit_codes(self):
        self.assertEqual(_cli(FIX / "good.md").returncode, 0)
        self.assertEqual(_cli(FIX / "good.md", "--min-score", "0.9").returncode, 0)
        self.assertEqual(_cli(FIX / "bad.md").returncode, 1)  # hard fail
        self.assertEqual(_cli(FIX / "table.md", "--min-score", "0.9").returncode, 1)  # below min, no hard fail
        self.assertEqual(_cli(FIX / "table.md", "--min-score", "0.5").returncode, 0)
        self.assertEqual(_cli(FIX / "does_not_exist.md").returncode, 2)
        self.assertEqual(_cli().returncode, 2)

    def test_json_output_parses_and_is_stable(self):
        a = _cli(FIX / "bad.md", "--json")
        b = _cli(FIX / "bad.md", "--json")
        self.assertEqual(a.stdout, b.stdout)
        d = json.loads(a.stdout)
        for key in ("file", "score", "scored", "clean", "skipped_non_english", "hits", "hard_fail", "advisory", "findings"):
            self.assertIn(key, d)


class Ratchet(unittest.TestCase):
    @unittest.skipUnless((REPO / "00_GOVERNANCE" / "skills").is_dir(), "not inside a vault checkout")
    def test_no_skill_file_drops_below_its_baseline(self):
        m = _load()
        base = json.loads(BASELINE.read_text(encoding="utf-8"))["files"]
        files = repo_skill_files()
        self.assertGreaterEqual(len(files), 20)
        for p in files:
            key = rel(p)
            if key not in base:
                continue  # new files are exempt until the next --update
            score = m.analyze_file(p)["score"]
            self.assertGreaterEqual(score + EPS, base[key]["score"],
                                    f"{key}: score {score} fell below baseline {base[key]['score']}")

    @unittest.skipUnless((REPO / "00_GOVERNANCE" / "skills").is_dir(), "not inside a vault checkout")
    def test_baseline_file_is_well_formed(self):
        d = json.loads(BASELINE.read_text(encoding="utf-8"))
        self.assertEqual(d["tool"], "brief_lint")
        for key, v in d["files"].items():
            self.assertTrue(key.endswith("SKILL.md"), key)
            self.assertTrue(0.0 <= v["score"] <= 1.0, key)


def update_baseline() -> int:
    m = _load()
    old = json.loads(BASELINE.read_text(encoding="utf-8"))["files"] if BASELINE.exists() else {}
    files = {}
    for p in repo_skill_files():
        r = m.analyze_file(p)
        entry = {"score": r["score"], "scored": r["scored"], "hard_fail": len(r["hard_fail"])}
        if rel(p) in old:
            entry["score"] = max(entry["score"], old[rel(p)]["score"])
        files[rel(p)] = entry
    BASELINE.write_text(json.dumps({"tool": "brief_lint", "files": dict(sorted(files.items()))}, indent=2) + "\n", encoding="utf-8")
    print(f"baseline updated: {len(files)} files")
    return 0


if __name__ == "__main__":
    if "--update" in sys.argv:
        sys.exit(update_baseline())
    unittest.main()
