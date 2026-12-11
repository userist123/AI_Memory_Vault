"""prompt-director capability candidates: registry generator, matcher, intake-hook block, SKILL.md contract.

Run from this folder: python -m pytest test_capabilities.py -q
The candidates are advisory input to the prompt compiler; nothing here grants or invokes anything.
"""
from __future__ import annotations

import importlib.util
import json
import os
import shutil
import subprocess
import sys
import time
from pathlib import Path


def _run_under_pytest():
    # Entry for 20_TESTS/test_user_skill_suites.py (python -I <file>, no user site, so no pytest here): re-run
    # this file under pytest in a child and print the unittest-style "Ran N tests" line that runner checks for.
    import re as _re
    import subprocess as _sp
    import tempfile as _tf
    _t = time.perf_counter()
    _base = _tf.mkdtemp(prefix="pd-cap-")
    try:
        _r = _sp.run([sys.executable, "-X", "utf8", "-B", "-m", "pytest", __file__, "-q", "-p", "no:cacheprovider",
                      "--basetemp", os.path.join(_base, "bt")],
                     capture_output=True, text=True, encoding="utf-8", errors="replace")
    finally:
        shutil.rmtree(_base, ignore_errors=True)
    print(_r.stdout + _r.stderr)
    _m = _re.search(r"(\d+) passed", _r.stdout)
    if _r.returncode == 0 and _m:
        print(f"Ran {_m.group(1)} tests in {time.perf_counter() - _t:.3f}s")
        print()
        print("OK")
    sys.exit(_r.returncode)

try:
    import pytest
except ImportError:  # the repo runner starts this file with -I (no user site); __main__ re-runs it under pytest
    _run_under_pytest()

SKILL = Path(__file__).resolve().parent
HOOK = SKILL / "hook_prompt_intake.py"
OVERRIDES = SKILL / "capabilities.overrides.json"
REGISTRY = SKILL / "capabilities.json"


def _load(name: str):
    sys.path.insert(0, str(SKILL / "lib"))
    try:
        spec = importlib.util.spec_from_file_location(f"pd_{name}", SKILL / "lib" / f"{name}.py")
        mod = importlib.util.module_from_spec(spec)
        sys.modules[spec.name] = mod
        spec.loader.exec_module(mod)
        return mod
    finally:
        sys.path.remove(str(SKILL / "lib"))


@pytest.fixture(scope="module")
def build_mod():
    return _load("build_capabilities")


@pytest.fixture(scope="module")
def mm():
    return _load("capability_match")


@pytest.fixture(scope="module")
def data(mm):
    return mm.load(REGISTRY)


def ids(mm, data, prompt: str, limit: int = 5) -> list[str]:
    return [e["id"] for e in mm.match(prompt, data, limit)]


