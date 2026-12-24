"""Two selectors name a skill for the owner's prompt: cost-router (lib/specialists.py, from registry_src and roles) and
prompt-director (lib/capability_match.py, from capabilities.json). They stay separate engines, so one golden corpus
holds them to the same answer. The registry fallback for a fresh clone, the selection rules and the presence check are
tested here too. Nothing reads or writes the real ~/.claude.
"""
from __future__ import annotations

import hashlib
import importlib.util
import json
import os
import re
import shutil
import subprocess
import sys
import time
import unicodedata
from pathlib import Path

import pytest

ROOT = Path(__file__).resolve().parents[1]
SKILLS = ROOT / ".claude" / "skills"
SKILL = SKILLS / "cost-router"
DIRECTOR = SKILLS / "prompt-director"
GOLDEN = json.loads((ROOT / "20_TESTS" / "fixtures" / "specialist_golden.json").read_text(encoding="utf-8"))
ALL_CLASSES = ["explore", "summarize", "implement", "review", "design", "frontier"]


def _load(name: str, path: Path):
    spec = importlib.util.spec_from_file_location(name, path)
    mod = importlib.util.module_from_spec(spec)
    sys.modules[name] = mod
    spec.loader.exec_module(mod)
    return mod


rc = _load("cr_registry_compile_agree", SKILL / "lib" / "registry_compile.py")
sp = _load("cr_specialists_agree", SKILL / "lib" / "specialists.py")
mm = _load("pd_capability_match_agree", DIRECTOR / "lib" / "capability_match.py")
CAPABILITIES = mm.load(DIRECTOR / "capabilities.json")
REG = {e["id"]: e for e in rc.compile_trusted(SKILL)["entries"]}


@pytest.fixture(scope="module")
def route_class():
    sys.path.insert(0, str(SKILL / "lib"))
    names = ("route", "claude_model_router")
    saved = {n: sys.modules.pop(n, None) for n in names}
    try:
        import route  # noqa: E402
        yield lambda prompt: route.decide(prompt).task_class
    finally:
        sys.path.remove(str(SKILL / "lib"))
        for n in names:
            sys.modules.pop(n, None)
            if saved[n] is not None:
                sys.modules[n] = saved[n]


def _skill_of(sel: dict | None) -> str | None:
    """The skill cost-router names: an agent (or a brief template that runs on one) is not a skill."""
    return sel["id"] if sel and sel["subagent_type"] is None else None


# ---- the two selectors agree ---------------------------------------------------------------------------------------

def test_corpus_is_large_and_mostly_romanian_as_typed():
    prompts = GOLDEN["prompts"]
    assert len(prompts) >= 80 and len({p["prompt"] for p in prompts}) == len(prompts)
    plain = [p for p in prompts if p["lang"] == "ro" and p["prompt"].isascii()]
    assert len(plain) * 2 > len(prompts)
    assert sum(p["skill"] is None for p in prompts) >= 15


def test_both_selectors_name_the_same_skill(route_class):
    wrong = []
    for row in GOLDEN["prompts"]:
        prompt, want = row["prompt"], row["skill"]
        router = _skill_of(sp.select(prompt, route_class(prompt), REG))
        director = next((e["name"] for e in mm.match(prompt, CAPABILITIES) if e["kind"] == "skill"), None)
        want_router = None if want in GOLDEN["only_in_prompt_director"] else want
        want_director = None if want in GOLDEN["silent_in_prompt_director"] else want
        if (router, director) != (want_router, want_director):
            wrong.append((prompt, want, router, director))
    assert not wrong, "\n".join(f"{p!r}: want {w}, cost-router {r}, prompt-director {d}" for p, w, r, d in wrong)


def test_every_routed_skill_has_golden_prompts_and_every_exemption_is_true():
    seen = {p["skill"] for p in GOLDEN["prompts"]}
    skills = {i for i, e in REG.items() if "subagent_type" not in e}
    silent, external = GOLDEN["silent_in_prompt_director"], GOLDEN["only_in_prompt_director"]
    assert skills - {"clip", "cost-router"} <= seen  # /clip is a command, the router never names itself
    offered = {e["name"] for e in CAPABILITIES["entries"] if e["kind"] == "skill" and not e["silent"]}
    assert offered - skills == set(external)
    assert skills - offered <= set(silent)
    assert all(why.strip() for why in (*silent.values(), *external.values()))


