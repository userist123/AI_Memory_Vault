#!/usr/bin/env python3
"""One hook for Codex, Gemini CLI and Antigravity: the vault's router and its integrity guard, in their own dialects.

    python .agents/hooks/vault_hook.py --runtime codex|gemini|antigravity --event <the runtime's event name>

A session event names the router and the vault tools, a prompt event adds the route of the prompt as one line of
context, a tool event asks the integrity guard of `.claude/skills/agent-integrity-guard`. `parse()` turns a native
payload into a `Call`, `render()` turns a `Decision` into the native answer; what differs between the runtimes stands
in the tables of DIALECTS. README.md in this folder says what is active where.

Contract: stdlib only, no network, no state. The answer is one JSON document (ASCII) on stdout or nothing, the exit
code is 0. A routing problem costs the route line, never the prompt. A guard that cannot answer costs every call that
could change or send something: for these runtimes a crash means "allowed", so nothing here may end in one.
Everything in a payload is untrusted text: it is compared and handed to the guard, never run and never opened, with
one exception (`_codex_asks`), which only reads. The repository is found from this file, not from the working directory.
"""
from __future__ import annotations

import fnmatch
import functools
import itertools
import json
import ntpath
import os
import re
import sys
from pathlib import Path
from typing import Iterable, Iterator, NamedTuple, Optional

ROOT = Path(__file__).resolve().parents[2]
GUARD_DIR = ROOT / ".claude" / "skills" / "agent-integrity-guard"
ROUTER_LIB = ROOT / ".agents" / "skills" / "cost-router" / "lib"
PACKAGES = ROOT / "03_IMPLEMENTATION" / "packages"
ROUTER_COMMAND = 'python -m cognitive_core.route_cli advise --goal "<task>"'
# Some runtimes let a call through when its hook runs out of time, so what would take long to judge is refused unread.
MAX_PAYLOAD = 16_000_000
MAX_COMMAND = 60_000
MAX_TARGETS = 5_000  # files and addresses of one call
MAX_REASON = 1_500

ALLOW, ASK, DENY = "allow", "ask", "deny"
_STRICTNESS = {ALLOW: 0, ASK: 1, DENY: 2}


class Call(NamedTuple):
    """What a runtime is about to do. kind: prompt, session, shell, write, read, fetch, mcp, spawn or other."""
    kind: str
    tool: str = ""                             # the runtime's name; for mcp the common form mcp__server__tool
    commands: tuple[str, ...] = ()             # one shell command, in every form it has to be read in
    typed: tuple[str, ...] = ()                # the same without the folder, which stands in `folder`
    folder: str = ""                           # where the call says it runs
    files: tuple[tuple[str, str], ...] = ()    # (path, new text)
    urls: tuple[str, ...] = ()
    text: str = ""                             # the prompt or the brief
    agent: str = ""                            # set when a helper agent makes the call
    args: dict = {}
    problem: str = ""                          # why the call cannot be judged

    @property
    def command(self) -> str:
        return self.commands[0] if self.commands else ""

    @property
    def paths(self) -> tuple[str, ...]:
        return tuple(path for path, _ in self.files)


class Decision(NamedTuple):
    action: str = ALLOW
    reason: str = ""   # for deny and ask
    context: str = ""  # one line for the model


# -- the dialects -------------------------------------------------------------

def _hook_output(event: str, **values) -> dict:
    return {"hookSpecificOutput": {"hookEventName": event, **values}}


DIALECTS = {
    "codex": {
        "name": "Codex", "router_name": "codex", "vault_tools": "mcp__vault_memory__<tool>, loaded on demand",
        "events": {"SessionStart": "session", "UserPromptSubmit": "prompt", "PreToolUse": "tool"},
        "tools": {
            "shell": ("Bash", "shell", "local_shell", "shell_command", "exec_command", "unified_exec", "write_stdin"),
            "write": ("apply_patch", "Write", "Edit"),
            "read": ("view_image", "read_file", "list_dir", "grep_files", "update_plan", "tool_search",
                     "request_user_input", "wait", "wait_agent", "list_agents", "close_agent"),
            "fetch": ("web_fetch", "WebFetch"),
            "search": ("web_search", "WebSearch"),
            "spawn": ("spawn_agent", "send_input", "followup_task", "send_message", "resume_agent", "Agent"),
        },
        # `ask` is not an answer Codex knows: it would let the call through
        "deny": lambda event, d: _hook_output(event, permissionDecision=DENY, permissionDecisionReason=d.reason),
        "ask": None,
        "context": lambda event, d: _hook_output(event, additionalContext=d.context),
        "allow": None,
        # guard controls whose question Codex puts itself, when `_codex_asks` sees that it does
        "asks_itself": ("C2", "C4"),
        "helpers": (" Start a helper with spawn_agent: agent_type = the role of the route (role= in its line; vault-reviewer for verify=yes), "
                    'fork_turns = "none", and a brief that stands alone; by default it would receive your whole history '
                    "at its own model's price. Then wait with one wait_agent call, timeout_ms = 600000; it returns as "
                    "soon as a helper reports or the owner writes."),
    },
    "gemini": {
        "name": "Gemini CLI", "router_name": "gemini_cli", "vault_tools": "mcp_vault-memory_<tool>",
        "events": {"SessionStart": "session", "BeforeAgent": "prompt", "BeforeTool": "tool"},
        # `gemini -p` writes what the start hooks said in front of the prompt, with its own "<" escaped
        "before_prompt": re.compile(r"<hook_context>[^<]*</hook_context>\s*"),
        "tools": {
            "shell": ("run_shell_command",),
            "write": ("write_file", "replace", "edit"),
            "read": ("read_file", "read_many_files", "list_directory", "glob", "grep_search", "search_file_content",
                     "activate_skill", "get_internal_docs", "write_todos", "ask_user", "enter_plan_mode",
                     "exit_plan_mode", "update_topic", "complete_task", "tracker_get_task", "tracker_list_tasks",
                     "tracker_visualize", "list_mcp_resources"),
            "fetch": ("web_fetch",),
            "search": ("google_web_search",),
            "spawn": ("invoke_agent",),
        },
        "deny": lambda event, d: {"decision": DENY, "reason": d.reason},
        "ask": None,
        "context": lambda event, d: _hook_output(event, additionalContext=d.context),
        "allow": None,
        "asks_itself": (),  # its payload does not say whether the session asks before a command
    },
    "antigravity": {
        "name": "Antigravity", "router_name": "antigravity", "vault_tools": "server vault-memory",
        "events": {"SessionStart": "session", "PreInvocation": "prompt", "PreToolUse": "tool"},
        "tools": {
            "shell": ("run_command", "send_command_input"),
            "write": ("write_file", "write_to_file", "replace_file_content", "multi_replace_file_content", "edit_file"),
            "read": ("read_file", "view_file", "view_file_outline", "view_code_item", "view_content_chunk", "list_dir",
                     "find_by_name", "grep_search", "codebase_search", "command_status", "task_boundary",
                     "notify_user"),
            "fetch": ("read_url_content", "open_browser_url"),
            "search": ("search_web",),
            "spawn": ("invoke_subagent", "send_message"),
        },
        "deny": lambda event, d: {"decision": DENY, "reason": d.reason},
        "ask": lambda event, d: {"decision": ASK, "reason": d.reason},
        "context": lambda event, d: {"injectSteps": [{"systemMessage": {"systemMessage": d.context}}]},
        "allow": lambda event, d: {"decision": ALLOW},
        "asks_itself": (),
    },
}
ALIASES = {"gemini_cli": "gemini"}
_CLAUDE_TOOL = {"read": "Read", "search": "WebSearch", "spawn": "Agent"}  # the guard knows the tools by these names

