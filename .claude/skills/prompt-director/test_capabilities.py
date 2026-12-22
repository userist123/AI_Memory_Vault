"""prompt-director capability candidates: registry generator, matcher, intake-hook block, SKILL.md contract.

Run from any folder: python -I test_capabilities.py (stdlib unittest, the same contract as the other skill
self-tests that 20_TESTS/test_user_skill_suites.py runs in CI; pytest also collects it).
The candidates are advisory input to the prompt compiler; nothing here grants or invokes anything.
"""
from __future__ import annotations

import importlib.util
import json
import os
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path

SKILL = Path(__file__).resolve().parent
HOOK = SKILL / "hook_prompt_intake.py"
OVERRIDES = SKILL / "capabilities.overrides.json"
REGISTRY = SKILL / "capabilities.json"
IN_VAULT = (SKILL.parents[2] / "20_TESTS").is_dir() and (SKILL.parents[2] / ".git").exists()
NOT_VAULT = "skill is not inside a vault checkout (no 20_TESTS sibling / .git ancestor): vault-only check"
VAULT_AGENTS = SKILL.parent.parent / "agents"  # the agents cost-router installs and routes
# the subagents cost-router installs and routes (cost-router/install.py); its line already names them, so they are
# never capability candidates. The owner's own agents (hattrick-manager) are not routed and stay candidates.
COST_ROUTER_AGENTS = frozenset({"Explore", "check-runner", "dfir-analyst", "fable-consultant", "fable-executor",
                                "test-author", "vault-reviewer", "vault-worker", "workflow-step"})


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


build_mod = _load("build_capabilities")
mm = _load("capability_match")
data = mm.load(REGISTRY)


def ids(prompt: str, limit: int = 5) -> list[str]:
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
    # dfir-analyst is routed by cost-router, so it is never a candidate (the cost-router line covers it)
    ("analizează evtx-ul ăsta", []),
    ("fă o analiză criminalistică pe jurnalele Windows", []),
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
    ("Fă un clip din stream acum, într-o clipă", ["skill:clips-kitty", "mcp:clips-kitty"]),
    ("Fă un landing page cu clipuri din evenimentul nostru", ["skill:designer-ui", "skill:clips-kitty"]),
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


class TmpDirCase(unittest.TestCase):
    """Gives each test a fresh `self.tmp` directory, removed afterwards."""

    def setUp(self):
        self._td = tempfile.TemporaryDirectory(prefix="pd-cap-")
        self.tmp = Path(self._td.name)

    def tearDown(self):
        self._td.cleanup()


class CorpusTests(unittest.TestCase):
    def test_corpus_size_and_language_mix(self):
        self.assertGreaterEqual(len(CORPUS), 60)
        self.assertGreaterEqual(sum(1 for p, e in CORPUS if not e), 8)

    def test_corpus(self):
        for i, (prompt, expected) in enumerate(CORPUS):
            with self.subTest(i=i, prompt=prompt):
                got = ids(prompt)
                if not expected:
                    self.assertEqual(got, [], (prompt, got))
                    continue
                for want in expected:
                    self.assertIn(want, got, (prompt, got))
                if len(expected) == 1:
                    self.assertEqual(got[0], expected[0], (prompt, got))


class MatcherTests(unittest.TestCase):
    def test_candidates_are_capped_at_five_best_first(self):
        big = ("hattrick lighthouse clipuri din stream cerere către primărie evtx logo curăță temporarele ce spune legea "
               "fă un site testează aplicația întreabă codex")
        got = mm.match(big, data)
        self.assertEqual(len(got), 5)
        self.assertEqual([c["score"] for c in got], sorted((c["score"] for c in got), reverse=True))
        self.assertEqual(len(mm.match(big, data, limit=2)), 2)
        for c in got:
            self.assertTrue(c["score"] >= mm.THRESHOLD and c["reason"])

    def test_no_duplicate_candidates(self):
        for prompt, _ in CORPUS:
            got = ids(prompt)
            self.assertEqual(len(got), len(set(got)), prompt)
        ids_all = [e["id"] for e in data["entries"]]
        self.assertEqual(len(ids_all), len(set(ids_all)))

    def test_phrase_outweighs_single_words(self):
        self.assertEqual(mm.match("raport", data), [])  # one weak word is below the threshold
        self.assertEqual(mm.match("fă un raport", data)[0]["id"], "skill:document-uman")

    def test_fenced_code_inline_code_and_quotes_are_skipped(self):
        text = "intro\n```py\nhattrick\n```\n~~~\nlogo\n~~~\n> citat hattrick\n  > alt citat\n`curăță temporarele` sfârșit"
        seen = mm.owner_text(text)
        for bad in ("hattrick", "logo", "temporarele"):
            self.assertNotIn(bad, seen)
        self.assertTrue("intro" in seen and "sfârșit" in seen)
        self.assertNotIn("ghost", mm.owner_text("a\n```\nghost"))  # an unterminated fence swallows the rest
        self.assertEqual(ids("ce vezi aici?\n```\nfă un logo pentru firma mea"), [])

    def test_diacritics_inflections_and_word_boundaries(self):
        self.assertEqual(mm.tokens("Ședința țării ŞŢ"), ["sedinta", "tarii", "st"])
        self.assertTrue(mm._tok_match("clip", "clipuri") and mm._tok_match("clip", "clipurile"))
        self.assertTrue(not mm._tok_match("clip", "eclipse") and not mm._tok_match("logo", "logout"))
        self.assertTrue(mm._tok_match("lege", "legea") and not mm._tok_match("lege", "legendar"))

    def test_silent_entries_are_never_emitted_but_own_hook_ones_are(self):
        by = {e["id"]: e for e in data["entries"]}
        silent = [e for e in data["entries"] if e["silent"]]
        self.assertGreaterEqual({e["id"] for e in silent}, {"agent:vault-worker", "agent:Explore",
                                                           "skill:prompt-director", "agent:fable-executor"})
        for e in silent:
            for phrase in e["phrases"]:
                self.assertNotIn(e["id"], ids(" ".join(phrase) + " ceva", limit=40), e["id"])
        self.assertTrue(by["skill:designer-ui"]["own_hook"] and by["skill:animatie-3d"]["own_hook"])
        self.assertIn("skill:animatie-3d", ids("logo animat pentru intro YouTube"))

    def test_precedence_rules_come_from_the_registry(self):
        self.assertNotIn("skill:animatie-3d", ids("invitație de nuntă animată cu RSVP"))
        self.assertNotIn("skill:clip", ids("fă clipuri din stream"))  # clips-kitty covers /clip

    def test_external_action_candidates_carry_the_confirmation_rule(self):
        ext = {e["id"] for e in data["entries"] if e["risk"] == "external-action"}
        self.assertGreaterEqual(ext, {"skill:clips-kitty", "mcp:clips-kitty", "mcp:chrome-user", "mcp:vercel",
                                      "agent:hattrick-manager", "mcp:ai-website-studio", "mcp:agent-bridge",
                                      "mcp:higgsfield"})
        block = mm.format_block(mm.match("fă clipuri din stream și vezi echipa de pe hattrick", data))
        for name in ("clips-kitty", "hattrick-manager", "chrome-user"):
            part = block.split(name, 1)[1].split(";", 1)[0]
            self.assertIn("needs the owner's confirmation", part, name)
        safe = mm.format_block(mm.match("fă un logo pentru firma mea", data))
        self.assertTrue("confirmation" not in safe and safe.startswith("prompt-director (capabilities): candidates"))

    def test_owner_rules_live_in_overrides_not_code(self):
        by = {e["id"]: e for e in data["entries"]}
        self.assertIn(["claude", "ai"], by["mcp:chrome-user"]["veto"])  # never the logged-in Chrome for claude.ai
        self.assertEqual(by["mcp:chrome-user"]["negative"], [])  # a hard rule, not a score penalty
        self.assertIn("publicare", by["skill:clips-kitty"]["note"])
        code = (SKILL / "lib" / "capability_match.py").read_text(encoding="utf-8").lower()
        self.assertTrue("hattrick" not in code and "claude.ai" not in code)

    def test_candidates_never_include_plugin_or_router_skills(self):
        names = {e["id"] for e in data["entries"]}
        self.assertFalse({"skill:cost-router", "skill:synced", "skill:pdf", "skill:docx"} & names)
        inventory = {
            "skill": ["agent-bridge", "analist-juridic", "animatie-3d", "aplicatie-securizata", "clip", "clips-kitty",
                      "curatenie-temporare", "designer-ui", "document-uman", "invitatii-cinematice", "logo-design",
                      "prompt-director", "surse-web", "testare-aplicatie", "unslop"],
            "agent": ["Explore", "check-runner", "dfir-analyst", "fable-consultant", "fable-executor",
                      "hattrick-manager", "test-author", "vault-reviewer", "vault-worker", "workflow-step"],
            "mcp": ["agent-bridge", "clips-kitty", "ai-website-studio", "chrome-user", "chrome-devtools", "playwright",
                    "fetch", "chat-browser", "desktop-commander"],
        }
        for kind, items in inventory.items():
            for n in items:
                self.assertIn(f"{kind}:{n}", names, f"{kind}:{n}")


