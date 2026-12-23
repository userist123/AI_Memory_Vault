from __future__ import annotations

import hashlib, ipaddress, json, os, re, shutil, time, urllib.parse
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Callable

from .models import AgentDescriptor, QualityTier, RiskLevel, RuntimeDescriptor

class RegistryError(ValueError): pass


def _reject_unknown(obj: dict[str, Any], allowed: set[str], label: str) -> None:
    extra=sorted(set(obj)-allowed)
    if extra: raise RegistryError(f"{label}: unknown fields: {extra}")

def _enum(cls, value: Any, label: str):
    try: return cls[str(value).strip().upper()]
    except Exception as exc: raise RegistryError(f"{label}: invalid value {value!r}") from exc

def _strict_obj(value: Any, label: str) -> dict[str, Any]:
    if not isinstance(value, dict): raise RegistryError(f"{label}: expected object")
    return value

_EXECUTABLE_RE=re.compile(r"^[A-Za-z0-9][A-Za-z0-9._-]{0,63}$")

def _executable(rid: str, x: dict[str, Any]) -> str:
    """The program a `command` runtime is launched as, declared in the registry (single source).

    `adapter_ref` is a logical adapter id (e.g. `claude_code`), not a program name; the router CLI
    availability probe and the dispatcher both read `RuntimeDescriptor.executable`, so they cannot
    disagree. It must be a bare program name resolved through PATH: no path separators, no spaces.
    """
    value=x.get("executable")
    if x.get("transport")=="command":
        if not isinstance(value,str) or not _EXECUTABLE_RE.fullmatch(value):
            raise RegistryError(f"{rid}: command runtime requires a plain `executable` program name")
        return value
    if value not in (None,""): raise RegistryError(f"{rid}: `executable` is only valid for command runtimes")
    return ""

_SUBAGENT_RE=re.compile(r"^[A-Za-z][A-Za-z0-9:_-]{0,63}$")

def _subagent_type(rid: str, x: dict[str, Any]) -> str:
    """A `claude_subagent` runtime is a Claude Code subagent (vault-worker, vault-reviewer, Explore)
    that the host session spawns with its Agent tool; the router names it, it never launches it."""
    value=x.get("subagent_type")
    if x.get("transport")=="claude_subagent":
        if not isinstance(value,str) or not _SUBAGENT_RE.fullmatch(value):
            raise RegistryError(f"{rid}: claude_subagent runtime requires a `subagent_type`")
        return value
    if value not in (None,""): raise RegistryError(f"{rid}: `subagent_type` is only valid for claude_subagent runtimes")
    return ""

_MODEL_CONFIG_RE=re.compile(r"^[A-Za-z0-9][A-Za-z0-9_-]{0,63}\.json$")

def _is_loopback(url: str) -> bool:
    try:
        parts=urllib.parse.urlsplit(url)
        host=parts.hostname or ""
        return parts.scheme=="http" and not parts.username and not parts.password and (
            host=="localhost" or ipaddress.ip_address(host).is_loopback)
    except ValueError: return False

def _local_model(rid: str, x: dict[str, Any], folder: Path) -> tuple[str|None, str]:
    """(model, endpoint) of a runtime. `model_config` names a file next to the registry that holds both,
    so the model of this machine is written in one place. An unreadable file is not an invalid registry:
    the runtime just has no model, is never available and says so when it is dispatched. An address that
    is not loopback is dropped, because work sent there would leave the machine."""
    name=x.get("model_config")
    if name is None: return (str(x["model"]).strip() if x.get("model") is not None else None), ""
    if x.get("model") is not None or not isinstance(name,str) or not _MODEL_CONFIG_RE.fullmatch(name):
        raise RegistryError(f"{rid}: `model_config` must be a file name in the registry's folder, without `model`")
    try:
        data=json.loads((folder/name).read_text(encoding="utf-8"))
        model,host=str(data.get("model") or "").strip(), str(data.get("host") or "").strip()
    except (OSError, ValueError, AttributeError): return None, ""
    return model or None, host if _is_loopback(host) else ""

