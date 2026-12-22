# todo-claude-loganalyzer-c10
STATUS: DONE        UPDATED: 2026-12-22T21:00Z
TASK: LogAnalyzer wave 10, agent C10: the pages over the working database never block the window; fast search; writing; conversion of old databases.
BRANCH / PR: team/mvp10-c10 / none (the main session merges; trial merge with c1-c8 clean at this time)    BASE: 6c3472d8d
SPEC: brief-c10.md and COMMON10.md of the main session (outside the repository)
DONE:
- 1 reader (PageReader, threads of its own) and the pages, statistics, tiles, rule coverage, workbench and start on top of it.
- 2 search: events and timeline in packed blocks (BlockTable, RowBlocks, LikePattern); 28 random comparison runs against the statements of 1.0.0 equal; 15 deliberate breaks caught.
- 3 writing: 113 -> 18 us per event; kill -9 at four moments and a cut write-ahead file: whole batches.
- 4 conversion of a database of 1.0.0: by the first read that needs its rows, 2,040 at a time; an import goes first (WriteTurn); two windows of the application, a full disk, kill -9, a newer version and an older one that used the file later are tested.
- 5 start (checks the key and the version only) and CompactIfWasteful (only once after a conversion, gives way to an import, counts only what the disk got back).
- Found by the last measurement: the threads of a search waited for each other (1 s in one search of sixty here), and the pages waited for the shared thread pool: both repaired with tests.
FOR OTHERS:
- ClearDatabase() still runs on the window's thread in ProcessFilesCoreAsync (MainViewModel.cs) and in the failure path of MainViewModel.CaseWorkspace.cs: milliseconds, up to 0.5 s during a conversion, 2 s on a file of 5.8 GB not converted yet.
- Reads on the window's thread outside C10: SessionScope and AdScope (MainViewModel.Exports.cs, up to 50,000 events, 0.5 s), ExportPdfReport (MainViewModel.cs).
- DashboardView.xaml: the tiles show 0 until the totals are known (0.4 s for 1,000,000 events).
- Guide and changelog: one conversion in the background after the update; version 1.0.0 shows empty pages on a converted database (cases are not touched).
KEY FILES: LogAnalyzer.App/ViewModels/{PageReader,MainViewModel.Reload}.cs, LogAnalyzer.Infrastructure/Services/{DatabaseService,BlockTable,RowBlocks,LikePattern,WriteTurn}.cs, LogAnalyzer.Core/Interfaces/IDatabaseService.cs
VERIFICATION (Linux container, 4 processors): LogAnalyzer.App.Tests 1767 passed, 331 failed, all on the list of known Linux failures; LogAnalyzer.UI.Tests 965 passed, 13 failed, all on the list; its 7 database tests that need DPAPI pass in a scratch copy with a stand-in.
UNVERIFIED: a real window and dispatcher, DPAPI, NTFS and all times on Windows; real logs (measured with made-up events: 981 characters of text and 1.9 KB of XML each).
MEASURED BEFORE (one search = events + timeline, count + first page): 150,000 events: import 17.1 s, no-hit search 19.9 s, start 7.5 s CPU; 1,000,000: import 113 s, no-hit search 115 s, start 44 s CPU, 5.8 GB.
MEASURED AFTER: 1,000,000 events: one page of a search 0.5-0.7 s (1.4-1.9 s with two processors), start 0.04 s, import 17.7 s, file 300 MB. Conversion of 1,000,000 events of 1.0.0: 75 + 30 s and 11 s of compaction in the background, 5.8 GB -> 298 MB.
