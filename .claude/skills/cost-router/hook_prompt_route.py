#!/usr/bin/env python3
"""UserPromptSubmit hook for the cost-router skill.

Reads the hook JSON on stdin, classifies what the owner typed with the routing policy and injects one short line of
`additionalContext`: the class, the subagent and the model the policy recommends, the specialist and a pending review.
The line is printed only when it differs from the previous prompt's, on risk >= high or with
COST_ROUTER_VERBOSE_ROUTE=1. Any internal error exits 0 with no output: this hook must never block a prompt.

It also persists the route to ~/.claude/cache/cost-router/route-<session_id>.json (lib/route_state.py)
so the PreToolUse hooks can make it binding:
- a trivial prompt (continua, ok) keeps the current route: it continues that task. A prompt of 2-3 words and the
  arguments of a slash command start a new route only when they name a task class or a high risk;
- "#direct" as the first or last word of the FIRST line stores subagent null (owner override: the main session does
  the work itself); "#escalate" in the same places authorizes a stronger tier for this prompt; "#local" says that the
  work of this session is private until the owner types "#cloud", which allows cloud agents whatever the words say
  ("#local" wins over it);
- text that the harness wraps in an envelope (an event, a message of another agent) is not the owner's: see
  hook_shared.owner_text();
- work that must stay on this machine gets no subagent, because every subagent is a cloud model;
- a follow-up of fewer than four words keeps #direct, #cloud and the privacy of the prompt it continues, also when it
  starts a route of its own. A slash command never starts a binding route: it runs in the main session.

Once the main transcript's context (last assistant usage, lib/transcript_usage.py) exceeds
MAIN_WARN_TOKENS (250k; env COST_ROUTER_MAIN_MAX_TOKENS) every prompt, trivial ones included, also
gets a reminder to write the checkpoint and continue in a new session with /clear.
"""
from __future__ import annotations

import hashlib
import json
import os
import re
import sys
from dataclasses import replace
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent / "lib"))

LOCAL_CLASSES = {"summarize"}  # text in -> short text out: work a local model does well
MAIN_WARN_TOKENS = 250_000  # env COST_ROUTER_MAIN_MAX_TOKENS
MAX_SPEC = 32  # specialist ids kept in the state; more than the registry holds local_only entries
MAX_LINE = 120
TRIVIAL = {"da", "nu", "yes", "no", "ok", "continua", "continue", "merci", "thanks", "mulțumesc", "multumesc"}


def owner_language() -> str:
    """The owner's reply language from ~/.claude/settings.json (`language`), or '' when unset."""
    try:
        value = json.loads((Path.home() / ".claude" / "settings.json").read_text(encoding="utf-8")).get("language")
    except Exception:
        return ""
    return value.strip() if isinstance(value, str) else ""


def main_context_warning(data: dict) -> str:
    """A reminder once the main transcript carries more than MAIN_WARN_TOKENS of context (owner rule:
    one task per session; at a milestone write the checkpoint and start the next phase with /clear)."""
    try:
        import os
        from transcript_usage import context_tokens  # noqa: E402
        limit = int(os.environ.get("COST_ROUTER_MAIN_MAX_TOKENS", "") or MAIN_WARN_TOKENS)
        tokens = context_tokens(data.get("transcript_path")) if data.get("transcript_path") else None
    except Exception:
        return ""
    if not tokens or tokens <= limit:
        return ""
    return (f"cost-router: this main transcript carries ~{tokens // 1000}k context tokens (> {limit // 1000}k), re-read"
            " on every call. At the next milestone write the checkpoint"
            " 00_GOVERNANCE/coordination/tasks/todo-claude-<task>.md (task, branch/PR, done, next, key files)"
            " and start the next phase in a new session with /clear from that checkpoint.")


def _emit(ctx: str) -> None:
    print(json.dumps({"hookSpecificOutput": {"hookEventName": "UserPromptSubmit", "additionalContext": ctx}}))


_ROUTING: list = []


