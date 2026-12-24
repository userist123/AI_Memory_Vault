"""Caută acte și decizii în serviciul oficial SOAP al portalului legislatie.just.ro (doar ca să găsești linkul).

Cum potrivește serviciul: SearchText/SearchTitlu caută EXPRESIA LITERALĂ, cuvânt lângă cuvânt, fără să țină cont de
majuscule și diacritice („decizia de concediere” găsește, „decizie concediere” nu). --an = anul actului sau al intrării
în vigoare. Rezultatele vin de la cele mai noi. Un cod republicat e rând separat de legea lui (TipAct „CODUL MUNCII”).
Textul din rezultate e cel publicat, NU forma în vigoare, și vine prin http: citezi doar din pagina https.

Coduri de ieșire: 0 = găsit · 1 = eroare de rețea/SOAP/XML/token (NU înseamnă „nu există”) · 2 = argument greșit ·
4 = niciun rezultat pentru această expresie (nu dovedește că nu există).
Utilizare:
  python -I -X utf8 legis.py cauta [--tip LEGE] [--nr 53] [--an 2003] [--titlu "…"] [--text "…"] [--emitent "…"] [--max 20]
  python -I -X utf8 legis.py modificari --nr 53 --an 2003 [--dupa AAAA-LL-ZZ]
  python -I -X utf8 legis.py decizii --nr 53 --an 2003 --articol 268 [--denumire "Codul muncii"]
  (--json la oricare)
"""
import argparse, datetime as dt, json, re, sys
import xml.etree.ElementTree as ET
from pathlib import Path
from xml.sax.saxutils import escape

sys.path.insert(0, str(Path(__file__).parent))
from articol import FARA, articole_numite, numeste_articol  # noqa: E402
from retea import SOAP_URL, CapturaEroare, posteaza, utf8  # noqa: E402

ETICHETA = "text așa cum a fost publicat, NU forma în vigoare; deschide linkul https înainte de citare"
PE_PAGINA, PAGINI = 20, 10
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


class Soap:
    def __init__(self, **retea):
        self.retea, self.token = retea, None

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
                return [_rand(e) for e in rez]
            except CapturaEroare as e:
                if "TOKEN INVALID" not in str(e).upper() or incercare == 2:
                    raise
                self.token = None

    def toate(self, pastreaza=lambda r: True, maxim=None, **criterii):
        """All pages -> (rows, incomplete). Stops at an empty page, not at a short one: the server may cap the size."""
        rez, vazute, fara_nou = [], set(), 0
        for p in range(PAGINI):
            randuri = self.pagina(p, **criterii)
            if not randuri:
                return rez, False
            noi = [r for r in randuri if (r["link"], r["tip"], r["titlu"]) not in vazute]
            vazute.update((r["link"], r["tip"], r["titlu"]) for r in noi)
            for r in filter(pastreaza, noi):
                if maxim and len(rez) == maxim:
                    return rez, True
                rez.append(r)
            fara_nou = 0 if noi else fara_nou + 1
            if fara_nou == 2:  # the server repeats itself: later rows may be hidden
                return rez, True
        return rez, True


def _rand(e):
    c = {x.tag.rsplit("}", 1)[-1]: (x.text or "").strip() for x in e}
    if e.tag.rsplit("}", 1)[-1] != "Legi" or not {"TipAct", "Titlu", "LinkHtml"} <= set(c):
        raise CapturaEroare(f"rând SOAP neașteptat: {e.tag.rsplit('}', 1)[-1]}")
    leg = re.fullmatch(r"https?://legislatie\.just\.ro(/Public/DetaliiDocument(?:Afis)?/[0-9]{1,10})/?", c["LinkHtml"])
    titlu = re.sub(r"\s+", " ", c["Titlu"])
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


def cauta(soap, a):
    tip = simplu(a.tip or "").replace(".", "").strip()
    tip, alte = PRESCURTARI.get(tip, tip), set()

    def bun(r):
        if a.emitent and not contine(r["emitent"], a.emitent):
            return False
        if tip and simplu(r["tip"]) != tip:
            alte.add(r["tip"])
            return False
        return True
    rez, incomplet = soap.toate(bun, a.max, an=a.an, nr=a.nr, text=a.text, titlu=a.titlu)
    return rez, incomplet, [f"--tip a lăsat deoparte rezultate de alt tip: {', '.join(sorted(alte))}"] if alte and not rez else []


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
    toate, incomplet = cauta_titluri(soap, [f"{x}/{a.an}" for x in scrieri(a.nr)] + ([a.denumire] if a.denumire else []), act)
    if incomplet:  # too many decisions on this act: also look for the article itself
        cheie = {(r["link"], r["titlu"]) for r in toate}
        extra, _ = cauta_titluri(soap, [f"art. {x}" for x in (scrieri(a.articol) if a.articol.isdigit() else [a.articol])], act)
        toate += [r for r in extra if (r["link"], r["titlu"]) not in cheie]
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


def afiseaza(rez, incomplet, obs, ca_json, zero):
    """Print the list and exit with 0 or 4."""
    if incomplet:
        obs = [f"INCOMPLET: pot exista rezultate necitite (limita: {PAGINI} pagini sau --max); restrânge căutarea"] + obs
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
    sys.exit(0 if rez else 4)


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
    p = {n: sub.add_parser(n) for n in ("cauta", "modificari", "decizii")}
    for n, x in p.items():
        x.add_argument("--nr", type=_numar, required=n != "cauta")
        x.add_argument("--an", type=_an, required=n != "cauta")
        x.add_argument("--json", action="store_true")
    for camp in ("--tip", "--titlu", "--text", "--emitent"):
        p["cauta"].add_argument(camp, type=_fraza)
    p["cauta"].add_argument("--max", type=intreg, default=20)
    p["modificari"].add_argument("--dupa", type=data_iso)
    p["decizii"].add_argument("--articol", type=_articol, required=True)
    p["decizii"].add_argument("--denumire", type=_fraza)
    a = ap.parse_args(argv)
    if a.comanda == "cauta" and not (a.nr or a.an or a.titlu or a.text):
        ap.error("dă cel puțin unul dintre --nr, --an, --titlu, --text (--tip și --emitent doar filtrează)")
    try:
        rez, incomplet, obs = {"cauta": cauta, "modificari": modificari, "decizii": decizii}[a.comanda](Soap(**retea), a)
    except (OSError, CapturaEroare) as e:
        print(f"EROARE (căutarea nu s-a făcut, nu spune nimic despre existența actului): {e}")
        sys.exit(1)
    afiseaza(rez, incomplet, obs, a.json,
             "NEGĂSIT pentru această expresie literală. Asta nu dovedește că nu există: încearcă altă formă a cuvintelor "
             "(„decizia de concediere”, nu „decizie concediere”), doar numărul și anul, sau altă sursă oficială.")


if __name__ == "__main__":
    main()
