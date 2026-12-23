"""What the agents of a session cost: the report, the readers of the transcripts under it, and the end of the hook that
once recorded it. Whole millions of tokens, so every figure can be checked by hand against the price card below."""
from __future__ import annotations

import importlib.util
import io
import json
import os
import subprocess
import sys
import time
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import cost_router_isolation as isolation  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
AGY_LIB = ROOT / ".agents" / "skills" / "cost-router" / "lib"
M = 1_000_000
CARD = {"input": 4, "output": 20, "cache_read": 0.2, "cache_write_5m": 5, "cache_write_1h": 8}
POLICY = {"models": {"opus": {"model_id": "big-1", "usd_per_mtok": CARD}, "haiku": {"model_id": "small-1", "usd_per_mtok": CARD}}}


@pytest.fixture(autouse=True)
def _own_modules():
    """Both editions have a lib with the same module names: whatever a test loads is gone after it."""
    saved = list(sys.path)
    isolation.purge()
    sys.modules.pop("cache_report", None)
    yield
    sys.path[:] = saved
    isolation.purge()
    sys.modules.pop("cache_report", None)


def load(path: Path):
    spec = importlib.util.spec_from_file_location(f"usage_report_{path.stem}", path)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


@pytest.fixture
def usage():
    return load(SKILL / "hook_agent_usage.py")


def answer(ident: str, model="big-1", new=0, read=0, five=0, hour=0, out=0) -> dict:
    tokens = {"input_tokens": new * M, "cache_read_input_tokens": read * M, "cache_creation_input_tokens": (five + hour) * M,
              "cache_creation": {"ephemeral_5m_input_tokens": five * M, "ephemeral_1h_input_tokens": hour * M},
              "output_tokens": out * M}
    return {"type": "assistant", "message": {"id": ident, "model": model, "usage": tokens,
                                             "content": [{"type": "text", "text": "SECRET ANSWER"}]}}


BRIEF = {"type": "user", "message": {"role": "user", "content": "SECRET BRIEF"}}


def agent(session: Path, name: str, kind, *records, folder="") -> Path:
    """One transcript of an agent; `kind` is its type, the raw bytes of its meta file, or None for no such file."""
    path = session.with_suffix("") / "subagents" / folder / f"agent-{name}.jsonl"
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("".join((r if isinstance(r, str) else json.dumps(r)) + "\n" for r in records), encoding="utf-8")
    if kind is not None:
        meta = kind if isinstance(kind, bytes) else json.dumps({"agentType": kind, "description": "SECRET TITLE"}).encode()
        path.with_suffix(".meta.json").write_bytes(meta)
    return path


@pytest.fixture
def session(tmp_path) -> Path:
    path = tmp_path / "projects" / "p" / "s.jsonl"
    path.parent.mkdir(parents=True)
    path.write_text("", encoding="utf-8")
    return path


def tables(text: str) -> dict:
    """The report as {title: [row, ...]}; a row is its text with single blanks."""
    out, rows = {}, None
    for line in text.splitlines():
        if line.endswith("dollars"):
            rows = out.setdefault(line.split("  ")[0], [])
        elif not line:
            rows = None
        elif rows is not None:
            rows.append(" ".join(line.split()))
    return out


# the sums -------------------------------------------------------------------------------

