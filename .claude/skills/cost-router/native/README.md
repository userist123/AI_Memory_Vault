# Native gate (optional)

`hook_enforce_route.py` runs before every file, search and shell call. Most of those calls need no decision, yet each
one pays for a Python start. `gate.rs` answers exactly these calls and passes every other one to the hook. Among them
are a long shell command of a subagent that has had its note about the prompt cache, an edit by an agent that has had the
four questions or carries them in its role, and a chain, a pipe or a script with the word `route` in it: only a single
plain command can be a call of the Vault router.

    python .claude/skills/cost-router/install.py --build-native

builds it on this machine, in the installed copy, with the local `rustc`. The installed launcher then starts it before
the hook. `install.py --doctor` and `--verify` say whether it is ready; an update rebuilds it when the hook or `gate.rs`
changed, or when it no longer starts.

- The rules stay in Python. The program exits 0 with no output only when it is certain that the hook would do the same
  without touching its state (`needs_no_decision()`, mirrored in `is_quiet`). Otherwise, and whenever it is not sure, it
  starts `python3 -I <hook>`, then `python`, with the bytes it received, and passes on output and exit code.
- When the program cannot start, Python answers. The launcher knows this from the exit codes 1 (a system library is too
  old), 126 and 127; if the hook itself ends with one of these, the program says 3, which means the same to Claude Code.
- When the program crashes, the call is refused, because a second answer could allow what the first one was about to
  refuse. Delete `native/bin`, and Python answers again.
- It is bound to one hook. The SHA-256 of the hook file is compiled in (`COST_ROUTER_HOOK_SHA256`); with any other hook,
  or when built without that value, it never answers alone.
- Nothing compiled is committed or downloaded. Without the program everything works as before, only slower.

## Build by hand

One file, standard library only, no Cargo:

    COST_ROUTER_HOOK_SHA256=<sha256 of hook_enforce_route.py> rustc --edition 2021 -O -o gate gate.rs
    ./gate --check <path of hook_enforce_route.py>     # prints "ready"

## Changing the rules

`test_cost_router_native_gate.py` fails when the mirrored Python code changes. Compare it with `is_quiet`, which may be
stricter than the hook but never more generous, then update the `Mirrors:` line. The same file compares both on
thousands of calls. Its `REMOVALS` table drops or widens the conditions one at a time and requires that a case notices;
a new condition in `is_quiet` needs a new row there, nothing adds it by itself.
