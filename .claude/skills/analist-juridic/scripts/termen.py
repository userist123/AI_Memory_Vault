"""Calculează ultima zi a unui termen. NU decide ce termen se aplică: durata, regimul și temeiul le dai tu, din text.

Regimuri (textul regulilor: references/reguli_termene.json; o regulă cu „citat” null nu se folosește):
  procedural  C. proc. civ. art. 181-182: pe zile nu intră prima și ultima zi; ultima zi nelucrătoare se prelungește
  civil       C. civ. art. 2.551-2.554: la fel
  penal       C. proc. pen. art. 269: la fel pe zile, luni, ani (nu are regulă pe săptămâni; nu pentru măsuri preventive)
  ue          Regulamentul 1182/71 art. 3: ziua evenimentului nu se numără; ultima zi liberă se prelungește
Se numără zile CALENDARISTICE. Un termen în „zile lucrătoare” (de exemplu preavizul din Codul muncii) sau pe ore nu se
calculează aici.
--minim: preaviz minim în zile calendaristice (de exemplu 60 de zile, art. 1.825 C. civ.). Aici partea sigură e DUPĂ
sfârșit: se dă ultima zi a preavizului și prima zi lucrătoare de după ea, din care efectul e sigur.
--data-aproximativa: ziua de pornire e știută doar aproximativ; rezultatul spune cu ce condiție e sigură data.
Zile nelucrătoare: sâmbăta, duminica și sărbătorile legale (Codul muncii art. 139); ani acoperiți: 2024-2035.

Coduri de ieșire: 0 = calculat · 2 = lipsește un fapt, argument greșit, regulă neverificată sau an neacoperit.
Utilizare: python -I -X utf8 termen.py --de-la 2026-12-24 --durata 45z --regim procedural \\
             --temei "art. 268 alin. (1) lit. a) Codul muncii" --eveniment "comunicarea deciziei"
Durata: 45z = zile, 2s = săptămâni, 1l = luni, 3a = ani.
"""
import argparse, calendar, datetime as dt, json, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).parent))
from articol import numeste_articol  # noqa: E402

REGULI = Path(__file__).resolve().parent.parent / "references" / "reguli_termene.json"
REGIMURI = ("procedural", "penal", "civil", "ue")
ANI = range(2024, 2036)
ZILE = ("luni", "marți", "miercuri", "joi", "vineri", "sâmbătă", "duminică")
LUNI = ("ianuarie", "februarie", "martie", "aprilie", "mai", "iunie", "iulie", "august", "septembrie", "octombrie",
        "noiembrie", "decembrie")
LIPSURI = {
    "de_la": "--de-la: data de la care curge termenul (AAAA-LL-ZZ), de exemplu ziua comunicării dovedită cu plicul",
    "durata": "--durata: durata scrisă în lege (45z, 2s, 1l, 3a)",
    "regim": f"--regim: după ce regulă se numără ({', '.join(REGIMURI)}); regulile dau zile diferite",
    "temei": "--temei: articolul care prevede termenul; fără el nu se știe dacă durata și regimul sunt cele corecte",
    "eveniment": "--eveniment: faptul care pornește termenul (comunicare, publicare, luare la cunoștință)",
}
FORMA = {"de_la": "AAAA-LL-ZZ", "durata": "45z", "regim": "|".join(REGIMURI)}  # shown by --help
O_ZI = dt.timedelta(days=1)


def pasti(an):
    """Orthodox Easter Sunday: Julian computus (Meeus), + 13 days for the Gregorian calendar (valid 1900-2099)."""
    d = (19 * (an % 19) + 15) % 30
    e = (2 * (an % 4) + 4 * (an % 7) - d + 34) % 7
    luna, zi = divmod(d + e + 114, 31)
    return dt.date(an, luna, zi + 1) + dt.timedelta(days=13)


def sarbatori(an):
    fixe = {(1, 1): "Anul Nou", (1, 2): "Anul Nou", (1, 6): "Boboteaza", (1, 7): "Sf. Ioan", (1, 24): "Ziua Unirii",
            (5, 1): "1 Mai", (6, 1): "1 Iunie", (8, 15): "Adormirea Maicii Domnului", (11, 30): "Sf. Andrei",
            (12, 1): "Ziua Națională", (12, 25): "Crăciunul", (12, 26): "Crăciunul"}
    s = {dt.date(an, l, z): nume for (l, z), nume in fixe.items()}
    p = pasti(an)
    for zile, nume in ((-2, "Vinerea Mare"), (0, "Paștele"), (1, "Paștele"), (49, "Rusaliile"), (50, "Rusaliile")):
        s.setdefault(p + dt.timedelta(days=zile), nume)
    return s


