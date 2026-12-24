#!/usr/bin/env python3
"""Build, install and verify the cost-router packages of the Codex, Gemini CLI and Antigravity runtimes.

One canonical policy (04_CONFIG/claude_model_routing.json) feeds every package. A package keeps the
Claude routing exactly as the Claude adapter gives it (model, model_id, prices, risk floor) and ADDS
native_model / native_runtime from the runtime's own catalogue (04_CONFIG/provider_native_catalogues.json).
Every route receipt carries policy_version and the sha256 of the policy file.
The Antigravity package is the Antigravity edition kept in .agents/skills/cost-router (skill name
cost-router-antigravity) with the hook script its hooks.json runs; registering the hook stays manual.

Commands (stdlib only, no network):
  build   --out DIR [--runtime codex|gemini_cli|antigravity|all] [--codex-config PATH]
  install --runtime R --dest SKILLS_DIR [--apply] [--force] [--allow-duplicate] [--discovery-dir D ...]
  verify  --runtime R --dest SKILLS_DIR [--discovery-dir D ...]

`install` writes nothing without --apply, never overwrites a file the user edited (all-or-nothing:
exit 3 listing the conflicts; --force keeps a `.user-backup-<sha8>` copy), and refuses when another
skill called cost-router is visible in the runtime's discovery dirs (--allow-duplicate overrides).
It also refuses, --force or not: the skills directory of another runtime, a link inside the destination,
a folder that holds another skill, a non-Antigravity package over the Antigravity one. A file a
hooks.json runs is never moved aside. Nothing is deleted. This script never touches ~/.codex or
~/.gemini unless you pass them as --dest. `--runtime gemini` means gemini_cli.
`verify` compares the installed files with the package as the vault would build it now. It is the only
check of what the Antigravity cost-router and its hook contain: skill_manifest.py only sees that it exists.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
import re
import shutil
import stat
import sys
import tempfile
from pathlib import Path, PurePosixPath

ROOT = Path(__file__).resolve().parents[2]
POLICY_PATH = ROOT / "04_CONFIG" / "claude_model_routing.json"
CATALOGUE_PATH = ROOT / "04_CONFIG" / "provider_native_catalogues.json"
ROUTER_SRC = ROOT / "03_IMPLEMENTATION" / "packages" / "routing" / "claude_model_router.py"
PRIVACY_SRC = ROUTER_SRC.with_name("privacy_signals.py")
ROUTE_SRC = ROOT / ".claude" / "skills" / "cost-router" / "lib" / "route.py"
RUNTIMES = ("codex", "gemini_cli", "antigravity")
RUNTIME_ALIASES = {"gemini": "gemini_cli"}
SKILL_NAME = "cost-router"
# The edition's own name: without it a runtime that reads .agents/skills takes it for its cost-router.
EDITION_NAME = "cost-router-antigravity"
EDITION_SRC = ROOT / ".agents" / "skills" / SKILL_NAME
EDITION_HOOK = "hook_antigravity.py"
EDITION_FILES = (EDITION_HOOK, "lib/hook_shared.py", "lib/local_llm.py", "lib/repo_map.py", "lib/route_state.py",
                 "lib/transcript_usage.py")
MANIFEST = "package_manifest.json"
SCHEMA = 1

EXIT_OK, EXIT_PROBLEM, EXIT_USAGE, EXIT_CONFLICT = 0, 1, 2, 3


class PackageError(ValueError):
    pass


def sha256_bytes(raw: bytes) -> str:
    return hashlib.sha256(raw).hexdigest()


def sha256_file(path: Path) -> str:
    return sha256_bytes(Path(path).read_bytes())


def runtime_name(value: str) -> str:
    return RUNTIME_ALIASES.get(value, value)


def skill_names(runtime: str) -> set[str]:
    """The names under which this runtime could load a second cost-router."""
    return {SKILL_NAME, EDITION_NAME} if runtime == "antigravity" else {SKILL_NAME}


def is_link(path: Path) -> bool:
    """Symlink, or a Windows junction/reparse point (never follows)."""
    try:
        st = os.lstat(path)
    except OSError:
        return False
    return stat.S_ISLNK(st.st_mode) or bool(getattr(st, "st_file_attributes", 0) & 0x400)


def policy_identity(policy_path: Path = POLICY_PATH) -> dict:
    raw = Path(policy_path).read_bytes()
    data = json.loads(raw.decode("utf-8"))
    return {"policy_version": f"{data.get('schema_version')}@{data.get('pricing_as_of')}",
            "policy_sha256": sha256_bytes(raw)}


# -- catalogue ---------------------------------------------------------------

def load_catalogue(path: Path = CATALOGUE_PATH, policy_path: Path = POLICY_PATH) -> dict:
    cat = json.loads(Path(path).read_text(encoding="utf-8"))
    policy = json.loads(Path(policy_path).read_text(encoding="utf-8"))
    aliases = set(policy["models"])
    runtimes = cat.get("runtimes")
    if not isinstance(runtimes, dict) or set(runtimes) != set(RUNTIMES):
        raise PackageError(f"catalogue must define exactly the runtimes {RUNTIMES}")
    for name, entry in runtimes.items():
        models = entry.get("native_models")
        if not isinstance(models, list) or not models or not all(isinstance(m, str) and m for m in models):
            raise PackageError(f"{name}: native_models must be a non-empty list of names")
        if len(set(models)) != len(models):
            raise PackageError(f"{name}: duplicate native model")
        tiers = entry.get("tier_map")
        if not isinstance(tiers, dict) or set(tiers) != aliases:
            raise PackageError(f"{name}: tier_map must cover exactly the policy models {sorted(aliases)}")
        for alias, native in tiers.items():
            if native not in models:
                raise PackageError(f"{name}: tier_map[{alias}]={native!r} is not in the native catalogue")
        if not entry.get("discovery_dirs"):
            raise PackageError(f"{name}: discovery_dirs is empty")
    return cat


def codex_config_models(config_path: Path) -> list[str]:
    """The top-level `model` of a Codex config.toml and nothing else (no secrets are read or kept)."""
    import tomllib
    data = tomllib.loads(Path(config_path).read_text(encoding="utf-8"))
    model = data.get("model")
    return [model] if isinstance(model, str) and model else []


# -- package ------------------------------------------------------------------

# One text for every package: how to delegate, check and resume does not depend on the runtime.
CORE_RULES = """## Delegation, review and proof

