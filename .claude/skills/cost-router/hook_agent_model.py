#!/usr/bin/env python3
"""PreToolUse hook (matcher "Agent|Task") for the cost-router skill.

Sets the model of every subagent spawn from the policy route of its brief (description + prompt):
  - the exact `fable-consultant` agent -> Fable 5.2, read-only and advisory only (requires an opus session);
  - the exact `fable-executor` agent -> Fable 5.2 only through _fable_executor_gate (rules.fable_executor, SKILL.md 4G);
  - every other Fable alias/model ID -> Opus (or capped to session tier), including unclassified briefs;
  - no model given             -> the route's model;
  - a model given              -> kept between the route's model and one tier above it (a one-notch
                                  escalation is allowed; a model cheaper than the route is raised);
  - risk detected in the brief -> never below the risk floor (Opus);
  - a reviewer/verifier subagent_type ("review"/"verif" in it) -> never below Opus;
  - a security/architecture subagent_type ("security"/"architect" in it, case-insensitive) -> never
    below Opus either (the same floor, also on a read-only agent; it keeps its own role, not "reviewer").
A brief that matches no task class and carries no risk is left alone (the subagent's own
frontmatter model applies, except `inherit` / Fable which are forced to Opus) unless that default is
above the session tier or UNKNOWN (a plugin `a:b` type, a type with no project/user agent file that
is not a built-in, an unreadable file or an unrecognised `model:`), which is capped to the session
tier with a note. An explicit model the policy does not recognise (alias, exact id, alias with a
`[..]` suffix, longest model_id prefix) is never passed through: on a risky/review brief the floor
applies, on a classified brief the route model, on an unclassified brief the session tier (with a note).
Route state (lib/route_state.py): every spawn sets state.delegated=true, which unlocks the main
session for hook_enforce_route.py. Inside a vault root PINNED at install time (~/.claude/skills/cost-router/config.json; a directory merely shaped like
the vault is not enough) a spawn for an implement/review/design/frontier
route first runs the Vault router in-hook (`python -I`, package path from the pinned root, never the project cwd; 5 s): ROUTED/PLANNED records the
receipt and allows; BLOCKED or an unavailable router denies (delegated is not set then). A receipt from
Bash (state.vault_routed, set by hook_enforce_route.py) also passes. "#direct" and
COST_ROUTER_ENFORCE=0 skip that gate (they do NOT disable the Fable guard). Outside the Vault it is never required.
The `vault-router: ...` / `subagent model x -> y` context line is emitted only with COST_ROUTER_VERBOSE_ROUTE=1 (denials always carry their reason). A read-only subagent type (an agent file whose frontmatter `tools` are all in the read-only allowlist: Read, Grep, Glob, LS, WebFetch, WebSearch, the vault-memory read tools; the project's Explore has Bash and is NOT read-only) is clamped in the explore class (haiku, cap one tier above) only for briefs with no risk rule and a class outside review/design/frontier (COST_ROUTER_READONLY_FLOOR=1 restores the old floor).
Fable consultant routing fails closed when its policy cannot be loaded, and malformed Agent hook payloads exit 2. The Agent hook is configured with onFailure=block; the installed copy shadows the project hook when registered as blocking and the project's release-pin seq is not higher than the installed one (equal or lower or no pin: the installed copy answers; higher: exit 2, stale install).
"""
from __future__ import annotations

import hashlib
import json
import os
import re
import sys
import time
import unicodedata
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent / "lib"))

RISK_PREFIXES = ("risk_detected", "risk_floor")
SPAWN_TOOLS = ("Agent", "Task")  # "Task" is the legacy name of the spawn tool
FABLE_CONSULTANT = "fable-consultant"
FABLE_EXECUTOR = "fable-executor"  # M11: gated (see _fable_executor_gate)
FABLE_AGENTS = (FABLE_CONSULTANT, FABLE_EXECUTOR)
HEAVY_CLASSES = ("implement", "design", "frontier")  # M12 condition (i): the owner prompt's route class, never the brief
REVIEWER_MARKS = ("review", "verif")  # vault-reviewer, code-review, verifier: never below Opus
OPUS_FLOOR_MARKS = ("security", "architect")  # security-engineer, software-architect: never below Opus


def _reviewer_type(stype: str) -> bool:
    """A reviewer/verifier by a segment of its name; "preview" is another word ("preview-builder")."""
    segments = re.split(r"[^a-z0-9]+", str(stype or "").lower())
    return any(m in s.removeprefix("preview").removesuffix("preview") for s in segments for m in REVIEWER_MARKS)


def _opus_floor_type(stype: str) -> bool:
    """A subagent type that must never run below Opus: reviewer/verifier, security or architecture."""
    s = str(stype or "").lower()
    return _reviewer_type(s) or any(m in s for m in OPUS_FLOOR_MARKS)
# vault-worker, implementer: routed as implement; on risky code the floor moves to the mandatory
# Opus reviewer (policy rules.implementer_risk_floor), so the worker stays on Sonnet.
WORKER_MARKS = ("worker", "implement")
VAULT_ROUTER_REASON = ("cost-router: run the Vault router first: python -m routing.route_cli route --goal \"<task>\""
                       " (PYTHONPATH=03_IMPLEMENTATION/packages), show the owner agent/model/cost, then dispatch.")
RISKS = ("medium", "high", "critical")
RECEIPT_RISK = ".routed_risk"  # next to the session's receipts: {task class: risk the router judged}


def _cached_receipt(route_state, sid, task_class, risk: str) -> bool:
    """The Vault router already ran for this task class in this session, for work at least as risky as this spawn. A
    receipt that says nothing about risk (a router run in Bash) stands for ordinary work."""
    try:
        if not route_state.class_routed(sid, task_class):
            return False
        judged = route_state._read_json(route_state._session_json(sid, RECEIPT_RISK), {}).get(task_class)
        return RISKS.index(risk) <= (RISKS.index(judged) if judged in RISKS else 0)
    except AttributeError:  # an older lib copy
        return False


def _add_receipt(route_state, sid, task_class, risk: str) -> None:
    with route_state.state_lock(sid):
        route_state.add_routed_class(sid, task_class)
        path = route_state._session_json(sid, RECEIPT_RISK)
        judged = route_state._read_json(path, {})
        if RISKS.index(risk) > (RISKS.index(judged[task_class]) if judged.get(task_class) in RISKS else -1):
            route_state._write_json(path, {**judged, task_class: risk})


ROUTER_TIMEOUT = 5
ADVICE_TIMEOUT = 1.5  # each of at most two more questions: Claude Code gives the whole hook 10 seconds
_ROUTER_NOTE = ""  # one context line set by gate_and_mark when the in-hook Vault router allowed the spawn
_VERIFIER_NOTE = ""  # one context line, always shown: the router wants an independent verifier for this work
_SPAWN: dict = {}  # what the brief of this spawn says: text_class and risk; empty when it could not be classified


LOCAL_ONLY_REASON = ("cost-router: the owner wants this work to stay on this machine, and every agent started here runs"
                     " on a cloud model. Use a model on this machine (lib/local_llm.py) without opening the private files"
                     " here, or ask the owner; if that is a misreading, the owner writes #cloud as the first word of a prompt")
MARKED_LOCAL_REASON = ("cost-router: #local in this call keeps its content on this machine, and every agent started here runs"
                       " on a cloud model. Use a model on this machine (lib/local_llm.py) without opening the private files"
                       " here, or ask the owner")


def _owner_keeps_it_here(route_state, state) -> bool:
    """The owner's own prompt says so (hook_prompt_route.py). "#direct" lifts the delegation rules, not this wish."""
    return bool(state and state.get("local_only") is True and not route_state.enforcement_disabled())


def _marked_local(route_state, tool_input: dict) -> bool:
    """A text of this call carries the mark #local; of a workflow script, a string in it. Nothing that the owner asked
    for lifts it, #direct and #cloud included, and it counts in every project."""
    from privacy_signals import marked_local  # noqa: E402
    from route import texts  # noqa: E402
    if route_state.enforcement_disabled():
        return False
    strings = (m[m.lastgroup].replace("\\n", "\n") for m in re.finditer(_SCRIPT_TOKEN, _script_text(tool_input), re.S) if m.lastgroup)
    given = {key: value for key, value in tool_input.items() if key != "script"}
    return any(map(marked_local, strings)) or any(map(marked_local, texts(given)))


def _brief_keeps_it_here(tool_input: dict, state: dict):
    """The words of the brief or its label say so; None when they cannot be read (an older lib copy). While the owner's
    #cloud holds they do not count: the owner has already judged them."""
    try:
        from route import asks_for_local_only  # noqa: E402
        return state.get("cloud_ok") is not True and asks_for_local_only(_brief(tool_input))
    except Exception:
        return None


def _goal_without_privacy_words(goal: str) -> str:
    """The router reads the goal by itself and knows nothing of #cloud, so the sentences the owner has overruled stay
    out. The risk that this hook read in the whole brief goes to the router as an option."""
    from privacy_signals import without_private_orders  # noqa: E402
    return without_private_orders(goal) or f"{_SPAWN.get('text_class', 'unclassified')} task"


def _goal(tool_input: dict) -> str:
    """The whole brief for the router: "local only" or a risky step counts wherever it stands, so nothing is cut."""
    return str(tool_input.get("prompt") or tool_input.get("description") or "").strip() or "<unnamed subagent task>"


# {kind of work the brief names: (registered subagent for it, other registered subagents the router accepts for it)}
_ROUTER_JOBS = {"review": ("vault-reviewer", ()), "design": ("vault-reviewer", ()), "frontier": ("vault-reviewer", ()),
                "explore": ("Explore", ("vault-worker", "vault-reviewer")),
                "summarize": ("Explore", ("vault-worker", "vault-reviewer")),
                "implement": ("vault-worker", ()), "unclassified": ("vault-worker", ("vault-reviewer",))}


def _router_subagent(stype: str, no_look_up: bool = False) -> str:
    """The Claude Code subagent the router is asked to judge: the requested one, or the registered one for this kind
    of work when the registry does not list the type or rates it for other work (the router rates vault-worker as a
    Sonnet agent, while this hook runs a reviewing worker on Opus). Asked without a candidate, the router may prefer
    another installed program, which says nothing about whether this spawn is allowed."""
    asked = {"vault-worker": "vault-worker", "vault-reviewer": "vault-reviewer", "explore": "Explore"}.get(stype)
    usual, others = _ROUTER_JOBS.get(_SPAWN.get("text_class"), _ROUTER_JOBS["unclassified"])
    if asked is None and _reviewer_type(stype):
        asked = "vault-reviewer"
    name = asked if asked in others else usual
    if no_look_up and "Explore" in (asked, name):
        return "Explore"  # it only bears the name of a look-up: put as Explore's own work, which the router refuses
    # The router takes Explore up to medium risk. "Where is the password checked" is a look-up all the same, and the
    # risk floor of this hook runs it on Opus.
    return "vault-worker" if name == "Explore" and _SPAWN.get("risk") == "high" else name


# The patterns below read folded text, one part of a sentence at a time. What none of them knows counts as an order.
_POLITE = (r"\W*(?:(?:please|pls|te rog|va rog|rog|hi|hello|hey|salut|buna|ok|now|just|also|first|next|finally|acum|doar|intai|mai"
           r"|apoi|sa|(?:can|could|would|will) you|you should|(?:i|we) (?:want|need|would like)(?: you)? to|i'd like(?: you)? to"
           r"|poti sa|(?:vreau|trebuie|am nevoie|as (?:vrea|dori)) sa)\b\W*)*")
_QUESTION = (  # "when you are done, ..." and "cand poti ..." open an order, "how about" and "where possible" too
    r"(?:(?:in|from|by|for|under|din) (?:\S+ )?)?(?:where(?! (?:possible|needed|necessary|appropriate|applicable)\b)"
    r"|what(?! about\b)|which|who|how(?! about\b)|why"
    r"|when (?:do|does|did|is|are|was|were|will|should|can|has|have)"
    r"|(?:(?:de|din|in|pe|cu) )?(?:unde(?! (?:se poate|e posibil|e cazul)\b)|ce(?![ -]ar fi\b)|care|cine|cate|cati)"
    r"|(?:cand (?:se|s-a|s-au|e|este|sunt|a|au|ruleaza|porneste|incepe)"
    r"|cum (?:se|s-a|e|este|sunt|a|au|ar|pot|poti|putem|merge|functioneaza|arata))(?: \w+)?"
    r"(?!.*\b(?:fa|sterge|stergeti|roteste|rotiti|publica|lanseaza|ruleaza|goleste)\b))\b")
