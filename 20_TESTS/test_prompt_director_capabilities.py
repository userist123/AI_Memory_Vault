"""Vault gate for the prompt-director capability registry: it exists, parses and equals a fresh build of its sources."""
import subprocess
import sys
from pathlib import Path

SKILL = Path(__file__).resolve().parents[1] / ".claude" / "skills" / "prompt-director"


def test_registry_matches_its_sources():
    r = subprocess.run([sys.executable, "-I", str(SKILL / "lib" / "build_capabilities.py"), "--check", "--strict"],
                       capture_output=True, text=True, timeout=60)
    assert r.returncode == 0, r.stdout + r.stderr


def test_skill_tests_pass(tmp_path):
    r = subprocess.run([sys.executable, "-m", "pytest", "-q", "-p", "no:cacheprovider", "--basetemp", str(tmp_path / "bt"), str(SKILL / "test_capabilities.py")],
                       capture_output=True, text=True, timeout=300, cwd=SKILL)
    assert r.returncode == 0, r.stdout[-2000:] + r.stderr[-500:]
