"""Every repo-owned SKILL.md must have frontmatter that a strict YAML parser reads.

Claude Code reads the skill `description` from YAML frontmatter. An unquoted
`: ` inside a plain scalar ("not AI: cerere") makes the block invalid YAML, and
the runtime may then drop or truncate the description, so the skill stops
triggering. This test fails on such a file.
"""
from __future__ import annotations

import unittest
from pathlib import Path

import yaml

REPO_ROOT = Path(__file__).resolve().parents[1]
PATTERNS = (".claude/skills/*/SKILL.md", "00_GOVERNANCE/skills/*/SKILL.md")


def frontmatter(text: str) -> str:
    text = text.lstrip("\ufeff")
    if not text.startswith("---"):
        raise ValueError("no frontmatter")
    parts = text.split("---", 2)
    if len(parts) < 3:
        raise ValueError("frontmatter not closed")
    return parts[1]


def problems(path: Path) -> str | None:
    try:
        data = yaml.safe_load(frontmatter(path.read_text(encoding="utf-8")))
    except Exception as exc:  # report, do not crash the scan
        return f"{type(exc).__name__}: {str(exc).splitlines()[0]}"
    if not isinstance(data, dict):
        return "frontmatter is not a mapping"
    for key in ("name", "description"):
        if not isinstance(data.get(key), str) or not data[key].strip():
            return f"missing or non-string {key}"
    return None


class TestSkillFrontmatterIsStrictYaml(unittest.TestCase):
    def test_every_repo_skill_frontmatter_parses(self):
        files = sorted(f for p in PATTERNS for f in REPO_ROOT.glob(p))
        self.assertTrue(files)
        bad = [f"{f.relative_to(REPO_ROOT).as_posix()}: {msg}" for f in files if (msg := problems(f))]
        self.assertEqual(bad, [], "SKILL.md frontmatter that strict YAML cannot read")

    def test_colon_space_in_plain_description_is_caught(self):
        import tempfile
        with tempfile.TemporaryDirectory() as d:
            p = Path(d) / "SKILL.md"
            p.write_text("---\nname: x\ndescription: Documents, not AI: cerere\n---\nbody\n", encoding="utf-8")
            self.assertIsNotNone(problems(p))
            p.write_text("---\nname: x\ndescription: Documents, not AI - cerere\n---\nbody\n", encoding="utf-8")
            self.assertIsNone(problems(p))


if __name__ == "__main__":
    unittest.main()
