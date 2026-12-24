#!/usr/bin/env python3
"""Skill sync manifest: build, verify and repair installed skill copies against a release commit.

Stdlib only, Python 3.11+, run with `python -I`. Lives outside .claude/skills/cost-router on purpose
(files there are pin-covered and would force a release).

Commands
  build  --repo VAULT --commit SHA --out MANIFEST [--targets skill_targets.json]
         Reads every skill dir under .claude/skills and .agents/skills AT THAT COMMIT through git
         (never the working tree) and writes a deterministic manifest (same commit + same targets
         file -> byte-identical file).
  verify --manifest M --home HOME [--target claude|codex|gemini|antigravity|all] [--strict-eol] [--json]
         Compares installed copies with the manifest. Never writes. Exit 0 = nothing drifted,
         1 = drift or missing skill, 2 = error.
  repair --manifest M --repo VAULT --home HOME [--target ...] [--apply] [--strict-eol] [--json]
         Prints the plan; with --apply copies the commit's files over drifted/missing ones after
         saving each replaced file under HOME/.claude/backups/skill-manifest-<UTC>/. Never deletes
         anything, idempotent. A link in the backup chain aborts the whole apply (exit 2) before
         any write. Refuses (writes nothing for that skill) when: the skill dir is a
         junction/symlink; any folder inside the skill, the target root chain below HOME
         (e.g. .claude/skills) is a junction/symlink; a
         folder sits where a file belongs or the reverse. A skill is all-or-nothing: one refused
         file means none of that skill's files are written. Every destination is checked before the
         first write. If a write still fails (OSError) the exit code is 2 and the files already
         written plus the backup dir are printed. HOME itself is not link-checked (it is the owner's choice).
  Names refused everywhere (build, verify, repair), for skills and for files: Windows device names
  (CON PRN AUX NUL COM0-9 LPT0-9, any extension, any case), components ending in "." or " ", and two
  names in one skill (or two skill names) that differ only by case.

Statuses per skill: identical, eol-only (same bytes except CRLF vs LF; not drift unless --strict-eol),
extra-local-file (manifest files all fine, extra local files exist; informational), drifted,
missing, junction (the skill dir is a link/junction and its content matches), provider-managed
(installed from a provider package built by build_provider_skills.py: only existence is checked).
A link whose content differs is reported as drifted with "junction": true.

"portable" is a best-effort heuristic: false when the SKILL.md body names a Claude-only tool
(mcp__*, "Agent tool", "Task tool", "Skill tool", TodoWrite, SendMessage, AskUserQuestion,
ExitPlanMode, subagent_type). It is not a proof that another agent can run the skill.
"""
from __future__ import annotations

import argparse
import datetime as dt
import hashlib
import json
import os
import re
import stat
import subprocess
import sys
import tempfile
from pathlib import Path

SCHEMA = 1
SOURCE_ROOTS = (".agents/skills", ".claude/skills")
TARGETS = ("claude", "codex", "gemini", "antigravity")
DEFAULT_TARGETS_FILE = Path(__file__).resolve().parent / "skill_targets.json"
_SKILL_NAME_RE = re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]*$")
_REPARSE = 0x400  # FILE_ATTRIBUTE_REPARSE_POINT

_NON_PORTABLE = re.compile(
    r"mcp__\w|\b(?:Agent|Task|Skill) tool\b|`(?:Agent|Task|Skill)\(|\bTodoWrite\b|\bSendMessage\b"
    r"|\bAskUserQuestion\b|\bExitPlanMode\b|\bsubagent_type\b"
)


class ManifestError(Exception):
    """Bad manifest, bad targets file, unsafe path, or a failed git call (exit code 2)."""


# ---------------------------------------------------------------- helpers

