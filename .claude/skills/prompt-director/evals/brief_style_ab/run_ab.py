"""Reproduce the brief-style A/B acceptance checks.

Offline self-test (default, no network, no model): for each task, copy its fixture into a fresh temp
directory, run the checker (it must FAIL on the unsolved fixture), apply a reference solution, run the
checker again (it must PASS). This proves the fixtures and checkers are consistent and re-runnable.

    python -I run_ab.py                 # offline self-test, exit 0 when all 5 tasks behave
    python -I run_ab.py --live A --runs 2   # optional: run the A (or B) briefs through `claude -p`
                                            # (needs the claude CLI and network; writes a per-run table)

The fixtures were rebuilt in round 2 to satisfy these checkers: the original run directories were not
saved, so a live run on these fixtures is a new run, not a replay of the 2026-12-13 results.
"""
from __future__ import annotations

import argparse
import csv
import json
import shutil
import subprocess
import sys
import tempfile
import time
from pathlib import Path

HERE = Path(__file__).resolve().parent
TASKS = (1, 2, 3, 4, 5)


def _check(n: int, work: Path) -> bool:
    r = subprocess.run([sys.executable, str(HERE / f"task{n}-check.py")], cwd=work, capture_output=True, text=True, timeout=120)
    return r.returncode == 0 and r.stdout.strip() == "PASS"


def _solve(n: int, work: Path) -> None:
    if n == 1:
        (work / "textstats.py").write_text(
            "import re\n\n\ndef word_freq(text):\n    out = {}\n"
            "    for w in re.findall(r\"[a-z0-9]+(?:'[a-z0-9]+)*\", text.lower()):\n"
            "        out[w] = out.get(w, 0) + 1\n    return out\n", encoding="utf-8")
        (work / "test_textstats.py").write_text(
            "from textstats import word_freq\n\n\ndef test_empty():\n    assert word_freq('') == {}\n\n\n"
            "def test_apostrophe():\n    assert word_freq(\"Don't, don't!\") == {\"don't\": 2}\n\n\n"
            "def test_mixed_case():\n    assert word_freq('The the THE cat.') == {'the': 3, 'cat': 1}\n", encoding="utf-8")
    elif n == 2:
        p = work / "inventory.py"
        s = p.read_text(encoding="utf-8")
        s = s.replace('i["price"] + i["qty"]', 'i["price"] * i["qty"]').replace('i["qty"] <= threshold', 'i["qty"] < threshold')
        s = s.replace('i["qty"] = amount', 'i["qty"] += amount')
        p.write_text(s, encoding="utf-8")
    elif n == 3:
        rows = list(csv.DictReader((work / "sales.csv").open(encoding="utf-8")))
        by: dict[str, float] = {}
        for r in rows:
            by[r["region"]] = by.get(r["region"], 0.0) + int(r["units"]) * float(r["unit_price"])
        out = {"total_revenue": round(sum(by.values()), 2), "row_count": len(rows),
               "by_region": {k: round(v, 2) for k, v in by.items()}, "top_region": max(by, key=by.get)}
        (work / "summary.json").write_text(json.dumps(out), encoding="utf-8")
    elif n == 4:
        p = work / "README.md"
        t = p.read_text(encoding="utf-8").replace("# Tiny Tool\n", "# Tiny Tool 2\n", 1)
        head, rest = t.split("## Notes", 1)
        tail = "## License" + rest.split("## License", 1)[1]
        p.write_text(head + "## Options\n\n- `--out` output folder\n- `--quiet` no console output\n\n" + tail, encoding="utf-8")
    elif n == 5:
        import re
        per = {f.name: sum(1 for ln in f.read_text(encoding="utf-8").splitlines() if re.search(r"\bERROR\b", ln))
               for f in sorted((work / "logs").glob("*.log"))}
        (work / "answer.txt").write_text(str(sum(per.values())), encoding="utf-8")
        (work / "per_file.txt").write_text("".join(f"{k}: {v}\n" for k, v in per.items()), encoding="utf-8")


def _fresh(n: int, base: Path) -> Path:
    work = base / f"task{n}"
    work.mkdir(parents=True)
    fx = HERE / f"task{n}-fixture"
    if fx.is_dir():
        shutil.copytree(fx, work, dirs_exist_ok=True)
        if (work / "logs_src").is_dir():  # stored as logs_src/*.log.src because the repo .gitignore excludes logs/ and *.log
            (work / "logs_src").rename(work / "logs")
            for f in sorted((work / "logs").glob("*.log.src")):
                f.rename(f.with_suffix(""))  # app.log.src -> app.log
    return work


def selftest() -> int:
    bad = 0
    with tempfile.TemporaryDirectory(prefix="brief_ab_") as tmp:
        for n in TASKS:
            work = _fresh(n, Path(tmp))
            if n == 5:
                import re as _re
                logs = sorted((work / "logs").glob("*.log"))
                total = sum(1 for f in logs for ln in f.read_text(encoding="utf-8").splitlines() if _re.search(r"\bERROR\b", ln))
                if len(logs) < 2 or total <= 0:
                    print(f"task5: fixture broken: {len(logs)} .log files, {total} ERROR lines")
                    bad += 1
                    continue
            before = _check(n, work)
            _solve(n, work)
            after = _check(n, work)
            ok = (not before) and after
            bad += 0 if ok else 1
            print(f"task{n}: unsolved={'PASS' if before else 'FAIL'} (want FAIL), reference={'PASS' if after else 'FAIL'} (want PASS) -> {'ok' if ok else 'BAD'}")
    print(f"SELFTEST_FAILURES={bad}")
    return 1 if bad else 0


def live(style: str, runs: int) -> int:
    rows = []
    with tempfile.TemporaryDirectory(prefix="brief_ab_live_") as tmp:
        for n in TASKS:
            brief = (HERE / f"task{n}-{style}.md").read_text(encoding="utf-8")
            for r in range(1, runs + 1):
                work = _fresh(n, Path(tmp) / f"r{r}")
                t0 = time.time()
                p = subprocess.run(["claude", "-p", "--model", "sonnet", "--allowedTools", "Read,Write,Edit,Bash"],
                                   input=brief, cwd=work, capture_output=True, text=True, timeout=900)
                secs = round(time.time() - t0)
                rows.append((n, style, r, "PASS" if _check(n, work) else "FAIL", secs, len(p.stdout.encode("utf-8"))))
    print("task\tstyle\trun\tresult\tseconds\treply_bytes")
    for row in rows:
        print("\t".join(map(str, row)))
    return 0


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--live", choices=("A", "B"))
    ap.add_argument("--runs", type=int, default=2)
    a = ap.parse_args()
    return live(a.live, a.runs) if a.live else selftest()


if __name__ == "__main__":
    sys.exit(main())
