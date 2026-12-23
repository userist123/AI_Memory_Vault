"""The generators of LogAnalyzer's public lists (eng/data): what they refuse, and that the same input gives the same bytes. The input is synthetic; no entry and no file of the projects is used."""
import json
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1] / "02_PRODUCT/projects/workspaces/loganalyzer-dfir"
COMMIT, DATE = "0123456789abcdef0123456789abcdef01234567", "2026-12-18"
A1, A2, B1, B2 = "a" * 40, "b" * 64, "c" * 40, "d" * 64
EMPTY1 = "da39a3ee5e6b4b0d3255bfef95601890afd80709"


def generate(script, folder, output, *more):
    return subprocess.run([sys.executable, "-I", str(ROOT / "eng/data" / script), str(folder), COMMIT, DATE, str(output), *more], capture_output=True, text=True, encoding="utf-8", timeout=60)


def sample(sha1="", sha256="", name="x.sys", more=""):
    return f"- Filename: '{name}'\n  MD5: ''\n  SHA1: {sha1 or chr(39) * 2}\n  SHA256: {sha256 or chr(39) * 2}\n{more}"


def driver(folder, file, samples, category="vulnerable driver", verified="'TRUE'"):
    folder.mkdir(exist_ok=True)
    (folder / file).write_text(f"Id: 1\nCategory: {category}\nVerified: {verified}\nTags:\n- {file[:-5]}.sys\nKnownVulnerableSamples:\n{samples}", encoding="utf-8")


def drivers(tmp_path, folder):
    done = generate("New-KnownDrivers.py", folder, tmp_path / "out.json")
    assert done.returncode == 0, done.stderr
    return json.loads((tmp_path / "out.json").read_text(encoding="utf-8")), done.stdout


def test_the_drivers_are_written_by_kind_and_the_same_input_gives_the_same_bytes(tmp_path):
    folder = tmp_path / "yaml"
    driver(folder, "a.yaml", sample(A1, A2) + "  Imports:\n  - ntoskrnl.exe\n" + sample("", "e" * 64, ""))
    driver(folder, "b.yaml", sample(B1, B2, "bad.sys"), "malicious", "'FALSE'")
    data, _ = drivers(tmp_path, folder)
    assert (data["commit"], data["date"], data["licence"], data["source"]) == (COMMIT, DATE, "Apache-2.0", "https://github.com/magicsword-io/LOLDrivers")
    assert data["vulnerable"] == {"a.sys": ["e" * 64], "x.sys": [f"{A1} {A2}"]}
    assert (data["malicious"], data["maliciousUnverified"]) == ({}, {"bad.sys": [f"{B1} {B2}"]})
    assert generate("New-KnownDrivers.py", folder, tmp_path / "again.json").returncode == 0
    assert (tmp_path / "again.json").read_bytes() == (tmp_path / "out.json").read_bytes()


def test_an_impossible_driver_is_left_out_and_named(tmp_path):
    folder = tmp_path / "yaml"
    driver(folder, "a.yaml", sample(A1, A2, "good.sys")
           + sample("a" * 39) + sample("g" * 40) + sample("", "b" * 40) + sample(EMPTY1) + sample("0" * 40)                 # not a fingerprint, or that of an empty file
           + sample(B1, "", "n\u202egpj.sys") + sample(B1, "", "n" * 10_000 + ".sys") + sample(B1, "", "tab\u0007.sys")       # hidden characters, 10,000 characters
           + sample(A1, A2, "other.sys")                                                                                      # the same file under a second name
           + sample())                                                                                                        # no fingerprint at all
    data, said = drivers(tmp_path, folder)
    assert data["vulnerable"] == {"good.sys": [f"{A1} {A2}"]}
    assert said.count("lăsat afară:") == 8
    assert "același fișier de mai multe ori: 1" in said and "fără amprentă SHA-1 sau SHA-256: 1" in said


def test_a_driver_that_the_project_calls_both_vulnerable_and_malicious_is_in_neither(tmp_path):
    folder = tmp_path / "yaml"
    driver(folder, "a.yaml", sample(A1, A2) + sample(B1, B2))
    driver(folder, "b.yaml", sample(A1, A2), "malicious")
    data, said = drivers(tmp_path, folder)
    assert (data["vulnerable"], data["malicious"]) == ({"x.sys": [f"{B1} {B2}"]}, {})
    assert "aceeași amprentă la un driver vulnerabil și la unul rău intenționat" in said


def test_what_is_kept_only_for_research_is_not_used_to_detect(tmp_path):
    folder = tmp_path / "yaml"
    driver(folder, "a.yaml", sample(A1, A2) + sample(B1, B2, "y.sys", "  MetadataEvidence:\n    DetectionScope: context-only\n"))
    data, said = drivers(tmp_path, folder)
    assert data["vulnerable"] == {"x.sys": [f"{A1} {A2}"]}
    assert "numai pentru context, după proiect: 1" in said


def test_text_that_is_not_understood_stops_the_generator_and_writes_nothing(tmp_path):
    for n, text in enumerate(["Category: other\nVerified: 'TRUE'\n", "Category: malicious\nVerified: maybe\n", "\tCategory: malicious\n", "Category: malicious\nCategory: malicious\n", "just words\n"]):
        folder = tmp_path / f"y{n}"
        folder.mkdir()
        (folder / "a.yaml").write_text(text, encoding="utf-8")
        done = generate("New-KnownDrivers.py", folder, tmp_path / f"o{n}.json")
        assert done.returncode != 0 and not (tmp_path / f"o{n}.json").exists(), text
