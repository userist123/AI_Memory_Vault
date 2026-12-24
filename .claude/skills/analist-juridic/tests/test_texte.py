"""Offline tests: articol.py (roman, paragraphs, notes, truncation) and verifica_memo.py (v3 checks, --chat)."""
import hashlib, json, subprocess, sys, tempfile, unittest
from pathlib import Path

SCR = Path(__file__).resolve().parent.parent / "scripts"
sys.path.insert(0, str(SCR))
import articol  # noqa: E402

N = "\xa0"
ACT = f"""LEGE nr. 9 din 2020
 {N}+{N}
Articolul 5
Contestația
(1)
Termenul este de 45 de zile, conform dispozițiilor
art. 2 alin. (1)
,
(2)
 și
(3)
 din lege, astfel:
a)
de la comunicare;
{N}...{N}
b)
de la publicare.
{N}...{N}
 Notă
...
Decizie de admitere:
RIL nr. 8/2024
, publicată în Monitorul Oficial nr. 573 din 19 iunie 2024:
Termenul curge din ziua următoare.
(2)
Cererea se depune la instanță.
(2^1)
Cererea se scutește de taxă.
(3)
Hotărârea este definitivă.
 (la 04-02-2016,
 Alin. (3) al art. 5 a fost modificat de
Articolul II
 și
III din LEGEA nr. 201 din 5 iulie 2023
 )
 {N}+{N}
Capitolul II
Procedura
 {N}+{N}
Articolul 6
Cererea se face în scris, potrivit prevederilor din
Capitolul II
 și ale
Titlul I
, fără taxă.
 {N}+{N}
Articolul II
Prezenta lege intră în vigoare la 3 zile.
"""
CJ = "HOTĂRÂREA CURȚII\n" + "\n".join(
    f"{i}\nConsiderentul numărul {i} al Curții.\nA doua frază." for i in range(1, 30)) + "\n"


def run(script, *args):
    # No -X utf8 on purpose: the console may be cp1252.
    return subprocess.run([sys.executable, "-I", "-B", str(SCR / script), *map(str, args)],
                          capture_output=True, text=True, encoding="utf-8")


class Baza(unittest.TestCase):
    def setUp(self):
        d = tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        self.dir = Path(d.name)
        self.act = self.fisier("act.txt", ACT)
        self.cj = self.fisier("cj.txt", CJ)

    def fisier(self, nume, t):
        p = self.dir / nume
        p.write_bytes(t.encode("utf-8"))
        return p