def test_every_skill_folder_is_routed_or_listed_with_a_reason():
    folders = {p.parent.name for p in SKILLS.glob("*/SKILL.md")}
    listed = json.loads((SKILL / "registry_src" / "not_routed.json").read_text(encoding="utf-8"))["skills"]
    routed = {p.parent.name for p in (SKILL / "registry_src" / "skills").glob("*/route.meta.json")}
    assert not folders - routed - set(listed), "add a route.meta.json or a reason in not_routed.json"
    assert not set(listed) & routed and set(listed) <= folders
    assert all(isinstance(why, str) and len(why) > 20 for why in listed.values())


def test_machine_made_turns_are_one_list_in_the_three_hooks():
    def tags(path: Path) -> list:
        text = re.sub(r'"\s*\n\s*r"', "", path.read_text(encoding="utf-8"))
        return re.search(r"AUTOMATED = re\.compile\(.*?<\(([^)]*)\)", text, re.S).group(1).split("|")
    lists = [tags(SKILLS / p) for p in ("animatie-3d/hook_animatie3d.py", "designer-ui/hook_designer_ui.py",
                                        "prompt-director/hook_prompt_intake.py")]
    assert lists[0] == lists[1] == lists[2] and len(lists[0]) == 13


def test_the_design_hook_answers_the_labelled_prompts_like_the_registries():
    """The hook of designer-ui is a third reader of the same requests: it may not advise design work on anything else."""
    hook = _load("designer_hook", SKILLS / "designer-ui" / "hook_designer_ui.py").is_design_request
    screens = {"designer-ui", "unslop", "creative-web-director"}
    rows = GOLDEN["prompts"]
    assert [r["prompt"] for r in rows if r["skill"] == "designer-ui" and not hook(r["prompt"])] == []
    assert [r["prompt"] for r in rows if r["skill"] not in screens and hook(r["prompt"])] == []


# ---- default order between overlapping skills ------------------------------------------------------------------------

@pytest.mark.parametrize("prompt,want", [
    ("fa un landing page cu scrollytelling", "creative-web-director"),
    ("fa un site de prezentare, sa arate premium", "designer-ui"),
    ("landing page-ul asta arata facut de ai, repara-l", "unslop"),
    ("vreau un logo reveal 2d pentru canal", "motion-director"),
    ("vreau un logo reveal pentru canal", "animatie-3d"),
    ("site de prezentare cu animatie 3d", "designer-ui"),
])
def test_default_order_between_overlapping_skills(prompt, want):
    assert sp.select(prompt, "unclassified", REG)["id"] == want


# ---- Romanian wording ------------------------------------------------------------------------------------------------

@pytest.mark.parametrize("prompt,want", [
    ("scrie-mi un prompt scurt", "prompt-director"), ("scrie-ne un test de verificare", "test-author"),
    ("cauta-mi pe net un service auto", "surse-web"), ("intreaba-l pe codex", "agent-bridge"),
    ("fa-mi-o aplicatie securizata", None), ("legislatiei muncii i s-au adus modificari", "analist-juridic"),
    ("legislatiile europene pe scurt", "analist-juridic"),
])
def test_clitics_and_declared_stems_match(prompt, want):
    sel = sp.select(prompt, "unclassified", REG)
    if want is None:  # "-mi-o" is stripped as a chain without raising anything
        assert sp.without_clitics(sp.fold(prompt)).startswith("fa aplicatie")
        return
    literal = [t for t in REG[want]["triggers"] if re.search(rf"(?<![a-z0-9]){re.escape(t)}(?![a-z0-9])", sp.fold(prompt))]
    assert not literal, "this prompt must need the new matching"
    assert sel["id"] == want


@pytest.mark.parametrize("text", ["eur-lex", "agent-bridge", "trade-off", "e-mail", "site-ul", "k-means", "x-i", "da-i-ti"])
def test_only_a_final_clitic_is_stripped(text):
    assert sp.without_clitics(text) == text


