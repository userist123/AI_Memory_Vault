#!/usr/bin/env python3
"""Refuse a commit that carries one of the owner's private identifiers (AGENTS.md "Owner privacy").

The owner keeps a local, untracked list of identifiers (machine name, Windows user name, profile path, serials...)
at `%APPDATA%\\ai-memory-vault\\private_identifiers.txt` (one per line, `#` comments) or at the path in
`AI_VAULT_PRIVATE_IDS`. AGENTS.md asks every agent to grep the staged diff and the commit message against it
before committing. That step was manual, and it was skipped: on 2026-10-30 the public `main` held 63 files with
an identifier from the list (profile paths in docs/reports, the machine name in case ids, personal files).
`personal_data_guard.py` cannot cover this: CI has no access to the list.

This script makes the step one command, and a pre-commit hook if the owner wants one:

    python 30_SCRIPTS/verification/private_identifier_guard.py --staged [--message-file .git/COMMIT_EDITMSG]
    python 30_SCRIPTS/verification/private_identifier_guard.py --tree        # every tracked file
    python 30_SCRIPTS/verification/private_identifier_guard.py --ref origin/main

Matching is case-insensitive; an identifier made of letters and digits only matches as a whole word, so a short
name does not hit a longer one that contains it. A path in the list is found however its separators are written
(`\\`, `\\\\` inside JSON, `/`, `%5C`) and with the drive as `C:`, `/c` or `/mnt/c`. UTF-16 text, the bytes of binary
files and the members of zip files (docx, xlsx, nupkg...) are read too; other compressed content (PDF streams,
gzip, 7z, pictures of text) is not. A zip that cannot be read in full is printed as `NOT_SCANNED` and fails the check.

Output names the file and the identifier's position in the list (`#2`), never the identifier or the matching text:
printing it would publish it again. Where the file name itself carries it, that part is printed as `***`.

Without the list, or with an empty one (CI, another machine), the guard says so and exits 0, unless
`--require-list` is given.
Exit codes: 0 clean or skipped, 1 hit or a file not fully read, 2 usage error.
"""
from __future__ import annotations

import argparse
import io
import os
import re
import subprocess
import sys
import zipfile
from pathlib import Path
from typing import Dict, Iterable, Iterator, List, NamedTuple, Optional, Set, Tuple, Union

REPO = Path(__file__).resolve().parents[2]
ZIP_MAX_BYTES = 256 * 1024 * 1024  # unpacked bytes read from one file, nested zips included
ZIP_MAX_DEPTH = 4
SEPARATOR = r"(?:[\\/]|%5C|%2F)+"
# not in the middle of a word; the last letter of an escape (`\nName`, `%20Name`, `\u0020Name`) is not a word
WORD_START = r"(?:(?<![A-Za-z0-9])|(?<=\\[nrtbfv])|(?<=%[0-9A-Fa-f]{2})|(?<=\\u[0-9A-Fa-f]{4}))"


class Pattern(NamedTuple):
    needle: str  # lower-case piece every match contains: a plain search for it is many times faster than the regex
    regex: re.Pattern


def default_list_path() -> Optional[Path]:
    env = os.environ.get("AI_VAULT_PRIVATE_IDS")
    if env:
        return Path(env)
    appdata = os.environ.get("APPDATA")
    return Path(appdata) / "ai-memory-vault" / "private_identifiers.txt" if appdata else None


def load_identifiers(path: Path) -> List[str]:
    data = path.read_bytes()
    utf16 = data.startswith((b"\xff\xfe", b"\xfe\xff"))  # what a Windows editor or shell may save
    text = data.decode("utf-16" if utf16 else "utf-8-sig")
    return [l.strip() for l in text.splitlines() if l.strip() and not l.lstrip().startswith("#")]


def compile_patterns(identifiers: Iterable[str]) -> List[Pattern]:
    out = []
    for ident in identifiers:
        drive = re.match(r"([A-Za-z]):(?=[\\/])", ident)
        rest = ident[drive.end():].rstrip("\\/") if drive else ident
        parts = re.split(r"[\\/]+", rest)
        body = SEPARATOR.join(re.escape(part) for part in parts)
        if drive:
            letter = drive.group(1)
            body = rf"(?:{WORD_START}{letter}(?::|%3A)|/{letter}(?=/))" + body
        elif re.fullmatch(r"[A-Za-z0-9]+", ident):
            body = WORD_START + body + r"(?![A-Za-z0-9])"
        out.append(Pattern(max(parts, key=len).lower(), re.compile(body, re.IGNORECASE)))
    return out


