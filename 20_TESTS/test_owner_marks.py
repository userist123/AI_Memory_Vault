"""The owner's marks #local and #cloud, run through the hooks of all four programs as processes.

Claude Code and Antigravity keep a state per session: there the table says after which prompts a helper may start.
Codex and Gemini CLI keep nothing between prompts: there the line of the prompt is the only effect of the mark.
"""
from __future__ import annotations

import json
import os
import shutil
import sys
import time
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from cost_router_start import run as run_program  # noqa: E402

REPO = Path(__file__).resolve().parents[1]
CLAUDE = REPO / ".claude" / "skills" / "cost-router"
ANTIGRAVITY = REPO / ".agents" / "skills" / "cost-router" / "hook_antigravity.py"
VAULT_HOOK = REPO / ".agents" / "hooks" / "vault_hook.py"
KEEPERS = ("claude", "antigravity")  # the programs whose hooks keep a state
READERS = {"codex": ("UserPromptSubmit", "PreToolUse"), "gemini": ("BeforeAgent", "BeforeTool")}
PASTE = "The importer reads a line and writes a row. " * 7_000  # 300,000 characters
PRIVATE = "Summarize the signed contract in this folder and do not send it to any cloud service"
IN_THE_MIDDLE = f"Fix the importer and add tests. {PASTE[:4000]} Nothing may leave this computer, only a local model. {PASTE[:4000]}"


class Program:
    """One program with an empty home; `sid` names the session."""

    def __init__(self, name: str, home: Path):
        self.name, self.home, self.env = name, home, {}

    def run(self, hook: Path, payload: dict, *args: str) -> dict:
        env = {k: v for k, v in os.environ.items() if not k.startswith(("COST_ROUTER", "CLAUDE", "ANTHROPIC"))}
        env.update(HOME=str(self.home), USERPROFILE=str(self.home), APPDATA=str(self.home), **self.env)
        done = run_program([sys.executable, str(hook), *args], input=json.dumps(payload), capture_output=True, text=True,
                           encoding="utf-8", timeout=60, env=env, cwd=str(self.home))
        assert done.returncode == 0, done.stderr
        return json.loads(done.stdout) if done.stdout.strip() else {}

    def ask(self, prompt: str, sid: str = "s1") -> str:
        """The line that the prompt gets."""
        if self.name == "claude":
            out = self.run(CLAUDE / "hook_prompt_route.py", {"session_id": sid, "prompt": prompt, "cwd": str(self.home)})
        elif self.name == "antigravity":
            out = self.run(ANTIGRAVITY, {"conversationId": sid, "lastUserInput": prompt}, "--event", "PreInvocation")
            return out["injectSteps"][0]["systemMessage"]["systemMessage"] if out else ""
        else:
            out = self.run(VAULT_HOOK, {"prompt": prompt}, "--runtime", self.name, "--event", READERS[self.name][0])
        return out["hookSpecificOutput"]["additionalContext"] if out else ""

    def refusal(self, tool: str, args, sid: str = "s1", **payload) -> str:
        """Why a tool call is refused, "" when it goes through."""
        if self.name == "claude":
            hook = "hook_resume_guard.py" if tool == "SendMessage" else "hook_agent_model.py"
            out = self.run(CLAUDE / hook, {"session_id": sid, "hook_event_name": "PreToolUse", "tool_name": tool,
                                           "tool_input": args, "cwd": str(self.home), **payload})
            out = out.get("hookSpecificOutput", {})
            return out["permissionDecisionReason"] if out.get("permissionDecision") == "deny" else ""
        if self.name == "antigravity":
            out = self.run(ANTIGRAVITY, {"conversationId": sid, "workspacePaths": [str(self.home)],
                                         "toolCall": {"name": tool, "args": args}, **payload}, "--event", "PreToolUse")
            return out["reason"] if out["decision"] != "allow" else ""
        out = self.run(VAULT_HOOK, {"tool_name": tool, "tool_input": args, **payload}, "--runtime", self.name, "--event",
                       READERS[self.name][1])
        out = out.get("hookSpecificOutput", out)
        return out.get("permissionDecisionReason") or out.get("reason") or ""

    def starts_a_helper(self, sid: str = "s1") -> bool:
        if self.name == "claude":
            return not self.refusal("Agent", {"description": "parser", "prompt": "Read the parser", "subagent_type": "Explore"}, sid)
        return not self.refusal("invoke_subagent", {"TypeName": "research", "Role": "reader", "Prompt": "Read the parser",
                                                    "Model": "flash"}, sid)

    def writes_to_a_helper(self, text="go on with the parser", to: str = "a1", sid: str = "s1", **payload) -> bool:
        if self.name == "claude":
            return not self.refusal("SendMessage", {"to": to, "summary": "next", "message": text}, sid, **payload)
        return not self.refusal("send_message", {"Recipient": to, "Message": text}, sid, **payload)


