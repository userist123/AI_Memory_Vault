from __future__ import annotations

import argparse,json,os,signal,sys
from pathlib import Path

from .agent_router import AgentRouter, RoutingError
from .models import PrivacyMode,QualityTier,RiskLevel,TaskRequest
from .registry import RegistryError, RouteRegistry, Unavailable, client_name, runtime_available

ROOT=Path(__file__).resolve().parents[3]
REGISTRY=ROOT/"04_CONFIG"/"agent_router.json"

def _dispatcher():
    """Only `dispatch` and `verify` need it, and it brings an HTTP client: hooks run `route` for every agent."""
    from . import dispatcher
    return dispatcher

def in_claude_code() -> bool:
    """Claude Code sets CLAUDECODE=1 in the environment of the commands it runs."""
    return os.environ.get("CLAUDECODE","").strip()=="1"

def _runtime_available(rt) -> bool|Unavailable:
    """What the dispatcher could start from here (registry.runtime_available); a claude_subagent runtime
    (vault-worker, vault-reviewer, Explore) when the router runs inside a Claude Code session."""
    return runtime_available(rt,in_claude_code())

def _availability(reg, host: str|None=None) -> dict[str,bool|Unavailable]:
    """`host` is the client that asks: it is running, and inside Claude Code its subagents exist."""
    return {rid: rid==host or (rt.transport=="claude_subagent" and host=="claude_code") or _runtime_available(rt)
            for rid,rt in reg.runtimes.items()}

def _add_goal(x):
    g=x.add_mutually_exclusive_group(required=True)
    g.add_argument("--goal"); g.add_argument("--goal-stdin",action="store_true",help="read the goal from standard input (UTF-8)")

_USAGE_EXIT=64  # argparse would exit with 2, which here means "the work is done, check it"
_ADVISE_CODES=f"""exit code: 0 an answer, 1 BLOCKED or no answer (`reason` says why), {_USAGE_EXIT} wrong usage"""
_ROUTE_CODES=f"""exit code of `route`: 0 a route exists (ROUTED or PLANNED), 1 BLOCKED, {_USAGE_EXIT} wrong usage"""
_DISPATCH_CODES=_ROUTE_CODES+"""
exit code of `dispatch --execute`:
  0  the program answered; when `status_line` says that nothing was written, a change in the answer is only a proposal
  1  nothing was done, or it failed; `status` and `error` say why
  2  as 0, and the answer waits for the independent check: run `verify`, do not dispatch it again
  3  a hand-off that a person pastes into a chat app"""
_VERIFY_CODES=f"""exit code: 0 PASS, 1 FAIL, 2 no verdict (unknown task, another goal, unfinished work, verifier not
available), {_USAGE_EXIT} wrong usage"""

class _Parser(argparse.ArgumentParser):
    def error(self, message):
        self.print_usage(sys.stderr); self.exit(_USAGE_EXIT,f"{self.prog}: error: {message}\n")

def build_parser():
    p=_Parser(prog="python -m routing.route_cli")
    sub=p.add_subparsers(dest="cmd",required=True)
    q=sub.add_parser("probe"); q.add_argument("--runtime",action="append")
    q.add_argument("--json",action="store_true")
    plain=argparse.RawDescriptionHelpFormatter
    # the options are a part of those of `route`: hooks tell a call that computes something from one that fails
    w=sub.add_parser("advise",help="the answer of the MCP tool vault_route: skill, tier, model, reviewer; starts nothing",
                     epilog=_ADVISE_CODES,formatter_class=plain)
    _add_goal(w); w.add_argument("--local-only",action="store_true",help="private work: no cloud model, no cloud agent")
    w.add_argument("--client","--host",dest="host",metavar="NAME",help="the program that asks: claude_code, codex, gemini, antigravity")
    for name,codes in (("route",_ROUTE_CODES),("dispatch",_DISPATCH_CODES)):
        x=sub.add_parser(name,epilog=codes,formatter_class=plain)
        _add_goal(x); x.add_argument("--capability",action="append",default=[])
        x.add_argument("--runtime"); x.add_argument("--agent"); x.add_argument("--risk",choices=["low","medium","high","critical"],default="medium")
        x.add_argument("--subagent",help="judge this Claude Code subagent type (vault-worker, vault-reviewer, Explore)")
        x.add_argument("--client","--host",dest="host",metavar="NAME",help="the runtime that asks, e.g. claude_code or codex")
        x.add_argument("--min-quality",choices=["light","standard","heavy","frontier"],default=None)
        x.add_argument("--local-only",action="store_true"); x.add_argument("--research",action="store_true")
        x.add_argument("--code-exec",action="store_true"); x.add_argument("--visual",action="store_true")
        x.add_argument("--write",action="store_true"); x.add_argument("--tool-use",action="store_true")
        x.add_argument("--verify",action="store_true"); x.add_argument("--source-agent",default="router_cli")
        x.add_argument("--accept",action="append",default=[]); x.add_argument("--execute",action="store_true")
    v=sub.add_parser("verify",help="let the route's verifier judge a finished dispatch; attests nothing",epilog=_VERIFY_CODES,formatter_class=plain)
    v.add_argument("--task",required=True); _add_goal(v); v.add_argument("--accept",action="append",default=[])
    return p