_TYPES_INTO_SHELL = ("write_stdin", "send_command_input")  # a shell that runs already, in a folder the call does not name
_COMMAND_KEYS = frozenset({"command", "commandline", "cmd", "chars", "input", "script"})
_DIR_KEYS = frozenset({"workdir", "cwd", "dir_path", "directory"})
_PATH_KEYS = frozenset({"file_path", "filepath", "path", "file", "filename", "targetfile", "target_file", "absolutepath",
                        "absolute_path", "notebook_path", "destination", "dest", "output_path", "directorypath"})
_URL_RE = re.compile(r"\b(?:https?|ftp|wss?)://[^\s<>\"'`]+", re.I)


# -- payload -> Call ----------------------------------------------------------

def _leaves(value, key: str = "") -> Iterator[tuple[str, str]]:
    """(lower-case key, text) of every string in a tool input, however deep it stands."""
    if isinstance(value, str):
        yield key, value
    elif isinstance(value, dict):
        for k, v in value.items():
            yield from _leaves(v, str(k).casefold())
    elif isinstance(value, (list, tuple)):
        for v in value:
            yield from _leaves(v, key)


def _urls(text: str) -> tuple[str, ...]:
    return tuple(dict.fromkeys(u.rstrip(").,;:!?]}") for u in _URL_RE.findall(text)))


def patch_files(patch: str) -> tuple[tuple[str, str], ...]:
    """(path, added text) of each file an apply_patch text adds, updates, deletes or renames to."""
    files: list[list] = []
    for line in patch.splitlines():
        header = re.match(r"\s*\*\*\*\s*(?:(?:Add|Update|Delete)\s+File|Move\s+to)\s*:\s*(.*\S)", line, re.I)
        if header:
            files.append([header.group(1), []])
        elif files and line.startswith("+"):
            files[-1][1].append(line[1:])
    return tuple((path, "\n".join(added)) for path, added in files)


def _shell_forms(value) -> tuple[str, ...]:
    """A command given as text, or as an argument list: the plain words and, for `sh -c TEXT`, the text itself."""
    if isinstance(value, str):
        return (value,)
    if not isinstance(value, list) or not all(isinstance(word, str) for word in value):
        return ()
    flag = next((i for i, word in enumerate(value) if re.fullmatch(r"-[a-z]*c|-command|/c", word, re.I)), None)
    inner = " ".join(value[flag + 1:]) if flag is not None else ""
    return tuple(form for form in (" ".join(value), inner) if form)


def _mcp_tool(name: str, payload: dict) -> str:
    """mcp__server__tool whatever the runtime calls it: Codex writes the server name with `_` for `-`, Gemini CLI
    joins the parts with one `_` and names them apart in `mcp_context`. "" for any other tool."""
    context = payload.get("mcp_context")
    if isinstance(context, dict) and context.get("server_name"):
        return _mcp_name(str(context["server_name"]), str(context.get("tool_name") or ""))
    if name.startswith("mcp__"):
        server, _, tool = name[5:].partition("__")
    elif name.startswith("mcp_"):
        server, _, tool = name[4:].partition("_")
    else:
        return ""
    return _mcp_name(server, tool)


def _mcp_name(server: str, tool: str) -> str:
    return f"mcp__{'vault-memory' if server == 'vault_memory' else server}__{tool}"


def _tool_call(dialect: dict, payload: dict) -> Call:
    native = payload.get("toolCall")
    if isinstance(native, dict):
        name, args = native.get("name"), native.get("args")
    else:
        name, args = payload.get("tool_name"), payload.get("tool_input")
    if not isinstance(name, str) or not name.strip():
        return Call("other", problem="the payload names no tool")
    name, agent = name.strip(), str(payload.get("agent_id") or "")
    if args is not None and not isinstance(args, dict):
        args = {"input": args}
    args = args or {}

    if tool := _mcp_tool(name, payload):
        return Call("mcp", tool, agent=agent, args=args)
    kind = next((k for k, names in dialect["tools"].items() if name in names), "other")
    leaves = list(_leaves(args))
    if kind == "shell":
        return _shell_call(name, args, agent)
    if kind == "write":
        return _write_call(name, leaves, agent)
    if kind == "fetch":
        text = "\n".join(value for _, value in leaves)
        urls = _urls(text)
        return Call(kind, name, urls=urls, text=text, agent=agent, args=args,
                    problem="" if urls else "no address found in the call")
    if kind in ("read", "search", "spawn"):
        return Call(kind, name, files=tuple((v, "") for k, v in leaves if k in _PATH_KEYS), agent=agent, args=args,
                    text="\n".join(v for k, v in leaves if k in ("message", "prompt", "query")))
    # A tool this table does not know: whatever looks like a command, a file or an address is judged as one, and a
    # general "call this tool of that server" by the names it carries.
    given = {str(k).casefold().replace("_", ""): v for k, v in args.items() if isinstance(v, str) and v}
    server = given.get("servername") or given.get("server") or given.get("mcpserver")
    if server and (tool := given.get("toolname") or given.get("tool")):
        name = _mcp_name(server, tool)
    return Call("other", name, commands=tuple(v for k, v in leaves if k in _COMMAND_KEYS), agent=agent, args=args,
                folder=next((v for k, v in leaves if k in _DIR_KEYS), ""),
                files=tuple((v, "") for k, v in leaves if k in _PATH_KEYS),
                urls=_urls("\n".join(v for _, v in leaves)))


def _shell_call(name: str, args: dict, agent: str) -> Call:
    given = {str(k).casefold(): v for k, v in args.items()}
    values = [given[k] for k in given if k in _COMMAND_KEYS]
    forms = tuple(form for value in values for form in _shell_forms(value))
    folder = next((given[k] for k in given if k in _DIR_KEYS and isinstance(given[k], str)), "").strip()
    typed = forms
    if folder not in ("", ".", "./"):  # `rm x` in another folder names its target only together with that folder
        forms = tuple(f'cd "{folder}" && {form}' for form in forms) + forms
    problem = "" if values and all(_shell_forms(v) or v == "" for v in values) else "the command cannot be read"
    if name in _TYPES_INTO_SHELL and not values and all(key.endswith("id") for key, _ in _leaves(args)):
        problem = ""  # it only waits for the running command, or ends it
    return Call("shell", name, forms, typed, folder, agent=agent, args=args, problem=problem,
                files=tuple(f for form in forms if "*** " in form for f in patch_files(form)))


def _write_call(name: str, leaves: list, agent: str) -> Call:
    text = "\n".join(value for key, value in leaves if key not in _PATH_KEYS)
    files = tuple((value, text) for key, value in leaves if key in _PATH_KEYS) + patch_files(text)
    return Call("write", name, files=files, text=text, agent=agent,
                problem="" if files else "the call does not say which file it changes")


