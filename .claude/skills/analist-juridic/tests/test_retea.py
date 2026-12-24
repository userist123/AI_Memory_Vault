"""Offline tests: retea.py (pace, retries, cache, redirects) and the history of captura_act.py."""
import contextlib, email.message, email.utils, io, json, os, socket, sys, tempfile, threading, time
import unittest, urllib.error
from http.client import HTTPConnection
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent.parent / "scripts"))
import captura_act  # noqa: E402
import retea  # noqa: E402

LJ = "https://legislatie.just.ro/a"


class Resp:
    def __init__(self, body=b"<html>ok</html>", ctype="text/html", url=LJ):
        self.f, self.url, self.headers = io.BytesIO(body), url, {"Content-Type": ctype}

    def read(self, n=-1):
        return self.f.read(n)

    def geturl(self):
        return self.url

    def __enter__(self):
        return self

    def __exit__(self, *a):
        return False


def http(cod, **antete):
    h = email.message.Message()
    for k, v in antete.items():
        h[k.replace("_", "-")] = v
    return urllib.error.HTTPError(LJ, cod, "x", h, io.BytesIO(b""))


class Lume:
    """Fake network, clock and sleep."""

    def __init__(self, *pasi):
        self.pasi, self.cereri, self.somnuri, self.t = list(pasi), [], [], 1_800_000_000.0

    def opener(self, req, timeout):
        self.cereri.append((req.full_url, self.t, req))
        p = self.pasi.pop(0) if len(self.pasi) > 1 else self.pasi[0]
        if isinstance(p, Exception):
            raise p
        return p() if callable(p) else p

    def somn(self, s):
        self.somnuri.append(s)
        self.t += s

    def ceas(self):
        return self.t


class CuDosar(unittest.TestCase):
    def setUp(self):
        d = tempfile.TemporaryDirectory()
        self.addCleanup(d.cleanup)
        self.dir = Path(d.name)
        self.cache = self.dir / "cache"

    def ia(self, lume, url=LJ, **kw):
        kw.setdefault("sanatos", lambda b: True)
        return retea.obtine(url, opener=lume.opener, somn=lume.somn, ceas=lume.ceas, dosar=self.cache, **kw)


class TestRedirectHttp(unittest.TestCase):
    START = "https://publications.europa.eu/resource/celex/32016R0679"

    def lant(self, loc):
        l = Lume(http(303, Location=loc), Resp(ctype="application/xhtml+xml", url=self.START))
        try:
            return retea.descarca_cu_url(self.START, opener=l.opener), l
        except retea.CapturaEroare as e:
            return e, l

    def test_http_same_host_followed_as_https_with_accept(self):
        final = "https://publications.europa.eu/resource/cellar/3e.0020.03/DOC_1"
        for port in ("", ":80"):
            rez, l = self.lant(f"http://publications.europa.eu{port}/resource/cellar/3e.0020.03/DOC_1")
            self.assertEqual([c[0] for c in l.cereri], [self.START, final])
            self.assertEqual(l.cereri[1][2].get_header("Accept"), "application/xhtml+xml")
            self.assertEqual(rez[0], b"<html>ok</html>")

    def test_other_http_targets_refused(self):
        for loc in ("http://legislatie.just.ro/x", "http://evil.example/x", "http://publications.europa.eu:8080/x",
                    "http://user@publications.europa.eu/x", "http://@publications.europa.eu/x",
                    "http://publications.europa.eu:443/x", "ftp://publications.europa.eu/x",
                    "http://publications.europa.eu.evil.example/x"):
            rez, l = self.lant(loc)
            self.assertIsInstance(rez, retea.CapturaEroare, loc)
            self.assertEqual(len(l.cereri), 1, loc)

    def test_host_tricks(self):
        for u in ("https://evil.example\\@legislatie.just.ro/x", "https://legislatie.just.ro:8443/x",
                  "https://@legislatie.just.ro/x", "https://legislatie.just.ro./x", "https://ccr.ro@evil.example/",
                  "http://legislatie.just.ro/x", "//legislatie.just.ro/x", "https://[bad/x"):
            self.assertIsNone(retea.gazda_oficiala(u), u)


