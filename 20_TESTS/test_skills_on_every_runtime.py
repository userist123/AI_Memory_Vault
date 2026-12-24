"""The owner's skills reach every runtime.

`.agents/skills/<name>/SKILL.md` is a generated pointer to `.claude/skills/<name>/SKILL.md`: one body,
one skill root, no second copy that can drift. Every owner skill is either projected or has a written
reason why not; an imported skill never takes an owner skill's name; and graph-orchestrator says what
to do when a runtime does not have something it asks for."""
from __future__ import annotations

import hashlib
import json
import re
import sys
from pathlib import Path

import pytest
import yaml

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "30_SCRIPTS" / "skills"))
import build_provider_skills as bps  # noqa: E402
import build_skill_pointers as gen  # noqa: E402

TARGETS = json.loads((ROOT / "30_SCRIPTS" / "skills" / "skill_targets.json").read_text(encoding="utf-8"))
INSTALLS = TARGETS["installs"]
OWNER = sorted(p.name for p in (ROOT / ".claude" / "skills").iterdir() if (p / "SKILL.md").is_file())
AGENTS = ROOT / ".agents" / "skills"
PACKAGE = "cost-router"  # delivered per runtime by build_provider_skills.py


def _front(path: Path) -> dict:
    text = path.read_text(encoding="utf-8-sig")
    return yaml.safe_load(text.split("---", 2)[1])


# -- the two lists ------------------------------------------------------------------------------

def test_every_owner_skill_is_projected_or_has_a_reason():
    pointers, none = TARGETS["pointers"], TARGETS["no_pointer"]
    assert not set(pointers) & set(none)
    assert sorted(set(pointers) | set(none)) == OWNER
    assert all(isinstance(reason, str) and reason.strip() for reason in none.values())


def test_every_owner_skill_is_installed_or_has_a_reason_for_each_runtime():
    project, claude_only = TARGETS["project_only"], TARGETS["claude_only"]
    own = TARGETS["own_installer"]
    claude = set(INSTALLS["claude"])
    assert not claude & set(project) and not claude & set(own)
    assert sorted(claude | set(project) | set(own)) == OWNER
    assert set(claude_only) <= claude
    for runtime in ("codex", "gemini", "antigravity"):
        assert set(INSTALLS[runtime]) == claude - set(claude_only), runtime
        assert PACKAGE in INSTALLS[runtime]
    assert all(r.strip() for r in (*project.values(), *claude_only.values(), *own.values()))


def test_each_runtime_has_its_own_home_directory():
    paths = TARGETS["paths"]
    assert paths["gemini"] == "{home}/.gemini/skills"
    assert paths["antigravity"] == "{home}/.gemini/config/skills"
    assert len(set(paths.values())) == len(paths) == 4


# -- the committed pointers ---------------------------------------------------------------------

def test_committed_pointers_are_current():
    lines: list[str] = []
    assert gen.main(["--check"], log=lines.append) == 0, "\n".join(lines)


@pytest.mark.parametrize("name", sorted(TARGETS["pointers"]))
def test_a_pointer_is_complete_for_a_reader_who_opens_it(name):
    source = ROOT / ".claude" / "skills" / name / "SKILL.md"
    text = (AGENTS / name / "SKILL.md").read_text(encoding="utf-8")
    front = _front(AGENTS / name / "SKILL.md")
    assert front["name"] == name == _front(source)["name"]
    assert 0 < len(front["description"]) <= 1024
    assert f"Source of truth: `.claude/skills/{name}/SKILL.md`, read it before acting." in text
    digest = hashlib.sha256(source.read_bytes().replace(b"\r\n", b"\n")).hexdigest()
    assert f"source-sha256: {digest}" in text
    assert "## Tool names used in that file" in text and "## Not available on this runtime" in text
    for word in ("hook", "helper agent"):
        assert word in text
    for need in TARGETS["pointers"][name]:
        assert need in text
    assert len(text.encode("utf-8")) < 4096, "a pointer, not a copy"


