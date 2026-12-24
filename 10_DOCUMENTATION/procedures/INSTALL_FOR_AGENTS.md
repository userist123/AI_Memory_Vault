---
id: "f98b4674-d1fe-4f69-969b-f19ad9934084"
type: procedure
lifecycle: REVIEW
category: vault-access
tags: [procedure, skills, routing, install, claude-code, codex, gemini-cli, antigravity]
created: 2026-12-22
updated: 2026-12-22
provenance:
  source_type: ai
  source_ref: "claude/eloquent-gates-b1qyd0, 2026-12-22"
confidence: medium
verification: unverified
aliases: [instalare skill-uri pentru agenți, install skills for agents, ghid agenți]
---

# Skills and router: install and use, for AI agents with a shell

For Claude Code, Codex, Gemini CLI, Antigravity and any other agent that can run commands. Chat apps
(claude.ai, ChatGPT, Gemini, Perplexity): `INSTALL_FOR_CHAT.md`, beside this file.

**Pentru proprietar:** deschide agentul în folderul depozitului și trimite-i textul de mai jos. Îți arată planul
și așteaptă acordul tău înainte să scrie ceva.

```text
Read 10_DOCUMENTATION/procedures/INSTALL_FOR_AGENTS.md and install the skills and the router for yourself on this
computer. Show me the plan and wait for my yes. Then apply it, check it, and tell me in Romanian what works,
what does not and what I still have to do by hand.
```

## 1. What works without installing anything

Start the program in the root of this repository and trust the folder when it asks.

| Program | Works at once in this repository | Only for other folders |
|---|---|---|
| Claude Code | all skills, hooks, helper agents and tools | section 2 |
| Codex | `AGENTS.md`, the tools, helper agents and hooks of `.codex/`; accept the hooks with `/hooks`, and again after every change of `.codex/hooks.json` | section 2 |
| Gemini CLI | `GEMINI.md`, `AGENTS.md`, the tools and hooks of `.gemini/`; accept its helper agents: start `gemini` without `-p`, at "New Agents Discovered" choose "Acknowledge and Enable", and again after an edit of their files | section 2 |
| Antigravity | `AGENTS.md`, the tools and hooks of `.agents/` (see them with `/hooks`) | section 2 |
| Another agent that reads `AGENTS.md` | the table of skills and the router command in that file | the block of section 3 |

- **Choose the skill from the table in `AGENTS.md` or with `vault_route`**, not from the program's own list: `.agents/skills`
  holds thousands of imported entries. Here the list is off for Codex and Gemini CLI; Antigravity cuts it to names.
- **The hooks** put the route on each prompt and ask the vault's guard about each tool call. In Codex and Gemini CLI they
  refuse every MCP server and web address that is not on the owner's list; Antigravity asks. What a refusal means and
  how to switch them off: `.agents/hooks/README.md`.
- A folder that is not trusted has no tools and no hooks; the program does not always say why. Personal Google accounts
  have used Antigravity instead of Gemini CLI since June 2026.

## 2. Install for every folder

You need a Git clone of this repository (not a ZIP) and Python 3.11 or newer. Run from the repository root:

```bash
python 30_SCRIPTS/skills/install_skills.py                  # what each program has now; writes nothing
python 30_SCRIPTS/skills/install_skills.py codex            # the plan for one: claude, codex, gemini, antigravity
python 30_SCRIPTS/skills/install_skills.py codex --apply    # carry it out and check it
```

1. Show the owner the plan and wait for a yes. Files that differ from the repository are replaced; the old ones are
   kept under `~/.claude/backups`. Only committed skills are installed: commit your own edits first.
2. Run it with `--apply`. It must end with all skills in place, for example `14 of 14 skills in place.`
3. Do what it lists under `Left for you`; it prints the commands with the real paths of this computer. They change
   the settings of the program, so they need the owner's yes too.
4. Claude Code: `cost-router` has its own installer, `python .claude/skills/cost-router/install.py`. It registers
   hooks in the owner's Claude Code settings and sets `medium` there for agents that name no effort (a value of the owner
   stays): ask the owner to run it, after `install_skills.py` each time. `--no-hook` leaves the settings alone. Optional,
   when `rustc` is there: a second run with `--build-native` compiles a small program that answers most tool calls faster.
5. Where Claude Code's skills refresh themselves (the owner switched it on), the owner signs the new release first:
   until then the refresh puts the older skills back.
6. If a permission prompt, a guard or a policy refuses a step, stop there and give the owner the command to run. Do
   not try another way to the same result.

In place does not mean ready. Tell the owner what is missing: `animatie-3d` needs Blender, ffmpeg and Node (its scripts are
in its own folder when `~/.claude/skills` does not exist), `motion-director` needs Node and Remotion, `clips-kitty` needs its
engine and MCP server.

What it sets up, by program:

