"""VAULT_STATE.md must stay true, or the suite fails.

A state document nobody verifies becomes the next stale docstring. This vault
already produced one: `synapse_store.py` claimed to be "NOT wired into
MemoryController.search()" while the controller imported it in its
constructor, and an external audit believed the docstring over the code.

So the onboarding document is not prose on trust. Every numeric claim in it is
re-derived here from the real vault and compared. When the vault changes, this
fails until someone updates the state card in the same commit.

Tolerance is deliberate: exact equality would make the file fail on every note
added, and a file that fails constantly gets deleted. The bands are wide enough
to absorb ordinary drift and narrow enough to catch a structural change.
"""
import ast
import json
import re
from pathlib import Path

import pytest

from graph.synapse_store import SynapseStore
from retrieval.vault_index import VaultIndex

REPO = Path(__file__).resolve().parents[1]
STATE = REPO / "00_GOVERNANCE" / "VAULT_STATE.md"


@pytest.fixture(scope="module")
def state_text():
    return STATE.read_text(encoding="utf-8")


@pytest.fixture(scope="module")
def index():
    return VaultIndex.load(REPO, include_raw=True, include_archived=True)


@pytest.fixture(scope="module")
def store(index):
    return SynapseStore.from_index(index)


def _claimed(text: str, label: str) -> int:
    """Pull the number from the table row whose first cell contains `label`."""
    for line in text.splitlines():
        if line.startswith("|") and label in line:
            for cell in reversed([c.strip() for c in line.split("|")]):
                m = re.fullmatch(r"\*?\*?([\d]+)\*?\*?", cell)
                if m:
                    return int(m.group(1))
    raise AssertionError(f"no numeric claim found for {label!r} in VAULT_STATE.md")


def _within(actual: int, claimed: int, tolerance: float) -> bool:
    return abs(actual - claimed) <= max(3, claimed * tolerance)


def test_the_state_card_exists_and_is_read_first(state_text):
    assert state_text.startswith("# VAULT STATE"), "the entry point must be unmistakable"


def test_index_note_count_is_current(state_text, index):
    claimed = _claimed(state_text, "Notes in the index")
    assert _within(len(index), claimed, 0.05), (
        f"VAULT_STATE.md claims {claimed} indexed notes, the vault has {len(index)}. "
        "Update the state card in the same commit as the change that moved it."
    )


def test_edge_count_is_current(state_text, store):
    claimed = _claimed(state_text, "Graph edges")
    actual = len(store.all())
    assert _within(actual, claimed, 0.10), (
        f"VAULT_STATE.md claims {claimed} edges, the graph has {actual}."
    )


def test_seed_and_gold_populations_are_current(state_text, index, store):
    usable = lambda n: n is not None and not n.id.startswith("path:") and len(n.text) >= 400
    pairs = [
        (index.by_id.get(s.source_id), index.by_id.get(s.target_id))
        for s in store.all()
    ]
    pairs = [(a, b) for a, b in pairs if usable(a) and usable(b) and a.id != b.id]
    seeds = len({a.id for a, _ in pairs})
    golds = len({b.id for _, b in pairs})

    assert _within(seeds, _claimed(state_text, "graph **seed**"), 0.15)
    assert _within(golds, _claimed(state_text, "graph **gold**"), 0.15)


def test_graph_expansion_is_still_off_by_default(state_text):
    """The state card tells newcomers the flag is off. If someone flips it,
    that is a real behavioural change and the card must say so."""
    controller = (REPO / "03_IMPLEMENTATION" / "packages" / "memory" / "controller.py").read_text(
        encoding="utf-8", errors="ignore"
    )
    assert "enable_graph_expansion: bool = False" in controller, (
        "graph expansion default changed; update VAULT_STATE.md section 3"
    )
    assert "OFF by default" in state_text


def test_traversal_is_still_single_hop(state_text):
    controller = (REPO / "03_IMPLEMENTATION" / "packages" / "memory" / "controller.py").read_text(
        encoding="utf-8", errors="ignore"
    )
    assert "Traverse 1 hop" in controller
    assert "one hop" in state_text, "the card must not claim multi-hop while the runtime does one"


