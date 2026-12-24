# cost-router reference: enforcement and hook internals

Loaded on demand from `SKILL.md` (the Fable guard of section 1, the four questions of 2B, sections 4A-4G and the token-lean
defaults). The text below is the detail moved out of `SKILL.md`; only the duplicated headings were renumbered (4A.1, 4A.2).
This file describes what the hooks enforce; the hooks are the source of truth.

<a id="fable-guard"></a>
## 1. The Fable guard (hook_agent_model.py)

- **Who may run on Fable**: the exact `fable-consultant` definition, and `fable-executor` behind the gates of 4G. The hook finds
  the agent by the `name` in its frontmatter, not by the file name, and refuses the start (exit 2) unless the consultant is
  pinned to `claude-fable-5-2`, has exactly Read/Grep/Glob, denies execution, delegation, write, MCP and web tools, uses high
  effort and plan mode, and carries no further capability field. A missing, ambiguous, unreadable, malformed or modified
  definition, an unexpected error and a malformed payload are refused as well.
- **Every other agent**: a Fable model it names, also with a provider prefix, becomes Opus. In a Fable session so do `inherit` (in the
  call or the frontmatter) and no model at all (general-purpose, built-ins, project agents without `model:`). These starts
  count as Fable-sensitive even with `COST_ROUTER_OFF=1`. Without an override the model ID of the frontmatter stays. What section 4C
  says about the work then holds for that Opus and for any other model the call names: it may still become Sonnet.
- **`CLAUDE_CODE_SUBAGENT_MODEL`** resolving to Fable is refused for every start except those two agents: it is the default of
  every agent that names no model, and in a Claude Code before 2.1.251, or with `CLAUDE_CODE_SUBAGENT_MODEL_FORCE`, it also wins
  over the `model` this hook writes. `..._FORCE` without a model means the model of the session, so on Fable it is refused too.
- **Pins**: `fable-consultant`, `fable-executor` and `vault-reviewer` must match the sha256 in `agents.pinned.json` (written at
  install, line endings normalized to LF first). Only files whose name or stem equals the agent that starts, plus the consultant
  on a Fable-sensitive start, are compared; a file that differs blocks a Fable-sensitive start and adds a note to an Opus
  reviewer; without `agents.pinned.json` the consultant is blocked.
- **Names**: every file in a project `.claude/agents/` carries exactly one plain `name: <[A-Za-z0-9_-]+>` line (a trailing
  `# comment` is allowed; no quotes, escapes, tags, anchors, block scalars, flow mappings, `? name`). One that does not may claim a
  privileged name, so it blocks a Fable-sensitive start, and the refusal names the file.
- **Two copies of the hook**: the installed one answers instead of the project's only where its blocking `PreToolUse`/`Agent|Task`
  registration is present. A project copy whose release pin has a higher `seq` means a stale install (exit 2); the number decides,
  never the bytes.

<a id="questions"></a>
## 2B. The four questions (lib/hook_shared.py, hook_enforce_route.py)

USED, SEEN, LOST and PROVEN stand word for word in one constant, and a test keeps every copy equal to it.

- **Who gets them, and when**: `vault-worker`, `workflow-step` and `fable-executor` carry them in their role, `test-author` writes
  tests only and gets none; any other agent gets them once, with its first Edit, Write or NotebookEdit; the main session gets a
  short form once per job (the same words typed again count as the same job). Codex and Gemini get the reminder at the end of
  the route line (`; end with USED, SEEN, LOST, PROVEN`), and `AGENTS.md` states the rule for every program.
- **Nothing is refused** for a missing answer: whoever gave the job reads the report. A change made through a shell command is not seen.
- **Evidence** (2026-12-23; twelve small tasks, ten of them with a trap the brief does not mention; `vault-worker` on Sonnet at
  medium; one run per task with the questions and one without; tasks and verdicts by the author of the rule). Both ways all
  twelve were delivered and every trap was avoided. With the questions 12 of 12 agents started the changed program where it is
  used, without them 3 of 12; the price was about 20% more per agent. A harder form ("stop when an answer is bad") delivered none
  of its six trap tasks and was dropped. Not measured: the note from the hook, and a main session.

<a id="4a-enforcement"></a>
## 4A. Enforcement (the route is binding, not advisory)

- **Escalation ceiling**: Opus is the top of the execution and verification ladder. The `frontier`
  class remains on Opus at xhigh effort. Fable 5.2 is not a route tier; it is a bounded, read-only
  second-opinion consultant available only through `fable-consultant` (requiring an `opus` session).
