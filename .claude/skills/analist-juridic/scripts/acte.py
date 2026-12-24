"""Actele numite într-un text („Codul muncii”, „C. pen.”, „OUG nr. 195/2002”) și actul de care ține fiecare articol.

Un cod și legea care l-a adoptat au aceeași cheie. Un act nerecunoscut nu are cheie: nu se ghicește.
Pozițiile sunt cele din textul dat de articol.fara_marcaj().
"""
import re

from articol import mentiuni

CODURI = {"munc": "lege 53/2003", "civ": "lege 287/2009", "pen": "lege 286/2009", "fisc": "lege 227/2015",
          "adm": "oug 57/2019", "rutier": "oug 195/2002",
          "proc civ": "lege 134/2010", "proc pen": "lege 135/2010", "proc fisc": "lege 207/2015"}
SIGLE = {"cm": "munc", "cc": "civ", "ncc": "civ", "cp": "pen", "ncp": "pen", "cpc": "proc civ", "ncpc": "proc civ",
         "cpp": "proc pen", "ncpp": "proc pen", "cpf": "proc fisc"}
TIPURI = (("ordonant.*urgent|o\\.?u\\.?g", "oug"), ("ordonant|o\\.?g", "og"), ("hotarar|h\\.?g", "hg"), ("regulament", "reg"),
          ("directiv", "dir"), ("ordin", "ordin"), ("decizi|hp|ril", "dec"), ("decret", "decret"), ("l", "lege"))
_COD = r"(?:cod(?:ul|ului)?\s+|c\.\s*)(?:al\s+)?(?:de\s+)?"
_ACT = (rf"\b(?P<vechi>(?:vechi|fost)\w*\s+)?(?:{_COD}(?:proc(?:edura|\.)?|pr\.)\s*(?P<proc>civ|pen|fisc)\w*\.?"
        rf"|{_COD}(?P<cod>munc|civ|pen|fisc|adm|rutier)\w*\.?"
        r"|codul(?:ui)?\s+(?P<alt>(?:de\s+)?[a-z]+)"
        r"|(?P<sigla>(?:ncpc|ncpp|cpc|cpp|cpf|ncc|ncp|cc|cp|cm)\b|c\.\s?p\.\s?[cpf]\.|c\.\s?[mcp]\.)"
        r"|(?P<gdpr>gdpr|rgpd)\b|(?P<const>constituti(?:a|ei|e))\b"
        r"|(?P<tip>ordonant\w+(?:\s+de\s+urgenta)?|o\.?\s?u\.?\s?g\b\.?|o\.?\s?g\b\.?|hotarar\w+|h\.?\s?g\b\.?|leg(?:ea|ii|e)\b|l\."
        r"|regulament\w*|directiv\w+|ordin\w*|decret\w*(?:-lege)?|decizi\w+|hp\b|ril\b)"
        r"(?:(?!\b(?:leg|regul|direct|ordon|cod|deci|decr)\w)[^\d.,;:„”\"\n]){0,90}?(?:\bnr\.?\s*)?(?P<nr>\d+(?:\.\d{3})*)(?:/(?P<an>\d{2,4})\b|\s+din\s+\d{1,2}\s+[a-z]+\s+(?P<an2>\d{4})))")
ACT = re.compile(_ACT, re.I)
DUPA = re.compile(r"(?:\s*\([^()\n]{0,60}\))?[\s,(]*(?:(?:din|al|ale|a|in)\s+)?(?:(?:noul|noului|actualul|actualului)\s+)?"
                  rf"(?P<act>{_ACT})", re.I)
LEGAT = re.compile(r"[\s,:(]*(?:prevede\s+)?(?:(?:la|in|prin)\s+)?")  # between an act and the article that follows it
FRAZA = re.compile(r";|(?<!\bart)(?<!\balin)(?<!\bnr)(?<!\blit)(?<!\bpct)(?<!\bc)(?<!\bproc)(?<!\bpr)\.\s+(?=[A-Z])", re.I)


