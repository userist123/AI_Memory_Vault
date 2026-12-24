"""Tests for 30_SCRIPTS/skills/skill_manifest.py (build / verify / repair).

Everything runs in pytest temp dirs: a throw-away git repo plays the vault, a temp dir plays the
owner's home. The real home is never read or written.
"""
from __future__ import annotations

import importlib.util
import json
import os
import subprocess
import sys
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[1]
SCRIPT = REPO / "30_SCRIPTS" / "skills" / "skill_manifest.py"


def _load():
    spec = importlib.util.spec_from_file_location("skill_manifest", SCRIPT)
    mod = importlib.util.module_from_spec(spec)
    sys.modules["skill_manifest"] = mod
    spec.loader.exec_module(mod)
    return mod


sm = _load()

_ENV = {
    "GIT_AUTHOR_NAME": "t", "GIT_AUTHOR_EMAIL": "t@example.invalid",
    "GIT_COMMITTER_NAME": "t", "GIT_COMMITTER_EMAIL": "t@example.invalid",
    "GIT_AUTHOR_DATE": "2026-12-01T10:00:00+00:00", "GIT_COMMITTER_DATE": "2026-12-01T10:00:00+00:00",
}


def git(repo, *args):
    env = {**os.environ, **_ENV}
    out = subprocess.run(["git", "-C", str(repo), "-c", "core.autocrlf=false", *args], capture_output=True, env=env, check=True)
    return out.stdout.decode().strip()


TARGETS = {
    "schema": 1,
    "paths": {"claude": "{home}/.claude/skills", "codex": "{home}/.codex/skills",
              "gemini": "{home}/.gemini/skills", "antigravity": "{home}/.gemini/config/skills"},
    "installs": {
        "claude": {"alpha": {"source": ".claude/skills"}, "beta": {"source": ".claude/skills"}},
        "codex": {"alpha": {"source": ".claude/skills", "managed_by": "build_provider_skills.py"}},
        "gemini": {"gam": {"source": ".agents/skills"}},
        "antigravity": {"gam": {"source": ".agents/skills"}},
    },
}


@pytest.fixture()
def vault(tmp_path):
    repo = tmp_path / "vault"
    repo.mkdir()
    git(repo, "init", "-q")
    files = {
        ".claude/skills/alpha/SKILL.md": b"---\nname: alpha\n---\nPlain skill.\n",
        ".claude/skills/alpha/lib/run.py": b"print('hi')\r\nprint('x')\n",
        ".claude/skills/beta/SKILL.md": b"---\nname: beta\n---\nUse the `Agent tool` and mcp__foo__bar.\n",
        ".agents/skills/gam/SKILL.md": b"---\nname: gam\n---\nPortable.\n",
        ".agents/skills/gam/data.bin": b"\x00\x01\x02\r\n\x03",
    }
    for rel, data in files.items():
        p = repo / rel
        p.parent.mkdir(parents=True, exist_ok=True)
        p.write_bytes(data)
    (repo / "30_SCRIPTS" / "skills").mkdir(parents=True)
    tfile = repo / "targets.json"
    tfile.write_text(json.dumps(TARGETS), encoding="utf-8")
    git(repo, "add", "-A")
    git(repo, "commit", "-q", "-m", "c1")
    return repo, git(repo, "rev-parse", "HEAD"), tfile


def _build(vault, tmp_path, name="m.json"):
    repo, sha, tfile = vault
    out = tmp_path / name
    rc = sm.main(["build", "--repo", str(repo), "--commit", sha, "--out", str(out), "--targets", str(tfile)])
    assert rc == 0
    return out


def _install(manifest_path, repo, home):
    """Lay down exact copies of the manifest's skills in a fake home."""
    m = json.loads(Path(manifest_path).read_text(encoding="utf-8"))
    for target, installs in m["targets_config"]["installs"].items():
        root = home / m["targets_config"]["paths"][target].replace("{home}/", "")
        for name, spec in installs.items():
            sk = next(s for s in m["skills"] if s["name"] == name and s["source"] == spec["source"])
            for f in sk["files"]:
                dst = root / name / f["path"]
                dst.parent.mkdir(parents=True, exist_ok=True)
                dst.write_bytes(subprocess.run(
                    ["git", "-C", str(repo), "show", f"{m['commit']}:{sk['path']}/{f['path']}"],
                    capture_output=True, check=True).stdout)


