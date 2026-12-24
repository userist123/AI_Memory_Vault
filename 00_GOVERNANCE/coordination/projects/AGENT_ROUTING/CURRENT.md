---
project_id: AGENT_ROUTING
application: Central agent router, cross-agent dispatcher and secure agent bridge
repository: userist123/AI_Memory_Vault_CODEX_READY
workspace: 03_IMPLEMENTATION/packages/routing, 03_IMPLEMENTATION/packages/agent_bridge
last_updated_utc: 2026-12-22T00:00:00Z
status: ACTIVE
working_branch: claude/pr211-security-fixes (PR #213, stacked on PR #211 chore/claude-workflow-dfir-contract)
claimed_by: claude-code — 2026-10-07T00:00:00Z
active_work:
  - make PR #211 mergeable; PR #213 holds the review fixes; #213 is not merged into #211 (owner/orchestrator decision)
done_on_branch:
  - dispatch used the registry's logical `adapter_ref` (claude_code, antigravity) as a program name; the program is now the registry field `executable` (validated at load), used by both `routing.route_cli` and the dispatcher
  - route.json and result.json now land in one run directory (the dispatcher passes its run dir to adapters)
  - CLAUDE.md regained every section of main that the routing rewrite had dropped (Protected Core list, Production-Consumer rule, provenance/safety, ingestion pipeline, Obsidian, retrieval priority); the contract test pins them
  - agent_bridge enforces `minimum_ttl_seconds`; AntigravitySession no longer shares a conversation between tasks
  - VAULT_STATE.md section 3 recorded both packages as NOT wired into production (2026-10-07; no longer true for routing, see below)
  - 2026-12-22 `routing/unified_route.py` gives one routing answer for every runtime; the MCP server `vault-memory` exposes it as the read-only tool `vault_route`
  - 2026-12-22 the agent router reads task class and risk from the shared classifier; new runtimes `gemini_cli`, `chatgpt` and `claude_ai`; programs start read-only and `dispatch.allow_write` ships `false`; private wording in a goal keeps it on the local model
verification:
  - 20_TESTS/test_agent_dispatch_real_config.py (real config + fake executables on PATH; no real agent invoked)
  - 20_TESTS/test_agent_bridge_hardening.py, 20_TESTS/test_claude_contract.py, 20_TESTS/test_vault_state_accuracy.py
  - 20_TESTS/test_vault_route_mcp_tool.py (real stdio, mcp 2.3.0; the pinned 1.30.0 runs in CI only)
  - the real claude / codex / agy / ollama binaries were NOT exercised, so dispatch to them is UNVERIFIED
non_obvious_findings:
  - the earlier dispatcher tests passed program names as `adapter_ref` and mocked `shutil.which` to always succeed, which hid the broken real-config path
  - agent_bridge still has no transport (the named pipe server does not exist) and no production consumer
  - the `route` command has production consumers - the cost-router spawn hook (pinned vault roots, Claude Code only, can deny a spawn), its helper `lib/vault_router.py`, and `vault_route` (advice only); `dispatch` and `FeedbackStore` remain manual
  - the verifier a route selects does not start by itself; `dispatch` ends in PENDING_VERIFICATION and a separate `verify --task <id>` runs it read-only (2026-12-22)
next:
  - owner decision on whether to merge #213 into #211, then squash #211 into main
  - owner decision on whether `agent_bridge` gets a transport and a production consumer, or stays a library
  - follow-ups left open are regression tests for six routing gates and joined risk words (owner decision), `FeedbackStore` reload, `authority_gate` implementation, codex `final.txt` and `final_message` persistence versus the goal-never-on-disk rule
---

# AGENT_ROUTING — coordination note

State card entry: `00_GOVERNANCE/VAULT_STATE.md` section 3 (routing and agent_bridge rows).
Protocol: `00_GOVERNANCE/protocols/AI_Memory_Vault_Agent_Routing_Protocol_V1.md`.