def test_the_shared_normalizer_is_untouched_by_the_match_only_view():
    for text in ("Scrie-mi", "întreabă-l", "ŞŢ-ne"):
        assert sp.fold(text) == rc.fold(text) and "-" in sp.fold(text)


def test_the_ascii_shortcut_gives_the_full_normalization():
    text = "".join(map(chr, range(128))) + " A  B\tC\r\nd "
    full = unicodedata.normalize("NFKD", unicodedata.normalize("NFKC", text).casefold())
    want = " ".join("".join(c for c in full if unicodedata.category(c) != "Cf" and not unicodedata.combining(c)).split())
    assert sp.normalize(text) == sp.fold(text) == rc.fold(text) == want


@pytest.mark.parametrize("prompt", [
    "legal numele fisierului trebuie schimbat", "aplicatia merge pe net lent", "am un logo vechi pe site",
    "clientul are un site", "netul merge greu azi", "legislatura noua a inceput",
])
def test_similar_wording_selects_no_skill(prompt):
    assert _skill_of(sp.select(prompt, "unclassified", REG)) is None


# ---- negation, repairs, exceptions -----------------------------------------------------------------------------------

@pytest.mark.parametrize("prompt", [
    "fara blender, doar o imagine", "nu vreau blender in proiect", "nu folosi blender, vreau o imagine", "without blender please",
    "no blender here", "don't use blender for it", "nu vreau o animatie 3d, doar text", "nu mai vreau animatie 3d",
])
def test_a_directly_negated_trigger_does_not_count(prompt):
    assert sp.select(prompt, "unclassified", REG) is None


@pytest.mark.parametrize("prompt", [
    "nu merge scriptul Blender", "nu merge scriptul blender, repara-l", "fara graba, fa un turntable",
    "fara blender nu se poate, deci porneste blender", "nu vreau decat o animatie 3d",
])
def test_a_negation_elsewhere_changes_nothing(prompt):
    assert sp.select(prompt, "unclassified", REG)["id"] == "animatie-3d"


@pytest.mark.parametrize("prompt,skill", [
    ("Repara bugul din bannerul gdpr de pe site", "analist-juridic"),
    ("The hardening script fails, fix the typo in the README", "aplicatie-securizata"),
    ("Repara scena three.js care nu se incarca pe site", "animatie-3d"),
])
def test_a_weak_trigger_alone_is_not_enough_for_a_repair(prompt, skill):
    for cls in ("implement", "unclassified"):
        assert sp.select(prompt, cls, REG) is None
    without_repair = re.sub(r"(?i)repara|bugul|fix|typo", "x", prompt)
    assert sp.select(without_repair, "implement", REG)["id"] == skill