# ---- generator ----
class GeneratorTests(TmpDirCase):
    def test_generator_is_deterministic_and_checked(self):
        a = build_mod.build(SKILL.parent, VAULT_AGENTS, OVERRIDES)
        b = build_mod.build(SKILL.parent, VAULT_AGENTS, OVERRIDES)
        self.assertEqual(a, b)
        self.assertTrue(a.endswith(b"\n") and b"\r" not in a)
        doc = json.loads(a)
        self.assertEqual(doc["entries"], sorted(doc["entries"], key=lambda e: e["id"]))
        self.assertTrue(len(doc["source_hash"]) == 64 and len(doc["overrides_hash"]) == 64)
        # generation order of the source directories does not matter
        sk = self.tmp / "skills"
        (sk / "prompt-director").mkdir(parents=True)
        shutil.copy2(OVERRIDES, sk / "prompt-director" / "capabilities.overrides.json")
        for n in ("zeta", "alpha"):
            (sk / n).mkdir()
            (sk / n / "SKILL.md").write_text(f"---\nname: {n}\ndescription: >-\n  Skill {n}. More.\n---\n",
                                             encoding="utf-8")
        x = build_mod.build(sk, self.tmp / "agents", OVERRIDES)
        y = build_mod.build(sk, self.tmp / "agents", OVERRIDES)
        self.assertEqual(x, y)
        self.assertLessEqual({"skill:alpha", "skill:zeta"}, {e["id"] for e in json.loads(x)["entries"]})

    @unittest.skipUnless(IN_VAULT, NOT_VAULT)
    def test_generator_output_equals_the_shipped_registry(self):
        self.assertEqual(build_mod.build(SKILL.parent, VAULT_AGENTS, OVERRIDES), REGISTRY.read_bytes())
        self.assertEqual(build_mod.check(SKILL, strict=True), "")

    def test_overrides_are_validated(self):
        bad = self.tmp / "o.json"
        for entry in ({"why": "w", "risk": "read", "surprise": 1}, {"why": "w", "risk": "root"},
                      {"why": "w" * 90, "risk": "read"}):
            bad.write_text(json.dumps({"schema": 1, "entries": {"mcp:x": entry}}), encoding="utf-8")
            with self.assertRaises(ValueError):
                build_mod.load_overrides(bad)

    def test_check_detects_missing_stale_and_tampered(self):
        sd = self.tmp / "pd"
        sd.mkdir()
        shutil.copy2(OVERRIDES, sd / "capabilities.overrides.json")
        shutil.copy2(REGISTRY, sd / "capabilities.json")
        self.assertEqual(build_mod.check(sd), "")
        (sd / "capabilities.json").write_text("{not json", encoding="utf-8")
        self.assertTrue("registry" in build_mod.check(sd) or "does not build" in build_mod.check(sd))
        (sd / "capabilities.json").unlink()
        self.assertIn("missing", build_mod.check(sd))
        shutil.copy2(REGISTRY, sd / "capabilities.json")
        ov = json.loads(OVERRIDES.read_text(encoding="utf-8"))
        ov["entries"]["skill:logo-design"]["why"] = "changed"
        (sd / "capabilities.overrides.json").write_text(json.dumps(ov, ensure_ascii=False), encoding="utf-8")
        self.assertIn("stale", build_mod.check(sd))
        shutil.copy2(OVERRIDES, sd / "capabilities.overrides.json")
        doc = json.loads(REGISTRY.read_text(encoding="utf-8"))
        doc["entries"][0]["why"] = "tampered"
        (sd / "capabilities.json").write_text(
            json.dumps(doc, sort_keys=True, ensure_ascii=False, separators=(",", ":")) + "\n", encoding="utf-8")
        self.assertEqual(build_mod.check(sd), "")  # non-strict accepts it ...
        self.assertIn("differs", build_mod.check(sd, self.tmp / "no-skills", self.tmp / "no-agents", strict=True))

    @unittest.skipUnless(IN_VAULT, NOT_VAULT)
    def test_registry_in_the_vault_is_current(self):
        r = subprocess.run([sys.executable, "-I", str(SKILL / "lib" / "build_capabilities.py"), "--check", "--strict"],
                           capture_output=True, text=True, timeout=60)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)


