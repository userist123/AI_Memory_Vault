# 30_SCRIPTS/skills

## skill_manifest.py - which skill copies are installed, and do they match a release?

Skills reach the agents' folders through different paths (`skill_sync.py` for Claude, hand installs for
Antigravity, `build_provider_skills.py` for Codex), and nothing checked that the result matches a
release. `skill_manifest.py` does that without touching the pin-covered files in
`.claude/skills/cost-router`. Stdlib only, Python 3.11+, run it with `python -I`.

```
python -I 30_SCRIPTS/skills/skill_manifest.py build  --repo <vault> --commit <sha> --out manifest.json
python -I 30_SCRIPTS/skills/skill_manifest.py verify --manifest manifest.json --home C:\Users\<user> [--target claude|codex|gemini|antigravity|all]
python -I 30_SCRIPTS/skills/skill_manifest.py repair --manifest manifest.json --repo <vault> --home C:\Users\<user> --target claude          # plan only
python -I 30_SCRIPTS/skills/skill_manifest.py repair ... --apply                                                                           # do it
```

- `build` reads the commit through git (never the working tree). Per skill under `.claude/skills` and
  `.agents/skills`: name, source, git tree hash, per-file sha256 (raw and CRLF-folded), size, commit
  date, `portable`, and the targets it is installed on. Same commit + same targets file gives a
  byte-identical manifest.
- `verify` never writes. Statuses: identical, eol-only (CRLF vs LF, not drift unless `--strict-eol`),
  extra-local-file (informational: `.bak`, `.curatenie.json`), drifted, missing, junction,
  provider-managed. Exit 0 = ok, 1 = drift or missing, 2 = error.
- `repair` prints a plan by default. `--apply` writes the commit's files over drifted or missing ones,
  saving every replaced file under `<home>/.claude/backups/skill-manifest-<UTC>/<target>/<skill>/`.
  It never deletes extra files and a second `--apply` is a no-op. It refuses (and writes nothing for that
  skill) when the skill dir, any folder inside it, the target root chain below the home dir (for example
  `.claude/skills`) is a junction or symlink, or when a folder sits where a file belongs. A junction or
  symlink in the backup chain (`.claude/backups/...`) aborts the whole apply with exit 2 before any write.
  Names that alias on Windows are refused everywhere: device names (CON, NUL, COM1, CONIN$...), a trailing
  dot or space, case-only duplicates and NTFS 8.3 short names (`REFERE~1.MD`). A skill is all-or-nothing: one refused file means none of its files are
  written. The home dir itself is not link-checked. All destinations are checked before the first write;
  if a write still fails (OSError) the exit code is 2 and the files already written and the backup dir
  are printed. It refuses manifest paths with `..`, absolute or drive paths, and (in build, verify and
  repair) Windows aliasing names: device names (CON, PRN, AUX, NUL, COM0-9, LPT0-9, any extension, any
  case), components ending in `.` or a space, and names in one skill that differ only by case. It checks
  each blob against the manifest sha256 before writing anything.
- `skill_targets.json` says where each agent reads skills (`paths`, relative to the home dir) and which
  skills this PC installs there. Gemini CLI reads `~/.gemini/skills`, Antigravity `~/.gemini/config/skills`.
  A skill with `managed_by` (the cost-router packages of Codex, Gemini CLI and Antigravity) is only checked
  for existence here and repair leaves it alone; its content, the Antigravity hook included, is checked by
  `python 30_SCRIPTS/skills/build_provider_skills.py verify --runtime antigravity --dest ~/.gemini/config/skills`
  (or `codex`, `gemini_cli` with their own folder).
- `portable` is a best-effort heuristic: false when the SKILL.md body mentions a Claude-only tool
  (`mcp__*`, "Agent tool", "Task tool", "Skill tool", TodoWrite, SendMessage, AskUserQuestion,
  ExitPlanMode, subagent_type). It does not prove another agent can run the skill.
- Skills outside the two source roots (for example `document-uman`, which lives in `00_GOVERNANCE`) are not
  covered. Skills present in a target folder but not listed in `skill_targets.json` are reported as
  "not in manifest (ignored)", never changed.

Tests: `20_TESTS/test_skill_manifest.py` (temp dirs and a throw-away git repo only).

## usage_report.py - which skills, MCP servers and agent types are actually used?

Read-only reporter, stdlib only, run with `python -I`. It streams Claude Code transcripts
(`<home>/.claude/projects/**/*.jsonl`) and, best effort, Codex sessions (`<home>/.codex/sessions/**/*.jsonl`)
and keeps, per assistant `tool_use` record, only the date, the tool name and: the skill name (Skill), the
`subagent_type` (Agent/Task), or server and tool (`mcp__<server>__<tool>`). Prompt and response text, other
tool inputs, paths and arguments are never read into the result. Malformed lines are skipped.

