"""Provider packages of the cost-router (Claude, Codex, Gemini) from one canonical policy.

One provider-neutral vector set runs against all three packages: the Claude routing fields are the
same everywhere, native_model/native_runtime are ADDED in Codex/Gemini, every receipt carries the
policy version and sha256, and install/verify never overwrite edits or write outside --dest."""
from __future__ import annotations

import hashlib
import importlib.util
import json
import os
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "30_SCRIPTS" / "skills"))
import build_provider_skills as bps  # noqa: E402
from test_router_intent import EXPECTED_DOWNGRADES  # noqa: E402

POLICY_FILE = ROOT / "04_CONFIG" / "claude_model_routing.json"
CANON_SHA = hashlib.sha256(POLICY_FILE.read_bytes()).hexdigest()
VECTORS = json.loads((Path(__file__).parent / "fixtures" / "provider_contract_vectors.json").read_text(encoding="utf-8"))["vectors"]
GOLDEN = json.loads((Path(__file__).parent / "fixtures" / "router_corpus_main.json").read_text(encoding="utf-8"))["entries"]
CATALOGUE = json.loads(bps.CATALOGUE_PATH.read_text(encoding="utf-8"))["runtimes"]
CLAUDE_ROUTE = ROOT / ".claude" / "skills" / "cost-router" / "lib" / "route.py"
PACKAGES = ("claude", "codex", "gemini")


@pytest.fixture(scope="module")
def built(tmp_path_factory) -> dict[str, Path]:
    out = tmp_path_factory.mktemp("pkgs")
    for rt in bps.RUNTIMES:
        bps.build_package(rt, out)
    return {"claude": CLAUDE_ROUTE, **{rt: out / rt / "cost-router" / "lib" / "route.py" for rt in bps.RUNTIMES}}


def _cli(route_py: Path, goal: str, risk: str = "medium", subagent: bool = False) -> dict:
    cmd = [sys.executable, "-I", str(route_py), goal, "--risk", risk, "--json"] + (["--subagent"] if subagent else [])
    env = {**os.environ, "PYTHONIOENCODING": "utf-8"}
    res = subprocess.run(cmd, capture_output=True, env=env, timeout=60)
    assert res.returncode == 0, res.stderr.decode("utf-8", "replace")
    return json.loads(res.stdout.decode("utf-8"))


def _load(route_py: Path, tag: str):
    spec = importlib.util.spec_from_file_location(f"route_{tag}", route_py)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    return mod


# -- contract: one vector set, three packages ---------------------------------------------------

@pytest.mark.parametrize("pkg", PACKAGES)
def test_contract_vectors(built, pkg):
    for v in VECTORS:
        got = _cli(built[pkg], v["goal"], v["risk"], v["subagent"])
        for field, want in v["expect"].items():
            assert got[field] == want, f"{pkg}: {v['goal']!r} {field}"
        assert got["model_id"].startswith("claude-"), "Claude IDs are kept in every package"


@pytest.mark.parametrize("pkg", PACKAGES)
def test_receipt_carries_policy_version_and_hash(built, pkg):
    ident = bps.policy_identity()
    for v in VECTORS[:4]:
        got = _cli(built[pkg], v["goal"])
        assert got["policy_sha256"] == CANON_SHA
        assert got["policy_version"] == ident["policy_version"]


@pytest.mark.parametrize("rt", bps.RUNTIMES)
def test_native_fields_are_added_never_replacing(built, rt):
    catalogue = set(CATALOGUE[rt]["native_models"])
    for v in VECTORS:
        got = _cli(built[rt], v["goal"], v["risk"], v["subagent"])
        assert got["native_runtime"] == rt
        assert got["native_model"] in catalogue
        assert got["native_model"] == CATALOGUE[rt]["tier_map"][got["model"]]
        assert got["model"] in ("fable", "opus", "sonnet", "haiku") and got["model_id"].startswith("claude-")


