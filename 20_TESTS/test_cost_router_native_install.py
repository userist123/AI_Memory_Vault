"""install.py --build-native: the compiled gate is built, checked, kept, reported and removed with the install.

The gate itself is tested in test_cost_router_native_gate.py. Here a small stand-in for rustc shows what the installer
asks for and what it does when the compiler is missing, fails, hangs or yields a useless program; one test per behaviour
uses the real compiler where there is one.

Threat model: the opened project and its directory are untrusted; a failed build must leave the working install as it
was; a program that does not belong to the installed hook is reported, and Python answers whenever the program cannot.
"""
from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
from pathlib import Path

import pytest

sys.path.insert(0, str(Path(__file__).resolve().parent))
from cost_router_start import run as run_program  # noqa: E402
from test_cost_router_install_robustness import (  # noqa: E402,F401
    STATUS, Src, _doctor, _env, _hermetic, _load, _settings, _skill, _tree, first_src, home, src)
from test_cost_router_skill import _find_bash  # noqa: E402

GATE = "native/bin/gate" + (".exe" if os.name == "nt" else "")
RECORD = "native/bin/gate.json"
HOOK, SOURCE = (f".claude/skills/cost-router/{name}" for name in ("hook_enforce_route.py", "native/gate.rs"))
RUSTC = shutil.which("rustc")
RUSTUP = {"RUSTUP_HOME": os.environ.get("RUSTUP_HOME") or str(Path.home() / ".rustup")}  # rustc of rustup looks there
needs_rustc = pytest.mark.skipif(RUSTC is None, reason="rustc is not installed: the native gate is not compiled here")
stand_in = pytest.mark.skipif(os.name == "nt", reason="the stand-in compiler is a script with a #! line")
needs_bash = pytest.mark.skipif(_find_bash() is None, reason="no bash to run the registered command")

COMPILER = '''#!%s
import json, os, sys, time
mode, target = os.environ.get("STAND_IN", ""), sys.argv[sys.argv.index("-o") + 1]
with open(os.environ["STAND_IN_LOG"], "a") as log:
    log.write(json.dumps([os.getcwd(), sys.argv[1:], os.environ["COST_ROUTER_HOOK_SHA256"],
                          os.environ["RUSTUP_AUTO_INSTALL"], os.environ["PATH"]]) + "\\n")
if mode == "fails":
    sys.exit("warning: unused\\nerror: linker `cc` not found\\nsee above")
if mode == "hangs":
    time.sleep(30)
digest = "0" * 64 if mode == "other hook" else os.environ["COST_ROUTER_HOOK_SHA256"]
program = """#!%s
import hashlib, sys
ready = hashlib.sha256(open(sys.argv[2], "rb").read()).hexdigest() == "%%s"
print("ready" if ready else "built for another hook")
sys.exit(0 if ready else 1)
""" %% digest
with open(target, "w") as out:
    out.write("not a program" if mode == "not a program" else program)
os.chmod(target, 0o755)
''' % (sys.executable, sys.executable)


@pytest.fixture()
def compiler(tmp_path):
    """A PATH whose only rustc is the stand-in; .calls() lists what it was asked for."""
    folder, log = tmp_path / "compiler", tmp_path / "compiler.log"
    folder.mkdir()
    (folder / "rustc").write_text(COMPILER, encoding="utf-8")
    (folder / "rustc").chmod(0o755)

    class Compiler:
        env = {"PATH": os.pathsep.join([str(folder), *_path_without_rustc()]), "STAND_IN_LOG": str(log)}

        @staticmethod
        def calls():
            return [json.loads(line) for line in log.read_text().splitlines()] if log.exists() else []

    return Compiler


def _path_without_rustc() -> list[str]:
    return [d for d in os.environ["PATH"].split(os.pathsep) if d and shutil.which("rustc", path=d) is None]


def _installed(home, *args, cwd=None, **env):
    """install.py of the installed copy: what the owner runs without a checkout at hand."""
    return run_program([sys.executable, str(_skill(home) / "install.py"), "--home", str(home), *args], cwd=cwd,
                       env=_env(home, **env), capture_output=True, text=True, timeout=90)


def _build(home, cwd=None, **env):
    return _installed(home, "--build-native", cwd=cwd, **env)


