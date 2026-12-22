# todo-claude-loganalyzer-mvp
STATUS: IN_PROGRESS        UPDATED: 2026-12-22T00:45:00Z
TASK: owner order 2026-12-21: bring LogAnalyzer to a sellable MVP (protected, working, installable, documented); owner asked for 5-6 parallel agents.
BRANCH / PR: claude/project-thread-bp7mme / draft PR stacked on claude/loganalyzer-f1f3-hg585 (PR #370, not yet in main)    BASE: e0f756996

## Done (wave 1, merged at da18bd28f)
- A rule-catalog contracts + GPO ZIP length/CRC check; B installer, signing and package pipeline; C version 1.0.0 + start-up signature self-check;
  D customer/seller documents; E functional audit (15 findings); F security audit (12 findings).
- Merged tree on Linux: solution builds with 0 errors; Dfir.Tests 3940 passed / 257 failed / 40 skipped, no regression against the base list. The evidence-index
  concurrency test fails on Linux because FileShare.Read is only an advisory shared lock there (two writers open together); Windows refuses the second writer.

## File ownership, wave 2 (reserved 2026-12-22; W = 02_PRODUCT/projects/workspaces/loganalyzer-dfir)
- G reports/exports/case bundle/analyst notes: MainViewModel export methods, AnalystNotesDrawer.xaml, Core/Services/{PdfReport,HtmlReport,StixMispExport,DfirCasePackaging,CaseUcoExport}Service.cs
- H1 detections pages: MainViewModel workbench/MITRE/storyline methods, AlertsAndRulesView, MitreMatrixView, AttackStorylineView, EmployeeActivityAuditEngine, AttackStorylineEngine, MitreMatrixCoverageEngine
- H2 event/timeline/registry/collection pages: MainViewModel paging/collection methods, EventExplorerView, IncidentTimelineView, RegistryForensicsView, DataCollectionView, MainWindow.xaml sidebar, DatabaseService, EvtxParser
- I process start, evidence files, licence gates in the other view models, device-monitor sealed records: all ViewModels except MainViewModel*, Dfir.Windows/Memory, HashSets, ThreatIntelPackages, SelfTest
- J untrusted rule/YAML input: Dfir.Core/{Detection,Compliance}, Dfir.Core/Policy/PolicyModel.cs
- K licensing: LicenseService/Features/Gate, KeyGen, LicenseManager, Generate-LicenseKey.ps1, SignInWindow/ActivationWindow, new About/licence window
- main session: workflow (policy key), docs/**, SECURITY_AUDIT.md, dependency upgrade (waits for the owner's go), reviews, push, CI

## Owner items still open
Authenticode certificate; licence public key and edition policy key as repository variables; QuestPDF commercial licence; signed waiver or real-corpus run for 1.0.0;
jurist review of the EULA; merge of PR #370 and of this PR.

## Next
1. Collect wave 2, merge, build, targeted tests, Opus review of the risky diffs (max 2 rounds), full Dfir.Tests once, push, read Windows CI.
