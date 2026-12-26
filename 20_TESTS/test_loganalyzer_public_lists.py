"""The generators of LogAnalyzer's public lists (eng/data): what they refuse, and that the same input gives the same bytes. The input is synthetic; no entry and no file of the projects is used."""
import json
import runpy
import subprocess
import sys
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1] / "02_PRODUCT/projects/workspaces/loganalyzer-dfir"
COMMIT, DATE = "0123456789abcdef0123456789abcdef01234567", "2026-12-18"
A1, A2, B1, B2 = "a" * 40, "b" * 64, "c" * 40, "d" * 64
EMPTY1 = "da39a3ee5e6b4b0d3255bfef95601890afd80709"
CORRECTIONS = runpy.run_path(str(ROOT / "eng/data/New-KnownDrivers.py"))["CORRECTIONS"]


def generate(script, folder, output, *more):
    return subprocess.run([sys.executable, "-I", str(ROOT / "eng/data" / script), str(folder), COMMIT, DATE, str(output), *more], capture_output=True, text=True, encoding="utf-8", timeout=60)


def sample(sha1="", sha256="", name="x.sys", more=""):
    return f"- Filename: '{name}'\n  MD5: ''\n  SHA1: {sha1 or chr(39) * 2}\n  SHA256: {sha256 or chr(39) * 2}\n{more}"


def driver(folder, file, samples, category="vulnerable driver", verified="'TRUE'"):
    folder.mkdir(exist_ok=True)
    (folder / file).write_text(f"Id: 1\nCategory: {category}\nVerified: {verified}\nTags:\n- {file[:-5]}.sys\nKnownVulnerableSamples:\n{samples}", encoding="utf-8")


def corrections(folder):
    """The entries of the table CORRECTIONS as the generator expects them, with fingerprints made up here: without them it stops."""
    for n, (entry, (category, files, meant, _)) in enumerate(CORRECTIONS.items()):
        driver(folder, entry + ".yaml", "".join(sample(f"{n:02x}{i:02x}" + "7" * 36, "", meant + ".sys") for i in range(files)), category)


def drivers(tmp_path, folder):
    corrections(folder)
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
    assert "aceeași amprentă la drivere de feluri diferite (malicious, vulnerable)" in said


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
        corrections(folder)
        (folder / "a.yaml").write_text(text, encoding="utf-8")
        done = generate("New-KnownDrivers.py", folder, tmp_path / f"o{n}.json")
        assert done.returncode != 0 and "a.yaml" in done.stderr and not (tmp_path / f"o{n}.json").exists(), text


def described(data):
    """How many files of each kind are in the groups of the corrected entries."""
    return {k: sum(len(files) for files in v.values()) for k, v in data.items() if "Described" in k}


def test_an_entry_whose_own_description_says_something_else_is_kept_apart_with_what_it_says(tmp_path):
    folder = tmp_path / "yaml"
    driver(folder, "a.yaml", sample(A1, A2))
    data, _ = drivers(tmp_path, folder)
    expected = dict.fromkeys(described(data), 0)
    for category, files, meant, _ in CORRECTIONS.values():
        expected[f"{category.split()[0]}Described{meant.capitalize()}"] += files
    assert described(data) == expected and min(expected.values()) > 0
    assert (data["vulnerable"], data["malicious"]) == ({"x.sys": [f"{A1} {A2}"]}, {})
    # the list of the program is made with this table, not with an older one
    assert described(json.loads((ROOT / "LogAnalyzer.Dfir.Core/Analysis/Data/known_drivers.json").read_text(encoding="utf-8"))) == expected


@pytest.mark.parametrize("change", ["gone", "category", "files", "verified"])
def test_a_correction_that_no_longer_fits_the_list_stops_the_generator(tmp_path, change):
    folder = tmp_path / "yaml"
    driver(folder, "a.yaml", sample(A1, A2))
    corrections(folder)
    entry, (category, files, _, reason) = next(iter(CORRECTIONS.items()))
    other = next(c for c, *_ in CORRECTIONS.values() if c != category)
    if change == "gone":
        (folder / f"{entry}.yaml").unlink()
    else:
        driver(folder, entry + ".yaml", "".join(sample(f"{i + 1:040x}") for i in range(files + (change == "files"))), other if change == "category" else category, "'FALSE'" if change == "verified" else "'TRUE'")
    done = generate("New-KnownDrivers.py", folder, tmp_path / "out.json")
    assert done.returncode != 0 and not (tmp_path / "out.json").exists()
    assert entry in done.stderr and "CORRECTIONS" in done.stderr and "citiți din nou" in done.stderr


