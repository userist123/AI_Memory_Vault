"""One routing answer for any AI runtime (Claude Code, Codex, Gemini CLI, Antigravity, chat apps, local workers).

`unified_route(goal, runtime=...)` joins what already exists, in process:
  - the task class, risk and model tier from `claude_model_router.route()` (04_CONFIG/claude_model_routing.json);
  - the runtime's own model name from 04_CONFIG/provider_native_catalogues.json;
  - the agent, runtime and verifier from `AgentRouter` (04_CONFIG/agent_router.json);
  - the specialist from the cost-router's compiled registry, when that registry exists.

It is advice: nothing is executed, dispatched, written or sent, and no model is called.

The goal is untrusted text. It is only matched against closed lists, never opened as a path, never
echoed, and a goal that cannot be used gives `status: "error"` with a reason instead of an exception.
A local-only request gets no cloud model, runtime or network specialist; when no local route satisfies
the policy the answer is `blocked`, never a cloud fallback. `local_only=True` is the guarantee. The same
request made in the goal's wording is recognised on a best-effort basis (English and Romanian), so a
caller that knows the work is private passes the argument.
"""
from __future__ import annotations

import functools
import hashlib
import importlib.util
import json
import re
import shutil
import unicodedata
from pathlib import Path
from typing import Any, Optional

from .agent_router import AgentRouter
from .claude_model_router import RISK_LEVELS, ClaudeModelPolicy, detect_risk, route
from .models import PrivacyMode, RiskLevel, TaskRequest
from .registry import RouteRegistry

SCHEMA = 1
ROOT = Path(__file__).resolve().parents[3]
MAX_GOAL_CHARS = 20_000  # longer text is refused, not cut: a cut could drop the word that raises the risk
MAX_LINE = 200

_SPECIALISTS_REL = Path(".claude", "skills", "cost-router")
_CATALOGUE_BY_RUNTIME = {"codex": "codex", "gemini": "gemini", "gemini_cli": "gemini", "antigravity": "gemini"}
_NO_SUBAGENTS = frozenset({"claude_desktop", "claude_chat", "chatgpt", "gemini_app"})
_ROLE_BY_CLASS = {"explore": "explorer", "summarize": "explorer", "implement": "worker", "review": "reviewer"}
_RUNTIME_RE = re.compile(r"[a-z0-9][a-z0-9_-]{0,39}")


# -- privacy ------------------------------------------------------------------
# Matched on lowercase text without diacritics. A sentence that could be read either way counts as
# local-only: a wrong "local" costs quality, a wrong "cloud" cannot be taken back.
_GAP = r"[^.;!?]{0,100}?"
_CLOUD = (r"(?:cloud\w*|internet\w*|online|exterior\w*|afara|in extern|"
          r"(?:external|third[\s-]party|remote)\s+(?:\w+\s+)?(?:api|service|server|provider|tool|model|ai|host|site|vendor)s?|"
          r"(?:api\w*|servici\w*|server\w*|furnizor\w*|site\w*|model\w*|instrument\w*)\s+extern\w*|third[\s-]parties)")
_HERE = (r"(?:machine|computer|pc|laptop|device|workstation|premises|network|"
         r"calculator\w*|laptop\w*|pc-?\w*|statie\w*|statia|masina|dispozitiv\w*|retea\w*)")
_SEND = (r"(?:send(?:ing)?|upload(?:ing)?|shar(?:e|ing)|us(?:e|ing)|call(?:ing)?|transmit(?:ting)?|"
         r"expos(?:e|ing)|post(?:ing)?|push(?:ing)?|sync(?:ing)?|"
         r"trimi\w*|incarc\w*|urc\w*|folos\w*|transmi\w*|public\w*|partaj\w*|expedi\w*|ajung\w*|plec\w*|plece|pleac\w*|ies\w*|iasa)")
_NOT = r"(?:not|never|nothing|no|don'?t|cannot|can'?t|mustn'?t|without|nu|nimic|niciodata|fara)"
# Handing data over, said as an order to whoever does the work: "do not send", not "it does not send".
_HAND_OVER = (r"\b(?:do not|don'?t|never|must not|mustn'?t|without|nu|fara sa)\s+(?:\w+\s+){0,2}?"
              r"(?:send(?:ing)?|upload(?:ing)?|shar(?:e|ing)|transmit(?:ting)?|post(?:ing)?|publish(?:ing)?|"
              r"trimi\w*|incarc\w*|urc\w*|transmi\w*|partaj\w*|impartas\w*|distribu\w*|public\w*|expedi\w*)\s+")
_LOCAL_MODEL = (r"(?:models?|llms?|ai|inference|ollama|machine|compute|hardware|processing|resources|tools|"
                r"runtime|worker|agent)")