@pytest.mark.parametrize("rt", ("codex", "gemini"))
def test_provider_contract_keeps_claude_fields_adds_native_and_skill_text_says_so(built, rt):
    """Contract: a generated codex/gemini package answers with the SAME Claude fields as the Claude package, plus
    native_model/native_runtime, and its SKILL.md tells the runtime to use native_model."""
    for goal, risk in (("implement the router fix", "medium"), ("audit the auth flow", "high"),
                       ("repară butonul de login", "medium")):
        claude, got = _cli(built["claude"], goal, risk), _cli(built[rt], goal, risk)
        for field in ("model", "model_id", "effort", "verifier_model", "task_class"):
            assert got[field] == claude[field], (rt, goal, field)
        assert got["model_id"].startswith("claude-")
        assert got["native_runtime"] == rt and got["native_model"]
        assert "native_model" not in claude and "native_runtime" not in claude
    skill = (built[rt].parents[1] / "SKILL.md").read_text(encoding="utf-8")
    assert "`model_id`" in skill and "`native_model`" in skill and "`native_runtime`" in skill
    assert "Run the task on `native_model`" in skill
    assert "native_model` is never outside it" in skill
    assert "Native catalogue (" + rt + ")" in skill


def test_claude_package_has_no_native_fields(built):
    got = _cli(built["claude"], "implement the router fix")
    assert "native_model" not in got and "native_runtime" not in got


@pytest.mark.parametrize("pkg", PACKAGES)
def test_whole_corpus_is_identical_to_main_in_every_package(built, pkg):
    mod = _load(built[pkg], pkg)
    for e in GOLDEN:
        got = json.loads(json.dumps(mod.receipt(mod.decide(e["goal"]))))
        for extra in ("goal", "policy_version", "policy_sha256", "native_model", "native_runtime"):
            got.pop(extra, None)
        if e["goal"] in EXPECTED_DOWNGRADES:
            assert e["main"]["task_class"] == "implement" and got["task_class"] == "explore"
            continue
        want = {k: v for k, v in e["main"].items() if k != "goal"}
        assert got == want, f"{pkg}: {e['goal']!r}"


@pytest.mark.parametrize("rt", bps.RUNTIMES)
def test_native_model_never_leaves_the_catalogue_over_the_corpus(built, rt):
    mod = _load(built[rt], f"cat_{rt}")
    catalogue = set(CATALOGUE[rt]["native_models"])
    for e in GOLDEN:
        for risk in ("medium", "high"):
            r = mod.receipt(mod.decide(e["goal"], risk=risk))
            assert r["native_model"] in catalogue


def test_native_catalogue_covers_only_codex_and_gemini_without_local_llms():
    assert set(CATALOGUE) == {"codex", "gemini"}
    text = bps.CATALOGUE_PATH.read_text(encoding="utf-8").lower() + (ROOT / "30_SCRIPTS" / "skills" / "build_provider_skills.py").read_text(encoding="utf-8").lower()
    assert "qwen" not in text.replace("no local-llm", "") and "ollama" not in text
    assert CATALOGUE["gemini"]["native_models"] == [
        "gemini-3.8-flash-medium", "gemini-4-hydrogen-high", "gemini-4-neon-high", "gemini-4-argon-high"]
    assert {"codex-auto-review", "gpt-5.4-mini"} <= set(CATALOGUE["codex"]["native_models"])


def test_malformed_catalogue_fails_closed(tmp_path):
    cat = json.loads(bps.CATALOGUE_PATH.read_text(encoding="utf-8"))
    cat["runtimes"]["codex"]["tier_map"]["haiku"] = "claude-haiku-5-5"
    bad = tmp_path / "c.json"
    bad.write_text(json.dumps(cat))
    with pytest.raises(bps.PackageError):
        bps.load_catalogue(bad)


