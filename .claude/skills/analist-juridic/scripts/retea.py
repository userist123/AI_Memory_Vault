"""Rețeaua comună a scripturilor: listă albă de gazde, redirecționări validate, limite, ritm, reîncercări, cache.

- Doar https pe gazdele din ALLOWLIST; singura excepție http este SOAP_URL (POST, fără redirecționări).
- O redirecționare către http pe ACEEAȘI gazdă (așa răspunde Cellar) se cere direct pe https; adresa http nu se cere.
- Cel puțin 1,5 s între două cereri către aceeași gazdă, și între procese diferite.
- 429/503: așteaptă Retry-After (max. 60 s) sau 5, 15, 45 s; cel mult 4 încercări și 120 s de așteptare, apoi eroare.
- Un răspuns mai scurt decât Content-Length (pagină tăiată pe drum) e eroare: nu se salvează și nu intră în cache.
- Cache de 24 h pentru paginile sănătoase: $ANALIST_JURIDIC_CACHE sau <temp>/analist-juridic-cache.
"""
import datetime as dt, email.utils, hashlib, http.client, json, os, re, sys, tempfile, time
import urllib.error, urllib.parse, urllib.request
from pathlib import Path

# Honest identification: name the script, never imitate a browser.
UA = "analist-juridic/3.0 (+local legal research script)"
MAX_BYTES = 25 * 1024 * 1024
DEADLINE_S = 180
MAX_HOPS = 5  # redirect hops; each target is validated BEFORE it is requested
REDIRECT_CODES = (301, 302, 303, 307, 308)
ALLOWLIST = frozenset({"legislatie.just.ro", "publications.europa.eu", "eur-lex.europa.eu", "www.ccr.ro", "ccr.ro",
                       "www.iccj.ro", "iccj.ro", "www.scj.ro", "scj.ro"})
SOAP_URL = "http://legislatie.just.ro/apiws/FreeWebService.svc/SOAP"
CELLAR_HOST = "publications.europa.eu"
HTML = ("text/html", "application/xhtml+xml")
PAUZA_S = 1.5
ASTEPTARI_S = (5, 15, 45)
ASTEPTARE_TOTAL_S = 120
CACHE_S = 24 * 3600
LACAT_VECHI_S = 30


class CapturaEroare(Exception):
    pass


def utf8():
    """Romanian output must not crash or garble on a cp1252 console."""
    for s in (sys.stdout, sys.stderr):
        if hasattr(s, "reconfigure"):
            s.reconfigure(encoding="utf-8")


def gazda_oficiala(url):
    """Return the lower-cased hostname if url is https on an allowlisted host (no userinfo, default port), else None."""
    try:
        u = urllib.parse.urlsplit(url)
        port = u.port
    except ValueError:
        return None
    host = (u.hostname or "").lower()
    if u.scheme != "https" or "@" in u.netloc or port not in (None, 443) or host not in ALLOWLIST:
        return None
    return host


def headere_pentru(url, accept=None):
    h = {"User-Agent": UA, "Accept-Language": "ro"}
    # Cellar negociază conținutul: fără Accept xhtml întoarce arhive mari (zeci de MB), și după redirecționare
    if not accept and url.startswith(f"https://{CELLAR_HOST}/resource/"):
        accept = "application/xhtml+xml"
    if accept:
        h["Accept"] = accept
    return h


class NoRedirect(urllib.request.HTTPRedirectHandler):
    """Never follow redirects automatically: descarca() validates and follows each hop itself."""

    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def _deschide_fara_redirect(req, timeout):
    return urllib.request.build_opener(NoRedirect).open(req, timeout=timeout)


