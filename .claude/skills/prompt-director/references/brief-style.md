# Brief style: plain steps in English briefs

Scope: the procedural parts of English briefs (numbered steps, acceptance checks, hand-over
instructions). One reader goal: the receiver does the right thing on the first read.
Status: optional guidance. The A/B test in evals/brief_style_ab/results.md did not meet the rule for a default.

## Rules for step text
1. One action per step. Two actions means two steps.
2. Start with the verb, in the imperative: "Run", "Open", "Write", "Stop".
3. Put the condition first: "If the test fails, fix the code, then run it again."
4. One name per artefact. Pick `config.json` once and never call it "the file", "the settings" or "it" later.
5. Name the referent. Write "the output of step 3", not "that" or "the result".
6. Keep a step sentence to 20 words or fewer. A reason clause after "because" or "so that" does not count.
7. Give a number, path or command instead of a vague word: not "soon", "some", "properly", "etc.", "as needed".
8. Put the acceptance check in its own line: the command and the exact expected output.

## What not to apply
- Reason clauses: keep them long enough to be clear. They tell the receiver why, and a good reason prevents wrong guesses.
- Quotes, code, paths, commands and error text: copy them exactly, never reword them.
- Romanian replies to the owner: this guide covers English briefs only.
- Frontmatter descriptions, trigger phrases and the META-PROMPT rules: leave their wording as is.
- Do not ban words or force active voice everywhere. Clear beats short.

## Before and after

Before:
> You should probably go through the logs and then clean up whatever is old, making sure that it
> still works afterwards, and tell me the result when it's done.

After:
1. Run `ls logs/` and list every file older than 7 days.
2. Delete only those files.
3. Run `python check.py`. Expected output: `OK`.
4. If the output is not `OK`, stop and report the full output.
5. Reply with the number of deleted files.

Before:
> The function needs to handle the edge cases properly and it should return something sensible
> for the input, and the tests for it should pass.

After:
1. Edit `parse.py`. Make `parse_age(text)` return an integer.
2. If `text` is empty or not a number, return `None`.
3. Run `python -m pytest test_parse.py`. Expected: 0 failures.