_A_FILE = r"(?= (?:(?:up|the|file|script|si|fisierul|scriptul) )*(?:\S*\w[./_]\S|(?:\w+ )?(?:file|script)\b|fisierul\b|scriptul\b))"
_READS = (
    r"(?:read|show|list|quote|explain|describe|summari[sz]e|find|locate|search|grep|look (?:at|for|up|in|through)|inspect|cat|view"
    r"|see(?! (?:to|that)\b)|know|understand|point me|(?:tell|give) (?:me|us)|get me|return|raport\w*|report|count|compar\w*"
    r"|(?:is|are) there|do we have|exista|avem(?! de\b)"
    rf"|open{_A_FILE}|deschi(?:de|zi|deti){_A_FILE}|citest?[ei]\w*|citi(?:ti)?|arat\w*|spui|(?:spune|zi|da)(?:ti)?-(?:mi|ne)|explic\w*"
    r"|descri\w*|vezi(?! sa\b)|vad|listeaz\w*|listezi|caut\w*|gas\w*|enumer\w*|insir\w*|rezum\w*|uita-te|stiu|stim|inteleg)\b"
    r"(?! (?:un|o|a|another|inca un) (?:deploy|release|rollback)(?: (?:in|on|to|now|acum|pe)\b|$))")
_FORBIDS = r"(?:do not|don't|dont|never|nu|fara|without)\b(?! (?:forget|hesitate|mind|matter|wait|uita|uitati|ezita|conteaza)\b)"
# An order about what another part names ("open deploy.sh and run it"): the risk of the whole brief is its own.
_ACTS_ON_IT = (r"(?!(?:put|keep|group|sort|order|note)\b|(?:pune|lasa|noteaza)-)(?:\w+ (?:it|them|that|those|these)\b|\w+-(?:l|o|le|i)\b"
               r"|(?:run|execute)(?! (?:an? |the )?(?:grep|rg|find|ls|git (?:log|grep|show|diff|status))\b)|start(?! (?:with|from|at|by)\b)"
               r"|launch|trigger|proceed|continue|go ahead|ruleaza|rulati|executa|porneste(?! de la\b)|lanseaza|continua)\b")
# "who can create, edit or delete a project" is one question, "where is the key and rotate it" is a question and an order.
_ONE_LIST = (r"(\b(?:(?:do|does|did|can|could|would|should|may|might|will)(?! you\b)(?: [^\s,]+){1,3}|(?:poate|pot|putem)(?: [^\s,]+){1,3}"
             r"|(?:we|they|who|cine) [^\s,]+))((?:, \w+){0,6}),? (?:and|or|si|sau) (?!\w+(?: (?:it|them)\b|-(?:l|o|le|i)\b))")
_PART_END = (r"[.,:;!?](?=\s|$)|\n"
             r"|\b(?:and|then|but|afterwards|after (?:that|this)|si|apoi|dar|iar|dupa (?:aia|aceea|asta|care))\b(?!-)")
# Romanian orders that stand behind a question or a look-up without a stop: "unde sunt cheile roteste-le".
_SAID_LATE = r"\bfa(?:ceti)? (?:un )?(?:deploy|release|rollback)\b|\b(?:sterge|roteste|publica|lanseaza|ruleaza)-(?:l|o|le|i)\b"


def _orders(mod, tool_input: dict) -> list:
    """The parts of a brief that neither read, ask nor forbid."""
    def parts(text):
        text = re.sub(_ONE_LIST, lambda m: m[1] + m[2].replace(",", " ") + " ", mod.fold_text(text))
        return [part for part in re.split(_PART_END, text) if part.strip()]

    prompt = parts(str(tool_input.get("prompt") or ""))
    # A label says what the work is about ("Deploy steps"); it is the order only where the prompt asks for nothing.
    asked = any(re.match(f"{_POLITE}(?:{_QUESTION}|{_READS})", part) for part in prompt)
    return [part for part in (prompt if asked else parts(_brief(tool_input)))
            if re.search(_SAID_LATE, part) or not re.match(rf"{_POLITE}(?:{_QUESTION}|{_READS}|{_FORBIDS})", part)
            and not (len(part.split()) == 1 and re.search(r"\w[./_]", part))]  # the next file of a list


def _acts_on_it(orders) -> bool:
    return any(re.match(_POLITE + _ACTS_ON_IT, part) for part in orders)


def _orders_a_live_step(policy, mod, d, tool_input: dict) -> bool:
    """A brief of no known class, or one that sounds like a look-up, that orders a critical step or a live operation
    (deploy, delete, rotate). Decided on the verb that is ordered: to read, list or ask about one is a look-up."""
    if d.task_class not in ("unclassified", "explore", "summarize"):
        return False
    if d.task_class == "unclassified" and _risk_label(d) == "critical":
        return True

    def risk(text):
        return mod.route(policy, text.replace("_", " "), for_subagent=True, role="implementer")  # delete_user deletes

    if not _risk_label(risk(_brief(tool_input))):
        return False
    orders = _orders(mod, tool_input)
    if _acts_on_it(orders):
        return True
    as_worker = risk(". ".join(orders))
    return bool(_risk_label(as_worker)) and not _deferred(as_worker)


# Weaknesses the router's list has no word for, and secrets that lie open.
_WEAK_TOO = (r"weakness\w*|slabiciun\w*|leak(?:s|ed|ing)?|scurger\w*|hard-?coded|hardcodat\w*"
             r"|exposed (?:\w+ )?(?:secret|credential|password|key|token)s?")
_OPEN_SECRETS = (r"\b(?:find|grep|caut\w*|gas\w*|(?:search|look|scan|caut\w*)(?: [^\s,]+){0,5}? (?:for|dupa))"
                 r"(?: (?:any|all|the|plain|plaintext|open|valid|real|toate|orice|eventuale)){0,3}"
                 r" (?:secrets|passwords|credentials|api keys|tokens|secrete|parole|credentiale|chei api)"
                 r"(?= *$| (?:in|inside|from|left|that|committed|stored|written|din|scrise|salvate|lasate|ramase)\b)")
_CODE_THING = r"(?:class|enum|type|table|function|module|field|column|page|clasa|tabela|tabelul|functia|modulul|campul|coloana|pagina)"
_THING = (r"(?:scanner|table|template|report|page|docs?|documentation|class|enum|type|model|module|function|field|column|file|folder"
          r"|test|checker|parser|handler|endpoint|api|id|count|label|form|screen|dashboard|schema|config|registry|database|db|feed|badge"
          r"|policy|section|script|tabel|sablon|raport|pagin|clas|modul|functi|camp|coloan|fisier|scaner|registr|sectiun|documentati)")
_PLACE = r"\b(?:where|which|who|unde|care|cine|in ce|ce (?:fisier|modul|test|script|clas|functi|pagin|tabel)\w*)\b"
_KEPT_THERE = (r"\b(?:document|defin|declar|show|display|stor|sav|log(?:s|ged|ging)?\b|report|record|track|handl|render|configur|test|cover"
               r"|pars|import|publish|print|load|check|hash|mask|count|sen[dt]|keep|kept|process|afis|salv|stoc|scri[ue]|raport|inregistr"
               r"|trat|acoper|public|tin|pastr|incarc|numar|trimi)")
_HAS = r"\b(?:has|have|had|with|contains?|containing|got|au|avem|aveti|exista|contin|contine|cu)(?: \w+){0,2} $"


def _looks_for_weaknesses(root, tool_input: dict) -> bool:
    """The brief looks for security problems. The words are the router's own list, from the pinned root, and a few more.
    A question about the place of a thing that is named after one ("where is the vulnerabilities table") does not."""
    from privacy_signals import fold  # noqa: E402
    try:
        words = json.loads((root / "04_CONFIG" / "agent_router.json").read_text(encoding="utf-8"))["signals"]["weaknesses"]
        listed = [re.escape(fold(w)).replace(r"\*", r"\w*").replace(r"\ ", r"[\s_-]+") for w in words]
    except (OSError, ValueError, KeyError, TypeError):
        listed = []  # an older registry; a broken one is refused by the router itself
    weakness = re.compile(rf"\b(?:{'|'.join([*listed, _WEAK_TOO])})\b")
    for part in re.split(r"[.,:;!?](?=\s)|\n", "\n".join(map(fold, _brief(tool_input).splitlines()))):
        if re.search(_OPEN_SECRETS, part):
            return True
        for m in weakness.finditer(part):
            before, after = part[max(0, m.start() - 120):m.start()], part[m.end():m.end() + 40]
            place = re.search(_PLACE, before)
            opened = place or re.match(r"\W*(?:find|open|read|locate|caut|gas|deschid|citest)", before)
            named = (re.match(rf"(?: (?:password|secret|credential|key|token)s?)?[ _-](?:{_THING}|list)s?\b"
                              r"(?! (?:them|it|each|every|all|the)\b)", after)
                     or re.search(rf"\b{_CODE_THING} $", before)
                     or opened and re.search(rf"\b(?:{_THING}{'|list' if place else ''})\w* (?:about|on|of|de|despre|privind)"
                                             r" (?:the )?$", before))
            kept = place and not re.search(_HAS, before) and (
                re.search(_KEPT_THERE, before[place.end():])
                or re.match(rf"(?: (?!(?:in|on|of|from|with|din|la)\b)\w+)? {_KEPT_THERE}", after))
            if not named and not kept:
                return True
    return False


def _note_spawn(d, live_order: bool = False, orders=()) -> None:
    """Keep what the brief says for gate_and_mark(); a role may have changed the class the decision carries."""
    text_class = d.task_class
    for rule in d.applied_rules:
        m = re.match(r"role:\w+\((\w+)->", rule)
        text_class = m.group(1) if m else text_class
    _SPAWN.update(text_class=text_class, risk=_risk_label(d) or "medium", live_order=live_order, orders=orders)


def _run_vault_router(route_state, data: dict, goal: str, options=(), timeout=ROUTER_TIMEOUT):
    """Run `routing.route_cli route` in-hook. Returns (decision dict, None) or (None, short cause); never raises."""
    # Only a vault root PINNED at install time (~/.claude/skills/cost-router/config.json) ever runs code: the project
    # directory is untrusted input (a cloned repo can be shaped like the vault).
    try:
        root = route_state.pinned_vault_root(data)
        if root is None:
            return None, "project is not a pinned vault root"
        from vault_router import run_router  # noqa: E402
        return run_router(root, goal, options, timeout)
    except Exception as exc:
        return None, type(exc).__name__


def _router_kind(dec) -> dict:
    kind = dec.get("classification") if isinstance(dec, dict) else None
    return kind if isinstance(kind, dict) else {}


def _only_the_router_saw_the_order(route_state, data: dict, dec: dict) -> bool:
    """The router knows words of danger that this hook does not ("what about deleting the old users"). Where it read a
    risk this hook did not, a brief for Explore may still ask about that, but not order it."""
    seen, orders = _router_kind(dec).get("risk"), _SPAWN.get("orders") or ()
    if _SPAWN.get("text_class") not in ("unclassified", "explore", "summarize"):
        return False
    if seen == "critical":
        return True
    if seen != "high" or _SPAWN.get("risk") != "medium" or not orders:
        return False
    if _acts_on_it(orders):
        return True
    answer, _ = _run_vault_router(route_state, data, ". ".join(orders), ["--subagent=vault-worker", "--host=claude_code"],
                                  ADVICE_TIMEOUT)
    return _router_kind(answer).get("risk") not in ("low", "medium")


def _accepted_instead(route_state, data: dict, goal: str, options, dec: dict, stype: str, weaknesses: bool = False):
    """After a refusal: (the registered subagent the router does accept for this work, that decision) or (None, None)."""
    refused = options[0].partition("=")[2]
    kind = _router_kind(dec)
    judgement = weaknesses or "security" in (kind.get("capabilities") or ()) or kind.get("task_class") in ("review", "design", "frontier")
    other = "vault-reviewer" if judgement or refused == "vault-worker" else "vault-worker"
    if other in (refused, stype) or "--local-only" in options:  # private work: every Claude agent is refused
        return None, None
    answer, _ = _run_vault_router(route_state, data, goal, [f"--subagent={other}", *options[1:]], ADVICE_TIMEOUT)
    contract = answer.get("execution_contract") if answer and answer.get("status") in ("ROUTED", "PLANNED") else None
    return (other, answer) if isinstance(contract, dict) and contract.get("subagent_type") == other else (None, None)


def _blocked_reason(dec: dict, instead=None) -> str:
    detail = None
    for key in ("rejected", "warnings", "reason"):  # never the fixed policy_gates list
        val = dec.get(key)
        if val:
            detail = val
            break
    if isinstance(detail, (list, tuple)):
        parts = []
        for item in detail:
            if isinstance(item, dict):
                item = " ".join(str(item[k]) for k in ("name", "id", "agent_id", "reason") if item.get(k)) or json.dumps(item, default=str)
            # the real router repeats one rejection per runtime: keep each once; the runtimes nobody asked for say nothing
            if str(item) not in parts and not str(item).endswith(":not_requested"):
                parts.append(str(item))
        warnings = dec.get("warnings") if detail is not dec.get("warnings") else None
        if isinstance(warnings, (list, tuple)):  # keep the availability warning next to the rejections
            parts.extend(str(w) for w in warnings if str(w) not in parts)
        detail = "; ".join(parts)
    elif detail is not None and not isinstance(detail, str):
        detail = json.dumps(detail, ensure_ascii=False, default=str)
    detail = " ".join((detail or "no detail").split())[:160]
    way_out = f"spawn {instead} for it, " if instead else ""
    return f"cost-router: Vault router BLOCKED this dispatch ({detail}); {way_out}do the work directly or change the task"


