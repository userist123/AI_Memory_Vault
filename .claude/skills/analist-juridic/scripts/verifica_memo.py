"""Validator determinist pentru un Legal Memo (șablon: _SABLON_memo.md) și, cu --chat, pentru un răspuns scurt.

Memo:
 1. Registrul de citări (rânduri C1, C2…): fișier local existent; coloana „Articol” se rezolvă la UN articol din copie
    (cifre arabe sau romane; pentru apariții multiple scrie „74 (apariția 2)”) sau, la hotărâri, la un punct („pct. 25”,
    „par. 25”). „268 alin. (1)” înseamnă că citatul trebuie găsit chiar în alineatul (1).
 2. Citatele de ≥12 caractere, cu orice ghilimele („…”, “…”, «…», "…", și pe mai multe rânduri): trimiterile [Cn] de pe rândurile citatului sunt
    obligatorii; citatul apare literal în textul din registru; toate fragmentele separate de […] apar în ordine, iar unul sub
    8 caractere trebuie să fie aproape de vecinii lui (dacă toate sunt atât de scurte, citatul nu se poate verifica: defect).
 3. În secțiunile analizate (toate, în afară de Registru, Fapte, Piste neverificate, Jurnal): orice frază cu normă
    (art., alin., lit., pct., decizie … nr., RIL/HP nr., termen, cuantum sau procent) are o trimitere [Cn].
    O normă susținută doar de [Pn] e defect: pistele stau numai în secțiunea lor.
 4. Răspuns scurt și Concluzii: fără [Pn]; fiecare concluzie și fiecare frază cu grad A sau B are [Cn].
 5. Orice grad de certitudine (coloana „Grad” sau „(grad X)”) este A, B, C sau D.
 6. Secțiunile „Cel mai puternic argument contrar”, „Procedură și termene”, „Probe și costuri” există și nu sunt goale;
    argumentul contrar numește fiecare concluzie A/B prin număr („#1”); orice dată din „Procedură și termene” are [Cn]
    sau [T] (calculată cu termen.py).
Răspuns scurt (--chat --surse <dosar cu .txt + .manifest.json>): cel mult 18 rânduri și 550 de cuvinte (un link = textul lui
vizibil); etichetele „Răspuns:”, „Fă acum:”, „Până când și unde:”, „Ce urmează:”, „Temei:”, „Ce poate schimba răspunsul:”, „Neverificat:”
o singură dată și cu text (merge și „Temei (forma de azi):”); citatele de ≥12 caractere apar literal într-o captură
sănătoasă, iar cele cu […] într-un singur articol; „Temei” are cel puțin un link și toate sunt ale capturilor; orice articol
numit apare și în „Temei” sau „Neverificat”, la același act dacă actul e scris lângă articol („art. 268 Codul penal”).
O captură făcută cu legis.py text are forma publicată inițial, care poate fi abrogată: e defect dacă răspunsul nu scrie lângă
act „forma publicată inițial”.
Un text-model pentru om se scrie cursiv, *…*, pe un rând: ghilimelele din el nu se verifică (în afară de „Temei”); dacă are
≥25 de caractere și nu e în nicio captură, se anunță cu ATENȚIE, fără să fie defect.
Nu verifică dacă interpretarea e bună, doar că trimiterile și citatele sunt reale.
Ieșire: lista defectelor; exit 1 dacă există defecte, 2 = argumente greșite sau dosar fără capturi.
Utilizare: python -I -X utf8 verifica_memo.py memo.md [--baza <dosar pentru căi relative>]
           python -I -X utf8 verifica_memo.py raspuns.md --chat --surse <dosar>
"""
import argparse, functools, hashlib, json, re, sys
from pathlib import Path
from typing import Callable, NamedTuple

sys.path.insert(0, str(Path(__file__).parent))
from acte import acte, acte_alaturate, actul_capturii, articole_cu_act, bucati_de_fraza  # noqa: E402
from articol import (FARA, alineat, alineate, aparitii, articole_numite, bucati, exponenti, extrage, fara_marcaj,  # noqa: E402
                     paragrafe)
from citate import apare, citate, norm  # noqa: E402