# ---- local registry (installed sources differ from the vault build) ----
local_mod = _load("local_registry") if (SKILL / "lib" / "local_registry.py").exists() else None
EXTRA_PROMPT = "fă-mi un tablou cu zorzoane și un afis cu zorzoane"


def _write_skill(skills: Path, name: str, desc: str) -> None:
    (skills / name).mkdir(parents=True, exist_ok=True)
    (skills / name / "SKILL.md").write_text(f"---\nname: {name}\ndescription: {desc}\n---\nbody\n", encoding="utf-8")


class LocalRegistryTests(TmpDirCase):
    """Installed layout: <tmp>/skills/prompt-director (a copy) next to an extra skill; stale shipped registry."""

    def setUp(self):
        super().setUp()
        self.skills = self.tmp / "skills"
        self.skill = self.skills / "prompt-director"
        shutil.copytree(SKILL, self.skill, ignore=shutil.ignore_patterns("__pycache__", ".pytest_cache"))
        self.cache = self.tmp / "home" / "prompt-director.capabilities.json"
        self.agents = self.tmp / "agents"
        self.env = {"PROMPT_DIRECTOR_LOCAL": "1", "PROMPT_DIRECTOR_CACHE": str(self.cache),
                    "PROMPT_DIRECTOR_AGENTS_DIR": str(self.agents)}
        # shipped registry = a build of exactly this skills dir, so it matches until a skill is added
        (self.skill / "capabilities.json").write_bytes(
            build_mod.build(self.skills, self.agents, self.skill / "capabilities.overrides.json"))
        _write_skill(self.skills, "zorzoane-tool", 'Makes zorzoane. Use for "tablou cu zorzoane" and "afis cu zorzoane" requests.')

    def _hook(self, prompt=EXTRA_PROMPT):
        return _ctx(_run(self.skill / "hook_prompt_intake.py", prompt, env_extra=self.env)[0])

    def test_stale_shipped_registry_extra_skill_is_selected_via_cache(self):
        self.assertFalse(self.cache.exists())
        self.assertIn("zorzoane-tool", self._hook())
        self.assertTrue(self.cache.is_file())
        doc = json.loads(self.cache.read_text(encoding="utf-8"))
        self.assertIn("skill:zorzoane-tool", {e["id"] for e in doc["entries"]})
        # second call: cache is valid, nothing is rebuilt (mtime unchanged)
        before = self.cache.stat().st_mtime_ns
        self.assertIn("zorzoane-tool", self._hook())
        self.assertEqual(self.cache.stat().st_mtime_ns, before)

    def test_matching_hash_uses_shipped_file_and_writes_no_cache(self):
        shutil.rmtree(self.skills / "zorzoane-tool")
        self.assertEqual(local_mod.registry_path(self.skill, self.skills, self.agents, self.cache),
                         self.skill / "capabilities.json")
        self._hook()
        self.assertFalse(self.cache.exists())

    def test_cache_is_rebuilt_when_its_hash_differs(self):
        self.assertIn("zorzoane-tool", self._hook())
        _write_skill(self.skills, "zorzoane-tool", 'Makes zorzoane and more. Use for "tablou cu zorzoane" and "afis cu zorzoane" requests.')
        want = build_mod.installed_source_hash(self.skills, self.agents, self.skill / "capabilities.overrides.json")
        self.assertNotEqual(json.loads(self.cache.read_text(encoding="utf-8"))["source_hash"], want)
        self.assertIn("zorzoane-tool", self._hook())
        self.assertEqual(json.loads(self.cache.read_text(encoding="utf-8"))["source_hash"], want)

    def test_broken_frontmatter_falls_back_to_shipped_file(self):
        (self.skills / "zorzoane-tool" / "SKILL.md").write_bytes(b"---\nname: x\ndescription: \xff\xfe\x00bad\n---\n")
        got = local_mod.registry_path(self.skill, self.skills, self.agents, self.cache)
        self.assertEqual(got, self.skill / "capabilities.json")
        self.assertFalse(self.cache.exists())
        self.assertNotIn("zorzoane-tool", self._hook())  # hook does not crash, shipped file has no such skill

    def test_builder_exception_falls_back_to_shipped_file(self):
        (self.skill / "lib" / "build_capabilities.py").write_text("raise RuntimeError('boom')", encoding="utf-8")
        self.assertEqual(local_mod.registry_path(self.skill, self.skills, self.agents, self.cache),
                         self.skill / "capabilities.json")
        self.assertNotIn("zorzoane-tool", self._hook())
        self.assertFalse(self.cache.exists())

    def test_oversized_or_hostile_frontmatter_is_bounded(self):
        _write_skill(self.skills, "zorzoane-tool", "Makes zorzoane. " + "x" * 200000)
        reg = local_mod.registry_path(self.skill, self.skills, self.agents, self.cache)
        entry = next(e for e in json.loads(reg.read_text(encoding="utf-8"))["entries"] if e["id"] == "skill:zorzoane-tool")
        self.assertLessEqual(len(entry["why"]), build_mod.MAX_WHY)

    def test_time_budget_falls_back_to_shipped_file(self):
        (self.skill / "lib" / "build_capabilities.py").write_text(
            (SKILL / "lib" / "build_capabilities.py").read_text(encoding="utf-8") +
            "\n_orig = installed_source_hash\ndef installed_source_hash(*a):\n    import time; time.sleep(3)\n    return _orig(*a)\n",
            encoding="utf-8")
        t = time.perf_counter()
        got = local_mod.registry_path(self.skill, self.skills, self.agents, self.cache, budget=0.3)
        self.assertLess(time.perf_counter() - t, 2)
        self.assertEqual(got, self.skill / "capabilities.json")

    def test_cache_write_is_atomic(self):
        self.assertIn("zorzoane-tool", self._hook())
        self.assertEqual([p.name for p in self.cache.parent.iterdir()], [self.cache.name])  # no temp left behind
        calls = []
        real = os.replace
        os.replace = lambda a, b: (calls.append((Path(a), Path(b))), real(a, b))[1]
        try:
            local_mod._write_atomic(self.cache, b"{}")
        finally:
            os.replace = real
        self.assertEqual(len(calls), 1)
        self.assertEqual(calls[0][1], self.cache)
        self.assertNotEqual(calls[0][0], self.cache)  # written to a temp name first, then replaced
        # a failed write leaves the old cache intact and no temp file
        def boom(a, b):
            raise OSError("disk")
        os.replace = boom
        try:
            with self.assertRaises(OSError):
                local_mod._write_atomic(self.cache, b"new")
        finally:
            os.replace = real
        self.assertEqual(self.cache.read_bytes(), b"{}")
        self.assertEqual([p.name for p in self.cache.parent.iterdir()], [self.cache.name])

    def test_veto_still_wins_in_the_cache_path(self):
        ok = self._hook("fă-mi ceva în Chrome-ul meu logat pe hattrick, te rog")
        self.assertIn("chrome-user", ok)
        self.assertTrue(self.cache.is_file())  # served from the cache
        vetoed = self._hook("fă-mi ceva în Chrome-ul meu logat pe claude.ai, te rog")
        self.assertNotIn("chrome-user", vetoed)
        pasted = self._hook('fă-mi ceva în Chrome-ul meu logat\n<pasted_content id="a">claude.ai</pasted_content id="a">')
        self.assertNotIn("chrome-user", pasted)

    def test_cache_from_an_older_builder_is_rebuilt(self):
        self.assertIn("zorzoane-tool", self._hook())
        doc = json.loads(self.cache.read_text(encoding="utf-8"))
        self.assertTrue(doc.get("builder_hash"))
        # simulate a cache built by an older builder: same source_hash, stale builder_hash, no vetoes
        doc["builder_hash"] = "stale"
        for e in doc["entries"]:
            e["veto"] = []
        self.cache.write_text(json.dumps(doc), encoding="utf-8")
        vetoed = self._hook("fă-mi ceva în Chrome-ul meu logat pe claude.ai, te rog")
        self.assertNotIn("chrome-user", vetoed)
        fresh = json.loads(self.cache.read_text(encoding="utf-8"))
        self.assertNotEqual(fresh["builder_hash"], "stale")

    def test_cache_without_builder_hash_is_rebuilt(self):
        self.assertIn("zorzoane-tool", self._hook())
        doc = json.loads(self.cache.read_text(encoding="utf-8"))
        del doc["builder_hash"]
        self.cache.write_text(json.dumps(doc), encoding="utf-8")
        self.assertIn("builder_hash", json.loads(local_mod.registry_path(
            self.skill, self.skills, self.agents, self.cache).read_text(encoding="utf-8")))

    def test_multibyte_char_straddling_the_read_cut_builds(self):
        head = "---\nname: zorzoane-tool\ndescription: Makes zorzoane. "
        pad = "x" * (build_mod.MAX_FM_BYTES - len(head) - 1)
        raw = (head + pad + "ă tail\n---\nbody\n").encode("utf-8")
        self.assertEqual(raw[build_mod.MAX_FM_BYTES - 1], 0xC4)  # first byte of the 2-byte char is the last byte read
        (self.skills / "zorzoane-tool" / "SKILL.md").write_bytes(raw)
        fm = build_mod.parse_frontmatter(self.skills / "zorzoane-tool" / "SKILL.md")
        self.assertEqual(fm["name"], "zorzoane-tool")
        reg = local_mod.registry_path(self.skill, self.skills, self.agents, self.cache)
        self.assertEqual(reg, self.cache)

    def test_schema_check_uses_the_builder_constant(self):
        self.assertIn("bc.SCHEMA", (SKILL / "lib" / "local_registry.py").read_text(encoding="utf-8"))