@pytest.mark.parametrize("module,wired", [
    ("graph.plasticity", True),
    ("memory.global_workspace", True),
    ("memory.executive", True),
])
def test_modules_the_card_calls_unwired_really_are(module, wired):
    """The card's central promise is that "present" and "used" are different.
    If one of these gains a production consumer, the card is lying."""
    name = module.split(".")[-1]
    hits = []
    for path in (REPO / "03_IMPLEMENTATION" / "packages").rglob("*.py"):
        s = str(path)
        # A package __init__.py re-exporting a symbol is namespace plumbing,
        # not consumption: `from .plasticity import X` in graph/__init__.py
        # says nothing about whether any call path uses it.
        if "test" in s or "benchmark" in s or path.stem == name or path.name == "__init__.py":
            continue
        text = path.read_text(encoding="utf-8", errors="ignore")
        if re.search(rf"^\s*(from|import)[^#\n]*\b{name}\b", text, re.M):
            hits.append(path.name)
    assert bool(hits) == wired, (
        f"{module} production consumers changed to {hits}; update VAULT_STATE.md section 3"
    )


_SECURITY_PKG = ("03_IMPLEMENTATION", "packages", "security")
# The runtime-authority layer that lived in the repository-root `security/` directory until WP-14a,
# enumerated explicitly: these files are the layer talking to itself and are skipped. Every OTHER
# module of the merged package (the pre-merge ones and anything added later, e.g. a new
# tool-execution path) is scanned, so a new production consumer cannot slip through unseen
# (WP-14a review, M: an allow-list of old modules would have skipped every new file).
_FORMER_ROOT_SECURITY_LAYER = frozenset({
    "audit_pipeline.py", "audit_trail.py", "catalog_provenance_policy.py", "context_compression.py",
    "handoff_benchmark.py", "knowledge_handoff.py", "loganalyzer_ui_sink.py", "memory_adapter.py",
    "memory_boundary.py", "memory_integrity.py", "prompt_compiler.py", "runtime_adapter.py",
    "runtime_enforcer.py", "security_event.py", "security_update_catalog.py",
    "security_update_manager.py", "security_update_policy.py", "security_version.py",
    "skill_exfiltration_scanner.py", "supply_chain_policy.py", "tool_authorization.py",
    "tool_capabilities.py", "tool_integrity.py", "tool_response_boundary.py", "trust_gate.py",
    "verified_reduction.py", "verify_security_catalog.py",
})


@pytest.fixture(scope="module")
def production_python_sources():
    """(relative path, text) of every .py file that could be a production consumer: not a test,
    not evaluation or imported material, not the `security` package itself. One walk, shared."""
    skipped_parts = {"20_TESTS", "07_EVALUATION", "06_INBOX", "imported", "benchmarks", "tests", "node_modules", "__pycache__"}
    sources = []
    for path in REPO.rglob("*.py"):
        parts = path.relative_to(REPO).parts
        if parts[0] in {".git", ".claude"} or skipped_parts & set(parts) or path.stem.startswith("test_"):
            continue
        # Only the former root layer's own files are skipped (see `_FORMER_ROOT_SECURITY_LAYER`).
        if parts[:3] == _SECURITY_PKG and len(parts) == 4 and parts[3] in _FORMER_ROOT_SECURITY_LAYER:
            continue
        sources.append((path.relative_to(REPO).as_posix(), path.stem, path.read_text(encoding="utf-8", errors="ignore")))
    return sources


@pytest.mark.parametrize("module", [
    "runtime_enforcer", "runtime_adapter", "memory_adapter", "memory_boundary",
    "memory_integrity", "security_update_manager",
])
def test_runtime_authority_layer_has_no_production_consumer(module, state_text, production_python_sources):
    """The card says the root `security/` runtime-authority layer is implemented and tested but not
    wired into production (the rule from CLAUDE.md: grep for importers outside tests). Importers
    inside `security/` are the layer talking to itself. The day a tool-execution path imports one
    of these modules, this fails, and the card's row (and docs/security) must say it is wired."""
    importer = re.compile(rf"^\s*(from|import)[^#\n]*\b{module}\b", re.M)
    hits = [rel for rel, stem, text in production_python_sources if stem != module and importer.search(text)]
    assert not hits, (
        f"{module} gained production consumers {hits}: update the runtime-authority row of "
        "VAULT_STATE.md section 3 and docs/security/AUDIT_REMEDIATION.md"
    )
    assert "NOT wired into production" in state_text