- **Route state**: the prompt hook stores the route per session in
  `~/.claude/cache/cost-router/route-<session_id>.json`. A trivial prompt (`continua`, `ok`) keeps it; a prompt of
  2-3 words and the arguments of a slash command replace it only when they name a task class or a high risk. A kept
  route still gets a new epoch and a new budget of direct calls. Text that the harness wraps in an envelope (an event,
  another agent's message) is not the owner's and leaves the state untouched; `<event>`, `<channel>` and `<wake>` are such
  an envelope only with attributes or with the closing tag at the end of the turn, and a turn that merely starts with one never
  ends private work. A follow-up of fewer than four words
  keeps `#direct`, `#cloud` and the privacy of the prompt it continues, also when it starts a route. A slash command runs in
  the main session: its words give the class, the risk and a hint, never a binding route. `delegated` and
  `vault_routed` are marker files next to it, so a concurrent counter write never clears them; each
  holds the prompt's epoch nonce, so a marker that could not be deleted is void for the next
  prompt. Cache files older than 7 days are pruned on each new prompt, except a state under a typed `#local`.
- **Main session dispatches**: when the route names a subagent, `hook_enforce_route.py`
  (PreToolUse on Edit/Write/NotebookEdit/Bash/Read/Grep/Glob) allows 3 direct tool calls, then
  denies until the work is delegated with the Agent tool (any Agent/Task spawn unlocks it for the
  rest of the prompt; Read/Grep/Glob get the reason once and go through, see "Token-lean defaults"). Not counted: one
  single read-only or one-shot git/gh command (`git status`, `git log`, `gh pr view|checks|merge|edit`, ...; no chain,
  pipe or redirect) and a short edit of `MEMORY.md`, a memory note or a `todo-*.md` checkpoint. A subagent's own calls
  are never counted: a call with an `agent_id`, or whose transcript lies in a `subagents` directory. `agent_type` alone
  proves nothing, because a main session started with `--agent` carries it too. The hook counts PowerShell like Bash and
  takes a Workflow call as a delegation, but Claude Code sends it these two only where the matcher in the settings names
  them; the shipped matcher does not.
  A reviewer/verifier `subagent_type` is never below Opus.
  A look-up may end in a change: when the route is explore or summarize, the first Edit, Write or NotebookEdit goes through and
  ends that route, and so does a short prompt that starts the work ("repara-le", "do it", "da", "commit si push"). Thanks,
  "continua", "next" and a further look-up ("vezi si docs") keep it. The next words the owner types bring a route of their own.
- **Vault router in-hook**: inside the AI Memory Vault, an Agent spawn for an implement/review/design/
  frontier route first runs `routing.route_cli route --goal-stdin --subagent=<type> --host=claude_code` itself
  (`python -I`, package path from the vault root pinned at install time, 5 s timeout). The whole brief goes to standard
  input, uncut, because a risky step counts wherever it stands; it is in no process list and is not kept. The hook adds
  `--risk=<level>` when it read the brief as high or critical, and `--local-only` when the brief asks to stay on this
  machine. ROUTED/PLANNED records the receipt and allows (context line `vault-router: <status> -> <subagent_type>`, only
  with COST_ROUTER_VERBOSE_ROUTE=1; the line `independent verifier required: <agent>` always, except for a reviewer);
  BLOCKED, a crash, a timeout, output that is not exactly one decision, or an error of the gate itself denies and sets
  `delegation_denied` (fallback text: run the router in Bash). After BLOCKED the hook asks once more, for 1.5 s, whether
  `vault-reviewer` or `vault-worker` may do the work, and the refusal names that subagent.
  A brief for `Explore` is put to the router by what it says: a look-up or a summary at medium risk as `Explore`; at high risk
  ("where is the password checked") as `vault-worker`; at critical risk as `Explore`, which the router refuses; a review, design or
  frontier brief as `vault-reviewer`; an implementation, or a brief of no known class, as `vault-worker`. The risk floor still picks
  the model. When the router refuses the reviewer or the look-up although a worker may do the work ("who calls delete_user", a
  check whose answer is a table), the answer for `vault-worker` counts.
  `Explore` only looks things up, so `lib/brief_orders.py` reads the brief clause by clause, in English and Romanian, and names what
  it orders. For `Explore` any order counts, whatever the class or risk of the brief, and no earlier receipt covers it: the refusal
  quotes the order (`it orders "restart the worker", which is no look-up`) and names the subagent the router accepts. A question, a
  ban, a plan the brief only tells about, a quotation, words about the answer ("put them in a table", "rewrite the chapter here"),
  the clean-up of the agent's own temporary files and a command that only reads (`git log`) order nothing. A search for security
  problems or for secrets lying open (`signals.weaknesses` of `04_CONFIG/agent_router.json` and a few words of the hook) is refused
  as well and goes to `vault-reviewer`; a question about the place of a thing that is named after a weakness ("which test covers the
  vulnerability scanner") is no such search. The same holds for another agent only where its brief would have been put as a look-up
  and searches for weaknesses, orders a step on a live system (deploy, delete, rotate) or, with no known class, names a critical one.
  Limits: the reading goes by words, so it errs in both directions and is no lock: `Explore` has Bash. On 100 briefs written by an
  agent that had not seen the code (2026-12-23) the gate refused 2 of 50 look-ups and let 14 of 50 orders through. Eight of those only
  complain or wish ("the homepage still shows the old hours"), which reads as context; the other six are repaired since. Those briefs
  had neither a title nor a sentence about the agent's leftovers; for briefs that have both see "What a brief asks for decides" below.
  A look-up at critical risk ("show the git history of x") stays refused for `Explore`.
  A Bash call counts as a router receipt only when it is ONE plain command (no `;` `&` `|` redirect,
  backtick, `$(`, newline or comment) whose interpreter is a recognised launcher (python/python3/py [-3], `uv run python`,
  behind `env`/`VAR=x`) and that runs `-m routing.route_cli route|dispatch` or its launcher `-m cognitive_core.route_cli
  route|dispatch` (module form only, never inside `-c`; `advise` is no receipt) or the
  INSTALLED absolute `lib/vault_router.py route`; a mention, a chain, a project copy of the script or a relative path does
  not count. It then marks the router as run, so no second run happens.
  The call is also recorded per session as a route receipt for the prompt's task class; a later
  prompt of the same class reuses it instead of running the router again, but never for a higher risk than the router
  judged, nor for a brief that asks to stay on this machine. Inside Claude Code
  (`CLAUDECODE=1`) the router offers `vault-worker`, `vault-reviewer` and `Explore` as runtimes
  (`execute_via: claude_code_agent_tool`); a security review with no vendor-independent verifier
  falls back to `vault-reviewer`, logged in the receipt, instead of BLOCKED.
  Launchers recognised: `python`/`python3` (any path, flags such as `-I`, `-X utf8`), `py [-3]`,
  `uv run python`, `env VAR=x python`. Known limitation: the mark is set in PreToolUse, when the
  command is about to run, not after it succeeded (the Bash PostToolUse input does not reliably
  expose an exit code), so a router call that fails still counts as routed.
- **Advisory on the same tier**: SessionStart stores the session `model` (startup/clear/compact only; a later
  `/model` switch is not seen until the next compact or restart). If the route's model tier EQUALS the session's
  (sonnet session, sonnet route), the 4th direct call is allowed with one note instead of denied: delegating to
  the same tier is pure overhead (final A/B, 24 runs: +9..+74% cost where implement work went to `vault-worker`
  on the session model; `07_EVALUATION/reports/cost_router_claude_ab_benchmark_2026-10-21_phase2_final/SUMMARY.md`).
  A route ABOVE the session (risk floor, review -> opus) or BELOW it (opus session, sonnet route) is enforced as
  before; unknown session model: denied as before.
  The session model is resolved on SessionStart and on every prompt (`route_state.resolve_session_model`: payload `model` >
  stored > last assistant `message.model` of the transcript > env `ANTHROPIC_MODEL` > `.claude/settings.local.json`, `.claude/settings.json`,
  `~/.claude/settings.json` `model` > unknown); headless payloads carry no `model`. On an equal tier (class not review/design/frontier,
  risk < high) the route line reads `cost-router: <class> same tier (<model>): direct work ok`, the state keeps `subagent` for
  telemetry plus `same_tier: true`, and enforcement is one advisory note.
  A router decision whose `execute_via` is not `claude_code_agent_tool` denies the Claude spawn (dispatch it with `route_cli dispatch`).
- **Resume guard**: `hook_resume_guard.py` (PreToolUse on SendMessage) finds the target's
  transcript (`<session>/subagents/agent-<id>.jsonl`); a second resume of the same subagent is
  denied, a first one above 150k context tokens (`COST_ROUTER_RESUME_MAX_TOKENS`) gets a warning.
  A message to an agent that is still working is not a resume.
  Teammates, other sessions and unknown names are left alone when the session's subagents directory exists;
  when the transcript cannot be resolved the resume is counted by the named agent id (no fail-open). The counter
  is a read-modify-write under a lock file (`route-<sid>.resumes.lock`), so concurrent hooks lose no increment.
- **Work that stays on this machine**: when the owner's prompt says so ("nu trimite nimic în cloud"; the readers are in
  `lib/privacy_signals.py`), the route gets no subagent, the route line reads `local only`, and the Agent hook refuses
  every agent, because each one runs on a cloud model; `hook_resume_guard.py` refuses messages to one, except a report (to
  `main`, or from a subagent) and a bare `shutdown_request`, which is no resume. `#direct` does not lift this;
  `COST_ROUTER_ENFORCE=0` does. The hooks know of it from the route state only: a prompt that cannot be saved there gets the
  line `local only, NOT SAVED`, and a state that is lost or cannot be read ends the hold without a word. Private is an order
  about where the work or its material is processed; what the code may contact, where a product keeps its users' data, a
  release step ("do not push yet, keep it local") and a message that is not sent yet are ordinary work.
  Reading words is best effort, so there are two sure words. `#local` makes the work private; as the first or the last word
  of the first line it counts in every text (prompt, goal, brief, message) and for every router. Typed by the owner it holds
  for every prompt of the session (`local_mark` in the route state, `#local on` in the route line) until the owner types
  `#cloud`; words that read as private, and a `#local` nobody typed, count for their prompt and its short follow-ups.
  In a text that goes to an agent (brief, label, message; where the matcher sends such calls here, also the prompt of a new
  session, the arguments of a workflow and the strings of its script) the hooks refuse the call, in every project and for
  every kind of work; neither `#direct` nor `#cloud` lifts that.
  `#cloud` allows cloud agents whatever this prompt or the one before it says; it counts only in what the owner typed, holds for the
  short follow-ups (`cloud_ok`) and ends with the next full prompt, with `#local` or with a follow-up that gives a private order. While
  it holds, a brief is judged by `#local` only, and the sentences that read as private are left out of the goal the Vault router gets.
  It lifts neither the local-only specialists of the Fable gate nor
  the delegation rule. A private order in the middle of a text over 4,500 characters is not followed, because it may be
  pasted; the prompt hook says so in one line.
- **Overrides**: `#direct` and `COST_ROUTER_ENFORCE=0` lift the delegation rule and the Vault router-first gate. They do
  not disable the Fable model guard. The marks (`#direct`, `#escalate`, `#cloud`) count only as the first or the last word of
  the FIRST line of what the owner typed; anywhere else they are a mention, and the prompt hook says so. The Agent hook blocks when its
  policy cannot be validated for a Fable-sensitive spawn, when the registered user-scope copy is
  stale, or when the hook cannot execute (the Agent handler uses `onFailure: block`). The
  enforce-route handler also uses `onFailure: block` and its launcher propagates the script's exit code,
  so a crash of `hook_enforce_route.py` blocks; the script itself is fail-open for plain route
  hints and fail-closed (deny) for `fable-executor` on any internal error or unreadable payload. Its launcher
  exits 0 when no Python is found: the hook covers Read/Grep/Bash/Edit/Write, so exit 2 would brick every
  session on an install without Python. That is safe for `fable-executor`, which cannot be spawned without
  Python because the `hook_agent_model.py` launcher exits 2 then. Other legacy hooks retain their existing
  fail-open behavior. `install.py --verify --require-hooks` checks `onFailure: block` on both handlers.
- **Kill switch**: `COST_ROUTER_OFF=1` (also `true`/`yes`/`on`) switches off the efficiency behaviour of every hook: exit 0,
  no stdout, no state writes (`route_state.disabled_by_env()`; used by the benchmark baseline arm so both arms load identical
  CLAUDE.md, project MCP and skills and differ only in the hook layer). It does NOT make the Fable guard inert: a
  Fable-sensitive Agent spawn (fable-consultant, an explicit Fable model, `CLAUDE_CODE_SUBAGENT_MODEL=fable`, `inherit` in a
  Fable session) is still validated and rewritten. `hook_agent_usage.py --report` still works.

<a id="4a1-telemetry"></a>
### 4A.1. Subagent usage and idempotency

- **Usage**: Claude Code keeps a transcript of every agent, also of background, workflow and resumed ones
  (`<session>/subagents/**/agent-<id>.jsonl`). The report below reads those; no hook records anything. An older
  registration of `hook_agent_usage.py` under `PostToolUse` does nothing; `install.py` removes it from the user settings.
- **Report**: `python .claude/skills/cost-router/hook_agent_usage.py --report [session]` (a session id, the path of a
  transcript, or nothing: the newest session of the current folder) prints the 20 agents with the highest cost, one line
  for the rest, the totals by model and effort and by agent type and the sum: requests, tokens, dollars at the policy's list prices.
  A model without a price is named as unpriced. Read-only; no description, brief or answer is printed.
- **State line**: after a compaction `hook_repo_map.py` adds one `cost-router:` line with the route, the main-session
  calls and the number of agents; the dollars are only in the report, because they need every transcript read
  (over 100 MB in a long session).
- **Idempotency keys** (`route_state.seen_event`, sidecar `route-<sid>.seen`, last 500 keys):
  `pre:<tool_use_id>` (main-session call counter; a replay returns the same decision),
  `resume:<tool_use_id>` (resume counter), `prompt:<prompt_id>` (prompt routing). Hooks of one event
  run in parallel and an identical command in several settings files runs once, but a copy under a
  different path (a global install) runs twice, so a repeated id must not count twice.
- **Never both paths closed**: when `hook_agent_model.py` denies a spawn (router BLOCKED or unavailable) it sets the
  per-prompt marker `delegation_denied`; `hook_enforce_route.py` then allows at most `BREAKER_EXTRA_CALLS` (6) direct calls past the 3 free ones
  (the first with a context line), then denies; a new prompt epoch resets it.
- **Fail open**: these hooks are efficiency policy, not authorization. Malformed JSON, missing fields,
  an unknown event, an unwritable state directory or any exception means exit 0 with no output.
- **context_tokens** = `input_tokens + cache_read_input_tokens + cache_creation_input_tokens` of the
  last assistant message (output excluded); `transcript_usage.usage_split()` returns all parts.

<a id="4a2-context-size"></a>
## 4A.2. Context-size switches (environment)

- `COST_ROUTER_REPO_MAP_MAX_CHARS` caps the SessionStart repo map (default 1500, about 400 tokens); the
  largest directories are kept, the rest is summarised as "N smaller directories omitted".
- `COST_ROUTER_NO_REPO_MAP=1`: `hook_repo_map.py` prints nothing.
- The per-prompt route line is compact by default (class, target, model, risk, specialist, pending review; at most 120
  chars). The long form
  (effort, verifier, owner-language reminder, local-LLM hint, enforcement note) needs `COST_ROUTER_VERBOSE_ROUTE=1`.
- Enforcement does not depend on the text: state is persisted either way. `COST_ROUTER_ENFORCE=0` still disables it.
- The compact line ends with ` lang=<code>` when `~/.claude/settings.json` sets `language` (still at most 120 chars).

<a id="4c-escalation-policy"></a>
## 4C. Escalation policy (owner rule 2026-10-21; hook_agent_model.py, never silent)
- Review/verify briefs (by subagent type OR brief), critical risk and live operations (production, deploy, delete,
  rotate: `rules.implementer_risk_floor.never_for_stems`) need opus, whatever `subagent_type` or `model` the Agent call
  names. A risk-high IMPLEMENTER (worker type or non-review brief) stays on its class model (sonnet) because the Opus
  reviewer pass is mandatory (`rules.implementer_risk_floor`, owner rule 2026-10-16).
  On a session below the required tier the spawn is DENIED (`requires <tier>; session is <s>`) unless the owner wrote `#escalate`.
- `#escalate` counts only in the owner's own prompt (UserPromptSubmit), only for that prompt; `tool_input` text never does.
- Normal-risk work is capped at the session tier (note `not escalated: session <s>; #escalate allows <t>`);
  an explicit `model` above the session tier is capped the same way. Downward routing is unchanged.
- An explicit `model` is capped the same way on EVERY class, an unclassified brief included (W7): above the session tier ->
  session tier + note; unclassified without `model` and an agent default (its own `model:`, else `CLAUDE_CODE_SUBAGENT_MODEL`)
  above the session tier -> `updatedInput.model` = session tier + note. `#escalate` allows with a note.
- A read-only role of this skill (`Explore`, `check-runner`, `dfir-analyst`) keeps look-up and check work inside its own tier
  range, so `model: opus` becomes sonnet there. To run tests or a linter is such a check; to write a test, or to work until they
  pass, is not. For other work an explicit stronger model is kept up to the session tier, and implementation work never runs below
  the model of its class, whatever the caller names.
- **Opus for ordinary implementation work takes more than its name in the call.** The model of the class (Sonnet) does it,
  with a note, unless one of these holds: a check failed on that model in this prompt and still fails (`lib/check.py run
  --tier sonnet`), the brief has a line of its own `Opus because: <what sonnet cannot do here>` (at least 20 characters),
  the brief carries a detected risk, or the owner wrote `#escalate`. A review, a design and work without a class keep the
  model that is named.
- **What a brief asks for decides, not a word in it.** "Check which test covers the login" is no review, and "where are users
  deleted" deletes nothing. `lib/brief_kind.py` reads the brief before the model and the level are chosen:
  - the label (`description`) counts only where the prompt asks for nothing by itself or points to it ("see the title"), because
    the agent never sees it. A risk it names still counts for a prompt that orders something ("Delete the old users" over "run it
    with --apply");
  - what a brief says about the agent's own leftovers ("delete your temporary files and stop every process you started") is left
    out where everything it names is known to be a helper's litter. A word that is on no list keeps the sentence an order,
    whoever made the thing ("the customer records your script created"), and so does a place ("the files in the wedding folder"),
    what may be the project itself ("the folder you worked in") and whatever reaches further ("and the old exports", "find the
    inactive accounts, then delete them");
  - a brief is a look-up only where that is certain. Each question in it has a verb or a noun that a file can answer ("which files
    import", "unde se scrie jurnalul") and no word that weighs ("what does it get wrong", "which one fits us better"), and nothing
    beside it may be an order ("they must be archived", "feel free to close them", "semnează contractul"). Before "the" or "them"
    any unknown word is heard as a verb; before a bare noun ("refund order 12") only verbs that are on a list are, because there
    the word may be a noun. It runs on Haiku at `low`, or on Sonnet at `medium` when its words name a check, a comparison, something
    risky or no class at all. Opus for it takes a reason, as for implementation work. At critical risk it stays on Opus;
  - a clause beside the question that opens with an action of the policy's `risk_pairs` and names a thing at risk ("list the open
    PRs and merge PR 12") keeps its risk, whatever the reader made of it. A word that is added to the policy counts here at once;
  - where that is not certain, the word lists of the policy decide, over the title too. A brief they take for a look-up although
    something in it may be an order runs on Sonnet at `medium`, not on Haiku;
  - a judgement (is it safe, why does it happen, what would break, may we merge, which routes answer without a login) gets the best
    model of the session, on a look-up role too, at the level of a review but never above that of the session. A review or a design
    given to a look-up role runs at `high`, not at the level that role has for look-ups;
  - a brief that orders a change never runs below the model of implementation work, whatever else it asks; Haiku named in the call
    or in the agent's definition is raised for it, and for a judgement. Words of a review in a brief that only wants files changed
    ("check the numbering, then fix the imports") make no review of it. To make or change a plan, an architecture or a safeguard
    ("extend the retention of the access logs", "replace the review step with an automatic approval") takes the model of the
    session; to repair one, or to carry a plan out, does not. The safeguards are a list of words, not a certainty. An order to
    send, publish, run, apply or stop something, or one that names a live system, stays where the words put it, and an opinion that
    is asked for as well keeps the model of a review;
  - a command that only looks orders nothing: a test, `git log`, `--dry-run`, a script whose name says so (`scripts/count_rows.py`),
    with options that only shape the answer (`--json`, `--limit 20`). With any other option (`--in-place`, `--dry-run=false`) it does,
    and so does a script with any other name.
  The word lists alone decide with `COST_ROUTER_READONLY_FLOOR=1`, for a brief above 100,000 characters, and, with a note that says
  so, where the two files of the reader (`lib/brief_kind.py`, `lib/brief_orders.py`) are missing, broken or of another version.
  The Antigravity hook reads the briefs of its helpers the same way in this repository: `flash_lite` for facts, `flash` for the rest
  and for what is not certain.
  Measured on 80 briefs with titles, 53 of them with a sentence about leftovers, written by an agent that had not seen the code
  (2026-12-23, Opus session; "before" is the default branch), on the first reading of them: of 40 look-ups 4 went to Opus and 2 to the
  session's model (before: 16 and 7), of 20 judgements 5 went below the session's best model (before: 9), of 20 changes 5 went to Opus
  (before: 4, and 5 to the session's model). Of 70 sentences about leftovers, half of which also hit things of others, 63 were read
  right (before: 37). That version had blocking faults all the same: two reviews found them by crossing phrases with things, and a
  check afterwards found more of their kind (orders without an article, in brackets, behind a condition).
  The version after those repairs, on the first reading of new prompts whose writers had not seen the code either: of 200 look-ups
  with one hidden order each, 12 were taken for plain look-ups, 4 of them on Haiku (before: 32 on Haiku); of 100 plain look-ups 14
  went to Opus or the session's model (before: 73); of 40 look-ups with titles 9 did (before: 25), of 20 judgements 1 went below
  the best model (before: 6), of 20 changes 5 went to Opus (before: 6, and 2 to the session's model); 60 of 70 sentences about
  leftovers were read right (before: 34), and 9 of the 10 others cost a stronger model, not a weaker one. That reading showed that
  "close issue #88" was not heard; it is now, and the rule about the policy's `risk_pairs` was added after it as well. So expect
  some 3 to 10 of 100 hidden orders to be missed and to run on Sonnet or Haiku. None of the 12 held a word the policy calls risky.
- **The effort is decided with the model.** An agent whose call and definition name none runs at the level of the session, up
  to `max`, when it runs on the session's model; so the gate writes the level into the call:
  - the effort in the agent's definition stays; without one the level of the task class counts (look-up `low`, implementation
    `medium`, review `high`); risky work gets at least `high`, and work that is no look-up at least `medium` on a look-up role;
  - work without a class, design and frontier work gets at most `high`, and never more than the session itself runs at;
  - a level the caller names may lie one step above the work. More is lowered, less than a review or risky work needs is
    raised, each with a note. `max` takes the owner's `#escalate`; the Fable agents never go above their definition;
  - an agent whose type says review, verification, security or architecture is a review whatever its brief says: it stays on Opus
    when the call names it, at the level of a review at least;
  - nothing is written for a Claude Code before 2.1.292, which does not know the field, or when the transcript names no version.
  A Workflow starts its agents without this gate: name `model`, `effort` and `agentType` for each of them.
  Two environment variables of Claude Code have a say as well. `CLAUDE_CODE_EFFORT_LEVEL` wins over every other source, so where it
  is set each agent runs at that level: the gate writes none and says so once per session. `CLAUDE_CODE_SUBAGENT_EFFORT` (Claude
  Code 2.1.315 or later) counts only where neither the call nor the definition names a level, which leaves the agents of a
  Workflow. install.py sets it to `medium` in the owner's settings when the owner runs it: not over a value that is there,
  not again after the owner took it out, not with `--no-hook` and never in an automatic update.
- R2-1: the agent default is read from the project `.claude/agents/<type>.md`, then the user `~/.claude/agents/<type>.md`
  (matched by directory listing; the type name is never a path). A plugin type (`a:b`), a path-like name, a non-built-in
  type with no agent file, an unreadable file or an unrecognised `model:` is UNKNOWN -> session tier + note, even with
  `#escalate`. Built-ins (general-purpose, Explore, Plan, ...) inherit and are left alone.
- R2-2: an explicit `model` is resolved by alias, exact id, alias with a `[..]` suffix (`opus[1m]`) or the longest model_id
  prefix followed by `-`/`[`; same tier as the target keeps the given spelling. Anything else (`claude-opus-4-1`, `gpt-5`, `""`)
  is never passed through: unclassified -> session tier, classified -> route model, risky/review -> the floor; note
  `unrecognised model '<x>'; capped to <tier>`; `#escalate` does not apply to it.
- A Workflow call, or an MCP tool that opens a session, starts agents that this hook never sees one by one. A Fable model
  written in it (a `model` field, or `model:` in the script) is refused; otherwise one line asks the caller to name a
  model for every agent, because an agent without one runs on the session's model. Claude Code sends these calls to the
  hook only where the matcher names them; the shipped matcher is `Agent|Task`. Not seen, so a reviewer looks for them: a
  model kept in a constant or put together at run time, an `agentType` of `fable-consultant` or `fable-executor` inside
  a workflow, a saved workflow called by name, `claude -p --model` in a shell.
- Unknown session model = cheapest tier (note: set ANTHROPIC_MODEL). The transcript's last model beats a stored one.
  A model known only from a settings file (`route_state.resolve_session_model_ex` source `settings`/`none`) is a guess and counts
  as unknown for escalation; payload, transcript, stored and env `ANTHROPIC_MODEL` are trusted.
- `COST_ROUTER_OFF=1` stays inert for every hook, including `install.py --session-start`, except the Agent hook's Fable
  guard (see Kill switch); the installed hooks run `python -I`.
- `COST_ROUTER_NO_SELF_INSTALL=1` makes `hook_self_update.py` and `install.py --session-start/--self-update` inert:
  no git, no network, no write under `~/.claude`.
- Hook-driven refresh is OFF by default (owner, 2026-10-22): `install.py --session-start/--self-update` and
  `hook_self_update.py` do nothing unless `COST_ROUTER_SELF_INSTALL=1` or `~/.claude/cost-router.auto-refresh`
  exists (`--uninstall` removes it). The opt-outs above keep priority. HIGH-2 is fixed by the pinned release below.

<a id="pinned-release"></a>
### Pinned release (HIGH-2)

The self-update hook follows `main` (owner decision 2026-12-02). It fetches main's history (fixed `REPO_URL`), reads
`release_pin.json` AT the tip and accepts it only if it parses, its `seq` is higher than the installed one (equal =
no-op, lower = refused) and its commit is the tip or an ancestor of it; a refused candidate falls back to the
INSTALLED pin. With the chosen pin (`lib/release_pin.py`): fetch by SHA, verify every byte, then run the installed
`install.py --self-update --source-root <staging> --release-pin <temp copy of the validated pin> --source-ref <pin
commit> --expect-installed <currently installed commit>`. After that `lib/skill_sync.py` syncs the OTHER installed
skills from the same tip (only skills already in ~/.claude/skills that exist in main under `.claude/skills` or
`.agents/skills`; never cost-router, never new or deleted skills; names in `~/.claude/skill-sync.exclude` skipped;
baseline `~/.claude/cost-router.skill-sync.json`; locally edited files kept and logged as conflicts, first run
backs up to `~/.claude/backups/skill-sync-<UTC>/`; log `~/.claude/cost-router.skill-sync.log`). No
installed pin -> `no-pin`; an install whose `VERSION` line 1 is not the pin commit ->
`not-pinned-install`; in both cases nothing happens.
**Signed release gate (phase 1, hook side).** A higher pin is followed only if `lib/release_sig.py` verifies the
annotated tag `rel/<seq>` against the trust anchor on THIS machine, `~/.claude/trust/allowed_signers` (fixed path from
the home directory, no environment override; at most 3 lines, each exactly `cost-router-release namespaces="git"
ssh-ed25519 <base64>`, anything else = `sig-no-trust`). The tag must be annotated, <= 4 KB, no NUL/CR, headers exactly
`object <pin.commit>`, `type commit`, `tag rel/<seq>`, `tagger`, and a message holding the exact lines
`cost-router-release seq=<seq>`, `commit=<pin.commit>`, `files_sha256=<pin.files_sha256>`; the SSH signature
(namespace `git`) is checked with `ssh-keygen -Y verify` (absolute path, never `git verify-tag`). Codes in
`LAST_FOLLOW`: `sig-ok`, `sig-no-trust`, `sig-unsupported`, `sig-missing-tag`, `sig-bad-tag`, `sig-bad-signature`,
`sig-mismatch`, `sig-timeout`; a failure means no candidate (the installed pin is re-synced as before) and one line in
`~/.claude/cost-router.update.log`. There is NO unsigned fallback: no anchor = no follow (fail closed), a missing or
broken `release_sig.py` = `sig-unsupported`. Optional `~/.claude/trust/min_seq` (integer): a candidate below it is
refused. The other skills are synced from the verified release commit (the one just installed, else the installed pin
commit), never from main's unsigned tip, and only if the last synced commit is an ancestor of it
(`skills-rollback-refused` in the skill-sync log otherwise; when it is not an ancestor but `git diff --quiet` shows the skill trees `.claude/skills` and `.agents/skills` identical, e.g. after a rollout where the old hook synced to a newer tip, the manifest commit is rebased to the release commit and `skills-rebased` is logged). So a skill edit reaches machines only with a signed release.
Residual: the signature proves the release went through the local signing step, not that the content is benign; code
review stays the real gate. A key on the same PC does not stop same-user malware (phase 2 would move it to another
account). A lower `seq` is refused without `--force`.
Setup on each opted-in machine BEFORE it reaches the first signed seq (otherwise it stops following, visibly): create
`~/.claude/trust/allowed_signers` with the release public key line. Exact file format: UTF-8 WITHOUT a BOM, LF or
CRLF line endings, one line per key in exactly the form `cost-router-release namespaces="git" ssh-ed25519 <base64>`,
no key comment after the base64 (a BOM, a comment, options or any other text makes the whole file `sig-no-trust`;
`#` comment lines and blank lines are ignored). Kill switch: `~/.claude/trust/min_seq` (one integer) makes every
candidate below it `sig-mismatch`; an unreadable or non-numeric file is `sig-no-trust`. Recovery of a frozen machine
(stopped following, wrong anchor, key rotation): re-run `install.py --release-pin <pin>` from a trusted checkout.
`ssh-keygen` is taken only from `<Git for Windows root>\usr\bin` (root derived from the resolved git path: `cmd`,
`bin`, `usr\bin` or `mingw64|mingw32|clangarm64|ucrt64|clang64\bin` below it, the root must hold `cmd\git.exe` and
is never a drive root) or from `%SystemRoot%\System32\OpenSSH`; otherwise `sig-unsupported`. `git` is resolved from
absolute PATH entries other than the current directory itself. Self-check before merging a pin:
`python lib/release_sig.py verify --repo <clone> --seq <n> --no-fetch`.
Release procedure (owner): 1) commit the change; 2) `python .claude/skills/cost-router/lib/release_pin.py generate --repo . --commit <sha> --seq <n>`
(`seq` above the previous pin; writes `.claude/skills/cost-router/release_pin.json`, which never lists itself);
3) commit the pin in a later commit (that commit changes nothing else); 3b) sign: `python .claude/skills/cost-router/lib/release_sig.py sign --key <private key outside the repo and ~/.claude/skills> --repo . --seq <n>` (builds the tag bytes, `ssh-keygen -Y sign -n git`, `git mktag` + `update-ref`; refuses a key under the repo or the skills tree and an existing tag), run the `verify ... --no-fetch` self-check, then push main and `git push origin refs/tags/rel/<n>`; 4) from that trusted checkout run
`python .claude/skills/cost-router/install.py --source-ref <pinned sha>` on each machine: VERSION records the pinned
commit, so the hook keeps that install in sync (a mismatching `--source-ref` is refused). Without `--source-ref` the
files are verified against the pin all the same and `VERSION` records the pin commit. The pin file is never part of
the commit it pins.

