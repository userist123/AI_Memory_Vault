---
name: clips-kitty
description: "Turn long videos and streams into short vertical clips with Clips Kitty, running locally on this computer (engine on 127.0.0.1:8767, MCP server clips-kitty). Not for new 3D animation (animatie-3d), AI-generated video (Higgsfield) or a /clip shortcut call (the clip skill queues the link, then defers here). Use when someone wants clips, Shorts, Reels or TikToks made from a YouTube, Twitch or Kick link or a video file, or wants to read back, caption-check or export clips Clips Kitty already made, or asks whether a clip may be posted. Covers the full tool flow (status, queue, check back, list, export, verify), failure handling, the rights check, and publishing only when the owner explicitly asks."
---

<!-- generated-by: 30_SCRIPTS/skills/build_skill_pointers.py; do not edit. source-sha256: 7da0c424855db5996bd8073f1b798c8a7860f5dc2a040f09e7c22f4ca7a8c03f -->

# clips-kitty (pointer)

Source of truth: `.claude/skills/clips-kitty/SKILL.md`, read it before acting. This file only points to it.

Paths are relative to the repository root, and the files that skill mentions (references, scripts, data)
are under `.claude/skills/clips-kitty/`. If the source is not there, say the skill is unavailable instead of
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
- Needs the Clips Kitty engine and its MCP server, installed on one PC only.