def sha256(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def lf_sha256(data: bytes) -> str:
    """Hash with CRLF folded to LF; binary data (NUL byte) is hashed as-is."""
    if b"\0" in data:
        return sha256(data)
    return sha256(data.replace(b"\r\n", b"\n"))


def is_portable(skill_md: str) -> bool:
    body = skill_md
    if body.startswith("---"):
        end = body.find("\n---", 3)
        if end != -1:
            body = body[end + 4:]
    return _NON_PORTABLE.search(body) is None


_RESERVED_STEMS = frozenset(
    ["CON", "PRN", "AUX", "NUL"] + [f"COM{i}" for i in range(10)] + [f"LPT{i}" for i in range(10)]
    + [f"COM{c}" for c in "¹²³"] + [f"LPT{c}" for c in "¹²³"]
    + ["CONIN$", "CONOUT$", "CLOCK$"]
)
# NTFS 8.3 short names (REFERE~1.MD) can alias a different long name on volumes with
# short-name generation on, so any component with "~<digit>" is refused.
_SHORT_NAME_RE = re.compile(r"~\d")


def _alias_problem(component: str):
    """Why a path component is unsafe on Windows (device name, trailing dot/space), or None."""
    if component.endswith((".", " ")):
        return "ends with '.' or ' ' (Windows drops it, so it aliases another name)"
    if component.split(".", 1)[0].rstrip(" ").upper() in _RESERVED_STEMS:
        return "is a reserved Windows device name"
    if _SHORT_NAME_RE.search(component):
        return "looks like an NTFS 8.3 short name ('~<digit>'), which can alias another name"
    return None


def _check_no_collisions(paths, what):
    """Refuse paths that collide when compared case-insensitively (NTFS), or a file that is also a folder."""
    seen, folders = {}, set()
    for p in paths:
        key = p.casefold()
        if key in seen:
            raise ManifestError(f"{what}: {p!r} and {seen[key]!r} collide on a case-insensitive filesystem")
        seen[key] = p
        parts = key.split("/")
        folders.update("/".join(parts[:i]) for i in range(1, len(parts)))
    for key, p in seen.items():
        if key in folders:
            raise ManifestError(f"{what}: {p!r} is both a file and a folder on a case-insensitive filesystem")


def safe_relpath(p) -> str:
    """Validate a manifest-supplied relative path (POSIX form). Raises ManifestError."""
    if not isinstance(p, str) or not p:
        raise ManifestError(f"empty or non-string path: {p!r}")
    if "\\" in p or "\0" in p or p.startswith("/") or re.match(r"^[A-Za-z]:", p) or ":" in p:
        raise ManifestError(f"unsafe path (absolute, drive, backslash or colon): {p!r}")
    parts = p.split("/")
    if any(x in ("", ".", "..") for x in parts):
        raise ManifestError(f"unsafe path (empty, '.' or '..' component): {p!r}")
    for x in parts:
        why = _alias_problem(x)
        if why:
            raise ManifestError(f"unsafe path component {x!r} in {p!r}: {why}")
    return p


def _safe_name(name) -> str:
    if not isinstance(name, str) or not _SKILL_NAME_RE.match(name) or name.endswith("."):
        raise ManifestError(f"unsafe skill name: {name!r}")
    if _SHORT_NAME_RE.search(name):
        raise ManifestError(f"unsafe skill name (8.3 short-name form): {name!r}")
    why = _alias_problem(name)
    if why:
        raise ManifestError(f"unsafe skill name {name!r}: {why}")
    return name


def _safe_source(src) -> str:
    if src not in SOURCE_ROOTS:
        raise ManifestError(f"unknown source root: {src!r}")
    return src


def is_link(path) -> bool:
    """True for symlinks and Windows junctions/reparse points (lstat, never follows)."""
    try:
        st = os.lstat(path)
    except OSError:
        return False
    if stat.S_ISLNK(st.st_mode):
        return True
    return bool(getattr(st, "st_file_attributes", 0) & _REPARSE)


def validate_targets(t: dict) -> None:
    if not isinstance(t, dict) or t.get("schema") != SCHEMA:
        raise ManifestError("targets file: schema must be 1")
    paths, installs = t.get("paths"), t.get("installs")
    if not isinstance(paths, dict) or not isinstance(installs, dict):
        raise ManifestError("targets file: 'paths' and 'installs' are required objects")
    for tg in TARGETS:
        tpl = paths.get(tg)
        if not isinstance(tpl, str) or not tpl.startswith("{home}/"):
            raise ManifestError(f"targets file: paths.{tg} must start with '{{home}}/'")
        safe_relpath(tpl[len("{home}/"):])
    for tg, skills in installs.items():
        if tg not in TARGETS or not isinstance(skills, dict):
            raise ManifestError(f"targets file: bad installs entry {tg!r}")
        for name, spec in skills.items():
            _safe_name(name)
            if not isinstance(spec, dict):
                raise ManifestError(f"targets file: installs.{tg}.{name} must be an object")
            _safe_source(spec.get("source"))


def _git(repo, *args, input_bytes=None) -> bytes:
    try:
        r = subprocess.run(["git", "-C", str(repo), *args], input=input_bytes,
                           capture_output=True, check=False)
    except OSError as e:
        raise ManifestError(f"cannot run git: {e}") from e
    if r.returncode != 0:
        raise ManifestError(f"git {' '.join(args[:2])} failed: {r.stderr.decode(errors='replace').strip()}")
    return r.stdout


def _read_blobs(repo, shas):
    """Return {sha: bytes} using git cat-file --batch in bounded chunks."""
    out, uniq = {}, sorted(set(shas))
    for i in range(0, len(uniq), 400):
        chunk = uniq[i:i + 400]
        data = _git(repo, "cat-file", "--batch", input_bytes=("\n".join(chunk) + "\n").encode())
        pos = 0
        for sha in chunk:
            nl = data.index(b"\n", pos)
            head = data[pos:nl].split()
            if len(head) != 3 or head[1] != b"blob":
                raise ManifestError(f"git cat-file: unexpected answer for {sha}")
            size = int(head[2])
            out[sha] = data[nl + 1:nl + 1 + size]
            pos = nl + 1 + size + 1
    return out


def _targets_config(path) -> dict:
    try:
        t = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError) as e:
        raise ManifestError(f"cannot read targets file {path}: {e}") from e
    validate_targets(t)
    return t


