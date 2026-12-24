#!/usr/bin/env python3
"""Antigravity lifecycle hook of `cost-router` (SessionStart, PreInvocation, PreToolUse).

Routing: names the route of each prompt, asks for the vault router before a gated class is delegated, limits resumes,
and enforces that subagents spawned via `invoke_subagent` ALWAYS use a different (cheaper/lighter) model tier
(`flash_lite` or `flash`) than the main chat model (`pro` / `inherit`), whatever name the heavy model was given by.
Work that must stay on this machine starts no subagent and sends none a message: they all run on cloud models.
Guard: in the vault's own checkout every tool call goes to `.agents/hooks/vault_hook.py` first; what it denies or
asks about is answered before any routing. A copy installed elsewhere only routes.
Stdlib only; exits 0. A routing error lets the call through, a guard that cannot answer does not (`_guard_answer`).
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
import os
import re
import shlex
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
REPO = HERE.parents[2]
sys.path.insert(0, str(HERE / "lib"))

import hook_shared  # noqa: E402
import privacy_signals  # noqa: E402
import repo_map  # noqa: E402
import route  # noqa: E402
import route_state  # noqa: E402
import transcript_usage  # noqa: E402

MAIN_CONTEXT_WARN_TOKENS = 250_000
MAX_RESUMES_PER_AGENT = 1
MAX_SUBAGENT_CONTEXT_TOKENS = 150_000

# Main chat runs on the primary model (`pro`); subagents MUST use a different model (`flash_lite` / `flash`).
MAIN_CHAT_MODELS = frozenset({"inherit", "pro"})
SUBAGENT_MODEL_BY_CLASS = {
    "summarize": "flash_lite",
    "mechanical": "flash_lite",
    "explore": "flash_lite",
    "implement": "flash",
    "review": "flash",
    "design": "flash",
    "frontier": "flash",
}

READONLY_AGY_AGENTS = frozenset({
    "research",
    "explore",
    "agentic_workflow_orchestrator",
})

HEAVY_TIERS = frozenset({"opus", "fable"})  # of the catalogue's tier_map: what the main chat may run on
ROUTER_COMMAND = 'python -m cognitive_core.route_cli advise --goal "<task>"'
ROUTER_MODULES = ("cognitive_core.route_cli", "routing.route_cli")
# The options of `route` and `dispatch`: None takes no value, () any value. With another one the router only complains.
ROUTER_OPTIONS = {
    **dict.fromkeys(("--local-only", "--research", "--code-exec", "--visual", "--write", "--tool-use", "--verify",
                     "--execute")),
    **dict.fromkeys(("--goal", "--capability", "--runtime", "--agent", "--subagent", "--client", "--host", "--source-agent",
                     "--accept"), ()),
    "--risk": ("low", "medium", "high", "critical"), "--min-quality": ("light", "standard", "heavy", "frontier"),
}
ADVISE_OPTIONS = {"--goal": (), "--client": (), "--host": (), "--local-only": None}
ROUTE_TOOL = ("vault-memory", "vault_route")  # MCP server and tool
MAX_LOG_BYTES = 1_000_000
READ_TOOLS = frozenset({"read_file", "view_file", "list_dir", "grep_search", "find_by_name"})
# What the state may hold: the work stays on this machine, #cloud says it need not, the owner typed #local.
PRIVACY = ("local_only", "cloud_ok", "local_mark")
USE_LOCAL = "Use a model on this machine (lib/local_llm.py) without opening the private files here, or ask the owner"
LIFTED = "if that is a misreading, the owner writes #cloud as the first word of a prompt"


def _workspace_cwd(payload: dict) -> str:
    paths = payload.get("workspacePaths")
    if isinstance(paths, list) and paths and isinstance(paths[0], str) and paths[0].strip():
        return paths[0].strip()
    return str(payload.get("cwd") or os.getcwd())


def _session_id(payload: dict) -> str:
    return str(payload.get("conversationId") or payload.get("session_id") or "").strip()


def _transcript_path(payload: dict) -> str:
    return str(payload.get("transcriptPath") or payload.get("transcript_path") or "").strip()


def _read(prompt: str, typed: bool) -> tuple[str, set, bool]:
    """(the prompt without its slash command, the owner's marks in it, whether it gets no route of its own: a command, or
    fewer than four words beside the marks). #local counts in any text, the others only where the owner typed them."""
    text, command = route.without_command(prompt)
    marks = hook_shared.owner_marks(text, typed)[0]
    if privacy_signals.marked_local(text):
        marks.add("#local")
    words = [word for word in text.split() if word.lower().rstrip(".,:;!") not in marks]
    return text, marks, command or len(words) < 4