class TestArticolV3(Baza):
    def test_truncation_is_loud(self):
        r = run("articol.py", self.act, "5", "--caractere", "50")
        self.assertEqual(r.returncode, 5)
        total = len(articol.extrage(ACT, articol.aparitii(ACT, "5")[0]))
        self.assertIn(f"[TRUNCHIAT: mai sunt {total - 50} caractere; rulează cu --caractere {total}]", r.stderr)
        r = run("articol.py", self.act, "5", "--caractere", total)
        self.assertEqual((r.returncode, r.stderr), (0, ""))
        lung = self.fisier("lung.txt", "Articolul 1\n" + "Text lung. " * 3000)
        self.assertEqual(run("articol.py", lung, "1").returncode, 0)  # 33000 characters, over the old limit

    def test_stops_at_chapter_not_at_reference(self):
        r = run("articol.py", self.act, "5")
        self.assertIn("definitivă", r.stdout)
        self.assertIn("RIL nr. 8/2024", r.stdout)
        self.assertNotIn("Procedura", r.stdout)
        self.assertNotIn("Capitolul", r.stdout)
        self.assertIn("fără taxă", run("articol.py", self.act, "6").stdout)

    def test_thousands_separator_is_optional(self):
        # Codul civil prints "Articolul 2.551"; asking for 2551 answered "NEGĂSIT" on 24.12.2026
        t = "Articolul 2.551\nRegulile aplicabile\nText.\nArticolul 2.552\nAlt text.\nArticolul 1551\nFără punct.\n"
        for nr in ("2551", "2.551"):
            self.assertEqual([t[p:p + 15] for p in articol.aparitii(t, nr)], ["Articolul 2.551"])
        self.assertEqual(len(articol.aparitii(t, "1.551")), 1)
        self.assertEqual(articol.aparitii(t, "255"), [])

    def test_roman_article(self):
        for nr in ("II", "ii"):
            r = run("articol.py", self.act, nr)
            self.assertEqual(r.returncode, 0, r.stdout)
            self.assertIn("intră în vigoare la 3 zile", r.stdout)

    def test_alineat(self):
        r = run("articol.py", self.act, "5", "--alineat", "1")
        self.assertEqual(r.returncode, 0, r.stdout)
        for bun in ("45 de zile", "de la comunicare", "de la publicare", "din lege, astfel"):
            self.assertIn(bun, r.stdout)
        self.assertNotIn("Cererea se depune", r.stdout)
        r = run("articol.py", self.act, "5", "--alineat", "2")
        self.assertIn("se depune la instanță", r.stdout)
        self.assertNotIn("scutește", r.stdout)
        self.assertIn("scutește", run("articol.py", self.act, "5", "--alineat", "2^1").stdout)
        r = run("articol.py", self.act, "5", "--alineat", "9")
        self.assertEqual(r.returncode, 1)
        self.assertIn("NEGĂSIT", r.stdout)

    def test_note(self):
        r = run("articol.py", self.act, "5", "--note")
        self.assertEqual(r.returncode, 0)
        self.assertIn("RIL nr. 8/2024", r.stdout)
        self.assertIn("ziua următoare", r.stdout)
        self.assertNotIn("se depune", r.stdout)
        r = run("articol.py", self.act, "6", "--note")
        self.assertEqual(r.returncode, 0)
        self.assertIn("fără note de jurisprudență în forma consolidată", r.stdout)
        self.assertIn("nu dovedește", r.stdout)

    def test_paragraph(self):
        r = run("articol.py", self.cj, "--paragraf", "2")
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertIn("numărul 2 al", r.stdout)
        self.assertIn("A doua frază", r.stdout)
        self.assertNotIn("numărul 3", r.stdout)
        self.assertIn("numărul 29", run("articol.py", self.cj, "--paragraf", "29").stdout)
        self.assertEqual(run("articol.py", self.cj, "--paragraf", "77").returncode, 1)
        legat = self.fisier("l.txt", CJ.replace("numărul 2 al Curții.", "numărul 2 (Hotărârea X, punctul\xa0\n3\n și "
                                               "jurisprudența citată), final."))
        r = run("articol.py", legat, "--paragraf", "2")  # a link to point 3 must not cut point 2 short
        self.assertIn("final", r.stdout)
        self.assertIn("A doua frază", r.stdout)
        self.assertEqual(run("articol.py", legat, "--paragraf", "3").returncode, 0)
        dublu = self.fisier("d.txt", CJ + "2\nAlt text.\n")
        self.assertEqual(run("articol.py", dublu, "--paragraf", "2").returncode, 3)
        self.assertEqual(run("articol.py", self.cj).returncode, 2)

    def test_article_list_parser(self):
        a = articol.numeste_articol
        self.assertFalse(a("art. 268 alin. (1)", "26"))
        for t in ("dispozițiilor art. 266-269 din", "art. 266–269", "art. 268 alin. (1) și art. 270",
                  "art. 5, 268 și 270", "art. 5 alin. (1) lit. a) și b), art. 268",
                  "art. 5 alin. (2) și (3) și 268 din", "articolul 268", "articolelor 260 şi 268", "art.268",
                  "art. 7 lit. c), 268", "art. 266 alin. (1)-269",
                  "art. 5 alin. 1 și 268", "Art. 7 si 268", "art. 5 teza a doua și 268", "art. 5, precum și 268"):
            self.assertTrue(a(t, "268"), t)
        for t in ("art. 2681", "art. 1.268", "art. 5 pct. 268", "Legea nr. 268/2003", "art. 26 și 8", "art. 268^1",
                  "art. 5 din Legea nr. 53/2003 și 268"):
            self.assertFalse(a(t, "268"), t)
        self.assertTrue(a("art. 1.349", "1349"))
        self.assertTrue(a("art. 268^1 și 7", "268^1"))
        self.assertTrue(a("art. II din", "II"))

    def test_article_other_spellings(self):
        for t in ("art 268", "Art 268 alin. (1)", "art. nr. 268", "art nr 268", "articolul nr. 268", "**art.** 268",
                  "__art.__ 268", "art. **268**", "art. 5, 7 și **268**", "art.\xa0268"):
            self.assertEqual(articol.numeste_articol(t, "268"), True, t)
        for t in ("art. 268¹", "art 268¹ alin. (1)", "art. 268^1"):
            self.assertEqual(articol.articole_numite(t), [((268, 1), (268, 1))], t)
        self.assertEqual(articol.articole_numite("art. 59¹² din"), [((59, 12), (59, 12))])
        for t in ("partea 268", "artă 268", "start 268", "arta 268", "[act](https://x.ro/art-268/art.268)"):
            self.assertEqual(articol.articole_numite(t), [], t)

    def test_heading_not_seen_as_heading_is_announced(self):
        for nume, t in (("mic", "Articolul 1\nText unu.\nArticolul 1^1\nlitere mici la început.\nArticolul 2\nText.\n"),
                        ("virgula", "Articolul 1\nText unu, neterminat,\nArticolul 1^1\nText nou.\nArticolul 2\nText.\n")):
            r = run("articol.py", self.fisier(nume + ".txt", t), "1")
            self.assertEqual(r.returncode, 0)
            self.assertIn("ATENȚIE", r.stderr, nume)
            self.assertIn("Articolul 1^1", r.stderr)
            self.assertNotIn("ATENȚIE", r.stdout)
            self.assertEqual(run("articol.py", self.dir / (nume + ".txt"), "2").stderr, "")
        for nr in ("5", "6"):  # links inside a sentence or a note are not announced
            self.assertEqual(run("articol.py", self.act, nr).stderr, "")


