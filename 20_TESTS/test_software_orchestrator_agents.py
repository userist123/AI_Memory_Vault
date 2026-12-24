"""The software_orchestrator template passes its own validator, and broken copies of it do not."""
from __future__ import annotations

import json
import re
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

TEMPLATE = Path(__file__).resolve().parents[1] / "03_IMPLEMENTATION" / "products" / "software_orchestrator"


@pytest.fixture
def project(tmp_path):
    return Path(shutil.copytree(TEMPLATE, tmp_path / "project", ignore=shutil.ignore_patterns("__pycache__")))


def validate(project: Path) -> subprocess.CompletedProcess:
    return subprocess.run([sys.executable, str(project / "scripts" / "validate_agents.py")],
                          capture_output=True, text=True, errors="replace", timeout=60)


def set_model(project: Path, role: str, model: str) -> None:
    path = project / ".claude" / "agents" / f"{role}.md"
    text, n = re.subn(r"(?m)^model:.*$", f"model: {model}", path.read_text(encoding="utf-8"))
    assert n == 1
    path.write_text(text, encoding="utf-8")


def override(project: Path, table) -> None:
    (project / "scripts" / "agent_models.json").write_text(json.dumps(table), encoding="utf-8")


def test_the_template_is_valid(project):
    r = validate(project)
    assert r.returncode == 0 and r.stdout.startswith("OK: 12 agents valid"), r.stdout + r.stderr


@pytest.mark.parametrize("role, model", [
    ("code-reviewer", "haiku"), ("security-engineer", "sonnet"), ("software-architect", "haiku"),
    ("backend-developer", "opus"), ("qa-engineer", "haiku"), ("qa-engineer", "inherit"),
])
def test_a_role_on_another_model_fails(project, role, model):
    set_model(project, role, model)
    r = validate(project)
    assert r.returncode == 1 and f"{role}: model '{model}'" in r.stdout, r.stdout + r.stderr


def test_the_owner_can_override_one_role(project):
    set_model(project, "qa-engineer", "opus")
    override(project, {"qa-engineer": "opus"})
    r = validate(project)
    assert r.returncode == 0, r.stdout + r.stderr


@pytest.mark.parametrize("table", [{"qa-engineer": "inherit"}, {"no-such-role": "opus"}, ["qa-engineer"]])
def test_a_bad_override_fails(project, table):
    override(project, table)
    r = validate(project)
    assert r.returncode == 1 and "agent_models.json" in r.stdout, r.stdout + r.stderr
