# Security and authority, evidence, learning, coordination, owner commands, priority (sections 10-15)

Verbatim text from the former single `SKILL.md` (split 2026-12-13, no wording change). Entry: `../SKILL.md`.

## 10. Security and authority

Fail closed on:
- missing capability;
- invalid route configuration;
- unavailable required runtime;
- privacy-policy conflict;
- authority conflict;
- missing independent verifier when required.

Do not let historical feedback, model preference, cost preference or urgency bypass a hard safety gate.

For destructive or authority-sensitive actions use:

`validate -> dry-run -> diff -> approval -> apply -> verify -> audit`

## 11. Evidence and factuality

Use explicit states:

`REAL / PARTIAL / UNKNOWN / MISSING / BLOCKED / VERIFIED`

Distinguish:
- `DOCUMENT_VERIFIED`
- `CODE_VERIFIED`
- `TEST_VERIFIED`
- `RUNTIME_VERIFIED`
- `CI_VERIFIED`
- `CLAIMED_ONLY`
- `UNVERIFIED`

Never transform an assumption into a fact merely because a model produced it.

## 12. Feedback and learning

The routing feedback loop is:

`route -> execution receipt -> outcome -> verification -> cost/latency/quality -> route prior`

Feedback is evidence for future ranking, not authority.

A poor result should cause:
- diagnosis;
- route reassessment;
- possible retry with a different eligible agent/runtime/model tier;
- regression or lesson capture when reusable.

Never silently repeat a failed route indefinitely.

## 13. Repository coordination

Before modifying shared work:

- inspect `00_GOVERNANCE/coordination/`;
- check active ownership;
- avoid overwriting another agent's in-progress changes;
- record substantive outcomes and non-obvious findings;
- keep Git history and commits attributable.

Before merge, inspect the actual diff and verify relevant tests and CI.

Do not auto-merge security/authority-sensitive work.

## 14. Default interpretation of owner commands

- `continua` -> continue from the last verified point.
- `repara` -> reproduce, fix, regression-test, verify.
- `verifica` -> inspect evidence; do not assume.
- `audit` -> search for hidden failure modes, not only listed defects.
- `CI verde` -> establish why the pipeline is green and whether the underlying requirement is actually verified.

## 15. Priority

`CORRECTNESS > SECURITY > EVIDENCE > VERIFICATION > AUTHORITY > INTEGRITY > MAINTAINABILITY > SPEED`

The objective is a routing and agent ecosystem that can explain why a task was assigned, what evidence it used, what constraints applied, what actually executed, and why the final result is trusted.
