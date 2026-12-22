---
id: "449cb7f1-6a15-43b1-9504-02bdb79a60b5"
type: procedure
lifecycle: REVIEW
category: vault-access
tags: [procedure, skills, routing, install, claude-ai, chatgpt, gemini, perplexity]
created: 2026-12-22
updated: 2026-12-22
provenance:
  source_type: ai
  source_ref: "claude/eloquent-gates-b1qyd0, 2026-12-22"
confidence: medium
verification: unverified
aliases: [instalare skill-uri în chat, install skills in chat apps, ghid chat]
---

# Skill-urile în aplicațiile de chat: instalare și folosire

Pentru claude.ai, ChatGPT, Gemini, Perplexity și orice alt chat. Pentru programele care rulează pe calculator (Claude
Code, Codex, Gemini CLI, Antigravity) folosește `10_DOCUMENTATION/procedures/INSTALL_FOR_AGENTS.md` din depozit.

În folderul cu pachete ai:

| Fișier | Pentru |
|---|---|
| `vault-skills.zip` | toate skill-urile deodată: claude.ai, Perplexity, iar ChatGPT unde acceptă plugin-uri |
| `claude-chatgpt/<skill>.zip` | un singur skill: claude.ai, ChatGPT |
| `gemini-perplexity/<skill>.zip` | un singur skill: Gemini, Perplexity |
| `project-files/` | aplicațiile și abonamentele fără skill-uri |

Nu ai folderul? Din depozit: `python 30_SCRIPTS/skills/build_chat_packages.py --out <folder gol, în afara depozitului>`,
sau cere-i unui agent care are depozitul: „fă-mi pachetele de chat”.

## 1. Instalare

**claude.ai** (toate abonamentele, pe web sau în programul de calculator)
1. Settings > Capabilities: pornește „Code execution and file creation” (la unii se numește „Create and edit files”; în
   Team și Enterprise o face administratorul).
2. În bara din stânga: Plugins (la unii: Customize) > Add > Upload plugin > alegi `vault-skills.zip` > Upload.
3. Un singur skill, cu fișierul din `claude-chatgpt/`: Plugins > Add > Upload plugin. Dacă vezi Customize în loc de
   Plugins: Customize > Skills > + > Create skill > Upload a skill. Apoi îl pornești.

Același cont le aduce și în Claude Code (2.1.273 sau mai nou, intrat cu contul, nu cu o cheie API): cele din plugin ca
`/vault-skills:<skill>`, cele încărcate separat în lista `/skills`.

**ChatGPT Business, Enterprise, Edu, Healthcare**
1. Pe web: Plugins > Add ZIP file > `vault-skills.zip`, dacă vezi opțiunea.
2. Altfel, câte unul: Plugins > Skills > Add > Upload from your computer, cu fișierele din `claude-chatgpt/`. ChatGPT
   verifică fiecare fișier și poate scrie „Needs Review”.

**ChatGPT Free, Go, Plus, Pro**: dacă pe web, la Plugins, vezi „Add ZIP file”, încarci `vault-skills.zip` și ai terminat
(OpenAI nu spune ce abonamente au butonul). Altfel:
1. Faci un Project. În Project settings > Instructions lipești textul din `project-files/_instructions.txt`.
2. Adaugi la fișiere skill-urile de care ai nevoie din `project-files/`: cel mult 5 pe Free, 25 pe Go și Plus, 40 pe
   Pro, câte 10 odată. Pe Free începe cu `designer-ui.md`, `critical-review.md`, `surse-web.md`, `document-uman.md`,
   `prompt-director.md`.

**Gemini, cont personal (18+)**: Customize > Skills > Create > Upload, câte un fișier din `gemini-perplexity/`.

**Gemini, cont de serviciu sau școală**: încearcă întâi Customize > Skills, ca mai sus. Dacă lipsește: Settings > Gems >
New Gem, la instrucțiuni lipești `_instructions.txt`, iar la Knowledge > Add files pui fișierele de care ai nevoie din
`project-files/`, cel mult 10 odată. Google scoate Gems din 2027.

**Perplexity cu Computer (plătit)**: Plugins > Add custom > Upload plugin or skill > `vault-skills.zip`.

**Perplexity fără Computer**: un Project > See all settings > General > Instructions, cu `_instructions.txt`, iar
fișierele din `project-files/` la Sources.

**Orice alt chat**: la începutul conversației lipești conținutul unui fișier din `project-files/`, apoi cererea ta.

## 2. Prima probă

Conversație nouă, apoi scrii:

```text
Ce skill-uri ai la dispoziție? Apoi spune-mi ce palete de culori potrivești unui site de cafenea și de unde le iei.
```

E bine dacă apare `designer-ui` și numește o paletă din fișierele lui, de exemplu Crema Ivory / Pine Velvet / Coral
Rocket #FF5A4A. La paletele acestea doar accentul are cod în fișiere: restul codurilor sunt alegerea lui și trebuie s-o
spună. Dacă nu pomenește skill-ul, scrie „folosește skill-ul designer-ui”; dacă tot nu îl găsește, vezi secțiunea 6.

## 3. Cum le folosești util

- **Spune ce vrei, nu cum se numește skill-ul.** Pornește singur când cererea seamănă cu descrierea lui. Când nu
  pornește, numește-l: „folosește `document-uman`”. În claude.ai, Gemini și Perplexity poți scrie și `/`, în ChatGPT `@`.
- **Dă materialul de la început**: fișierul, linkul, textul, pentru cine e și ce trebuie să iasă.
- **O treabă, o conversație.** Una lungă costă mai mult și încurcă. La schimbarea subiectului cere „fă-mi un rezumat de
  predare” și continuă în alta.
