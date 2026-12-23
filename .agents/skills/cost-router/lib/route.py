#!/usr/bin/env python3
"""Self-contained route helper for the cost-router skill.

Usage: python3 route.py "<task description>" [--risk high] [--subagent] [--local-only] [--json]

Finds the router module and the policy in this order: `lib/claude_model_router.py` +
`policy.json` next to this file (installed copy), else the AI Memory Vault repository
layout relative to this file (`03_IMPLEMENTATION/packages/routing` and `04_CONFIG`).
Work that must stay on this machine gets no cloud model and no subagent: `--local-only` says so, and so
does the text itself where `privacy_signals.py` recognises it ("nothing may leave this computer").
Stdlib only; no network.
"""
from __future__ import annotations

import dataclasses
import hashlib
import importlib.util
import json
import os
import re
import sys
from pathlib import Path
from typing import Iterator

HERE = Path(__file__).resolve().parent
SKILL_DIR = HERE.parent
LOCAL_ONLY = "privacy:local_only"  # the applied rule that marks such a decision


_LOADED: dict = {}  # path -> module: one hook run asks for the router up to three times


def _load(name: str, path: Path):
    if path not in _LOADED:
        spec = importlib.util.spec_from_file_location(name, path)
        mod = importlib.util.module_from_spec(spec)
        sys.modules[spec.name] = mod  # dataclasses need the module registered before exec
        spec.loader.exec_module(mod)
        _LOADED[path] = mod
    return _LOADED[path]


def _load_router():
    local = HERE / "claude_model_router.py"
    repo = SKILL_DIR.parents[2] / "03_IMPLEMENTATION" / "packages" / "routing" / "claude_model_router.py"
    for path in (local, repo):
        if path.exists():
            return _load("claude_model_router", path)
    raise FileNotFoundError("claude_model_router.py not found next to route.py nor in the repository")


def policy_path() -> Path:
    local = SKILL_DIR / "policy.json"
    repo = SKILL_DIR.parents[2] / "04_CONFIG" / "claude_model_routing.json"
    return local if local.exists() else repo


def is_shadowed(hook_file) -> bool:
    """True when `hook_file` is a project copy and the same hook of the user-scope install is
    registered in ~/.claude/settings.json: the user copy answers, the project copy stays silent
    (one route line per prompt, one model decision per subagent spawn)."""
    home_claude = Path.home() / ".claude"
    try:
        Path(hook_file).resolve().relative_to(home_claude.resolve())
        return False  # this is the user copy itself
    except ValueError:
        pass
    try:
        text = (home_claude / "settings.json").read_text(encoding="utf-8")
    except OSError:
        return False
    return f"cost-router/{Path(hook_file).name}" in text.replace("\\\\", "/").replace("\\", "/")


def routing():
    """(router module, policy). A caller that decides more than once passes the pair to decide()."""
    mod = _load_router()
    return mod, mod.ClaudeModelPolicy.from_file(policy_path())


def asks_for_local_only(text: str) -> bool:
    return _load("privacy_signals", HERE / "privacy_signals.py").asks_for_local_only(text)


def reads_private(goal: str) -> bool:
    """An order stands at the start or the end of a long text; what lies between is pasted: a log, a page, a contract."""
    return asks_for_local_only(_load_router().class_window(goal))


def decide(goal: str, *, risk: str = "medium", for_subagent: bool = False, local_only: bool = False, using=None):
    mod, policy = using or routing()
    d = mod.route(policy, goal, risk=risk, for_subagent=for_subagent)
    if local_only or reads_private(goal):
        d = dataclasses.replace(d, subagent=None, applied_rules=(*d.applied_rules, LOCAL_ONLY))
    return d


def is_local_only(d) -> bool:
    return LOCAL_ONLY in d.applied_rules


def unread_wish(goal: str) -> bool:
    """A privacy order in the part of a long text that reads_private() leaves out."""
    try:
        return _load_router().class_window(goal) != goal and asks_for_local_only(goal)
    except Exception:
        return False


_COMMAND = re.compile(r"/[A-Za-z][\w:.-]*(?=\s|\Z)")  # a command, not a path ("/home/x/a.py is broken")


def without_command(prompt: str) -> tuple[str, bool]:
    """(the prompt without the slash command at its start, whether there was one)."""
    command = _COMMAND.match(prompt)
    return (prompt[command.end():].strip(), True) if command else (prompt, False)


def texts(value) -> Iterator[str]:
    """Every text in the arguments of a tool call, however deep it stands, also inside a JSON text."""
    rest = [value]
    while rest:
        value = rest.pop()
        if isinstance(value, str) and value.lstrip()[:1] in ("{", "[", '"'):
            try:
                rest.append(json.loads(value))  # may be a JSON text again
                continue
            except (ValueError, RecursionError):
                pass
        if isinstance(value, str):
            yield value
        elif isinstance(value, dict):
            rest.extend(value.values())
        elif isinstance(value, (list, tuple)):
            rest.extend(value)


