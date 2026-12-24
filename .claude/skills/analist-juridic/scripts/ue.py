"""Caută în Cellar (SPARQL, Oficiul pentru Publicații al UE): versiunile consolidate și hotărârile CJUE despre un act.

Rulat pe serviciul real la 24.12.2026 (32016R0679, 32004R0261, 32011L0083). Articolul interpretat vine din adnotare
(„A07P1…” = art. 7); unde adnotarea lipsește (14 din 73 de hotărâri despre GDPR), din titlul oficial în română, care
poate numi și articole din alt act.

Coduri de ieșire: 0 = găsit · 1 = eroare de rețea/SPARQL (NU înseamnă „nu există”) · 2 = argument greșit ·
4 = niciun rezultat (nu dovedește că nu există).
Utilizare:
  python -I -X utf8 ue.py versiuni --celex 32004R0261 [--la-data AAAA-LL-ZZ]
  python -I -X utf8 ue.py hotarari --celex 32004R0261 [--articol 7] [--max 20]
  (--json și --fara-cache la oricare)
"""
import argparse, datetime as dt, json, re, sys, urllib.parse
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
from legis import intreg, tipar  # noqa: E402
from retea import CapturaEroare, obtine, utf8  # noqa: E402

SPARQL = "https://publications.europa.eu/webapi/rdf/sparql"
TIP = "application/sparql-results+json"
LIMITA = 5000
PREFIXE = """PREFIX cdm: <http://publications.europa.eu/ontology/cdm#>
PREFIX owl: <http://www.w3.org/2002/07/owl#>
"""
# act_consolidated_consolidates_... is not used: it also returns the consolidations of other acts
Q_VERSIUNI = PREFIXE + """SELECT DISTINCT ?data_act ?celex WHERE {
  ?act owl:sameAs <http://publications.europa.eu/resource/celex/%s> .
  OPTIONAL { ?act cdm:work_date_document ?data_act }
  OPTIONAL { ?c cdm:act_consolidated_based_on_resource_legal ?act . ?c cdm:resource_legal_id_celex ?celex }
} LIMIT %d"""
Q_HOTARARI = PREFIXE + """SELECT DISTINCT ?celex ?data ?nota ?titlu WHERE {
  ?act owl:sameAs <http://publications.europa.eu/resource/celex/%s> .
  ?h cdm:case-law_interpretes_resource_legal ?act . ?h cdm:resource_legal_id_celex ?celex .
  OPTIONAL { ?h cdm:work_date_document ?data }
  OPTIONAL { ?ax owl:annotatedSource ?h ; owl:annotatedProperty cdm:case-law_interpretes_resource_legal ;
             owl:annotatedTarget ?act ;
             <http://publications.europa.eu/ontology/annotation#reference_to_modified_location> ?nota }
  OPTIONAL { ?e cdm:expression_belongs_to_work ?h ; cdm:expression_title ?titlu ;
             cdm:expression_uses_language <http://publications.europa.eu/resource/authority/language/RON> }
} ORDER BY DESC(?data) LIMIT %d"""


def _randuri(corp):
    """SPARQL JSON -> [{variable: text}]; any other shape is an error, never an empty result."""
    try:
        rez = [{k: v["value"] for k, v in b.items()} for b in json.loads(corp.decode("utf-8"))["results"]["bindings"]]
        if not all(isinstance(v, str) for r in rez for v in r.values()):
            raise TypeError("valoare care nu e text")
        return rez
    except (ValueError, KeyError, TypeError, AttributeError) as e:
        raise CapturaEroare(f"răspuns SPARQL neașteptat: {type(e).__name__}: {e}") from e


def intreaba(interogare, fara_cache, **retea):
    def sanatos(corp):  # an empty answer is not cached: it may be temporary
        try:
            return bool(_randuri(corp))
        except CapturaEroare:
            return False
    url = SPARQL + "?" + urllib.parse.urlencode({"query": interogare, "format": TIP})
    r = _randuri(obtine(url, sanatos=sanatos, accept=TIP, tipuri=(TIP,), fara_cache=fara_cache, **retea)["corp"])
    return r, len(r) >= LIMITA


def comanda(celex, hotarare=False):
    return (f"python -I -X utf8 captura_act.py --celex {celex} " + ("--fara-articol1 " if hotarare else "") +
            f"--nume {celex} --out <dosar>")


def versiuni(a, **retea):
    randuri, incomplet = intreaba(Q_VERSIUNI % (a.celex, LIMITA), a.fara_cache, **retea)
    if not randuri:
        return [], incomplet, [f"actul {a.celex} nu a fost găsit în Cellar: verifică numărul CELEX"]
    data_act = min((r["data_act"][:10] for r in randuri if r.get("data_act")), default=None)
    rez = []
    for celex in sorted({r["celex"] for r in randuri if r.get("celex")}, reverse=True):
        m = re.fullmatch(r"0[0-9A-Z]{4,19}-(\d{4})(\d\d)(\d\d)", celex)
        if not m:
            raise CapturaEroare(f"CELEX de consolidare neașteptat: {celex[:60]!r}")
        rez.append({"celex": celex, "data": "-".join(m.groups()), "fel": "versiune consolidată"})
    original = {"celex": a.celex, "data": data_act, "fel": "actul original"}
    obs = ["data unei versiuni e data de la care se aplică ultima modificare inclusă; textul consolidat e informativ, "
           "autentic e Jurnalul Oficial"]
    if a.la_data:
        rez = [r for r in rez if r["data"] <= a.la_data][:1]
        if not rez:
            if data_act and a.la_data < data_act:
                return [], incomplet, [f"actul e din {data_act}, după data cerută: caută actul anterior"]
            rez = [original]
            obs.append("la data cerută nu exista o versiune consolidată: e actul original; data lui e data adoptării, "
                       "verifică în text de când se aplică")
    else:
        rez.append(original)
    return [{**r, "comanda": comanda(r["celex"])} for r in rez], incomplet, obs