def _reads_private(text: str) -> bool:
    try:
        return route.reads_private(text)
    except Exception:  # without the router the marks still count
        return False


def _privacy(text: str, marks: set, typed: bool, state: dict, follows: bool) -> dict:
    """What the state will hold of PRIVACY. A typed #local holds until the owner types #cloud; everything else counts
    for this prompt and its short follow-ups."""
    if "#cloud" in marks and "#local" not in marks:
        return {"cloud_ok": True}
    if "#local" in marks and typed or state.get("local_mark"):
        return {"local_only": True, "local_mark": True}
    if "#local" in marks or _reads_private(text):
        return {"local_only": True}
    if not typed and text.startswith("<"):  # perhaps an event with a line behind it: it never ends private work
        return {"local_only": True} if state.get("local_only") else {}
    return {key: True for key in PRIVACY if state.get(key)} if follows else {}


def _digest(prompt: str) -> str:
    return hashlib.sha256(prompt.encode("utf-8", "replace")).hexdigest()[:16]


def _persist(session_id: str, prompt: str, privacy: dict, d=None, direct: bool = False) -> bool:
    """True when the state of the new prompt is on disk."""
    if not session_id:
        return False
    digest = _digest(prompt)
    if d is None:
        state = route_state.new_state("direct" if direct else "unrouted", None, None, digest, direct=direct)
    else:
        state = route_state.new_state(d.task_class, d.model, d.subagent, digest, direct=direct)
    return route_state.reset(session_id, {**state, **privacy})


def _note(session_id: str, state: dict, prompt: str, privacy: dict) -> bool:
    """Remember a prompt that gets no route of its own; the route and what was noted under it stay."""
    if not state:
        return _persist(session_id, prompt, privacy)
    kept = {k: v for k, v in state.items() if k not in ("warned", *PRIVACY)}  # the warning belongs to the prompt
    return route_state.save(session_id, {**kept, "prompt_hash": _digest(prompt), **privacy})


def _inject(text: str) -> dict | None:
    """One system message for the conversation (it stays in the history), or None."""
    return {"injectSteps": [{"systemMessage": {"systemMessage": text}}]} if text else None


def handle_session_start(payload: dict) -> dict | None:
    cwd = _workspace_cwd(payload)
    text = repo_map.get_map(Path(cwd))
    if not text:
        return None
    return _inject(text + "\nUse this map to jump to exact files (`read_file` with `StartLine`/`EndLine`); "
                   "do not scan the tree to rediscover layout.")


def _is_helper(payload: dict) -> bool:
    """True for a conversation that names another one as its root."""
    session_id, root = _session_id(payload), payload.get("rootConversationId")
    return bool(session_id) and isinstance(root, str) and root.strip() not in ("", session_id)


def _prompt_of(payload: dict) -> tuple[str, bool]:
    """(the prompt of this conversation, whether it was typed). "" for a turn nobody typed: it keeps the current
    route, and wrapped text never carries the owner's markers."""
    tpath = _transcript_path(payload)
    given = (payload.get("prompt"), payload.get("lastUserInput"))
    prompt = next((v.strip() for v in given if isinstance(v, str) and v.strip()), "")
    if not prompt and tpath:
        prompt = transcript_usage.last_user_prompt(tpath)
    return hook_shared.owner_text(prompt)


def _long_session_warning(payload: dict) -> str:
    tpath = _transcript_path(payload)
    tok = transcript_usage.context_tokens(tpath) if tpath else None
    if tok is None or tok < MAIN_CONTEXT_WARN_TOKENS:
        return ""
    return (
        f"cost-router: this main transcript carries ~{tok // 1000}k context tokens "
        f"(>= {MAIN_CONTEXT_WARN_TOKENS // 1000}k). At the next milestone write the checkpoint "
        "`00_GOVERNANCE/coordination/tasks/todo-antigravity-<task>.md` and recommend `/compact`."
    )


def _flag_warned(session_id: str) -> bool:
    state = route_state.load(session_id) if session_id else None
    return bool(state) and route_state.save(session_id, {**state, "warned": True})


