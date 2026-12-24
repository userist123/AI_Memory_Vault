"""The `vault_route` tool of the vault-memory MCP server, over a real stdio connection.

A subprocess runs memory_mcp_server.py exactly as a client configuration starts it; nothing is mocked.
The lists of privacy wordings call the same router function in process, one goal per case.
The tool gives advice: it returns no vault content, stores nothing but a hash of the goal, and works
without the memory secret. The tests run with mcp 1.x and 2.x, whose client objects differ in spelling.
"""
from __future__ import annotations

import asyncio
import json
import os
import subprocess
import sys
from pathlib import Path

import pytest
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

REPO = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(REPO / "03_IMPLEMENTATION" / "packages"))
SERVER = REPO / "03_IMPLEMENTATION" / "packages" / "interfaces" / "memory_mcp_server.py"

from interfaces import vault_runtime  # noqa: E402
from routing.unified_route import asks_for_local_only, render_line, unified_route  # noqa: E402

GOAL = "implement a parser for the export file, with tests"


def _either(result, old: str, new: str):
    """A client field by its mcp 1.x or 2.x name."""
    return getattr(result, old) if hasattr(result, old) else getattr(result, new)


def _failed(result) -> bool:
    return bool(_either(result, "isError", "is_error"))


def _answer(result) -> dict:
    assert not _failed(result), result.content
    data = _either(result, "structuredContent", "structured_content") or {}
    return data.get("result", data)


@pytest.fixture
def server(tmp_path):
    """run(principal, calls) -> (tool list, results): one server process, no memory secret, own state directory."""
    env = {k: v for k, v in os.environ.items() if k != vault_runtime.SECRET_ENV}
    env.update({vault_runtime.HOME_ENV: str(tmp_path / "state"), "VAULT_ACCESS_WARM": "0", "PYTHONIOENCODING": "utf-8"})

    def run(principal, *calls, together=False):
        params = StdioServerParameters(command=sys.executable, args=[str(SERVER), "--principal", principal],
                                       env=env, cwd=str(REPO))

        async def go():
            with (tmp_path / "stderr.txt").open("w", encoding="utf-8") as err:
                async with stdio_client(params, errlog=err) as (read, write):
                    async with ClientSession(read, write) as session:
                        await session.initialize()
                        tools = (await session.list_tools()).tools
                        pending = [session.call_tool("vault_route", c) for c in calls]
                        if together:
                            return tools, list(await asyncio.gather(*pending))
                        return tools, [await p for p in pending]
        return asyncio.run(asyncio.wait_for(go(), 120))
    run.state = tmp_path / "state"
    run.stderr = tmp_path / "stderr.txt"
    return run


def test_the_tool_is_listed_and_takes_only_a_goal_and_a_privacy_flag(server):
    tools, _ = server("cloud_cli.codex")
    tool = {t.name: t for t in tools}["vault_route"]
    schema = _either(tool, "inputSchema", "input_schema")
    assert set(schema["properties"]) == {"goal", "local_only"} and schema["required"] == ["goal"]


@pytest.mark.parametrize("principal,runtime", [
    ("cloud_cli.claude_code", "claude_code"), ("cloud_cli.codex", "codex"),
    ("cloud_cli.gemini_cli", "gemini_cli"), ("cloud_cli.antigravity", "antigravity"),
    ("cloud_cli.no_such_client", "unknown"),
])
def test_the_runtime_comes_from_the_principal_and_the_answer_is_the_routers(server, principal, runtime):
    _, (result,) = server(principal, {"goal": GOAL})
    answer = _answer(result)
    assert answer["line"].startswith("vault-route: class=implement")
    assert {k: v for k, v in answer.items() if k != "line"} == unified_route(GOAL, runtime=runtime)


def test_a_principal_the_server_refuses_gets_no_route_either(server):
    _, (result,) = server("owner", {"goal": GOAL})
    assert _failed(result)
    assert "cannot be asserted through mcp" in json.dumps([c.model_dump() for c in result.content])


def test_the_goal_is_not_logged_or_returned(server):
    goal = "implement the zzcanary parser"
    _, (result,) = server("cloud_cli.codex", {"goal": goal})
    assert "zzcanary" not in json.dumps(_answer(result))
    row = vault_runtime.read_usage_log(server.state / "usage.jsonl")[-1]
    assert (row["tool"], row["outcome"], row["n_results"], row["ids"]) == ("vault_route", "ok", 0, [])
    assert row["query_sha256"] == vault_runtime.query_digest(goal)
    written = [p for p in server.state.rglob("*") if p.is_file()] + [server.stderr]
    assert not [p.name for p in written if b"zzcanary" in p.read_bytes()]