def parse(runtime: str, event: str, payload: dict) -> Call:
    dialect = DIALECTS[runtime]
    kind = dialect["events"][event]
    if kind == "tool":
        return _tool_call(dialect, payload)
    text = str(payload.get("prompt") or "")
    if "before_prompt" in dialect and (block := dialect["before_prompt"].match(text)):
        text = text[block.end():]
    return Call(kind, text=text, agent=str(payload.get("agent_id") or ""))


# -- Decision -> answer -------------------------------------------------------

def render(runtime: str, event: str, decision: Decision) -> Optional[dict]:
    """The runtime's own answer, or None when silence says it."""
    dialect = DIALECTS[runtime]
    if decision.action != ALLOW:  # a runtime without a question of its own must never be sent one
        answer = dialect["ask"] if decision.action == ASK and dialect["ask"] else dialect["deny"]
        return answer(event, decision)
    if decision.context:
        return dialect["context"](event, decision)
    if dialect["events"][event] == "tool" and dialect["allow"]:
        return dialect["allow"](event, decision)
    return None


# -- tool events: the integrity guard -----------------------------------------

def _load(name: str, path: Path):
    """A module from exactly this file: nothing on sys.path or in the working directory can stand in for it."""
    import importlib.util
    spec = importlib.util.spec_from_file_location(name, path)
    module = importlib.util.module_from_spec(spec)
    sys.modules[name] = module  # dataclasses look their module up there
    try:
        spec.loader.exec_module(module)
    except BaseException:
        sys.modules.pop(name, None)
        raise
    return module


_SWITCH_FOLDERS = [str(ROOT / rel) for rel in (".codex", ".gemini", ".agents", ".agents/hooks")]
_WINDOWS_TAIL = re.compile(r"(?<=[^/\\. ])(?:[. ]+|:[^/\\:]*:\$\w+)(?=[/\\]|$)")


def _path_forms(path: str, cwd: str) -> tuple[str, ...]:
    """A path as given, without `..` steps and with links followed: the guard compares names. Windows opens the same
    file for `name.`, `name ` and `name::$DATA`."""
    if ntpath.splitdrive(path)[0]:
        return tuple(dict.fromkeys((path, ntpath.normpath(path), ntpath.normpath(_WINDOWS_TAIL.sub("", path)))))
    full = os.path.join(cwd or str(ROOT), os.path.expanduser(path.replace("\\", "/")))
    forms = [path]
    for text in dict.fromkeys((full, _WINDOWS_TAIL.sub("", full))):
        forms += [os.path.normpath(text), os.path.realpath(text)]
    return tuple(dict.fromkeys(forms))


def _folders(payload: dict, call: Call) -> list[str]:
    """Every folder the payload names as the one the call may run in; the repository when it names none."""
    spaces = payload.get("workspacePaths")
    named = [payload.get("cwd"), payload.get("workspace_cwd"), *(spaces if isinstance(spaces, list) else [])]
    folders = list(dict.fromkeys(f for f in named[:16] if isinstance(f, str) and f)) or [str(ROOT)]
    if call.folder:
        folders = [os.path.join(f, os.path.expanduser(call.folder.replace("\\", "/"))) for f in folders]
    if call.tool in _TYPES_INTO_SHELL:
        folders += _SWITCH_FOLDERS
    return folders


def guard_calls(call: Call, folders: Iterable[str] = ("",)) -> Iterator[tuple[str, dict]]:
    """The call in the words of Claude Code, whose tools the guard judges."""
    for command in call.commands:
        yield "Bash", {"command": command}
    if call.kind in ("write", "shell", "other"):
        for path, text in call.files:
            for form in dict.fromkeys(form for folder in folders for form in _path_forms(path, folder)):
                yield "Write", {"file_path": form, "content": text}
    if call.kind == "read":
        for path, _ in call.files:
            yield "Read", {"file_path": path}
    for url in call.urls:
        yield "WebFetch", {"url": url}
    if call.kind == "mcp" or call.kind == "other":
        yield call.tool, call.args
    if call.kind == "search":
        yield "WebSearch", {"query": call.text}
    if call.kind == "spawn":
        yield "Agent", {"prompt": call.text}


def ask_guard(call: Call, folders: Iterable[str] = ("",)) -> tuple[str, str, str]:
    """(action, control, reason): the strictest answer of the guard. Raises when the guard cannot answer."""
    guard = _load("_vault_integrity_guard", GUARD_DIR / "guard.py")
    allowlist = guard.load_allowlist(GUARD_DIR / "allowlist.json")
    known = {guard.ALLOW: ALLOW, guard.ASK: ASK, guard.DENY: DENY}
    worst = (ALLOW, "", "")
    for tool, args in guard_calls(call, folders):
        answer = guard.decide(tool, args, allowlist)
        action = known[answer.action]
        if _STRICTNESS[action] > _STRICTNESS[worst[0]]:
            worst = (action, str(answer.control or ""), str(answer.reason or ""))
            if action == DENY:
                break
    return worst


# -- the files that switch these hooks on and off -----------------------------
# They decide whether this hook runs at all, so an agent under it does not change them. A file tool is judged by the
# path, a shell command by what its programs would write, move or delete in the folder it runs in.

_OWN_FILE = re.compile(r"(?:^|/)(?:\.codex/(?:hooks\.json|config\.toml)|\.gemini/settings\.json|\.agents/(?:hooks\.json"
                       r"|hooks(?:/.*)?|\.agents(?:/.*)?|skills/cost-router/(?:hook_antigravity\.py|lib/.*)))/?$", re.I)
_OWN_FOLDER = re.compile(r"(?:^|/)(?:\.codex|\.gemini|\.agents(?:/skills(?:/cost-router(?:/lib)?)?)?)/?$", re.I)
# A copy into one of these is refused whatever its name; elsewhere the name it gets there decides.
_CLOSED_FOLDER = re.compile(r"(?:^|/)(?:\.codex|\.gemini|\.agents|\.agents/skills/cost-router/lib)/?$", re.I)
_OWN_IN_COMMAND = re.compile(r"\.codex\b[^\s]{0,200}(?:hooks\.json|config\.toml)|\.gemini/settings\.json|\.agents/hooks"
                             r"|vault_hook\.py|hook_antigravity\.py|hook_shared\.py", re.I)
_OWN_NAME = re.compile(r"\b(?:hooks\.json|config\.toml|settings\.json|(?:vault_hook|hook_antigravity|hook_shared)\.py)",
                       re.I)
_OWN_MENTION = re.compile(r"(?<![\w.-])\.(?:codex|gemini|agents(?!/skills/(?!cost-router)))(?![\w.-])", re.I)
_HARMLESS_REDIRECT = re.compile(r"\d?>&\d|\d?>\s?(?:/dev/null|nul|\$null)(?![\w./-])", re.I)
_WRITE_SIGN = re.compile(
    r">|\b(?:tee|rm|rmdir|rd|mv|cp|ln|dd|truncate|chmod|del|erase|ren|move|copy|apply_patch|patch|(?:Remove|Move|Copy|New"
    r"|Rename)-Item|(?:Set|Add|Clear)-Content|Out-File)\b|\b(?:sed|perl)\b[^\n;|&]{0,200}\s-\w{0,8}i"
    r"|\bgit\s+(?:checkout|restore|rm|mv|clean|reset|stash|apply)\b|\bopen\(|write_text|unlink"
    r"|\bremove\(|writeFile(?:Sync)?\(|::Delete\(", re.I)