def test_build_is_deterministic_and_complete(vault, tmp_path):
    a = _build(vault, tmp_path, "a.json")
    b = _build(vault, tmp_path, "b.json")
    assert a.read_bytes() == b.read_bytes()
    m = json.loads(a.read_text(encoding="utf-8"))
    assert m["commit"] == vault[1]
    names = [(s["name"], s["source"]) for s in m["skills"]]
    assert names == sorted(names) and len(names) == 3
    alpha = next(s for s in m["skills"] if s["name"] == "alpha")
    assert [f["path"] for f in alpha["files"]] == ["SKILL.md", "lib/run.py"]
    assert alpha["total_size"] == sum(f["size"] for f in alpha["files"])
    assert len(alpha["tree"]) == 40 and alpha["commit_date"].startswith("2026-12-01")
    assert alpha["targets"] == ["claude", "codex"]
    assert next(s for s in m["skills"] if s["name"] == "gam")["targets"] == ["claude", "gemini", "antigravity"]


def test_portable_heuristic(vault, tmp_path):
    m = json.loads(_build(vault, tmp_path).read_text(encoding="utf-8"))
    by = {s["name"]: s for s in m["skills"]}
    assert by["alpha"]["portable"] is True
    assert by["beta"]["portable"] is False
    assert sm.is_portable("Call mcp__x__y now") is False
    assert sm.is_portable("Spawn via the Task tool") is False
    assert sm.is_portable("The task is a Skill of its own") is True


def test_build_reads_git_not_working_tree(vault, tmp_path):
    repo, sha, tfile = vault
    (repo / ".claude/skills/alpha/SKILL.md").write_bytes(b"dirty edit\n")
    m = json.loads(_build(vault, tmp_path).read_text(encoding="utf-8"))
    import hashlib
    alpha = next(s for s in m["skills"] if s["name"] == "alpha")
    want = hashlib.sha256(b"---\nname: alpha\n---\nPlain skill.\n").hexdigest()
    assert alpha["files"][0]["sha256"] == want


def test_verify_identical_exit0(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    rc = sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "all", "--json"])
    rep = json.loads(capsys.readouterr().out)
    assert rc == 0
    assert {r["status"] for r in rep["results"]} <= {"identical", "provider-managed"}


def test_verify_detects_drift_missing_extra(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    root = home / ".claude" / "skills"
    (root / "alpha" / "SKILL.md").write_bytes(b"changed\n")
    (root / "alpha" / "lib" / "run.py").unlink()
    (root / "alpha" / "notes.bak").write_bytes(b"x")
    import shutil
    shutil.rmtree(root / "beta")
    rc = sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "claude", "--json"])
    rep = json.loads(capsys.readouterr().out)
    assert rc == 1
    res = {r["skill"]: r for r in rep["results"]}
    assert res["alpha"]["status"] == "drifted"
    assert res["alpha"]["changed"] == ["SKILL.md"]
    assert res["alpha"]["missing_files"] == ["lib/run.py"]
    assert res["alpha"]["extra_files"] == ["notes.bak"]
    assert res["beta"]["status"] == "missing"


def test_verify_extra_file_alone_is_not_drift(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    (home / ".claude/skills/alpha/SKILL.md.bak").write_bytes(b"x")
    rc = sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "claude", "--json"])
    rep = json.loads(capsys.readouterr().out)
    assert rc == 0
    assert next(r for r in rep["results"] if r["skill"] == "alpha")["status"] == "extra-local-file"


def test_verify_eol_only_is_not_drift_unless_strict(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    f = home / ".claude/skills/alpha/SKILL.md"
    f.write_bytes(f.read_bytes().replace(b"\n", b"\r\n"))
    assert sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "claude", "--json"]) == 0
    rep = json.loads(capsys.readouterr().out)
    assert next(r for r in rep["results"] if r["skill"] == "alpha")["status"] == "eol-only"
    assert sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "claude",
                    "--strict-eol"]) == 1


