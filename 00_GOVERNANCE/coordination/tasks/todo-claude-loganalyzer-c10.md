# todo-claude-loganalyzer-c10
STATUS: IN_PROGRESS        UPDATED: 2026-12-22T17:35Z
TASK: LogAnalyzer wave 10, agent C10: the pages over the working database never block the window; fast search; writing; conversion of old databases.
BRANCH / PR: team/mvp10-c10 / none (the main session merges)    BASE: 6c3472d8d
SPEC: brief-c10.md and COMMON10.md of the main session (outside the repository)
DONE:
- 1 reader (PageReader) and the pages, statistics, tiles, rule coverage and start on top of it.
NEXT (in order):
1. Search: compressed blocks (events, timeline) instead of one row per event; comparison test against the old statements.
2. Writing speed (same change), measured.
3. Conversion of an old database: in batches, resumable, newer version refused, full disk.
4. Start and CompactIfWasteful; full test runs; report.
BLOCKERS / OWNER QUESTIONS: none
KEY FILES: LogAnalyzer.App/ViewModels/{PageReader,MainViewModel.Reload}.cs, LogAnalyzer.Infrastructure/Services/DatabaseService.cs, LogAnalyzer.Core/Interfaces/IDatabaseService.cs
VERIFICATION SO FAR: PageReaderTests, ReloadOffTheWindowTests, DatabaseReadStopTests pass on Linux; each caught a deliberate break of the code.
MEASURED BEFORE (container, one search = events + timeline, count + first page): 150,000 events: import 17.1 s, no-hit search 19.9 s, start 7.5 s CPU; 1,000,000: import 113 s, no-hit search 115 s, start 44 s CPU, 5.8 GB.