def test_route_refuses_a_native_model_outside_the_catalogue(built, tmp_path):
    import shutil
    pkg = tmp_path / "pkg"
    shutil.copytree(built["codex"].parent.parent, pkg)
    cat = json.loads((pkg / "native_catalogue.json").read_text(encoding="utf-8"))
    cat["tier_map"]["sonnet"] = "not-in-the-catalogue"
    (pkg / "native_catalogue.json").write_text(json.dumps(cat), encoding="utf-8")
    res = subprocess.run([sys.executable, "-I", str(pkg / "lib" / "route.py"), "implement the router fix", "--json"],
                         capture_output=True, timeout=60)
    assert res.returncode == 3 and not res.stdout.strip()


# -- drift and determinism --------------------------------------------------------------------

def test_generator_is_deterministic(tmp_path):
    for sub in ("a", "b"):
        for rt in bps.RUNTIMES:
            bps.build_package(rt, tmp_path / sub)
    files_a = sorted(p.relative_to(tmp_path / "a") for p in (tmp_path / "a").rglob("*") if p.is_file())
    files_b = sorted(p.relative_to(tmp_path / "b") for p in (tmp_path / "b").rglob("*") if p.is_file())
    assert files_a == files_b and files_a
    for rel in files_a:
        assert (tmp_path / "a" / rel).read_bytes() == (tmp_path / "b" / rel).read_bytes(), rel


@pytest.mark.parametrize("rt", bps.RUNTIMES)
def test_package_policy_is_the_canonical_file(tmp_path, rt):
    m = bps.build_package(rt, tmp_path)
    pkg = tmp_path / rt / "cost-router"
    assert (pkg / "policy.json").read_bytes() == POLICY_FILE.read_bytes()
    assert m["policy_sha256"] == CANON_SHA == m["files"]["policy.json"]
    assert (pkg / "lib" / "claude_model_router.py").read_bytes() == bps.ROUTER_SRC.read_bytes()


def test_repo_copies_do_not_drift_from_the_canonical_policy_and_router():
    agents = ROOT / ".agents" / "skills" / "cost-router"
    assert (agents / "policy.json").read_bytes() == POLICY_FILE.read_bytes()
    assert (agents / "lib" / "claude_model_router.py").read_bytes() == bps.ROUTER_SRC.read_bytes()
    assert (agents / "lib" / "route.py").read_bytes() == CLAUDE_ROUTE.read_bytes()


# -- install / verify ---------------------------------------------------------------------------

def _run(*args) -> tuple[int, str]:
    lines: list[str] = []
    rc = bps.main(list(map(str, args)))
    return rc, "\n".join(lines)


def _install(rt, dest, disc, *extra) -> int:
    return bps.main(["install", "--runtime", rt, "--dest", str(dest), "--discovery-dir", str(disc), *map(str, extra)])


def _verify(rt, dest, disc) -> int:
    return bps.main(["verify", "--runtime", rt, "--dest", str(dest), "--discovery-dir", str(disc)])


def test_install_dry_run_writes_nothing(tmp_path):
    dest = tmp_path / "skills"
    assert _install("codex", dest, dest) == 0
    assert not dest.exists()


@pytest.mark.parametrize("rt", bps.RUNTIMES)
def test_install_then_verify(tmp_path, rt):
    dest = tmp_path / "skills"
    assert _install(rt, dest, dest, "--apply") == 0
    assert (dest / "cost-router" / "SKILL.md").is_file()
    assert _verify(rt, dest, dest) == 0
    assert _install(rt, dest, dest, "--apply") == 0  # idempotent


def test_user_edits_are_never_overwritten(tmp_path):
    dest = tmp_path / "skills"
    assert _install("codex", dest, dest, "--apply") == 0
    skill = dest / "cost-router" / "SKILL.md"
    skill.write_text("my own notes\n", encoding="utf-8")
    assert _verify("codex", dest, dest) == 1
    assert _install("codex", dest, dest, "--apply") == 3
    assert skill.read_text(encoding="utf-8") == "my own notes\n"
    assert _install("codex", dest, dest, "--apply", "--force") == 0
    backups = list((dest / "cost-router").glob("SKILL.md.user-backup-*"))
    assert len(backups) == 1 and backups[0].read_text(encoding="utf-8") == "my own notes\n"
    assert _verify("codex", dest, dest) == 0