def test_verify_never_writes(vault, tmp_path):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    (home / ".claude/skills/alpha/SKILL.md").write_bytes(b"changed")

    def snap():
        return sorted((str(p.relative_to(home)), p.stat().st_mtime_ns)
                      for p in home.rglob("*") if p.is_file())
    before = snap()
    sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "all"])
    assert snap() == before and not (home / ".claude" / "backups").exists()


def test_verify_error_exit2(tmp_path):
    assert sm.main(["verify", "--manifest", str(tmp_path / "nope.json"), "--home", str(tmp_path)]) == 2


def test_repair_plan_does_not_write(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    f = home / ".claude/skills/alpha/SKILL.md"
    f.write_bytes(b"changed\n")
    rc = sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                  "--target", "claude", "--json"])
    rep = json.loads(capsys.readouterr().out)
    assert rc == 0 and rep["applied"] is False
    assert [a["action"] for a in rep["plan"]] == ["replace"]
    assert f.read_bytes() == b"changed\n"
    assert not (home / ".claude" / "backups").exists()


def test_repair_apply_backs_up_keeps_extras_and_is_idempotent(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    root = home / ".claude/skills"
    (root / "alpha/SKILL.md").write_bytes(b"changed\n")
    (root / "alpha/lib/run.py").unlink()
    (root / "alpha/keep.me").write_bytes(b"mine")
    argv = ["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
            "--target", "claude", "--apply", "--stamp", "20261213T000000Z", "--json"]
    assert sm.main(argv) == 0
    capsys.readouterr()
    assert (root / "alpha/SKILL.md").read_bytes() == b"---\nname: alpha\n---\nPlain skill.\n"
    assert (root / "alpha/lib/run.py").read_bytes() == b"print('hi')\r\nprint('x')\n"
    assert (root / "alpha/keep.me").read_bytes() == b"mine"
    bk = home / ".claude/backups/skill-manifest-20261213T000000Z/claude/alpha/SKILL.md"
    assert bk.read_bytes() == b"changed\n"
    assert sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "claude"]) == 0
    capsys.readouterr()
    argv2 = [a if a != "20261213T000000Z" else "20261213T000001Z" for a in argv]
    assert sm.main(argv2) == 0
    rep = json.loads(capsys.readouterr().out)
    assert rep["plan"] == []
    assert not (home / ".claude/backups/skill-manifest-20261213T000001Z").exists()


def test_repair_recreates_missing_skill(vault, tmp_path):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    import shutil
    shutil.rmtree(home / ".claude/skills/beta")
    assert sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                    "--target", "claude", "--apply"]) == 0
    assert (home / ".claude/skills/beta/SKILL.md").is_file()


def test_repair_skips_provider_managed(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    f = home / ".codex/skills/alpha/SKILL.md"
    f.write_bytes(b"provider package differs\n")
    rc = sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "codex", "--json"])
    rep = json.loads(capsys.readouterr().out)
    assert rc == 0 and rep["results"][0]["status"] == "provider-managed"
    sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
             "--target", "codex", "--apply"])
    assert f.read_bytes() == b"provider package differs\n"


@pytest.mark.parametrize("target, folder, other", [("gemini", ".gemini/skills", "antigravity"),
                                                   ("antigravity", ".gemini/config/skills", "gemini")])
def test_the_two_gemini_folders_are_separate_targets(vault, tmp_path, capsys, target, folder, other):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    installed = home / folder / "gam" / "SKILL.md"
    assert installed.is_file()

    def verify(name):
        return sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", name, "--json"])
    assert verify(target) == 0
    installed.unlink()
    assert verify(target) == 1 and verify(other) == 0
    capsys.readouterr()


@pytest.mark.parametrize("bad", ["../evil.txt", "/abs/evil.txt", "a/../../evil", "C:/evil.txt",  # hygiene: intentional-absolute-path
                                 "C:\\evil.txt", "a\\b.txt", "", "a//b", "./x"])  # hygiene: intentional-absolute-path
def test_safe_relpath_refuses(bad):
    with pytest.raises(sm.ManifestError):
        sm.safe_relpath(bad)