def articole_titlu(titlu):
    """Article numbers named in an official Romanian title: "Articolele 12, 15 și 23", "Articolele 15-17"."""
    rez = set()
    for lista in re.findall(r"\bArticol(?:ul|ele)\s+(\d+(?:\s*(?:,|și|-|–)\s*\d+)*)", titlu, re.I):
        for a, b in re.findall(r"(\d+)(?:\s*[-–]\s*(\d+))?", lista):
            rez |= set(range(int(a), min(int(b or a), int(a) + 200) + 1))
    return rez


def pe_scurt(titlu):
    """Parties, subject, case number: the "#" segments of the official title without the court and the request."""
    s = [x.strip() for x in titlu.split("#") if x.strip()]
    s = [x for x in s if not re.match(r"Hotărârea |Cerer", x)]
    return " · ".join(x if len(x) <= 400 else x[:400] + "…" for x in s)


def hotarari(a, **retea):
    randuri, incomplet = intreaba(Q_HOTARARI % (a.celex, LIMITA), a.fara_cache, **retea)
    h = {}
    for r in randuri:
        if re.fullmatch(r"6\d{4}[CTF]J\d{4}(\(\d\d\))?", r.get("celex", "")):  # judgments, not opinions or orders
            x = h.setdefault(r["celex"], {"celex": r["celex"], "data": r.get("data", "")[:10], "note": [], "titlu": ""})
            x["titlu"] = r.get("titlu") or x["titlu"]
            if r.get("nota") and r["nota"] not in x["note"]:
                x["note"].append(r["nota"])
    toate = sorted(h.values(), key=lambda x: (x["data"], x["celex"]), reverse=True)
    rez, obs = toate, []
    if a.articol:
        rez, fara = [], []
        for x in toate:
            nr = {int(n) for nota in x["note"] for n in re.findall(r"(?<![0-9A-Za-z])A(?:rt\.?\s*)?0*(\d+)", nota)}
            din = "adnotare" if nr else "titlu (poate fi articol din alt act)"
            nr = nr or articole_titlu(x["titlu"])
            if int(a.articol) in nr:
                rez.append({**x, "articol_din": din})
            elif not nr:
                fara.append(x["celex"])
        if fara:
            obs.append(f"ATENȚIE: {len(fara)} hotărâri fără articol recunoscut, neincluse: {', '.join(fara)}")
    if len(rez) > a.max:
        obs.append(f"arăt {a.max} din {len(rez)}; mărește --max")
    obs.append("adnotarea și titlul arată ce s-a interpretat, nu soluția: citește hotărârea")
    return [{**x, "comanda": comanda(x["celex"], True)} for x in rez[:a.max]], incomplet, obs


def _nu_in_viitor(s):
    if dt.date.fromisoformat(s) > dt.date.today():
        raise ValueError(s)
    return s


_celex = tipar(r"[0-9][0-9A-Z]{4,19}", "CELEX-ul actului original, ex. 32004R0261")  # goes into the query: no other characters
_data = tipar(r"[0-9]{4}-[0-9]{2}-[0-9]{2}", "o zi care există și nu e în viitor, AAAA-LL-ZZ", _nu_in_viitor)


def main(argv=None, **retea):
    """retea: opener, somn, ceas, dosar for retea.obtine (tests)."""
    utf8()
    ap = argparse.ArgumentParser()
    sub = ap.add_subparsers(dest="comanda", required=True)
    v, h = sub.add_parser("versiuni"), sub.add_parser("hotarari")
    for p in (v, h):
        p.add_argument("--celex", type=_celex, required=True, help="CELEX-ul actului original, ex. 32004R0261")
        p.add_argument("--json", action="store_true")
        p.add_argument("--fara-cache", action="store_true")
    v.add_argument("--la-data", type=_data, help="AAAA-LL-ZZ, nu în viitor")
    h.add_argument("--articol", type=intreg)
    h.add_argument("--max", type=intreg, default=20)
    a = ap.parse_args(argv)
    try:
        rez, incomplet, obs = (versiuni if a.comanda == "versiuni" else hotarari)(a, **retea)
    except (OSError, CapturaEroare) as e:
        print(f"EROARE (căutarea nu s-a făcut, nu spune nimic despre existența actului): {e}")
        sys.exit(1)
    if incomplet:
        obs.insert(0, f"INCOMPLET: răspunsul a atins limita de {LIMITA} rânduri")
    if not rez:
        obs.append("NEGĂSIT în Cellar pentru această căutare; asta nu dovedește că nu există")
    if a.json:
        print(json.dumps({"incomplet": incomplet, "observatii": obs, "rezultate": rez}, ensure_ascii=False, indent=2))
    else:
        for r in rez:
            print(f"- {r['celex']} · {r['data'] or 'dată necunoscută'} · {r.get('fel') or 'adnotare: ' + (', '.join(r['note']) or 'fără')}"
                  + (f" · articol din {r['articol_din']}" if r.get("articol_din", "adnotare") != "adnotare" else "")
                  + (f"\n  {pe_scurt(r['titlu'])}" if r.get("titlu") else "") + f"\n  {r['comanda']}")
        for o in obs:
            print(f"Observație: {o}")
    sys.exit(0 if rez else 4)


if __name__ == "__main__":
    main()
