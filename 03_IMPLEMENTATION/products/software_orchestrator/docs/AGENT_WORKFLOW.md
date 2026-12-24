# Agent workflow

The main session runs each phase, passes the named artifacts to the next agent as file paths (not
pasted content), and checks the gate before moving on. Agents report in the format defined in each
agent file (decision, evidence, risks, unknowns, confidence, recommended_action, status).

| # | Phase | Triggered by | Agent(s) | Input artifacts | Output artifacts (owner) | Gate |
|---|---|---|---|---|---|---|
| 1 | DISCOVERY | owner start prompt | Explore (if existing code), main | START prompt | notes in PROJECT_STATUS.md (main) | - |
| 2 | REQUIREMENTS | main | product-analyst | idea, constraints | PROJECT_REQUIREMENTS.md (product-analyst) | G1 |
| 3 | ARCHITECTURE | G1 passed | software-architect | requirements | ARCHITECTURE.md, IMPLEMENTATION_PLAN.md, DECISIONS.md (software-architect) | G2 |
| 4 | UX/UI | G2 passed | ui-ux-designer | requirements, architecture | UX spec in docs/ (ui-ux-designer) | - |
| 5 | IMPLEMENTATION | G2 passed | developers (parallel only if disjoint) | plan, interfaces | code and its unit tests (assigned developer) | - |
| 6 | INTEGRATION | all tasks done | integrator (main) | branches/worktrees | merged working build | G3 (dev build) |
| 7 | TESTING | build passes | qa-engineer, check-runner | acceptance criteria | integration/e2e/regression tests, TEST_STRATEGY.md, results (qa-engineer) | G4, G5 |
| 8 | SECURITY | in parallel with 7 | security-engineer | architecture, code | findings in reply; SECURITY.md written by main | G6 |
| 9 | PERFORMANCE | after 7 | qa-engineer | requirements (targets) | measurements in TEST_STRATEGY.md (qa-engineer) | - |
| 10 | REVIEW | after 7, 8, 9 | code-reviewer, then fixing developer(s) | diff, requirements, interfaces | findings in reply; fixes in owned files | G7 |
| 11 | BUILD | G7 passed (review fixes merged) | devops-engineer, release-engineer | reviewed code | release artifact and checksums (release-engineer), build/CI files (devops-engineer); full test suite run again on this build | G3, G4, G8 |
| 12 | DEPLOYMENT | owner approves if production | devops-engineer | artifact | DEPLOYMENT.md, deployment record (devops-engineer) | - |
| 13 | ACCEPTANCE | after 11 | main | all evidence | gate table | G5 |
| 14 | DOCUMENTATION | parallel with 13 | documentation-engineer, release-engineer | verified facts | USER_GUIDE.md, README, install/config/troubleshooting guides, KNOWN_ISSUES.md (documentation-engineer); RELEASE_NOTES.md (release-engineer) | G9 |
| 15 | HANDOVER | all gates | main | everything | 10-section report, PROJECT_STATUS.md (main) | G10 |

Ownership follows the single table in CLAUDE.md ("Ownership"). documentation-engineer may only
propose corrections to docs owned by others; the owner of that doc applies them. Tests: developers
write unit tests for their own code; qa-engineer owns integration, e2e and regression tests and the
test strategy (unit tests only for gaps); `test-author` only for failing-test-first regression tests
on request. The full test suite runs once before merge and again on the release build.

Review loop (phase 10, before BUILD): code-reviewer round 1 -> fixes by a developer (resume once,
else a new agent with a checkpoint of at most 40 lines) -> round 2 on the delta only -> main session
decides. Only then is the release build made.

Rules at every phase: update docs/AGENT_TASK_LEDGER.md and docs/PROJECT_STATUS.md; record decisions
in docs/DECISIONS.md; ask the owner only before the irreversible actions listed under "Approvals" in
CLAUDE.md (routine, reversible choices are made and recorded, not asked).
