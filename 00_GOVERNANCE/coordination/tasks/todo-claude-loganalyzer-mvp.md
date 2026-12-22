# todo-claude-loganalyzer-mvp
STATUS: IN_PROGRESS        UPDATED: 2026-12-22T02:45:00Z
TASK: owner order 2026-12-21: bring LogAnalyzer to a sellable MVP (protected, working, installable, documented); owner asked for 5-6 parallel agents.
BRANCH / PR: claude/project-thread-bp7mme / draft PR #446, stacked on claude/loganalyzer-f1f3-hg585 (PR #370, not yet in main)    BASE: e0f756996

## Done (W = 02_PRODUCT/projects/workspaces/loganalyzer-dfir)
- Wave 1: rule-catalog tests, installer and package pipeline, version 1.0.0, customer/seller documents, functional and security audits.
- Wave 2 (G, H1, H2, I, J, K): honest reports and real case bundle, detection/event/collection pages, safe process start, untrusted rules, licensing.
- Wave 3: alerts linked to their events, Romanian Windows, documents brought up to date, three Opus reviews (R1 licensing/signature, R2 data folder/rules, R3 texts).
- Wave 4 (P1-P5, P7): licence clock and renewal, signature by our own certificate and release gate, data folder ownership check, Sigma/YARA cost limits,
  dead texts and buttons, installer signature. Merged at 0fab93434.
- After wave 4 (main session): recorded time per licence (LicenseTimeRecord), administrator privileges only for the thread and the call that needs them
  (WindowsDataRootSystem.Privileged), rule tests off the UI thread with a stop button, no dead commands left (0f8f412ac).
- Found by running the real application (Wine) and by the package jobs: the self-test no longer writes next to the executable (it stopped every later
  update), a broken WMI or adapter list no longer closes the application, an interrupted first administrator is a first start again, true version on the splash.
- Dependencies upgraded with the owner's approval: .NET 10.0.13 to 10.0.16, YamlDotNet 18.1.0 to 18.1.2.

## Verification
- Windows CI on 0f8f412ac: build and all tests pass; the three package jobs failed at the update after a self-test (fixed, confirmation pending).
- Linux: no failure outside the known list (tests that need Windows).
- `npm lockfiles` is red because of other projects (vite, cross-spawn, mongodb); red on main too since 2026-12-14. Not part of this work.

## Owner items still open
Authenticode certificate; licence public key and edition policy key as repository variables; support contact (optional); QuestPDF commercial licence;
signed waiver or real-corpus run for 1.0.0; jurist review of the EULA; trademark check of the module names; merge of PR #370 and of #446.

## Next
1. Read the package jobs. 2. Fix the interface findings, remove `Services/` and the unused licence scheme, see the remaining pages and the other two editions. 3. Opus reviews: reports/pages (G, H1, H2, L, P5) and round 2 on the delta
   1905aea10..HEAD for P1, P2, P3, P4, P7. 4. SECURITY_AUDIT.md, release notes, CHANGELOG, PR body. 5. Packages, screenshots, owner list.