RUNTIME_REQUIREMENTS=("tool_use","writable","code_execution","research","visual")

@dataclass(frozen=True)
class TaskClassRule:
    """What a task class of claude_model_router asks from this router: capabilities that describe the
    work, properties the runtime itself must have, and the lowest quality that may take it."""
    capabilities: tuple[str, ...]
    requires: tuple[str, ...]
    min_quality: QualityTier

def _task_classes(raw: dict[str, Any]) -> dict[str, TaskClassRule]:
    out={}
    for name,item in raw.items():
        label=f"signals.task_classes.{name}"
        x=_strict_obj(item,label); _reject_unknown(x,{"capabilities","requires","min_quality"},label)
        requires=tuple(map(str,x.get("requires",[])))
        if set(requires)-set(RUNTIME_REQUIREMENTS): raise RegistryError(f"{label}: unknown requirement in {list(requires)}")
        out[str(name)]=TaskClassRule(tuple(map(str,x.get("capabilities",[]))),requires,
            _enum(QualityTier,x.get("min_quality"),f"{label}.min_quality"))
    return out

def _allow_write(raw: dict[str, Any]) -> bool:
    """The owner's switch for dispatched write tasks. Absent means off; anything but true/false is an error."""
    x=_strict_obj(raw.get("dispatch",{}),"dispatch"); _reject_unknown(x,{"allow_write","note"},"dispatch")
    value=x.get("allow_write",False)
    if not isinstance(value,bool): raise RegistryError("dispatch.allow_write must be true or false")
    return value

@dataclass(frozen=True)
class RouteSignals:
    capabilities: dict[str, tuple[str, ...]]
    risk_keywords: dict[str, tuple[str, ...]]
    task_classes: dict[str, TaskClassRule]
    risk_exceptions: tuple[str, ...]=()  # harmless words that contain a risk keyword, phrases in which one is no order
    weaknesses: tuple[str, ...]=()  # what a look-up must name to need the security reviewer; none listed: any security word does

