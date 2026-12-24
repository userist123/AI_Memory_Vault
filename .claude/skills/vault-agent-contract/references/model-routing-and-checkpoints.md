# Model routing inside Claude Code; agent checkpoints and token economy

Text of the former single `SKILL.md` (split 2026-12-13), with model and enforcement statements brought in line with
the policy file and the hooks. Entry: `../SKILL.md`.

## Model routing inside Claude Code (cost-aware)

Policy: `04_CONFIG/claude_model_routing.json`, explained in
`00_GOVERNANCE/protocols/Claude_Model_Routing_Policy_V1.md`. For model ids and prices the
policy file is the source; a copy elsewhere may be stale.

- **Dispatcher rule:** for every task, first decide whether it needs this session's model. If not,
  hand it to a subagent of any type; a `PreToolUse` hook on `Agent` sets its model from the route
  (raises a too-cheap model, caps at one tier above, Opus on risk, never Fable). One-minute edits and
  answers stay here: a subagent starts empty and re-reads.
- On the owner's PC, text-in/short-text-out work (summarize, extract, classify, translate) goes first
  to the free local model: `python .claude/skills/cost-router/lib/local_llm.py --file <path> "<instruction>"`
  (Ollama, loopback only; exit 3 = unavailable, fall back to Haiku). Its answer is unverified.
- Reads and inventories (`where is`, `who imports`, `list`) → subagent on haiku (`Explore`).
- Bounded, spec'd changes with tests as the signal → `vault-worker` (sonnet, medium); on failure
  escalate one tier, not to Fable.
- Verification, diff review, security review → `vault-reviewer` (opus, high), in its own context.
- Design, root cause, multi-file plans → main session, Opus at `xhigh`.
- Ambiguous, long-horizon orchestration stays on Opus. Fable is never a main-session model; its usual use is the
  read-only `fable-consultant` subagent (one bounded second opinion). The policy file also enables a gated
  `fable-executor` (`rules.fable_executor`, cost-router §4G); `CLAUDE.md` names the consultant only and prevails.
- Risk `high`/`critical` (detected from the task text, EN/RO) never below Opus for design and verification,
  `vault-reviewer` before DONE; the implementer of risky code is the exception (Sonnet, see the hard rules below). Keep tools and system prompt stable in a session
  (cache), lower `effort` before changing model, switch models between tasks, not inside one.

Applied by the `cost-router` skill (`.claude/skills/cost-router/`, invoke with `/cost-router`; a
`UserPromptSubmit` hook adds one route line per non-trivial prompt; a `SessionStart` hook adds a ~1k-token
repository map, so open files by its paths instead of exploring). Install once per surface and it stays
current: PC `python3 .claude/skills/cost-router/install.py` (a `SessionStart` hook re-fetches the latest at most
hourly); cloud: the bootstrap line in the environment Setup script; claude.ai chat: upload
`.claude/skills/cost-router/chat/` zipped as a skill (policy §4). Manual: `python -m routing.claude_model_cli route --goal "..."`
prints the decision with cost; `... report` prices the real token usage from local Claude Code transcripts.

## Agent checkpoints and token economy

Owner rule: every agent keeps a short checkpoint file `00_GOVERNANCE/coordination/tasks/todo-<agent-name>.md`
(task, branch/PR, done, next steps, blockers, key files), updates it at every milestone and before stopping, and
commits it with its work. On a cold resume, read only that checkpoint and the files it points to, never the whole
previous conversation; restart work as a new agent from the checkpoint instead of resuming a long transcript.
Read excerpts rather than whole files, run the full suite once before the final push, and prefer one agent at a
time. Full protocol and template: `00_GOVERNANCE/coordination/tasks/README.md`.

Hard rules (owner, 2026-10-16; measured: 1.9 B cache-read tokens for 0.75 M output, 78% inside resumed subagents;
see `.claude/skills/cost-router/SKILL.md` §2A). Claude Code hooks enforce part of them (the resume limit, the model
floor of a spawned agent); no hook counts review rounds or concurrent writers, so keep those yourself:
- A subagent is resumed at most once. Any further round starts a NEW agent seeded with a checkpoint of at most
  40 lines (task, branch/PR, head SHA, findings to fix, files, test commands). `hook_resume_guard.py` denies a
  second `SendMessage` resume and warns on a first one above 150k context tokens.
- Security-sensitive work: the worker brief carries a written threat model / probe list before implementation,
  and the reviewer gets the same list; crypto/PDF/signature briefs state the trust model and the whitelist design.
- At most 2 review rounds; round 2 reviews only the delta and runs only the affected test projects; then the main
  session decides (fix, or an accepted residual recorded with the owner). The full suite runs once before merge.
- One implementation agent at a time; agents push and stop, they never poll CI. The main session checks CI once.
- Ask the owner the open product questions before dispatch; reserve check ids and file ownership in the
  coordination checkpoint before parallel branches.
- Implementers of risky code run on Sonnet because the Opus `vault-reviewer` pass is mandatory; critical risk and
  live operations (production, deploy, delete, rotate) stay on Opus (`rules.implementer_risk_floor`).
- One phase per session: at each milestone write `todo-claude-<task>.md` and continue in a new session with /clear.
