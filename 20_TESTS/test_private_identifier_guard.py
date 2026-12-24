"""private_identifier_guard.py: blocks staged additions, file names and commit messages that carry an identifier
from the owner's local list, never prints the identifier, and skips cleanly where the list does not exist (CI)."""
import importlib.util
import io
import json
import subprocess
import zipfile
from pathlib import Path

import pytest

REPO = Path(__file__).resolve().parents[1]
_spec = importlib.util.spec_from_file_location("pig", REPO / "30_SCRIPTS" / "verification" / "private_identifier_guard.py")
pig = importlib.util.module_from_spec(_spec)
_spec.loader.exec_module(pig)

# synthetic identifiers only: a name, a machine name, a profile path
IDS = ["Zorvan", "ZRV-WS42", "C:\\Users\\Zorvan"]  # hygiene: intentional-absolute-path


def _repo(tmp_path):
    subprocess.run(["git", "init", "-q"], cwd=tmp_path, check=True)
    subprocess.run(["git", "config", "user.email", "t@example.invalid"], cwd=tmp_path, check=True)
    subprocess.run(["git", "config", "user.name", "t"], cwd=tmp_path, check=True)
    lst = tmp_path / "ids.txt"
    lst.write_text("# private\n" + "\n".join(IDS) + "\n", encoding="utf-8")
    return lst


def _stage(tmp_path, rel, text):
    p = tmp_path / rel
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_text(text, encoding="utf-8")
    subprocess.run(["git", "add", rel], cwd=tmp_path, check=True)


def test_staged_hits_are_blocked_and_never_echoed(tmp_path, capsys):
    lst = _repo(tmp_path)
    _stage(tmp_path, "docs/report.md", "Repository: `C:\\Users\\Zorvan\\Documents\\vault`\ncase CASE-ZRV-WS42-1\n")  # hygiene: intentional-absolute-path
    _stage(tmp_path, "docs/clean.md", "nothing here\n")
    rc = pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)])
    out = capsys.readouterr().out
    assert rc == 1
    assert "PRIVATE_IDENTIFIER:docs/report.md:#1,#2,#3" in out
    assert "clean.md" not in out
    assert "Zorvan" not in out and "ZRV-WS42" not in out


def test_file_names_and_commit_messages_count(tmp_path, capsys):
    lst = _repo(tmp_path)
    _stage(tmp_path, "imported/Routine_Zorvan.ics", "BEGIN:VCALENDAR\n")
    msg = tmp_path / "msg.txt"
    msg.write_text("fix report from zrv-ws42\n", encoding="utf-8")
    rc = pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path), "--message-file", str(msg)])
    out = capsys.readouterr().out
    assert rc == 1
    assert "PRIVATE_IDENTIFIER:imported/Routine_***.ics:#1" in out
    assert "Zorvan" not in out  # the name of the file is output too
    assert "PRIVATE_IDENTIFIER:<commit message>:#2" in out


def test_a_short_name_does_not_hit_a_longer_word_and_removals_do_not_count(tmp_path, capsys):
    lst = _repo(tmp_path)
    _stage(tmp_path, "a.md", "hint by Zorvanski, a third-party author\n")
    subprocess.run(["git", "commit", "-q", "-m", "x"], cwd=tmp_path, check=True)
    (tmp_path / "b.md").write_text("old Zorvan\n", encoding="utf-8")
    subprocess.run(["git", "add", "b.md"], cwd=tmp_path, check=True)
    subprocess.run(["git", "commit", "-q", "-m", "y"], cwd=tmp_path, check=True)
    (tmp_path / "b.md").write_text("owner\n", encoding="utf-8")  # the redaction itself
    subprocess.run(["git", "add", "b.md"], cwd=tmp_path, check=True)
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 0
    assert pig.main(["--tree", "--list", str(lst), "--repo", str(tmp_path)]) == 0
    capsys.readouterr()


def test_deleting_a_file_that_carries_an_identifier_is_not_blocked(tmp_path, capsys):
    lst = _repo(tmp_path)
    _stage(tmp_path, "imported/Routine_Zorvan.ics", "BEGIN:VCALENDAR Zorvan\n")
    subprocess.run(["git", "commit", "-q", "-m", "x"], cwd=tmp_path, check=True)
    subprocess.run(["git", "rm", "-q", "imported/Routine_Zorvan.ics"], cwd=tmp_path, check=True)
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 0
    capsys.readouterr()


