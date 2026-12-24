"""Extrage textul unui articol (sau al unui paragraf de hotărâre) dintr-o copie locală .txt făcută cu captura_act.py.

Un titlu „Articolul N” (și cu cifre romane: „Articolul II”) e considerat titlu real de articol numai dacă:
 - nu e linie de cuprins (rândul următor nu e alt titlu scurt: Articolul/Capitolul/Titlul/Secțiunea/Partea/Cartea);
 - nu e o trimitere din text (rândul următor nu începe cu punctuație sau literă mică, iar rândul anterior nu se termină
   cu „din”, „de”, „la”, „și”, „prevăzut”, „potrivit”, „conform”).
Corpul articolului se întinde până la următorul titlu real de articol, capitol, secțiune, titlu, carte, parte sau anexă.
Dacă articolul are mai multe apariții reale (anexe, alte acte incluse în pagină), iese cu cod 3 și listează contextul;
alegi cu --aparitie k.
Un rând care arată ca un titlu, dar nu e sigur (urmat de literă mică sau după o virgulă), se anunță pe stderr cu ATENȚIE.
--alineat N: doar alineatul (N), cu literele și notele lui. --note: doar notele de sub articol (RIL, HP, decizii CCR).
--paragraf N: punctul N dintr-o hotărâre CJUE (rând care conține doar numărul, textul pe rândurile următoare).

Coduri de ieșire: 0 = OK · 1 = negăsit · 2 = argumente greșite · 3 = ambiguu · 4 = --aparitie în afara intervalului ·
5 = text trunchiat la --caractere (ultima linie, pe stderr, spune câte caractere lipsesc).
Utilizare: python -I -X utf8 articol.py cpp.txt 168 [--aparitie 2] [--alineat 1 | --note] [--caractere 60000]
           python -I -X utf8 articol.py cj.txt --paragraf 25
"""
import argparse, re, sys
from pathlib import Path

TITLU = re.compile(
    r"^(Articolul \S+$|(Capitolul|Titlul|Secţiunea|Secțiunea|Partea|Cartea|Anexa)\s+([IVXLC]+\b|\d|a\s|[A-ZĂÎÂȘȚŞŢ]{3,}))")
# A heading alone on its line: "Capitolul II", "Secţiunea a 2-a", "Titlul PRELIMINAR", "§ 2. Denumire", "Anexa nr. 1"
DIVIZIUNE = re.compile(
    r"^[ \xa0]*(?:(?:Capitolul|Titlul|(?:Subs|S)ec[țţ]iunea|Partea|Cartea)[ \xa0]+(?:[IVXLC]+(?:\^\d+)?|\d+(?:\^\d+)?"
    r"|a[ \xa0][\dIVXLC]+(?:\^\d+)?-a|[A-ZĂÎÂȘȚŞŢ]{3,})|§[ \xa0]*\d+\.[^\n]*"
    r"|(?:Anexa|ANEXA)(?:[ \xa0]+(?:nr\.[ \xa0]*)?(?:\d+|[IVXLC]+))?)[ \xa0]*$", re.M)
LEGATURI = ("din", "de", "la", "și", "şi", "prevăzut", "prevăzute", "potrivit", "conform", "cu", "în", "punctul",
            "punctele", "alin.")
SUS = "⁰¹²³⁴⁵⁶⁷⁸⁹"  # "268¹" is another way to write "268^1"
NR = rf"(?:\d+(?:\.\d{{3}})*(?:\^\d+|[{SUS}]+)?|[IVXLCDM]+(?:\^\d+)?\b)"


def exponenti(s):
    return re.sub(rf"(?<=\d)[{SUS}]+", lambda m: "^" + "".join(str(SUS.index(c)) for c in m.group()), s)


def _linie_urm(t, poz):
    rest = t[poz:poz + 400].split("\n")
    return next((l.strip() for l in rest if l.strip()), "")


def _linie_ant(t, poz):
    inainte = t[max(0, poz - 300):poz].rstrip("\n").split("\n")
    return inainte[-1].strip() if inainte else ""


