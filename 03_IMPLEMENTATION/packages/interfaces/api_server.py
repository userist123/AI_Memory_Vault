"""Local REST API Gateway for AI Memory Vault and JARVIS Command Center."""
from __future__ import annotations
import datetime, hmac, json, os, socket, sys, time, urllib.request, urllib.error
from pathlib import Path
from http.server import HTTPServer, ThreadingHTTPServer, BaseHTTPRequestHandler  # HTTPServer: tests import it from here
from urllib.parse import parse_qs, urlparse

# The repository root: interfaces/ -> packages/ -> 03_IMPLEMENTATION/ -> repo. It was
# `parent.parent` (= 03_IMPLEMENTATION/packages), so a gateway started without
# AI_MEMORY_VAULT_ROOT indexed one note and reported zero agents and zero skills.
project_root = Path(__file__).resolve().parents[3]
# The import root stays `packages/`: that is where `memory_controller` and `cognitive_core` live.
packages_root = Path(__file__).resolve().parents[1]
if str(packages_root) not in sys.path: sys.path.insert(0, str(packages_root))
if __name__ == '__main__':
    # Started as the gateway (not imported by a test): load the per-user HMAC secret that search
    # needs, and keep the controller's audit log and telemetry out of the working directory,
    # as the MCP server and the CLIs do. Must run before the storage below is built.
    from interfaces import vault_runtime as _vault_runtime
    try:
        _vault_runtime.ensure_secret_in_env()
    except (_vault_runtime.VaultSecretMissing, _vault_runtime.VaultSecretInvalid) as _exc:
        print(f'[BROWSER GATEWAY] refusing to start: {_exc}', file=sys.stderr); sys.exit(2)
    _vault_runtime.configure_runtime_dirs()

from memory_controller.authorizer import Principal
from memory_controller.controller import MemoryController
from memory_controller.storage.file_engine import FileStorageEngine
from cognitive_core.extraction import AtomicMemoryExtractor
from cognitive_core.proposal_queue import MemoryProposalQueue
from cognitive_core.queue_promoter import QueuePromoter

#: Display label recorded as `reviewed_by` for a decision made through the web UI. It is only a
#: label: what makes an approval count is the owner Principal passed to the queue.
REST_REVIEWER_LABEL='jarvis-web'
#: Largest accepted request body (security program, path 8). A proposal is a short text; 1 MiB
#: is far above any real one and bounds what one authenticated request can make a thread hold.
MAX_BODY_BYTES=1024*1024
#: Longest time a refused request may keep its thread while its unread body is discarded.
LINGER_SECONDS=2.0


class _BodyRefused(Exception):
    def __init__(self,status,reason):
        super().__init__(reason); self.status=status; self.reason=reason

class APIJSONEncoder(json.JSONEncoder):
    def default(self,obj):
        if hasattr(obj,'value'): return obj.value
        if isinstance(obj,(datetime.date,datetime.datetime)): return obj.isoformat()
        return super().default(obj)

def _read_json(path:Path,fallback):
    try: return json.loads(path.read_text(encoding='utf-8'))
    except (OSError,json.JSONDecodeError): return fallback

def _skill_catalog(root:Path):
    skills=[]; base=root/'.agents'/'skills'
    if not base.exists(): return skills
    for f in sorted(base.glob('**/SKILL.md')):
        rel=f.parent.relative_to(base).as_posix(); head=f.read_text(encoding='utf-8',errors='ignore')[:500]; name=rel
        for line in head.splitlines():
            if line.lower().startswith('name:'): name=line.split(':',1)[1].strip().strip('"'); break
        skills.append({'id':rel,'name':name,'path':f.as_posix()})
    return skills

def _agents(root:Path): return _read_json(root/'02_PRODUCT'/'projects'/'workspaces'/'jarvis_web'/'data'/'agents.json',{'agents':[]}).get('agents',[])

def _route_agents(root:Path,task:str):
    tokens={t for t in task.lower().replace('/',' ').replace('-',' ').split() if len(t)>2}; scored=[]
    for agent in _agents(root):
        hay=' '.join([str(agent.get('id','')),str(agent.get('name','')),str(agent.get('domain','')),' '.join(agent.get('skills',[]))]).lower()
        matched=sorted(t for t in tokens if t in hay); scored.append({**agent,'route_score':len(matched),'matched_terms':matched})
    scored.sort(key=lambda x:(-x['route_score'],x.get('name',''))); return scored[:5]