- Delegation: hand a bounded objective to a helper agent on the runtime's model for the tier when you can
  start one; otherwise do the step yourself. `role` says which job it is: `explorer` (reads only), `worker`
  (changes files), `reviewer` (read-only check), `main` (stays in this session).
- Verification: when the receipt names `native_verifier_model`, a second agent on that model, in a fresh
  context, reviews the result before DONE. Without helper agents, say it was not independently verified.
- Local only: when the receipt says `local_only`, the text must not leave this machine and the native model
  fields are null. Give it to no helper agent and to no other cloud model: use a model on this machine, or
  stop and ask the owner. This session is itself a cloud model, so do not open the private files here.
- `vault_route` (tool of the vault's MCP server) also reads the vault's own risk words: where it asks for a
  higher risk or a reviewer and this receipt does not, follow `vault_route`.
- One resume per helper agent, then start a new one from a checkpoint of at most 40 lines.
- Review rounds: at most 2; round 2 looks only at what changed since round 1; then the main session decides.
- A check fails: retry once on `native_escalate_to` when the receipt has it.
- Checkpoint: at every milestone write the task, what is done, the next step, blockers and key files.
- Verify before DONE: run the proving command and read its exit code and output; a report is not proof.
"""

RECEIPT_FIELDS = ("`native_model`, `native_runtime`, `native_verifier_model` and `native_escalate_to` (null when the "
                  "policy asks for none) and `role`")


def _ladder(runtime: str, entry: dict, policy: dict) -> list[str]:
    rows = [f"| `{name}` | {tc['model']} / `{tc['effort']}` | `{entry['tier_map'][tc['model']]}` |"
            for name, tc in policy["task_classes"].items()]
    native_list = ", ".join(f"`{m}`" for m in entry["native_models"])
    return [
        "| Class | Claude tier / effort | Native model |",
        "|---|---|---|",
        *rows,
        "",
        f"Native catalogue ({runtime}): {native_list}. `native_model` is never outside it.",
        "Risk floor: security, audit and production work is routed to the `opus` tier whatever the class.",
        "",
    ]


def _skill_md(runtime: str, entry: dict, policy: dict) -> str:
    lines = [
        "---",
        f"name: {SKILL_NAME}",
        "description: >-",
        f"  Route {entry['display']} work to the cheapest sufficient model tier. Run lib/route.py before a",
        "  non-trivial task or before spawning a subagent; the receipt carries the policy version and hash.",
        "---",
        "",
        f"# Cost Router ({entry['display']} package, generated)",
        "",
        "Generated by `30_SCRIPTS/skills/build_provider_skills.py` from the canonical policy. Do not edit: edit the",
        "policy or the catalogue in the vault repository and rebuild. `verify` reports any local edit.",
        "",
        "## Route one task",
        "",
        "```bash",
        f'python <skills-dir>/{SKILL_NAME}/lib/route.py "<one-line task>" [--risk high] [--subagent] --json',
        "```",
        "",
        "The JSON keeps the Claude routing fields (`model`, `model_id`, `effort`, prices, `verifier_model`)",
        "exactly as the Claude adapter gives them, adds `policy_version` and `policy_sha256` (receipt) and, from",
        f"this runtime's catalogue, {RECEIPT_FIELDS}.",
        "",
        "Run the task on `native_model` (this runtime's own model); `model` and `model_id` are the Claude",
        "reference for the tier and are never a model name to launch here. The same holds for the agent names",
        "in `subagent` and for `verifier_model` and `escalate_to`.",
        "",
        "## Ladder",
        "",
        *_ladder(runtime, entry, policy),
        CORE_RULES,
    ]
    return "\n".join(lines)


def _edition_md(runtime: str, entry: dict, policy: dict) -> str:
    """The hand-written Antigravity edition plus the generated part every package has."""
    lines = [
        (EDITION_SRC / "SKILL.md").read_text(encoding="utf-8").rstrip("\n"),
        "",
        "## Route receipt (generated)",
        "",
        "`lib/route.py --json` keeps the Claude routing fields and adds, from this runtime's catalogue,",
        f"{RECEIPT_FIELDS}. `model` and `model_id` are the Claude reference",
        "for the tier, never a model name to launch here. `native_model`, `native_verifier_model` and",
        "`native_escalate_to` name a model of Antigravity's own list, for the main session. A subagent still gets",
        "only the `Model` values the ladder above allows, also where the rules below ask for a second agent on",
        "`native_verifier_model`: the reviewer subagent runs on `flash`, and the sign-off is done in the main session",
        "on that model. If the session cannot switch to it, say which model signed off.",
        "",
        *_ladder(runtime, entry, policy),
        CORE_RULES,
    ]
    return "\n".join(lines)


def build_package(runtime: str, out_dir: Path, *, catalogue: dict | None = None,
                  extra_native_models: list[str] | None = None) -> dict:
    """Write <out_dir>/<runtime>/cost-router/ from the canonical policy; return its manifest."""
    runtime = runtime_name(runtime)
    if runtime not in RUNTIMES:
        raise PackageError(f"unknown runtime {runtime!r}")
    cat = catalogue if catalogue is not None else load_catalogue()
    entry = json.loads(json.dumps(cat["runtimes"][runtime]))
    for extra in extra_native_models or []:
        if extra not in entry["native_models"]:
            entry["native_models"].append(extra)
    policy_raw = POLICY_PATH.read_bytes()
    policy = json.loads(policy_raw.decode("utf-8"))
    native_cat = {
        "schema": SCHEMA,
        "runtime": runtime,
        "native_models": entry["native_models"],
        "tier_map": entry["tier_map"],
        "sources": entry.get("sources", []),
        "discovery_dirs": entry["discovery_dirs"],
    }
    render = _edition_md if runtime == "antigravity" else _skill_md
    files = {
        "SKILL.md": render(runtime, entry, policy).encode("utf-8"),
        "policy.json": policy_raw,
        "native_catalogue.json": (json.dumps(native_cat, indent=2, ensure_ascii=False, sort_keys=True) + "\n").encode("utf-8"),
        "lib/claude_model_router.py": ROUTER_SRC.read_bytes(),
        "lib/privacy_signals.py": PRIVACY_SRC.read_bytes(),
        "lib/route.py": ROUTE_SRC.read_bytes(),
    }
    if runtime == "antigravity":
        files.update({rel: (EDITION_SRC / rel).read_bytes() for rel in EDITION_FILES})
    manifest = {
        "schema": SCHEMA,
        "runtime": runtime,
        "skill_name": SKILL_NAME,
        **policy_identity(),
        "native_catalogue_sha256": sha256_bytes(files["native_catalogue.json"]),
        "files": {rel: sha256_bytes(raw) for rel, raw in sorted(files.items())},
    }
    pkg = Path(out_dir) / runtime / SKILL_NAME
    if pkg.exists():
        shutil.rmtree(pkg)
    for rel, raw in files.items():
        target = pkg / rel
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(raw)
    (pkg / MANIFEST).write_bytes((json.dumps(manifest, indent=2, sort_keys=True) + "\n").encode("utf-8"))
    return manifest


# -- duplicate skill names ------------------------------------------------------

_FRONT = re.compile(r"\A---\r?\n(.*?)\r?\n---", re.S)
_NAME = re.compile(r"^name:\s*['\"]?([^'\"\r\n]+?)['\"]?\s*$", re.M)


def skill_name_of(skill_md: Path) -> str:
    try:
        text = skill_md.read_text(encoding="utf-8-sig", errors="replace")  # a BOM must not hide the name
    except OSError:
        return skill_md.parent.name
    front = _FRONT.match(text)
    m = _NAME.search(front.group(1)) if front else None
    return m.group(1).strip() if m else skill_md.parent.name


def scan_skill_names(discovery_dirs: list[Path]) -> dict[str, list[Path]]:
    """Every SKILL.md up to two levels below each discovery dir, grouped by its declared name."""
    found: dict[str, list[Path]] = {}
    for base in discovery_dirs:
        base = Path(base)
        if not base.is_dir():
            continue
        for pattern in ("*/SKILL.md", "*/*/SKILL.md"):
            for md in sorted(base.glob(pattern)):
                found.setdefault(skill_name_of(md), []).append(md.parent.resolve())
    return {n: sorted(set(p)) for n, p in found.items()}


def duplicates(discovery_dirs: list[Path]) -> dict[str, list[Path]]:
    return {n: p for n, p in scan_skill_names(discovery_dirs).items() if len(p) > 1}


def default_discovery_dirs(runtime: str, cat: dict | None = None) -> list[Path]:
    """`~/...` is in the home directory; anything else relative is inside this repository."""
    cat = cat or load_catalogue()
    return [ROOT / os.path.expanduser(d) for d in cat["runtimes"][runtime_name(runtime)]["discovery_dirs"]]


def _copies(runtime: str, discovery_dirs: list[Path]) -> list[Path]:
    """Every folder under which the runtime would find a cost-router."""
    found = scan_skill_names(discovery_dirs)
    return sorted({p for name in skill_names(runtime) for p in found.get(name, [])})


# -- install / verify -----------------------------------------------------------

def _plan(pkg_dir: Path, target: Path) -> tuple[list, list]:
    """(actions, conflicts) for copying the built package at pkg_dir into target."""
    new = json.loads((pkg_dir / MANIFEST).read_text(encoding="utf-8"))
    prev_files: dict = {}
    if (target / MANIFEST).is_file():
        try:
            prev_files = json.loads((target / MANIFEST).read_text(encoding="utf-8")).get("files", {})
        except (OSError, ValueError):
            prev_files = {}
    actions, conflicts = [], []
    for rel, sha in sorted(new["files"].items()):
        dest = target / rel
        if not dest.exists():
            actions.append(("create", rel))
            continue
        cur = sha256_file(dest)
        if cur == sha:
            actions.append(("unchanged", rel))
        elif prev_files.get(rel) == cur:
            actions.append(("upgrade", rel))  # untouched since our last install
        else:
            conflicts.append(rel)  # edited by the user, or not ours
    return actions, conflicts


def _unlisted(target: Path, listed) -> list[str]:
    """Files under `target` that no manifest lists (hand-made helpers, old libs). Our own backups,
    half-written installs and bytecode caches are not counted."""
    if not target.is_dir():
        return []
    known = set(listed) | {MANIFEST}
    out = []
    for f in sorted(target.rglob("*")):
        if not f.is_file() or "__pycache__" in f.parts or f.suffix == ".pyc":
            continue
        if ".user-backup-" in f.name or f.name.endswith(".tmp-install"):
            continue
        rel = f.relative_to(target).as_posix()
        if rel not in known:
            out.append(rel)
    return out


def _foreign_dir(runtime: str, dest: Path, cat: dict) -> str | None:
    """Why `dest` is not a place for this runtime's package: another runtime reads its skills there.
    Compared without case (Windows, macOS) and after links, so another spelling is the same directory."""
    own = cat["runtimes"][runtime]["discovery_dirs"]
    real = Path(dest).resolve()
    around = {str(p).casefold() for p in (real, *real.parents)}
    for other in RUNTIMES:
        names = cat["runtimes"][other]["discovery_dirs"]
        for name, folder in zip(names, default_discovery_dirs(other, cat)):
            if name not in own and str(folder.resolve()).casefold() in around:
                return (f"{dest} is a skills directory of {other} (its package: --runtime {other}); "
                        f"the {runtime} package goes to {own[0]}")
    return None


def _refusal(runtime: str, target: Path) -> str | None:
    """Why nothing may be written into `target`, --force included."""
    if is_link(target):
        return f"{target} is a link; nothing is written through a link"
    for base, dirs, files in os.walk(target):
        for name in dirs + files:
            if is_link(Path(base) / name):
                return f"{Path(base) / name} is a link; nothing is written through a link"
    md = target / "SKILL.md"
    if md.is_file():
        name = skill_name_of(md)
        if name not in skill_names(runtime):
            hint = " (use --runtime antigravity)" if name == EDITION_NAME else ""
            return f"{target} holds a different skill, {name!r}{hint}"
    if runtime != "antigravity" and (target / EDITION_HOOK).exists():
        return f"{target} holds the Antigravity package and its hook (use --runtime antigravity)"
    return None


def _strings(value):
    if isinstance(value, str):
        yield value
    elif isinstance(value, (dict, list)):
        for item in value.values() if isinstance(value, dict) else value:
            yield from _strings(item)


def _run_without_suffix(rel: str, text: str) -> bool:
    """True when a command in `text` runs `rel` without its file name: `python -m my_hook`, `my_hook`
    for a my_hook.cmd, or a folder for its __main__.py."""
    path = PurePosixPath(rel.casefold())
    if path.suffix not in (".py", ".pyw", ".cmd", ".bat", ".exe", ".ps1", ".js", ".mjs", ".cjs"):
        return False
    name, end = path.stem, ""
    if name == "__main__":  # the folder must be what runs, not a step of a longer path
        name, end = path.parent.name or SKILL_NAME, r"(?![/\\.]\w)"
    return re.search(rf"(?<![\w-]){re.escape(name)}(?![\w-]){end}", text) is not None


def _hook_files(dest: Path, target: Path, rels: list[str]) -> set[str]:
    """The files of `rels` that an installed hooks.json runs, with the Python files they may import and
    the files they name. Keeping too much is harmless, moving a hook aside silently turns it off."""
    commands: list[str] = []
    places = (dest.parent, dest, target, Path.home() / ".gemini" / "config")
    for config in {Path(p) / "hooks.json" for p in places}:
        try:
            text = config.read_text(encoding="utf-8-sig", errors="replace")
        except OSError:
            continue
        try:
            commands += _strings(json.loads(text))
        except ValueError:
            commands.append(text)
    # by file name and without case: a command may `cd` first, use either separator or run on Windows
    text = "\n".join(commands).casefold()
    run = {rel for rel in rels if rel.rsplit("/", 1)[-1].casefold() in text or _run_without_suffix(rel, text)}
    if run:
        run |= {rel for rel in rels if rel.endswith(".py")}
        code = "\n".join((target / rel).read_text(encoding="utf-8", errors="replace") for rel in sorted(run)).casefold()
        run |= {rel for rel in rels if rel.rsplit("/", 1)[-1].casefold() in code}
    return run


def install(runtime: str, dest: Path, *, apply: bool = False, force: bool = False,
            allow_duplicate: bool = False, discovery_dirs: list[Path] | None = None,
            log=print) -> int:
    runtime = runtime_name(runtime)
    cat = load_catalogue()
    dirs = [Path(d) for d in (discovery_dirs or default_discovery_dirs(runtime, cat))]
    target = Path(dest) / SKILL_NAME
    why = _foreign_dir(runtime, Path(dest), cat) or _refusal(runtime, target)
    if why:
        log(f"REFUSED: {why}. Nothing written.")
        return EXIT_PROBLEM
    others = [p for p in _copies(runtime, dirs + [Path(dest)]) if p != target.resolve()]
    if others and not allow_duplicate:
        log(f"REFUSED: another skill named {SKILL_NAME!r} is visible to {runtime}:")
        for p in others:
            log(f"  {p}")
        log("Remove or rename it (or pass --allow-duplicate) so the runtime does not load two copies.")
        return EXIT_PROBLEM
    with tempfile.TemporaryDirectory(prefix="cr-pkg-") as tmp:
        manifest = build_package(runtime, Path(tmp), catalogue=cat)
        pkg = Path(tmp) / runtime / SKILL_NAME
        actions, conflicts = _plan(pkg, target)
        for kind, rel in actions:
            log(f"{kind:9} {rel}")
        why = "differs from this package and from the last install: edited by hand?"
        if not (target / MANIFEST).is_file():
            why = "differs from this package: installed by an older tool, or edited by hand?"
        for rel in conflicts:
            log(f"CONFLICT  {rel} ({why})")
        new_files = json.loads((pkg / MANIFEST).read_text(encoding="utf-8"))["files"]
        # files the previous installed manifest listed belonged to the old package: known, not stray
        prev_listed: dict = {}
        if (target / MANIFEST).is_file():
            try:
                prev_listed = json.loads((target / MANIFEST).read_text(encoding="utf-8")).get("files", {})
            except (OSError, ValueError, AttributeError):
                prev_listed = {}
        unlisted = _unlisted(target, set(new_files) | set(prev_listed))
        hooked = _hook_files(Path(dest), target, unlisted)
        stray = [rel for rel in unlisted if rel not in hooked]
        for rel in sorted(hooked):
            log(f"KEPT      {rel} (a hooks.json runs it, or runs a file that may need it)")
        for rel in stray:
            log(f"UNLISTED  {rel} (not part of this package: a hand-made or old file)")
        if (conflicts or stray) and not force:
            log(f"Nothing written: {len(conflicts)} file(s) were edited and {len(stray)} file(s) are not part of "
                "the package. Re-run with --force to keep a `.user-backup-<sha8>` copy and overwrite or move aside.")
            return EXIT_CONFLICT
        if not apply:
            log(f"Dry run for {target}. Add --apply to write.")
            return EXIT_OK
        for rel in [r for k, r in actions if k != "unchanged"] + conflicts:
            src, dst = pkg / rel, target / rel
            dst.parent.mkdir(parents=True, exist_ok=True)
            if rel in conflicts:
                shutil.copy2(dst, dst.with_name(f"{dst.name}.user-backup-{sha256_file(dst)[:8]}"))
            tmp_file = dst.with_name(dst.name + ".tmp-install")
            shutil.copyfile(src, tmp_file)
            os.replace(tmp_file, dst)
        for rel in stray:  # --force: park unlisted files so the runtime no longer loads them
            src = target / rel
            os.replace(src, src.with_name(f"{src.name}.user-backup-{sha256_file(src)[:8]}"))
        shutil.copyfile(pkg / MANIFEST, target / MANIFEST)
        log(f"Installed {SKILL_NAME} ({runtime}) policy {manifest['policy_version']} "
            f"sha256:{manifest['policy_sha256'][:12]} -> {target}")
    return EXIT_OK


def verify(runtime: str, dest: Path, *, discovery_dirs: list[Path] | None = None, log=print) -> int:
    runtime = runtime_name(runtime)
    cat = load_catalogue()
    dirs = [Path(d) for d in (discovery_dirs or default_discovery_dirs(runtime, cat))]
    target = Path(dest) / SKILL_NAME
    foreign = _foreign_dir(runtime, Path(dest), cat)
    problems: list[str] = [foreign] if foreign else []
    canon = policy_identity()
    mpath = target / MANIFEST
    if not mpath.is_file():
        problems.append(f"no {MANIFEST} in {target}: not installed by this script (unknown or stale copy)")
    else:
        try:
            manifest = json.loads(mpath.read_text(encoding="utf-8"))
            if manifest.get("runtime") != runtime:
                problems.append(f"manifest is for runtime {manifest.get('runtime')!r}, not {runtime!r}")
            for rel, sha in sorted(manifest.get("files", {}).items()):
                f = target / rel
                if not f.is_file():
                    problems.append(f"missing {rel}")
                elif sha256_file(f) != sha:
                    problems.append(f"modified {rel} (differs from the installed package)")
            unlisted = _unlisted(target, manifest.get("files", {}))
            hooked = _hook_files(Path(dest), target, unlisted)
            for rel in unlisted:
                if rel in hooked:  # install keeps it, so it is not a problem the owner could solve
                    log(f"note: {rel} is not part of the package; it stays because a hooks.json runs it, or runs "
                        "a file that may need it")
                    continue
                problems.append(f"unlisted file {rel} (not part of the package; re-run install --apply --force "
                                "to move it aside)")
            if manifest.get("policy_sha256") != canon["policy_sha256"]:
                problems.append(f"stale policy: installed {str(manifest.get('policy_version'))} "
                                f"sha256:{str(manifest.get('policy_sha256'))[:12]}, canonical "
                                f"{canon['policy_version']} sha256:{canon['policy_sha256'][:12]}")
            installed_policy = target / "policy.json"
            if installed_policy.is_file() and sha256_file(installed_policy) != canon["policy_sha256"]:
                problems.append("policy.json differs from the canonical policy file")
            with tempfile.TemporaryDirectory(prefix="cr-pkg-") as tmp:
                fresh = build_package(runtime, Path(tmp), catalogue=cat)
            if manifest.get("native_catalogue_sha256") != fresh["native_catalogue_sha256"]:
                problems.append("native catalogue differs from 04_CONFIG/provider_native_catalogues.json")
            installed, current = manifest.get("files", {}), fresh["files"]
            for rel in sorted(set(installed) | set(current)):
                if installed.get(rel) != current.get(rel):
                    problems.append(f"outdated {rel} (the vault now has another version; re-run install --apply)")
        except (OSError, ValueError, KeyError) as exc:
            problems.append(f"manifest unreadable: {exc}")
    copies = _copies(runtime, dirs + [Path(dest)])
    if len(copies) > 1:
        problems.append(f"duplicate skill name {SKILL_NAME!r}: " + "; ".join(str(p) for p in copies))
    others = sorted(set(duplicates(dirs + [Path(dest)])) - skill_names(runtime))
    if others:
        log(f"note: {len(others)} other skill name(s) are declared twice, for example {', '.join(others[:3])}")
    for p in problems:
        log(f"PROBLEM {p}")
    log("verify: OK" if not problems else f"verify: {len(problems)} problem(s)")
    return EXIT_OK if not problems else EXIT_PROBLEM


# -- CLI ------------------------------------------------------------------------

def main(argv=None) -> int:
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    sub = ap.add_subparsers(dest="cmd", required=True)
    b = sub.add_parser("build")
    b.add_argument("--out", required=True)
    b.add_argument("--runtime", choices=(*RUNTIMES, "all"), type=runtime_name, default="all")
    b.add_argument("--codex-config", help="read the top-level model of a Codex config.toml into the codex catalogue")
    for name in ("install", "verify"):
        s = sub.add_parser(name)
        s.add_argument("--runtime", choices=RUNTIMES, type=runtime_name, required=True)
        s.add_argument("--dest", required=True, help="the runtime skills directory that holds / will hold cost-router/")
        s.add_argument("--discovery-dir", action="append", default=None)
        if name == "install":
            s.add_argument("--apply", action="store_true")
            s.add_argument("--force", action="store_true")
            s.add_argument("--allow-duplicate", action="store_true")
    a = ap.parse_args(argv)
    try:
        if a.cmd == "build":
            extra = codex_config_models(Path(a.codex_config)) if a.codex_config else []
            for rt in (RUNTIMES if a.runtime == "all" else (a.runtime,)):
                m = build_package(rt, Path(a.out), extra_native_models=extra if rt == "codex" else None)
                print(f"built {rt}: policy {m['policy_version']} sha256:{m['policy_sha256'][:12]} -> {Path(a.out) / rt / SKILL_NAME}")
            return EXIT_OK
        dirs = [Path(d) for d in a.discovery_dir] if a.discovery_dir else None
        if a.cmd == "install":
            return install(a.runtime, Path(a.dest), apply=a.apply, force=a.force,
                           allow_duplicate=a.allow_duplicate, discovery_dirs=dirs)
        return verify(a.runtime, Path(a.dest), discovery_dirs=dirs)
    except (PackageError, OSError, ValueError, KeyError) as exc:
        print(f"build_provider_skills: {exc}", file=sys.stderr)
        return EXIT_USAGE


if __name__ == "__main__":
    raise SystemExit(main())