def test_a_conflict_is_all_or_nothing(tmp_path):
    dest = tmp_path / "skills"
    assert _install("gemini", dest, dest, "--apply") == 0
    pkg = dest / "cost-router"
    (pkg / "SKILL.md").write_text("edited\n", encoding="utf-8")
    (pkg / "policy.json").write_text("{}", encoding="utf-8")
    # an untouched older file: pretend the previous install wrote it
    m = json.loads((pkg / "package_manifest.json").read_text(encoding="utf-8"))
    (pkg / "lib" / "route.py").write_text("# older generated route\n", encoding="utf-8")
    m["files"]["lib/route.py"] = hashlib.sha256((pkg / "lib" / "route.py").read_bytes()).hexdigest()
    (pkg / "package_manifest.json").write_text(json.dumps(m), encoding="utf-8")
    assert _install("gemini", dest, dest, "--apply") == 3
    assert (pkg / "lib" / "route.py").read_text(encoding="utf-8") == "# older generated route\n"  # nothing written
    assert (pkg / "policy.json").read_text(encoding="utf-8") == "{}"


def test_pristine_older_install_upgrades_silently(tmp_path):
    dest = tmp_path / "skills"
    assert _install("codex", dest, dest, "--apply") == 0
    pkg = dest / "cost-router"
    m = json.loads((pkg / "package_manifest.json").read_text(encoding="utf-8"))
    (pkg / "policy.json").write_text('{"older": true}', encoding="utf-8")
    m["files"]["policy.json"] = hashlib.sha256((pkg / "policy.json").read_bytes()).hexdigest()
    (pkg / "package_manifest.json").write_text(json.dumps(m), encoding="utf-8")
    assert _install("codex", dest, dest, "--apply") == 0
    assert (pkg / "policy.json").read_bytes() == POLICY_FILE.read_bytes()


def test_verify_flags_a_stale_policy_and_a_legacy_copy(tmp_path, capsys):
    dest = tmp_path / "skills"
    assert _install("codex", dest, dest, "--apply") == 0
    pkg = dest / "cost-router"
    m = json.loads((pkg / "package_manifest.json").read_text(encoding="utf-8"))
    m["policy_sha256"] = "0" * 64
    (pkg / "package_manifest.json").write_text(json.dumps(m), encoding="utf-8")
    capsys.readouterr()
    assert _verify("codex", dest, dest) == 1
    assert "stale policy" in capsys.readouterr().out
    legacy = tmp_path / "legacy"
    (legacy / "cost-router").mkdir(parents=True)
    (legacy / "cost-router" / "SKILL.md").write_text("---\nname: cost-router\n---\nold\n", encoding="utf-8")
    assert _verify("codex", legacy, legacy) == 1  # no manifest: an unknown copy is not "verified"


def test_duplicate_skill_name_is_refused_per_runtime_discovery_dir(tmp_path):
    main_dir, other = tmp_path / "skills", tmp_path / "config" / "skills"
    (other / "cost-router_backup_20261020").mkdir(parents=True)
    (other / "cost-router_backup_20261020" / "SKILL.md").write_text("---\nname: cost-router\n---\n", encoding="utf-8")
    assert _install("gemini", main_dir, main_dir, "--apply", "--discovery-dir", other) == 1
    assert not main_dir.exists()
    # another runtime's discovery dir is not this runtime's problem
    assert _install("codex", main_dir, main_dir, "--apply") == 0
    assert _install("gemini", tmp_path / "g2", tmp_path / "g2", "--apply", "--discovery-dir", other, "--allow-duplicate") == 0
    assert _verify("gemini", tmp_path / "g2", other) == 1  # verify still reports it
    dups = bps.duplicates([main_dir, other])
    assert set(dups) == {"cost-router"} and len(dups["cost-router"]) == 2