def test_safe_relpath_accepts_normal():
    assert sm.safe_relpath("lib/run.py") == "lib/run.py"


def test_tampered_manifest_path_is_refused(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    m = json.loads(man.read_text(encoding="utf-8"))
    alpha = next(s for s in m["skills"] if s["name"] == "alpha")
    alpha["files"][0]["path"] = "../../escaped.txt"
    man.write_text(json.dumps(m), encoding="utf-8")
    assert sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "claude"]) == 2
    assert sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                    "--target", "claude", "--apply"]) == 2
    assert not (tmp_path / "escaped.txt").exists() and not (home / "escaped.txt").exists()


def test_a_manifest_of_an_older_version_says_so(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    data = json.loads(man.read_text(encoding="utf-8"))
    del data["targets_config"]["paths"]["antigravity"]  # a target the older version did not know
    man.write_text(json.dumps(data), encoding="utf-8")
    capsys.readouterr()
    assert sm.main(["verify", "--manifest", str(man), "--home", str(tmp_path / "home")]) == 2
    said = "".join(capsys.readouterr())
    assert "older version" in said and "build it again" in said and "targets file" not in said


def test_tampered_manifest_hash_is_refused_on_apply(vault, tmp_path):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    m = json.loads(man.read_text(encoding="utf-8"))
    next(s for s in m["skills"] if s["name"] == "alpha")["files"][0].update(sha256="0" * 64, sha256_lf="0" * 64)
    man.write_text(json.dumps(m), encoding="utf-8")
    assert sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                    "--target", "claude", "--apply"]) != 0
    assert (home / ".claude/skills/alpha/SKILL.md").read_bytes().startswith(b"---")


def _make_dir_link(link: Path, target: Path):
    """Symlink, or an NTFS junction on Windows when symlinks need privileges."""
    try:
        os.symlink(target, link, target_is_directory=True)
        return True
    except (OSError, NotImplementedError, AttributeError):
        pass
    if os.name == "nt":
        r = subprocess.run(["cmd", "/c", "mklink", "/J", str(link), str(target)], capture_output=True)
        return r.returncode == 0
    return False


def test_repair_refuses_junction_or_symlink_skill_dir(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    outside = tmp_path / "outside"
    outside.mkdir()
    (outside / "SKILL.md").write_bytes(b"outside content\n")
    root = home / ".claude/skills"
    import shutil
    shutil.rmtree(root / "alpha")
    if not _make_dir_link(root / "alpha", outside):
        pytest.skip("no symlink/junction support here")
    rc = sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                  "--target", "claude", "--apply", "--json"])
    rep = json.loads(capsys.readouterr().out)
    assert rc == 1
    assert any(r["skill"] == "alpha" for r in rep["refused"])
    assert (outside / "SKILL.md").read_bytes() == b"outside content\n"
    assert sorted(p.name for p in outside.iterdir()) == ["SKILL.md"]
    sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "claude", "--json"])
    out = json.loads(capsys.readouterr().out)
    a = next(r for r in out["results"] if r["skill"] == "alpha")
    assert a["junction"] is True and a["status"] in ("drifted", "junction")


def test_repair_refuses_link_inside_skill(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    outside = tmp_path / "outside2"
    outside.mkdir()
    root = home / ".claude/skills"
    import shutil
    shutil.rmtree(root / "alpha/lib")
    if not _make_dir_link(root / "alpha/lib", outside):
        pytest.skip("no symlink/junction support here")
    sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
             "--target", "claude", "--apply"])
    capsys.readouterr()
    assert list(outside.iterdir()) == []


def test_windows_style_paths(vault, tmp_path):
    """Backslash home and Windows-looking separators in --home must work; manifest paths stay POSIX."""
    man = _build(vault, tmp_path)
    home = tmp_path / "Users" / "Some One"
    _install(man, vault[0], home)
    assert sm.main(["verify", "--manifest", str(man), "--home", str(home).replace("/", os.sep),
                    "--target", "claude"]) == 0
    m = json.loads(man.read_text(encoding="utf-8"))
    assert all("\\" not in f["path"] for s in m["skills"] for f in s["files"])