def _verified(home) -> dict:
    r = _installed(home, "--verify", "--json")
    data = json.loads(r.stdout)
    assert r.returncode == (0 if data["ok"] else 1)
    return data


def _record(home) -> dict:
    return json.loads((_skill(home) / RECORD).read_text(encoding="utf-8"))


# ---- building -------------------------------------------------------------------------------------------------------

@stand_in
def test_the_gate_is_built_from_the_installed_files_and_reported_as_ready(src, home, compiler):
    src.install(home)
    status = (home / ".claude" / STATUS).read_bytes()
    assert _verified(home)["native_gate"] == "absent"
    r = _build(home, **compiler.env)
    assert r.returncode == 0 and r.stdout.startswith("native gate built"), r.stderr
    [(cwd, args, hook, auto_install, _path)] = compiler.calls()
    inst = src.module()
    assert Path(cwd).parent == (home / ".claude").resolve() and args[-1] == str(_skill(home) / "native" / "gate.rs")
    assert (hook, auto_install) == (inst._file_sha(_skill(home) / "hook_enforce_route.py"), "0")
    assert _verified(home)["native_gate"] == "ready" and _verified(home)["ok"]
    data, checks = _doctor(src, home)
    assert data["healthy"] and checks["native-gate"]["ok"], data
    assert (home / ".claude" / STATUS).read_bytes() == status, "a build is no install outcome"
    assert not list((home / ".claude").glob("cost-router.*staging*")) and not (home / ".claude" / "cost-router.lock").exists()


@stand_in
@pytest.mark.parametrize("built_before", [False, True])
@pytest.mark.parametrize("mode,says", [("fails", "error: linker `cc` not found"), ("not a program", "does not start"),
                                       ("other hook", "does not confirm"), ("hangs", "no result within"),
                                       ("missing", "rustc was not found")])
def test_a_failed_build_is_one_line_and_changes_nothing(src, home, compiler, monkeypatch, capsys, mode, says, built_before):
    src.install(home)
    if built_before:
        assert _build(home, **compiler.env).returncode == 0
    before = _tree(home)
    for key, value in {**_env(home), **compiler.env, "STAND_IN": mode}.items():
        monkeypatch.setenv(key, value)
    if mode == "missing":
        monkeypatch.setenv("PATH", os.pathsep.join(_path_without_rustc()))
    inst = _load("install_native", _skill(home) / "install.py")
    monkeypatch.setattr(inst, "NATIVE_BUILD_SECONDS", 1 if mode == "hangs" else 30)
    assert inst.main(["--home", str(home), "--build-native"]) == 1
    out = capsys.readouterr()
    assert out.out == "" and says in out.err and len(out.err.strip().splitlines()) == 1, out.err
    assert _tree(home) == before and not list((home / ".claude").glob("cost-router.staging-*"))


@stand_in
def test_only_an_intact_install_is_compiled(src, home, compiler):
    src.install(home)
    for damaged in ("native/gate.rs", "hook_enforce_route.py"):
        path = _skill(home) / damaged
        good = path.read_bytes()
        path.write_bytes(good + b"\n// changed\n")
        r = _build(home, **compiler.env)
        assert r.returncode == 1 and damaged in r.stderr and "run install.py first" in r.stderr
        path.write_bytes(good)
    shutil.rmtree(_skill(home))
    r = src.run(home, "--build-native", **compiler.env)
    assert r.returncode == 1 and "not installed" in r.stderr
    assert compiler.calls() == []


@stand_in
def test_a_compiler_in_the_project_directory_is_never_started(src, home, compiler, tmp_path):
    src.install(home)
    project = tmp_path / "project"
    shutil.copytree(tmp_path / "compiler", project / "bin")
    shutil.copy2(project / "bin" / "rustc", project / "rustc")
    for path in (".", "bin", str(project)):
        env = {**compiler.env, "PATH": os.pathsep.join([path, *_path_without_rustc()])}
        r = _build(home, cwd=project, **env)
        assert r.returncode == 1 and "rustc was not found" in r.stderr, path
    assert compiler.calls() == []


@stand_in
def test_the_compiler_finds_no_linker_in_the_project_directory(src, home, compiler, tmp_path):
    src.install(home)
    project = tmp_path / "project"
    project.mkdir()
    path = os.pathsep.join([str(project), ".", compiler.env["PATH"]])
    assert _build(home, cwd=project, **{**compiler.env, "PATH": path}).returncode == 0
    assert compiler.calls()[0][-1] == compiler.env["PATH"]