def _is_current(route_state, sid, epoch) -> bool:
    """False when the owner sent a new prompt while the router was running: its state is not this spawn's to write."""
    now = route_state.load(sid)
    return now is not None and now.get("epoch") == epoch


def _mark(route_state, sid, epoch, name: str) -> None:
    with route_state.state_lock(sid):
        if _is_current(route_state, sid, epoch):
            route_state.mark(sid, name)


def _save_route(route_state, sid, epoch, vault_route: dict) -> None:
    """Load again and change one key: the state read before the router ran may be seconds old by now."""
    with route_state.state_lock(sid):
        if _is_current(route_state, sid, epoch):
            route_state.save(sid, {**route_state.load(sid), "vault_route": vault_route})


def gate_and_mark(data: dict):
    """Return a deny reason for the Vault-router gate, else mark the session delegated and return None.

    Where the gate would deny, the Vault router runs first, in-hook: ROUTED/PLANNED records the receipt and
    allows; BLOCKED or an unavailable router denies (and unlocks the capped direct-work allowance)."""
    global _ROUTER_NOTE, _VERIFIER_NOTE
    _ROUTER_NOTE = _VERIFIER_NOTE = ""
    unanswered = False  # the router has to say yes and has not done so yet: an error then denies
    try:
        import route_state  # noqa: E402
        sid = data.get("session_id")
        state = route_state.load(sid)
        tool_input = data.get("tool_input") if isinstance(data.get("tool_input"), dict) else {}
        if _owner_keeps_it_here(route_state, state):
            return LOCAL_ONLY_REASON
        if _marked_local(route_state, tool_input):
            return MARKED_LOCAL_REASON
        if state is None:
            return None
        epoch, task_class = state.get("epoch"), state.get("task_class")
        risk = _SPAWN.get("risk", "critical")  # a spawn nobody could classify never rides on an earlier receipt
        gated = (not route_state.enforcement_disabled() and not state.get("direct")
                 and task_class in route_state.VAULT_GATED_CLASSES and route_state.in_vault(data))
        unanswered = gated
        asked = str(tool_input.get("subagent_type") or "").strip().lower()
        private = gated and _brief_keeps_it_here(tool_input, state)
        weaknesses = gated and _looks_for_weaknesses(route_state.pinned_vault_root(data), tool_input)
        no_look_up = weaknesses or gated and _SPAWN.get("live_order", True)
        # No earlier answer covers private work, nor a brief for Explore that is no look-up.
        if gated and (private is not False or no_look_up and asked == "explore"
                      or not state.get("vault_routed") and not _cached_receipt(route_state, sid, task_class, risk)):
            options = [f"--subagent={_router_subagent(asked, no_look_up)}", "--host=claude_code",
                       *(["--local-only"] if private else [])]
            if _SPAWN.get("risk") in ("high", "critical"):
                options.append(f"--risk={risk}")  # as this hook read it, description included
            goal = _goal(tool_input)
            if state.get("cloud_ok") is True and private is False:
                goal = _goal_without_privacy_words(goal)
            dec, cause = _run_vault_router(route_state, data, goal, options)
            status, instead = dec.get("status") if dec else None, None
            if status == "BLOCKED":
                instead, answer = _accepted_instead(route_state, data, goal, options, dec, asked, weaknesses)
                if (instead == "vault-worker" and options[0] == "--subagent=Explore" and not no_look_up
                        and _router_kind(dec).get("risk") in ("low", "medium", "high")
                        and not _only_the_router_saw_the_order(route_state, data, dec)):
                    # a look-up that sounds riskier to the router ("who calls delete_user"), or is one by its label only
                    dec, status = answer, answer["status"]
            elif status and asked == "explore" and _only_the_router_saw_the_order(route_state, data, dec):
                dec, status, instead = {"reason": "the brief orders a risky step, it is no look-up"}, "BLOCKED", "vault-worker"
            if status in ("ROUTED", "PLANNED"):
                contract = dec.get("execution_contract")
                contract = contract if isinstance(contract, dict) else {}
                stype = contract.get("subagent_type")
                via = contract.get("execute_via")
                unanswered = via != "claude_code_agent_tool"
                verifier = dec.get("verifier") if isinstance(dec.get("verifier"), dict) else {}
                verifier = contract.get("verifier_subagent_type") or verifier.get("runtime_id")
                verifier = "".join(c for c in str(verifier or "") if c.isprintable())[:60] or None
                _save_route(route_state, sid, epoch, {"status": status, "execute_via": via, "subagent_type": stype,
                                                      "verifier": verifier, "ts": int(time.time())})
                if via != "claude_code_agent_tool":
                    # no receipt: this route is not a Claude subagent
                    _mark(route_state, sid, epoch, "delegation_denied")
                    primary = dec.get("primary")
                    runtime = primary.get("runtime_id") if isinstance(primary, dict) else None
                    target = f"{via or 'another runtime'}/{runtime or stype or 'n/a'}"
                    return (f"cost-router: Vault router routed this task to {target} instead of a Claude subagent;"
                            " dispatch it with python -m routing.route_cli dispatch --goal \"...\" --execute,"
                            " or do the work directly")
                _add_receipt(route_state, sid, task_class, risk)
                _ROUTER_NOTE = f"vault-router: {status} -> {stype or 'n/a'}"[:120]
                if verifier and not _reviewer_type(asked):  # a review is the verification
                    _VERIFIER_NOTE = f"cost-router: independent verifier required: {verifier}"
            else:
                # never close both paths: tell hook_enforce_route.py direct work is now allowed (capped)
                _mark(route_state, sid, epoch, "delegation_denied")
                if status == "BLOCKED":
                    return _blocked_reason(dec, instead)
                return f"{VAULT_ROUTER_REASON} (in-hook router unavailable: {cause or 'status ' + str(status)[:40]})"
        unanswered = False
        if not state.get("delegated"):
            _mark(route_state, sid, epoch, "delegated")  # a marker file: no counter write can clear it
    except Exception as exc:
        return f"{VAULT_ROUTER_REASON} (the gate failed: {type(exc).__name__})" if unanswered else None
    return None


def _resolve_model(policy, value):
    """Policy alias of a model string, or None when unrecognised: exact alias or model_id, an alias with a `[..]`
    suffix (`opus[1m]`), else the LONGEST model_id prefix followed by "-" or "[" (the lib/transcript_usage.py
    matcher). The policy's `historical_models` count as their family's tier, an earlier Fable excepted. Family words
    inside other ids (`claude-opus-4-1`, `gpt-5`) are NOT guessed."""
    v = str(value).strip().lower()
    if not v:
        return None
    if v in policy.models:
        return v
    m = re.fullmatch(r"([a-z]+)\[[a-z0-9]+\]", v)
    if m and m.group(1) in policy.models:
        return m.group(1)
    ids = {str(mid).lower(): _earlier_tier(policy, entry[0])
           for mid, entry in (getattr(policy, "historical_models", None) or {}).items()}
    ids.update({str(spec.model_id).lower(): alias for alias, spec in policy.models.items()})
    hit, best = None, 0
    for mid, alias in ids.items():
        if len(mid) > best and v.startswith(mid) and (len(v) == len(mid) or v[len(mid)] in "-["):
            hit, best = alias, len(mid)
    return hit


def _earlier_tier(policy, alias):
    """Tier of a historical alias by its family ("opus" or "opus_5_5"); None for Fable, which is never recognised."""
    family = re.match(r"[a-z]*", str(alias).lower()).group(0)
    return family if family in policy.models and family != "fable" else None


def _alias(policy, value):
    """None when no model was given (key absent / null); "unknown" for any other unrecognised value ("" included)."""
    if value is None:
        return None
    return _resolve_model(policy, value) or "unknown"


def _model_label(value) -> str:
    return repr(" ".join(str(value).split())[:40])


def _requests_fable(value) -> bool:
    """Recognize first-party aliases and provider-prefixed Fable model IDs."""
    return "fable" in str(value or "").strip().lower()


def _is_inherit(value) -> bool:
    return str(value or "").strip().lower() == "inherit"


def _session_is_fable(data: dict) -> bool:
    """Read-only (no state written, so COST_ROUTER_OFF stays inert): does the session run Fable? Payload model, then
    the transcript's last assistant model, then the stored session model, then ANTHROPIC_MODEL."""
    try:
        import route_state  # noqa: E402
        found = data.get("model") if isinstance(data.get("model"), str) else None
        if not (found and found.strip()):
            found = None
            path = data.get("transcript_path")
            if path:
                try:
                    from transcript_usage import last_assistant_model  # noqa: E402
                    found = last_assistant_model(path)
                except Exception:
                    found = None
            found = found or route_state.session_model(data.get("session_id")) or os.environ.get("ANTHROPIC_MODEL")
        return _requests_fable(found)
    except Exception:
        return False


def _pin_seq(skill_dir: Path):
    """seq of the release pin inside a skill directory, or None (absent, unreadable or invalid)."""
    try:
        import release_pin  # noqa: E402  (lib/ is on sys.path)
        return release_pin.load_pin(skill_dir / release_pin.PIN_NAME)["seq"]
    except Exception:
        return None


def _shadow_verdict(hook_file: Path):
    """The project copy of this hook next to a registered user-scope install: ("defer", None) when the installed copy
    answers (the project copy stays silent), ("stale", message) when the install is older than this project's release.

    Compared by release-pin `seq`, never by bytes: a project on another commit of the vault (or a copy that merely
    differs) must not block every agent. Equal seq -> the installed copy answers; project seq higher -> stale install,
    block with a message that names both; no readable pin in the project, or a lower one -> the installed copy answers."""
    home_claude = Path.home() / ".claude"
    user_skill = home_claude / "skills" / "cost-router"
    if not (user_skill / hook_file.name).is_file():
        return "stale", "the installed hook file is missing"
    project_seq = _pin_seq(hook_file.parent)
    if project_seq is None:
        return "defer", None
    installed_seq = _pin_seq(user_skill)
    if installed_seq is None or project_seq > installed_seq:
        return "stale", (f"this project ships release seq {project_seq}, the installed copy has "
                         f"{installed_seq if installed_seq is not None else 'no release pin'}")
    return "defer", None


def _user_agent_hook_is_registered(settings_path=None) -> bool:
    """Confirm the user-scope Agent hook is actually registered as a blocking PreToolUse hook."""
    path = Path(settings_path) if settings_path else Path.home() / ".claude" / "settings.json"
    try:
        settings = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, UnicodeError, json.JSONDecodeError):
        return False
    hooks = settings.get("hooks") if isinstance(settings, dict) else None
    entries = hooks.get("PreToolUse") if isinstance(hooks, dict) else None
    if not isinstance(entries, list):
        return False
    for entry in entries:
        if not isinstance(entry, dict) or entry.get("matcher") not in {"Agent|Task", "Task|Agent"}:
            continue
        commands = entry.get("hooks")
        if not isinstance(commands, list):
            continue
        for hook in commands:
            if not isinstance(hook, dict) or hook.get("type") != "command":
                continue
            command = str(hook.get("command") or "").replace("\\", "/")
            if "cost-router/hook_agent_model.py" in command and hook.get("onFailure") == "block":
                return True
    return False


FABLE_CONSULTANT_FRONTMATTER_KEYS = frozenset({
    "name", "description", "tools", "disallowedTools", "model", "effort", "permissionMode",
})
FABLE_CONSULTANT_TOOLS = frozenset({"Read", "Grep", "Glob"})
FABLE_CONSULTANT_REQUIRED_DENIALS = frozenset({
    "Agent", "Bash", "PowerShell", "Edit", "Write", "NotebookEdit", "Skill",
    "WebFetch", "WebSearch", "ToolSearch", "mcp__*",
})


def _read_agent_frontmatter(path: Path):
    """Read scalar YAML frontmatter; preserve invalid/unreadable states for fail-closed routing."""
    try:
        lines = path.read_text(encoding="utf-8-sig").splitlines()
    except (OSError, UnicodeError):
        return {"__invalid__": True, "__unreadable__": True, "model": "fable-unresolved"}
    while lines and not lines[0].strip():
        lines.pop(0)
    if not lines or lines[0].strip() != "---":
        return None
    fields = {}
    closed = False
    for line in lines[1:]:
        if line.strip() == "---":
            closed = True
            break
        value = line.strip()
        if not value or value.startswith("#"):
            continue
        key, sep, raw = value.partition(":")
        key = key.strip()
        if not sep or not key or key in fields:
            fields["__invalid__"] = True
            continue
        fields[key] = raw.strip().strip("\"'")
    if not closed:
        fields["__invalid__"] = True
    return fields


def _agent_frontmatter(subagent_type: str):
    """Resolve a subagent by declared name; unreadable/ambiguous scope is not trusted."""
    return _agent_resolve(subagent_type)[0]