# ---- latency ----
class LatencyTests(TmpDirCase):
    def test_matcher_latency_under_150ms(self):
        mm._CACHE.clear()
        worst = 0.0
        for p, _ in CORPUS:  # the first call loads the registry (cold), the rest reuse it
            t = time.perf_counter()
            mm.candidates_block(p, REGISTRY)
            worst = max(worst, time.perf_counter() - t)
        self.assertLess(worst, 0.150, worst)

    def test_candidates_block_fails_open(self):
        self.assertEqual(mm.candidates_block("fă un logo pentru firma mea", self.tmp / "missing.json"), "")
        bad = self.tmp / "bad.json"
        bad.write_text("{", encoding="utf-8")
        self.assertEqual(mm.candidates_block("fă un logo pentru firma mea", bad), "")


# ---- the hook as a subprocess ----
def _run(hook: Path, prompt: str, timeout: float = 20, env_extra: dict | None = None) -> tuple[str, float]:
    # local registry cache off by default so the older hook tests see only the shipped file
    env = dict(os.environ, PYTHONIOENCODING="utf-8", PROMPT_DIRECTOR_LOCAL="0")
    env.update(env_extra or {})
    t = time.perf_counter()
    r = subprocess.run([sys.executable, "-I", str(hook)], input=json.dumps({"prompt": prompt}), capture_output=True,
                       text=True, timeout=timeout, env=env, encoding="utf-8")
    dt = time.perf_counter() - t
    if r.returncode != 0:
        raise AssertionError(r.stderr)
    return r.stdout, dt


def _ctx(out: str) -> str:
    return json.loads(out)["hookSpecificOutput"]["additionalContext"] if out.strip() else ""


def _legacy_output(hook: Path) -> str:
    spec = importlib.util.spec_from_file_location("pd_hook_copy", hook)
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    out = {"hookSpecificOutput": {"hookEventName": "UserPromptSubmit", "additionalContext": mod.CONTEXT}}
    return json.dumps(out, ensure_ascii=False) + "\n"