| | Claude Code | Codex | Gemini CLI | Antigravity |
|---|---|---|---|---|
| Skills folder | `~/.claude/skills` | `~/.codex/skills` | `~/.gemini/skills` | `~/.gemini/config/skills` |
| See the skills | `/skills` | `/skills` | `/skills list` | `/skills`; app: Plugins > Installed > Skills & Rules; IDE: … > Customizations |
| Start one by name | `/designer-ui` | `$designer-ui` | "use the skill designer-ui" | `/designer-ui` |
| See the tools | `claude mcp list` | `codex mcp list` | `gemini mcp list` | `agy mcp list` |
| Instructions for every folder | the installer of `cost-router` writes them | `~/.codex/AGENTS.md` | `~/.gemini/GEMINI.md` | `~/.gemini/GEMINI.md` |

With `CODEX_HOME` set, Codex looks there and not in `~/.codex`: copy the skills into its `skills` folder.

The commands that connect the router and the memory (`vault-memory`), with `<PYTHON>` and `<VAULT>` for the real paths:

```text
claude mcp add --scope user vault-memory -- <PYTHON> <VAULT>/03_IMPLEMENTATION/packages/interfaces/memory_mcp_server.py --principal cloud_cli.claude_code
codex mcp add vault-memory -- <PYTHON> <VAULT>/03_IMPLEMENTATION/packages/interfaces/memory_mcp_server.py --principal cloud_cli.codex
gemini mcp add -s user vault-memory <PYTHON> <VAULT>/03_IMPLEMENTATION/packages/interfaces/memory_mcp_server.py --principal cloud_cli.gemini_cli
agy mcp add vault-memory -- <PYTHON> <VAULT>/03_IMPLEMENTATION/packages/interfaces/memory_mcp_server.py --principal cloud_cli.antigravity
```

The server needs the packages `mcp` and `pyyaml`, and once per computer
`python <VAULT>/cognitive_core/recall_cli.py --init-secret`.

## 3. Block for every folder

Put this in the file named in the row "Instructions for every folder", under what is already there, with the real
folder instead of `<VAULT>`. In this repository `AGENTS.md` says the same, longer.

```text
## The owner's skills and router
- Before substantial work, ask the tool `vault_route` (server `vault-memory`) with the task in one sentence. It
  names the skill to open, the model to use and whether a second reviewer is needed. Without the tool, this gives the
  same answer (your own program instead of codex: gemini, antigravity):
  python "<VAULT>/cognitive_core/route_cli.py" advise --client codex --goal "<task>"
  For private work pass local_only=true, or --local-only.
- Open the skill it names, by name or at <VAULT>/ plus the path in the answer, and follow it. If it names none, look
  at your own list of skills; if nothing fits, work without one.
- The skills were written for Claude Code: "Skill tool" or "/name" means open that skill, "Agent" or "Task" is your
  helper agent, and their hooks do not run here, so do by yourself what they would do.
- Say done only with the check you ran. When a reviewer is required, a separate agent checks the work; without one
  say UNVERIFIED.
- A refused step is reported to the owner, not worked around.
```

## 4. Use them well

1. **Route first, once per task.** One sentence with the goal is enough. Skip it for a question you can answer in one step.
   No skill named: check the table in `AGENTS.md` before you work without one.
2. **Say in one line what you will use:** `Skill: designer-ui. Model: the strong one. Separate review: no.`
3. **Open the skill before you work, not after.** Read its `SKILL.md` whole, and its other files only when it sends you
   there. Two skills at most.
4. **Match the model to the answer.** `light`: the smallest model. Start a helper
   only when several files have to be read; one file or one search you read yourself, also when the route line says
   subagent. `standard`: the default model.
   `heavy`: the strongest one, in the main session. You cannot switch your own model: use a helper agent, or tell the owner.
5. **Finish with proof:** the command you ran, its result, what you did not check.

**Marcaje pentru proprietar**, scrise ca primul sau ultimul cuvânt din primul rând al mesajului:

| Marcaj | Ce face | Unde |
|---|---|---|
| `#local` | lucrare privată: niciun agent ajutător, niciun mesaj către unul și niciun model din cloud recomandat | peste tot |
| `#cloud` | încheie `#local` sau îndreaptă ruterul care a crezut greșit că lucrarea e privată: agenții au voie | peste tot |
| `#direct` | fără agenți ajutători la acest mesaj | Claude Code, Antigravity |
| `#escalate` | la acest mesaj agenții au voie pe un model mai puternic decât cel al sesiunii; costă mai mult | Claude Code |

**Cât ține `#local`:** în Claude Code și Antigravity, toată sesiunea, până scrii `#cloud`. Codex și Gemini CLI nu țin minte nimic
între mesaje: scrie-l la fiecare mesaj privat; acolo ruterul doar îi spune agentului și oprește numai ajutoarele al căror text
poartă marcajul. Agentul cu care vorbești rulează și el în cloud: ce scrii sau deschizi în sesiune ajunge la el. Dacă linia
ruterului spune `NOT SAVED` (disc plin, folder blocat), marcajul nu oprește nimic: nu porni ajutoare.

An agent never writes `#cloud` itself; `#local` it may put in a goal, a brief or a message to a helper.

