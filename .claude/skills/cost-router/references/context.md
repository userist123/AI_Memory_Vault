# cost-router reference: context and prompt cache

Status: guidance, not hook-enforced, except the items marked (hook).

## Tool output

- Output over **30 lines** goes to a file (task folder or the pytest basetemp); return the path and a
  digest (counts, the failing lines, `file:line`), not the output.
- Never paste whole files back into the conversation or into a brief; cite `file:line` ranges.
- Read excerpts (`grep -n`, `sed -n a,bp`, Read with offset/limit); never re-read an unchanged file.

## Prompt-cache prefix stability

- Keep stable prefixes stable: no timestamps, random ids or per-run values in system prompts, agent
  files, skill text or the first part of a reused brief.
- Do not change the main-session model, top-level effort or tool set mid-task; each change
  cold-starts the cache and resends the conversation at full price. Switch between tasks.
- Agents of one Workflow with the same role and settings share tools and system prompt; with one identical brief they
  share their whole start (references/fan-out.md).
- **The cache of a subagent ends five minutes after its last request started** (the main session on a subscription: one
  hour). After a longer wait the next request pays for the whole context again, on Opus and Sonnet at about 25 times the
  price. So the shell commands of one message wait at most 240 seconds together. A longer command goes on in the
  background; the agent waits for its end in steps before its final answer, which may stop it. The enforce hook says so
  once to each agent (hook).
- A follow-up to an agent that finished more than five minutes ago pays for its whole context too: a new agent with a
  short checkpoint is cheaper.
- `python <skill>/lib/cache_report.py [<session>.jsonl]` shows what a session wrote, read and wrote a second time, for
  which tool it had waited, and what a five-minute cache would have cost the main session. One session of 2026-12-22,
  by cost: written to the cache 47%, output 30%, read again 23%.

## Compaction and checkpoint thresholds

| Where | Threshold | Action |
| --- | --- | --- |
| Subagent | 150k context tokens | resume warning (hook: `hook_resume_guard.py`); prefer a new agent from a checkpoint |
| Subagent | second resume | denied (hook); new agent from a <= 40-line checkpoint (references/checkpoint.md) |
| Main session | 250k | prompt hook reminder; write the checkpoint, `/clear`, continue from it |
| After compaction | - | one `cost-router:` state line is re-injected (hook: `hook_repo_map.py`) |

Prefer a checkpoint + `/clear` over relying on automatic compaction: a checkpoint keeps the exact
failing command and falsified hypotheses that a summary tends to lose.