# ---------------------------------------------------------------- build

def _group_paths(entries):
    out = {}
    for e in entries:
        out.setdefault((e[0], e[1]), []).append(e[2])
    return out


def _check_skill_names(pairs):
    """Two different skill names that differ only by case would share one folder on Windows."""
    seen = {}
    for _, name in sorted(pairs):
        prev = seen.setdefault(name.casefold(), name)
        if prev != name:
            raise ManifestError(f"skill names {prev!r} and {name!r} collide on a case-insensitive filesystem")


def build_manifest(repo, commit, targets_path) -> dict:
    cfg = _targets_config(targets_path)
    full = _git(repo, "rev-parse", "--verify", f"{commit}^{{commit}}").decode().strip()
    cdate = _git(repo, "show", "-s", "--format=%cI", full).decode().strip()
    root_tree = _git(repo, "rev-parse", f"{full}^{{tree}}").decode().strip()

    entries = []  # (source, name, relpath, blob sha, size)
    skipped = {}
    for src in SOURCE_ROOTS:
        raw = _git(repo, "ls-tree", "-r", "-z", "-l", full, "--", src)
        for rec in raw.split(b"\0"):
            if not rec:
                continue
            meta, _, path = rec.decode("utf-8").partition("\t")
            mode, otype, sha, size = meta.split()
            parts = path.split("/")
            name, rel = parts[2], "/".join(parts[3:])
            if not rel:
                continue  # a file directly in the root, not a skill dir
            _safe_name(name)
            safe_relpath(rel)
            if otype != "blob" or mode == "120000":
                skipped.setdefault((src, name), []).append(rel)
                continue
            entries.append((src, name, rel, sha, int(size)))
    for (src, name), rels in _group_paths(entries).items():
        _check_no_collisions(rels, f"skill {src}/{name}")
    _check_skill_names({(e[0], e[1]) for e in entries})
    blobs = _read_blobs(repo, [e[3] for e in entries])

    trees = {}
    for src in SOURCE_ROOTS:
        for rec in _git(repo, "ls-tree", "-z", full, f"{src}/").split(b"\0"):
            if rec:
                meta, _, path = rec.decode("utf-8").partition("\t")
                trees[path.rstrip("/")] = meta.split()[2]

    grouped = {}
    for src, name, rel, sha, _ in entries:
        grouped.setdefault((src, name), []).append((rel, blobs[sha]))
    installed_on = {}
    for tg, skills in cfg["installs"].items():
        for name, spec in skills.items():
            installed_on.setdefault((spec["source"], name), []).append(tg)

    skills_out = []
    for (src, name), files in sorted(grouped.items(), key=lambda kv: (kv[0][1], kv[0][0])):
        files.sort(key=lambda f: f[0])
        flist = [{"path": rel, "sha256": sha256(d), "sha256_lf": lf_sha256(d), "size": len(d)}
                 for rel, d in files]
        skill_md = next((d for rel, d in files if rel == "SKILL.md"), None)
        item = {
            "name": name,
            "source": src,
            "path": f"{src}/{name}",
            "tree": trees.get(f"{src}/{name}", ""),
            "files": flist,
            "total_size": sum(f["size"] for f in flist),
            "commit_date": cdate,
            "portable": is_portable(skill_md.decode("utf-8", "replace")) if skill_md is not None else False,
            "targets": sorted({"claude", *installed_on.get((src, name), [])}, key=TARGETS.index),
        }
        if (src, name) in skipped:
            item["skipped_links"] = sorted(skipped[(src, name)])
        skills_out.append(item)
    return {"schema": SCHEMA, "commit": full, "commit_date": cdate, "root_tree": root_tree,
            "targets_config": cfg, "skills": skills_out}


