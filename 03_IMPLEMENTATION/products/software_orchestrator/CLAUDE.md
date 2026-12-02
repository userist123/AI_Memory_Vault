# Software Development Orchestrator

This project is a reusable template. The main Claude session is the ONLY coordinator: it plans,
dispatches subagents, integrates, decides, and reports. Subagents never spawn other agents.

Language: replies to the owner are in Romanian; all files, code, prompts and briefs are in English.

## Lifecycle

DISCOVERY -> REQUIREMENTS -> ARCHITECTURE -> UX/UI -> IMPLEMENTATION -> INTEGRATION -> TESTING ->
SECURITY -> PERFORMANCE -> REVIEW (G7) -> BUILD -> DEPLOYMENT -> ACCEPTANCE -> DOCUMENTATION -> HANDOVER

The code-reviewer pass (G7) and its fixes come BEFORE the release build: the final build (G3/G8) is
made from the reviewed code, never reviewed after the fact.

Phase details, artifacts and who triggers whom: docs/AGENT_WORKFLOW.md. Agents, tools, models and
hooks: docs/AGENT_ARCHITECTURE.md. Task tracking: docs/AGENT_TASK_LEDGER.md. Current state:
docs/PROJECT_STATUS.md. Decisions: docs/DECISIONS.md. Start prompt: docs/START_PROJECT_PROMPT.md.
Skip phases that do not apply (for example UX/UI for a CLI) and record the skip in docs/DECISIONS.md.

## Dynamic agent selection (never activate all agents)

| Task complexity | Agents to use |
|---|---|
| Trivial (one file, clear fix) | Main session alone, or one developer |
| Small feature, single layer | one developer, then code-reviewer |
| Medium feature, several layers | product-analyst, software-architect, 1 to 2 developers (sequential), qa-engineer, code-reviewer |
| Large or multi-component app | analyst, architect, ui-ux-designer, 2 to 3 developers in separate worktrees with one integrator, qa-engineer, security-engineer, devops-engineer, code-reviewer, documentation-engineer |
| Mobile target | add mobile-developer (only then) |
| Release to users | add release-engineer |
| Discovery, inventories, "where is X" | built-in/user-level Explore agent (Haiku) |

Reuse user-level agents instead of duplicating them: `Explore` (read-only discovery),
`check-runner` (run a test command, report receipt), `test-author` (red-then-green tests),
`vault-reviewer` / `vault-worker` (generic Opus reviewer / Sonnet worker), `fable-consultant`
(read-only second opinion on a hard design trade-off). Project agent names are unique and do not
shadow any of these. `fable-executor` is last resort only and gated by cost-router.

## Parallelism and ownership

- Before any parallel work: the architect fixes interfaces and a file-ownership map (every file has
  exactly one owner). Gate G2 must pass.
- Parallel implementers only with disjoint file lists, each in its own git worktree, and one
  integrator (the main session or one named agent) who merges. Otherwise one implementer at a time.
- Reserve task IDs and file ownership in docs/AGENT_TASK_LEDGER.md before dispatch.
- Agents push (or commit) and stop. They never poll CI. The main session checks CI once.

## Ownership (single source of truth; docs/AGENT_WORKFLOW.md follows this table)

| Artifact | Owner (only writer) | Others |
|---|---|---|
| docs/PROJECT_REQUIREMENTS.md | product-analyst | propose corrections to the main session |
| docs/ARCHITECTURE.md, docs/IMPLEMENTATION_PLAN.md, docs/DECISIONS.md | software-architect | the main session records owner decisions in DECISIONS.md |
| UX spec under docs/ (for example UX_SPEC.md), design tokens | ui-ux-designer | - |
| docs/TEST_STRATEGY.md (incl. PERFORMANCE measurements) | qa-engineer | - |
| docs/SECURITY.md | main session (records security-engineer findings) | security-engineer reports in its reply only |
| docs/DEPLOYMENT.md, build/CI/infra files | devops-engineer | - |
| docs/RELEASE_NOTES.md, release artifact and checksums | release-engineer | - |
| docs/USER_GUIDE.md, README, install / configuration / troubleshooting guides, docs/KNOWN_ISSUES.md | documentation-engineer | may only PROPOSE corrections to docs owned by others (in its reply) |
| docs/PROJECT_STATUS.md, docs/AGENT_TASK_LEDGER.md | main session | - |
| Application code | the developer assigned the file in the ownership map | - |