def handle_pre_invocation(payload: dict) -> dict | None:
    """Runs before every model call: the route and the warning are injected once per prompt of the owner.
    Where that cannot be remembered, only the first call (`invocationNum` 0) is told."""
    session_id = _session_id(payload)
    if _is_helper(payload):
        return None
    prompt, typed = _prompt_of(payload)
    if not prompt:
        return None
    first = payload.get("invocationNum") in (None, 0)
    state = route_state.load(session_id) if session_id else None
    state = state or {}
    if state.get("prompt_hash") == _digest(prompt):  # known: only the limit may be new
        warning = "" if state.get("warned") else _long_session_warning(payload)
        return _inject(warning) if warning and (_flag_warned(session_id) or first) else None

    text, marks, follows = _read(prompt, typed)
    direct = "#direct" in marks
    privacy = _privacy(text, marks, typed, state, follows)
    private = "local_only" in privacy
    warning = _long_session_warning(payload)
    wish = ("cost-router: a privacy wish in the middle of this long text is not followed; if it is yours, write #local"
            if not privacy and route.unread_wish(text) else "")

    def tell(msg: str, saved: bool) -> dict | None:
        if saved and warning:
            _flag_warned(session_id)
        if private and not saved:  # the other events know of it from the state only
            msg = f"[cost-router:antigravity] local only, NOT SAVED: no hook stops a subagent, so start and message none. {USE_LOCAL}."
        return _inject(" ".join(filter(None, (msg, wish, warning)))) if saved or first else None

    ends = "#local holds: the owner's #cloud ends it" if "local_mark" in privacy else LIFTED
    brief = ""  # what a prompt without a route is told
    if private:
        brief = f"[cost-router:antigravity] local only: no subagent and no cloud model for this work. {USE_LOCAL}; {ends}."
    elif "#cloud" in marks:
        brief = "[cost-router:antigravity] #cloud: agents may do this work."

    if follows:
        return tell(brief, _persist(session_id, prompt, privacy, direct=True) if direct
                    else _note(session_id, state, prompt, privacy))
    try:
        d = route.decide(text, local_only=private)
        if "cloud_ok" in privacy and route.is_local_only(d):
            router, policy = route.routing()
            d = router.route(policy, text)  # the same decision without the reading of privacy
    except Exception:
        return tell(brief, _persist(session_id, prompt, privacy))

    saved = _persist(session_id, prompt, privacy, d, direct=direct)
    if private:
        msg = f"[cost-router:antigravity] {route.one_line(d)}; {ends}. "
    else:
        line, role = _shared_line(text, d, "cloud_ok" in privacy)
        # work that the shared router gives to a reviewer is no look-up, whatever its words say
        sub_model = SUBAGENT_MODEL_BY_CLASS.get("review" if role == "reviewer" else d.task_class, "flash")
        msg = (f"[cost-router:antigravity] {line} (subagent_model={sub_model}, distinct from main chat). "
                "Subagents MUST NOT use Model='inherit' or the main chat model; use 'flash' or 'flash_lite'. ")
    msg += (
        "Write to the owner in Romanian: replies, commit messages, PR titles, descriptions and comments. "
        "Keep file contents and internal text in English: code, skills, prompts, .md files, subagent briefs. "
        "Apply cost-router: read_file with StartLine/EndLine (excerpts not whole files), prove before DONE."
    )
    if not private and d.verifier_model:
        msg += " The sign-off stays in the main session: a reviewer subagent runs on the light tier."
    if (not private and not direct and d.task_class in route_state.VAULT_GATED_CLASSES
            and route_state.in_vault(payload)):
        msg += (f" Before a subagent other than `research`, call the tool vault_route or run `{ROUTER_COMMAND}` on its own,"
                " from the repository root, with the task filled in.")
    return tell(msg, saved)


def _in_vault_checkout() -> bool:
    return HERE == REPO / ".agents" / "skills" / "cost-router" and (REPO / "03_IMPLEMENTATION" / "packages").is_dir()


def _adapter():
    """The hook of the other programs, loaded from this repository, never from the workspace a payload names."""
    spec = importlib.util.spec_from_file_location("_vault_hook", REPO / ".agents" / "hooks" / "vault_hook.py")
    adapter = importlib.util.module_from_spec(spec)
    sys.modules[spec.name] = adapter
    spec.loader.exec_module(adapter)
    return adapter


def _shared_line(text: str, d, cloud_ok: bool) -> tuple[str, str]:
    """(the route line every runtime gets, the role in it), without a model name: the subagent's model is named by this
    hook. A copy installed outside the vault has no shared router and says the class alone, with no role."""
    try:
        if _in_vault_checkout():
            answer, render_line = _adapter().shared_route("antigravity", text, cloud_ok=cloud_ok)
            # "local" where this hook follows no privacy wish (one buried in a long text) would contradict its own line
            if answer.get("status") != "error" and answer.get("run_in") != "local":
                return render_line({**answer, "native_model": None}), str(answer.get("role") or "")
    except Exception:  # noqa: BLE001 - the plain line below still says what the work is
        pass
    return f"class={d.task_class} ({d.confidence})", ""