def policy_identity(path=None) -> dict:
    """Version and sha256 of the policy file that is routing (the receipt fields)."""
    p = Path(path) if path is not None else policy_path()
    raw = p.read_bytes()
    data = json.loads(raw.decode("utf-8"))
    return {
        "policy_version": f"{data.get('schema_version')}@{data.get('pricing_as_of')}",
        "policy_sha256": hashlib.sha256(raw).hexdigest(),
    }


def native_catalogue() -> dict | None:
    """The runtime's native model catalogue next to this skill (Codex/Gemini packages), else None."""
    path = SKILL_DIR / "native_catalogue.json"
    if not path.exists():
        return None
    cat = json.loads(path.read_text(encoding="utf-8"))
    models = cat.get("native_models")
    tiers = cat.get("tier_map")
    if (not isinstance(cat.get("runtime"), str) or not isinstance(models, list) or not models
            or not isinstance(tiers, dict) or any(m not in models for m in tiers.values())):
        raise ValueError("native_catalogue.json is malformed: tier_map must name only native_models")
    return cat


def receipt(d) -> dict:
    """The Claude decision unchanged (model, model_id, prices ...) plus the policy identity, `local_only` and, in a
    package for another runtime, that runtime's own names for the tiers and a neutral role. Nothing is replaced.
    Local-only work gets none of those names: every one of them is a cloud model."""
    out = d.to_dict()
    out.update(policy_identity())
    out["local_only"] = is_local_only(d)
    cat = native_catalogue()
    if cat is not None:
        native = cat["tier_map"].get(d.model)
        if native not in cat["native_models"]:
            raise ValueError(f"no native model of {cat['runtime']} for tier '{d.model}'")
        cloud = not out["local_only"]
        out["native_runtime"] = cat["runtime"]
        out["native_model"] = native if cloud else None
        # who checks and who takes over after a failed check, in this runtime's own names
        out["native_verifier_model"] = cat["tier_map"][d.verifier_model] if cloud and d.verifier_model else None
        out["native_escalate_to"] = cat["tier_map"][d.escalate_to] if cloud and d.escalate_to else None
        roles = {"explore": "explorer", "summarize": "explorer", "implement": "worker", "review": "reviewer"}
        out["role"] = roles.get(d.task_class, "main") if d.subagent else "main"
    return out


def one_line(d) -> str:
    if is_local_only(d):
        tool = " (lib/local_llm.py)" if (HERE / "local_llm.py").is_file() else ""
        return (f"cost-router: class={d.task_class} ({d.confidence}), local only: no subagent and no cloud model for this"
                f" work, and this session is one too. Use a model on this machine{tool} without opening the private"
                " files here, or ask the owner")
    target = f"{d.subagent} subagent" if d.subagent else "main session"
    line = f"cost-router: class={d.task_class} ({d.confidence}) -> {target}, {d.model}/{d.effort}"
    if d.verifier_model:
        line += f"; independent verifier: {d.verifier_model}"
    if d.escalate_to:
        line += f"; on failed check escalate to {d.escalate_to}"
    elif d.model == "opus":
        line += "; on failed check stay on Opus (Fable is a separate read-only consultant)"
    return line


def _typed(arg: str) -> str:
    """A command-line argument as the UTF-8 it was typed in: under LC_ALL=C Python hands over broken letters, and
    with them "Șterge baza de date" would lose its risk."""
    try:
        return os.fsencode(arg).decode("utf-8")
    except UnicodeError:
        return arg.encode("utf-8", "replace").decode("utf-8")


def main(argv=None) -> int:
    args = [_typed(a) for a in (sys.argv[1:] if argv is None else argv)]
    as_json = "--json" in args
    sub = "--subagent" in args
    risk = "medium"
    if "--risk" in args:
        risk = args[args.index("--risk") + 1]
        del args[args.index("--risk"):args.index("--risk") + 2]
    goal = " ".join(a for a in args if not a.startswith("--"))
    if not goal:
        print(__doc__)
        return 2
    d = decide(goal, risk=risk, for_subagent=sub, local_only="--local-only" in args)
    if as_json:
        try:
            text = json.dumps(receipt(d), ensure_ascii=False, indent=2)
            sys.stdout.buffer.write((text + "\n").encode("utf-8"))  # JSON is UTF-8 whatever the console code page
            sys.stdout.flush()
        except (OSError, ValueError) as exc:  # fail closed: no receipt without a valid policy/catalogue
            print(f"cost-router: {exc}", file=sys.stderr)
            return 3
        return 0
    if is_local_only(d):
        print(one_line(d))
        return 0
    print(one_line(d) + f"\n  est ${d.estimated_cost_usd:.4f} vs Fable ${d.cost_on_fable_usd:.4f}; why: {d.rationale}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
