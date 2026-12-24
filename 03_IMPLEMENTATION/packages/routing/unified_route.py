"""One routing answer for any AI runtime (Claude Code, Codex, Gemini CLI, Antigravity, chat apps, local workers).

`unified_route(goal, runtime=...)` joins what already exists, in process:
  - the task class, risk and model tier from `claude_model_router.route()` (04_CONFIG/claude_model_routing.json);
  - the runtime's own model name from 04_CONFIG/provider_native_catalogues.json;
  - the agent, runtime and verifier from `AgentRouter` (04_CONFIG/agent_router.json);
  - the specialist from the cost-router's registry (compiled in memory from the shipped entries).
`effort` is the classifier's effort for the routed work and stands beside the model.

It is advice: nothing is executed, dispatched, written or sent, and no model is called.

The goal is untrusted text. It is only matched against closed lists, never opened as a path, never
echoed, and a goal that cannot be used gives `status: "error"` with a reason instead of an exception.
A local-only request gets no cloud model, runtime or network specialist; when no local route satisfies
the policy the answer is `blocked`, never a cloud fallback. `local_only=True` is the guarantee. The same
request made in the goal's wording is recognised on a best-effort basis (English and Romanian), so a
caller that knows the work is private passes the argument.
"""
from __future__ import annotations

import dataclasses
import functools
import hashlib
import importlib.util
import json
import os
import re
import unicodedata
from pathlib import Path
from typing import Any, Optional

from .agent_router import LOOK_UP_CLASSES, AgentRouter
from .claude_model_router import RISK_LEVELS, ClaudeModelPolicy, detect_risk, fold_text, route
from .models import PrivacyMode, QualityTier, RiskLevel, TaskRequest
from .privacy_signals import asks_for_local_only, without_private_orders
from .registry import RouteRegistry, client_name, runtime_available

SCHEMA = 1
ROOT = Path(__file__).resolve().parents[3]
MAX_GOAL_CHARS = 20_000  # longer text is refused, not cut: a cut could drop the word that raises the risk
MAX_LINE = 200

_SPECIALISTS_REL = Path(".claude", "skills", "cost-router")
_WITH_CATALOGUE = ("codex", "gemini_cli", "antigravity")
# Where each runtime keeps the definitions of its helper agents; one without such a file cannot start that agent.
_AGENT_FILES = {"claude_code": ".claude/agents/{}.md", "codex": ".codex/agents/{}.toml",
                "gemini_cli": ".gemini/agents/{}.md"}
_ROLE_BY_CLASS = {"explore": "explorer", "summarize": "explorer", "implement": "worker", "review": "reviewer"}
# The helper file of each role; `Explore` is the spelling of Claude Code.
_HELPER_BY_ROLE = {"explorer": "explore", "worker": "vault-worker", "reviewer": "vault-reviewer"}
MAX_NAME = 40  # a longer name is left out of the line rather than cut
_EFFORT_ORDER = ("low", "medium", "high", "xhigh", "max")
_MAIN_EFFORT_CLASSES = ("design", "frontier", "unclassified")  # their policy effort is meant for a main session
_RUNTIME_RE = re.compile(r"[a-z0-9][a-z0-9_-]{0,39}")


# -- input --------------------------------------------------------------------

def _clean_goal(goal: Any) -> tuple[Optional[str], Optional[str]]:
    """(text to classify, None) or (None, reason).

    Invisible format characters are removed and control characters become spaces, so neither can split a
    word the risk detectors look for; composed characters make typed and pasted diacritics equal."""
    if not isinstance(goal, str):
        return None, "goal_not_text"
    if len(goal) > MAX_GOAL_CHARS:
        return None, "goal_too_long"
    out = []
    for c in unicodedata.normalize("NFKC", goal):
        category = unicodedata.category(c)
        if category == "Cf":
            continue
        out.append(" " if category in ("Cc", "Cs", "Zl", "Zp") else c)
    text = " ".join("".join(out).split())
    return (text, None) if text else (None, "goal_empty")


def _clean_runtime(runtime: Any) -> str:
    name = client_name(runtime) if isinstance(runtime, str) else ""
    return name if _RUNTIME_RE.fullmatch(name) else "unknown"


# -- sources ------------------------------------------------------------------

