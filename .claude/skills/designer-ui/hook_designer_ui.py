"""UserPromptSubmit hook: when the prompt asks to design/build/restyle a website, landing page, app screen or UI component,
add one line that starts the designer-ui skill (tier router + QA checks). Silent for every other prompt. Never blocks (exit 0)."""
import json
import re
import sys

# Verbs that ask for something to be made or changed, in the forms a request uses: "fa", "hai sa facem", "poti sa
# construiesti", "imi poti face", "we are building".
VERB = (r"(f(ă|a)|fac|faci|facem|ref(ă|a)|refac|refaci|refacem|construie(ș|s)t[ei]|construiesc|construim|construi(ț|t)i|"
        r"creea?z(ă|a|i|e)?|cre(ă|a)m|proiect(eaz(ă|a)|ezi?|(ă|a)m)|dezvolt(ă|a|(ă|a)m)|dezvol(ț|t)i|implement(eaz(ă|a)|ezi?|(ă|a)m)|"
        r"gener(eaz(ă|a)|ezi?|(ă|a)m)|moderniz(eaz(ă|a)|ezi?|(ă|a)m)|(î|i)mbun(ă|a)t(ă|a)(ț|t)(e(ș|s)t[ei]|im)|"
        r"schimb(ă|a|i|(ă|a)m)|aranj(eaz(ă|a)|ezi?|(ă|a)m)|"
        r"(po(ț|t)i|pute(ț|t)i|putem|putea)(\s+(s(ă|a)|(î|i)mi|ne|te|rog)){0,3}\s+"
        r"(face|reface|construi|crea|proiecta|dezvolta|implementa|genera|moderniza|(î|i)mbun(ă|a)t(ă|a)(ț|t)i|schimba|aranja)|"
        r"vreau|vrem|doresc|dorim|a(ș|s)\s+vrea|am\s+vrea|(am|avem)\s+nevoie\s+de|((î|i)mi|ne)\s+trebuie|need|want|"
        r"design(ing)?|build(ing)?|creat(e|ing)|mak(e|ing)|(re)?styl(e|ing)|improv(e|ing)|generat(e|ing)|develop(ing)?|implement(ing)?)")
LOOK = r"(modern|premium|frumo(s|as(ă|a))|ur(â|a|î)t(ă|a)?|responsive|curat(ă|a)?|clean)"
# words that also appear in backend or document work: they count only close to a design or build verb, or to a word
# about how they look
SHARED = r"(dashboard|onboarding|portofoliu|portfolio)"
TRIGGER = re.compile(
    r"landing\s*page|site(ul)?\s+(web|de\s+prezentare|nou)|pagin(ă|a|i)\s+web|website|web\s*design|redesign|"
    r"design(ul)?\s+(pentru|de|la)\s+(aplica|site|pagin|app|dashboard|ecran)|"
    r"\b(ui|ux)\b|ecran(ul)?\s+de\s+aplica|app\s+design|aplica(ț|t)ie\s+(mobil|web)|"
    r"interfa(ț|t)(ă|a)|magazin\s+online|e-?commerce|tipografie|"
    r"\b" + VERB + r"(-mi|-ne)?\b[^.!?\n]{0,40}\b" + SHARED + r"|"
    r"\b" + SHARED + r"[^.!?\n]{0,40}\b(" + VERB + "|" + LOOK + r")\b|"
    r"\b(fă|fa|faci|construie(ș|s)te|creeaz(ă|a)|vreau|vrem|doresc|am\s+nevoie\s+de|(î|i)mi\s+trebuie)(-mi|-ne)?\s+(un|o)\s+(site|pagin|landing|interfa|dashboard|formular|ecran)|"
    r"culori(le)?\s+(pentru|de\s+la|din)\s+(site|aplica|pagin)|palet(ă|a)\s+de\s+culori|font(uri)?\s+pentru|"
    r"s(ă|a)\s+arate\s+(premium|modern)|s(ă|a)\s+nu\s+par(ă|a)\s+f(ă|a)cut\s+de\s+ai|mai\s+modern|mai\s+fluid|"
    r"nu\s+e\s+p(ă|a)tr(ă|a)(ț|t)os|text(ul)?\s+[^.!?\n]{0,40}\b(chenar|caset(ă|a|e)|card(ul|uri|urile)?\b(?!\s+(bancar|de\s+(credit|debit))))",
    re.IGNORECASE,
)
# Turns the owner did not type; the same pattern as in the animatie-3d and prompt-director hooks (each skill is installed
# alone, so each carries a copy; 20_TESTS/test_specialist_registries_agree.py keeps them equal).
AUTOMATED = re.compile(
    r"^\s*(<(task-notification|agent-message|teammate-message|child-session-event|webhook-payload|wake|"
    r"cross-session|scheduled-task|system-reminder|command-name|command-message|command-args|local-command)\b"
    r"|\[subagent hand-back\])",
    re.IGNORECASE,
)
# requests that look similar but belong to other skills
EXCLUDE = re.compile(r"\b(document(ul|e|ele)?|word|docx|excel|xlsx|pdf|blender|animatie\s*3d|animație\s*3d|clip\s+video)\b", re.IGNORECASE)
# a page is clearly what is being built: a PDF or a clip on it does not change that
STRONG = re.compile(r"\blanding\s*page|\bsite(ul)?\b|\bpagin(ă|a|i)\s+web|\bwebsite", re.IGNORECASE)
# server-side or script work on something that has a screen
BACKEND = re.compile(r"\b(endpoint|api|backend|server|query|sql|grafana|prometheus|json|csv|python)(ul|uri|urile|ului)?\b", re.IGNORECASE)
# An app, a screen or a shop is itself what is asked for ("vreau un dashboard cu date din API"): its server side or the
# documents it handles do not change that. Not when it is a detail of something else ("un script pentru dashboard",
# "query-ul din dashboard", "dashboard server code"), or when another verb governs it ("vreau sa verifici dashboard-ul").
_UI = (r"((aplica(ț|t)i(e|a|i)\s+(mobil|web)|dashboard|ecran|formular|magazin\s+online|e-?commerce|portofoliu|portfolio)\w*\b|"
       r"interfa(ț|t)(ă|a)\b(?!\s+(de\s+)?python\b))"
       r"(?!(-\w{1,4})?\s+(de\s+)?(api|backend|sql|server|query|endpoint|code|cod|tests?|teste)\b)")