# (prompt, expected ids). [] means no candidate at all. Every expected id must be among the candidates; a single
# expected id must be the best candidate.
CORPUS = [
    ("fă-mi o cerere către primărie", ["skill:document-uman"]),
    ("fa-mi o cerere catre primarie pentru autorizatie", ["skill:document-uman"]),
    ("redactează un memoriu pentru instanță", ["skill:document-uman"]),
    ("fă un raport în Excel cu vânzările", ["skill:document-uman"]),
    ("vreau un contract de prestări servicii în Word", ["skill:document-uman"]),
    ("scrie natural, să nu pară AI", ["skill:document-uman"]),
    ("scrie natural, sa nu para AI", ["skill:document-uman"]),
    ("fă-mi un document despre logo-ul nostru", ["skill:document-uman"]),
    ("write a document: word document pentru ofertă", ["skill:document-uman"]),
    ("ce spune legea despre concediul de odihnă", ["skill:analist-juridic", "skill:surse-web"]),
    ("ce spune legea despre concediul de odihna", ["skill:analist-juridic", "skill:surse-web"]),
    ("este legal să înregistrez apelurile angajaților?", ["skill:analist-juridic"]),
    ("ce prevede decizia CCR despre pensiile speciale", ["skill:analist-juridic"]),
    ("verifică conformitatea formularului cu GDPR", ["skill:analist-juridic"]),
    ("analyze the law on GDPR compliance", ["skill:analist-juridic"]),
    ("taie clipuri din streamul ăsta de pe youtube", ["skill:clips-kitty", "mcp:clips-kitty"]),
    ("taie clipuri din streamul asta de pe youtube", ["skill:clips-kitty", "mcp:clips-kitty"]),
    ("fă clipuri verticale din vod-ul de aseară", ["skill:clips-kitty", "mcp:clips-kitty"]),
    ("vreau shorts și reels din streamul de ieri", ["skill:clips-kitty", "mcp:clips-kitty"]),
    ("pot posta clipul pe tiktok?", ["skill:clips-kitty", "mcp:clips-kitty"]),
    ("make shorts from this stream și exportă clipul", ["skill:clips-kitty", "mcp:clips-kitty"]),
    ("fă un logo pentru firma mea", ["skill:logo-design"]),
    ("fa un logo pentru firma mea", ["skill:logo-design"]),
    ("am nevoie de o siglă și un favicon", ["skill:logo-design"]),
    ("ce face echipa mea pe hattrick", ["agent:hattrick-manager", "mcp:chrome-user"]),
    ("pregătește ordinele de meci pentru FC Scuipăndunare", ["agent:hattrick-manager", "mcp:chrome-user"]),
    ("analizează evtx-ul ăsta", ["agent:dfir-analyst"]),
    ("fă o analiză criminalistică pe jurnalele Windows", ["agent:dfir-analyst"]),
    ("testează aplicația ca un utilizator", ["skill:testare-aplicatie"]),
    ("testeaza aplicatia ca un utilizator", ["skill:testare-aplicatie"]),
    ("mergi prin toate meniurile și verifică că merge totul", ["skill:testare-aplicatie"]),
    ("curăță temporarele", ["skill:curatenie-temporare"]),
    ("curata temporarele", ["skill:curatenie-temporare"]),
    ("disc plin pe C, elibereaza spatiu", ["skill:curatenie-temporare"]),
    ("ce a șters curățenia azi-noapte?", ["skill:curatenie-temporare"]),
    ("fă un site pentru restaurant", ["skill:designer-ui", "mcp:ai-website-studio"]),
    ("fa un site pentru restaurant", ["skill:designer-ui", "mcp:ai-website-studio"]),
    ("fă-mi un landing page premium", ["skill:designer-ui"]),
    ("întreabă și codex", ["skill:agent-bridge", "mcp:agent-bridge"]),
    ("intreaba si codex ce zice", ["skill:agent-bridge", "mcp:agent-bridge"]),
    ("dă-mi a doua opinie de la gemini", ["skill:agent-bridge", "mcp:agent-bridge"]),
    ("construiește un server MCP securizat", ["skill:aplicatie-securizata"]),
    ("vreau funcția asta la noi, analizează aplicația", ["skill:aplicatie-securizata"]),
    ("fă o aplicație pentru gestiunea stocurilor, să fie protejată", ["skill:aplicatie-securizata"]),
    ("curăță interfața, gradient violet peste tot", ["skill:unslop"]),
    ("citește linkul https://exemplu.ro/pagina și rezumă", ["skill:surse-web", "mcp:fetch"]),
    ("caută pe internet prețul la motorină", ["skill:surse-web"]),
    ("cercetează ce spune ANAF despre TVA", ["skill:surse-web"]),
    ("ce scrie pe pagina asta https://exemplu.ro", ["mcp:fetch"]),
    ("pagina cere JavaScript, citește-o cu playwright", ["mcp:playwright"]),
    ("verifică consola și rulează Lighthouse pe pagina mea", ["mcp:chrome-devtools"]),
    ("run lighthouse și caută console errors", ["mcp:chrome-devtools"]),
    ("deschide proiectul în AI Website Studio", ["mcp:ai-website-studio"]),
    ("arată-mi pagina în chat, browser interactiv", ["mcp:chat-browser"]),
    ("fă deploy pe Vercel", ["mcp:vercel"]),
    ("generează un video cu Higgsfield cu vocea mea clonată", ["mcp:higgsfield"]),
    ("deschide fișierul Figma și extrage culorile", ["mcp:figma"]),
    ("fă o prezentare Gamma despre firma noastră", ["mcp:gamma"]),
    ("pune raportul în Google Drive", ["mcp:google-drive"]),
    ("folosește Chrome-ul meu logat pe pagina care cere login", ["mcp:chrome-user"]),
    ("logo animat pentru intro YouTube", ["skill:animatie-3d"]),
    ("invitație de nuntă cu RSVP", ["skill:invitatii-cinematice"]),
    # plain questions, substring traps, quoted or pasted text: no candidate
    ("ce oră e", []),
    ("mulțumesc, continuă", []),
    ("logout din cont", []),
    ("am făcut logout și login din nou", []),
    ("eclipse plugin", []),
    ("cum configurez eclipse pentru java", []),
    ("ce e un clipboard manager", []),
    ("ce face un eclipse de soare", []),
    ("în claude.ai din Chrome-ul meu logat deschide chatul", []),
    ("uite eroarea:\n```\nhattrick lighthouse clipuri din stream\n```\nce zici?", []),
    ("> fă un logo pentru firma mea\nce părere ai?", []),
    ("mesajul `testează aplicația ca un utilizator` apare în log", []),
]


