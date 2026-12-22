from __future__ import annotations

import argparse,json,os,signal,sys
from pathlib import Path

from .agent_router import AgentRouter, RoutingError
from .dispatcher import AgentDispatcher, DispatchError
from .models import PrivacyMode,QualityTier,RiskLevel,TaskRequest
from .registry import RegistryError, RouteRegistry, runtime_available

ROOT=Path(__file__).resolve().parents[3]
REGISTRY=ROOT/"04_CONFIG"/"agent_router.json"

def in_claude_code() -> bool:
    """Claude Code sets CLAUDECODE=1 in the environment of the commands it runs."""
    return os.environ.get("CLAUDECODE","").strip()=="1"

def _runtime_available(rt) -> bool:
    """What the dispatcher could start from here (registry.runtime_available); a claude_subagent runtime
    (vault-worker, vault-reviewer, Explore) when the router runs inside a Claude Code session."""
    return runtime_available(rt,in_claude_code())

def _availability(reg, host: str|None=None) -> dict[str,bool]:
    """`host` is the client that asks: it is running, and inside Claude Code its subagents exist."""
    return {rid: rid==host or (rt.transport=="claude_subagent" and host=="claude_code") or _runtime_available(rt)
            for rid,rt in reg.runtimes.items()}

def _add_goal(x):
    g=x.add_mutually_exclusive_group(required=True)
    g.add_argument("--goal"); g.add_argument("--goal-stdin",action="store_true",help="read the goal from standard input (UTF-8)")

def build_parser():
    p=argparse.ArgumentParser(prog="python -m routing.route_cli")
    sub=p.add_subparsers(dest="cmd",required=True)
    q=sub.add_parser("probe"); q.add_argument("--runtime",action="append")
    q.add_argument("--json",action="store_true")
    for name in ("route","dispatch"):
        x=sub.add_parser(name)
        _add_goal(x); x.add_argument("--capability",action="append",default=[])
        x.add_argument("--runtime"); x.add_argument("--agent"); x.add_argument("--risk",choices=["low","medium","high","critical"],default="medium")
        x.add_argument("--subagent",help="judge this Claude Code subagent type (vault-worker, vault-reviewer, Explore)")
        x.add_argument("--host",help="the runtime that asks, e.g. claude_code or codex")
        x.add_argument("--min-quality",choices=["light","standard","heavy","frontier"],default=None)
        x.add_argument("--local-only",action="store_true"); x.add_argument("--research",action="store_true")
        x.add_argument("--code-exec",action="store_true"); x.add_argument("--visual",action="store_true")
        x.add_argument("--write",action="store_true"); x.add_argument("--tool-use",action="store_true")
        x.add_argument("--verify",action="store_true"); x.add_argument("--source-agent",default="router_cli")
        x.add_argument("--accept",action="append",default=[]); x.add_argument("--execute",action="store_true")
    v=sub.add_parser("verify",help="let the route's verifier judge a finished dispatch; attests nothing")
    v.add_argument("--task",required=True); _add_goal(v); v.add_argument("--accept",action="append",default=[])
    return p

# Exit code reflects the outcome: 0 completed, 2 awaiting independent verification, 3 a hand-off that a person
# must paste into a chat app, 1 anything else.
_EXIT_BY_DISPATCH={"completed":0,"pending-verification":2,"input-required":3}

def _interrupt(*_):
    raise KeyboardInterrupt

def main():
    # the output is UTF-8 on every system: a redirected Windows console would refuse Romanian letters
    try: sys.stdout.reconfigure(encoding="utf-8",errors="replace")
    except (AttributeError, ValueError): pass
    try: code=_main()
    except (RegistryError, RoutingError, DispatchError) as exc:
        print(json.dumps({"status":"BLOCKED","rejected":[f"{type(exc).__name__}: {exc}"],"warnings":[]},ensure_ascii=False,indent=2))
        code=1
    except KeyboardInterrupt:
        print("interrupted",file=sys.stderr); code=130
    if code: raise SystemExit(code)

def _goal(a)->str:
    raw=sys.stdin.buffer.read().decode("utf-8",errors="replace") if a.goal_stdin else a.goal
    return raw.encode("utf-8",errors="replace").decode("utf-8")

def _requested_runtime(reg, a)->str|None:
    if not a.subagent: return a.runtime
    if a.runtime: raise RoutingError("--runtime and --subagent exclude each other")
    # an unknown type stays an unknown runtime name, so the answer lists the valid ones
    return next((rid for rid,rt in reg.runtimes.items() if rt.subagent_type==a.subagent),f"subagent.{a.subagent}")

def _main()->int:
    a=build_parser().parse_args()
    reg=RouteRegistry.from_file(REGISTRY)
    if a.cmd=="probe":
        ids=a.runtime or list(reg.runtimes)
        unknown=[r for r in ids if r not in reg.runtimes]
        if unknown: raise RoutingError(f"unknown runtime {', '.join(unknown)}; valid: {', '.join(reg.runtimes)}")
        print(json.dumps({r:_runtime_available(reg.runtimes[r]) for r in ids},indent=2))
        return 0
    goal=_goal(a)
    if a.cmd=="verify":
        signal.signal(signal.SIGTERM,_interrupt)
        answer=AgentDispatcher(reg).verify(a.task,goal,_availability(reg),tuple(a.accept))
        print(json.dumps(answer,ensure_ascii=False,indent=2))
        return {"PASS":0,"FAIL":1}.get(answer["verdict"],2)
    req=TaskRequest(goal=goal,capabilities=tuple(a.capability),risk=RiskLevel[a.risk.upper()],
        min_quality=QualityTier[a.min_quality.upper()] if a.min_quality else None,privacy=PrivacyMode.LOCAL_ONLY if a.local_only else PrivacyMode.STANDARD,
        requested_runtime=_requested_runtime(reg,a),requested_agent=a.agent,external_research_required=a.research,
        code_execution_required=a.code_exec,visual_debug_required=a.visual,write_required=a.write,
        tool_use_required=a.tool_use,require_independent_verifier=a.verify)
    if a.host and a.host not in reg.runtimes: raise RoutingError(f"unknown host {a.host}; valid: {', '.join(reg.runtimes)}")
    decision=AgentRouter(reg).route(req,_availability(reg,a.host))
    print(json.dumps(decision.to_dict(),ensure_ascii=False,indent=2))
    if a.cmd=="dispatch" and a.execute:
        by_hand=decision.status.value=="PLANNED" and decision.primary.transport=="manual"
        if decision.status.value!="ROUTED" and not by_hand:
            raise SystemExit("route is not ROUTED; dispatch refused")
        if decision.execution_contract.get("execute_via")=="claude_code_agent_tool":
            raise SystemExit(f"route targets the Claude Code subagent {decision.execution_contract.get('subagent_type')}:"
                             " spawn it with the Agent tool from the host session; dispatch refused")
        signal.signal(signal.SIGTERM,_interrupt)  # stop the program we started before we go
        dispatcher=AgentDispatcher(reg)
        packet=dispatcher.make_packet(decision,goal,a.source_agent,tuple(a.accept))
        result=dispatcher.dispatch(decision,packet)
        print(json.dumps(result.__dict__,ensure_ascii=False,indent=2))
        return _EXIT_BY_DISPATCH.get(result.status.value,1)
    return 1 if decision.status.value=="BLOCKED" else 0

if __name__=="__main__":
    main()
