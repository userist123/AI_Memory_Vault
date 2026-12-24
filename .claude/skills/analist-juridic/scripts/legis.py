"""Caută acte și decizii în serviciul oficial SOAP al portalului legislatie.just.ro (doar ca să găsești linkul).

Cum potrivește serviciul: SearchText/SearchTitlu caută EXPRESIA LITERALĂ, cuvânt lângă cuvânt, fără să țină cont de
majuscule și diacritice („decizia de concediere” găsește, „decizie concediere” nu). --an = anul din data actului; serviciul
dă și anii următori, scriptul îi lasă deoparte și spune câți. Un cod republicat e rând separat de legea lui (TipAct „CODUL
MUNCII”). Textul din rezultate e cel publicat, NU forma în vigoare, și vine prin http: citezi doar din pagina https.

--timp S (implicit 90) = câte secunde are toată comanda. Mersul căutării se scrie pe stderr. La sfârșitul timpului se
afișează ce s-a găsit până atunci, cu INCOMPLET.
text: salvează <nume>.txt și <nume>.manifest.json cu textul publicat inițial al unui singur act (pentru verifica_memo.py
--surse). NU e forma consolidată. Mai multe acte se potrivesc: le listează și nu scrie nimic; alege cu --emitent sau --id.

Coduri de ieșire: 0 = găsit · 1 = eroare de rețea/SOAP/XML/token (NU înseamnă „nu există”) · 2 = argument greșit ·
3 = text: există deja o captură <nume> cu alt conținut · 4 = niciun rezultat pentru această expresie (nu dovedește că nu
există) · 5 = căutare neterminată din lipsă de timp (NU înseamnă „negăsit”) · 6 = text: mai multe acte se potrivesc.
Utilizare:
  python -I -X utf8 legis.py cauta [--tip LEGE] [--nr 53] [--an 2003] [--titlu "…"] [--text "…"] [--emitent "…"] [--max 20]
  python -I -X utf8 legis.py modificari --nr 53 --an 2003 [--dupa AAAA-LL-ZZ]
  python -I -X utf8 legis.py decizii --nr 53 --an 2003 --articol 268 [--denumire "Codul muncii"]
  python -I -X utf8 legis.py text --nr 660 --an 2018 [--tip DECIZIE] [--emitent "…"] [--id N] --nume ccr660 --out <dosar>
  (--json și --timp S la oricare)
"""
import argparse, datetime as dt, hashlib, json, re, sys, time, urllib.error
import xml.etree.ElementTree as ET
from pathlib import Path
from xml.sax.saxutils import escape

sys.path.insert(0, str(Path(__file__).parent))
from articol import FARA, articole_numite, numeste_articol  # noqa: E402
from captura_act import NUME_RE, scrie  # noqa: E402
from retea import PAUZA_S, SOAP_URL, CapturaEroare, _deschide_fara_redirect, posteaza, utf8  # noqa: E402

ETICHETA = "text așa cum a fost publicat, NU forma în vigoare; deschide linkul https înainte de citare"
CLASA_TEXT = ("serviciul SOAP oficial al portalului (http); forma publicată inițial, NU forma consolidată: modificările "
              "ulterioare nu sunt incluse; text autentic = Monitorul Oficial")
PE_PAGINA, PAGINI, TIMP_S = 20, 10, 90  # the service gives at most 10 rows per page, whatever is asked (24.12.2026)
XSI = 'xmlns:i="http://www.w3.org/2001/XMLSchema-instance"'
LUNI = ("ianuarie", "februarie", "martie", "aprilie", "mai", "iunie", "iulie", "august", "septembrie", "octombrie",
        "noiembrie", "decembrie")
NU_VEDE = ("nu se văd aici actele care modifică prin legi cu titlu generic („unele acte normative”): verifică și "
           "„Acțiuni suferite” / notele din forma consolidată")


def simplu(s):
    return re.sub(r"\s+", " ", s.translate(FARA)).strip().lower()


def contine(camp, cautat):
    """cautat in camp, ignoring case and diacritics; the service sends „?” instead of ș/ț in Emitent."""
    return re.search("".join(f"[{re.escape(c)}?]" for c in simplu(cautat)), simplu(camp)) is not None


