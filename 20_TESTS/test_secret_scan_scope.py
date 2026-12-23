"""The required check reads the history that a pull request puts on main; every other branch is read once a day.

One invented example on one branch used to stop every pull request. Both workflow scripts run here as they are, in a small
repository, with a stand-in for the container that reads the commits `gitleaks git` would read.
"""
from __future__ import annotations

import os
import re
import shutil
import subprocess
import sys
from pathlib import Path

import pytest
import yaml

WORKFLOWS = Path(__file__).resolve().parents[1] / ".github" / "workflows"
MARK = "planted-by-the-test"
pytestmark = pytest.mark.skipif(os.name == "nt" or not all(map(shutil.which, ("bash", "git", "jq"))),
                                reason="the scripts are written for the Linux runner")

# gitleaks 8.30.1, sources/git.go: `git log -p -U0`, then the given options, or these when none are given
CONTAINER = """#!{python}
import json, os, subprocess, sys
args = sys.argv[1:]
given = [a.split("=", 1)[1] for a in args if a.startswith("--log-opts=")]
options = given[0].split(" ") if given else ["--full-history", "--all", "--diff-filter=tuxdb"]
log = subprocess.run(["git", "log", "-p", "-U0", "--format=commit %H", *options], capture_output=True, text=True, check=True)
commit, found = "", []
for line in log.stdout.splitlines():
    if line.startswith("commit "):
        commit = line.split()[1]
    elif line.startswith("+") and {mark!r} in line:
        found.append(dict(Commit=commit, RuleID="planted", File="a.txt", StartLine=1, Fingerprint=commit + ":a.txt:planted:1"))
folder = next(a.rsplit(":", 1)[0] for a in args if a.endswith(":/evidence"))
with open(os.path.join(folder, os.path.basename(args[args.index("--report-path") + 1])), "w") as report:
    json.dump(found, report)
print("Finding: REDACTED" if found else "no leaks found")
sys.exit(int(args[args.index("--exit-code") + 1]) if found else 0)
"""
REQUIRED = ("r001-enforcement.yml", "Git-history gitleaks (fail closed)")
DAILY = ("git-history-scan.yml", "Scan the history of every branch")


def _script(workflow: str, step: str) -> str:
    jobs = yaml.safe_load((WORKFLOWS / workflow).read_text(encoding="utf-8"))["jobs"]
    return next(s["run"] for job in jobs.values() for s in job["steps"] if s.get("name") == step)


class Repo:
    """main, `mine` (the pull request, checked out) and `other`, a branch that carries the planted text."""

    def __init__(self, tmp: Path):
        self.work, self.summary, tools = tmp / "work", tmp / "summary.md", tmp / "tools"
        for folder in (self.work, tools, tmp / "evidence"):
            folder.mkdir()
        container = tools / "docker"
        container.write_text(CONTAINER.format(python=sys.executable, mark=MARK), encoding="utf-8")
        container.chmod(0o755)
        self.env = {**os.environ, "HOME": str(tmp), "PATH": f"{tools}{os.pathsep}{os.environ['PATH']}",
                    "R001_DIR": str(tmp / "evidence"), "RUNNER_TEMP": str(tmp / "temp"),
                    "GITHUB_STEP_SUMMARY": str(self.summary), "GIT_CONFIG_NOSYSTEM": "1",
                    **{f"GIT_{who}_{what}": "t" for who in ("AUTHOR", "COMMITTER") for what in ("NAME", "EMAIL")}}
        self.git("init", "-q", "-b", "main")
        self.commit("start")
        self.git("checkout", "-q", "-b", "other")
        self.planted = self.commit(MARK)
        self.git("update-ref", "refs/remotes/origin/other", self.planted)
        self.git("checkout", "-q", "-b", "mine", "main")
        self.commit("mine")

    def git(self, *args: str) -> str:
        return subprocess.run(["git", *args], cwd=self.work, env=self.env, check=True, capture_output=True,
                              text=True).stdout.strip()

    def commit(self, text: str) -> str:
        (self.work / "a.txt").write_text(text + "\n", encoding="utf-8")
        self.git("add", "a.txt")
        self.git("commit", "-q", "-m", "x")
        return self.git("rev-parse", "HEAD")

    def scan(self, step) -> subprocess.CompletedProcess:
        return subprocess.run(["bash", "-c", _script(*step)], cwd=self.work, env=self.env, capture_output=True, text=True,
                              timeout=60)


@pytest.fixture
def repo(tmp_path):
    return Repo(tmp_path)


def test_the_required_check_leaves_other_branches_alone(repo):
    result = repo.scan(REQUIRED)
    assert result.returncode == 0, result.stdout + result.stderr


def test_the_required_check_still_reads_the_whole_history_of_the_pull_request(repo):
    repo.commit(MARK)
    repo.commit("removed again")
    assert repo.scan(REQUIRED).returncode != 0


def test_a_merged_side_branch_belongs_to_that_history(repo):
    repo.git("merge", "-q", "-s", "ours", "-m", "x", "other")
    assert repo.scan(REQUIRED).returncode != 0


def test_the_daily_scan_reads_every_branch_and_says_where_without_the_value(repo):
    result = repo.scan(DAILY)
    said = repo.summary.read_text(encoding="utf-8")
    assert result.returncode != 0
    assert "origin/other" in said and "a.txt:1" in said and f"{repo.planted}:a.txt:planted:1" in said
    assert MARK not in said + result.stdout


def test_the_daily_scan_is_green_when_no_branch_has_a_finding(repo):
    repo.git("branch", "-q", "-D", "other")
    repo.git("update-ref", "-d", "refs/remotes/origin/other")
    result = repo.scan(DAILY)
    assert result.returncode == 0, result.stdout + result.stderr
    assert "No findings" in repo.summary.read_text(encoding="utf-8")


def test_both_scans_use_one_image_and_one_rule_file_and_the_daily_one_reports_on_no_pull_request():
    scripts = [_script(*REQUIRED), _script(*DAILY)]
    images = [re.findall(r"ghcr\.io/gitleaks/gitleaks@sha256:[0-9a-f]{64}", s) for s in scripts]
    assert images[0] == images[1] and len(images[0]) == 1
    assert all("--config=/repo/.gitleaks.toml" in s and "--redact" in s for s in scripts)
    for name in (REQUIRED[0], DAILY[0]):  # with one commit fetched every scan would be green
        jobs = yaml.safe_load((WORKFLOWS / name).read_text(encoding="utf-8"))["jobs"].values()
        fetched = [s["with"]["fetch-depth"] for j in jobs for s in j["steps"] if str(s.get("uses")).startswith("actions/checkout@")]
        assert fetched and set(fetched) == {0}
    daily = yaml.safe_load((WORKFLOWS / DAILY[0]).read_text(encoding="utf-8"))
    assert set(daily.get("on", daily.get(True))) == {"schedule", "workflow_dispatch"}
    assert daily["permissions"] == {"contents": "read"}