# ---------------------------------------------------------------- the names of remote-access tools

REMOTE = runpy.run_path(str(ROOT / "eng/data/New-RemoteAccessNames.py"))
CHOSEN, ATTACKS, UNSAID = {k: v.split() for k, v in REMOTE["CHOSEN"].items()}, REMOTE["ATTACKS"], REMOTE["UNSAID"]
TABLES = {entry: f"Tabletool{n:02}" for n, entry in enumerate(sorted(CHOSEN.keys() | ATTACKS.keys() | UNSAID.keys()))}


def tool(folder, file, name, files=(), paths=(), description=""):
    folder.mkdir(exist_ok=True)
    pe = "".join(f"        - Filename: '{f}'\n          OriginalFileName: ''\n" for f in files)
    places = "".join(f"        - '{p}'\n" for p in paths)
    (folder / file).write_text(f"Name: {name}\nCategory: RMM\nDescription: >\n    {description}\nDetails:\n    Website: x\n    PEMetadata:\n{pe}    InstallationPaths:\n{places}Artifacts:\n    Disk:\n        - File: other.exe\n", encoding="utf-8")


def tables(folder):
    """The entries of the tables CHOSEN, ATTACKS and UNSAID as the generator expects them, under names made up here: without them it stops."""
    for entry, name in TABLES.items():
        if not (folder / entry).exists():
            tool(folder, entry, name, [name + ".exe"], CHOSEN.get(entry, ()), ATTACKS.get(entry, UNSAID.get(entry, "")))


def names(tmp_path, folder):
    """The output without the entries of the tables, and what was said."""
    done, data = remote(tmp_path, folder)
    return {**data, "tools": {k: v for k, v in data["tools"].items() if k not in TABLES.values()}}, done.stdout


def remote(tmp_path, folder):
    tables(folder)
    curated = tmp_path / "curated.json"
    curated.write_text(json.dumps({"tools": [{"name": "Known Tool", "aliases": ["knowntool"], "executables": ["knowntool.exe"], "conditionalExecutables": ["shared.exe"]}]}), encoding="utf-8")
    done = generate("New-RemoteAccessNames.py", folder, tmp_path / "out.json", str(curated))
    if done.returncode != 0:
        return done, None
    assert generate("New-RemoteAccessNames.py", folder, tmp_path / "again.json", str(curated)).returncode == 0
    assert (tmp_path / "again.json").read_bytes() == (tmp_path / "out.json").read_bytes()
    return done, json.loads((tmp_path / "out.json").read_text(encoding="utf-8"))


def test_the_names_chosen_by_a_person_are_kept_and_the_tools_known_from_attacks_are_marked(tmp_path):
    folder = tmp_path / "yaml"
    tool(folder, "radmin.yaml", "RAdmin", [], ["C:\\Windows\\SysWOW64\\rserver30\\RServer3.exe"])          # only at the end of a path  # hygiene: intentional-absolute-path
    tool(folder, "nomachine.yaml", "NoMachine", [], ["nxservice*.exe", "nxd.exe"])                            # only by a wildcard
    _, data = remote(tmp_path, folder)
    assert data["tools"]["RAdmin"] == ["rserver3.exe"] and data["tools"]["NoMachine"] == ["nxservice.exe", "nxservice32.exe", "nxservice64.exe"]
    for entry, files in CHOSEN.items():
        assert set(files) <= set(data["tools"][{"radmin.yaml": "RAdmin", "nomachine.yaml": "NoMachine"}.get(entry, TABLES[entry])]), entry
    assert data["knownFromAttacks"] == sorted(TABLES[e] for e in ATTACKS) and data["knownFromAttacksNotInList"] == sorted(TABLES[e] for e in UNSAID) and not ATTACKS.keys() & UNSAID.keys()
    # the list of the program is made with these tables, not with older ones
    shipped = json.loads((ROOT / "LogAnalyzer.Dfir.Core/Analysis/Data/remote_access_names.json").read_text(encoding="utf-8"))
    assert {f for files in CHOSEN.values() for f in files} <= {f for files in shipped["tools"].values() for f in files} and len(shipped["knownFromAttacks"]) == len(ATTACKS)
    assert shipped["knownFromAttacksNotInList"] == ["Remcos", "Sorillus"]