# A helper that is told it reviews, verifies or secures something judges, whatever its prompt says.
JUDGES = re.compile(r"(?<!p)review|verif|audit|secur|arc?hitect|recenz|pen-?test|red[ -]?team|judge|\bcritic(?:s|ul|ii)?\b", re.IGNORECASE)


def _what_is_asked(role: str, prompt: str) -> tuple[str, str]:
    """(the text a helper is judged by, what it asks for: "look-up", "judgement", "change", "doubtful" or ""). In the
    vault's own checkout the reader of the Claude Code hook leaves out the title and what a brief says about the helper's
    own temporary files. A copy installed elsewhere goes by the words of both."""
    if _in_vault_checkout():
        try:
            folder = str(REPO / ".claude" / "skills" / "cost-router" / "lib")
            if folder not in sys.path:
                sys.path.append(folder)  # last: modules of the same name are taken from beside this hook
            from brief_kind import read_brief
            reading = read_brief(route.routing()[0], {"description": role, "prompt": prompt})
            return reading.text.strip(), reading.kind or ("doubtful" if reading.doubtful else "")
        except Exception:  # noqa: BLE001 - the words still say what the work is
            pass
    return f"{role}\n{prompt}".strip(), ""


def _classify_subagent_entry(entry: dict, parent_state: dict | None) -> tuple[str, str]:
    """Return (task_class, agy_subagent_model). Never returns 'inherit' or the main chat 'pro' model."""
    role = str(entry.get("Role") or "").strip()
    text, kind = _what_is_asked(role, str(entry.get("Prompt") or "").strip())
    d = None
    if text:
        try:
            d = route.decide(text, for_subagent=True)
        except Exception:
            d = None
    if d:
        model = SUBAGENT_MODEL_BY_CLASS.get(d.task_class, "flash")
        if model == "flash_lite":  # a look-up by its words; risky ones and those a reviewer is due for are more than that
            risky = any(re.match(r"risk_(?:detected|floor\w*):(?:high|critical)\b", str(rule)) for rule in d.applied_rules)
            if (risky or kind in ("change", "judgement", "doubtful") or JUDGES.search(role)
                    or _shared_line(text, d, True)[1] == "reviewer"):
                model = SUBAGENT_MODEL_BY_CLASS["review"]
        return d.task_class, model
    if parent_state:
        t_cls = str(parent_state.get("task_class") or "implement")
        return t_cls, SUBAGENT_MODEL_BY_CLASS.get(t_cls, "flash")
    return "explore", SUBAGENT_MODEL_BY_CLASS["explore"]


def _heavy_models() -> dict:
    """{model name: is it a main chat model} from the runtime's catalogue: beside an installed package or in the
    vault. Empty when neither is there."""
    out: dict = {}
    for path in (HERE / "native_catalogue.json", REPO / "04_CONFIG" / "provider_native_catalogues.json"):
        try:
            data = json.loads(path.read_text(encoding="utf-8"))
            entries = [data["runtimes"][r] for r in ("antigravity", "gemini_cli")] if "runtimes" in data else [data]
            for entry in entries:
                for tier, name in entry["tier_map"].items():
                    out[name.casefold()] = out.get(name.casefold(), False) or tier in HEAVY_TIERS
        except Exception:
            continue
    return out


def _is_main_chat_model(value) -> bool:
    """True for `inherit`, `pro`, a heavy model of the catalogue in any case, and for a name nothing shows to be
    light: a model that is new to this file must not become the way around the rule."""
    name = str(value or "").strip().casefold()
    if not name or name in MAIN_CHAT_MODELS:
        return True
    known = _heavy_models().get(name)
    if known is not None:
        return known
    words = set(re.split(r"[^a-z0-9]+", name))
    return not words & {"flash", "lite"} or bool(words & {"pro", "ultra", "inherit"})


def _gate_state(payload: dict) -> dict | None:
    """The state a tool call is judged by. A helper's conversation has none on disk, so it is made from the
    helper's own prompt, for this call only."""
    session_id = _session_id(payload)
    state = route_state.load(session_id) if session_id else None
    if state or not _is_helper(payload):
        return state
    prompt, typed = _prompt_of(payload)
    text, marks, follows = _read(prompt, typed)
    private = "#local" in marks or _reads_private(text)  # a brief carries no #cloud of the owner
    if not prompt or follows and not private:
        return None
    try:
        d = route.decide(text)
        return {"task_class": d.task_class, "local_only": private, "direct": "#direct" in marks}
    except Exception:
        return None