def test_each_projected_name_exists_in_one_skill_root_only():
    found = bps.scan_skill_names([AGENTS, ROOT / ".codex" / "skills"])
    low: dict[str, list[Path]] = {}
    for declared, paths in found.items():
        low.setdefault(declared.casefold(), []).extend(paths)
    for name in TARGETS["pointers"]:
        assert low.get(name) == [(AGENTS / name).resolve()], name
    assert PACKAGE not in low, "the installed Codex package must be the only 'cost-router'"


def test_a_folder_in_both_roots_is_a_pointer_or_the_antigravity_edition():
    for name in OWNER:
        other = AGENTS / name
        if not other.is_dir():
            continue
        if name == PACKAGE:
            assert bps.skill_name_of(other / "SKILL.md") == "cost-router-antigravity"
            continue
        assert gen.MARKER in (other / "SKILL.md").read_text(encoding="utf-8"), name
        assert [p.name for p in other.iterdir()] == ["SKILL.md"], name


def test_the_imported_text_skill_has_its_own_name_and_the_owner_keeps_unslop():
    folder = AGENTS / "unslop-text"
    assert _front(folder / "SKILL.md")["name"] == "unslop-text"
    prov = json.loads((folder / "PROVENANCE.json").read_text(encoding="utf-8"))
    assert prov["target_installed_path"] == ".agents/skills/unslop-text"
    assert prov["renamed_from"] == ".agents/skills/unslop"
    assert prov["content_hash"] == hashlib.sha256((folder / "SKILL.md").read_bytes()).hexdigest()
    assert prov["upstream_content_hash"].startswith("ec35dfc1")
    assert prov["source_url"] and prov["original_raw_path"].endswith("/skills/unslop/SKILL.md")
    catalog = (ROOT / "01_ARCHITECTURE" / "knowledge" / "Master_Skills_Catalog_251.md").read_text(encoding="utf-8")
    # The catalogue is a note the owner attested; until the owner renews it, its row leads here through renamed_from.
    assert any(f"| `{Path(place).name}` | `{place}` |" in catalog for place in (prov["target_installed_path"], prov["renamed_from"]))
    assert "Damir" not in (folder / "SKILL.md").read_text(encoding="utf-8")
    assert "vibecoded" in _front(AGENTS / "unslop" / "SKILL.md")["description"]


# -- the generator ------------------------------------------------------------------------------

@pytest.fixture()
def vault(tmp_path) -> Path:
    """A small vault: two owner skills, one of them projected."""
    skills = tmp_path / ".claude" / "skills"
    (skills / "alpha").mkdir(parents=True)
    (skills / "alpha" / "SKILL.md").write_text(
        "---\nname: alpha\ndescription: Does alpha - \"cere alpha\".\n---\nbody\n", encoding="utf-8")
    (skills / "local").mkdir()
    (skills / "local" / "SKILL.md").write_text("---\nname: local\ndescription: x\n---\n", encoding="utf-8")
    config = tmp_path / "30_SCRIPTS" / "skills"
    config.mkdir(parents=True)
    (config / "skill_targets.json").write_text(json.dumps(
        {"pointers": {"alpha": ["Needs one PC."]}, "no_pointer": {"local": "only here"}}), encoding="utf-8")
    return tmp_path


def _gen(root: Path, *args: str) -> tuple[int, str]:
    lines: list[str] = []
    return gen.main(["--root", str(root), *args], log=lines.append), "\n".join(lines)


def _tree(root: Path) -> dict[str, bytes]:
    return {p.relative_to(root).as_posix(): p.read_bytes() for p in root.rglob("*") if p.is_file()}


def test_check_fails_on_a_missing_pointer_and_writes_nothing(vault):
    before = _tree(vault)
    rc, out = _gen(vault, "--check")
    assert rc == 1 and "missing" in out and "alpha" in out
    assert _tree(vault) == before and not (vault / ".agents").exists()


