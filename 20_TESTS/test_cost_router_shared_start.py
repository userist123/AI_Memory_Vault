"""references/fan-out.md: agents with one identical brief take their parts with one shell line. The line is run as it is
printed there, from several processes at once: each part must go to exactly one of them."""
import os
import re
import shutil
import subprocess
from pathlib import Path

import pytest

TEXT = (Path(__file__).resolve().parents[1] / ".claude/skills/cost-router/references/fan-out.md").read_text(encoding="utf-8")


# Like the `mkdir` of Ubuntu 26.04: it looks first, and a folder that another process made in between counts as its own.
LOOKS_FIRST = """#!/bin/sh
[ "$1" = -p ] && exec {mkdir} "$@"
[ -e "$1" ] && exit 1
sleep 0.05
{mkdir} "$1" 2>/dev/null || [ -d "$1" ]
"""


@pytest.mark.skipif(not shutil.which("sh"), reason="needs a POSIX shell")
@pytest.mark.parametrize("own_mkdir", [
    pytest.param(True, id="mkdir of this machine"),
    pytest.param(False, id="mkdir that looks first",
                 marks=pytest.mark.skipif(os.name == "nt", reason="the stand-in is a script with a #! line"))])
def test_each_part_goes_to_one_agent(tmp_path, own_mkdir):
    [line] = re.findall(r'^ +(mkdir -p "\$D".*)$', TEXT, re.MULTILINE)
    env = dict(os.environ)
    if not own_mkdir:
        program = tmp_path / "bin" / "mkdir"
        program.parent.mkdir()
        program.write_text(LOOKS_FIRST.format(mkdir=shutil.which("mkdir")), encoding="utf-8")
        program.chmod(0o755)
        env["PATH"] = os.pathsep.join([str(program.parent), env["PATH"]])
    blocked = tmp_path / "a file"
    blocked.write_text("x", encoding="utf-8")
    r = subprocess.run(["sh", "-c", line.replace("$D", blocked.as_posix())], capture_output=True, text=True, timeout=30, env=env)
    assert (r.stdout, r.returncode != 0) == ("", True), "no folder, no part"
    for wave in range(12):
        command = line.replace("$D", (tmp_path / f"wave {wave}").as_posix())
        agents = [subprocess.Popen(["sh", "-c", command], stdout=subprocess.PIPE, text=True, env=env) for _ in range(6)]
        printed = sorted(agent.communicate(timeout=30)[0] for agent in agents)
        assert printed == ["", ""] + [f"part {k}\n" for k in (1, 2, 3, 4)]
