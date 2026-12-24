"""run(command, input=…): subprocess.run for the hooks that the tests start thousands of times, most of it paid once.

Nine tenths of a hook's run are the start of Python and the compiling of the hook's patterns. Where the system can fork,
one helper process per test run keeps Python started and forks a child for every call. The child is a program of its own:
it has the environment, the folder and the standard streams of the call, and it imports the hook's modules from the disk
again. Kept are the compiled text of the script, the compiled patterns, learned from the children, and the few modules of
Python that this file imports.

A call is a real start whenever the helper could answer differently: on Windows, with a variable that Python reads when
it starts, with an option in front of the script, with packages in the user's own folder, for a script that Python cannot
compile without a remark, and for all calls when COST_ROUTER_TESTS_START=program. The workflow router-hooks.yml sets that,
so every case also runs against the real program, on Linux and on Windows. Only there shows a script that uses a part of a
package without importing it (importlib.machinery, urllib.parse: the modules kept here load them), a file beside the script
with the name of a module kept here, a set whose order changes with every start and a umask that the test changed.
"""
from __future__ import annotations

import argparse  # noqa: F401  this line and the next three: loaded by nearly every hook, so once here
import dataclasses  # noqa: F401
import hashlib  # noqa: F401
import pathlib  # noqa: F401
import atexit
import contextlib
import gc
import json
import os
import re
import selectors
import signal
import site
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
import warnings

READ_AT_START = ("PYTHON", "LC_", "LANG", "LD_", "DYLD_", "TZ")
TOO_LATE, NOT_HERE = 999, 998  # answers of the helper that are no exit code: stopped after its time, needs a real start
CAN_FORK = hasattr(os, "fork")
# where pip install --user puts packages, seen from the home folder
OWN_PACKAGES = os.path.relpath(site.getusersitepackages(), os.path.expanduser("~")) if CAN_FORK else ""
_helper = None  # (socket, process, the variables that Python read when it started)
_one_at_a_time = threading.Lock()


def _at_start(env) -> dict:
    return {k: v for k, v in env.items() if k.startswith(READ_AT_START)}


def quick(command, env) -> bool:
    home = env.get("HOME") or os.path.expanduser("~")
    return (CAN_FORK and os.environ.get("COST_ROUTER_TESTS_START") != "program" and command[0] == sys.executable
            and command[1].endswith(".py") and _at_start(env) == _at_start(os.environ)
            and not (site.ENABLE_USER_SITE and os.path.isdir(os.path.join(home, OWN_PACKAGES))))


def _the_helper():
    global _helper
    if _helper and _helper[1].poll() is None and _helper[2] == _at_start(os.environ):
        return _helper[0]
    stop_helper()
    ours, theirs = socket.socketpair()
    with theirs:
        # no packages of the user, see quick(); pipes, because Python looks at its streams once, when it starts
        process = subprocess.Popen([sys.executable, os.path.abspath(__file__), str(theirs.fileno())],
                                   env={**os.environ, "HOME": os.devnull}, pass_fds=[theirs.fileno()],
                                   stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE)
    _helper = ours, process, _at_start(os.environ)
    return ours


@atexit.register
def stop_helper() -> None:
    global _helper
    if _helper:
        _helper[0].close()
        _helper[1].kill()
        with _helper[1]:  # closes its streams and waits for its end
            _helper = None


def run(command, *, input=None, env=None, cwd=None, timeout=None, text=False, encoding=None, capture_output=True):
    """The same answer as subprocess.run(command, …, capture_output=True); a call without an input gets an empty one."""
    command, env = [str(part) for part in command], dict(os.environ if env is None else env)
    if input is None:
        input = "" if text or encoding else b""
    if quick(command, env) and _one_at_a_time.acquire(blocking=False):  # a second call at the same time does not wait
        try:
            done = _ask(command, input, env, cwd, timeout, encoding or ("utf-8" if text else None))
        finally:
            _one_at_a_time.release()
        if done:
            return done
    return subprocess.run(command, input=input, env=env, cwd=cwd, timeout=timeout, text=text, encoding=encoding,
                          capture_output=True)


