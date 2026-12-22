# todo-claude-loganalyzer-c10
STATUS: IN_PROGRESS        UPDATED: 2026-12-22T19:10Z
TASK: LogAnalyzer wave 10, agent C10: the pages over the working database never block the window; fast search; writing; conversion of old databases.
BRANCH / PR: team/mvp10-c10 / none (the main session merges)    BASE: 6c3472d8d
SPEC: brief-c10.md and COMMON10.md of the main session (outside the repository)
DONE:
- 1 reader (PageReader) and the pages, statistics, tiles, rule coverage and start on top of it.
- 2 search: events and timeline in packed blocks (BlockTable, RowBlocks, LikePattern); 28 random comparison runs against the statements of 1.0.0 equal; 12 deliberate breaks caught.
- 3 writing: 113 -> 14-17 us per event; the rest is packing (Brotli quality 1, the best of 0-3 measured) and 4 flushes per saved call, as before; kill -9 at four moments and a cut write-ahead file: whole batches.
- 4 conversion of a database of 1.0.0: by the first read that needs its rows, 2,040 at a time; an import goes first (WriteTurn); the pages and the status line say how many rows are left; a newer version is refused; tests: DatabaseConversionTests.
NEXT (in order):
5. Start and CompactIfWasteful (gives way to an import, not while old rows remain); time of the conversion of 1,000,000 events; full test runs; report.
BLOCKERS / OWNER QUESTIONS: none
KEY FILES: LogAnalyzer.App/ViewModels/{PageReader,MainViewModel.Reload}.cs, LogAnalyzer.Infrastructure/Services/{DatabaseService,BlockTable,RowBlocks,LikePattern,WriteTurn}.cs, LogAnalyzer.Core/Interfaces/IDatabaseService.cs
VERIFICATION SO FAR: PageReaderTests, ReloadOffTheWindowTests, DatabaseReadStopTests pass on Linux; each caught a deliberate break of the code.
MEASURED BEFORE (container, one search = events + timeline, count + first page): 150,000 events: import 17.1 s, no-hit search 19.9 s, start 7.5 s CPU; 1,000,000: import 113 s, no-hit search 115 s, start 44 s CPU, 5.8 GB.
MEASURED AFTER: 1,000,000 events: one page of a search 0.5-0.7 s, start 0.06 s, import 17.0 s, file 300 MB. Conversion of 150,000 events of 1.0.0 (868 MB): 17 s in the background, 44 MB at the end.