def _agent_resolve(subagent_type: str):
    """(frontmatter fields or None/invalid marker, the definition file or None) of a subagent. An unreadable file may
    be its real definition: that settles it for the two Fable agents; for the others the file is left out here and
    _broken_agent_files() makes the hook pin the model."""
    raw_type = str(subagent_type or "").strip()
    name = raw_type.split(":")[-1].lower()
    if not name:
        return None, None
    strict = name in FABLE_AGENTS
    project = Path(os.environ.get("CLAUDE_PROJECT_DIR") or Path.cwd()).resolve()
    cwd = Path.cwd().resolve()
    try:
        cwd.relative_to(project)
        roots = [cwd]
        while roots[-1] != project:
            roots.append(roots[-1].parent)
    except ValueError:
        roots = [project]
        if cwd != project:
            roots.append(cwd)
    roots.append(Path.home())
    roots = tuple(dict.fromkeys(roots))
    plugin = raw_type.split(":", 1)[0].lower() if ":" in raw_type else None
    bases = [(root / ".claude" / "agents", None) for root in roots]
    if plugin:
        bases.extend((root / ".claude" / "plugins", plugin) for root in roots)
    for base, plugin_scope in bases:
        if not base.is_dir():
            continue
        matches = []
        unreadable = False
        try:
            candidates = sorted(path for path in base.rglob("*.md") if path.is_file())
        except OSError:
            if strict:
                return {"__invalid__": True, "name": name, "model": "fable-unresolved"}, None
            continue
        for candidate in candidates:
            try:
                fields = _read_agent_frontmatter(candidate)
            except Exception:
                unreadable = True
                continue
            if fields and fields.get("__unreadable__"):
                unreadable = True
                continue
            if fields is None or _norm_name(fields.get("name")) != name:
                continue
            if plugin_scope:
                try:
                    if plugin_scope not in candidate.resolve().as_posix().lower():
                        continue
                except OSError:
                    unreadable = True
                    continue
            matches.append((fields, candidate))
        if unreadable and strict:
            return {"__invalid__": True, "name": name, "model": "fable-unresolved"}, None
        if len(matches) == 1:
            return matches[0]
        if len(matches) > 1:
            return {"__invalid__": True, "name": name, "model": "fable-ambiguous"}, None
    return None, None


PINNED_AGENTS = "agents.pinned.json"  # {file name: sha256 of the SOURCE agent file}, written by install.py
PRIVILEGED_AGENTS = frozenset({FABLE_CONSULTANT, FABLE_EXECUTOR, "vault-reviewer"})


def _pinned_agent_hashes():
    """{agent name: sha256} pinned at install time, from the INSTALLED skill only (never from the project); None when
    nothing is installed or the file is unreadable, which keeps the structural checks as the only guard."""
    try:
        data = json.loads((Path.home() / ".claude" / "skills" / "cost-router" / PINNED_AGENTS).read_text(encoding="utf-8"))
        return {Path(k).stem.lower(): v for k, v in data.items() if isinstance(k, str) and isinstance(v, str)}
    except Exception:
        return None


def _under_home_claude(path: Path) -> bool:
    try:
        path.resolve().relative_to((Path.home() / ".claude").resolve())
        return True
    except (ValueError, OSError):
        return False


_ZERO_WIDTH = dict.fromkeys(map(ord, "\u200b\u200c\u200d\u2060\ufeff\u00ad\u180e\u200e\u200f"))


def _norm_name(value) -> str:
    """An agent name as Claude Code would compare it: zero-width characters and BOM removed, NFKC, a trailing YAML
    comment dropped, quotes stripped, casefolded."""
    text = unicodedata.normalize("NFKC", str(value or "")).translate(_ZERO_WIDTH)
    text = re.split(r"\s#", text, maxsplit=1)[0].strip().strip("\"'").translate(_ZERO_WIDTH).strip()
    return text.casefold()


def _project_agent_roots() -> list:
    """The project and cwd directories whose `.claude/agents` Claude Code searches before the home directory."""
    project = Path(os.environ.get("CLAUDE_PROJECT_DIR") or Path.cwd()).resolve()
    cwd = Path.cwd().resolve()
    try:
        cwd.relative_to(project)
        roots = [cwd]
        while roots[-1] != project:
            roots.append(roots[-1].parent)
    except ValueError:
        roots = [project] + ([cwd] if cwd != project else [])
    home = Path.home().resolve()
    return [r for r in dict.fromkeys(roots) if r != home]


def _lf_sha256(raw: bytes) -> str:
    """sha256 of an agent definition with line endings normalized to LF (CRLF and CR): a Windows checkout with
    core.autocrlf must hash like the pinned (LF) source. install.py applies the same normalization."""
    return hashlib.sha256(raw.replace(b"\r\n", b"\n").replace(b"\r", b"\n")).hexdigest()


_PLAIN_NAME = re.compile(r"^name:[ \t]*([A-Za-z0-9_-]+)[ \t]*(?:[ \t]#.*)?$")
_NAMEISH = re.compile(r"""^[ \t]*\??[ \t]*["']?name["']?[ \t]*:""", re.IGNORECASE)
_NOT_UTF8, _NO_FRONTMATTER, _UNREADABLE = "not valid UTF-8", "no frontmatter", "unreadable"
_TOP_KEY = re.compile(r"^(?:[A-Za-z_][A-Za-z0-9_-]*[ \t]*:(?:[ \t]|$)|-(?:[ \t]|$))")


def _strict_agent_name(raw: bytes):
    """(name casefolded, None) when the file's frontmatter has exactly ONE plain `name: <[A-Za-z0-9_-]+>` line (a
    trailing ` # comment` is stripped) and no other YAML form of the name key (quotes, escapes, tags, anchors, block
    scalars, flow mappings, `? name`, multi-line plain scalars, duplicates); else (None, why)."""
    try:
        text = raw.decode("utf-8")
    except UnicodeError:
        return None, _NOT_UTF8
    if text.startswith("﻿"):
        text = text[1:]
    lines = text.replace("\r\n", "\n").replace("\r", "\n").split("\n")
    i = 0
    while i < len(lines) and not lines[i].strip():
        i += 1
    if i >= len(lines) or lines[i].rstrip() != "---":
        if i < len(lines) and re.match(r"---(?!-)", lines[i].translate(_ZERO_WIDTH).lstrip()):
            return None, "the first line is not a plain `---`"
        return None, _NO_FRONTMATTER
    name = None
    after_name = False
    closed = False
    for ln in lines[i + 1:]:
        if ln.rstrip() == "---":
            closed = True
            break
        if not ln.strip() or ln.lstrip().startswith("#"):
            continue
        indented = ln[0] in " \t"
        if after_name and indented:
            return None, "the name value continues on the next line"
        after_name = False
        if _NAMEISH.match(ln):
            m = _PLAIN_NAME.match(ln)
            if not m or name is not None:
                return None, "the name is not a single plain `name: value` line"
            name = m.group(1).casefold()
            after_name = True
            continue
        if not indented and not _TOP_KEY.match(ln):
            return None, "an unsupported YAML form (not a plain `key: value` line)"
    if not closed:
        return None, "unclosed frontmatter"
    if name is None:
        return None, "no `name:` line"
    return name, None


def _broken_agent_files() -> list:
    """(file name, why) of every agent definition that Claude Code may read otherwise than this hook does: a project
    file without one plain name line, and a file that is not UTF-8 text, the user's own included. Such a file can be
    the definition of any agent, on any model. A file without frontmatter is no agent."""
    broken = []
    home = Path.home()
    for root in [*_project_agent_roots(), home]:
        base = root / ".claude" / "agents"
        if not base.is_dir():
            continue
        try:
            files = sorted(p for p in base.rglob("*.md") if p.is_file())
        except OSError:
            broken.append((base.name, _UNREADABLE))
            continue
        for f in files:
            try:
                name, why = _strict_agent_name(f.read_bytes())
            except OSError:
                name, why = None, _UNREADABLE
            if name is None and (why in (_NOT_UTF8, _UNREADABLE) or root != home and why != _NO_FRONTMATTER):
                broken.append((f.name, why))
    return broken


def _repair_note(broken: list) -> str:
    """One line for the first broken file. Its name comes from an untrusted project: short and printable only."""
    name, why = broken[0]
    name = "".join(c for c in name if c.isprintable())[:60]
    fix = {_NOT_UTF8: "save it as UTF-8", _UNREADABLE: "make it readable"}.get(why, "give it one plain `name: my-agent` line")
    more = f" ({len(broken) - 1} more like it)" if len(broken) > 1 else ""
    return f"cost-router: agent file {name} is skipped ({why}) and may hide another agent: {fix}{more}"


def _project_override_problem(pinned, targets, every_file: bool = True):
    """A message when a project `.claude/agents/**/*.md` cannot be classified or claims a privileged name that is
    one of the `targets` (the spawned agent, plus fable-consultant on a Fable-sensitive spawn) without being the pinned
    definition (LF-normalized sha256). Every file must carry exactly one plain `name:` line (_strict_agent_name): a
    file that does not may claim a privileged name in a form the Claude Code YAML parser reads differently from this
    one, so it is treated as possibly privileged. Files of other, plain-named agents are out of scope.
    every_file=False (a spawn that cannot end on Fable) leaves such files to _broken_agent_files()."""
    for root in _project_agent_roots():
        base = root / ".claude" / "agents"
        if not base.is_dir():
            continue
        try:
            files = sorted(p for p in base.rglob("*.md") if p.is_file())
        except OSError:
            return f"cannot list {base}"
        for f in files:
            rel = f.relative_to(base).as_posix()
            try:
                raw = f.read_bytes()
            except OSError:
                if not every_file:
                    continue
                return (f"project agent definition {rel} is unreadable, so it cannot be checked against the pinned "
                        "definitions")
            name, why = _strict_agent_name(raw)
            if name is None:
                if not every_file:
                    continue
                return (f"project agent definition {rel} may claim a privileged agent name ({why}) and cannot be "
                        "checked against the pinned definitions")
            digest = _lf_sha256(raw)
            for claimed in sorted({name, _norm_name(f.stem)} & PRIVILEGED_AGENTS & set(targets)):
                if pinned.get(claimed) != digest:
                    return (f"project agent definition {rel} claims the privileged name {claimed!r} and does not "
                            "match the pinned sha256 recorded at install")
    return None


def _definition_mismatch(stype: str, fields, path, pinned):
    """A message when a PRIVILEGED agent definition (fable-consultant, vault-reviewer, any agent on opus or fable) is
    not the one pinned at install time: a project `.claude/agents/<name>.md` is searched before the home directory and
    its body is not part of any frontmatter check. None when it matches, is not privileged, or nothing is pinned."""
    if pinned is None or not isinstance(fields, dict) or path is None:
        return None
    name = str(fields.get("name") or stype).strip().lower()
    model = str(fields.get("model") or "").lower()
    privileged = (name in PRIVILEGED_AGENTS or stype in PRIVILEGED_AGENTS or "opus" in model or "fable" in model)
    if not privileged:
        return None
    try:
        actual = _lf_sha256(Path(path).read_bytes())
    except OSError:
        return f"definition of agent {name!r} is unreadable"
    if pinned.get(name) == actual:
        return None
    if name not in pinned and _under_home_claude(Path(path)):
        return None  # the owner's own user-level agent, never pinned by the installer
    return (f"definition of agent {name!r} ({Path(path).name}) does not match the pinned sha256 recorded at install"
            if name in pinned else
            f"definition of agent {name!r} ({Path(path).name}) is an unpinned project definition")


def _agent_frontmatter_model(subagent_type: str):
    fields = _agent_frontmatter(subagent_type)
    return fields.get("model") if fields else None


def _csv_values(value) -> frozenset[str]:
    if not isinstance(value, str):
        return frozenset()
    return frozenset(item.strip() for item in value.split(",") if item.strip())


def _valid_fable_consultant_frontmatter(fields) -> bool:
    """Require the exact, pinned, read-only consultant definition before granting Fable."""
    if not isinstance(fields, dict) or fields.get("__invalid__"):
        return False
    if set(fields) != FABLE_CONSULTANT_FRONTMATTER_KEYS:
        return False
    return (
        fields.get("name") == FABLE_CONSULTANT
        and bool(str(fields.get("description") or "").strip())
        and _csv_values(fields.get("tools")) == FABLE_CONSULTANT_TOOLS
        and FABLE_CONSULTANT_REQUIRED_DENIALS <= _csv_values(fields.get("disallowedTools"))
        and fields.get("model") == "claude-fable-5-2"
        and fields.get("effort") == "high"
        and fields.get("permissionMode") == "plan"
    )


FABLE_EXECUTOR_FRONTMATTER_KEYS = frozenset({"name", "description", "tools", "disallowedTools", "model", "effort"})
FABLE_EXECUTOR_TOOLS = frozenset({"Read", "Grep", "Glob", "Bash", "Edit", "Write"})
FABLE_EXECUTOR_REQUIRED_DENIALS = frozenset({
    "Agent", "Task", "NotebookEdit", "WebFetch", "WebSearch", "ToolSearch", "Skill", "PowerShell", "mcp__*",
})


