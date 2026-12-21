# todo-claude-loganalyzer-mvp
STATUS: IN_PROGRESS        UPDATED: 2026-12-21T23:50:00Z
TASK: owner order 2026-12-21: bring LogAnalyzer to a sellable MVP (protected, working, installable, documented); owner asked for 5-6 parallel agents.
BRANCH / PR: claude/project-thread-bp7mme / (opened after merge of the team branches)    BASE: e0f756996 (head of PR #370, not yet in main)

## File ownership (parallel team, reserved 2026-12-21; W = 02_PRODUCT/projects/workspaces/loganalyzer-dfir)
- A team/mvp-a (worker) CI health: 20_TESTS/test_loganalyzer_rule_catalog.py, W/LogAnalyzer.Dfir.Core/Analysis/RuleContracts.cs,
  W/LogAnalyzer.Dfir.Tests/GpoZipLimitsTests.cs, W/LogAnalyzer.Dfir.Core/Policy/PolicyFormats.cs, W/LogAnalyzer.App.Tests/DeviceMonitorTests.cs,
  W/LogAnalyzer.App/ViewModels/DeviceMonitorViewModel.cs
- B team/mvp-b (worker) installer + release pipeline: W/eng/install/**, W/eng/tests/Test-Installer.ps1, W/eng/New-EditionSbom.ps1,
  .github/workflows/loganalyzer-dfir-build.yml, W/Documentation/RELEASE-CHECKLIST.md
- C team/mvp-c (worker) version 1.0.0 + release signature self-check: W/Directory.Build.props, W/LogAnalyzer.Dfir.Core/Model/CaseInfo.cs,
  W/LogAnalyzer.Dfir.Core/Integrity/**, W/LogAnalyzer.Dfir.Windows/Native/**, W/LogAnalyzer.App/App.xaml.cs, W/LogAnalyzer.App/Views/SignInWindow.xaml(.cs),
  tests pinned to the version string, W/docs/dfir/RELEASE_GATE.md
- D team/mvp-d (worker) customer docs + sales pack: W/README.md, W/SECURITY.md, W/docs/utilizare/GHID_*.md, W/docs/utilizare/NOTE_DE_LANSARE.md,
  W/docs/vanzare/**, 20_TESTS/fixtures/unreadable_notes_allowlist.json
- E (reviewer, read-only) functional reality audit; F (reviewer, read-only) security re-audit (security-lockdown, 19 checks)
- Contracts between agents: MSBuild property `LaExpectedSignerThumbprints` (C reads, B passes); repo variable `LOGANALYZER_LICENSE_PUBLIC_KEYS`,
  secrets `LOGANALYZER_SIGN_PFX_BASE64` / `LOGANALYZER_SIGN_PFX_PASSWORD`, variable `LOGANALYZER_TIMESTAMP_URL` (B implements, D documents).

## Known state at start
- Windows CI (loganalyzer-dfir-build.yml) green on e0f756996 (run 45129801904); vault python gates red: rule catalog (3 rules without contract, 4 "dead").
- .NET runtime 10.0.16: GpoZipLimitsTests.A_lying_size_header... fails (reproduced on Linux; red on newer Windows runners too).
- Flaky: App DeviceMonitorTests.A_lost_event_source_is_sealed_as_a_gap... (2 of 4 recent CI runs).
- Linux container: Dfir.Tests runs (platform failures expected); App/UI/Edition tests compile only (need WindowsDesktop).
- Owner items still open: Authenticode certificate, licence public key in the build, QuestPDF licence, legacy trees, real-corpus run.

## Next
1. Collect the six reports; one fix agent for audit findings; one Opus review of the risky diffs (max 2 rounds).
2. Merge team branches, build, Dfir.Tests + python gates, push, draft PR, read Windows CI once.