def test_the_compiler_is_given_no_pipe(src, tmp_path, monkeypatch):
    """subprocess.run() on Windows ends a program at its limit, then reads the pipes until every child of it has closed them."""
    inst, given = src.module(), {}
    monkeypatch.setattr(inst.subprocess, "run", lambda *_args, **options: given.update(options) or 1 / 0)
    with pytest.raises(ZeroDivisionError):
        inst._compile_gate(src.skill, tmp_path, "rustc", 7)
    assert given["timeout"] == 7 and not {"capture_output", "input"} & set(given)
    assert subprocess.PIPE not in (given["stdin"], given["stdout"], given["stderr"])


@stand_in
def test_the_compiler_of_rustup_is_found_without_a_path_entry(src, home, compiler, tmp_path):
    src.install(home)
    (home / ".cargo").mkdir()
    shutil.copytree(tmp_path / "compiler", home / ".cargo" / "bin")
    assert _build(home, **{**compiler.env, "PATH": os.pathsep.join(_path_without_rustc())}).returncode == 0
    assert len(compiler.calls()) == 1


@stand_in
def test_a_build_without_a_registered_hook_says_so(src, home, compiler):
    src.install(home, "--no-hook")
    r = _build(home, **compiler.env)
    assert r.returncode == 0 and "does not start it" in r.stdout


# ---- a program that does not belong here ----------------------------------------------------------------------------

@stand_in
@pytest.mark.parametrize("damage", ["program", "no record", "odd record", "hook", "source"])
def test_a_program_that_does_not_match_the_install_is_reported(src, home, compiler, damage):
    src.install(home)
    assert _build(home, **compiler.env).returncode == 0
    path = {"program": GATE, "no record": RECORD, "odd record": RECORD, "hook": "hook_enforce_route.py",
            "source": "native/gate.rs"}[damage]
    path = _skill(home) / path
    path.unlink() if damage == "no record" else path.write_bytes(b"[1]" if damage == "odd record" else path.read_bytes() + b"\n")
    data = _verified(home)
    assert data["native_gate"] == "mismatch" and not data["ok"]
    report, checks = _doctor(src, home)
    assert not report["healthy"] and not checks["native-gate"]["ok"]
    assert "--build-native" in checks["native-gate"]["remedy"] and "native/bin" in checks["native-gate"]["remedy"]
    text = _installed(home, "--verify")
    assert text.returncode == 1 and "native gate: mismatch" in text.stdout


@stand_in
def test_the_doctor_starts_the_program(src, home, compiler):
    """A record can be right and the program still useless, for instance after a move to another processor."""
    src.install(home)
    assert _build(home, **compiler.env).returncode == 0
    _spoil_the_program(src, home)
    assert _verified(home)["native_gate"] == "ready"
    _, checks = _doctor(src, home)
    assert not checks["native-gate"]["ok"] and "does not start" in checks["native-gate"]["detail"]


def _spoil_the_program(src, home) -> None:
    program = _skill(home) / GATE
    program.write_text("not a program", encoding="utf-8")
    record = {**_record(home), "program_sha256": src.module()._file_sha(program)}
    (_skill(home) / RECORD).write_text(json.dumps(record), encoding="utf-8")


@pytest.mark.parametrize("name", ["gate", "gate.exe", "gate.json"])
def test_a_program_in_the_source_tree_stops_an_install(src, home, name):
    (src.skill / "native" / "bin").mkdir()
    (src.skill / "native" / "bin" / name).write_text("x", encoding="utf-8")
    r = src.run(home)
    assert r.returncode == 2 and f"native/bin/{name}" in r.stderr and not _skill(home).exists()


# ---- updates --------------------------------------------------------------------------------------------------------