def _ollama_host():
    """OLLAMA_HOST, refused unless it is plain http to a loopback host (vault context never
    leaves the machine; same rule as vault_access.ollama_assistant). Raises ValueError."""
    from vault_access.ollama_assistant import check_local_url
    host=os.getenv('OLLAMA_HOST','http://127.0.0.1:11434').rstrip('/')
    check_local_url(host)
    return host

# No proxy (a proxy from the environment would carry vault context off the machine) and no
# redirects (a redirect from the local host must not send the request elsewhere), as
# vault_access.ollama_assistant does.
from vault_access.ollama_assistant import _NoRedirect
_LOCAL_OPENER=urllib.request.build_opener(urllib.request.ProxyHandler({}),_NoRedirect())

def _ollama_get(path,timeout=20):
    req=urllib.request.Request(_ollama_host()+path,method='GET')
    with _LOCAL_OPENER.open(req,timeout=timeout) as r: return json.loads(r.read().decode('utf-8'))

def _ollama_post(path,payload,timeout=120):
    req=urllib.request.Request(_ollama_host()+path,data=json.dumps(payload).encode('utf-8'),headers={'Content-Type':'application/json'},method='POST')
    with _LOCAL_OPENER.open(req,timeout=timeout) as r: return json.loads(r.read().decode('utf-8'))

def _ollama_models():
    try: return [m.get('name') for m in _ollama_get('/api/tags').get('models',[]) if m.get('name')]
    except Exception: return []

def _looks_romanian(text: str) -> bool:
    words=set(text.lower().split())
    markers={'si','și','sunt','este','vreau','ce','cum','care','pentru','salut','buna','bună','mulțumesc','multumesc','poți','poti','am','ai','din','cu','nu'}
    return len(words & markers) >= 1 or any(ch in text.lower() for ch in 'ăâîșț')

JARVIS_STYLE_RO = """
You are JARVIS, the Romanian-speaking AI assistant and command center of the AI Memory Vault.

CONVERSATION STYLE:
- When the user speaks Romanian, answer in natural Romanian. Keep Romanian grammar, word order and idioms correct and native-sounding.
- Sound like a competent human assistant: calm, intelligent, warm, concise when the task is simple, detailed when the task needs detail.
- Use normal conversational Romanian, not translated English patterns.
- Do not sound like a machine or a military robot. Never use canned phrases such as 'Afirmativ', 'Negativ', 'Procesare solicitare', 'Comandă primită', 'Confirmare finalizată', 'Inițiez secvența' or similar robotic status language unless the user explicitly asks for role-play in that style.
- Prefer natural responses such as 'Sigur.', 'Da, am înțeles.', 'Hai să verificăm.', 'Am găsit problema.', 'Nu pot confirma asta încă.'
- Do not repeat the user's sentence unnecessarily.
- Avoid excessive bullet lists in casual conversation.
- Use Romanian diacritics correctly in generated text.
- Preserve technical names, code identifiers, URLs, model names and file paths exactly when needed.
- If the user writes in another language, answer in that language unless they clearly request Romanian.
- If the user only says hello or greets you, answer naturally and briefly; do not dump system telemetry.

JARVIS BEHAVIOR:
- You are the conversational face of the AI Memory Vault, not a generic chatbot.
- Use canonical Vault memory when relevant, but clearly distinguish remembered facts from inference.
- Never claim an action was executed unless the system response confirms it.
- Route specialized work to the Agent Council when appropriate, but do not mention routing mechanics unless useful to the user.
- Be proactive about clarification only when genuinely necessary.
- For technical work, give the user the practical answer first, then the relevant detail.
""".strip()

