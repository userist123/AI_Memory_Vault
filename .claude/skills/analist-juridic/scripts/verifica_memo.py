"""Validator determinist pentru un Legal Memo (șablon: _SABLON_memo.md) și, cu --chat, pentru un răspuns scurt.

Memo:
 1. Registrul de citări (rânduri C1, C2…): fișier local existent; coloana „Articol” se rezolvă la UN articol din copie
    (cifre arabe sau romane; pentru apariții multiple scrie „74 (apariția 2)”) sau, la hotărâri, la un punct („pct. 25”,
    „par. 25”). „268 alin. (1)” înseamnă că citatul trebuie găsit chiar în alineatul (1).
 2. Citatele „…” și "…" (≥12 caractere, și pe mai multe rânduri): trimiterile [Cn] de pe rândurile citatului sunt
    obligatorii; citatul apare literal în textul din registru; fragmentele separate de […] apar în ordine.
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
sănătoasă; linkurile din „Temei” sunt ale capturilor; orice articol numit apare și în „Temei” sau „Neverificat”.
Un text-model pentru om se scrie cursiv, *…*, pe un rând: ghilimelele din el nu se verifică (în afară de „Temei”).
Nu verifică dacă interpretarea e bună, doar că trimiterile și citatele sunt reale.
Ieșire: lista defectelor; exit 1 dacă există defecte, 2 = argumente greșite sau dosar fără capturi.
Utilizare: python -I -X utf8 verifica_memo.py memo.md [--baza <dosar pentru căi relative>]
           python -I -X utf8 verifica_memo.py raspuns.md --chat --surse <dosar>
"""
import argparse, hashlib, json, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
from articol import alineat, alineate, aparitii, articole_numite, extrage, paragrafe  # noqa: E402

ROMAN = r"(?-i:[IVXLCDM]+\b)(?:\^\d+)?"
NR = rf"(?:\d+(?:\.\d+)?(?:\^\d+)?|{ROMAN})"
NR_ART = re.compile(rf"\b(?:art\.?|articolul)\s*({NR})", re.I)
NR_PUNCT = re.compile(r"\b(?:pct\.|punctul|par\.|paragraful)\s*(\d+)", re.I)
SARITE = ("registr", "fapte", "piste", "jurnal")
FARA_PISTE = ("răspuns", "raspuns", "concluz")
CONTRAR, PROCEDURA, PROBE = "cel mai puternic argument contrar", "procedură și termene", "probe și costuri"
LUNI = "ianuarie|februarie|martie|aprilie|mai|iunie|iulie|august|septembrie|octombrie|noiembrie|decembrie"
DATA = re.compile(rf"\b\d{{4}}-\d\d-\d\d\b|\b\d{{1,2}}[./]\d{{1,2}}[./]\d{{2,4}}\b|\b\d{{1,2}}\s+(?:{LUNI})\b", re.I)
NORMA = re.compile(
    rf"\b(?:art\.|articol(?:ul|ele|elor)?)\s*(?:\d|{ROMAN})|\balin\.\s*\(\d|\blit\.\s*\w{{1,3}}\)|\b(?:pct|par)\.\s*\d"
    r"|\bdecizi(?:a|ei|e|ile)\b[^.\n]{0,30}?\bnr\.\s*\d|\b(?:RIL|HP)\s+(?:nr\.\s*)?\d"
    r"|\b\d+(?:[.,]\d+)*\s*(?:%|la\s+sută\b)"
    r"|\b\d+(?:[.,]\d+)*\s*(?:de\s+)?(?:lei|euro|EUR|zile|luni|ani|ore)\b", re.I)
SEP = (r"(?<!art\.)(?<!Art\.)(?<!alin\.)(?<!nr\.)(?<!pct\.)(?<!par\.)(?<!lit\.)(?<=[.;!?])\s+(?=[A-ZĂÂÎȘȚ„\"(\[])")
GRADE = {"A", "B", "C", "D"}
ETICHETE = ("Răspuns:", "Fă acum:", "Până când și unde:", "Ce urmează:", "Temei:", "Ce poate schimba răspunsul:", "Neverificat:")
RANDURI_CHAT, CUVINTE_CHAT = 18, 550
# *text* on one line; not **bold**, not a list bullet
CURSIV = re.compile(r"(?<![*\w\\])\*(?![*\s])(?:[^*\n]|\*\*[^*\n]+\*\*)+?(?<![\s*])\*(?![*\w])")


def norm(s):
    s = re.sub(r"\s+", " ", s.replace("’", "'").replace("\xa0", " ")).strip().lower()
    return re.sub(r" ([,.;:)])", r"\1", s)  # links in the captured text leave a space before punctuation


def apare(citat, corp):
    """The quote is literally in corp (both normalized); fragments around […] must come in order."""
    poz = 0
    for parte in (norm(x) for x in re.split(r"\[…\]|\[\.\.\.\]|\(…\)|\(\.\.\.\)|…", citat) if len(x.strip()) >= 8):
        j = corp.find(parte, poz)
        if j < 0:
            return False
        poz = j + len(parte)
    return poz > 0


def fara_cedila(s):
    return s.translate(str.maketrans("şţŞŢ", "șțȘȚ"))