def routing():
    """(router module, policy), loaded once per run."""
    if not _ROUTING:
        import route  # noqa: E402
        _ROUTING.append(route.routing())
    return _ROUTING[0]


NO_SAME_TIER_CLASSES = {"review", "design", "frontier"}


def _risk_of(d) -> str:
    risk = ""
    for rule in getattr(d, "applied_rules", ()):  # risk_detected:high(..), risk_floor[_deferred..]:critical->opus
        m = re.match(r"risk_(?:detected|floor\w*):(high|critical)\b", str(rule))
        if m and (m.group(1) == "critical" or not risk):
            risk = m.group(1)
    return risk


def resolve_model(data: dict) -> str | None:
    """Session model for this prompt (stored for the PreToolUse hooks); None when unknown. Never raises."""
    try:
        import route_state  # noqa: E402
        return route_state.resolve_session_model(data.get("session_id"), data, data.get("transcript_path"))
    except Exception:
        return None


def is_same_tier(session_model, d) -> bool:
    """True when the session model's tier equals the route's tier on a class that needs no stronger/independent
    model (not review/design/frontier) and risk < high: delegating would only add overhead."""
    try:
        if not session_model or not d.subagent or d.task_class in NO_SAME_TIER_CLASSES or _risk_of(d):
            return False
        sys.path.insert(0, str(Path(__file__).resolve().parent))
        from hook_enforce_route import _tier  # noqa: E402
        _mod, policy = routing()
        s_tier, r_tier = _tier(policy, session_model), _tier(policy, d.model)
        return bool(s_tier and r_tier and policy.rank(s_tier) == policy.rank(r_tier))
    except Exception:
        return False


def sync_escalation(data: dict, flag: bool) -> None:
    """A prompt that is not routed (short/trivial/slash) still moves the per-prompt flag on the current state."""
    try:
        import route_state  # noqa: E402
        sid = data.get("session_id")
        state = route_state.load(sid) if sid else None
        if state is not None and bool(state.get("escalation_authorized")) != flag:
            state["escalation_authorized"] = flag
            route_state.save(sid, state)
    except Exception:
        pass


def earlier(data: dict) -> dict:
    """The route state that a follow-up continues; {} when there is none."""
    try:
        import route_state  # noqa: E402
        return route_state.load(data.get("session_id")) or {}
    except Exception:
        return {}


def renew_epoch(data: dict, prompt: str, esc: bool, local_only: bool = False, cloud_ok: bool = False,
                local_mark: bool = False, new_work: bool = False) -> bool:
    """A follow-up ("continua", a short prompt that names no work) keeps the current route, but it is a NEW owner
    prompt: route_state.reset() gives it a fresh epoch and call budget, and the check/spawn failure ladder of the
    previous prompt no longer counts for the fable-executor gate. The local_only scan of the prompt is merged into
    `spec`, an order to keep the work on this machine takes the subagent away, #cloud lifts such an order. So does
    `new_work` after a look-up: "fa asta" is no work for the agent that found the buttons. No state yet: an unrouted
    one is written so the scan is still recorded. True when all of it is on disk. Never raises."""
    try:
        import route_state  # noqa: E402
        sid = data.get("session_id")
        if not sid:
            return False
        hits = _local_only(prompt)
        with route_state.state_lock(sid):
            state = route_state.load(sid)
            if state is None:
                return persist(data, prompt, None, spec=hits, esc=esc, followup=True, local_only=local_only,
                               cloud_ok=cloud_ok, local_mark=local_mark)
            old = state.get("spec") if isinstance(state.get("spec"), list) else []
            state.update(escalation_authorized=esc,
                         followup=True,  # gate (i): a short/slash/trivial prompt never authorizes the fable-executor
                         spec=([str(x)[:40] for x in old if x] + [x for x in hits if x not in old])[:MAX_SPEC])
            if local_only or cloud_ok:
                state.update(local_only=local_only, cloud_ok=not local_only, local_mark=local_mark)
            if local_only or new_work and state.get("task_class") in ("explore", "summarize"):
                state["subagent"] = None
            return route_state.reset(sid, state)
    except Exception:
        sync_escalation(data, esc)
        return False


