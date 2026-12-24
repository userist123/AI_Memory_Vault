"""cost_router_start.run(), which most hook tests use: its quick start gives the answer of a real start of Python.

Threat model: a test that passes because the helper differs from the real program. Probed: exit codes, errors, remarks of
the compiler, the three streams, the environment, the folder, what one call leaves behind for the next, files changed
between two calls, a call that is stopped, a program left running, two calls at once. The hooks themselves run both ways:
the workflow router-hooks.yml starts each of these test files for real.
"""
from __future__ import annotations

import fnmatch
import json
import os
import re
import subprocess
import sys
import threading
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
import cost_router_start as start  # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
SKILL = ROOT / ".claude" / "skills" / "cost-router"
pytestmark = pytest.mark.skipif(not hasattr(os, "fork"), reason="without fork every start is a real one")


@pytest.fixture(autouse=True)
def quick_starts(monkeypatch, tmp_path_factory):
    monkeypatch.delenv("COST_ROUTER_TESTS_START", raising=False)
    monkeypatch.setenv("HOME", str(tmp_path_factory.mktemp("home")))  # one without packages of the user


def both(command, **options):
    """The answers of a quick and of a real start."""
    assert start.quick([str(part) for part in command], options.get("env") or os.environ)
    options = {"input": b"", "timeout": 60, **options}
    answers = start.run(command, **options), subprocess.run([str(c) for c in command], capture_output=True, **options)
    return [(a.returncode, a.stdout, a.stderr) for a in answers]


@pytest.fixture
def script(tmp_path):
    def write(text: str) -> list:
        (tmp_path / "script.py").write_text(text, encoding="utf-8")
        return [sys.executable, tmp_path / "script.py"]
    return write


PROGRAMS = {
    "exit code": "import sys; print('a'); sys.exit(3)",
    "exit text": "import sys; sys.exit('stopped')",
    "end without cleaning up": "import os, sys; sys.stdout.write('lost'); os._exit(7)",
    "end by a signal": "import os; print('a', flush=True); os.kill(os.getpid(), 9)",
    "streams": "import sys; data = sys.stdin.buffer.read(); sys.stdout.buffer.write(data[::-1]); print('é', file=sys.stderr)",
    "settings of the streams": "import sys; print([(s.encoding, s.errors, s.line_buffering, s.isatty(), s.seekable()) for s in"
                               " (sys.stdin, sys.stdout, sys.stderr)])",
    "other settings of the streams": "import sys; [s.reconfigure(errors='replace') for s in (sys.stdin, sys.stdout, sys.stderr)]"
                                     "; print(len(sys.stdin.read()), 'ș')",
    "place": "import os, sys; print(__name__, __file__, sys.argv, sys.path, os.getcwd(), sorted(os.environ.items()))",
    "main module": "import sys; me = sys.modules['__main__']; print(me.__dict__ is globals(), me.__spec__, me.__package__)",
    "handlers": "import signal; print([signal.getsignal(s) for s in (signal.SIGALRM, signal.SIGTERM, signal.SIGCHLD)])",
    "at the end": "import atexit; atexit.register(print, 'last'); print('first')",
    "a remark of the compiler": "print(len('a') is 2)",
    "not a program": "def (",
    "open files": "import os; print(sorted(f for f in os.listdir('/proc/self/fd') if int(f) < 3) if os.path.isdir('/proc') else 0)",
}


@pytest.mark.parametrize("name", PROGRAMS)
def test_a_program_answers_the_same(script, tmp_path, monkeypatch, name):
    command, env = [*script(PROGRAMS[name]), "--option", "é ü"], {**os.environ, "OF_THIS_CALL": "ș"}
    monkeypatch.setenv("OF_THE_TESTS", "not passed on")
    start.stop_helper()  # the next one is started with that variable
    quick, real = both(command, input="a\r\né".encode(), cwd=tmp_path, env=env)
    assert quick == real


@pytest.mark.parametrize("text", [
    "import json\ndef broken():\n    json.loads('{')\nbroken()\n",
    "\n\n\nclass Broken(Missing): pass\n",
    pytest.param("\n\n\ndef broken(x: Missing): pass\n", marks=pytest.mark.skipif(
        sys.version_info >= (3, 14), reason="Python reads an annotation only when somebody asks for it")),
])
def test_an_error_nobody_caught_answers_the_same_but_for_the_frames_of_the_helper(script, text):
    command = script(text)
    quick, real = both(command)
    assert quick[:2] == real[:2] == (1, b"")
    own = b'  File "' + os.fsencode(command[1]) + b'", line 4, in <module>'
    assert quick[2].startswith(b"Traceback (most recent call last):\n")
    assert quick[2].partition(own)[1:] == real[2].partition(own)[1:] != (b"", b"")