def test_without_the_list_the_guard_skips_unless_required(tmp_path, capsys):
    _repo(tmp_path)
    missing = tmp_path / "nope.txt"
    assert pig.main(["--tree", "--list", str(missing), "--repo", str(tmp_path)]) == 0
    assert pig.main(["--tree", "--list", str(missing), "--repo", str(tmp_path), "--require-list"]) == 1
    assert "skipped" in capsys.readouterr().err


def _stage_bytes(tmp_path, rel, data):
    p = tmp_path / rel
    p.parent.mkdir(parents=True, exist_ok=True)
    p.write_bytes(data)
    subprocess.run(["git", "add", rel], cwd=tmp_path, check=True)


def _zip(members):
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, "w", zipfile.ZIP_DEFLATED) as z:
        for name, data in members.items():
            z.writestr(name, data)
    return buf.getvalue()


PATH_ONLY = "C:\\Users\\Qwv Home"  # hygiene: intentional-absolute-path
CARRIERS = {
    "forward slashes": b"see C:/Users/Qwv Home/x",  # hygiene: intentional-absolute-path
    "json escaped": json.dumps({"p": PATH_ONLY + "\\x"}).encode(),
    "git bash drive": b"cd '/c/Users/Qwv Home/x'",
    "wsl drive": b"cd '/mnt/c/Users/Qwv Home/x'",  # hygiene: intentional-absolute-path
    "url encoded separators": b"file:///C%3A%5CUsers%5CQwv Home%5Cx",
    "utf-16 with a mark": ("log\n" + PATH_ONLY).encode("utf-16"),
    "utf-16 little endian, no mark": ("log\n" + PATH_ONLY).encode("utf-16-le"),
    "utf-16 big endian, no mark": ("log\n" + PATH_ONLY).encode("utf-16-be"),
    "inside a binary file": b"MZ\x00\x01" + PATH_ONLY.encode() + b"\x00\xff",
    "member of a zip": _zip({"docProps/app.xml": PATH_ONLY}),
    "name of a zip member": _zip({"C/Users/Qwv Home.txt": "x", "a/C:/Users/Qwv Home/b": "x"}),  # hygiene: intentional-absolute-path
    "zip in a zip": _zip({"inner.docx": _zip({"word/document.xml": PATH_ONLY})}),
    "after a line that looks like a diff header": b"++ plus\n" + PATH_ONLY.encode(),
    "after a form feed": b"page one\x0c" + PATH_ONLY.encode(),
    "after an escaped line break": json.dumps("x\n" + PATH_ONLY).encode(),
    "after an encoded space": b"by%20" + PATH_ONLY.encode(),
    "after a late zero byte": b"a" * 9000 + b"\x00\n" + PATH_ONLY.encode(),
    "after a lone carriage return": b"page one\r" + PATH_ONLY.encode(),
}


@pytest.mark.parametrize("mode", ["staged", "tree", "ref"])
@pytest.mark.parametrize("carrier", list(CARRIERS))
def test_every_written_form_of_a_path_is_found(tmp_path, capsys, carrier, mode):
    _repo(tmp_path)
    lst = tmp_path / "path_only.txt"
    lst.write_text(PATH_ONLY + "\n", encoding="utf-8")
    _stage_bytes(tmp_path, "docs/carrier.dat", CARRIERS[carrier])
    args = {"staged": ["--staged"], "tree": ["--tree"], "ref": ["--ref", "HEAD"]}[mode]
    if mode == "ref":
        subprocess.run(["git", "commit", "-q", "-m", "x"], cwd=tmp_path, check=True)
    rc = pig.main([*args, "--list", str(lst), "--repo", str(tmp_path)])
    out = capsys.readouterr().out
    assert rc == 1, carrier
    assert "PRIVATE_IDENTIFIER:docs/carrier.dat:#1" in out
    assert "Qwv" not in out


@pytest.mark.parametrize("setting", ["diff.noprefix", "diff.mnemonicPrefix"])
def test_the_diff_settings_of_the_person_do_not_blind_the_guard(tmp_path, capsys, setting):
    lst = _repo(tmp_path)
    subprocess.run(["git", "config", setting, "true"], cwd=tmp_path, check=True)
    _stage(tmp_path, "docs/my report.md", "by Zorvan\n")
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 1
    assert "PRIVATE_IDENTIFIER:docs/my report.md:#1\n" in capsys.readouterr().out


@pytest.mark.parametrize("encoding", ["utf-8-sig", "utf-16"])
def test_a_list_saved_by_a_windows_editor_still_works(tmp_path, capsys, encoding):
    _repo(tmp_path)
    lst = tmp_path / "saved.txt"
    lst.write_text("Zorvan\n", encoding=encoding)
    _stage(tmp_path, "a.md", "by Zorvan\n")
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 1
    capsys.readouterr()