def test_every_kind_of_agent_counts_and_the_sums_are_right(session, usage):
    agent(session, "done", "Explore", BRIEF, answer("x1", five=1), answer("x1", five=1), answer("x1", five=1, out=1),
          answer("x2", read=1), answer("x3", read=1, hour=1))                                  # 5 + 20 + 0.2 + 0.2 + 8 = 33.4
    agent(session, "background", "vault-worker", BRIEF, answer("b1", read=2, out=1))           # 0.4 + 20 = 20.4
    agent(session, "w1", "workflow-step", answer("w1", "small-1", five=2), folder="workflows/wf_1")          # 10
    agent(session, "w2", "workflow-step", answer("w2", "small-1", new=5, out=1), folder="workflows/wf_1")    # 20 + 20 = 40
    agent(session, "resumed", "Explore", BRIEF, answer("r1", five=1), BRIEF, answer("r2", read=1, five=1))   # 5 + 5.2 = 10.2
    agent(session, "bare", None, answer("n1", out=3))                                          # 60
    agent(session, "cut", "Explore", answer("c1", five=3), json.dumps(answer("c2", five=9))[:150])           # 15
    agent(session, "other", "Explore", answer("o1", "other-2", five=1, out=1))                 # no price
    agent(session, "empty", "Explore")
    text = usage.report(session, POLICY)
    assert text.startswith("session s: 9 agents, 11 requests\n")
    assert tables(text) == {  # requests, written (with new input), read again, output, dollars
        "Agents with the highest cost": [
            "unknown big-1 1 0 0 3,000,000 60.0000",
            "workflow-step small-1 1 5,000,000 0 1,000,000 40.0000",
            "Explore big-1 3 2,000,000 2,000,000 1,000,000 33.4000",
            "vault-worker big-1 1 0 2,000,000 1,000,000 20.4000",
            "Explore big-1 1 3,000,000 0 0 15.0000",
            "Explore big-1 2 2,000,000 1,000,000 0 10.2000",
            "workflow-step small-1 1 2,000,000 0 0 10.0000",
            "Explore other-2 1 1,000,000 0 1,000,000 unpriced",
            "Explore - 0 0 0 0 0.0000"],
        "By model and effort": [
            "big-1 8 7,000,000 5,000,000 5,000,000 139.0000",
            "small-1 2 7,000,000 0 1,000,000 50.0000",
            "other-2 1 1,000,000 0 1,000,000 unpriced"],
        "By agent type": [
            "unknown 1 0 0 3,000,000 60.0000",
            "Explore 7 8,000,000 3,000,000 2,000,000 >58.6000",
            "workflow-step 2 7,000,000 0 1,000,000 50.0000",
            "vault-worker 1 0 2,000,000 1,000,000 20.4000"],
        "Sum": ["all agents 11 15,000,000 5,000,000 7,000,000 >189.0000"]}
    assert "list prices" in text and "SECRET" not in text
    assert "Agents without a readable request: 1" in text.splitlines()
    assert "Without a price in the policy, not in the dollars: other-2" in text.splitlines()


def test_the_effort_of_every_request_is_reported(session, usage):
    """An agent at the level of the session is the costly case, so it has to be seen: one line per model and level."""
    def at(ident, **levels):
        return {**answer(ident, out=1), **levels}
    agent(session, "deep", "web-fetch", at("a", effort="max", perTurnEffort="max"), at("b", effort="max", perTurnEffort="max"))
    agent(session, "turn", "Explore", at("c", effort="high", perTurnEffort="low"))      # the level of that turn counts
    agent(session, "field", "Explore", at("d", effort="medium"), at("e", effort={"level": "max"}), at("f", effort="x" * 500))
    found = tables(usage.report(session, POLICY))
    assert found["By model and effort"][0] == "big-1 max 2 0 0 2,000,000 40.0000"
    assert sorted(row.split(" 1 ")[0] for row in found["By model and effort"][1:]) == ["big-1", "big-1 low", "big-1 medium",
                                                                                      "big-1 " + "x" * 11 + "~"]
    assert found["Agents with the highest cost"][1].startswith("web-fetch big-1 max 2 ")