class HookTests(unittest.TestCase):
    """The intake hook run as a subprocess from a private copy of the skill folder."""

    @classmethod
    def setUpClass(cls):
        cls._td = tempfile.TemporaryDirectory(prefix="pd-hook-")
        root = Path(cls._td.name) / "prompt-director"
        shutil.copytree(SKILL, root, ignore=shutil.ignore_patterns("__pycache__", ".pytest_cache"))
        cls.hook_copy = root / "hook_prompt_intake.py"
        # this skill lives only on the owner's PC; the hook names it only where its folder exists
        _write_skill(root.parent, "document-uman", "Documents.")

    @classmethod
    def tearDownClass(cls):
        cls._td.cleanup()

    def test_hook_appends_candidates_to_the_intake_line(self):
        out, _ = _run(self.hook_copy, "fă-mi o cerere către primărie pentru autorizația de construire")
        ctx = _ctx(out)
        legacy = json.loads(_legacy_output(self.hook_copy))["hookSpecificOutput"]["additionalContext"]
        self.assertTrue(ctx.startswith(legacy + " prompt-director (capabilities): candidates"), ctx)
        self.assertTrue("skill document-uman" in ctx and ctx.count("prompt-director (capabilities)") == 1)
        self.assertEqual(out.count("\n"), 1)  # still exactly one JSON line

    def test_hook_output_unchanged_when_there_are_no_candidates(self):
        legacy = _legacy_output(self.hook_copy)
        for p in ("vreau să explici cum funcționează sortarea rapidă în detaliu",
                  "te rog schimbă culoarea butonului din antet în albastru",
                  "poți să explici această eroare din jurnal?\n```\nhattrick FC Scuipăndunare clipuri din stream\n```",
                  "repară logout-ul din aplicație acum, te rog"):
            out, _ = _run(self.hook_copy, p)
            self.assertEqual(out, legacy, p)
        for p in ("ce oră e acum la Londra", "ok", "/clip https://youtu.be/x"):
            self.assertEqual(_run(self.hook_copy, p)[0], "")  # non-task prompts: no intake, no candidates

    def test_hook_survives_a_broken_or_missing_registry(self):
        legacy = _legacy_output(self.hook_copy)
        reg = self.hook_copy.parent / "capabilities.json"
        good = reg.read_bytes()
        prompt = "fă-mi o cerere către primărie pentru autorizația de construire"
        try:
            reg.write_text("{broken", encoding="utf-8")
            self.assertEqual(_run(self.hook_copy, prompt)[0], legacy)
            reg.write_text(json.dumps({"entries": [{"id": 1}]}), encoding="utf-8")
            self.assertEqual(_run(self.hook_copy, prompt)[0], legacy)
            reg.unlink()
            self.assertEqual(_run(self.hook_copy, prompt)[0], legacy)
            (self.hook_copy.parent / "lib" / "capability_match.py").write_text("raise RuntimeError('boom')",
                                                                               encoding="utf-8")
            reg.write_bytes(good)
            self.assertEqual(_run(self.hook_copy, prompt)[0], legacy)
        finally:
            reg.write_bytes(good)
            shutil.copy2(SKILL / "lib" / "capability_match.py", self.hook_copy.parent / "lib" / "capability_match.py")

    def test_hook_pasted_content_does_not_trigger(self):
        legacy = _legacy_output(self.hook_copy)
        p = ("poți să rezumi?\n<pasted_content id=1>hattrick FC Scuipăndunare clipuri din stream fă un logo"
             "</pasted_content id=1>")
        self.assertEqual(_run(self.hook_copy, p)[0], legacy)

    def test_hook_veto_also_sees_pasted_text(self):
        p = ("deschide pagina în chrome-ul meu logat și citește-mi ce scrie\n"
             "<pasted_content id=1>https://claude.ai/chat/abc</pasted_content id=1>")
        ctx = _ctx(_run(self.hook_copy, p)[0])
        self.assertNotIn("chrome-user", ctx)

    def test_hook_wall_time_under_150ms(self):
        prompt = "taie clipuri din streamul ăsta de pe youtube și fă-mi o cerere către primărie"
        _run(self.hook_copy, prompt)  # warm the file cache
        times = sorted(_run(self.hook_copy, prompt)[1] for _ in range(9))
        # whole process, interpreter start included; the best of 9 is the noise-resistant figure on a busy PC
        self.assertLess(times[0], 0.150, times)
        self.assertIn("capabilities", _ctx(_run(self.hook_copy, prompt)[0]))


class PresenceTests(TmpDirCase):
    """The hook names only what exists on this machine; an MCP server's connection is never claimed."""

    def setUp(self):
        super().setUp()
        self.hook = self.tmp / "installed" / "skills" / "prompt-director" / "hook_prompt_intake.py"
        shutil.copytree(SKILL, self.hook.parent, ignore=shutil.ignore_patterns("__pycache__", ".pytest_cache"))
        self.home, self.project = self.tmp / "home", self.tmp / "project"
        (self.home / ".claude").mkdir(parents=True)
        (self.project / ".git").mkdir(parents=True)
        self.env = {"HOME": str(self.home), "USERPROFILE": str(self.home), "CLAUDE_PROJECT_DIR": str(self.project)}

    def _ctx(self, prompt):
        return _ctx(_run(self.hook, prompt, env_extra=self.env)[0])

    def test_a_missing_skill_is_not_named_and_an_existing_one_is(self):
        prompt = "fă-mi un logo pentru firma mea"
        self.assertNotIn("logo-design", self._ctx(prompt))
        for base in (self.home / ".claude", self.project / ".claude", self.project / ".agents", self.home / ".agents"):
            with self.subTest(base=base.name):
                _write_skill(base / "skills", "logo-design", "Logos.")
                self.assertIn("skill logo-design", self._ctx(prompt))
                shutil.rmtree(base / "skills")

    def test_a_sibling_of_the_installed_skill_is_found(self):
        _write_skill(self.hook.parent.parent, "logo-design", "Logos.")
        self.assertIn("skill logo-design", self._ctx("fă-mi un logo pentru firma mea"))

    def test_a_skill_of_the_project_is_found_from_a_subfolder(self):
        _write_skill(self.project / ".claude" / "skills", "logo-design", "Logos.")
        sub = self.project / "a" / "b"
        sub.mkdir(parents=True)
        self.env["CLAUDE_PROJECT_DIR"] = str(sub)
        self.assertIn("skill logo-design", self._ctx("fă-mi un logo pentru firma mea"))

    def test_a_folder_outside_the_repository_is_not_looked_at(self):
        _write_skill(self.tmp / ".claude" / "skills", "logo-design", "Logos.")  # the parent of the project's repository
        self.assertNotIn("logo-design", self._ctx("fă-mi un logo pentru firma mea"))

    def test_a_missing_sibling_does_not_suppress_the_skill_that_exists(self):
        _write_skill(self.home / ".claude" / "skills", "clip", "Alias.")
        self.assertIn("skill clip (", self._ctx("procesează streamul de aseară, te rog"))
        self.assertNotIn("skill clips-kitty", self._ctx("procesează streamul de aseară, te rog"))

    def test_a_missing_agent_is_not_named(self):
        prompt = "pregătește ordinele de meci pentru FC Scuipăndunare"
        self.assertNotIn("hattrick-manager", self._ctx(prompt))
        (self.home / ".claude" / "agents").mkdir()
        (self.home / ".claude" / "agents" / "hattrick-manager.md").write_text("x", encoding="utf-8")
        self.assertIn("agent hattrick-manager", self._ctx(prompt))

    def test_an_mcp_server_is_named_with_the_note_that_its_connection_was_not_checked(self):
        self.assertIn("mcp:vercel", ids("fă deploy pe Vercel"))
        ctx = self._ctx("fă deploy pe Vercel")
        self.assertIn(mm.MCP_NOTE, ctx.split("mcp vercel", 1)[1])

    def test_the_own_hook_note_needs_a_registered_hook(self):
        _write_skill(self.home / ".claude" / "skills", "designer-ui", "UI.")
        prompt, note = "fă-mi un landing page pentru cafenea", "own hook line also present"
        self.assertIn("skill designer-ui", self._ctx(prompt))
        self.assertNotIn(note, self._ctx(prompt))
        for cmd in ("python ~/.claude/skills/designer-ui/hook_designer_ui.py",
                    "python C:\\u\\.claude\\skills\\designer-ui\\hook_designer_ui.py"):
            doc = {"hooks": {"UserPromptSubmit": [{"hooks": [{"type": "command", "command": cmd}]}]}}
            (self.home / ".claude" / "settings.json").write_text(json.dumps(doc), encoding="utf-8")
            self.assertIn(note, self._ctx(prompt), cmd)
        for bad in ("{broken", "[]", '{"hooks": 3}'):
            (self.home / ".claude" / "settings.json").write_text(bad, encoding="utf-8")
            self.assertIn("skill designer-ui", self._ctx(prompt), bad)
            self.assertNotIn(note, self._ctx(prompt), bad)