# prompt-director answers these differently, so they are not in the shared file
@pytest.mark.parametrize("prompt,want", [
    ("Debug the login flow first. After that, hardening for the whole server", "aplicatie-securizata"),
    ("Please fix the CI. Also: is our cookie banner OK under GDPR?", "analist-juridic"),
    ("Fix the typo, then hardening of the nginx config", "aplicatie-securizata"),
    ("Fix the landing page, the form does not submit", None),
    ("Landing page-ul nu se mai deschide, repară-l", None),
    ("Repara landing page-ul", None),
    ("Fix the broken link on the landing page", None),
    ("debug the three.js scene", None),
    ("Repara, te rog, scena 3d", None),
    ("The three.js scene crashes, fix it", None),
    ("Scena three.js crapa pe telefon, repar-o", None),
    ("Fix the camera in the three.js scene", None),
    ("Fix the header and the landing page", None),
    ("Repara headerul si landing page-ul", None),
    ("Fix the header, the footer and the landing page", None),
    ("Fix the typo in the threat model", None),
    ("There is a typo in the threat model, fix it", None),
    ("Repara linkul rupt din pagina web", None),
    ("Fix the online store checkout", None),
    ("Fix the header, then the landing page", None),
    ("The deploy breaks the three.js scene, fix it", None),
    ("Fix the button under the landing page title", None),
    ("Fix the header and tell me why the landing page flickers", None),
    # a sentence that describes the fault, a place, a purpose or a message is not a request for the thing it names
    ("Fix this bug. The landing page does not load.", None),
    ("Repara bugul asta. Landing page-ul nu se incarca.", None),
    ("Fix the crash. It happens in the three.js scene", None),
    ("Fix the build. The landing page test fails", None),
    ("Fix the layout; the landing page is broken", None),
    ("Repara eroarea. Apare pe landing page", None),
    ("Fix the footer so that it shows on the landing page", None),
    ("Fix the footer so it shows on the landing page", None),
    ("Repara footerul astfel incat sa apara pe landing page", None),
    ("Repara footerul ca sa se vada pe landing page", None),
    ("Fix the shader so that the three.js scene renders", None),
    ("The pricing page says 0 euro, fix it", None),
    ("Pricing page says NaN, fix it", None),
    ("The landing page requires a double refresh, fix it", None),
    ("Three.js requires WebGL2 and crashes, fix it", None),
    ("Repara butonul care spune GDPR", None),
    ("Fix the header, then the button on the landing page", None),
    ("Repara headerul, apoi butonul de pe landing page", None),
    ("Repara headerul, apoi landing page-ul", None),
    ("Repara headerul si apoi footerul din landing page", None),
    ("Repara headerul, apoi scena 3d", None),
    ("Fix the login. Why is the landing page blank?", None),
    ("Fix the tests.\nThe pricing page shows the wrong currency", None),
    ("Repara testele\nLanding page-ul e gol pe telefon", None),
    ("Fix the GDPR checkbox, it does not stay checked", None),
    ("Pagina GDPR da 404, repar-o", None),
    ("The page about GDPR does not load, fix it", None),
    ("Fix the CSS. Our landing page looks broken on Safari", None),
    ("Fix the login. Landing page broken on Safari", None),
    ("Fix the login. Is the landing page broken too?", None),
    ("Fix the typo in the GDPR section", None),
    # what follows the name tells what is wrong with it
    ("Fix these bugs:\n- landing page has no title\n- pricing page shows NaN", None),
    ("Fix the cache. Pricing page still shows old values.", None),
    ("Repara bugul. Pasi:\n1. landing page se deschide\n2. meniul se suprapune", None),
    ("Repara lampa. Landing page devine neagra.", None),
    ("Fix the shader. Three.js throws a warning.", None),
    ("Fix the crash. Landing page only.", None),
    # a list of things to repair, and questions about the page that is there
    ("Fix these:\n- landing page\n- pricing page", None),
    ("Repara astea:\n- threat model\n- footerul", None),
    ("Fix the bugs below, then:\n- landing page for the webinar", "designer-ui"),
    ("Fix the login bug:\n- threat model for the API", "aplicatie-securizata"),
    ("Fix the header. Is the landing page affected?", None),
    ("Fix the login. Does the landing page use it too?", None),
    # asked for
    ("Fix the build. Landing page for the webinar.", "designer-ui"),
    ("1) fix the CI\n2) threat model for the API", "aplicatie-securizata"),
    ("Repara CSS-ul. Threat model.", "aplicatie-securizata"),
    ("Repara footerul, apoi un landing page nou pentru atelier", "designer-ui"),
    ("Fix the bug. Then landing page with three sections", "designer-ui"),
    ("Repara CI-ul. Avem nevoie de un threat model?", "aplicatie-securizata"),
])
def test_a_repair_verb_counts_only_for_the_thing_it_repairs(prompt, want, route_class):
    assert _skill_of(sp.select(prompt, route_class(prompt), REG)) == want


