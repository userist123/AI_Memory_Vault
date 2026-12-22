# todo-claude-loganalyzer-d7a
STATUS: IN_PROGRESS (code complete, the proof on Windows is open)        UPDATED: 2026-12-22T21:48Z
TASK: LogAnalyzer wave 10, agent D7A: the investigation reads logs with the engine (LogAnalyzer.Motor), the self-test runs it, tests for Windows.
BRANCH / PR: team/mvp10-c7 / none (the main session merges)    BASE: aaafa210c
SPEC: brief-d7a.md, brief-c7.md, the contract in brief-c6.md, COMMON10.md and COMMON11.md of the main session (outside the repository)
DONE:
- d46ec34cf parser: engine first, the Windows reader from the first thing the engine cannot give, nothing twice, a note in the result; one place makes the event from either reader.
- Host: any unexpected error of the start means "not started"; groups switched off in the own token become deny-only too.
- b7d1e4a91 self-test step "motor" on a built-in synthetic log (EvtxTestLog writes it): OK, NOTE (no engine in this version, or the station refuses it) or FAIL.
- 6dca6fade MotorWindowsTests, run only with LA_MOTOR_EXE = full path of LogAnalyzer.Motor.exe.
NEXT (in order):
1. Package job: build with LaMotorPath, set LA_MOTOR_EXE for the Dfir tests, ask the self-test report for a line that matches `^OK\s+motor ` (D7C).
2. Read the first run of MotorWindowsTests on Windows: a difference names the log, the record and the field.
3. ParseResult (LogAnalyzer.Dfir.Core/Model/Analysis.cs) gets a field for the reader; until then no note = the engine read the log.
4. The counts of missing sources (InvestigationReportPdf, HomeBuilder, InvestigationCasePage, InvestigationViewModel) leave out gaps with Status Success: the notes about the reader have it.
5. docs/dfir/PARSER_CONTRACT.md still names EvtxParser 1.0; it is 1.1.
BLOCKERS / OWNER QUESTIONS:
- none
KEY FILES (in 02_PRODUCT/projects/workspaces/loganalyzer-dfir): LogAnalyzer.Dfir.Windows/Parsers/{EvtxParser,EvtxRecords}.cs, LogAnalyzer.Dfir.Windows/Investigation/{SelfTest,MotorSelfTest}.cs,
LogAnalyzer.Dfir.Core/Motor/MotorProcess.cs, LogAnalyzer.Dfir.Tests/{EvtxMotorTests,MotorSelfTestTests,MotorWindowsTests,EvtxTestLog}.cs
VERIFICATION SO FAR (Linux container): the filtered classes that use the changed code show no failure outside the list of known Linux failures; the Linux build of the engine through the parser: 36 sample logs
(260 records) and a synthetic one (6,400), no interruption; 241 of the 260 against reference output made on Windows: same values, apart from what the reference itself rewrites (the %%nnnn codes translated, the
time of Sysmon events taken from UtcTime) and the letter case of GUIDs in four logs (the engine writes small letters, the reference capitals: the version of Windows decides, see D6).
UNVERIFIED: everything that needs Windows (sandbox, EventLogReader next to the engine, texts of events, times).
