"""Offline tests: legis.py (SOAP) and ue.py (Cellar SPARQL) with injected openers."""
import contextlib, html, io, json, re, sys, tempfile, unittest, urllib.error, urllib.parse
import xml.etree.ElementTree as ET
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "scripts"))
sys.path.insert(0, str(Path(__file__).resolve().parent))
import legis, retea, ue  # noqa: E401,E402
from test_retea import Lume, Resp, http  # noqa: E402

ETICHETA = "text așa cum a fost publicat, NU forma în vigoare; deschide linkul https înainte de citare"
PLIC = '<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body>{}</s:Body></s:Envelope>'


def rand(titlu, tip="LEGE", nr="1", data="2024-05-01", emitent="PARLAMENTUL", id="10", text="Text"):
    c = {"DataVigoare": data, "Emitent": emitent, "LinkHtml": f"http://legislatie.just.ro/Public/DetaliiDocument/{id}",
         "Numar": nr, "Text": text, "TipAct": tip, "Titlu": titlu}
    return "<a:Legi>" + "".join(f"<a:{k}>{html.escape(v)}</a:{k}>" for k, v in c.items()) + "</a:Legi>"


def raspuns(*randuri):
    return PLIC.format('<SearchResponse xmlns="http://tempuri.org/"><SearchResult xmlns:a="urn:x">' + "".join(randuri) +
                       "</SearchResult></SearchResponse>")


FAULT = PLIC.format("<s:Fault><faultcode>s:Client</faultcode><faultstring>TOKEN INVALID SAU EXPIRAT</faultstring></s:Fault>")


def fault500(text=FAULT):
    return urllib.error.HTTPError("u", 500, "x", {"Content-Type": "text/xml"}, io.BytesIO(text.encode()))


class Baza(unittest.TestCase):
    def setUp(self):
        d = tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        self.dir = Path(d.name)
        self.cereri, self.jetoane = [], 0

    def ruleaza(self, modul, opener, arg):
        l, out, cod = Lume(None), io.StringIO(), 0
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            try:
                modul.main(list(arg), opener=opener, somn=l.somn, ceas=l.ceas, dosar=self.dir)
            except SystemExit as e:
                cod = e.code or 0
        return cod, out.getvalue()

    def soap(self, cauta, *arg):
        """cauta(phrase in title, page, request body) -> XML string or exception."""
        def opener(req, timeout):
            corp = req.data.decode("utf-8")
            self.assertEqual((req.full_url, req.get_method()), (retea.SOAP_URL, "POST"))
            if "GetToken" in corp:
                self.jetoane += 1
                x = PLIC.format('<GetTokenResponse xmlns="http://tempuri.org/"><GetTokenResult>'
                                f'J{self.jetoane}</GetTokenResult></GetTokenResponse>')
            else:
                self.cereri.append(corp)
                m = re.search(r"<d:SearchTitlu>(.*?)</d:SearchTitlu>", corp)
                x = cauta(html.unescape(m.group(1)) if m else None,
                          int(re.search(r"NumarPagina>(\d+)", corp).group(1)), corp)
            if isinstance(x, Exception):
                raise x
            return Resp(x if isinstance(x, bytes) else x.encode("utf-8"), "text/xml; charset=utf-8", req.full_url)
        return self.ruleaza(legis, opener, arg)


def o_pagina(*randuri):
    return lambda titlu, pag, corp: raspuns(*randuri) if pag == 0 else raspuns()


def plina(titlu):
    return lambda t, p, c: raspuns(*[rand(titlu, id=str(p * 100 + i)) for i in range(20)])