def _trimitere_sigura(t, start, end):
    """The sentence clearly goes on: punctuation after the line, or a linking word before it."""
    urm, ant = _linie_urm(t, end), _linie_ant(t, start)
    return bool(re.match(r"^(?:[,.;:\]]|\)(?!\s*[A-ZĂÂÎȘȚŞŢ]))", urm) or ant and ant.split()[-1].lower() in LEGATURI)


def _trimitere(t, start, end):
    """True when the line is a cross-reference link inside a sentence, not a heading or a marker of its own."""
    return _linie_urm(t, end)[:1].islower() or _linie_ant(t, start).endswith(",") or _trimitere_sigura(t, start, end)


def titluri_nesigure(corp):
    """Heading-like lines taken for references only because of a small letter after them or a comma before them."""
    return [m.group().strip() for m in re.finditer(r"^Articolul[ \xa0]+\S+[ \xa0]*$", corp, re.M)
            if m.start() and _trimitere(corp, m.start(), m.end()) and not _trimitere_sigura(corp, m.start(), m.end())]


def este_titlu(t, m):
    if m.start() > 0 and t[m.start() - 1] != "\n":
        return False
    urm = _linie_urm(t, m.end())
    if not urm or _trimitere(t, m.start(), m.end()):
        return False
    return not (TITLU.match(urm) and len(urm) < 40)  # cuprins


def titluri(t):
    return [m for m in re.finditer(r"Articolul[ \xa0]+(\S+)[ \xa0]*\n", t) if este_titlu(t, m)]


def aparitii(t, nr):
    def k(x):  # "2.551" (Codul civil) and "2551" name the same article
        return re.sub(r"\.(?=\d{3}(?!\d))", "", exponenti(x).upper())
    return [m.start() for m in titluri(t) if k(m.group(1)) == k(nr)]


def extrage(t, poz):
    """Full text of the article that starts at poz. Never cuts: only main() limits what it prints."""
    capete = [m.start() for m in titluri(t) if m.start() > poz][:1]
    capete += [m.start() for m in DIVIZIUNE.finditer(t, poz) if not _trimitere(t, m.start(), m.end())][:1]
    return re.sub(r"\n[ \xa0]*\+?[ \xa0]*$", "\n", t[poz:min(capete, default=len(t))])


def bucati(t):
    """The text cut at every article and division heading: a quote with […] must stay inside one piece."""
    capete = {m.start() for m in titluri(t)} | {m.start() for m in DIVIZIUNE.finditer(t) if not _trimitere(t, m.start(), m.end())}
    capete = [0, *sorted(capete - {0}), len(t)]
    return [t[a:b] for a, b in zip(capete, capete[1:])]


def alineate(corp):
    """[(number, start, end)] of the numbered paragraphs of an article body; links such as „(2)” in a sentence are skipped."""
    ms = [m for m in re.finditer(r"^[ \xa0]*\((\d+(?:\^\d+)?)\)[ \xa0]*$", corp, re.M)
          if not _trimitere(corp, m.start(), m.end())]
    return [(m.group(1), m.start(), n.start() if n else len(corp)) for m, n in zip(ms, ms[1:] + [None])]


def alineat(corp, nr):
    return [corp[s:e] for n, s, e in alineate(corp) if n == nr]


def note(corp):
    """The notes under the article („Notă … Decizie de admitere …”); each ends at the next paragraph or structure mark."""
    al = [s for _, s, _ in alineate(corp)]
    rez = []
    for m in re.finditer(r"^[ \xa0]*Not[ăa][ \xa0]*$", corp, re.M):
        capat = re.compile(r"^(?:[ \xa0]*\xa0(?:\.\.\.|\+)\xa0[ \xa0]*|[ \xa0]*Not[ăa][ \xa0]*|[ \xa0]*\(la \d\d-\d\d-\d{4},.*)$",
                           re.M).search(corp, m.end())
        rez.append(corp[m.start():min([len(corp)] + [s for s in al if s > m.start()] + ([capat.start()] if capat else []))])
    return rez


