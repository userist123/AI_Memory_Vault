"""PreToolUse hook for mcp__clips-kitty__queue_video.

Denies the call when `publish_when_done` is truthy: that flag makes the engine publish EVERY clip of the
video when the job ends (jobs.py _run_follow_up), with no pick, no caption check and no plan, and it is not
covered by the deny rules on the execute tools. Publishing goes only through the plan flow in SKILL.md
section 6. Stdlib only. Fails closed: this hook is registered only for queue_video, so unreadable input or
any internal error denies the call instead of letting it through.
"""
import json
import sys


def decide(data) -> dict | None:
    if not isinstance(data, dict):
        return None
    args = data.get("tool_input")
    if not isinstance(args, dict):
        return _deny("clips-kitty publish guard could not read the tool arguments; denied to stay safe.")
    flag = args.get("publish_when_done")
    if _is_off(flag):
        return None
    return _deny(
        "publish_when_done is blocked: it would publish every clip automatically. Queue without it; "
        "publishing goes through the plan flow (clips-kitty SKILL.md section 6) after the owner picks clips."
    )


def _is_off(flag) -> bool:
    if flag is None or flag is False:
        return True
    if isinstance(flag, (int, float)) and not isinstance(flag, bool):
        return flag == 0
    if isinstance(flag, str):
        return flag.strip().lower() in ("", "false", "0", "no", "none", "null", "[]")
    if isinstance(flag, (list, tuple, dict)):
        return len(flag) == 0
    return False


def _deny(reason: str) -> dict:
    return {
        "hookSpecificOutput": {
            "hookEventName": "PreToolUse",
            "permissionDecision": "deny",
            "permissionDecisionReason": reason,
        }
    }


def main():
    try:
        data = json.loads(sys.stdin.buffer.read().decode("utf-8-sig", errors="replace"))
        out = decide(data)
        if out is None and not isinstance(data, dict):
            out = _deny("clips-kitty publish guard could not read the tool call; denied to stay safe.")
    except Exception:
        out = _deny("clips-kitty publish guard failed to check the tool call; denied to stay safe.")
    if out:
        sys.stdout.reconfigure(encoding="utf-8")
        print(json.dumps(out, ensure_ascii=False))


if __name__ == "__main__":
    main()