@dataclass(frozen=True)
class RouteRegistry:
    runtimes: dict[str, RuntimeDescriptor]
    agents: dict[str, AgentDescriptor]
    defaults: dict[str, int|float]
    signals: RouteSignals
    fingerprint: str
    allow_write: bool=False

    @classmethod
    def from_file(cls, path: str|Path) -> "RouteRegistry":
        p=Path(path)
        if not p.exists(): raise RegistryError(f"registry not found: {p}")
        try: raw=json.loads(p.read_text(encoding="utf-8"))
        except json.JSONDecodeError as exc: raise RegistryError(f"invalid JSON: {exc}") from exc
        if not isinstance(raw,dict) or raw.get("schema_version") != 1:
            raise RegistryError("registry must be an object with schema_version=1")
        _reject_unknown(raw,{"schema_version","defaults","dispatch","signals","runtimes","agents"},"root")
        for k in ("defaults","signals","runtimes","agents"):
            if k not in raw: raise RegistryError(f"missing registry field: {k}")

        runtimes={}
        for item in raw["runtimes"]:
            x=_strict_obj(item,"runtime"); _reject_unknown(x,{"id","capabilities","quality","cost_score","latency_score","model_local","network","tool_use","code_execution","visual","research","writable","max_context_tokens","independence_group","transport","adapter_ref","executable","model","model_config","enabled","subagent_type"},"runtime"); rid=str(x.get("id","")).strip()
            if not rid or rid in runtimes: raise RegistryError(f"duplicate/empty runtime id: {rid!r}")
            if x.get("transport") not in {"command","a2a","manual","claude_subagent"}: raise RegistryError(f"{rid}: invalid transport")
            if x.get("model") is not None and not str(x.get("model")).strip(): raise RegistryError(f"{rid}: model must not be empty")
            if rid == "local_llm" and not (x.get("model") or x.get("model_config")): raise RegistryError("local_llm: model or model_config is required")
            model,endpoint=_local_model(rid,x,p.parent)
            executable=_executable(rid,x); subagent_type=_subagent_type(rid,x)
            runtimes[rid]=RuntimeDescriptor(
                id=rid, capabilities=frozenset(map(str,x.get("capabilities",[]))),
                quality=_enum(QualityTier,x["quality"],f"{rid}.quality"),
                cost_score=float(x["cost_score"]), latency_score=float(x["latency_score"]),
                model_local=bool(x["model_local"]), network=bool(x["network"]),
                tool_use=bool(x["tool_use"]), code_execution=bool(x["code_execution"]),
                visual=bool(x["visual"]), research=bool(x["research"]), writable=bool(x["writable"]),
                max_context_tokens=int(x["max_context_tokens"]), independence_group=str(x["independence_group"]),
                transport=str(x["transport"]), adapter_ref=str(x.get("adapter_ref","")),
                model=model, enabled=bool(x.get("enabled",True)), executable=executable,
                subagent_type=subagent_type, endpoint=endpoint)
        agents={}
        for item in raw["agents"]:
            x=_strict_obj(item,"agent"); _reject_unknown(x,{"id","profile_ref","capabilities","preferred_runtimes","min_quality","max_risk","default_skills","max_skills","independence_group","prompt_profile","only_classes"},"agent"); aid=str(x.get("id","")).strip()
            if not aid or aid in agents: raise RegistryError(f"duplicate/empty agent id: {aid!r}")
            agents[aid]=AgentDescriptor(
                id=aid, profile_ref=str(x["profile_ref"]), capabilities=frozenset(map(str,x.get("capabilities",[]))),
                preferred_runtimes=tuple(map(str,x.get("preferred_runtimes",[]))),
                min_quality=_enum(QualityTier,x["min_quality"],f"{aid}.min_quality"),
                max_risk=_enum(RiskLevel,x["max_risk"],f"{aid}.max_risk"),
                default_skills=tuple(map(str,x.get("default_skills",[]))),
                max_skills=int(x.get("max_skills",2)), independence_group=str(x["independence_group"]),
                prompt_profile=str(x["prompt_profile"]), only_classes=frozenset(map(str,x.get("only_classes",[]))))
        for aid, agent in agents.items():
            missing=sorted(set(agent.preferred_runtimes)-set(runtimes))
            if missing: raise RegistryError(f"{aid}: unknown preferred runtimes: {missing}")
        sig=_strict_obj(raw["signals"],"signals")
        _reject_unknown(sig,{"capabilities","risk_keywords","risk_exceptions","weaknesses","task_classes"},"signals")
        exceptions=sig.get("risk_exceptions",[])
        # whole words only: a stem such as `secret*` would also cover the words that name the risk
        if not isinstance(exceptions,list) or not all(isinstance(w,str) and w and all(map(str.isalpha,w.split(" "))) for w in exceptions):
            raise RegistryError("signals.risk_exceptions must be a list of whole words or phrases of them")
        weaknesses=sig.get("weaknesses",[])
        if not isinstance(weaknesses,list) or not all(isinstance(w,str) and w.strip() for w in weaknesses):
            raise RegistryError("signals.weaknesses must be a list of phrases")
        signals=RouteSignals(
            capabilities={str(k):tuple(map(str,v)) for k,v in _strict_obj(sig.get("capabilities",{}),"signals.capabilities").items()},
            risk_keywords={str(k):tuple(map(str,v)) for k,v in _strict_obj(sig.get("risk_keywords",{}),"signals.risk_keywords").items()},
            task_classes=_task_classes(_strict_obj(sig.get("task_classes",{}),"signals.task_classes")),
            risk_exceptions=tuple(exceptions),weaknesses=tuple(weaknesses))
        for level in signals.risk_keywords: _enum(RiskLevel,level,"signals.risk_keywords")
        for aid, agent in agents.items():
            unknown=sorted(agent.only_classes-set(signals.task_classes))
            if unknown: raise RegistryError(f"{aid}: unknown task classes: {unknown}")
        canonical=json.dumps([raw,{r.id:[r.model,r.endpoint] for r in runtimes.values() if r.endpoint}],sort_keys=True,separators=(",",":"),ensure_ascii=False).encode()
        return cls(runtimes,agents,{str(k):v for k,v in raw["defaults"].items()},signals,hashlib.sha256(canonical).hexdigest(),
                   _allow_write(raw))


