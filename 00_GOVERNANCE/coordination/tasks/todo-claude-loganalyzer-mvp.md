# todo-claude-loganalyzer-mvp
STATUS: IN_PROGRESS        UPDATED: 2026-12-22T11:15:00Z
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
- Wave 5: 45 Sigma and 4 YARA rules of our own, HTML guides in the package, interface fixes, the demonstration case with its report.
- Wave 6: the session engines decide on named event fields (EventFacts, EventRules, FailedLogons, AlertGroups), exports, take-over of the data folder.
- After wave 6 (main session): the application did not start a second time on an elevated station (fixed and verified on Windows); message boxes with the
  current look (app.manifest); the customer run on a real Windows (`eng/e2e/Invoke-CustomerRun.ps1`, workflow `loganalyzer-customer-run.yml`).

- Wave 7 (merged at 8499745c8): 213 repeated findings of a real station became 11 (SameObjectMerge, GroupKeys), the investigation report 30 to 18 pages, the
  statements of the report say only what was read, the control page fills the measures in a few clicks (ControlWorkListPdf, Measures), the investigation page
  shows the result first, dead engines removed, pages repaired. X5 (engines, exports, data folder) and X7 (the 19 security checks) approved with fixes.
- After wave 7 (main session): every check that can be NECONFORM names a measure; texts that change are read aloud by a screen reader; the home page keeps
  its rows when the language level changes.

## Verification
- Windows CI on 54cc08745: build and all tests passed; the three packages were built, installed, self-tested, upgraded and uninstalled on Windows.
- Customer run on 54cc08745 (real Windows, three editions): activation, first administrator, guide, every page, the investigation of the station with its
  PDF report, the pages with data and the second start are OK. One failure in each edition: the control report is not written while the corrective
  measures (23-29 rows) are not filled in; X8 repairs the page, then the script fills the measures in.
- Linux: no failure outside the known list (tests that need Windows).
- `npm lockfiles` is red because of other projects (vite, cross-spawn, mongodb); red on main too since 2026-12-14. Not part of this work.

## Owner items still open
Authenticode certificate; licence public key and edition policy key as repository variables; support contact (optional); QuestPDF commercial licence;
signed waiver or real-corpus run for 1.0.0; jurist review of the EULA; trademark check of the module names; merge of PR #370 and of #446.

## Next
1. Wave 8 in parallel worktrees: Y1 session engines (LSASS, Mimikatz, throttle, speed), Y2 exports, detail sheets and copy audit, Y3 data folder rights and
   device monitor, Y4 investigation seams (one clock, independence of sources), Y5 authority and unreadable registers; Z1 and Z2 review the wave 7 delta.
2. Merge, full tests, annexes, the demonstration, Windows CI and the customer run. 3. Remove the parsers and services nobody calls.
4. SECURITY_AUDIT.md, release notes, CHANGELOG, PR body. 5. Packages, screenshots, the owner's list.
