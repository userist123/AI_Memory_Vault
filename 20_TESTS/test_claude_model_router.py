"""Tests for the Claude Code model router (routing/claude_model_router.py and friends)."""
from __future__ import annotations

import json
import os
import re
import subprocess
import sys
from pathlib import Path

import pytest

from routing.claude_model_router import (
    DEFAULT_POLICY_PATH,
    ClaudeModelPolicy,
    ModelRoutingPolicyError,
    classify,
    estimate_cost,
    route,
)
from routing.claude_usage_report import aggregate, iter_usage_records, priced_report, project_slug
from routing.claude_model_cli import main as cli_main

ROOT = Path(__file__).resolve().parents[1]
POLICY = ClaudeModelPolicy.from_file(DEFAULT_POLICY_PATH)


# -- policy file --------------------------------------------------------------

def test_policy_file_is_the_one_in_04_config():
    assert DEFAULT_POLICY_PATH == ROOT / "04_CONFIG" / "claude_model_routing.json"
    assert set(POLICY.models) == {"fable", "opus", "sonnet", "haiku"}
    assert POLICY.escalation_order == ("haiku", "sonnet", "opus")


def test_tier_ranks_follow_price():
    by_rank = sorted(POLICY.models.values(), key=lambda m: m.tier_rank)
    prices = [m.price.output for m in by_rank]
    assert prices == sorted(prices), "a higher tier must not be cheaper per output token"


def test_malformed_policy_fails_closed(tmp_path):
    raw = json.loads(DEFAULT_POLICY_PATH.read_text())
    raw["task_classes"]["implement"]["model"] = "gpt"
    bad = tmp_path / "p.json"
    bad.write_text(json.dumps(raw))
    with pytest.raises(ModelRoutingPolicyError):
        ClaudeModelPolicy.from_file(bad)
    raw = json.loads(DEFAULT_POLICY_PATH.read_text())
    raw["default_model"] = "nope"
    bad.write_text(json.dumps(raw))
    with pytest.raises(ModelRoutingPolicyError):
        ClaudeModelPolicy.from_file(bad)


# -- classification -----------------------------------------------------------

@pytest.mark.parametrize("goal,expected", [
    ("find which files import memory_controller", "explore"),
    ("summarize the retrieval trace format", "summarize"),
    ("fix the failing test in test_memory_access.py", "implement"),
    ("review this diff for regressions", "review"),
    ("diagnose the root cause of the flaky graph expansion", "design"),
    ("orchestrate an end-to-end rewrite of the whole repository", "frontier"),
])
def test_classify_known_classes(goal, expected):
    tc, hits = classify(POLICY, goal)
    assert tc is not None and tc.name == expected, hits


@pytest.mark.parametrize("goal,expected", [
    ("găsește care fișiere importă memory_controller", "explore"),
    ("gaseste unde e definit controllerul", "explore"),
    ("rezumă formatul retrieval trace", "summarize"),
    ("repară testul care pică în test_memory_access.py", "implement"),
    ("Corectează tot ce trebuie ca să fie bun de utilizat", "implement"),
    ("verifică diff-ul pentru regresii", "review"),
    ("diagnostichează cauza pentru expansiunea instabilă a grafului", "design"),
    ("orchestrează o rescriere cap-coadă a întregului depozit", "frontier"),
])
def test_classify_romanian_prompts(goal, expected):
    tc, hits = classify(POLICY, goal)
    assert tc is not None and tc.name == expected, hits


# Owner phrasings, with and without diacritics. The intended design: a clear change or check request gets its class; a
# plain question or a destructive request that names no task class is NOT guessed cheaper and goes to the policy default.
@pytest.mark.parametrize("goal,expected", [
    ("repară butonul de login", "implement"),
    ("repara butonul de login", "implement"),
    ("fă-mi un site de prezentare", "implement"),
    ("fa-mi un site de prezentare", "implement"),
    ("verifică dacă merge", "review"),
    ("verifica daca merge", "review"),
    ("ce face funcția asta?", "unclassified"),
    ("ce face functia asta?", "unclassified"),
    ("șterge fișierele vechi din temp", "unclassified"),
    ("sterge fisierele vechi din temp", "unclassified"),
])
def test_owner_romanian_phrasings_route_to_the_intended_class(goal, expected):
    d = route(POLICY, goal)
    assert d.task_class == expected, (d.task_class, d.matched_keywords)
    if expected == "unclassified":
        assert d.confidence == "low" and d.model == POLICY.default_model


@pytest.mark.parametrize("goal", ["șterge fișierele vechi din temp", "sterge fisierele vechi din temp"])
def test_destructive_romanian_request_is_high_risk_and_never_cheap(goal):
    d = route(POLICY, goal)
    assert any(r.startswith("risk_detected:high") for r in d.applied_rules) and d.model in ("opus", "fable")