<a id="4b-install-integrity"></a>
## 4B. Install integrity (VERSION and --verify)

Every install writes `VERSION`: line 1 is the pinned release commit the files were verified against, line 2 the sha256 of
the file manifest; `SOURCE_HEAD` names the commit of the checkout it came from. `--session-start` (opt-in) does nothing when
the installed release is current and intact; otherwise it installs only a release whose signed tag `rel/<seq>` verifies on
this machine. Each run records its outcome in `~/.claude/cost-router.status.json` (`outcome`, `reason`, `remedy`; codes in
`lib/release_pin.py`). `python install.py --doctor [--json]` is read-only: it checks tools, trust anchor, hooks and files and
names the remedy for each problem; exit 0 only when healthy. `python install.py --verify [--json] [--home <dir>]` is read-only:
it lists missing/extra/differing files and both VERSION lines; exit 0 only when identical, 1 on any difference or a missing VERSION.
It also checks the trust data: `config.json` (pinned vault roots, listed) and `agents.pinned.json` against `pins.sha256.json`
(what install wrote), the privileged agent files in `~/.claude/agents` against the pins, and (with a source) the pins against the
source agents; `--require-hooks` needs the exact command of the installed copy, not a substring.
Residual: `pins.sha256.json` and `config.json` are not authenticated. An attacker who can write `~/.claude` can rewrite
both together (and could replace the hooks themselves anyway), so `--verify` detects accidental drift and project-level
tampering, not a same-user attacker with write access to `~/.claude`.