@stand_in
def test_an_update_keeps_the_program_and_builds_a_new_one_only_for_a_new_hook(src, home, compiler):
    src.install(home, **compiler.env)
    src.release(2, ".claude/agents/Explore.md")
    src.install(home, **compiler.env)
    assert compiler.calls() == [] and not (_skill(home) / "native" / "bin").exists(), "nobody asked for a program"
    assert _build(home, **compiler.env).returncode == 0
    program = (_skill(home) / GATE).read_bytes()
    src.release(3, ".claude/agents/Explore.md")
    src.install(home, **compiler.env)
    assert len(compiler.calls()) == 1 and (_skill(home) / GATE).read_bytes() == program
    assert os.access(_skill(home) / GATE, os.X_OK) and _verified(home)["native_gate"] == "ready"
    for built, name in ((2, HOOK), (3, SOURCE)):
        _change(src, built + 2, name)
        r = src.install(home, **compiler.env)
        assert "native gate: built again" in r.stdout and len(compiler.calls()) == built
        assert _verified(home)["native_gate"] == "ready" and _verified(home)["ok"]


def _change(src, seq: int, name: str) -> None:
    path = src.work / name
    path.write_bytes(path.read_bytes() + b"\n")
    src.release(seq)


@stand_in
def test_an_update_does_not_keep_a_program_that_no_longer_starts(src, home, compiler):
    src.install(home)
    assert _build(home, **compiler.env).returncode == 0
    _spoil_the_program(src, home)
    src.release(2, ".claude/agents/Explore.md")
    assert "native gate: built again" in src.install(home, **compiler.env).stdout
    assert _doctor(src, home)[1]["native-gate"]["ok"]


@stand_in
def test_an_update_without_a_compiler_succeeds_and_the_next_one_builds_again(src, home, compiler):
    src.install(home)
    assert _build(home, **compiler.env).returncode == 0
    _change(src, 2, HOOK)
    r = src.install(home, **{**compiler.env, "STAND_IN": "fails"})
    assert "native gate: not built (rustc failed: error: linker" in r.stdout and "Python answers" in r.stdout
    assert not (_skill(home) / GATE).exists() and _record(home)["program_sha256"] is None
    data = _verified(home)
    assert data["native_gate"] == "not-built" and data["ok"], "Python answers: the install itself is sound"
    _, checks = _doctor(src, home)
    assert not checks["native-gate"]["ok"] and "--build-native" in checks["native-gate"]["remedy"]
    src.release(3, ".claude/agents/Explore.md")
    src.install(home, **compiler.env)
    assert _verified(home)["native_gate"] == "ready"


@stand_in
def test_a_tampered_program_is_not_carried_into_the_next_release(src, home, compiler):
    src.install(home)
    assert _build(home, **compiler.env).returncode == 0
    (_skill(home) / GATE).write_text("#!/bin/sh\nexit 0\n", encoding="utf-8")
    src.release(2, ".claude/agents/Explore.md")
    src.install(home, **compiler.env)
    assert len(compiler.calls()) == 2 and _verified(home)["native_gate"] == "ready"


@stand_in
def test_a_release_without_the_gate_installs_and_drops_the_program(src, home, compiler):
    src.install(home)
    assert _build(home, **compiler.env).returncode == 0
    shutil.rmtree(src.skill / "native")
    src.release(2)
    src.install(home, **compiler.env)
    assert _verified(home)["native_gate"] == "absent" and _verified(home)["ok"]


@stand_in
def test_a_build_inside_a_hook_ends_before_the_hook_ends_the_installer(src, home, compiler, monkeypatch):
    src.install(home)
    assert _build(home, **compiler.env).returncode == 0
    _change(src, 2, HOOK)
    inst, limits = src.module(), []

    def no_time(_command, **options):
        limits.append(options["timeout"])
        raise subprocess.TimeoutExpired("rustc", options["timeout"])

    for key, value in {**_env(home), **compiler.env, "COST_ROUTER_SELF_INSTALL": "1"}.items():
        monkeypatch.setenv(key, value)
    compile_gate = inst._compile_gate

    def compile_with(files, folder, rustc, limit):
        with monkeypatch.context() as m:
            m.setattr(inst.subprocess, "run", no_time)
            return compile_gate(files, folder, rustc, limit)

    monkeypatch.setattr(inst, "_compile_gate", compile_with)
    assert inst.main(["--home", str(home)]) == 0 and inst.main(["--home", str(home), "--self-update"]) == 0
    assert limits == [inst.NATIVE_BUILD_SECONDS, inst.NATIVE_REFRESH_SECONDS]
    hook = (src.skill / "hook_self_update.py").read_text(encoding="utf-8")
    assert "timeout=min(15.0, left())" in hook and inst.NATIVE_REFRESH_SECONDS <= 10
    assert inst.NATIVE_BUILD_SECONDS <= inst.LOCK_STALE_SECONDS / 2, "nobody may take the lock over during a build"