- **Cere dovada**: „ce ai verificat și ce nu?”. Un chat nu poate confirma singur că munca lui e bună. Pentru bani,
  contracte sau securitate dă rezultatul și altui AI, cu „caută greșeli”.
- **Nu pune parole, chei sau date ale altora.**

| Skill | Scrii, de exemplu | Primești |
|---|---|---|
| `designer-ui` | „fă-mi o pagină de prezentare pentru o cafenea, ton cald, cu program și hartă” | pagina, cu paletă, fonturi și spațieri din reguli, nu la întâmplare |
| `unslop` | „arată făcut de AI, repară-l”, cu fișierul sau o captură | aceeași pagină cu caracter propriu și lista schimbărilor |
| `creative-web-director` | „site cinematic pentru un ceas, care se animă la derulare” | conceptul și pagina |
| `document-uman` | „scrie o cerere către primărie pentru un loc de parcare” | un document care sună a om, gata de semnat |
| `analist-juridic` | „e legal să înregistrez o convorbire la serviciu?” | răspuns cu articolul, citatul și data la care e în vigoare |
| `surse-web` | „caută pe net ce acte cere înmatricularea unei mașini, cu surse” | fiecare afirmație cu adresă, citat și data citirii |
| `critical-review` | „care din aceste două oferte e mai bună? analiză critică” | verdictul, ce a fost verificat, ce nu, cât de sigur e |
| `prompt-director` | „scrie-mi un prompt pentru Codex: vreau teste la modulul de facturi” | promptul gata de lipit și unde îl pui |
| `aplicatie-securizata` | „fă o aplicație de rezervări” | întâi riscurile și testele, apoi aplicația |
| `security-lockdown` | „site-ul e gata de lansare?”, cu arhiva proiectului | cele 19 verificări, fiecare cu dovada ei |
| `cost-router` | nimic, pornește la treburile mai lungi | îți spune când ajunge un model mai ieftin și ține conversația scurtă |

Le poți lega: `surse-web` adună sursele, `document-uman` scrie raportul, `critical-review` îl verifică.

## 4. Regulile tale în orice conversație

Cele opt reguli scurte sunt la sfârșitul fișierului `project-files/_instructions.txt`, sub „House rules”. Ca să țină și
în afara proiectului, lipește doar partea aceea la preferințele personale: claude.ai la Settings, ChatGPT la Custom
instructions, Gemini la instrucțiunile salvate, Perplexity în profil.

## 5. Ce nu merge într-un chat

- `animatie-3d`, `clip`, `clips-kitty`, `motion-director`, `graph-orchestrator`, `agent-integrity-guard` și
  `vault-agent-contract` au nevoie de calculatorul tău sau de agenți ajutători: folosește-le în Claude Code, Codex,
  Gemini CLI sau Antigravity.
- Pachetele nu aduc hook-uri, memoria din vault sau schimbarea automată a modelului: skill-ul îți spune ce model ajunge,
  tu îl alegi.
- Scripturile (de exemplu verificarea din `document-uman`) rulează doar unde chatul poate executa cod: claude.ai cu
  opțiunea de mai sus, Gemini, Perplexity Computer. Chatul obișnuit din ChatGPT nu rulează acum scripturile din
  plugin-uri. Unde nu rulează, skill-ul trebuie să spună asta.
- `document-uman` nu are Word într-un chat: la un document cu cuprins, deschide-l în Word și apasă o dată Ctrl+A, apoi F9.

## 6. Actualizare, ștergere, probleme

- **Versiune nouă:** refaci pachetele. În claude.ai ștergi plugin-ul vechi (meniul lui > Remove) și îl încarci pe cel nou;
  în ChatGPT: plugin-ul > Upload new version, dacă apare; în Perplexity: plugin-ul > More actions > Replace file; în
  Gemini: skill-ul > More > Replace skill.
- **„Unexpected key(s) in SKILL.md frontmatter”**: ai încărcat folderul din depozit, nu pachetul. Folosește ZIP-urile de aici.
- **Skill-ul nu pornește:** vezi dacă e pornit în listă, deschide o conversație nouă și numește-l.
- **Nu vezi Plugins sau Skills:** abonamentul sau administratorul nu le permite. Folosește varianta cu `project-files/`.
- **Răspunsul sună corect, dar nu știi dacă l-a folosit:** „Ce fișier din skill ai deschis și ce pas ai sărit?”

Meniurile se schimbă des. Pașii sunt din paginile oficiale, citite pe 2026-12-22, fără să fi fost încercați în conturile
tale:
[claude.ai skill-uri](https://support.claude.com/en/articles/12512180-use-skills-in-claude),
[claude.ai plugin-uri](https://support.claude.com/en/articles/13837440-use-plugins-in-claude),
[ChatGPT skill-uri](https://help.openai.com/en/articles/20001066-skills-in-chatgpt),
[ChatGPT plugin-uri](https://help.openai.com/en/articles/20001256-plugins-in-chatgpt),
[ChatGPT și scripturile](https://help.openai.com/en/articles/20001519-custom-gpt-retirement-and-migration-faq),
[ChatGPT proiecte](https://help.openai.com/en/articles/10169521-projects-in-chatgpt),
[Gemini skill-uri](https://support.google.com/gemini/answer/17094296),
[Gemini Gems](https://support.google.com/gemini/answer/15146780),
[Gemini, conturi de serviciu](https://knowledge.workspace.google.com/admin/generative-ai/gemini-app/about-the-transition-to-skills),
[Perplexity plugin-uri](https://www.perplexity.ai/help-center/en/articles/2026100802-create-or-upload-a-custom-plugin.md),
[Perplexity proiecte](https://www.perplexity.ai/help-center/en/articles/10352961-what-are-spaces).