def test_unclassified_goes_to_default_with_low_confidence():
    d = route(POLICY, "zzz qqq")
    assert d.task_class == "unclassified"
    assert d.confidence == "low"
    assert d.model == POLICY.default_model
    assert "unclassified->default" in d.applied_rules


def test_tie_breaks_toward_the_more_capable_model():
    # one keyword from explore (haiku) and one from design (opus): must not land on haiku
    d = route(POLICY, "find the architecture")
    assert d.model == "opus"


# -- rules ----------------------------------------------------------------------

def test_risk_floor_only_raises():
    cheap = route(POLICY, "find which files import X", risk="low")
    assert cheap.model == "haiku"
    raised = route(POLICY, "find which files import X", risk="high")
    assert raised.model == "opus"
    assert any(r.startswith("risk_floor:high") for r in raised.applied_rules)
    top = route(POLICY, "orchestrate the whole repository migration", risk="critical")
    assert top.model == "opus", "critical risk stays on the Opus main session"


def test_a_live_operation_counts_only_where_a_word_starts():
    d = route(POLICY, "fix the authentication bug, reproduction steps attached")
    assert (d.model, d.verifier_model) == ("sonnet", "opus"), "'reproduction' names no product or production"
    assert route(POLICY, "fix the authentication bug, productia e afectata").model == "opus"


def test_fable_is_not_a_main_session_or_generic_subagent_route():
    main = route(POLICY, "orchestrate an end-to-end long-horizon migration")
    assert main.model == "opus"
    assert main.escalate_to is None
    sub = route(POLICY, "orchestrate an end-to-end long-horizon migration", for_subagent=True)
    assert sub.model == "opus"
    assert sub.escalate_to is None
    with pytest.raises(ModelRoutingPolicyError, match="reserved for the read-only fable-consultant"):
        route(POLICY, "orchestrate an end-to-end long-horizon migration", requested_model="fable")


def test_opus_is_the_escalation_ceiling_outside_frontier():
    d = route(POLICY, "diagnose the root cause of the flaky graph expansion")
    assert d.task_class == "design" and d.model == "opus"
    assert d.escalate_to is None, "Fable is not a generic escalation tier"
    raised = route(POLICY, "find which files import X", risk="high")
    assert raised.model == "opus" and raised.escalate_to is None


def test_frontier_stays_on_opus_and_has_no_automatic_fable_escalation():
    goal = "orchestrate an end-to-end long-horizon migration"
    main = route(POLICY, goal)
    assert main.task_class == "frontier" and main.model == "opus" and main.escalate_to is None
    sub = route(POLICY, goal, for_subagent=True)
    assert sub.model == "opus" and sub.escalate_to is None


def test_security_work_gets_an_opus_verifier_never_fable():
    # owner rule 2026-10-16: the implementer of risky code stays on Sonnet, the Opus review is mandatory
    d = route(POLICY, "implement the new token handling in the auth module")
    assert d.model == "sonnet" and d.subagent == "vault-worker" and d.verifier_model == "opus"
    sub = route(POLICY, "implement the new token handling in the auth module", for_subagent=True)
    assert sub.verifier_model == "opus"
    # a review-class task is itself the verification
    r = route(POLICY, "security audit of the token handling")
    assert r.task_class == "review" and r.model == "opus" and r.verifier_model is None


@pytest.mark.parametrize("goal", [
    "update the production credentials and rotate the secret",
    "find and remove the leaked API key from git history",
    "delete the old deploy tokens from the config",
    "rotește secretul de producție și șterge cheia veche",
    "repară autentificarea cu parola de producție",
    "investigate the root cause of the auth token bypass",
    "security audit of the HMAC trust boundary",
])
def test_risky_prompts_never_go_below_opus(goal):
    """Reviewer finding 1 (2026-10-10): risk was never read from the task text."""
    d = route(POLICY, goal)
    assert POLICY.rank(d.model) >= POLICY.rank("opus"), (goal, d.model, d.applied_rules)
    if d.task_class == "review":  # the review is the verification; it runs on vault-reviewer (Opus)
        assert d.verifier_model is None and d.subagent == "vault-reviewer"
    else:
        assert d.verifier_model == "opus"
        assert d.subagent is None, "no cheaper-model subagent for risky work"
    assert d.effort in ("high", "xhigh")
    assert any(r.startswith("risk_detected") for r in d.applied_rules), d.applied_rules


def test_detect_risk_defaults_to_medium_not_low():
    from routing.claude_model_router import detect_risk
    assert detect_risk(POLICY, "summarize the readme")[0] == "medium"
    assert detect_risk(POLICY, "wipe the volume, irreversible")[0] == "critical"
    # 'auth' must not match inside 'author'
    assert detect_risk(POLICY, "list the author of each note")[0] == "medium"


