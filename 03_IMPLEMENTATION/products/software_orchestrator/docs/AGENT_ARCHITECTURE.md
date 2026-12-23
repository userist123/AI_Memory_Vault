# Agent architecture

The main session is the only coordinator. No project agent has the Agent tool.

## Agents

| Agent | Model (default) | Tools | Writes | Use in phase |
|---|---|---|---|---|
| product-analyst | sonnet | Read, Grep, Glob, Write, Edit | docs/PROJECT_REQUIREMENTS.md | REQUIREMENTS |
| software-architect | opus | Read, Grep, Glob, Write, Edit, WebSearch, WebFetch | docs/ARCHITECTURE.md, IMPLEMENTATION_PLAN.md, DECISIONS.md | ARCHITECTURE |
| ui-ux-designer | sonnet | Read, Grep, Glob, Write, Edit | docs/ (UX spec), tokens | UX/UI |
| backend-developer | sonnet | Read, Edit, Write, Grep, Glob, Bash | owned files | IMPLEMENTATION |
| frontend-developer | sonnet | Read, Edit, Write, Grep, Glob, Bash | owned files | IMPLEMENTATION |
| mobile-developer | sonnet | Read, Edit, Write, Grep, Glob, Bash | owned files (mobile only) | IMPLEMENTATION |
| qa-engineer | sonnet | Read, Edit, Write, Grep, Glob, Bash | integration/e2e/regression tests, gap unit tests, docs/TEST_STRATEGY.md | TESTING, PERFORMANCE |
| security-engineer | opus | Read, Grep, Glob, Bash | nothing (reports in reply) | SECURITY |
| devops-engineer | sonnet | Read, Edit, Write, Grep, Glob, Bash | build/CI/infra files, docs/DEPLOYMENT.md | BUILD, DEPLOYMENT |
| release-engineer | sonnet | Read, Edit, Write, Grep, Glob, Bash | artifact, checksums, docs/RELEASE_NOTES.md (only writer) | BUILD, DOCUMENTATION |
| documentation-engineer | sonnet | Read, Edit, Write, Grep, Glob, Bash | docs/USER_GUIDE.md, README, install/config/troubleshooting guides, docs/KNOWN_ISSUES.md | DOCUMENTATION, HANDOVER |
| code-reviewer | opus | Read, Grep, Glob, Bash | nothing (reports in reply) | REVIEW (G7), before BUILD |

Artifact ownership: the single table in CLAUDE.md ("Ownership") is authoritative.

Tool policy, stated honestly:
- code-reviewer and security-engineer have no Edit/Write/NotebookEdit, but they DO have Bash so
  they can run builds, tests and scanners. Bash can write files, so their read-only status is
  enforced by instructions (their agent bodies forbid any file-writing shell command), not by the
  tool list. The main session checks `git status` after their run; any change they made is reverted
  and reported.
- product-analyst and software-architect have Write and Edit (no Bash) so they can create and revise
  their docs artifact; "docs only" is enforced by their Boundaries, not by tools. software-architect
  also has WebSearch and WebFetch to cite sources for technology claims.
- Only developers, qa, devops, release and docs carry Bash together with Edit/Write.
- frontend-developer has no browser tool of its own: screenshots come from the playwright MCP used
  by the main session, or from a Playwright script run through Bash (Chromium is installed).
Subagent frontmatter fields used: name, description, tools, model (the fields confirmed with the
installed CLI, see docs/DECISIONS.md D-003).

Reusable user-level agents (not duplicated here): Explore, check-runner, test-author,
vault-worker, vault-reviewer, fable-consultant. fable-executor only as a gated last resort.

## Hooks (from cost-router, global, case A: already installed)

Wired in C:\Users\Marius\.claude\settings.json; they apply to this project automatically.
This project defines no hooks of its own.

| Event | Matcher | Script (cost-router) | Effect |
|---|---|---|---|
| UserPromptSubmit | (all) | hook_prompt_route.py | classifies the prompt, injects the route |
| PreToolUse | Agent\|Task | hook_agent_model.py | sets the real subagent model from the brief's route; can block a spawn |
| PreToolUse | Edit\|Write\|NotebookEdit\|Bash\|Read\|Grep\|Glob | hook_enforce_route.py | enforces the route per tool call |
| PreToolUse | SendMessage | hook_resume_guard.py | limits resuming a subagent |
| PostToolUse | Agent\|Task | hook_agent_usage.py | records subagent usage |
| SessionStart | startup\|clear\|compact | hook_repo_map.py | injects the repo map |
| SessionStart | startup\|resume | hook_self_update.py | cost-router self-update |

Script directory: C:\Users\Marius\.claude\skills\cost-router. Do not edit these scripts here.

## Parallelization map

| Phase | Parallel? | Rule |
|---|---|---|
| DISCOVERY | yes | several Explore agents on disjoint areas |
| REQUIREMENTS, ARCHITECTURE | no | single author, then owner/main approval (G2) |
| UX/UI | with early IMPLEMENTATION only | after the API contract is fixed |
| IMPLEMENTATION | yes, with conditions | disjoint file lists, separate git worktrees, one integrator |
| INTEGRATION | no | the integrator merges in the planned order |
| TESTING, SECURITY | yes | qa-engineer and security-engineer are independent (read/test only) |
| REVIEW | no | code-reviewer round 1, fixes, round 2 on the delta; before BUILD |
| BUILD, DEPLOYMENT | no | from the reviewed code; devops then release; owner approval for production |
| DOCUMENTATION | yes | alongside ACCEPTANCE, from verified facts |