# ---- SKILL.md contract ----
class SkillMdTests(unittest.TestCase):
    def test_skill_md_task_template_has_the_capabilities_block(self):
        text = (SKILL / "SKILL.md").read_text(encoding="utf-8")
        section3 = text[text.index("## 3. The TASK PROMPT"):text.index("## 4.")]
        self.assertTrue("**Capabilities**" in section3 and "model/effort" in section3)
        for word in ("Skill tool", "confirmation", "Rejected:", "external-action"):
            self.assertTrue(word in section3 or word in text[text.index("## 6."):], word)
        s6 = text[text.index("## 6."):text.index("## 7.")]
        self.assertTrue("capabilities.json" in s6 and "prompt-director (capabilities)" in s6)
        self.assertTrue("named" in s6 or "names the" in s6)  # the Romanian summary names the chosen capabilities
        self.assertIn("build_capabilities.py", s6)

    def test_skill_md_section4_checks_capabilities_and_item5_has_no_tools(self):
        text = (SKILL / "SKILL.md").read_text(encoding="utf-8")
        s3 = text[text.index("## 3. The TASK PROMPT"):text.index("## 4.")]
        item5 = s3[s3.index("5. **"):s3.index("6. **")]
        self.assertTrue("item 9" in item5 and "which tools/skills" not in item5)
        self.assertNotIn("Tools and sources", s3)  # item 5 is "Sources and order"; capabilities live only in item 9
        s4 = text[text.index("## 4."):text.index("## 5.")]
        self.assertIn("Capabilities block", s4)


# ---- review fixes ----
def _names(prompt):
    return {f"{e['kind']}:{e['name']}" for e in mm.match(prompt, mm.load(REGISTRY))}