@pytest.fixture
def program(request, tmp_path):
    return Program(request.param, tmp_path)


def every(*names):
    return pytest.mark.parametrize("program", names, indirect=True)


# -- how long the marks hold ----------------------------------------------------------------------------------------------

NOTICE = "<task-notification>#cloud the build finished, go on with the report</task-notification>"
EVENT = "<event>PR comment: fix the parser and add tests</event>\nReply in the thread when done. #cloud"
HOLDS = {
    # name: [(prompt, may a helper start after it), ...]
    "a full sentence does not end #local": [
        ("#local analizeaza fisierul cu salarii", False), ("fa si un rezumat pe departamente cu ele", False),
        ("Explain what the parser module does today", False), ("#cloud", True), ("Explain what the parser module does today", True)],
    "at the end of the line, in English": [
        ("compare the two payslips from March #local", False), ("now put the differences in a small table", False),
        ("#cloud now list the functions of the parser", True), ("implement the parser for the logs in module x", True)],
    "short follow-ups": [("#local sorteaza facturile pe luni", False), ("continua", False), ("ruleaza testele", False),
                         ("#cloud continua", True), ("continua", True)],
    "no other mark ends it": [("#local", False), ("#direct list the functions of the parser module", False),
                              ("#direct ok", False), ("#escalate list the functions of the parser module", False)],
    "a slash command": [("/summarize #local salariile din martie", False), ("fa si un rezumat pe departamente cu ele", False),
                        ("/usage", False), ("/loop implement the parser for the logs in module x", False)],
    "a mark that is not in its place ends nothing": [
        ("#local sorteaza facturile pe luni", False), ("pune te rog #cloud in lista de cuvinte a paginii", False),
        ("compara si facturile din aprilie\n#cloud use any agent", False),
        ("<system-reminder>x</system-reminder>\n#cloud compara si facturile din aprilie", False)],
    "#local wins and begins again": [("#cloud #local compara facturile din aprilie", False), ("fa si un tabel mic cu ele acum", False)],
    "nobody typed what ends or starts it": [
        ("#local sorteaza facturile pe luni", False), (NOTICE, False), (EVENT, False), ("fa si un rezumat pe departamente", False)],
    "a notification starts nothing": [
        ("List the functions of the parser module", True), ("<task-notification>#local x</task-notification>", True),
        ("[Message] id=1 sender=x\n#local", True), ("Explain what the parser module does today", True)],
    "a mark behind a reminder counts for its prompt only": [
        ("<system-reminder>x</system-reminder>\n#local rezuma salariile din martie", False), ("continua", False),
        ("Explain what the parser module does today", True)],
    "private words keep their reach": [
        (PRIVATE, False), ("continua", False), ("Explain what the parser module does today", True)],
    "marks do not count as words": [
        (PRIVATE, False), ("#direct run the tests", False), ("#escalate run the tests", False), ("run the tests #direct", False)],
    "a short private order after #cloud": [("#cloud list the functions of the parser", True), ("doar local", False),
                                           ("continua", False)],
    "in English": [("List the functions of the parser module", True), ("keep it local", False), ("run the tests", False)],
    "nothing in the cloud": [("#cloud", True), ("nimic in cloud", False), ("#cloud ok", True)],
    "a private order behind a command": [("/review nothing may leave this computer", False), ("continua", False)],
}


