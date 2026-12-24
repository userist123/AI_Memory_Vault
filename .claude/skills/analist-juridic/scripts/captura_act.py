"""Captură verificabilă a unui act normativ de pe legislatie.just.ro (sau alt URL oficial).

Salvează: <nume>.html (brut), <nume>.txt (text extras, UTF-8, LF), <nume>.manifest.json
(URL cerut și URL final, ora UTC a accesării, SHA-256 pe fișierele scrise, titlul, Monitorul Oficial, ultima modificare
încorporată, forma: valabilă de la / înlocuită la, din_cache).
Testul de sănătate respinge paginile goale, tăiate (fără </html> la sfârșit), captcha sau eroare: acestea se salvează ca <nume>.RESPINS.*
și NU suprascriu o copie bună existentă. O captură bună existentă nu se suprascrie cu alt conținut.

--la-data AAAA-LL-ZZ (cu --id): alege din istoricul paginii forma cu cea mai mare dată <= data cerută și o descarcă pe
aceea. Refuză (exit 2) dacă pagina nu are istoric, data e în viitor sau înainte de prima formă, ori pagina aleasă arată
altă dată. Nu întoarce niciodată pe tăcute forma de azi.

Acces onest (retea.py): scriptul se identifică (User-Agent „analist-juridic/…”), descarcă doar prin https de pe gazdele
oficiale din ALLOWLIST, cu pauză între cereri și cache de 24 h, și nu trece niciodată automat de o provocare anti-bot
(EUR-Lex 202 = AWS WAF: folosește Cellar). Limite: cel mult 25 MB, 180 s pe cerere, doar HTML/XHTML
(un PDF se salvează manual).

Coduri de ieșire: 0 = OK (sau captură identică deja existentă) · 1 = eroare de rețea/HTTP/limită/tip de conținut ·
2 = pagină respinsă la testul de sănătate, formă negăsită la data cerută sau argument invalid ·
3 = există deja o captură <nume> cu alt conținut (alege alt --nume, de ex. cu marcă de timp UTC).
Utilizare:
  python -I -X utf8 captura_act.py --id 120611 --nume cpp --out <dosar>
  python -I -X utf8 captura_act.py --id 140271 --la-data 2025-06-01 --nume cpc_20250601 --out <dosar>
  python -I -X utf8 captura_act.py --id 140271 --istoric                              (doar lista formelor, JSON)
  python -I -X utf8 captura_act.py --url https://legislatie.just.ro/Public/DetaliiDocumentAfis/262035 --nume L24 --out <dosar>
  python -I -X utf8 captura_act.py --din-fisier pagina.html --url <URL-ul paginii> --nume cpp --out <dosar>
  python -I -X utf8 captura_act.py --celex 32016R0679 --nume gdpr --out <dosar>        (EUR-Lex via Cellar, RO)
  python -I -X utf8 captura_act.py --celex 62019CJ0311 --fara-articol1 --nume cj --out <dosar>   (hotărâre CJUE)
--fara-articol1: pentru hotărâri/concluzii, care nu au „Articolul 1”; testele captcha/lungime rămân active.
--fara-cache: descarcă din nou, chiar dacă există o copie mai nouă de 24 h.
"""
import argparse, datetime as dt, hashlib, html, json, re, sys, urllib.parse
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
from retea import (ALLOWLIST, DEADLINE_S, MAX_BYTES, MAX_HOPS, REDIRECT_CODES, UA, CapturaEroare,  # noqa: E402,F401
                   NoRedirect, descarca, gazda_oficiala, headere_pentru, obtine, utf8)

CELEX_RE = re.compile(r"[0-9A-Z]{5,20}(-[0-9]{8})?")
NUME_RE = re.compile(r"[\w.-]+")
CLASA_RO = "portal oficial; formă consolidată neoficială, cu rol consultativ; text autentic = Monitorul Oficial"
CELLAR = "https://publications.europa.eu/resource/celex/"
ACT = "https://legislatie.just.ro/Public/DetaliiDocument/"


def url_celex(celex):
    return CELLAR + celex


def valid_celex(c):
    return bool(c) and CELEX_RE.fullmatch(c) is not None


def clasa_sursei(url):
    host = gazda_oficiala(url)
    if host == "legislatie.just.ro":
        return CLASA_RO
    if host == "publications.europa.eu" and url.startswith(CELLAR):
        return "oficial UE (Cellar, XHTML; autentic = JOUE)"
    if host:
        return "oficial (de precizat forma: consultativă sau autentică)"
    return "de stabilit"