_FOLDER_GONE_IN_CODE = re.compile(r"\b(?:rmtree|rmSync|rename(?:Sync)?|replace|move)\([^)\n]{0,200}"
                                  r"\.(?:codex|gemini|agents(?:/hooks)?)/?\s*[,)]", re.I)
_OWN_REASON = ("this changes a file or folder that switches the vault's hooks for this runtime on and off, so an agent "
               "working under them does not do it. The owner does it by hand.")

# what a program does with the files it is given
_REMOVES = frozenset("rm rmdir rd del erase unlink shred srm remove-item ri".split()) | {"git rm"}
_MOVES = frozenset("mv move ren rename move-item mi rename-item rni ln mklink".split()) | {"git mv"}
_COPIES = frozenset("cp copy cpi copy-item install rsync scp".split())
_UNPACKS = frozenset("unzip patch expand-archive".split()) | {"git apply"}  # into the folder it runs in
_WRITES = _UNPACKS | frozenset(
    "tee tee-object truncate chmod chown chgrp chattr icacls attrib dd sponge set-content sc add-content ac clear-content"
    " clc out-file new-item ni apply_patch xcopy robocopy gzip".split()) | {
    f"git {sub}" for sub in ("checkout", "restore", "stash", "clean", "reset")}
_CLONES = frozenset(("git clone", "git submodule"))  # into a folder named like the source, unless told otherwise
_MAKES = _CLONES | {"mkdir", "md", "git init", "git worktree"}  # a folder, with those above it
_CLONES_TOO = {"gh": {"clone"}, "hg": {"clone"}, "svn": {"checkout", "co", "export"}}
_EDITS_WITH_I = frozenset(("sed", "gsed", "perl", "ruby", "yq"))
_SHELLS = frozenset("sh bash zsh dash ksh cmd powershell pwsh eval".split())
_ENTERS = frozenset("cd chdir pushd set-location push-location sl".split())
_RETURNS = frozenset(("popd", "pop-location"))
_PREFIXES = frozenset("sudo doas env nohup setsid busybox time command builtin exec nice timeout xargs do then else elif if"
                      " while until ! {".split())
_PROGRAMS = (_REMOVES | _MOVES | _COPIES | _WRITES | _MAKES | _EDITS_WITH_I | _SHELLS | _ENTERS | _RETURNS
             | {"git", "find", "tar", "bsdtar", *_CLONES_TOO})
_READS = frozenset("ls dir cat head tail wc nl cut tr grep egrep fgrep rg jq echo printf pwd diff cmp stat file sort"
                   " sha256sum test [ true pytest".split()) | {
    f"git {sub}" for sub in ("diff", "log", "show", "status", "blame", "ls-files", "grep", "rev-parse", "add", "commit")}
_OUTPUT_OPTION = re.compile(r"-o|--?out", re.I)
_VARIABLE = re.compile(r"\$|%\w")
_WILDCARD = re.compile(r"[*?\[]")


@functools.lru_cache(maxsize=1)
def _start_places() -> tuple[Path, ...]:
    """Every script `.agents/hooks.json` may start, from both possible start folders, with the folders above it up to
    the one that holds its `.agents`. It also tries places where normally nothing is: a file there would answer first."""
    registered = ROOT / ".agents" / "hooks.json"
    text = registered.read_text(encoding="utf-8", errors="replace") if registered.is_file() else ""
    places = []
    for script in dict.fromkeys(re.findall(r"[^\s\"'\\]+\.py\b", text)):
        depth = sum(part not in ("", ".", "..") for part in script.split("/"))
        for start in (ROOT, ROOT / ".agents"):
            path = Path(os.path.normpath(start / script))
            places += [path, *list(path.parents)[:depth]]
    return tuple(dict.fromkeys(places))


@functools.lru_cache(maxsize=1)
def _missing_places() -> tuple[str, ...]:
    return tuple(p.as_posix().casefold() for p in _start_places() if not p.exists())


@functools.lru_cache(maxsize=1)
def _own_paths() -> tuple[str, ...]:
    """These files, their folders and the repository itself as they stand here, and the places of a second hook: what
    a wildcard can hit and what a copy must not become."""
    router = ROOT / ".agents" / "skills" / "cost-router"
    paths = [ROOT, *(ROOT / rel for rel in (".codex", ".codex/hooks.json", ".codex/config.toml", ".gemini", ".agents",
                                            ".gemini/settings.json", ".agents/hooks.json", ".agents/skills")),
             router, router / "hook_antigravity.py"]
    for folder in (ROOT / ".agents" / "hooks", router / "lib"):
        names = os.listdir(folder) if folder.is_dir() else []
        paths += [folder, *(folder / name for name in names if name != "__pycache__")]
    return tuple(dict.fromkeys(p.as_posix().casefold() for p in [*paths, *_start_places()]))


def _wildcard_hits(pattern: str, path: str, hidden: bool) -> bool:
    """`hidden`: `*` stands for .codex too, as it does in PowerShell and in what a delete is meant to reach."""
    if "**" in pattern:
        return fnmatch.fnmatchcase(path, pattern)
    names, parts = path.split("/"), pattern.split("/")
    return len(names) == len(parts) and all(
        name == part or (_WILDCARD.search(part) is not None and fnmatch.fnmatchcase(name, part)
                         and (hidden or not name.startswith(".") or part.startswith(".")))
        for name, part in zip(names, parts))


def _is_own(path: str, gone: bool = False, folders: re.Pattern = _OWN_FOLDER) -> bool:
    """Is it one of these files or folders? `gone`: or a folder they stand in, because the call removes it."""
    path = path.replace("\\", "/")
    if _OWN_FILE.search(path) or folders.search(path):
        return True
    path = path.casefold()
    if _WILDCARD.search(path):
        return any(_wildcard_hits(path, own, hidden=gone) for own in _own_paths())
    return gone and (_own_paths()[0] + "/").startswith(path.rstrip("/") + "/")


# The shells do not agree where a comment, an escape or a quote ends, and which shell runs a command is not known.
_COMMENT = re.compile(r"#[^\r\n]*")
_CMD_COMMENT = re.compile(r"(?:::|@?rem(?=\s))[^\r\n]*", re.I)
_MAYBE_COMMENT = re.compile(r"#|::|\brem\b", re.I)
# nested commands, here-documents, here-strings, $'it\'s': a quote may end elsewhere than it seems to
_OTHER_QUOTES = re.compile(r"`|\$[({]|<<|@[\"']|\$'")
_NESTED = re.compile(r"\$\(|`")
_CMD = (False, False)  # escapes, comments
_DOUBTFUL = re.compile(r"[#\\\r\n`]|\$[({]|[<>]\(|<<")


def _readings(command: str) -> list[tuple[str, bool, bool]]:
    """(text, is a backslash an escape?, are there comments?) for each way a shell may read the command."""
    texts = [command]
    if re.search(r"[\"']", command) and _OTHER_QUOTES.search(command):
        texts.append(re.sub(r"\$?[\"']", "", command))  # as if nothing were quoted
    readings = []
    for text in texts:
        readings.append((text, True, True))
        if "\\" in text:  # PowerShell
            readings.append((text, False, True))
        if _MAYBE_COMMENT.search(text):  # typed into zsh, or not a comment of the shell at hand
            readings.append((text, True, False))
    if re.search(r"['^#\\]", command) and not re.search(r"[\r\n]", command.strip()):  # cmd
        readings.append((command.replace("'", "_").replace("^", ""), *_CMD))  # there ' is a letter like any other
    return readings