def test_cli_runs_isolated(vault, tmp_path):
    repo, sha, tfile = vault
    out = tmp_path / "cli.json"
    r = subprocess.run([sys.executable, "-I", str(SCRIPT), "build", "--repo", str(repo), "--commit", sha,
                        "--out", str(out), "--targets", str(tfile)], capture_output=True, text=True)
    assert r.returncode == 0, r.stderr
    assert out.is_file()


def test_committed_targets_file_is_well_formed():
    t = json.loads((REPO / "30_SCRIPTS" / "skills" / "skill_targets.json").read_text(encoding="utf-8"))
    sm.validate_targets(t)
    assert t["paths"]["gemini"] == "{home}/.gemini/skills"
    assert t["paths"]["antigravity"] == "{home}/.gemini/config/skills"
    for skills in t["installs"].values():
        for name, spec in skills.items():
            assert (REPO / spec["source"] / name / "SKILL.md").is_file(), name


# ------------------------------------------------------------ review round 1 (Windows aliases, OSError, links)

def _commit_raw(repo, files, msg="c2"):
    """Commit paths that a Windows checkout could not hold, straight into the index (no work tree)."""
    env = {**os.environ, **_ENV}
    base = ["git", "-C", str(repo), "-c", "core.autocrlf=false", "-c", "core.protectNTFS=false"]
    for rel, data in files.items():
        sha = subprocess.run([*base, "hash-object", "-w", "--stdin"], input=data, capture_output=True,
                             env=env, check=True).stdout.decode().strip()
        subprocess.run([*base, "update-index", "--add", "--cacheinfo", f"100644,{sha},{rel}"],
                       capture_output=True, env=env, check=True)
    subprocess.run([*base, "commit", "-q", "-m", msg], capture_output=True, env=env, check=True)
    return git(repo, "rev-parse", "HEAD")


_ALIAS_BAD = ["NUL", "nul", "CON", "PRN", "AUX", "COM1", "com9", "COM0", "LPT0", "lpt3", "NUL.txt",
              "con.tar.gz", "a/AUX/b", "a/Com2.md", "SKILL.md.", "x ", "a./b", "a/b. ",
              "REFERE~1.MD", "lib/SKILLM~1.TXT", "PROGRA~12", "CONIN$", "conout$.txt", "CLOCK$"]


@pytest.mark.parametrize("bad", _ALIAS_BAD)
def test_safe_relpath_refuses_windows_aliases(bad):
    with pytest.raises(sm.ManifestError):
        sm.safe_relpath(bad)


@pytest.mark.parametrize("ok", ["console.txt", "COM10", "comx.md", "NUL1", "lib/run.py", "a.b/c", "nullable"])
def test_safe_relpath_accepts_lookalikes(ok):
    assert sm.safe_relpath(ok) == ok


@pytest.mark.parametrize("bad", ["NUL", "con", "Com3", "LPT1", "aux.d", "nul.txt", "foo."])
def test_safe_name_refuses_windows_aliases(bad):
    with pytest.raises(sm.ManifestError):
        sm._safe_name(bad)


@pytest.mark.parametrize("extra", [
    {".claude/skills/alpha/SKILL.md.": b"alias blob\n"},
    {".claude/skills/alpha/NUL": b"x"},
    {".claude/skills/alpha/lib/com1.txt": b"x"},
    {".claude/skills/alpha/skill.md": b"case twin\n"},
    {".claude/skills/alpha/LIB/run.py": b"case twin dir\n"},
    {".claude/skills/NUL/SKILL.md": b"reserved skill name\n"},
    {".claude/skills/Alpha/SKILL.md": b"case-twin skill name\n"},
    {".claude/skills/alpha/REFERE~1.MD": b"8.3 short-name alias\n"},
    {".claude/skills/ALPHA~1/SKILL.md": b"8.3 short-name skill\n"},
])
def test_build_refuses_aliasing_names(vault, tmp_path, extra, capsys):
    repo, _, tfile = vault
    sha = _commit_raw(repo, extra)
    out = tmp_path / "bad.json"
    rc = sm.main(["build", "--repo", str(repo), "--commit", sha, "--out", str(out), "--targets", str(tfile)])
    assert rc == 2 and not out.exists()
    assert "error:" in capsys.readouterr().err


