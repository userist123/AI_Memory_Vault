---
name: vault-agent-contract
description: Full Vault agent contract moved out of CLAUDE.md. Load before routing, dispatch or delegation, multi-agent work, memory retrieval details, memory proposal or skill ingestion/promotion, security/authority actions, release, or verification before DONE.
---

# Vault agent contract (detail)

Full Vault agent contract, moved out of `CLAUDE.md`. `CLAUDE.md` keeps the always-on core rules. On any conflict the core rules in `CLAUDE.md` prevail, and `00_GOVERNANCE/VAULT_STATE.md` prevails over both. Provenance and history: `references/changelog.md`.

Load the part that matches the task. Read every part when the task spans several. Agents without the Skill tool read these files directly.

| Task | Read |
|---|---|
| Memory retrieval, memory proposal, skill ingestion or promotion | `references/memory-and-skill-ingestion.md` |
| Model choice, cost-aware routing, checkpoints, token economy, resuming subagents | `references/model-routing-and-checkpoints.md` |
| Mission, central router, routing semantics, delegating to another agent (sections 1-3A) | `references/routing-contract-1-3a.md` |
| Execution order, human gate, prompt separation, planning, engineering discipline, verification before DONE, multi-agent execution (sections 4-9) | `references/execution-contract-4-9.md` |
| Security and authority, evidence and factuality, feedback and learning, repository coordination, owner commands, priority (sections 10-15) | `references/security-evidence-coordination-10-15.md` |

Success criteria: the routing, verification and authority rules in these files were read before dispatch, delegation, promotion, release or any action with authority, and the report names which part applied.