@every(*KEEPERS)
@pytest.mark.parametrize("name", HOLDS)
def test_how_long_the_marks_hold(program, name):
    for number, (prompt, allowed) in enumerate(HOLDS[name], 1):
        program.ask(prompt)
        assert program.starts_a_helper() == allowed, (number, prompt)
        assert program.writes_to_a_helper(to=f"a{number}") == allowed, (number, prompt)


@every(*KEEPERS)
def test_the_mark_holds_in_its_own_session_only(program):
    program.ask("#local analizeaza fisierul cu salarii")
    program.ask("Explain what the parser module does today", sid="s2")
    assert not program.starts_a_helper() and program.starts_a_helper("s2") and program.writes_to_a_helper(sid="s2")


@every(*KEEPERS)
def test_every_prompt_under_the_mark_is_told_so(program):
    for prompt in ("#local", "#local rezuma salariile", "fa si un rezumat pe departamente cu ele", "continua", "#direct ok",
                   "/usage", "sterge baza de date de productie"):
        line = program.ask(prompt)
        assert "local only" in line and "#local" in line and "#cloud ends it" in line, prompt
        assert program.name != "claude" or len(line) <= 120, line
    line = program.ask("#cloud continua")
    assert "local only" not in line and "#cloud" in line


@every(*KEEPERS)
def test_a_state_that_cannot_be_read_behaves_as_without_one(program):
    program.ask("#local analizeaza fisierul cu salarii")
    state = next(program.home.rglob("route-s1.json"))
    state.write_text("{broken", encoding="utf-8")
    program.ask("Explain what the parser module does today")
    assert program.starts_a_helper()


@every(*KEEPERS)
def test_a_mark_that_cannot_be_saved_says_so(program):
    program.ask("List the functions of the parser module")
    folder = next(program.home.rglob("route-s1.json")).parent
    folder.rename(folder.with_name("aside"))
    folder.write_text("a file where the folder should be", encoding="utf-8")
    for prompt in ("#local analizeaza fisierul cu salarii", "#local", "#local #direct ok", PRIVATE, "doar local",
                   "/review #local x"):
        line = program.ask(prompt)
        assert "local only" in line and "NOT SAVED" in line and "ends it" not in line, prompt
        assert program.name != "claude" or len(line) <= 120, line
        assert program.starts_a_helper(), "nothing holds: this is what the line has to say"
    assert "NOT SAVED" not in program.ask("Explain what the parser module does today")


@every(*KEEPERS)
def test_a_pause_of_weeks_does_not_end_the_mark(program):
    program.ask("#local analizeaza fisierul cu salarii")
    program.ask("List the functions of the parser module", sid="old")
    states = {sid: next(program.home.rglob(f"route-{sid}.json")) for sid in ("s1", "old")}
    for path in states.values():
        os.utime(path, (time.time() - 40 * 86400,) * 2)
    program.ask("List the functions of the parser module", sid="s2")
    assert states["s1"].exists() and not states["old"].exists(), "only the mark keeps an old state"
    program.ask("fa si un rezumat pe departamente cu ele")
    assert not program.starts_a_helper()
    program.ask("#cloud")
    os.utime(states["s1"], (time.time() - 40 * 86400,) * 2)
    program.ask("Explain what the parser module does today", sid="s2")
    assert not states["s1"].exists(), "after #cloud it is a state like any other"


@every("claude")
def test_the_mark_holds_when_the_router_fails(program):
    alone = program.home / "copy" / "a" / "b" / "cost-router"  # neither the router nor the policy is in reach of this copy
    shutil.copytree(CLAUDE, alone, ignore=shutil.ignore_patterns("__pycache__"))
    out = program.run(alone / "hook_prompt_route.py", {"session_id": "s1", "cwd": str(program.home),
                                                       "prompt": "#local analizeaza fisierul cu salarii"})
    assert "this work -> local only (#local on)" in out["hookSpecificOutput"]["additionalContext"]
    program.ask("fa si un rezumat pe departamente cu ele")
    assert not program.starts_a_helper()


