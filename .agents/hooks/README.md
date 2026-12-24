# Hooks of the vault outside Claude Code

`vault_hook.py` gives Codex, Gemini CLI and Antigravity the same router and the same integrity guard as Claude Code.

| Runtime | Registered in | At a prompt | At every tool call |
|---|---|---|---|
| Codex | `.codex/hooks.json` | route line of `unified_route` | guard |
| Gemini CLI | `.gemini/settings.json` | route line of `unified_route` | guard |
| Antigravity | `.agents/hooks.json` | `cost-router/hook_antigravity.py`: route, repository map | guard, then model, router and resume rules |

At session start each one names the router (`vault_route`, or `python -m cognitive_core.route_cli advise --goal "<task>"`).

The owner's marks count as the first or the last word of a prompt's first line. `#local`: the work stays on this machine; a
brief or a message to a helper that carries it there is refused, also with a model name. `#cloud` lifts a wrong private reading.
Codex and Gemini CLI keep nothing between prompts: a mark counts for the prompt that carries it, `#local` always gets a line
with `run_in=local`, and nothing but that line stops a helper whose brief lacks the mark. Antigravity holds a typed `#local`
until the owner types `#cloud`, and a private wording for the short follow-ups; meanwhile it starts no helper and sends none a
message (`COST_ROUTER_ENFORCE=0` lifts this). A line with `NOT SAVED` says that nothing holds, because the state could not be written.

## Antigravity: route once per prompt, short skill list

The route and the long-session warning are injected once per prompt, as a system message; a helper's conversation gets
none. `.agents/skills.json`, written by `30_SCRIPTS/skills/build_skill_pointers.py`, excludes the imported skill folders
from Antigravity's skill list (also a personal skill with the same folder name). An excluded skill still opens by its
path. The file was not tried in the program itself: the owner sees the effect in `/context`, row Skills.

## What the guard's answer becomes

| Guard's answer | Codex | Gemini CLI | Antigravity |
|---|---|---|---|
| deny (every control) | deny | deny | deny |
| ask, network command (C2, C4) | deny, unless its session log shows that Codex asks itself | deny | ask |
| ask, anything else (C3, C5, fetch) | deny | deny | ask |
| no answer (guard missing or broken) | deny, reading goes on | deny, reading goes on | deny, reading goes on |

Codex and Gemini CLI have no "ask" for hooks. The deny says how to approve: run the command in a terminal, or add the
destination to the guard's allowlist by hand. "Shows" means: approval `on-request` or `untrusted` by the user and a sandbox
without network in this very turn; a command you allowed for good runs unasked even then. Gemini CLI hides its approval mode.
The three files above, `.codex/config.toml`, this folder, the Antigravity hook with its `lib`, their folders and a second copy in
`.agents/.agents` or `../.agents/skills/cost-router` are closed to file tools and the usual shell commands; in doubt it is a deny.
Read them with `cat`, `jq` or `git show`, and write documents about them with the file tool.

## Switching on and off

- **Codex** runs project hooks only in a trusted project and after you accept them with `/hooks`, again after every edit of
  `.codex/hooks.json`. It does not ask again when `vault_hook.py` changes. Off: `/hooks`.
- **Gemini CLI** reads `.gemini/settings.json` only when it is started in the repository root and the folder is trusted; it
  warns when a hook is new or changed. Off for you: `/hooks disable-all`. The helper agents of `.gemini/agents` start only after
  you accept them once ("Acknowledge and Enable"; `gemini -p` never asks), and again after an edit of their files.
- **Antigravity**: check with `/hooks` that the three events are listed. `COST_ROUTER_OFF=1` stops the routing, not the guard.

Start Codex in the root on Windows; elsewhere its hooks find the root through git. The hooks take `python3`, then `python`.
The memory server needs a `python` command and the repository root as the start folder. Codex and Gemini CLI list no skills
here on purpose (`.agents/skills` holds thousands): use the table in `AGENTS.md`, or `$name` in Codex for an installed one.

## Optional: vault look-ups without questions in Gemini CLI

Your own file `~/.gemini/policies/vault-read.toml`. `memory_propose` still asks. Do not set `"trust": true` instead.
```toml
[[rule]]
mcpName = "vault-memory"
toolName = "*"
toolAnnotations = { readOnlyHint = true }
decision = "allow"
priority = 100
```

## Not covered

- Chat apps and local models have no hooks: they get the text rules only.
- Hooks see tool calls, not what a program does: a script, an archive, a patch file or Git changing the whole tree (branch,
  pull, reset, `restore .`, `checkout <ref> -- .`, `clean -xdf`, `subtree add`) can replace these files: look at `git status` and `/hooks`.
- Antigravity: its hook schema, start folder, matcher and tool fields come from its change log, not from a test. A hook that
  crashes or times out lets the call through there; without any Python only a POSIX shell still answers "deny".
- The Windows forms of the commands (`cmd.exe` for Codex, PowerShell for Gemini CLI) have not been run on Windows.
- `dfir-analyst` has no role file (`30_SCRIPTS/skills/build_native_agents.py`): its evidence stays on the computer.