def _surely_read(command: str) -> bool:
    """One line without comment, escape or nested command, and every quote closed: all shells read it alike."""
    command = command.strip()
    return not _DOUBTFUL.search(command) and not re.search(r"[\"']", re.sub(r"'[^']*'|\"[^\"]*\"", "", command))


def _past_nested(text: str, start: int, escapes: bool = True) -> int:
    """The index after the `$(...)`, `${...}` or `...` that starts there, or 0 when it has no end. Quotes in it are its
    own: in "$(echo "it's")" the second one does not close the first."""
    closing, i = [{"(": ")", "{": "}"}.get(text[start + 1:start + 2], "") if text[start] == "$" else "`"], start
    i += 1 if closing[0] == "`" else 2
    while closing[0] and i < len(text):
        c, close = text[i], closing[-1]
        i += 1
        if escapes and c == "\\":
            i += 1
        elif c == close:
            closing.pop()
            if not closing:
                return i
        elif c == "$" and text[i:i + 1] in ("(", "{"):
            closing.append(")" if text[i] == "(" else "}")
            i += 1
        elif c == '"' or (c == "`" and "`" not in closing) or (c == "(" and close == ")"):
            closing.append(")" if c == "(" else c)
        elif c == "'" and close in ")`":  # inside "..." and "${...}" it is a letter
            i = text.find("'", i) + 1
            if not i:
                return 0
    return 0


def _simple_commands(text: str, escapes: bool = True, comments: bool = True) -> list[tuple[list[str], list[str], str]]:
    """(words, redirect targets, operator after it) of each simple command, without the quotes."""
    commands: list[tuple[list[str], list[str], str]] = []
    words: list[str] = []
    targets: list[str] = []
    word: Optional[list[str]] = None
    quote, arrow, i = "", "", 0
    nests = (escapes, comments) != _CMD
    last_block_end = text.rfind("#>") if comments else -1

    def end_word() -> None:
        nonlocal word, arrow
        if word is not None:
            if arrow != "<":
                (targets if arrow else words).append("".join(word))
            word, arrow = None, ""

    while i < len(text):
        c, after = text[i], text[i + 1:i + 2]
        i += 1
        if quote:
            if c == quote:
                quote = ""
                continue
            if escapes and c == "\\" and quote == '"' and after and after in '"\\$`':
                c, i = after, i + 1
            elif nests and quote == '"' and (c == "`" or (c == "$" and after and after in "({")):
                if nests := _past_nested(text, i - 1, escapes):  # one without an end is looked for once
                    c, i = text[i - 1:nests], nests
            word.append(c)
        elif comments and c == "<" and after == "#" and i < last_block_end:  # PowerShell: <# ... #>
            end_word()
            i = text.index("#>", i + 1) + 2
        elif comments and word is None and (skip := _COMMENT.match(text, i - 1)
                                            or (not words and _CMD_COMMENT.match(text, i - 1))):
            i = skip.end()
        elif c in "\"'":
            quote, word = c, word if word is not None else []
            if word[-1:] == ["$"]:  # $'rm' and $"rm" are rm
                word.pop()
        elif escapes and c == "\\" and after == "\n":
            i += 1
        elif escapes and c == "\\" and after and after in " ;&|<>()\"'$`\\":
            word, i = [*(word or []), after], i + 1
        elif c == "\\" and word is None and after and after in "\r\n;":
            pass  # the end of a POSIX line or of `find -exec`, met in the other reading: no path
        elif c in " \t":
            end_word()
        elif c in "<>":
            if word is not None and "".join(word).isdigit():  # 2> file
                word = None
            end_word()
            arrow = c
            while text[i:i + 1] and text[i] in "<>&|-":
                arrow, i = (">" if text[i] == ">" else arrow), i + 1
        elif c in ";&|\r\n()`":
            end_word()
            if c == "&" and after == ">":
                continue
            if c in "&|" and after == c:
                c, i = c * 2, i + 1
            commands.append((words, targets, c))
            words, targets, arrow = [], [], ""
        elif word is None:
            word = [c]
        else:
            word.append(c)
    if quote:  # an apostrophe, not a quote
        return _simple_commands(text.replace(quote, ""), escapes, comments)
    end_word()
    return [*commands, (words, targets, "")]


def _program(word: str) -> str:
    name = ""
    for text in (word.replace("\\", ""), word.replace("\\", "/")):
        name = re.sub(r"\.(?:exe|cmd|bat)$", "", text.rsplit("/", 1)[-1].casefold())
        if name in _PROGRAMS:
            break
    return name


def _word_forms(word: str) -> list[str]:
    """What a word can name: itself, the value of an option, each part of a list, with {a,b} written out."""
    forms = [word.strip()]
    if value := re.match(r"(?:-{0,2}\w[\w-]*[=:]|-\w|:/|:\([^)]*\))(.+)", forms[0], re.S):
        forms.append(value.group(1))
    forms += [part for form in forms if "," in form for part in form.split(",")] if "{" not in word else []
    done = []
    while forms:
        form = forms.pop()
        if group := re.search(r"\{([^{}]*,[^{}]*)\}", form):
            forms += [form[:group.start()] + part + form[group.end():] for part in group.group(1).split(",")]
        elif form:
            done += [form.replace("\\", "/"), form.replace("\\", "")] if "\\" in form else [form]
        if len(forms) + len(done) > MAX_TARGETS:
            raise ValueError("too many files")
    return done


def _folder_of_clone(source: str) -> str:
    """The folder a clone of this address or folder gets when the command names none."""
    path = re.sub(r"(?:/|/\.git)+$", "", source.strip().replace("\\", "/"))
    return re.sub(r"\.(?:git|bundle)$", "", re.split(r"[/:]", path)[-1])


