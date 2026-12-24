#!/usr/bin/env python3
"""Signed release gate for the cost-router self-update (phase 1, hook side). Stdlib only.

A release is only followed if main's pin (seq N, commit C, files_sha256 F) is backed by an annotated git tag
`rel/N` whose object is C, whose message carries exactly `cost-router-release seq=N`, `commit=C`,
`files_sha256=F`, and whose SSH signature (namespace `git`, principal `cost-router-release`) verifies against the
trust anchor on THIS machine: %USERPROFILE%\\.claude\\trust\\allowed_signers (fixed path derived from the home
directory, no environment override). Verification is `ssh-keygen -Y verify` on the exact tag payload, with the
tool resolved by absolute path; `git verify-tag` is never used (git config can redirect it). The anchor is parsed
strictly and ssh-keygen only ever sees the parsed copy. Nothing is executed from the fetched repository.

Codes (verify_release returns (ok, code)): sig-ok, sig-no-trust, sig-unsupported, sig-missing-tag, sig-bad-tag,
sig-bad-signature, sig-mismatch, sig-timeout.

Release procedure (the owner's machine holds the private key OUTSIDE ~/.claude/skills and outside any clone):
    python release_pin.py generate --repo <clone> --commit <sha> --seq N      # commit the pin alone, push main
    python release_sig.py sign   --key <private key> --repo <clone> --seq N   # builds the tag, signs, creates rel/N
    python release_sig.py verify --repo <clone> --seq N --no-fetch            # self-check before pushing
    git push origin refs/tags/rel/N
Optional kill switch: ~/.claude/trust/min_seq (one integer); a candidate seq below it is refused (sig-mismatch).
"""
from __future__ import annotations

import argparse
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

PRINCIPAL = "cost-router-release"
NAMESPACE = "git"
MAX_ANCHOR_LINES = 3
MAX_TAG_BYTES = 4096
# The sig phase starts only with this much budget left: about 7 s for the phase itself (fetch <= 5 s, verify <= 2 s,
# the local git calls are capped by what remains) and the 20 s that _install_pinned() needs to start at all. The
# local calls count against the deadline, but nothing reserves the 20 s: when the phase is slow the install step
# reports "timeout" and the installed copy stays untouched.
MIN_LEFT = 27.0
FETCH_CAP = 5.0
VERIFY_CAP = 2.0
_HEX40 = re.compile(r"[0-9a-f]{40}")
_HEX64 = re.compile(r"[0-9a-f]{64}")
_ANCHOR_LINE = re.compile(
    r'cost-router-release namespaces="git" (?:ssh-ed25519|sk-ssh-ed25519@openssh\.com) [A-Za-z0-9+/]{20,}={0,2}')
_BEGIN = "-----BEGIN SSH SIGNATURE-----"
_END = "-----END SSH SIGNATURE-----"
_TAGGER = re.compile(r"tagger [^\n\r\x00]+ \d+ [+-]\d{4}")


# ---- tool resolution (C9) ---------------------------------------------------------------------------------------

def _under(path: Path, base: Path) -> bool:
    try:
        p, b = path.resolve(), base.resolve()
    except OSError:
        return True  # cannot tell: treat as unsafe
    return p == b or b in p.parents


def _which(name: str, dirs: list[str]) -> str | None:
    """shutil.which() without its look into the current directory: on Windows it starts there, so a git.exe planted in a
    project would hide the real one."""
    names = [name + ext for ext in os.environ.get("PATHEXT", ".EXE").split(os.pathsep) if ext] if os.name == "nt" else [name]
    return next((path for path in (os.path.join(d, n) for d in dirs for n in names)
                 if os.path.isfile(path) and os.access(path, os.X_OK)), None)