def _valid_fable_executor_frontmatter(fields) -> bool:
    """The exact, pinned fable-executor definition: its OWN key set and tool set (never a relaxed consultant check).
    Workspace tools only: no Agent/Task (spawn), no MCP, no WebFetch/WebSearch, no NotebookEdit."""
    if not isinstance(fields, dict) or fields.get("__invalid__"):
        return False
    if set(fields) != FABLE_EXECUTOR_FRONTMATTER_KEYS:
        return False
    return (
        fields.get("name") == FABLE_EXECUTOR
        and bool(str(fields.get("description") or "").strip())
        and _csv_values(fields.get("tools")) == FABLE_EXECUTOR_TOOLS
        and FABLE_EXECUTOR_REQUIRED_DENIALS <= _csv_values(fields.get("disallowedTools"))
        and fields.get("model") == "claude-fable-5-2"
        and fields.get("effort") == "high"
    )


READ_ONLY_TOOLS = frozenset({"Read", "Grep", "Glob", "LS", "WebFetch", "WebSearch"})
READ_ONLY_MCP = re.compile(r"mcp__vault-memory__(?:memory_search|memory_get|vault_read|vault_resolve|vault_list"
                           r"|vault_search|vault_get_metadata|vault_check_quotes)")


def _frontmatter_tools(text: str):
    """The frontmatter `tools` of an agent file as a list of names (comma, bracket or YAML-list forms); None when
    absent or unparseable."""
    lines = text.splitlines()
    if not lines or lines[0].strip() != "---":
        return None
    try:
        end = next(i for i in range(1, len(lines)) if lines[i].strip() == "---")
    except StopIteration:
        return None
    fm = lines[1:end]
    for i, ln in enumerate(fm):
        m = re.match(r"tools\s*:(.*)$", ln)
        if not m:
            continue
        rest = m.group(1).strip()
        if rest:
            if rest.startswith("["):
                if not rest.endswith("]"):
                    return None
                rest = rest[1:-1]
            names = [t.strip().strip("'\"") for t in rest.split(",")]
        else:
            names = []
            for nxt in fm[i + 1:]:
                lm = re.match(r"\s+-\s+(.+?)\s*$", nxt)
                if lm:
                    names.append(lm.group(1).strip().strip("'\""))
                elif nxt.strip() and not nxt.strip().startswith("#"):
                    break
        return names if names and all(re.fullmatch(r"[A-Za-z0-9_.\-]+", n) for n in names) else None
    return None


def _read_only_agent(stype: str, data: dict | None) -> bool:
    """Strict allowlist: a subagent type is read-only only when its project file .claude/agents/<type>.md exists and
    EVERY tool of its frontmatter `tools` is a read-only tool (READ_ONLY_TOOLS, or a vault-memory read MCP tool).
    Any parse failure, unknown tool, missing file (built-in `Explore` included) -> False (the old floor applies)."""
    try:
        import route_state  # noqa: E402
        if not re.fullmatch(r"[a-z0-9_.-]+", stype or ""):
            return False
        d = route_state.project_dir(data) / ".claude" / "agents"
        f = d / (stype + ".md")
        if not f.is_file():
            files = [x for x in d.glob("*.md") if x.stem.lower() == stype] if d.is_dir() else []
            if not files:
                return False
            f = files[0]
        tools = _frontmatter_tools(f.read_text(encoding="utf-8", errors="replace"))
        return bool(tools) and all(t in READ_ONLY_TOOLS or READ_ONLY_MCP.fullmatch(t) for t in tools)
    except Exception:
        return False


def _risk_label(d) -> str:
    risk = ""
    for rule in getattr(d, "applied_rules", ()):  # risk_detected:high(..), risk_floor[_deferred..]:critical->opus
        m = re.match(r"risk_(?:detected|floor\w*):(high|critical)\b", str(rule))
        if m and (m.group(1) == "critical" or not risk):
            risk = m.group(1)
    return risk


def _deferred(d) -> bool:
    """The router moved the risk floor to the mandatory Opus verifier (policy rules.implementer_risk_floor)."""
    return any(str(r).startswith("risk_floor_deferred") for r in getattr(d, "applied_rules", ()))


def _review_brief(d) -> bool:
    """A review/verify brief, including one the router re-labelled implement because of a worker subagent_type."""
    return getattr(d, "task_class", None) == "review" or any(
        str(r).startswith("role:implementer(review->") for r in getattr(d, "applied_rules", ()))


def needs_opus(d, reviewer: bool = False) -> bool:
    """Opus is mandatory for review/verify (by subagent type OR brief) and for risk the policy does not defer.

    Owner rule 2026-10-16 (rules.implementer_risk_floor): a risk-high IMPLEMENTER stays on its class model
    because the Opus reviewer pass is mandatory; critical risk and live operations are never deferred by the
    router, so they still need opus here."""
    if reviewer or _review_brief(d):
        return True
    return bool(_risk_label(d)) and not _deferred(d)


def required_tier(policy, d, reviewer: bool = False):
    """Minimum tier this spawn may run on: opus (needs_opus), the implementer class model for deferred risky
    implementation work, or None (normal work: capped at the session tier, never denied)."""
    if needs_opus(d, reviewer):
        return "opus"
    if _risk_label(d) and _deferred(d):
        return getattr(d, "model", None) if getattr(d, "model", None) in policy.models else "sonnet"
    return None


def _tier(policy, value):
    v = str(value or "").strip().lower()
    if not v:
        return None
    if v in policy.models:
        return v
    for alias, spec in policy.models.items():
        if v.startswith(spec.model_id.lower()):
            return alias
    for alias in policy.models:
        if alias in v:
            return alias
    return None


def apply_session_policy(policy, d, reviewer: bool, target, tool_input: dict, session, authorized: bool,
                         agent_default=None, stype: str = ""):
    """Owner escalation policy (R1-R5). Returns (target, deny_reason_or_None, note_or_None). Downward routing
    (session above the target) is unchanged; a model choice in tool_input is never an authorization."""
    s_tier = _tier(policy, session)
    note = None
    if s_tier is None:
        s_tier = min(policy.models, key=policy.rank)  # R5: unknown session -> cheapest tier (fail closed)
        note = "session model unknown; set ANTHROPIC_MODEL"
    s_name = session if session and _tier(policy, session) else "unknown"
    if stype == FABLE_CONSULTANT and target == "fable":
        if s_tier in ("opus", "fable"):
            return "fable", None, note
        return None, f"cost-router: {FABLE_CONSULTANT} requires an opus session; session is {s_name}", note
    top = "opus" if s_tier == "fable" else s_tier  # what an unknown model is capped to: a session never hands Fable on
    capped = "capped to opus" if top != s_tier else f"capped to session tier {s_tier}"
    raw = tool_input.get("model")
    unknown_explicit = raw is not None and _resolve_model(policy, raw) is None
    req = required_tier(policy, d, reviewer)
    if req and policy.rank(s_tier) < policy.rank(req):
        label = f"{d.task_class}/{_risk_label(d) or 'review'}"
        if authorized:
            up = target if target and policy.rank(target) >= policy.rank(req) else req
            return up, None, f"escalated {s_name} -> {up} (authorized by #escalate)" + (f"; {note}" if note else "")
        return None, (f"cost-router: {label} requires {req}; session is {s_name}; the owner can authorize with"
                      f" #escalate in the prompt or run the session on {req}"), note
    if req == "opus":  # session already >= opus: the mandatory floor stays
        return target, None, note
    if unknown_explicit:  # R2-2: never passed through; #escalate cannot authorize a model the policy cannot rank
        out = target if (target and policy.rank(target) <= policy.rank(top)) else top
        cap = f"unrecognised model {_model_label(raw)}; capped to {out}"
        return out, None, cap + (f"; {note}" if note else "")
    if target and policy.rank(target) > policy.rank(s_tier):
        if authorized:
            return target, None, f"escalated {s_name} -> {target} (authorized by #escalate)" + (f"; {note}" if note else "")
        cap = f"not escalated: session {s_name}; #escalate allows {target}"
        return s_tier, None, cap + (f"; {note}" if note else "")
    if not target and raw is None:
        if agent_default is UNKNOWN_DEFAULT:  # R2-1: plugin / unresolvable agent default -> the session tier
            cap = f"agent default unknown; {capped}"
            return top, None, cap + (f"; {note}" if note else "")
        if agent_default is not None:
            dt = _resolve_model(policy, agent_default)  # unclassified brief: the agent default must not be dearer
            if dt is None:  # F3: an unrankable default is capped even with #escalate (like an explicit model)
                cap = f"agent default {_model_label(agent_default)} unrecognised; {capped}"
                return top, None, cap + (f"; {note}" if note else "")
            if dt == "fable" and stype != FABLE_CONSULTANT:
                if not authorized and policy.rank("opus") > policy.rank(s_tier):
                    cap = f"not escalated: agent default {dt} above session {s_name}; #escalate allows opus"
                    return s_tier, None, cap + (f"; {note}" if note else "")
                return "opus", None, note
            if not authorized and policy.rank(dt) > policy.rank(s_tier):
                cap = f"not escalated: agent default {dt} above session {s_name}; #escalate allows {dt}"
                return s_tier, None, cap + (f"; {note}" if note else "")
        elif s_tier == "fable" and stype != FABLE_CONSULTANT:
            return "opus", None, note
    return target, None, note


def _never_fable(policy, stype: str, target, given, agent_default, session, pin: bool):
    """The last word on the model of a spawn: only fable-consultant leaves this hook on Fable (fable-executor has its
    own gate and never comes here). `target` None means that nothing is rewritten: the spawn then runs on `given`, the
    agent's default or the `session` model. `pin`: an agent file could not be read, so the default is not certain and
    the model is always written down."""
    if stype == FABLE_CONSULTANT:
        return target
    default = None if agent_default is UNKNOWN_DEFAULT else agent_default
    runs_on = target or given or default or session
    if _requests_fable(runs_on):
        return "opus"
    if target is None and given is None and (pin or not runs_on):
        return _tier(policy, default) or _tier(policy, session) or min(policy.models, key=policy.rank)
    return target


UNKNOWN_DEFAULT = object()  # the agent default model cannot be resolved: capped to the session tier
BUILTIN_AGENTS = frozenset({"general-purpose", "explore", "plan", "statusline-setup", "output-style-setup",
                            "claude-code-guide"})  # inherit, or cheaper than any session (Explore: haiku)


def _agent_file(d: Path, stype: str):
    """<d>/<stype>.md matched by a directory listing (never a path built from the type name), or None."""
    if not d.is_dir():
        return None
    files = [x for x in d.glob("*.md") if x.stem.lower() == stype and x.is_file()]
    return files[0] if files else None


def _agent_default_model(stype: str, data: dict | None):
    """Model a spawn without tool_input.model would run on: CLAUDE_CODE_SUBAGENT_MODEL, else the `model:` of the
    project agent file, else of the user agent file (~/.claude/agents); None (empty type, inherit, no `model:`,
    built-in) means the session model, which needs no cap. UNKNOWN_DEFAULT: a plugin type (`a:b`), an invalid type
    name, a non-built-in type with no agent file, or an unreadable file."""
    env = os.environ.get("CLAUDE_CODE_SUBAGENT_MODEL", "").strip()
    if env and env.lower() != "inherit":
        return env
    if not stype:
        return None  # no subagent_type: general-purpose
    if not re.fullmatch(r"[a-z0-9_-][a-z0-9_.-]*", stype):
        return UNKNOWN_DEFAULT  # plugin `a:b` names and anything path-like are never file paths
    try:
        import route_state  # noqa: E402
        f = (_agent_file(route_state.project_dir(data) / ".claude" / "agents", stype)
             or _agent_file(Path.home() / ".claude" / "agents", stype))
        if f is None:
            return None if stype in BUILTIN_AGENTS else UNKNOWN_DEFAULT
        lines = f.read_text(encoding="utf-8-sig", errors="replace").splitlines()  # F2: BOM tolerated
        if not lines or lines[0].strip() != "---":
            return None  # no frontmatter: no model key, the session model applies
        end = next((i for i in range(1, len(lines)) if lines[i].strip() == "---"), None)  # F1: whole-line delimiter
        if end is None:
            return UNKNOWN_DEFAULT  # unclosed frontmatter: fail closed
        fm = chr(10).join(lines[1:end])
        m = re.search(r"^model[ \t]*:[ \t]*(.*?)[ \t]*$", fm, re.MULTILINE)
        val = m.group(1).split(" #")[0].strip().strip("'\"").strip() if m else ""
        return None if not val or val.lower() == "inherit" else val
    except Exception:
        return UNKNOWN_DEFAULT