def test_corpus_size_and_language_mix():
    assert len(CORPUS) >= 60
    assert sum(1 for p, e in CORPUS if not e) >= 8


@pytest.mark.parametrize("prompt,expected", CORPUS, ids=[f"{i:02d}" for i in range(len(CORPUS))])
def test_corpus(mm, data, prompt, expected):
    got = ids(mm, data, prompt)
    if not expected:
        assert got == [], (prompt, got)
        return
    for want in expected:
        assert want in got, (prompt, got)
    if len(expected) == 1:
        assert got[0] == expected[0], (prompt, got)


def test_candidates_are_capped_at_five_best_first(mm, data):
    big = ("hattrick lighthouse clipuri din stream cerere către primărie evtx logo curăță temporarele ce spune legea "
           "fă un site testează aplicația întreabă codex")
    got = mm.match(big, data)
    assert len(got) == 5
    assert [c["score"] for c in got] == sorted((c["score"] for c in got), reverse=True)
    assert len(mm.match(big, data, limit=2)) == 2
    for c in got:
        assert c["score"] >= mm.THRESHOLD and c["reason"]


def test_no_duplicate_candidates(mm, data):
    for prompt, _ in CORPUS:
        got = ids(mm, data, prompt)
        assert len(got) == len(set(got)), prompt
    ids_all = [e["id"] for e in data["entries"]]
    assert len(ids_all) == len(set(ids_all))


def test_phrase_outweighs_single_words(mm, data):
    assert mm.match("raport", data) == []  # one weak word is below the threshold
    assert mm.match("fă un raport", data)[0]["id"] == "skill:document-uman"


def test_fenced_code_inline_code_and_quotes_are_skipped(mm, data):
    text = "intro\n```py\nhattrick\n```\n~~~\nlogo\n~~~\n> citat hattrick\n  > alt citat\n`curăță temporarele` sfârșit"
    seen = mm.owner_text(text)
    for bad in ("hattrick", "logo", "temporarele"):
        assert bad not in seen
    assert "intro" in seen and "sfârșit" in seen
    assert "ghost" not in mm.owner_text("a\n```\nghost")  # an unterminated fence swallows the rest
    assert ids(mm, data, "ce vezi aici?\n```\nfă un logo pentru firma mea") == []