def git_exe() -> str | None:
    """Absolute path of git from PATH. Refused: PATH entries that are relative (including ".") or that ARE the
    current directory (CreateProcess and shutil.which on Windows consult the current directory first, so a git.exe
    planted in a project root would otherwise run); a result whose parent directory is the current directory is
    refused too. Entries merely located under the current directory are fine (cwd may be a drive root). Same logic
    in release_pin.py, release_sig.py and skill_sync.py (each module stays self-contained)."""
    try:
        cwd = os.path.normcase(str(Path.cwd().resolve()))
    except OSError:
        return None
    dirs = []
    for d in os.environ.get("PATH", "").split(os.pathsep):
        if not d or not Path(d).is_absolute():
            continue
        try:
            here = os.path.normcase(str(Path(d).resolve()))
        except OSError:
            continue
        if here != cwd:
            dirs.append(d)
    found = _which("git", dirs)
    if not found:
        return None
    p = Path(found)
    if not p.is_absolute():
        return None
    try:
        if os.path.normcase(str(p.resolve().parent)) == cwd:
            return None
    except OSError:
        return None
    return str(p)


_GIT_ARCH_DIRS = ("mingw64", "mingw32", "clangarm64", "ucrt64", "clang64")


def git_for_windows_root(git: str | None) -> Path | None:
    r"""The Git for Windows root that `git` belongs to, or None. Only these layouts count (the root is computed, never
    searched by walking up): <root>\cmd\git.exe, <root>\bin\git.exe, <root>\usr\bin\git.exe and
    <root>\{mingw64,mingw32,clangarm64,ucrt64,clang64}\bin\git.exe. The root must contain cmd\git.exe (every
    Git for Windows install has it) and must not be a drive root or a filesystem root."""
    if not git:
        return None
    g = Path(git)
    parent = g.parent
    if parent.name.lower() == "cmd":
        root = parent.parent
    elif parent.name.lower() == "bin":
        grand = parent.parent
        root = grand.parent if grand.name.lower() in (*_GIT_ARCH_DIRS, "usr") else grand
    else:
        return None
    if root == root.parent or str(root) == root.anchor:
        return None  # never a drive root: C:\usr\bin is not a Git installation
    try:
        if not (root / "cmd" / "git.exe").is_file():
            return None
    except OSError:
        return None
    return root


def ssh_keygen_exe(git: str | None = None) -> str | None:
    r"""ssh-keygen by absolute path, from two places only: <GitRoot>\usr\bin\ssh-keygen.exe (see
    git_for_windows_root; no walking up towards the drive root), then %SystemRoot%\System32\OpenSSH\ssh-keygen.exe
    (then fixed POSIX dirs on non-Windows). Otherwise None, which the caller reports as sig-unsupported."""
    cands: list[Path] = []
    root_git = git_for_windows_root(git)
    if root_git is not None:
        cands.append(root_git / "usr" / "bin" / "ssh-keygen.exe")
    root = os.environ.get("SystemRoot") or os.environ.get("windir")
    if root:
        cands.append(Path(root) / "System32" / "OpenSSH" / "ssh-keygen.exe")
    if os.name != "nt":
        cands += [Path("/usr/bin/ssh-keygen"), Path("/bin/ssh-keygen"), Path("/usr/local/bin/ssh-keygen")]
    for c in cands:
        try:
            if c.is_file():
                return str(c)
        except OSError:
            continue
    return None


def _git(repo: Path, args: list[str], timeout: float, git: str, lazy: bool = False) -> subprocess.CompletedProcess:
    env = dict(os.environ, GIT_TERMINAL_PROMPT="0")
    if not lazy:
        env["GIT_NO_LAZY_FETCH"] = "1"
    repo = Path(repo).resolve()  # -C and cwd must name the same absolute directory
    return subprocess.run([git, "-c", "protocol.ext.allow=never", "-C", str(repo), *args], cwd=str(repo),
                          capture_output=True, timeout=max(1.0, timeout), stdin=subprocess.DEVNULL, env=env)


# ---- trust anchor (C5, C11) -------------------------------------------------------------------------------------

def trust_dir(home) -> Path:
    return Path(home) / ".claude" / "trust"


def parse_anchor(raw: bytes) -> list[str] | None:
    """The accepted anchor lines, or None. At most 3 non-comment lines, each exactly
    `cost-router-release namespaces="git" (ssh-ed25519|sk-ssh-ed25519@openssh.com) <base64>`; anything else
    (wildcard principal, cert-authority, options, trailing text, another key type) makes the whole file untrusted."""
    if len(raw) > 8192:
        return None
    try:
        text = raw.decode("utf-8")
    except UnicodeDecodeError:
        return None
    if "\x00" in text:
        return None
    lines = [ln.strip() for ln in text.splitlines()]
    lines = [ln for ln in lines if ln and not ln.startswith("#")]
    if not lines or len(lines) > MAX_ANCHOR_LINES:
        return None
    if not all(_ANCHOR_LINE.fullmatch(ln) for ln in lines):
        return None
    return lines


