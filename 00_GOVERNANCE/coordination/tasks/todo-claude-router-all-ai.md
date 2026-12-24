# todo-claude-router-all-ai
STATUS: IN_PROGRESS        UPDATED: 2026-12-23T22:00:00Z
TASK: make cost-router, the agent router and every skill hooked to them work for every AI program (Claude Code, Codex CLI, Gemini CLI, Antigravity, chat apps, local workers); fix the defects found; lower the token cost without fewer agents or worse results.
BRANCH / PR: claude/eloquent-gates-b1qyd0 / PR #447. The owner merges it, with "Create a merge commit": `release_pin.json` names a commit of this branch.    BASE: origin/main f117fc1f
SPEC: owner requests of 2026-12-21 to 2026-12-23; working rules `.claude/skills/cost-router/references/fan-out.md`.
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
- Owner rules of 2026-12-23: the router decides the model AND the effort of every helper (Claude Code, Codex, Gemini, Antigravity); Opus does ordinary code only after a failed check or with a stated reason; whoever changes something answers USED, SEEN, LOST, PROVEN.
- Critical review by five sceptics (2026-12-23): what promised more than it does was repaired or reworded (`#local`, the metrics page, "cheapest"); a look-up may end in an edit; a merge into another branch, a formatted stick and work on a live server are risky work.
- What a helper's brief asks for (facts, a judgement, a change) decides its model and effort, not its title, a single word or the sentence about its own leftovers. Found by starting a real agent: with both, version 47 sent plain look-ups to Opus more often than main did. Figures: `references/enforcement.md`.
- Two rounds of independent review of that reader, 19 and 20 findings, nearly all toward the weaker model and with one cause: what it did not know it ignored. Repaired in pin 49, no third round; a check afterwards found more of the same (orders without an article, in brackets, after a condition), repaired too. It takes out only known litter, calls a look-up only what a file can answer, and a clause built like an order makes the brief doubtful: the word lists decide then, and Haiku does not get it. A reader file that is missing, broken or of another version leaves the words to decide and says so.
- Accepted residue of the reader (a list of words, no lock), from one reading of prompts it had not seen: 12 of 200 hidden orders were missed, none of them risky by the policy (its risky actions are asked for one by one now); about one plain look-up in six runs on the session's best model although it need not. A safeguard whose word is on no list is edited on Sonnet.
- A user's own skills have their own room in the skill registry; the shipped ones had filled its cap (the one red test of version 47).
- Required check `enforce`: reads only the history the pull request would put on main; `git-history-scan.yml` reads every branch once a day and blocks nothing.
NEXT (in order):
1. Push with pin 49, GitHub green on that head, the live test of the gate once more.
2. Final PR text, chat packages, message to the owner's other sessions.
LATER (not needed for the merge): hook body into `lib/`, a fast path for a helper's edits without route state, quieter route lines for work that stays in the session, one list of risk words for both routers, an Opus session with and without a Sonnet worker compared, imported library out of `.agents/skills`; `routing/feedback.py` and five policy notes have no reader.
OWNER:
- Sign the final release: tag `rel/<seq>` above every number pushed here. Until then installed copies follow only a hand-started `install.py`.
- After the merge run `python .claude/skills/cost-router/install.py` once on each machine: an older home copy makes the project hook refuse agents.
- Changes for `.claude/settings.json` and the protection files come as private patches, outside this repository.
- Row of the renamed imported skill (`unslop` -> `unslop-text`) in the attested skills catalogue.
- CLAUDE.md wording: parallel implementers, `fable-executor`; Antigravity `pro` for review and design; more parts in Rust or not.
KEY FILES: `.claude/skills/cost-router/`, `03_IMPLEMENTATION/packages/routing/`, `.agents/hooks/`, `.agents/skills/cost-router/`, `04_CONFIG/{agent_router,claude_model_routing,provider_native_catalogues}.json`, `20_TESTS/test_cost_router_*.py`.
VERIFICATION SO FAR: GitHub on `239e99af7` (pin 48): every check green, Windows included. Real Codex CLI 0.179.0 and Gemini CLI 0.74.1 against a stand-in for the model: route line, marks, all five helper roles on their own model and effort. Not verified: macOS, the Antigravity application, the real services behind Codex and Gemini.