_MODEL_LOCAL = r"(?:model\w*|llm\w*|ai|ollama|inferent\w*|procesar\w*|resurs\w*|unelt\w*|instrument\w*|agent\w*)"
_LOCAL_ONLY = re.compile("|".join((
    # also the flag itself, unless the text sets it to false
    r"(?<![a-z0-9])local(?:ly)?[\s_-]+only\b(?!\s*[=:]\s*[\"']?(?:false|0|no|off)\b)",
    r"\b(?:only|exclusively|solely|strictly)\s+local\b(?=\s*(?:$|[,.;:!?]))",
    # the work as a whole; running a program or its tests on this machine is ordinary development
    r"(?<!n't )(?<!not )\b(?:run|do|work|execute|perform)(?:\s+[\w'-]+){0,5}?"
    r"(?<!tests)(?<!test)(?<!suite)(?<!server)(?<!app)(?<!build)\s+locally\b",
    r"\b(?:only|just|exclusively|solely|nothing\s+but)\s+(?:(?:use|using|run|with|on|via|the|an?|my|our|any)\s+){0,4}"
    r"local\s+(?:\w+\s+)?" + _LOCAL_MODEL + r"\b",
    r"\b(?:use|using|with)\s+(?:(?:the|a|my|our)\s+)?local\s+(?:\w+\s+)?(?:model|llm|ai)\b",
    r"\bon[\s-]device[\s-]+only\b",
    r"\b(?:without|fara)\s+(?:\w+\s+){0,3}?(?:cloud|internet(?!\s+(?:connection|access|error)))\w*\b",
    r"\b(?:no|zero|fara)\s+(?:external|third[\s-]party|remote)\s+(?:api|service|server|provider|model)s?\b",
    r"\b" + _NOT + r"\s+(?:\w+\s+){0,2}?(?:go|reach|get)\s+(?:\w+\s+){0,2}?cloud\w*\b",
    r"\b(?:fa|faci|faceti)\s+(?:totul|tot|asta|aceasta|treaba)\s+local\b",
    r"\b(?:avoid|evit\w*)\s+(?:\w+\s+){0,2}?cloud\w*\b",
    r"\b" + _NOT + r"\s+(?:\w+\s+){0,2}?(?:want|allow\w*|vreau|vrem|vrea|doresc|dorim|accept\w*|permit\w*)\s+"
    r"(?:\w+\s+){0,3}?(?:cloud|internet)\w*\b",
    _HAND_OVER + r"(?:\S+\s+){0,6}?(?:anywhere|to\s+any(?:one|body)|with\s+any(?:one|body)|"
    r"nimic|nicaieri|niciunde|nimanui|cu\s+nimeni)\b",
    _HAND_OVER + r"(?:anything|any\s+(?:data|of\s+\w+)|it|this|them|(?:my|our|the|these|those)\s+(?:\w+\s+)?"
    r"(?:data|notes?|files?|documents?|texts?|contents?))(?=\s*(?:$|[,.;:!?]))",
    r"\bnothing\s+(?:should|may|must|can|shall|is\s+to)\s+(?:\w+\s+){0,2}?(?:leave|sent|uploaded|shared|transmitted)\b",
    r"\bnimic\s+(?:\w+\s+){0,4}?(?:plec\w*|plece|pleac\w*|iese|iasa|trimis\w*)\b",
    r"\b(?:only|just|doar|numai|strict|exclusiv)\s+(?:(?:use|using|with|via|on|cu|prin|pe|folosi\w*|foloseste)\s+){0,2}ollama\b",
    r"\bollama\s+(?:only|doar|numai|exclusiv)\b",
    r"\b(?:doar|numai|strict|exclusiv)\s+(?:\w+\s+){0,2}?" + _MODEL_LOCAL + r"\s+local(?:a|e|i|ele)?\b",
    r"\b(?:folos\w*|cu|prin)\s+(?:un\s+)?(?:model\w*|llm\w*)\s+local(?:e|ele)?\b",
    r"\b(?:proces\w*|prelucr\w*|ruleaza|rulati|executa|lucreaza|lucrati|rezuma|analizeaza|tradu)(?:\s+[\w'-]+){0,5}?"
    r"(?<!teste)(?<!testele)(?<!serverul)(?<!aplicatia)\s+local\b",
    r"\bonly\s+(?:run\s+|work\s+)?(?:locally|on[\s-]device)\b",
    r"\bstrictly\s+(?:local(?:ly)?|on[\s-]device)\b",
    r"\b(?:only|just)\s+on\s+(?:this|my|the|our)\s+(?:own\s+)?" + _HERE + r"\b",
    r"\b(?:process|handle|analy[sz]e|summari[sz]e|translate)\b" + _GAP + r"\blocally\b",
    r"\bair[\s-]?gapped\b",
    # "offline" as an instruction, not as a feature of the thing being built
    r"(?<!works )(?<!working )(?<!modul )(?<!mod )(?<!suport )\boffline\b"
    r"(?![\s-]+(?:mode|first|support|capab|cach|page|access|queue|storage|sync|version|app|map|editor|feature|banner|state))",
    r"\b(?:no|without|zero|fara|not in|not on|not to|nu in|nu pe|nu prin)\s+(?:the\s+|any\s+)?(?:cloud|internet(?!\s+(?:connection|access|error)))\b",
    r"\b" + _NOT + r"\b" + _GAP + r"\b" + _SEND + r"\b" + _GAP + r"\b" + _CLOUD + r"\b",
    r"\b" + _NOT + r"\b" + _GAP + r"\b(?:leav\w*|plec\w*|plece|pleac\w*|ies\w*|iasa|paras\w*)\b" + _GAP + r"\b" + _HERE + r"\b",
    # "tine" (keep), but not "tine cont" (take into account)
    r"\b(?:keep|stays?|remains?|pastr\w*|raman\w*|tine(?:ti|m)?(?!\s+(?:cont|seama)))\b" + _GAP
    + r"\b(?:local|locally|on[\s-]device|(?:on|pe)\s+(?:(?:this|my|the|our|acest\w*)\s+)?" + _HERE + r")\b",
    r"\blocal\s+(?:models?|llms?|ai)\s+only\b",
    r"\bon[\s-]prem(?:ises?)?\s+only\b",
    r"\b(?:doar|numai|strict|exclusiv)\s+(?:\w+\s+){0,2}?local\b",
    r"\b(?:doar|numai|strict|exclusiv)\s+pe\s+(?:acest\w*\s+)?" + _HERE + r"\b",
    r"\bfara\s+(?:api|servicii|servere)\s+extern\w*",
)))


