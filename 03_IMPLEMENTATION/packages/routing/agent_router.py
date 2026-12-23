from __future__ import annotations

import dataclasses, functools, hashlib, re, uuid
from typing import Any

from .claude_model_router import ClaudeModelPolicy, detect_risk, route as classify_route
from .models import *
from .privacy_signals import asks_for_local_only, fold
from .registry import RouteRegistry, RegistryError, TaskClassRule, Unavailable

class RoutingError(ValueError): pass

# Work that is a judgement: with high or critical risk only a heavy runtime may take it.
JUDGEMENT_CLASSES=("review","design","frontier")
LOOK_UP_CLASSES=("explore","summarize")
_TIER_BY_RANK={1:QualityTier.LIGHT,2:QualityTier.STANDARD}  # policy tier_rank of the light and the standard model
_REQUIREMENT_LABEL={"writable":"write"}


@functools.lru_cache(maxsize=1)
def _default_policy() -> ClaudeModelPolicy:
    return ClaudeModelPolicy.from_file()


def _phrases(words: tuple[str,...]) -> re.Pattern[str]|None:
    """One pattern for a list of words and phrases, matched on whole words of folded text. Digits and `_`
    end a word (`delete_user`, `secret2`); the words of a phrase may be joined by a space, `-` or `_`.
    A `*` in a listed word stands for any letters: `deploy*` is also "deployeaza" and "deploymentul"."""
    folded=sorted({fold(w) for w in words if w.strip()},key=len,reverse=True)
    if not folded: return None
    body="|".join(r"[\s_-]+".join(re.escape(part).replace(r"\*",r"[^\W\d_]*") for part in w.split(" ")) for w in folded)
    return re.compile(rf"(?<![^\W\d_])(?:{body})(?![^\W\d_])")


# "Search the web app for the old logo" searches the project, not the web; "the web pages of the ministry" are not one.
_WEB_PART=re.compile(r"\bweb/|\bweb[\s_-]+(?:apps?|application|client|folder|director\w+|code|project|server|frontend|ui|module|package"
                     r"|repo\w*|version|interface|components?|templates?|routes?|views?|bundle|part)\b")
_HUMP="\ue000"  # stands where a camelCase name is taken apart: it is no letter, and fold() keeps it

def _readings(goal: str, harmless: re.Pattern[str]|None=None) -> tuple[str,...]:
    """The folded text, and once more with camelCase names taken apart (`deleteUser`). The words of `harmless`
    are taken out first and nothing else is, so they cannot cover for a word beside them."""
    text=fold(re.sub(r"(?<=[a-z0-9])(?=[A-Z])",_HUMP,goal))
    if harmless: text=harmless.sub(".",text)
    return tuple(dict.fromkeys((text.replace(_HUMP,""),text.replace(_HUMP," "))))


@dataclasses.dataclass(frozen=True)
class TaskProfile:
    """What the goal was read as, together with what the caller stated. Only ever stricter than the caller."""
    task_class:str
    rule:TaskClassRule|None
    stated:frozenset[str]            # capabilities the caller asked for: every one must be covered
    recognised:frozenset[str]        # capabilities read from the text: they describe and rank
    risk:RiskLevel
    privacy:PrivacyMode
    min_quality:QualityTier
    requires:frozenset[str]          # properties the runtime itself must have
    write:bool
    security:bool
    model_floor:QualityTier          # what the shared classifier asks of the model at this risk
    warnings:tuple[str,...]=()

    @property
    def local(self)->bool: return self.privacy is not PrivacyMode.STANDARD
    @property
    def capabilities(self)->frozenset[str]: return self.stated|self.recognised


