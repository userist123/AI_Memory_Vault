"""install_skills.py: one command per AI program puts the owner's skills in place.

It installs what is in this repository's last commit into a temporary home; the real home is never read. What must
hold: looking and planning write nothing, a second run changes nothing, whatever it replaces is kept, a file it may
not replace is reported and left alone, and the commands it prints name things that exist."""
from __future__ import annotations

import os
import re
import shlex
import subprocess
import sys
from pathlib import Path

import pytest
import yaml

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "30_SCRIPTS" / "skills"))
import install_skills as ins  # noqa: E402

PROGRAMS = tuple(ins.PROGRAMS)
PACKAGED = tuple(p for p in PROGRAMS if p != "claude")
GUIDE = (ROOT / ins.GUIDE).read_text(encoding="utf-8")


@pytest.fixture(scope="module")
def manifest():
    return ins.sm.build_manifest(ROOT, "HEAD", ins.sm.DEFAULT_TARGETS_FILE)


@pytest.fixture()
def run(tmp_path, monkeypatch, manifest):
    """run("codex", "--apply") -> (exit code, what it printed), in an empty home without any AI program."""
    home = tmp_path / "home"
    home.mkdir()
    monkeypatch.setenv("HOME", str(home))
    monkeypatch.setenv("USERPROFILE", str(home))
    monkeypatch.setattr(ins.shutil, "which", lambda name: None)
    monkeypatch.setattr(ins.sm, "build_manifest", lambda *_: manifest)

    def call(*argv):
        lines: list[str] = []
        return ins.main(list(argv), log=lines.append), "\n".join(lines)

    call.home = home
    return call


def _state(home: Path) -> dict:
    return {p.relative_to(home).as_posix(): p.read_bytes() if p.is_file() else None for p in home.rglob("*")}


def _wanted(manifest: dict, program: str) -> dict:
    return manifest["targets_config"]["installs"][program]


def _commands(text: str) -> list[str]:
    """The lines printed under a step: five spaces, then the command."""
    return [line[5:] for line in text.splitlines() if re.match(r" {5}\S", line)]


# -- looking and planning ------------------------------------------------------------------------

def test_a_look_names_every_program_and_writes_nothing(run):
    (run.home / ".codex").mkdir()
    before = _state(run.home)
    code, text = run()
    assert code == 0 and _state(run.home) == before
    assert "Codex: 0 of 14 skills in place" in text and "missing: " in text
    for title in ("Claude Code", "Gemini CLI", "Antigravity"):
        assert f"{title}: not on this computer" in text


@pytest.mark.parametrize("program", PROGRAMS)
def test_a_plan_writes_nothing_and_names_every_skill(run, manifest, program):
    code, text = run(program)
    assert code == 0 and _state(run.home) == {}
    assert text.endswith("Nothing written. Add --apply to do it.")
    for skill in _wanted(manifest, program):
        named = re.search(rf"^  {re.escape(skill)}: \d+ file", text, re.M)
        assert bool(named) == ((program, skill) != ("claude", ins.OWN)), skill


def test_apply_needs_the_name_of_a_program(run):
    with pytest.raises(SystemExit) as stop:
        run("--apply")
    assert stop.value.code == 2 and _state(run.home) == {}


def test_without_git_history_it_says_so_and_writes_nothing(tmp_path):
    env = {**os.environ, "HOME": str(tmp_path), "USERPROFILE": str(tmp_path), "GIT_DIR": str(tmp_path / "none")}
    done = subprocess.run([sys.executable, str(ROOT / "30_SCRIPTS/skills/install_skills.py"), "codex", "--apply"],
                          capture_output=True, text=True, encoding="utf-8", env=env, timeout=60)
    assert done.returncode == 2 and done.stdout.startswith("install_skills: ")
    assert "Traceback" not in done.stderr and _state(tmp_path) == {}


# -- installing ----------------------------------------------------------------------------------

@pytest.mark.parametrize("program", PROGRAMS)
def test_apply_puts_every_skill_in_place_and_a_second_run_changes_nothing(run, manifest, program):
    code, text = run(program, "--apply")
    wanted = _wanted(manifest, program)
    installed = {p.parent.name for p in ins.folder_of(program).glob("*/SKILL.md")}
    left_out = {ins.OWN} if program == "claude" else set()
    assert code == 0 and installed == set(wanted) - left_out
    assert f"{len(installed)} of {len(wanted)} skills in place." in text
    for skill in installed - {ins.OWN}:
        committed = subprocess.run(["git", "-C", str(ROOT), "show", f"HEAD:{wanted[skill]['source']}/{skill}/SKILL.md"],
                                   capture_output=True, check=True).stdout
        assert (ins.folder_of(program) / skill / "SKILL.md").read_bytes() == committed
    # only the skills folder of this program was written
    assert [p for p in run.home.rglob("*") if p.is_file() and ins.folder_of(program) not in p.parents] == []

    before = _state(run.home)
    again, text = run(program, "--apply")
    assert again == 0 and _state(run.home) == before
    assert not re.search(r"^  \S+: \d+ file", text, re.M)


def test_claude_codes_cost_router_is_left_to_its_own_installer(run):
    code, text = run("claude", "--apply")
    assert code == 0 and "missing: cost-router" in text
    assert not (ins.folder_of("claude") / ins.OWN).exists() and not (run.home / ".claude" / "settings.json").exists()
    assert any(c.endswith(ins.OWN_INSTALLER) for c in _commands(text))
    assert "start it yourself" in text

    mine = ins.folder_of("claude") / ins.OWN / "SKILL.md"  # an installed release, whatever its content
    mine.parent.mkdir()
    mine.write_text("another release", encoding="utf-8")
    code, text = run("claude", "--apply")
    assert code == 0 and mine.read_text(encoding="utf-8") == "another release" and "missing" not in text