ROMAN = r"(?-i:[IVXLCDM]+\b)(?:\^\d+)?"
NR = rf"(?:\d+(?:\.\d+)?(?:\^\d+)?|{ROMAN})"
ART = r"\b(?:art\.?|articol(?:ul|ele|elor)?)[\s*_]*(?:nr\b\.?[\s*_]*)?"
NR_ART = re.compile(rf"{ART}({NR})", re.I)
NR_PUNCT = re.compile(r"\b(?:pct\.|punctul|par\.|paragraful)\s*(\d+)", re.I)
SARITE = ("registr", "fapte", "piste", "jurnal")
FARA_PISTE = ("răspuns", "raspuns", "concluz")
CONTRAR, PROCEDURA, PROBE = "cel mai puternic argument contrar", "procedură și termene", "probe și costuri"
LUNI = "ianuarie|februarie|martie|aprilie|mai|iunie|iulie|august|septembrie|octombrie|noiembrie|decembrie"
DATA = re.compile(rf"\b\d{{4}}-\d\d-\d\d\b|\b\d{{1,2}}[./]\d{{1,2}}[./]\d{{2,4}}\b|\b\d{{1,2}}\s+(?:{LUNI})\b", re.I)
NORMA = re.compile(
    rf"{ART}(?:\d|{ROMAN})|\balin\.\s*\(\d|\blit\.\s*\w{{1,3}}\)|\b(?:pct|par)\.\s*\d"
    r"|\bdecizi(?:a|ei|e|ile)\b[^.\n]{0,30}?\bnr\.\s*\d|\b(?:RIL|HP)\s+(?:nr\.\s*)?\d"
    r"|\b\d+(?:[.,]\d+)*\s*(?:%|la\s+sută\b)"
    r"|\b\d+(?:[.,]\d+)*\s*(?:de\s+)?(?:lei|euro|EUR|zile|luni|ani|ore)\b", re.I)
SEP = (r"(?<!art\.)(?<!Art\.)(?<!alin\.)(?<!nr\.)(?<!pct\.)(?<!par\.)(?<!lit\.)(?<=[.;!?])\s+(?=[A-ZĂÂÎȘȚ„\"(\[])")
GRADE = {"A", "B", "C", "D"}
ETICHETE = ("Răspuns:", "Fă acum:", "Până când și unde:", "Ce urmează:", "Temei:", "Ce poate schimba răspunsul:", "Neverificat:")
RANDURI_CHAT, CUVINTE_CHAT = 18, 550
SEMNE_CHAT = 20_000  # longer than any short answer with its links; the checks below are slow on hostile text
# *text* on one line; not **bold**, not a list bullet
CURSIV_LUNG = 25
INITIAL = re.compile(r"\bpublicat\w*\s+initial", re.I)
CURSIV = re.compile(r"(?<![*\w\\])\*(?![*\s])(?:[^*\n]|\*\*[^*\n]+\*\*)+?(?<![\s*])\*(?![*\w])")


def fara_cedila(s):
    return s.translate(str.maketrans("şţŞŢ", "șțȘȚ"))


def text_din_registru(t, col, nume):
    """Text of the article, paragraph or judgment point named in the register column -> (text, defect)."""
    col = exponenti(col)
    m = NR_ART.search(col)
    p = None if m else NR_PUNCT.search(col)
    if not m and not p:
        m = re.match(rf"\s*({NR})", col)
    if not m and not p:
        return None, f"coloana „Articol” nu conține un număr de articol: {col!r}"
    if m:
        ce, gasite = f"art. {m.group(1)}", [extrage(t, x) for x in aparitii(t, m.group(1))]
    else:
        ce, gasite = f"pct. {p.group(1)}", paragrafe(t, p.group(1))
    k = re.search(r"apari[țţt]ia\s*(\d+)", col, re.I)
    if k and 1 <= int(k.group(1)) <= len(gasite):
        gasite = [gasite[int(k.group(1)) - 1]]
    if len(gasite) != 1:
        return None, (f"{ce} are {len(gasite)} apariții în {nume}" +
                      (" (precizează „(apariția k)” în coloana Articol)" if gasite else " (negăsit)"))
    corp = gasite[0]
    al = re.search(r"\balin\.\s*((?:\(\d+(?:\^\d+)?\)(?:\s*(?:,|-|–|și|şi)\s*(?=\())?)+)", col, re.I)
    if not m or not al:
        return corp, None
    bucati, ordine = [], [n for n, _, _ in alineate(corp)]
    for a, b in re.findall(r"\((\d+(?:\^\d+)?)\)(?:\s*[-–]\s*\((\d+(?:\^\d+)?)\))?", al.group(1)):
        if any(ordine.count(x) != 1 for x in (a, b or a)):
            return None, f"{ce} alin. ({a}){f'-({b})' if b else ''} nu se găsește exact o dată în {nume}"
        for n in ordine[ordine.index(a):ordine.index(b or a) + 1]:
            bucati += alineat(corp, n)
    return "\n".join(bucati), None