def paragrafe(t, nr):
    """Bodies of the numbered paragraph nr of a judgment (a line with only the number, then text)."""
    linii = [m for m in re.finditer(r"^[ \xa0]*(\d{1,4})[ \xa0]*$", t, re.M) if not _trimitere(t, m.start(), m.end())]
    rez = []
    for i, m in enumerate(linii):
        if m.group(1) == str(nr) and re.search(r"[^\W\d_]", _linie_urm(t, m.end())):
            mari = [x for x in linii[i + 1:] if int(x.group(1)) > int(nr)]
            capat = next((x for x in mari if int(x.group(1)) == int(nr) + 1), mari[0] if mari else None)
            rez.append(t[m.start():capat.start() if capat else len(t)])
    return rez


def _cheie(nr):
    nr = exponenti(nr).replace(".", "")
    m = re.fullmatch(r"(\d+)(?:\^(\d+))?", nr)
    return (int(m.group(1)), int(m.group(2) or 0)) if m else nr.upper()


FARA = str.maketrans("ăâîșşțţĂÂÎȘŞȚŢ", "aaissttAAISSTT")  # same length, so positions stay valid
_SI = r"\s*(?:,|-|–|si)\s*"
_CALIF = (rf"(?:\s*(?:(?:alin\.?|alineatul|alineatele)\s*(?:\(\d+(?:\^\d+)?\)(?:{_SI}\(\d+(?:\^\d+)?\))*|\d+\b)"
          rf"|(?:lit\.?|litera|literele)\s*\w{{1,3}}(?:\^\d+)?\)(?:{_SI}\w{{1,3}}(?:\^\d+)?\))*"
          r"|(?:pct\.?|punctul|punctele)\s*\d+(?:\.\d+)*(?:\^\d+)?|(?:tez|ipotez|fraz)\w+\s+(?:a\s+)?[\w-]+),?)*")
_ELEM = re.compile(rf"\s*({NR})(?![\w^/]|\.\d)({_CALIF})(?:\s*[-–]\s*({NR})(?![\w^/]|\.\d){_CALIF})?")
_ART = re.compile(r"\b(?:art(?![a-z])\s*\.?|articol\w*)\s*(?:nr\b\.?)?", re.I)
_LEG = re.compile(r"\s*(?:,\s*)?(?:(?:precum )?si|sau|ori|(?<=,)|(?<=, ))\s*(?=[\dIVXLCDM])")


def fara_marcaj(text):
    """The text without diacritics, bold/italic marks and link addresses, at the same positions -> (text, {position: url})."""
    linkuri = {}

    def adresa(m):
        linkuri[m.start()] = u = m.group(1) or (m.group(2) or "").rstrip(".,;:")
        rest = "" if m.group(1) else m.group(2)[len(u):] if m.group(2) else ""  # the punctuation after a bare link stays
        return " " * (len(m.group()) - len(rest)) + rest
    text = re.sub(r"\]\(\s{0,9}<?([^)\s>]{0,2000})(?:[ \t>][^)\n]{0,300})?\)|(https?://[^\s<>\"„”\])]+)", adresa, text)
    text = re.sub(r"[*`\[]|(?<!\w)_+|_+(?!\w)", lambda m: " " * len(m.group()), text)
    return text.translate(FARA), linkuri


def mentiuni(text):
    """[(start, end, [(first, last)…])] for a text from fara_marcaj()."""
    rez = []
    for m in _ART.finditer(text):
        poz, lista = m.end(), []
        while True:
            e = _ELEM.match(text, poz)
            if not e:
                break
            a, b = _cheie(e.group(1)), _cheie(e.group(3) or e.group(1))
            lista.append((a, b) if type(a) is type(b) else (a, a))
            sfarsit = e.end()
            leg = _LEG.match(text, e.end()) or (_LEG.match(text, e.end() - 1) if text[e.end() - 1] == "," else None)
            if not leg:
                break
            poz = leg.end()
        if lista:
            rez.append((m.start(), sfarsit, lista))
    return rez