# After a look-up a short message made of these words alone, or one that begins with a look-up verb, goes on with it. Any
# other one ("fa asta", "do it", "da", "commit si push", "repara-le") starts the work that it was for, which is nothing for
# the agent that only looks: to insist on that agent would refuse the owner's own order.
GOES_ON = frozenset("ok okay bine super perfect bravo multumesc mersi merci mult frumos thanks thank you very much nice great "
                    "next continua continue mai departe more go on inca again restul rest urmatorul si and the nu no".split())
LOOKS = frozenset("vezi cauta uita arata citeste listeaza explica detaliaza look check find show read search list explain".split())


def starts_work(text: str) -> bool:
    from privacy_signals import fold  # noqa: E402
    words = re.findall(r"[^\W_]+", fold(text))
    return "?" not in text and not GOES_ON.issuperset(words) and words[0] not in LOOKS


def persist(data: dict, prompt: str, d=None, direct: bool = False, same_tier: bool = False, spec=(),
            esc: bool = False, followup: bool = False, local_only: bool = False, cloud_ok: bool = False,
            local_mark: bool = False) -> bool:
    """Write the session's route state; True when it is on disk. Never raises. `followup` marks a short prompt or a slash
    command, which may start a route but never authorizes the fable-executor (gate (i) of hook_agent_model). `spec`: the
    specialist ids hinted for this prompt (lead, overlay), so that the same gate can refuse a prompt of a local_only one.
    `local_only`: the owner wants this work to stay on the machine; `cloud_ok`: #cloud says that it may leave;
    `local_mark`: the owner typed #local, which holds for the next prompts too."""
    try:
        import route_state  # noqa: E402
        sid = data.get("session_id")
        if not sid:
            return False
        digest = hashlib.sha256(prompt.encode("utf-8", "replace")).hexdigest()[:16]
        if d is None:  # "#direct" or the router failed: no enforcement rather than a stale one
            state = route_state.new_state("direct" if direct else "unrouted", None, None, digest, direct=direct)
        else:
            state = route_state.new_state(d.task_class, d.model, d.subagent, digest, direct=direct)
        state["escalation_authorized"] = esc  # this prompt epoch only
        state["spec"] = [str(x)[:40] for x in spec if x][:MAX_SPEC]
        if followup:
            state["followup"] = True
        if local_only:
            state["local_only"] = True
        elif cloud_ok:
            state["cloud_ok"] = True
        if local_mark:
            state["local_mark"] = True
        if d is not None:
            state["risk"] = _risk_of(d)
        if same_tier and not state.get("direct"):
            state["same_tier"] = True  # telemetry keeps `subagent`; enforcement is advisory
        return route_state.reset(sid, state)
    except Exception:
        return False


def pick_specialist(prompt: str, d):
    """Advisory specialist hint from the compiled registry (lib/specialists.py); None on any failure (fail open).
    It never feeds the tools or the Fable guard; what it may change in the route is in for_main_session()."""
    try:
        from specialists import select  # noqa: E402
        return select(prompt, d.task_class)
    except Exception:
        return None


def for_main_session(d, sel, text: str = ""):
    """The route when the chosen specialist is a skill that runs in the main session (a trusted registry entry without
    a subagent_type), else None. The route's subagent has no Skill tool, so the work stays here, on a model that is at
    least the specialist's minimum tier: raised, never lowered, and never to a model reserved for a consultant.
    A review of a program, a change or their security keeps its independent reviewer, who reads the skill named beside
    it: the same rule as in routing/unified_route.py."""
    try:
        if not isinstance(sel, dict) or sel.get("subagent_type") or sel.get("kind") == "external":
            return None
        from specialists import load  # noqa: E402
        entry = (load() or {}).get(sel["id"])
        if not entry or entry.get("untrusted"):
            return None  # a hint from a user-scope sidecar never changes the route
        router, policy = routing()
        runs = (entry.get("authority") or {}).get("execute")
        if d.task_class == "review" and d.subagent and (runs or policy.intent.names_work(router.fold_text(text))):
            return None
        lowest = (sel.get("tier") or [d.model])[0]
        model = policy.max_tier(d.model, lowest) if lowest in policy.models and lowest != "fable" else d.model
        spec = policy.models[model]
        effort = d.effort if d.effort in spec.effort_levels else spec.default_effort
        return replace(d, subagent=None, model=model, model_id=spec.model_id, effort=effort)
    except Exception:
        return None