def _min_seq(home) -> int | None | bool:
    """None when there is no min_seq file, an int when valid, False when the file exists but is unusable."""
    p = trust_dir(home) / "min_seq"
    try:
        raw = p.read_bytes()
    except FileNotFoundError:
        return None
    except OSError:
        return False
    try:
        val = int(raw.decode("ascii").strip())
    except ValueError:
        return False
    return val if val >= 0 else False


# ---- the tag ----------------------------------------------------------------------------------------------------

def tag_message(seq: int, commit: str, files_sha256: str) -> str:
    return f"{PRINCIPAL} seq={seq}\ncommit={commit}\nfiles_sha256={files_sha256}\n"


def _parse_tag(raw: bytes, seq: int, cand: dict) -> tuple[bytes, bytes] | str:
    """(payload, signature armor) of a well-formed tag, else the failure code."""
    if len(raw) > MAX_TAG_BYTES or b"\x00" in raw or b"\r" in raw:
        return "sig-bad-tag"
    try:
        text = raw.decode("utf-8")
    except UnicodeDecodeError:
        return "sig-bad-tag"
    if text.count(_BEGIN) != 1 or not text.endswith("\n" + _END + "\n") or text.count(_END) != 1:
        return "sig-bad-tag"
    cut = text.index(_BEGIN)
    payload, armor = text[:cut], text[cut:]
    if not payload.endswith("\n"):
        return "sig-bad-tag"
    head, sep, message = payload.partition("\n\n")
    if not sep:
        return "sig-bad-tag"
    hl = head.split("\n")
    if len(hl) != 4 or not _TAGGER.fullmatch(hl[3]):
        return "sig-bad-tag"  # exactly object, type, tag, tagger in this order: no extra headers, no tag-of-tag
    if not re.fullmatch(r"object [0-9a-f]{40}", hl[0]) or hl[1] != "type commit" or hl[2] != f"tag rel/{seq}":
        return "sig-bad-tag"
    if hl[0] != f"object {cand['commit']}":
        return "sig-mismatch"
    want = tag_message(seq, cand["commit"], cand["files_sha256"]).splitlines()
    got = [ln for ln in message.split("\n") if ln.strip()]
    if sorted(got) != sorted(want):  # the three lines, each exactly once, nothing else
        return "sig-mismatch"
    return payload.encode("utf-8"), armor.encode("ascii")


def verify_release(repo, cand_pin: dict, left=lambda: 60.0, home=None, fetch: bool = True) -> tuple[bool, str]:
    """Is the release described by `cand_pin` backed by a valid signed tag? (ok, code); never raises."""
    try:
        return _verify(Path(repo), cand_pin, left, Path(home) if home else Path.home(), fetch)
    except subprocess.TimeoutExpired:
        return False, "sig-timeout"
    except (OSError, ValueError, KeyError, TypeError):
        return False, "sig-bad-tag"