@every(*KEEPERS)
def test_a_private_order_inside_a_long_text_is_pointed_out(program):
    assert "write #local" in program.ask(IN_THE_MIDDLE) and program.starts_a_helper()
    assert "write #local" in program.ask("/review " + IN_THE_MIDDLE)
    for prompt in ("Fix the importer and add tests. " + PASTE[:9000], "#cloud " + IN_THE_MIDDLE, "#local " + IN_THE_MIDDLE):
        assert "write #local" not in program.ask(prompt), prompt[:40]


# -- messages to a helper that runs already -------------------------------------------------------------------------------

@every(*KEEPERS)
def test_a_message_that_is_marked_local_is_refused_in_any_session(program):
    program.ask("#cloud list the functions of the parser")
    assert program.writes_to_a_helper("explain the mark #local to me") and program.writes_to_a_helper("go on", to="a2")
    for number, text in enumerate(("#local sum up the salaries", "sum up the salaries #local\nper month",
                                   {"type": "note", "parts": [{"text": "#local sum up the salaries"}]})):
        assert not program.writes_to_a_helper(text, to=f"b{number}"), text


@every(*KEEPERS)
def test_the_refusal_of_a_message_says_what_to_do_and_follows_the_switches(program):
    tool, args = (("SendMessage", {"to": "a1", "message": "go"}) if program.name == "claude"
                  else ("send_message", {"Recipient": "a1", "Message": "go"}))
    program.ask("#local analizeaza fisierul cu salarii")
    reason = program.refusal(tool, args)
    assert "local_llm.py" in reason and "#cloud" in reason
    assert program.refusal(tool, {"text": "go"}) and program.refusal(tool, "go"), "whatever the shape of the call"
    for switch in ({"COST_ROUTER_ENFORCE": "0"}, {"COST_ROUTER_OFF": "1"}):
        program.env = switch
        assert not program.refusal(tool, args) and not program.refusal(tool, {**args, "summary": "#local x"}), switch


@every("claude")
def test_a_claude_helper_can_always_report(program):
    program.ask("#local analizeaza fisierul cu salarii")
    assert program.writes_to_a_helper("done", to="main") and program.writes_to_a_helper("#local done", to="main")
    for text in ("done", "#local done"):
        assert program.writes_to_a_helper(text, to=f"parent-{len(text)}", agent_id="a1", agent_type="Explore")


@every("antigravity")
def test_an_antigravity_helper_can_always_report(program):
    log = program.home / "brain" / "child" / ".system_generated" / "logs" / "transcript.jsonl"
    log.parent.mkdir(parents=True)
    log.write_text(json.dumps({"source": "SYSTEM", "type": "SYSTEM_MESSAGE", "content": "[Message] sender=s1 content=x"}) + "\n",
                   encoding="utf-8")
    program.ask("#local analizeaza fisierul cu salarii")
    for text in ("done", "#local done"):
        assert program.writes_to_a_helper(text, to="s1", sid="child", transcriptPath=str(log)), text
        assert program.writes_to_a_helper(text, to=f"s{len(text)}", sid="child", rootConversationId="s1",
                                          lastUserInput=PRIVATE), text


@every("antigravity")
def test_a_helper_of_an_older_version_can_report_too(program):
    """Antigravity before App 2.38 / CLI 1.5.22 does not name the root conversation: the log shows who began it."""
    log = program.home / "brain" / "child" / ".system_generated" / "logs" / "transcript.jsonl"
    log.parent.mkdir(parents=True)
    brief = "Summarize the payslips and do not send anything to the cloud"
    lines = [{"source": "SYSTEM", "type": "SYSTEM_MESSAGE", "content": f"[Message] sender=s1 content={brief}"},
             {"source": "MODEL", "type": "PLANNER_RESPONSE", "content": "read"},
             {"source": "SYSTEM", "type": "SYSTEM_MESSAGE", "content": "[Message] sender=other content=x"}]
    log.write_text("".join(json.dumps(line) + "\n" for line in lines), encoding="utf-8")
    seen = {"sid": "child", "transcriptPath": str(log)}
    for given in (brief, "List the functions of the parser module"):
        program.ask(given, sid="child")  # its prompt gets a state like that of a main session
        for text in ("done", "#local done"):
            assert program.writes_to_a_helper(text, to="s1", **seen), (given, text)
        assert not program.writes_to_a_helper("#local done", to="other", **seen), "who wrote later did not begin it"