def _fold(text: str) -> str:
    text = unicodedata.normalize("NFKD", text.lower())
    return " ".join("".join(c for c in text if not unicodedata.combining(c)).replace("\u2019", "'").split())


def asks_for_local_only(goal: str) -> bool:
    """True when the text itself says that the work must stay on this machine (English or Romanian).

    A list of wordings: False means "not recognised", never "the goal allows the cloud"."""
    return _LOCAL_ONLY.search(_fold(goal)) is not None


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
    name = runtime.strip().lower() if isinstance(runtime, str) else ""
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


def _native_model(root: Path, runtime: str, alias: str) -> tuple[Optional[str], Optional[str]]:
    """(model name of the calling runtime, None), or (None, rule) when its catalogue cannot be used."""
    family = _CATALOGUE_BY_RUNTIME.get(runtime)
    if family is None:
        return None, None
    try:
        path = root / "04_CONFIG" / "provider_native_catalogues.json"
        entry = json.loads(path.read_text(encoding="utf-8"))["runtimes"][family]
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


def _specialist(root: Path, goal: str, task_class: str, local: bool) -> Optional[dict[str, str]]:
    """{id, path} of the matching specialist, or None (also when the registry has not been compiled)."""
    try:
        module = _specialists_module()
        entries = module.load(root / _SPECIALISTS_REL / "registry.json")
        if entries and local:  # a hosted subagent or a skill that talks to the network is not local work
            entries = {i: e for i, e in entries.items()
                       if not e.get("subagent_type") and not (e.get("authority") or {}).get("network")}
        chosen = module.select(goal, task_class, entries) if entries else None
        if not chosen:
            return None
        names = [chosen["id"]] + ([chosen["subagent_type"]] if chosen.get("subagent_type") else [])
        for rel in ([f".claude/skills/{chosen['id']}/SKILL.md", f".agents/skills/{chosen['id']}/SKILL.md"]
                    + [f".claude/agents/{n}.md" for n in names]):
            if (root / rel).is_file():
                return {"id": chosen["id"], "path": rel}
    except Exception:  # noqa: BLE001 - a specialist is optional; the route does not depend on it
        pass
    return None


def _available(registry: RouteRegistry, runtime: str) -> dict[str, bool]:
    """Which runtimes can be confirmed from here: the caller itself (its own subagents included) and the
    programs on PATH. The caller is identified by its principal, not by an environment variable that a
    server started by another client may have inherited."""
    out = {}
    for rid, rt in registry.runtimes.items():
        if rt.transport == "claude_subagent":
            out[rid] = runtime == "claude_code"
        elif rt.transport == "command":
            out[rid] = rid == runtime or bool(rt.executable and shutil.which(rt.executable))
        else:
            out[rid] = False
    return out


