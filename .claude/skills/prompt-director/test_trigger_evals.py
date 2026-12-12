"""Deterministic, offline trigger evals for the owner's skills, run through prompt-director's own matcher.

Run: python -I test_trigger_evals.py            (unittest: fails on any regression below evals/baseline.json)
     python -I test_trigger_evals.py --table    (print the precision/recall table, no assertions)
     python -I test_trigger_evals.py --update   (ratchet evals/baseline.json up to the current scores; never lowers)

Entry point under test: lib/capability_match.match(), the same function the intake hook calls through
candidates_block(); the registry is the committed capabilities.json. Nothing here touches the network or a model.

Golden files: evals/<skill>.json = {"skill": "skill:<name>", "should": [...], "should_not": [...],
"ambiguous": [{"prompt", "winner"}]}.
  * recall    = share of `should` prompts for which the skill is among the matcher's candidates;
  * precision = TP / (TP + FP), FP = `should_not` prompts (near-misses that belong to a sibling) that select the skill;
  * ambiguous = share of `ambiguous` prompts whose FIRST candidate is the expected winner (accuracy).
A skill with no `should_not` hits has precision 1.0; a skill that selects nothing has recall 0.0.
"""
from __future__ import annotations

import importlib.util
import json
import sys
import unittest
from pathlib import Path

SKILL = Path(__file__).resolve().parent
EVALS = SKILL / "evals"
BASELINE = EVALS / "baseline.json"
REGISTRY = SKILL / "capabilities.json"
EPS = 1e-9


def _matcher():
    path = SKILL / "lib" / "capability_match.py"
    spec = importlib.util.spec_from_file_location("pd_capability_match_evals", path)
    mod = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mod
    spec.loader.exec_module(mod)
    return mod


def golden_files() -> list[Path]:
    return sorted(p for p in EVALS.glob("*.json") if not p.name.endswith("baseline.json"))


def load_golden() -> list[dict]:
    out = []
    for p in golden_files():
        d = json.loads(p.read_text(encoding="utf-8"))
        d["_file"] = p.name
        out.append(d)
    return out


def _ranked(mod, data, prompt: str) -> list[str]:
    return [e["id"] for e in mod.match(prompt, data)]


def evaluate() -> dict[str, dict]:
    """{skill id: {precision, recall, ambiguous, counts, misses, false_positives, wrong_winners}}."""
    mod = _matcher()
    data = mod.load(REGISTRY)
    res = {}
    for g in load_golden():
        sid = g["skill"]
        hit = [p for p in g["should"] if sid in _ranked(mod, data, p)]
        miss = [p for p in g["should"] if p not in hit]
        fp = [p for p in g["should_not"] if sid in _ranked(mod, data, p)]
        amb_bad = []
        for a in g.get("ambiguous", []):
            ranked = _ranked(mod, data, a["prompt"])
            if not ranked or ranked[0] != a["winner"]:
                amb_bad.append({"prompt": a["prompt"], "expected": a["winner"], "got": ranked[:2]})
        n_amb = len(g.get("ambiguous", []))
        tp = len(hit)
        res[sid] = {
            "precision": round(tp / (tp + len(fp)), 4) if (tp + len(fp)) else 1.0,
            "recall": round(tp / len(g["should"]), 4) if g["should"] else 1.0,
            "ambiguous": round((n_amb - len(amb_bad)) / n_amb, 4) if n_amb else 1.0,
            "n": [len(g["should"]), len(g["should_not"]), n_amb],
            "misses": miss, "false_positives": fp, "wrong_winners": amb_bad,
        }
    return res


def overall(res: dict) -> dict:
    ks = ("precision", "recall", "ambiguous")
    return {k: round(sum(v[k] for v in res.values()) / len(res), 4) for k in ks} if res else {k: 0.0 for k in ks}


def table(res: dict, baseline: dict | None = None) -> str:
    rows = ["skill                    P      R      A     (should/should_not/ambiguous)"]
    for sid in sorted(res):
        v = res[sid]
        rows.append(f"{sid:<24} {v['precision']:.2f}   {v['recall']:.2f}   {v['ambiguous']:.2f}  {tuple(v['n'])}")
    o = overall(res)
    rows.append(f"{'OVERALL (mean)':<24} {o['precision']:.2f}   {o['recall']:.2f}   {o['ambiguous']:.2f}")
    return "\n".join(rows)


def load_baseline() -> dict:
    return json.loads(BASELINE.read_text(encoding="utf-8"))