```
python -I 30_SCRIPTS/skills/usage_report.py [--home C:\Users\<user>] [--out <dir>] [--today YYYY-MM-DD]
```

- Output in `--out` (default `<home>/.claude/usage/`): `usage-<date>.json`, `report-<date>.md`, `report.md`.
  Per skill, MCP server and agent type: count in the last 7/30/90 days and last used date, in a stable order.
- It compares with installed skills (`~/.claude/skills`, `~/.codex/skills`, `~/.gemini/skills`,
  `~/.gemini/config/skills`) and with configured MCP server names (keys of `mcpServers` in `~/.claude.json`,
  top level and per project; values, env and headers are never read out) and lists "not used in 30 days"
  candidates. Report only: it never disables anything.
- Retention: it deletes its own `usage-*.json` / `report-*.md` older than 90 days in `--out`, nothing else.

Tests: `20_TESTS/test_usage_report.py` (synthetic transcripts in tmp dirs, includes a privacy test).

## install_skills.py - one command per AI program

Installs the owner's skills for the current user, so that they work in every folder, and prints what is left for a
person: the command that connects the router and the memory, and the text for the program's own instruction file.
It uses `skill_manifest.py` for the skills and `build_provider_skills.py` for the `cost-router` package; Claude Code's
`cost-router` keeps its own installer. It never changes the settings of a program. The guide for the AI that runs it:
`10_DOCUMENTATION/procedures/INSTALL_FOR_AGENTS.md`.

```
python 30_SCRIPTS/skills/install_skills.py                  # what each program has now; writes nothing
python 30_SCRIPTS/skills/install_skills.py codex            # the plan for one; writes nothing
python 30_SCRIPTS/skills/install_skills.py codex --apply    # carry it out and check it
```

Exit codes: 0 in place (or a plan without obstacles), 1 something is missing or refused, 2 it could not run.
Tests: `20_TESTS/test_install_skills.py`.

## build_chat_packages.py - the skills as files for chat apps

Packs the skills that make sense in a chat (`chat_packages.json`: which files, what is not in the chat edition, and why
the others are left out) as one plugin for claude.ai, Perplexity and ChatGPT, as single skills, and as plain files for
plans without skills. It checks the limits of those apps and writes only to an empty folder outside the repository. The
guide for the person who uploads them: `10_DOCUMENTATION/procedures/INSTALL_FOR_CHAT.md`, packed as `START_HERE.md`.

```
python 30_SCRIPTS/skills/build_chat_packages.py --check     # build in memory, check, write nothing
python 30_SCRIPTS/skills/build_chat_packages.py --out DIR   # write the packages
```

A new owner skill must be entered in `chat_packages.json` (`skills`, or `not_in_chat` with the reason).
Tests: `20_TESTS/test_chat_packages.py`.

## build_skill_pointers.py and build_provider_skills.py - the same skills on Codex, Gemini CLI and Antigravity

The text of an owner skill lives once, in `.claude/skills/<name>`. The other runtimes look in
`.agents/skills`, where `build_skill_pointers.py` writes a short pointer: name, when to use the skill, which
file to open, what Claude's tool names mean there and what is missing. Run it after every change of an owner
`SKILL.md` and commit the result; a new owner skill must be entered in `skill_targets.json` (`pointers`, or
`no_pointer` with the reason).

```
python 30_SCRIPTS/skills/build_skill_pointers.py            # write missing and stale pointers and .agents/skills.json
python 30_SCRIPTS/skills/build_skill_pointers.py --check    # write nothing; exit 1 when one is missing or stale
```

It also writes `.agents/skills.json`, the `exclude` list of Antigravity: every skill folder of `.agents/skills` that is
in no list of `skill_targets.json` and not in the domain `skills.reviewed` of `04_CONFIG/vault_domains.yaml`. Run it
after adding a skill folder.

`cost-router` is the exception: each runtime gets a package with its own model names. `install` prints the
plan and writes only with `--apply`.

```
python 30_SCRIPTS/skills/build_provider_skills.py install --runtime codex|gemini_cli|antigravity --dest <skills folder> [--apply]
python 30_SCRIPTS/skills/build_provider_skills.py verify  --runtime codex|gemini_cli|antigravity --dest <skills folder>
```

Tests: `20_TESTS/test_skills_on_every_runtime.py`, `20_TESTS/test_provider_packages.py`.
