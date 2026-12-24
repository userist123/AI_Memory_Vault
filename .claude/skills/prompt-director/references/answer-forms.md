# Answer forms: when text is not the best answer

An answer form is the shape of the final reply to the owner. Text is the default. Pick another form
only when a trigger below fires, and say in one Romanian line which form you chose and why.
(Not the same as the modes A/B/C in SKILL.md, which say who receives the prompt.)

## 1. Choosing the form

| Form | Pick it when | Not when |
|---|---|---|
| Text | the answer is a fact, a short list or a decision | any trigger below fires |
| Diagram | 4 or more related entities; a flow with branches; 3 or more actors; the owner says "schemă", "cum se leagă", "diagramă", "arată-mi relațiile" | 3 entities or fewer, or a plain sequence a numbered list shows well |
| Interactive page | the result depends on 2 or more inputs the owner will vary; the owner says "ce se întâmplă dacă", "calculează", "simulează", "compară scenarii" | one fixed number, or inputs the owner never changes |
| Video | only when the owner asks for a video or clip in so many words | every other case; never offer it as a default |

If two forms fit, take the cheaper one (text, then diagram, then page). A page may embed a diagram;
do not send both.

## 2. Diagram

Executor: Sonnet writes Mermaid source (flowchart, sequence or ER). Opus reviews only when the
diagram carries a decision.
Render path: `node lib/render_mermaid.mjs DIAGRAM.mmd --out DIR`. It loads the Mermaid library installed once
under `MERMAID_HOME` (default `E:/tools/mermaid`, from `npm install --prefix E:/tools/mermaid mermaid`) into
the already-installed global Playwright, from a file:// page, with every non-file request aborted. It writes
`DIR/diagram.svg` and `DIR/report.json` (`parse_ok`, `node_count`, `labels`, `blocked_requests`) and prints the
report. Exit 0 parsed and rendered, 1 parse or render error, 2 cannot run. No Mermaid build is committed in this repo.
When `MERMAID_HOME` has no install, or playwright or a browser is missing (exit 2), deliver the Mermaid source
only and say in one line that it was not rendered; do not download another browser.
Agent-side checks, all before the owner sees it:
1. `parse_ok` is true in the report.
2. `node_count` is 15 or fewer; split the diagram when it is larger.
3. `labels` equal the entity list written first, no extra and no missing label.
4. `blocked_requests` is empty. Convert the SVG to a PNG if the owner needs one, open it, and confirm no
   label is cut off. Send the file; keep the source as a file.
Owner verifies: the 3 relations he knows best, listed in the reply as "X -> Y".

## 3. Interactive page

Executor: Sonnet fills `templates/answer_page.html` (replace the PAGE block only: inputs, outputs,
formula, assumptions, compute, cases). The page is one file with inline CSS and JS, Romanian text, the
CSP meta tag from the template, no network, no storage, no external font or script.
Agent-side checks:
1. Write 3 reference cases first, computed by a method other than the page code (a second
   formula, a simulation, a hand calculation, or the owner's own figures). One case sits at an edge
   (zero, minimum or maximum).
2. Save them as a cases file: `[{"name", "inputs": {id: value}, "expect": {"out-<id>": value, "tol": 0.01}}]`.
3. Run `node lib/check_answer_page.mjs PAGE.html --cases CASES.json --out DIR`. It fails on any console
   error, any request besides the file (such requests are also aborted, never sent), a CSP meta tag that is
   missing or loose (needs default-src 'none', base-uri 'none', form-action 'none'; no wildcard, http: or
   https: source; data: only in img-src), an output at min/mid/max of each slider that shows "—", a non-finite
   number or has no finite `data-value`, a horizontal scroll on a 390 px phone, or a case that is off by more than `tol`.
4. Open `desktop.png` and `phone.png` from DIR and look at them. Delete DIR afterwards.
Owner verifies: only the 3 stated reference cases. The reply lists each as "inputs -> expected
outputs"; the page lists the same cases with a "Încarcă" button.
The checker needs Node and the global `playwright` package; it falls back to Edge when the bundled
Chromium is missing. Exit 2 means the check could not run; say so and do not claim a pass.

## 4. Video

Executor: the `animatie-3d` skill (web capture plus ffmpeg) with subtitles. A cloned voice is used only
when the owner asks for narration. Follow that skill for rendering, frame checks and delivery.
Cost: video is the most expensive form; ask nothing, but state the form and the reason in one line.
Owner verifies: the first and last frame and one mid-point he names.

## 5. Common rules

- Every number or label shown comes from the data you checked this session; mark the rest `UNVERIFIED`.
- Deliver the file path (page, PNG, source) and a one-line Romanian summary, not the file text.
- Remove temp folders, screenshots and browsers you started before you report.