def test_closed_loop_learning_direct_write_path_stays_unwired(state_text, production_python_sources):
    """`ClosedLoopLearner.record_outcome()` withdraws a note with `storage.set(...)` as AI_AGENT,
    bypassing MemoryController and lifecycle/policy.py (AKE Milestone 0 audit, section 3.1). The
    r001 "7/7 mutation paths gated" count holds only while nothing calls it. The day a production
    module imports it, this fails: the write must go through the controller before it is wired."""
    module = "closed_loop_learning"
    importer = re.compile(rf"^\s*(from|import)[^#\n]*\b{module}\b", re.M)
    hits = [rel for rel, stem, text in production_python_sources
            if stem != module and not rel.startswith(".agents/") and importer.search(text)]
    assert not hits, f"{module} gained production consumers {hits}: route its mutation through MemoryController first"
    source = (REPO / "03_IMPLEMENTATION" / "packages" / "learning" / "closed_loop_learning.py").read_text(encoding="utf-8")
    assert "self.storage.set(" in source, "direct write removed: update this guard and VAULT_STATE.md"
    assert "closed_loop_learning.py" in state_text and "direct" in state_text


def test_the_shim_warning_still_applies(state_text):
    """If memory_controller ever becomes a real package, the warning is wrong."""
    shim = REPO / "03_IMPLEMENTATION" / "packages" / "memory_controller" / "__init__.py"
    assert "__path__" in shim.read_text(encoding="utf-8"), "shim replaced; rewrite section 2"
    assert "shim" in state_text.lower()


# Directories a bare `pkg/module.py` citation in VAULT_STATE.md is relative to. Resolution is exact
# against these roots only: a same-named file elsewhere in the tree does not make a citation true.
_CITATION_ROOTS = (
    REPO,
    REPO / "03_IMPLEMENTATION" / "packages",
    REPO / "03_IMPLEMENTATION" / "packages" / "memory",  # `storage/path_resolver.py`
    REPO / "02_PRODUCT" / "projects" / "workspaces" / "jarvis_web",  # `jarvis_v2/supervisor.py`
)
# Citations the card itself describes as historical or moved; each needs a reason.
_HISTORICAL_CITATIONS = frozenset({
    # section on test pollution: the file "moved from" here to 20_TESTS/fixtures/.
    "01_ARCHITECTURE/knowledge/test_00000000.md",
})


def unresolved_citations(text: str, roots=_CITATION_ROOTS, allow=_HISTORICAL_CITATIONS) -> list[str]:
    referenced = set(re.findall(r"`([0-9A-Za-z_./]+\.(?:py|toml|md))`", text))
    return sorted(
        r for r in referenced
        if "/" in r and r not in allow and not any((root / r).exists() for root in roots)
    )


def test_every_referenced_path_exists(state_text):
    """A state card pointing at files that moved is worse than none. No basename fallback."""
    missing = unresolved_citations(state_text)
    assert not missing, f"VAULT_STATE.md references paths that do not exist: {missing}"


def test_homonym_in_the_wrong_directory_does_not_satisfy_a_citation(tmp_path):
    (tmp_path / "elsewhere").mkdir()
    (tmp_path / "elsewhere" / "policy.py").write_text("", encoding="utf-8")
    (tmp_path / "pkg").mkdir()
    (tmp_path / "pkg" / "real.py").write_text("", encoding="utf-8")
    text = "`lifecycle/policy.py` and `pkg/real.py` and `old/moved.md`"
    assert unresolved_citations(text, roots=(tmp_path,), allow=frozenset({"old/moved.md"})) == [
        "lifecycle/policy.py"
    ]


def _production_importers(package: str, allowed_dirs: tuple[str, ...]) -> list[str]:
    """Non-test .py files outside `allowed_dirs` that import `package` (the CLAUDE.md rule), sorted: the order in
    which a disk lists its folders differs from machine to machine."""
    skip = ("20_TESTS", "07_EVALUATION", "benchmarks", ".git", ".claude", "node_modules", ".venv")
    pat = re.compile(rf"^\s*(from|import)\s+{package}\b", re.M)
    hits = []
    for path in REPO.rglob("*.py"):
        rel = path.relative_to(REPO).as_posix()
        if any(part in skip for part in rel.split("/")) or "/tests/" in rel or path.name.startswith("test_"):
            continue
        if any(f"/{d}/" in f"/{rel}" for d in allowed_dirs):
            continue
        if pat.search(path.read_text(encoding="utf-8", errors="ignore")):
            hits.append(rel)
    return sorted(hits)