def _local_only(prompt: str) -> list:
    """Ids of the trusted local_only (privacy) specialists triggered anywhere in the prompt; [] on any failure (the
    fable-executor gate re-scans the brief against the installed registry and fails closed without one)."""
    try:
        from specialists import local_only_hits  # noqa: E402
        return list(local_only_hits(prompt))
    except Exception:
        return []


def _route_changed(data: dict, d, risky: bool, same_tier: bool = False, spec: str = "", direct: bool = False) -> bool:
    """True when the route line must be printed: first prompt of the session, a changed (class, model, subagent),
    risk >= high. Records the signature. COST_ROUTER_VERBOSE_ROUTE=1 never reaches here (always prints)."""
    try:
        import route_state  # noqa: E402
        sid = data.get("session_id")
        sig = (f"{d.task_class}|{d.model}|{None if direct else d.subagent}" + ("|same" if same_tier else "")
               + (f"|{spec}" if spec else ""))
        if not sid:
            return True
        same = route_state.last_route_sig(sid) == sig
        route_state.set_last_route_sig(sid, sig)
        return risky or not same
    except Exception:
        return True


def compact_line(d, skill: str, same_tier: bool, spec: str, lang: str, direct: bool = False) -> str:
    """The default route line, at most MAX_LINE characters. What is dropped first when it is too long: the word
    "subagent", the language, then the end of the route itself; never the specialist or the pending review."""
    risk = f" risk={_risk_of(d)}" if _risk_of(d) else ""
    verify = " verify=vault-reviewer" if d.verifier_model else ""
    spec, lang = f" {spec}" if spec else "", f" lang={lang}" if lang else ""
    if same_tier:
        heads = [f"{d.task_class} same tier ({d.model}): direct work ok"]
    elif d.subagent and not direct:
        heads = [f"{d.task_class} -> {t}, {d.model}{risk}" for t in (f"{d.subagent} subagent", d.subagent)]
    else:
        heads = [f"{d.task_class} -> {f'main, load skill {skill} first' if skill else 'main'}, {d.model}{risk}"]
    for head, tail in [(h, spec + lang + verify) for h in heads] + [(heads[-1], spec + verify)]:
        line = f"cost-router: {head}{tail}"
        if len(line) <= MAX_LINE:
            return line
    return f"cost-router: {heads[-1]}"[:MAX_LINE - len(spec + verify)] + spec + verify


def local_line(task_class: str, local_mark: bool = False, saved: bool = True) -> str:
    """The route line of work that the owner wants on this machine only. It is printed on every such prompt. The other
    hooks know of it from the route state only: where that is not on disk, this line is all that is left."""
    if not saved:
        return (f"cost-router: {task_class} -> local only, NOT SAVED: no hook stops an agent, so start and message none;"
                " lib/local_llm.py")[:MAX_LINE]
    if local_mark:
        return (f"cost-router: {task_class} -> local only (#local on): no subagent/cloud model; lib/local_llm.py;"
                " owner's #cloud ends it")[:MAX_LINE]
    return (f"cost-router: {task_class} -> local only: no subagent or cloud model; use lib/local_llm.py; misread? owner"
            " writes #cloud")[:MAX_LINE]