class TestLegis(Baza):
    def test_cauta(self):
        r = o_pagina(rand("LEGE nr. 53 din 24 ianuarie 2003", nr="53", id="128646"),
                     rand("DECRET nr. 53 din 2003", tip="DECRET", nr="53", id="5"))
        cod, out = self.soap(r, "cauta", "--tip", "lege", "--nr", "53", "--an", "2003")
        self.assertEqual(cod, 0, out)
        self.assertIn("https://legislatie.just.ro/Public/DetaliiDocument/128646", out)
        self.assertNotIn("DECRET", out)
        self.assertNotIn("http://", out)
        self.assertIn(ETICHETA, out)
        cod, out = self.soap(r, "cauta", "--nr", "53", "--json")
        self.assertEqual((cod, len(json.loads(out)["rezultate"]), json.loads(out)["eticheta"]), (0, 2, ETICHETA))

    def test_type_filter_never_hides_what_it_dropped(self):
        # live case of 24.12.2026: "--tip OUG" and "--tip ORDONANȚĂ" answered NEGĂSIT for OUG 140/2021
        r = o_pagina(rand("OUG nr. 140", tip="ORDONANȚĂ DE URGENȚĂ", nr="140"), rand("DECIZIE nr. 140", tip="DECIZIE", nr="140"))
        self.assertEqual(self.soap(r, "cauta", "--nr", "140", "--tip", "OUG")[0], 0)
        cod, out = self.soap(r, "cauta", "--nr", "140", "--tip", "ORDONANȚĂ")
        self.assertEqual(cod, 4)
        self.assertIn("ORDONANȚĂ DE URGENȚĂ", out)
        self.assertIn("DECIZIE", out)

    def test_max_is_announced(self):
        cod, out = self.soap(plina("abc"), "cauta", "--titlu", "abc", "--max", "5", "--json")
        self.assertEqual((cod, len(json.loads(out)["rezultate"]), json.loads(out)["incomplet"]), (0, 5, True))

    def test_emitent_with_question_marks(self):
        r = o_pagina(rand("DECIZIE nr. 1", tip="DECIZIE", emitent="CURTEA CONSTITU?IONAL?"))
        self.assertEqual(self.soap(r, "cauta", "--titlu", "x", "--emitent", "Curtea Constituțională")[0], 0)
        self.assertEqual(self.soap(r, "cauta", "--titlu", "x", "--emitent", "Înalta Curte")[0], 4)

    def test_zero_is_exit4_and_not_proof(self):
        cod, out = self.soap(o_pagina(), "cauta", "--text", "decizie concediere")
        self.assertEqual(cod, 4)
        self.assertIn("nu dovedește", out)
        self.assertIn("altă formă", out)

    def test_errors_are_exit1_never_zero_results(self):
        rele = [lambda: urllib.error.URLError("oprit"), lambda: http(500), lambda: "nu e xml",
                lambda: PLIC.format("<Altceva/>"), lambda: FAULT, lambda: http(404),
                lambda: '<!DOCTYPE x [<!ENTITY a "b">]>' + raspuns(), lambda: raspuns().encode("utf-16"),
                lambda: PLIC.format("<SearchResponse><SearchResult><Eroare>x</Eroare></SearchResult></SearchResponse>")]
        for x in rele:
            cod, out = self.soap(lambda t, p, c, x=x: x(), "cauta", "--titlu", "abc")
            self.assertEqual(cod, 1, f"{x()!r} {out}")
            self.assertNotIn("nu dovedește", out)
        l = Lume(http(429))
        self.assertEqual(self.ruleaza(legis, l.opener, ["cauta", "--titlu", "abc"])[0], 1)

    def test_error_on_second_page_is_not_a_short_list(self):
        r = lambda t, p, c: raspuns(rand("Legea nr. 53/2003")) if p == 0 else http(500)
        self.assertEqual(self.soap(r, "modificari", "--nr", "53", "--an", "2003")[0], 1)

    def test_size_cap(self):
        vechi, retea.MAX_BYTES = retea.MAX_BYTES, 700
        try:
            self.assertEqual(self.soap(o_pagina(rand("a" * 900)), "cauta", "--titlu", "abc")[0], 1)
        finally:
            retea.MAX_BYTES = vechi

    def test_token_renewed_once(self):
        r = lambda t, p, c: FAULT if "J1<" in c else raspuns(rand("X")) if p == 0 else raspuns()
        self.assertEqual(self.soap(r, "cauta", "--titlu", "abc")[0], 0)
        self.assertEqual(self.jetoane, 2)
        for mereu in (lambda *a: FAULT, lambda *a: fault500()):
            self.jetoane = 0
            cod, out = self.soap(mereu, "cauta", "--titlu", "abc")
            self.assertEqual((cod, self.jetoane), (1, 2))
            self.assertIn("TOKEN", out)

    def test_xml_injection_escaped(self):
        rau = 'x</d:SearchTitlu><d:SearchAn>1</d:SearchAn>&"<!--'
        self.soap(o_pagina(), "cauta", "--titlu", rau)
        r = ET.fromstring(self.cereri[0])
        self.assertEqual([e.text for e in r.iter() if e.tag.endswith("SearchTitlu")], [rau])

    def test_bad_arguments_exit2(self):
        for a in (["cauta"], ["cauta", "--tip", "LEGE"], ["cauta", "--titlu", "a\x01b"], ["cauta", "--nr", "5 OR 1"],
                  ["cauta", "--an", "20"], ["cauta", "--titlu", "a", "--max", "0"], ["cauta", "--titlu", " "],
                  ["modificari", "--nr", "53"], ["modificari", "--nr", "53", "--an", "2003", "--dupa", "ieri"],
                  ["decizii", "--nr", "53", "--an", "2003", "--articol", "x y"]):
            self.assertEqual(self.soap(lambda *x: self.fail("cerere"), *a)[0], 2, a)

    def test_modificari_exact_number(self):
        r = [rand("LEGE nr. 7 pentru modificarea Ordonanței nr. 2/2001", id="1"),
             rand("LEGE nr. 8 pentru modificarea Legii nr. 12/2001", id="2"), rand("LEGE pentru 2/2001x", id="3"),
             rand("LEGE pentru 2/20011", id="4"), rand("LEGE privind 1.2/2001", id="5"),
             rand("DECRET privind promulgarea Legii pentru modificarea Ordonanței nr. 2/2001", tip="DECRET", id="6"),
             rand("LEGE veche nr.2/2001", id="7", data="2002-01-01"), rand("LEGE fără dată 2/2001", id="8", data="")]

        def ids(o):
            return [x["link"].rsplit("/", 1)[1] for x in json.loads(o)["rezultate"]]
        cod, out = self.soap(o_pagina(*r), "modificari", "--nr", "2", "--an", "2001", "--json")
        self.assertEqual((cod, ids(out)), (0, ["1", "7", "8"]), out)
        cod, out = self.soap(o_pagina(*r), "modificari", "--nr", "2", "--an", "2001", "--dupa", "2024-01-01", "--json")
        self.assertEqual(ids(out), ["1", "8"])  # an unknown date is never dropped
        self.assertIn("unele acte normative", out)

    def test_modificari_thousands_separator(self):
        def r(t, p, c):
            if p:
                return raspuns()
            return raspuns(rand("Legea nr. 1.234/2020", id="1") if t == "1.234/2020" else rand("L. 1234/2020", id="2"))
        for nr in ("1234", "1.234"):
            cod, out = self.soap(r, "modificari", "--nr", nr, "--an", "2020", "--json")
            self.assertEqual(len(json.loads(out)["rezultate"]), 2, out)

    def test_paging_and_limit(self):
        r = lambda t, p, c: plina("L. 53/2003")(t, p, c) if p < 3 else raspuns()
        cod, out = self.soap(r, "modificari", "--nr", "53", "--an", "2003", "--json")
        self.assertEqual((len(json.loads(out)["rezultate"]), json.loads(out)["incomplet"]), (60, False))
        self.cereri.clear()
        cod, out = self.soap(plina("L. 53/2003"), "modificari", "--nr", "53", "--an", "2003")
        self.assertEqual((cod, len(self.cereri)), (0, 10))
        self.assertIn("INCOMPLET", out)
        cod, out = self.soap(plina("alt act"), "modificari", "--nr", "53", "--an", "2003")
        self.assertEqual(cod, 4)
        self.assertIn("INCOMPLET", out)

    def test_decizii(self):
        ccr = dict(tip="DECIZIE", emitent="CURTEA CONSTITU?IONAL?")
        iccj = dict(tip="DECIZIE", emitent="ÎNALTA CURTE DE CASA?IE ?I JUSTI?IE")
        disp = ("Motive... instanța DECIDE: ceva citat.\nPENTRU ACESTE MOTIVE\nÎn numele legii\nD E C I D E:\n"
                "Respinge, ca inadmisibilă, excepția. " + "x" * 900)
        r = [rand("DECIZIE nr. 5 din 14 mai 2020 art. 268 alin. (1) din Codul muncii", nr="5", id="1", text=disp, **ccr),
             rand("DECIZIE nr. 6 din 2 iunie 2021 art. 266-269 din Legea nr. 53/2003", nr="6", id="2",
                  text="În numele legii Admite recursul.", **iccj),
             rand("DECIZIE nr. 7 art. 2681 din Legea nr. 53/2003", id="3", **ccr),
             rand("DECIZIE nr. 8 art. 268 din Legea nr. 8/1996", id="4", **ccr),
             rand("LEGE art. 268 din Legea nr. 53/2003", id="5"),
             rand("DECIZIE nr. 9 referitoare la Legea nr. 53/2003", nr="9", id="6", **iccj)]
        baza = ["decizii", "--nr", "53", "--an", "2003", "--articol"]
        cod, out = self.soap(o_pagina(*r), *baza, "268", "--denumire", "codul muncii", "--json")
        j = json.loads(out)
        self.assertEqual([x["nr"] for x in j["rezultate"]], ["5", "6"], out)
        self.assertEqual(j["rezultate"][0]["data_act"], "2020-05-14")
        self.assertTrue(j["rezultate"][0]["dispozitiv"].startswith("Respinge, ca inadmisibilă"))
        self.assertLessEqual(len(j["rezultate"][0]["dispozitiv"]), 401)
        self.assertTrue(j["rezultate"][1]["dispozitiv"].startswith("Admite"))
        self.assertIn("1 decizii numesc actul fără articol", out)
        self.assertEqual(self.soap(o_pagina(*r), *baza, "26")[0], 4)

    def test_foreign_link_not_trusted(self):
        x = rand("L").replace("http://legislatie.just.ro/", "http://evil.example/")
        self.assertNotIn("evil", self.soap(o_pagina(x), "cauta", "--titlu", "abc")[1])