def _row(text: str, first_cell: str) -> str:
    """The one table row of the card whose first cell contains `first_cell`."""
    rows = [l for l in text.splitlines() if l.startswith("|") and first_cell in l.split("|")[1]]
    assert len(rows) == 1, f"expected one row about {first_cell}, found {len(rows)}"
    return rows[0]


_MCP_SERVER = "03_IMPLEMENTATION/packages/interfaces/memory_mcp_server.py"
_ROUTE_LAUNCHER = "cognitive_core/route_cli.py"  # the same command from the repository root; asks nothing by itself
_ADAPTER = ".agents/hooks/vault_hook.py"  # the hook of Codex, Gemini CLI and Antigravity
_SPAWN_HOOK, _RUNNER = ".claude/skills/cost-router/hook_agent_model.py", ".claude/skills/cost-router/lib/vault_router.py"
_ROUTE_CONSUMERS = {  # source file -> what in it consults the router
    _SPAWN_HOOK: "from vault_router import run_router",
    _RUNNER: "run_module('routing.route_cli'",
    _MCP_SERVER: "from routing.unified_route import",
    _ADAPTER: "from routing.unified_route import",
}


# The other files of the skill that name the router, and what for: none of them starts it.
_NAME_THE_ROUTER = {
    ".claude/skills/cost-router/hook_enforce_route.py": "reads whether a command of the session starts it",
    ".claude/skills/cost-router/install.py": "checks that a pinned root holds it",
    ".claude/skills/cost-router/lib/route_state.py": "checks that a pinned root holds it",
}
_STARTS = re.compile(r"(?:^|\.)(?:run|call|check_call|check_output|Popen|popen|system|exec[lv]\w*|spawn[lv]\w*|posix_spawnp?|startfile|run_module|run_path"
                     r"|import_module|__import__|exec|eval|create_subprocess_\w+)$")


def _router_use(source: str) -> dict:
    """What a module has to do with the router, read from its syntax tree, comments and docstrings aside: does it import the
    helper, does a text in it name the router, and which texts stand in a call that starts a program or a module."""
    tree = ast.parse(source)
    docs = {id(n.body[0].value) for n in ast.walk(tree)
            if isinstance(n, (ast.Module, ast.ClassDef, ast.FunctionDef, ast.AsyncFunctionDef)) and n.body and isinstance(n.body[0], ast.Expr)}

    def texts(node):
        return [n.value for n in ast.walk(node) if isinstance(n, ast.Constant) and isinstance(n.value, str) and id(n) not in docs]
    imported = {part for n in ast.walk(tree) if isinstance(n, (ast.Import, ast.ImportFrom))
                for name in [getattr(n, "module", None) or "", *(a.name for a in n.names)] for part in name.split(".")}
    return {"imports": "vault_router" in imported, "names": any(re.search(r"vault_router|route_cli", t) for t in texts(tree)),
            "starts": [t for n in ast.walk(tree) if isinstance(n, ast.Call) and _STARTS.search(ast.unparse(n.func)) for t in texts(n)]}


def test_every_way_of_starting_the_router_is_recognised():
    for source in ("import json, vault_router", "from lib import vault_router", "from lib.vault_router import run_router as ask"):
        assert _router_use(source)["imports"], source
    for source in ("importlib.import_module('vault_router')", "__import__('vault_router')", "subprocess.run([sys.executable, str(LIB / 'vault_router.py'), 'route'])",
                   "subprocess.Popen(['python', '-m', 'routing.route_cli', 'dispatch', '--execute'])", "os.system(f'python -m cognitive_core.route_cli {x}')"):
        use = _router_use(source)
        assert use["names"] and any(re.search("vault_router|route_cli", t) for t in use["starts"]), source
    assert _router_use('"""Uses vault_router."""\nx = 1  # routing.route_cli') == {"imports": False, "names": False, "starts": []}