class TestRitmSiReincercari(CuDosar):
    def test_pace_same_host(self):
        l = Lume(Resp)
        for i in range(3):
            self.ia(l, f"{LJ}{i}")
        t = [c[1] for c in l.cereri]
        self.assertGreaterEqual(t[1] - t[0], 1.5)
        self.assertGreaterEqual(t[2] - t[1], 1.5)

    def test_pace_on_redirect_hop(self):
        l = Lume(http(302, Location="/b"), Resp())
        self.ia(l)
        self.assertGreaterEqual(l.cereri[1][1] - l.cereri[0][1], 1.5)

    def test_stale_lock_taken_over_fresh_lock_waited(self):
        self.cache.mkdir()
        lacat = self.cache / "ritm_legislatie.just.ro.lock"
        l = Lume(Resp)
        lacat.write_text("")
        os.utime(lacat, (l.t - 31, l.t - 31))
        self.ia(l)
        self.assertLess(sum(l.somnuri), 1)
        lacat.write_text("")
        os.utime(lacat, (l.t + 9e6, l.t + 9e6))  # clock skew must not dead-lock
        self.ia(l, LJ + "2")
        self.assertLess(sum(l.somnuri), 40)
        self.assertFalse(lacat.exists())

    def test_poisoned_pace_state_cannot_block(self):
        self.cache.mkdir()
        for rau in ("1e300", "nan", "gunoi", ""):
            (self.cache / "ritm_legislatie.just.ro.txt").write_text(rau)
            l = Lume(Resp)
            self.ia(l, fara_cache=True)
            self.assertLess(sum(l.somnuri), 3, rau)

    def test_429_default_waits_then_ok(self):
        l = Lume(http(429), http(503), Resp())
        self.assertEqual(self.ia(l)["corp"], b"<html>ok</html>")
        self.assertIn(5, l.somnuri)
        self.assertIn(15, l.somnuri)

    def test_429_forever(self):
        l = Lume(http(429))
        with self.assertRaises(retea.CapturaEroare) as e:
            self.ia(l)
        self.assertEqual(len(l.cereri), 4)
        self.assertRegex(str(e.exception), r"sursa a refuzat \(429\) după 4 încercări la ora \d\d:\d\d")

    def test_retry_after_capped_and_total_bounded(self):
        l = Lume(http(429, Retry_After="99999"))
        with self.assertRaises(retea.CapturaEroare):
            self.ia(l)
        self.assertEqual([s for s in l.somnuri if s > 2], [60, 60])

    def test_retry_after_seconds_and_date(self):
        l = Lume(http(429, Retry_After="7"), Resp())
        self.ia(l)
        self.assertIn(7, l.somnuri)
        l, vechi = Lume(None), l
        l.t = vechi.t + 10
        l.pasi = [http(429, Retry_After=email.utils.formatdate(l.t + 20, usegmt=True)), Resp()]
        self.ia(l, LJ + "2")
        self.assertTrue(any(15 < s <= 20 for s in l.somnuri), l.somnuri)

    def test_other_errors_not_retried(self):
        l = Lume(http(500))
        with self.assertRaises(urllib.error.HTTPError):
            self.ia(l)
        self.assertEqual(len(l.cereri), 1)


