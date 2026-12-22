# Native gate (optional)

`hook_enforce_route.py` runs before every file, search and shell call. Most of those calls need no decision, yet each
one pays for a Python start. `gate.rs` answers exactly these calls and passes every other one to the hook.

**Not connected yet:** `install.py` neither builds nor checks this program and no launcher starts it. Every call still goes
to the Python hook; only the tests use the program.

- The rules stay in Python. The program exits 0 with no output only when it is certain that the hook would do the same
  without touching its state (`needs_no_decision()`, mirrored in `is_quiet`). Otherwise, and whenever it is not sure, it
  starts `python3 -I <hook>`, then `python`, with the bytes it received, and passes on output and exit code.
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
