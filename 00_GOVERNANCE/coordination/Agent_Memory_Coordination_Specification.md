---
title: Agent Memory Coordination Specification
type: specification
status: active
category: coordination
---

# AGENT MEMORY

Universal persistent continuity layer for all agents.

## Cold start

Read in this order:

1. `00_GOVERNANCE/VAULT_STATE.md`
2. `AGENTS.md`
3. `00_GOVERNANCE/coordination/tasks/README.md`, then the checkpoint of your task in that folder
4. verify branch and SHA against Git

The `CURRENT.md` files below are older records; read one only when a checkpoint names it.

## Agents

- CODEX: `agents/CODEX/CURRENT.md`
- ANTIGRAVITY: `agents/ANTIGRAVITY/CURRENT.md`
- PERPLEXITY: `agents/PERPLEXITY/CURRENT.md`
- LUNA: `agents/LUNA/CURRENT.md`

## Rule

Do not trust chat history as the source of continuity. The Vault is the portable state. Every substantive session must leave a committed trail containing project, application, folder, branch, commit, work performed, evidence, blockers and exact next action.