class TestCache(CuDosar):
    def test_hit_keeps_original_time(self):
        l = Lume(Resp)
        a = self.ia(l)
        l.t += 3600
        b = self.ia(l)
        self.assertEqual(len(l.cereri), 1)
        self.assertEqual((a["din_cache"], b["din_cache"]), (False, True))
        self.assertEqual(a["accesat_utc"], b["accesat_utc"])

    def test_key_has_accept_and_expiry_and_force(self):
        l = Lume(Resp)
        self.ia(l)
        self.ia(l, accept="text/x")
        self.assertEqual(len(l.cereri), 2)
        self.ia(l, fara_cache=True)
        self.assertEqual(len(l.cereri), 3)
        l.t += 86401
        self.assertFalse(self.ia(l)["din_cache"])

    def test_expired_entry_deleted_when_seen(self):
        l = Lume(Resp)
        self.ia(l)
        l.t += 86401
        with self.assertRaises(urllib.error.HTTPError):
            l.pasi = [http(404)]
            self.ia(l)
        self.assertEqual([p.name for p in self.cache.iterdir() if p.suffix in (".json", ".body")], [])

    def test_poisoned_entries_downloaded_again(self):
        def body(p):
            p.with_suffix(".body").write_bytes(b"<html>fals</html>")

        def alt_url(p):
            m = json.loads(p.read_text(encoding="utf-8"))
            p.write_text(json.dumps({**m, "url": "https://evil.example/"}), encoding="utf-8")

        def final(p):
            m = json.loads(p.read_text(encoding="utf-8"))
            p.write_text(json.dumps({**m, "url_final": "https://evil.example/"}), encoding="utf-8")

        def viitor(p):
            m = json.loads(p.read_text(encoding="utf-8"))
            p.write_text(json.dumps({**m, "accesat_utc": "2999-01-01T00:00:00Z"}), encoding="utf-8")

        for strica in (body, alt_url, final, viitor, lambda p: p.write_text("[1"), lambda p: p.write_text("[]"),
                       lambda p: p.with_suffix(".body").unlink()):
            l = Lume(Resp)
            self.ia(l, fara_cache=True)
            strica(next(self.cache.glob("*.json")))
            r = self.ia(l)
            self.assertEqual((r["din_cache"], r["corp"]), (False, b"<html>ok</html>"))

    def test_unhealthy_body_not_cached(self):
        l = Lume(Resp)
        self.ia(l, sanatos=lambda b: False)
        self.ia(l, sanatos=None)
        self.assertEqual(list(self.cache.glob("*.body")), [])

    def test_soap_only_exact_http_url_and_no_redirect(self):
        kw = dict(corp=b"x", antete={}, dosar=self.cache)
        for u in ("http://legislatie.just.ro/x", "http://evil.example/apiws/FreeWebService.svc/SOAP", LJ):
            with self.assertRaises(retea.CapturaEroare):
                retea.posteaza(u, opener=lambda r, timeout: self.fail("cerere"), **kw)
        for loc in ("http://evil.example/", retea.SOAP_URL):
            l = Lume(http(302, Location=loc))
            with self.assertRaises(retea.CapturaEroare):
                retea.posteaza(retea.SOAP_URL, opener=l.opener, somn=l.somn, ceas=l.ceas, **kw)
            self.assertEqual(len(l.cereri), 1)


ISTORIC = """<div id="istoric_fa" class="nav" style="display: none">
&nbsp;<a title='Consolidarea din 14.12.2025' style='color:{c1};text-decoration:none'{h1}>14.12.2025</a><br/>
&nbsp;<a title='Consolidarea din 15.05.2025' id='fa_selectata' style='color:{c2}'{h2}>15.05.2025</a><br/>
&nbsp;<a title='Republicarea din 18.05.2011' style='color:#428BCA' href='~/../../../Public/DetaliiDocument/55?isFormaDeBaza=True'>Republicarea 1</a><br/>
&nbsp;<a title='Consolidarea din 30.04.2011' style='color:#428BCA' href='~/../../../Public/DetaliiDocumentAfis/44'>30.04.2011</a></div>"""


def pagina(curent="2025-12-14", istoric=True, extra=""):
    leg = " href='~/../../../Public/DetaliiDocument/{}'"
    ist = ISTORIC.format(c1="red" if curent == "2025-12-14" else "#428BCA", h1="" if curent == "2025-12-14" else leg.format(140271),
                         c2="red" if curent == "2025-05-15" else "#428BCA", h2="" if curent == "2025-05-15" else leg.format(297185))
    return ("<html><body>" + (ist if istoric else "") + f"<p>Articolul 1</p><p>Text {curent}{extra}</p>" +
            "<p>umplutura</p>" * 300 + "</body></html>").encode("utf-8")