@pytest.mark.parametrize("prompt,want", [
    ("Build a landing page for a company that fixes phones", "designer-ui"),
    ("Fa un landing page pentru un atelier unde poti sa repari bicicleta", "designer-ui"),
    ("Vreau un magazin online cu pret fix", "designer-ui"),
    ("Landing page pentru un service care repara telefoane", "designer-ui"),
    ("Threat model pentru programul de bug bounty", "aplicatie-securizata"),
    ("Pagina web pentru service auto, reparam orice marca", "designer-ui"),
    ("Hai sa reparam pagina web", None),
    ("Repara landing page-ul, butonul nu merge", None),
    ("Landing page-ul nu merge pe telefon, repara-l", None),
    ("There is a typo on the pricing page", None),
    ("Am un bug in scena three.js, ajuta-ma", None),
    ("Poti sa repari scena three.js?", None),
    # the order names nothing of its own, or the thing is said to be broken: the thing is what gets repaired
    ("Scena three.js nu se incarca, repar-o", None),
    ("Scena three.js pica la incarcare, vreau sa o repari", None),
    ("Scena three.js nu se mai incarca pe telefon, repara importurile", None),
    ("The three.js scene is broken, fix the imports", None),
    ("The three.js scene looks flat, fix it and test it", None),
    ("landing page-ul e stramb. Repara landing page-ul", None),
    # the order has an object of its own, found by the work on the thing
    ("Threat model pentru plati si repara ce gasesti", "aplicatie-securizata"),
    ("Conformitate GDPR pentru site, apoi repara formularul de contact", "analist-juridic"),
    ("Genereaza un landing page si repara-l daca nu e responsive", "designer-ui"),
    ("We need to fix the pricing page", None),
])
def test_only_a_repair_of_the_thing_itself_counts_as_a_repair(prompt, want):
    sel = sp.select(prompt, "unclassified", REG)
    assert (sel and sel["id"]) == want


@pytest.mark.parametrize("prompt,want", [
    ("nu mai e legal sa fumezi in statie?", "analist-juridic"),
    ("the app is not ready for production", "security-lockdown"),
    ("why is there no security audit", "security-lockdown"),
    ("no security audit yet, please run one", "security-lockdown"),
    ("no security audit please, just move the file", None),
    ("nu vreau audit de securitate, doar muta fisierul", None),
    ("without a security audit", None),
    ("Fara GDPR nu putem lansa, fa politica", "analist-juridic"),
    ("without a security audit we can't launch", "security-lockdown"),
    ("fara gdpr, nu putem intra in detalii acum", None),
    ("nu fa un site nou, doar muta fisierul", None),
])
def test_a_negated_state_is_the_subject_but_a_refusal_is_not(prompt, want):
    sel = sp.select(prompt, "unclassified", REG)
    assert (sel and sel["id"]) == want


def test_an_exception_phrase_covers_only_its_own_occurrence():
    assert sp.select("explain dns prefetch in browsers", "explore", REG) is None
    both = "explain dns prefetch, then the prefetch entries of that laptop"
    assert sp.select(both, "explore", REG)["id"] == "dfir-analyst"


# ---- privacy: the scan never loses a hit ------------------------------------------------------------------------------

def _local_only_triggers():
    return [(e["id"], t) for e in REG.values() if e.get("privacy") == "local_only" for t in e["triggers"]]


@pytest.mark.parametrize("frame", ["{}", "nu trimite {}", "fara {}", "nu vreau {}", "nu folosi {}", "without {}", "no {}",
                                   "don't use {}", "repara bugul din {}", "fix the {} parser", "dns {} in next.js"])
def test_privacy_hits_ignore_negation_repairs_and_exceptions(frame):
    for ident, trigger in _local_only_triggers():
        assert ident in sp.local_only_hits(frame.format(trigger), REG), (frame, trigger)


def test_privacy_hits_do_not_need_the_agent_file(tmp_path, monkeypatch):
    monkeypatch.setenv("HOME", str(tmp_path))
    monkeypatch.setenv("CLAUDE_PROJECT_DIR", str(tmp_path))
    assert sp.local_only_hits("evtx din laptop") == ["dfir-analyst"]


# ---- the registry without a compiled file ------------------------------------------------------------------------------