def test_diacritics_inflections_and_word_boundaries(mm):
    assert mm.tokens("Ședința țării ŞŢ") == ["sedinta", "tarii", "st"]
    assert mm._tok_match("clip", "clipuri") and mm._tok_match("clip", "clipurile")
    assert not mm._tok_match("clip", "eclipse") and not mm._tok_match("logo", "logout")
    assert mm._tok_match("lege", "legea") and not mm._tok_match("lege", "legendar")


def test_silent_entries_are_never_emitted_but_own_hook_ones_are(mm, data):
    by = {e["id"]: e for e in data["entries"]}
    silent = [e for e in data["entries"] if e["silent"]]
    assert {e["id"] for e in silent} >= {"agent:vault-worker", "agent:Explore", "skill:prompt-director",
                                         "agent:fable-executor"}
    for e in silent:
        for phrase in e["phrases"]:
            assert e["id"] not in ids(mm, data, " ".join(phrase) + " ceva", limit=40), e["id"]
    assert by["skill:designer-ui"]["own_hook"] and by["skill:animatie-3d"]["own_hook"]
    assert "skill:animatie-3d" in ids(mm, data, "logo animat pentru intro YouTube")


def test_precedence_rules_come_from_the_registry(mm, data):
    assert "skill:animatie-3d" not in ids(mm, data, "invitație de nuntă animată cu RSVP")
    assert "skill:clip" not in ids(mm, data, "fă clipuri din stream")  # clips-kitty covers /clip


def test_external_action_candidates_carry_the_confirmation_rule(mm, data):
    ext = {e["id"] for e in data["entries"] if e["risk"] == "external-action"}
    assert ext >= {"skill:clips-kitty", "mcp:clips-kitty", "mcp:chrome-user", "mcp:vercel", "agent:hattrick-manager",
                   "mcp:ai-website-studio", "mcp:agent-bridge", "mcp:higgsfield"}
    block = mm.format_block(mm.match("fă clipuri din stream și vezi echipa de pe hattrick", data))
    for name in ("clips-kitty", "hattrick-manager", "chrome-user"):
        part = block.split(name, 1)[1].split(";", 1)[0]
        assert "needs the owner's confirmation" in part, name
    safe = mm.format_block(mm.match("fă un logo pentru firma mea", data))
    assert "confirmation" not in safe and safe.startswith("prompt-director (capabilities): candidates")


def test_owner_rules_live_in_overrides_not_code(data):
    by = {e["id"]: e for e in data["entries"]}
    assert ["claude", "ai"] in by["mcp:chrome-user"]["negative"]  # never the logged-in Chrome for claude.ai
    assert "publicare" in by["skill:clips-kitty"]["note"]
    code = (SKILL / "lib" / "capability_match.py").read_text(encoding="utf-8").lower()
    assert "hattrick" not in code and "claude.ai" not in code


def test_candidates_never_include_plugin_or_router_skills(data):
    names = {e["id"] for e in data["entries"]}
    assert not {"skill:cost-router", "skill:synced", "skill:pdf", "skill:docx"} & names
    inventory = {
        "skill": ["agent-bridge", "analist-juridic", "animatie-3d", "aplicatie-securizata", "clip", "clips-kitty",
                  "curatenie-temporare", "designer-ui", "document-uman", "invitatii-cinematice", "logo-design",
                  "prompt-director", "surse-web", "testare-aplicatie", "unslop"],
        "agent": ["Explore", "check-runner", "dfir-analyst", "fable-consultant", "fable-executor", "hattrick-manager",
                  "test-author", "vault-reviewer", "vault-worker"],
        "mcp": ["agent-bridge", "clips-kitty", "ai-website-studio", "chrome-user", "chrome-devtools", "playwright",
                "fetch", "chat-browser", "desktop-commander"],
    }
    for kind, items in inventory.items():
        for n in items:
            assert f"{kind}:{n}" in names, f"{kind}:{n}"