def _load_policy(root: Path) -> tuple[Optional[ClaudeModelPolicy], dict[str, Any], Optional[str]]:
    """(policy, identity, None) or (None, {}, reason). The hash is of the very bytes that were parsed."""
    try:
        raw = (root / "04_CONFIG" / "claude_model_routing.json").read_bytes()
    except OSError:
        return None, {}, "policy_missing"
    try:
        data = json.loads(raw.decode("utf-8"))
        policy = ClaudeModelPolicy(data)
        identity = {"policy_version": f"{data.get('schema_version')}@{data.get('pricing_as_of')}",
                    "policy_sha256": hashlib.sha256(raw).hexdigest()}
        return policy, identity, None
    except Exception:  # noqa: BLE001 - whatever is wrong with the file, the caller gets one stable reason
        return None, {}, "policy_invalid"


def _load_registry(root: Path) -> tuple[Optional[RouteRegistry], Optional[str]]:
    path = root / "04_CONFIG" / "agent_router.json"
    if not path.is_file():
        return None, "agent_registry_missing"
    try:
        return RouteRegistry.from_file(path), None
    except Exception:  # noqa: BLE001 - see _load_policy
        return None, "agent_registry_invalid"


def native_model(root: Path, runtime: str, alias: str) -> tuple[Optional[str], Optional[str]]:
    """(model name of the calling runtime, None), or (None, rule) when its catalogue cannot be used."""
    if runtime not in _WITH_CATALOGUE:
        return None, None
    try:
        path = root / "04_CONFIG" / "provider_native_catalogues.json"
        entry = json.loads(path.read_text(encoding="utf-8"))["runtimes"][runtime]
        native = entry["tier_map"][alias]
        if isinstance(native, str) and native in entry["native_models"]:
            return native, None
    except Exception:  # noqa: BLE001 - the tier still stands; only the runtime's own name is unknown
        pass
    return None, "native_catalogue:unavailable"


@functools.lru_cache(maxsize=1)
def _specialists_module():
    """The cost-router's selector. Always this repository's own copy: `repo_root` chooses data, never code."""
    path = ROOT / _SPECIALISTS_REL / "lib" / "specialists.py"
    spec = importlib.util.spec_from_file_location("_cost_router_specialists", path)
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def _specialist_file(root: Path, entry: dict, runtime: str) -> Optional[str]:
    """The file that describes this specialist to the calling runtime: a skill for any of them, a helper agent only
    for a runtime that has it."""
    name = entry["id"]
    if not entry.get("subagent_type"):  # "~": a skill the owner installed on this machine only
        places = [f"{base}/skills/{name}/SKILL.md" for base in (".claude", ".agents", "~/.claude", "~/.agents")]
    elif runtime in _AGENT_FILES:
        places = [_AGENT_FILES[runtime].format(n) for n in (name, entry["subagent_type"])]
    else:
        places = []
    return next((rel for rel in places if (root / os.path.expanduser(rel)).is_file()), None)


def _helper(root: Path, runtime: str, name: Optional[str]) -> Optional[str]:
    """The name under which the calling runtime can start this helper, or None when this checkout has no file for it."""
    if not name or runtime not in _AGENT_FILES:
        return None
    if runtime == "claude_code" and name == "explore":
        name = "Explore"
    return name if (root / _AGENT_FILES[runtime].format(name)).is_file() else None


def _specialist(root: Path, goal: str, task_class: str, runtime: str,
                local: bool) -> Optional[dict[str, str]]:
    """{id, path, tier} of the matching specialist, with `agent` when it is a helper agent itself and `runs` when it
    runs what it works on, or None. `tier` is the lightest model its registry entry allows."""
    try:
        module = _specialists_module()
        # a checkout holds no compiled registry: without a path the selector compiles the shipped entries itself
        entries = module.load() if root.resolve() == ROOT else module.load(root / _SPECIALISTS_REL / "registry.json")
        files = {i: _specialist_file(root, e, runtime) for i, e in (entries or {}).items()}
        entries = {i: e for i, e in (entries or {}).items() if files[i]}
        if local:  # a hosted subagent or a skill that talks to the network is not local work
            entries = {i: e for i, e in entries.items()
                       if not e.get("subagent_type") and not (e.get("authority") or {}).get("network")}
        chosen = module.select(goal, task_class, entries) if entries else None
        if not chosen:
            return None
        path, agent = files[chosen["id"]], entries[chosen["id"]].get("subagent_type")
        if agent:  # the file that was found names the helper; Claude Code is addressed by its registry spelling
            agent = _helper(root, runtime, agent if runtime == "claude_code" else Path(path).stem)
        runs = bool((entries[chosen["id"]].get("authority") or {}).get("execute"))
        return {"id": chosen["id"], "path": path, "tier": (chosen.get("tier") or [None])[0],
                **({"agent": agent} if agent else {}), **({"runs": True} if runs else {})}
    except Exception:  # noqa: BLE001 - a specialist is optional; the route does not depend on it
        return None