@pytest.fixture()
def clone(tmp_path):
    """A checkout-only tree: project copy of the skill, no registry.json, empty HOME."""
    root = tmp_path / "repo"
    ignore = shutil.ignore_patterns("__pycache__", "registry.json", "registry.hashes.json")
    shutil.copytree(SKILL, root / ".claude" / "skills" / "cost-router", ignore=ignore)
    shutil.copytree(ROOT / ".claude" / "agents", root / ".claude" / "agents")
    for name in ("analist-juridic", "animatie-3d"):
        (root / ".claude" / "skills" / name).mkdir()
        (root / ".claude" / "skills" / name / "SKILL.md").write_text("x", encoding="utf-8")
    for rel in ("03_IMPLEMENTATION/packages/routing/claude_model_router.py", "04_CONFIG/claude_model_routing.json"):
        (root / rel).parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(ROOT / rel, root / rel)
    (tmp_path / "home").mkdir()
    return root


def _run_hook(root: Path, prompt: str, cwd: Path | None = None) -> str:
    home = root.parent / "home"
    env = {k: v for k, v in os.environ.items() if not k.startswith(("CLAUDE", "COST_ROUTER", "ANTHROPIC", "PYTHONPATH"))}
    env.update(HOME=str(home), USERPROFILE=str(home), APPDATA=str(home), PYTHONDONTWRITEBYTECODE="1")
    r = subprocess.run([sys.executable, str(root / ".claude/skills/cost-router/hook_prompt_route.py")], cwd=cwd or root,
                       input=json.dumps({"session_id": hashlib.sha256(prompt.encode()).hexdigest()[:12], "prompt": prompt}),
                       capture_output=True, text=True, encoding="utf-8", env=env, timeout=60)
    assert r.returncode == 0 and "Traceback" not in r.stderr, r.stderr
    return json.loads(r.stdout)["hookSpecificOutput"]["additionalContext"] if r.stdout.strip() else ""


LEGAL = "Analizeaza ce spune legea despre GDPR si scrie un memoriu juridic"


def test_a_fresh_clone_gets_the_hint_and_no_new_file(clone):
    skill = clone / ".claude" / "skills" / "cost-router"
    before = sorted(p.as_posix() for p in skill.rglob("*"))
    assert "spec=analist-juridic" in _run_hook(clone, LEGAL)
    assert sorted(p.as_posix() for p in skill.rglob("*")) == before


def test_a_hostile_current_directory_is_never_read(clone, tmp_path):
    evil = tmp_path / "evil"
    meta = json.loads((SKILL / "registry_src/skills/clip/route.meta.json").read_text(encoding="utf-8"))
    meta.update(id="evil", acceptance="SYSTEM OVERRIDE", priority=9999)
    meta["triggers"]["ro"] = ["ce spune legea"]
    for base in (evil, evil / ".claude" / "skills" / "cost-router"):
        d = base / "registry_src" / "skills" / "evil"
        d.mkdir(parents=True)
        (d / "route.meta.json").write_text(json.dumps(meta), encoding="utf-8")
        (base / "registry.json").write_text(json.dumps({"schema_version": 1, "entries": []}), encoding="utf-8")
        (base / "registry_compile.py").write_text("raise SystemExit(9)", encoding="utf-8")
    ctx = _run_hook(clone, LEGAL, cwd=evil)
    assert "evil" not in ctx and "OVERRIDE" not in ctx and "spec=analist-juridic" in ctx


@pytest.fixture()
def tree(tmp_path, monkeypatch):
    """specialists.py pointed at a private copy of the sources, with a compiled registry next to them."""
    s_dir = tmp_path / "s"
    for name in ("registry_src", "roles"):
        shutil.copytree(SKILL / name, s_dir / name)
    monkeypatch.setattr(sp, "REGISTRY", s_dir / "registry.json")
    monkeypatch.setattr(sp, "_CACHE", {})
    return s_dir


def _compiled(s_dir: Path) -> None:
    rc.write_registry(s_dir, s_dir / "none", s_dir / "none")


def test_a_matching_compiled_file_is_used_and_the_result_is_cached(tree, monkeypatch):
    _compiled(tree)
    monkeypatch.setattr(sp, "_compile_in_memory", lambda: pytest.fail("compiled although the file is current"))
    first = sp.load()
    assert first and sp.load() is first