def test_the_routing_row_names_exactly_the_consumers_the_code_has(state_text):
    """`route` is consulted by the cost-router spawn hook and helper (as a child process, so no import
    shows it), by the MCP server and by the hook of the other programs. If one appears or disappears, the row
    must change in the same commit."""
    row = _row(state_text, "packages/routing/")
    assert _production_importers("routing", ("routing", "agent_bridge")) == sorted([_ROUTE_LAUNCHER, _MCP_SERVER, _ADAPTER]), "update VAULT_STATE.md section 3"
    assert "`python -m cognitive_core.route_cli`" in row
    skill = REPO / ".claude" / "skills" / "cost-router"
    sources = {p.relative_to(REPO).as_posix(): p.read_text(encoding="utf-8") for p in skill.rglob("*.py")}
    assert [path for path, text in sources.items() if "routing.route_cli'" in text and "run_module(" in text] == [_RUNNER]
    uses = {path: _router_use(text) for path, text in sources.items()}
    callers = {path for path, use in uses.items() if use["imports"]}
    assert callers | {_RUNNER, _MCP_SERVER, _ADAPTER} == set(_ROUTE_CONSUMERS), "a consumer changed; update VAULT_STATE.md section 3"
    assert {path for path, use in uses.items() if use["names"]} == {_SPAWN_HOOK, _RUNNER, *_NAME_THE_ROUTER}, "another file names the router"
    for path, use in uses.items():
        assert not [t for t in use["starts"] if re.search(r"vault_router|route_cli|^dispatch$|^--execute$", t)], f"{path} starts the router itself"
    for path, call in _ROUTE_CONSUMERS.items():
        assert call in (REPO / path).read_text(encoding="utf-8")
        assert path.rsplit("/", 1)[-1] in row, f"the routing row does not name {path}"
    assert "`vault_route`" in row and "NOT wired" not in row


def test_dispatch_and_feedback_are_still_manual_as_the_card_says(state_text):
    """Giving advice is wired, acting on it is not: neither the server, the hook of the other programs nor
    the module they call may reach the dispatcher or the feedback store, and the hooks only ever ask for `route`."""
    row = _row(state_text, "packages/routing/")
    assert "`dispatch` and feedback are manual only" in row and "python -m routing.route_cli" in row
    acting = re.compile(r"\.(?:dispatcher|feedback|adapters)\b|\b\w*Dispatcher\b|\bFeedbackStore\b")
    for path in (_MCP_SERVER, _ADAPTER, "03_IMPLEMENTATION/packages/routing/unified_route.py"):
        assert not acting.search((REPO / path).read_text(encoding="utf-8")), f"{path} reaches dispatch or feedback"
    assert acting.search("from .dispatcher import x") and acting.search("from routing.feedback import FeedbackStore")
    runner = (REPO / _RUNNER).read_text(encoding="utf-8")
    assert '_ROUTER_RUNNER, pkgs, "route"' in runner and "dispatch" not in runner


def test_agent_bridge_is_still_unwired_as_the_card_says(state_text):
    assert _production_importers("agent_bridge", ("agent_bridge",)) == [], "agent_bridge gained a consumer; update VAULT_STATE.md section 3"
    row = _row(state_text, "packages/agent_bridge/")
    assert "NOT wired" in row and "no transport" in row


def test_the_card_names_every_tool_of_the_mcp_server(state_text):
    row = _row(state_text, "MCP server `vault-memory`")
    source = (REPO / _MCP_SERVER).read_text(encoding="utf-8")
    tools = set(re.findall(r"^@mcp\.tool\([^\n]*\)\ndef (\w+)\(", source, re.M))
    assert len(tools) >= 10 and set(re.findall(r"`((?:memory|vault)_\w+)`", row)) == tools


def test_the_card_gives_the_remedy_when_the_fetch_server_cannot_start(state_text):
    row = _row(state_text, "MCP server `fetch`")
    args = json.loads((REPO / ".mcp.json").read_text(encoding="utf-8"))["mcpServers"]["fetch"]["args"]
    assert args[args.index("--exclude-newer") + 1] in row and args[-1] in row, "the pins in .mcp.json changed"
    remedy = re.search(r"`python -m pip install -r (\S+)`", row)
    assert remedy and re.search(r"^uv==[\d.]+$", (REPO / remedy.group(1)).read_text(encoding="utf-8"), re.M)


