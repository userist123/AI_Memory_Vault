"""references/fan-out.md: agents with one identical brief take their parts with one shell line. The line is run as it is
printed there, from several processes at once: each part must go to exactly one of them."""
import re
import shutil
import subprocess
from pathlib import Path

import pytest

TEXT = (Path(__file__).resolve().parents[1] / ".claude/skills/cost-router/references/fan-out.md").read_text(encoding="utf-8")


@pytest.mark.skipif(not shutil.which("sh"), reason="needs a POSIX shell")
def test_each_part_goes_to_one_agent(tmp_path):
    [line] = re.findall(r'^ +(mkdir -p "\$D".*)$', TEXT, re.MULTILINE)
    blocked = tmp_path / "a file"
    blocked.write_text("x", encoding="utf-8")
    r = subprocess.run(["sh", "-c", line.replace("$D", blocked.as_posix())], capture_output=True, text=True, timeout=30)
    assert (r.stdout, r.returncode != 0) == ("", True), "no folder, no part"
    for wave in range(12):
        command = line.replace("$D", (tmp_path / f"wave {wave}").as_posix())
        agents = [subprocess.Popen(["sh", "-c", command], stdout=subprocess.PIPE, text=True) for _ in range(6)]
        printed = sorted(agent.communicate(timeout=30)[0] for agent in agents)
        assert printed == ["", ""] + [f"part {k}\n" for k in (1, 2, 3, 4)]
