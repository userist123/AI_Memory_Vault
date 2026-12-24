"""run(command, input=…): subprocess.run for the hooks that the tests start thousands of times, most of it paid once.

Nine tenths of a hook's run are the start of Python and the compiling of the hook's patterns. Where the system can fork,
one helper process per test run keeps Python started and forks a child for every call. The child is a program of its own:
it has the environment, the folder and the standard streams of the call, and it imports the hook's modules from the disk
again. Only what cannot change an answer is kept: Python's own modules, the compiled text of the script and the compiled
patterns, learned from the children.

A call is a real start whenever the helper could answer differently: on Windows, with a variable that Python reads when
it starts, with an option in front of the script, and for all calls when COST_ROUTER_TESTS_START=program. The workflow
router-hooks.yml sets that, so every case also runs against the real program, on Linux and on Windows.
"""
from __future__ import annotations

import atexit
import contextlib
import gc
import json
import os
import re
import signal
import socket
import struct
import subprocess
import sys
import tempfile
import threading

READ_AT_START = ("PYTHON", "LC_", "LANG", "LD_", "DYLD_")
_helper = None  # (socket, process, the variables that Python read when it started)
_one_at_a_time = threading.Lock()


def _at_start(env) -> dict:
    return {k: v for k, v in env.items() if k.startswith(READ_AT_START)}


def quick(command, env) -> bool:
    return (hasattr(os, "fork") and os.environ.get("COST_ROUTER_TESTS_START") != "program" and command[0] == sys.executable
            and command[1].endswith(".py") and _at_start(env) == _at_start(os.environ))


def _the_helper():
    global _helper
    if _helper and _helper[1].poll() is None and _helper[2] == _at_start(os.environ):
        return _helper[0]
    stop_helper()
    ours, theirs = socket.socketpair()
    with theirs:
        process = subprocess.Popen([sys.executable, os.path.abspath(__file__), str(theirs.fileno())], pass_fds=[theirs.fileno()],
                                   stdin=subprocess.DEVNULL, stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
    _helper = ours, process, _at_start(os.environ)
    return ours


@atexit.register
def stop_helper() -> None:
    global _helper
    if _helper:
        _helper[0].close()
        _helper[1].kill()
        _helper[1].wait()
        _helper = None


def run(command, *, input=None, env=None, cwd=None, timeout=None, text=False, encoding=None, capture_output=True):
    """The same answer as subprocess.run(command, …, capture_output=True); a call without an input gets an empty one."""
    command, env = [str(part) for part in command], dict(os.environ if env is None else env)
    if input is None:
        input = "" if text or encoding else b""
    if quick(command, env) and _one_at_a_time.acquire(blocking=False):  # a second call at the same time does not wait
        try:
            return _ask(command, input, env, cwd, timeout, encoding or ("utf-8" if text else None))
        finally:
            _one_at_a_time.release()
    return subprocess.run(command, input=input, env=env, cwd=cwd, timeout=timeout, text=text, encoding=encoding,
                          capture_output=True)


def _ask(command, input, env, cwd, timeout, encoding) -> subprocess.CompletedProcess:
    files = [tempfile.TemporaryFile() for _ in range(4)]
    given, out, err, _ = files
    try:
        given.write(input.encode(encoding or "utf-8") if isinstance(input, str) else input)
        given.seek(0)
        call = json.dumps({"argv": command[1:], "env": env, "cwd": str(cwd or os.getcwd()), "timeout": timeout}).encode("utf-8")
        try:
            helper = _the_helper()
            socket.send_fds(helper, [struct.pack("!I", len(call))], [f.fileno() for f in files])
            helper.sendall(call)
            code = json.loads(_receive(helper, 4))
        except BaseException:
            stop_helper()  # the late answer to this call must not be taken for the answer to the next one
            raise
        out.seek(0)
        err.seek(0)
        said = [f.read() if encoding is None else f.read().decode(encoding).replace("\r\n", "\n").replace("\r", "\n") for f in (out, err)]
    finally:
        for f in files:
            f.close()
    if code == 999:
        raise subprocess.TimeoutExpired(command, timeout, *said)
    return subprocess.CompletedProcess(command, code, *said)


def _receive(sock, length: int) -> bytes:
    data = b""
    while len(data) < length:
        part = sock.recv(length - len(data))
        if not part:
            raise RuntimeError("the helper process of cost_router_start ended in the middle of a call")
        data += part
    return data


# the helper process ---------------------------------------------------------------------------------------------------

def _serve(sock):
    """Answer calls until the tests end. Returns only in a child: the compiled script and its call."""
    compiled: dict = {}
    for name in ("_MAXCACHE", "_MAXCACHE2"):  # how many patterns Python keeps
        if hasattr(re, name):
            setattr(re, name, 1 << 16)
    while True:
        head, files, _, _ = socket.recv_fds(sock, 4, 4)
        if not head:
            sys.exit(0)
        call = json.loads(_receive(sock, struct.unpack("!I", head)[0]))
        path = os.path.join(call["cwd"], call["argv"][0])
        with open(path, "rb") as f:
            source = f.read()
        if (path, source) not in compiled:
            compiled[path, source] = compile(source, os.path.abspath(path), "exec")
        gc.freeze()  # what is loaded here stays out of the clean-up at the end of every child
        pid = os.fork()
        if pid == 0:
            signal.signal(signal.SIGALRM, signal.SIG_DFL)
            sock.close()
            return compiled[path, source], path, call, files
        code = _wait(pid, call["timeout"])
        _learn(files[3])
        for fd in files:
            os.close(fd)
        sock.sendall(b"%4d" % code)


def _wait(pid: int, seconds) -> int:
    late = []

    def stop(*_):
        late.append(pid)
        with contextlib.suppress(ProcessLookupError):
            os.kill(pid, signal.SIGKILL)

    signal.signal(signal.SIGALRM, stop)
    signal.setitimer(signal.ITIMER_REAL, seconds or 0)
    _, status = os.waitpid(pid, 0)
    signal.setitimer(signal.ITIMER_REAL, 0)
    return 999 if late else os.waitstatus_to_exitcode(status)


def _learn(fd: int) -> None:
    os.lseek(fd, 0, os.SEEK_SET)
    with os.fdopen(os.dup(fd), "rb") as f:
        data = f.read()
    if data:
        modules, patterns = json.loads(data)
        for name in modules:
            __import__(name)
        for pattern, flags in patterns:
            re.compile(pattern, flags)


def _tell(fd: int, modules: set, patterns: set) -> None:
    """What this child had to load or compile and the next one need not."""
    own = getattr(sys, "stdlib_module_names", ())
    new = ([n for n in set(sys.modules) - modules if n.partition(".")[0] in own and n != "__main__"],
           [(k[1], k[2]) for k in set(getattr(re, "_cache", ())) - patterns if isinstance(k[1], str)])
    if any(new):
        os.write(fd, json.dumps(new).encode("utf-8"))


def _become(code, path: str, call: dict, files: list) -> None:
    for n, fd in enumerate(files[:3]):
        os.dup2(fd, n)
        os.close(fd)
    os.environ.clear()
    os.environ.update(call["env"])
    os.chdir(call["cwd"])
    sys.argv = call["argv"]
    sys.path[0] = os.path.dirname(os.path.realpath(path))
    atexit.register(_tell, files[3], set(sys.modules), set(getattr(re, "_cache", ())))
    main = type(sys)("__main__")
    main.__file__ = os.path.abspath(path)
    sys.modules["__main__"] = main
    exec(code, main.__dict__)


if __name__ == "__main__":
    _become(*_serve(socket.socket(fileno=int(sys.argv[1]))))
