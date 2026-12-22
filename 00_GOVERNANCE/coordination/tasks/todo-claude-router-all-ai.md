# todo-claude-router-all-ai
STATUS: IN_PROGRESS        UPDATED: 2026-12-22T06:00:00Z
TASK: audit cost-router, the orchestrators and every skill hooked to them; fix the defects; make routing/guard rules apply to every AI runtime (Claude Code, Codex CLI, Gemini CLI, Antigravity, chat, local workers).
BRANCH / PR: claude/eloquent-gates-b1qyd0 (integration) / none yet    BASE: origin/main 0a9e5f04
SPEC: owner request 2026-12-21, whole scope approved the same day; rules of `.claude/skills/cost-router/references/fan-out.md` (max 3 writers, disjoint files, own worktrees, one integrator).
DONE:
- Audit of 9 subsystems + adversarial verification: 142 findings, none refuted, 25 more found by the verifiers.
- Baseline: 2004 passed, 20 skipped, 67 not passing = 66 need `ssh-keygen` (absent here), 1 order-dependent test (`lib.route_state` name collision).
DESIGN (settled before fan-out):
- One brain: `claude_model_router.py` is the only task/risk classifier; the Vault Agent Router and every adapter call it.
- `routing/unified_route.py`: `unified_route(goal, runtime=, local_only=) -> dict` + `render_line(d)`; used by the MCP tool `vault_route` and by the Codex/Gemini/Antigravity hook adapters.
- Skills stay canonical in `.claude/skills/`; other runtimes get generated pointer skills in `.agents/skills/`, drift-tested.
- Routing errors may only go to a stronger tier, never to a cheaper one.
OWNERSHIP (wave: slice = files):
- 1: WP1 classifier+policy (`claude_model_router.py`, `04_CONFIG/claude_model_routing.json`, their `.agents` mirrors) | WP5 install/release/skill sync (`install.py`, `hook_self_update.py`, `lib/{release_*,skill_sync}.py`) | WP10 MCP server, `unified_route.py`, state card
- 2: WP2 prompt/enforce/resume/repo-map hooks + `lib/{route,route_state,repo_map}.py` | WP3 specialist registry + skill hooks | WP6 Vault Agent Router + dispatcher
- 3: WP4 agent gate + telemetry | WP8A contracts and docs | WP8B provider builder, skill pointers
- 4: WP7 Codex/Gemini/Antigravity adapters | WP9 CI + validators | WP12 native fast path for the per-call hook (after WP2) | WP11 proposals for the owner-only files, as patches the owner applies
MEASURED WITH THE REAL CLIENTS (Codex CLI 0.179.0, Gemini CLI 0.74.1, local mock model, 2026-12-22):
- Codex shows its model only the first ~480 names of `.agents/skills` (2,689 folders), alphabetical, without descriptions: no owner skill is visible, for about 39 KB of context.
- Gemini puts all 2,682 skills with descriptions into the system prompt of every request: 1.1 million characters.
- Hooks fire for shell commands, patches (also from Codex code mode) and helper agents; tool names and payloads recorded for the adapter tests.
- `04_CONFIG/provider_native_catalogues.json` is out of date for Codex (`gpt-5.4-mini` is unknown to the client, `codex-auto-review` is its internal approval model) and gives Gemini CLI the model names of Antigravity.
- `hook_enforce_route.py` costs about 52 ms of CPU per tool call, a native program about 2 ms.
OWNER 2026-12-22: Python parts may move to Rust where that is justified. Decision: only the per-tool-call path (WP12), as a dependency-free program that answers the no-decision cases and calls the Python hook for the rest, so there is still one set of rules.
PROGRESS (each slice: implementer in its own worktree, independent Opus review, one fix round, delta review):
- WP10: integrated here (shared router `unified_route`, MCP tool `vault_route`, server on mcp 1.x and 2.x).
- WP1, WP5, WP3: being implemented; WP2 and WP6 start when WP1 is in.
NEXT (in order):
1. Integrate WP1, WP5, WP3; then WP2, WP6; then waves 3 and 4. Run the affected tests after each integration.
2. Smoke-test the adapters on the real Codex and Gemini CLIs against a local mock model.
3. Full suite once, independent review, PR out of draft only at the owner's word.
BLOCKERS / OWNER QUESTIONS:
- `.claude/settings.json` and the owner's protection files are closed to agents by design: proposals for them go to the owner as patches, outside this repository.
- Release seq 34 needs the owner's signed `rel/34` tag.
- Owner rules to confirm in the PR: wording on parallel implementers and on `fable-executor` in CLAUDE.md; Antigravity `pro` for review/design.
KEY FILES: see OWNERSHIP.
VERIFICATION SO FAR: baseline and audit only.
