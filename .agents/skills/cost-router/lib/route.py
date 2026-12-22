#!/usr/bin/env python3
"""Self-contained route helper for the cost-router skill.

Usage: python3 route.py "<task description>" [--risk high] [--subagent] [--json]

Finds the router module and the policy in this order: `lib/claude_model_router.py` +
`policy.json` next to this file (installed copy), else the AI Memory Vault repository
layout relative to this file (`03_IMPLEMENTATION/packages/routing` and `04_CONFIG`).
Stdlib only; no network.
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
SKILL_DIR = HERE.parent


def _load_router():
    local = HERE / "claude_model_router.py"
    repo = SKILL_DIR.parents[2] / "03_IMPLEMENTATION" / "packages" / "routing" / "claude_model_router.py"
    for path in (local, repo):
        if path.exists():
            spec = importlib.util.spec_from_file_location("claude_model_router", path)
            mod = importlib.util.module_from_spec(spec)
            sys.modules[spec.name] = mod  # dataclasses need the module registered before exec
            spec.loader.exec_module(mod)
            return mod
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


def decide(goal: str, *, risk: str = "medium", for_subagent: bool = False):
    mod = _load_router()
    policy = mod.ClaudeModelPolicy.from_file(policy_path())
    return mod.route(policy, goal, risk=risk, for_subagent=for_subagent)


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
    """The Claude decision unchanged (model, model_id, prices ...) plus the policy identity and, in a
    package for another runtime, that runtime's own names for the tiers and a neutral role. Nothing is replaced."""
    out = d.to_dict()
    out.update(policy_identity())
    cat = native_catalogue()
    if cat is not None:
        native = cat["tier_map"].get(d.model)
        if native not in cat["native_models"]:
            raise ValueError(f"no native model of {cat['runtime']} for tier '{d.model}'")
        out["native_runtime"] = cat["runtime"]
        out["native_model"] = native
        # who checks and who takes over after a failed check, in this runtime's own names
        out["native_verifier_model"] = cat["tier_map"][d.verifier_model] if d.verifier_model else None
        out["native_escalate_to"] = cat["tier_map"][d.escalate_to] if d.escalate_to else None
        roles = {"explore": "explorer", "summarize": "explorer", "implement": "worker", "review": "reviewer"}
        out["role"] = roles.get(d.task_class, "main") if d.subagent else "main"
    return out


def one_line(d) -> str:
    target = f"{d.subagent} subagent" if d.subagent else "main session"
    line = f"cost-router: class={d.task_class} ({d.confidence}) -> {target}, {d.model}/{d.effort}"
    if d.verifier_model:
        line += f"; independent verifier: {d.verifier_model}"
    if d.escalate_to:
        line += f"; on failed check escalate to {d.escalate_to}"
    elif d.model == "opus":
        line += "; on failed check stay on Opus (Fable is a separate read-only consultant)"
    return line


def main(argv=None) -> int:
    args = list(sys.argv[1:] if argv is None else argv)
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
    d = decide(goal, risk=risk, for_subagent=sub)
    if as_json:
        try:
            text = json.dumps(receipt(d), ensure_ascii=False, indent=2)
            sys.stdout.buffer.write((text + "\n").encode("utf-8"))  # JSON is UTF-8 whatever the console code page
            sys.stdout.flush()
        except (OSError, ValueError) as exc:  # fail closed: no receipt without a valid policy/catalogue
            print(f"cost-router: {exc}", file=sys.stderr)
            return 3
        return 0
    print(one_line(d) + f"\n  est ${d.estimated_cost_usd:.4f} vs Fable ${d.cost_on_fable_usd:.4f}; why: {d.rationale}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