def test_a_script_that_is_not_there_answers_the_same(tmp_path):
    quick, real = both([sys.executable, tmp_path / "missing.py"])
    assert quick == real and quick[0] == 2


def test_a_module_that_another_script_loaded_does_not_hide_a_missing_import(script):
    start.run(script("import concurrent.futures, importlib.util, urllib.request"))
    quick, real = both(script("import concurrent, importlib, urllib\n"
                              "print([hasattr(*a) for a in ((concurrent, 'futures'), (importlib, 'util'), (urllib, 'request'))])"))
    assert quick == real == (0, b"[False, False, False]\n", b"")


def test_a_remark_on_a_pattern_is_shown_by_every_call_that_has_it(script):
    for text in ("import re; re.compile('[[a]b')", "import re; re.compile('[[a]b'); print('another script')"):
        quick, real = both(script(text))
        assert quick == real and b"FutureWarning" in quick[2]


def test_packages_of_the_user_who_runs_the_tests_stay_out_of_a_call_with_another_home(script, tmp_path, monkeypatch):
    packages = tmp_path / start.OWN_PACKAGES
    packages.mkdir(parents=True)
    (packages / "only_of_this_user.py").touch()
    monkeypatch.setenv("HOME", str(tmp_path))
    start.stop_helper()  # the next one is started with that home
    quick, real = both(script("import only_of_this_user"), env={**os.environ, "HOME": str(tmp_path / "empty")})
    assert quick[:2] == real[:2] == (1, b"") and b"ModuleNotFoundError" in quick[2]


def test_text_is_read_like_a_real_start_reads_it(script):
    command = script(r"import sys; sys.stdout.buffer.write(sys.stdin.buffer.read() + b'\r\nb\rc')")
    for options in ({"text": True}, {"encoding": "utf-8"}, {"text": True, "encoding": "utf-8"}):
        done = start.run(command, input="é", timeout=60, **options)
        assert (done.returncode, done.stdout, done.stderr) == (0, "é\nb\nc", "")
    assert start.run(command).stdout == b"\r\nb\rc" and start.run(command, text=True).stdout == "\nb\nc"


def test_nothing_of_one_call_reaches_the_next(script, tmp_path):
    (tmp_path / "beside.py").write_text("value = 1", encoding="utf-8")
    text = ("import json, os, sys, beside\nprint(beside.value, hasattr(json, 'left'), os.environ.get('LEFT'), 'colorsys' in sys.modules)\n"
            "json.left = beside.value = 5\nos.environ['LEFT'] = 'yes'\nos.chdir('/')\nsys.setrecursionlimit(50)\n")
    assert [start.run(script(text), text=True, cwd=tmp_path).stdout for _ in range(2)] == ["1 False None False\n"] * 2
    (tmp_path / "beside.py").write_text("value = 22", encoding="utf-8")
    assert start.run(script(text), text=True, cwd=tmp_path).stdout.startswith("22 False")
    assert start.run(script("print('another text')"), text=True).stdout == "another text\n"


def test_a_call_that_takes_too_long_is_stopped_and_the_next_one_gets_its_own_answer(script):
    with pytest.raises(subprocess.TimeoutExpired) as stopped:
        start.run(script("import time; print('begun', flush=True); time.sleep(60); print('late')"), timeout=0.5)
    assert stopped.value.stdout == b"begun\n"
    assert start.run(script("print('next')"), timeout=30).stdout == b"next\n"


def test_a_program_left_running_with_the_streams_is_waited_for(script):
    text = ("import subprocess, sys\nsubprocess.Popen([sys.executable, '-c', 'import time; time.sleep(%s); print(1)'])\n"
            "print('done', flush=True)")
    quick, real = both(script(text % 0.7))
    assert quick == real == (0, b"done\n1\n", b"")
    with pytest.raises(subprocess.TimeoutExpired) as stopped:
        start.run(script(text % 3), timeout=1)
    assert stopped.value.stdout == b"done\n" and start.run(script("print('next')")).stdout == b"next\n"