def dump_manifest(m: dict) -> bytes:
    return (json.dumps(m, sort_keys=True, indent=1, ensure_ascii=False) + "\n").encode("utf-8")


# ---------------------------------------------------------------- load / compare

def load_manifest(path) -> dict:
    try:
        m = json.loads(Path(path).read_text(encoding="utf-8"))
    except (OSError, ValueError) as e:
        raise ManifestError(f"cannot read manifest {path}: {e}") from e
    if not isinstance(m, dict) or m.get("schema") != SCHEMA or not isinstance(m.get("skills"), list):
        raise ManifestError("manifest: wrong schema")
    config = m.get("targets_config")
    if isinstance(config, dict) and isinstance(config.get("paths"), dict) and not set(TARGETS) <= set(config["paths"]):
        raise ManifestError(f"{path}: made by an older version of this tool; build it again")
    validate_targets(config)
    for s in m["skills"]:
        if not isinstance(s, dict):
            raise ManifestError("manifest: skill entry is not an object")
        _safe_name(s.get("name"))
        _safe_source(s.get("source"))
        if s.get("path") != f"{s['source']}/{s['name']}":
            raise ManifestError(f"manifest: inconsistent path for {s.get('name')}")
        for f in s.get("files", []):
            safe_relpath(f.get("path"))
            for k in ("sha256", "sha256_lf"):
                if not re.fullmatch(r"[0-9a-f]{64}", str(f.get(k, ""))):
                    raise ManifestError(f"manifest: bad {k} for {s['name']}/{f.get('path')}")
        _check_no_collisions([f["path"] for f in s.get("files", [])], f"manifest skill {s['name']}")
    # after the per-skill validation, so every source and name is a checked string here
    _check_skill_names({(s["source"], s["name"]) for s in m["skills"]})
    return m


def _target_root(cfg, target, home) -> Path:
    return Path(home) / cfg["paths"][target][len("{home}/"):]


def _walk_files(skill_dir: Path):
    """Return (files, links) under skill_dir as POSIX relative paths, never descending into links."""
    files, links = [], []
    stack = [(skill_dir, "")]
    while stack:
        d, prefix = stack.pop()
        try:
            names = sorted(os.listdir(d))
        except OSError:
            continue
        for n in names:
            if n == "__pycache__":
                continue  # interpreter cache, never part of a skill
            p, rel = d / n, prefix + n
            if is_link(p):
                links.append(rel)
            elif p.is_dir():
                stack.append((p, rel + "/"))
            else:
                files.append(rel)
    return sorted(files), sorted(links)


def _find_skill(m, name, source):
    for s in m["skills"]:
        if s["name"] == name and s["source"] == source:
            return s
    raise ManifestError(f"manifest has no skill {source}/{name}")