def nelucratoare(zi):
    """Reason why the day is not a working day, or None."""
    return sarbatori(zi.year).get(zi) or (ZILE[zi.weekday()] if zi.weekday() >= 5 else None)


def plus_luni(zi, n):
    """Corresponding day n months later, or the last day of that month."""
    an, luna = divmod(zi.year * 12 + zi.month - 1 + n, 12)
    return dt.date(an, luna + 1, min(zi.day, calendar.monthrange(an, luna + 1)[1]))


def capat_nominal(start, n, unitate, regim):
    if unitate == "z":
        # both ends excluded (procedural, civil, penal) or only the day of the event excluded (ue)
        return start + dt.timedelta(days=n + (regim in ("procedural", "civil", "penal")))
    if unitate == "s":
        return start + dt.timedelta(weeks=n)
    return plus_luni(start, n * (12 if unitate == "a" else 1))


def text_zi(zi):
    return f"{ZILE[zi.weekday()]}, {zi.day} {LUNI[zi.month - 1]} {zi.year} ({zi.isoformat()})"


def main(argv=None, reguli=REGULI, azi=None):
    """azi: the date of today (tests)."""
    for s in (sys.stdout, sys.stderr):
        if hasattr(s, "reconfigure"):
            s.reconfigure(encoding="utf-8")
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    for nume, mesaj in LIPSURI.items():
        ap.add_argument("--" + nume.replace("_", "-"), metavar=FORMA.get(nume), help="obligatoriu: " + mesaj.split(": ", 1)[1])
    ap.add_argument("--minim", action="store_true", help="durata e un preaviz minim în zile calendaristice: dă ziua din care "
                    "efectul e sigur, după sfârșitul preavizului")
    ap.add_argument("--data-aproximativa", action="store_true", help="data de la --de-la e aproximativă: data sigură e dată cu "
                    "condiția ei")
    a = ap.parse_args(argv)

    lipsa = [mesaj for camp, mesaj in LIPSURI.items() if not (getattr(a, camp) or "").strip()]
    if lipsa:
        print("Termenul nu poate fi calculat, lipsește:\n- " + "\n- ".join(lipsa))
        sys.exit(2)
    # the notice periods of the Labour Code are in working days, even when the user does not say so
    refuzat = r"lucr[ăa]toare|\bmuncii\b|\b53/2003\b" if a.minim else r"lucr[ăa]toare|preaviz"
    # with --minim the event is searched only for working days: „preaviz” is expected there
    din_eveniment = r"lucr[ăa]toare" if a.minim else refuzat
    # „concediere cu preaviz”, „fără preaviz”: the event is the dismissal, not the notice
    eveniment = re.sub(r"\b(?:cu|f[ăa]r[ăa]|dup[ăa]|expirarea|sf[âa]r[șs]itul)\s+(?:\d+\s+(?:de\s+)?zile\s+(?:de\s+)?)?preaviz\w*", "",
                       a.eveniment, flags=re.I)
    munca = re.search(r"\bmuncii\b|\b53/2003\b|\bC\.?\s?M\b", a.temei, re.I)
    if re.search(refuzat, f"{a.temei} {a.regim}", re.I) or re.search(din_eveniment, eveniment, re.I) or \
            munca and any(numeste_articol(a.temei, x) for x in ("75", "81")):
        ap.error("scriptul numără zile calendaristice; preavizul din Codul muncii și alte termene în zile lucrătoare se numără "
                 "separat, pe calendar, după textul legii" +
                 ("" if a.minim else ". Un preaviz minim în zile calendaristice se calculează cu --minim"))
    if a.regim not in REGIMURI:
        ap.error(f"--regim necunoscut: {a.regim!r} (permise: {', '.join(REGIMURI)})")
    m = re.fullmatch(r"([1-9][0-9]{0,3})([zsla])", a.durata)
    if not m:
        ap.error(f"--durata invalidă: {a.durata!r} (45z = zile, 2s = săptămâni, 1l = luni, 3a = ani)")
    n, unitate = int(m.group(1)), m.group(2)
    if a.regim == "penal" and unitate == "s":
        ap.error("art. 269 C. proc. pen. nu are regulă pentru săptămâni")
    try:
        if not re.fullmatch(r"\d{4}-\d\d-\d\d", a.de_la):
            raise ValueError
        start = dt.date.fromisoformat(a.de_la)
    except ValueError:
        ap.error(f"--de-la invalid: {a.de_la!r} (AAAA-LL-ZZ, o zi care există)")

    r = json.loads(Path(reguli).read_text(encoding="utf-8"))
    for cheie in (a.regim, "sarbatori"):
        if not all(r[cheie].get(c) for c in ("citat", "accesat_utc", "sha256_12", "url")):
            ap.error(f"regula „{cheie}” ({r[cheie]['articol']}, {r[cheie]['act']}): text neverificat; completează citatul "
                     f"din pagina oficială în {Path(reguli).name}, apoi calculează")

    motive = []
    try:
        nominal = ultima = capat_nominal(start, n, unitate, a.regim)
        while nelucratoare(ultima):
            motive.append(f"{text_zi(ultima)} e zi nelucrătoare: {nelucratoare(ultima)}")
            ultima += O_ZI
        efect = ultima + O_ZI
        while nelucratoare(efect):
            efect += O_ZI
    except (ValueError, OverflowError):
        ap.error("data finală iese din calendar")
    capat = efect if a.minim else ultima
    if nominal.year not in ANI or capat.year not in ANI:
        ap.error(f"termenul se termină în {capat.year}; zilele libere sunt cunoscute doar pentru {ANI[0]}-{ANI[-1]}")
    sigura = ultima - O_ZI
    while nelucratoare(sigura):
        sigura -= O_ZI

    print(f"Termen: {n} {dict(z='zile', s='săptămâni', l='luni', a='ani')[unitate]} · temei dat: {a.temei} · regim: {a.regim}")
    print(f"Pornește de la: {text_zi(start)}, {a.eveniment}{' (dată aproximativă)' if a.data_aproximativa else ''}")
    print(f"Capăt înainte de prelungire: {text_zi(nominal)}")
    for x in motive:
        print(f"  prelungire: {x}")
    if a.minim:
        print(f"Ultima zi a preavizului: {text_zi(ultima)}")
        print(f"Efectul e sigur din: {text_zi(efect)}" +
              (f", doar dacă evenimentul nu a fost mai târziu de {text_zi(start)}" if a.data_aproximativa else ""))
    else:
        print(f"Ultima zi: {text_zi(ultima)}")
        if ultima < (azi or dt.date.today()):
            print("ATENȚIE: termenul calculat a trecut. Caută în lege dacă a fost suspendat sau întrerupt și dacă se poate cere "
                  "repunerea în termen: cererea are propriul ei termen, scurt, deci verifică-l azi.")
        if sigura <= start:
            print("Data sigură: nu există o zi lucrătoare între eveniment și ultima zi; acționează imediat")
        elif a.data_aproximativa:
            print(f"Ultima zi lucrătoare dinainte: {text_zi(sigura)}, sigură doar dacă evenimentul nu a fost mai devreme de "
                  f"{text_zi(start)}")
        else:
            print(f"Data sigură (ultima zi lucrătoare dinainte): {text_zi(sigura)}")
    if a.regim == "ue" and (unitate != "z" or n >= 2):
        lucr = sum(not nelucratoare(start + i * O_ZI) for i in range(1, min((ultima - start).days, 14) + 1))
        if lucr < 2:
            print("ATENȚIE: art. 3 alin. (5) din regulament cere cel puțin două zile lucrătoare în termen; verifică dacă "
                  "se termină mai târziu.")
    if a.regim == "penal":
        print("ATENȚIE: pentru măsuri preventive sau restrictive de drepturi se numără altfel (art. 271 C. proc. pen.).")
    if any(nominal - 4 * O_ZI <= z <= ultima + 4 * O_ZI for an in (nominal.year - 1, nominal.year, nominal.year + 1)
           for z in sarbatori(an)):
        print("ATENȚIE: ultima zi e lângă o sărbătoare legală. Zilele declarate libere prin Hotărâre a Guvernului nu sunt "
              "cunoscute aici.")
    if a.minim:
        print("Păstrează dovada zilei în care a ajuns preavizul la celălalt.")
    else:
        print("Trimiterea în ultima zi depinde de oră și de cale (registratură, poștă, e-mail, fax): nu lăsa pe ultima zi.")
    print("Nu verifică dacă termenul ales e cel corect, dacă a fost întrerupt sau suspendat.")
    for cheie in (a.regim, "sarbatori"):
        v = r[cheie]
        print(f"Regula ({v['articol']}, {v['act']}): „{v['citat']}” {v['url']} (accesat {v['accesat_utc']}, "
              f"sha256 {v['sha256_12']})")


if __name__ == "__main__":
    main()
