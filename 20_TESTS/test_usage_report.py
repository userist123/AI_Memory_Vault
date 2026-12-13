"""Tests for 30_SCRIPTS/skills/usage_report.py. Synthetic transcripts in tmp dirs only."""
from __future__ import annotations

import datetime as dt
import importlib.util
import json
import subprocess
import sys
from pathlib import Path

REPO = Path(__file__).resolve().parents[1]
SCRIPT = REPO / "30_SCRIPTS" / "skills" / "usage_report.py"
spec = importlib.util.spec_from_file_location("usage_report", SCRIPT)
ur = importlib.util.module_from_spec(spec)
sys.modules["usage_report"] = ur
spec.loader.exec_module(ur)

TODAY = dt.date(2026, 12, 13)
SECRET = "SECRET-sk-live-9f8e7d6c5b4a"


def _tu(day, name, inp, extra_text=None):
    content = [{"type": "tool_use", "id": "t1", "name": name, "input": inp}]
    if extra_text:
        content.insert(0, {"type": "text", "text": extra_text})
    return json.dumps({"type": "assistant", "timestamp": day.isoformat() + "T10:00:00Z",
                       "message": {"role": "assistant", "content": content}})


def _home(tmp_path):
    home = tmp_path / "home"
    proj = home / ".claude" / "projects" / "p1"
    proj.mkdir(parents=True)
    d = lambda n: TODAY - dt.timedelta(days=n)
    lines = [
        json.dumps({"type": "user", "timestamp": d(1).isoformat() + "T09:00:00Z",
                    "message": {"role": "user", "content": "please use " + SECRET}}),
        _tu(d(1), "Skill", {"skill": "alpha", "args": SECRET}, extra_text=SECRET),
        _tu(d(2), "Skill", {"skill": "alpha"}),
        _tu(d(20), "Skill", {"skill": "beta"}),
        _tu(d(60), "Skill", {"skill": "gamma"}),
        _tu(d(200), "Skill", {"skill": "ancient"}),
        _tu(d(3), "Agent", {"subagent_type": "Explore", "prompt": SECRET}),
        _tu(d(3), "mcp__claude_ai_Figma__get_design_context", {"fileKey": SECRET}),
        _tu(d(4), "Bash", {"command": "echo " + SECRET}),
        "{not json " + SECRET,
        "",
        _tu(d(1), "Skill", {"skill": SECRET + " with weird $$ chars\n"}),
    ]
    (proj / "a.jsonl").write_text("\n".join(lines) + "\n", encoding="utf-8")
    sk = home / ".claude" / "skills"
    for n in ("alpha", "beta", "gamma", "delta"):
        (sk / n).mkdir(parents=True)
        (sk / n / "SKILL.md").write_text("---\nname: %s\ndescription: x\n---\nbody\n" % n, encoding="utf-8")
    (home / ".claude.json").write_text(json.dumps({
        "mcpServers": {"fetch": {"command": "x", "env": {"TOKEN": SECRET}}},
        "projects": {"C:/x": {"mcpServers": {"claude.ai Figma": {"headers": {"Authorization": SECRET}}}}},
    }), encoding="utf-8")
    return home


def test_counts_windows_and_last_used(tmp_path):
    rep = ur.build(_home(tmp_path), TODAY)
    skills = {r["name"]: r for r in rep["usage"]["skill"]}
    assert skills["alpha"]["count_7"] == 2 and skills["alpha"]["last_used"] == "2026-12-12"
    assert skills["beta"]["count_7"] == 0 and skills["beta"]["count_30"] == 1
    assert skills["gamma"]["count_30"] == 0 and skills["gamma"]["count_90"] == 1
    assert "ancient" not in skills
    assert rep["usage"]["agent"][0]["name"] == "Explore"
    assert rep["usage"]["mcp_server"][0]["name"] == "claude_ai_Figma"


def test_unused_candidates_and_mcp_names(tmp_path):
    rep = ur.build(_home(tmp_path), TODAY)
    assert rep["not_used_30_days"]["skills"]["claude"] == ["delta", "gamma"]
    assert rep["configured_mcp_servers"] == ["claude.ai Figma", "fetch"]
    assert rep["not_used_30_days"]["mcp_servers"] == ["fetch"]


def test_privacy_secret_never_in_output(tmp_path):
    home = _home(tmp_path)
    out = tmp_path / "out"
    assert ur.main(["--home", str(home), "--out", str(out), "--today", TODAY.isoformat()]) == 0
    files = sorted(out.iterdir())
    assert len(files) == 3
    for f in files:
        assert SECRET not in f.read_text(encoding="utf-8")


def test_deterministic_output(tmp_path):
    home = _home(tmp_path)
    a, b = tmp_path / "a", tmp_path / "b"
    ur.main(["--home", str(home), "--out", str(a), "--today", TODAY.isoformat()])
    ur.main(["--home", str(home), "--out", str(b), "--today", TODAY.isoformat()])
    for n in ("usage-2026-12-13.json", "report.md"):
        assert (a / n).read_bytes() == (b / n).read_bytes()


def test_retention_only_own_files(tmp_path):
    home = _home(tmp_path)
    out = tmp_path / "out"
    out.mkdir()
    old = (TODAY - dt.timedelta(days=91)).isoformat()
    keep = (TODAY - dt.timedelta(days=89)).isoformat()
    for n in ("usage-%s.json" % old, "report-%s.md" % old, "usage-%s.json" % keep, "other-%s.json" % old, "notes.txt"):
        (out / n).write_text("x", encoding="utf-8")
    ur.main(["--home", str(home), "--out", str(out), "--today", TODAY.isoformat()])
    names = {p.name for p in out.iterdir()}
    assert "usage-%s.json" % old not in names and "report-%s.md" % old not in names
    assert {"usage-%s.json" % keep, "other-%s.json" % old, "notes.txt"} <= names


def test_codex_sessions_best_effort_and_missing_dirs(tmp_path):
    home = tmp_path / "h"
    sess = home / ".codex" / "sessions" / "2026"
    sess.mkdir(parents=True)
    (sess / "r.jsonl").write_text(json.dumps({"timestamp": "2026-12-10T00:00:00Z", "type": "response_item",
        "payload": {"type": "function_call", "name": "shell", "arguments": SECRET}}) + "\n", encoding="utf-8")
    rep = ur.build(home, TODAY)
    assert rep["usage"]["tool"][0]["name"] == "shell"
    assert rep["configured_mcp_servers"] == [] and rep["usage"]["skill"] == []
    assert SECRET not in json.dumps(rep)


def test_cli_runs_isolated(tmp_path):
    home = _home(tmp_path)
    out = tmp_path / "o"
    r = subprocess.run([sys.executable, "-I", str(SCRIPT), "--home", str(home), "--out", str(out),
                        "--today", TODAY.isoformat()], capture_output=True, text=True)
    assert r.returncode == 0, r.stderr
    assert (out / "report.md").is_file()