# ── Direct routes (`vault://`): the route count the card states ──────────────────────────
@pytest.fixture(scope="module")
def route_table():
    """The route table exactly as the MCP server builds it (real registry, real policy), without
    the per-user metadata cache and without a private overlay: what a clean checkout has."""
    import os

    from vault_access.policy import AccessPolicy
    from vault_access.router import PRIVATE_ROOT_ENV, DomainRouter

    saved = os.environ.pop(PRIVATE_ROOT_ENV, None)
    try:
        policy = AccessPolicy.load(REPO / "04_CONFIG" / "access_policy.yaml")
        router = DomainRouter(REPO, REPO / "04_CONFIG" / "vault_domains.yaml", policy, cache_path=False)
        router.build()
    finally:
        if saved is not None:
            os.environ[PRIVATE_ROOT_ENV] = saved
    return router


def _claimed_routes(text: str):
    """(routes, domains) from the sentence "<N> routes in <M> domains" of the direct-routes row."""
    for line in text.splitlines():
        if line.startswith("|") and "Direct routes" in line:
            m = re.search(r"(\d[\d,]*) routes in (\d+) domains", line)
            if m:
                return int(m.group(1).replace(",", "")), int(m.group(2)), line
    raise AssertionError('no "<N> routes in <M> domains" claim in the direct-routes row of VAULT_STATE.md')


def test_route_and_domain_counts_are_current(state_text, route_table):
    routes, domains, _ = _claimed_routes(state_text)
    assert not route_table.problems, f"the route registry reports problems: {route_table.problems[:5]}"
    assert _within(len(route_table.routes), routes, 0.05), (
        f"VAULT_STATE.md claims {routes} direct routes, the route table has {len(route_table.routes)}. "
        "Update the state card (and 07_EVALUATION/vault_routing/README.md) in the same commit."
    )
    assert _within(len(route_table.registry.domains), domains, 0.05), (
        f"VAULT_STATE.md claims {domains} domains, the registry has {len(route_table.registry.domains)}."
    )


def test_the_resolution_claim_is_about_every_route_the_card_counts(state_text):
    """"by URI N/N" must be the same N as the route count: a measurement of a different population
    would not support the sentence it sits in."""
    routes, _, line = _claimed_routes(state_text)
    m = re.search(r"by URI (\d+)/(\d+)", line)
    assert m, "the direct-routes row no longer says how many routes resolve by URI"
    assert int(m.group(1)) == int(m.group(2)) == routes


def test_research_only_modules_stay_unwired():
    """The card calls the Book-to-Memory research modules and the interference gate "NOT wired".

    Only the research modules themselves may import each other; nothing else in the production
    package tree may import them, and `interference_gate` has no consumer at all. If one gains a
    consumer, wire it deliberately and update section 3 of the card.
    """
    pattern = re.compile(r"^\s*(from|import)[^#\n]*\b(book_to_memory\w*|interference_gate)\b", re.M)
    offenders = []
    for path in (REPO / "03_IMPLEMENTATION").rglob("*.py"):
        if "test" in str(path) or "benchmark" in str(path):
            continue
        if path.name.startswith("book_to_memory_") or path.name == "interference_gate.py":
            continue
        if pattern.search(path.read_text(encoding="utf-8", errors="ignore")):
            offenders.append(str(path.relative_to(REPO)))
    assert not offenders, (
        f"research-only modules gained production consumers {offenders}; update VAULT_STATE.md section 3"
    )
    # Inside the research modules, nothing may import the interference gate either.
    for path in (REPO / "03_IMPLEMENTATION" / "packages" / "book_to_memory").glob("book_to_memory_*.py"):
        assert "interference_gate" not in path.read_text(encoding="utf-8", errors="ignore")


def test_memory_v6_cli_defaults_do_not_point_at_the_retired_tree():
    """`index-repo --output` once defaulted to 99_SYSTEM/spatial_index.json, a retired root."""
    cli = REPO / "03_IMPLEMENTATION" / "packages" / "interfaces" / "memory_v6_cli.py"
    assert "99_SYSTEM" not in cli.read_text(encoding="utf-8")