def _available(registry: RouteRegistry, runtime: str) -> dict[str, bool]:
    """Which runtimes can be confirmed from here: the caller itself (its own subagents included) and the
    programs on PATH. The caller is identified by its principal, not by an environment variable that a
    server started by another client may have inherited."""
    out = {}
    for rid, rt in registry.runtimes.items():
        if rt.transport == "claude_subagent":
            out[rid] = runtime == "claude_code"
        else:
            out[rid] = rid == runtime or runtime_available(rt)
    return out


def _vault_agent(registry: RouteRegistry, policy: ClaudeModelPolicy, goal: str, risk: str, runtime: str, local: bool) -> tuple[dict[str, Any], Optional[str]]:
    """(summary of the AgentRouter decision, why it is blocked or None).

    The caller comes first: the rest of the answer tells it how to do the work, so another runtime is named only
    when the caller cannot do it (no web research, private work, no independent verifier for it)."""
    router, available = AgentRouter(registry, policy=policy), _available(registry, runtime)
    request = TaskRequest(goal=goal, risk=RiskLevel[risk.upper()],
                          privacy=PrivacyMode.LOCAL_ONLY if local else PrivacyMode.STANDARD)
    decision = None
    if runtime in _AGENT_FILES or runtime in _WITH_CATALOGUE:
        decision = router.route(dataclasses.replace(request, requested_runtime=runtime), available)
    if decision is None or decision.status.value == "BLOCKED":
        decision = router.route(request, available)
    primary, verifier = decision.primary, decision.verifier
    blocked = None
    if decision.status.value == "BLOCKED":
        blocked = "vault_router:" + ("no_independent_verifier" if primary else "no_eligible_route")
    summary = {
        "status": decision.status.value,
        "primary": primary.agent_id if primary else None,
        "runtime": primary.runtime_id if primary else None,
        "verifier": verifier.agent_id if verifier else None,
        "verifier_runtime": verifier.runtime_id if verifier else None,
        "warnings": list(decision.warnings),
    }
    return summary, blocked


# -- the answer ---------------------------------------------------------------

def _answer(runtime: str, **values: Any) -> dict[str, Any]:
    out: dict[str, Any] = {
        "schema": SCHEMA, "status": "error", "reason": None, "task_class": None, "risk": None, "tier": None,
        "claude_model": None, "native_model": None, "effort": None,
        "runtime": runtime, "run_in": None, "role": None, "agent": None,
        "verify": {"required": False, "role": None, "agent": None, "reason": None}, "skill": None, "vault_agent": None,
        "applied_rules": [], "policy_version": None, "policy_sha256": None,
    }
    out.update(values)
    return out


def tier_word(policy: ClaudeModelPolicy, alias: str) -> str:
    rank = policy.rank(alias)
    return "light" if rank <= 1 else "standard" if rank == 2 else "heavy"


def work_effort(task_class: str, effort: str, *, helper: bool, reviewer: bool) -> str:
    """The classifier's effort as the one who does the work gets it: a helper agent gets at most `high` for design,
    frontier and unclassified work, a reviewer never less than `high`."""
    if effort not in _EFFORT_ORDER:
        return effort
    rank, high = _EFFORT_ORDER.index(effort), _EFFORT_ORDER.index("high")
    if (helper and task_class in _MAIN_EFFORT_CLASSES and rank > high) or (reviewer and rank < high):
        return "high"
    return effort