def _stays_here(state: dict | None, args: dict) -> bool:
    """The owner's prompt or a text of the call keeps the work on this machine. After #cloud only the mark #local in a
    brief counts: the words are the ones the owner has already judged."""
    state, briefs = state or {}, list(route.texts(args))
    return bool(state.get("local_only") or any(map(privacy_signals.marked_local, briefs))
                or not state.get("cloud_ok") and any(map(privacy_signals.asks_for_local_only, briefs)))


def _handle_invoke_subagent(payload: dict, tool_args: dict) -> dict | None:
    if route_state.enforcement_disabled():
        return {"decision": "allow"}
    session_id = _session_id(payload)
    state = _gate_state(payload)
    if _stays_here(state, tool_args):  # before the shape of the arguments is looked at
        return {"decision": "deny", "reason": ("cost-router: this work must stay on this machine, and every subagent runs on a"
                                               f" cloud model. {USE_LOCAL}; {LIFTED}.")}

    # Support both native Antigravity single-subagent args and batch subagent lists
    subagents = tool_args.get("Subagents")
    is_batch = isinstance(subagents, list) and bool(subagents)
    if not is_batch:
        if not any(k in tool_args for k in ("Model", "TypeName", "Role", "Prompt")):
            return {"decision": "allow"}
        subagents = [tool_args]

    t_cls = str((state or {}).get("task_class") or "")
    routed = bool((state or {}).get("vault_routed")) or route_state.class_routed(session_id, t_cls)
    if (
        state
        and not state.get("direct")
        and t_cls in route_state.VAULT_GATED_CLASSES
        and route_state.in_vault(payload)
        and not routed
    ):
        all_readonly = all(
            str((s or {}).get("TypeName") or "").strip().lower() in READONLY_AGY_AGENTS
            for s in subagents
            if isinstance(s, dict)
        )
        if not all_readonly:
            return {
                "decision": "deny",
                "reason": (
                    f"cost-router: task class '{t_cls}' in AI_Memory_Vault needs the Vault router first. Call the tool "
                    f"vault_route of the MCP server vault-memory, or run `{ROUTER_COMMAND}` as a command of its own, from "
                    "the repository root, with the task filled in; then spawn the subagent again. A read-only `research` "
                    "subagent needs no route."
                ),
            }

    if session_id:
        route_state.mark(session_id, "delegated")

    changed = False
    new_subagents = []
    for item in subagents:
        if not isinstance(item, dict):
            new_subagents.append(item)
            continue
        updated = dict(item)
        _, rec_model = _classify_subagent_entry(updated, state)
        # Enforce non-main model: never allow 'inherit' or 'pro' (main chat model) on subagents
        if _is_main_chat_model(updated.get("Model")):
            updated["Model"] = rec_model
            if updated.get("Model") != item.get("Model"):
                changed = True
        new_subagents.append(updated)

    if changed:
        new_args = dict(tool_args)
        if is_batch:
            new_args["Subagents"] = new_subagents
        else:
            new_args["Model"] = new_subagents[0].get("Model", "flash")
        return {"decision": "allow", "overwrite": new_args}
    return {"decision": "allow"}


def _handle_send_message(payload: dict, tool_args: dict) -> dict | None:
    if route_state.enforcement_disabled():
        return {"decision": "allow"}
    session_id = _session_id(payload)
    tpath = _transcript_path(payload)
    recipient = str(tool_args.get("Recipient") or tool_args.get("to") or "").strip()

    # A helper's own message is not judged by privacy: it may be its report. Older versions of the program do not name the
    # root conversation; there only a message to the one that began this conversation is known to be a report.
    to_parent = bool(tpath) and transcript_usage.is_parent_session(tpath, recipient)
    state = route_state.load(session_id) or {}
    if not (_is_helper(payload) or recipient.lower() == "main" or to_parent):
        private = bool(state.get("local_only"))
        message = {key: value for key, value in tool_args.items() if key not in ("Recipient", "to")}
        if private or any(map(privacy_signals.marked_local, route.texts(message))):
            why = "this work must stay" if private else "#local in this message keeps its content"
            return {"decision": "deny", "reason": (
                f"cost-router: {why} on this machine, and the subagent it is for runs on a cloud model. Send it nothing."
                f" {USE_LOCAL}" + (f"; {LIFTED}." if private else "."))}
    if to_parent or not recipient:  # a report to the parent is no resume
        return {"decision": "allow"}

    agent_key = recipient
    tok = None
    if tpath:
        resolved = transcript_usage.resolve_subagent(tpath, recipient)
        if resolved is not None:
            agent_key, sub_jsonl = resolved
            tok = transcript_usage.context_tokens(sub_jsonl)

    step_idx = payload.get("stepIdx")
    if step_idx is None:
        step_idx = payload.get("step_index")
    used = route_state.resume_count(session_id, agent_key, current_step_idx=step_idx) if session_id else 0
    if tok is not None and tok > MAX_SUBAGENT_CONTEXT_TOKENS:
        return {
            "decision": "deny",
            "reason": (
                f"cost-router: subagent '{recipient}' already holds ~{tok // 1000}k context tokens "
                f"(> {MAX_SUBAGENT_CONTEXT_TOKENS // 1000}k). Start a fresh subagent with `invoke_subagent` "
                "seeded with a short checkpoint (<=40 lines) instead of growing its transcript."
            ),
        }
    if used >= MAX_RESUMES_PER_AGENT:
        return {
            "decision": "deny",
            "reason": (
                f"cost-router: subagent '{recipient}' was already resumed {used} time(s) "
                f"(max {MAX_RESUMES_PER_AGENT}). Start a fresh subagent with `invoke_subagent` "
                "seeded with a short checkpoint (<=40 lines)."
            ),
        }
    if session_id:
        route_state.record_resume(session_id, agent_key, step_idx=step_idx)
    return {"decision": "allow"}