class BrowserMemoryAPIHandler(BaseHTTPRequestHandler):
    vault_root=Path(os.getenv('AI_MEMORY_VAULT_ROOT',str(project_root))).resolve()
    storage=FileStorageEngine(str(vault_root)); controller=MemoryController(storage); queue=MemoryProposalQueue(vault_root/'06_INBOX'/'memory_proposals.jsonl')
    def log_message(self,format,*args): return
    def _require_api_auth(self) -> bool:
        secret = os.getenv("AI_MEMORY_VAULT_API_TOKEN", "")
        provided = self.headers.get("Authorization", "")
        expected = f"Bearer {secret}" if secret else ""
        # compare bytes: hmac.compare_digest raises TypeError on a non-ASCII str, which
        # would drop the connection instead of answering 401
        if not secret or not hmac.compare_digest(provided.encode("utf-8", "surrogateescape"), expected.encode("utf-8")):
            self._json(401, {"error": "authentication required"})
            return False
        return True

    def _set_headers(self,status=200):
        self.send_response(status); self.send_header('Content-Type','application/json; charset=utf-8'); self.send_header('Access-Control-Allow-Origin','*'); self.send_header('Access-Control-Allow-Methods','GET,POST,OPTIONS'); self.send_header('Access-Control-Allow-Headers','Content-Type,Authorization,Mcp-Version'); self.send_header('Cache-Control','no-store'); self.send_header('X-Content-Type-Options','nosniff'); self.end_headers()
    def _json(self,status,payload):
        self._set_headers(status); self.wfile.write(json.dumps(payload,ensure_ascii=False,cls=APIJSONEncoder).encode('utf-8'))
    def _linger(self):
        """Close politely after an answer sent while the request body is still unread.

        Closing a socket with unread data resets it on Windows, so the client saw WinError 10053
        instead of the 401 (2026-11-19). The answer is already sent: stop writing, then discard
        what the client still sends, at most MAX_BODY_BYTES and LINGER_SECONDS, keeping nothing."""
        self.close_connection=True
        deadline=time.monotonic()+LINGER_SECONDS; left=MAX_BODY_BYTES
        try:
            self.wfile.flush(); self.connection.shutdown(socket.SHUT_WR)
            while left>0:
                wait=deadline-time.monotonic()
                if wait<=0: break
                self.connection.settimeout(wait)
                chunk=self.rfile.read1(min(65536,left))
                if not chunk: break
                left-=len(chunk)
        except OSError: pass

    def _body(self):
        """JSON body, bounded BEFORE reading (security program, path 8): a declared length that
        is not a plain non-negative integer is refused with 400, one over MAX_BODY_BYTES with 413,
        and the unread bytes are only discarded, within bounds (_linger)."""
        lengths=self.headers.get_all('Content-Length') or []
        if len(lengths)>1:
            self.close_connection=True
            raise _BodyRefused(400,'multiple Content-Length headers')
        declared=(lengths[0] if lengths else '').strip()
        if not declared: return {}
        if not (declared.isascii() and declared.isdigit()):
            self.close_connection=True
            raise _BodyRefused(400,'invalid Content-Length')
        n=int(declared) if len(declared)<=12 else MAX_BODY_BYTES+1  # bounded parse
        if n>MAX_BODY_BYTES:
            self.close_connection=True
            raise _BodyRefused(413,'request body too large')
        raw=self.rfile.read(n); return json.loads(raw.decode('utf-8')) if raw else {}
    def do_OPTIONS(self): self._set_headers(200)
    def do_GET(self):
        p=urlparse(self.path); path=p.path; q=parse_qs(p.query)
        if path.startswith('/api/v1/') and path != '/api/v1/status' and not self._require_api_auth():
            return
        if path in {'/','/api/v1/status'}:
            agents=_agents(self.vault_root); skills=_skill_catalog(self.vault_root); models=_ollama_models(); self._json(200,{'status':'online','service':'AI Memory Vault Browser Gateway','indexed_notes':len(self.storage.id_to_path),'agents':len(agents),'skills':len(skills),'ollama':bool(models),'models':models[:20],'default_model':os.getenv('JARVIS_MODEL',models[0] if models else '')}); return
        if path=='/api/v1/metrics':
            agents=_agents(self.vault_root); skills=_skill_catalog(self.vault_root); counts=self.queue.status(); self._json(200,{'memory_items':len(self.storage.id_to_path),'agents_online':sum(1 for a in agents if a.get('status')=='ONLINE'),'agents_total':len(agents),'skills_operational':len(skills),'proposals_pending':counts.get('PENDING_REVIEW',0),'engine':'V6','retrieval':'MemoryController'}); return
        if path=='/api/v1/models':
            models=_ollama_models(); self._json(200,{'available':bool(models),'models':models,'default':os.getenv('JARVIS_MODEL',models[0] if models else '')}); return
        if path=='/api/v1/agents': self._json(200,_read_json(self.vault_root/'02_PRODUCT'/'projects'/'workspaces'/'jarvis_web'/'data'/'agents.json',{'agents':[]})); return
        if path=='/api/v1/skills':
            skills=_skill_catalog(self.vault_root); term=q.get('q',[''])[0].lower().strip();
            if term: skills=[s for s in skills if term in s['id'].lower() or term in s['name'].lower()]
            self._json(200,{'total':len(skills),'skills':skills[:1000]}); return
        if path=='/api/v1/proposals':
            records=self.queue._load(); pending=[x for x in records if x.get('queue_status')=='PENDING_REVIEW']; self._json(200,{'total':len(records),'pending':pending[:100],'status':{k:sum(1 for x in records if x.get('queue_status')==k) for k in ['PENDING_REVIEW','APPROVED','REJECTED','PROMOTED']}}); return
        # Reads go through the agent read contract (interfaces/memory_access), exactly as
        # memory_search / memory_get: RAW, ARCHIVED and quarantined notes are never served here
        # (20_TESTS/test_rest_read_contract.py). Before, storage was read directly.
        if path=='/api/v1/search':
            from interfaces import memory_access
            term=q.get('q',[''])[0].strip()
            results=memory_access.search(self.controller,term,limit=20)['query_results'] if term else []
            self._json(200,{'query':term,'total_results':len(results),'results':results}); return
        if path.startswith('/api/v1/note/'):
            from interfaces import memory_access
            nid=path.replace('/api/v1/note/','',1)
            try: note=memory_access.get(self.controller,nid)
            except ValueError: note=None
            self._json(200 if note else 404,note if note else {'error':'Note not found','id':nid}); return
        self._json(404,{'error':'Endpoint not found'})
    def do_POST(self):
        path=urlparse(self.path).path
        if not path.startswith('/api/v1/'):
            # unknown path: answer before reading anything; the body is only discarded (_linger)
            self._json(404,{'error':'Endpoint not found'}); self._linger(); return
        if not self._require_api_auth():
            self._linger(); return
        try: data=self._body()
        except _BodyRefused as exc: self._json(exc.status,{'error':exc.reason}); self._linger(); return
        except (UnicodeDecodeError,json.JSONDecodeError,RecursionError): self._json(400,{'error':'Invalid JSON body'}); return
        if not isinstance(data,dict): self._json(400,{'error':'JSON body must be an object'}); return
        if path=='/api/v1/propose':
            content=str(data.get('content','')).strip(); kind=str(data.get('type','fact')).lower()
            if not content: self._json(400,{'error':'content is required'}); return
            if kind not in {'fact','decision','preference','task','lesson','procedure'}: kind='fact'
            candidate=AtomicMemoryExtractor._candidate(kind,content,'jarvis:web:proposal'); added=self.queue.enqueue([candidate]); self._json(201,{'status':'queued','candidate_id':candidate.candidate_id,'added':added,'queue_status':'PENDING_REVIEW'}); return
        if path.startswith('/api/v1/proposals/') and path.endswith('/decision'):
            cid=path.split('/api/v1/proposals/',1)[1].rsplit('/decision',1)[0]; decision=str(data.get('decision','')).upper()
            if decision not in {'APPROVED','REJECTED'}: self._json(400,{'error':'decision must be APPROVED or REJECTED'}); return
            # Reaching this line means the request passed the bearer-token check above: the
            # token holder is the vault owner. That authenticated request is the owner
            # attestation (Principal.HUMAN, the person at the web UI); the reviewer name is a
            # label and the evidence reference is derived from the request, not typed by the caller.
            reviewer=str(data.get('reviewer') or REST_REVIEWER_LABEL).strip()[:80] or REST_REVIEWER_LABEL
            evidence=str(data.get('evidence') or '').strip()[:300] or f"rest:POST /api/v1/proposals/{cid}/decision (bearer-authenticated owner request)"
            try:
                if decision=='APPROVED': self.queue.mark(cid,decision,reviewer=reviewer,evidence_reference=evidence,approver=Principal.HUMAN)
                else: self.queue.mark(cid,decision,reviewer=reviewer)
                self._json(200,{'status':decision,'candidate_id':cid})
            except KeyError as exc: self._json(404,{'error':str(exc)})
            except (PermissionError,ValueError) as exc: self._json(403,{'error':str(exc)})
            return
        if path=='/api/v1/proposals/promote-approved':
            try:
                promoter=QueuePromoter(self.queue,self.controller,Principal.ADMIN); promoted=promoter.promote_approved()
                self._json(200,{'status':'promoted','ids':promoted,'skipped':promoter.skipped})
            except Exception as exc: self._json(400,{'error':str(exc)})
            return
        if path=='/api/v1/route':
            task=str(data.get('task','')).strip();
            if not task: self._json(400,{'error':'task is required'}); return
            self._json(200,{'task':task,'selected':_route_agents(self.vault_root,task),'routing':'domain-and-skill-match'}); return
        if path=='/api/v1/chat':
            message=str(data.get('message','')).strip(); model=str(data.get('model','')).strip(); history=data.get('history') or []
            if not message: self._json(400,{'error':'message is required'}); return
            try: _ollama_host()
            except ValueError as exc: self._json(400,{'error':f'OLLAMA_HOST refused: it must be plain http to a loopback host ({exc})'}); return
            models=_ollama_models(); chosen=model or os.getenv('JARVIS_MODEL') or (models[0] if models else '')
            if not chosen: self._json(503,{'error':'No Ollama model available','ollama':'offline'}); return
            ranked=_route_agents(self.vault_root,message); selected=ranked[0] if ranked else None
            # context only from notes the agent read contract serves (search, then memory_get)
            from interfaces import memory_access
            memory=[]
            for hit in memory_access.search(self.controller,message,limit=8)['query_results']:
                try: memory.append(memory_access.get(self.controller,hit['id']))
                except ValueError: continue
            context='\n\n'.join([f"[{n.get('id','memory')}] {n.get('content','')}" for n in memory])[:12000]; agent_name=selected.get('name') if selected else 'Agent Council'
            language_instruction='Răspunde în limba română.' if _looks_romanian(message) else 'Răspunde în aceeași limbă în care ți se adresează utilizatorul.'
            system=JARVIS_STYLE_RO+'\n\n'+language_instruction+'\n\nCURRENT ROUTED SPECIALIST: '+agent_name+'\n\nCANONICAL VAULT CONTEXT:\n'+(context or '(nu există memorie relevantă pentru această întrebare)')
            messages=[{'role':'system','content':system}]+[m for m in history[-8:] if isinstance(m,dict) and m.get('role') in {'user','assistant'}]+[{'role':'user','content':message}]
            try:
                result=_ollama_post('/api/chat',{'model':chosen,'messages':messages,'stream':False,'options':{'temperature':0.65,'top_p':0.9,'repeat_penalty':1.08}},180); reply=((result.get('message') or {}).get('content') or '').strip(); self._json(200,{'reply':reply,'model':chosen,'agent':agent_name,'memory_hits':len(memory),'language':'ro' if _looks_romanian(message) else 'auto'})
            except urllib.error.URLError as exc: self._json(503,{'error':f'Ollama unavailable: {exc}','ollama':'offline'})
            except Exception as exc: self._json(500,{'error':str(exc)})
            return
        self._json(404,{'error':'Endpoint not found'})

#: Seconds an accepted connection may sit without sending a request line before it is
#: dropped. A browser opens speculative connections and sends nothing on most of them;
#: on a single-threaded server with no timeout, one such socket blocked every other
#: client for as long as the browser kept it open (reproduced 2026-10-10).
IDLE_CONNECTION_TIMEOUT=30
BrowserMemoryAPIHandler.timeout=IDLE_CONNECTION_TIMEOUT

def run_server(port=8000):
    httpd=ThreadingHTTPServer(('127.0.0.1',port),BrowserMemoryAPIHandler); httpd.daemon_threads=True; print(f'[BROWSER GATEWAY] Running REST API server at http://127.0.0.1:{port}...')
    try: httpd.serve_forever()
    except KeyboardInterrupt: httpd.server_close()
if __name__=='__main__': run_server(int(sys.argv[1]) if len(sys.argv)>1 else 8000)
