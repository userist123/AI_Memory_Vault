# cost-router reference: fan-out (parallel agents)

Status: guidance, not hook-enforced. No hook counts concurrent writers or checks file ownership;
the integrator (the Opus main session) is responsible for every rule below.

## When parallel writers are allowed

Default: one implementation agent at a time. Several writers may run at once only when ALL hold:

1. **Disjoint file ownership.** Every slice owns a fixed set of files; no file appears in two slices.
2. **Own worktree and branch per slice.** `git worktree add <dir> -b <branch>` per writer; a writer
   never edits another slice's worktree or the integrator's checkout.
3. **Ownership table first.** Before dispatch, the coordination checkpoint holds a table:
   slice | agent + tier | worktree | branch | owned files/globs | reserved ids | test command.
4. **Shared files belong to the integrator only.** Lockfiles, migrations, route registries, barrel
   exports (`index.ts`, `__init__.py` re-exports), CI config, release pins and the checkpoint itself.
   A slice that needs a change there writes the request in its report; the integrator applies it.
5. **No shared evolving assumptions.** If slices depend on a design that is still being decided (an
   API shape, a schema, a naming scheme), do not fan out: settle it first, write it into the
   checkpoint, then split. Fan-out on unstable assumptions multiplies rework.

## Limits

- At most **3 concurrent writers** and at most **5 concurrent read-only agents** per task.
- Launch independent agents in one message; they cannot see each other or your conversation, so
  each brief is self-contained (goal, owned files, forbidden files, test command, output contract).

## Workflow agents: a role for each, one start for all

- **Name an `agentType` for every agent.** Without one it carries every tool and skill of the session through each
  request, up to 60,000 tokens. `workflow-step` is the neutral role for a step that fits no other.
- **Name a `model` and an `effort` too, or a role that has both.** No hook sees these agents one by one, and without them
  each runs on the model of the session at its level, up to `max`. Look-up: haiku, low. Implementation: sonnet, medium
  (`workflow-step` as it is). Design, comparison, judging: opus, high.
- **What agents share.** The first request of an agent writes tools, system prompt, project context and brief to the
  cache. A Workflow holds agents with the same role, model, effort, schema and working directory for up to five seconds,
  until the first one is answered. The others then read tools and system prompt from the cache, on Opus and Sonnet at
  about a twenty-fifth of the price. They read the rest of the start too only when the brief is the same to the last
  word. The Agent tool does not hold agents back.
- **Several parts of one kind: one brief.**
  1. The brief lists all parts with their numbers and is the same text for every agent; role, model, effort and schema
     are the same too. `isolation` stays unset: another working directory is another start.
  2. Each agent takes its part itself, so the role needs Bash and may write (not `Explore`). Its first step is this
     command, with a folder that is new for this wave in place of `$D` and the numbers of your parts in place of
     `1 2 3 4`. The brief says: do only the part it prints, and report its number; nothing printed means nothing to do.

         mkdir -p "$D" && for k in 1 2 3 4; do (set -C; : >"$D/$k") 2>/dev/null && echo "part $k" && break; done

     With `set -C` the shell makes a new file for one caller only, so no part is done twice. A second `mkdir` in its
     place is not enough: that of Ubuntu 26.04 can tell two callers at once that each of them made the folder.
  3. The script compares the numbers that came back with the list. For each missing part it starts an agent with a
     brief of its own, because an agent can stop after it took a number. The main session deletes the folder at the end.
- Votes on one question need no numbers: send the same text to all. Parts that need another role or model keep their
  own briefs.

## Integration

- The integrator is the Opus main session. It merges in small batches (one or two slices at a time),
  runs the affected tests after each merge, and resolves conflicts itself.
- A slice that touched a file outside its ownership is rejected and re-briefed, not merged.
- The full suite runs once before the final push, not after every merge.

## Tier per slice (by complexity)

| Slice kind | Tier / agent |
| --- | --- |
| Mechanical: rename, docs, config, formatting | Sonnet `vault-worker` (the Agent hook raises a Haiku writer to Sonnet) |
| Look-up, inventory, running a given check | Haiku `Explore` / `check-runner` |
| Spec'd logic with tests | Sonnet `vault-worker` |
| Ambiguous or risky decision (design, security boundary, migration) | stays Opus (main session) |

Risky implementers still get the mandatory Opus `vault-reviewer` pass (SKILL.md 2A, 4C).

## Read-only fan-out

- Each read-only agent returns a digest of at most **30 lines** with `file:line` references.
- Bulky output (inventories, logs, full listings) goes to a file under the task folder; the agent
  returns the path and the digest, never the content, so the orchestrator context stays small.