def citeste_registrul(linii, baza, defecte):
    registru = {}
    for linie in linii:
        cel = [c.strip() for c in linie.strip().strip("|").split("|")]
        if len(cel) < 4 or not re.fullmatch(r"C\d+", cel[0]):
            continue
        cid = cel[0]
        cale = next((c.strip("` ") for c in cel if re.search(r"\.(txt|html)\b", c)), None)
        if not cale:
            defecte.append(f"{cid}: fără fișier local .txt în registru")
            continue
        p = Path(cale) if Path(cale).is_absolute() else baza / cale
        if not p.exists():
            defecte.append(f"{cid}: fișierul nu există: {p}")
            continue
        corp, defect = text_din_registru(p.read_text(encoding="utf-8", errors="replace"), cel[2], p.name)
        if defect:
            defecte.append(f"{cid}: {defect}")
        else:
            registru[cid] = norm(corp)
    return registru


def are_continut(linii):
    """True if some line has real text: not a heading, a table header, a dash or a „[…]” placeholder."""
    for l, urm in zip(linii, linii[1:] + [""]):
        antet = l.strip().startswith("|") and "-" in urm and re.fullmatch(r"[\s|:-]+", urm)
        if not antet and not l.startswith("#") and re.search(r"[^\W_]", re.sub(r"\[(?!(?:[CP]\d+|T)\])[^\]]*\]", "", l)):
            return True
    return False


def verifica_memo(text, baza):
    linii, defecte = text.split("\n"), []
    registru = citeste_registrul(linii, baza, defecte)

    # sect = last heading; cale = with the parent headings, so a sub-heading stays inside its required section
    sect, cale, titluri = [""], [""], []
    for l in linii:
        m = re.match(r"#+", l)
        if m:
            titluri = [x for x in titluri if x[0] < len(m.group(0))] + [(len(m.group(0)), l.lower())]
        sect.append(titluri[-1][1] if titluri else "")
        cale.append(fara_cedila(" ".join(x[1] for x in titluri)))

    def verificat(i):
        return not any(k in sect[i] for k in SARITE) and not linii[i - 1].startswith("#")

    # 2. citate (pe textul întreg, ca să prindă citatele pe mai multe rânduri și cu puncte în interior)
    for start, sfarsit, citat in citate(text)[0]:
        l0, l1 = (text.count("\n", 0, x) + 1 for x in (start, sfarsit - 1))
        if len(citat) < 12 or not verificat(l0):
            continue
        refs = re.findall(r"\[(C\d+)\]", "\n".join(linii[l0 - 1:l1]))
        if not refs:
            defecte.append(f"r.{l0}: citat fără [Cn]: „{norm(citat)[:60]}…”")
        elif not any(apare(citat, registru.get(r, "")) for r in refs):
            defecte.append(f"r.{l0}: citatul nu se regăsește literal (în ordine) în textul (articol/alineat/punct) din "
                           f"{refs}: „{norm(citat)[:60]}…”")

    # 3-5. norme fără [Cn], piste, grade, date
    concluzii_ab, col_grad = [], None
    for i, l in enumerate(linii, 1):
        s = l.strip()
        cel = [c.strip() for c in s.strip("|").split("|")] if s.startswith("|") else None
        if cel is None:
            col_grad = None
        elif "grad" in [c.lower() for c in cel]:
            col_grad = [c.lower() for c in cel].index("grad")
        elif col_grad is not None and not re.fullmatch(r"[\s|:-]+", s) and col_grad < len(cel):
            grad = cel[col_grad]
            if grad not in GRADE:
                defecte.append(f"r.{i}: grad invalid {grad!r} (permise: A, B, C, D)")
            elif grad in "AB" and "concluz" in cale[i]:
                nr = re.match(r"#?(\d+)\b", cel[0])
                concluzii_ab.append((i, nr.group(1) if nr else None))
                if not re.search(r"\[C\d+\]", l):
                    defecte.append(f"r.{i}: concluzie de grad {grad} fără temei [Cn]: {norm(l)[:80]}")
        for mg in re.finditer(r"\(grad(?:ul)?\s+([^\s)]+)\)", l, re.I):
            if mg.group(1) not in GRADE:
                defecte.append(f"r.{i}: grad invalid {mg.group(1)!r} (permise: A, B, C, D)")
        if not verificat(i) or not s or re.fullmatch(r"[\s|:-]+", l):
            continue
        for r in re.findall(r"\[(C\d+)\]", l):
            if r not in registru and not any(d.startswith(f"{r}:") for d in defecte):
                defecte.append(f"r.{i}: {r} nu există în registrul de citări (sau a fost respins mai sus)")
        if "concluz" in sect[i] and re.match(r"^\|\s*\d", s) and not re.search(r"\[C\d+\]", l):
            defecte.append(f"r.{i}: rând de concluzie fără temei [Cn]: {norm(l)[:80]}")
        for fraza in re.split(SEP, l):
            are_c, are_p = re.search(r"\[C\d+\]", fraza), re.search(r"\[P\d+\]", fraza)
            if NORMA.search(fraza) and not are_c:
                motiv = "normă susținută doar de o pistă neverificată" if are_p else \
                    "normă/termen/cuantum fără trimitere [Cn]"
                defecte.append(f"r.{i}: {motiv}: {norm(fraza)[:90]}")
            elif are_p and any(k in sect[i] for k in FARA_PISTE):
                defecte.append(f"r.{i}: concluzie sprijinită pe o pistă neverificată: {norm(fraza)[:90]}")
            if re.search(r"\(grad(?:ul)?\s+[AB]\)", fraza, re.I) and not are_c:
                defecte.append(f"r.{i}: frază cu grad A sau B fără [Cn]: {norm(fraza)[:90]}")
            if PROCEDURA in cale[i] and DATA.search(fraza) and not are_c and "[T]" not in fraza:
                defecte.append(f"r.{i}: dată fără [Cn] sau [T] (calculată cu termen.py): {norm(fraza)[:90]}")

    # 6. secțiuni obligatorii și argumentul contrar
    corp_sect = {t: [l for i, l in enumerate(linii, 1) if t in cale[i]] for t in (CONTRAR, PROCEDURA, PROBE)}
    for t, corp in corp_sect.items():
        if not are_continut(corp):
            defecte.append(f"secțiunea „{t[0].upper() + t[1:]}” lipsește sau e goală")
    for i, nr in concluzii_ab:
        if nr is None:
            defecte.append(f"r.{i}: concluzie de grad A sau B fără număr în prima coloană")
        elif not re.search(rf"#{nr}\b", "\n".join(corp_sect[CONTRAR])):
            defecte.append(f"r.{i}: argumentul contrar nu numește concluzia #{nr}")
    return defecte, f"Citări valide în registru: {len(registru)}"