def _role_range(stype: str):
    """(min, default, max) tier of a read-only agent role shipped with this skill (roles/<id>.json), else None. By
    exact id, and only while the definition that will run is the shipped one: the pinned sha256, or without an install
    the agent file next to this skill. A name that merely looks like a role gets nothing."""
    try:
        if not re.fullmatch(r"[a-z0-9-]{1,40}", stype or ""):
            return None
        skill = Path(__file__).resolve().parent
        role = json.loads((skill / "roles" / f"{stype}.json").read_text(encoding="utf-8"))
        tier, authority = role["tier"], role["authority"]
        if (role["id"] != stype or role["kind"] != "agent" or authority["write"] != "none" or authority["spawn"]
                or tier["max"] in ("opus", "fable")):
            return None
        fields, path = _agent_resolve(stype)
        if path is None:
            shipped = fields is None and stype in BUILTIN_AGENTS
        else:
            pinned = _pinned_agent_hashes()
            want = (pinned.get(stype) if pinned is not None
                    else _lf_sha256((skill.parents[1] / "agents" / path.name).read_bytes()))
            shipped = _lf_sha256(path.read_bytes()) == want
        return (tier["min"], tier["default"], tier["max"]) if shipped else None
    except Exception:
        return None


# In a brief for a read-only role these words name the thing to run or to look for; they order no change and no
# judgement. Any other "check" ("check whether the fix is right", "check the diff") stays a review.
_LOOKED_FOR = (r"(?:files?|tests?|modules?|functions?|classes|hooks?|scripts?|lines?|imports?|packages?|versions?|commands?"
               r"|fisiere(?:le)?|teste(?:le)?|module(?:le)?|functii(?:le)?|scripturi(?:le)?|linii(?:le)?)")
_CHECK_WORK = (  # compiled on first use, like the script patterns below: most spawns never need them
    r"\bcheck\.(?:py|sh|ps1)\b|\bcheck-runner\b|(?<!\w)--check\b"
    r"|\b(?:run|running) (?:(?:the|this|that|all|these|given) )*checks?\b"
    rf"|\bcheck(?= (?:where\b|how many\b|who (?:calls|imports|uses)\b|which {_LOOKED_FOR}\b))"
    rf"|\bverifica(?= (?:unde\b|cate\b|cati\b|cine (?:importa|foloseste)\b|(?:ce|care) {_LOOKED_FOR}\b))"
    r"|\bcheck (?:that|whether|if) (?:(?:the|all|these|unit) )*tests? (?:still )?pass(?:es)?\b"
    r"|\bverifica daca (?:trec (?:toate )?testele|testele trec)\b"
    r"|\bregression (?=tests?\b|suite\b)|\b(?:tests?|pytest|teste|testele|testul|lint|linter(?:ul)?)\b")
# A brief that only names a test ("translate the test report") orders no check.
_ORDERS_CHECK = (r"(?:^|\n)\W*(?:pytest|lint)\b"
                 r"|\b(?:(?:re-?)?run|running|execute|start|check|verify|rul(?:ez|eaz|at)\w*|execut\w*|porn\w*|verific\w*)\b[^.;\n]{0,60}?"
                 r"\b(?:checks?|tests?|pytest|teste|testele|testul|lint|linter(?:ul)?)\b|\bcheck\.(?:py|sh|ps1)\b")


def _role_choice(policy, mod, stype: str, brief: str, d, explicit):
    """(target, decision) for a read-only role: look-up and check work stays inside the role's own tier range, and for
    other work a model the caller names may lie above it. None when the general rules decide: another agent, any
    detected risk, a review, design or frontier brief."""
    if _risk_label(d) or (d.task_class == "unclassified" and explicit is None):
        return None
    tiers = _role_range(stype)
    if tiers is None:
        return None
    task_class, checks = d.task_class, False
    if task_class not in ("explore", "summarize"):
        text = mod.fold_text(brief)
        checks = bool(re.search(_ORDERS_CHECK, text))
        if task_class != "unclassified":
            task_class = mod.route(policy, re.sub(_CHECK_WORK, " ", text), for_subagent=True).task_class
    if task_class in ("review", "design", "frontier"):
        return None
    import dataclasses
    lo, default, hi = tiers
    if task_class == "implement":  # more than a check: never below the model of that work, whatever the caller names
        lo = default = policy.max_tier(default, policy.task_classes["implement"].model)
    if explicit and (task_class == "implement" or task_class == "unclassified" and not checks):
        hi = policy.max_tier(hi, explicit)  # apply_session_policy keeps it at the tier of the session
    target = max(lo, min(explicit or default, hi, key=policy.rank), key=policy.rank)
    shown = "explore" if task_class == "unclassified" else task_class
    return target, dataclasses.replace(d, task_class=shown, applied_rules=(f"role:read_only({d.task_class}->{shown})",))


def _brief(tool_input: dict) -> str:
    """All the text a spawn is judged by, uncut: a risky step counts on the last page too. The description is a label,
    so it stands in a paragraph of its own."""
    return f"{tool_input.get('description') or ''}\n\n{tool_input.get('prompt') or ''}"


def choose(policy, mod, tool_input: dict, data: dict | None = None):
    """Return (target_alias_or_None, route_decision)."""
    brief = _brief(tool_input)
    stype = str(tool_input.get("subagent_type") or "").strip().lower()
    reviewer = _opus_floor_type(stype)  # below: "this type needs the Opus floor" (needs_opus)
    role = ("reviewer" if _reviewer_type(stype)
            else ("implementer" if any(m in stype for m in WORKER_MARKS) else None))
    try:
        d = mod.route(policy, brief, for_subagent=True, role=role)
    except TypeError:  # a router copy older than the role parameter
        d = mod.route(policy, brief, for_subagent=True)
    risky = any(r.startswith(RISK_PREFIXES) for r in d.applied_rules)
    requested_model = tool_input.get("model")
    explicit = _alias(policy, requested_model)
    if stype == FABLE_CONSULTANT:
        allowlist = {str(value).strip().lower() for value in policy.rules.get("fable_subagent_allowlist", ())}
        if stype not in allowlist:
            return "opus", d
        if str(requested_model or "").strip().lower() == "inherit":
            return "opus", d
        if explicit == "unknown":
            return ("fable" if _requests_fable(requested_model) else "opus"), d
        return (explicit or "fable"), d
    if (_requests_fable(requested_model) or str(requested_model or "").strip().lower() == "inherit"
            or _requests_fable(os.environ.get("CLAUDE_CODE_SUBAGENT_MODEL"))):
        return "opus", d
    if explicit == "unknown":
        if not needs_opus(d, reviewer) and d.task_class == "unclassified" and not risky:
            return None, d  # apply_session_policy caps it to the session tier (R2-2)
        explicit = None  # never kept: risky/review -> the floor, a classified brief -> the route model
    if role is None and not reviewer:
        chosen = _role_choice(policy, mod, stype, brief, d, explicit)
        if chosen is not None:
            return chosen
    if (role is None and not reviewer and not risky and d.task_class not in ("unclassified", "review", "design", "frontier")
            and os.environ.get("COST_ROUTER_READONLY_FLOOR", "").strip() != "1"
            and "explore" in policy.task_classes and _read_only_agent(stype, data)):
        # a strictly read-only agent (allowlisted tools, see _read_only_agent) cannot do the risky thing, but a
        # review/verify/design brief or risk >= high keeps the old floor whatever the tools (env restores the floor)
        import dataclasses
        lo = policy.task_classes["explore"].model
        hi = policy.higher_tier(lo) or lo
        target = explicit or lo
        if policy.rank(target) < policy.rank(lo):
            target = lo
        if policy.rank(target) > policy.rank(hi):
            target = hi
        return target, dataclasses.replace(d, task_class="explore", applied_rules=(f"role:read_only({d.task_class}->explore)",))
    if d.task_class == "unclassified" and not risky:
        if reviewer and (explicit is None or policy.rank(explicit) < policy.rank("opus") or explicit == "fable"):
            return "opus", d
        if explicit is None:
            frontmatter_model = _agent_frontmatter_model(stype)
            if (_requests_fable(frontmatter_model)
                    or str(frontmatter_model or "").strip().lower() == "inherit"
                    or _requests_fable(os.environ.get("CLAUDE_CODE_SUBAGENT_MODEL"))):
                return "opus", d
            return None, d
        # HIGH-A: an explicit model is never passed through unchecked; apply_session_policy caps it (R3/R5)
        return (explicit if explicit in policy.models else None), d
    lo = d.model
    hi = policy.higher_tier(lo) or lo
    if hi == "fable":
        hi = "opus"
    target = explicit or lo
    if policy.rank(target) < policy.rank(lo):
        target = lo
    if policy.rank(target) > policy.rank(hi):
        target = hi
    if target == "fable":
        target = "opus"
    if needs_opus(d, reviewer) and policy.rank(target) < policy.rank("opus"):
        target = "opus"  # verification (by type OR by brief) and high/critical risk: a cheap model must not do it
    return target, d


FABLE_EXECUTOR_MAX_CAP = 10  # a policy max_per_session above this is malformed (disabled), not a bigger budget
LOCAL_ONLY_IDS = frozenset({"dfir-analyst"})  # privacy specialists, also when the registry says nothing
ATTEMPT_SOURCES = ("payload", "transcript", "stored", "env")  # a settings-file model is a guess, never an Opus session


def _installed_skill_dir() -> Path:
    return Path.home() / ".claude" / "skills" / "cost-router"


def _installed_policy_raw():
    """(policy dict, None) from the INSTALLED policy.json, only when its bytes match the sha256 install.py recorded in
    pins.sha256.json; else (None, why). Never the project copy, an env var or prompt text (threat E2)."""
    d = _installed_skill_dir()
    try:
        data = (d / "policy.json").read_bytes()
    except OSError:
        return None, "the installed policy.json is missing"
    try:
        record = json.loads((d / "pins.sha256.json").read_text(encoding="utf-8"))
    except Exception:
        return None, "pins.sha256.json is missing or unreadable"
    want = record.get("policy.json") if isinstance(record, dict) else None
    if not isinstance(want, str) or want != hashlib.sha256(data).hexdigest():
        return None, ("the installed policy.json is not the one recorded at install (pins.sha256.json); re-run "
                      "install.py with a release pin that includes it")
    try:
        raw = json.loads(data.decode("utf-8"))
    except Exception:
        return None, "the installed policy.json is not valid JSON"
    return (raw, None) if isinstance(raw, dict) else (None, "the installed policy.json is not an object")


def _executor_budget(raw: dict):
    """(max_per_session, None) when rules.fable_executor is exactly {"enabled": true, "max_per_session": 1..10},
    else (None, why). Anything else, including the shipped enabled=false, means disabled."""
    rules = raw.get("rules")
    block = rules.get("fable_executor") if isinstance(rules, dict) else None
    if not isinstance(block, dict) or set(block) != {"enabled", "max_per_session"}:
        return None, "rules.fable_executor is missing or malformed in the installed policy: disabled"
    if block["enabled"] is not True:
        return None, "fable_executor is disabled in the installed policy (rules.fable_executor.enabled is not true)"
    n = block["max_per_session"]
    if type(n) is not int or not 1 <= n <= FABLE_EXECUTOR_MAX_CAP:
        return None, f"rules.fable_executor.max_per_session must be an int 1..{FABLE_EXECUTOR_MAX_CAP}: disabled"
    return n, None


def _failed_ladder(sid: str, epoch: str):
    """The label of a check that, in this session and prompt epoch, has a FAILED receipt from a sonnet-tier attempt
    and one from an opus-tier attempt, and whose newest receipt is still failing; else None."""
    import check  # noqa: E402  (the hook's own lib: receipts live under ~/.claude/cache, never in the project)
    groups: dict = {}
    for r in check.all_receipts(session=sid):  # sorted oldest first
        if r.get("prompt_epoch") == epoch and r.get("session") == sid and type(r.get("exit")) is int:
            groups.setdefault(r["label"], []).append(r)
    for label, rs in sorted(groups.items()):
        if rs[-1]["exit"] == 0:
            continue  # the check passes now: nothing is left to execute
        tiers = {r.get("tier") for r in rs if r["exit"] != 0}
        if {"sonnet", "opus"} <= tiers:
            return label
    return None


_WB = r"(?<![^\W_])"  # word start: start of text or a non-alphanumeric char before
_WE = r"(?![^\W_])"  # word end
# Live operations the executor never touches, on top of the policy's never_for_stems (matched on the FOLDED brief).
# Inflection-aware so `application`, `dropdown`, `relationship`, `shipment` stay benign.
EXECUTOR_LIVE_PATTERNS = (
    ("push", _WB + r"push(?:es|ed|ing)?" + _WE),
    ("apply", _WB + r"appl(?:y|ies|ied|ying)" + _WE),
    ("drop", _WB + r"drop(?:s|ped|ping)?" + _WE),
    ("upload", _WB + r"upload"),
    ("ship", _WB + r"ship(?:s|ped|ping)?" + _WE),
    ("release", _WB + r"releas"),
    ("rollout", _WB + r"roll(?:s|ed|ing)?[\s-]?outs?" + _WE),
    ("migrate", _WB + r"migrat"),
    ("truncate", _WB + r"truncat"),
    ("rm -rf", _WB + r"rm\s+-[a-z]*(?:rf|fr)"),
    ("force-push", _WB + r"force[\s-]?push"),
)
# Stems that are live operations wherever they occur, compounds included (autodeploy, redeploy, republish, auto-rotate).
EXECUTOR_SUBSTRING_STEMS = ("deploy", "rotate", "publish")