def text_din_registru(t, col, nume):
    """Text of the article, paragraph or judgment point named in the register column -> (text, defect)."""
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
    for mq in re.finditer(r"„([^”]{12,})”|\"([^\"\n]{12,}(?:\n[^\"\n]*)?)\"", text):
        l0, l1 = (text.count("\n", 0, x) + 1 for x in (mq.start(), mq.end() - 1))
        if not verificat(l0):
            continue
        citat = mq.group(1) or mq.group(2)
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


def citeste_sursele(dosar, defecte):
    """[(url, normalized text)] of the healthy captures whose text still has the hash from the manifest."""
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
            surse.append((m["url"], norm(corp.decode("utf-8"))))
        except (OSError, ValueError, KeyError, TypeError) as e:
            defecte.append(f"{f.name}: captură nefolosibilă: {e}")
    return surse


def cate_cuvinte(text):
    vizibil = re.sub(r"\[([^\]\n]*)\]\([^)\n]*\)", r"\1", text)
    return sum(re.search(r"[^\W_]", c) is not None for c in vizibil.split())


def verifica_chat(text, dosar):
    defecte, text = [], fara_cedila(text)
    surse = citeste_sursele(dosar, defecte)
    linii = [l for l in text.split("\n") if l.strip()]
    if len(linii) > RANDURI_CHAT:
        defecte.append(f"{len(linii)} rânduri; cel mult {RANDURI_CHAT}")

    n = cate_cuvinte(text)
    if n > CUVINTE_CHAT:
        defecte.append(f"{n} {'de ' if n % 100 == 0 or n % 100 >= 20 else ''}cuvinte; cel mult {CUVINTE_CHAT} de cuvinte")

    camp, curent, model, poz = {e: [] for e in ETICHETE}, None, [], 0
    for l in text.split("\n"):
        curat = re.sub(r"^[\s>#*_-]+", "", l).replace("*", "").replace("__", "")
        for e in ETICHETE:  # a note in brackets may stand before the colon: „Temei (forma de azi):”
            m = re.match(rf"{re.escape(e[:-1])}\s*(?:\((?:[^()]|\([^()]*\))*\)\s*)?:", curat, re.I)
            if m:
                camp[e].append("")
                curent, curat = e, curat[m.end():]
                break
        if curent:
            camp[curent][-1] += curat + "\n"
        if curent != "Temei:":  # there a quote is always from the law
            model += [(poz + m.start(), poz + m.end()) for m in CURSIV.finditer(l)]
        poz += len(l) + 1
    for e, v in camp.items():
        if len(v) != 1:
            defecte.append(f"eticheta „{e}” apare de {len(v)} ori (trebuie o dată)")
        elif not re.search(r"[^\W_]", re.sub(r"\[[^\]]*\]", "", v[0])):
            defecte.append(f"eticheta „{e}” nu are text")
    temei, neverificat = "\n".join(camp["Temei:"]), "\n".join(camp["Neverificat:"])

    if text.count("„") > len(re.findall(r"„[^„”\"]*[”\"]", text)):
        defecte.append("ghilimele deschise cu „ și neînchise cu ”: citatul nu poate fi verificat")
    for mq in re.finditer(r"„([^”\"]{12,})[”\"]|(?<!\w)\"([^\"„”]{12,})\"", text):
        citat = mq.group(1) or mq.group(2)
        if any(a <= mq.start() and mq.end() <= b for a, b in model):
            continue
        if not any(apare(citat, fara_cedila(corp)) for _, corp in surse):
            defecte.append(f"citatul nu apare literal în nicio captură: „{norm(citat)[:80]}” (ghilimelele „…” sunt doar pentru "
                           "citate din lege; un text-model se scrie cursiv, *așa*)")
    urluri = {u for u, _ in surse}
    for u in re.findall(r"https?://[^\s<>\"„”\])]+", temei):
        if u.rstrip(".,;:") not in urluri:
            defecte.append(f"link din Temei fără captură în dosarul de surse: {u}")

    def scris(k):
        return k if isinstance(k, str) else str(k[0]) + (f"^{k[1]}" if k[1] else "")
    if not camp["Temei:"] or not camp["Neverificat:"]:  # the missing label is the defect; every article would follow from it
        return defecte, f"Capturi folosite: {len(surse)}"
    sustinute = articole_numite(temei) + articole_numite(neverificat)
    for a, b in dict.fromkeys(articole_numite(text)):
        if not any(type(x) is type(a) and x <= a and b <= y for x, y in sustinute):
            defecte.append(f"art. {scris(a)}{'-' + scris(b) if a != b else ''} nu apare în „Temei” sau „Neverificat”")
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
    memo = Path(a.memo)
    text = memo.read_text(encoding="utf-8")
    if a.chat:
        if not any(Path(a.surse).glob("*.manifest.json")):
            ap.error(f"nu există nicio captură (.manifest.json) în {a.surse}")
        defecte, rezumat = verifica_chat(text, Path(a.surse))
    else:
        defecte, rezumat = verifica_memo(text, Path(a.baza) if a.baza else memo.parent)
    print(rezumat)
    print("\n".join(defecte) if defecte else "OK: niciun defect găsit")
    sys.exit(1 if defecte else 0)


if __name__ == "__main__":
    main()