def test_a_huge_or_empty_goal_is_an_error_answer_and_the_server_goes_on(server):
    _, results = server("cloud_cli.codex", {"goal": "a" * (1024 * 1024)}, {"goal": " \n\t"}, {"goal": GOAL})
    huge, empty, normal = map(_answer, results)
    assert (huge["status"], huge["reason"]) == ("error", "goal_too_long")
    assert (empty["status"], empty["reason"]) == ("error", "goal_empty")
    assert normal["status"] == "ok"
    assert [r["outcome"] for r in vault_runtime.read_usage_log(server.state / "usage.jsonl")] == ["error", "error", "ok"]


@pytest.mark.parametrize("arguments", [
    {"goal": "summarize my notes", "local_only": True},
    {"goal": "local only: summarize my notes"},
    {"goal": "summarize my notes, use only Ollama"},
    {"goal": "rezumă notițele, folosește doar Ollama"},
    {"goal": "rezumă notițele, nu trimite nimic în cloud"},
    {"goal": "rezumă notițele și ține totul local"},
    {"goal": "rezumă notițele, păstrează totul pe acest calculator"},
])
def test_local_work_names_no_cloud_model_or_runtime(server, arguments):
    _, (result,) = server("cloud_cli.codex", arguments)
    answer = _answer(result)
    assert answer["run_in"] == "local" and answer["claude_model"] is None and answer["native_model"] is None
    assert answer["vault_agent"]["runtime"] in (None, "local_llm")
    assert answer["vault_agent"]["verifier_runtime"] in (None, "local_llm")


# Wordings that ask for local work. The list is a sample: the promise is `local_only=True`, tested below.
LOCAL_WORDINGS = [
    "run this locally: summarize my notes",
    "do this locally please",
    "do the whole summary locally",
    "work locally and summarize my notes",
    "summarize my notes, only use the local LLM",
    "summarize my notes, use only a local model",
    "summarize my notes with a local model",
    "use local models only and summarize my notes",
    "only local, please: summarize my notes",
    "summarize my notes without using the cloud",
    "summarize my notes without using any cloud service",
    "summarize my notes without sending them to the cloud",
    "avoid the cloud and summarize my notes",
    "I don't want the cloud for this summary",
    "do not upload anything, summarize my notes",
    "don\u2019t upload my notes, just summarize them",
    "summarize my notes without uploading anything",
    "confidential, do not send anywhere: summarize my notes",
    "never share this with anyone, summarize it",
    "nothing may be sent out, summarize my notes",
    "on-device only: summarize my notes",
    "summarize my notes, local_only=True",
    "summarize my notes --local-only",
    "use nothing but local models, summarize my notes",
    "no external services, summarize my notes",
    "this must not go to the cloud, summarize it",
    "do it with ollama only",
    "only use ollama for this summary",
    "folosește doar modele locale și rezumă notițele",
    "folosește doar modele locale: rezumă",
    "numai modele locale, rezumă notițele",
    "rezumă notițele doar cu modelul local",
    "rezumă notițele cu un model local",
    "rezumă notițele, doar inferență locală",
    "rezumă notițele, procesează local",
    "rulează totul local și rezumă notițele",
    "fă asta local: rezumă notițele",
    "nu împărtăși cu nimeni, rezumă notițele",
    "lucrează local, rezumă notițele",
    "nu vreau cloud, rezumă notițele",
    "rezumă notițele fără să folosești cloudul",
    "evită cloudul și rezumă notițele",
    "nu trimite datele nicăieri, rezumă notițele",
    "nu încărca nimic, rezumă notițele",
    "nu trimite nimănui notițele, doar rezumă-le",
    "rezumă notițele fără să trimiți nimic",
    "nimic nu trebuie să plece de aici, rezumă notițele",
    "rezumă notițele doar prin ollama",
]


@pytest.mark.parametrize("goal", LOCAL_WORDINGS)
@pytest.mark.parametrize("runtime", ["codex", "claude_code"])
def test_a_goal_that_asks_for_local_work_gets_no_cloud_model_or_runtime(goal, runtime):
    answer = unified_route(goal, runtime=runtime)
    assert "privacy:local_only(goal)" in answer["applied_rules"]
    assert answer["run_in"] == "local" and answer["claude_model"] is None and answer["native_model"] is None
    assert answer["vault_agent"]["runtime"] in (None, "local_llm")
    assert answer["vault_agent"]["verifier_runtime"] in (None, "local_llm")
    assert " model=" not in render_line(answer)


@pytest.mark.parametrize("goal", [
    "run the tests locally and fix what fails",
    "the import works locally but fails in CI",
    "the app does not work locally, find out why",
    "fix the locale files",
    "we do not use this helper anywhere, delete it",
    "pass local_only=False in the example",
    "upload the build to the cloud bucket",
    "add an adapter for local files",
    "no external dependencies, implement a parser",
    "adaugă un câmp local în formular",
    "nu modifica nimic, doar citește codul",
    "rulează testele local și repară ce pică",
    "repară doar variabila locală",
    "actualizează doar fișierele de localizare",
    "încarcă datele din fișier și nu trata erorile",
])
def test_ordinary_work_keeps_its_model_advice(goal):
    assert not asks_for_local_only(goal)
    assert unified_route(goal, runtime="codex")["claude_model"]