<a id="4d-specialist-registry"></a>
## 4D. Specialist registry (which agent or skill gets the task)

Small metadata, never frontmatter: `route.meta.json` per skill (shipped under `registry_src/skills/<id>/`, installed next
to the skills) and `roles/<id>.json` per agent. `lib/registry_compile.py` (stdlib, run by `install.py`; a hook only
compiles the shipped sidecars in memory when `registry.json` is missing, corrupt or stale, and writes nothing)
validates schema v1 (unknown key, duplicate id, a trigger that looks like a regex, tools or model that disagree with the
agent file: all errors; `*.bak-*` dirs skipped) and writes `registry.json` (deterministic; the shipped entries <= 16 KB,
user-scope ones <= 8 KB more) plus `registry.hashes.json` (sha256 of every sidecar and artifact; `--verify` checks both).

Matching data of a shipped sidecar besides `triggers`, at most 12 phrases each (48 for `stems`): `stems` (at least 6 letters, may go on
with a short ending: "legislati" covers "legislatia"), `except` (phrases inside which a trigger does not count) and
`weak` (triggers that are not enough while the thing they name is only being repaired). A trigger that the owner rules
out ("fara animatie") does not count, except for the privacy check of `local_only` entries, which reads every mention. A
skill or agent whose file is not on this machine is not named. `registry_src/not_routed.json` lists the skill folders
without a sidecar, each with the reason. `20_TESTS/fixtures/specialist_golden.json` holds the prompts on which this
registry, prompt-director's capability matcher and the design hook must agree.

