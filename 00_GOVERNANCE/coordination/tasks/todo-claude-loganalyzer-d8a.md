# todo-claude-loganalyzer-d8a
STATUS: DONE (the two steps under NEXT wait for the merge)        UPDATED: 2026-12-22T21:51Z
TASK: LogAnalyzer wave 10, second half, agent D8A: the page „Setări” (finishes the unfinished part of C8).
BRANCH / PR: team/mvp10-c8 / none (the main session merges)    BASE: 9b2625549
SPEC: brief-d8a.md, brief-c8.md and COMMON11.md of the main session (outside the repository)
DONE:
- The page builds and every binding leads to a property (a test follows them); menu „Administrare”, gear button, Ctrl+K and Ctrl+, open it.
- Moved here with the same rights and audit: idle lock, attempts, missing-CRL rule, detection-list pack, signature of the reports; a button is left in the old places.
- „Pachet pentru asistență”: closed set of facts plus the program's own log lines; shown before it is written; planted personal data tested.
- Commits: 2e6452c78 (options moved), 9d456d37c (package, shortcuts, guide, corrections after looking at the page).
- List of shortcuts, compared by a test with MainWindow.xaml; chapter 10 of GHID_DE_UTILIZARE.md.
LEFT OUT (no safe basis): how long finished cases are kept. CaseWorkspace.SetRetention (no caller) writes a date in one case; past it, opening that case only adds a line to its own audit, which no page shows. The page says that no case is deleted.
VERIFICATION:
- SettingsPageTests and UiSettingsTests: 81 of 81 passed on Linux, on the build before the last two small edits (page opens at its top, one sentence about the missing-CRL rule); the final sources were compiled in the Internet build for Wine.
- Seen under Wine, not in every combination. Internet: 1492x866 at 100 % and 115 %, 1366x768 at 115 %. Insula: 1492x866 at 100 % and 115 %, 1366x768 at 100 %. Simplu only on 1366x768. Internet was seen in its final state; Insula one build earlier (a few texts and the scroll to the top differ).
- NOT verified: real Windows, the page as an operator sees it (tests only), the Arhipelag edition on screen.
- The full App.Tests run did not finish: it stood still and was stopped. Up to there 3 names outside the Linux list:
  StationConfigChecksTests.Every_non_conformity_of_a_badly_configured_station_names_a_measure (line 69: P07 is not NECONFORM, because the test gives the firewall the word „oprit”, which the collector never writes: it writes „activ” or „inactiv”; since 23cd198fc; read in the code, for M3: correct the input of the test) and AirGapChannelTests.The_declared_semantic_type_is_supported_by_the_cited_artifacts_per_the_sufficiency_check (AIRGAP-BADUSB-PATTERN, one source) fail alone too; tests and engine are the same files as in the base 9b2625549, which was not run here.
  ReloadOffTheWindowTests.The_status_line_about_the_totals_never_covers_what_is_said_there_after_it passes alone (17 of 17 of its class); why it failed in the full run is not known.
NEXT, after the merge with team/mvp11-d8b:
1. MainWindow.xaml.cs: `PageShortcuts.Attach(this)` in the constructor.
2. KeyboardShortcuts.All and section 10.2 of the guide: add F5 and Ctrl + F; The_list_of_shortcuts_is_exactly_what_the_window_listens_to compares only the KeyBinding lines, so it has to learn of the two.
FOR OTHERS:
- Page „Control stație” at 115 % on 1366x768 (and at 100 % on a lower window): the last blocks are cut and the page does not scroll, because the results table that carries PageFill is collapsed (StationControlView.xaml, PageFill.cs).
- AuthService.Policy only starts as „refuse” in the Standalone edition; an administrator can turn the missing-CRL rule off. If it must always refuse there, SetPolicy has to enforce it.
KEY FILES: LogAnalyzer.App/ViewModels/SettingsViewModel*.cs, LogAnalyzer.App/Views/SettingsView.xaml, LogAnalyzer.App/Services/{SettingsSources,SupportPackage,KeyboardShortcuts,InstalledFiles,UiSettings}.cs, LogAnalyzer.App.Tests/SettingsPageTests*.cs