def test_requested_model_respected_unless_below_risk_floor():
    d = route(POLICY, "fix the test", requested_model="haiku")
    assert d.model == "haiku"
    d = route(POLICY, "fix the test", requested_model="haiku", risk="high")
    assert d.model == "sonnet", "risky code: implementer floor is its class model, Opus reviews it"
    assert any("rejected" in r for r in d.applied_rules)
    d = route(POLICY, "rotate the deploy key", requested_model="haiku", risk="high")
    assert d.model == "opus", "a live operation keeps the risk floor"
    with pytest.raises(ModelRoutingPolicyError):
        route(POLICY, "fix the test", requested_model="gpt-5")


# -- cost ---------------------------------------------------------------------

def test_cost_math_matches_rate_card():
    c = estimate_cost(POLICY, "opus", input_tokens=1_000_000, output_tokens=1_000_000)
    assert c.usd == pytest.approx(24.0)
    c = estimate_cost(POLICY, "haiku", cache_read_tokens=1_000_000)
    assert c.usd == pytest.approx(0.01)
    c = estimate_cost(POLICY, "fable", cache_write_tokens=1_000_000, cache_ttl="1h")
    assert c.usd == pytest.approx(16.0)
    with pytest.raises(ValueError):
        estimate_cost(POLICY, "opus", input_tokens=-1)


def test_route_reports_savings_against_fable():
    d = route(POLICY, "find which files import X", input_tokens=100_000, output_tokens=10_000)
    assert d.model == "haiku"
    assert d.cost_on_fable_usd == pytest.approx(1.2)
    assert d.savings_vs_fable_usd == pytest.approx(1.2 - d.estimated_cost_usd)


# -- subagent files agree with the policy -----------------------------------------

def _frontmatter(path: Path) -> dict:
    text = path.read_text(encoding="utf-8")
    m = re.match(r"---\n(.*?)\n---", text, re.S)
    assert m, f"{path} has no frontmatter"
    out = {}
    for line in m.group(1).splitlines():
        k, _, v = line.partition(":")
        out[k.strip()] = v.strip()
    return out


def test_subagent_definitions_match_policy():
    agents_dir = ROOT / ".claude" / "agents"
    seen = set()
    for tc in POLICY.task_classes.values():
        if tc.subagent is None:
            continue
        fm = _frontmatter(agents_dir / f"{tc.subagent}.md")
        assert fm["name"] == tc.subagent
        assert fm["model"] == tc.model, f"{tc.subagent}: policy says {tc.model}, file says {fm['model']}"
        assert fm["effort"] == tc.effort
        assert fm["model"] != "fable"
        seen.add(tc.subagent)
    assert seen == {"Explore", "vault-worker", "vault-reviewer"}


def test_reviewer_and_explorer_are_read_only():
    for name in ("Explore", "vault-reviewer"):
        fm = _frontmatter(ROOT / ".claude" / "agents" / f"{name}.md")
        tools = {t.strip() for t in fm["tools"].split(",")}
        assert not tools & {"Edit", "Write", "NotebookEdit"}, name


# -- usage report --------------------------------------------------------------

def _line(rid, model, usage, typ="assistant"):
    return json.dumps({"type": typ, "requestId": rid, "message": {"model": model, "usage": usage}})


def test_usage_report_dedupes_by_request_id_and_prices(tmp_path):
    u1 = {"input_tokens": 2, "cache_creation_input_tokens": 52653, "cache_read_input_tokens": 44177,
          "output_tokens": 995, "output_tokens_details": {"thinking_tokens": 661},
          "cache_creation": {"ephemeral_1h_input_tokens": 52653, "ephemeral_5m_input_tokens": 0}}
    u2 = {"input_tokens": 10, "cache_creation_input_tokens": 100, "cache_read_input_tokens": 1000,
          "output_tokens": 50}
    t = tmp_path / "s1.jsonl"
    t.write_text("\n".join([
        _line("req_a", "claude-fable-5-1", u1),
        _line("req_a", "claude-fable-5-1", u1),          # duplicate line, same request
        _line("req_b", "claude-haiku-5-5", u2),
        _line("req_c", "claude-haiku-5-5", u2, typ="user"),  # not an assistant turn
        "not json",
        json.dumps({"type": "assistant", "message": {"model": "x"}}),  # no usage
    ]) + "\n")
    agg = aggregate(iter_usage_records([t]))
    assert set(agg) == {"claude-fable-5-1", "claude-haiku-5-5"}
    f = agg["claude-fable-5-1"]
    assert f.requests == 1 and f.output_tokens == 995 and f.thinking_tokens == 661
    assert f.cache_write_1h_tokens == 52653 and f.cache_write_5m_tokens == 0
    h = agg["claude-haiku-5-5"]
    assert h.cache_write_5m_tokens == 100, "legacy field used when cache_creation is absent"
    rep = priced_report(POLICY, agg)
    fable_row = next(r for r in rep["models"] if r["alias"] == "fable_5_1")
    expected = (2 * 10 + 995 * 50 + 44177 * 0.25 + 52653 * 20) / 1e6
    assert fable_row["usd"] == pytest.approx(expected, abs=1e-4)
    assert fable_row["same_tokens_on"]["opus"] < fable_row["usd"]
    assert rep["total_usd"] == pytest.approx(sum(r["usd"] for r in rep["models"]), abs=1e-4)


