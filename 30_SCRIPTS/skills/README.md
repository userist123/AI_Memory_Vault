# 30_SCRIPTS/skills

## skill_manifest.py - which skill copies are installed, and do they match a release?

Skills reach the agents' folders through different paths (`skill_sync.py` for Claude, hand installs for
Antigravity, `build_provider_skills.py` for Codex), and nothing checked that the result matches a
release. `skill_manifest.py` does that without touching the pin-covered files in
`.claude/skills/cost-router`. Stdlib only, Python 3.11+, run it with `python -I`.

```
python -I 30_SCRIPTS/skills/skill_manifest.py build  --repo <vault> --commit <sha> --out manifest.json
python -I 30_SCRIPTS/skills/skill_manifest.py verify --manifest manifest.json --home C:\Users\<user> [--target claude|codex|gemini|all]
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
  skills this PC installs there. The Gemini path is the live Antigravity/agy folder
  (`~/.gemini/config/skills`); change it in that file if it moves. A skill with `managed_by` (the Codex
  cost-router provider package) is only checked for existence and repair leaves it alone.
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
- It compares with installed skills (`~/.claude/skills`, `~/.codex/skills`, `~/.gemini/config/skills`) and
  with configured MCP server names (keys of `mcpServers` in `~/.claude.json`, top level and per project;
  values, env and headers are never read out) and lists "not used in 30 days" candidates. Report only: it
  never disables anything.
- Retention: it deletes its own `usage-*.json` / `report-*.md` older than 90 days in `--out`, nothing else.

Tests: `20_TESTS/test_usage_report.py` (synthetic transcripts in tmp dirs, includes a privacy test).