def test_an_edited_skill_file_is_replaced_and_kept(run):
    run("codex", "--apply")
    page = ins.folder_of("codex") / "designer-ui" / "SKILL.md"
    good = page.read_bytes()
    page.write_bytes(good + b"\nmine\n")
    assert "designer-ui: 1 file(s), replaces SKILL.md" in run("codex")[1]
    assert page.read_bytes().endswith(b"mine\n")  # the plan did not touch it
    code, text = run("codex", "--apply")
    assert code == 0 and page.read_bytes() == good
    kept = [p for p in run.home.rglob("*") if p.is_file() and p.read_bytes() == good + b"\nmine\n"]
    assert len(kept) == 1 and str(kept[0]).startswith(re.search(r"kept in (.+)", text).group(1))


@pytest.mark.parametrize("program", PACKAGED)
def test_an_edited_cost_router_package_is_reported_and_left_alone(run, program):
    run(program, "--apply")
    page = ins.folder_of(program) / ins.OWN / "SKILL.md"
    page.write_bytes(page.read_bytes() + b"\nmine\n")
    edited = page.read_bytes()
    code, text = run(program, "--apply")
    assert code == 1 and page.read_bytes() == edited
    assert re.search(r"^  cost-router: \S", text, re.M)
    good, bad = ins.look(ins.sm.build_manifest(), program)
    assert set(bad) == {ins.OWN} and "SKILL.md" in bad[ins.OWN] and ins.OWN not in good


def test_a_skill_folder_that_is_a_link_is_not_written_through(run, tmp_path):
    other = tmp_path / "other"
    other.mkdir()
    folder = ins.folder_of("codex")
    folder.mkdir(parents=True)
    try:
        (folder / "designer-ui").symlink_to(other, target_is_directory=True)
    except OSError:
        pytest.skip("links need more rights on this system")
    run("codex", "--apply")
    assert list(other.iterdir()) == []


# -- what it prints for a person -----------------------------------------------------------------

@pytest.mark.parametrize("program", PROGRAMS)
def test_the_printed_commands_name_things_that_exist(run, program):
    _, text = run(program, "--apply")
    commands = _commands(text)
    connect = next(c for c in commands if " mcp add " in c)
    words = shlex.split(connect)
    assert words[0] == ins.PROGRAMS[program][2] and "vault-memory" in words
    principal = words[words.index("--principal") + 1]
    assert principal in yaml.safe_load((ROOT / "04_CONFIG/access_policy.yaml").read_text(encoding="utf-8"))["principals"]
    paths = [word for c in commands for word in shlex.split(c) if "/" in word]
    assert ROOT.as_posix() + "/" + ins.SERVER in paths
    assert all(Path(word).is_file() for word in paths), paths
    secret = next(c for c in commands if "recall_cli.py" in c)
    source = (ROOT / "03_IMPLEMENTATION/packages/interfaces/recall_cli.py").read_text(encoding="utf-8")
    assert "--init-secret" in shlex.split(secret) and 'add_argument("--init-secret"' in source
    assert commands.index(secret) < commands.index(connect)


@pytest.mark.parametrize("program", sorted(ins.GLOBAL_FILE))
def test_the_global_file_step_names_a_part_of_the_guide(run, program):
    _, text = run(program, "--apply")
    line = next(line for line in text.splitlines() if ins.GLOBAL_FILE[program] in line)
    part = re.search(r'"([^"]+)"', line).group(1)
    assert re.search(rf"^## .*{re.escape(part)}$", GUIDE, re.M) and ins.GUIDE in line


@pytest.mark.parametrize("absent", [(), ("mcp",), ("mcp", "yaml")])
def test_it_asks_for_the_python_packages_that_are_missing(run, monkeypatch, absent):
    real = ins.importlib.util.find_spec
    monkeypatch.setattr(ins.importlib.util, "find_spec",
                        lambda name, *a: None if name in absent else object() if name in ("mcp", "yaml") else real(name, *a))
    pip = [c for c in _commands(run("codex", "--apply")[1]) if " pip install " in c]
    pins = (ROOT / "requirements-memory-v6.txt").read_text(encoding="utf-8").splitlines()
    assert len(pip) == (1 if absent else 0)
    if pip:
        wanted = pip[0].split(" pip install ")[1].split()
        assert len(wanted) == len(absent) and all(pin in pins for pin in wanted), wanted


def test_the_printed_python_is_the_one_that_runs_the_script(monkeypatch, tmp_path):
    here = str(tmp_path / "bin" / "python3")
    monkeypatch.setattr(ins.sys, "executable", here)
    monkeypatch.setattr(ins.shutil, "which", lambda name: here if name == "python3" else None)
    assert ins.interpreter() == "python3"
    # a virtual environment: the shell finds another Python, without the packages of this one
    monkeypatch.setattr(ins.shutil, "which", lambda name: "/usr/bin/" + name)
    assert ins.interpreter() == ins.quoted(here)
    monkeypatch.setattr(ins.sys, "executable", "C:\\Program Files\\Python\\python.exe")
    assert ins.interpreter().endswith('"C:/Program Files/Python/python.exe"')