# -- availability: what could be started from here ------------------------------

def resolve_program(name: str) -> str|None:
    """Full path of a program on PATH. A program found through a relative entry (on Windows the current
    folder comes first) is refused: a folder that is worked on must not choose what is started."""
    path=shutil.which(name)
    return path if path and os.path.isabs(path) else None


@dataclass(frozen=True)
class Unavailable:
    """Stands for False where a runtime cannot be started, and says why and what helps."""
    reason: str
    def __bool__(self) -> bool: return False


def local_model_ready(endpoint: str, model: str|None, timeout: float=0.3) -> bool|Unavailable:
    """The local service answers within `timeout` seconds in total and holds `model` on this machine."""
    if not endpoint or not model:
        return Unavailable("no local model with an address on this machine is configured: set `model` and `host` in 04_CONFIG/local_llm.json")
    silent=Unavailable(f"the local service does not answer at {endpoint}: start it with `ollama serve`")
    foreign=Unavailable(f"what answers at {endpoint} is not a local model service: check `host` in 04_CONFIG/local_llm.json")
    import urllib.request  # 20 ms that a route without a local model does not need

    class _NoRedirect(urllib.request.HTTPRedirectHandler):
        def redirect_request(self,*args,**kwargs): return None

    deadline=time.monotonic()+timeout
    opener=urllib.request.build_opener(urllib.request.ProxyHandler({}),_NoRedirect())  # never through a proxy
    try:
        body=b""
        with opener.open(endpoint.rstrip("/")+"/api/tags",timeout=timeout) as answer:
            while chunk:=answer.read1(65536):
                body+=chunk
                if time.monotonic()>deadline or len(body)>4_000_000: return silent
        entries=json.loads(body.decode("utf-8"))["models"]
        wanted=model if ":" in model else model+":latest"
        found=[e for e in entries if e.get("name")==wanted]
        if any(not e.get("remote_host") and not e.get("remote_model") for e in found): return True
        if found: return Unavailable(f"model {model} is hosted elsewhere, not on this machine: name another one in 04_CONFIG/local_llm.json")
        return Unavailable(f"model {model} is not installed there ({endpoint}): install it with `ollama pull {model}`")
    except urllib.error.HTTPError: return foreign  # an OSError too, but something did answer
    except OSError: return silent
    except Exception: return foreign  # noqa: BLE001 - whatever the service answers, it is not a ready local model


CLIENT_NAMES = {"gemini": "gemini_cli", "gemini-cli": "gemini_cli", "claude": "claude_code", "claude-code": "claude_code"}

def client_name(name: str) -> str:
    """The id of 04_CONFIG/agent_router.json for the other spellings of a client: AGENTS.md says `--client gemini`."""
    name=name.strip().lower()
    return CLIENT_NAMES.get(name,name)


def runtime_available(rt: RuntimeDescriptor, in_claude_code: bool=False, probe: Callable[[str,str|None],bool|Unavailable]=None) -> bool|Unavailable:
    """Can this runtime be started from here? A program on PATH counts, although its login is unknown (the
    route says so); the local model must really answer; a subagent exists only inside Claude Code; a chat app
    never does."""
    if rt.transport=="claude_subagent": return in_claude_code
    if rt.transport!="command": return False
    if resolve_program(rt.executable) is None: return Unavailable(f"the program {rt.executable} is not on PATH")
    return (probe or local_model_ready)(rt.endpoint,rt.model) if rt.model_local else True