def _fara_scripturi(t):
    """re.sub(r"(?is)<(script|style)[^>]*>.*?</\\1>", " ", t) in linear time: a closing tag not found is not searched again."""
    bucati, poz, neinchise = [], 0, set()
    for m in re.finditer(r"(?i)<(script|style)", t):
        nume = m.group(1).lower()
        if m.start() < poz or nume in neinchise:
            continue
        capat = t.find(">", m.end())
        inchis = re.compile(f"(?i)</{nume}>").search(t, capat + 1) if capat >= 0 else None
        if inchis:
            bucati += [t[poz:m.start()], " "]
            poz = inchis.end()
        else:
            neinchise.add(nume)
    return "".join(bucati) + t[poz:]


def text_din_html(raw):
    t = _fara_scripturi(raw.decode("utf-8", "replace"))
    capat = t.rfind(">") + 1  # after the last ">" there is no tag: without this cut, many "<" make the search quadratic
    t = html.unescape(re.sub(r"<[^>]+>", "\n", t[:capat]) + t[capat:])
    t = re.sub(r"[ \t\r\f\v]+", " ", t)
    return re.sub(r"\n\s*\n+", "\n", t).strip() + "\n"


def scrie(p, date):
    p.write_bytes(date)
    return hashlib.sha256(p.read_bytes()).hexdigest()


def pagina_taiata(raw, din_fisier=False):
    """No </html> at the end. A file saved by hand may be a fragment: there only a document that opens <html must close it."""
    if re.search(rb"(?i)</html\s*>", raw.rstrip()[-2000:]):
        return False
    return not din_fisier or re.search(rb"(?i)<html[\s>]", raw) is not None


def probleme_pagina(txt, fara_articol1=False, taiata=False):
    p = ["pagină tăiată: lipsește </html> la sfârșit"] if taiata else []
    if len(txt) < 2000:
        p.append(f"text prea scurt ({len(txt)} caractere)")
    if not fara_articol1 and not re.search(r"Articolul 1\b|Art\. 1\b", txt):
        p.append("nu conține „Articolul 1”")
    if re.search(r"(?i)captcha|access denied|forbidden|enable javascript", txt[:3000]):
        p.append("pare pagină de blocare/captcha")
    return p


def istoric(raw):
    """Forms listed in the page, newest first: [{data, id, url, tip, curenta}]; id None = the page itself (red entry).

    [] = no list. An entry that cannot be read is an error: a guess could pick a wrong form.
    """
    bloc = re.search(r"""<div\b[^>]*\bid=["']istoric_fa["'][^>]*>(.*?)</div>""", raw.decode("utf-8", "replace"), re.S)
    if not bloc:
        return []
    forme = []
    for atr, eticheta in re.findall(r"<a\b([^>]*)>(.*?)</a>", bloc.group(1), re.S):
        d = re.search(r"(Consolidarea|Republicarea) din (\d\d)\.(\d\d)\.(\d{4})", atr)
        # "?isFormaDeBaza=True" (republications) selects the form: without it the portal returns today's text
        leg = re.search(r"/Public/DetaliiDocument(?:Afis)?/([0-9]{1,10})(\?isFormaDeBaza=True)?[\"']", atr)
        rosu = re.search(r"color:\s*red\b", atr) is not None
        if not d or rosu == bool(leg):
            raise CapturaEroare(f"istoric ilizibil: rândul „{eticheta.strip()[:60]}” nu are dată sau legătură clară")
        data = f"{d.group(4)}-{d.group(3)}-{d.group(2)}"
        dt.date.fromisoformat(data)
        forme.append({"data": data, "id": leg.group(1) if leg else None,
                      "url": ACT + leg.group(1) + (leg.group(2) or "") if leg else None, "tip": d.group(1).lower(), "curenta": rosu})
    forme.sort(key=lambda f: f["data"], reverse=True)
    if sum(f["curenta"] for f in forme) > 1:
        raise CapturaEroare("istoric ambiguu: două forme curente")
    return forme


def alege_forma(forme, data):
    """The form with the greatest date <= data (ISO strings compare as dates), or CapturaEroare."""
    if not forme:
        raise CapturaEroare("pagina nu are istoric de consolidări: forma de la data cerută nu se poate stabili; "
                            "verifică forma de bază și actele modificatoare")
    if data < forme[-1]["data"]:
        raise CapturaEroare(f"data {data} e înainte de cea mai veche formă din istoric ({forme[-1]['data']}): verifică "
                            "forma de bază a actului și legea anterioară")
    aleasa = next(f for f in forme if f["data"] <= data)
    la_fel = [f for f in forme if f["data"] == aleasa["data"]]
    if len(la_fel) > 1:  # the portal lists such days in all the big codes
        lista = "; ".join(f"{f['tip']}: {f['url'] or 'pagina deschisă'}" for f in la_fel)
        raise CapturaEroare(f"istoricul are {len(la_fel)} forme din {aleasa['data']}; compară-le și alege cu --url: {lista}")
    return aleasa