class Sursa(NamedTuple):
    url: str
    corp: str         # normalized text
    bucati: Callable  # () -> the same text cut at every article, normalized
    act: str | None   # key from acte.py
    initial: bool     # the originally published text (legis.py text), not the form in force


def citeste_sursele(dosar, defecte):
    """[Sursa] of the healthy captures whose text still has the hash from the manifest."""
    surse = []
    for f in sorted(dosar.glob("*.manifest.json")):
        try:
            m = json.loads(f.read_text(encoding="utf-8"))
            if m["test_sanatate"] != "OK":
                continue
            if Path(m["fisier_txt"]).name != m["fisier_txt"]:
                raise ValueError("fisier_txt nu e un simplu nume de fișier")
            corp = (dosar / m["fisier_txt"]).read_bytes()
            if hashlib.sha256(corp).hexdigest() != m["sha256_txt"]:
                raise ValueError("SHA-256 diferit: textul a fost schimbat după captură")
            t = fara_cedila(corp.decode("utf-8"))
            surse.append(Sursa(m["url"], norm(t), functools.cache(lambda t=t: [norm(x) for x in bucati(t)]),
                               actul_capturii((m.get("titlu") or "").translate(FARA), m["url"]),
                               bool(m.get("sursa_text")) or "publicată inițial" in m.get("clasa_sursei", "")))
        except (OSError, ValueError, KeyError, TypeError) as e:
            defecte.append(f"{f.name}: captură nefolosibilă: {e}")
    return surse


def cate_cuvinte(text):
    vizibil = re.sub(r"\[([^\]\n]*)\]\([^)\n]*\)", r"\1", text)
    return sum(re.search(r"[^\W_]", c) is not None for c in vizibil.split())