def test_generate_then_check_then_source_changes(vault):
    assert _gen(vault)[0] == 0
    pointer = vault / ".agents" / "skills" / "alpha" / "SKILL.md"
    assert _front(pointer)["description"] == 'Does alpha - "cere alpha".'
    assert "Needs one PC." in pointer.read_text(encoding="utf-8")
    assert not (vault / ".agents" / "skills" / "local").exists()
    assert _gen(vault, "--check")[0] == 0
    source = vault / ".claude" / "skills" / "alpha" / "SKILL.md"
    source.write_text(source.read_text(encoding="utf-8") + "more\n", encoding="utf-8")
    rc, out = _gen(vault, "--check")
    assert rc == 1 and "stale" in out
    assert _gen(vault)[0] == 0 and _gen(vault, "--check")[0] == 0


def test_a_bom_and_crlf_source_give_the_same_pointer(vault):
    pointer = vault / ".agents" / "skills" / "alpha" / "SKILL.md"
    source = vault / ".claude" / "skills" / "alpha" / "SKILL.md"
    plain = source.read_bytes().replace(b"\r\n", b"\n")  # Python wrote it with the line ends of this system
    source.write_bytes(plain)
    assert _gen(vault)[0] == 0
    first = pointer.read_bytes()
    source.write_bytes(plain.replace(b"\n", b"\r\n"))
    assert _gen(vault, "--check")[0] == 0, "a CRLF checkout is not a change"
    source.write_bytes(b"\xef\xbb\xbf" + plain)
    assert _gen(vault)[0] == 0
    assert _front(pointer)["name"] == "alpha"
    assert pointer.read_bytes().split(b"source-sha256")[0] == first.split(b"source-sha256")[0]
    assert not pointer.read_bytes().startswith(b"\xef\xbb\xbf") and b"\r" not in pointer.read_bytes()


def test_long_and_block_descriptions_are_cut_at_a_sentence(vault):
    source = vault / ".claude" / "skills" / "alpha" / "SKILL.md"
    source.write_text("---\nname: alpha\ndescription: >-\n  " + "First sentence here. " * 40 + "\n  "
                      + "Second line. " * 40 + "\n---\n", encoding="utf-8")
    assert _gen(vault)[0] == 0
    text = _front(vault / ".agents" / "skills" / "alpha" / "SKILL.md")["description"]
    assert 500 < len(text) <= 1024 and text.endswith(".")


@pytest.mark.parametrize("folder", ["alpha", "other-folder"])
def test_an_imported_skill_with_an_owner_name_stops_the_generator(vault, folder):
    imported = vault / ".agents" / "skills" / folder
    imported.mkdir(parents=True)
    (imported / "SKILL.md").write_text("---\nname: Alpha\n---\nimported\n", encoding="utf-8")
    before = _tree(vault)
    for args in ((), ("--check",)):
        rc, out = _gen(vault, *args)
        assert rc != 0 and folder in out
    assert _tree(vault) == before, "nothing is overwritten and nothing is added"


def test_an_imported_skill_with_the_name_of_an_unprojected_owner_skill_stops_the_generator(vault):
    imported = vault / ".agents" / "skills" / "other-folder"
    imported.mkdir(parents=True)
    (imported / "SKILL.md").write_text("---\nname: Local\n---\nimported\n", encoding="utf-8")
    before = _tree(vault)
    for args in ((), ("--check",)):
        rc, out = _gen(vault, *args)
        assert rc == 3 and "other-folder" in out
    assert _tree(vault) == before


def test_an_owner_skill_in_neither_list_stops_the_generator(vault):
    extra = vault / ".claude" / "skills" / "forgotten"
    extra.mkdir()
    (extra / "SKILL.md").write_text("---\nname: forgotten\ndescription: x\n---\n", encoding="utf-8")
    before = _tree(vault)
    for args in ((), ("--check",)):
        rc, out = _gen(vault, *args)
        assert rc == 2 and "forgotten" in out
    assert _tree(vault) == before