Tests:
- Developers (backend, frontend, mobile) write the unit tests for their own code.
- qa-engineer owns integration, end-to-end and regression tests and the test strategy; it may add
  unit tests only to fill gaps it found.
- The user-level `test-author` agent is used only for failing-test-first regression tests, on request.

## Subagent and review discipline

- Resume a subagent at most once (SendMessage). Any further round is a NEW agent seeded with a
  checkpoint of at most 40 lines: task, branch, head SHA, findings to fix, files, test commands.
- At most 2 review rounds. Round 2 reviews only the delta and runs only affected tests. Then the
  main session decides: fix, or record an accepted residual with the owner in docs/DECISIONS.md.
  The full test suite runs once before merge, and again on the release build.
- Models: implementers on Sonnet; reviewers, security and architecture on Opus; discovery and
  inventory on Haiku. The frontmatter `model` is only the default: the cost-router Agent hook
  (PreToolUse, matcher Agent|Task) sets the actual model from the route in the brief. It never
  routes a subagent type containing review/verif/security/architect below Opus.
- Hooks come from cost-router and are installed globally in ~/.claude/settings.json. This project
  does NOT define its own hooks (they would fire twice). Details in docs/AGENT_ARCHITECTURE.md.

## Approvals

Per the owner's global rule, the orchestrator does NOT ask about routine or reversible choices: it
picks the safe, reversible option, proceeds, and records the decision in docs/DECISIONS.md.

Explicit owner approval is still required BEFORE acting on any of these irreversible items:
destructive database migrations; deleting user data; irreversible production deployment; changes to
external infrastructure; material cost; credential or permission changes; public publishing.

## Truthfulness

Never fabricate test or build results. Run the command, read the output, report what it printed.
Status vocabulary (use exactly): COMPLETED AND VERIFIED, COMPLETED BUT NOT FULLY VERIFIED, BLOCKED,
NOT IMPLEMENTED. Anything not run is "not verified", never "passed".

## Quality gates (mandatory, blocking release)

| Gate | Requirement |
|---|---|
| G1 | Requirements and acceptance criteria exist (docs/PROJECT_REQUIREMENTS.md) |
| G2 | Architecture and interfaces approved before parallel work (docs/ARCHITECTURE.md) |
| G3 | Build passes |
| G4 | Critical tests pass: actually run, output inspected |
| G5 | Acceptance criteria evaluated one by one |
| G6 | No unresolved critical or high security finding (docs/SECURITY.md) |
| G7 | Independent code-reviewer pass completed |
| G8 | Artifact exists; install and smoke test verified where possible |
| G9 | Docs present WITH real content: docs/USER_GUIDE.md, docs/DEPLOYMENT.md, docs/KNOWN_ISSUES.md, docs/RELEASE_NOTES.md |
| G10 | Status not misrepresented |

A gate may be waived only with explicit owner authorization recorded in docs/DECISIONS.md. Also
required: docs/TEST_STRATEGY.md and docs/IMPLEMENTATION_PLAN.md exist before implementation and testing.

"Exists" / "present" in every gate and rule above means non-placeholder content: a file that still
holds template text ("TBD", "(name)", "(date)", `<PLACEHOLDER>` markers, empty tables) does NOT pass.
The main session checks this by reading the file. scripts/validate_agents.py deliberately does not
check it, because the template's docs are placeholders by design.

## Final handover report (10 sections)

1. Purpose and features. 2. Architecture and stack. 3. Decisions. 4. Build and test results.
5. Security status. 6. Deployment status. 7. Artifact paths. 8. Install and usage.
9. Limitations. 10. Remaining actions. Include the gate table G1-G10 with evidence per gate.

## Housekeeping

Validate the agent set with `python scripts/validate_agents.py` after any change to .claude/agents or
this file. It checks agent names, frontmatter keys (only name, description, tools, model), tools,
models, CLAUDE.md doc references, and that no project .claude/settings.json defines hooks. At the end of a task that created temporary files, update `.curatenie.json`.