def _vault_agent(registry: RouteRegistry, goal: str, risk: str, runtime: str, local: bool) -> tuple[dict[str, Any], Optional[str]]:
    """(summary of the AgentRouter decision, why it is blocked or None)."""
    decision = AgentRouter(registry).route(
        TaskRequest(goal=goal, risk=RiskLevel[risk.upper()],
                    privacy=PrivacyMode.LOCAL_ONLY if local else PrivacyMode.STANDARD),
        _available(registry, runtime))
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
        "claude_model": None, "native_model": None, "runtime": runtime, "run_in": None, "role": None,
        "verify": {"required": False, "role": None, "reason": None}, "skill": None, "vault_agent": None,
        "applied_rules": [], "policy_version": None, "policy_sha256": None,
    }
    out.update(values)
    return out


def _tier(policy: ClaudeModelPolicy, alias: str) -> str:
    rank = policy.rank(alias)
    return "light" if rank <= 1 else "standard" if rank == 2 else "heavy"


def unified_route(goal: str, *, runtime: str = "unknown", local_only: bool = False,
                  repo_root: Optional[Path] = None) -> dict[str, Any]:
    """The routing advice for one goal; see the module docstring.

    `status`: "ok", "blocked" (no route satisfies the policy; `reason` says why and the other fields still
    describe the task) or "error" (no recommendation at all). `local_only=True` always excludes the cloud;
    without it only a recognised wording does. `claude_model` is the policy alias, which is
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
        given = "medium"
        if registry is not None:
            given = AgentRouter(registry).normalize(TaskRequest(goal=text))["risk"].name.lower()
        decision = route(policy, text, risk=given)  # raises the risk itself, and records the words it matched
        risk = max(given, detect_risk(policy, text)[0], key=RISK_LEVELS.index)
    except Exception:  # noqa: BLE001 - a policy that parses but cannot route is an unusable policy
        return _answer(name, reason="policy_invalid", **identity)

    rules = list(decision.applied_rules)
    local = bool(local_only) or asks_for_local_only(text)
    if local:
        rules.append("privacy:local_only(argument)" if local_only else "privacy:local_only(goal)")

    role = _ROLE_BY_CLASS.get(decision.task_class, "main")
    run_in = "subagent" if decision.subagent and role != "main" else "main"
    if run_in == "main":  # the class subagent was withdrawn (risk floor): the main session does the work
        role = "main"
    elif name in _NO_SUBAGENTS:
        run_in = "main"
        rules.append("runtime:no_subagents")

    native = None
    if not local:
        native, note = _native_model(root, name, decision.model)
        if note:
            rules.append(note)

    vault_agent, blocked = None, registry_problem
    if registry is not None:
        try:
            vault_agent, blocked = _vault_agent(registry, text, risk, name, local)
        except Exception:  # noqa: BLE001 - see _load_registry
            blocked = "agent_registry_invalid"

    why = None
    if decision.verifier_model or RISK_LEVELS.index(risk) >= RISK_LEVELS.index("high"):
        why = f"risk:{risk}" if RISK_LEVELS.index(risk) >= RISK_LEVELS.index("high") else "security work"
        why += "; independent review in a fresh context"
    return _answer(
        name, status="blocked" if blocked else "ok", reason=blocked,
        task_class=decision.task_class, risk=risk, tier=_tier(policy, decision.model),
        claude_model=None if local else decision.model, native_model=native,
        run_in="local" if local else run_in, role=role,
        verify={"required": why is not None, "role": "reviewer" if why else None, "reason": why},
        skill=_specialist(root, text, decision.task_class, local), vault_agent=vault_agent,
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
    parts = [f"class={_token(d.get('task_class'), 16)}", f"risk={_token(d.get('risk'), 8)}",
             f"tier={_token(d.get('tier'), 8)}", f"run_in={_token(d.get('run_in'), 8)}", f"role={_token(d.get('role'), 8)}"]
    model = d.get("native_model") or d.get("claude_model")
    if model:
        parts.append(f"model={_token(model)}")
    parts.append(f"verify={'yes' if verify.get('required') else 'no'}")
    if d["status"] == "blocked":
        parts.append(f"BLOCKED({_token(d.get('reason'), 40)})")
    elif agent:
        # the agent may belong to another runtime than the caller, whose model name stands on the same line
        where = agent.get("runtime")
        where = f"@{_token(where)}" if where and where != d.get("runtime") else ""
        parts.append(f"vault={_token(agent.get('status'), 8)}:{_token(agent.get('primary'), 24)}{where}")
    if skill:
        parts.append(f"skill={_token(skill.get('id'), 40)}")
    return ("vault-route: " + " ".join(parts))[:MAX_LINE]
