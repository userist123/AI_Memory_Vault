# todo-claude-loganalyzer-1.1
STATUS: IN_PROGRESS        UPDATED: 2026-12-24T01:45:00Z
TASK: LogAnalyzer 1.1, new sources of evidence, on a branch of its own with its own pull request (owner's yes on the card, 2026-12-23 22:35Z). 1.0.0 (PR #446) stays as it is.
BRANCH / PR: claude/loganalyzer-1.1 / PR #452, draft into `main`    BASE: 98507dd59, the head of PR #446. Until #446 is merged the pull request shows its changes too.

## Done (W = 02_PRODUCT/projects/workspaces/loganalyzer-dfir)
- Nine additions: computers reached from the station; the log of the NTFS volumes (letter, label, how long a stick was mounted, free space); prints of drivers from LOLDrivers;
  names of tools from LOLRMM; two tables of counts (logons, kinds of events); SRUM per program and day; Windows Recall and the accreditation date; what Windows counted as deleted, SDelete;
  what a Windows update remakes; screens, camera history, linked phones, taskbar, Office messages.
- Guide, annexes, changelog and version number (1.1.0) follow. No new library and no network call.
- First review: R27-R32, 47 findings, all repaired by seven workers. Second review: R33-R37, 17 findings, repaired by the main session in d9c3787c6; no third round (rule of two).
- Register: 490 rows, 8 open, none critical or high. `SECURITY_AUDIT.md`, section „Version 1.1”.

## Verification
- Linux: all classes at 03a8134cc (13,074 tests, every failure explained by the lack of Windows); after the last repairs the 358 touched classes (6,986 tests) and the 18 of the demonstration.
- First Windows CI (61db8073c): 13,199 tests passed, two failed (a pinned parser version; an answer that waited for the busy thread pool), `enforce` red for this very note, which was not on the
  list of plain documents. Four customer runs at e3751ca64: no problem; their PDF reports showed the camera history refused to administrators and an impossible record number. All repaired in 7992d9ea4.
- The proof of the camera history on a real Windows is the next customer run: read its PDF report.

## Left for 1.2 (all low)
R33-4, R33-5, R34-3, R35-4, R35-5, R36-4 (one line each in `SECURITY_AUDIT.md`); two sticks that take turns on the same day are told as unknown; 5,000 records 1006 with 1,000 files take 16 s.
Not read yet: the log of BitLocker management, `WebCacheV01.dat`, User Access Logging of servers.

## Next
1. Read the CI of the pull request once; repair what is red.
2. The owner merges #446 first, then this one. A release of 1.1 needs its own waiver or run on a real corpus and the tag `loganalyzer-v1.1.0`.

## Key files
`W/CHANGELOG.md`, `W/SECURITY_AUDIT.md`, `W/release-gate/findings-register.json`, `W/eng/data/*.py`, `W/docs/utilizare/GHID_DE_UTILIZARE.md`.
