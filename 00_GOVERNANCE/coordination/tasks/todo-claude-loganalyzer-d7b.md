# todo-claude-loganalyzer-d7b
STATUS: DONE        UPDATED: 2026-12-22T21:50Z
TASK: LogAnalyzer wave 11, agent D7B: import of large event logs without waste, „Oprește importul”, the last database reads on the window's thread; the test of C10 that failed after minutes.
BRANCH / PR: team/mvp11-d7b / none (the main session merges)    BASE: 9b2625549
SPEC: brief-d7b.md, COMMON10.md and COMMON11.md of the main session (outside the repository)
DONE:
- 1 one file, several readers (PartedLog): parts of 1,000 records by position, each joined to the one before by the record in front of it; anything else = one reader goes on. Their number is LogParts.Readers (processors - 1, at most 4).
- 2 a description Windows does not have is asked once (EventDescriptions): per provider, id, version, qualifiers, and per provider when its texts cannot be opened. Which answers mean „not installed” is written at WindowsLogReader.Description.
- 3 the values of the event stand in the message when there is no description (EventValues, 600 characters, cut only between words).
- 4 „Oprește importul” (ImportRun, MainViewModel.Import.cs), progress by size and records, ClearDatabase and the folder search in the background, one SHA-256 per file instead of two.
- 5 the session report, STIX, MISP and the AD reports read in the background and hold the data (HoldDataForExport).
- 6 totals of the start page: „…” until counted, „—” when that failed.
- 7 The_status_line_about_the_totals…: the test, not the code. AuditHealth is one for the process; a failed audit entry of another test stays in front of the status line.
FOR OTHERS:
- MainViewModel.cs, ExportCsv with ScreenTable / SaveTableCsv: still reads and writes a whole table on the window's thread. HoldDataForExport is there for it.
- MainViewModel.CaseWorkspace.cs: ClearDatabase on the window's thread when a case fails to load.
- The stop acts between files while they are registered in the chain of custody (hash and copy), and at each record while they are read; stages 3 and 4 have no stop.
KEY FILES: LogAnalyzer.Infrastructure/Parsers/{PartedLog,EventDescriptions,EvtxParser}.cs, LogAnalyzer.App/ViewModels/{ImportRun,MainViewModel.Import,MainViewModel.Exports}.cs, eng/e2e/Invoke-CustomerRun.ps1
UNVERIFIED: everything that needs Windows: EventLogReader on a file with several readers, its answers about descriptions, the button in the real window, the times. The customer run measures them (lines LARGE-LOG) and presses the button.
WATCH: a reader goes to its next part with Seek(Begin, position), as decided in brief-c7. If Windows walks to a position from the first record, a log of 1,000,000 events pays for it at every part: the line „N poziționări” says it. The change would then be in WindowsLogReader.Seek alone (from where the reader stands, or by reading on).
VERIFICATION (Linux container, 4 processors, final build): the affected classes of LogAnalyzer.App.Tests 487 passed, 17 failed, all on the list of known Linux failures; those of LogAnalyzer.UI.Tests 317 passed, 1 failed, on the list; 10 deliberate breaks of PartedLog and EventDescriptions, all caught; the script parses and its C# compiles as version 5.