def unified_route(goal: str, *, runtime: str = "unknown", local_only: bool = False, cloud_ok: bool = False,
                  repo_root: Optional[Path] = None) -> dict[str, Any]:
    """The routing advice for one goal; see the module docstring.

    `status`: "ok", "blocked" (no route satisfies the policy; `reason` says why and the other fields still
    describe the task) or "error" (no recommendation at all). `local_only=True` always excludes the cloud;
    without it only a recognised wording does, unless `cloud_ok` says that the owner typed #cloud: only a hook that saw
    the prompt may pass it. `claude_model` is the policy alias, which is
    what the Agent tool's `model` parameter takes. `risk` is the higher of the two detectors', and both
    routers get that same value, so neither can recommend less than the other's floor.
    """
    name = _clean_runtime(runtime)
    text, problem = _clean_goal(goal)
    if text is None:
        return _answer(name, reason=problem)
    root = Path(repo_root) if repo_root is not None else ROOT
    policy, identity, problem = _load_policy(root)
    if policy is None:
        return _answer(name, reason=problem)
    registry, registry_problem = _load_registry(root)
    try:
        given, security = "medium", False
        if registry is not None:
            profile = AgentRouter(registry, policy=policy).profile(TaskRequest(goal=text))
            given, security = profile.risk.name.lower(), profile.security
        decision = route(policy, text, risk=given)  # raises the risk itself, and records the words it matched
        risk = max(given, detect_risk(policy, text)[0], key=RISK_LEVELS.index)
    except Exception:  # noqa: BLE001 - a policy that parses but cannot route is an unusable policy
        return _answer(name, reason="policy_invalid", **identity)

    rules = list(decision.applied_rules)
    local = bool(local_only) or not cloud_ok and asks_for_local_only(text)
    if local:
        rules.append("privacy:local_only(argument)" if local_only else "privacy:local_only(goal)")

    vault_agent, blocked = None, registry_problem
    if registry is not None:
        try:
            # that router reads the privacy of a goal by itself; the class and the risk are already known here
            open_goal = (without_private_orders(text) or f"{decision.task_class} task") if cloud_ok and not local else text
            vault_agent, blocked = _vault_agent(registry, policy, open_goal, risk, name, local)
        except Exception:  # noqa: BLE001 - see _load_registry
            blocked = "agent_registry_invalid"

    # The words alone make "list the threats" a cheap look-up. When the agent router gives it to an agent for
    # judgements, model, role and helper are those of a reviewer too.
    chosen = registry.agents.get(vault_agent["primary"]) if vault_agent else None
    judged = decision.task_class in LOOK_UP_CLASSES and chosen is not None and chosen.min_quality >= QualityTier.HEAVY
    if judged:
        decision = route(policy, text, risk=given, role="reviewer")
        rules += [rule for rule in decision.applied_rules if rule not in rules]

    role = "reviewer" if judged else _ROLE_BY_CLASS.get(decision.task_class, "main")
    run_in = "subagent" if (judged or decision.subagent) and role != "main" else "main"
    if run_in == "main":  # the class subagent was withdrawn (risk floor): the main session does the work
        role = "main"
    elif name not in _AGENT_FILES and name not in _WITH_CATALOGUE:
        run_in = "main"  # a chat app, a local worker or a caller we do not know: no helper agents to count on
        rules.append("runtime:no_subagents")

    why = None
    if decision.verifier_model or RISK_LEVELS.index(risk) >= RISK_LEVELS.index("high"):
        why = f"risk:{risk}" if RISK_LEVELS.index(risk) >= RISK_LEVELS.index("high") else "security work"
        why += "; independent review in a fresh context"
    skill = _specialist(root, goal, decision.task_class, name, local)
    specialist_agent = skill.pop("agent", None) if skill else None
    runs = skill.pop("runs", False) if skill else False
    lightest = skill.pop("tier", None) if skill else None
    reviews = role == "reviewer"
    # A skill without a helper agent of its own is followed by the session itself, on a model that is at least the
    # lightest one of that skill. A review of a program keeps its reviewer, who only reads the skill: when the skill runs
    # what it works on, or when the goal names code, a change or security. A review of a text does not.
    program = runs or security or policy.intent.names_work(fold_text(text))
    if skill and not specialist_agent and role != "main" and not (reviews and program):
        role, run_in = "main", "main"
        rules.append("skill:main_session")
        if lightest in policy.models and lightest != "fable" and policy.rank(lightest) > policy.rank(decision.model):
            decision = dataclasses.replace(decision, model=lightest, model_id=policy.models[lightest].model_id,
                                           effort="medium" if decision.effort == "low" else decision.effort)
            rules.append(f"skill_floor:{lightest}")
    native = None
    if not local:
        native, note = native_model(root, name, decision.model)
        if note:
            rules.append(note)
    agent = None
    if run_in == "subagent" and not local:  # a hosted helper is not local work
        if specialist_agent:
            agent, skill = specialist_agent, None
        else:
            agent = _helper(root, name, _HELPER_BY_ROLE.get(role))
    verifier = _helper(root, name, _HELPER_BY_ROLE["reviewer"]) if why and not local else None
    effort = None if local else work_effort(decision.task_class, decision.effort,
                                            helper=run_in == "subagent", reviewer=reviews)
    return _answer(
        name, status="blocked" if blocked else "ok", reason=blocked,
        task_class=decision.task_class, risk=risk, tier=tier_word(policy, decision.model),
        claude_model=None if local else decision.model, native_model=native, effort=effort,
        run_in="local" if local else run_in, role=role, agent=agent,
        verify={"required": why is not None, "role": "reviewer" if why else None, "agent": verifier, "reason": why},
        skill=skill, vault_agent=vault_agent,
        applied_rules=rules, **identity)


