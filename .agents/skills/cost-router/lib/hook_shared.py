"""What the hooks of every cost-router edition share: payload reader, kill switch, lock, atomic write, owner text.

The same file stands in `.claude/skills/cost-router/lib` and `.agents/skills/cost-router/lib`, byte for byte
(20_TESTS/test_runtime_adapters.py compares them), so a repair of one edition cannot miss the other. Whatever
differs between the editions, the state directory first of all, stays in their own `route_state.py`. Stdlib only.
"""
from __future__ import annotations

import json
import os
import re
import sys
import time
import uuid
from contextlib import contextmanager
from pathlib import Path
from typing import Optional

LOCK_STALE_SECONDS = 10.0  # a lock file older than this belongs to a hook process that was killed
LOCK_WAIT_SECONDS = 3.0  # for one holder: while the lock goes from hand to hand the queue moves, and a call waits its turn
# Twelve parallel tool calls on a slow disk need most of a second to take their turns. Only the lock of a hook that was
# killed keeps a call waiting to the end.
STATE_LOCK_WAIT_SECONDS = 1.5
LOCK_QUEUE_SECONDS = 4.0  # for all queues of one hook together: it is stopped after 10 seconds
_queued = 0.0  # the seconds of them that this process has used
# Windows opens no file that another process is just replacing, and deletes none that another is just reading. Elsewhere a
# refusal does not pass, and nobody waits for it.
BUSY_SECONDS = 0.3 if os.name == "nt" else 0.0


# What whoever changes something has to answer. The roles that change files carry the same text in their definition
# (20_TESTS/test_cost_router_questions.py compares them); hook_enforce_route.py hands it to every other agent.
QUESTIONS = """Critical questions. Find the answers before you change anything, prove them in the report:
- USED: who runs, opens or calls this, and does your change really reach them? (file:line or command)
- SEEN: what can others see or reach afterwards that they could not before (public repository, network, page, log, message)?
- LOST: what can stop working or be deleted, and how does one get it back?
- PROVEN: which command showed it working where it is used, and what did you not check?
A bad answer is no reason to stop: build the version that has a good one and say what you left out or did instead. Stop only when there is no such version.
End the report with these four lines, one line each."""
QUESTIONS_FOR_THE_SESSION = (
    "cost-router: before you call this change done, answer for yourself: USED (who runs or opens it, does the change reach them?),"
    " SEEN (what can others now see or reach?), LOST (what can break or be deleted, and the way back?), PROVEN (which command showed"
    " it working where it is used?). After a bad answer build the version that has a good one. Tell the owner only what is bad or not"
    " proven.")


def read_payload() -> dict:
    """The hook input on stdin as a dict; {} when it is JSON but not an object. ValueError when it is not JSON.
    Read as bytes: the harness writes UTF-8 whatever code page Python picks for stdin (cp1252 on Windows), and one
    undecodable byte must not cost the whole payload."""
    stream = getattr(sys.stdin, "buffer", None)
    if stream is None:  # a text stream put in place of stdin
        text = sys.stdin.read().removeprefix("\ufeff")
    else:
        text = stream.read().removeprefix(b"\xef\xbb\xbf").decode("utf-8", "replace")
    data = json.loads(text)
    return data if isinstance(data, dict) else {}


def disabled_by_env() -> bool:
    """COST_ROUTER_OFF=1 (also true/yes/on): the routing hooks return at once, no output, no state."""
    return os.environ.get("COST_ROUTER_OFF", "").strip().lower() in ("1", "true", "yes", "on")


def when_free(action):
    """action(), again for BUSY_SECONDS while the file it needs is in use. The last PermissionError is raised."""
    deadline = time.monotonic() + BUSY_SECONDS
    while True:
        try:
            return action()
        except PermissionError:
            if time.monotonic() >= deadline:
                raise
            time.sleep(0.005)


def read_text(path: Path) -> str:
    """A state file. Read without patience, a file that is just being replaced looks like no state at all."""
    return when_free(lambda: path.read_text(encoding="utf-8"))


def write_json(path: Optional[Path], value) -> bool:
    """Atomic JSON write. On Windows os.replace raises PermissionError while another hook process holds
    the target, so it is retried with a short backoff (10 ms * 2**i, up to 8 tries, 0.3 s in total);
    the temp file is always removed on failure."""
    if path is None:
        return False
    tmp = None
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
        tmp = path.with_name(path.name + f".{uuid.uuid4().hex[:8]}.tmp")
        tmp.write_text(json.dumps(value), encoding="utf-8")
        waited = 0.0
        for i in range(8):
            try:
                os.replace(tmp, path)
                return True
            except PermissionError:
                delay = min(0.01 * 2 ** i, 0.3 - waited)
                if i == 7 or delay <= 0:
                    raise
                time.sleep(delay)
                waited += delay
    except Exception:
        pass
    if tmp is not None:
        try:
            tmp.unlink(missing_ok=True)
        except Exception:
            pass
    return False