def compare_skill(root: Path, skill: dict, strict_eol=False) -> dict:
    d = root / skill["name"]
    res = {"skill": skill["name"], "source": skill["source"], "status": "", "changed": [],
           "eol_only": [], "missing_files": [], "extra_files": [], "links": [], "junction": False}
    if not os.path.lexists(d):
        res["status"] = "missing"
        res["missing_files"] = [f["path"] for f in skill["files"]]
        return res
    res["junction"] = is_link(d)
    local, links = _walk_files(d)
    res["links"] = links
    want = {f["path"]: f for f in skill["files"]}
    for rel, f in want.items():
        p = d / rel
        if rel in links:
            res["changed"].append(rel)
        elif rel not in local:
            res["missing_files"].append(rel)
        else:
            data = p.read_bytes()
            if sha256(data) == f["sha256"]:
                continue
            if lf_sha256(data) == f["sha256_lf"]:
                (res["changed"] if strict_eol else res["eol_only"]).append(rel)
            else:
                res["changed"].append(rel)
    res["extra_files"] = [r for r in local if r not in want] + [r for r in links if r not in want]
    for k in ("changed", "eol_only", "missing_files", "extra_files"):
        res[k].sort()
    if res["changed"] or res["missing_files"]:
        res["status"] = "drifted"
    elif res["junction"]:
        res["status"] = "junction"
    elif res["eol_only"]:
        res["status"] = "eol-only"
    elif res["extra_files"]:
        res["status"] = "extra-local-file"
    else:
        res["status"] = "identical"
    return res


def _selected_targets(sel):
    return list(TARGETS) if sel == "all" else [sel]


def verify(m, home, target="all", strict_eol=False) -> dict:
    cfg = m["targets_config"]
    results, unmanaged = [], {}
    for tg in _selected_targets(target):
        root = _target_root(cfg, tg, home)
        expected = cfg["installs"].get(tg, {})
        for name in sorted(expected):
            spec = expected[name]
            skill = _find_skill(m, name, spec["source"])
            if spec.get("managed_by"):
                exists = os.path.lexists(root / name)
                r = {"skill": name, "source": spec["source"],
                     "status": "provider-managed" if exists else "missing",
                     "managed_by": spec["managed_by"], "changed": [], "missing_files": [],
                     "extra_files": [], "eol_only": [], "links": [], "junction": False}
            else:
                r = compare_skill(root, skill, strict_eol)
            r["target"] = tg
            results.append(r)
        if root.is_dir():
            unmanaged[tg] = sorted(n for n in os.listdir(root) if n not in expected)
    drift = any(r["status"] in ("drifted", "missing") for r in results)
    return {"manifest_commit": m["commit"], "results": results, "unmanaged": unmanaged, "drift": drift}


# ---------------------------------------------------------------- repair

def _check_chain(root: Path, rel_parts):
    """Raise ManifestError unless every existing component below root is a plain folder (a plain file
    last), none is a link, and the path stays inside root."""
    cur = root
    last = len(rel_parts) - 1
    for i, part in enumerate(rel_parts):
        cur = cur / part
        if not os.path.lexists(cur):
            continue
        if is_link(cur):
            raise ManifestError(f"refusing to follow link: {cur}")
        if i < last and not cur.is_dir():
            raise ManifestError(f"not a folder where one is needed: {cur}")
        if i == last and cur.is_dir():
            raise ManifestError(f"a folder sits where a file belongs: {cur}")
    real_root, real_cur = os.path.realpath(root), os.path.realpath(cur)
    if os.path.commonpath([real_root, real_cur]) != real_root:
        raise ManifestError(f"path escapes target root: {cur}")


def _check_links_below(base, parts):
    """Raise ManifestError if any existing component of base/parts[0]/parts[1]... is a link or a non-folder.
    `base` itself (the home dir) is not checked: the owner chooses it."""
    cur = Path(base)
    for part in parts:
        cur = cur / part
        if os.path.lexists(cur):
            if is_link(cur):
                raise ManifestError(f"refusing to use a link on the way to the target: {cur}")
            if not cur.is_dir():
                raise ManifestError(f"not a folder: {cur}")