class _ShellReader:
    """Reads a command line as far as needed to say whether it changes one of the files above. It knows the usual
    programs and spellings; it is no shell, and what a script or an archive does stays unseen."""

    def __init__(self, folders: Iterable[str], command: str, escapes: bool = True, comments: bool = True) -> None:
        self.how = (escapes, comments)
        self.unquoted = not re.search(r"[\"']", command)
        self.folders = list(folders)          # where the next program may run
        self.visited = list(self.folders)
        self.only_reads = True
        self.checks = 0
        # a variable or a pipe hides the name: then it is enough that the command mentions one of the folders
        self.mentions = bool(_OWN_MENTION.search(re.sub(r"[\"'^]", "", command).replace("\\", "/")))

    def changes_own(self, text: str, depth: int = 0) -> bool:
        if depth > 4:
            raise ValueError("commands nested too deep")
        start, doubt, stack = self.folders, [], []
        for words, targets, end in _simple_commands(text, *self.how):
            here = self.folders
            if self.how == _CMD:  # it writes to a name, never to a pattern
                targets = [t for t in targets if not _WILDCARD.search(t)]
            if any(self._own(t) or self._hidden([t]) for t in targets) or self._writes(words, depth):
                return True
            self.folders = here
            goal = self._goes_to(words)
            if goal is not None:
                self.folders = ([os.path.join(f, os.path.expanduser(goal.replace("\\", "/"))) for f in here]
                                if goal != "-" else self.visited)
                if self.mentions and _VARIABLE.search(goal):
                    self.folders = self.folders + _SWITCH_FOLDERS
                if end in ("|", "&") or not all(map(os.path.isdir, self.folders)):
                    doubt += here  # it may not have worked, or not for what follows
            if doubt and end != "&&":
                self.folders, doubt = self.folders + doubt, []
            self.folders = list(dict.fromkeys(self.folders))
            if len(self.folders) > 16:
                raise ValueError("too many folders")
            self.visited = list(dict.fromkeys([*self.visited, *self.folders]))
            if end == "(":
                stack.append(self.folders)
            elif end == ")" and stack:
                self.folders = stack.pop()
            if self.unquoted and (goal is not None or end == ")"):  # in truth this may be quoted text: nothing is left
                self.folders = list(dict.fromkeys(
                    [*self.folders, *start, *(f for f in self.visited if _is_own(os.path.normpath(f)))]))
        self.folders = start
        return False

    @staticmethod
    def _goes_to(words: list[str]) -> Optional[str]:
        words = list(itertools.dropwhile(lambda w: re.match(r"\w+=", w) or _program(w) in _PREFIXES, words))
        name = _program(words[0]) if words else ""
        if name in _RETURNS:
            return "-"
        if name not in _ENTERS:
            return None
        goals = [w for w in words[1:] if w == "-" or not re.match(r"-|/[dD]$", w)]
        return goals[-1] if goals else "~"

    def _own(self, word: str, **how) -> bool:
        for text in _word_forms(word):
            for folder in self.folders:
                self.checks += 1
                if self.checks > MAX_TARGETS:
                    raise ValueError("too many files")
                if any(_is_own(form, **how) for form in _path_forms(text, folder)):
                    return True
        return False

    def _hidden(self, words: list[str]) -> bool:
        return any(_VARIABLE.search(w) for w in words) and (self.mentions or any(map(_is_own, self.folders)))

    def _writes(self, words: list[str], depth: int) -> bool:
        for word in words:  # inside double quotes these run as well
            if inner := _NESTED.search(word):
                if self.changes_own(word[inner.end():], depth + 1):
                    return True
                at = _past_nested(word, inner.start(), self.how[0])
                while at and (inner := _NESTED.search(word, at)):  # and each further one by itself
                    at = _past_nested(word, inner.start(), self.how[0])
                    if self.changes_own(word[inner.end():at - 1 if at else len(word)], depth + 1):
                        return True
        first, piped = 0, False
        while first < len(words) and (re.match(r"\w+=", words[first]) or _program(words[first]) in _PREFIXES):
            piped, first = piped or _program(words[first]) == "xargs", first + 1
        if first and _program(words[first - 1]) in _PREFIXES:  # `sudo -u me rm`: the options of the prefix come first
            first = next((i for i in range(first, len(words)) if _program(words[i]) in _PROGRAMS), first)
        if first >= len(words):
            return False
        name, args = _program(words[first]), words[first + 1:]
        if name == "git":
            name, args = self._git(args)
        if name in _SHELLS:
            self.only_reads = False
            flag = next((i for i, w in enumerate(args) if re.fullmatch(r"-[a-z]*c|-command|/[ck]", w, re.I)), None)
            inner = args if name == "eval" else args[flag + 1:] if flag is not None else [w for w in args if " " in w]
            return self.changes_own(" ".join(inner), depth + 1)
        if name == "find":
            self.only_reads = False
            return self._find(args, depth)
        self.only_reads &= (name in _READS or name in _ENTERS or name == "tee"
                            or (name.startswith("py") and args[:2] == ["-m", "pytest"]))
        if _CLONES_TOO.get(name, set()) & set(args):
            name = "git clone"
        kind = self._kind(name, args)
        if name in _MAKES:
            if name in _CLONES:
                names = [_folder_of_clone(form) for word in args for form in _word_forms(word)]
                if any(_WILDCARD.search(n) and self._own(n) for n in names):
                    return True
                args = args + names
            if piped and (self.mentions or any(map(_is_own, self.folders))):
                return True
            return (name != "mkdir" and self._hidden(args)) or any(self._makes(w) for w in args)
        if not kind:
            return (name not in _READS or name in ("sort", "git diff", "git log", "git show")) and any(
                self._own(value) for option, value in zip(args, [*args[1:], ""]) if _OUTPUT_OPTION.match(option)
                for value in (option, value))
        plain = [w for w in args if not w.startswith("-")]
        if (self.mentions and (piped or not (plain or name.startswith("git ")))) or self._hidden(args):
            return True
        if kind in (_MOVES, _COPIES):
            return self._copy(name, args, moves=kind is _MOVES)
        if (name in _UNPACKS or name in ("tar", "bsdtar")) and any(map(_is_own, self.folders)):
            return True
        return any(self._own(w, gone=kind is _REMOVES) for w in args)

    def _makes(self, word: str) -> bool:
        """Does a new folder with this path make a place where a second hook would be found?"""
        for text in _word_forms(word):
            for folder in self.folders:
                self.checks += 1
                if self.checks > MAX_TARGETS:
                    raise ValueError("too many files")
                for form in _path_forms(text, folder):
                    form = form.replace("\\", "/").casefold() + "/"
                    if any(form.startswith(place + "/") for place in _missing_places()):
                        return True
        return False

    @staticmethod
    def _kind(name: str, args: list[str]) -> Optional[frozenset]:
        if name in ("tar", "bsdtar"):
            extracts = any(re.fullmatch(r"-[a-zA-Z]*x[a-zA-Z]*|--extract|--get", w) for w in args)
            return _WRITES if extracts or (args and re.fullmatch(r"[a-zA-Z]*x[a-zA-Z]*", args[0])) else None
        if name in _EDITS_WITH_I:
            return _WRITES if any(re.match(r"-[a-zA-Z]{0,8}i|--in-?place", w) for w in args) else None
        return next((kind for kind in (_REMOVES, _MOVES, _COPIES, _WRITES) if name in kind), None)

    def _git(self, args: list[str]) -> tuple[str, list[str]]:
        while args and args[0].startswith("-"):
            if args[0] == "-C" and len(args) > 1:
                self.folders = [os.path.join(f, os.path.expanduser(args[1])) for f in self.folders]
            args = args[2:] if args[0] in ("-C", "-c", "--git-dir", "--work-tree", "--namespace") else args[1:]
        return f"git {args[0]}" if args else "git", args[1:]

    def _copy(self, name: str, args: list[str], moves: bool) -> bool:
        sources, goals, more_goals = [], [], []
        for before, word in zip(["", *args], args):
            if word.startswith("-"):
                if self._own(word):
                    return True
                if joined := re.match(r"(?:-[a-zA-Z]*t(?=[./~\\])|--t[a-z-]*=)(.+)", word):  # -t.. or --target-directory=..
                    more_goals.append(joined[1])
            elif name in ("copy", "move") and re.fullmatch(r"/-?[a-zA-Z]", word):
                continue
            elif name != "rsync" and re.fullmatch(r"-[a-zA-Z]*t|--target-directory|-(?i:dest)\w*", before):
                goals.append(word)
            else:
                sources.append(word)
        copied = list(sources)
        if not goals:
            goals = ["."] if name == "ln" and len(sources) == 1 else [sources.pop()] if sources else []
        if moves and any(self._own(s, gone=name not in ("ln", "mklink")) for s in sources):
            return True
        goals, sources = goals + more_goals, copied if more_goals else sources
        if any(self._own(goal, folders=_CLOSED_FOLDER) for goal in goals):
            return True
        # `cp -r other/.codex .`: the name it gets there counts, and that is the goal's own where no folder is yet
        exact = name != "rsync" and any(re.fullmatch(r"-[a-zA-Z]*T|--no-target-directory", w) for w in args)
        bases = ["." if name == "rsync" and source.endswith("/")
                 else re.split(r"[/:]", source.replace("\\", "/").rstrip("/"))[-1]
                 for given in sources for source in _word_forms(given)]
        if any(re.match(r"--pa" if name != "rsync" else r"-[a-zA-Z]*R|--relative", w) for w in args):
            # the folders above the source come along
            whole = [source.replace("\\", "/").split("/./")[-1].lstrip("/") for source in sources]
            bases += whole
            if any(self._makes(f"{goal}/{path}") for goal in goals for path in whole):
                return True
        for goal in (form for goal in goals for form in _word_forms(goal)):
            for folder in self.folders:
                inside = not exact and os.path.isdir(os.path.join(folder, os.path.expanduser(goal)))
                for base in bases if inside else [*bases, "."]:
                    self.checks += 1
                    if self.checks > MAX_TARGETS:
                        raise ValueError("too many files")
                    for form in _path_forms(os.path.join(goal, base), folder):
                        form = form.replace("\\", "/").casefold()
                        if any(own == form or _wildcard_hits(form, own, hidden=False) for own in _own_paths()):
                            return True
        return False

    def _find(self, args: list[str], depth: int) -> bool:
        starts = args[:next((i for i, w in enumerate(args) if w[:1] in ("-", "(", "!")), len(args))] or ["."]
        run = next((args[i + 1:] for i, w in enumerate(args) if w in ("-exec", "-execdir", "-ok", "-okdir")), [])
        found = starts if any(w.startswith("--pa") for w in run) else [""]  # the folders above a file come along
        if run and any(self._writes([start if w == "{}" else w for w in run if w not in ("+", ";") and (start or w != "{}")],
                                    depth + 1) for start in found):
            return True
        if "-delete" not in args and not (run and (self._kind(_program(run[0]), run[1:]) or _program(run[0]) in _SHELLS)):
            return False
        tests = [(option, value.casefold()) for before, option, value in zip(["", *args], args, args[1:])
                 if option in ("-name", "-iname", "-path", "-ipath", "-wholename") and before not in ("!", "-not")]
        for start in starts:
            for top in (form.replace("\\", "/").casefold() for folder in self.folders for form in _path_forms(start, folder)):
                for own in _own_paths():
                    if (own + "/").startswith(top.rstrip("/") + "/") and (not tests or any(
                            fnmatch.fnmatchcase(own.rsplit("/", 1)[-1] if "name" in option and "whole" not in option
                                                else start.casefold().rstrip("/") + own[len(top.rstrip("/")):], value)
                            for option, value in tests)):
                        return True
        return False