@pytest.mark.parametrize("front", [
    "description: Use when A\n  or when B happens.\nname: x",
    "description: Use when A\n\n  or when B happens.  # a remark\nname: x",
    "description: Use C# and issue#12 # a remark\nname: x",
    "description:\n  Use when A\n  or B. # a remark\nname: x",
    'description: "Use # when \\"A\\"\n  or B." # a remark\nname: x',
    "description: 'It''s # A\n  or B.' # a remark\nname: x",
    "description: >- # a remark\n  Use # A\n  or B.\nname: x",
    "description: |\n  Use A\n  or B.\nname: x",
])
def test_a_description_is_read_like_yaml_reads_it(front):
    assert gen.description_of(front) == " ".join(yaml.safe_load(front)["description"].split())


@pytest.mark.parametrize("name", OWNER)
def test_the_description_of_every_owner_skill_is_read_like_yaml_reads_it(name):
    source = ROOT / ".claude" / "skills" / name / "SKILL.md"
    front = bps._FRONT.match(source.read_text(encoding="utf-8-sig")).group(1)
    assert gen.description_of(front) == " ".join(_front(source)["description"].split())


@pytest.mark.parametrize("extra", ["notes.md", "PROVENANCE.json"])
def test_a_folder_with_other_files_is_left_alone(vault, extra):
    assert _gen(vault)[0] == 0
    folder = vault / ".agents" / "skills" / "alpha"
    (folder / extra).write_text("{}", encoding="utf-8")
    (folder / "SKILL.md").write_text((folder / "SKILL.md").read_text(encoding="utf-8") + "x\n", encoding="utf-8")
    before = _tree(vault)
    rc, out = _gen(vault)
    assert rc != 0 and extra in out
    assert _tree(vault) == before


@pytest.mark.parametrize("what", ["folder", "file"])
def test_a_symlink_in_the_destination_is_never_written_through(vault, tmp_path_factory, what):
    outside = tmp_path_factory.mktemp("outside")
    (outside / "SKILL.md").write_text(f"{gen.MARKER}\nkeep\n", encoding="utf-8")
    skills = vault / ".agents" / "skills"
    skills.mkdir(parents=True)
    try:
        if what == "folder":
            (skills / "alpha").symlink_to(outside, target_is_directory=True)
        else:
            (skills / "alpha").mkdir()
            (skills / "alpha" / "SKILL.md").symlink_to(outside / "SKILL.md")
    except OSError:
        pytest.skip("symlinks need privileges here")
    rc, out = _gen(vault)
    assert rc != 0 and "link" in out
    assert (outside / "SKILL.md").read_text(encoding="utf-8").endswith("keep\n")


def test_a_pointer_left_behind_is_reported_not_deleted(vault):
    assert _gen(vault)[0] == 0
    config = vault / "30_SCRIPTS" / "skills" / "skill_targets.json"
    config.write_text(json.dumps({"pointers": {}, "no_pointer": {"alpha": "r", "local": "r"}}), encoding="utf-8")
    rc, out = _gen(vault, "--check")
    assert rc == 1 and "alpha" in out
    assert (vault / ".agents" / "skills" / "alpha" / "SKILL.md").is_file()


@pytest.mark.parametrize("name", ["../x", "a/b", "a\\b", "..", "C:x"])
def test_a_name_that_is_a_path_is_refused(vault, name):
    config = vault / "30_SCRIPTS" / "skills" / "skill_targets.json"
    config.write_text(json.dumps({"pointers": {name: []}, "no_pointer": {}}), encoding="utf-8")
    before = _tree(vault)
    assert _gen(vault)[0] != 0
    assert _tree(vault) == before