def _tinta(url, loc):
    """Redirect target; http on the same host becomes https. The caller validates the result."""
    nou = urllib.parse.urljoin(url, loc)
    try:
        u = urllib.parse.urlsplit(nou)
        if u.scheme == "http" and "@" not in u.netloc and u.port in (None, 80) and \
                u.hostname == urllib.parse.urlsplit(url).hostname:
            return urllib.parse.urlunsplit(("https", u.hostname, u.path, u.query, ""))
    except ValueError:
        pass
    return nou


def _citeste(r, tipuri, start, max_bytes, deadline_s, ceas):
    ctype = (r.headers.get("Content-Type") or "").split(";")[0].strip().lower()
    if ctype == "application/pdf":
        raise CapturaEroare("răspuns PDF: descarcă manual fișierul, calculează SHA-256 și citează pagina + fișierul "
                            "(references/acces_surse.md, rețeta D); scriptul acceptă doar HTML/XHTML")
    if ctype not in tipuri:
        raise CapturaEroare(f"Content-Type neacceptat: {ctype or '(lipsă)'}; doar {' sau '.join(tipuri)}")
    lung = r.headers.get("Content-Length") or ""
    if r.headers.get("Content-Encoding") or r.headers.get("Transfer-Encoding") or not re.fullmatch(r"[0-9]{1,18}", lung.strip()):
        lung = None  # unknown length
    buf, citeste = bytearray(), getattr(r, "read1", r.read)  # read1 returns what has arrived, so a slow body meets the deadline
    while True:
        if ceas() - start > deadline_s:
            raise CapturaEroare(f"termen total depășit ({deadline_s} s)")
        bucata = citeste(min(65536, max_bytes + 1 - len(buf)))
        if not bucata:
            if lung and len(buf) != int(lung):
                raise CapturaEroare(f"pagina a venit tăiată: {len(buf)} octeți din {int(lung)}; încearcă din nou")
            return bytes(buf)
        buf += bucata
        if len(buf) > max_bytes:
            raise CapturaEroare(f"răspuns prea mare (> {max_bytes} octeți)")


def descarca_cu_url(url, opener=_deschide_fara_redirect, max_bytes=None, deadline_s=DEADLINE_S, ceas=time.monotonic,
                    accept=None, tipuri=HTML, inainte=lambda gazda: None):
    """GET url -> (body, final url), with an overall deadline, a size cap and a content-type filter."""
    start = ceas()
    try:
        for _hop in range(MAX_HOPS + 1):
            gazda = gazda_oficiala(url)  # checked before every request, including the first
            if not gazda:
                raise CapturaEroare(f"redirecționare către o gazdă neoficială sau ne-https: {url}")
            inainte(gazda)
            req = urllib.request.Request(url, headers=headere_pentru(url, accept))
            try:
                r = opener(req, timeout=min(60, deadline_s))
                break
            except urllib.error.HTTPError as e:
                loc = e.headers.get("Location") if e.headers is not None else None
                if e.code not in REDIRECT_CODES or not loc:
                    raise
                url = _tinta(url, loc)
        else:
            raise CapturaEroare(f"prea multe redirecționări (> {MAX_HOPS})")
        with r:
            final = r.geturl() if hasattr(r, "geturl") else url
            if not gazda_oficiala(final):  # redirects must stay on the allowlist
                raise CapturaEroare(f"redirecționare către o gazdă neoficială sau ne-https: {final}")
            return _citeste(r, tipuri, start, max_bytes or MAX_BYTES, deadline_s, ceas), final
    except (http.client.HTTPException, ValueError) as e:  # cut answer, malformed URL: never a bare traceback
        raise CapturaEroare(f"răspuns sau adresă defectă: {type(e).__name__}: {e}") from e


def descarca(url, **kw):
    return descarca_cu_url(url, **kw)[0]


# --- pace and retries ---

def dosar_cache():
    return Path(os.environ.get("ANALIST_JURIDIC_CACHE") or Path(tempfile.gettempdir()) / "analist-juridic-cache")