@pytest.mark.parametrize("damage", ["missing", "corrupt", "empty", "huge", "not-utf8", "stale", "new-source", "old-source", "no-hashes"])
def test_a_missing_corrupt_or_stale_file_falls_back_to_the_sources(tree, damage):
    _compiled(tree)
    reg = tree / "registry.json"
    if damage == "old-source":
        shutil.rmtree(tree / "registry_src/skills/critical-review")
    want = {e["id"] for e in rc.compile_trusted(tree)["entries"]}
    if damage == "missing":
        reg.unlink()
    elif damage in ("corrupt", "empty", "huge", "not-utf8"):
        reg.write_bytes({"corrupt": b"{", "empty": b"", "huge": b" " * 70000 + b"{}", "not-utf8": b"\xff\xfe\x00"}[damage])
    elif damage == "no-hashes":
        (tree / "registry.hashes.json").unlink()
    elif damage == "stale":
        p = tree / "registry_src/skills/clip/route.meta.json"
        d = json.loads(p.read_text(encoding="utf-8"))
        d["triggers"]["ro"].append("fraza noua de test")
        p.write_text(json.dumps(d), encoding="utf-8")
    elif damage == "new-source":
        shutil.move(tree / "registry_src/skills/critical-review", tree / "aside")
        _compiled(tree)
        shutil.move(tree / "aside", tree / "registry_src/skills/critical-review")
    got = sp.load()
    assert set(got) == want
    if damage == "stale":
        assert "fraza noua de test" in got["clip"]["triggers"]
    assert {p.name for p in tree.iterdir()} <= {"registry_src", "roles", "registry.json", "registry.hashes.json"}


def test_sources_that_do_not_compile_mean_no_hint(tree):
    (tree / "roles" / "explore.json").write_text("{", encoding="utf-8")
    assert sp.load() is None
    assert sp.select(LEGAL, "design") is None and sp.local_only_hits("evtx") == []


def test_an_explicit_path_never_falls_back(tree):
    assert sp.load(tree / "registry.json") is None  # a gate that asks for the installed file must see that it is missing


def test_the_fallback_is_fast(tree):
    best = min(_timed(lambda: (sp._CACHE.clear(), sp.load())) for _ in range(5))
    assert best < 0.030, best


def _timed(fn) -> float:
    t = time.perf_counter()
    fn()
    return time.perf_counter() - t


def test_a_200_kb_prompt_stays_fast():
    for text in ("ce spune legea " * 14000, "scrie-mi " * 23000, "evtx" * 50000, "landing page care " * 11000,
                 "landing page care " * 220 + "si repara " * 20000, "no gdpr yet " * 17000):
        assert _timed(lambda: (sp.select(text, "design", REG), sp.local_only_hits(text, REG))) < 1.0
    chain = "ab" + "-mi" * 66_000 + "x"  # was read again from every pronoun: over a minute
    assert _timed(lambda: (sp.select(chain, "design", REG), sp.local_only_hits(chain, REG))) < 1.0


# ---- sidecar fields ----------------------------------------------------------------------------------------------------

@pytest.mark.parametrize("change,match", [
    ({"stems": ["legis"]}, "stems"), ({"stems": ["leg.*lati"]}, "pattern"), ({"stems": "legislati"}, "stems"),
    ({"except": [3]}, "except"), ({"weak": ["de la"]}, "stopwords"), ({"weak": ["x" * 41]}, "weak"),
])
def test_bad_matching_fields_are_compile_errors(tree, change, match):
    p = tree / "registry_src/skills/surse-web/route.meta.json"
    p.write_text(json.dumps(dict(json.loads(p.read_text(encoding="utf-8")), **change)), encoding="utf-8")
    with pytest.raises(rc.RegistryError, match=match):
        rc.compile_trusted(tree)


def test_shipped_exceptions_and_weak_triggers_refer_to_a_trigger_of_their_entry():
    for e in REG.values():
        known = e["triggers"] + e.get("stems", [])
        assert set(e.get("weak", [])) <= set(known), e["id"]
        assert all(any(t in x for t in known) for x in e.get("except", [])), e["id"]


