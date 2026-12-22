# todo-claude-router-all-ai
STATUS: IN_PROGRESS        UPDATED: 2026-12-22T23:58:00Z
TASK: make cost-router, the agent router and every skill hooked to them work for every AI program (Claude Code, Codex CLI, Gemini CLI, Antigravity, chat apps, local workers); fix the defects found; lower the token cost without fewer agents or worse results.
BRANCH / PR: claude/eloquent-gates-b1qyd0 / PR #447. The owner merges it, with "Create a merge commit": `release_pin.json` names a commit of this branch.    BASE: origin/main f117fc1f
SPEC: owner requests of 2026-12-21 and 2026-12-22; working rules `.claude/skills/cost-router/references/fan-out.md`.
DESIGN (binding):
- One brain: `claude_model_router.py` is the only task and risk classifier. `routing/unified_route.py` gives the answer for every program: MCP tool `vault_route`, `python -m cognitive_core.route_cli advise`, the hook adapters.
- Skills stay canonical in `.claude/skills/`; the other programs get generated pointer skills in `.agents/skills/`, tested for drift.
- A routing error may only go to a stronger tier. Privacy is read strictly: local work never gets a cloud model.
- Rust answers only what is certain; every rule, word list and denial stays in Python, the reference and the fallback.
DONE (each part with an independent review and a repair round):
- Audit of 9 subsystems: 142 findings, none refuted, 25 more from the verifiers. Final review of the branch: 32 findings, 3 blocking; all repaired here.
- Classifier: orders decide the class, risk words with endings and near their object, questions order nothing, long texts and hidden hyphens keep their reading. 237 of 240 labelled requests right (main: 122).
- Private work: ordinary sentences in Romanian and English, plus two sure marks, `#local` in any text and `#cloud` typed by the owner, on every program.
- Agent gate of Claude Code: the router is asked once, with the role and the risk of the brief; a refusal names the subagent it does accept.
- Agent router and dispatcher: read-only runs say so, searches for weaknesses go to the security reviewer, a refusal names its reason.
- Installer with `--doctor`; hooks, 25 specialists, pointer skills, adapters for Codex, Gemini CLI and Antigravity, common rules in `AGENTS.md`, guides `10_DOCUMENTATION/procedures/INSTALL_FOR_{AGENTS,CHAT}.md`.
- Native gate (`install.py --build-native`) for calls that need no decision: 50 to 5 ms on Linux; without it the hook starts 14 ms faster than before.
- Token cost: one note to each subagent about its cache, the neutral role `workflow-step`, one identical brief for agents of a kind, `lib/cache_report.py`, and `hook_agent_usage.py --report`, which reads the transcripts instead of a record that missed most requests.
- The long lists of imported skills no longer enter Codex and Gemini conversations.
NEXT (in order):
1. Second and last review round of the agent gate and of the marks; then the main session decides, new pin.
2. GitHub on the current head. `enforce` also scans the history of every other branch: an invented login line in a test of another branch (pull request 446) keeps it red until the owner allows one line in `.gitleaksignore`.
3. Full suite, final PR text, chat packages, owner patches.
OWNER:
- Sign the final release: tag `rel/<seq>` above every number pushed here (number 34 was used for three lists). Until then installed copies follow only a hand-started `install.py`.
- After the merge run `python .claude/skills/cost-router/install.py` once on each machine: an older home copy makes the project hook refuse agents.
- Changes for `.claude/settings.json` and the protection files come as private patches, outside this repository.
- Row of the renamed imported skill (`unslop` -> `unslop-text`) in the attested skills catalogue.
- CLAUDE.md wording: parallel implementers, `fable-executor`; Antigravity `pro` for review and design; more parts in Rust or not.
KEY FILES: `.claude/skills/cost-router/`, `03_IMPLEMENTATION/packages/routing/`, `.agents/hooks/`, `.agents/skills/cost-router/`, `04_CONFIG/{agent_router,claude_model_routing,provider_native_catalogues}.json`, `20_TESTS/test_cost_router_*.py`.
VERIFICATION SO FAR: GitHub on `5224de242`: 12,811 tests passed, 1 failed (text score of cost-router's SKILL.md, repaired since). Windows: installer and native gate green, hooks 6,366 passed and the same failure. Real Codex CLI 0.179.0 and Gemini CLI 0.74.1 against a stand-in for the model: route line, marks, a refused helper, in Codex also a started one. Not verified: macOS, the Antigravity application.
