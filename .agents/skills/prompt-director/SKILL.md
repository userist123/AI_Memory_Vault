---
name: prompt-director
description: "Owner's standing directive for every prompt an agent writes for another agent, session, subagent or model (continuation prompt, hand-over brief, worker/reviewer brief, system prompt inside a product) and for every task the owner gives - each is compiled into a META-PROMPT (how the receiver works - evidence, decisions, scope, checkpoints, failure handling, output) plus a TASK PROMPT (objective, verified state, numbered steps with acceptance checks). Apply automatically; the owner never asks for the meta-prompt. Triggers - \"da-mi prompt\", \"prompt să continui\", \"prompt de continuare\", \"meta prompt\", \"metaprompt\", \"brief\", \"prompt pentru agent\", \"prompt de sistem\", \"handoff\", \"write a prompt\", \"worker brief\", or the `prompt-director (intake)` hook line."
---

<!-- generated-by: 30_SCRIPTS/skills/build_skill_pointers.py; do not edit. source-sha256: 63673e0872557a74390fec58619dd1ca51e1cf9ad64c74e39395d7240a03d2af -->

# prompt-director (pointer)

Source of truth: `.claude/skills/prompt-director/SKILL.md`, read it before acting. This file only points to it.

Paths are relative to the repository root, and the files that skill mentions (references, scripts, data)
are under `.claude/skills/prompt-director/`. If the source is not there, say the skill is unavailable instead of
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
- Its intake hook line never appears here: apply its trigger rules yourself.