_OTHER = (r"script\w*|document\w*|endpoint\w*|api|backend|server\w*|query|sql|json|csv|repar\w*|fix\w*|debug\w*|tests?|teste\w*|"
          r"s(ă|a)|to|care|that|which")
_OF = r"pentru|de|din|(î|i)n|la|cu|pe|al|ale|lui|despre|for|of|in|on|with|from|about|by"
_WORD = r"(?!(" + _OTHER + r")\b)[\w-]+"
_OBJECT = r"(?!(" + _OTHER + "|" + _OF + r")\b)[\w-]+"
BUILDS_UI = re.compile(
    r"(?<![\w-])" + VERB + r"(-\w{1,4}){0,2}(?![\w-])("
    r"(\s+" + _OBJECT + r"){0,5}\s+" + _UI +  # "fa-mi un dashboard simplu", "refa interfata"
    # "fa pentru firma mea o aplicatie web", "fa-mi in Python, te rog, un dashboard": the article shows what is made
    r"|(,?\s+" + _WORD + r"){0,5},?\s+" + _OBJECT + r",?\s+(un|o|an?)\s+(" + _WORD + r"\s+)?" + _UI +
    # "construieste backend-ul si interfata": both are made
    r"|(\s+(?!(s(ă|a)|to|care|that|which|pentru|for)\b)[\w-]+){1,6}\s+((ș|s)i|and|plus)\s+((un|o|an?)\s+)?" + _UI + r")"
    r"|^\W{0,3}(un|o|an?)\s+(" + _WORD + r"\s+)?" + _UI,
    re.IGNORECASE)
# a file or another tool is what comes out, even when it is called a dashboard or a form
OTHER_OUTPUT = re.compile(
    r"\b(word|docx|excel|xlsx|blender|animatie\s*3d|animație\s*3d|clip\s+video|(in|în|format|formular(ul)?|dashboard)\s+pdf)\b",
    re.IGNORECASE)
LOOKS = re.compile(r"\b(design|redesign|(ui|ux)\b|culori|palet|font|aspect|layout|arate|modern|premium)", re.IGNORECASE)
MAX_CHARS = 20000  # the request is in the head of the prompt; long pastes do not change the verdict


def is_design_request(prompt: str) -> bool:
    text = prompt[:MAX_CHARS]
    if AUTOMATED.match(text):
        return False
    if BUILDS_UI.search(text) and not OTHER_OUTPUT.search(text):
        return True
    if not TRIGGER.search(text):
        return False
    if EXCLUDE.search(text) and not STRONG.search(text):
        return False
    return not BACKEND.search(text) or bool(LOOKS.search(text) or STRONG.search(text))


def main():
    try:
        data = json.loads(sys.stdin.buffer.read().decode("utf-8-sig", errors="replace"))
        prompt = data.get("prompt", "") if isinstance(data, dict) else ""
        if not isinstance(prompt, str):
            return
    except Exception:
        return
    if not is_design_request(prompt):
        return
    msg = ("designer-ui: this owner message looks like web/app design work. Owner's standing rule: the `designer-ui` skill handles it - "
           "it picks the smallest fitting tier T1-T4, loads only that tier's modules, runs references/manual-qa-checks.md before delivery "
           "(320-1440 px sweep in 20 px steps, text inside boxes, one-line labels, menu, tables on mobile, reduced-motion), "
           "and from T2 on an independent reviewer judges screenshots taken while scrolling.")
    out = {"hookSpecificOutput": {"hookEventName": "UserPromptSubmit", "additionalContext": msg}}
    sys.stdout.reconfigure(encoding="utf-8")
    print(json.dumps(out, ensure_ascii=False))


if __name__ == "__main__":
    main()