def scan_text(text: str, patterns: List[Pattern]) -> Set[int]:
    lower = text.lower()
    return {n for n, p in enumerate(patterns, 1) if p.needle in lower and p.regex.search(text)}


def _git(args: List[str], cwd: Path) -> str:
    return subprocess.run(["git", *args], cwd=cwd, capture_output=True, check=True).stdout.decode("utf-8", "replace")


def scan_bytes(data: bytes, patterns: List[Pattern]) -> Tuple[Set[int], List[str]]:
    """Identifiers found in one file, and what could not be read of it."""
    notes: List[str] = []
    return _scan_bytes(data, patterns, notes, [ZIP_MAX_BYTES], 0), notes


def _scan_bytes(data: bytes, patterns: List[Pattern], notes: List[str], budget: List[int], depth: int) -> Set[int]:
    hit = scan_text(data.decode("utf-8", "replace"), patterns)
    if b"\x00" in data:
        # UTF-16 text, alone or inside a binary file, can start at an even or an odd byte, in either byte order
        for encoding in ("utf-16-le", "utf-16-be"):
            for start in (0, 1):
                hit |= scan_text(data[start:].decode(encoding, "replace"), patterns)
    if data.startswith(b"PK\x03\x04"):
        if depth >= ZIP_MAX_DEPTH:
            notes.append("zip nested too deep")
        else:
            hit |= _scan_zip(data, patterns, notes, budget, depth)
    return hit


def _scan_zip(data: bytes, patterns: List[Pattern], notes: List[str], budget: List[int], depth: int) -> Set[int]:
    hit: Set[int] = set()
    try:
        with zipfile.ZipFile(io.BytesIO(data)) as z:
            hit |= scan_text(z.comment.decode("utf-8", "replace"), patterns)
            for info in z.infolist():
                hit |= scan_text(info.filename, patterns)
                if info.is_dir():
                    continue
                if info.flag_bits & 0x1:
                    notes.append("encrypted zip member")
                    continue
                with z.open(info) as member:  # the size in the header is a claim: read at most what is left
                    content = member.read(budget[0] + 1)
                if len(content) > budget[0]:
                    notes.append("zip larger than the limit")
                    break
                budget[0] -= len(content)
                hit |= _scan_bytes(content, patterns, notes, budget, depth + 1)
    except Exception as exc:  # a damaged zip raises many types; every one means "not read", never "clean"
        notes.append(f"zip not readable ({type(exc).__name__})")
    return hit


def staged_content(cwd: Path) -> Iterator[Tuple[str, Union[str, bytes]]]:
    """Added lines of the staged diff per text file (removing an identifier is not a hit); whole staged content of
    files git treats as binary; every other staged name with no content (the NAME can carry an identifier too).
    A deleted file cannot publish anything (deleting is the fix)."""
    # the settings of the person (diff.relative, .submodule, .noprefix, .mnemonicPrefix) must not change what is read
    common = ["diff", "--cached", "--diff-filter=d", "--no-ext-diff", "--no-textconv", "--no-relative", "--submodule=short"]
    names = [n for n in _git([*common, "--name-only", "-z"], cwd).split("\0") if n]
    diff = _git([*common, "-U0", "--no-color", "-z", "-p", "--src-prefix=a/", "--dst-prefix=b/"], cwd)
    added: Dict[str, List[str]] = {name: [] for name in names}
    current = None
    old = new = 0  # lines the current hunk still owes: only they are content, whatever they look like
    for line in diff.split("\n"):
        if old > 0 and line.startswith("-"):
            old -= 1
        elif new > 0 and line.startswith("+"):
            new -= 1
            added.setdefault(current or "", []).append(line[1:])
        elif line.startswith("+++ b/"):
            current = line[6:].removesuffix("\t")
        elif line.startswith("@@ "):
            counts = re.match(r"@@ -\d+(?:,(\d+))? \+\d+(?:,(\d+))? @@", line)
            old, new = (int(c) if c is not None else 1 for c in counts.groups())
    for name, lines in added.items():
        yield name, "\n".join(lines)
    for record in _git([*common, "--numstat", "--no-renames", "-z"], cwd).split("\0"):
        if record.startswith("-\t-\t"):
            name = record[4:]
            yield name, subprocess.run(["git", "cat-file", "blob", f":0:{name}"], cwd=cwd, capture_output=True,
                                       check=True).stdout