class TestLaData(CuDosar):
    def cap(self, pagini, *arg):
        """pagini: {id: bytes}. Returns (exit code, stdout, requested ids)."""
        ids = []

        def opener(req, timeout):
            ids.append(req.full_url.rsplit("/", 1)[1])
            return Resp(pagini[ids[-1]], url=req.full_url)
        l, out, err = Lume(None), io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err), self.assertRaises(SystemExit) as e:
            captura_act.main(["--id", "140271", *arg], opener=opener, somn=l.somn, ceas=l.ceas, dosar=self.cache)
        return e.exception.code or 0, out.getvalue() + err.getvalue(), ids

    def la(self, data, pagini):
        return self.cap(pagini, "--la-data", data, "--nume", "x", "--out", str(self.dir / "o"), "--fara-cache")

    def manifest(self):
        return json.loads((self.dir / "o" / "x.manifest.json").read_text(encoding="utf-8"))

    def test_older_form_downloaded(self):
        cod, out, ids = self.la("2025-12-13", {"140271": pagina(), "297185": pagina("2025-05-15")})
        self.assertEqual((cod, ids), (0, ["140271", "297185"]), out)
        m = self.manifest()
        self.assertEqual((m["forma_valabila_de_la"], m["forma_inlocuita_la"], m["ceruta_la_data"], m["istoric"]),
                         ("2025-05-15", "2025-12-14", "2025-12-13", 4))
        self.assertTrue(m["url"].endswith("/297185"))
        self.assertEqual(m["url_final"], m["url"])
        self.assertFalse(m["din_cache"])

    def test_current_form_on_exact_day_needs_one_request(self):
        cod, out, ids = self.la("2025-12-14", {"140271": pagina()})
        self.assertEqual((cod, ids), (0, ["140271"]), out)
        self.assertIsNone(self.manifest()["forma_inlocuita_la"])

    def test_republication_counts_as_a_form(self):
        cod, out, ids = self.la("2011-06-01", {"140271": pagina(), "55?isFormaDeBaza=True": pagina("fara")})
        self.assertEqual((cod, ids), (0, ["140271", "55?isFormaDeBaza=True"]), out)  # the query selects the form
        self.assertEqual(self.manifest()["forma_valabila_de_la"], "2011-05-18")
        self.assertIn("nu își arată data", self.manifest()["avertisment"])

    def refuz(self, data, pagini, mesaj):
        cod, out, _ = self.la(data, pagini)
        self.assertEqual(cod, 2, out)
        self.assertIn(mesaj, out)
        self.assertFalse((self.dir / "o").exists())

    def test_refusals(self):
        self.refuz("2025-12-20", {"140271": pagina(istoric=False)}, "istoric")
        self.refuz("2011-04-29", {"140271": pagina()}, "forma de bază")
        self.refuz("2999-01-01", {"140271": pagina()}, "viitor")
        self.refuz("2025-02-30", {"140271": pagina()}, "invalid")
        self.refuz("2025-06-01", {"140271": pagina(), "297185": pagina()}, "2025-12-14")

    def test_unreadable_history_entry_refused(self):
        rau = pagina().replace(b"Consolidarea din 15.05.2025", b"Altceva").replace(b">15.05.2025<", b">mai 2025<")
        self.refuz("2025-06-01", {"140271": rau}, "istoric")

    def test_two_forms_on_the_chosen_day_refused(self):
        dublu = pagina().replace(b"</div>", b"<a title='Consolidarea din 15.05.2025' style='color:#428BCA' "
                                 b"href='~/../../../Public/DetaliiDocument/99'>15.05.2025</a></div>", 1)
        self.refuz("2025-06-01", {"140271": dublu}, "/99")
        self.assertEqual(self.la("2025-12-14", {"140271": dublu})[0], 0)  # another day is not affected

    def test_la_data_needs_id(self):
        out = io.StringIO()
        with contextlib.redirect_stderr(out), self.assertRaises(SystemExit) as e:
            captura_act.main(["--url", LJ, "--la-data", "2025-01-01", "--nume", "x", "--out", str(self.dir)])
        self.assertEqual(e.exception.code, 2)

    def test_istoric_prints_json_only(self):
        cod, out, _ = self.cap({"140271": pagina()}, "--istoric")
        self.assertEqual(cod, 0, out)
        lst = json.loads(out)
        self.assertEqual([(x["data"], x["id"]) for x in lst],
                         [("2025-12-14", "140271"), ("2025-05-15", "297185"), ("2011-05-18", "55"), ("2011-04-30", "44")])
        self.assertEqual(self.cap({"140271": pagina(istoric=False)}, "--istoric", "--fara-cache")[0], 2)

    def test_plain_capture_gets_form_and_cache_flag(self):
        arg = ("--nume", "x", "--out", str(self.dir / "o"))
        self.assertEqual(self.cap({"140271": pagina()}, *arg)[0], 0)
        self.assertEqual(self.manifest()["forma_valabila_de_la"], "2025-12-14")
        cod, out, ids = self.cap({"140271": pagina()}, "--nume", "y", "--out", str(self.dir / "o"))
        self.assertEqual((cod, ids), (0, []), out)
        m = json.loads((self.dir / "o" / "y.manifest.json").read_text(encoding="utf-8"))
        self.assertTrue(m["din_cache"])
        self.assertEqual(m["accesat_utc"], self.manifest()["accesat_utc"])