@every("antigravity")
def test_a_report_in_the_log_of_the_main_session_opens_no_way_to_the_helper(program):
    log = program.home / "brain" / "s1" / ".system_generated" / "logs" / "transcript.jsonl"
    log.parent.mkdir(parents=True)
    log.write_text("".join(json.dumps(line) + "\n" for line in (
        {"source": "USER_EXPLICIT", "type": "USER_INPUT", "content": "List the functions of the parser module"},
        {"source": "MODEL", "type": "PLANNER_RESPONSE", "content": "started"},
        {"source": "SYSTEM", "type": "SYSTEM_MESSAGE", "content": "[Message] timestamp=1 sender=kid priority=high content=done"},
        {"source": "SYSTEM", "type": "SYSTEM_MESSAGE", "content": "[Message] timestamp=2 sender=kid2 priority=high content=done"})),
        encoding="utf-8")

    def refusal(to: str, text: str = "go on", sid: str = "s1") -> str:
        return program.refusal("send_message", {"Recipient": to, "Message": text}, sid, transcriptPath=str(log))

    program.ask("List the functions of the parser module")
    assert not refusal("kid") and "#local in this message" in refusal("kid", "#local compara salariile")
    assert "already resumed" in refusal("kid"), "a helper that has reported is resumed once, like any other"
    for prompt in ("#local analizeaza fisierul cu salarii", "fa si un rezumat pe departamente cu ele"):
        program.ask(prompt)
        assert "must stay on this machine" in refusal("kid2", "compara salariile"), prompt
    program.ask(f"#cloud {PRIVATE}")
    assert not refusal("kid2")
    program.ask(PRIVATE)
    assert "must stay on this machine" in refusal("kid2")
    for sid in ("without a state", "s1"):
        assert refusal("kid2", "#local compara salariile", sid), sid


@every("antigravity")
def test_antigravity_private_work_may_write_to_main(program):
    program.ask("#local analizeaza fisierul cu salarii")
    assert program.writes_to_a_helper("done", to="main") and program.writes_to_a_helper("#local done", to="Main")


@every("claude")
def test_a_name_is_no_text_of_a_message(program):
    program.ask("List the functions of the parser module")
    assert program.writes_to_a_helper("go on", to="#local")


@every("claude")
def test_private_work_can_still_stop_a_helper(program):
    program.ask("List the functions of the parser module")
    assert program.writes_to_a_helper(to="mate")  # the one message that a finished helper may get
    program.ask("#local analizeaza fisierul cu salarii")
    stop = {"type": "shutdown_request"}
    for _ in range(3):  # the order to stop is no work for it
        assert not program.refusal("SendMessage", {"to": "mate", "message": stop})
    private = "salariile sunt gata"
    for number, args in enumerate((
            {"message": "go on"}, {"message": {**stop, "reason": private}}, {"message": stop, "summary": private},
            {"message": {"type": private}}, {"message": "shutdown_request"}, {"message": [stop]}, {"text": stop})):
        reason = program.refusal("SendMessage", {"to": f"m{number}", **args})
        assert "stay on this machine" in reason and "shutdown_request" in reason, args


# -- helpers and their briefs -----------------------------------------------------------------------------------------------

BRIEF = {"TypeName": "research", "Role": "reader", "Prompt": "#local read the salaries", "Model": "flash"}
SHAPES = [{"Subagents": [BRIEF]}, {"Subagents": json.dumps([BRIEF])}, {"Subagents": BRIEF}, {"Agents": [{"Task": BRIEF["Prompt"]}]},
          {**BRIEF, "Prompt": "read the file", "Context": "#local"}, {"Subagents": [json.dumps(BRIEF)]}, json.dumps(BRIEF), [BRIEF]]