def _is_router_call(command: str) -> bool:
    """True for ONE plain command that computes a route: `python -m cognitive_core.route_cli advise --goal "..."` (or
    `route`, `dispatch`, or `routing.route_cli` with its PYTHONPATH), optionally behind `env` and VAR=value. A command
    that only names the router, a chain, a pipe, or a call that would end in a usage error, is none."""
    if not command or len(command) > 2000 or any(part in command for part in ("\n", "\r", "`", "$(")):
        return False
    lexer = shlex.shlex(command, posix=True, punctuation_chars=";&|<>()")
    lexer.whitespace_split, lexer.escape, lexer.commenters = True, "", ""  # a backslash is a Windows path here
    try:
        words = list(lexer)
    except ValueError:  # an open quote
        return False
    if any(word and not word.strip(";&|<>()") for word in words):
        return False
    if words[:1] == ["env"]:
        words = words[1:]
    path = os.environ.get("PYTHONPATH", "")
    while words and re.match(r"[A-Za-z_][A-Za-z0-9_]*=", words[0]):
        path = words[0][11:] if words[0].startswith("PYTHONPATH=") else path
        words = words[1:]
    if not words or not re.fullmatch(r"(?:python[0-9.]*|py)(?:\.exe)?", re.split(r"[\\/]", words[0])[-1], re.I):
        return False
    words = words[1:]
    while words and re.fullmatch(r"-[IEsSBuq]+|-[0-9][0-9.]*", words[0]):
        words = words[1:]
    if len(words) < 3 or words[0] != "-m" or words[1] not in ROUTER_MODULES:
        return False
    if words[2] not in ("advise", "route", "dispatch"):
        return False
    if words[1] == "routing.route_cli" and not re.search(r"03_IMPLEMENTATION[\\/]packages", path):
        return False  # no such module
    return _is_goal(words[3:], ADVISE_OPTIONS if words[2] == "advise" else ROUTER_OPTIONS)


def _is_goal(options: list[str], known: dict) -> bool:
    """True when the router accepts these options and a real goal is among them."""
    goal, rest = "", list(options)
    while rest:
        name, glued, value = rest.pop(0).partition("=")
        allowed = known.get(name, False)
        if allowed is False or (allowed is None and glued):
            return False
        if allowed is None:
            continue
        if not glued:
            value = rest.pop(0) if rest else "--"
            if value.startswith("-"):  # the next option: this one has no value
                return False
        if allowed and value not in allowed:
            return False
        goal = value.strip() if name == "--goal" else goal
    return _is_task(goal)


def _is_task(goal: str) -> bool:
    return bool(goal) and not re.fullmatch(r"<[^<>]*>", goal)


def _runs_in_vault_root(payload: dict, tool_args: dict) -> bool:
    folder = tool_args.get("Cwd")
    if not isinstance(folder, str) or not folder.strip():
        return True  # the workspace itself
    root = route_state.project_dir(payload)
    return (root / folder.strip()).resolve() == root.resolve()


def _is_route_tool(name: str, args: dict) -> bool:
    """True for a call of the router tool of the server vault-memory with a real goal: a loaded tool carries the server
    in its name, `call_mcp_tool` carries both as values, under argument names that are not documented."""
    values, goal, rest = set(), "", [("", args)]
    while rest:
        key, value = rest.pop()
        if isinstance(value, str) and value.lstrip().startswith("{"):
            try:
                value = json.loads(value)
            except (ValueError, RecursionError):
                continue
        if isinstance(value, dict):
            rest.extend(value.items())
        elif isinstance(value, str) and key == "goal":
            goal = value.strip()
        elif isinstance(value, str):
            values.add(value)
    named = values.issuperset(ROUTE_TOOL) if name == "call_mcp_tool" else name == "mcp_{}_{}".format(*ROUTE_TOOL)
    return named and _is_task(goal)