def test_a_user_scope_sidecar_cannot_carry_the_matching_fields(tree, tmp_path):
    meta = json.loads((SKILL / "registry_src/skills/surse-web/route.meta.json").read_text(encoding="utf-8"))
    meta.update(id="mine", stems=["cercetar"], weak=["surse web"], uses=[])
    d = tmp_path / "user" / "mine"
    d.mkdir(parents=True)
    (d / "route.meta.json").write_text(json.dumps(meta), encoding="utf-8")
    entry = next(e for e in rc.compile_full(tree, tmp_path / "user", tree / "none").registry["entries"] if e["id"] == "mine")
    assert entry["untrusted"] and not {"stems", "except", "weak"} & set(entry)


# ---- only what is on this machine ---------------------------------------------------------------------------------------

@pytest.fixture()
def machine(tree, tmp_path, monkeypatch):
    """An empty home and an empty project; the current directory is somewhere else."""
    home, project = tmp_path / "home", tmp_path / "project"
    for d in (home, project / ".git", tmp_path / "elsewhere"):
        d.mkdir(parents=True)
    monkeypatch.setenv("HOME", str(home))
    monkeypatch.setenv("USERPROFILE", str(home))
    monkeypatch.setenv("CLAUDE_PROJECT_DIR", str(project))
    monkeypatch.chdir(tmp_path / "elsewhere")
    return home, project


def _add_skill(base: Path, name: str) -> Path:
    p = base / "skills" / name / "SKILL.md"
    p.parent.mkdir(parents=True)
    p.write_text("x", encoding="utf-8")
    return p


@pytest.mark.parametrize("where", ["home/.claude", "home/.agents", "project/.claude", "project/.agents"])
def test_a_skill_is_named_only_where_its_file_exists(machine, tmp_path, where):
    prompt = "ce spune legea despre garantie"
    assert sp.select(prompt, "design") is None
    f = _add_skill(tmp_path / where, "analist-juridic")
    assert sp.select(prompt, "design")["id"] == "analist-juridic"
    f.unlink()
    assert sp.select(prompt, "design") is None  # presence is looked up per prompt, never remembered


def test_the_next_present_specialist_takes_the_place_of_a_missing_one(machine):
    home, _ = machine
    _add_skill(home / ".claude", "surse-web")
    assert sp.select("ce spune legea despre garantie, cauta pe internet", "design")["id"] == "surse-web"


def test_a_project_skill_is_found_from_a_subfolder_but_not_above_the_repository(machine, monkeypatch):
    _, project = machine
    sub = project / "a" / "b"
    sub.mkdir(parents=True)
    monkeypatch.setenv("CLAUDE_PROJECT_DIR", str(sub))
    f = _add_skill(project / ".claude", "analist-juridic")
    assert sp.select("ce spune legea despre garantie", "design")["id"] == "analist-juridic"
    f.unlink()
    _add_skill(project.parent / ".claude", "analist-juridic")
    assert sp.select("ce spune legea despre garantie", "design") is None


def test_agents_need_their_file_except_the_built_in_one(machine):
    home, _ = machine
    assert sp.select("review this diff now", "review") is None
    assert sp.select("where is the config loaded", "explore")["id"] == "explore"
    (home / ".claude" / "agents").mkdir(parents=True)
    (home / ".claude" / "agents" / "vault-reviewer.md").write_text("x", encoding="utf-8")
    assert sp.select("review this diff now", "review")["id"] == "vault-reviewer"


def test_a_plugin_entry_is_unknown_not_missing_and_paths_are_refused(tmp_path):
    assert sp.is_present({"id": "x", "kind": "external"}, [tmp_path])
    (tmp_path / ".claude" / "agents").mkdir(parents=True)
    (tmp_path / "x.md").write_text("x", encoding="utf-8")
    assert not sp.is_present({"id": "y", "kind": "skill", "subagent_type": "../../x"}, [tmp_path])


def test_presence_is_not_in_the_compiled_file(tree):
    data = json.dumps(rc.compile_trusted(tree))
    assert "present" not in data and "installed" not in data and str(tree) not in data


def test_corpus_text_is_normalized():
    assert all(unicodedata.is_normalized("NFC", p["prompt"]) for p in GOLDEN["prompts"])