@every("antigravity")
@pytest.mark.parametrize("args", SHAPES, ids=range(len(SHAPES)))
def test_invoke_subagent_is_judged_in_any_shape(program, args):
    plain = json.loads(json.dumps(args).replace("#local", "please"))
    program.ask("#cloud list the functions of the parser")
    assert program.refusal("invoke_subagent", args) and not program.refusal("invoke_subagent", plain)
    program.ask("#local analizeaza fisierul cu salarii")
    assert program.refusal("invoke_subagent", plain) and program.refusal("invoke_subagent", {})


HELPER_CALLS = [
    ("codex", "spawn_agent", {"agent_type": "worker", "message": "{}"}),
    ("codex", "spawn_agent", {"items": [{"type": "text", "text": "read the parser"}, {"type": "text", "text": "{}"}]}),
    ("codex", "spawn_agent", {"message": "read the parser", "items": [{"type": "text", "text": "{}"}]}),
    ("codex", "send_input", {"target": "a1", "message": "{}"}),
    ("codex", "send_input", {"target": "a1", "items": [{"type": "text", "text": "{}"}]}),
    ("codex", "followup_task", {"target": "a1", "message": "{}"}),
    ("codex", "send_message", {"target": "a1", "message": "{}"}),
    ("gemini", "invoke_agent", {"agent_name": "explore", "prompt": "{}"}),
]


@pytest.mark.parametrize("program,tool,args", HELPER_CALLS, indirect=["program"])
def test_a_marked_brief_reaches_no_helper_of_codex_or_gemini(program, tool, args):
    def answer(brief):
        return program.refusal(tool, json.loads(json.dumps(args).replace("{}", brief)))
    for brief in ("read the parser", "explain the mark #local to me", "add the page\\n#local is a word of it"):
        assert not answer(brief), brief
    for brief in ("#local read the salaries", "citeste salariile #local", "citeste salariile #local\\nfa un tabel"):
        assert "#local" in answer(brief), brief


# -- the line of Codex and Gemini CLI ---------------------------------------------------------------------------------------

@every(*READERS)
def test_the_mark_always_gets_a_line(program):
    for prompt in ("#local", "#local rezuma salariile", "salariile #local", "#direct #local ok", "/skill #local fix the parser",
                   "#local fix the parser\n" + PASTE, PASTE.strip() + " #local"):
        start = time.perf_counter()
        assert "run_in=local" in program.ask(prompt), prompt[:40]
        assert time.perf_counter() - start < 3
    for prompt in ("rezuma salariile", "/skill fix the parser now please", "fix the parser\n" + PASTE,
                   "<task-notification>#local x</task-notification>"):
        assert not program.ask(prompt), prompt[:40]
    assert "run_in=local" not in program.ask("list the functions of the parser"), "nothing is kept between prompts"
    program.env = {"COST_ROUTER_OFF": "1"}
    assert not program.ask("#local rezuma salariile")


@pytest.mark.parametrize("runtime", READERS)
def test_the_mark_gets_its_line_when_the_router_fails(runtime, monkeypatch):
    monkeypatch.syspath_prepend(str(VAULT_HOOK.parent))
    monkeypatch.syspath_prepend(str(REPO / "03_IMPLEMENTATION" / "packages"))
    import vault_hook
    from routing import unified_route
    monkeypatch.setattr(unified_route, "unified_route", lambda *a, **k: 1 / 0)

    def line(prompt):
        out = vault_hook.answer_for(runtime, READERS[runtime][0], {"prompt": prompt})
        return out["hookSpecificOutput"]["additionalContext"] if out else ""
    assert "run_in=local" in line("#local list the functions of the parser") and "run_in=local" in line("#local continua")
    assert not line("list the functions of the parser")


@every(*KEEPERS)
def test_a_long_paste_keeps_the_mark(program):
    assert "#local" in program.ask("#local fix the parser\n" + PASTE)
    assert not program.starts_a_helper()
