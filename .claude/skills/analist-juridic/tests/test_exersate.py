"""The practised questions stay usable, and the rule learned from each one stays in SKILL.md or in the map."""
import json, re, unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent


def fara_randuri(p):
    return re.sub(r"\s+", " ", (ROOT / p).read_text(encoding="utf-8").replace("**", ""))


class CazuriExersate(unittest.TestCase):
    def setUp(self):
        self.cazuri = json.loads((ROOT / "tests" / "cazuri_exersate.json").read_text(encoding="utf-8"))["cazuri"]
        self.texte = fara_randuri("SKILL.md") + " " + fara_randuri("references/harta_domenii.md")

    def test_each_case_has_trap_points_and_source(self):
        self.assertGreaterEqual(len(self.cazuri), 6)
        for c in self.cazuri:
            for camp in ("intrebare", "capcana", "raspunsul_contine", "temei", "in_texte"):
                self.assertTrue(c.get(camp), (camp, c["intrebare"][:50]))

    def test_the_rule_learned_is_still_in_the_texts(self):
        for c in self.cazuri:
            for f in c["in_texte"]:
                self.assertIn(f, self.texte, c["intrebare"][:60])


    def test_every_domain_has_questions_and_points_to_mention(self):
        harta = (ROOT / "references" / "harta_domenii.md").read_text(encoding="utf-8")
        sectiuni = re.split(r"\n## ", harta)[1:]
        self.assertGreaterEqual(len(sectiuni), 10)
        for s in sectiuni:
            self.assertIn("**De spus", s, s.splitlines()[0])
            self.assertIn("**Acte:**", s, s.splitlines()[0])


if __name__ == "__main__":
    unittest.main()