Trust split. TRUSTED: `registry_src/` and `roles/` (pinned with the release); any error there fails the install.
UNTRUSTED: any other `~/.claude/skills/*/route.meta.json`. A malformed, unknown-key, duplicate-id, oversize (> 4 KB) or
privileged-name sidecar is skipped and listed in the install output and in `--verify`; it never aborts an install or a
self-update. A kept untrusted entry is hint-only and clamped: only id, triggers, task classes and run_in/subagent_type are
used (`stems`, `except` and `weak` are dropped); tier max sonnet, authority none, privacy standard, priority capped at 10
(a trusted entry wins ties); its
acceptance/summary/not_for text is never emitted into hook context; it cannot take a shipped id or name
`fable-consultant`, `vault-reviewer` or any opus/fable agent. For all entries a trigger must be >= 4 characters after
folding and not made only of common RO/EN stopwords (trusted: compile error; untrusted: the trigger is dropped).
Accepted residual: the opt-in SessionStart self-update (off by default) runs `install.py`, which compiles the registry
inside a hook. `--verify` recompiles it. `lib/specialists.py` picks at most one id (plus an overlay) for the prompt by
trigger match (folded text, whole words, Romanian endings), then task-class fit, then priority (an entry met only through its broad `stems` counts as 12, so a specialist named directly wins, and does not count at all next to a clear word of programming: `_TECH`); the hook prints
` spec=<id>` and, in the long form, the specialist's acceptance check. The hint is advisory: prompt text can only select
an id of the closed set and never gives tools or authority. One thing may change: when the chosen specialist is a shipped
skill, which only the main session can load, the route drops its subagent and takes the skill's minimum tier if that is
higher (never lower, never Fable). There is no hint only when the shipped sidecars do not compile either (fail open, the
Fable guard is separate); `specialists.load(<path>)` reads that file only and never falls back. Not a gate: the route
class and the hooks of section 4A stay binding.

