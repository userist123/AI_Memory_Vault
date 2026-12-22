# todo-claude-router-all-ai
STATUS: IN_PROGRESS        UPDATED: 2026-12-22T11:00:00Z
TASK: audit cost-router, the orchestrators and every skill hooked to them; fix the defects; make routing/guard rules apply to every AI runtime (Claude Code, Codex CLI, Gemini CLI, Antigravity, chat, local workers).
BRANCH / PR: claude/eloquent-gates-b1qyd0 (integration) / PR #447 (taken out of draft by the owner on 2026-12-22; not finished, not to be merged yet)    BASE: origin/main 0a9e5f04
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
- Codex shows its model only the first 330 to 600 names of `.agents/skills` (2,689 folders), alphabetical, without descriptions: no owner skill is visible, for 22 to 40 KB of context. `[skills] include_instructions = false` in the project `.codex/config.toml` removes that list; an explicit `$name` still loads a skill, if the name exists in one skill root only. Hiding skills one by one and pointers in `.codex/skills` do not help.
- Gemini puts all 2,682 skills with descriptions into the system prompt: 1,143,521 characters per request; 46,896 with `{"skills": {"enabled": false}}` in the project `.gemini/settings.json`.
- So both lists go off (WP7) and `AGENTS.md` carries the table of the owner's skills (WP8A).
- The memory server did not start at all where the `mcp` library is 2.x (this environment included); it does since WP10.
- Hooks fire for shell commands, patches (also from Codex code mode) and helper agents; tool names and payloads recorded for the adapter tests.
- `04_CONFIG/provider_native_catalogues.json` is out of date for Codex (`gpt-5.4-mini` is unknown to the client, `codex-auto-review` is its internal approval model) and gives Gemini CLI the model names of Antigravity.
- `hook_enforce_route.py` costs about 52 ms of CPU per tool call, a native program about 2 ms.
OWNER 2026-12-22: Python parts may move to Rust where that is justified. Decision: only the per-tool-call path (WP12), as a dependency-free program that answers the no-decision cases and calls the Python hook for the rest, so there is still one set of rules.
PROGRESS (each slice: implementer in its own worktree, independent Opus review, one fix round, delta review):
- WP10: integrated here (shared router `unified_route`, MCP tool `vault_route`, server on mcp 1.x and 2.x).
- WP5: integrated here (installer, release checks, `--doctor`, truthful status); the two older tests that expected an unsigned automatic install now expect the refusal.
- WP1: router code integrated here. Two reviews found prohibitions that lowered the risk where they must not ("do not delete user 5, clear the rest"). Now only a sentence or list item that is nothing but a ban is set aside, and an exception, a condition or the same operation under another name keeps the risk (353 labelled prompts in `20_TESTS/fixtures/router_prohibitions.json`). A ban inside a longer sentence keeps the risk too: that routes some harmless prompts higher, never lower. The word lists and the model table in `04_CONFIG/claude_model_routing.json` are not changed; that update waits for the owner, and until then three goals of the labelled corpus are expected failures.
- WP3: integrated here (25 specialists, one shared set of examples for both selectors, bounded prompt hooks). The three points of its second review were fixed at integration, with tests; to be read by the final reviewer. Not applied, refused by an owner control: the paragraph on it in `references/enforcement.md` section 4D, and prompt-director's check that a skill exists on the machine (kept in `3548a058`, local branch).
- Root launcher `python -m cognitive_core.route_cli` for the agent router (the module form needs `PYTHONPATH`).
- WP6, WP8B: first review. WP2, WP8A: being implemented.
- `release_pin.json` is regenerated here after each change of a pinned file, unsigned, with a new number every time (35 and up). A manual `install.py` run accepts such an unsigned list, so the final signed number must be above every number pushed here; number 34 was used for three lists, and a machine installed by hand from one of them would not move to a signed 34.
- Vault lookup from the command line: 1.65 s to 1.43 s (two repeated computations removed).
NEXT (in order):
1. Integrate WP6, WP8B, WP2, WP8A; then WP4, WP7, WP9, WP12, WP11. Run the affected tests after each integration.
2. Smoke-test the adapters on the real Codex and Gemini CLIs against a local mock model.
3. Full suite once, independent review, final PR text.
BLOCKERS / OWNER QUESTIONS:
- `.claude/settings.json` and the owner's protection files are closed to agents by design: proposals for them go to the owner as patches, outside this repository.
- The final release needs the owner's signed `rel/<seq>` tag, with a number above every list pushed on this branch.
- The check `enforce` scans the history of all branches and stops at a made-up password in a test on the branch of PR #446; its exception in `.gitleaksignore` is an owner decision. The test suite itself passes there (7432 passed on `ea2c2a2a`).
- Owner rules to confirm in the PR: wording on parallel implementers and on `fable-executor` in CLAUDE.md; Antigravity `pro` for review/design.
KEY FILES: see OWNERSHIP.
VERIFICATION SO FAR: baseline, audit, WP10, WP5 and WP1 with their affected tests here (the signature tests too, `ssh-keygen` is installed now); full suite in CI on `ea2c2a2a`: 7432 passed, 70 skipped, 12 expected failures.
