"""Citatele dintr-un răspuns: toate felurile de ghilimele, forma comună a textului și căutarea literală în captură."""
import re
from bisect import bisect_right

from articol import exponenti

SEMN = re.compile(r"[„‟“”❝❞«»‹›\"″]|,,(?=[^\s,])|''")
OMIS = re.compile(r"\[\s*(?:…|\.\.\.)\s*\]|\(\s*(?:…|\.\.\.)\s*\)|…")
SCURT, APROAPE = 8, 300  # a fragment under SCURT characters counts only at most APROAPE characters from its neighbours


def norm(s):
    """Lower case, one space, „268^1” for „268¹”, no quote marks: law and answer may use different ones."""
    s = exponenti(s).replace("’", "'").replace("‘", "'").replace("\xa0", " ")
    s = re.sub(r"\s+", " ", SEMN.sub("", s)).strip().lower()
    return re.sub(r" ([,.;:)])", r"\1", s)  # links in the captured text leave a space before punctuation


def citate(text):
    """[(start, end, content)] of the outermost quotes, in any style, and the number of quotes opened and never closed."""
    deschise, gata = [], []
    for m in SEMN.finditer(text):
        c, ant, urm = m.group(), text[:m.start()][-1:] or " ", text[m.end():m.end() + 1] or " "
        pare_deschis = (urm.isalnum() or urm in "([…-*_„“«§") and not (ant.isalnum() or ant in ".;!?…)]")
        slab = c in ('"', "″", "''")  # the same mark opens and closes; alone it may be an inch sign
        if c in ("„", "‟", "❝", ",,"):
            deschide = True
        elif c in "«‹":
            deschide = not (deschise and deschise[-1][2] in "»›" and not pare_deschis)
        elif c == "“" or slab:
            deschide = pare_deschis if deschise else c == "“" or not (ant.isalnum() or ant == "_")
        else:
            deschide = not deschise and pare_deschis
        if deschide:
            deschise.append((m.start(), m.end(), c, slab))
        elif deschise:
            a, b, *_ = deschise.pop()
            gata.append((a, m.end(), text[b:m.start()]))
    slabe = [x for x in deschise if x[3]]
    gata += [(x[0], y[1], text[x[1]:y[0]]) for x, y in zip(slabe[::2], slabe[1::2])]
    gata += [(m.start(), m.end(), m.group(1)) for m in
             re.finditer(r"(?<![\w’'])[‘‚'](?=\w)([^'’‘\n]{12,}?)['’](?![\w'’])", text)]
    rez = []
    for x in sorted(gata, key=lambda x: (x[0], -x[1])):
        if not rez or x[0] >= rez[-1][1]:
            rez.append(x)
    return rez, len(deschise) - len(slabe)


def _pozitii(parte, corp):
    """Literal hits that do not start or end inside a word or a number: „5 de zile” is not in „45 de zile”."""
    j = corp.find(parte)
    while j >= 0:
        k = j + len(parte)
        rau = parte[0].isdigit() and re.search(r"\d[.,]?$", corp[max(0, j - 2):j]) or \
            parte[0].isalpha() and corp[max(0, j - 1):j].isalpha() or \
            parte[-1].isdigit() and re.match(r"[.,]?\d|\^", corp[k:k + 2]) or \
            parte[-1].isalpha() and corp[k:k + 1].isalpha()
        if not rau:
            yield j, k
        j = corp.find(parte, j + 1)


def in_ordine(parti, corp):
    """All the fragments, in order; a short one must stand near the fragments beside it."""
    capete = None  # ends of the previous fragment that can be reached, ascending
    for i, p in enumerate(parti):
        noi = []
        for a, b in _pozitii(p, corp):
            k = bisect_right(capete, a) if capete is not None else 0
            aproape = min(len(p), len(parti[i - 1])) < SCURT
            if capete is None or k and (not aproape or a - capete[k - 1] <= APROAPE):
                noi.append(b)
        if not noi:
            return False
        capete = noi
    return True


def apare(citat, corp, bucati=None):
    """The quote is literally in corp (normalized). With […]: every fragment, in order, inside one of bucati() (one article)."""
    parti = [norm(x) for x in OMIS.split(citat)]
    parti = [p for p in parti if re.search(r"\w", p)]
    if not parti:
        return False
    if not OMIS.search(citat):
        return in_ordine(parti, corp)
    if max(map(len, parti)) < SCURT:  # nothing long enough to hold the short pieces in place
        return False
    return all(p in corp for p in parti) and any(in_ordine(parti, b) for b in (bucati() if bucati else [corp]))
