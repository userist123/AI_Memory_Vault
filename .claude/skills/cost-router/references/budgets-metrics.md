# cost-router reference: budgets and metrics

Status: guidance, not hook-enforced, except the items marked (hook).

The saving is not proven in general. In the one finished comparison (Sonnet sessions, 2026-10-21, two runs per task and arm)
the three tasks that were handed to a subagent on the same model cost 28, 65 and 74% more; no interval excludes zero. That is
why equal tiers only get a note. An Opus session with a Sonnet worker has not been measured against direct work.

## Per-task envelopes

| Envelope | Limit |
| --- | --- |
| Subagents per task | <= 8 |
| Concurrent writers | <= 3 (references/fan-out.md) |
| Retries per slice | <= 2 |
| Review rounds | <= 2 (SKILL.md 2A rule 3) |
| Subagent resumes | 1; a second is denied (hook: `hook_resume_guard.py`) |
| Subagent context | warning at 150k on resume (hook: `hook_resume_guard.py`, `COST_ROUTER_RESUME_MAX_TOKENS`) |
| Main session context | checkpoint at 250k (the prompt hook reminds you) |

When an envelope is reached: **stop, checkpoint, decide** (re-plan or escalate) and record why in
the checkpoint. Do not quietly continue past an envelope.

## Metrics

Source: `python .claude/skills/cost-router/hook_agent_usage.py --report [session]` (read-only; every
agent's model, tokens and cost at list prices, from the transcripts), `lib/cache_report.py` (a whole session:
references/context.md), plus the `lib/check.py` receipts.

Read the report when a task passed an envelope or cost more than expected. Its lines by model, effort and agent type answer:
did Opus do work of the implement class (`vault-worker` on opus), did a look-up run above `low`, did an agent run at `max`?

No tool counts these four; note them in the checkpoint while you tune a rule:

- **First-pass yield** per task class and tier: share of slices whose first attempt passed its check.
- **Escalation waste:** tokens spent on failed attempts before the passing one.
- **Classifier misroutes:** the route class the hook chose vs the class the work turned out to be.
- **Cost per verified change:** total estimated cost / changes that passed their proving command.

A tier with low first-pass yield on a class is a routing problem, not a reason to retry more.

## Changing policy

- Routing and policy changes are versioned in `policy.json` (source: `04_CONFIG/claude_model_routing.json`)
  and shipped through the pinned release (references/enforcement.md#pinned-release), with a rollback
  path: the previous commit and pin.
- Model names and prices are configuration, not code; revalidate them when a provider changes
  models or pricing (`pricing_as_of` in the policy).