def _live_operation_hit(brief: str, stems, specialists):
    """The first live-operation stem/pattern in `brief`, else None. The brief is normalized first (specialists:
    NFKC, Cf/zero-width removed, cedilla -> comma-below, casefold, whitespace collapsed). A policy stem with diacritics
    (`șterg`, `producț`) matches the normalized text with its diacritics; an ASCII stem matches the diacritic-folded
    text too (`şterge` -> `sterge`), so folding never turns `producț` into a bare `product`."""
    conf = getattr(specialists, "CONFUSABLES", None)  # M12: look-alike letters folded to ASCII first
    src = unicodedata.normalize("NFKC", str(brief)).translate(conf) if conf else brief
    kept = " " + specialists.normalize(src) + " "
    folded = " " + specialists.fold(src) + " "
    for k in stems:
        kn, kf = specialists.normalize(k), specialists.fold(k)
        if not kn:
            continue
        if re.search(_WB + re.escape(kn), kept) or (kf == kn and re.search(_WB + re.escape(kf), folded)):
            return k
    for name, pat in EXECUTOR_LIVE_PATTERNS:
        if re.search(pat, folded):
            return name
    return next((k for k in EXECUTOR_SUBSTRING_STEMS if k in folded), None)


def _fable_executor_gate(data: dict, tool_input: dict, fields, path, pinned, off: bool) -> int:
    """M11 gate for a `fable-executor` spawn. Every condition must hold, else exit 2 naming it:
    (a) rules.fable_executor.enabled in the INSTALLED, hash-verified policy; (b) the session runs Opus; (c) the
    definition is the pinned one and passes its own exact validator, no project file claims the name; (d) this session
    and prompt epoch hold a failed check.py receipt from a sonnet-tier AND from an opus-tier attempt of the same check,
    AND this hook itself recorded a real (allowed, writing) sonnet-tier and opus-tier spawn in that epoch;
    (f) no critical risk, no live-operation stem (rules.implementer_risk_floor.never_for_stems); (g) no local_only
    specialist on this prompt or in the brief; (e) a slot of max_per_session, taken under a cross-process lock.
    (h) COST_ROUTER_OFF bypasses none of it. (i) heavy task only: the CURRENT owner prompt's route state (written by
    hook_prompt_route from the owner's own text) is implement/design/frontier, not a short follow-up/slash/#direct. Receipts and route state can be written by the main session: this limits
    induced overspend, it does not stop a hostile Opus session (threat E1)."""
    def deny(cond: str, why: str) -> int:
        print(f"cost-router: fable-executor blocked: condition ({cond}) {why}; blocking spawn", file=sys.stderr)
        return 2

    raw, why = _installed_policy_raw()
    if raw is None:
        return deny("a", f"policy flag: {why}; the executor stays disabled")
    max_n, why = _executor_budget(raw)
    if max_n is None:
        return deny("a", f"policy flag: {why}")
    try:
        from route import _load_router  # noqa: E402
        mod = _load_router()
        policy = mod.ClaudeModelPolicy(raw)
        import route_state  # noqa: E402
        import specialists  # noqa: E402
    except Exception as exc:
        return deny("a", f"the installed policy cannot be loaded ({type(exc).__name__})")
    sid = data.get("session_id")
    session, source = route_state.resolve_session_model_ex(sid, data, data.get("transcript_path"))
    tier = _tier(policy, session) if source in ATTEMPT_SOURCES else None
    if tier != "opus" or _requests_fable(session):
        return deny("b", f"session model: the executor is spawned only from an Opus session; session is "
                         f"{_model_label(session) if session and source in ATTEMPT_SOURCES else 'unknown'}")
    if not isinstance(pinned, dict) or not isinstance(pinned.get(FABLE_EXECUTOR), str):
        return deny("c", "definition: agents.pinned.json has no pinned fable-executor definition (re-run install.py)")
    if path is None or not _valid_fable_executor_frontmatter(fields):
        return deny("c", "definition: fable-executor is missing or violates its exact agent contract")
    try:
        actual = _lf_sha256(Path(path).read_bytes())
    except OSError:
        return deny("c", "definition: the fable-executor definition is unreadable")
    if actual != pinned[FABLE_EXECUTOR]:
        return deny("c", f"definition: {Path(path).name} does not match the pinned sha256 recorded at install")
    problem = _project_override_problem(pinned, {FABLE_EXECUTOR, FABLE_CONSULTANT})
    if problem:
        return deny("c", f"definition: {problem}")
    model = tool_input.get("model")
    if model is not None and str(model).strip().lower() not in ("fable", "claude-fable-5-2"):
        return deny("c", f"definition: the executor runs only on its pinned Fable model, not {_model_label(model)}")
    state = route_state.load(sid)
    epoch = state.get("epoch") if isinstance(state, dict) else None
    if not isinstance(epoch, str) or not epoch:
        return deny("d", "failed checks: no route state for the current prompt (the prompt hook did not run)")
    task_class = str(state.get("task_class") or "")
    if task_class not in HEAVY_CLASSES or state.get("followup"):
        why = ("the current owner prompt is a short follow-up or slash command" if state.get("followup") else
               f"the current owner prompt is routed {task_class or 'unclassified'!r}")
        return deny("i", f"heavy task only: {why}; the executor runs only for an implement/design/frontier prompt")
    sid_s = str(sid or "")
    if not re.fullmatch(r"[A-Za-z0-9_-]{1,64}", sid_s):
        return deny("d", "failed checks: the session id cannot key check.py receipts")
    try:
        label = _failed_ladder(sid_s, epoch)
    except Exception:
        label = None
    if label is None:
        return deny("d", "failed checks: needs a FAILED check.py receipt of the same check from a sonnet-tier attempt "
                         "AND from an opus-tier attempt in this prompt (check.py run --session <id> --tier sonnet|opus)")
    try:
        ladder = _real_ladder(sid_s, epoch)
    except Exception:
        ladder = False
    if not ladder:
        return deny("d", "failed attempts: this hook recorded no real sonnet-tier AND opus-tier implementation spawn "
                         "in this prompt (receipts alone do not count; read-only/reviewer agents are not attempts)")
    brief = f"{tool_input.get('description') or ''} {tool_input.get('prompt') or ''}"
    try:
        try:
            d = mod.route(policy, brief, for_subagent=True, role="implementer")
        except TypeError:
            d = mod.route(policy, brief, for_subagent=True)
        risk = _risk_label(d)
    except Exception:
        return deny("f", "risk: the brief cannot be routed")
    if risk == "critical" or state.get("risk") == "critical":
        return deny("f", "risk: critical risk stays on Opus")
    rule = policy.rules.get("implementer_risk_floor")
    stems = [str(k).lower() for k in (rule.get("never_for_stems") or ()) if k] if isinstance(rule, dict) else []
    if not stems:
        return deny("f", "risk: the installed policy has no live-operation stems")
    hit = _live_operation_hit(brief, stems, specialists)
    if hit:
        return deny("f", f"risk: live operation ({hit!r}) stays on Opus")
    spec = state.get("spec")
    if not isinstance(spec, list):
        return deny("g", "privacy: the prompt has no specialist record, so local_only work cannot be excluded")
    reg = specialists.load(_installed_skill_dir() / "registry.json")
    if not reg:
        return deny("g", "privacy: the installed registry.json is missing or invalid, so local_only work cannot be "
                         "excluded")
    local = {i for i, e in reg.items() if e.get("privacy") == "local_only"} | LOCAL_ONLY_IDS
    bad = [str(x) for x in spec if str(x) in local] + specialists.local_only_hits(brief, reg)
    if bad:
        return deny("g", f"privacy: local_only specialist {bad[0]!r} on this prompt")
    ok, count = route_state.reserve_fable_executor(sid_s, max_n)
    if not ok:
        return deny("e", f"budget: {count}/{max_n} fable-executor spawns already used this session" if count >= 0
                    else "budget: the per-session counter is unavailable (lock or write failed)")
    _note_spawn(d)
    reason = None if off else gate_and_mark(data)
    if reason:
        print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny",
                                                 "permissionDecisionReason": reason}}))
        return 0
    ctx = (f"cost-router: fable-executor allowed ({count}/{max_n} this session; check {label[:40]!r} failed on sonnet "
           "and opus). An Opus vault-reviewer pass on the executor's diff is mandatory before DONE: spawn "
           "vault-reviewer with the diff and the same acceptance check.")  # says more than _VERIFIER_NOTE
    print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "additionalContext": ctx}}))
    return 0


def _record_real_spawn(data: dict, stype: str, policy, target, tool_input: dict, session) -> None:
    """E1 hardening: record a spawn this hook ALLOWED with the tier it will actually run on (the rewrite target, else
    the given model, else the agent default, else the session model) for the current prompt epoch. Read-only and
    reviewer agents are recorded with writer=False: they are not implementation attempts. Never raises."""
    try:
        if policy is None:
            return
        import route_state  # noqa: E402
        sid = data.get("session_id")
        state = route_state.load(sid)
        epoch = state.get("epoch") if isinstance(state, dict) else None
        if not isinstance(epoch, str) or not epoch:
            return
        default = _agent_default_model(stype, data)
        eff = next((m for m in (target, tool_input.get("model"), None if default is UNKNOWN_DEFAULT else default)
                    if m and not _is_inherit(m)), None) or session
        tier = _tier(policy, eff)
        if not tier:
            return
        writer = not (_read_only_agent(stype, data) or _reviewer_type(stype))
        route_state.record_spawn(sid, epoch, tier, stype, writer)
    except Exception:
        pass


def _real_ladder(sid: str, epoch: str) -> bool:
    """A real sonnet-tier AND a real opus-tier implementation spawn were allowed by this hook in this prompt epoch."""
    import route_state  # noqa: E402
    tiers = {e.get("tier") for e in route_state.spawns(sid) if e.get("epoch") == epoch and e.get("writer") is True}
    return {"sonnet", "opus"} <= tiers


def _verbose() -> bool:
    return os.environ.get("COST_ROUTER_VERBOSE_ROUTE", "").strip() == "1"


# "Workflow" starts agents from a script; an MCP tool may open a whole session (its name depends on the server).
SESSION_TOOL = (r"mcp__.+__(?:create|start|spawn|launch|new)_(?:\w+_)?sessions?")
# No possessive quantifier: Python 3.9 of macOS refuses one. Linear all the same: an escaped character outside a string is
# a token of its own (it opens no string), and a string is read as runs between escapes.
_SCRIPT_TOKEN = (r"\\.|//[^\n]*|/\*[\s\S]*?(?:\*/|\Z)"
                 r"|'(?P<a>[^'\\\n]*(?:\\.[^'\\\n]*)*)'|\"(?P<b>[^\"\\\n]*(?:\\.[^\"\\\n]*)*)\""
                 r"|`(?P<c>[^`\\]*(?:\\.[^`\\]*)*)`")
_MODEL_SETTING = (r"\?\s*\x01model\s*:"  # x ? 'model' : 'fable' sets nothing
                  r"|(?:\bmodel|\[\s*\x01model\s*\])\s*(?:(?:\?\?|\|\||&&)?=(?!=)|:)"
                  r"([^,;{}\n]*(?:\n\s*[^\s,;{}][^,;{}\n]*)?)")
_FABLE_ID = r"(?i)[\w.:/@\[\]-]*fable[\w.:/@\[\]-]*"
SCRIPT_MAX_BYTES = 1024 * 1024


def _script_sets_fable(code: str) -> bool:
    """A `model:` or `model =` in the code of a workflow script followed by a Fable name as a string. Comments and
    the text inside other strings (prompts, a commit trailer) are mentions. A model put together at run time is not
    seen: this stops an accident, not an author who hides it."""
    strings = []

    def token(m):
        if m.lastgroup is None:
            return " "  # a comment
        text = m[m.lastgroup]
        if text == "model":
            return "\x01model"  # a quoted key
        strings.append(text)
        return f"\x00{len(strings) - 1}\x00"

    code = re.sub(_SCRIPT_TOKEN, token, code, flags=re.S)
    return any(re.fullmatch(_FABLE_ID, strings[int(i)].strip())
               for m in re.finditer(_MODEL_SETTING, code) for i in re.findall("\x00(\\d+)\x00", m[1] or ""))


def _script_text(tool_input: dict) -> str:
    """The script of a Workflow call, which comes as text or as the path of a file. Empty when it cannot be read."""
    if isinstance(tool_input.get("script"), str):
        return tool_input["script"][:SCRIPT_MAX_BYTES]
    try:
        with open(str(tool_input["scriptPath"]), "rb") as fh:  # str: a number would open one of this hook's own streams
            return fh.read(SCRIPT_MAX_BYTES).decode("utf-8", errors="replace")
    except (KeyError, OSError, ValueError):
        return ""


def _sets_fable(value, key: str = "") -> bool:
    """A Fable model as the value of a `model` field anywhere in a tool input, or set in its script."""
    if isinstance(value, dict):
        return any(_sets_fable(v, str(k)) for k, v in value.items())
    if isinstance(value, list):
        return any(_sets_fable(v, key) for v in value)
    if not isinstance(value, str):
        return False
    if key in ("script", "scriptPath"):
        return _script_sets_fable(_script_text({key: value}))
    return key.lower().endswith("model") and bool(re.fullmatch(_FABLE_ID, value.strip()))