class ReviewFixTests(TmpDirCase):
    def test_designer_ui_survives_the_word_video(self):
        got = _names("Fă-mi un landing page pentru sala de sport cu un video în hero")
        self.assertIn("skill:designer-ui", got)

    def test_a_moment_is_not_a_clip(self):
        got = _names("Asteapta o clipa, apoi porneste din nou serverul de stream local")
        self.assertFalse(any("clips-kitty" in g for g in got), got)

    def test_negative_trigger_subtracts_instead_of_zeroing(self):
        # 'într-o clipă' is a negative for clips-kitty, but the real request 'fă un clip din stream' still wins
        got = _names("Fă un clip din stream acum, într-o clipă")
        self.assertIn("skill:clips-kitty", got)
        self.assertIn("mcp:clips-kitty", got)
        entry = {"phrases": [["fa", "un", "clip"]], "words": ["clip", "stream"], "negative": [["clipa"]]}
        words = mm.tokens("fa un clip din stream intr o clipa")
        plain, _ = mm.score_entry(dict(entry, negative=[]), words)
        neg, _ = mm.score_entry(entry, words)
        self.assertGreater(neg, 0.0)
        self.assertAlmostEqual(plain - neg, mm.NEG_PENALTY)
        # the negative words never count as positive evidence ('clipa' is not a 'clip')
        alone, why = mm.score_entry(entry, mm.tokens("o clipa"))
        self.assertLess(alone, 0.0)
        self.assertNotIn("clip", why)

    def test_veto_still_drops_the_entry(self):
        entry = {"phrases": [["chrome", "ul", "meu", "logat"]], "words": ["chrome"], "veto": [["claude", "ai"]]}
        words = mm.tokens("în claude.ai din Chrome-ul meu logat deschide chatul")
        self.assertGreaterEqual(mm.score_entry(dict(entry, veto=[]), words)[0], mm.THRESHOLD)
        self.assertEqual(mm.score_entry(entry, words), (0.0, []))
        self.assertNotIn("mcp:chrome-user", _names("în claude.ai din Chrome-ul meu logat deschide chatul"))

    def test_veto_sees_code_quotes_and_fences_too(self):
        # the veto reads the RAW prompt: text that match() ignores for triggers must still be able to veto
        for p in ("deschide `https://claude.ai/chat/abc` în chrome-ul meu logat",
                  "în chrome-ul meu logat\n> https://claude.ai/chat/abc\nciteste ce scrie",
                  "în chrome-ul meu logat\n```\nhttps://claude.ai/chat/abc\n```\nciteste ce scrie",
                  "deschide claudeai în chrome-ul meu logat"):
            self.assertNotIn("mcp:chrome-user", _names(p), p)
        self.assertIn("mcp:chrome-user", _names("deschide pagina în chrome-ul meu logat"))
        # the caller may pass more raw text for the veto than the scored text
        got = [e["id"] for e in mm.match("deschide pagina în chrome-ul meu logat", mm.load(REGISTRY),
                                         veto_text="https://claude.ai/chat/abc")]
        self.assertNotIn("mcp:chrome-user", got)

    def test_malformed_veto_fails_closed(self):
        words = mm.tokens("fa un clip din stream")
        base = {"phrases": [["fa", "un", "clip"]], "words": ["clip", "stream"]}
        self.assertGreaterEqual(mm.score_entry(base, words)[0], mm.THRESHOLD)
        for bad in ([[]], [""], "claude", [["claude"], []], [None], 5):
            self.assertEqual(mm.score_entry(dict(base, veto=bad), words), (0.0, []), bad)

    def test_overrides_reject_veto_or_negative_without_tokens(self):
        bad = self.tmp / "o2.json"
        for key in ("veto", "negative"):
            for val in (["..."], ["claude.ai", "!!"]):
                entry = {"why": "w", "risk": "read", key: val}
                bad.write_text(json.dumps({"schema": 1, "entries": {"mcp:x": entry}}), encoding="utf-8")
                with self.assertRaises(ValueError):
                    build_mod.load_overrides(bad)

    def test_designer_ui_phrase_with_one_negative_still_shows(self):
        # intended: one negative subtracts NEG_PENALTY from a phrase hit (3.0 - 1.0 = 2.0 = THRESHOLD): still shown
        self.assertIn("skill:designer-ui", _names("Fă un landing page pentru firma de montaj video"))
        self.assertIn("skill:designer-ui", _names("Fă-mi o pagină de prezentare pentru cabinet"))
        e = next(x for x in data["entries"] if x["id"] == "skill:designer-ui")
        s, _ = mm.score_entry(e, mm.tokens("Fă un landing page cu clipuri din evenimentul nostru"))
        self.assertGreaterEqual(s, 3.0)

    def test_format_block_strips_structural_characters_from_why_and_note(self):
        cands = [{"kind": "skill", "name": "x", "why": "a [b] c; d (e)", "note": "n [1]; (2)", "risk": "read"}]
        body = mm.format_block(cands).split(" - ", 2)[-1]
        self.assertEqual(body, "skill x (a b c d e) [n 1 2]")

    def test_landing_page_with_clips_gives_designer_ui_and_clips_kitty(self):
        got = _names("Fă un landing page cu clipuri din evenimentul nostru")
        self.assertIn("skill:designer-ui", got)
        self.assertIn("skill:clips-kitty", got)

    def test_block_never_cuts_an_entry_and_keeps_the_external_note(self):
        cands = [{"kind": "mcp", "name": f"x{i}", "why": "w" * 120, "risk": "external-action"} for i in range(5)]
        block = mm.format_block(cands)
        self.assertLessEqual(len(block), mm.MAX_BLOCK)
        self.assertTrue(block.count("mcp x") == block.count(mm.EXTERNAL_NOTE) >= 1)
        self.assertFalse(block.endswith(("w", "w)")))

    def test_block_is_cut_only_at_entry_boundaries(self):
        cands = [{"kind": "skill", "name": f"n{i}", "why": " ".join(["cuvant"] * (8 + 5 * i)), "risk": "read"}
                 for i in range(8)]
        block = mm.format_block(cands)
        self.assertLessEqual(len(block), mm.MAX_BLOCK)
        self.assertLess(block.count("skill n"), len(cands))  # something really was cut
        body = block.split(" - ", 2)[-1]
        entries = body.split("; ")
        whole = {f"skill {c['name']} ({c['why']})" for c in cands}
        for part in entries:
            self.assertIn(part, whole)  # every emitted entry is complete, none ends mid-word
        self.assertTrue(block.endswith(")"))

    def test_agents_routed_by_cost_router_are_never_candidates(self):
        by = {e["id"]: e for e in data["entries"]}
        routed = COST_ROUTER_AGENTS
        if (SKILL.parents[2] / "20_TESTS").is_dir():  # in the vault: the agents folder is exactly what cost-router ships
            self.assertEqual({p.stem for p in VAULT_AGENTS.glob("*.md")}, routed)
        for name in routed:
            self.assertTrue(by[f"agent:{name}"]["silent"], name)
        for p in ("analizează evtx-ul ăsta", "fă o analiză criminalistică pe jurnalele Windows",
                  "Analizează jurnalul de evenimente evtx", "implementează și repară testul", "explorează repo-ul"):
            got = _names(p)
            self.assertFalse(any(g.startswith("agent:") and g.split(":", 1)[1] in routed for g in got), (p, got))
        self.assertIn("agent:hattrick-manager", ids("ce face echipa mea pe hattrick"))  # not routed: still offered


doctor_mod = _load("registry_doctor")
catalog_mod = _load("build_catalog")