class TriggerEvals(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.res = evaluate()

    def test_golden_files_are_well_formed(self):
        ids = set()
        for g in load_golden():
            self.assertTrue(g["skill"].startswith("skill:"), g["_file"])
            self.assertEqual(g["_file"], g["skill"].split(":", 1)[1] + ".json")
            self.assertNotIn(g["skill"], ids)
            ids.add(g["skill"])
            self.assertTrue(g["should"] and g["should_not"], g["_file"])
            allp = g["should"] + g["should_not"] + [a["prompt"] for a in g.get("ambiguous", [])]
            self.assertEqual(len(allp), len(set(allp)), f"duplicate prompt in {g['_file']}")
            for a in g.get("ambiguous", []):
                self.assertTrue(a["winner"].startswith(("skill:", "mcp:", "agent:")), a)

    def test_every_golden_skill_exists_in_registry(self):
        reg = {e["id"] for e in json.loads(REGISTRY.read_text(encoding="utf-8"))["entries"]}
        for sid in self.res:
            self.assertIn(sid, reg)

    def test_baseline_covers_every_golden_file(self):
        self.assertEqual(sorted(load_baseline()["skills"]), sorted(self.res))

    def test_no_regression_below_baseline(self):
        base = load_baseline()["skills"]
        bad = []
        for sid, b in base.items():
            cur = self.res.get(sid)
            if cur is None:
                bad.append(f"{sid}: golden file missing")
                continue
            for k in ("precision", "recall", "ambiguous"):
                if cur[k] + EPS < b[k]:
                    detail = {"precision": cur["false_positives"], "recall": cur["misses"],
                              "ambiguous": cur["wrong_winners"]}[k]
                    bad.append(f"{sid} {k}: {cur[k]:.2f} < baseline {b[k]:.2f}  {detail}")
        self.assertFalse(bad, "trigger eval regression:\n" + "\n".join(bad))

    def test_overall_not_below_baseline(self):
        base = load_baseline()["overall"]
        cur = overall(self.res)
        for k in base:
            self.assertGreaterEqual(cur[k] + EPS, base[k], f"overall {k}")


DESC_LIMIT = 1024  # Claude Code truncates/rejects a skill description longer than this
REPO = SKILL.parents[2]


def _builder():
    path = SKILL / "lib" / "build_capabilities.py"
    spec = importlib.util.spec_from_file_location("pd_build_capabilities_evals", path)
    mod = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = mod
    spec.loader.exec_module(mod)
    return mod


class SkillDescriptionLimit(unittest.TestCase):
    def test_repo_owned_skill_descriptions_fit_the_1024_char_limit(self):
        build = _builder()
        files = sorted(REPO.glob(".claude/skills/*/SKILL.md")) + sorted(REPO.glob("00_GOVERNANCE/skills/*/SKILL.md"))
        self.assertTrue(files, "no repo-owned SKILL.md found")
        over = []
        for f in files:
            desc = build.parse_frontmatter(f).get("description", "")
            if len(desc) > DESC_LIMIT:
                over.append(f"{f.parent.name}: {len(desc)} > {DESC_LIMIT}")
        self.assertFalse(over, "description over the Claude Code limit:\n" + "\n".join(over))


def main(argv: list[str]) -> int:
    if "--table" in argv:
        res = evaluate()
        print(table(res))
        for sid in sorted(res):
            v = res[sid]
            for p in v["misses"]:
                print(f"MISS  {sid}: {p}")
            for p in v["false_positives"]:
                print(f"FP    {sid}: {p}")
            for w in v["wrong_winners"]:
                print(f"AMB   {sid}: {w['prompt']} expected {w['expected']} got {w['got']}")
        return 0
    if "--update" in argv:
        res = evaluate()
        old = load_baseline()["skills"] if BASELINE.exists() else {}
        skills = {}
        for sid, v in res.items():
            o = old.get(sid, {})
            skills[sid] = {k: max(v[k], o.get(k, 0.0)) for k in ("precision", "recall", "ambiguous")}
        out = {"comment": "Recorded floor for test_trigger_evals.py. Only ratchets up: run `python -I "
                          "test_trigger_evals.py --update` after a real improvement.",
               "skills": skills, "overall": overall({k: v for k, v in skills.items()})}
        BASELINE.write_text(json.dumps(out, indent=1) + "\n", encoding="utf-8")
        print(table(res))
        return 0
    unittest.main(argv=[argv[0]], verbosity=1)
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv))