def test_an_interrupted_call_leaves_no_answer_for_the_next_one(script, monkeypatch):
    def interrupted(*_):
        raise KeyboardInterrupt
    with monkeypatch.context() as patch, pytest.raises(KeyboardInterrupt):
        patch.setattr(start, "_receive", interrupted)
        start.run(script("print('late')"))
    assert start.run(script("print('next')")).stdout == b"next\n"


def test_two_calls_at_once_run_at_once(script, tmp_path):
    command = script("import sys, time, pathlib\nme, other = map(pathlib.Path, sys.argv[1:])\nme.touch()\n"
                     "while not other.exists(): time.sleep(0.01)\nprint('met')\n")
    a, b, answers = tmp_path / "a", tmp_path / "b", []
    calls = [threading.Thread(target=lambda pair=pair: answers.append(start.run([*command, *pair], timeout=30).stdout))
             for pair in ((a, b), (b, a))]
    [call.start() for call in calls]
    [call.join() for call in calls]
    assert answers == [b"met\n"] * 2


@pytest.mark.parametrize("options,env,start_with", [
    (["-I"], {}, None), (["-c"], {}, None), ([], {"PYTHONPATH": "x"}, None), ([], {"LC_ALL": "C"}, None),
    ([], {"TZ": "Asia/Tokyo"}, None), ([], {}, "program"),
])
def test_a_start_that_the_helper_cannot_repeat_is_a_real_one(monkeypatch, options, env, start_with):
    assert start.quick([sys.executable, "script.py"], dict(os.environ))
    if start_with:
        monkeypatch.setenv("COST_ROUTER_TESTS_START", start_with)
    assert not start.quick([sys.executable, *options, "script.py"], {**os.environ, **env})


def test_a_home_with_packages_of_the_user_gets_a_real_start(monkeypatch, tmp_path):
    monkeypatch.setattr(start.site, "ENABLE_USER_SITE", True)
    (tmp_path / start.OWN_PACKAGES).mkdir(parents=True)
    assert not start.quick([sys.executable, "script.py"], {**os.environ, "HOME": str(tmp_path)})


def test_every_file_with_quick_starts_also_runs_with_real_ones():
    """The workflow names the files of the family test_cost_router_* by a pattern, the others one by one."""
    workflow = (ROOT / ".github" / "workflows" / "router-hooks.yml").read_text(encoding="utf-8")
    users = {path.name for path in (ROOT / "20_TESTS").glob("test_*.py")
             if "from cost_router_start import" in path.read_text(encoding="utf-8")}
    others = {name for name in users if not name.startswith("test_cost_router_")}
    assert "COST_ROUTER_TESTS_START: program" in workflow and others
    a_push, a_pull_request, the_tests = re.split(r"pull_request:|run: \|", workflow)  # what starts it, twice, and what it runs
    for part in (a_push, a_pull_request, the_tests):
        named = re.findall(r"20_TESTS/(test_[\w*]+\.py)", part)
        assert {name for name in others if not any(fnmatch.fnmatch(name, pattern) for pattern in named)} == set()


@pytest.mark.parametrize("hook,payload", [
    ("hook_agent_model.py", {"tool_name": "Agent", "tool_input": {"subagent_type": "general-purpose", "prompt": "Where is it?"}}),
    ("hook_prompt_route.py", {"hook_event_name": "UserPromptSubmit", "prompt": "Implement the parser and its tests."}),
    ("hook_enforce_route.py", {"tool_name": "Bash", "tool_input": {"command": "ls"}}),
    ("hook_agent_usage.py", {"hook_event_name": "SubagentStop"}),
])
def test_a_hook_answers_the_same_also_once_its_patterns_are_kept(tmp_path, hook, payload):
    call = json.dumps({"session_id": "s-1", "cwd": str(tmp_path), **payload}).encode()

    def answers(run, home):  # each way with a state of its own
        home.mkdir()
        env = {**os.environ, "HOME": str(home), "USERPROFILE": str(home)}
        done = [run([sys.executable, str(SKILL / hook)], input=call, env=env, cwd=tmp_path, capture_output=True) for _ in range(3)]
        return [(d.returncode, d.stdout, d.stderr) for d in done]
    quick = answers(start.run, tmp_path / "quick")
    assert quick == answers(subprocess.run, tmp_path / "real") and quick[0][0] == 0
