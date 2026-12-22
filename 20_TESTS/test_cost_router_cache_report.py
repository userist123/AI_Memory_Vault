"""lib/cache_report.py: what a session paid for its prompt cache. The transcripts here use whole millions of tokens, so
every dollar figure can be checked by hand against the price card below."""
from __future__ import annotations

import importlib
import json
import os
import subprocess
import sys
from datetime import datetime, timezone
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import cost_router_isolation as isolation  # noqa: E402

LIB = Path(__file__).resolve().parents[1] / ".claude" / "skills" / "cost-router" / "lib"
M = 1_000_000
CARD = {"input": 4, "output": 20, "cache_read": 0.2, "cache_write_5m": 5, "cache_write_1h": 8}
POLICY = {"models": {"opus": {"model_id": "big-1", "usd_per_mtok": CARD}, "haiku": {"model_id": "small-1", "usd_per_mtok": CARD}}}


@pytest.fixture(scope="module")
def rep():
    saved = list(sys.path)
    isolation.purge()
    sys.path.insert(0, str(LIB))
    yield importlib.import_module("cache_report")
    sys.path[:] = saved
    sys.modules.pop("cache_report", None)
    isolation.purge()


def _at(second: float) -> str:
    return datetime.fromtimestamp(1_798_000_000 + second, timezone.utc).strftime("%Y-%m-%dT%H:%M:%S.000Z")


def _given(second: float, result_of: str = "") -> dict:
    block = {"type": "tool_result", "tool_use_id": result_of} if result_of else {"type": "text", "text": "SECRET WORDS"}
    return {"type": "user", "timestamp": _at(second), "message": {"role": "user", "content": [block]}}


def _answer(second: float, ident: str, read=0, five=0, hour=0, out=0, call="", tool="Bash", model="big-1") -> dict:
    block = {"type": "tool_use", "id": call, "name": tool, "input": {}} if call else {"type": "text", "text": "SECRET WORDS"}
    usage = {"input_tokens": 0, "cache_read_input_tokens": read * M, "cache_creation_input_tokens": (five + hour) * M,
             "cache_creation": {"ephemeral_5m_input_tokens": five * M, "ephemeral_1h_input_tokens": hour * M},
             "output_tokens": out * M}
    return {"type": "assistant", "timestamp": _at(second), "message": {"id": ident, "model": model, "usage": usage, "content": [block]}}


def _write(path: Path, *records) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text("".join((r if isinstance(r, str) else json.dumps(r)) + "\n" for r in records), encoding="utf-8")
    return path


MAIN = [_given(0), _answer(5, "m1", hour=10, out=1), _answer(6, "m1", hour=10, out=1, call="t1"),  # one request, two pieces
        "{half a line", {"type": "attachment", "timestamp": _at(20)}, _given(400, "t1"), _answer(410, "m2", read=10, hour=1),  # 400 s: an hour's cache lives
        _given(5000), _answer(5010, "m3", hour=12)]  # 4,600 s: it has ended
SWITCHED = [_given(0), _answer(5, "s1", hour=1), _given(600), _answer(610, "s2", hour=1)]  # ten minutes: an hour's cache was alive
AGENT = [_given(0), _answer(5, "a1", read=2, five=3, call="t1"), _given(320, "t1"), _answer(330, "a2", five=5)]
OF_A_WORKFLOW = [_given(0), _answer(5, "b1", read=2, five=1), _given(9), _answer(15, "b2", five=4),  # lost without a wait
                 _given(20), _answer(25, "b3", five=1),                    # no loss: the context was compacted
                 _given(30), _answer(35, "b4", five=1, model="small-1")]   # no loss: another model
EXPECTED = """\
main session         3 requests  $ 206.00  written 89%  output 10%  read again 1%
2 subagents          6 requests  $  75.80  written 99%  output 0%  read again 1%

Written a second time because the cache had ended during a wait (for which tool; its approval counts too):
main session        1 times  $  85.80  a person or a notice 1
subagents           1 times  $  24.00  Bash 1
cache still good    1 times  $  14.40  (tools, model or settings had changed)

A subagent starts with 2,000,000 tokens written and 2,000,000 read (median).

With `promptCacheTtl` "5m" the main session would have cost $185.00 instead of $206.00 (2 waits of more than five minutes)."""