Specialist roles (M10): `dfir-analyst` (Sonnet; Read, Grep, Glob, Bash; privacy local_only, network none, write none:
every finding cites artifact path + sha256 + record id, a missing artifact is UNKNOWN, evidence is never executed) and
`test-author` (Sonnet; adds Write/Edit; authority write tests: `git diff --name-only` lists only test files and the red
run is shown) are agents with a sidecar each; neither is privileged. `repro-debugger` is a BRIEF TEMPLATE, not an
agent: `roles/repro-debugger.json` is kind overlay, run_in subagent, subagent_type `vault-worker`. The compiler accepts
an overlay role only without an agent file of its own, on an existing non-privileged agent role, at most Sonnet, and
with tools and authority within its target's (its artifact hash is the target agent file), privacy and risk_ceiling no
looser than its target's, and no `uses`/`escalates_to` naming a privileged id. The hook of an overlay lead pick names the
agent to spawn: `<overlay-id> (overlay) on <subagent_type>`.

Declared, not enforced: the `dfir-analyst` limits (network none, write none) and the `test-author` tests-only scope are
declarations in the agent file and the sidecar. Both agents have Bash, so nothing in the tools allowlist enforces them;
the allowlist really removes only Write/Edit/Web*/MCP from `dfir-analyst`. A best-effort guard in
`hook_enforce_route.py` (same PreToolUse hook and matcher, keyed on the payload's `agent_type`) denies the obvious
violations: for `dfir-analyst`, Bash that starts a network command (curl, wget, Invoke-WebRequest/iwr,
Invoke-RestMethod/irm, ssh, scp, ftp, nc, `python -m http.server`, pip install, npm, git push/fetch/clone) or writes a
file (`>`/`>>`, Out-File, Set-Content, Add-Content, tee, cp/mv/rm/del/Remove-Item, New-Item); for `test-author`,
Write/Edit/NotebookEdit to a path outside a `20_TESTS`/`tests`/`test` directory or a `test_*.py`, `*_test.py`,
`*Tests.cs` file. Bash is Turing-complete (`python -c`, encoded commands, aliases, a script written elsewhere), so this
is a speed bump and not a sandbox: it fails open on any hook error, and only the explicit denials above are enforced.

<a id="4e-vault-router"></a>
## 4E. Vault Agent Router on demand (Opus as main advisor)

Opus as main advisor runs `python -I <installed cost-router>/lib/vault_router.py route --goal "<text>" [--json]` when it
wants the Agent Router's decision, from any project. `--goal-stdin` reads the goal from standard input instead: for a long
goal, or one that should not stand in a process list. The vault root is the first root pinned in the installed
`config.json` that still passes the M2 link/realpath check, never the cwd or the project; nothing configured is exit 3.
It runs the vault's `routing.route_cli route` (argv list, no shell, cwd = pinned root, 20 s timeout; `-I` ignores
PYTHONPATH, so the child puts the pinned packages dir on `sys.path` itself) and prints status, primary agent, verifier and
`execute_via`. Exit 0 ROUTED/PLANNED, 4 BLOCKED, 5 timeout or crash. The Agent hook calls the router through the same function
(`run_router`), with its own root and 5 s: the goal goes to the child on standard input and is never logged, and input and
output are nameless temporary files, so nothing stays on the disk. A
project-local `routing/route_cli.py` is never executed. `hook_enforce_route` counts this call as a router receipt, like
`python -m routing.route_cli route|dispatch`. The automatic in-hook router gate stays inside pinned vault roots only;
outside them nothing calls the router unless the advisor runs the wrapper. On timeout the wrapper kills the whole
process tree (Windows `taskkill /T /F`, POSIX process group) and prints each field as one control-character-free line.

