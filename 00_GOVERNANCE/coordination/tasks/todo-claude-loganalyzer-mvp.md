# todo-claude-loganalyzer-mvp
STATUS: IN_PROGRESS        UPDATED: 2026-12-22T22:10:00Z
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

- Waves 8 and 9: session engines, exports, one clock for a case (CaseClock), rights of the data folder, unread registers and journals are said, never saved over.
- Wave 10 (owner, 2026-12-22: Rust where it makes the program light, research, menu and options, many agents): the working database in compressed encrypted
  blocks (1,000,000 events: search 84 s to 0.7 s), the engine `LogAnalyzer.Motor` in Rust (own process without rights, no dependencies) wired in the
  investigation, the self-test and the packages, import that can be stopped, the page „Setări”, one menu for every table, the journal of devices that is never
  written over, masked outputs, one judge for protection switched off, policies that win over local values. Merged at 559a4a290.

## Verification
- Windows CI on 7e6310a05: customer run green in the three editions; import of 150,000 events 49 s to 33 s, the window frozen 3.8 s to 0.0 s at every search.
  „Build and test” red with 19 tests: cleanup of tests on Windows and inputs that production never has; repaired in the next commit.
- Linux: full projects run at the merge; no failure outside the lists that need Windows.
- `npm lockfiles` is red because of other projects (vite, cross-spawn, mongodb); red on main too since 2026-12-14. Not part of this work.

## Open findings of the two reviews (R11A, R11B) and of the research, in work in wave 12
Database: an older build started once must not lose the blocks; one damaged page must not hide all rows. Masking: passwords glued to operators, other tools,
quotes of the investigation. Verifier: rows without a path are no proof of one object. Control: private firewall profile has its own policy key; answers dropped
without a question. Before the sale: descriptions copied from a site with rights reserved go out of `Categories/*.json`; LTSC support dates; licence notices;
author of a Sigma rule; four more event channels; evidence SQLite opened as untrusted; CRA procedure, support end date, Law 190/2018 page.

## Owner items still open
Authenticode certificate; edition policy key as repository variable; support and security contact; QuestPDF commercial licence; signed waiver or real-corpus
run for 1.0.0; jurist review of the EULA; trademark check of the module names; replacing the abandoned SQLCipher package (dependency change, needs his yes);
merge of PR #370 and of #446; visibility of the repository.

## Next
1. Wave 12 in parallel worktrees: the findings above, the menu of the other editions, dead code, two new sources of evidence; three independent reviews (engine and
   packages; masking, journal and control; import, settings and rules).
2. Merge, full tests, annexes, the demonstration, Windows CI with the customer run and the comparison of the engine with the Windows reader.
3. SECURITY_AUDIT.md, release notes, CHANGELOG, PR body. 4. Packages, screenshots, the owner's list, cleanup.