def _tamper(man, fn):
    m = json.loads(man.read_text(encoding="utf-8"))
    fn(m)
    man.write_text(json.dumps(m), encoding="utf-8")


def _alpha(m):
    return next(s for s in m["skills"] if s["name"] == "alpha")


def _add_file(m, path):
    f = dict(_alpha(m)["files"][0])
    f["path"] = path
    _alpha(m)["files"].append(f)


@pytest.mark.parametrize("path", ["SKILL.md.", "NUL", "lib/aux.py", "skill.md", "LIB/run.py"])
def test_verify_and_repair_refuse_aliasing_manifest(vault, tmp_path, path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    before = (home / ".claude/skills/alpha/SKILL.md").read_bytes()
    _tamper(man, lambda m: _add_file(m, path))
    assert sm.main(["verify", "--manifest", str(man), "--home", str(home), "--target", "claude"]) == 2
    assert sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                    "--target", "claude", "--apply"]) == 2
    capsys.readouterr()
    assert (home / ".claude/skills/alpha/SKILL.md").read_bytes() == before
    assert not (home / ".claude/backups").exists()


def test_manifest_with_reserved_skill_name_is_refused(vault, tmp_path):
    man = _build(vault, tmp_path)
    def ren(m):
        a = _alpha(m)
        a["name"], a["path"] = "NUL", ".claude/skills/NUL"
    _tamper(man, ren)
    assert sm.main(["verify", "--manifest", str(man), "--home", str(tmp_path), "--target", "claude"]) == 2


@pytest.mark.parametrize("bad_source", [None, 5, ["x"]])
def test_manifest_with_non_string_source_exits_2(vault, tmp_path, bad_source, capsys):
    man = _build(vault, tmp_path)
    _tamper(man, lambda m: _alpha(m).__setitem__("source", bad_source))
    assert sm.main(["verify", "--manifest", str(man), "--home", str(tmp_path), "--target", "claude"]) == 2
    assert "error:" in capsys.readouterr().err


def test_apply_oserror_exits_2_and_lists_done_files_and_backup(vault, tmp_path, capsys, monkeypatch):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    root = home / ".claude/skills"
    (root / "alpha/SKILL.md").write_bytes(b"changed a\n")
    (root / "beta/SKILL.md").write_bytes(b"changed b\n")
    real, calls = sm._atomic_write, []

    def flaky(dst, data):
        calls.append(dst)
        if len(calls) == 4:  # 2 backups + 1 replace done, then the second replace fails
            raise PermissionError("file in use")
        return real(dst, data)

    monkeypatch.setattr(sm, "_atomic_write", flaky)
    rc = sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                  "--target", "claude", "--apply", "--stamp", "20261213T000000Z"])
    cap = capsys.readouterr()
    assert rc == 2
    assert "Traceback" not in cap.err
    assert "file in use" in cap.err
    assert "claude/alpha/SKILL.md" in cap.out and "claude/beta/SKILL.md" not in cap.out.split("backup")[0]
    assert "skill-manifest-20261213T000000Z" in cap.out + cap.err


def test_destination_that_is_a_directory_is_refused_before_any_write(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    root = home / ".claude/skills"
    (root / "alpha/SKILL.md").unlink()
    (root / "alpha/SKILL.md").mkdir()  # a directory where the file belongs
    (root / "beta/SKILL.md").write_bytes(b"changed b\n")
    rc = sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                  "--target", "claude", "--apply", "--json"])
    rep = json.loads(capsys.readouterr().out)
    assert rc == 1
    assert any(r["skill"] == "alpha" for r in rep["refused"])
    assert (root / "alpha/SKILL.md").is_dir()
    assert (root / "beta/SKILL.md").read_bytes().startswith(b"---")  # beta (unrelated) is repaired