# ---- generator ----
def test_generator_is_deterministic_and_checked(build_mod, tmp_path):
    a = build_mod.build(SKILL.parent, SKILL.parent.parent / "agents", OVERRIDES)
    b = build_mod.build(SKILL.parent, SKILL.parent.parent / "agents", OVERRIDES)
    assert a == b == REGISTRY.read_bytes()
    assert a.endswith(b"\n") and b"\r" not in a
    doc = json.loads(a)
    assert doc["entries"] == sorted(doc["entries"], key=lambda e: e["id"])
    assert len(doc["source_hash"]) == 64 and len(doc["overrides_hash"]) == 64
    assert build_mod.check(SKILL, strict=True) == ""
    # generation order of the source directories does not matter
    sk = tmp_path / "skills"
    (sk / "prompt-director").mkdir(parents=True)
    shutil.copy2(OVERRIDES, sk / "prompt-director" / "capabilities.overrides.json")
    for n in ("zeta", "alpha"):
        (sk / n).mkdir()
        (sk / n / "SKILL.md").write_text(f"---\nname: {n}\ndescription: >-\n  Skill {n}. More.\n---\n", encoding="utf-8")
    x = build_mod.build(sk, tmp_path / "agents", OVERRIDES)
    y = build_mod.build(sk, tmp_path / "agents", OVERRIDES)
    assert x == y
    assert {"skill:alpha", "skill:zeta"} <= {e["id"] for e in json.loads(x)["entries"]}


def test_overrides_are_validated(build_mod, tmp_path):
    bad = tmp_path / "o.json"
    for entry in ({"why": "w", "risk": "read", "surprise": 1}, {"why": "w", "risk": "root"},
                  {"why": "w" * 90, "risk": "read"}):
        bad.write_text(json.dumps({"schema": 1, "entries": {"mcp:x": entry}}), encoding="utf-8")
        with pytest.raises(ValueError):
            build_mod.load_overrides(bad)


def test_check_detects_missing_stale_and_tampered(build_mod, tmp_path):
    sd = tmp_path / "pd"
    sd.mkdir()
    shutil.copy2(OVERRIDES, sd / "capabilities.overrides.json")
    shutil.copy2(REGISTRY, sd / "capabilities.json")
    assert build_mod.check(sd) == ""
    (sd / "capabilities.json").write_text("{not json", encoding="utf-8")
    assert "registry" in build_mod.check(sd) or "does not build" in build_mod.check(sd)
    (sd / "capabilities.json").unlink()
    assert "missing" in build_mod.check(sd)
    shutil.copy2(REGISTRY, sd / "capabilities.json")
    ov = json.loads(OVERRIDES.read_text(encoding="utf-8"))
    ov["entries"]["skill:logo-design"]["why"] = "changed"
    (sd / "capabilities.overrides.json").write_text(json.dumps(ov, ensure_ascii=False), encoding="utf-8")
    assert "stale" in build_mod.check(sd)
    shutil.copy2(OVERRIDES, sd / "capabilities.overrides.json")
    doc = json.loads(REGISTRY.read_text(encoding="utf-8"))
    doc["entries"][0]["why"] = "tampered"
    (sd / "capabilities.json").write_text(json.dumps(doc, sort_keys=True, ensure_ascii=False, separators=(",", ":")) + "\n",
                                          encoding="utf-8")
    assert build_mod.check(sd) == ""  # non-strict accepts it ...
    (sd / "capabilities.json").write_text(json.dumps(doc, sort_keys=True, ensure_ascii=False, separators=(",", ":")) + "\n",
                                          encoding="utf-8")
    assert "differs" in build_mod.check(sd, SKILL.parent, SKILL.parent.parent / "agents", strict=True)


def test_registry_in_the_vault_is_current():
    r = subprocess.run([sys.executable, "-I", str(SKILL / "lib" / "build_capabilities.py"), "--check", "--strict"],
                       capture_output=True, text=True, timeout=60)
    assert r.returncode == 0, r.stdout + r.stderr