MEMO = """# Memo
## Răspuns scurt
Termenul este de 45 de zile [C1] (grad A).
## Registrul de citări
| C# | Act | Articol | Fișier local | URL |
|---|---|---|---|---|
| C1 | L9 | {art} | `act.txt` | u |
| C2 | CJ | {pct} | `cj.txt` | u |
| C3 | L9 | II | `act.txt` | u |
## Analiză
{analiza}
## Cel mai puternic argument contrar
{contra}
## Procedură și termene
{proc}
## Probe și costuri
{probe}
## Concluzii
| # | Concluzie | Grad | Temei |
|---|---|---|---|
| 1 | Termen 45 de zile | A | [C1] |
{concl}
"""
BUN = dict(art="5 alin. (1)", pct="pct. 2", analiza="Textul spune „Termenul este de 45 de zile” [C1].",
           contra="Împotriva #1: termenul ar curge de la publicare [C1].", proc="Ultima zi este 8 februarie 2027 [T].",
           probe="Dovada comunicării.", concl="")


class TestMemoV3(Baza):
    def memo(self, **kw):
        t = MEMO.format(**{**BUN, **kw})
        return run("verifica_memo.py", self.fisier("memo.md", t))

    def bun(self, **kw):
        r = self.memo(**kw)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)

    def rau(self, mesaj, **kw):
        r = self.memo(**kw)
        self.assertEqual(r.returncode, 1, r.stdout + r.stderr)
        self.assertIn(mesaj, r.stdout)

    def test_good(self):
        self.bun()
        self.bun(analiza="Curtea: „Considerentul numărul 2 al Curții” [C2]; „intră în vigoare la 3 zile” [C3].")
        self.bun(art="5 alin. (1)-(3)", analiza="„Cererea se depune la instanță” [C1].")

    def test_quote_must_be_in_paragraph(self):
        self.rau("nu se regăsește literal", analiza="„Cererea se depune la instanță” [C1].")
        self.rau("nu se regăsește literal", analiza="„Considerentul numărul 3 al Curții” [C2].")

    def test_paragraph_missing_in_article(self):
        self.rau("alin. (9)", art="5 alin. (9)")
        self.rau("77", pct="pct. 77")

    def test_uncited_norm_forms(self):
        for f in ("Se aplică lit. b) din text.", "Vezi pct. 4 din anexă.", "Dobânda este de 5% pe an.",
                  "Dobânda este de 5,5 % pe an.", "Potrivit art. II se amână.", "Conform par. 12 este permis."):
            self.rau("fără trimitere [Cn]", analiza=f)

    def test_sections_required_and_non_empty(self):
        for camp, titlu in (("contra", "Cel mai puternic argument contrar"), ("proc", "Procedură și termene"),
                            ("probe", "Probe și costuri")):
            for gol in ("", "[de completat]", "| Pas | Termen |\n|---|---|\n| | |", "-"):
                self.rau(titlu, **{camp: gol})
        t = MEMO.format(**BUN).replace("## Probe și costuri", "## Altceva")
        self.assertEqual(run("verifica_memo.py", self.fisier("m.md", t)).returncode, 1)

    def test_contrary_argument_names_each_a_b_conclusion(self):
        self.rau("#1", contra="Termenul ar curge altfel.")
        self.rau("#1", contra="Împotriva #11: altfel.")
        self.rau("#2", concl="| 2 | Se poate contesta | B | [C1] |")
        self.bun(concl="| 2 | Discutabil | C | [C1] |")
        self.rau("fără temei", concl="| #2 | Se poate contesta | B | - |")

    def test_dates_need_c_or_t(self):
        for d in ("8 februarie 2027", "08.02.2027", "2027-02-08", "8 februarie"):
            self.rau("dată", proc=f"Ultima zi este {d}.")
            self.rau("dată", proc=f"### Contestație\nUltima zi este {d}.")
            self.bun(proc=f"Ultima zi este {d} [C1].")

    def test_every_fragment_of_a_quote_counts(self):
        self.bun(analiza="Textul spune „Termenul este de […] 45 […] zile, conform dispozițiilor” [C1].")
        self.bun(analiza="Textul spune „Termenul este […] a) […] de la comunicare” [C1].")
        for fals in ("„Termenul este de […] 90 zile […] conform dispozițiilor” [C1]", "„Termenul este de […] 5 […] zile, conform” [C1]",
                     "„45 […] de […] zile […] la” [C1]", "“Termenul este de 90 de zile” [C1]", "«Termenul este de 90 de zile» [C1]"):
            self.rau("nu se regăsește literal", analiza=f"Textul spune {fals}.")

    def test_article_without_dot_needs_citation(self):
        for t in ("Se aplică art 270 aici.", "Se aplică art. nr. 270 aici.", "Se aplică **art.** 270 aici."):
            self.rau("fără trimitere [Cn]", analiza=t)
        self.rau("5^1", art="5¹")

    def test_graded_sentence_without_citation(self):
        self.rau("grad", analiza="Contestația este admisibilă (grad B).")


