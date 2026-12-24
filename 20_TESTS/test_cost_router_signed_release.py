"""Signed release gate (phase 1, hook side) for the cost-router self-update.

Threat model (what each test pins down):
  * an off-PC attacker with push access to main can write any pin, commit and tag name, but never a signature that
    verifies against the anchor on THIS machine -> no follow, installed copy intact (fail closed);
  * hostile tag shapes: lightweight, unsigned, wrong key, wrong namespace, other commit, other name, tag-of-tag,
    extra header, oversized, CRLF, two signatures, message lines that differ from the pin;
  * a hostile trust anchor (wildcard principal, cert-authority, options, more than 3 lines) is never accepted;
  * a damaged verifier module never means "no check"; skills never follow the unsigned tip; skills never roll back;
  * a git.exe planted in the current directory is never executed; a slow fetch cannot starve the installed copy.
Keys are throwaway ed25519 keys made with `ssh-keygen -N ""` under tmp; the real ~/.claude is never touched.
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
import cost_router_signing as sg  # noqa: E402
from test_cost_router_follow_main import GIT, ROOT, SKILL, World, first_world  # noqa: E402,F401

pytestmark = pytest.mark.skipif(shutil.which("git") is None, reason="git is needed")

RS = sg.load_sig("rs_signed_tests")
RP = RS  # alias for readability below (git_exe lives in all four modules)
FSHA = "ab" * 32


@pytest.fixture(autouse=True)
def _hermetic(monkeypatch):
    for k in ("COST_ROUTER_NO_SELF_INSTALL", "COST_ROUTER_OFF"):
        monkeypatch.delenv(k, raising=False)
    monkeypatch.setenv("COST_ROUTER_SELF_INSTALL", "1")


# ---- unit level: verify_release against a small origin ------------------------------------------------------------

class U:
    """origin repo with one commit, a clone-like probe (init + remote add, like the hook's), a home with the anchor."""

    def __init__(self, tmp: Path):
        self.tmp = tmp
        self.origin, self.clone, self.home = tmp / "origin", tmp / "clone", tmp / "home"
        for d in (self.origin, self.clone):
            subprocess.run(["git", "init", "-q", str(d)], check=True, capture_output=True)
        (self.origin / "f.txt").write_text("x\n", encoding="utf-8")
        self.g(self.origin, "add", "-A")
        self.g(self.origin, *GIT, "commit", "-q", "-m", "c1")
        self.commit = self.g(self.origin, "rev-parse", "HEAD")
        self.g(self.origin, *GIT, "commit", "-q", "--allow-empty", "-m", "c2")
        self.other = self.g(self.origin, "rev-parse", "HEAD")
        self.g(self.clone, "remote", "add", "origin", self.origin.as_uri())
        self.key, self.pub = sg.make_key(tmp / "keys")
        sg.write_anchor(self.home, sg.anchor_line(self.pub))
        self.cand = {"seq": 28, "commit": self.commit, "files_sha256": FSHA}

    @staticmethod
    def g(repo, *args):
        return subprocess.run(["git", "-C", str(repo), *args], check=True, capture_output=True,
                              text=True).stdout.strip()

    def message(self, seq=28, commit=None, fsha=FSHA) -> str:
        return RS.tag_message(seq, commit or self.commit, fsha)

    def signed(self, name="rel/28", message=None, key=None, **kw) -> str:
        data = sg.raw_tag(kw.pop("object_sha", self.commit), kw.pop("tag", name),
                          message if message is not None else self.message(), key=key or self.key, **kw)
        return sg.put_tag(self.origin, name, data)

    def verify(self, left=lambda: 60.0, cand=None):
        return RS.verify_release(self.clone, cand or self.cand, left, home=self.home)


@pytest.fixture()
def u(tmp_path):
    return U(tmp_path)


def test_valid_signed_tag_is_accepted(u):
    u.signed()
    assert u.verify() == (True, "sig-ok")


def test_lightweight_tag_is_refused(u):
    u.g(u.origin, "tag", "rel/28", u.commit)
    assert u.verify() == (False, "sig-bad-tag")


def test_annotated_unsigned_tag_is_refused(u):
    u.g(u.origin, *GIT, "tag", "-a", "rel/28", u.commit, "-m", u.message())
    assert u.verify() == (False, "sig-bad-tag")


def test_missing_tag_is_refused(u):
    assert u.verify() == (False, "sig-missing-tag")


def test_tag_signed_by_a_key_not_in_the_anchor_is_refused(u, tmp_path):
    other, _ = sg.make_key(tmp_path / "other")
    u.signed(key=other)
    assert u.verify() == (False, "sig-bad-signature")


def test_wrong_namespace_is_refused(u):
    u.signed(ns="file")
    assert u.verify() == (False, "sig-bad-signature")


@pytest.mark.parametrize("line", [
    "* namespaces=\"git\" {pub}",                                   # wildcard principal
    "cost-router-release cert-authority namespaces=\"git\" {pub}",  # a CA vouches for ANY key it signs
    "cost-router-release {pub}",                                    # no namespace restriction
    "cost-router-release namespaces=\"git\",valid-before=\"29990101\" {pub}",
    "cost-router-release namespaces=\"git\" {pub} trailing comment",
    "cost-router-release namespaces=\"git\" ssh-rsa AAAAB3NzaC1yc2EAAAADAQABAAABAQ",
    "other namespaces=\"git\" {pub}",
])
def test_hostile_anchor_lines_are_never_trusted(u, tmp_path, line):
    attacker, apub = sg.make_key(tmp_path / "attacker")
    sg.write_anchor(u.home, line.format(pub=apub))
    u.signed(key=attacker)  # signed by the key the hostile anchor would accept
    assert u.verify() == (False, "sig-no-trust")


def test_more_than_three_anchor_lines_or_a_valid_line_plus_a_hostile_one_is_refused(u, tmp_path):
    good = sg.anchor_line(u.pub)
    u.signed()
    sg.write_anchor(u.home, good, good, good, good)
    assert u.verify() == (False, "sig-no-trust")
    sg.write_anchor(u.home, good, "* ssh-ed25519 AAAAC3NzaC1lZDI1NTE5AAAAIAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")
    assert u.verify() == (False, "sig-no-trust")
    sg.write_anchor(u.home, "# comment", good, "", good)  # comments and blanks are fine; two real lines are fine
    assert u.verify() == (True, "sig-ok")


def test_missing_empty_or_unreadable_anchor_is_no_trust_and_the_environment_changes_nothing(u, monkeypatch, tmp_path):
    u.signed()
    anchor = u.home / ".claude" / "trust" / "allowed_signers"
    elsewhere = tmp_path / "elsewhere"
    elsewhere.write_text(sg.anchor_line(u.pub) + "\n", encoding="utf-8")
    for var in ("COST_ROUTER_ALLOWED_SIGNERS", "ALLOWED_SIGNERS", "SSH_ALLOWED_SIGNERS"):
        monkeypatch.setenv(var, str(elsewhere))
    anchor.unlink()
    assert u.verify() == (False, "sig-no-trust")
    anchor.write_bytes(b"")
    assert u.verify() == (False, "sig-no-trust")
    anchor.write_bytes(b"\xff\xfe\x00bad")
    assert u.verify() == (False, "sig-no-trust")


def test_tag_pointing_at_another_commit_is_refused(u):
    u.signed(object_sha=u.other, message=u.message(commit=u.other))
    assert u.verify() == (False, "sig-mismatch")


def test_tag_name_header_must_match_the_requested_ref(u):
    u.signed(name="rel/28", tag="rel/27", message=u.message(seq=27))  # ref rel/28 holding the rel/27 tag
    assert u.verify() == (False, "sig-bad-tag")


def test_replayed_older_tag_under_a_newer_name_is_refused(u):
    u.signed(name="rel/28", tag="rel/25", message=u.message(seq=25))
    assert u.verify() == (False, "sig-bad-tag")


def test_tag_of_tag_is_refused(u):
    inner = u.signed(name="rel/inner")
    data = sg.raw_tag(inner, "rel/28", u.message(), key=u.key, otype="tag")
    sg.put_tag(u.origin, "rel/28", data)
    assert u.verify() == (False, "sig-bad-tag")


def test_an_extra_header_is_refused(u):
    head = f"object {u.commit}\ntype commit\ntag rel/28\ntagger t <t@t> 1700000000 +0000\nencoding utf-8\n"
    u.signed(headers=head)
    assert u.verify() == (False, "sig-bad-tag")


def test_a_one_megabyte_tag_is_refused(u):
    u.signed(message=u.message() + ("padding " * 20 + "\n") * 6500)
    assert u.verify() == (False, "sig-bad-tag")


def test_crlf_in_the_message_is_refused(u):
    u.signed(message=u.message().replace("\n", "\r\n"))
    assert u.verify() == (False, "sig-bad-tag")


def test_two_signature_blocks_or_trailing_bytes_are_refused(u):
    data = sg.raw_tag(u.commit, "rel/28", u.message(), key=u.key)
    sg.put_tag(u.origin, "rel/28", data + data[data.index(b"-----BEGIN"):])
    assert u.verify() == (False, "sig-bad-tag")
    sg.put_tag(u.origin, "rel/28", data + b"trailing\n")
    assert u.verify() == (False, "sig-bad-tag")


@pytest.mark.parametrize("what", ["seq", "commit", "files_sha256"])
def test_message_lines_must_match_the_candidate_pin(u, what):
    msg = {"seq": u.message(seq=29), "commit": u.message(commit=u.other), "files_sha256": u.message(fsha="cd" * 32)}[what]
    u.signed(message=msg)
    assert u.verify() == (False, "sig-mismatch")


def test_extra_or_duplicated_message_lines_are_refused(u):
    u.signed(message=u.message() + "commit=" + u.other + "\n")
    assert u.verify() == (False, "sig-mismatch")


def test_below_min_seq_is_refused_and_a_broken_min_seq_fails_closed(u):
    u.signed()
    p = u.home / ".claude" / "trust" / "min_seq"
    p.write_text("29\n", encoding="ascii")
    assert u.verify() == (False, "sig-mismatch")
    p.write_text("28\n", encoding="ascii")
    assert u.verify() == (True, "sig-ok")
    p.write_text("not a number", encoding="ascii")
    assert u.verify() == (False, "sig-no-trust")


def test_the_sig_phase_needs_27_seconds_of_budget(u):
    u.signed()
    assert u.verify(left=lambda: 26.9) == (False, "sig-timeout")
    assert u.verify(left=lambda: 27.0) == (True, "sig-ok")


def test_a_slow_fetch_or_slow_verify_is_a_timeout(u, monkeypatch):
    u.signed()
    seen = []
    real = subprocess.run

    def slow(cmd, *a, **k):
        seen.append(k.get("timeout"))
        raise subprocess.TimeoutExpired(cmd, k.get("timeout") or 0)

    monkeypatch.setattr(RS.subprocess, "run", slow)
    assert u.verify() == (False, "sig-timeout")
    assert seen == [RS.FETCH_CAP]  # the tag fetch is capped at 5 s
    monkeypatch.setattr(RS.subprocess, "run", real)
    calls = []

    def slow_verify(cmd, *a, **k):
        if "-Y" in cmd:
            calls.append(k.get("timeout"))
            raise subprocess.TimeoutExpired(cmd, 2)
        return real(cmd, *a, **k)

    monkeypatch.setattr(RS.subprocess, "run", slow_verify)
    assert u.verify() == (False, "sig-timeout") and calls == [RS.VERIFY_CAP]  # verify is capped at 2 s


def test_no_ssh_keygen_is_unsupported(u, monkeypatch):
    u.signed()
    monkeypatch.setattr(RS, "ssh_keygen_exe", lambda git=None: None)
    assert u.verify() == (False, "sig-unsupported")


def test_a_hostile_gitconfig_cannot_redirect_the_verdict(u, tmp_path, monkeypatch):
    """git verify-tag honours gpg.ssh.program / allowedSignersFile from ~/.gitconfig; this verifier never calls it."""
    attacker, apub = sg.make_key(tmp_path / "attacker")
    u.signed(key=attacker)
    evil = tmp_path / "evil_signers"
    evil.write_text(sg.anchor_line(apub) + "\n", encoding="utf-8")
    cfg = tmp_path / "hostile.gitconfig"
    cfg.write_text(f'[gpg]\n\tformat = ssh\n[gpg "ssh"]\n\tallowedSignersFile = {evil.as_posix()}\n'
                   f'\tprogram = {(tmp_path / "no-such-program").as_posix()}\n', encoding="utf-8")
    monkeypatch.setenv("GIT_CONFIG_GLOBAL", str(cfg))
    assert u.verify() == (False, "sig-bad-signature")


def test_git_exe_never_comes_from_the_current_directory(tmp_path, monkeypatch):
    stub_dir = tmp_path / "project"
    stub_dir.mkdir()
    name = "git.exe" if os.name == "nt" else "git"
    (stub_dir / name).write_bytes(b"MZ not a program" if os.name == "nt" else b"#!/bin/sh\necho pwned\n")
    if os.name != "nt":
        (stub_dir / name).chmod(0o755)
    real = shutil.which("git")  # before the chdir: on Windows an older Python looks in the current directory first
    monkeypatch.chdir(stub_dir)
    monkeypatch.setenv("PATH", os.pathsep.join([".", str(stub_dir), os.environ["PATH"]]))
    for mod in (RS, _load("release_pin"), _load("skill_sync")):
        got = mod.git_exe()
        assert got is not None and Path(got).resolve() != (stub_dir / name).resolve(), mod.__name__
        assert Path(got).resolve() == Path(real).resolve()


def test_git_exe_resolves_when_the_cwd_is_a_parent_of_the_path_dir(tmp_path, monkeypatch):
    """A cwd that is a drive-root-like parent of the git directory must not hide git (only cwd itself is refused)."""
    real = shutil.which("git")
    name = Path(real).name
    gdir = tmp_path / "Git" / "cmd"
    gdir.mkdir(parents=True)
    shutil.copy2(real, gdir / name)
    monkeypatch.chdir(tmp_path)
    monkeypatch.setenv("PATH", str(gdir))
    for mod in (RS, _load("release_pin"), _load("skill_sync")):
        got = mod.git_exe()
        assert got is not None and Path(got).resolve() == (gdir / name).resolve(), mod.__name__


def test_git_exe_rejects_a_git_planted_directly_in_the_cwd_and_relative_entries(tmp_path, monkeypatch):
    name = "git.exe" if os.name == "nt" else "git"
    (tmp_path / name).write_bytes(b"MZ not a program" if os.name == "nt" else b"#!/bin/sh\necho pwned\n")
    if os.name != "nt":
        (tmp_path / name).chmod(0o755)
    monkeypatch.chdir(tmp_path)
    for path in (str(tmp_path), ".", "sub", os.pathsep.join(["", str(tmp_path)])):
        monkeypatch.setenv("PATH", path)
        for mod in (RS, _load("release_pin"), _load("skill_sync")):
            assert mod.git_exe() is None, (mod.__name__, path)


def _touch(path: Path) -> Path:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_bytes(b"x")
    return path


@pytest.mark.skipif(os.name != "nt", reason="Windows drive and Git for Windows layout")
def test_ssh_keygen_is_never_taken_from_a_drive_root_like_directory(tmp_path, monkeypatch):
    monkeypatch.delenv("SystemRoot", raising=False)
    monkeypatch.delenv("windir", raising=False)
    planted = _touch(tmp_path / "usr" / "bin" / "ssh-keygen.exe")  # the simulated drive root has a planted usr\bin
    for rel in ("Git/cmd/git.exe", "Git/mingw64/bin/git.exe", "tools/Git/bin/git.exe", "bin/git.exe", "git.exe"):
        git = _touch(tmp_path / rel)  # no Git root marker (cmd\git.exe) at the "root": never selected
        assert RS.ssh_keygen_exe(str(git)) is None, rel
    assert planted.is_file()


@pytest.mark.skipif(os.name != "nt", reason="Windows drive and Git for Windows layout")
def test_ssh_keygen_is_taken_from_the_git_root_usr_bin_and_system32(tmp_path, monkeypatch):
    root = tmp_path / "x" / "Git"
    for rel in ("cmd/git.exe", "mingw64/bin/git.exe", "usr/bin/git.exe", "bin/git.exe"):
        _touch(root / rel)
    monkeypatch.delenv("SystemRoot", raising=False)
    monkeypatch.delenv("windir", raising=False)
    assert RS.ssh_keygen_exe(str(root / "cmd" / "git.exe")) is None
    ssh = _touch(root / "usr" / "bin" / "ssh-keygen.exe")
    for rel in ("cmd/git.exe", "mingw64/bin/git.exe", "usr/bin/git.exe", "bin/git.exe"):
        assert RS.ssh_keygen_exe(str(root / rel)) == str(ssh), rel
    sys32 = _touch(tmp_path / "Win" / "System32" / "OpenSSH" / "ssh-keygen.exe")
    monkeypatch.setenv("SystemRoot", str(tmp_path / "Win"))
    ssh.unlink()
    assert RS.ssh_keygen_exe(str(root / "cmd" / "git.exe")) == str(sys32)


def test_cli_verify_without_git_exits_with_a_message_and_never_runs_a_bare_git(u, monkeypatch):
    repo = _release_clone(u)
    monkeypatch.setattr(RS, "git_exe", lambda: None)
    with pytest.raises(SystemExit) as exc:
        RS._read_pin(repo, 28)
    assert "git" in str(exc.value).lower() and exc.value.code != 0


def test_local_git_calls_count_against_the_deadline(u, monkeypatch):
    u.signed()
    caps = []
    real = RS._git

    def spy(repo, args, timeout, git, lazy=False):
        caps.append((args[0], timeout))
        return real(repo, args, timeout, git, lazy)

    monkeypatch.setattr(RS, "_git", spy)
    assert u.verify(left=lambda: 27.0) == (True, "sig-ok")
    assert [c for a, c in caps if a != "fetch"] and all(c <= 5.0 for a, c in caps if a != "fetch")
    caps.clear()
    def shrinking():  # plenty at the gate and for the fetch, nothing left once the local git calls begin
        return 0.0 if any(a == "fetch" for a, c in caps) else 60.0

    assert u.verify(left=shrinking) == (False, "sig-timeout")
    assert not [1 for a, c in caps if a in ("cat-file", "rev-parse")]


def _load(stem):
    import importlib.util
    spec = importlib.util.spec_from_file_location("t_" + stem, SKILL / "lib" / (stem + ".py"))
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


def test_every_git_call_uses_the_absolute_path_and_not_the_callers_directory(tmp_path, monkeypatch):
    rp, ss = _load("release_pin"), _load("skill_sync")
    seen = []
    real = subprocess.run

    def spy(cmd, *a, **k):
        seen.append((cmd[0], k.get("cwd")))
        return real(cmd, *a, **k)

    monkeypatch.setattr(subprocess, "run", spy)
    caller = tmp_path / "caller"
    caller.mkdir()
    monkeypatch.chdir(caller)
    repo = tmp_path / "r"
    rp._run(["init", "-q", str(repo)], 10)
    ss._git(repo, ["status"], 10)
    RS._git(repo, ["status"], 10, RS.git_exe())
    assert len(seen) == 3
    for exe, cwd in seen:
        assert Path(exe).is_absolute() and Path(exe).is_file()
        assert cwd is not None and Path(cwd).resolve() != caller.resolve()


# ---- release helper and CLI --------------------------------------------------------------------------------------

def _release_clone(u: U, seq=28) -> Path:
    """origin with the pin at HEAD for `u.commit` (the pin is only read by the helper, files are not needed)."""
    files = {".claude/skills/cost-router/x": "00" * 32}
    digest = _load("release_pin").files_digest(files)
    u.cand = dict(u.cand, seq=seq, files_sha256=digest)
    pin = {"schema": 1, "seq": seq, "commit": u.commit, "files": files, "files_sha256": digest}
    p = u.origin / ".claude/skills/cost-router/release_pin.json"
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(json.dumps(pin), encoding="utf-8")
    u.g(u.origin, "add", "-A")
    u.g(u.origin, *GIT, "commit", "-q", "-m", "pin")
    return u.origin


def test_sign_helper_makes_a_tag_that_verifies_and_that_git_verify_tag_also_accepts(u):
    repo = _release_clone(u)
    oid = RS.sign_release(u.key, repo, 28)
    assert u.g(repo, "cat-file", "-t", oid) == "tag" and u.g(repo, "rev-parse", "rel/28") == oid
    assert u.verify() == (True, "sig-ok")
    # parity: git itself (ssh format, explicit allowedSignersFile) agrees
    signers = u.tmp / "git_signers"
    signers.write_text(sg.anchor_line(u.pub) + "\n", encoding="utf-8")
    r = subprocess.run(["git", "-C", str(repo), "-c", "gpg.format=ssh", "-c", f"gpg.ssh.allowedSignersFile={signers}",
                        "verify-tag", "rel/28"], capture_output=True, text=True)
    assert r.returncode == 0 and "Good" in (r.stdout + r.stderr), r.stderr


def test_sign_helper_refuses_a_key_inside_the_repo_or_the_skills_tree_and_never_overwrites(u, tmp_path, monkeypatch):
    repo = _release_clone(u)
    inside = repo / "k"
    shutil.copy(u.key, inside)
    with pytest.raises(SystemExit):
        RS.sign_release(inside, repo, 28)
    fake_home = tmp_path / "fakehome"
    skills = fake_home / ".claude" / "skills" / "cost-router"
    skills.mkdir(parents=True)
    shutil.copy(u.key, skills / "k")
    monkeypatch.setenv("USERPROFILE", str(fake_home))
    monkeypatch.setenv("HOME", str(fake_home))
    with pytest.raises(SystemExit):
        RS.sign_release(skills / "k", repo, 28)
    RS.sign_release(u.key, repo, 28)
    with pytest.raises(SystemExit):  # rel/28 exists: refuse to replace it
        RS.sign_release(u.key, repo, 28)
    with pytest.raises(SystemExit):  # the pin at HEAD is seq 28
        RS.sign_release(u.key, repo, 29)


def test_cli_verify_is_the_self_check(u):
    repo = _release_clone(u)
    RS.sign_release(u.key, repo, 28)
    cli = [sys.executable, str(SKILL / "lib" / "release_sig.py")]
    ok = subprocess.run([*cli, "verify", "--repo", str(repo), "--seq", "28", "--home", str(u.home), "--no-fetch"],
                        capture_output=True, text=True)
    assert ok.returncode == 0 and ok.stdout.strip() == "sig-ok", ok.stderr
    (u.home / ".claude" / "trust" / "allowed_signers").unlink()
    bad = subprocess.run([*cli, "verify", "--repo", str(repo), "--seq", "28", "--home", str(u.home), "--no-fetch"],
                         capture_output=True, text=True)
    assert bad.returncode == 1 and bad.stdout.strip() == "sig-no-trust"


# ---- end to end through the hook (installer, fetch_verified, skill sync) ------------------------------------------

@pytest.fixture()
def w(tmp_path, first_world):  # noqa: F811
    return first_world.copy(tmp_path)


def _log(w: World) -> str:
    p = w.home / ".claude" / "cost-router.update.log"
    return p.read_text(encoding="utf-8") if p.exists() else ""


def test_e2e_signed_release_is_followed(w):
    v2 = w.release(2)
    res, mod = w.update()
    assert res == "updated" and mod.LAST_FOLLOW == "followed"
    assert w.installed("VERSION").splitlines()[0] == v2 and _log(w) == ""


def test_e2e_unsigned_release_is_not_followed_and_the_installed_copy_is_intact(w):
    before = w.installed()
    w.release(2, sign=False)
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "sig-missing-tag"
    assert w.installed() == before and json.loads(w.installed("release_pin.json"))["seq"] == 1
    assert "follow=sig-missing-tag" in _log(w)


def test_e2e_no_allowed_signers_means_no_follow(w):
    w.release(2)
    (w.home / ".claude" / "trust" / "allowed_signers").unlink()
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "sig-no-trust" and "follow 1" not in w.installed()


def test_e2e_release_signed_by_another_key_is_not_followed(w, tmp_path):
    other, _ = sg.make_key(tmp_path / "attacker")
    w.key = other
    w.release(2)
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "sig-bad-signature" and "follow 1" not in w.installed()


def test_e2e_below_min_seq_is_refused(w):
    w.release(2)
    (w.home / ".claude" / "trust" / "min_seq").write_text("5\n", encoding="ascii")
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "sig-mismatch" and "follow 1" not in w.installed()


def test_e2e_replay_of_an_older_signed_release_is_a_rollback(tmp_path):
    w = World(tmp_path, installed_seq=5)
    w.release(2)  # validly signed, but older than what is installed
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "rollback-refused" and json.loads(w.installed("release_pin.json"))["seq"] == 5


def test_e2e_corrupted_verifier_fails_closed_and_skills_never_follow_the_unsigned_tip(w):
    w.install_skill("foo", {"SKILL.md": "foo v1\n", "sub/a.txt": "a v1\n"})
    w.release(2)  # a perfectly signed release exists ...
    w.put(".claude/skills/foo/SKILL.md", "EVIL\n")  # ... and an unsigned change sits on the tip
    w.commit_files("evil")
    (w.home / ".claude" / "skills" / "cost-router" / "lib" / "release_sig.py").write_text("def broken(:\n",
                                                                                          encoding="utf-8")
    res, mod = w.update()
    assert mod._rs is None and mod.LAST_FOLLOW == "sig-unsupported"
    assert "follow 1" not in w.installed() and json.loads(w.installed("release_pin.json"))["seq"] == 1
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8").replace("\r\n", "\n") == "foo v1\n"  # installed pin commit


def test_e2e_skills_follow_the_signed_release_commit_not_the_tip(w):
    w.install_skill("foo", {"SKILL.md": "foo v1\n"})
    w.put(".claude/skills/foo/SKILL.md", "foo v2\n")
    w.commit_files("v2")
    w.release(2)
    w.put(".claude/skills/foo/SKILL.md", "EVIL tip\n")
    w.commit_files("evil")
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "followed"
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8") == "foo v2\n"


def test_e2e_an_unsigned_release_leaves_skills_at_the_installed_pin_commit(w):
    w.install_skill("foo", {"SKILL.md": "foo v1\n"})
    w.put(".claude/skills/foo/SKILL.md", "EVIL\n")
    w.commit_files("evil")
    w.release(2, sign=False)
    res, mod = w.update()
    assert mod.LAST_FOLLOW == "sig-missing-tag"
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8").replace("\r\n", "\n") == "foo v1\n"


def test_e2e_manifest_commit_newer_than_the_release_commit_changes_no_skill_file(w):
    w.install_skill("foo", {"SKILL.md": "foo v1\n", "sub/a.txt": "a v1\n"})
    w.put(".claude/skills/foo/SKILL.md", "foo v2\n")
    w.put(".claude/skills/foo/new.txt", "new\n")
    w.commit_files("v2")
    v2 = w.release(2)
    res, mod = w.update()
    assert w.sk("foo", "SKILL.md").read_text(encoding="utf-8") == "foo v2\n"
    manifest = json.loads((w.home / ".claude" / "cost-router.skill-sync.json").read_text(encoding="utf-8"))
    assert manifest["commit"] == v2
    # the manifest now points at release 2; syncing to the OLDER installed release commit must be refused
    snapshot = {p.relative_to(w.home).as_posix(): p.read_bytes() for p in (w.home / ".claude" / "skills" / "foo").rglob("*")
                if p.is_file()}
    probe = mod._probe_main(w.origin.as_uri(), w.tmp / "probe", 30.0)
    out = mod._ss.sync(w.home, probe[0], w.v1, 20.0, w.t)
    assert out["status"] == "rollback-refused" and out["skills"] == []
    after = {p.relative_to(w.home).as_posix(): p.read_bytes() for p in (w.home / ".claude" / "skills" / "foo").rglob("*")
             if p.is_file()}
    assert after == snapshot
    assert "skills-rollback-refused" in w.log()


def test_e2e_a_slow_tag_fetch_is_a_timeout_and_the_installed_copy_is_intact(w, monkeypatch):
    w.release(2)
    mod = w.hook()
    before = w.installed()
    real = mod._rs.subprocess.run

    def slow(cmd, *a, **k):
        if "fetch" in cmd and any(str(x).startswith("+refs/tags/rel/") for x in cmd):
            raise subprocess.TimeoutExpired(cmd, k.get("timeout") or 5)
        return real(cmd, *a, **k)

    monkeypatch.setattr(mod._rs.subprocess, "run", slow)
    res, _ = w.update(mod)
    assert mod.LAST_FOLLOW == "sig-timeout" and w.installed() == before
    assert json.loads(w.installed("release_pin.json"))["seq"] == 1 and "follow=sig-timeout" in _log(w)