# ---- latency ----
def test_matcher_latency_under_150ms(mm):
    mm._CACHE.clear()
    worst = 0.0
    for p, _ in CORPUS:  # the first call loads the registry (cold), the rest reuse it
        t = time.perf_counter()
        mm.candidates_block(p, REGISTRY)
        worst = max(worst, time.perf_counter() - t)
    assert worst < 0.150, worst


def test_candidates_block_fails_open(mm, tmp_path):
    assert mm.candidates_block("fă un logo pentru firma mea", tmp_path / "missing.json") == ""
    bad = tmp_path / "bad.json"
    bad.write_text("{", encoding="utf-8")
    assert mm.candidates_block("fă un logo pentru firma mea", bad) == ""


# ---- the hook as a subprocess ----
def _run(hook: Path, prompt: str, timeout: float = 20) -> tuple[str, float]:
    env = dict(os.environ, PYTHONIOENCODING="utf-8")
    t = time.perf_counter()
    r = subprocess.run([sys.executable, "-I", str(hook)], input=json.dumps({"prompt": prompt}), capture_output=True,
                       text=True, timeout=timeout, env=env, encoding="utf-8")
    dt = time.perf_counter() - t
    assert r.returncode == 0, r.stderr
    return r.stdout, dt


def _ctx(out: str) -> str:
    return json.loads(out)["hookSpecificOutput"]["additionalContext"] if out.strip() else ""


@pytest.fixture(scope="module")
def hook_copy(tmp_path_factory):
    root = tmp_path_factory.mktemp("pd-hook") / "prompt-director"
    shutil.copytree(SKILL, root, ignore=shutil.ignore_patterns("__pycache__", ".pytest_cache"))
    return root / "hook_prompt_intake.py"


def _legacy_output(hook: Path) -> str:
    spec = importlib.util.spec_from_file_location("pd_hook_copy", hook)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    out = {"hookSpecificOutput": {"hookEventName": "UserPromptSubmit", "additionalContext": mod.CONTEXT}}
    return json.dumps(out, ensure_ascii=False) + "\n"


def test_hook_appends_candidates_to_the_intake_line(hook_copy):
    out, _ = _run(hook_copy, "fă-mi o cerere către primărie pentru autorizația de construire")
    ctx = _ctx(out)
    legacy = json.loads(_legacy_output(hook_copy))["hookSpecificOutput"]["additionalContext"]
    assert ctx.startswith(legacy + " prompt-director (capabilities): candidates")
    assert "skill document-uman" in ctx and ctx.count("prompt-director (capabilities)") == 1
    assert out.count("\n") == 1  # still exactly one JSON line


def test_hook_output_unchanged_when_there_are_no_candidates(hook_copy):
    legacy = _legacy_output(hook_copy)
    for p in ("vreau să explici cum funcționează sortarea rapidă în detaliu",
              "te rog schimbă culoarea butonului din antet în albastru",
              "poți să explici această eroare din jurnal?\n```\nhattrick FC Scuipăndunare clipuri din stream\n```",
              "repară logout-ul din aplicație acum, te rog"):
        out, _ = _run(hook_copy, p)
        assert out == legacy, p
    for p in ("ce oră e acum la Londra", "ok", "/clip https://youtu.be/x"):
        assert _run(hook_copy, p)[0] == ""  # non-task prompts: no intake, no candidates