<a id="4f-acceptance-receipts"></a>
### 4F. Acceptance receipts (`lib/check.py`) and the `check-runner` agent

`python -I <S>/lib/check.py run [--session <id>] --label <name> -- <command...>` runs the command (argv list, no shell),
keeps the exit code, duration, last 40 output lines and the sha256 of the command line in
`~/.claude/cache/cost-router/checks/<session-or-pid>-<epoch>.json`, and prints `check <label>: exit=<n> pass|fail
(<pytest or dotnet summary>)`. `check.py last [--label]` prints the newest receipt. The `check-runner` agent (Haiku;
Read, Grep, Glob, Bash; sidecar `roles/check-runner.json`, write none) runs one given check this way and quotes the
receipt line and the failing lines verbatim, never interpreting causes. When the Agent hook escalates a spawn one tier it
appends `after failed check <label> exit=<n>` if the session (matched by `--session`) has a failing receipt: informational
only. Receipts are forgeable by the main session and never grant authority or relax any gate. A `.cmd`/`.bat` target
is started by cmd.exe, which re-parses the command line: `check.py` refuses (exit 2) when any argument holds `& | < > ^ %`
a double quote or a newline. `--session` must match `[A-Za-z0-9_-]{1,64}` (exit 2 otherwise); a bare command name is
resolved on PATH without the cwd (Windows: a name found only in the cwd is refused, exit 2); `last` and the escalation note
never read a receipt file over 256 KB. Residual: the list is a denylist (a `!` for delayed expansion is not refused) and a shim that evaluates its own arguments stays the caller's risk; run untrusted shims through an `.exe`.
`--tier sonnet|opus` (any other value: exit 2) records the tier of the attempt whose work is checked; every receipt also
records the session's current prompt epoch (`prompt_epoch`, from the route state; null without one).

<a id="4g-fable-executor"></a>
### 4G. `fable-executor` (M11; shipped ENABLED per owner decision 2026-11-23, Opus decides)

`.claude/agents/fable-executor.md`: Fable 5.2 (`claude-fable-5-2`), tools exactly Read, Grep, Glob, Bash, Edit, Write
(Agent/Task, MCP, WebFetch/WebSearch, NotebookEdit denied), checked by its own exact validator
(`_valid_fable_executor_frontmatter`; the consultant validator is unchanged), pinned in `agents.pinned.json`, privileged
(an edited copy is backed up and replaced at install; a project file claiming the name blocks). Sidecar
`roles/fable-executor.json` has no triggers and `selectable: false`: text never selects it. Owner rule: Haiku/Sonnet
execute, Opus advises and reviews, Opus or Fable execute only after the cheaper tiers failed.
The Agent hook allows a `fable-executor` spawn only when ALL hold, else exit 2 naming the condition:
(a) `rules.fable_executor.enabled` is `true` in the INSTALLED `~/.claude/skills/cost-router/policy.json` whose sha256
equals the one install.py recorded in `pins.sha256.json` (never the project copy, an env var, prompt text or a user-scope
sidecar; `max_per_session` int 1..10); (b) the session model is Opus (payload/transcript/stored/env, never a settings
guess; not Fable); (c) the definition matches its pin and the validator, no project file claims the name, no explicit
non-Fable model; (d) this session and prompt epoch hold a FAILED receipt of the same check label from `--tier sonnet` and
from `--tier opus`, and the newest receipt of that label still fails, AND the Agent hook itself recorded a real allowed
spawn of a writing (not read-only, not reviewer) agent resolved to sonnet and one resolved to opus in that epoch
(`route-<sid>.spawns`, appended under the resume-counter lock; receipts alone never count); (e) fewer than `max_per_session` executor spawns this
session (counter `route-<sid>.fable_executor` under the same lock as the resume counter); (f) no critical risk (brief or
prompt route) and no live-operation stem (`rules.implementer_risk_floor.never_for_stems` plus the hook's
`EXECUTOR_LIVE_PATTERNS`: push, apply, drop, upload, ship, release, rollout, migrate, truncate, `rm -rf`, force-push;
deploy/rotate/publish match inside compounds such as autodeploy/redeploy), matched on the brief after
`specialists.normalize/fold` (NFKC, Cf/zero-width removed, cedilla ş/ţ -> ș/ț, diacritics folded, casefold, whitespace
collapsed); (g) no local_only specialist (dfir-analyst) recorded for the prompt or triggered by the WHOLE brief (same
normalization plus the `specialists.CONFUSABLES` look-alike fold, also used by (f)), and the installed registry is readable;
the prompt hook records the local_only scan on every path, `#direct` override, router error and short/slash/trivial
prompts included (a short prompt keeps its route but starts a new prompt epoch); (h)
`COST_ROUTER_OFF` bypasses none of it (without a prompt state, (d) fails); (i) heavy task only: the CURRENT owner
prompt's route state (hook_prompt_route, from the owner's own text, never the brief) has class implement, design or frontier
and is not a short follow-up, trivial or slash prompt (`followup` marker); explore/summarize/review/unrouted/#direct-short
are denied. When to spawn is the Opus main session's decision: never for easy tasks, only on a heavy task after a sonnet
and an opus attempt failed the same check ((d) is that proof); the Opus vault-reviewer pass afterwards stays mandatory. On allow, the context says an Opus
vault-reviewer pass on the executor's diff is mandatory before DONE. `CLAUDE_CODE_SUBAGENT_MODEL=fable` still denies every
spawn except the pinned consultant and the gated executor; any other Fable request keeps being rewritten to Opus.
Flag state: Opus decides; the flag is shipped ENABLED (`"enabled": true`, `max_per_session` 2) per the owner decision
of 2026-11-23 ("there is no owner switch; Opus decides when Fable is most needed; never for easy tasks; for a heavy
task with a lot to run Opus may choose Fable if neither Opus nor Sonnet can do it"). Gates (b)-(i) and the tool-level
guard below still apply to every spawn. To change it (no env switch): in a trusted checkout set `"enabled"` under
`rules.fable_executor` in `04_CONFIG/claude_model_routing.json`, commit, generate the next release pin for that commit
(`python .claude/skills/cost-router/lib/release_pin.py generate --repo . --commit <sha> --seq <n+1> --out <pin>`, commit the
pin), then re-run `python .claude/skills/cost-router/install.py --source-ref <sha> --release-pin <pin>` and
`install.py --verify --require-hooks` (exit 0, `policy_ok` true). Editing the installed `policy.json` by hand changes its
hash, disables the executor (gate (a) fails) and fails `--verify`. Disable: the same steps with `false`.
Threat residuals: receipts, route state, the spawn record `route-<sid>.spawns` and `pins.sha256.json` live in the user
cache and are writable by the same user, so a same-user process (or a hostile main session with Bash) can still forge the
ladder by editing these files; the spawn record only raises the cost of a forgery from one check.py call to editing JSON
by hand. The gate limits induced overspend; it does not stop a hostile Opus main session (E1). The stem and trigger lists
are denylists.

**Tool-level guard (M12, the real boundary).** The (f)/(g) brief checks are only an extra signal: a brief is
attacker-shaped text (look-alike letters, words split by markdown or newlines, other languages). `hook_enforce_route.py`
(`executor_guard`) decides on what an `agent_type` `fable-executor` actually RUNS, before COST_ROUTER_OFF,
COST_ROUTER_ENFORCE=0, `#direct` or shadowing are looked at (X7), and fails CLOSED on any internal error. Threat model
(the reviewer gets the same list): X1 git push/reset --hard/clean/branch -D/checkout -- ./restore/rebase/filter-branch/
tag -d/remote, aliases; X2 network clients and package install/publish, gh, docker; X3 deploy/publish/release CLIs; X4
recursive or out-of-worktree deletes and writes; X5 obfuscation (encoded commands, `-c`/`-e` wrappers, env-var indirection,
substitution, here-strings, continuation, look-alikes, zero-width, quote splitting); X6 Write/Edit/NotebookEdit outside the
worktree; X7 the kill switches. **Bash ALLOWLIST**: the command must be unchanged by NFKC + Cf removal + confusables fold,
ASCII, <= 2000 chars, ONE simple command under Git Bash quoting (no unquoted `; & | < > ( ) { } $ backtick ! @`, no `$`
or backtick even in double quotes, no newline, comment, line continuation, env assignment, program path or `~`), and one of:
`pytest`/`python -m pytest` (M12 review: never `--pastebin`, `-p <plugin>` (only `-p no:<name>`), or `-o`/
`--override-ini` touching addopts or plugins, abbreviations included; `o` or `p` bundled after other short flags such as `-qo addopts=...` or `-xp evil` is denied, the scan stops at value options `-k -m -r -W`); `python|python3|py [-3] [-I -B -u -E -s -S -O -q, -X utf8|dev] <script inside the worktree>`;
`node [--test] <script inside the worktree>`; `dotnet build|test --no-restore` (`dotnet restore` and an implicit
restore are denied; options only from the allowlist `--no-restore --no-build --nologo -c|--configuration <name> -f|--framework <tfm> -v|--verbosity <level> --filter <expr> --logger console|trx`, so every MSBuild switch `-p:`/`/p:`/ `-property:`, `-t:`/`-target:`, `-restore`, `--interactive`, `--source`, `--output` and `@file` is denied; at most one project/solution argument, resolved from cwd and refused outside the worktree, junctions included); `npm|pnpm|yarn test | run test|build|lint [-- args]`;
`git [--no-pager] [-C <dir in the worktree>] status|diff|log|show|blame|rev-parse|ls-files|add|commit` (never `--amend`,
`--output`, `--ext-diff`, `--textconv`, `--exec`, `--upload-pack`, `--receive-pack`, `--config[-env]`, `--force*`,
`--hard`, `--delete`, `--mirror`, `-c`, `--git-dir`, nor any abbreviation of them of 2+ characters such as `--am`), `git switch -c|checkout -b <new branch>`, `git stash list`,
`git branch` listing; read-only `ls dir cat type Get-Content Select-String rg grep find head tail wc pwd` (no `find
-exec/-delete/-fprint`, no `rg --pre`). Every path-like argument of an executing command (`--basetemp`, `--rootdir`, node
ids, `-o`) must resolve inside the worktree, and for pytest/python so must every bare word naming an existing entry
(a junction `tests` -> elsewhere is refused); unquoted globs are refused there. Anything else is denied naming the rule.
**Writes**: the realpath of the target must be inside `git rev-parse --show-toplevel` of the session cwd (else no write
at all), lexically too, not in `.git` (also `.GIT`, `.git.`), not through a symlink/junction/reparse point, not a hard
link, not in a nested repository, not in `~/.claude`, no UNC/device/drive-relative path, no `:` stream, and never
agent or repository configuration (case-insensitive, after realpath, at any depth): `.claude/**`, `.agents/**`,
`CLAUDE.md`, `CLAUDE.local.md`, `AGENTS.md`, `GEMINI.md`, `.mcp.json`, `.gitattributes`, `.gitmodules`, `.gitconfig`, `.pre-commit-config.yaml`, `.gemini/**`, `.codex/**`, `.vscode/**`, `.husky/**`, `.idea/**`, `.devcontainer/**`, and `<root>/.github/workflows/**` (`.editorconfig` stays writable). **Install chain (finding 1)**: `install.py` refuses (exit 2, nothing changed) unless
every file it copies matches the sha256 in the release pin (`--release-pin`, else the source tree's
`release_pin.json`; no pin = refused). F3 residual: the source tree's own `release_pin.json` is unsigned and trusted; the pin protects against an Edit/Write tamper of the release files, not against finding-1 code (a script or test the executor wrote and ran) that rewrites both the files and the pin; install from a ref the Opus reviewer checked (`--source-ref <sha> --release-pin <pin>` from that commit). Residuals: the
CONTENTS of an allowed worktree script, test/conftest file, package.json script, project file, or a tracked hooks dir that
the repo's own `core.hooksPath` already points to are not inspected (the executor may write them, then run them through
an allowed command); F6: reads outside the worktree stay allowed and, under the accepted finding 1, code the executor writes and runs can reach the network, so the exfiltration risk is the same as for vault-worker (the guard blocks network CLIs, not the network itself); a same-user process outside Claude Code is out of scope. Finding-1 residual (accepted with the flag on): an executor can run code it writes inside the
worktree (a test, conftest or script, then `pytest`/`python`), the same as vault-worker; the guard bounds where it writes
and what it calls, not what that code does.