def touches_own_files(call: Call, folders: Iterable[str]) -> tuple[bool, list[str]]:
    """(does the call change one of these files?, the folders its shell command works in)."""
    visited = list(folders)
    if call.kind in ("read", "mcp", "search", "spawn"):
        return False, visited
    for command in call.typed or call.commands:
        only_reads = _surely_read(command)
        for text, *how in _readings(command):
            reader = _ShellReader(folders, text, *how)
            if reader.changes_own(text):
                return True, visited
            visited += [folder for folder in reader.visited if folder not in visited]
            if text == command:
                only_reads &= reader.only_reads
        # What the reader does not surely understand (code in a string, a here-document, a comment) is judged by the
        # look of its text as well.
        flat = _HARMLESS_REDIRECT.sub(" ", re.sub(r"[\"'^]", "", command).replace("\\", "/"))
        named = _OWN_IN_COMMAND.search(flat) or (_OWN_NAME.search(flat) and any(map(_is_own, visited)))
        if (named and _WRITE_SIGN.search(flat) and not only_reads) or _FOLDER_GONE_IN_CODE.search(flat):
            return True, visited
    return any(_is_own(form) for path in call.paths for folder in visited for form in _path_forms(path, folder)), visited


# -- the answer ---------------------------------------------------------------

# With the guard gone these still run: they change nothing and send nothing, in every option they have.
_PLAIN_READ = re.compile(r"\s*(?:ls|pwd|cat|head|tail|wc|grep|git status)(?:[ \t][^;&|<>`$()\r\n]*)?\Z")


def _harmless(call: Call) -> bool:
    if call.kind == "shell":
        return bool(call.commands) and all(_PLAIN_READ.match(c) for c in call.commands)
    return call.kind in ("read", "search", "spawn")


def _codex_asks(payload: dict) -> bool:
    """True when the session log shows that Codex itself stops a network command of this turn: approvals go to the
    user and the sandbox has no network. `permission_mode` alone proves nothing: it also says "default" in a session
    with full access. Commands the owner allowed for good are not in the log: Codex runs those without a question. No
    log, no entry for the turn or an unknown shape: False."""
    turn = payload.get("turn_id")
    if payload.get("permission_mode") != "default" or not isinstance(turn, str) or not turn:
        return False
    found = False
    try:
        with open(str(payload.get("transcript_path")), "rb") as log:
            log.seek(0, os.SEEK_END)
            log.seek(max(0, log.tell() - 8_000_000))
            for line in log:
                if b'"turn_context"' not in line or turn.encode() not in line:
                    continue
                entry = json.loads(line)
                context = entry.get("payload") or {}
                if entry.get("type") != "turn_context" or context.get("turn_id") != turn:
                    continue
                sandbox = context.get("sandbox_policy") or {}
                if (context.get("approval_policy") not in ("on-request", "untrusted")
                        or context.get("approvals_reviewer") != "user"
                        or sandbox.get("type") not in ("read-only", "workspace-write")
                        or sandbox.get("network_access", False) is not False):
                    return False
                found = True
    except Exception:  # noqa: BLE001 - an unreadable log proves nothing
        return False
    return found


def _marked_local(runtime: str, call: Call) -> bool:
    """The owner's mark #local on any text of a call that hands work to a helper."""
    if (runtime, call.tool) == ("antigravity", "send_message"):
        return False  # its own hook judges it: that one knows a report to the parent
    marked_local = _load("_vault_privacy", ROUTER_LIB / "privacy_signals.py").marked_local
    return any(map(marked_local, _load("_vault_route", ROUTER_LIB / "route.py").texts(call.args)))