_EXIT_BY_DISPATCH={"completed":0,"pending-verification":2,"input-required":3}

def _interrupt(*_):
    raise KeyboardInterrupt

def main():
    # the output is UTF-8 on every system: a redirected Windows console would refuse Romanian letters
    try: sys.stdout.reconfigure(encoding="utf-8",errors="replace")
    except (AttributeError, ValueError): pass
    try: code=_main()
    except (RegistryError, RoutingError, _dispatcher().DispatchError) as exc:
        print(json.dumps({"status":"BLOCKED","rejected":[f"{type(exc).__name__}: {exc}"],"warnings":[]},ensure_ascii=False,indent=2))
        code=2 if sys.argv[1:2]==["verify"] else 1  # 1 is the verdict FAIL there
    except KeyboardInterrupt:
        print("interrupted",file=sys.stderr); code=130
    if code: raise SystemExit(code)

def _typed(arg:str)->str:
    """An argument as the UTF-8 it was typed in: under LC_ALL=C Python hands over broken letters, and with them
    a Romanian order such as "Șterge baza de date" would lose its risk."""
    try: return os.fsencode(arg).decode("utf-8")
    except UnicodeError: return arg.encode("utf-8",errors="replace").decode("utf-8")

def _goal(a)->str:
    return sys.stdin.buffer.read().decode("utf-8",errors="replace") if a.goal_stdin else _typed(a.goal)

def _requested_runtime(reg, a)->str|None:
    if not a.subagent: return a.runtime
    if a.runtime: raise RoutingError("--runtime and --subagent exclude each other")
    # an unknown type stays an unknown runtime name, so the answer lists the valid ones
    return next((rid for rid,rt in reg.runtimes.items() if rt.subagent_type==a.subagent),f"subagent.{a.subagent}")

def _main()->int:
    a=build_parser().parse_args()
    if a.cmd=="advise":
        from .unified_route import render_line, unified_route  # the other commands do without it
        host=a.host or ("claude_code" if in_claude_code() else "unknown")
        answer=unified_route(_goal(a),runtime=host,local_only=a.local_only)
        print(json.dumps({**answer,"line":render_line(answer)},ensure_ascii=False,indent=2))
        return 0 if answer["status"]=="ok" else 1
    reg=RouteRegistry.from_file(REGISTRY)
    if a.cmd=="probe":
        ids=a.runtime or list(reg.runtimes)
        unknown=[r for r in ids if r not in reg.runtimes]
        if unknown: raise RoutingError(f"unknown runtime {', '.join(unknown)}; valid: {', '.join(reg.runtimes)}")
        print(json.dumps({r:bool(_runtime_available(reg.runtimes[r])) for r in ids},indent=2))
        return 0
    goal=_goal(a)
    if a.cmd=="verify":
        signal.signal(signal.SIGTERM,_interrupt)
        answer=_dispatcher().AgentDispatcher(reg).verify(a.task,goal,_availability(reg),tuple(a.accept))
        print(json.dumps(answer,ensure_ascii=False,indent=2))
        return {"PASS":0,"FAIL":1}.get(answer["verdict"],2)
    req=TaskRequest(goal=goal,capabilities=tuple(a.capability),risk=RiskLevel[a.risk.upper()],
        min_quality=QualityTier[a.min_quality.upper()] if a.min_quality else None,privacy=PrivacyMode.LOCAL_ONLY if a.local_only else PrivacyMode.STANDARD,
        requested_runtime=_requested_runtime(reg,a),requested_agent=a.agent,external_research_required=a.research,
        code_execution_required=a.code_exec,visual_debug_required=a.visual,write_required=a.write,
        tool_use_required=a.tool_use,require_independent_verifier=a.verify)
    if a.host: a.host=client_name(a.host)
    if a.host and a.host not in reg.runtimes: raise RoutingError(f"unknown host {a.host}; valid: {', '.join(reg.runtimes)}")
    decision=AgentRouter(reg).route(req,_availability(reg,a.host))
    print(json.dumps(decision.to_dict(),ensure_ascii=False,indent=2))
    if a.cmd=="dispatch" and a.execute:
        by_hand=decision.status.value=="PLANNED" and decision.primary.transport=="manual"
        if decision.status.value!="ROUTED" and not by_hand:
            raise SystemExit("route is not ROUTED; dispatch refused: "+"; ".join(decision.reasons()))
        if decision.execution_contract.get("execute_via")=="claude_code_agent_tool":
            raise SystemExit(f"route targets the Claude Code subagent {decision.execution_contract.get('subagent_type')}:"
                             " spawn it with the Agent tool from the host session; dispatch refused")
        signal.signal(signal.SIGTERM,_interrupt)  # stop the program we started before we go
        dispatcher=_dispatcher().AgentDispatcher(reg)
        packet=dispatcher.make_packet(decision,goal,a.source_agent,tuple(a.accept))
        result=dispatcher.dispatch(decision,packet)
        note=packet.metadata.get("proposal") if result.final_message else None
        print(json.dumps({**({"status_line":note} if note else {}),**result.__dict__},ensure_ascii=False,indent=2))
        return _EXIT_BY_DISPATCH.get(result.status.value,1)
    return 1 if decision.status.value=="BLOCKED" else 0

if __name__=="__main__":
    main()
