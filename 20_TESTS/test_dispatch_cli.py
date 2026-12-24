"""interfaces/dispatch_cli.py runs memory workers, none of which calls a model: it must not pretend otherwise."""
from __future__ import annotations

import json
import os
import runpy
import subprocess
import sys
from pathlib import Path

import pytest

CLI = Path(__file__).resolve().parents[1] / "03_IMPLEMENTATION" / "packages" / "interfaces" / "dispatch_cli.py"
UNVERIFIED = "UNVERIFIED: no critic model configured"


@pytest.fixture(autouse=True)
def empty_vault(tmp_path, monkeypatch):
    """A test secret and a vault with no notes: nothing of the repository is read or written."""
    monkeypatch.setenv("MEMORY_CONTROLLER_HMAC_SECRET", "test-only-secret-0123456789abcdef0123456789abcdef")
    monkeypatch.setenv("MEMORY_VAULT_ROOT", str(tmp_path / "vault"))
    (tmp_path / "vault").mkdir()


def run(*args: str) -> subprocess.CompletedProcess:
    env = dict(os.environ, PYTHONIOENCODING="utf-8")
    return subprocess.run([sys.executable, str(CLI), *args], env=env, capture_output=True, text=True,
                          encoding="utf-8", errors="replace", timeout=120)


@pytest.mark.parametrize("node", ["kaggle", "colab"])
def test_a_node_that_is_not_configured_is_an_error(node):
    r = run("--role", "memory", "--node", node, "--prompt", "circuit breaker")
    assert r.returncode != 0 and f"node '{node}' is not configured" in r.stderr, r.stdout + r.stderr
    assert r.stdout == ""


@pytest.mark.parametrize("node", ["auto", "local"])
def test_the_memory_worker_answers_on_a_configured_node(node):
    r = run("--role", "memory", "--node", node, "--prompt", "circuit breaker")
    assert r.returncode == 0 and '"action": "deep_retrieval"' in r.stdout, r.stdout + r.stderr


@pytest.mark.parametrize("role", ["critic", "coder", None])
def test_a_stand_in_answer_is_never_an_approval(tmp_path, role):
    target = tmp_path / "code.py"
    target.write_text("keep me\n", encoding="utf-8")
    r = run(*(["--role", role] if role else []), "--prompt", "Review: eval(user_input)", "--output", str(target))
    assert r.returncode != 0 and r.stdout.strip() == UNVERIFIED, r.stdout + r.stderr
    assert target.read_text(encoding="utf-8") == "keep me\n"


@pytest.mark.parametrize("role", ["critic", "coder"])
def test_a_configured_provider_does_not_turn_the_fixed_text_into_an_answer(tmp_path, monkeypatch, capsys, role):
    """These workers call no model whatever the tiers say, so their text stays unverified."""
    tiers = tmp_path / "model_tiers.json"
    tiers.write_text(json.dumps({t: {"provider": "real", "model": "m"} for t in ("light", "standard", "heavy")}),
                     encoding="utf-8")
    monkeypatch.setattr("cognitive_core.model_tier_router.DEFAULT_CONFIG_PATH", tiers)
    monkeypatch.setattr(sys, "path", list(sys.path))
    monkeypatch.setattr(sys, "argv", [str(CLI), "--role", role, "--prompt", "Review: eval(user_input)"])
    with pytest.raises(SystemExit) as stop:
        runpy.run_path(str(CLI), run_name="__main__")
    assert stop.value.code == 1 and capsys.readouterr().out.strip() == UNVERIFIED


@pytest.mark.parametrize("role", ["memory", "router"])
def test_output_is_refused_for_workers_that_generate_nothing(tmp_path, role):
    target = tmp_path / "report.py"
    r = run("--role", role, "--prompt", "circuit breaker", "--output", str(target))
    assert r.returncode != 0 and "--output" in r.stderr and not target.exists(), r.stdout + r.stderr


def test_the_help_says_what_it_runs_and_names_the_task_dispatcher():
    r = run("--help")
    text = " ".join(r.stdout.split())
    assert r.returncode == 0 and "memory workers" in text and "routing.route_cli dispatch" in text, r.stdout