def sparql(*randuri):
    return json.dumps({"head": {}, "results": {"bindings": [
        {k: {"type": "literal", "value": v} for k, v in r.items()} for r in randuri]}}).encode("utf-8")


class TestUe(Baza):
    V = [{"data_act": "2004-02-11", "celex": "02004R0261-20050217"}]
    H = [{"celex": "62019CJ0001", "data": "2020-01-02", "nota": "A07P1LA"},
         {"celex": "62019CJ0001", "data": "2020-01-02", "nota": "A05"},
         {"celex": "62021CJ0002", "data": "2022-03-04", "nota": "A07"},
         {"celex": "62022CJ0003", "data": "2023-03-04", "nota": "A77"}, {"celex": "62022CJ0004", "data": "2023-05-04"},
         {"celex": "62022CC0004", "data": "2023-01-04", "nota": "A07"}]

    def q(self, corp, *arg, ctype="application/sparql-results+json; charset=utf-8"):
        def opener(req, timeout):
            self.cereri.append(req.full_url)
            self.accept = req.get_header("Accept")
            if isinstance(corp, Exception):
                raise corp
            return Resp(corp, ctype, req.full_url)
        return self.ruleaza(ue, opener, [*arg, "--fara-cache"])

    def test_versiuni(self):
        cod, out = self.q(sparql(*self.V), "versiuni", "--celex", "32004R0261")
        self.assertEqual(cod, 0, out)
        self.assertIn("2005-02-17", out)
        u = urllib.parse.urlsplit(self.cereri[0])
        self.assertEqual((u.scheme, u.netloc, u.path), ("https", "publications.europa.eu", "/webapi/rdf/sparql"))
        interogare = urllib.parse.parse_qs(u.query)["query"][0]
        self.assertIn("cdm:act_consolidated_based_on_resource_legal", interogare)
        self.assertNotIn("act_consolidated_consolidates_resource_legal", interogare)
        self.assertEqual(self.accept, "application/sparql-results+json")

    def test_versiuni_la_data(self):
        def la(d, r=self.V):
            return self.q(sparql(*r), "versiuni", "--celex", "32004R0261", "--la-data", d)
        self.assertIn("--celex 02004R0261-20050217", la("2010-01-01")[1])
        self.assertIn("--celex 32004R0261 ", la("2005-02-16")[1])
        self.assertEqual(la("2004-02-10")[0], 4)   # before the act itself
        self.assertEqual(la("2999-01-01")[0], 2)
        cod, out = la("2010-01-01", [{"data_act": "2004-02-11"}])
        self.assertEqual(cod, 0)
        self.assertIn("--celex 32004R0261 ", out)

    def test_unknown_celex_exit4_errors_exit1(self):
        self.assertEqual(self.q(sparql(), "versiuni", "--celex", "39999R9999")[0], 4)
        for x in (http(500), b"{}", b"<html/>", b"[]", b'{"results":{"bindings":[{"celex":5}]}}'):
            self.assertEqual(self.q(x, "versiuni", "--celex", "32004R0261")[0], 1, x)
        self.assertEqual(self.q(sparql(*self.V), "versiuni", "--celex", "32004R0261", ctype="text/html")[0], 1)

    def test_injection_refused(self):
        for c in ("32004R0261> . ?x ?y ?z", "32004R0261\n", "3200", "32004r0261", "32004R0261/../x"):
            self.assertEqual(self.q(http(500), "versiuni", "--celex", c)[0], 2, c)
        self.assertEqual(self.q(http(500), "hotarari", "--celex", "32004R0261", "--articol", '7"')[0], 2)
        self.assertEqual(self.cereri, [])

    def test_hotarari(self):
        cod, out = self.q(sparql(*self.H), "hotarari", "--celex", "32004R0261", "--articol", "7", "--json")
        j = json.loads(out)
        self.assertEqual([x["celex"] for x in j["rezultate"]], ["62021CJ0002", "62019CJ0001"])
        self.assertIn("--celex 62021CJ0002 --fara-articol1", j["rezultate"][0]["comanda"])
        self.assertIn("1 hotărâri fără articol", out)
        cod, out = self.q(sparql(*self.H), "hotarari", "--celex", "32004R0261", "--max", "1", "--json")
        self.assertEqual([x["celex"] for x in json.loads(out)["rezultate"]], ["62022CJ0004"])
        self.assertEqual(self.q(sparql(*self.H), "hotarari", "--celex", "32004R0261", "--articol", "9")[0], 4)

    def test_hotarari_article_from_title_when_not_annotated(self):
        # live case of 24.12.2026: C-307/22 (art. 15 GDPR) has no article annotation in Cellar, only the official title
        titlu = ("Hotărârea Curții (Camera întâi) din 26 octombrie 2023.#FT împotriva lui DW.#Cerere de decizie preliminară."
                 "#Trimitere preliminară – Regulamentul (UE) 2016/679 – Articolele 12, 15 și 23 – Noțiunea de «copie».#Cauza C-307/22.")
        h = [{"celex": "62022CJ0307", "data": "2023-10-26", "titlu": titlu},
             {"celex": "62023CJ0009", "data": "2024-01-01", "titlu": "X.#Y – Articolul 5 alineatul (15) – Z.#Cauza C-9/23."},
             {"celex": "62023CJ0010", "data": "2024-02-01"}]
        cod, out = self.q(sparql(*h), "hotarari", "--celex", "32016R0679", "--articol", "15", "--json")
        r = json.loads(out)
        self.assertEqual((cod, [x["celex"] for x in r["rezultate"]]), (0, ["62022CJ0307"]))
        self.assertIn("titlu", r["rezultate"][0]["articol_din"])
        self.assertIn("62023CJ0010", " ".join(r["observatii"]))      # every judgment left out is named
        cod, out = self.q(sparql(*h), "hotarari", "--celex", "32016R0679", "--articol", "15")
        self.assertIn("C-307/22", out)
        self.assertIn("FT împotriva lui DW", out)
        self.assertEqual(ue.articole_titlu("Articolele 15-17 – Articolul 8 alineatele (1) și (2) – Articolele 5, 7, 9 și 12 – "
                                           "Articolul 4 punctul 15 și articolul 9"), {15, 16, 17, 8, 5, 7, 9, 12, 4})

    def test_hotarari_asks_only_for_the_article_annotation(self):
        # the other annotation properties carry build data of the service ("reception-ID: ...")
        self.assertIn("annotation#reference_to_modified_location", ue.Q_HOTARARI)
        self.assertNotIn("STRSTARTS", ue.Q_HOTARARI)

    def test_captura_still_refuses_sparql_type(self):
        r = Resp(b"{}", "application/sparql-results+json", "https://publications.europa.eu/x")
        with self.assertRaises(retea.CapturaEroare):
            retea.descarca("https://publications.europa.eu/x", opener=lambda req, timeout: r)


if __name__ == "__main__":
    unittest.main()