@stand_in
def test_a_failure_after_the_build_puts_the_old_program_back(src, home, compiler, monkeypatch, capsys):
    src.install(home)
    assert _build(home, **compiler.env).returncode == 0
    _change(src, 2, HOOK)
    before = _tree(home)
    for key, value in {**_env(home), **compiler.env}.items():
        monkeypatch.setenv(key, value)
    inst = src.module()

    def refuse(*_args, **_kwargs):
        raise PermissionError(13, "in use")

    monkeypatch.setattr(inst, "_edit_settings", refuse)
    assert inst.main(["--home", str(home)]) == 1 and "not installed" in capsys.readouterr().err
    assert _tree(home) == before and len(compiler.calls()) == 2


# ---- the registered command -----------------------------------------------------------------------------------------

def _command(src, folder: Path, hook: str) -> str:
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "hook_enforce_route.py").write_text(hook, encoding="utf-8")
    return src.module().hook_entry(folder, "hook_enforce_route.py", "Bash")["hooks"][0]["command"]


ANSWER = "import sys\nsys.stderr.write('python ' + sys.stdin.read())\nsys.exit(2)\n"


@stand_in
@needs_bash
@pytest.mark.parametrize("program", [None, "folder", "empty", "not executable", "no such interpreter", "cannot be executed",
                                     "a library is too old"])
def test_python_answers_when_the_program_is_missing_or_cannot_start(src, tmp_path, program):
    folder = tmp_path / "a b" / "cost-router"
    command, gate = _command(src, folder, ANSWER), folder / GATE
    gate.parent.mkdir(parents=True)
    if program == "folder":
        gate.mkdir()
    elif program:
        gate.write_bytes({"no such interpreter": b"#!/no/such/interpreter\n", "empty": b"",
                          "a library is too old": b"#!/bin/sh\necho 'version not found' >&2\nexit 1\n",
                          }.get(program, b"\x7fELF not a program"))
        gate.chmod(0o644 if program == "not executable" else 0o755)
    r = subprocess.run([_find_bash(), "-c", command], input="the call", capture_output=True, text=True, timeout=30)
    assert r.returncode == 2 and r.stderr.endswith("python the call"), r


@stand_in
@needs_bash
@pytest.mark.parametrize("code", [0, 2, 3, 101, 134])
def test_the_answer_of_the_program_is_final(src, tmp_path, code):
    """Also a crash: a second answer from Python could allow what the first one refused."""
    folder = tmp_path / "cost-router"
    command, gate = _command(src, folder, ANSWER), folder / GATE
    gate.parent.mkdir(parents=True)
    gate.write_text(f'#!/bin/sh\necho "gate $1" >&2\nexit {code}\n', encoding="utf-8")
    gate.chmod(0o755)
    r = subprocess.run([_find_bash(), "-c", command], input="the call", capture_output=True, text=True, timeout=30)
    assert (r.returncode, r.stderr) == (code, f"gate {(folder / 'hook_enforce_route.py').as_posix()}\n")


# How a Python on the PATH can behave. The Microsoft Store puts a stand-in there that only prints a hint.
PYTHONS = {"works": 'echo start >> "{log}"\nexec "{python}" "$@"', "the Store's stand-in": "echo start >> \"{log}\"\necho 'Python was not found'\nexit 49",
           "cannot start": "echo 'Fatal Python error'\nexit 1", "a library is missing": "exit 127", "missing": None}