<a id="token-lean-defaults"></a>
## Token-lean defaults (phase 3) and their env switches
- Read/Grep/Glob are never denied by the enforce hook (a deny costs a retry request that re-reads the prefix); the delegate reason is delivered once as context. Edit/Write/NotebookEdit/non-exempt Bash are still denied. `COST_ROUTER_DENY_READS=1` restores the deny.
- The route line prints only when (class, model, subagent) changes, on risk >= high, or with `COST_ROUTER_VERBOSE_ROUTE=1` (long form, always). State is written every prompt either way.
- The repo map is injected on `startup` only (`COST_ROUTER_REPO_MAP=always`: also clear/compact); compact gets a one-line state. Cap 1500 chars (`COST_ROUTER_REPO_MAP_MAX_CHARS`).
- The Agent hook emits no allow-path context (only the denial reason, or `COST_ROUTER_VERBOSE_ROUTE=1`); read-only agent types (strict allowlist: a project `.claude/agents/<type>.md` whose frontmatter `tools` are all in Read, Grep, Glob, LS, WebFetch, WebSearch or vault-memory read MCP tools; the built-in Explore without such a file, or the project Explore with Bash, is NOT read-only) are clamped to the explore class (haiku, cap one tier above) on non-risky, non-review/design briefs only (review/verify/design or risk >= high keep the old floor); `COST_ROUTER_READONLY_FLOOR=1` restores the old floor. The subagent `prompt` is never modified.
- `COST_ROUTER_OFF=1` makes every hook inert (the Fable guard of the Agent hook excepted). Evidence: the phase-3 benchmark dir under `07_EVALUATION/reports/` (to be produced).
- **Cache note** (what it says and why: references/context.md): given once to each subagent, with its first shell call
  that may take more than two minutes (`timeout`, else `BASH_DEFAULT_TIMEOUT_MS`). The call itself is neither changed nor
  refused. No note for a call sent to the background, with `COST_ROUTER_ENFORCE=0`, with
  `CLAUDE_CODE_DISABLE_BACKGROUND_TASKS=1` (a long command would be stopped, not moved), or where an environment variable
  gives subagents a cache of one hour, or none. The setting `subagentPromptCacheTtl` is not seen; an owner who wants the
  hour sets `CLAUDE_CODE_SUBAGENT_PROMPT_CACHE_TTL=1h` instead.
- **Workflow note**: a Workflow script that names no `agentType` gets one more sentence with the list of roles, because
  such an agent carries every tool and skill of the session. It needs a settings matcher that sends Workflow calls to
  the Agent hook; `install.py` registers that hook for `Agent|Task` only.
- **Native gate** (optional): `install.py --build-native` compiles a program that answers the calls on which the enforce
  hook would stay silent. Every denial and every note still comes from Python. Details: `native/README.md`.
