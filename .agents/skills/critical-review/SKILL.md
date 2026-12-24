---
name: critical-review
description: "Run before stating a verdict (safe, compromised, done, fixed, none, all, unique), a comparison or ranking (\"X is better\", \"beats everything\"), a root cause, a claim that something does not exist, a plan of more than three steps, an irreversible action, or anything written into VAULT_STATE.md or memory as verified."
---

<!-- generated-by: 30_SCRIPTS/skills/build_skill_pointers.py; do not edit. source-sha256: 3c43f0b7a2c484de46ce6099114ad5f56f568a86b5af066921a5a88bcb93923c -->

# critical-review (pointer)

Source of truth: `.claude/skills/critical-review/SKILL.md`, read it before acting. This file only points to it.

Paths are relative to the repository root, and the files that skill mentions (references, scripts, data)
are under `.claude/skills/critical-review/`. If the source is not there, say the skill is unavailable instead of
working from this summary.

## Tool names used in that file

| It says | Here |
|---|---|
| Skill tool, `/name` | open that skill's SKILL.md and follow it |
| `Read`, `Grep`, `Glob` | your file reading and search tools |
| `Write`, `Edit` | your file editing or patch tool |
| `Bash`, `PowerShell` | your shell tool |
| `Agent` or `Task` tool, subagent | your helper agent tool, when you have one |
| `WebSearch`, `WebFetch` | your web tools |
| `AskUserQuestion` | ask the owner in the chat |
| `TodoWrite`, `TaskCreate` | your plan or to-do list |
| `mcp__server__tool`, `ToolSearch` | that tool of the MCP server `server`, if it is connected |

## Not available on this runtime

- Claude Code hooks do not run from this pointer: what a hook would do there, do by instruction.
- Claude subagent names (`vault-worker`, `vault-reviewer`, `Explore`) and model names (`opus`, `sonnet`, `haiku`, `fable`) are not yours: use your own helper agent and model tiers. Without a helper agent, do the step yourself and say it had no independent review.