def acte_neanuntate(t, surse, spans, linkuri, folosite):
    """URLs of the captures with the originally published text, used in the answer without saying so next to that act.

    folosite: [(position, [captures])] of the quotes and links that rest only on such captures.
    """
    chei = {s.url: s.act for s in surse}
    numite = [(a, b, k, None) for a, b, k in acte(t)] + [(p, p, chei.get(u), u) for p, u in linkuri.items()]
    fraze = bucati_de_fraza(t, 0, len(t), spans)
    anuntate, locuri = set(), []
    for m in INITIAL.finditer(t):
        a, b = next((x for x in fraze if x[0] <= m.start() < x[1]))
        if not any(a <= x[0] < b for x in numite):
            locuri.append((a, b))  # a sentence that names no act: the words are about the quote in it
        rand = (t.rfind("\n", 0, a + 1) + 1, (t.find("\n", m.end()) + 1 or len(t) + 1) - 1)

        def cel_mai_aproape(lista):
            return min(lista, key=lambda x: max(x[0] - m.end(), m.start() - x[1]), default=None)
        for c, d in ((a, b), rand):
            aici = [x for x in numite if c <= x[0] < d]
            nume, link = cel_mai_aproape([x for x in aici if not x[3]]), cel_mai_aproape([x for x in aici if x[3]])
            if nume and link and link[2] and nume[2] != link[2]:
                link = None  # the words stand by the name of another act
            anuntate |= {x for x in (nume and nume[2], link and link[2], link and link[3]) if x}
            if aici:
                break
    rele = []
    for poz, capturi in folosite:
        if not any(a <= poz < b for a, b in locuri) and not any(s.url in anuntate or s.act in anuntate for s in capturi):
            rele += [s.url for s in capturi[:1]]
    return list(dict.fromkeys(rele))