def _open_gate(payload: dict) -> None:
    session_id = _session_id(payload)
    if session_id:
        route_state.mark(session_id, "vault_routed")
        state = _gate_state(payload)
        if state and state.get("task_class"):
            route_state.add_routed_class(session_id, str(state["task_class"]))


def _handle_run_command(payload: dict, tool_args: dict) -> dict | None:
    cmd = str(tool_args.get("CommandLine") or tool_args.get("command") or "").strip()
    if _is_router_call(cmd) and _runs_in_vault_root(payload, tool_args):
        _open_gate(payload)
    return {"decision": "allow"}


def _guard_answer(payload: dict | None) -> dict | None:
    """The integrity guard's answer to a tool call, or None where this file is not part of the vault's checkout.
    The adapter is loaded from this repository, never from the workspace the payload names."""
    if not _in_vault_checkout():
        return None
    try:
        return _adapter().answer_for("antigravity", "PreToolUse", payload)
    except (Exception, SystemExit) as exc:
        call = (payload or {}).get("toolCall")
        if isinstance(call, dict) and call.get("name") in READ_TOOLS:
            return {"decision": "allow"}
        return {"decision": "deny", "reason": f"vault hook: the integrity guard cannot be asked ({type(exc).__name__})."
                                              " Until it is repaired only reading is allowed; tell the owner."}


def handle_pre_tool_use(payload: dict) -> dict | None:
    tool_call = payload.get("toolCall")
    if isinstance(tool_call, dict):
        tool_name = str(tool_call.get("name") or "").strip()
        given = tool_call.get("args")
    else:
        tool_name = str(payload.get("tool_name") or "").strip()
        given = payload.get("tool_input")
    tool_args = given if isinstance(given, dict) else {}

    if tool_name in ("invoke_subagent", "send_message"):
        handle = _handle_invoke_subagent if tool_name == "invoke_subagent" else _handle_send_message
        return handle(payload, tool_args or {"input": given})  # a text or a list may carry a brief too
    if tool_name == "run_command":
        return _handle_run_command(payload, tool_args)
    if _is_route_tool(tool_name, tool_args):
        _open_gate(payload)
    return {"decision": "allow"}