# -- one line -----------------------------------------------------------------

def _token(value: Any, limit: int = 32) -> str:
    """A value reduced to a plain ASCII word: what a line of context may contain."""
    return re.sub(r"[^A-Za-z0-9._:@/+-]+", "_", str(value))[:limit] if value not in (None, "") else "-"


def render_line(d: Any) -> str:
    """One ASCII line (at most 200 characters) for any runtime's context. It never contains the goal."""
    d = d if isinstance(d, dict) else {}
    if d.get("status") not in ("ok", "blocked"):
        return f"vault-route: error ({_token(d.get('reason'))})"
    verify = d.get("verify") if isinstance(d.get("verify"), dict) else {}
    agent = d.get("vault_agent") if isinstance(d.get("vault_agent"), dict) else {}
    skill = d.get("skill") if isinstance(d.get("skill"), dict) else {}
    name = d.get("agent")
    named = isinstance(name, str) and 0 < len(name) <= MAX_NAME
    parts = [f"class={_token(d.get('task_class'), 16)}", f"risk={_token(d.get('risk'), 8)}",
             f"tier={_token(d.get('tier'), 8)}", f"run_in={_token(d.get('run_in'), 8)}",
             f"role={_token(name, MAX_NAME) if named else _token(d.get('role'), 8)}"]
    optional = []  # left out whole, the first one first, when the line would be too long
    model = d.get("native_model") or (d.get("claude_model") if str(d.get("runtime")).startswith("claude") else None)
    if model:  # another runtime without a catalogue has only the tier: "sonnet" is no model it could start
        effort = d.get("effort")  # Antigravity's model names carry the level themselves
        level = f" effort={_token(effort, 8)}" if effort and d.get("runtime") != "antigravity" else ""
        parts.append(f"model={_token(model)}{level}")
        optional.insert(0, parts[-1])
    parts.append(f"verify={'yes' if verify.get('required') else 'no'}")
    # Nothing in the goal spoke for a specialist: the router then takes the first one of the runtime, which is no advice.
    recognised = not any(str(w).startswith("unclassified_goal") for w in agent.get("warnings") or ())
    if d["status"] == "blocked":
        parts.append(f"BLOCKED({_token(d.get('reason'), 40)})")
    elif agent and recognised:
        # "@runtime": the work belongs to that other runtime, not to the caller whose model stands on the same line
        where = agent.get("runtime")
        where = f"@{_token(where)}" if where and where != d.get("runtime") else ""
        parts.append(f"vault={_token(agent.get('status'), 8)}:{_token(agent.get('primary'), 24)}{where}")
        optional.insert(0, parts[-1])
    if skill and len(str(skill.get("id"))) <= MAX_NAME:
        parts.append(f"skill={_token(skill.get('id'), MAX_NAME)}")
        optional.insert(0, parts[-1])
    while optional and len("vault-route: " + " ".join(parts)) > MAX_LINE:
        parts.remove(optional.pop(0))
    return ("vault-route: " + " ".join(parts))[:MAX_LINE]
