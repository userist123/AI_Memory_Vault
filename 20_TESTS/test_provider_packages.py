"""Provider packages of the cost-router (Claude, Codex, Gemini CLI, Antigravity) from one canonical policy.

One provider-neutral vector set runs against all the packages: the Claude routing fields are the
same everywhere, the native fields are ADDED outside Claude, every receipt carries the
policy version and sha256, and install/verify never overwrite edits or write outside --dest."""
from __future__ import annotations

import hashlib
import importlib.util
import json
import os
import shutil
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
PACKAGES = ("claude", *bps.RUNTIMES)
NATIVE_FIELDS = ("native_model", "native_runtime", "native_verifier_model", "native_escalate_to", "role")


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


# -- contract: one vector set, every package ---------------------------------------------------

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


@pytest.mark.parametrize("rt", ("codex", "gemini_cli"))
def test_provider_contract_keeps_claude_fields_adds_native_and_skill_text_says_so(built, rt):
    """Contract: a generated codex/gemini_cli package answers with the SAME Claude fields as the Claude package, plus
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
        for extra in ("goal", "policy_version", "policy_sha256", *NATIVE_FIELDS):
            got.pop(extra, None)
        assert got.pop("local_only") is False, f"{pkg}: {e['goal']!r}"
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


def test_native_catalogue_has_one_map_per_runtime_without_local_llms():
    assert set(CATALOGUE) == {"codex", "gemini_cli", "antigravity"} == set(bps.RUNTIMES)
    text = bps.CATALOGUE_PATH.read_text(encoding="utf-8").lower() + (ROOT / "30_SCRIPTS" / "skills" / "build_provider_skills.py").read_text(encoding="utf-8").lower()
    assert "qwen" not in text.replace("no local-llm", "") and "ollama" not in text
    by_tier = {rt: [CATALOGUE[rt]["tier_map"][a] for a in ("haiku", "sonnet", "opus", "fable")] for rt in CATALOGUE}
    assert by_tier["codex"] == ["gpt-6-luna", "gpt-6.2-sol", "gpt-6.3-astra", "gpt-6.3-astra"]
    assert by_tier["gemini_cli"] == ["flash-lite", "flash", "pro", "pro"]
    assert by_tier["antigravity"] == [
        "gemini-3.8-flash-medium", "gemini-4-hydrogen-high", "gemini-4-neon-high", "gemini-4-argon-high"]


@pytest.mark.parametrize("rt", bps.RUNTIMES)
def test_the_receipt_says_who_verifies_and_who_takes_over(built, rt):
    tiers = CATALOGUE[rt]["tier_map"]
    seen = set()
    for v in VECTORS:
        got = _cli(built[rt], v["goal"], v["risk"], v["subagent"])
        for claude_field, native_field in (("verifier_model", "native_verifier_model"),
                                           ("escalate_to", "native_escalate_to")):
            want = tiers[got[claude_field]] if got[claude_field] else None
            assert got[native_field] == want, (v["goal"], native_field)
            seen.update({native_field} if want else ())
        roles = {"explore": "explorer", "summarize": "explorer", "implement": "worker", "review": "reviewer"}
        assert got["role"] == (roles.get(got["task_class"], "main") if got["subagent"] else "main")
    assert seen == {"native_verifier_model", "native_escalate_to"}, "the vectors must exercise both"


LOCAL_ONLY_GOALS = ("Rezuma acest document medical, datele nu pleaca de pe laptop",
                    "Fix the parser of the patient export. Nothing may leave this computer.")


@pytest.mark.parametrize("pkg", PACKAGES)
@pytest.mark.parametrize("goal", LOCAL_ONLY_GOALS)
def test_local_only_work_is_given_to_no_cloud_model(built, pkg, goal):
    got = _cli(built[pkg], goal)
    assert got["local_only"] is True and got["subagent"] is None
    named = [got[k] for k in got if k.startswith("native_") and k != "native_runtime"]
    assert named == ([] if pkg == "claude" else [None] * 3)
    p = subprocess.run([sys.executable, str(built[pkg]), goal], capture_output=True, text=True, encoding="utf-8", timeout=60)
    assert "local only" in p.stdout and not any(word in p.stdout for word in ("haiku", "sonnet", "opus", "flash", "gpt"))
    asked = subprocess.run([sys.executable, str(built[pkg]), "Rezuma documentul", "--local-only", "--json"],
                           capture_output=True, timeout=60)
    assert json.loads(asked.stdout.decode("utf-8"))["local_only"] is True


@pytest.mark.parametrize("pkg", PACKAGES)
def test_ordinary_work_is_not_taken_for_local_only(built, pkg):
    got = _cli(built[pkg], "Implement offline mode for the player and run the tests locally")
    assert got["local_only"] is False and got["subagent"] == "vault-worker"


def test_a_privacy_order_is_read_where_an_order_stands(built):
    """At the start or at the end of a long prompt; the middle is pasted text and may talk about anything."""
    decide = _load(built["claude"], "window").decide
    order, page = "Nothing may leave this computer.", "The meeting moved to Tuesday.\n" * 400
    local = {name: "privacy:local_only" in decide(text).applied_rules for name, text in
             {"start": f"Summarize the notes. {order}\n{page}", "end": f"Summarize the notes.\n{page}{order}",
              "middle": f"Summarize the notes.\n{page}{order}\n{page}", "none": f"Summarize the notes.\n{page}"}.items()}
    assert local == {"start": True, "end": True, "middle": False, "none": False}


@pytest.mark.parametrize("rt", bps.RUNTIMES)
def test_every_package_text_carries_the_shared_rules(built, rt):
    skill = (built[rt].parents[1] / "SKILL.md").read_text(encoding="utf-8")
    assert bps.CORE_RULES.strip() in skill
    for word in ("Delegation", "native_verifier_model", "One resume", "Review rounds", "Checkpoint", "Verify before DONE"):
        assert word in bps.CORE_RULES
    assert f"Native catalogue ({rt})" in skill and "`native_escalate_to`" in skill


def test_the_antigravity_package_is_the_edition_with_its_hook(built):
    pkg = built["antigravity"].parents[1]
    edition = ROOT / ".agents" / "skills" / "cost-router"
    assert bps.skill_name_of(pkg / "SKILL.md") == "cost-router-antigravity"
    assert (pkg / "SKILL.md").read_text(encoding="utf-8").startswith((edition / "SKILL.md").read_text(encoding="utf-8").rstrip("\n"))
    for rel in bps.EDITION_FILES:
        assert (pkg / rel).read_bytes() == (edition / rel).read_bytes(), rel
    res = subprocess.run([sys.executable, str(pkg / "hook_antigravity.py"), "--event", "PreInvocation"],
                         input=json.dumps({"prompt": "implement the router fix please now"}).encode("utf-8"),
                         capture_output=True, timeout=60)
    assert res.returncode == 0 and b"cost-router" in res.stdout and b"Traceback" not in res.stderr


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
    for lib in (agents / "lib", CLAUDE_ROUTE.parent):
        assert (lib / "privacy_signals.py").read_bytes() == bps.PRIVACY_SRC.read_bytes(), lib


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
    helper = "hand_helper.py" if rt == "antigravity" else "local_llm.py"  # the edition ships a local_llm.py
    stray = pkg / "lib" / helper
    stray.write_text("# old local LLM helper\n", encoding="utf-8")
    assert _verify(rt, dest, dest) == 1
    assert _install(rt, dest, dest, "--apply") == 3  # refused without --force
    assert stray.is_file()
    assert _install(rt, dest, dest, "--apply", "--force") == 0
    assert not stray.exists()
    backups = list((pkg / "lib").glob(f"{helper}.user-backup-*"))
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


# -- every runtime has its own place; nothing the owner relies on is moved aside --------------------

@pytest.fixture()
def home(tmp_path, monkeypatch) -> Path:
    path = tmp_path / "home"
    path.mkdir()
    for var in ("HOME", "USERPROFILE"):
        monkeypatch.setenv(var, str(path))
    return path


def _files(base: Path) -> dict[str, bytes]:
    return {p.relative_to(base).as_posix(): p.read_bytes() for p in base.rglob("*") if p.is_file()}


def _hooked(home: Path) -> Path:
    """An installed Antigravity package with a registered hook."""
    dest = home / ".gemini" / "config" / "skills"
    assert bps.main(["install", "--runtime", "antigravity", "--dest", str(dest), "--apply"]) == 0
    hooks = {"cost-router": {"PreInvocation": [
        {"type": "command", "command": "python skills\\cost-router\\hook_antigravity.py --event PreInvocation"}]}}
    (dest.parent / "hooks.json").write_text(json.dumps(hooks), encoding="utf-8")
    return dest


def test_antigravity_and_gemini_cli_live_side_by_side(home):
    agy = _hooked(home)
    cli = home / ".gemini" / "skills"
    assert bps.main(["install", "--runtime", "gemini_cli", "--dest", str(cli), "--apply"]) == 0
    for rt, dest in (("antigravity", agy), ("gemini_cli", cli)):
        assert bps.main(["verify", "--runtime", rt, "--dest", str(dest)]) == 0, rt
    assert (agy / "cost-router" / "hook_antigravity.py").is_file()
    assert not (cli / "cost-router" / "hook_antigravity.py").exists()


@pytest.mark.parametrize("rt", ("codex", "gemini_cli"))
def test_another_package_never_lands_on_the_antigravity_one(home, rt, capsys):
    agy = _hooked(home)
    before = _files(agy)
    assert bps.main(["install", "--runtime", rt, "--dest", str(agy), "--apply", "--force", "--allow-duplicate"]) == 1
    assert "--runtime antigravity" in capsys.readouterr().out
    assert _files(agy) == before


def test_force_never_moves_aside_what_a_hooks_json_runs(home, monkeypatch):
    agy = _hooked(home)
    pkg = agy / "cost-router"
    (pkg / "my_hook.py").write_text("# mine\n", encoding="utf-8")
    (pkg / "notes.txt").write_text("mine\n", encoding="utf-8")
    hooks = {"x": {"Stop": [{"command": "cd skills/*router && python MY_HOOK.py"}]}}  # no full path, other case
    (agy / "hooks.json").write_text(json.dumps(hooks), encoding="utf-8")
    # a later package that no longer ships the hook and one library: both become unlisted files
    dropped = ("hook_antigravity.py", "lib/route_state.py")
    m = json.loads((pkg / bps.MANIFEST).read_text(encoding="utf-8"))
    for rel in dropped:
        del m["files"][rel]
    (pkg / bps.MANIFEST).write_text(json.dumps(m), encoding="utf-8")
    monkeypatch.setattr(bps, "EDITION_FILES", tuple(r for r in bps.EDITION_FILES if r not in dropped))
    lines: list[str] = []
    assert bps.install("antigravity", agy, apply=True, force=True, discovery_dirs=[agy], log=lines.append) == 0
    for rel in (*dropped, "my_hook.py"):
        assert (pkg / rel).is_file(), rel
        assert any(line.startswith("KEPT") and rel in line for line in lines), rel
    assert not (pkg / "notes.txt").exists() and list(pkg.glob("notes.txt.user-backup-*"))


@pytest.mark.parametrize("command", [
    "cd skills/cost-router && python -m my_hook",
    "python -m skills.cost-router.lib.MY_HOOK --event Stop",
    "python skills/cost-router/my_hook.py",
])
def test_a_hook_that_stays_is_a_note_for_verify_and_needs_no_force(home, command, capsys):
    """`python -m my_hook` runs my_hook.py too; and verify never gives advice that --force cannot follow."""
    agy = _hooked(home)
    pkg = agy / "cost-router"
    (pkg / "my_hook.py").write_text("CONFIG = 'my_hook_config.json'\n", encoding="utf-8")
    (pkg / "my_hook_config.json").write_text("{}", encoding="utf-8")
    (agy / "hooks.json").write_text(json.dumps({"x": {"Stop": [{"command": command}]}}), encoding="utf-8")
    install = ["install", "--runtime", "antigravity", "--dest", str(agy), "--apply"]
    for extra in ([], ["--force"]):
        capsys.readouterr()
        assert bps.main(install + extra) == 0
        out = capsys.readouterr().out
        for rel in ("my_hook.py", "my_hook_config.json"):
            assert (pkg / rel).is_file() and f"KEPT      {rel}" in out, (extra, rel)
        assert bps.main(["verify", "--runtime", "antigravity", "--dest", str(agy)]) == 0
        out = capsys.readouterr().out
        assert "note: my_hook.py" in out and "PROBLEM" not in out and "--force" not in out


@pytest.mark.parametrize("name, command", [
    ("my_hook.js", "cd skills/cost-router && node my_hook"),
    ("my_hook.mjs", "node skills/cost-router/my_hook"),
    ("my_hook.ps1", "& .\\skills\\cost-router\\my_hook"),
])
def test_a_hook_script_called_without_its_suffix_stays(home, name, command):
    agy = _hooked(home)
    script = agy / "cost-router" / name
    script.write_text("mine\n", encoding="utf-8")
    (agy / "hooks.json").write_text(json.dumps({"x": {"Stop": [{"command": command}]}}), encoding="utf-8")
    assert bps.main(["install", "--runtime", "antigravity", "--dest", str(agy), "--apply", "--force"]) == 0
    assert script.is_file()


def test_a_folder_run_as_a_program_keeps_its_main_file(home):
    agy = _hooked(home)
    pkg = agy / "cost-router"
    (pkg / "__main__.py").write_text("# mine\n", encoding="utf-8")
    verify = ["verify", "--runtime", "antigravity", "--dest", str(agy)]
    assert bps.main(verify) == 1, "the registered hook only names a file inside the folder"
    (agy / "hooks.json").write_text(json.dumps({"x": [{"command": 'python "skills/cost-router" --event Stop'}]}),
                                    encoding="utf-8")
    assert bps.main(["install", "--runtime", "antigravity", "--dest", str(agy), "--apply", "--force"]) == 0
    assert (pkg / "__main__.py").is_file() and bps.main(verify) == 0


def test_a_stray_file_is_not_taken_for_a_hook_because_of_part_of_a_word(home):
    """`router` is a part of `cost-router`: such a file stays a problem and is moved aside."""
    agy = _hooked(home)
    stray = agy / "cost-router" / "lib" / "router.py"
    stray.write_text("# old\n", encoding="utf-8")
    assert bps.main(["verify", "--runtime", "antigravity", "--dest", str(agy)]) == 1
    assert bps.main(["install", "--runtime", "antigravity", "--dest", str(agy), "--apply"]) == 3
    assert bps.main(["install", "--runtime", "antigravity", "--dest", str(agy), "--apply", "--force"]) == 0
    assert not stray.exists()


def _older_gemini_install(agy: Path) -> None:
    """What a forced install of the former 'gemini' package left behind: its files, the hook parked."""
    pkg = agy / "cost-router"
    for rel in bps.EDITION_FILES:
        (pkg / rel).rename((pkg / rel).with_name((pkg / rel).name + ".user-backup-9c07ed76"))
    (pkg / "SKILL.md").write_text("---\nname: cost-router\n---\nold package\n", encoding="utf-8")
    m = json.loads((pkg / bps.MANIFEST).read_text(encoding="utf-8"))
    m["runtime"] = "gemini"
    m["files"] = {rel: bps.sha256_file(pkg / rel) for rel in m["files"] if rel not in bps.EDITION_FILES}
    (pkg / bps.MANIFEST).write_text(json.dumps(m), encoding="utf-8")


@pytest.mark.parametrize("state", ["empty", "older package"])
@pytest.mark.parametrize("rt", ("codex", "gemini", "gemini_cli"))
def test_no_other_package_goes_into_the_antigravity_directory(home, rt, state, capsys):
    agy = home / ".gemini" / "config" / "skills"
    if state != "empty":
        _hooked(home)
        _older_gemini_install(agy)
    before = _files(home)
    for extra in ([], ["--apply"], ["--apply", "--force", "--allow-duplicate"]):
        capsys.readouterr()
        assert bps.main(["install", "--runtime", rt, "--dest", str(agy), *extra]) == 1, extra
        assert "--runtime antigravity" in capsys.readouterr().out
    assert _files(home) == before
    # the right package repairs both states
    assert bps.main(["install", "--runtime", "antigravity", "--dest", str(agy), "--apply"]) == 0
    assert (agy / "cost-router" / "hook_antigravity.py").is_file()


def test_verify_fails_on_a_package_that_already_sits_in_another_runtimes_directory(home, monkeypatch, capsys):
    agy = home / ".gemini" / "config" / "skills"
    with monkeypatch.context() as m:
        m.setattr(bps, "_foreign_dir", lambda *a: None)
        assert bps.main(["install", "--runtime", "gemini_cli", "--dest", str(agy), "--apply"]) == 0
    capsys.readouterr()
    assert bps.main(["verify", "--runtime", "gemini_cli", "--dest", str(agy)]) == 1
    assert "--runtime antigravity" in capsys.readouterr().out


def test_every_runtime_keeps_out_of_the_directories_of_the_others(home):
    own = {rt: list(CATALOGUE[rt]["discovery_dirs"]) for rt in bps.RUNTIMES}
    for rt in bps.RUNTIMES:
        for other in bps.RUNTIMES:
            for folder in own[other]:
                if folder in own[rt]:
                    continue
                dest = str(bps.ROOT / os.path.expanduser(folder))
                assert bps.main(["install", "--runtime", rt, "--dest", dest]) == 1, (rt, folder)
                assert bps.main(["install", "--runtime", rt, "--dest", dest + "/group"]) == 1, (rt, folder)


def test_a_link_to_the_antigravity_directory_is_the_antigravity_directory(home):
    agy = home / ".gemini" / "config" / "skills"
    agy.mkdir(parents=True)
    try:
        (home / ".gemini" / "skills").symlink_to(agy, target_is_directory=True)
    except OSError:
        pytest.skip("symlinks need privileges here")
    dest = home / ".gemini" / "skills"
    assert bps.main(["install", "--runtime", "gemini_cli", "--dest", str(dest), "--apply"]) == 1
    assert not list(agy.iterdir())


@pytest.mark.parametrize("rel", ["hook_antigravity.py", "lib/route_state.py", "SKILL.md"])
def test_verify_reports_an_installed_file_whose_source_moved_on(home, tmp_path, monkeypatch, capsys, rel):
    """A fix to the hook that never reached the installed copy must not verify as OK."""
    agy = _hooked(home)
    verify = ["verify", "--runtime", "antigravity", "--dest", str(agy)]
    assert bps.main(verify) == 0
    source = tmp_path / "edition"
    shutil.copytree(bps.EDITION_SRC, source)
    with (source / rel).open("a", encoding="utf-8") as f:
        f.write("\n# a later fix\n")
    monkeypatch.setattr(bps, "EDITION_SRC", source)
    capsys.readouterr()
    assert bps.main(verify) == 1
    assert f"PROBLEM outdated {rel}" in capsys.readouterr().out
    assert bps.main(["install", "--runtime", "antigravity", "--dest", str(agy), "--apply"]) == 0
    assert bps.main(verify) == 0


def test_verify_reports_a_file_the_package_no_longer_has(home, monkeypatch, capsys):
    agy = _hooked(home)
    monkeypatch.setattr(bps, "EDITION_FILES", tuple(r for r in bps.EDITION_FILES if r != "lib/repo_map.py"))
    capsys.readouterr()
    assert bps.main(["verify", "--runtime", "antigravity", "--dest", str(agy)]) == 1
    assert "outdated lib/repo_map.py" in capsys.readouterr().out


@pytest.mark.parametrize("rt", ("codex", "gemini_cli"))
def test_a_second_cost_router_in_the_shared_home_directory_is_seen(home, rt):
    other = home / ".agents" / "skills" / "imported"
    other.mkdir(parents=True)
    (other / "SKILL.md").write_text("---\nname: cost-router\n---\n", encoding="utf-8")
    dest = home / (".codex" if rt == "codex" else ".gemini") / "skills"
    assert bps.main(["install", "--runtime", rt, "--dest", str(dest), "--apply"]) == 1
    assert not dest.exists()


def test_the_antigravity_text_says_which_model_a_reviewer_subagent_gets(built):
    """The edition allows only flash models for subagents, the shared rules ask for the verifier model."""
    skill = (built["antigravity"].parents[1] / "SKILL.md").read_text(encoding="utf-8")
    part = skill.split("## Route receipt (generated)", 1)[1].split("| Class |", 1)[0]
    assert "`native_verifier_model`" in part and "`flash`" in part and "main session" in part


def test_codex_sees_the_repository_skills_and_finds_one_cost_router(home):
    assert (ROOT / ".agents" / "skills") in bps.default_discovery_dirs("codex")
    dest = home / ".codex" / "skills"
    assert bps.main(["install", "--runtime", "codex", "--dest", str(dest), "--apply"]) == 0
    assert bps.main(["verify", "--runtime", "codex", "--dest", str(dest)]) == 0
    assert home / ".gemini" / "config" / "skills" not in bps.default_discovery_dirs("gemini_cli")


@pytest.mark.parametrize("rt", bps.RUNTIMES)
def test_a_folder_that_holds_another_skill_is_left_alone(tmp_path, rt):
    dest = tmp_path / "skills"
    (dest / "cost-router").mkdir(parents=True)
    (dest / "cost-router" / "SKILL.md").write_bytes(b"\xef\xbb\xbf---\nname: my-own-skill\n---\n")
    (dest / "cost-router" / "data.txt").write_text("mine", encoding="utf-8")
    before = _files(dest)
    for extra in ((), ("--force",)):
        assert _install(rt, dest, dest, "--apply", *extra) == 1
    assert _files(dest) == before


@pytest.mark.parametrize("what", ["folder", "subfolder", "file"])
def test_a_link_in_the_destination_is_never_written_through(tmp_path, what):
    outside = tmp_path / "outside"
    outside.mkdir()
    (outside / "keep.txt").write_text("mine", encoding="utf-8")
    pkg = tmp_path / "skills" / "cost-router"
    pkg.parent.mkdir()
    try:
        if what == "folder":
            pkg.symlink_to(outside, target_is_directory=True)
        else:
            pkg.mkdir()
            if what == "subfolder":
                (pkg / "lib").symlink_to(outside, target_is_directory=True)
            else:
                (pkg / "policy.json").symlink_to(outside / "keep.txt")
    except OSError:
        pytest.skip("symlinks need privileges here")
    assert _install("codex", pkg.parent, pkg.parent, "--apply", "--force") == 1
    assert _files(outside) == {"keep.txt": b"mine"}