class AgentRouter:
    def __init__(self, registry: RouteRegistry, feedback_store=None, policy: ClaudeModelPolicy|None=None):
        self.registry=registry
        self.feedback_store=feedback_store
        self._policy=policy
        self._capability_signals={cap:_phrases(words) for cap,words in registry.signals.capabilities.items()}
        self._risk_signals={RiskLevel[level.upper()]:_phrases(words) for level,words in registry.signals.risk_keywords.items()}
        self._risk_exceptions=_phrases(registry.signals.risk_exceptions)
        self._weaknesses=_phrases(registry.signals.weaknesses)

    @staticmethod
    def _fingerprint(text:str)->str:
        return hashlib.sha256(text.encode("utf-8")).hexdigest()

    def _classify(self, goal:str, risk:RiskLevel)->tuple[str,RiskLevel,QualityTier]:
        """Task class, risk and model tier of the shared classifier (claude_model_router), the one the cost-router
        uses. Which runtime runs the work is decided below; the tier only warns when that runtime is a lighter one."""
        try:
            policy=self._policy or _default_policy()
            risk=max(risk,RiskLevel[detect_risk(policy,goal)[0].upper()])
            decision=classify_route(policy,goal,risk=risk.name.lower())
            return decision.task_class, risk, _TIER_BY_RANK.get(policy.rank(decision.model),QualityTier.HEAVY)
        except Exception as exc:  # an unusable policy must not turn into "medium risk, no verifier"
            raise RoutingError(f"task classifier unusable: {type(exc).__name__}") from exc

    def profile(self, request: TaskRequest) -> TaskProfile:
        if not request.goal.strip(): raise RoutingError("goal must not be empty")
        texts=_readings(request.goal); risk_texts=_readings(request.goal,self._risk_exceptions)
        def found(pattern,texts=texts): return pattern is not None and any(pattern.search(t) for t in texts)
        risk=max([request.risk]+[level for level,pattern in self._risk_signals.items() if found(pattern,risk_texts)])
        task_class,risk,model_floor=self._classify(request.goal,risk)
        rule=self.registry.signals.task_classes.get(task_class)

        warnings=[]
        privacy=request.privacy
        if privacy is PrivacyMode.STANDARD and asks_for_local_only(request.goal):
            privacy=PrivacyMode.LOCAL_ONLY; warnings.append("privacy: local_only read from the goal")
        local=privacy is not PrivacyMode.STANDARD

        named=_readings(request.goal,_WEB_PART)
        words={cap for cap,pattern in self._capability_signals.items() if found(pattern,named)}
        stated=frozenset(request.capabilities)
        if rule is None and not words and not stated:
            warnings.append("unclassified_goal: neither a task class nor a capability was recognised")
        if task_class in LOOK_UP_CLASSES and self._weaknesses and not found(self._weaknesses):
            words-={"security"}  # a security word that only names the thing: "where is the audit log written"
        recognised=words|set(rule.capabilities if rule else ())
        security="security" in recognised|stated
        write=request.write_required or (rule is not None and "writable" in rule.requires)
        if write:
            # The one who changes the code is not its reviewer: these two belong to the verifier.
            recognised-={"review","security"}
        if local: recognised.add("offline")

        requires=set(rule.requires) if rule else set()
        if rule is None:
            if (stated|words)&{"coding","testing","ci"}: requires|={"tool_use","writable","code_execution"}
            elif (stated|words)&{"repo","review","security"}: requires.add("tool_use")
        if "external_research" in stated|words: requires.add("research")
        if risk>=RiskLevel.HIGH: requires.add("tool_use")

        quality=request.min_quality
        if quality is None:
            quality=rule.min_quality if rule else QualityTier.STANDARD
            if risk>=RiskLevel.HIGH: quality=max(quality,QualityTier.STANDARD)
            if local: quality=min(quality,QualityTier.STANDARD)
        if risk>=RiskLevel.HIGH and task_class in JUDGEMENT_CLASSES: quality=max(quality,QualityTier.HEAVY)
        return TaskProfile(task_class,rule,stated,frozenset(recognised),risk,privacy,QualityTier(quality),
                           frozenset(requires),write,security,model_floor,tuple(warnings))

    def normalize(self, request: TaskRequest) -> dict[str,Any]:
        p=self.profile(request)
        return {"goal":request.goal,"capabilities":set(p.capabilities),"risk":p.risk,"privacy":p.privacy,"task_class":p.task_class}

    # -- runtimes ---------------------------------------------------------------

    @staticmethod
    def _stays_local(rt:RuntimeDescriptor)->bool: return rt.model_local and not rt.network

    def _eligible_runtime(self, rt:RuntimeDescriptor, req:TaskRequest, p:TaskProfile, rejected:list[str])->bool:
        """Every property is checked on the runtime itself; an agent profile cannot lend it an ability.

        What the caller demands is never waived. What was only read from the text is waived for a local-only
        task (the local model answers in text, and the route says so) and for a chat app named by the caller."""
        def no(reason): rejected.append(f"runtime:{rt.id}:{reason}"); return False
        if not rt.enabled: return no("disabled")
        if req.requested_runtime and rt.id != req.requested_runtime: return no("not_requested")
        if p.local and not self._stays_local(rt): return no("privacy")
        if req.network_required and not rt.network: return no("network")
        demanded={"tool_use":req.tool_use_required,"research":req.external_research_required,
                  "code_execution":req.code_execution_required,"visual":req.visual_debug_required,"writable":req.write_required}
        waived=p.local or (rt.transport=="manual" and req.requested_runtime==rt.id)
        for name in ("tool_use","research","code_execution","visual","writable"):
            if (demanded[name] or (name in p.requires and not waived)) and not getattr(rt,name):
                return no(_REQUIREMENT_LABEL.get(name,name))
        if rt.quality < p.min_quality: return no("quality")
        if req.requested_model_tier and rt.quality < req.requested_model_tier: return no("tier")
        if rt.cost_score > req.max_cost_score or rt.latency_score > req.max_latency_score: return no("budget")
        if rt.max_context_tokens < req.max_context_tokens: return no("context")
        return True

    # -- agents -------------------------------------------------------------------

    def _candidate(self, agent:AgentDescriptor, rt:RuntimeDescriptor, p:TaskProfile, req:TaskRequest)->RouteCandidate|None:
        if req.requested_agent and agent.id != req.requested_agent: return None
        if agent.only_classes and (p.write or p.task_class not in agent.only_classes): return None
        if p.risk > agent.max_risk: return None
        # private work has no heavier runtime to go to: up to medium risk the local one may take it, and the route warns
        if rt.quality < agent.min_quality and not (p.local and p.risk<=RiskLevel.MEDIUM): return None
        if "offline" in p.stated and "offline" not in rt.capabilities: return None
        if p.stated-(agent.capabilities|rt.capabilities)-{"reasoning","review"}: return None
        caps=p.capabilities; own=caps&agent.capabilities
        if caps-{"offline"} and not own-{"offline"} and not req.requested_agent: return None
        if p.security and not p.write and p.task_class not in ("design","frontier") and "security" not in agent.capabilities: return None
        return self._scored(agent,rt,p,req.requested_skills,100.0*len(own)/len(caps) if caps else 50.0)

    def _scored(self, agent:AgentDescriptor, rt:RuntimeDescriptor, p:TaskProfile, requested_skills:tuple[str,...], cap_score:float)->RouteCandidate:
        caps=p.capabilities
        skills=tuple(dict.fromkeys(list(requested_skills)+list(agent.default_skills)))[:agent.max_skills]
        quality_score=100.0*(1.0-(rt.quality.value-QualityTier.LIGHT.value)/(QualityTier.FRONTIER.value-QualityTier.LIGHT.value))
        cost_score=100.0-rt.cost_score
        latency_score=100.0-rt.latency_score
        pref=20.0 if rt.id in agent.preferred_runtimes else 0.0
        specialized=0.0
        if "visual" in caps and rt.visual: specialized += 25.0
        if "external_research" in caps and rt.research: specialized += 25.0
        if "offline" in caps and rt.model_local: specialized += 25.0
        if "repo" in caps and rt.code_execution: specialized += 5.0
        # a goal nobody recognised should go to a runtime that can look things up
        if not caps and not rt.tool_use: specialized -= 25.0
        history=0.0
        if self.feedback_store is not None:
            prior=self.feedback_store.prior(agent.id,rt.id)
            history=max(0.0,min(10.0,prior.quality_score*0.05+prior.verification_rate*0.03+prior.success_rate*0.02))
        return RouteCandidate(agent.id,rt.id,rt.quality,skills,
            round(cap_score*.45+quality_score*.2+cost_score*.1+latency_score*.1+pref+specialized+history,3),
            round(cap_score,3),round(quality_score,3),round(cost_score,3),round(latency_score,3),history,
            ("capability_match" if caps else "no_capability_recognised","quality_ok","runtime_eligible")
                +(( "preferred_runtime",) if pref else ())+(( "specialized_runtime",) if specialized>0 else ()),
            agent.independence_group,rt.transport)

    # -- the decision ---------------------------------------------------------------

    def _unknown_names(self, request:TaskRequest)->list[str]:
        out=[]
        for kind,name,known in (("runtime",request.requested_runtime,self.registry.runtimes),("agent",request.requested_agent,self.registry.agents)):
            if name and name not in known:
                out+=[f"unknown_{kind}:{re.sub(r'[^A-Za-z0-9_.-]','_',str(name))[:64]}",f"valid_{kind}s:{','.join(known)}"]
        out+=[f"invalid_skill_id:{re.sub(r'[^A-Za-z0-9_.-]','_',str(x))[:64]}" for x in request.requested_skills if not SAFE_ID_RE.fullmatch(str(x))]
        return out

    def route(self, request:TaskRequest, runtime_available:dict[str,bool|Unavailable]|None=None)->RouteDecision:
        p=self.profile(request)
        def up(rid): return bool(runtime_available) and bool(runtime_available.get(rid,False))
        rejected=self._unknown_names(request); candidates=[]
        if not rejected:
            runtimes=[rt for rt in self.registry.runtimes.values() if self._eligible_runtime(rt,request,p,rejected)]
            candidates=[c for agent in self.registry.agents.values() for rt in runtimes if (c:=self._candidate(agent,rt,p,request))]
            if runtimes and not candidates: rejected.append(f"agents:none_fits:risk={p.risk.name.lower()}:capabilities={','.join(sorted(p.capabilities))}")
        candidates.sort(key=lambda x:x.score,reverse=True)
        primary=next((c for c in candidates if c.transport!="manual" and up(c.runtime_id)),candidates[0] if candidates else None)
        confirmed=primary is not None and primary.transport!="manual" and up(primary.runtime_id)
        needs_verifier=request.require_independent_verifier or p.risk>=RiskLevel.HIGH
        verifier=self._select_verifier(primary,p,runtime_available,confirmed,rejected) if primary and needs_verifier else None
        if not primary or (needs_verifier and verifier is None): status=RouteStatus.BLOCKED
        else: status=RouteStatus.ROUTED if confirmed else RouteStatus.PLANNED
        qp=self._fingerprint(request.goal)
        memory=MemoryPlan(qp,len(request.goal),int(self.registry.defaults.get("max_memory_results",5)),
            3,int(self.registry.defaults.get("max_graph_hops",1)),False,True,"evidence")
        support=self._council_support(primary,verifier,candidates,request,rejected)
        return RouteDecision(
            decision_id=f"dec_{uuid.uuid4().hex[:12]}",route_id=f"route_{uuid.uuid4().hex[:12]}",
            status=status,primary=primary,verifier=verifier,
            support=support,
            alternatives=tuple([c for c in candidates if c is not primary][:int(self.registry.defaults.get("max_alternatives",5))]),
            memory_plan=memory,
            candidate_count=len(candidates),rejected=tuple(rejected),
            policy_gates=("risk_gate","privacy_gate","capability_gate","authority_gate","verifier_gate"),
            warnings=self._warnings(status,primary,verifier,p,runtime_available or {}),
            registry_fingerprint=self.registry.fingerprint,task_fingerprint=qp,
            execution_contract=self._execution_contract(primary,verifier),
            classification={"task_class":p.task_class,"risk":p.risk.name.lower(),"privacy":p.privacy.value,
                            "capabilities":sorted(p.capabilities),"write":p.write,"write_demanded":request.write_required})

    def _warnings(self, status:RouteStatus, primary:RouteCandidate|None, verifier:VerifierDescriptor|None, p:TaskProfile,
                  available:dict[str,bool|Unavailable])->tuple[str,...]:
        out=[]
        if status==RouteStatus.PLANNED:  # a BLOCKED route was refused by a rule: no runtime that starts would change it
            out.append("runtime availability not confirmed")
            why=available.get(primary.runtime_id)
            if isinstance(why,Unavailable): out.append(f"{primary.runtime_id}: {why.reason}")
        if verifier is not None and verifier.reason.startswith("fallback"):
            out.append(f"verifier fallback: {verifier.agent_id} on {verifier.runtime_id} (same vendor; independent by fresh context and model, not by vendor)")
        out+=p.warnings
        if primary is not None:
            rt=self.registry.runtimes[primary.runtime_id]
            lacks=[_REQUIREMENT_LABEL.get(x,x) for x in sorted(p.requires) if not getattr(rt,x)]
            if lacks: out.append(f"text_only_runtime: {rt.id} answers in text; it lacks {', '.join(lacks)}")
            if "visual" in p.capabilities and not rt.visual: out.append(f"runtime_without_visual: {rt.id} cannot look at the result")
            if p.risk>=RiskLevel.HIGH and primary.model_tier<p.model_floor:
                out.append(f"model_floor: {p.risk.name.lower()} risk work of this kind needs the {p.model_floor.name.lower()} tier: "
                           f"keep it in the main session, or start {rt.id} on a model of that tier")
        if status==RouteStatus.ROUTED:
            # a program on PATH says nothing about its login or subscription
            for rid in dict.fromkeys(x.runtime_id for x in (primary,verifier) if x is not None):
                rt=self.registry.runtimes[rid]
                if rt.transport=="command" and not rt.model_local: out.append(f"binary_present_login_unverified: {rid}")
        return tuple(out)

    def _council_support(self, primary:RouteCandidate|None, verifier:VerifierDescriptor|None,
                         candidates:list[RouteCandidate], request:TaskRequest, rejected:list[str])->tuple[RouteCandidate,...]:
        """Support agents within the council limits (AGENTS.md "Runtime Context Contract").

        Agents: primary + support + verifier <= max_council_agents (and support <= max_support_agents).
        Skills: primary keeps its own; support agents share what is left of max_total_selected_skills.
        Before this, support was `candidates[1:3]` unconditionally: with a verifier a route carried 4
        agents, and when the primary came from the available runtimes rather than candidates[0] the
        primary itself could reappear as support. Support agents are distinct specialists: never
        the primary's agent (on any runtime) and never the same agent twice.
        """
        if not request.allow_parallel or primary is None:
            return ()
        d=self.registry.defaults
        max_council=int(d.get("max_council_agents",3)); max_support=int(d.get("max_support_agents",2))
        max_skills=int(d.get("max_total_selected_skills",4))
        slots=max(0,min(max_support,max_council-1-(1 if verifier is not None else 0)))
        # Owner decision 2026-10-24: support is a different specialist from the primary and from
        # each other -- the same agent on another runtime is a duplicate, not a second opinion.
        pool,seen=[],{primary.agent_id}
        for c in candidates:
            if c.agent_id not in seen and not self.registry.agents[c.agent_id].only_classes:
                seen.add(c.agent_id); pool.append(c)
        wanted=min(len(pool),max_support)
        # the verifier takes its own seat; as support it would verify work it helped to make
        pool=[c for c in pool if verifier is None or c.agent_id!=verifier.agent_id]
        if wanted>slots:
            rejected.append(f"support:capped:{wanted}->{slots}:max_council_agents={max_council}")
        remaining=max(0,max_skills-len(primary.selected_skills))
        support=[]
        for c in pool[:slots]:
            keep=c.selected_skills[:remaining]
            if len(keep)<len(c.selected_skills):
                rejected.append(f"support:{c.agent_id}:skills_capped:max_total_selected_skills={max_skills}")
            remaining-=len(keep)
            support.append(dataclasses.replace(c,selected_skills=keep))
        return tuple(support)

    # -- the verifier -----------------------------------------------------------------

    @staticmethod
    def _can_only_read(rt:RuntimeDescriptor)->bool:
        """A verifier must not be able to change what it judges: a runtime without write access, or a program
        the dispatcher starts with its explicit read-only flag."""
        return not rt.writable or rt.transport=="command"

    @staticmethod
    def is_fresh_context_reviewer(rt:RuntimeDescriptor)->bool:
        """The read-only reviewer subagent of the host, the one same-vendor verifier the owner accepts."""
        return rt.transport=="claude_subagent" and "review" in rt.capabilities and not rt.writable

    def verifier_problem(self, agent_id:str, runtime_id:str, primary_agent:str, primary_runtime:str, p:TaskProfile)->str|None:
        """Why this pair may not verify that primary, or None. `vendor` alone is the logged fallback's case."""
        agents,runtimes=self.registry.agents,self.registry.runtimes
        if agent_id not in agents or runtime_id not in runtimes: return "unknown"
        if primary_agent not in agents or primary_runtime not in runtimes: return "unknown_primary"
        a,rt,pa,pr=agents[agent_id],runtimes[runtime_id],agents[primary_agent],runtimes[primary_runtime]
        if "review" not in a.capabilities or (p.security and "security" not in a.capabilities): return "capability"
        if not rt.enabled or rt.transport not in ("command","claude_subagent"): return "transport"
        if p.local and not self._stays_local(rt): return "privacy"
        if not rt.tool_use: return "tool_use"  # it must read the diff and run the checks itself
        if not self._can_only_read(rt): return "write"
        if rt.quality < max(a.min_quality,QualityTier.HEAVY if p.risk>=RiskLevel.HIGH else QualityTier.STANDARD): return "quality"
        if p.risk > a.max_risk: return "max_risk"
        if a.id==pa.id or a.independence_group==pa.independence_group: return "same_agent"
        return "vendor" if rt.independence_group==pr.independence_group else None

    def _select_verifier(self, primary:RouteCandidate, p:TaskProfile, runtime_available:dict[str,bool]|None,
                         confirmed:bool, rejected:list[str])->VerifierDescriptor|None:
        """The best independent verifier, from a pool of its own: the needs of the primary's work (write
        access, a requested runtime) say nothing about who may check it.

        Owner rule 2026-10-16: when no vendor-independent verifier exists (e.g. the only one left is
        Codex as the primary itself), a review is not BLOCKED if the host offers the Claude Code
        `vault-reviewer` subagent: it reviews in a fresh context on Opus, a different agent from the
        primary. The receipt logs it as a fallback (rejected + warnings), never as independent."""
        available=runtime_available or {}
        independent,same_vendor=[],[]
        review=dataclasses.replace(p,recognised=frozenset({"review"}|({"security"} if p.security else set())),stated=frozenset())
        for a in self.registry.agents.values():
            for rt in self.registry.runtimes.values():
                if confirmed and not available.get(rt.id,False): continue
                problem=self.verifier_problem(a.id,rt.id,primary.agent_id,primary.runtime_id,p)
                if problem is None: independent.append(self._scored(a,rt,review,(),100.0))
                elif problem=="vendor" and self.is_fresh_context_reviewer(rt):
                    same_vendor.append(self._scored(a,rt,review,(),100.0))
        def best(pool): return max(pool,key=lambda c:(bool(available.get(c.runtime_id,False)),c.score))
        if independent:
            c=best(independent)
            return VerifierDescriptor(c.agent_id,c.runtime_id,c.model_tier,c.independence_group,"independent review required")
        if same_vendor:
            c=best(same_vendor)
            rejected.append(f"verifier:no_independent_route->fallback:{c.runtime_id}")
            return VerifierDescriptor(c.agent_id,c.runtime_id,c.model_tier,c.independence_group,
                                      f"fallback: no vendor-independent verifier; {self.registry.runtimes[c.runtime_id].subagent_type} subagent in a fresh context")
        rejected.append("verifier:no_independent_route")
        return None

    def _execution_contract(self, primary:RouteCandidate|None, verifier:VerifierDescriptor|None)->dict[str,Any]:
        if primary is None: return {"execute_via":"dispatcher","prompt_profile":None}
        rt=self.registry.runtimes[primary.runtime_id]
        contract:dict[str,Any]={"execute_via":"dispatcher","prompt_profile":self.registry.agents[primary.agent_id].prompt_profile}
        if rt.transport=="claude_subagent":
            contract.update(execute_via="claude_code_agent_tool",subagent_type=rt.subagent_type)
        if verifier is not None and self.registry.runtimes[verifier.runtime_id].transport=="claude_subagent":
            contract["verifier_subagent_type"]=self.registry.runtimes[verifier.runtime_id].subagent_type
        return contract
