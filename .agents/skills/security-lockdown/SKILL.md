---
name: security-lockdown
description: "Owner's standing pre-production security gate for any site or application (web, API, desktop such as WPF/.NET, mobile, CLI) - act as Principal AppSec engineer, run a zero-trust audit of the codebase and git history, fix what is found, and write SECURITY_AUDIT.md scoring the 19 checks. Runs automatically when a site or app is finished or about to ship, and on request (\"audit de securitate\", \"hardening\", \"e gata de productie?\"). On a project that already has SECURITY_AUDIT.md, re-check and update it instead of starting over."
---

<!-- generated-by: 30_SCRIPTS/skills/build_skill_pointers.py; do not edit. source-sha256: 9060dacb835d45645234f827f8a4c226a2a64a12a55f8105749b60ac568888e7 -->

# security-lockdown (pointer)

Source of truth: `.claude/skills/security-lockdown/SKILL.md`, read it before acting. This file only points to it.

Paths are relative to the repository root, and the files that skill mentions (references, scripts, data)
are under `.claude/skills/security-lockdown/`. If the source is not there, say the skill is unavailable instead of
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
