"""Offline tests: termen.py. All dates are hand-computed. The quotes in the fixture are dummies."""
import contextlib, datetime as dt, io, json, sys, tempfile, unittest
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(ROOT / "scripts"))
import termen  # noqa: E402

REGULI = ROOT / "references" / "reguli_termene.json"
CAMPURI = {"articol", "act", "url", "accesat_utc", "sha256_12", "citat"}
D = dt.date


class TestTermen(unittest.TestCase):
    def setUp(self):
        d = tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        self.f = Path(d.name) / "reguli.json"
        self.reguli = json.loads(REGULI.read_text(encoding="utf-8"))
        for v in self.reguli.values():
            v.update(citat="citat de probă", accesat_utc="2026-12-24T00:00:00Z", sha256_12="0" * 12)
        self.scrie()

    def scrie(self):
        self.f.write_text(json.dumps(self.reguli), encoding="utf-8")

    def cli(self, *arg, azi=None):
        out = io.StringIO()
        cod = 0
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            try:
                termen.main(list(arg), reguli=self.f, **({"azi": azi} if azi else {}))
            except SystemExit as e:
                cod = e.code or 0
        return cod, out.getvalue()

    def t(self, start, durata, regim, asteptat):
        cod, out = self.cli("--de-la", start, "--durata", durata, "--regim", regim, "--temei", "art. 1",
                            "--eveniment", "comunicarea")
        self.assertEqual(cod, 0, out)
        self.assertIn(f"Ultima zi: ", out)
        linie = next(l for l in out.splitlines() if l.startswith("Ultima zi: "))
        self.assertIn(f"({asteptat})", linie, f"{start} {durata} {regim}")
        return out

    def test_easter(self):
        self.assertEqual([termen.pasti(a) for a in (2024, 2025, 2026, 2027, 2028)],
                         [D(2024, 5, 5), D(2025, 4, 20), D(2026, 4, 12), D(2027, 5, 2), D(2028, 4, 16)])

    def test_holidays_2026(self):
        s = termen.sarbatori(2026)
        self.assertEqual(sorted(s), [D(2026, 1, 1), D(2026, 1, 2), D(2026, 1, 6), D(2026, 1, 7), D(2026, 1, 24),
                                     D(2026, 4, 10), D(2026, 4, 12), D(2026, 4, 13), D(2026, 5, 1), D(2026, 5, 31),
                                     D(2026, 6, 1), D(2026, 8, 15), D(2026, 11, 30), D(2026, 12, 1), D(2026, 12, 25),
                                     D(2026, 12, 26)])  # 1 June 2026 is both Children's Day and Pentecost Monday

    def test_procedural_days(self):
        out = self.t("2026-12-24", "45z", "procedural", "2027-02-08")
        self.assertIn("luni, 8 februarie 2027", out)
        self.assertIn("vineri, 5 februarie 2027", out)  # safe date
        self.assertIn("citat de probă", out)
        self.t("2026-12-10", "15z", "procedural", "2026-12-28")
        self.t("2025-12-01", "15z", "procedural", "2025-12-17")
        self.t("2025-12-01", "15z", "civil", "2025-12-17")

    def test_months_clamped(self):
        self.t("2024-01-31", "1l", "procedural", "2024-02-29")      # Thursday
        self.t("2025-01-31", "1l", "procedural", "2025-02-28")      # Friday
        self.t("2026-01-31", "1l", "civil", "2026-03-02")           # 28 Feb is a Saturday
        self.t("2024-02-29", "1a", "civil", "2025-02-28")
        self.t("2026-11-10", "3l", "penal", "2027-02-10")
        self.t("2025-12-31", "2l", "ue", "2026-03-02")              # 28 Feb 2026, Saturday
        self.t("2026-12-24", "2s", "procedural", "2027-01-08")      # 7 Jan is a holiday

    def test_last_day_good_friday_and_new_year(self):
        self.t("2026-03-10", "1l", "procedural", "2026-04-14")      # Fri 10, weekend, Mon 13 Easter
        out = self.t("2026-12-01", "1l", "civil", "2027-01-04")     # Fri 1, Sat 2, Sun 3
        self.assertIn("Hotărâre", out)

    def test_penal(self):
        self.t("2025-12-01", "15z", "penal", "2025-12-17")
        self.t("2026-12-10", "15z", "penal", "2026-12-28")
        cod, out = self.cli("--de-la", "2026-12-10", "--durata", "2s", "--regim", "penal", "--temei", "a", "--eveniment", "b")
        self.assertEqual(cod, 2, out)

    def test_notice_period_not_computed(self):
        # Codul muncii counts notice in working days; the script counts calendar days, so it must refuse, not approximate
        for regim, temei in (("preaviz", "art. 75"), ("civil", "art. 81 alin. (4) Codul muncii, 20 de zile lucrătoare"),
                             ("civil", "preaviz, art. 75 Codul muncii")):
            cod, out = self.cli("--de-la", "2026-12-01", "--durata", "20z", "--regim", regim, "--temei", temei,
                                "--eveniment", "b")
            self.assertEqual(cod, 2, out)
            self.assertIn("zile lucrătoare", out)

    def test_notice_recognised_from_the_event_and_the_article(self):
        for temei, ev in (("art. 75 alin. (1) Codul muncii", "primirea preavizului"), ("art. 1", "primirea preavizului"),
                          ("art. 75 alin. (1) Codul muncii", "comunicarea"), ("art. 81 C. muncii", "comunicarea"),
                          ("art 81 din Legea nr. 53/2003", "comunicarea"), ("Codul muncii, art. 74-76", "comunicarea"),
                          ("art. 5", "prima din cele 20 de zile lucrătoare")):
            cod, out = self.cli("--de-la", "2026-12-01", "--durata", "20z", "--regim", "civil", "--temei", temei,
                                "--eveniment", ev)
            self.assertEqual(cod, 2, (temei, ev, out))
            self.assertIn("preavizul din Codul muncii", out)
        for temei in ("art. 268 alin. (1) Codul muncii", "art. 75 C. proc. civ.", "art. 281 Codul muncii"):
            self.assertEqual(self.cli("--de-la", "2026-12-01", "--durata", "45z", "--regim", "procedural", "--temei", temei,
                                      "--eveniment", "comunicarea")[0], 0, temei)
        self.assertEqual(self.cu("--minim", eveniment="primirea preavizului de către chiriaș")[0], 0)
        self.assertEqual(self.cu("--minim", temei="art 75 alin. (1) C. muncii")[0], 2)

    def test_dismissal_with_or_without_notice_is_computed(self):
        for ev, asteptat in (("comunicarea deciziei de concediere, fără preaviz", 0), ("primirea deciziei de concediere cu preaviz", 0),
                             ("primirea deciziei de concediere cu 20 de zile de preaviz", 0), ("încetarea contractului după preaviz", 0),
                             ("primirea preavizului", 2), ("ziua în care am primit preavizul", 2), ("comunicarea deciziei de preaviz", 2),
                             ("preaviz", 2)):
            cod, out = self.cli("--de-la", "2026-12-24", "--durata", "45z", "--regim", "procedural", "--temei",
                                "art. 268 alin. (1) lit. a) Codul muncii", "--eveniment", ev)
            self.assertEqual(cod, asteptat, (ev, out))

    def test_deadline_already_over(self):
        arg = ("--de-la", "2026-10-01", "--durata", "45z", "--regim", "civil", "--temei", "art. 1", "--eveniment", "comunicarea")
        cod, out = self.cli(*arg, azi=D(2026, 11, 17))      # 1 Oct + 46 days = Monday 16 Nov 2026
        self.assertEqual(cod, 0, out)
        self.assertIn("ATENȚIE: termenul calculat a trecut", out)
        self.assertRegex(out, "repunerea în termen.* propriul ei termen, scurt")
        for azi in (D(2026, 11, 16), D(2026, 10, 2)):
            self.assertNotIn("a trecut", self.cli(*arg, azi=azi)[1])
        self.assertNotIn("a trecut", self.cu("--minim", de_la="2026-01-05")[1])  # there the end is not a lost deadline

    def test_ue(self):
        self.t("2025-12-01", "15z", "ue", "2025-12-16")
        self.t("2026-12-10", "15z", "ue", "2026-12-28")             # 25 Dec, Friday
        self.assertIn("două zile lucrătoare", self.t("2026-12-24", "2z", "ue", "2026-12-28"))

    def test_missing_fact(self):
        plin = {"--de-la": "2026-12-24", "--durata": "45z", "--regim": "civil", "--temei": "art. 1", "--eveniment": "x"}
        for lipsa in plin:
            cod, out = self.cli(*[y for k, v in plin.items() if k != lipsa for y in (k, v)])
            self.assertEqual(cod, 2, lipsa)
            self.assertIn(lipsa, out)
            self.assertIn("nu poate fi calculat", out)
        cod, out = self.cli(*[y for k, v in {**plin, "--temei": " "}.items() for y in (k, v)])
        self.assertEqual(cod, 2)

    def test_bad_values(self):
        for k, v in (("--de-la", "24.12.2026"), ("--de-la", "2026-02-30"), ("--durata", "45"), ("--durata", "0z"),
                     ("--durata", "45zl"), ("--regim", "fiscal"), ("--durata", "20a"), ("--de-la", "2022-01-01"),
                     ("--de-la", "9999-12-31"), ("--durata", "9999a")):
            arg = {"--de-la": "2026-12-24", "--durata": "45z", "--regim": "civil", "--temei": "t", "--eveniment": "x", k: v}
            cod, out = self.cli(*[y for p in arg.items() for y in p])
            self.assertEqual(cod, 2, f"{k} {v} {out}")

    def test_end_year_after_extension(self):
        cod, _ = self.cli("--de-la", "2035-11-30", "--durata", "1l", "--regim", "civil", "--temei", "t", "--eveniment", "x")
        self.assertEqual(cod, 0)  # 30 Dec 2035 is a Sunday -> Monday 31 Dec 2035
        cod, _ = self.cli("--de-la", "2035-12-31", "--durata", "1z", "--regim", "civil", "--temei", "t", "--eveniment", "x")
        self.assertEqual(cod, 2)

    def test_unverified_rule_refuses(self):
        for cheie in ("civil", "sarbatori"):
            vechi = self.reguli[cheie]["citat"]
            self.reguli[cheie]["citat"] = None
            self.scrie()
            cod, out = self.cli("--de-la", "2026-12-24", "--durata", "45z", "--regim", "civil", "--temei", "t", "--eveniment", "x")
            self.assertEqual(cod, 2)
            self.assertIn("text neverificat", out)
            self.reguli[cheie]["citat"] = vechi

    # --- friction found in the practice runs of 24.12.2026 ---

    BAZA = {"--de-la": "2026-12-01", "--durata": "60z", "--regim": "civil", "--temei": "art. 1.825 C. civ.",
            "--eveniment": "notificarea"}

    def cu(self, *steaguri, **kw):
        arg = {**self.BAZA, **{"--" + k.replace("_", "-"): v for k, v in kw.items()}}
        return self.cli(*[y for p in arg.items() for y in p], *steaguri)

    def test_minimum_notice_is_safe_after_the_end(self):
        # art. 2.553 C. civ.: neither the first nor the last day counts, so 1 Dec 2026 + 61 days = Sunday 31 Jan 2027,
        # extended to Monday 1 Feb; the first working day after it is Tuesday 2 Feb
        cod, out = self.cu("--minim")
        self.assertEqual(cod, 0, out)
        self.assertIn("Ultima zi a preavizului: luni, 1 februarie 2027 (2027-02-01)", out)
        self.assertIn("Efectul e sigur din: marți, 2 februarie 2027 (2027-02-02)", out)
        self.assertNotIn("data sigură", out.lower())
        self.assertNotIn("nu lăsa pe ultima zi", out)
        # the end is a Friday, a working day: the next working day, not the same one
        cod, out = self.cu("--minim", durata="9z")
        self.assertIn("Ultima zi a preavizului: vineri, 11 decembrie 2026", out)
        self.assertIn("Efectul e sigur din: luni, 14 decembrie 2026", out)
        cod, out = self.cu("--minim", durata="29z")
        self.assertIn("Ultima zi a preavizului: joi, 31 decembrie 2026", out)
        self.assertIn("Efectul e sigur din: luni, 4 ianuarie 2027", out)   # 1-2 Jan holidays, then Sunday
        cod, out = self.cu("--minim", durata="2l")
        self.assertIn("Ultima zi a preavizului: luni, 1 februarie 2027", out)
        self.assertIn("Efectul e sigur din: marți, 2 februarie 2027", out)

    def test_minimum_notice_word_allowed_only_with_flag_and_never_in_working_days(self):
        self.assertEqual(self.cu("--minim", temei="art. 1.825 C. civ., preaviz de 60 de zile")[0], 0)
        self.assertEqual(self.cu(temei="art. 1.825 C. civ., preaviz de 60 de zile")[0], 2)
        for t in ("art. 75 Codul muncii, 20 de zile lucrătoare", "art. 81, zile lucratoare"):
            cod, out = self.cu("--minim", temei=t)
            self.assertEqual(cod, 2)
            self.assertIn("zile lucrătoare", out)
        for t in ("preaviz, art. 75 Codul muncii", "preaviz, art. 81 alin. (4) C. muncii", "preaviz, Legea nr. 53/2003"):
            self.assertEqual(self.cu("--minim", temei=t)[0], 2, t)          # these are in working days by law

    def test_minimum_notice_past_the_known_holidays(self):
        self.assertEqual(self.cu(de_la="2035-11-30", durata="1l")[0], 0)             # ends on Monday 31 Dec 2035
        self.assertEqual(self.cu("--minim", de_la="2035-11-30", durata="1l")[0], 2)  # the effect would be in 2036

    def test_approximate_start_makes_the_date_conditional(self):
        cod, out = self.cu("--data-aproximativa")
        self.assertEqual(cod, 0, out)
        self.assertIn("sigură doar dacă evenimentul nu a fost mai devreme de marți, 1 decembrie 2026", out)
        self.assertNotIn("Data sigură (", out)
        cod, out = self.cu("--data-aproximativa", "--minim")
        self.assertIn("doar dacă evenimentul nu a fost mai târziu de marți, 1 decembrie 2026", out)
        self.assertNotIn("aproximativ", self.cu()[1])

    def test_help_explains_every_option(self):
        cod, out = self.cli("--help")
        self.assertEqual(cod, 0)
        plat = " ".join(out.split())
        for x in ("--de-la", "--durata", "--regim", "--temei", "--eveniment", "--minim", "--data-aproximativa",
                  "procedural", "penal", "civil", "ue", "45z", "2s", "1l", "3a", "AAAA-LL-ZZ", "C. proc. civ. art. 181-182"):
            self.assertIn(x, plat)

    def test_shipped_rules_file_shape(self):
        r = json.loads(REGULI.read_text(encoding="utf-8"))
        self.assertEqual(set(r), {"procedural", "penal", "civil", "ue", "sarbatori"})
        for k, v in r.items():
            self.assertEqual(set(v), CAMPURI, k)
            self.assertTrue(v["articol"] and v["act"] and v["url"].startswith("https://"), k)
            self.assertIn(sum(v[c] is None for c in ("citat", "accesat_utc", "sha256_12")), (0, 3), k)


if __name__ == "__main__":
    unittest.main()