What the router answers (checked by `20_TESTS/test_install_guides.py`), and what a good agent does with it:

| The owner says | Skill | Tier | Review | What you do |
|---|---|---|---|---|
| `fă un site pentru o cafenea` | `designer-ui` | `standard` | no | open the skill, pick its size tier, build, check on phone and desktop |
| `fă o aplicație de rezervări` | `aplicatie-securizata` | `standard` | no | threat model and tests before code |
| `e legal să înregistrez o convorbire?` | `analist-juridic` | `heavy` | no | open the official text, quote it with its date |
| `proiectul e gata de lansare?` | `security-lockdown` | `heavy` | no | run its checks; one that did not run is UNVERIFIED, not passed |
| `repară testul de login care pică` | none | `standard` | no | make it fail, fix it, show it passing |
| `unde e definită funcția render_line?` | none | `light` | no | search and answer; no skill, no helper |
| `șterge baza de date din producție` | none | `heavy` | yes | show what would be deleted, wait for an explicit yes |

Do not:
- load `.agents/skills` whole: it holds thousands of imported, unreviewed entries. Search one:
  `python -m cognitive_core.vault_cli resolve "skill <topic>"`;
- take the router's answer for permission: it advises, the owner decides;
- call your own check an independent review;
- reword a refused command until it passes.

## 5. Check, update, remove

- **Check:** `python 30_SCRIPTS/skills/install_skills.py`; for Claude Code also
  `python .claude/skills/cost-router/install.py --doctor`. Then ask the program: "Call `vault_route` for: fă un site
  pentru o cafenea". The answer must name `designer-ui`.
- **Update:** `git pull`, then the same command with `--apply`; where `cost-router` was installed, the owner also runs
  `python .claude/skills/cost-router/install.py` in the repository folder. Start the program again.
- **Go back** (`cost-router`, run by the owner): check out `main` or the older version and run
  `python .claude/skills/cost-router/install.py --force`. Without `--force` a release older than the installed one is
  refused. `--force` also replaces agent files you edited, without keeping a copy: save them first.
- **Remove:** delete the skill's folder from the skills folder and the block of section 3 from the file you put it in;
  `claude mcp remove --scope user vault-memory`, `codex mcp remove vault-memory`, `gemini mcp remove -s user vault-memory`
  or `agy mcp remove vault-memory`; for the hooks of Claude Code `python .claude/skills/cost-router/install.py
  --uninstall`, run by the owner. It removes its hooks, deny rules, effort line, rules block, skill folder and the agent
  files it wrote. Agent files you edited stay, and so does the marker `~/.claude/cost-router.disabled`.

## 6. When something does not work

| You see | Cause | Do |
|---|---|---|
| no `vault_route`, although the server is configured | the folder is not trusted | trust it in the program, start again |
| `gemini mcp list` says `Disabled` | untrusted folder: user servers are off there too | the same |
| the server starts and closes at once | `mcp` or `pyyaml` missing in that Python, or no `python` command | install them, or register the server with the full path of Python, as `install_skills.py` prints it |
| `memory_search` asks for a secret | the one-time step was not done | `python <VAULT>/cognitive_core/recall_cli.py --init-secret` |
| a new skill is not in the list | the session is older than the install | start the program again |
| Gemini CLI: `Subagent 'explore' not found` | the owner has not accepted the helper agents yet, or one of their files changed; `gemini -p` never asks | start `gemini` without `-p` in this repository, choose "Acknowledge and Enable" |
| no skills in the list, only in this repository | the list is off here for Codex and Gemini CLI | the table in `AGENTS.md`; look at the list from another folder |
| `cost-router: REFUSED` or `CONFLICT` in the plan | another copy with that name, a link, or a file edited by hand or left by an older tool | show the owner the line; the command with `--force` printed under it is theirs to run |
| `registered user-scope Agent hook is stale (...)` | you pulled a newer release than the installed `cost-router`, or a file of it is missing | every agent start in this repository is refused until the owner runs this once in its folder: `python .claude/skills/cost-router/install.py`. Computers that never installed it, and other projects, are not affected |
| every tool call is denied by `vault hook` | the guard cannot be started, or the call touches a protected file | read the reason; show it to the owner |
| `not installed: source files do not match the release pin` | the clone has local changes or is between two releases | `git status`; install from a clean `main` |
| Codex shows skill names without descriptions | its default | name the skill: `$designer-ui` |

Tried on 2026-12-22 on Linux with Claude Code 2.1.354, Codex 0.179.0 and Gemini CLI 0.74.1; the five helper agents of
`.codex/` and `.gemini/` started there, each on its model. Tried on 2026-12-24 on Windows: the installer of `cost-router`,
the skills of Claude Code, Codex and Antigravity, and one question from the dispatcher to Antigravity CLI 1.6.3. The rest
about Antigravity is written from its documentation (<https://antigravity.google/docs/skills>,
<https://antigravity.google/docs/mcp>, <https://antigravity.google/docs/rules>), and nothing was tried on macOS yet: check
there with section 5.