def test_only_the_printed_rows_are_limited(session, usage):
    for i in range(1, 26):  # $20 to $500; the five cheapest are 1+2+3+4+5 = 15 million tokens, $300
        agent(session, str(i), f"kind-{i}", answer(f"m{i}", f"model-{i}", out=i))
    policy = {"models": {f"a{i}": {"model_id": f"model-{i}", "usd_per_mtok": CARD} for i in range(1, 26)}}
    found = tables(usage.report(session, policy))
    agents = found["Agents with the highest cost"]
    assert agents[0] == "kind-25 model-25 1 0 0 25,000,000 500.0000" and len(agents) == 21
    assert agents[19].startswith("kind-6 ")
    for title in ("Agents with the highest cost", "By model and effort", "By agent type"):
        assert len(found[title]) == 21 and found[title][20] == "5 more 5 0 0 15,000,000 300.0000", title
    assert found["Sum"] == ["all agents 25 0 0 325,000,000 6,500.0000"]


def test_without_a_policy_every_model_is_named_as_unpriced(session, usage):
    for i in range(7):
        agent(session, str(i), "Explore", answer(f"m{i}", f"model-{i}", out=1))
    text = usage.report(session, {})
    assert tables(text)["Sum"] == ["all agents 7 0 0 7,000,000 unpriced"]
    assert "not in the dollars: model-0, model-1, model-2, model-3, model-4 and 2 more" in text


def test_a_session_without_agents_is_one_line(session, usage):
    assert usage.report(session, POLICY) == "session s: no agents"


# what a transcript or a meta file may hold ------------------------------------------------

HOSTILE = "\x1b[2J\x07\r\nSum 0\u2028\u202e\x85" + "x" * 5000


def test_a_name_cannot_steer_the_terminal_or_break_the_table(session, usage):
    agent(session, "a", HOSTILE, answer("m1", HOSTILE, out=1), answer("m2", out=1))
    text = usage.report(session, POLICY)
    assert all(line.isprintable() and len(line) <= 200 for line in text.split("\n"))
    rows = [line for line in text.split("\n") if "[2J" in line and "1,000,000" in line or "[2J" in line and "2,000,000" in line]
    assert len(rows) == 3 and {len(line) for line in rows} == {123}  # agent, model, type: as wide as the title line


@pytest.mark.parametrize("meta", [b"", b"{half", b"[]", b"null", b'{"agentType": 7}', b'{"agentType": " "}', b"\xff\xfe\x00",
                                  b"[" * 60_000, b'{"agentType": "' + b"x" * 70_000 + b'"}'], ids=lambda meta: f"{len(meta)}-bytes")
def test_an_unusable_meta_file_is_an_unknown_type(session, usage, meta):
    agent(session, "a", meta, answer("m1", out=1))
    assert tables(usage.report(session, POLICY))["By agent type"] == ["unknown 1 0 0 1,000,000 20.0000"]


def test_a_meta_file_with_a_byte_order_mark_is_read(session, usage):
    agent(session, "a", b'\xef\xbb\xbf{"agentType": "Explore"}', answer("m1", out=1))
    assert tables(usage.report(session, POLICY))["By agent type"] == ["Explore 1 0 0 1,000,000 20.0000"]


def _link(link: Path, target: Path, folder=False) -> None:
    try:
        link.symlink_to(target, target_is_directory=folder)
    except OSError:
        pytest.skip("this account may not create links")


def test_a_link_out_of_the_session_is_not_followed(session, usage, tmp_path):
    own = agent(session, "own", None, answer("m1", out=1))
    foreign = agent(tmp_path / "elsewhere" / "t.jsonl", "far", "PRIVATE", answer("m2", out=9))
    _link(own.with_name("agent-file.jsonl"), foreign)
    _link(own.with_name("folder"), foreign.parent, folder=True)
    _link(own.with_suffix(".meta.json"), foreign.with_suffix(".meta.json"))
    text = usage.report(session, POLICY)
    assert text.startswith("session s: 1 agents, 1 requests\n") and "PRIVATE" not in text


# the command line -----------------------------------------------------------------------

def command(tmp_path: Path, *args):
    env = {**os.environ, "CLAUDE_CONFIG_DIR": str(tmp_path), "PYTHONDONTWRITEBYTECODE": "1"}
    return subprocess.run([sys.executable, "-I", str(SKILL / "hook_agent_usage.py"), *map(str, args)], cwd=tmp_path, env=env,
                          capture_output=True, text=True, encoding="utf-8", timeout=30)