def _verify(repo: Path, cand: dict, left, home: Path, fetch: bool) -> tuple[bool, str]:
    seq = cand.get("seq")
    if not isinstance(seq, int) or isinstance(seq, bool) or seq < 1:
        return False, "sig-bad-tag"
    commit, fsha = cand.get("commit"), cand.get("files_sha256")
    if not (isinstance(commit, str) and _HEX40.fullmatch(commit) and isinstance(fsha, str) and _HEX64.fullmatch(fsha)):
        return False, "sig-bad-tag"
    if left() < MIN_LEFT:
        return False, "sig-timeout"
    ms = _min_seq(home)
    if ms is False:
        return False, "sig-no-trust"
    if ms is not None and seq < ms:
        return False, "sig-mismatch"
    try:
        lines = parse_anchor((trust_dir(home) / "allowed_signers").read_bytes())
    except OSError:
        return False, "sig-no-trust"
    if lines is None:
        return False, "sig-no-trust"
    git = git_exe()
    ssh = ssh_keygen_exe(git)
    if git is None or ssh is None:
        return False, "sig-unsupported"
    tag = f"rel/{seq}"

    def cap() -> float:  # the local git calls count against the deadline: min(5, what remains)
        rem = left()
        if rem <= 0:
            raise subprocess.TimeoutExpired("git", 0)
        return min(5.0, rem)

    if fetch:
        try:
            r = _git(repo, ["fetch", "-q", "--no-tags", "origin", f"+refs/tags/{tag}:refs/tags/{tag}"],
                     min(FETCH_CAP, left()), git, lazy=True)
        except subprocess.TimeoutExpired:
            return False, "sig-timeout"
        if r.returncode:
            return False, "sig-missing-tag"
    r = _git(repo, ["rev-parse", "--verify", "-q", f"refs/tags/{tag}"], cap(), git)
    oid = r.stdout.decode("ascii", "replace").strip()
    if r.returncode or not _HEX40.fullmatch(oid):
        return False, "sig-missing-tag"
    kind = _git(repo, ["cat-file", "-t", oid], cap(), git).stdout.decode("ascii", "replace").strip()
    if kind != "tag":
        return False, "sig-bad-tag"  # lightweight tag (commit) or anything else
    size = _git(repo, ["cat-file", "-s", oid], cap(), git).stdout.decode("ascii", "replace").strip()
    if not size.isdigit() or int(size) > MAX_TAG_BYTES:
        return False, "sig-bad-tag"
    r = _git(repo, ["cat-file", "tag", oid], cap(), git)
    if r.returncode:
        return False, "sig-bad-tag"
    parsed = _parse_tag(r.stdout, seq, cand)
    if isinstance(parsed, str):
        return False, parsed
    payload, armor = parsed
    tmp = Path(tempfile.mkdtemp(prefix="cost-router-sig-"))
    try:
        (tmp / "allowed_signers").write_text("\n".join(lines) + "\n", encoding="utf-8", newline="\n")
        (tmp / "tag.sig").write_bytes(armor)
        try:
            v = subprocess.run([ssh, "-Y", "verify", "-f", str(tmp / "allowed_signers"), "-I", PRINCIPAL, "-n",
                                NAMESPACE, "-s", str(tmp / "tag.sig")], input=payload, cwd=str(tmp),
                               capture_output=True, timeout=max(1.0, min(VERIFY_CAP, left())))
        except subprocess.TimeoutExpired:
            return False, "sig-timeout"
        if v.returncode == 0:
            return True, "sig-ok"
        err = v.stderr.decode("utf-8", "replace").lower()
        if "unknown option" in err or "illegal option" in err or "invalid option" in err or err.startswith("usage"):
            return False, "sig-unsupported"
        return False, "sig-bad-signature"
    finally:
        shutil.rmtree(tmp, ignore_errors=True)


# ---- release helper: build the tag bytes, sign, create the ref ---------------------------------------------------

def _key_is_safe(key: Path, repo: Path) -> str | None:
    """A reason to refuse, or None. The key must never live inside the clone or any synced skill tree."""
    try:
        k = key.resolve()
    except OSError:
        return "key path not resolvable"
    if not k.is_file():
        return "key is not a file"
    for base in (repo, Path.home() / ".claude" / "skills"):
        if _under(k, base):
            return f"refusing a key under {base}"
    return None