def test_an_imported_link_that_leaves_the_vault_is_reported_not_crashed(vault, tmp_path_factory):
    outside = tmp_path_factory.mktemp("elsewhere")
    (outside / "SKILL.md").write_text("---\nname: alpha\n---\n", encoding="utf-8")
    (vault / ".agents" / "skills").mkdir(parents=True)
    try:
        (vault / ".agents" / "skills" / "borrowed").symlink_to(outside, target_is_directory=True)
    except OSError:
        pytest.skip("symlinks need privileges here")
    rc, out = _gen(vault)
    assert rc == 3 and "CONFLICT" in out and not (vault / ".agents" / "skills" / "alpha").exists()


# -- graph-orchestrator works alone -------------------------------------------------------------

GRAPH = (ROOT / ".claude" / "skills" / "graph-orchestrator" / "SKILL.md").read_text(encoding="utf-8")
REPLICA = {p.name: (p / "SKILL.md").read_text(encoding="utf-8") for p in sorted(AGENTS.glob("replica-*"))}


def _rows() -> dict[str, str]:
    """First cell -> second cell of every table row of the preflight section."""
    section = GRAPH.split("## 1. Preflight", 1)[1].split("\n## ", 1)[0]
    rows = (line.strip().strip("|").split("|") for line in section.splitlines() if line.startswith("|"))
    return {cells[0].strip(): cells[1].strip() for cells in rows if len(cells) == 2}


def test_preflight_maps_every_step_that_is_not_vendored():
    named = {m for text in REPLICA.values() for m in re.findall(r"/(replica-[a-z]+)", text)}
    missing = named - set(REPLICA)
    assert missing == {"replica-design", "replica-backend", "replica-test", "replica-diff", "replica-launch"}
    rows = _rows()
    for step in (*missing, "contrast.py"):
        cell = next((value for key, value in rows.items() if step in key), None)
        assert cell, f"no stand-in for {step}"
        assert re.search(r"`[a-z][a-z-]+`", cell) or "BLOCKED" in cell, step


def test_preflight_stand_ins_exist():
    skills = set(OWNER) | set(REPLICA)
    agents = {p.stem for p in (ROOT / ".claude" / "agents").glob("*.md")}
    for cell in _rows().values():
        for name in re.findall(r"`([a-z]+(?:-[a-z]+)+)`", cell):
            if name != "chrome-devtools":
                assert name in skills | agents, name


def test_preflight_covers_what_a_runtime_may_lack_and_names_no_absolute_path():
    section = GRAPH.split("## 1. Preflight", 1)[1].split("\n## ", 1)[0]
    for need in (".agents/skills/replica-", "chrome-devtools", "memory_search", "recall_cli", "subagent", "BLOCKED"):
        assert need in section, need
    assert not re.search(r"(?<![\w.])(?:[A-Za-z]:\\|/home/|/Users/|~/)", GRAPH)  # hygiene: intentional-absolute-path


# -- the short skill list of Antigravity ----------------------------------------------------------

def _imported(vault: Path, name: str) -> None:
    (vault / ".agents" / "skills" / name).mkdir(parents=True)
    (vault / ".agents" / "skills" / name / "SKILL.md").write_text(f"---\nname: {name}\n---\n", encoding="utf-8")


def _manifest(vault: Path) -> dict:
    return json.loads((vault / ".agents" / "skills.json").read_text(encoding="utf-8"))


def test_the_imported_folders_are_excluded_and_ours_are_not(vault):
    for name in ("zeta", "beta", "written-here"):
        _imported(vault, name)
    (vault / ".agents" / "skills" / "no-skill-here").mkdir()
    (vault / "04_CONFIG").mkdir()
    (vault / "04_CONFIG" / "vault_domains.yaml").write_text(
        'domains:\n  skills.reviewed:\n    # reviewed\n    roots:\n'
        '      - ".agents/skills/written-here/SKILL.md"\n    trust: verified\n  other:\n'
        '    roots:\n      - ".agents/skills/beta/SKILL.md"\n', encoding="utf-8")
    rc, out = _gen(vault, "--check")
    assert rc == 1 and "skills.json" in out and not (vault / ".agents" / "skills.json").exists()
    assert _gen(vault)[0] == 0
    assert _manifest(vault) == {"exclude": ["beta", "zeta"]}
    assert _gen(vault, "--check")[0] == 0
    _imported(vault, "newcomer")
    rc, out = _gen(vault, "--check")
    assert rc == 1 and "stale .agents/skills.json" in out
    assert _gen(vault)[0] == 0 and _manifest(vault)["exclude"] == ["beta", "newcomer", "zeta"]