class ServerLocal:
    """A real socket server on 127.0.0.1: sends the given pieces, one every `pauza` seconds, then closes."""

    def __init__(self, bucati, pauza=0.0):
        self.bucati, self.pauza, self.gata = bucati, pauza, threading.Event()
        self.s = socket.create_server(("127.0.0.1", 0))
        self.fir = threading.Thread(target=self._raspunde, daemon=True)
        self.fir.start()

    def _raspunde(self):
        while True:
            try:
                c, _ = self.s.accept()
            except OSError:
                return
            with c, contextlib.suppress(OSError):
                c.recv(65536)
                for b in self.bucati:
                    c.sendall(b)
                    if self.gata.wait(self.pauza):
                        break
                c.shutdown(socket.SHUT_WR)
                c.recv(1)  # let the client read everything before the close

    def opener(self, req, timeout):
        """A real HTTPResponse, as urllib gives it."""
        c = HTTPConnection("127.0.0.1", self.s.getsockname()[1], timeout=timeout)
        c.request("GET", "/", headers={"Connection": "close"})
        r = c.getresponse()
        r.url = req.full_url
        return r

    def opreste(self):
        self.gata.set()
        self.s.close()
        self.fir.join(5)


def antet(*linii, ctype="text/html; charset=utf-8"):
    return "\r\n".join(["HTTP/1.1 200 OK", f"Content-Type: {ctype}", "Connection: close", *linii, "", ""]).encode("ascii")