def articole_numite(text):
    """Articles named in a text: [(first, last)], lists and ranges included („art. 5, 266-269 și 270 alin. (1)”)."""
    return [x for _, _, lista in mentiuni(fara_marcaj(text)[0]) for x in lista]


def numeste_articol(text, nr):
    k = _cheie(nr)
    return any(type(a) is type(k) and a <= k <= b for a, b in articole_numite(text))


def _tipareste(text, limita):
    print(text[:limita], flush=True)
    if len(text) > limita:
        print(f"[TRUNCHIAT: mai sunt {len(text) - limita} caractere; rulează cu --caractere {len(text)}]", file=sys.stderr)
        sys.exit(5)


def _alege(gasite, ce, aparitie, context):
    """One hit, the hit chosen with --aparitie, or a loud exit."""
    if not gasite:
        print(f"NEGĂSIT: {ce}")
        sys.exit(1)
    if aparitie is not None:
        if not 1 <= aparitie <= len(gasite):
            print(f"--aparitie trebuie să fie între 1 și {len(gasite)}")
            sys.exit(4)
        return gasite[aparitie - 1]
    if len(gasite) > 1:
        print(f"AMBIGUU: {ce} apare de {len(gasite)} ori. Alege cu --aparitie k:")
        for k, g in enumerate(gasite, 1):
            print(f"  {k}) {context(g)}")
        sys.exit(3)
    return gasite[0]


def main():
    for s in (sys.stdout, sys.stderr):
        s.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    ap.add_argument("fisier")
    ap.add_argument("nr", nargs="?", help="ex. 168, 474^1, 1.131, II")
    ap.add_argument("--aparitie", type=int)
    ap.add_argument("--caractere", type=int, default=60000)
    g = ap.add_mutually_exclusive_group()
    g.add_argument("--alineat", help="ex. 1, 2^1")
    g.add_argument("--note", action="store_true")
    g.add_argument("--paragraf", type=int, help="punctul N dintr-o hotărâre (fără număr de articol)")
    a = ap.parse_args()
    if (a.nr is None) == (a.paragraf is None):
        ap.error("dă fie numărul articolului, fie --paragraf N")
    if a.caractere < 1:
        ap.error("--caractere trebuie să fie cel puțin 1")
    t = Path(a.fisier).read_text(encoding="utf-8")

    def scurt(x):
        return re.sub(r"\s+", " ", x[:160])
    if a.paragraf is not None:
        _tipareste(_alege(paragrafe(t, a.paragraf), f"paragraful {a.paragraf} în {a.fisier}", a.aparitie, scurt), a.caractere)
        return
    poz = _alege(aparitii(t, a.nr), f"Articolul {a.nr} în {a.fisier}", a.aparitie,
                 lambda p: "…" + scurt(t[max(0, p - 200):p][-120:]) + " ‖ " + scurt(t[p:p + 120]))
    corp = extrage(t, poz)
    if a.alineat:
        nr = a.alineat.strip("()")
        corp = _alege(alineat(corp, nr), f"alin. ({nr}) în art. {a.nr} (alineate numerotate găsite: "
                      f"{', '.join(n for n, _, _ in alineate(corp)) or 'niciunul'})", None, scurt)
    elif a.note:
        n = note(corp)
        corp = "\n".join(n)
        if not re.search(r"\b(?:RIL|HP)\b|DECIZI", corp, re.I):
            corp += ("fără note de jurisprudență în forma consolidată; asta nu dovedește că nu există decizii: "
                     "caută cu legis.py decizii")
    for titlu in titluri_nesigure(corp):
        print(f"ATENȚIE: rândul „{titlu}” din textul dat pare titlul altui articol; de acolo textul poate să nu mai fie din "
              f"art. {a.nr}: verifică în fișier", file=sys.stderr)
    _tipareste(corp, a.caractere)


if __name__ == "__main__":
    main()