def ref_files(cwd: Path, ref: Optional[str]) -> Iterator[Tuple[str, bytes]]:
    """Every file of <ref> (one `git cat-file --batch` process), or of the working tree when ref is None."""
    if not ref:
        for name in _git(["ls-files", "-z"], cwd).split("\0"):
            if name:
                path = cwd / name
                # a tracked file deleted here, or a submodule, has no content to publish; its name still counts
                yield name, path.read_bytes() if path.is_file() else b""
        return
    entries = []
    for rec in _git(["ls-tree", "-r", "-z", ref], cwd).split("\0"):
        if rec:
            meta, _, name = rec.partition("\t")
            mode, kind, oid = meta.split()
            if kind == "blob":
                entries.append((name, oid))
    with subprocess.Popen(["git", "cat-file", "--batch"], cwd=cwd, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as proc:
        for name, oid in entries:
            proc.stdin.write(oid.encode() + b"\n")
            proc.stdin.flush()
            header = proc.stdout.readline().split()
            if len(header) != 3:
                raise RuntimeError(f"git cat-file did not return object {oid}")
            data = proc.stdout.read(int(header[2]))
            proc.stdout.read(1)  # trailing newline
            yield name, data


def shown_name(name: str, patterns: List[Pattern]) -> str:
    """The name with every identifier in it as `***`; all are looked up first, since they can overlap."""
    hidden = {i for p in patterns for m in p.regex.finditer(name) for i in range(*m.span())}
    return re.sub("\0+", "***", "".join("\0" if i in hidden else c for i, c in enumerate(name)))


def check(files: Iterable[Tuple[str, Union[str, bytes]]], patterns: List[Pattern],
          message: Optional[bytes] = None) -> Tuple[List[str], List[str], int]:
    """(findings, files not fully read, number of files)."""
    hits: Dict[str, Set[int]] = {}
    unread: Dict[str, List[str]] = {}
    for name, content in files:
        found, notes = (scan_text(content, patterns), []) if isinstance(content, str) else scan_bytes(content, patterns)
        hits.setdefault(name, set()).update(found | scan_text(name, patterns))
        if notes:
            unread[name] = sorted(set(notes))
    findings = [f"PRIVATE_IDENTIFIER:{shown_name(name, patterns)}:{','.join('#%d' % n for n in sorted(hit))}"
                for name, hit in sorted(hits.items()) if hit]
    if message is not None:
        hit, _ = scan_bytes(message, patterns)
        if hit:
            findings.append(f"PRIVATE_IDENTIFIER:<commit message>:{','.join('#%d' % n for n in sorted(hit))}")
    not_scanned = [f"NOT_SCANNED:{shown_name(name, patterns)}:{'; '.join(notes)}" for name, notes in sorted(unread.items())]
    return findings, not_scanned, len(hits)


def main(argv: Optional[List[str]] = None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    mode = ap.add_mutually_exclusive_group(required=True)
    mode.add_argument("--staged", action="store_true")
    mode.add_argument("--tree", action="store_true")
    mode.add_argument("--ref")
    ap.add_argument("--message-file", type=Path)
    ap.add_argument("--list", type=Path, default=None)
    ap.add_argument("--require-list", action="store_true")
    ap.add_argument("--repo", type=Path, default=Path.cwd())
    a = ap.parse_args(argv)
    path = a.list or default_list_path()
    if not path or not path.is_file():
        print("private identifier list not found; guard skipped", file=sys.stderr)
        return 1 if a.require_list else 0
    patterns = compile_patterns(load_identifiers(path))
    if not patterns:
        print("private identifier list is empty; guard skipped", file=sys.stderr)
        return 1 if a.require_list else 0
    files = staged_content(a.repo) if a.staged else ref_files(a.repo, a.ref)
    message = a.message_file.read_bytes() if a.message_file else None
    findings, not_scanned, count = check(files, patterns, message)
    for line in findings + not_scanned:
        print(line)
    verdict = "clean"
    if not_scanned:
        verdict = f"INCOMPLETE, {len(not_scanned)} file(s) not fully read"
    if findings:
        verdict = f"BLOCKED, {len(findings)} file(s)"
    print(f"private identifiers: {verdict} ({count} file(s) checked"
          f"{'; commit message not checked' if a.staged and message is None else ''})")
    return 1 if findings or not_scanned else 0


if __name__ == "__main__":
    raise SystemExit(main())