def valabilitate(forme, data):
    return {"forma_valabila_de_la": data,
            "forma_inlocuita_la": min((f["data"] for f in forme if f["data"] > data), default=None)}


def refuz(url, mesaj):
    print(json.dumps({"url": url, "eroare": mesaj}, ensure_ascii=False))
    sys.exit(2)


def main(argv=None, **retea):
    """retea: opener, somn, ceas, dosar for retea.obtine (tests)."""
    utf8()
    ap = argparse.ArgumentParser()
    ap.add_argument("--id")
    ap.add_argument("--url")
    ap.add_argument("--celex", help="ex. 32016R0679, 02016R0679-20160504, 62019CJ0311 (descarcă de la Cellar)")
    ap.add_argument("--la-data", help="AAAA-LL-ZZ, cu --id: forma în vigoare la acea dată")
    ap.add_argument("--istoric", action="store_true", help="doar lista formelor (JSON)")
    ap.add_argument("--fara-articol1", action="store_true")
    ap.add_argument("--fara-cache", action="store_true")
    ap.add_argument("--din-fisier")
    ap.add_argument("--nume")
    ap.add_argument("--out")
    a = ap.parse_args(argv)
    if not a.istoric:
        if not a.nume or not a.out:
            ap.error("lipsește --nume sau --out")
        if not NUME_RE.fullmatch(a.nume) or a.nume in (".", ".."):
            ap.error(f"--nume invalid: {a.nume!r} (doar litere, cifre, _ . -; fără căi)")
    if a.celex and not valid_celex(a.celex):
        ap.error(f"--celex invalid: {a.celex!r} (format: ^[0-9A-Z]{{5,20}}(-[0-9]{{8}})?$)")
    if a.id and not re.fullmatch(r"[0-9]{1,10}", a.id):
        ap.error(f"--id invalid: {a.id!r} (doar cifre)")
    if a.la_data:
        if not a.id or a.url or a.celex or a.din_fisier or a.istoric:
            ap.error("--la-data merge doar cu --id")
        try:
            if not re.fullmatch(r"\d{4}-\d\d-\d\d", a.la_data):
                raise ValueError
            zi = dt.date.fromisoformat(a.la_data)
        except ValueError:
            ap.error(f"--la-data invalid: {a.la_data!r} (AAAA-LL-ZZ)")
        if zi > dt.date.today():
            ap.error(f"--la-data {a.la_data} e în viitor: forma de atunci nu se cunoaște")
    url = a.url or (url_celex(a.celex) if a.celex else None) or (ACT + a.id if a.id else None)
    if not url:
        sys.exit("Lipsește --id, --url sau --celex")
    if urllib.parse.urlsplit(url).scheme.lower() != "https":
        ap.error(f"--url trebuie să fie https: {url!r}")
    if not a.din_fisier and not gazda_oficiala(url):
        ap.error(f"gazdă neoficială pentru descărcare: {url!r} (permise: {', '.join(sorted(ALLOWLIST))}); "
                 "pentru alte surse salvează pagina și folosește --din-fisier")
    if not a.istoric:
        out = Path(a.out)
        out_r = out.resolve()
        if (out_r / f"{a.nume}.html").resolve().parent != out_r:
            ap.error(f"--nume iese din --out: {a.nume!r}")

    def ia(u):
        return obtine(u, sanatos=lambda b: not probleme_pagina(text_din_html(b), a.fara_articol1, pagina_taiata(b)),
                      fara_cache=a.fara_cache, **retea)
    try:
        if a.din_fisier:
            pag = {"corp": Path(a.din_fisier).read_bytes(), "url_final": None, "din_cache": False,
                   "accesat_utc": dt.datetime.now(dt.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")}
        else:
            pag = ia(url)
    except (OSError, CapturaEroare) as e:
        print(json.dumps({"url": url, "eroare": str(e)}, ensure_ascii=False))
        sys.exit(1)

    forma = {}
    if gazda_oficiala(url) == "legislatie.just.ro":
        strict = a.istoric or a.la_data
        rele = probleme_pagina(text_din_html(pag["corp"]), True, pagina_taiata(pag["corp"], bool(a.din_fisier)))
        if strict and rele:
            refuz(url, "pagina nu poate da istoricul: " + "; ".join(rele))
        try:
            forme = istoric(pag["corp"])
            curenta = next((f for f in forme if f["curenta"]), None)
            if a.la_data:
                aleasa = alege_forma(forme, a.la_data)
                forma = {**valabilitate(forme, aleasa["data"]), "ceruta_la_data": a.la_data, "istoric": len(forme)}
            elif curenta:
                forma = valabilitate(forme, curenta["data"])
        except (CapturaEroare, ValueError) as e:
            if strict:
                refuz(url, str(e))
            forma = {"avertisment": f"forma nu a putut fi stabilită: {e}"}
        if a.istoric:
            if not forme:
                refuz(url, "pagina nu are istoric de consolidări")
            propriu = re.search(r"/([0-9]+)/?$", urllib.parse.urlsplit(url).path)
            print(json.dumps([{**f, "id": f["id"] or (propriu.group(1) if propriu else None), "url": f["url"] or url} for f in forme],
                             ensure_ascii=False, indent=2))
            sys.exit(0)
        if a.la_data and not aleasa["curenta"]:
            url = aleasa["url"]
            try:
                pag = ia(url)
            except (OSError, CapturaEroare) as e:
                print(json.dumps({"url": url, "eroare": str(e)}, ensure_ascii=False))
                sys.exit(1)
            try:
                proprie = next((f["data"] for f in istoric(pag["corp"]) if f["curenta"]), None)
            except (CapturaEroare, ValueError) as e:
                refuz(url, str(e))
            if proprie and proprie != aleasa["data"]:
                refuz(url, f"pagina aleasă arată forma din {proprie}, nu pe cea din {aleasa['data']}: nu o folosesc")
            if not proprie:
                forma["avertisment"] = "pagina aleasă nu își arată data formei; data vine doar din istoricul actului"
    elif a.istoric:
        refuz(url, "istoricul există doar pe legislatie.just.ro")

    raw = pag["corp"]
    txt = text_din_html(raw)
    probleme = probleme_pagina(txt, a.fara_articol1, pagina_taiata(raw, bool(a.din_fisier)))
    baza = a.nume if not probleme else f"{a.nume}.RESPINS"
    txt_b = txt.encode("utf-8")
    if not probleme:
        existente = [s for s in (".html", ".txt", ".manifest.json") if (out / f"{baza}{s}").exists()]
        if existente:
            vechi = out / f"{baza}.txt"
            if vechi.exists() and hashlib.sha256(vechi.read_bytes()).hexdigest() == hashlib.sha256(txt_b).hexdigest():
                print(json.dumps({"nume": baza, "stare": "captură identică deja existentă; nimic suprascris", **forma},
                                 ensure_ascii=False))
                sys.exit(0)
            stamp = dt.datetime.now(dt.timezone.utc).strftime("%Y%m%dT%H%M%SZ")
            print(json.dumps({"nume": baza, "eroare": "există deja o captură cu alt conținut; nu suprascriu",
                              "sugestie": f"alege alt --nume, de ex. --nume {a.nume}_{stamp}"}, ensure_ascii=False))
            sys.exit(3)
    out.mkdir(parents=True, exist_ok=True)
    h_html = scrie(out / f"{baza}.html", raw)
    h_txt = scrie(out / f"{baza}.txt", txt_b)

    mo = re.search(r"Publicat în\s*\n?\s*(MONITORUL OFICIAL nr\. ?[\w/]+ din [^\n]+)", txt)
    titlu = re.search(r"Forma printabilă\s*\n([^\n]+)", txt)
    note = re.findall(r"\(la (\d{2})-(\d{2})-(\d{4})", txt)
    ultima = max((f"{y}-{m}-{d}" for d, m, y in note), default=None)
    manifest = {
        "url": url,
        "url_final": pag["url_final"],
        "sursa_fisier": a.din_fisier,
        "accesat_utc": pag["accesat_utc"],
        "din_cache": pag["din_cache"],
        "fisier_txt": f"{baza}.txt",
        "sha256_txt": h_txt,
        "sha256_html": h_html,
        "titlu": titlu.group(1).strip() if titlu else None,
        "publicat": mo.group(1).strip() if mo else None,
        "ultima_modificare_incorporata": ultima,
        "note_de_modificare": len(note),
        **forma,
        "clasa_sursei": clasa_sursei(url),
        "test_sanatate": "OK" if not probleme else "RESPINS: " + "; ".join(probleme),
    }
    (out / f"{baza}.manifest.json").write_bytes(json.dumps(manifest, ensure_ascii=False, indent=2).encode("utf-8"))
    print(json.dumps(manifest, ensure_ascii=False, indent=2))
    sys.exit(2 if probleme else 0)


if __name__ == "__main__":
    main()