class RegistryDoctorTests(unittest.TestCase):
    """The doctor flags a missing entry, a duplicate id, an extra entry and a dead MCP entry; clean fixtures pass."""

    def setUp(self):
        self.tmp = Path(tempfile.mkdtemp(prefix="pd-doctor-"))
        self.addCleanup(shutil.rmtree, self.tmp, True)
        self.root = self.tmp / "repo"
        self.skill = self.root / ".claude" / "skills" / "prompt-director"
        self.skill.mkdir(parents=True)
        for n in ("alpha", "prompt-director", "hidden"):
            self._skill_folder(self.root / ".claude" / "skills", n)
        self.home = self.tmp / "home"
        (self.home / ".claude" / "skills").mkdir(parents=True)
        self._overrides({"skill:alpha": self._e(), "skill:prompt-director": self._e(), "mcp:srv": self._e()})

    @staticmethod
    def _e():
        return {"why": "w", "risk": "read"}

    @staticmethod
    def _skill_folder(base: Path, name: str):
        (base / name).mkdir(parents=True, exist_ok=True)
        (base / name / "SKILL.md").write_text(f"---\nname: {name}\ndescription: >-\n  Skill {name}. More.\n---\n", encoding="utf-8")

    def _overrides(self, entries: dict, exclude=("hidden",)):
        (self.skill / "capabilities.overrides.json").write_text(
            json.dumps({"schema": 1, "exclude": list(exclude), "entries": entries}), encoding="utf-8")
        build_mod.write(self.skill, self.root / ".claude" / "skills", self.tmp / "no-agents")

    def _run(self, **kw):
        return doctor_mod.diagnose(self.skill, self.root, **kw)

    def test_clean_fixture_has_no_errors(self):
        errors, _w, _i = self._run()
        self.assertEqual(errors, [])

    def test_missing_entry_is_an_error(self):
        self._skill_folder(self.root / ".claude" / "skills", "newcomer")
        errors, _w, _i = self._run()
        self.assertTrue(any("without a registry entry" in e and "newcomer" in e for e in errors), errors)

    def test_duplicate_entry_is_an_error(self):
        doc = json.loads((self.skill / "capabilities.json").read_text(encoding="utf-8"))
        doc["entries"].append(dict(doc["entries"][0]))
        (self.skill / "capabilities.json").write_text(json.dumps(doc), encoding="utf-8")
        errors, _w, _i = self._run()
        self.assertTrue(any(e.startswith("duplicate registry entry") for e in errors), errors)

    def test_same_name_with_different_kind_is_not_a_duplicate(self):
        self._overrides({"skill:alpha": self._e(), "skill:prompt-director": self._e(), "mcp:alpha": self._e()})
        errors, _w, _i = self._run()
        self.assertFalse(any("duplicate" in e for e in errors), errors)

    def test_extra_skill_entry_needs_home_and_is_an_error(self):
        self._overrides({"skill:alpha": self._e(), "skill:prompt-director": self._e(), "skill:ghost": self._e()})
        self.assertEqual(self._run()[0], [])  # user-scope skills are invisible without --home
        errors, _w, _i = self._run(home=self.home, mcp_names=set())
        self.assertTrue(any("without a skill folder" in e and "skill:ghost" in e for e in errors), errors)

    def test_home_skill_accepted_when_the_local_cache_lists_it(self):
        self._skill_folder(self.home / ".claude" / "skills", "onlyhere")
        errors, _w, _i = self._run(home=self.home, mcp_names={"srv"})
        self.assertTrue(any("onlyhere" in e for e in errors), errors)
        cache = {"entries": [{"id": "skill:onlyhere"}]}
        (self.home / ".claude" / "prompt-director.capabilities.json").write_text(json.dumps(cache), encoding="utf-8")
        errors, _w, _i = self._run(home=self.home, mcp_names={"srv"})
        self.assertFalse(any("onlyhere" in e for e in errors), errors)

    def test_excluded_and_listed_conflict(self):
        doc = json.loads((self.skill / "capabilities.json").read_text(encoding="utf-8"))
        doc["entries"].append({"id": "skill:hidden", "kind": "skill", "name": "hidden"})  # hand-edited registry
        (self.skill / "capabilities.json").write_text(json.dumps(doc), encoding="utf-8")
        errors, _w, _i = self._run()
        self.assertTrue(any("both excluded and listed" in e for e in errors), errors)

    def test_mcp_entry_must_be_configured_with_home(self):
        errors, _w, _i = self._run(home=self.home, mcp_names={"other"})
        self.assertTrue(any("mcp:srv" in e for e in errors), errors)
        errors, _w, _i = self._run(home=self.home, mcp_names={"remote-srv"})  # connector-style name matches
        self.assertEqual(errors, [])

    def test_mcp_names_never_read_values(self):
        (self.home / ".claude.json").write_text(json.dumps(
            {"mcpServers": {"srv": {"command": "x", "headers": {"Authorization": "SECRET-VALUE"}}},
             "claudeAiMcpEverConnected": ["claude.ai Figma"]}), encoding="utf-8")
        names = doctor_mod.configured_mcp_names(None, self.home)
        self.assertEqual(names, {"srv", "figma"})

    def test_route_meta_warns_by_default_and_errors_when_strict(self):
        errors, warns, _i = self._run()
        self.assertEqual(errors, [])
        self.assertTrue(any("alpha" in w and "route.meta.json" in w for w in warns), warns)
        errors, _w, _i = self._run(strict_route_meta=True)
        self.assertTrue(any("alpha" in e for e in errors), errors)

    def test_a_documented_not_routed_skill_is_information(self):
        src = self.root / ".claude" / "skills" / "cost-router" / "registry_src"
        (src / "skills").mkdir(parents=True)
        (src / "not_routed.json").write_text(json.dumps({"skills": {"alpha": "always on", "prompt-director": " "}}), encoding="utf-8")
        errors, warns, info = self._run()
        self.assertEqual(errors, [])
        self.assertFalse(any("alpha" in w for w in warns), warns)
        self.assertTrue(any("alpha" in i and "with a reason" in i for i in info), info)
        self.assertTrue(any("prompt-director" in w for w in warns), warns)  # an empty reason does not count

    def test_orphan_sidecar_is_an_error_with_home(self):
        d = self.root / ".claude" / "skills" / "cost-router" / "registry_src" / "skills" / "ghost"
        d.mkdir(parents=True)
        (d / "route.meta.json").write_text("{}", encoding="utf-8")
        self.assertFalse(any("ghost" in e for e in self._run()[0]))  # may be a user-scope skill
        errors, _w, _i = self._run(home=self.home, mcp_names={"srv"})
        self.assertTrue(any("route.meta.json without a skill folder: ghost" in e for e in errors), errors)

    @unittest.skipUnless(IN_VAULT, NOT_VAULT)
    def test_the_shipped_vault_registry_is_clean(self):
        errors, _w, _i = doctor_mod.diagnose(SKILL, SKILL.parents[2])
        self.assertEqual(errors, [])

    @unittest.skipUnless(IN_VAULT, NOT_VAULT)
    def test_cost_router_is_accounted_for(self):
        ov = json.loads(OVERRIDES.read_text(encoding="utf-8"))
        listed = "skill:cost-router" in {e["id"] for e in data["entries"]}
        self.assertTrue(listed or "cost-router" in ov["exclude"])  # excluded on purpose, never silently missing


class CatalogTests(unittest.TestCase):
    @unittest.skipUnless(IN_VAULT, NOT_VAULT)
    def test_catalog_is_up_to_date(self):
        want = catalog_mod.build(SKILL, SKILL.parents[2]).encode("utf-8")
        self.assertEqual((SKILL / "CATALOG.md").read_bytes(), want,
                         "CATALOG.md is stale: python -I lib/build_catalog.py")

    @unittest.skipUnless(IN_VAULT, NOT_VAULT)
    def test_catalog_lists_every_registry_entry_once(self):
        text = (SKILL / "CATALOG.md").read_text(encoding="utf-8")
        for e in data["entries"]:
            self.assertEqual(sum(1 for ln in text.splitlines() if ln.startswith(f"| {e['name']} |")),
                             sum(1 for x in data["entries"] if x["name"] == e["name"]), e["id"])


if __name__ == "__main__":
    unittest.main(verbosity=1)