def test_hook_survives_a_broken_or_missing_registry(hook_copy):
    legacy = _legacy_output(hook_copy)
    reg = hook_copy.parent / "capabilities.json"
    good = reg.read_bytes()
    prompt = "fă-mi o cerere către primărie pentru autorizația de construire"
    try:
        reg.write_text("{broken", encoding="utf-8")
        assert _run(hook_copy, prompt)[0] == legacy
        reg.write_text(json.dumps({"entries": [{"id": 1}]}), encoding="utf-8")
        assert _run(hook_copy, prompt)[0] == legacy
        reg.unlink()
        assert _run(hook_copy, prompt)[0] == legacy
        (hook_copy.parent / "lib" / "capability_match.py").write_text("raise RuntimeError('boom')", encoding="utf-8")
        reg.write_bytes(good)
        assert _run(hook_copy, prompt)[0] == legacy
    finally:
        reg.write_bytes(good)
        shutil.copy2(SKILL / "lib" / "capability_match.py", hook_copy.parent / "lib" / "capability_match.py")


def test_hook_pasted_content_does_not_trigger(hook_copy):
    legacy = _legacy_output(hook_copy)
    p = "poți să rezumi?\n<pasted_content id=1>hattrick FC Scuipăndunare clipuri din stream fă un logo</pasted_content id=1>"
    assert _run(hook_copy, p)[0] == legacy


def test_hook_wall_time_under_150ms(hook_copy):
    prompt = "taie clipuri din streamul ăsta de pe youtube și fă-mi o cerere către primărie"
    _run(hook_copy, prompt)  # warm the file cache
    times = sorted(_run(hook_copy, prompt)[1] for _ in range(9))
    # whole process, interpreter start included; the best of 9 is the noise-resistant figure on a busy PC
    assert times[0] < 0.150, times
    assert "capabilities" in _ctx(_run(hook_copy, prompt)[0])


# ---- SKILL.md contract ----
def test_skill_md_task_template_has_the_capabilities_block():
    text = (SKILL / "SKILL.md").read_text(encoding="utf-8")
    a = text.index("## 3. The TASK PROMPT")
    b = text.index("## 4.")
    section3 = text[a:b]
    assert "**Capabilities**" in section3 and "model/effort" in section3
    for word in ("Skill tool", "confirmation", "Rejected:", "external-action"):
        assert word in section3 or word in text[text.index("## 6."):], word
    s6 = text[text.index("## 6."):text.index("## 7.")]
    assert "capabilities.json" in s6 and "prompt-director (capabilities)" in s6
    assert "named" in s6 or "names the" in s6  # the Romanian summary names the chosen capabilities
    assert "build_capabilities.py" in s6


# ---- round-2 fixes ----
def _names(mm, prompt):
    return {f"{e['kind']}:{e['name']}" for e in mm.match(prompt, mm.load(REGISTRY))}


def test_designer_ui_survives_the_word_video(mm):
    got = _names(mm, "Fă-mi un landing page pentru sala de sport cu un video în hero")
    assert "skill:designer-ui" in got, got


def test_a_moment_is_not_a_clip(mm):
    got = _names(mm, "Asteapta o clipa, apoi porneste din nou serverul de stream local")
    assert not any("clips-kitty" in g for g in got), got


def test_dfir_agent_is_deliberately_not_silent(mm):
    assert "agent:dfir-analyst" in _names(mm, "Analizează jurnalul de evenimente evtx")


def test_block_never_cuts_an_entry_and_keeps_the_external_note(mm):
    cands = [{"kind": "mcp", "name": f"x{i}", "why": "w" * 120, "risk": "external-action"} for i in range(5)]
    block = mm.format_block(cands)
    assert len(block) <= mm.MAX_BLOCK
    assert block.count("mcp x") == block.count(mm.EXTERNAL_NOTE) >= 1
    assert not block.endswith(("w", "w)"))


def test_skill_md_section4_checks_capabilities_and_item5_has_no_tools():
    text = (SKILL / "SKILL.md").read_text(encoding="utf-8")
    s3 = text[text.index("## 3. The TASK PROMPT"):text.index("## 4.")]
    item5 = s3[s3.index("5. **"):s3.index("6. **")]
    assert "item 9" in item5 and "which tools/skills" not in item5
    s4 = text[text.index("## 4."):text.index("## 5.")]
    assert "Capabilities block" in s4