def verifica_chat(text, dosar, avertismente=None):
    """-> (defects, summary). Notes that are not defects are added to the list avertismente."""
    if len(text) > SEMNE_CHAT:
        return [f"text prea lung: {len(text)} de semne, cel mult {SEMNE_CHAT}; nu a fost verificat"], "Capturi folosite: 0"
    defecte, text = [], fara_cedila(text)
    surse = citeste_sursele(dosar, defecte)
    if not surse:
        defecte.append("nicio captură sănătoasă în dosarul de surse: niciun citat și niciun link nu poate fi verificat")
    linii = [l for l in text.split("\n") if l.strip()]
    if len(linii) > RANDURI_CHAT:
        defecte.append(f"{len(linii)} rânduri; cel mult {RANDURI_CHAT}")

    n = cate_cuvinte(text)
    if n > CUVINTE_CHAT:
        defecte.append(f"{n} {'de ' if n % 100 == 0 or n % 100 >= 20 else ''}cuvinte; cel mult {CUVINTE_CHAT} de cuvinte")

    # zone = [label, start, end] in the text; the note in brackets is not part of it
    zone, model, cursive, poz = [], [], [], 0
    for l in text.split("\n"):
        curat = re.sub(r"[*]|__", lambda m: " " * len(m.group()), l)
        for e in ETICHETE:  # a note in brackets may stand before the colon: „Temei (forma de azi):”
            eticheta = e[:-1].replace(" ", r"\s+")
            m = re.match(rf"[\s>#_-]*{eticheta}\s*(?:\((?:[^()]|\([^()]*\))*\)\s*)?:", curat, re.I)
            if m:
                zone.append([e, poz + m.end(), 0])
                break
        if zone:
            zone[-1][2] = poz + len(l)
        spans = [(poz + m.start(), poz + m.end()) for m in CURSIV.finditer(l)]
        cursive += spans
        if not zone or zone[-1][0] != "Temei:":  # there a quote is always from the law
            model += spans
        poz += len(l) + 1
    camp = {e: [(a, b) for x, a, b in zone if x == e] for e in ETICHETE}
    for e, v in camp.items():
        if len(v) != 1:
            defecte.append(f"eticheta „{e}” apare de {len(v)} ori (trebuie o dată)")
        elif not re.search(r"[^\W_]", re.sub(r"\[[^\]]*\]", "", text[slice(*v[0])])):
            defecte.append(f"eticheta „{e}” nu are text")

    ghilimele, neinchise = citate(text)
    spans = [(a, b) for a, b, _ in ghilimele]
    if neinchise:
        defecte.append("ghilimele deschise și neînchise: citatul nu poate fi verificat")
    folosite = []
    for a, b, citat in ghilimele:
        if len(citat) < 12 or any(x <= a and b <= y for x, y in model):
            continue
        gasit = [s for s in surse if apare(citat, s.corp, s.bucati)]
        if not gasit:
            defecte.append(f"citatul nu apare literal în nicio captură: „{norm(citat)[:80]}” (ghilimelele „…” sunt doar pentru "
                           "citate din lege; un text-model se scrie cursiv, *așa*)")
        elif all(s.initial for s in gasit):
            folosite.append((a, gasit))
    for a, b in cursive:
        t = text[a:b].strip("*")
        if avertismente is not None and len(t) >= CURSIV_LUNG and not any(apare(t, s.corp, s.bucati) for s in surse):
            avertismente.append(f"text cursiv care nu e în nicio captură: „{norm(t)[:80]}”; e bine doar dacă e un model de scris "
                                "de om, nu cuvintele legii")

    t, linkuri = fara_marcaj(text)
    urluri = {s.url for s in surse}
    in_temei = {p: u for p, u in linkuri.items() if any(a <= p < b for a, b in camp["Temei:"])}
    for u in dict.fromkeys(in_temei.values()):
        if u not in urluri:
            defecte.append(f"link din Temei fără captură în dosarul de surse: {u}")
    if camp["Temei:"] and not in_temei:
        defecte.append("„Temei” nu are niciun link https către o captură")
    for p, u in in_temei.items():
        capturi = [s for s in surse if s.url == u]
        if capturi and all(s.initial for s in capturi):
            folosite.append((p, capturi))
    for u in acte_neanuntate(t, surse, spans, linkuri, folosite):
        defecte.append(f"{u}: captura are textul publicat inițial, care poate fi modificat sau abrogat; citează din forma "
                       "consolidată sau scrie lângă act „forma publicată inițial”")

    def scris(k):
        return k if isinstance(k, str) else str(k[0]) + (f"^{k[1]}" if k[1] else "")
    if not camp["Temei:"] or not camp["Neverificat:"]:  # the missing label is the defect; every article would follow from it
        return defecte, f"Capturi folosite: {len(surse)}"
    chei = {p: k for p, u in linkuri.items() if (k := next((s.act for s in surse if s.url == u and s.act), None))}
    baza = camp["Temei:"] + camp["Neverificat:"]
    sustinute = [x for a, b in baza for x in articole_cu_act(t, a, b, spans, chei)]

    def acopera(a, b, act=None):
        return any(type(x) is type(a) and x <= a and b <= y and act in (None, k) for (x, y), k in sustinute)

    def nume(a, b):
        return f"art. {scris(a)}{'-' + scris(b) if a != b else ''}"
    for a, b in dict.fromkeys(articole_numite(text)):
        if not acopera(a, b):
            defecte.append(f"{nume(a, b)} nu apare în „Temei” sau „Neverificat”")
    alt = [(x, k, act) for p, lista, k, act in acte_alaturate(t) if not any(a <= p < b for a, b in baza) for x in lista]
    for (a, b), k, act in dict.fromkeys(alt):
        if acopera(a, b) and not acopera(a, b, k):
            defecte.append(f"{nume(a, b)} din „{' '.join(act.split()).rstrip('.')}”: „Temei” are acest număr doar la alt act sau "
                           "fără numele actului; adaugă acolo articolul din actul numit aici")
    return defecte, f"Capturi folosite: {len(surse)}"


def main(argv=None):
    for s in (sys.stdout, sys.stderr):
        if hasattr(s, "reconfigure"):
            s.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser()
    ap.add_argument("memo")
    ap.add_argument("--baza", default=None)
    ap.add_argument("--chat", action="store_true", help="validează un răspuns scurt, nu un memo")
    ap.add_argument("--surse", help="cu --chat: dosarul cu capturile (.txt + .manifest.json)")
    a = ap.parse_args(argv)
    if a.chat != bool(a.surse):
        ap.error("--chat și --surse merg împreună")
    memo, avertismente = Path(a.memo), []
    text = memo.read_text(encoding="utf-8")
    if a.chat:
        if not any(Path(a.surse).glob("*.manifest.json")):
            ap.error(f"nu există nicio captură (.manifest.json) în {a.surse}")
        defecte, rezumat = verifica_chat(text, Path(a.surse), avertismente)
    else:
        defecte, rezumat = verifica_memo(text, Path(a.baza) if a.baza else memo.parent)
    print(rezumat)
    for x in avertismente:
        print(f"ATENȚIE (nu e defect): {x}")
    print("\n".join(defecte) if defecte else "OK: niciun defect găsit")
    sys.exit(1 if defecte else 0)


if __name__ == "__main__":
    main()