def spune(mesaj):
    """Progress, on stderr: stdout stays only for the result."""
    print(mesaj, file=sys.stderr, flush=True)


class TimpEpuizat(CapturaEroare):
    """The time given with --timp is over: the search did not finish, which says nothing about the act."""


class _RaspunsLimitat:
    """HTTP answer read piece by piece, so that the time limit is checked between pieces."""

    def __init__(self, r, soap):
        self.r, self.soap, self.headers = r, soap, r.headers

    def read(self, n=-1):
        return self.soap.limitat(getattr(self.r, "read1", self.r.read), n)

    def __enter__(self):
        return self

    def __exit__(self, *a):
        self.r.__exit__(*a)


class Soap:
    def __init__(self, timp=TIMP_S, **retea):
        self.timp, self.token, self.oprit, self.cereri, self.accesat = timp, None, None, 0, None
        self.opener, self.somn = retea.pop("opener", _deschide_fara_redirect), retea.pop("somn", time.sleep)
        self.utc, self.ceas = retea.get("ceas", time.time), retea.get("ceas", time.monotonic)
        self.start = self.ceas()
        self.retea = {**retea, "opener": self._deschide, "somn": self._asteapta}

    def ramas(self):
        return self.start + self.timp - self.ceas()

    def limitat(self, f, *a, **kw):
        """f() if there is time left; a network timeout caused by our own limit becomes TimpEpuizat."""
        mesaj = f"timpul dat (--timp {self.timp}) s-a terminat; pagini cerute: {self.cereri}"
        if self.ramas() <= 0:
            raise TimpEpuizat(mesaj)
        try:
            return f(*a, **kw)
        except urllib.error.HTTPError:
            raise
        except OSError as e:
            if self.ramas() <= 0.5:
                raise TimpEpuizat(mesaj) from e
            raise

    def _deschide(self, req, timeout):
        return _RaspunsLimitat(self.limitat(self.opener, req, timeout=min(timeout, max(self.ramas(), 0.1))), self)

    def _asteapta(self, s):
        if s > self.ramas():
            raise TimpEpuizat(f"serviciul cere o pauză de {s:.0f} s, mai lungă decât timpul rămas din --timp {self.timp}")
        if s > PAUZA_S:
            spune(f"  serviciul e ocupat, aștept {s:.0f} s")
        self.somn(s)

    def _cere(self, actiune, corp):
        plic = ('<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body>' + corp +
                "</s:Body></s:Envelope>").encode("utf-8")
        brut = posteaza(SOAP_URL, plic, {"Content-Type": "text/xml; charset=utf-8",
                                         "SOAPAction": f'"http://tempuri.org/IFreeWebService/{actiune}"'}, **self.retea)
        try:
            x = brut.decode("utf-8-sig")  # one known encoding, so a DOCTYPE cannot hide in another one
            if re.search(r"<!\s*(DOCTYPE|ENTITY)", x, re.I):
                raise CapturaEroare("răspuns XML cu DOCTYPE/ENTITY: refuzat")
            rad = ET.fromstring(x)
        except (UnicodeDecodeError, ET.ParseError) as e:
            raise CapturaEroare(f"răspuns XML invalid: {e}") from e
        for e in rad.iter():
            if e.tag.endswith("}faultstring") or e.tag == "faultstring":
                raise CapturaEroare(f"eroare SOAP: {(e.text or '').strip()[:300]}")
        rez = [e for e in rad.iter() if e.tag.rsplit("}", 1)[-1] == actiune + "Result"]
        if len(rez) != 1:
            raise CapturaEroare(f"răspuns SOAP neașteptat: lipsește {actiune}Result")
        return rez[0]

    def pagina(self, nr_pagina, an=None, nr=None, text=None, titlu=None):
        def camp(nume, v):
            return f'<d:{nume} i:nil="true" {XSI}/>' if v is None else f"<d:{nume}>{escape(str(v))}</d:{nume}>"
        model = "".join((camp("NumarPagina", nr_pagina), camp("RezultatePagina", PE_PAGINA), camp("SearchAn", an),
                         camp("SearchNumar", nr), camp("SearchText", text), camp("SearchTitlu", titlu)))
        for incercare in (1, 2):
            if self.token is None:
                self.token = (self._cere("GetToken", '<GetToken xmlns="http://tempuri.org/"/>').text or "").strip()
                if not self.token:
                    raise CapturaEroare("serviciul nu a dat un token")
            try:
                rez = self._cere("Search", '<Search xmlns="http://tempuri.org/"><SearchModel xmlns:d="http://schemas.'
                                 f'datacontract.org/2004/07/FreeWebService">{model}</SearchModel>'
                                 f"<tokenKey>{escape(self.token)}</tokenKey></Search>")
                self.accesat = dt.datetime.fromtimestamp(self.utc(), dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
                return [_rand(e) for e in rez]
            except CapturaEroare as e:
                if "TOKEN INVALID" not in str(e).upper() or incercare == 2:
                    raise
                self.token = None

    def toate(self, pastreaza=lambda r: True, maxim=None, gata=lambda randuri, rez: False, **criterii):
        """All pages -> (rows, incomplete). Stops at an empty page, not at a short one: the server may cap the size.

        Pages count from 1; the service answers page 0 with page 1 again. When the time is over: what was found so far.
        """
        rez, vazute, fara_nou = [], set(), 0
        ce = f"„{criterii.get('titlu') or criterii.get('text') or 'nr. {} din {}'.format(criterii.get('nr'), criterii.get('an'))}”"
        for p in range(1, PAGINI + 1):
            if self.oprit:
                return rez, True
            spune(f"[{self.ceas() - self.start:.0f} s] caut {ce}, pagina {p}; potrivite până acum: {len(rez)}")
            self.cereri += 1
            try:
                randuri = self.pagina(p, **criterii)
            except TimpEpuizat as e:
                self.oprit = str(e)
                return rez, True
            if not randuri:
                return rez, False
            noi = [r for r in randuri if (r["link"], r["tip"], r["titlu"]) not in vazute]
            vazute.update((r["link"], r["tip"], r["titlu"]) for r in noi)
            for r in filter(pastreaza, noi):
                if maxim and len(rez) == maxim:
                    return rez, True
                rez.append(r)
            if gata(randuri, rez):
                return rez, False
            fara_nou = 0 if noi else fara_nou + 1
            if fara_nou == 2:  # the server repeats itself: later rows may be hidden
                return rez, True
        return rez, True


def _rand(e):
    c = {x.tag.rsplit("}", 1)[-1]: (x.text or "").strip() for x in e}
    if e.tag.rsplit("}", 1)[-1] != "Legi" or not {"TipAct", "Titlu", "LinkHtml"} <= set(c):
        raise CapturaEroare(f"rând SOAP neașteptat: {e.tag.rsplit('}', 1)[-1]}")
    leg = re.fullmatch(r"https?://legislatie\.just\.ro(/Public/DetaliiDocument(?:Afis)?/[0-9]{1,10})/?", c["LinkHtml"])
    titlu = re.sub(r"[\s\ufeff]+", " ", c["Titlu"]).strip()
    d = re.search(rf"\bdin (\d{{1,2}}) ({'|'.join(LUNI)}) (\d{{4}})", titlu, re.I)
    v = re.match(r"(\d{4})-(\d\d)-(\d\d)", c.get("DataVigoare", "")) or \
        re.match(r"(?P<z>\d\d)\.(?P<l>\d\d)\.(?P<a>\d{4})", c.get("DataVigoare", ""))
    vig = None if not v else "-".join(v.group("a", "l", "z") if v.groupdict() else v.groups())
    return {"tip": c["TipAct"], "nr": c.get("Numar", ""), "titlu": titlu, "emitent": c.get("Emitent", ""),
            "data_act": f"{d.group(3)}-{LUNI.index(d.group(2).lower()) + 1:02}-{int(d.group(1)):02}" if d else None,
            "data_vigoare": vig, "data_vigoare_bruta": c.get("DataVigoare", ""),
            "link": "https://legislatie.just.ro" + leg.group(1) if leg else None, "text": c.get("Text", "")}


def scrieri(nr):
    """1234 -> ["1234", "1.234"]; 53 -> ["53"]."""
    return [nr] if len(nr) < 4 else [nr, f"{int(nr):,}".replace(",", ".")]


def scrieri_articol(art):
    """1110 or 1.110 -> ["1110", "1.110"] (the codes write the dot, other texts do not); 268 -> ["268"]; II -> ["II"]."""
    m = re.fullmatch(r"([0-9.]+)(\^[0-9]+)?", art)
    return [x + (m.group(2) or "") for x in scrieri(m.group(1).replace(".", ""))] if m else [art]


def numeste_actul(titlu, nr, an):
    forme = "|".join(re.escape(x) for x in scrieri(nr))
    return re.search(rf"(?<!\w)(?<!\d\.)(?<!/)(?:{forme})/{an}(?!\w|\.\d|/\d)", titlu) is not None


def dispozitiv(text):
    """First 400 characters of the operative part, or None."""
    t = text.translate(FARA)
    decide = r"D\s?E\s?C\s?I\s?D\s?E\b"  # upper case only: the motives also use the verb
    for tipar in (rf"(?i:In numele legii)[\s,:.]*{decide}", rf"\b{decide}\s*:", r"(?i:In numele legii)"):
        ms = list(re.finditer(tipar, t))
        if ms:
            d = re.sub(r"\s+", " ", text[ms[-1].end():]).strip(" :,")
            return d[:400] + ("…" if len(d) > 400 else "") if d else None
    return None


PRESCURTARI = {"oug": "ordonanta de urgenta", "og": "ordonanta", "hg": "hotarare", "l": "lege"}


def filtru(a):
    """(row test for --tip, --emitent and --an, other types met, years of the rows left out)."""
    tip = simplu(a.tip or "").replace(".", "").strip()
    tip, alte, ani = PRESCURTARI.get(tip, tip), set(), []

    def bun(r):
        if a.emitent and not contine(r["emitent"], a.emitent):
            return False
        if tip and simplu(r["tip"]) != tip:
            alte.add(r["tip"])
            return False
        if a.an and r["data_act"] and r["data_act"][:4] != a.an:  # a row without a readable date stays
            ani.append(r["data_act"][:4])
            return False
        return True
    return bun, alte, ani


def lasate_deoparte(rez, alte, ani):
    obs = [f"--tip a lăsat deoparte rezultate de alt tip: {', '.join(sorted(alte))}"] if alte and not rez else []
    if ani:
        obs.append(f"am lăsat deoparte {len(ani)} acte din alți ani ({', '.join(sorted(set(ani)))}): serviciul nu se oprește "
                   "la anul cerut")
    return obs


def cauta(soap, a):
    bun, alte, ani = filtru(a)
    rez, incomplet = soap.toate(bun, a.max, an=a.an, nr=a.nr, text=a.text, titlu=a.titlu)
    return rez, incomplet, lasate_deoparte(rez, alte, ani)


def text(soap, a):
    """The rows that are this act: same number, year, type and issuer."""
    bun, alte, ani = filtru(a)
    ultima = ""

    def acelasi(r):
        r["accesat_utc"] = soap.accesat
        return r["nr"].replace(".", "") == a.nr and bun(r) and (not a.id or (r["link"] or "").endswith("/" + a.id))

    def gata(randuri, rez):
        """The rows come by date of entry into force: two years later only republications can follow."""
        nonlocal ultima
        zile = [r["data_vigoare"] or "" for r in randuri]
        in_ordine = ultima is not None and [ultima, *zile] == sorted([ultima, *zile])
        ultima = zile[-1] if in_ordine else None
        return bool(rez) and in_ordine and zile[0][:4] > str(int(a.an) + 1)
    rez, incomplet = soap.toate(acelasi, gata=gata, an=a.an, nr=a.nr)
    return rez, incomplet, lasate_deoparte(rez, alte, ani)


def salveaza(r, a, incomplet):
    """Write <nume>.txt and <nume>.manifest.json with the fields of captura_act.py, then exit."""
    # the service separates the lines with runs of blanks; one line each is the layout read by articol.py
    txt = re.sub(r"\s{2,}", "\n", r["text"].replace("\ufeff", "")).strip() + "\n"
    if len(txt) < 200 or not r["link"]:
        print(f"EROARE: textul primit e prea scurt ({len(txt)} caractere) sau fără link oficial; nu am scris nimic")
        sys.exit(1)
    out, corp = Path(a.out), txt.encode("utf-8")
    f_txt, f_man = out / f"{a.nume}.txt", out / f"{a.nume}.manifest.json"
    if any((out / f"{a.nume}{s}").exists() for s in (".html", ".txt", ".manifest.json")):
        if f_txt.exists() and f_man.exists() and f_txt.read_bytes() == corp:
            print(json.dumps({"nume": a.nume, "stare": "captură identică deja existentă; nimic suprascris"}, ensure_ascii=False))
            sys.exit(0)
        print(json.dumps({"nume": a.nume, "eroare": "există deja o captură cu alt conținut; nu suprascriu",
                          "sugestie": "alege alt --nume"}, ensure_ascii=False))
        sys.exit(3)
    mo = re.search(r"Publicat în\s*(MONITORUL OFICIAL nr\. ?[\w/]+ din [^\n]+)", txt, re.I)
    out.mkdir(parents=True, exist_ok=True)
    manifest = {
        "url": r["link"], "url_final": None, "sursa_fisier": None, "sursa_text": SOAP_URL, "accesat_utc": r["accesat_utc"],
        "din_cache": False, "fisier_txt": f_txt.name, "sha256_txt": scrie(f_txt, corp), "sha256_html": None,
        "titlu": r["titlu"], "publicat": mo.group(1).strip() if mo else None, "ultima_modificare_incorporata": None,
        "note_de_modificare": 0, **({"avertisment": f"am citit doar primele {PAGINI} pagini de rezultate; poate exista încă "
                                                    "un act cu același tip, număr și an"} if incomplet else {}),
        "clasa_sursei": CLASA_TEXT, "test_sanatate": "OK"}
    scrie(f_man, json.dumps(manifest, ensure_ascii=False, indent=2).encode("utf-8"))
    print(json.dumps(manifest, ensure_ascii=False, indent=2))
    sys.exit(0)


def cauta_titluri(soap, fraze, pastreaza):
    """Union of the pages of several title phrases, without duplicates."""
    rez, incomplet = {}, False
    for f in fraze:
        r, inc = soap.toate(pastreaza, titlu=f)
        incomplet |= inc
        for x in r:
            rez.setdefault((x["link"], x["titlu"]), x)
    return list(rez.values()), incomplet


def modificari(soap, a):
    def bun(r):
        promulgare = simplu(r["tip"]).startswith("decret") and "promulgarea" in simplu(r["titlu"])
        return numeste_actul(r["titlu"], a.nr, a.an) and not promulgare
    rez, incomplet = cauta_titluri(soap, [f"{x}/{a.an}" for x in scrieri(a.nr)], bun)
    if a.dupa:  # a row without a readable date stays: it must not disappear silently
        rez = [r for r in rez if not r["data_vigoare"] or r["data_vigoare"] >= a.dupa]
    return rez, incomplet, [NU_VEDE, f"{a.nr}/{a.an} poate fi și numărul altui tip de act (lege, ordonanță, hotărâre): "
                                     "citește titlul", "--dupa compară data intrării în vigoare"]


def decizii(soap, a):
    def act(r):
        return (contine(r["emitent"], "curtea constitutionala") or contine(r["emitent"], "inalta curte")) and (
            numeste_actul(r["titlu"], a.nr, a.an) or bool(a.denumire) and
            re.search(rf"(?<!\w){re.escape(simplu(a.denumire))}(?!\w)", simplu(r["titlu"])) is not None)
    fraze_act = [f"{x}/{a.an}" for x in scrieri(a.nr)] + ([a.denumire] if a.denumire else [])
    fraze_art = [f"art. {x}" for x in scrieri_articol(a.articol)]
    # a number from 100 up is rare in titles and belongs to a big act: few pages, straight to the target, so it goes first
    rar = re.match(r"\d{3}", a.articol.replace(".", "")) is not None
    intai = cauta_titluri(soap, fraze_art, act)[0] if rar else []
    toate, incomplet = cauta_titluri(soap, fraze_act, act)
    if incomplet and not rar:  # too many decisions on this act: also look for the article itself
        intai = cauta_titluri(soap, fraze_art, act)[0]
    cheie = {(r["link"], r["titlu"]) for r in toate}
    toate += [r for r in intai if (r["link"], r["titlu"]) not in cheie]
    rez = [r for r in toate if numeste_articol(r["titlu"], a.articol)]
    fara = [r for r in toate if not articole_numite(r["titlu"])]
    for r in rez:
        r["dispozitiv"] = dispozitiv(r["text"]) or "dispozitiv negăsit în text: deschide linkul"
    obs = ["un articol din titlu poate fi al altui act numit în același titlu: citește titlul",
           "decizia poate privi o formă mai veche a articolului: compară data ei cu istoricul actului"]
    if fara:
        obs.append(f"{len(fara)} decizii numesc actul fără articol în titlu, de exemplu: " +
                   "; ".join(f"nr. {r['nr']} ({r['data_act'] or r['data_vigoare_bruta']}) {r['link']}" for r in fara[:5]))
    return rez, incomplet, obs


def afiseaza(rez, incomplet, obs, ca_json, zero, oprit=None, cod=0):
    """Print the list and exit with cod, or without results with 4 (searched) or 5 (the time was over)."""
    if incomplet:
        obs = [f"INCOMPLET: pot exista rezultate necitite (limita: {oprit or f'{PAGINI} pagini sau --max'}); " +
               ("dă un --timp mai mare sau " if oprit else "") + "restrânge căutarea"] + obs
    if oprit:
        zero = ("NETERMINAT: căutarea s-a oprit înainte de sfârșit și nu găsise încă nimic. Asta nu înseamnă că nu există: "
                "reia cu --timp mai mare sau mai târziu.")
    if ca_json:
        print(json.dumps({"eticheta": ETICHETA, "incomplet": incomplet, "observatii": obs + ([] if rez else [zero]),
                          "rezultate": [{k: v for k, v in r.items() if k != "text"} for r in rez]},
                         ensure_ascii=False, indent=2))
    else:
        print(f"[{ETICHETA}]")
        for r in rez:
            print(f"\n- {r['tip']} nr. {r['nr']} · {r['emitent']} · data actului: {r['data_act'] or 'vezi titlul'} · în "
                  f"vigoare/publicat: {r['data_vigoare'] or r['data_vigoare_bruta'] or 'necunoscut'}\n  {r['titlu']}\n  "
                  f"{r['link'] or 'fără link oficial recunoscut'}")
            if "dispozitiv" in r:
                print(f"  Dispozitiv: {r['dispozitiv']}")
        print(f"\nRezultate: {len(rez)}" if rez else zero)
        for o in obs:
            print(f"Observație: {o}")
    sys.exit(cod if rez else 5 if oprit else 4)


def tipar(regex, ce, conv=str):
    """argparse type: the whole value must match, otherwise exit 2 with a Romanian message."""
    def verifica(s):
        try:
            if re.fullmatch(regex, s):
                return conv(s)
        except ValueError:
            pass
        raise argparse.ArgumentTypeError(f"{s!r} nu e valid: {ce}")
    return verifica


data_iso = tipar(r"[0-9]{4}-[0-9]{2}-[0-9]{2}", "o zi care există, AAAA-LL-ZZ",
                 lambda s: dt.date.fromisoformat(s).isoformat())
intreg = tipar(r"[1-9][0-9]{0,2}", "un număr între 1 și 999", int)
_id = tipar(r"[0-9]{1,10}", "numărul din link, doar cifre")
_numar = tipar(r"[0-9]{1,6}|[0-9]{1,3}\.[0-9]{3}", "numărul actului, ex. 53 sau 1.234", lambda s: str(int(s.replace(".", ""))))
_an = tipar(r"(18|19|20)[0-9]{2}", "anul, ex. 2003")
_articol = tipar(r"([0-9]{1,4}|[0-9]\.[0-9]{3})(\^[0-9]{1,3})?|[IVXLC]{1,7}", "ex. 268, 268^1, 1.349, II")
# control characters, surrogates and U+FFFE/FFFF are not allowed in XML
_fraza = tipar(r"(?=.*\S)[^\x00-\x1f\ud800-\udfff\ufffe\uffff]{1,300}", "1-300 de caractere, pe un singur rând", str.strip)


def main(argv=None, **retea):
    """retea: opener, somn, ceas, dosar for retea.posteaza (tests)."""
    utf8()
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="comanda", required=True)
    p = {n: sub.add_parser(n) for n in ("cauta", "modificari", "decizii", "text")}
    for n, x in p.items():
        x.add_argument("--nr", type=_numar, required=n != "cauta")
        x.add_argument("--an", type=_an, required=n != "cauta")
        x.add_argument("--json", action="store_true")
        x.add_argument("--timp", type=intreg, default=TIMP_S, help="câte secunde are toată comanda (implicit %(default)s)")
        if n in ("cauta", "text"):
            x.add_argument("--tip", type=_fraza)
            x.add_argument("--emitent", type=_fraza)
    for camp in ("--titlu", "--text"):
        p["cauta"].add_argument(camp, type=_fraza)
    p["cauta"].add_argument("--max", type=intreg, default=20)
    p["modificari"].add_argument("--dupa", type=data_iso)
    p["decizii"].add_argument("--articol", type=_articol, required=True)
    p["decizii"].add_argument("--denumire", type=_fraza)
    p["text"].add_argument("--id", type=_id, help="numărul din linkul listat, când se potrivesc mai multe acte")
    p["text"].add_argument("--nume", required=True, help="numele fișierelor: litere, cifre, _ . -")
    p["text"].add_argument("--out", required=True, help="dosarul în care se scriu")
    a = ap.parse_args(argv)
    if a.comanda == "cauta" and not (a.nr or a.an or a.titlu or a.text):
        ap.error("dă cel puțin unul dintre --nr, --an, --titlu, --text (--tip și --emitent doar filtrează)")
    if a.comanda == "text" and (not NUME_RE.fullmatch(a.nume) or a.nume in (".", "..")):
        ap.error(f"--nume invalid: {a.nume!r} (doar litere, cifre, _ . -; fără căi)")
    soap = Soap(a.timp, **retea)
    try:
        rez, incomplet, obs = {"cauta": cauta, "modificari": modificari, "decizii": decizii, "text": text}[a.comanda](soap, a)
    except (OSError, CapturaEroare) as e:
        print(f"EROARE (căutarea nu s-a făcut, nu spune nimic despre existența actului): {e}")
        sys.exit(1)
    cod = 0
    if a.comanda == "text":
        if len(rez) == 1 and not soap.oprit:
            salveaza(rez[0], a, incomplet)
        if rez:  # more matches, or a search cut short: a second match may be unread
            cod = 6 if len(rez) > 1 else 5
            obs = ["nu am scris niciun fișier: " + ("se potrivesc mai multe acte; alege cu --emitent, --tip sau --id"
                                                    if cod == 6 else "nu știu încă dacă e singurul act potrivit")] + obs
    ce = "pentru această expresie literală"
    if a.comanda == "decizii":
        ce = f"la căutarea {' și '.join(f'„art. {x}”' for x in scrieri_articol(a.articol))} în deciziile despre actul {a.nr}/{a.an}"
    afiseaza(rez, incomplet, obs, a.json,
             f"NEGĂSIT {ce}. Asta nu dovedește că nu există: încearcă altă formă a cuvintelor "
             "(„decizia de concediere”, nu „decizie concediere”), doar numărul și anul, sau altă sursă oficială.", soap.oprit, cod)


if __name__ == "__main__":
    main()