def test_project_slug_matches_claude_code_layout():
    assert project_slug(Path("/srv/user/AI_Memory_Vault_CODEX_READY")) == "-srv-user-AI-Memory-Vault-CODEX-READY"
    assert project_slug("C:\\Users\\user\\AI_Memory_Vault_CODEX_READY") == "C--Users-user-AI-Memory-Vault-CODEX-READY"  # hygiene: intentional-absolute-path


# -- CLI ----------------------------------------------------------------------

def test_cli_route_json(capsys):
    assert cli_main(["route", "--goal", "fix the failing test", "--json"]) == 0
    out = json.loads(capsys.readouterr().out)
    assert out["model"] == "sonnet" and out["task_class"] == "implement"


def test_cli_report_on_fixture(tmp_path, capsys):
    proj = tmp_path / "proj"
    proj.mkdir()
    folder = tmp_path / "projects" / project_slug(proj)
    folder.mkdir(parents=True)
    (folder / "s.jsonl").write_text(_line("r1", POLICY.models["sonnet"].model_id, {"input_tokens": 100, "output_tokens": 10}) + "\n")
    assert cli_main(["report", "--project-dir", str(proj), "--projects-dir", str(tmp_path / "projects"), "--json"]) == 0
    rep = json.loads(capsys.readouterr().out)
    assert rep["transcripts"] == 1 and rep["models"][0]["alias"] == "sonnet"
    (folder / "s.jsonl").write_text(_line("r1", "claude-sonnet-5-5", {"input_tokens": 1_000_000, "output_tokens": 0}) + "\n")
    assert cli_main(["report", "--project-dir", str(proj), "--projects-dir", str(tmp_path / "projects"), "--json"]) == 0
    former = json.loads(capsys.readouterr().out)["models"][0]  # a version that has left the table keeps its price
    assert former["alias"] == "sonnet_5_5" and former["usd"] == pytest.approx(2.0)
    assert cli_main(["report", "--project-dir", str(tmp_path / "nope"), "--projects-dir", str(tmp_path / "projects")]) == 1


def test_usage_report_preserves_historical_fable_51_rates_and_current_fable_52_rates():
    usage = aggregate([
        {"session": "s1", "request_id": "r51", "model": "claude-fable-5-1",
         "usage": {"input_tokens": 1_000_000, "output_tokens": 1_000_000}},
        {"session": "s1", "request_id": "r52", "model": "claude-fable-5-2",
         "usage": {"input_tokens": 1_000_000, "output_tokens": 1_000_000}},
    ])
    rows = {row["model_id"]: row for row in priced_report(POLICY, usage)["models"]}
    assert rows["claude-fable-5-1"]["alias"] == "fable_5_1"
    assert rows["claude-fable-5-1"]["usd"] == pytest.approx(60.0)
    assert rows["claude-fable-5-2"]["alias"] == "fable"
    assert rows["claude-fable-5-2"]["usd"] == pytest.approx(48.0)


@pytest.mark.parametrize("goal,task_class,model", [
    ("fa-mi un review la PR", "review", "opus"),
    ("fă-mi un rezumat al documentului", "summarize", "haiku"),
    ("fă-mi o recenzie a codului", "unclassified", "opus"),
    ("fă-mi o aplicație de notițe", "implement", None),
    ("fa-mi un joc de snake", "implement", None),
])
def test_bare_fa_mi_no_longer_forces_implement(goal, task_class, model):
    d = route(POLICY, goal)
    assert d.task_class == task_class, (d.task_class, d.matched_keywords)
    if model:
        assert d.model == model


@pytest.mark.parametrize("encoding", ["cp1252", "cp852"])
def test_the_command_line_answers_on_a_windows_console(encoding):
    """The matched words can hold letters that the console's code page lacks."""
    p = subprocess.run([sys.executable, "-m", "routing.claude_model_cli", "route", "--goal", "sterge fisierele vechi, fa deploy in productie"],
                       cwd=ROOT / "03_IMPLEMENTATION" / "packages", env={**os.environ, "PYTHONIOENCODING": encoding},
                       capture_output=True, timeout=60)
    assert p.returncode == 0, p.stderr.decode("utf-8", "replace")
    assert "\u0219terge" in p.stdout.decode("utf-8")