def _pregateste(dosar):
    dosar.mkdir(parents=True, exist_ok=True, mode=0o700)
    if hasattr(os, "getuid") and dosar.stat().st_uid != os.getuid():  # shared /tmp: someone else could plant pages
        raise CapturaEroare(f"dosarul de cache aparține altui utilizator: {dosar}")


def ritm(gazda, dosar, somn=time.sleep, ceas=time.time):
    """Reserve the next free slot for this host (shared by all processes), then sleep until it comes."""
    _pregateste(dosar)
    lacat, stare = dosar / f"ritm_{gazda}.lock", dosar / f"ritm_{gazda}.txt"
    asteptat = 0.0
    while True:
        try:
            os.close(os.open(lacat, os.O_CREAT | os.O_EXCL | os.O_WRONLY))
            break
        except (FileExistsError, PermissionError):  # Windows: PermissionError while another process deletes it
            if asteptat > 2 * LACAT_VECHI_S:
                raise CapturaEroare(f"nu pot folosi dosarul de cache {dosar} (lacăt blocat: {lacat.name})") from None
            try:
                vechi = asteptat > LACAT_VECHI_S or ceas() - lacat.stat().st_mtime > LACAT_VECHI_S
                if vechi:  # left behind by a stopped process
                    lacat.unlink()
                    continue
            except OSError:
                pass
            somn(0.1)
            asteptat += 0.1
    try:
        acum = ceas()
        try:
            ultima = float(stare.read_text(encoding="utf-8"))
            if not 0 <= ultima <= acum + ASTEPTARE_TOTAL_S:
                ultima = acum
        except FileNotFoundError:
            ultima = 0.0
        except ValueError:
            ultima = acum
        al_meu = max(acum, ultima + PAUZA_S)
        stare.write_text(repr(al_meu), encoding="utf-8")
    finally:
        lacat.unlink(missing_ok=True)
    if al_meu > acum:
        somn(al_meu - acum)


def _retry_after(antete, acum):
    v = ((antete.get("Retry-After") if antete is not None else None) or "").strip()
    if re.fullmatch(r"[0-9]{1,9}", v):
        s = int(v)
    else:
        try:
            s = email.utils.parsedate_to_datetime(v).timestamp() - acum
        except (TypeError, ValueError, OverflowError):
            return None
    return min(max(s, 0), 60)


def _cu_reincercari(f, somn, ceas):
    total = 0
    for n in range(1, len(ASTEPTARI_S) + 2):
        try:
            return f()
        except urllib.error.HTTPError as e:
            if e.code not in (429, 503):
                raise
            s = _retry_after(e.headers, ceas())
            if s is None and n <= len(ASTEPTARI_S):
                s = ASTEPTARI_S[n - 1]
            if n > len(ASTEPTARI_S) or total + s > ASTEPTARE_TOTAL_S:
                ora = dt.datetime.fromtimestamp(ceas(), dt.timezone.utc).strftime("%H:%M:%S UTC")
                raise CapturaEroare(f"sursa a refuzat ({e.code}) după {n} încercări la ora {ora}; "
                                    "nu înseamnă că actul nu există, încearcă mai târziu") from e
            total += s
            somn(s)


# --- cache and the two entry points ---