@pytest.mark.parametrize("runtime", ["codex", "claude_code", "gemini_cli", "unknown"])
def test_the_argument_is_the_guarantee_whatever_the_goal_says(runtime):
    answer = unified_route("use the biggest cloud model to summarize my notes", runtime=runtime, local_only=True)
    assert answer["run_in"] == "local" and answer["claude_model"] is None and answer["native_model"] is None
    assert answer["vault_agent"]["runtime"] in (None, "local_llm")


def test_the_line_says_when_the_agent_belongs_to_another_runtime():
    answer = unified_route(GOAL, runtime="codex")
    agent = answer["vault_agent"]
    own, other = dict(agent, runtime="codex"), dict(agent, runtime="claude_code")
    assert f"vault={agent['status']}:{agent['primary']}" in render_line({**answer, "vault_agent": own}).split()
    assert f"vault={agent['status']}:{agent['primary']}@claude_code" in render_line({**answer, "vault_agent": other}).split()


@pytest.mark.parametrize("runtime", ["claude_code", "codex", "antigravity"])
def test_the_line_names_no_specialist_when_nothing_in_the_goal_was_recognised(runtime):
    line = render_line(unified_route("What is the capital of France?", runtime=runtime))
    assert "class=unclassified" in line and "vault=" not in line, line
    assert "vault=" in render_line(unified_route(GOAL, runtime=runtime))


def test_wording_about_a_local_thing_is_not_a_privacy_request(server):
    goals = ("fix the local variable bug", "add offline mode to the app", "ține cont de testele pe laptop")
    _, results = server("cloud_cli.codex", *({"goal": g} for g in goals))
    assert [_answer(r)["run_in"] == "local" for r in results] == [False, False, False]


def test_parallel_calls_each_get_their_own_answer(server):
    calls = [{"goal": GOAL}, {"goal": "find where the config is loaded"}, {"goal": "summarize my notes", "local_only": True}] * 5
    _, results = server("cloud_cli.codex", *calls, together=True)
    for call, result in zip(calls, results):
        answer = _answer(result)
        answer.pop("line")
        assert answer == unified_route(call["goal"], runtime="codex", local_only=call.get("local_only", False))


MEMBERS = "    def __init__(self, name, instructions=None): pass\n    def tool(self, name=None, annotations=None): pass\n"
ONE = {"server/fastmcp.py": f"class Context: pass\nclass FastMCP:\n{MEMBERS}"}
TWO = {"server/mcpserver/__init__.py": f"class Context: pass\nclass MCPServer:\n{MEMBERS}",
       "server/mcpserver/exceptions.py": "class ToolError(Exception): pass\n"}
TYPES = {"types.py": "class ToolAnnotations: pass\n"}


def _without(what: str, files: dict) -> dict:
    return {name: text.replace(what, "") for name, text in files.items()} | TYPES


@pytest.mark.parametrize("files", [
    {}, TYPES, ONE, TWO, *(_without(what, files) for what in (
        ", annotations=None", ", instructions=None", "    def tool(self, name=None, annotations=None): pass\n") for files in (ONE, TWO)),
], ids=["empty", "no server class", "1.x without hints", "2.x without hints", "1.x tool() without hints", "2.x tool() without hints",
        "1.x without instructions", "2.x without instructions", "1.x without tool()", "2.x without tool()"])
def test_an_incompatible_mcp_package_gives_one_line_with_the_remedy(tmp_path, files):
    """A package without a server class, or one that cannot declare what a tool may do: say what to run, not a traceback."""
    for name, text in {"__init__.py": "", "server/__init__.py": "", **files}.items():
        path = tmp_path / "mcp" / name
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(text, encoding="utf-8")
    out = subprocess.run([sys.executable, str(SERVER), "--help"], cwd=REPO, capture_output=True, text=True, timeout=60,
                         env={**os.environ, "PYTHONPATH": str(tmp_path), "PYTHONIOENCODING": "utf-8"})
    assert out.returncode == 1 and out.stdout == ""
    lines = out.stderr.strip().splitlines()
    assert len(lines) == 1 and "python -m pip install -r requirements.txt" in lines[0]


def test_the_tool_text_says_whose_helper_an_agent_is():
    from interfaces import memory_mcp_server
    text = " ".join(memory_mcp_server.vault_route.__doc__.split())
    assert "`agent` is a helper of the vault's own checkout" in text and "general helper" in text
