# GEMINI.md — Gemini CLI / Antigravity

Follow `AGENTS.md` in full; it is the canonical operating contract for every agent in this repository.
Read `00_GOVERNANCE/VAULT_STATE.md` first.
Resume from your newest `00_GOVERNANCE/coordination/tasks/todo-<agent-name>.md` that is not `STATUS: DONE`.
Before substantial work, apply "Cost routing, delegation and verification" in `AGENTS.md`; find the
owner's skills in its "Skills on every runtime" table.
Before any verdict, comparison, root cause or irreversible action, apply
`00_GOVERNANCE/protocols/Critical_Review_Protocol_V1.md` (claim card; headline never stronger than the evidence).
Clean up after yourself: apply the "REGULA SFÂNTĂ" section of `AGENTS.md` before
every session or task ends (stop your processes, delete your temporary files and old versions).
Owner privacy: never commit or publish anything about the owner's own machine or material the owner
hands over; see the "Owner privacy" section of `AGENTS.md`.

Vault access goes through the MCP server `vault-memory` (`.gemini/settings.json` for Gemini CLI,
`.agents/mcp_config.json` for Antigravity): find the direct route with `vault_resolve`, read it
with `vault_read`, cite `vault://… sha256:… L<a>-L<b>`. Search with `memory_search` or
`vault_search`; propose durable knowledge with `memory_propose`.