def _root_parts(root: Path, home):
    return Path(root).relative_to(Path(home)).parts


def _backup_dir(home, stamp) -> Path:
    return Path(home) / ".claude" / "backups" / f"skill-manifest-{stamp}"


def plan_repair(m, home, target, strict_eol=False):
    """Return (plan, refused, skipped). A skill is all-or-nothing: if any file of it is refused,
    none of its files are planned."""
    cfg = m["targets_config"]
    plan, refused, skipped = [], [], []
    for tg in _selected_targets(target):
        root = _target_root(cfg, tg, home)
        try:
            _check_links_below(home, _root_parts(root, home))
            root_ok = None
        except ManifestError as e:
            root_ok = str(e)
        for name, spec in sorted(cfg["installs"].get(tg, {}).items()):
            skill = _find_skill(m, name, spec["source"])
            if spec.get("managed_by"):
                skipped.append({"target": tg, "skill": name, "reason": f"managed by {spec['managed_by']}"})
                continue
            r = compare_skill(root, skill, strict_eol)
            if r["status"] in ("identical", "eol-only", "extra-local-file"):
                continue
            if root_ok:
                refused.append({"target": tg, "skill": name, "reason": root_ok})
                continue
            if r["junction"]:
                refused.append({"target": tg, "skill": name, "reason": "skill dir is a junction/symlink"})
                continue
            by_path = {f["path"]: f for f in skill["files"]}
            items, bad = [], []
            for rel in sorted(set(r["changed"]) | set(r["missing_files"])):
                try:
                    _check_chain(root, [name, *rel.split("/")])
                except ManifestError as e:
                    bad.append(f"{rel}: {e}")
                    continue
                exists = os.path.lexists(root / name / rel)
                items.append({"target": tg, "skill": name, "source": skill["source"], "file": rel,
                              "action": "replace" if exists else "create", "sha256": by_path[rel]["sha256"]})
            if bad:
                refused.append({"target": tg, "skill": name,
                                "reason": "skill left untouched, a file was refused: " + "; ".join(bad)})
            else:
                plan.extend(items)
    return plan, refused, skipped


def _atomic_write(dst: Path, data: bytes):
    dst.parent.mkdir(parents=True, exist_ok=True)
    fd, tmp = tempfile.mkstemp(dir=dst.parent, prefix=".sm-", suffix=".tmp")
    try:
        with os.fdopen(fd, "wb") as fh:
            fh.write(data)
        os.replace(tmp, dst)
    except BaseException:
        if os.path.exists(tmp):
            os.unlink(tmp)
        raise


class ApplyFailed(ManifestError):
    """A write failed part-way; carries what was already written (exit code 2)."""

    def __init__(self, msg, done, backup_dir):
        super().__init__(msg)
        self.done, self.backup_dir = done, backup_dir


def apply_repair(m, repo, home, plan, stamp):
    cfg = m["targets_config"]
    _git(repo, "rev-parse", "--verify", f"{m['commit']}^{{commit}}")
    # fetch and verify every blob BEFORE touching the disk
    payload = []
    for item in plan:
        skill = _find_skill(m, item["skill"], item["source"])
        data = _git(repo, "show", f"{m['commit']}:{skill['path']}/{item['file']}")
        if sha256(data) != item["sha256"]:
            raise ManifestError(f"repo content of {skill['path']}/{item['file']} does not match the manifest")
        payload.append((item, data))
    bdir = _backup_dir(home, stamp)
    # check every destination and the backup chain BEFORE the first write
    for item, _ in payload:
        root = _target_root(cfg, item["target"], home)
        _check_links_below(home, _root_parts(root, home))
        _check_chain(root, [item["skill"], *item["file"].split("/")])
        if item["action"] == "replace":
            _check_links_below(home, [".claude", "backups", bdir.name, item["target"], item["skill"],
                                      *item["file"].split("/")])
    done = []
    try:
        for item, data in payload:
            root = _target_root(cfg, item["target"], home)
            dst = root / item["skill"] / item["file"]
            if item["action"] == "replace":
                _atomic_write(bdir / item["target"] / item["skill"] / item["file"], dst.read_bytes())
            _atomic_write(dst, data)
            done.append(item)
    except OSError as e:
        raise ApplyFailed(f"write failed: {e}", done, str(bdir) if bdir.exists() else None) from e
    return done, (str(bdir) if any(i["action"] == "replace" for i in done) else None)