def decide(runtime: str, call: Call, payload: dict) -> Decision:
    """The guard's answer in what this runtime can say; see the table in README.md."""
    dialect = DIALECTS[runtime]
    if call.problem:
        return Decision(DENY, f"vault hook: {call.problem}, so the integrity guard cannot judge it.")
    if any(len(c) > MAX_COMMAND for c in call.commands):
        return Decision(DENY, f"vault hook: a command of more than {MAX_COMMAND} characters is not checked. Write the "
                              "content to a file with the file tool and run a short command.")
    if len(call.files) + len(call.urls) > MAX_TARGETS:
        return Decision(DENY, f"vault hook: a call with more than {MAX_TARGETS} files or addresses is not checked. "
                              "Split the work by folder.")
    if call.kind == "spawn" and _marked_local(runtime, call):
        return Decision(DENY, "vault hook: `#local` in this brief keeps the work on this machine, and every helper agent runs "
                              "on a cloud model. Use a model on this machine, or ask the owner.")
    own, folders = touches_own_files(call, _folders(payload, call))
    if own:
        return Decision(DENY, f"vault hook: {_OWN_REASON}")
    try:
        action, control, reason = ask_guard(call, folders)
    except (Exception, SystemExit) as exc:  # noqa: BLE001 - whatever is wrong with the guard, its protection stays
        if _harmless(call):
            return Decision()
        return Decision(DENY, f"vault hook: the integrity guard cannot answer ({type(exc).__name__}). Until it is "
                              "repaired only reading is allowed; tell the owner.")
    reason = reason[:MAX_REASON]
    if action == DENY:
        return Decision(DENY, reason or f"integrity guard {control}")
    if action == ASK and not dialect["ask"]:
        if call.kind == "shell" and control in dialect["asks_itself"] and _codex_asks(payload):
            return Decision(context=f"integrity guard {control}: the owner has to approve this. {reason}")
        return Decision(DENY, f"{reason.rstrip(' .')}. This needs the owner's approval and {dialect['name']} cannot "
                              "ask for it here. The owner can run it in a terminal or add the destination to the guard's allowlist by "
                              "hand; do not look for another way around it.")
    return Decision(action, reason)


def decide_tool(runtime: str, event: str, payload: dict) -> Decision:
    """parse() and decide() for one tool event; whatever goes wrong on the way is a deny."""
    try:
        return decide(runtime, parse(runtime, event, payload), payload)
    except (Exception, SystemExit) as exc:  # noqa: BLE001 - see the contract above
        return Decision(DENY, f"vault hook: this call cannot be read ({type(exc).__name__}).")


# -- session and prompt events: the router ------------------------------------

def session_context(runtime: str) -> str:
    dialect = DIALECTS[runtime]
    return ("AI Memory Vault: follow AGENTS.md. Before substantial work ask for a route: tool vault_route of the MCP "
            f"server vault-memory ({dialect['vault_tools']}), or `{ROUTER_COMMAND}` from the repository root. The same "
            "server finds and reads vault notes (vault_resolve, vault_read, memory_search). Open the one skill you "
            "need by its path, .agents/skills/<name>/SKILL.md; do not read the list of skills.") + dialect.get("helpers", "")


def shared_route(runtime: str, text: str, *, local_only: bool = False, cloud_ok: bool = False):
    """(the shared router's answer, the function that renders its line); also asked by the Antigravity prompt hook."""
    sys.path.insert(0, str(PACKAGES))
    from routing.unified_route import render_line, unified_route  # noqa: E402
    return unified_route(text, runtime=runtime, local_only=local_only, cloud_ok=cloud_ok), render_line


def prompt_context(runtime: str, call: Call) -> str:
    """The route of the owner's prompt as one line, or "" (short answers, slash commands, machine-made turns, and a route
    that says nothing: the session does the work, with no skill, no reviewer and no mark). With the mark #local there is
    always a line: nothing else tells these runtimes that the work stays here."""
    if call.agent:  # a helper agent's brief is not a prompt of the owner
        return ""
    shared = _load("_vault_hook_shared", ROUTER_LIB / "hook_shared.py")
    if shared.disabled_by_env():
        return ""
    prompt, typed = shared.owner_text(call.text)
    text = _load("_vault_route", ROUTER_LIB / "route.py").without_command(prompt)[0]
    local = _load("_vault_privacy", ROUTER_LIB / "privacy_signals.py").marked_local(text)
    if not local and (prompt.startswith("/") or len(prompt.split()) < 4):
        return ""
    try:
        cloud = not local and "#cloud" in shared.owner_marks(text, typed)[0]
        answer, render_line = shared_route(DIALECTS[runtime]["router_name"], text, local_only=local, cloud_ok=cloud)
        if answer.get("status") == "error":
            raise ValueError(answer.get("reason"))
    except Exception as exc:  # noqa: BLE001 - the mark does not need the router
        if not local:
            raise
        return (f"vault-route: run_in=local (#local: no helper agent and no cloud model for this work; class unknown:"
                f" {type(exc).__name__})")
    skill = answer.get("skill") or {}
    if (not (local or cloud or skill) and answer.get("status") == "ok" and answer.get("run_in") == "main"
            and not (answer.get("verify") or {}).get("required")):
        return ""
    # rule 7 of AGENTS.md, repeated where work starts that changes something: also a deploy or a delete without a class
    kind, risk = answer.get("task_class"), answer.get("risk")
    ask = kind == "implement" or (answer.get("verify") or {}).get("required") and (
        kind not in ("explore", "summarize", "review") or kind == "summarize" and risk == "critical")  # "format my usb stick"
    ask = "; end with USED, SEEN, LOST, PROVEN" if ask else ""
    return render_line(answer) + (f" (read {skill['path']})" if skill.get("path") else "") + ask


def answer_for(runtime: str, event: str, payload: Optional[dict]) -> Optional[dict]:
    """The native answer to one event. `payload` None: there was none, or it was not a JSON object."""
    kind = DIALECTS[runtime]["events"][event]
    if kind == "tool":
        decision = (decide_tool(runtime, event, payload) if payload
                    else Decision(DENY, "vault hook: this call came without a description, or with one that cannot "
                                       "be read or is too large to check."))
        return render(runtime, event, decision)
    try:
        call = parse(runtime, event, payload or {})
        text = session_context(runtime) if kind == "session" else prompt_context(runtime, call)
    except (Exception, SystemExit) as exc:  # noqa: BLE001 - see the contract above
        print(f"vault hook: no route for this prompt ({type(exc).__name__}: {str(exc)[:200]})", file=sys.stderr)
        text = ""
    return render(runtime, event, Decision(context=text))


def read_stdin() -> Optional[dict]:
    try:
        raw = sys.stdin.buffer.read(MAX_PAYLOAD + 1)
        if len(raw) > MAX_PAYLOAD:
            return None
        data = json.loads(raw.removeprefix(b"\xef\xbb\xbf").decode("utf-8", "replace"))
    except Exception:  # noqa: BLE001 - not JSON, or nested too deep to read
        return None
    return data if isinstance(data, dict) else None


def main(argv: Optional[list[str]] = None) -> int:
    import argparse
    parser = argparse.ArgumentParser(description="Hook of the AI Memory Vault for Codex, Gemini CLI and Antigravity.")
    parser.add_argument("--runtime", required=True, choices=[*DIALECTS, *ALIASES])
    parser.add_argument("--event", required=True)
    options = parser.parse_args(argv)
    runtime = ALIASES.get(options.runtime, options.runtime)
    if options.event not in DIALECTS[runtime]["events"]:
        parser.error(f"{runtime} event must be one of {', '.join(DIALECTS[runtime]['events'])}")
    answer = answer_for(runtime, options.event, read_stdin())
    if answer is not None:
        sys.stdout.buffer.write(json.dumps(answer).encode("ascii"))
        sys.stdout.buffer.flush()
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