def _is_redundant_global_hook(payload: dict, event: str) -> bool:
    """Returns True ONLY if this script is genuinely executing as the global hook
    (~/.gemini/config/...) AND the current workspace contains a verified, structurally
    valid, and runnable local .agents/hooks.json cost-router configuration FOR THE
    SPECIFIC EVENT BEING PROCESSED.
    """
    try:
        config_dir = Path.home() / ".gemini" / "config"
        this_file = Path(__file__).resolve()

        # Gate 1.1: Must genuinely run from global config directory
        config_resolved = config_dir.resolve()
        try:
            if not this_file.is_relative_to(config_resolved):
                return False
        except (ValueError, AttributeError):
            cfg_prefix = config_resolved.as_posix().rstrip("/") + "/"
            if not this_file.as_posix().lower().startswith(cfg_prefix.lower()):
                return False

        # Gate 1.2: Workspace path resolved safely
        raw_ws = _workspace_cwd(payload)
        if not raw_ws or not isinstance(raw_ws, str):
            return False
        ws_path = Path(raw_ws).resolve()
        if not ws_path.is_dir():
            return False

        # Gate 1.3: .agents/hooks.json must be a file and parse as valid JSON dict
        local_hooks_path = ws_path / ".agents" / "hooks.json"
        if not local_hooks_path.is_file():
            return False

        try:
            data = json.loads(local_hooks_path.read_text(encoding="utf-8"))
        except Exception:
            return False

        if not isinstance(data, dict):
            return False

        cr_config = data.get("cost-router")
        if not isinstance(cr_config, dict):
            return False

        # Gate 1.4: Check ONLY the active lifecycle event (Event-Aware Scoping)
        event_handlers = cr_config.get(event)
        if not isinstance(event_handlers, list) or not event_handlers:
            return False

        # Gate 1.5: Tool matcher verification for PreToolUse
        active_tool = ""
        if event == "PreToolUse":
            tool_call = payload.get("toolCall") or payload.get("tool_call")
            if isinstance(tool_call, dict):
                active_tool = str(tool_call.get("name") or "").strip()
            else:
                active_tool = str(payload.get("tool_name") or payload.get("tool") or "").strip()

        ws_prefix = ws_path.as_posix().rstrip("/") + "/"
        valid_script_found = False

        for item in event_handlers:
            if not isinstance(item, dict):
                continue

            commands_to_check = []
            if event == "PreToolUse":
                matcher = item.get("matcher")
                if matcher and active_tool and not re.search(matcher, active_tool):
                    continue  # Local hook will not intercept this tool; do NOT yield!

                hooks_list = item.get("hooks")
                if isinstance(hooks_list, list):
                    for h in hooks_list:
                        if isinstance(h, dict) and h.get("type", "command") == "command" and h.get("command"):
                            commands_to_check.append(str(h["command"]))
                elif item.get("type", "command") == "command" and item.get("command"):
                    commands_to_check.append(str(item["command"]))
            else:
                if item.get("type", "command") == "command" and item.get("command"):
                    commands_to_check.append(str(item["command"]))

            for cmd in commands_to_check:
                try:
                    parts = shlex.split(cmd, posix=(os.name != "nt"))
                except Exception:
                    parts = cmd.split()

                for part in parts:
                    cleaned = part.strip("'\" \t")
                    if cleaned.endswith("hook_antigravity.py"):
                        # Check BOTH workspace root AND .agents/ subpath
                        candidates = [
                            (ws_path / cleaned).resolve(),
                            (ws_path / ".agents" / cleaned).resolve(),
                        ]
                        for script_candidate in candidates:
                            try:
                                is_rel = script_candidate.is_relative_to(ws_path)
                            except (ValueError, AttributeError):
                                is_rel = script_candidate.as_posix().lower().startswith(ws_prefix.lower())

                            # Ensure file exists, is inside ws, and is non-empty (> 50 bytes)
                            if is_rel and script_candidate.is_file() and script_candidate.stat().st_size > 50:
                                valid_script_found = True
                                break
                    if valid_script_found:
                        break
                if valid_script_found:
                    break
            if valid_script_found:
                break

        return valid_script_found

    except Exception:
        return False


def main(argv: list[str] | None = None) -> int:
    args = argv if argv is not None else sys.argv[1:]
    event_arg = ""
    for i, a in enumerate(args):
        if a == "--event" and i + 1 < len(args):
            event_arg = args[i + 1].strip()
        elif a.startswith("--event="):
            event_arg = a.split("=", 1)[1].strip()
    try:
        payload = hook_shared.read_payload()
    except Exception:  # not JSON
        payload = None
    event = event_arg or str((payload or {}).get("event") or (payload or {}).get("hook_event_name") or "").strip()
    if payload is None:
        answer = _guard_answer(None) if event == "PreToolUse" else None
        if answer is not None:
            sys.stdout.write(json.dumps(answer))
        return 0

    # Precedence: If running as global hook for a workspace that already declares
    # a local project hook (.agents/hooks.json), yield to project hook to prevent duplicate execution
    if _is_redundant_global_hook(payload, event):
        if event == "PreToolUse":
            sys.stdout.write(json.dumps({"decision": "allow"}))
        return 0

    if event == "PreToolUse":
        answer = _guard_answer(payload)
        if answer is not None and answer.get("decision") != "allow":
            sys.stdout.write(json.dumps(answer))
            return 0
    if hook_shared.disabled_by_env():  # switches the routing off, not the guard
        if event == "PreToolUse":
            sys.stdout.write(json.dumps({"decision": "allow"}))
        return 0

    # Controlled diagnostic audit trail for live runtime verification
    try:
        audit_log = Path.home() / ".gemini" / "config" / "cache" / "cost-router" / "hook_invocations.log"
        audit_log.parent.mkdir(parents=True, exist_ok=True)
        full = audit_log.exists() and audit_log.stat().st_size > MAX_LOG_BYTES
        with open(audit_log, "w" if full else "a", encoding="utf-8") as f:
            f.write(f"EVENT={event} PID={os.getpid()}\n")
    except Exception:
        pass

    out: dict | None = {"decision": "allow"} if event == "PreToolUse" else None
    try:
        if event == "SessionStart":
            out = handle_session_start(payload)
        elif event in ("PreInvocation", "UserPromptSubmit"):
            out = handle_pre_invocation(payload)
        elif event == "PreToolUse":
            out = handle_pre_tool_use(payload)
    except Exception as exc:  # routing is advice: its error must not cost the prompt or the call
        print(f"cost-router: {event} failed ({type(exc).__name__})", file=sys.stderr)

    if out is not None:
        sys.stdout.write(json.dumps(out))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