@pytest.mark.parametrize("content", ['{"entries": [{"path": "x"}]}', "not json", "[]"])
def test_a_manifest_somebody_else_wrote_is_not_overwritten(vault, content):
    _imported(vault, "beta")
    (vault / ".agents" / "skills.json").write_text(content, encoding="utf-8")
    rc, out = _gen(vault)
    assert rc == 3 and "skills.json" in out
    assert (vault / ".agents" / "skills.json").read_text(encoding="utf-8") == content
    assert not (vault / ".agents" / "skills" / "alpha").exists()


def test_the_committed_manifest_hides_the_library_and_no_skill_of_ours():
    excluded = json.loads((ROOT / ".agents" / "skills.json").read_text(encoding="utf-8"))["exclude"]
    assert excluded == sorted(set(excluded)) and len(excluded) > 2000
    ours = set(TARGETS["pointers"]) | set(TARGETS["no_pointer"]) | _as_yaml(DOMAINS)
    assert "vault-operations" in ours and not ours & set(excluded)
    assert all((AGENTS / name).is_dir() for name in excluded)


ENTRY = '      - ".agents/skills/vault-operations/SKILL.md"\n'
DOMAINS = (ROOT / "04_CONFIG" / "vault_domains.yaml").read_text(encoding="utf-8")


def _reviewed_from(tmp_path: Path, text: str) -> set[str]:
    (tmp_path / "04_CONFIG").mkdir(exist_ok=True)
    (tmp_path / "04_CONFIG" / "vault_domains.yaml").write_text(text, encoding="utf-8")
    return gen.reviewed_skills(tmp_path)


def _as_yaml(text: str) -> set[str]:
    return {Path(p).parent.name for p in yaml.safe_load(text)["domains"]["skills.reviewed"]["roots"]}


def test_the_reviewed_skills_are_the_ones_yaml_sees():
    assert gen.reviewed_skills(ROOT) == _as_yaml(DOMAINS) and "vault-operations" in _as_yaml(DOMAINS)


@pytest.mark.parametrize("new", [ENTRY, "  # a note\n" + ENTRY, "# a note\n\n" + ENTRY,
                                 ENTRY.rstrip("\n") + "  # a note\n"])
def test_a_comment_in_the_reviewed_list_hides_nothing(tmp_path, new):
    text = DOMAINS.replace(ENTRY, new)
    assert _reviewed_from(tmp_path, text) == _as_yaml(DOMAINS)


@pytest.mark.parametrize("old,new", [
    (ENTRY, ENTRY.replace('"', "")),
    (ENTRY, ENTRY.replace('"', "'")),
    (ENTRY, "      -\n        " + ENTRY.strip()[2:] + "\n"),
    (ENTRY, "  " + ENTRY.strip() + "\n"),
    ("    roots:\n      - \".agents/skills/cost-router", "    roots: []\n    was:\n      - \".agents/skills/cost-router"),
    ("  skills.reviewed:\n", "  skills.checked:\n"),
])
def test_a_reviewed_list_in_another_form_stops_the_generator(tmp_path, old, new):
    assert old in DOMAINS
    with pytest.raises(gen.PointerError):
        _reviewed_from(tmp_path, DOMAINS.replace(old, new))


def test_without_the_domain_file_nothing_is_excluded(vault):
    _imported(vault, "beta")
    rc, out = _gen(vault)
    assert rc == 2 and "vault_domains.yaml" in out and not (vault / ".agents" / "skills.json").exists()