def sign_release(key, repo, seq: int, now: float | None = None) -> str:
    """Create refs/tags/rel/<seq> in the local clone `repo` from the pin committed at HEAD. Returns the tag oid."""
    repo, key = Path(repo).resolve(), Path(key)
    why = _key_is_safe(key, repo)
    if why:
        raise SystemExit(why)
    git = git_exe()
    ssh = ssh_keygen_exe(git)
    if git is None or ssh is None:
        raise SystemExit("git or ssh-keygen not found")
    import json
    raw = _git(repo, ["cat-file", "blob", "HEAD:.claude/skills/cost-router/release_pin.json"], 10, git).stdout
    pin = json.loads(raw.decode("utf-8"))
    if pin.get("seq") != seq:
        raise SystemExit(f"the pin at HEAD has seq {pin.get('seq')}, not {seq}")
    commit, fsha = pin["commit"], pin["files_sha256"]
    if not (_HEX40.fullmatch(commit) and _HEX64.fullmatch(fsha)):
        raise SystemExit("bad pin")
    if _git(repo, ["cat-file", "-t", commit], 10, git).stdout.strip() != b"commit":
        raise SystemExit("the pinned commit is not in this clone")
    ts = int(time.time() if now is None else now)
    payload = (f"object {commit}\ntype commit\ntag rel/{seq}\ntagger {PRINCIPAL} <noreply@cost-router.invalid> "
               f"{ts} +0000\n\n{tag_message(seq, commit, fsha)}")
    tmp = Path(tempfile.mkdtemp(prefix="cost-router-sign-"))
    try:
        f = tmp / "payload"
        f.write_bytes(payload.encode("utf-8"))
        r = subprocess.run([ssh, "-Y", "sign", "-n", NAMESPACE, "-f", str(key.resolve()), str(f)], cwd=str(tmp),
                           capture_output=True, timeout=30, stdin=subprocess.DEVNULL)
        sigf = tmp / "payload.sig"
        if r.returncode or not sigf.is_file():
            raise SystemExit("ssh-keygen -Y sign failed: " + r.stderr.decode("utf-8", "replace").strip()[:200])
        tag_bytes = payload.encode("utf-8") + sigf.read_bytes().replace(b"\r\n", b"\n")
    finally:
        shutil.rmtree(tmp, ignore_errors=True)
    m = subprocess.run([git, "-C", str(repo), "mktag"], input=tag_bytes, capture_output=True, timeout=30,
                       cwd=str(repo))
    oid = m.stdout.decode("ascii", "replace").strip()
    if m.returncode or not _HEX40.fullmatch(oid):
        raise SystemExit("git mktag refused the tag: " + m.stderr.decode("utf-8", "replace").strip()[:200])
    u = subprocess.run([git, "-C", str(repo), "update-ref", f"refs/tags/rel/{seq}", oid, ""], capture_output=True,
                       timeout=30, cwd=str(repo))  # the empty old value: never overwrite an existing tag
    if u.returncode:
        raise SystemExit("update-ref failed (tag exists?): " + u.stderr.decode("utf-8", "replace").strip()[:200])
    return oid


def _read_pin(repo: Path, seq: int) -> dict:
    import importlib.util
    spec = importlib.util.spec_from_file_location("cost_router_release_pin_cli", Path(__file__).with_name("release_pin.py"))
    rp = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(rp)
    git = git_exe()
    if git is None:
        raise SystemExit("git not found on PATH (relative or current-directory entries are ignored)")
    raw = _git(repo, ["cat-file", "blob", f"HEAD:{rp.PIN_REPO_PATH}"], 10, git).stdout
    pin = rp.parse_pin(raw)
    if pin["seq"] != seq:
        raise SystemExit(f"the pin at HEAD has seq {pin['seq']}, not {seq}")
    return pin


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description="Signed release gate: self-check and release helper.")
    sub = ap.add_subparsers(dest="cmd", required=True)
    v = sub.add_parser("verify", help="check rel/<seq> against the local trust anchor (C13 self-check)")
    v.add_argument("--repo", required=True)
    v.add_argument("--seq", type=int, required=True)
    v.add_argument("--home", help="tests only; default is the current user's home")
    v.add_argument("--no-fetch", action="store_true", help="use the local tag (before it is pushed)")
    s = sub.add_parser("sign", help="build the tag for the pin at HEAD, sign it, create refs/tags/rel/<seq>")
    s.add_argument("--key", required=True)
    s.add_argument("--repo", required=True)
    s.add_argument("--seq", type=int, required=True)
    a = ap.parse_args(argv)
    if a.cmd == "verify":
        pin = _read_pin(Path(a.repo), a.seq)
        ok, code = verify_release(a.repo, pin, lambda: 60.0, home=a.home, fetch=not a.no_fetch)
        print(code)
        return 0 if ok else 1
    oid = sign_release(a.key, a.repo, a.seq)
    print(f"refs/tags/rel/{a.seq} -> {oid}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