class TestPaginaTaiata(CuDosar):
    """Findings of 24.12.2026: a page cut on the way was saved, and cached for 24 h, as healthy."""

    def server(self, *bucati, pauza=0.0):
        s = ServerLocal(bucati, pauza)
        self.addCleanup(s.opreste)
        return s

    def cap(self, opener, *arg):
        out, l = io.StringIO(), Lume(None)
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out), self.assertRaises(SystemExit) as e:
            captura_act.main(["--id", "9", "--nume", "x", "--out", str(self.dir / "o"), *arg], opener=opener, somn=l.somn,
                             ceas=l.ceas, dosar=self.cache)
        return e.exception.code or 0, out.getvalue()

    def nimic_salvat(self):
        self.assertFalse((self.dir / "o" / "x.txt").exists())
        self.assertEqual(list(self.cache.glob("*.body")), [])

    def test_shorter_than_content_length_refused(self):
        p = pagina(extra=" text" * 4000)
        s = self.server(antet(f"Content-Length: {len(p)}"), p[:len(p) // 2])
        cod, out = self.cap(s.opener)
        self.assertEqual(cod, 1, out)
        self.assertIn("pagina a venit tăiată", out)
        self.nimic_salvat()
        bun = self.server(antet(f"Content-Length: {len(p)}"), p)
        self.assertEqual(self.cap(bun.opener)[0], 0)
        self.assertEqual((self.dir / "o" / "x.html").read_bytes(), p)

    def test_content_length_of_an_encoded_body_is_not_compared(self):
        for a in ("Content-Encoding: identity-x", "X-Nimic: 1"):
            r = Resp()
            r.headers.update({"Content-Length": "999", a.split(":")[0]: "gzip"})
            if a.startswith("Content"):
                self.assertEqual(retea.descarca(LJ, opener=lambda req, timeout: r), b"<html>ok</html>")
            else:
                with self.assertRaises(retea.CapturaEroare):
                    retea.descarca(LJ, opener=lambda req, timeout: r)

    def test_cut_chunked_answer_refused(self):
        p = pagina()
        s = self.server(antet("Transfer-Encoding: chunked"), b"%x\r\n" % len(p), p[:-50])
        self.assertEqual(self.cap(s.opener)[0], 1)
        self.nimic_salvat()
        s = self.server(antet("Transfer-Encoding: chunked"), b"%x\r\n" % len(p), p, b"\r\n0\r\n\r\n")
        self.assertEqual(self.cap(s.opener)[0], 0)

    def test_no_length_and_no_end_of_html_refused(self):
        p = pagina()
        s = self.server(antet(), p[:len(p) * 3 // 4])
        cod, out = self.cap(s.opener)
        self.assertEqual(cod, 2, out)
        self.assertIn("</html>", out)
        self.nimic_salvat()
        for coada in (b"\r\n" * 3000, b"\n<!-- pagina din cache, 24.12.2026 -->\n"):  # real pages end like this
            self.assertEqual(self.cap(self.server(antet(), p + coada).opener, "--fara-cache", "--nume", f"y{len(coada)}")[0], 0)

    def test_from_file_needs_the_end_only_when_it_is_html(self):
        def din(corp, nume):
            f = self.dir / "p.html"
            f.write_bytes(corp)
            return self.cap(None, "--din-fisier", str(f), "--nume", nume)
        p = pagina()
        cod, out = din(p.replace(b"</html>", b""), "a")
        self.assertEqual(cod, 2, out)
        self.assertIn("</html>", out)
        self.assertEqual(din(p, "b")[0], 0)
        self.assertEqual(din(p.replace(b"</html>", b"</HTML >"), "c")[0], 0)
        self.assertEqual(din(p.replace(b"</html>", b"").replace(b"<html>", b""), "d")[0], 0)  # a saved fragment

    def test_slow_body_stops_at_the_deadline(self):
        s = self.server(antet("Content-Length: 40"), *[b"a"] * 40, pauza=0.3)
        t = time.monotonic()
        with self.assertRaises(retea.CapturaEroare) as e:
            retea.descarca(LJ, opener=s.opener, deadline_s=1.2)
        self.assertLess(time.monotonic() - t, 2.2)
        self.assertIn("termen total depășit", str(e.exception))


class TestTextDinHtml(unittest.TestCase):
    def test_linear_on_hostile_pages(self):
        for rau in (b"<script>", b"<", b"<script", b"<style><script>", b"<>", b"\n\xc2\xa0", b"<script>a</style>"):
            t = time.monotonic()
            captura_act.text_din_html(rau * (1_000_000 // len(rau)))
            self.assertLess(time.monotonic() - t, 2, rau)

    def test_same_text_as_the_old_expressions(self):
        import html, re

        def vechi(raw):
            t = raw.decode("utf-8", "replace")
            t = re.sub(r"(?is)<(script|style)[^>]*>.*?</\1>", " ", t)
            t = html.unescape(re.sub(r"<[^>]+>", "\n", t))
            t = re.sub(r"[ \t\r\f\v]+", " ", t)
            return re.sub(r"\n\s*\n+", "\n", t).strip() + "\n"
        import random
        rnd = random.Random(7)
        piese = ["<script>", "<SCRIPT src='a'>", "</script>", "</Script >", "<style>", "</style>", "<styled>", "<script", "<", ">",
                 "<>", "<p>", "</p>", "a", " b ", "\n", "&lt;", "&nbsp;", "Art. 1", "<!-- x -->", "\t", "</"]
        for _ in range(3000):
            x = "".join(rnd.choices(piese, k=rnd.randint(1, 14))).encode("utf-8")
            self.assertEqual(captura_act.text_din_html(x), vechi(x), x)


if __name__ == "__main__":
    unittest.main()