def test_a_list_without_identifiers_is_not_a_clean_result(tmp_path, capsys):
    _repo(tmp_path)
    lst = tmp_path / "empty.txt"
    lst.write_text("# nothing yet\n", encoding="utf-8")
    _stage(tmp_path, "a.md", "by Zorvan\n")
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path), "--require-list"]) == 1
    captured = capsys.readouterr()
    assert "clean" not in captured.out and "skipped" in captured.err


def test_a_zip_that_cannot_be_opened_is_named_not_called_clean(tmp_path, capsys):
    lst = _repo(tmp_path)
    _stage_bytes(tmp_path, "broken.zip", _zip({"a.txt": "x" * 500})[:60])
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 1
    out = capsys.readouterr().out
    assert "NOT_SCANNED:broken.zip:" in out
    assert "INCOMPLETE, 1 file(s) not fully read" in out and "clean" not in out


def test_a_zip_larger_than_the_limit_is_named(tmp_path, capsys, monkeypatch):
    lst = _repo(tmp_path)
    monkeypatch.setattr(pig, "ZIP_MAX_BYTES", 1000)
    _stage_bytes(tmp_path, "big.zip", _zip({"a.txt": "x" * 5000}))
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 1
    assert "NOT_SCANNED:big.zip:" in capsys.readouterr().out


def test_binary_and_zip_files_without_an_identifier_are_clean(tmp_path, capsys):
    lst = _repo(tmp_path)
    _stage_bytes(tmp_path, "a.docx", _zip({"word/document.xml": "a text about C:/Users/Public"}))  # hygiene: intentional-absolute-path
    _stage_bytes(tmp_path, "b.bin", bytes(range(256)) * 50)
    _stage_bytes(tmp_path, "c.txt", "Zorvanski".encode("utf-16"))
    for mode in ("--staged", "--tree"):
        assert pig.main([mode, "--list", str(lst), "--repo", str(tmp_path)]) == 0
    assert "NOT_SCANNED" not in capsys.readouterr().out


@pytest.mark.parametrize("text", ['{"t": "one\\nZorvan"}', "q=by%20Zorvan", "a\\tZorvan", "x\\u0020Zorvan"])
def test_a_name_after_an_escape_is_still_a_whole_word(tmp_path, capsys, text):
    lst = _repo(tmp_path)
    _stage(tmp_path, "a.json", text)
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 1
    capsys.readouterr()


def test_a_path_listed_with_a_final_separator_is_found_without_it(tmp_path, capsys):
    _repo(tmp_path)
    lst = tmp_path / "one.txt"
    lst.write_text(PATH_ONLY + "\\\n", encoding="utf-8")
    _stage(tmp_path, "a.md", f"home is {PATH_ONLY}")
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 1
    capsys.readouterr()


def test_a_file_name_is_hidden_in_full_when_identifiers_overlap(tmp_path, capsys):
    _repo(tmp_path)
    lst = tmp_path / "two.txt"
    lst.write_text("Zorvan\nZorvan-laptop-99\n", encoding="utf-8")
    _stage(tmp_path, "log/Zorvan-laptop-99.log", "x\n")
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 1
    assert "PRIVATE_IDENTIFIER:log/***.log:#1,#2" in capsys.readouterr().out


def test_a_guard_started_in_a_subfolder_reads_the_whole_commit(tmp_path, capsys):
    lst = _repo(tmp_path)
    subprocess.run(["git", "config", "diff.relative", "true"], cwd=tmp_path, check=True)
    _stage(tmp_path, "docs/a.md", "clean\n")
    _stage(tmp_path, "other/b.md", "by Zorvan\n")
    _stage_bytes(tmp_path, "other/c.bin", b"\x00 Zorvan")
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path / "docs")]) == 1
    out = capsys.readouterr().out
    assert "PRIVATE_IDENTIFIER:other/b.md:#1" in out and "PRIVATE_IDENTIFIER:other/c.bin:#1" in out


def test_a_commit_message_saved_as_utf16_is_read(tmp_path, capsys):
    lst = _repo(tmp_path)
    msg = tmp_path / "msg.txt"
    msg.write_text("fix by Zorvan\n", encoding="utf-16")
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path), "--message-file", str(msg)]) == 1
    assert "<commit message>:#1" in capsys.readouterr().out


def test_without_the_message_the_result_says_so(tmp_path, capsys):
    lst = _repo(tmp_path)
    _stage(tmp_path, "a.md", "nothing here\n")
    assert pig.main(["--staged", "--list", str(lst), "--repo", str(tmp_path)]) == 0
    assert "commit message not checked" in capsys.readouterr().out