def test_scan_reads_the_declared_name_not_the_folder(tmp_path):
    (tmp_path / "a").mkdir()
    (tmp_path / "a" / "SKILL.md").write_text("---\nname: 'same-name'\ndescription: x\n---\n", encoding="utf-8")
    (tmp_path / "b" / "c").mkdir(parents=True)
    (tmp_path / "b" / "c" / "SKILL.md").write_text("---\nname: same-name\n---\n", encoding="utf-8")
    assert len(bps.duplicates([tmp_path])["same-name"]) == 2


def test_install_and_build_stay_inside_their_target(tmp_path, monkeypatch):
    home = tmp_path / "home"
    home.mkdir()
    for var in ("HOME", "USERPROFILE"):
        monkeypatch.setenv(var, str(home))
    dest = tmp_path / "skills"
    assert _install("codex", dest, dest, "--apply") == 0
    assert bps.main(["build", "--out", str(tmp_path / "out")]) == 0
    assert list(home.iterdir()) == []  # nothing in a fake ~/.codex or ~/.gemini
    assert {p.name for p in tmp_path.iterdir()} == {"home", "skills", "out"}


def test_codex_config_reads_the_model_name_only(tmp_path):
    cfg = tmp_path / "config.toml"
    cfg.write_text('model = "codex-extra-model"\napi_key = "SECRET-VALUE"\n[env]\nTOKEN = "SECRET-VALUE"\n', encoding="utf-8")
    assert bps.main(["build", "--out", str(tmp_path / "o"), "--runtime", "codex", "--codex-config", str(cfg)]) == 0
    cat = json.loads((tmp_path / "o" / "codex" / "cost-router" / "native_catalogue.json").read_text(encoding="utf-8"))
    assert "codex-extra-model" in cat["native_models"]
    assert all("SECRET" not in p.read_text(encoding="utf-8") for p in (tmp_path / "o").rglob("*") if p.is_file())


@pytest.mark.parametrize("rt", bps.RUNTIMES)
def test_unlisted_files_are_reported_and_moved_aside_on_force(tmp_path, rt):
    """A hand-made lib/local_llm.py next to the package must not pass verify, and --force moves it aside."""
    dest = tmp_path / "skills"
    assert _install(rt, dest, dest, "--apply") == 0
    pkg = dest / "cost-router"
    stray = pkg / "lib" / "local_llm.py"
    stray.write_text("# old local LLM helper\n", encoding="utf-8")
    assert _verify(rt, dest, dest) == 1
    assert _install(rt, dest, dest, "--apply") == 3  # refused without --force
    assert stray.is_file()
    assert _install(rt, dest, dest, "--apply", "--force") == 0
    assert not stray.exists()
    backups = list((pkg / "lib").glob("local_llm.py.user-backup-*"))
    assert len(backups) == 1 and backups[0].read_text(encoding="utf-8") == "# old local LLM helper\n"
    assert _verify(rt, dest, dest) == 0


@pytest.mark.parametrize("rt", bps.RUNTIMES)
def test_files_of_the_previous_manifest_are_known_on_upgrade(tmp_path, rt):
    """A file listed by the previously installed manifest (dropped from the new package) is not flagged."""
    dest = tmp_path / "skills"
    assert _install(rt, dest, dest, "--apply") == 0
    pkg = dest / "cost-router"
    old = pkg / "lib" / "old_package_helper.py"
    old.write_text("# belonged to the previous package\n", encoding="utf-8")
    mpath = pkg / bps.MANIFEST
    manifest = json.loads(mpath.read_text(encoding="utf-8"))
    manifest["files"]["lib/old_package_helper.py"] = bps.sha256_file(old)
    mpath.write_text(json.dumps(manifest, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    assert _install(rt, dest, dest, "--apply") == 0  # no UNLISTED conflict
    stray = pkg / "lib" / "hand_made.py"
    stray.write_text("# not ours\n", encoding="utf-8")
    assert _install(rt, dest, dest, "--apply") == 3