class Locked:
    """Exclusive O_CREAT|O_EXCL lock file next to `path` for a read-modify-write across hook processes.
    A stale lock (killed holder) is broken after LOCK_STALE_SECONDS; `acquired` is False when one holder kept it for
    `wait` seconds, or the queues of this process took LOCK_QUEUE_SECONDS."""

    def __init__(self, path: Path, wait: float = LOCK_WAIT_SECONDS):
        self.lock = path.with_name(path.name + ".lock")
        self.wait = wait
        self.fd = None
        self.acquired = False

    def __enter__(self):
        global _queued
        start = time.monotonic()
        self._take(start)
        _queued += time.monotonic() - start
        return self

    def _take(self, start):
        turn, holder = start, None
        try:
            self.lock.parent.mkdir(parents=True, exist_ok=True)
        except OSError:
            return
        while True:
            try:
                self.fd = os.open(str(self.lock), os.O_CREAT | os.O_EXCL | os.O_WRONLY)
                self.acquired = True
                return
            except (FileExistsError, PermissionError) as exc:  # Windows: PermissionError while a delete is pending
                if os.name != "nt" and not isinstance(exc, FileExistsError):
                    return  # a directory we may not write to: waiting changes nothing
                try:
                    held = self.lock.stat()
                    if time.time() - held.st_mtime > LOCK_STALE_SECONDS:
                        self.lock.unlink(missing_ok=True)
                        continue
                    if (held.st_ino, held.st_mtime_ns) != holder:
                        holder, turn = (held.st_ino, held.st_mtime_ns), time.monotonic()
                except OSError:
                    pass
            except OSError:
                return
            now = time.monotonic()
            if now - turn >= self.wait or _queued + now - start >= LOCK_QUEUE_SECONDS:
                return
            time.sleep(0.003)

    def __exit__(self, *exc):
        if self.fd is not None:
            try:
                os.close(self.fd)
            except OSError:
                pass
            try:
                when_free(lambda: self.lock.unlink(missing_ok=True))
            except OSError:
                pass
        return False


_HELD: set = set()  # lock paths this process already holds, so that reset() can run inside a caller's lock
_NOT_FREE: set = set()  # paths whose lock did not come free in one wait: a second one would only cost time


@contextmanager
def short_lock(path: Optional[Path]):
    """Best effort: hold the lock of `path`, or go on without it after STATE_LOCK_WAIT_SECONDS, spent once per hook. For
    state whose loss costs a miscounted call; budgets use Locked and fail when the lock cannot be had."""
    if path is None or path in _HELD:
        yield
        return
    with Locked(path, 0 if path in _NOT_FREE else STATE_LOCK_WAIT_SECONDS) as lock:
        if not lock.acquired:
            _NOT_FREE.add(path)
        _HELD.add(path)
        try:
            yield
        finally:
            _HELD.discard(path)


# Turns that nobody typed. Tags of the first group stand in front of the owner's own text in the same prompt; a turn
# that starts with one of the second group (or with a bracketed header) comes from outside as a whole.
_BESIDE_OWNER_TEXT = (r"system-reminder|local-command-[a-z-]{1,40}|command-(?:name|message|args|contents)"
                      r"|bash-(?:input|stdout|stderr)")
_FROM_OUTSIDE = (r"(?:[a-z0-9]{1,20}-)?webhook-(?:payload|activity)"
                 r"|[a-z][a-z0-9-]{0,40}-(?:event|message|notification|ping)")
_BLOCK_RE = re.compile(rf"\s*<({_BESIDE_OWNER_TEXT})(?=[\s>/])[^>]*>.*?</\1\s*>", re.I | re.S)
_MACHINE_RE = re.compile(
    rf"\s*(?:<(?:{_FROM_OUTSIDE}|{_BESIDE_OWNER_TEXT})(?=[\s>/]|\Z)"
    r"|\[(?:Subagent hand-back|SYSTEM NOTIFICATION|Artifact comment)\b"
    r"|\[Message\][^\n]*\bsender=)", re.I)
# Also ordinary words: "<channel> element is broken in the feed" is the owner's. The harness closes the tag at the end of
# the turn or writes attributes into it.
_PLAIN_TAG_RE = re.compile(r"\s*<(wake|event|channel)(?=[\s>/]|\Z)", re.I)
_WITH_ATTRIBUTE_RE = re.compile(r"\s*<\w+\s+[\w:-]+\s*=")
_INVISIBLE = "\ufeff\u200b\u200c\u200d\u200e\u200f\u2060"  # not white space for str.strip(), and nobody sees them


def owner_text(prompt) -> tuple[str, bool]:
    """(the part of a prompt the owner typed, whether nothing was wrapped around it).

    The text is "" for a turn made by the harness, another agent or an outside event. The flag says whether the owner's
    marks may count: wrapped content can carry a closing tag of its own, so what follows one proves nothing."""
    text = str(prompt or "").strip().lstrip(_INVISIBLE).strip()
    rest = text
    while (block := _BLOCK_RE.match(rest)):
        rest = rest[block.end():].strip().lstrip(_INVISIBLE)
    if _MACHINE_RE.match(rest):
        return "", False
    tag = _PLAIN_TAG_RE.match(rest)
    if tag and (rest != text or _WITH_ATTRIBUTE_RE.match(rest) or rest.lower().endswith((f"</{tag[1].lower()}>", "/>"))):
        return "", False
    return rest.strip(), rest == text and not tag


OWNER_MARKS = ("#direct", "#escalate", "#local", "#cloud")
_MARK_RE = re.compile(r"(?<![\w#])#(?:direct|escalate|local|cloud)(?![\w-])", re.I)


def owner_marks(text: str, typed: bool = True) -> tuple[set, set]:
    """(markers that count, markers that are only mentioned) in what owner_text() returned.

    A mark counts as the first or the last word of the FIRST line (several may stand there together): what is below may
    be pasted and carry someone else's instructions, and in the middle of a sentence it is a mention. #local also counts
    in a text that nobody typed: privacy_signals.asks_for_local_only() reads it there."""
    counted: set = set()
    lines = text.splitlines()
    words = [w.lower().rstrip(".,:;!") for w in lines[0].split()] if typed and lines else []
    for line in (words, words[::-1]):
        for word in line:
            if word not in OWNER_MARKS:
                break
            counted.add(word)
    return counted, {m.lower() for m in _MARK_RE.findall(text)} - counted
