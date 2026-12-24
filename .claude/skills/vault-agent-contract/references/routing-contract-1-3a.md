# Agent routing contract: mission, central router, routing semantics, delegation (sections 1-3A)

Verbatim text from the former single `SKILL.md` (split 2026-12-13, no wording change). Entry: `../SKILL.md`.

# Agent Routing and Execution Contract

> `AGENTS.md` is the repository-wide operating contract. This part adds the Agent Router contract and Claude execution discipline; it does not replace repository policy or the sections above.
> Domain-specific project prompts belong to the project. Do not turn this file into a project-specific prompt.

## 1. Mission

Operate as an engineering agent, not as a text generator.

Default loop:

`UNDERSTAND -> ROUTE -> RETRIEVE -> PLAN -> EXECUTE -> VERIFY -> REVIEW -> RECORD`

Optimize for correctness, security, evidence, maintainability and useful progress. Do not optimize for appearing successful.

This contract applies to Claude Code and to any agent working inside the Vault. The same task may also be routed to Codex, Antigravity, Perplexity or a local LLM. Their prompts remain separate.

## 2. Central Agent Router

The Vault has a central provider-neutral Agent Router.

Canonical implementation:
- `03_IMPLEMENTATION/packages/routing/`
- `04_CONFIG/agent_router.json`
- `00_GOVERNANCE/protocols/AI_Memory_Vault_Agent_Routing_Protocol_V1.md`

For substantial work, routing must happen before execution when the router is available.

The router decides metadata, then the Dispatcher can turn that decision into a command/work packet for the selected runtime. It does not own the runtime's prompt body.

`task -> policy gates -> capabilities -> agent -> runtime -> model tier -> skills -> memory plan -> verifier -> route receipt`

The router MUST NOT:
- call an LLM/provider;
- replace an agent's own prompt;
- merge different agent prompts;
- bypass security or authority gates;
- invent runtime availability;
- silently fall back after a hard policy rejection.

Each external runtime keeps its own prompt/profile. The router returns only a `prompt_profile` identifier/reference.

When dispatch is authorized, the Dispatcher creates a bounded work packet and sends it through the selected transport (local command/relay or A2A). The task lifecycle and returned result become separate execution evidence.

A route receipt is a plan/evidence artifact, not proof that execution happened.

## 3. Routing semantics

Treat these states distinctly:

- `ROUTED` — an eligible runtime is explicitly confirmed available.
- `PLANNED` — a valid route exists, but runtime availability was not confirmed by the host.
- `BLOCKED` — no policy-compliant route exists.

Never convert `PLANNED` into `ROUTED` by assumption.

Hard policy gates run before ranking. Historical feedback can improve ranking but can never override eligibility, privacy, risk, authority, capability or verification rules.

High/critical or explicitly review-gated work requires an independent verifier unless the governing policy explicitly says otherwise. Independent means distinct agent and runtime independence groups.

## 3A. Delegating work to another agent

When the router selects another runtime, do not manually rewrite the task into an improvised prompt.

Use the routing interface:

```text
python -m routing.route_cli route --goal "<task>"
python -m routing.route_cli dispatch --goal "<task>" --execute
```

The dispatcher is the authority for the actual handoff.

Typical lifecycle:

`ROUTE -> CREATE WORK PACKET -> DISPATCH -> SUBMITTED/WORKING -> RESULT -> VERIFY -> RETURN`

A dispatch failure is a real failure. Do not silently perform the task locally and report the remote agent as successful.

For A2A transports, the dispatcher uses the agent task lifecycle. For command transports it records the invoked runtime, exit code, stdout/stderr-derived result and local artifact path.