def main() -> int:
    try:  # COST_ROUTER_OFF=1: equal-arm benchmarks / owner kill switch; no output, no state
        import route_state  # noqa: E402
        if route_state.disabled_by_env():
            return 0
        data = route_state.read_payload()
        from hook_shared import owner_marks, owner_text  # noqa: E402
        from privacy_signals import marked_local  # noqa: E402
        from route import decide, is_local_only, is_shadowed, one_line, unread_wish, without_command  # noqa: E402
        if not data or is_shadowed(Path(__file__)):
            return 0
        pid = str(data.get("prompt_id") or "")
        if pid and route_state.seen_event(data.get("session_id"), "prompt:" + pid):
            return 0  # the same prompt delivered twice: route and write state once
    except Exception:
        return 0
    prompt = str(data.get("prompt") or data.get("user_prompt") or "").strip()
    notes = [main_context_warning(data)]

    def say(line: str = "") -> int:
        out = " ".join(x for x in (line, *notes) if x)
        if out:
            _emit(out)
        return 0

    text, typed = owner_text(prompt)
    if prompt and not text:  # nobody typed this: keep the route state untouched
        return say("cost-router: synthetic turn (subagent/notification) - route unchanged")
    text, command = without_command(text)
    marks, mentioned = owner_marks(text, typed)
    direct, esc, local = "#direct" in marks, "#escalate" in marks, "#local" in marks or marked_local(text)
    cloud_ok = "#cloud" in marks and not local
    if local:
        mentioned -= {"#local"}
    if mentioned:
        notes.insert(0, "/".join(sorted(mentioned)) + " ignored: put it first or last on the first line")
    state = earlier(data)
    local_mark = not cloud_ok and (local and typed or state.get("local_mark") is True)
    local = local or local_mark
    words = [w for w in text.split() if w.lower().rstrip(".,:;!") not in marks]
    follows = len(words) < 4
    short = command or follows
    d = None
    if len(words) > 1 and text.lower().rstrip(".!") not in TRIVIAL:
        try:
            d = decide(text, using=routing())
            if cloud_ok and is_local_only(d):
                router, policy = routing()
                d = router.route(policy, text)  # the same decision without the reading of privacy
            local = local or is_local_only(d)
            if local and not is_local_only(d):
                d = decide(text, local_only=True, using=routing())
        except Exception:
            if not short:  # router error: the privacy scan still runs and is recorded
                saved = persist(data, prompt, direct=direct, spec=_local_only(prompt), esc=esc, local_only=local,
                                cloud_ok=cloud_ok, local_mark=local_mark)
                return say(local_line("this work", local_mark, saved) if local else "")
    if not local and not cloud_ok and unread_wish(text):
        notes.insert(0, "a privacy wish in the middle of this long text is not followed; if it is yours, write #local")
    before = state if follows else {}
    if not typed and text.startswith("<"):  # perhaps an event with a line after its closing tag: it never ends private work
        before = {"local_only": state.get("local_only")}
    if short and (d is None or (d.task_class not in routing()[1].task_classes and not _risk_of(d))):
        if direct:  # owner override, however short the prompt
            kept = not cloud_ok and before.get("local_only") is True
            saved = persist(data, prompt, direct=True, spec=_local_only(prompt), esc=esc, followup=True,
                            local_only=local or kept, cloud_ok=cloud_ok or before.get("cloud_ok") is True, local_mark=local_mark)
        else:  # route kept; new prompt epoch + local_only scan (M12)
            saved = renew_epoch(data, prompt, esc, local, cloud_ok, local_mark, typed and not command and starts_work(text))
        # the size reminder applies to a follow-up too
        return say(local_line("this work", local_mark, saved) if local
                   else "cost-router: #cloud: agents may do this work" if cloud_ok else "")
    if not local and not cloud_ok:  # a follow-up that names its own work still continues the same prompt
        cloud_ok = before.get("cloud_ok") is True
        if before.get("local_only") is True:
            local, d = True, decide(text, local_only=True, using=routing())
    direct = direct or before.get("direct") is True
    if command:
        d = replace(d, subagent=None)
    sel = None if local else pick_specialist(text, d)  # a specialist is a cloud agent, or guides this session
    here = for_main_session(d, sel, text)
    skill = sel["id"] if here is not None else ""
    d = here or d
    session_model = resolve_model(data)  # also stored for the PreToolUse hooks
    same_tier = not direct and is_same_tier(session_model, d)
    spec_ids = [sel.get("id"), sel.get("overlay")] if isinstance(sel, dict) else []
    # a privacy (local_only) trigger anywhere in the prompt is recorded whatever the class (fable-executor gate)
    spec_ids += [x for x in _local_only(prompt) if x not in spec_ids]
    saved = persist(data, prompt, d, direct=direct, same_tier=same_tier, spec=spec_ids, esc=esc, followup=short,
                    local_only=local, cloud_ok=cloud_ok, local_mark=local_mark)
    verbose = os.environ.get("COST_ROUTER_VERBOSE_ROUTE", "").strip() == "1"
    if local and not saved:
        return say(local_line(d.task_class, saved=False))
    if local:
        why = "#local holds until the owner writes #cloud." if local_mark else "if that is a misreading, the owner writes #cloud."
        return say(f"{one_line(d)}; {why}" if verbose else local_line(d.task_class, local_mark))
    if not verbose:  # compact is the default (<=120 chars)
        try:
            from specialists import spec_token  # noqa: E402
            spec = spec_token(sel)
        except Exception:
            spec = ""
        lang = owner_language().split()
        changed = _route_changed(data, d, bool(_risk_of(d)), same_tier, spec, direct)  # same route: say nothing
        return say(compact_line(d, skill, same_tier, spec, lang[0][:8] if lang else "", direct) if changed else "")
    ctx = one_line(d) + "."
    lang = owner_language()
    if lang:  # the injected context is English; without this the reply drifts to English
        ctx += (f" Write to the owner in {lang}: replies, commit messages, PR titles, descriptions and comments."
                " Keep file contents and internal text in English: code, skills, prompts, .md files, subagent"
                " briefs, self check-ins.")
    if skill:
        ctx += f" Load the skill {skill} first and do the work in this session (subagents have no Skill tool)."
    if same_tier:
        ctx += f" Same tier as this session ({d.model}): direct work ok, no subagent needed."
    elif direct:
        ctx += " The owner wrote #direct: do the work in this session, no subagent needed."
    elif d.subagent:
        ctx += (f" Do the work in a subagent of any type ({d.subagent} fits); the Agent hook sets its model"
                f" to {d.model}. Keep only its conclusion in this session. Enforced: after 3 direct tool calls the main"
                " session must delegate (unless the Agent gate itself refused the spawn).")
    if sel:
        kind = {"agent": "agent", "overlay": "overlay skill"}.get(sel["kind"], "skill")
        who = (f"{sel['id']} (overlay) on {sel['subagent_type']}" if sel["kind"] == "overlay" and sel.get("subagent_type")
               else f"{sel['id']} ({kind})")
        ctx += (f" Specialist hint (advisory, from the registry): {who}"
                + (f" + overlay {sel['overlay']}" if sel.get("overlay") else "")
                + (f". Acceptance: {sel['acceptance']}" if sel.get("acceptance") else "."))
    if d.task_class in LOCAL_CLASSES and not d.verifier_model:
        try:
            from local_llm import probe  # noqa: E402
            p = probe()
        except Exception:
            p = {"reachable": False}
        model = (p.get("chosen") or {}).get("text") if p.get("reachable") else None
        if model:
            tool = Path(__file__).resolve().parent / "lib" / "local_llm.py"
            ctx += (f" Free local LLM available ({model}): run `python \"{tool}\" --file <path> \"<instruction>\"`"
                    " first; fall back to the subagent only on exit 3 or a wrong answer.")
    ctx += " Apply the cost-router skill: excerpts not whole files, prove before DONE."
    return say(ctx[:1000])


if __name__ == "__main__":
    try:
        code = main()
    except Exception:  # never in the way of a prompt
        code = 0
    raise SystemExit(code)
