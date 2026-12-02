# todo-claude-cost-router-follow-main
STATUS: IN_PROGRESS        UPDATED: 2026-12-02
TASK: cost-router self-update follows main (A) and syncs the other installed skills from main (B); owner decision 2026-12-02.
BRANCH / PR: claude/cost-router-follow-main / see PR      BASE: origin/main 460bf54e3
SPEC: .claude/skills/cost-router/hook_self_update.py (docstring = trust model), lib/skill_sync.py, lib/release_pin.py
DONE:
- A: hook probes main (fixed REPO_URL, history only), reads release_pin.json at the tip, accepts only seq > installed and
  commit = tip or ancestor (merge-base, no lazy fetch), then the existing verified path; refused -> installed pin.
- install.py: new --expect-installed (the OLD release the installer must still find when advancing).
- B: lib/skill_sync.py (scope, baseline manifest, backups, conflicts, traversal/symlink/size guards, log).
- Tests: 20_TESTS/test_cost_router_follow_main.py (16 tests, offline local repos).
- REPO_URL updated to https://github.com/userist123/AI_Memory_Vault.git; docs: SKILL.md, references/enforcement.md.
NEXT (in order):
1. Owner reviews PR; CI (boundaries + enforce) must be green; independent vault-reviewer pass (security-sensitive).
2. After merge, each opted-in machine picks up seq+1 automatically only once it already runs a follow-capable hook:
   run `install.py` once from the merged checkout on the owner's PC.
BLOCKERS / OWNER QUESTIONS:
- none. Residual accepted: whoever can merge to protected main controls updates and the synced skills (no per-file pin for B).
KEY FILES:
- .claude/skills/cost-router/{hook_self_update.py,install.py,release_pin.json,lib/skill_sync.py}
- 20_TESTS/test_cost_router_follow_main.py
VERIFICATION SO FAR: pytest 20_TESTS -k cost_router: 1573 passed + 1 fixed (pinned_update tree:0 filter assertion); follow_main+pinned_update 75 passed; CI not awaited.