def _ask(command, input, env, cwd, timeout, encoding):
    """The answer of the helper; None when this script needs a real start."""
    call = json.dumps({"argv": command[1:], "env": env, "cwd": str(cwd or os.getcwd()), "timeout": timeout}).encode("utf-8")
    with tempfile.TemporaryFile() as given, tempfile.TemporaryFile() as learned:
        given.write(input.encode(encoding or "utf-8") if isinstance(input, str) else input)
        given.seek(0)
        (out, their_out), (err, their_err) = os.pipe(), os.pipe()
        try:
            try:
                helper = _the_helper()
                socket.send_fds(helper, [struct.pack("!I", len(call))],
                                [given.fileno(), their_out, their_err, learned.fileno()])
            finally:
                os.close(their_out)
                os.close(their_err)
            helper.sendall(call)
            code, *said = _answer(helper, out, err, timeout)
        except BaseException:
            stop_helper()  # the late answer to this call must not be taken for the answer to the next one
            raise
        finally:
            os.close(out)
            os.close(err)
    if encoding:
        said = [part.decode(encoding).replace("\r\n", "\n").replace("\r", "\n") for part in said]
    if code == TOO_LATE:
        raise subprocess.TimeoutExpired(command, timeout, *said)
    return None if code == NOT_HERE else subprocess.CompletedProcess(command, code, *said)


def _answer(helper, out: int, err: int, timeout):
    """The exit code and what was written, read until the last program that holds the streams has closed them."""
    said, code, end = {out: bytearray(), err: bytearray()}, None, time.monotonic() + (timeout or 0)
    with selectors.DefaultSelector() as sources:
        for source in (helper, out, err):
            sources.register(source, selectors.EVENT_READ)
        while sources.get_map():
            # the helper stops the call after its time; what the call left running has the rest of that time
            ready = sources.select(None if code is None or timeout is None else max(0, end - time.monotonic()))
            if not ready:
                code = TOO_LATE
                break
            for key, _ in ready:
                if key.fileobj is helper:
                    code = json.loads(_receive(helper, 4))
                    sources.unregister(helper)
                elif data := os.read(key.fd, 1 << 16):
                    said[key.fd] += data
                else:
                    sources.unregister(key.fd)
    return code, bytes(said[out]), bytes(said[err])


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
        code = NOT_HERE
        with contextlib.suppress(Exception), warnings.catch_warnings():
            warnings.simplefilter("error")
            with open(path, "rb") as f:
                source = f.read()
            if (path, source) not in compiled:
                compiled[path, source] = compile(source, os.path.abspath(path), "exec", dont_inherit=True)
            code = None
        if code is None:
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
    return TOO_LATE if late else os.waitstatus_to_exitcode(status)


def _learn(fd: int) -> None:
    os.lseek(fd, 0, os.SEEK_SET)
    with os.fdopen(os.dup(fd), "rb") as f:
        data = f.read()
    for pattern, flags in json.loads(data or "[]"):
        with contextlib.suppress(Exception), warnings.catch_warnings():
            warnings.simplefilter("error")  # a pattern with a remark is not kept: every call that has it shows the remark
            re.compile(pattern, flags)


def _tell(fd: int, known: set) -> None:
    """The patterns that this child had to compile and the next one need not."""
    new = [(k[1], k[2]) for k in set(getattr(re, "_cache", ())) - known if isinstance(k[1], str)]
    if new:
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
    atexit.register(_tell, files[3], set(getattr(re, "_cache", ())))
    main = type(sys)("__main__")
    main.__file__ = os.path.abspath(path)
    sys.modules["__main__"] = main
    exec(code, main.__dict__)


if __name__ == "__main__":
    _become(*_serve(socket.socket(fileno=int(sys.argv[1]))))