# ---------------------------------------------------------------- CLI

def _print_verify(rep):
    for r in rep["results"]:
        extra = ""
        for k, label in (("changed", "changed"), ("missing_files", "missing files"),
                         ("eol_only", "eol only"), ("extra_files", "extra")):
            if r[k]:
                extra += f"  {label}: {', '.join(r[k])}"
        flag = " [junction]" if r["junction"] and r["status"] != "junction" else ""
        print(f"{r['target']:7} {r['skill']:24} {r['status']}{flag}{extra}")
    for tg, names in rep["unmanaged"].items():
        if names:
            print(f"{tg:7} not in manifest (ignored): {', '.join(names)}")
    print("RESULT:", "drift" if rep["drift"] else "ok")


def main(argv=None) -> int:
    ap = argparse.ArgumentParser(prog="skill_manifest", description=__doc__.split("\n\n")[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    b = sub.add_parser("build")
    b.add_argument("--repo", required=True)
    b.add_argument("--commit", required=True)
    b.add_argument("--out", required=True)
    b.add_argument("--targets", default=str(DEFAULT_TARGETS_FILE))
    for name in ("verify", "repair"):
        p = sub.add_parser(name)
        p.add_argument("--manifest", required=True)
        p.add_argument("--home", required=True)
        p.add_argument("--target", choices=[*TARGETS, "all"], default="all")
        p.add_argument("--strict-eol", action="store_true")
        p.add_argument("--json", action="store_true")
        if name == "repair":
            p.add_argument("--repo", required=True)
            p.add_argument("--apply", action="store_true")
            p.add_argument("--stamp", default=None, help=argparse.SUPPRESS)
    args = ap.parse_args(argv)
    try:
        if args.cmd == "build":
            data = dump_manifest(build_manifest(args.repo, args.commit, args.targets))
            out = Path(args.out)
            out.parent.mkdir(parents=True, exist_ok=True)
            out.write_bytes(data)
            print(f"manifest written: {out} ({len(data)} bytes)", file=sys.stderr)
            return 0
        m = load_manifest(args.manifest)
        if args.cmd == "verify":
            rep = verify(m, args.home, args.target, args.strict_eol)
            print(json.dumps(rep, indent=1, sort_keys=True)) if args.json else _print_verify(rep)
            return 1 if rep["drift"] else 0
        plan, refused, skipped = plan_repair(m, args.home, args.target, args.strict_eol)
        rep = {"manifest_commit": m["commit"], "applied": False, "plan": plan, "refused": refused,
               "skipped": skipped, "backup_dir": None}
        if args.apply and plan:
            stamp = args.stamp or dt.datetime.now(dt.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
            _, rep["backup_dir"] = apply_repair(m, args.repo, args.home, plan, stamp)
        rep["applied"] = bool(args.apply)
        if args.json:
            print(json.dumps(rep, indent=1, sort_keys=True))
        else:
            for it in plan:
                print(f"{'DONE' if args.apply else 'PLAN'} {it['action']:7} {it['target']}/{it['skill']}/{it['file']}")
            for it in refused:
                print(f"REFUSED {it['target']}/{it['skill']}: {it['reason']}")
            for it in skipped:
                print(f"SKIPPED {it['target']}/{it['skill']}: {it['reason']}")
            print(f"{len(plan)} change(s)" + ("" if args.apply else " planned, nothing written (use --apply)")
                  + (f"; backups in {rep['backup_dir']}" if rep["backup_dir"] else ""))
        return 1 if refused else 0
    except ApplyFailed as e:
        print(f"error: {e}", file=sys.stderr)
        for it in e.done:
            print(f"DONE {it['action']:7} {it['target']}/{it['skill']}/{it['file']}")
        print(f"{len(e.done)} change(s) done before the failure"
              + (f"; backups in {e.backup_dir}" if e.backup_dir else "; no backups written"))
        return 2
    except (ManifestError, OSError) as e:
        print(f"error: {e}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