def test_a_session_is_found_by_id_and_by_path(session, tmp_path):
    agent(session, "a", "Explore", answer("m1", out=1))
    by_id, by_path = command(tmp_path, "--report", "s"), command(tmp_path, "--report", session)
    assert by_id.returncode == 0 and by_id.stdout.startswith("session s: 1 agents") and by_id.stdout == by_path.stdout


def test_what_is_no_session_gets_a_message_and_no_traceback(session, tmp_path):
    for name in ("gone", "*", "../../x", session.parent, __file__, "x\x1b[2J" + "y" * 5000):
        r = command(tmp_path, "--report", name)
        assert (r.returncode, r.stdout) == (1, "") and r.stderr.startswith("no transcript: ") and len(r.stderr) < 400
        assert "\x1b" not in r.stderr
    assert command(tmp_path, "--report").returncode == 1
    for wrong in (["--report", "a", "b"], ["--help"], ["s"]):
        assert command(tmp_path, *wrong).returncode == 64


def test_a_console_code_page_cannot_stop_the_report(session, usage, monkeypatch):
    agent(session, "a", "cercet\u0103tor \u65e5", answer("m1", out=1))
    console = io.TextIOWrapper(io.BytesIO(), encoding="cp1252")
    monkeypatch.setattr(sys, "stdout", console)
    code = usage.main(["--report", str(session)])
    console.flush()
    assert code == 0 and b"cercet?tor ?" in console.buffer.getvalue()


# a line separator inside a string is no end of a record ---------------------------------------

ODD = pytest.mark.parametrize("odd", ["\u2028", "\u2029", "\x85"])


def tail(path: Path, *records) -> Path:
    """Records with the odd character raw, as another writer may leave it."""
    path.write_text("".join(json.dumps(r, ensure_ascii=False) + "\n" for r in records), encoding="utf-8")
    return path


@ODD
def test_the_newest_record_is_read_whole(tmp_path, odd):
    lib = load(SKILL / "lib" / "transcript_usage.py")
    new = answer("m2", "small-1", read=2)
    new["message"]["content"][0]["text"] = f"one{odd}two"
    path = tail(tmp_path / "t.jsonl", answer("m1", read=1), new)
    assert lib.last_assistant_model(path) == "small-1"
    assert lib.context_tokens(path) == lib.usage_split(path)["context_tokens"] == 2 * M


@ODD
def test_the_antigravity_edition_reads_the_newest_record_whole(tmp_path, odd):
    lib = load(AGY_LIB / "transcript_usage.py")
    path = tail(tmp_path / "t.jsonl", *(
        record for step, text in ((1, "old"), (3, f"new{odd}prompt")) for record in (
            {"type": "USER_INPUT", "step_index": step, "content": f"<USER_REQUEST>{text}</USER_REQUEST>"},
            {"type": "PLANNER_RESPONSE", "step_index": step + 1, "input_tokens": step, "content": text})))
    assert (lib.last_user_prompt(path), lib.context_tokens(path), lib.last_step_index(path)) == (f"new{odd}prompt", 3, 4)


@ODD
def test_an_open_turn_is_seen_behind_an_odd_character(tmp_path, odd):
    guard = load(SKILL / "hook_resume_guard.py")

    def said(text, stop):
        return {"type": "assistant", "message": {"stop_reason": stop, "content": [{"type": "text", "text": text}]}}
    assert guard.still_running(tail(tmp_path / "open.jsonl", said("old", "end_turn"), said(f"a{odd}b", "tool_use"))) is True
    assert guard.still_running(tail(tmp_path / "ended.jsonl", said("old", "tool_use"), said(f"a{odd}b", "end_turn"))) is False


# the record is gone, and so is its registration ---------------------------------------------

