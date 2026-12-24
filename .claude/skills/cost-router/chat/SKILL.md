---
name: cost-router
description: Spend fewer tokens without losing quality in a chat app. Use at the start of every non-trivial request to pick the cheapest model that can do it and keep the conversation short.
---

# cost-router for chat apps

Chat has no hooks and cannot switch its own model, so this skill advises and keeps the conversation lean;
the owner picks the model in the model selector. (Installing it: `INSTALL_FOR_CHAT.md` in the repository.)

The table below follows the owner's repository policy (`04_CONFIG/claude_model_routing.json`). That file
cannot be opened from chat and is not needed here; for current prices see the provider's price page.

The names are those of Claude. In another app read Haiku as its smallest model, Sonnet as its default one and Opus
as its strongest one, skip the paragraph about Fable, and name only models that the app's own selector shows.

## 1. Classify the request first (one line, silently unless the model is wrong)

| Class | Request | Enough model | Why |
|---|---|---|---|
| `explore`, `summarize` | look up, list, convert, translate, summarize, extract, classify | Haiku | checkable mechanical output |
| `implement` | write or fix a bounded piece of code or text with a clear spec | Sonnet | spec plus a way to check it |
| `review`, `design` | review, verify, security, architecture, root cause, multi-step plan | Opus | edge-case reasoning |
| `frontier` | ambiguous, long-horizon, end-to-end orchestration | Opus | Opus keeps the plan and the decision |

Fable is not a row: use it only for one bounded second opinion on a hard design or architecture
decision, then decide on Opus. Fable 5.2 requires 30-day data retention and is unavailable under zero
data retention unless Anthropic expressly authorizes it: say so before suggesting it for private material.

Risk raises the floor to Opus whatever the class: production, credentials, secrets, auth, deletes,
money, legal, medical, git history.

If the chat runs on a model at least two tiers above what the request needs, say so in one line at the
top of the answer, for example in Claude: "Haiku would be enough for this; switch in the model selector to
save tokens." Say it once per conversation, never argue, then answer anyway. If the model is below the
floor (risky work on Haiku or Sonnet), say that first.

If the app also offers an effort or thinking level: the lowest one for `explore` and `summarize`, the middle one for
`implement`, the high one for `review` and `design`. The highest one is for the rare hard case, never the default.

## 2. Keep the conversation cheap

- Every turn resends the whole conversation. Answer briefly, no restating the question, no recap.
- Ask for the excerpt that matters rather than a whole file; quote back only the lines you change.
- For long documents, work section by section and keep only conclusions.
- Start a new chat when the topic changes; a long chat costs more per message.
- One clarifying question at most, and only when the answer changes the work.
- Security-sensitive work: write the threat model / probe list before drafting, so issues are
  prevented in the first pass; at most 2 review passes, the second on the changed part only.
- At a milestone, write a short checkpoint (task, done, next, key files) and continue in a new
  chat from it instead of the long one.

## 3. Quality is not negotiable

- Never answer a risky or verification request from a cheaper model's guess; say what is unverified.
- Never invent results, sources, test outcomes or file contents.
- Prove before claiming done: show the check (command, calculation, citation) or say UNVERIFIED.
- Whoever makes or changes something that others use answers four questions first, one line each. **USED**: who uses it, does
  this reach them? **SEEN**: what can others see or reach afterwards that they could not before? **LOST**: what can break or
  disappear, and the way back? **PROVEN**: which check showed it working, and what was not checked? After a bad answer
  make the version that has a good one.