def cheie(m):
    """One key for all the names of the same act, or None."""
    g = m.groupdict()
    vechi = "vechi " if g["vechi"] else ""
    if g["proc"]:
        return vechi + CODURI["proc " + g["proc"].lower()]
    if g["cod"]:
        return vechi + CODURI[g["cod"].lower()]
    if g["alt"]:
        return vechi + "cod " + re.sub(r"\s+", " ", g["alt"].lower())
    if g["sigla"]:
        s = re.sub(r"[.\s]", "", g["sigla"])
        return vechi + CODURI[SIGLE[s.lower()]] if s.isupper() or "." in g["sigla"] else None
    if g["gdpr"]:
        return "reg 2016/679"
    if g["const"]:
        return "constitutia"
    tip = next(v for k, v in TIPURI if re.match(k, re.sub(r"\s", "", g["tip"].lower()) if len(g["tip"]) < 7 else g["tip"].lower()))
    nr, an = g["nr"].replace(".", ""), g["an"] or g["an2"]
    if len(an) == 2 and not re.fullmatch(r"(?:19|20)\d\d", nr):  # 1182/71, but not 2011/83/UE
        an = "19" + an
    # EU acts are written both 261/2004 and 2016/679
    return f"{tip} " + ("/".join(sorted((nr, an))) if tip in ("reg", "dir") else f"{nr}/{an}")


def acte(t):
    """[(start, end, key)] of the acts named in the text."""
    return [(m.start(), m.end(), k) for m in ACT.finditer(t) if (k := cheie(m))]


def actul_capturii(titlu, url):
    """Key of a captured act, from its title or its CELEX number, or None."""
    m = ACT.match((titlu or "").strip())
    if m:
        return cheie(m)
    c = re.search(r"/celex/[03](\d{4})([RL])0*(\d+)", url)
    return f"{'reg' if c.group(2) == 'R' else 'dir'} " + "/".join(sorted((c.group(1), c.group(3)))) if c else None


def _dupa(t, poz):
    """The act named right after an article, as a match, or None."""
    m = DUPA.match(t, poz)
    if not m or not cheie(m):
        return None
    # „art. 268, Codul penal, art. 226”: after a comma, an act followed by an article belongs to that article
    if "," in t[poz - 1:m.start("act")] and re.match(r"[\s,:(]*art(?:\.|icol)", t[m.end():], re.I):
        return None
    return m


def acte_alaturate(t):
    """[(position, [(first, last)…], key, name)] of the articles with an act named next to them."""
    rez, folosite, toate = [], set(), acte(t)
    for a, b, lista in mentiuni(t):
        m = _dupa(t, b)
        if m:
            folosite.add(m.start("act"))
            rez.append((a, lista, cheie(m), m.group("act")))
            continue
        inainte = [x for x in toate if x[1] <= a]
        if inainte and inainte[-1][0] not in folosite and LEGAT.fullmatch(t, inainte[-1][1], a):
            rez.append((a, lista, inainte[-1][2], t[inainte[-1][0]:inainte[-1][1]]))
    return rez


def bucati_de_fraza(t, a, b, citate):
    """t[a:b] cut at line ends, „;” and sentence ends outside quotes: [(start, end)]."""
    taieturi = [m.end() for m in re.compile(rf"\n|{FRAZA.pattern}", re.I).finditer(t, a, b)
                if not any(x < m.start() < y for x, y in citate)]
    capete = [a, *taieturi, b]
    return list(zip(capete, capete[1:]))


def articole_cu_act(t, a, b, citate, linkuri):
    """Articles of a section that gives the basis, t[a:b], each with its act: [((first, last), key or None)].

    linkuri: {position: key} of the links to captures. An act before the articles („Codul muncii: art. 1, 2”) holds for all of
    them; in a sentence that starts with the article, the act comes after it („art. 1, „citat”: link”).
    """
    nume = sorted([x[::2] for x in acte(t) if a <= x[0] < b and not any(c <= x[0] < d for c, d in citate)] +
                  [(p, k) for p, k in linkuri.items() if a <= p < b])
    rez, toate = [], mentiuni(t)
    for x, y in bucati_de_fraza(t, a, b, citate):
        aici, prima = [n for n in nume if x <= n[0] < y], None
        for p, q, lista in toate:
            if not x <= p < y:
                continue
            prima = p if prima is None else prima
            m = _dupa(t, q)
            inainte, dupa = [n for n in nume if n[0] < p], [n for n in aici if n[0] > p]
            if m:
                k = cheie(m)
            elif aici and aici[0][0] > prima and dupa:
                k = dupa[0][1]
            else:
                k = inainte[-1][1] if inainte else next((n[1] for n in nume if n[0] > p), None)
            rez += [(z, k) for z in lista]
    return rez