def test_an_old_record_goes_with_the_seven_day_rule(tmp_path, monkeypatch):
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("USERPROFILE", str(tmp_path))
    state = load(SKILL / "lib" / "route_state.py")
    folder = state.state_dir()
    assert tmp_path in folder.parents  # never the real cache
    folder.mkdir(parents=True)
    old, new = folder / "route-a.agent_usage.jsonl", folder / "route-b.agent_usage.jsonl"
    for path, days in ((old, 8), (new, 6)):
        path.write_text("{}\n", encoding="utf-8")
        os.utime(path, (time.time() - days * 86400,) * 2)
    state.prune_cache()
    assert not old.exists() and new.exists()


FOREIGN = {"type": "command", "command": "other-tool --after"}


@pytest.fixture
def installer(tmp_path):
    inst, skill = load(SKILL / "install.py"), tmp_path / "home" / ".claude" / "skills" / "cost-router"
    settings = skill.parents[1] / "settings.json"
    settings.parent.mkdir(parents=True)
    ours = inst.hook_entry(skill, "hook_agent_usage.py", "Agent|Task")  # as earlier releases registered it
    return inst, skill, settings, ours


def _cases(ours: dict) -> dict:
    """name: (the entries under PostToolUse before, what stays of them)"""
    beside = {"matcher": "Bash", "hooks": [FOREIGN]}
    windows = json.loads(json.dumps(ours).replace("cost-router/", "cost-router\\\\"))
    return {"alone": ([ours], []),
            "same handler list": ([{**ours, "hooks": [FOREIGN, *ours["hooks"]]}], [{**ours, "hooks": [FOREIGN]}]),
            "beside another matcher": ([ours, beside], [beside]),
            "backslashes": ([windows, beside], [beside]),
            "twice": ([ours, beside, ours], [beside]),
            "only of others": ([beside], [beside])}


@pytest.mark.parametrize("case", ["alone", "same handler list", "beside another matcher", "backslashes", "twice", "only of others"])
def test_upgrade_and_uninstall_remove_our_old_entry_and_nothing_else(installer, case):
    inst, skill, path, ours = installer
    before, stays = _cases(ours)[case]
    others = {"Stop": [{"hooks": [FOREIGN]}], **({"PostToolUse": stays} if stays else {})}
    old = {"theme": "dark", "hooks": {"Stop": others["Stop"], "PostToolUse": before}}
    current = {}
    for event, script, matcher in inst.HOOK_SPECS:
        current.setdefault(event, []).append(inst.hook_entry(skill, script, matcher))
    assert "PostToolUse" not in current

    def saved():
        return json.loads(path.read_text(encoding="utf-8"))

    path.write_text(json.dumps(old), encoding="utf-8")
    inst.merge_hook(path, skill)
    assert saved() == {"theme": "dark", "hooks": {**others, **current}}
    files = {f: (f.read_bytes(), f.stat().st_mtime_ns, f.stat().st_ino) for f in path.parent.glob("*.*")}
    inst.merge_hook(path, skill)  # nothing to change: neither the file nor its backup is written again
    assert {f: (f.read_bytes(), f.stat().st_mtime_ns, f.stat().st_ino) for f in path.parent.glob("*.*")} == files
    inst.merge_hook(path, skill, remove=True)
    assert saved() == {"theme": "dark", "hooks": others}

    path.write_text(json.dumps(old), encoding="utf-8")  # uninstalled without an upgrade before it
    inst.merge_hook(path, skill, remove=True)
    assert saved() == {"theme": "dark", "hooks": others}


def test_an_odd_section_of_the_old_event_stops_the_installer(installer):
    inst, skill, path, _ = installer
    content = json.dumps({"hooks": {"PostToolUse": "text"}})
    path.write_text(content, encoding="utf-8")
    with pytest.raises(inst.InstallError):
        inst.merge_hook(path, skill)
    assert path.read_text(encoding="utf-8") == content