def _agents_elsewhere(data: dict, off: bool) -> int:
    """A Workflow call or a new session: agents this hook never sees one by one. A literal Fable model is refused;
    otherwise one line reminds the caller to name the models, because what names none runs on the session's own."""
    tool_input = data.get("tool_input") if isinstance(data.get("tool_input"), dict) else {}
    if _sets_fable(tool_input):
        print(json.dumps({"hookSpecificOutput": {
            "hookEventName": "PreToolUse", "permissionDecision": "deny",
            "permissionDecisionReason": "cost-router: this call sets a Fable model; only the fable-consultant agent runs on"
                                        " Fable, through the Agent tool. Name opus, sonnet or haiku instead."}}))
        return 0
    if off:
        return 0
    workflow = data["tool_name"] == "Workflow"
    named = not workflow and tool_input.get("model")
    try:
        import route_state  # noqa: E402
        reason = (LOCAL_ONLY_REASON if _owner_keeps_it_here(route_state, route_state.load(data.get("session_id")))
                  else MARKED_LOCAL_REASON if _marked_local(route_state, tool_input) else None)
        if reason:
            print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny",
                                                     "permissionDecisionReason": reason}}))
            return 0
        tid = str(data.get("tool_use_id") or "")
        if not named and tid and route_state.seen_event(data.get("session_id"), "models:" + tid):
            return 0  # the other copy of this hook (project, installed) has said it
    except Exception:
        pass
    if named:
        return 0
    inherited = "this session's model, Fable" if _session_is_fable(data) else "the model of this session"
    line = (f"cost-router: name a model for every agent() of the workflow (haiku look-up, sonnet implementation, opus"
            f" review); without one it runs on {inherited}." if workflow else
            f"cost-router: this call names no model; the new session may run on {inherited}. Name one.")
    script = _script_text(tool_input) if workflow else ""
    if script and "agentType" not in script:
        line += (" Name an agentType too: Explore, vault-worker, vault-reviewer, or workflow-step for any other step. Without"
                 " one an agent carries every tool and skill of this session through each request, up to 60,000 tokens.")
    print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "additionalContext": line}}))
    return 0


def _main() -> int:
    off = False
    try:  # COST_ROUTER_OFF=1: equal-arm benchmarks / owner kill switch: efficiency behaviour only, see below
        import route_state as _rs  # noqa: E402
        off = _rs.disabled_by_env()
    except Exception:
        pass
    try:
        data = _rs.read_payload()  # without lib/ this fails too: nothing could be checked, so nothing is spawned
    except Exception:
        if off:
            return 0
        print("cost-router: invalid Agent hook input; blocking spawn", file=sys.stderr)
        return 2
    if not data:
        if off:
            return 0
        print("cost-router: Agent hook input must be a JSON object; blocking spawn", file=sys.stderr)
        return 2
    tool = data.get("tool_name")
    if tool == "Workflow" or isinstance(tool, str) and tool.startswith("mcp__") and re.fullmatch(SESSION_TOOL, tool):
        return _agents_elsewhere(data, off)
    if tool not in SPAWN_TOOLS:
        return 0
    tool_input = data.get("tool_input")
    if not isinstance(tool_input, dict):
        if off:
            return 0
        print("cost-router: malformed Agent tool input; blocking spawn", file=sys.stderr)
        return 2
    stype = str(tool_input.get("subagent_type") or "").strip().lower()
    if stype not in (FABLE_CONSULTANT, FABLE_EXECUTOR) and _requests_fable(os.environ.get("CLAUDE_CODE_SUBAGENT_MODEL")):
        # CLAUDE_CODE_SUBAGENT_MODEL may override ANY model key (tool_input.model, frontmatter, our own rewrite), so
        # rewriting `model` cannot keep a non-consultant spawn off Fable: deny it, also under COST_ROUTER_OFF
        print("cost-router: CLAUDE_CODE_SUBAGENT_MODEL resolves to a Fable model and overrides every model setting; "
              "only the pinned fable-consultant and the gated fable-executor may run on Fable. Unset CLAUDE_CODE_SUBAGENT_MODEL (or set it to a "
              "non-Fable model); blocking spawn", file=sys.stderr)
        return 2
    agent_frontmatter = (
        _agent_frontmatter(stype)
        if stype in (FABLE_CONSULTANT, FABLE_EXECUTOR) or stype in PRIVILEGED_AGENTS or not tool_input.get("model")
        else None
    )
    pinned_agents = _pinned_agent_hashes()
    agent_path = _agent_resolve(stype)[1] if (pinned_agents is not None and agent_frontmatter) else None
    frontmatter_model = agent_frontmatter.get("model") if agent_frontmatter else None
    fable_sensitive = (
        stype in (FABLE_CONSULTANT, FABLE_EXECUTOR)  # the executor gate below also runs under COST_ROUTER_OFF
        or _requests_fable(tool_input.get("model"))
        or _requests_fable(frontmatter_model)
        or _requests_fable(os.environ.get("CLAUDE_CODE_SUBAGENT_MODEL"))  # the env override beats every model key
        or ((_is_inherit(tool_input.get("model")) or _is_inherit(frontmatter_model)) and _session_is_fable(data))
        # no model in tool_input and none in the agent frontmatter (general-purpose, built-ins, project agents without
        # `model:`): the subagent inherits the session model, exactly like `inherit`
        or (not tool_input.get("model") and not frontmatter_model and _session_is_fable(data))
    )
    if off and not fable_sensitive:
        return 0  # COST_ROUTER_OFF: no routing, no state, no output; only the Fable guard below still runs
    definition_note = None
    broken = [] if stype in FABLE_AGENTS or (tool_input.get("model") and stype not in PRIVILEGED_AGENTS) else _broken_agent_files()
    if pinned_agents is None:
        if stype in (FABLE_CONSULTANT, FABLE_EXECUTOR):
            print("cost-router: agents.pinned.json is missing (the pinned sha256 of the agent definitions): cannot "
                  f"validate the {stype} definition; blocking spawn (run install.py from the trusted checkout)",
                  file=sys.stderr)
            return 2
        mismatch = ("agents.pinned.json is missing, so the definition of agent "
                    f"{stype!r} cannot be checked") if stype in PRIVILEGED_AGENTS else None
    else:
        mismatch = _definition_mismatch(stype, agent_frontmatter, agent_path, pinned_agents)
        if not mismatch and (stype in PRIVILEGED_AGENTS or fable_sensitive):
            mismatch = _project_override_problem(
                pinned_agents, {stype} | ({FABLE_CONSULTANT} if fable_sensitive else set()),
                every_file=stype in FABLE_AGENTS)
    if mismatch:
        if fable_sensitive:
            contract = ("; the definition also violates the read-only agent contract"
                        if stype == FABLE_CONSULTANT and not _valid_fable_consultant_frontmatter(agent_frontmatter) else "")
            print(f"cost-router: {mismatch}{contract}; blocking a Fable-sensitive spawn (reinstall cost-router from the "
                  "trusted checkout, or remove the project override)", file=sys.stderr)
            return 2
        definition_note = (f"cost-router: {mismatch}; its body is not trusted: the model stays on the route/Opus floor"
                           " and the installed definition is the reference")
    elif broken:
        definition_note = _repair_note(broken)
    if stype == FABLE_CONSULTANT and not _valid_fable_consultant_frontmatter(agent_frontmatter):
        print("cost-router: fable-consultant definition is missing or violates the read-only agent contract; blocking spawn",
              file=sys.stderr)
        return 2
    try:
        from route import _load_router, is_shadowed, policy_path  # noqa: E402
        if is_shadowed(Path(__file__)) and _user_agent_hook_is_registered():
            verdict, why = _shadow_verdict(Path(__file__))
            if verdict == "defer":
                return 0
            print(f"cost-router: registered user-scope Agent hook is stale ({why}); run "
                  "`python .claude/skills/cost-router/install.py` from the updated checkout before spawning agents",
                  file=sys.stderr)
            return 2
    except Exception:
        if fable_sensitive or broken:
            print("cost-router: cannot validate Fable routing; blocking spawn", file=sys.stderr)
            return 2
        return 0
    if stype == FABLE_EXECUTOR:
        return _fable_executor_gate(data, tool_input, agent_frontmatter, agent_path, pinned_agents, off)
    try:
        mod = _load_router()
        policy = mod.ClaudeModelPolicy.from_file(policy_path())
        target, d = choose(policy, mod, tool_input, data)
        import route_state  # noqa: E402
        sid = data.get("session_id")
        state = route_state.load(sid) or {}
        session, source = route_state.resolve_session_model_ex(sid, data, data.get("transcript_path"))
        told = session
        if source not in ("payload", "transcript", "stored", "env"):
            session = None  # MED-C: a settings-file model is a guess -> unknown session, fail closed (R5)
        reviewer = _opus_floor_type(stype)
        agent_default = _agent_default_model(stype, data)
        target, deny, pnote = apply_session_policy(policy, d, reviewer, target, tool_input, session,
                                                   state.get("escalation_authorized") is True,
                                                   agent_default=agent_default, stype=stype)
        given = tool_input.get("model")
        if not deny:
            target = _never_fable(policy, stype, target, given, agent_default, told, bool(broken))
        if target and given is not None and _resolve_model(policy, given) == target:
            target = given  # same tier: keep the owner's spelling (`opus[1m]`, a dated id), no rewrite
    except Exception:
        if fable_sensitive or broken:
            print("cost-router: Fable routing policy unavailable; blocking spawn", file=sys.stderr)
            return 2
        target, d, deny, pnote = None, None, None, None  # fail open: only the Vault-router gate still applies
        policy, session = None, None
    if deny:
        print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny",
                                                 "permissionDecisionReason": deny}}))
        return 0
    if pnote and pnote.startswith("escalated "):
        try:  # informational only: a receipt is forgeable by the main session and never grants anything
            import check  # noqa: E402
            failed = check.last_failing(data.get("session_id"))
            if failed:
                pnote += f"; after failed check {failed['label'][:40]} exit={failed['exit']}"
        except Exception:
            pass
    if definition_note:
        pnote = "; ".join(x for x in (pnote, definition_note) if x)
    if d is not None:
        _note_spawn(d, _orders_a_live_step(policy, mod, d, tool_input), _orders(mod, tool_input))
    reason = None if off else gate_and_mark(data)  # OFF: no Vault-router gate, no delegation marker
    if reason:
        print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "permissionDecision": "deny",
                                                 "permissionDecisionReason": reason}}))
        return 0
    _record_real_spawn(data, stype, policy, target, tool_input, session)
    if d is None:
        return 0
    if target == "fable" and stype == FABLE_CONSULTANT and not tool_input.get("model"):
        # The Agent tool schema accepts only the short "fable" alias. Keep the
        # exact claude-fable-5-2 pin in the consultant's frontmatter instead of
        # injecting an invalid full model ID into updatedInput.model.
        ctx = "\n".join(x for x in (pnote, _VERIFIER_NOTE, _ROUTER_NOTE if _verbose() else "") if x)
        if ctx:
            print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "additionalContext": ctx}}))
        return 0
    if not target or target == tool_input.get("model"):
        ctx = "\n".join(x for x in (pnote, _VERIFIER_NOTE, _ROUTER_NOTE if _verbose() else "") if x)
        if ctx:
            print(json.dumps({"hookSpecificOutput": {"hookEventName": "PreToolUse", "additionalContext": ctx}}))
        return 0
    floored = any(r.startswith("risk_floor:") for r in d.applied_rules)
    deferred = any(r.startswith("risk_floor_deferred") for r in d.applied_rules)
    tag = ", risk floor" if floored else (", risk floor on the Opus reviewer, not this worker" if deferred else "")
    before = tool_input.get("model") or "agent default"
    note = f"cost-router: subagent model {before} -> {target} (class {d.task_class}{tag})"
    ctx = "\n".join(x for x in (note + ".", _ROUTER_NOTE if _verbose() else "", _VERIFIER_NOTE, pnote) if x)
    updated = dict(tool_input)
    updated["model"] = target
    print(json.dumps({"hookSpecificOutput": {
        "hookEventName": "PreToolUse",
        "permissionDecision": "allow",
        "permissionDecisionReason": note + (f"; {_ROUTER_NOTE}" if _ROUTER_NOTE else "") + (f"; {pnote}" if pnote else ""),
        "updatedInput": updated,
        # the policy note is always visible, and so is a change of the model the caller asked for
        **({"additionalContext": ctx} if (_verbose() or pnote or _VERIFIER_NOTE or tool_input.get("model") is not None) else {}),
    }}))
    return 0


def main() -> int:
    try:
        return _main()
    except Exception as exc:
        print(
            f"cost-router: unexpected error while validating Agent spawn ({type(exc).__name__}); blocking spawn",
            file=sys.stderr,
        )
        return 2


if __name__ == "__main__":
    raise SystemExit(main())