@pytest.mark.parametrize("entry, files, description, said", [
    ("radmin.yaml", None, "", "CHOSEN"),                                          # the entry is gone
    ("radmin.yaml", ["radmin.exe"], "", "rserver3.exe"),                          # the entry no longer gives the name
    ("radmin.yaml", ["*.exe", "C:\\Windows\\*", "r*.exe"], "", "rserver3.exe"),   # a wildcard that would fit any program is not the name  # hygiene: intentional-absolute-path
    ("trustconnect.yaml", ["docconnect.agent.exe", "trustconnectagent.exe"], "A product of remote support.", "ATTACKS"),
    ("light_rmm_agent.yaml", ["agent.exe"], ATTACKS["light_rmm_agent.yaml"], "ATTACKS"),   # no file of it is recognised any more: the mark would be lost
    ("sorillus.yaml", ["sorillus launcher.exe"], "A trojan.", "UNSAID"),                    # the entry says it now: the sentence „the list does not say it” would be false
])
def test_a_table_of_names_that_no_longer_fits_the_list_stops_the_generator(tmp_path, entry, files, description, said):
    folder = tmp_path / "yaml"
    folder.mkdir()
    tables(folder)
    (folder / entry).unlink()
    if files is not None:
        tool(folder, entry, "Changed", [], files, description)
    else:
        tool(folder, "other.yaml", "Other", ["othertool.exe"])
    curated = tmp_path / "curated.json"
    curated.write_text(json.dumps({"tools": []}), encoding="utf-8")
    done = generate("New-RemoteAccessNames.py", folder, tmp_path / "out.json", str(curated))
    assert done.returncode != 0 and not (tmp_path / "out.json").exists()
    assert (entry in done.stderr or "Changed" in done.stderr) and said in done.stderr and "citiți din nou" in done.stderr


def test_only_a_file_name_that_says_its_tool_is_kept(tmp_path):
    folder = tmp_path / "yaml"
    tool(folder, "a.yaml", "HelpTool (Example)", ["HelpTool.exe", "helptool_service.exe", "HTsvc.exe", "ht64.exe"], ["helptool-x64.exe", "C:\\Program Files\\HelpTool\\HelpToolTray.exe", "helptool*.exe", "helptool.dll"])  # hygiene: intentional-absolute-path
    data, said = names(tmp_path, folder)
    assert data["tools"] == {"HelpTool (Example)": ["helptool-x64.exe", "helptool.exe", "helptool_service.exe"]}
    assert (data["commit"], data["date"], data["source"]) == (COMMIT, DATE, "https://github.com/magicsword-io/LOLRMM")
    for why, name in (("numai cu o cale", "HelpToolTray.exe"), ("cu metacaractere", "helptool*.exe"), ("nu este un nume de fișier .exe", "helptool.dll"), ("nume prea scurt", "ht64.exe"), ("numele fișierului nu spune unealta", "HTsvc.exe")):
        assert any(why in line and name in line for line in said.splitlines()), (why, name)


def test_common_names_windows_and_ordinary_programs_and_the_curated_tools_are_left_out(tmp_path):
    folder = tmp_path / "yaml"
    tool(folder, "a.yaml", "Agent Service", ["agent.exe", "client.exe", "service.exe", "setup.exe", "update.exe", "helper.exe", "launcher.exe", "server.exe", "host.exe", "remote.exe", "ssh.exe", "mstsc.exe", "agent-setup64.exe"])
    tool(folder, "b.yaml", "Webex", ["webex.exe"])
    tool(folder, "c.yaml", "Known Tool", ["knowntool-new.exe"])
    tool(folder, "d.yaml", "Other Maker", ["knowntool.exe", "shared.exe", "othermaker.exe"])
    tool(folder, "e.yaml", "Netviewer", ["netviewer.exe"])
    data, _ = names(tmp_path, folder)
    assert data["tools"] == {"Other Maker": ["othermaker.exe"]}


def test_hidden_characters_and_ten_thousand_characters_are_left_out(tmp_path):
    folder = tmp_path / "yaml"
    tool(folder, "a.yaml", "Good Tool", ["goodtool.exe", "goodtool\u202egpj.exe", "goodtool" + "a" * 10_000 + ".exe"])
    tool(folder, "b.yaml", "Bad\u202eTool", ["badtool.exe"])
    data, said = names(tmp_path, folder)
    assert data["tools"] == {"Good Tool": ["goodtool.exe"]}
    assert "caractere ascunse sau nume prea lung (3)" in said