def _utc(t):
    return dt.datetime.fromtimestamp(t, dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")


def _varsta(m, acum):
    t = dt.datetime.strptime(m["accesat_utc"], "%Y-%m-%dT%H:%M:%SZ").replace(tzinfo=dt.timezone.utc)
    return acum - t.timestamp()


def _sterge_vechi(dosar, acum):
    for f in dosar.glob("*.json"):
        try:
            if _varsta(json.loads(f.read_text(encoding="utf-8")), acum) > CACHE_S:
                f.with_suffix(".body").unlink(missing_ok=True)
                f.unlink(missing_ok=True)
        except (OSError, ValueError, KeyError, TypeError):
            continue


def _din_cache(baza, url, sanatos, acum):
    """Verified entry or None. Anything doubtful is ignored and downloaded again."""
    corp_f, meta_f = baza.with_suffix(".body"), baza.with_suffix(".json")
    try:
        m = json.loads(meta_f.read_text(encoding="utf-8"))
        corp = corp_f.read_bytes()
        if not -1 <= _varsta(m, acum) <= CACHE_S or m["url"] != url or not gazda_oficiala(m["url_final"]) or \
                hashlib.sha256(corp).hexdigest() != m["sha256"] or not sanatos(corp):
            return None
        return {"corp": corp, "url_final": m["url_final"], "accesat_utc": m["accesat_utc"], "din_cache": True}
    except (OSError, ValueError, KeyError, TypeError, AttributeError):
        return None


def _scrie_atomic(p, date):
    tmp = p.with_name(f"{p.name}.{os.getpid()}.tmp")
    tmp.write_bytes(date)
    os.replace(tmp, p)


def obtine(url, sanatos=None, accept=None, tipuri=HTML, fara_cache=False, opener=_deschide_fara_redirect,
           somn=time.sleep, ceas=time.time, dosar=None):
    """Paced and retried GET -> {corp, url_final, accesat_utc, din_cache}. Cached only if sanatos(body) is true."""
    dosar = Path(dosar or dosar_cache())
    _pregateste(dosar)
    _sterge_vechi(dosar, ceas())
    cheie = url + "\n" + headere_pentru(url, accept).get("Accept", "")
    baza = dosar / hashlib.sha256(cheie.encode("utf-8")).hexdigest()
    if sanatos and not fara_cache:
        gasit = _din_cache(baza, url, sanatos, ceas())
        if gasit:
            return gasit
    corp, final = _cu_reincercari(
        lambda: descarca_cu_url(url, opener=opener, accept=accept, tipuri=tipuri,
                                inainte=lambda gazda: ritm(gazda, dosar, somn, ceas)), somn, ceas)
    rez = {"corp": corp, "url_final": final, "accesat_utc": _utc(ceas()), "din_cache": False}
    if sanatos and sanatos(corp):
        try:
            _scrie_atomic(baza.with_suffix(".body"), corp)
            _scrie_atomic(baza.with_suffix(".json"), json.dumps({
                "url": url, "url_final": final, "accesat_utc": rez["accesat_utc"],
                "sha256": hashlib.sha256(corp).hexdigest()}).encode("utf-8"))
        except OSError:
            pass  # another process holds the file: a missing cache entry is harmless
    return rez


def posteaza(url, corp, antete, opener=_deschide_fara_redirect, somn=time.sleep, ceas=time.time, dosar=None):
    """POST to the SOAP service, the only http address allowed. A SOAP fault (HTTP 500 with XML) returns its body."""
    if url != SOAP_URL:
        raise CapturaEroare(f"POST permis doar către {SOAP_URL}")
    dosar = Path(dosar or dosar_cache())
    tipuri = ("text/xml", "application/xml", "application/soap+xml")

    def o_data():
        ritm("legislatie.just.ro", dosar, somn, ceas)
        start = time.monotonic()
        req = urllib.request.Request(url, corp, {"User-Agent": UA, **antete}, method="POST")
        try:
            r = opener(req, timeout=90)
        except urllib.error.HTTPError as e:
            if e.code in REDIRECT_CODES:
                raise CapturaEroare("serviciul SOAP a răspuns cu o redirecționare: refuzată") from e
            if e.code != 500 or e.headers is None or "xml" not in (e.headers.get("Content-Type") or ""):
                raise
            r = e
        with r:
            return _citeste(r, tipuri, start, MAX_BYTES, DEADLINE_S, time.monotonic)
    try:
        return _cu_reincercari(o_data, somn, ceas)
    except (http.client.HTTPException, ValueError) as e:
        raise CapturaEroare(f"răspuns defect: {type(e).__name__}: {e}") from e