URL = "https://legislatie.just.ro/Public/DetaliiDocument/9"
CHAT = """**Răspuns:** Da, poți contesta decizia.
**Fă acum:** Scrie contestația și păstrează plicul.
**Până când și unde:** 45 de zile, la instanță.
**Ce urmează:** Dacă nu contești, decizia rămâne.
**Temei:** art. 5 alin. (1) din Legea 9/2020, „Termenul este de 45 de zile”: {url}
**Ce poate schimba răspunsul:** Data comunicării.
**Neverificat:** art. 77 din altă lege.
"""


class TestChat(Baza):
    def setUp(self):
        super().setUp()
        self.man = self.dir / "act.manifest.json"
        self.pune()

    def pune(self, **kw):
        m = {"url": URL, "fisier_txt": "act.txt", "sha256_txt": hashlib.sha256(self.act.read_bytes()).hexdigest(),
             "test_sanatate": "OK", **kw}
        self.man.write_text(json.dumps(m), encoding="utf-8")

    def chat(self, t):
        return run("verifica_memo.py", self.fisier("r.md", t.replace("{url}", URL)), "--chat", "--surse", self.dir)

    def rau(self, mesaj, t):
        r = self.chat(t)
        self.assertEqual(r.returncode, 1, r.stdout + r.stderr)
        self.assertIn(mesaj, r.stdout)

    def test_good(self):
        r = self.chat(CHAT)
        self.assertEqual(r.returncode, 0, r.stdout + r.stderr)
        self.assertEqual(self.chat(CHAT.replace("*", "")).returncode, 0)

    def test_labels(self):
        self.rau("Fă acum:", CHAT.replace("**Fă acum:**", "Apoi"))
        self.rau("Neverificat:", CHAT.replace("art. 77 din altă lege.", ""))
        self.rau("Răspuns:", CHAT + "Răspuns: încă o dată\n")

    def test_length(self):
        self.rau("19 rânduri", CHAT + "rând\n" * 12)
        self.assertEqual(self.chat(CHAT.replace("\n", "\n\n") + "rând\n" * 9).returncode, 0)

    def test_quote(self):
        self.rau("nu apare literal", CHAT.replace("45 de zile”", "90 de zile”"))
        self.rau("nu apare literal", CHAT.replace("Da, poți", "„Se poate contesta oricând”, poți"))
        self.rau("ghilimele", CHAT.replace("45 de zile”", "45 de zile"))

    def test_links(self):
        for u in (URL + "1", URL.replace("https", "http"), "https://evil.example/"):
            self.rau("link", CHAT.replace("{url}", u))

    def test_article_numbers(self):
        self.rau("art. 26", CHAT.replace("Da, poți", "Conform art. 26, poți"))
        self.rau("art. 7", CHAT.replace("Data comunicării", "Se aplică art. 7"))
        self.assertEqual(self.chat(CHAT.replace("Da, poți", "Conform art. 5, poți")).returncode, 0)

    def test_sources_must_be_healthy(self):
        self.pune(sha256_txt="0" * 64)
        self.rau("SHA-256", CHAT)
        self.pune(test_sanatate="RESPINS: captcha")
        self.rau("nu apare literal", CHAT)
        self.pune(fisier_txt="../act.txt")
        self.assertEqual(self.chat(CHAT).returncode, 1)
        self.man.unlink()
        self.assertEqual(self.chat(CHAT).returncode, 2)

    # --- friction found in the practice runs of 24.12.2026 ---

    def test_missing_label_reported_alone(self):
        t = CHAT.replace("**Temei:**", "Legea:").replace("Da, poți", "Conform art. 5 și art. 6, poți")
        r = self.chat(t)
        self.assertEqual(r.returncode, 1)
        self.assertIn("eticheta „Temei:” apare de 0 ori", r.stdout)
        self.assertNotIn("nu apare în „Temei”", r.stdout)
        # the check itself stays when the labels are there
        self.rau("art. 6 nu apare în „Temei”", CHAT.replace("Da, poți", "Conform art. 6, poți"))
        self.rau("art. 6 nu apare în „Temei”", CHAT.replace("**Fă acum:**", "Apoi").replace("Da, poți", "Conform art. 6, poți"))

    def test_label_with_note_in_brackets(self):
        for eticheta in ("**Temei** (forma în vigoare la 24.12.2026):", "**Temei (forma de azi):**", "Temei (forma de azi):"):
            r = self.chat(CHAT.replace("**Temei:**", eticheta))
            self.assertEqual(r.returncode, 0, eticheta + r.stdout)
        r = self.chat(CHAT.replace("**Răspuns:**", "**Răspuns** (pe scurt):").replace("**Neverificat:**", "**Neverificat** (de căutat):"))
        self.assertEqual(r.returncode, 0, r.stdout)
        self.rau("„Temei:” apare de 0 ori", CHAT.replace("**Temei:**", "Temeiul legal (vechi) spune:"))

    def test_article_in_the_label_note_is_not_support(self):
        self.rau("„Temei:” nu are text", CHAT.replace("**Temei:** art. 5 alin. (1) din Legea 9/2020, „Termenul este de 45 de zile”: {url}",
                                                       "**Temei** (art. 5):"))

    def test_word_limit(self):
        def cu(n):   # n words in all
            baza = CHAT.replace("{url}", f"[Legea 9/2020]({URL})")
            are = len(baza.replace(f"[Legea 9/2020]({URL})", "Legea 9/2020").replace("*", "").split())
            return baza.replace("Data comunicării.", "Data comunicării." + " vorbă" * (n - are))
        self.assertEqual(self.chat(cu(550)).returncode, 0, self.chat(cu(550)).stdout)
        self.rau("551 de cuvinte; cel mult 550 de cuvinte", cu(551))
        self.rau("601 cuvinte", cu(601))
        # a link counts as its visible text: neither the address nor its title adds words
        self.assertEqual(self.chat(cu(550).replace(f"({URL})", f'({URL} "a b c d")')).returncode, 0)

    def test_model_text_in_italics_is_not_a_quote_from_law(self):
        for t in ("*„Vă rog să îmi comunicați decizia în scris”*", "*Vă scriu așa: „Vă rog să îmi comunicați decizia”, azi.*"):
            r = self.chat(CHAT.replace("Scrie contestația", "Scrie: " + t))
            self.assertEqual(r.returncode, 0, r.stdout)
        for t in ("**„Vă rog să îmi comunicați decizia în scris”**", "„Vă rog să îmi comunicați decizia în scris”",
                  "* „Vă rog să îmi comunicați decizia în scris” *", "*un* „Vă rog să îmi comunicați decizia” *doi*"):
            self.rau("nu apare literal", CHAT.replace("Scrie contestația", "Scrie: " + t))
        self.rau("nu apare literal", CHAT.replace("**Fă acum:** Scrie", "* punct: „Vă rog să îmi comunicați decizia”\n* alt punct\n**Fă acum:** Scrie"))
        # italics do not hide a quote from the section that must hold the law
        self.rau("nu apare literal", CHAT.replace("„Termenul este de 45 de zile”", "*„Termenul este de 90 de zile”*"))

    def test_missing_quote_message_says_what_quotes_are_for(self):
        self.rau("ghilimelele „…” sunt doar pentru citate din lege; un text-model se scrie cursiv",
                 CHAT.replace("Scrie contestația", "Scrie „Vă rog să îmi comunicați decizia”"))

    # --- false greens found by the review of 24.12.2026 ---

    def adauga(self, t):
        return CHAT.replace("Da, poți contesta decizia.", "Da, poți contesta decizia. " + t)

    def test_every_kind_of_quote_mark_is_read(self):
        for a, b in (("„", "”"), ("“", "”"), ("«", "»"), (",,", "''"), ("„", "“"), ("»", "«"), ("”", "”"), ('"', '"'), ("''", "''"),
                     ("‘", "’"), ("‹", "›"), ("‟", "”"), ("„", '"'), ("❝", "❞")):
            self.rau("nu apare literal", self.adauga(f"Legea spune {a}Termenul este de 90 de zile{b}."))
            r = self.chat(self.adauga(f"Legea spune {a}Termenul este de 45 de zile{b}."))
            self.assertEqual(r.returncode, 0, a + b + r.stdout)
        self.rau("ghilimele", self.adauga("Legea spune “Termenul este de 45 de zile."))
        self.rau("ghilimele", self.adauga("Legea spune «Termenul este de 45 de zile."))
        r = self.chat(self.adauga("Un ecran de 24\" și s-a 'dus; „Termenul «este» de 45 de zile”."))
        self.assertEqual(r.returncode, 0, r.stdout)

    def test_long_italic_text_absent_from_captures_is_announced(self):
        r = self.chat(self.adauga("*Termenul este de 90 de zile de la comunicare*"))
        self.assertEqual(r.returncode, 0, r.stdout)
        self.assertIn("ATENȚIE", r.stdout)
        for t in ("*Termenul este de 45 de zile, conform*", "*recurs*"):
            self.assertNotIn("ATENȚIE", self.chat(self.adauga(t)).stdout)

    def test_every_fragment_counts_in_one_article(self):
        for t in ("„Termenul este de […] 45 de zile, conform dispozițiilor”", "„Termenul este de […] 45 […] zile, conform dispozițiilor”",
                  "„… de la comunicare; […] de la publicare …”"):
            r = self.chat(self.adauga(t))
            self.assertEqual(r.returncode, 0, t + r.stdout)
        for t in ("„…Termenul este de […] 90 zile […] de la comunicare”",
                  "„Termenul este de […] 90 […] de la comunicare”",      # the short piece is not in the article
                  "„Termenul este de […] 5 de zile, conform dispozițiilor”",  # 45, not 5
                  "„de la publicare […] Termenul este de”",
                  "„Termenul este de […] Cererea se face în scris”",      # article 5, then article 6
                  "„45 […] de […] zile […] la”"):                          # nothing long enough to check
            self.rau("nu apare literal", self.adauga(t))
        self.rau("nu apare literal", self.adauga("„5 de zile, conform dispozițiilor”"))

    def test_short_fragment_must_be_near_its_neighbour(self):
        self.act = self.fisier("act.txt", ACT.replace("(3)\nHotărârea", "(3)\n" + "Alte reguli de procedură. " * 40 + "\n90 zile.\nHotărârea"))
        self.pune()
        self.rau("nu apare literal", self.adauga("„Termenul este de […] 90 zile […] este definitivă”"))

    def test_article_spellings_need_a_basis(self):
        for t in ("art 270", "art. nr. 270", "**art.** 270", "Art 270 alin. (1)"):
            self.rau("art. 270 nu apare în „Temei”", self.adauga(f"Vezi {t}."))
        self.rau("art. 5^1 nu apare în „Temei”", self.adauga("Vezi art. 5¹."))
        for t in ("art 5", "art. nr. 5", "**art.** 5"):
            self.assertEqual(self.chat(self.adauga(f"Vezi {t}.")).returncode, 0, t)

    TEMEI = "art. 5 alin. (1) din Legea 9/2020, „Termenul este de 45 de zile”: {url}"

    def cu_temei(self, temei, t):
        return self.chat(self.adauga(t).replace(self.TEMEI, temei))

    def test_article_of_another_act_needs_its_own_basis(self):
        muncii = "[Codul muncii]({url}), forma din 27.04.2026: art. 268 alin. (1), 270; art. 272."
        doua = muncii + " [Codul penal]({url}): art. 226. [OUG 96/2003]({url}): art. 21-23."
        for temei, t in (
                (muncii, "art. 268 Codul muncii"), (muncii, "art. 268 alin. (1) lit. a) din Codul muncii"), (muncii, "art. 268"),
                (muncii, "art. 268 C. muncii"), (muncii, "art. 268 din Legea nr. 53/2003"), (muncii, "Codul muncii, art. 272"),
                (muncii, "art. 268 și 270 din Codul Muncii"), (muncii, "art. 268 (termenul), iar Codul penal nu se aplică"),
                (doua, "art. 226 C. pen."), (doua, "art. 22 din Ordonanța de urgență a Guvernului nr. 96/2003"),
                (doua, "art. 226 din [Codul penal]({url})"), (doua, "art. 226 din noul Cod penal"),
                ("art. 268 din Codul muncii: {url}; art. 226 din Codul penal: {url}", "art. 226 Codul penal, art. 268 Codul muncii"),
                ("art. 6 din GDPR: {url}", "art. 6 din Regulamentul (UE) 2016/679"),
                ("[C. proc. civ.]({url}), art. 181-183", "art. 182 din Codul de procedură civilă"),
                ("[C. proc. civ.]({url}), art. 181-183", "art. 182 CPC"),
                ("art. 3 din Directiva 2011/83: {url}", "art. 3 din Directiva 2011/83/UE"),
                ("art. 3 din Regulamentul 1182/71: {url}", "art. 3 din Regulamentul (CEE, Euratom) nr. 1182/71")):
            r = self.cu_temei(temei, f"Se aplică {t}.")
            self.assertEqual(r.returncode, 0, (temei, t, r.stdout))
        for temei, t, nr in (
                (muncii, "art. 268 Codul penal", "268"), (muncii, "art. 268 alin. (1) din Codul de procedură civilă", "268"),
                (muncii, "**art. 268** din Codul **penal**", "268"), (muncii, "Codul penal, art. 268", "268"),
                (muncii, "art. 268 și 270 C. pen.", "270"), (muncii, "art. 268 din Legea 9/2020", "268"),
                (muncii, "art. 268 din [Codul penal](https://x.ro/a_b)", "268"), (muncii, "art. 268 CPP", "268"),
                (doua, "art. 268 Codul penal", "268"), (doua, "art. 226 Codul muncii", "226"), (doua, "art. 21 din Codul penal", "21"),
                (doua, "art. 268 din vechiul Cod al muncii, art. 226 din vechiul Cod penal", "226"),
                ("art. 268 din Codul muncii: {url}; art. 226 din Codul penal: {url}", "art. 268 Codul penal", "268"),
                ("[C. proc. civ.]({url}), art. 182", "art. 182 C. proc. pen.", "182")):
            r = self.cu_temei(temei, f"Se aplică {t}.")
            self.assertEqual(r.returncode, 1, (temei, t, r.stdout))
            self.assertRegex(r.stdout, rf"art\. {nr} .*alt act", (temei, t))

    def test_an_act_mentioned_in_passing_does_not_take_the_articles(self):
        m = "[Codul muncii]({url})"
        for temei in (m + ", art. 60 (RIL nr. 18/2025), art. 268", m + ", art. 60, Decizia CCR nr. 12/2020; art. 268",
                      m + ", art. 60; Decizia nr. 39/2024 a Înaltei Curți; art. 268", m + ", art. 268 (RIL nr. 18/2025)",
                      m + ", art. 60 (HP nr. 45/2020)\nart. 268", m + ", art. 60; HP nr. 45/2020, art. 268",
                      m + ", republicat, cu modificările aduse de Legea 283/2024: art. 268",
                      m + ", modificat prin Legea 283/2024 și OUG 5/2025, art. 268",
                      m + ", aprobat prin Legea nr. 53/2003, completat de OUG 1/2024: art. 60; art. 268",
                      m + ", art. 60 (textul din Legea 283/2024); art. 268"):
            r = self.cu_temei(temei, "Se aplică art. 268 din Codul muncii.")
            self.assertEqual(r.returncode, 0, (temei, r.stdout))
            r = self.cu_temei(temei, "Se aplică art. 268 din Legea 283/2024.")  # and the reverse is still an error
            self.assertIn("alt act", r.stdout, temei)
        # named right at the article, the amending act does hold it
        r = self.cu_temei(m + ", modificat prin Legea 283/2024; art. 5 din Legea 283/2024", "Vezi art. 5 din Legea 283/2024.")
        self.assertEqual(r.returncode, 0, r.stdout)
        # an act and its article inside the same brackets belong together
        r = self.cu_temei(m + ", art. 60 (și Codul penal, art. 226); art. 268", "Vezi art. 226 C. pen. și art. 268 C. muncii.")
        self.assertEqual(r.returncode, 0, r.stdout)
        # the same in the answer itself
        for t in ("După RIL 18/2025, art. 268 se aplică.", "Spre deosebire de Codul civil, art. 268 dă 45 de zile.",
                  "Pe lângă Codul civil, art. 268 dă un termen."):
            r = self.cu_temei(m + ", art. 268", t)
            self.assertEqual(r.returncode, 0, (t, r.stdout))

    def test_the_name_and_the_link_of_an_act_both_count(self):
        for titlu, url, nume, scris in (
                ("LEGE nr. 331 din 8 octombrie 2024", URL, "Codul silvic", "Codul silvic"),
                ("LEGE nr. 331 din 8 octombrie 2024", URL, "Codul silvic", "Legea 331/2024"),
                ("", "https://publications.europa.eu/resource/celex/31993L0013", "Directiva 93/13/CEE", "Directiva 93/13"),
                ("", "https://publications.europa.eu/resource/celex/31985L0374", "Directiva 85/374/CEE", "Directiva 85/374/CEE"),
                ("", "https://publications.europa.eu/resource/celex/32011L0083", "Directiva 2011/83/UE", "Directiva 2011/83"),
                ("LEGE nr. 554 din 2 decembrie 2004", URL, "Legea 554/2004", "Legea 554/04")):
            self.pune(titlu=titlu, url=url)
            self.fisier("alt.manifest.json", json.dumps({**json.loads(self.man.read_text(encoding="utf-8")), "url": URL}))
            r = self.cu_temei(f"[{nume}]({url}), art. 6", f"Vezi art. 6 din {scris}.")
            self.assertEqual(r.returncode, 0, (nume, scris, r.stdout))
        # the link of one known code under the name of another one stays an error
        self.pune(titlu="CODUL MUNCII din 24 ianuarie 2003")
        self.assertIn("alt act", self.cu_temei("[Codul penal]({url}), art. 6", "Vezi art. 6 din Codul penal.").stdout)

    def test_very_long_text_is_refused_before_parsing(self):
        import time
        t0 = time.monotonic()
        self.rau("prea lung", CHAT + "[" * 100_000)
        self.assertLess(time.monotonic() - t0, 5)

    def test_act_known_from_the_title_of_the_capture(self):
        self.pune(titlu="CODUL MUNCII din 24 ianuarie 2003 (**republicat**)")
        self.assertEqual(self.cu_temei("art. 5, „Termenul este de 45 de zile”: {url}", "Vezi art. 5 Codul muncii.").returncode, 0)
        r = self.cu_temei("art. 5, „Termenul este de 45 de zile”: {url}", "Vezi art. 5 Codul penal.")
        self.assertIn("alt act", r.stdout)

    def test_basis_needs_a_captured_link_and_a_healthy_capture(self):
        self.rau("niciun link", CHAT.replace(": {url}", ""))
        self.rau("niciun link", CHAT.replace("{url}", "legislatie.just.ro"))
        self.pune(test_sanatate="RESPINS: captcha")
        fara = CHAT.replace("„Termenul este de 45 de zile”: ", "")
        self.rau("nicio captură sănătoasă", fara)

    def test_originally_published_text_must_be_named(self):
        ini = dict(sursa_text="http://legislatie.just.ro/apiws/FreeWebService.svc/SOAP",
                   clasa_sursei="serviciul SOAP oficial al portalului (http); forma publicată inițial, NU forma consolidată")
        self.pune(**ini)
        self.rau("forma publicată inițial", CHAT)
        self.rau("forma publicată inițial", CHAT.replace("„Termenul este de 45 de zile”: ", ""))
        for t in ("din Legea 9/2020 (forma publicată inițial),", "din Legea 9/2020, *forma publicată inițial*,"):
            r = self.chat(CHAT.replace("din Legea 9/2020,", t))
            self.assertEqual(r.returncode, 0, r.stdout)
        # the words must be about that act, not about another one
        alt = URL + "8"
        self.fisier("alt.manifest.json", json.dumps({"url": alt, "fisier_txt": "act.txt", "test_sanatate": "OK", "sha256_txt":
                    hashlib.sha256(self.act.read_bytes()).hexdigest(), **ini, "titlu": "LEGE nr. 8 din 1 mai 2019"}))
        self.rau(URL + ":", CHAT.replace("{url}", "{url}; [Legea 8/2019](" + alt + "), forma publicată inițial, art. 6"))
        self.rau(URL + ":", CHAT.replace("{url}", "{url}, [Legea 8/2019](" + alt + "), forma publicată inițial, art. 6"))
        # the same text also captured in its consolidated form: nothing to say
        self.pune()
        self.assertEqual(self.chat(CHAT).returncode, 0)

    def test_chat_needs_surse(self):
        self.assertEqual(run("verifica_memo.py", self.fisier("r.md", CHAT), "--chat").returncode, 2)


if __name__ == "__main__":
    unittest.main()