@needs_bash
@pytest.mark.parametrize("code", [0, 1, 2, 3])
@pytest.mark.parametrize("second", ["works", "cannot start", "missing"])
@pytest.mark.parametrize("first", list(PYTHONS))
def test_the_hook_runs_once_with_the_first_python_that_works(src, tmp_path, first, second, code):
    """`python3`, then `python`: its output and exit code count, and nothing a broken one printed reaches the answer.
    Without any Python the call goes on (exit 0): this hook covers every tool."""
    folder, path, log = tmp_path / "a b" / "cost-router", tmp_path / "bin", tmp_path / "log"
    command = _command(src, folder, f"import sys\nprint('answer to ' + sys.stdin.read())\nsys.exit({code})\n")
    path.mkdir()
    for name, kind in (("python3", first), ("python", second)):
        if PYTHONS[kind] is not None:
            text = PYTHONS[kind].format(log=log.as_posix(), python=Path(sys.executable).as_posix())
            (path / name).write_text(f"#!/bin/sh\n{text}\n", encoding="utf-8", newline="\n")
            (path / name).chmod(0o755)
    r = subprocess.run([_find_bash(), "-c", command], input="the call", capture_output=True, text=True, timeout=30,
                       env={**os.environ, "PATH": str(path)})
    if "works" in (first, second):
        assert (r.returncode, r.stdout.strip()) == (code, "answer to the call"), r
        starts = (1 if code == 0 else 2) + (first == "the Store's stand-in")
        assert len(log.read_text().splitlines()) == starts, "a trial start only after a failure, and none of the stand-in"
    else:
        assert (r.returncode, r.stdout) == (0, ""), r


@needs_bash
@pytest.mark.parametrize("shell", ["bash", "sh"])
@pytest.mark.parametrize("answer", ['{"reason": "a\\nb \\\\ %s \\u0103 $HOME `id`"}', "-n", "two\nlines"])
def test_the_answer_reaches_the_program_unchanged(src, tmp_path, shell, answer):
    """The line holds the answer back for a moment, and `echo` of a plain sh turns the \\n of a JSON text into a line end."""
    program = _find_bash() if shell == "bash" else shutil.which("sh")
    if not program:
        pytest.skip("no sh here")
    command = _command(src, tmp_path / "cost-router", f"print({answer!r})\n")
    r = subprocess.run([program, "-c", command], input="{}", capture_output=True, text=True, timeout=30,
                       env={**os.environ, "PATH": str(Path(sys.executable).parent)})
    assert (r.returncode, r.stdout, r.stderr) == (0, answer + "\n", "")


def test_only_the_enforcement_hook_has_a_program(src, home):
    inst = src.module()
    for _event, script, matcher in inst.HOOK_SPECS:
        command = inst.hook_entry(home, script, matcher)["hooks"][0]["command"]
        assert ("native/bin" in command) == (script == "hook_enforce_route.py")


@needs_rustc
@needs_bash
def test_with_the_real_compiler_the_registered_command_answers_like_python(src, home, tmp_path):
    src.install(home)
    command = next(h["command"] for e in json.loads(_settings(home).read_text(encoding="utf-8"))["hooks"]["PreToolUse"]
                   for h in e["hooks"] if "hook_enforce_route.py" in h["command"])
    cache = home / ".claude" / "cache" / "cost-router"
    cache.mkdir(parents=True)
    sid = "3f2b8c1e-5d47-4a90-b6e1-0c9d7a8f2e34"
    call = json.dumps({"session_id": sid, "tool_name": "Edit", "tool_input": {"file_path": "/w/a.py"}})
    state = {"task_class": "implement", "model": "sonnet", "subagent": "vault-worker", "prompt_hash": "ab", "epoch": "e1",
             "delegated": False, "main_calls": 50, "vault_routed": False, "direct": False, "format": 1}
    (cache / f"route-{sid}.seen").write_text(json.dumps({"ask:ab": 1}), encoding="utf-8")  # this job has had its questions

    def answer(delegated: bool, path: str | None = None):
        (cache / f"route-{sid}.json").write_text(json.dumps({**state, "delegated": delegated}), encoding="utf-8")
        env = _env(home, **({"PATH": path} if path else {}))
        r = subprocess.run([_find_bash(), "-c", command], input=call, capture_output=True, text=True, timeout=60, env=env)
        return r.returncode, r.stdout, r.stderr

    by_python = answer(True), answer(False)
    assert by_python[0] == (0, "", "") and by_python[1] != (0, "", ""), by_python
    r = _build(home, PATH=os.environ["PATH"], **RUSTUP)
    assert r.returncode == 0, r.stderr
    assert (answer(True), answer(False)) == by_python
    empty = tmp_path / "no python here"
    empty.mkdir()
    assert answer(True, str(empty)) == (0, "", ""), "the program answers a quiet call without Python"
    assert _verified(home)["native_gate"] == "ready"
    src.install(home, "--uninstall")
    assert not _skill(home).exists()