def test_parent_that_is_a_file_is_refused_without_traceback(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    root = home / ".claude/skills"
    import shutil
    shutil.rmtree(root / "alpha/lib")
    (root / "alpha/lib").write_bytes(b"i am a file, not a folder")
    rc = sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                  "--target", "claude", "--apply", "--json"])
    cap = capsys.readouterr()
    assert rc == 1 and "Traceback" not in cap.err
    assert (root / "alpha/lib").read_bytes() == b"i am a file, not a folder"


def test_backup_dir_junction_is_refused(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    (home / ".claude/skills/alpha/SKILL.md").write_bytes(b"changed\n")
    outside = tmp_path / "elsewhere"
    outside.mkdir()
    if not _make_dir_link(home / ".claude/backups", outside):
        pytest.skip("no symlink/junction support here")
    rc = sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                  "--target", "claude", "--apply"])
    capsys.readouterr()
    assert rc == 2
    assert list(outside.iterdir()) == []
    assert (home / ".claude/skills/alpha/SKILL.md").read_bytes() == b"changed\n"


def test_target_root_junction_is_refused(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    real_home = tmp_path / "real_home"
    _install(man, vault[0], real_home)
    (home / ".claude").mkdir(parents=True)
    if not _make_dir_link(home / ".claude/skills", real_home / ".claude/skills"):
        pytest.skip("no symlink/junction support here")
    (real_home / ".claude/skills/alpha/SKILL.md").write_bytes(b"changed\n")
    rc = sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                  "--target", "claude", "--apply", "--json"])
    rep = json.loads(capsys.readouterr().out)
    assert rc == 1 and rep["plan"] == [] and rep["refused"]
    assert (real_home / ".claude/skills/alpha/SKILL.md").read_bytes() == b"changed\n"
    assert not (home / ".claude/backups").exists()


def test_link_inside_skill_pointing_inside_same_root_is_refused(vault, tmp_path, capsys):
    """realpath stays inside the target root, so only the is_link check can catch this."""
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    root = home / ".claude/skills"
    import shutil
    shutil.rmtree(root / "alpha/lib")
    if not _make_dir_link(root / "alpha/lib", root / "beta"):
        pytest.skip("no symlink/junction support here")
    beta_before = sorted(p.name for p in (root / "beta").iterdir())
    with pytest.raises(sm.ManifestError, match="link"):
        sm._check_chain(root, ["alpha", "lib", "run.py"])
    sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
             "--target", "claude", "--apply"])
    capsys.readouterr()
    assert sorted(p.name for p in (root / "beta").iterdir()) == beta_before


def test_refused_file_makes_whole_skill_all_or_nothing(vault, tmp_path, capsys):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    root = home / ".claude/skills"
    import shutil
    shutil.rmtree(root / "alpha/lib")
    if not _make_dir_link(root / "alpha/lib", root / "beta"):
        pytest.skip("no symlink/junction support here")
    (root / "alpha/SKILL.md").write_bytes(b"changed\n")
    rc = sm.main(["repair", "--manifest", str(man), "--repo", str(vault[0]), "--home", str(home),
                  "--target", "claude", "--apply", "--json"])
    rep = json.loads(capsys.readouterr().out)
    assert rc == 1
    assert [p for p in rep["plan"] if p["skill"] == "alpha"] == []
    assert any(r["skill"] == "alpha" for r in rep["refused"])
    assert (root / "alpha/SKILL.md").read_bytes() == b"changed\n"
    assert not (home / ".claude/backups").exists()


def test_plan_repair_junction_skill_dir_refusal_reason(vault, tmp_path):
    man = _build(vault, tmp_path)
    home = tmp_path / "home"
    _install(man, vault[0], home)
    root = home / ".claude/skills"
    import shutil
    shutil.move(str(root / "alpha"), str(tmp_path / "alpha_real"))
    if not _make_dir_link(root / "alpha", tmp_path / "alpha_real"):
        pytest.skip("no symlink/junction support here")
    (tmp_path / "alpha_real/SKILL.md").write_bytes(b"changed\n")
    m = sm.load_manifest(man)
    plan, refused, _ = sm.plan_repair(m, home, "claude")
    assert [p for p in plan if p["skill"] == "alpha"] == []
    assert [r["reason"] for r in refused if r["skill"] == "alpha"] == ["skill dir is a junction/symlink"]