def test_the_report_adds_up(tmp_path, rep):
    session = _write(tmp_path / "s.jsonl", *MAIN)
    _write(tmp_path / "s" / "subagents" / "agent-a.jsonl", *AGENT)
    _write(tmp_path / "s" / "subagents" / "workflows" / "wf_1" / "agent-b.jsonl", *OF_A_WORKFLOW)
    assert rep.report(session, POLICY) == EXPECTED


def test_an_hour_cache_does_not_end_after_ten_minutes(tmp_path, rep):
    text = rep.report(_write(tmp_path / "s.jsonl", *SWITCHED), POLICY)
    assert "main session        0 times  $   0.00" in text and "cache still good    1 times  $   7.80" in text


def test_a_model_without_a_price_is_named_and_not_guessed(tmp_path, rep):
    text = rep.report(_write(tmp_path / "s.jsonl", _given(0), _answer(5, "m1", five=1, model="other-2")), POLICY)
    assert "counted as nothing: other-2" in text and "$   0.00" in text


def test_records_of_an_unexpected_shape_are_skipped(tmp_path, rep):
    odd = [[], {"type": "user", "message": "text"}, {"type": "assistant", "message": {"id": "x", "usage": None}}, {"type": "attachment"},
           {"type": "user", "timestamp": 7, "message": {"content": [7, {"type": "tool_result", "tool_use_id": "gone"}]}},
           {**_answer(1, "s"), "message": {"id": "s", "model": "<synthetic>", "usage": {}}}, "null", "[" * 100_000]
    one = _answer(1, "x", five=1, call="c")
    odd += [{**one, "message": {**one["message"], **change}} for change in (
        {"id": ["x"]}, {"usage": 7}, {"usage": {"input_tokens": "many"}}, {"usage": {"output_tokens": [1]}},
        {"usage": {"cache_creation": "x", "input_tokens": 1}}, {"usage": {"input_tokens": float("nan")}},
        {"usage": {"input_tokens": float("inf")}}, {"usage": {"input_tokens": -5}}, {"usage": {"output_tokens": 10**30}}, {"content": [{"type": "tool_use", "id": [1]}]})]
    odd.append({"type": "user", "timestamp": _at(1), "message": {"content": [{"type": "tool_result", "tool_use_id": {}}]}})
    rows = rep.requests(_write(tmp_path / "s.jsonl", *odd, *MAIN))
    assert [row["context"] for row in rows] == [10 * M, 11 * M, 12 * M]


def test_the_command_line(tmp_path):
    def run(*args, cwd=tmp_path):
        env = {**os.environ, "CLAUDE_CONFIG_DIR": str(tmp_path / "config"), "PYTHONDONTWRITEBYTECODE": "1"}
        return subprocess.run([sys.executable, "-I", str(LIB / "cache_report.py"), *map(str, args)], cwd=cwd, env=env,
                              capture_output=True, text=True, encoding="utf-8", timeout=30)
    work = tmp_path / "My_Work"
    work.mkdir()
    assert run().returncode == 1 and run("--help").returncode == 64 and run("a", "b").returncode == 64
    folder = tmp_path / "config" / "projects" / "".join(c if c.isascii() and c.isalnum() else "-" for c in str(work))
    os.utime(_write(folder / "old.jsonl", _given(0)), (1, 1))
    _write(folder / "new.jsonl", *MAIN)
    out = run(cwd=work)
    assert out.returncode == 0 and "    3 requests" in out.stdout and "SECRET" not in out.stdout
    assert run(folder / "new.jsonl").stdout == out.stdout == run("new").stdout  # by path, and by id from another folder
    for no_session in ("gone", "*", "../../x", folder, __file__):
        refused = run(no_session)
        assert refused.returncode == 1 and refused.stdout == "" and refused.stderr.startswith("no transcript: ")
