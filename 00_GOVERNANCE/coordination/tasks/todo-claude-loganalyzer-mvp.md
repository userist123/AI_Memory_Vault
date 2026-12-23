# todo-claude-loganalyzer-mvp
STATUS: IN_PROGRESS        UPDATED: 2026-12-23T23:25:00Z
TASK: owner order 2026-12-21: bring LogAnalyzer to a sellable MVP (protected, working, installable, documented); on 2026-12-22 he asked for heavy commands in Rust,
a research of what each component lacks, a check of menu and options, and many parallel agents, with a pause whenever the 5-hour usage limit is hit.
BRANCH / PR: claude/project-thread-bp7mme / PR #446 (open) into `main`; it contains all of PR #370 (head e0f756996)    BASE: main f117fc1f5

## Done (W = 02_PRODUCT/projects/workspaces/loganalyzer-dfir)
- Waves 1-10: licensing LA2 (ECDSA P-256, offline), sealed audit, installer with signature checks, honest reports, real case bundle, session engines on named event
  fields, working database in compressed encrypted blocks, `LogAnalyzer.Motor` in Rust (own process without rights) for reading event logs, page „Setări”,
  import that can be stopped, masked outputs, 45 Sigma and 4 YARA rules of our own, customer and seller documents, demonstration case.
- Waves 11-19 and rounds three to nine: reviews R11-R18 and testers T1-T12 (first day of a buyer, a case from closing to reopening, small screen, keyboard); every
  finding is a row of `release-gate/findings-register.json` with commit and test.
- Round ten (12 agents, merged at e1987930b, then b5515a031 and 33c525d26): reviews R19 and testers T13-T15, 43 findings, all repaired. Two computers in one
  case are kept apart; the rules run again after a restart; nothing opens a path of the station that leads to another computer; no build path in the packages;
  the signing secrets only at a release tag, from the environment `loganalyzer-release`.
- Rounds eleven and twelve and the last look (reviews R20-R22, testers T16-T19), merged up to 7e19bd8bf: the rules and the two engines for rare events read all
  the events loaded, not the newest 50,000; a decision holds the prints of what the reviewer saw; figures of the newest events say so; grave rows come first;
  numbers do not follow the Windows region; the wheel over a text field no longer closes the program. After it only small repairs, without another reviewer:
  the title and the language of every PDF report, and pictures in the user guide.
- Afternoon of 2026-12-23 (owner's yes on the card): the abandoned SQLCipher library replaced by SQLite3 Multiple Ciphers 2.8.0 (87df135e9), read by R23 and R24;
  a decision follows its finding when the numbers move (R22B-1); first customer runs on a real Windows 11 desktop (GitHub `windows-11-arm`, the x64 package
  translated), whose findings W11-1 to W11-5 are repaired; R25 read those repairs, its eleven findings are repaired in bce49a83d;
  R26 (the last review) and D31 (the last reading of the documents) are repaired in 0b2e61719.
- Night of 2026-12-23: „prima instalare” of a stick is read from DEVPKEY 0065 (29f0ef77c); 0064 is the last installation. Found while writing 1.1.
- Version 1.1 (new sources of evidence) is written on a branch of its own with its own pull request (owner's yes on the card, 2026-12-23 22:35Z); 1.0.0 stays as it is.
- Register: 424 rows, 8 open, none critical or high, all for the owner. The 19 checks and the verdict: `SECURITY_AUDIT.md`.

## Verification
- Windows CI on bb37367cc: 12,351 tests passed, none failed; `enforce`, `boundaries`, `zero-regression-gate` and CodeQL green; three packages; customer runs without
  a problem on Windows Server and Windows 11. The run on the last commit of the branch decides for the packages.
- Measured on Windows Server 2025, 4 processors, 150,000 events (64 MB): import 49 s to 5.5-10.1 s (seven runs); the window frozen at a search 3.8 s to 0.0 s; engine against the
  Windows reader: 128 logs, 74,250 of 74,250 records identical; Security log of 15,579 records 0.04 s against 0.79 s.
- Two speed tests failed once on Windows (811b158d3): the build machine was thirty times slower for a moment and the tests counted the waiting too. The tests that limit
  pure computation now use `LogAnalyzer.Dfir.Tests/WorkClock.cs` (processor time of the thread); under 40 busy loops the old clock failed 9 of 44, the new one none.
- The Windows run of 9f6e57763 had four red tests of 12,358, repaired in 1dc138a2c: a wrong default in the new test of the USB dates; page 1 of the short report pushed over
  by one line when the report is made between midnight and two (both dates are written then); a speed test on the wall clock; a reader tested with a quarter of the
  patience of the product. The customer run on Windows 11 took a firewall text of the station for one of the application.
- Linux: the touched classes run at every merge; no failure outside the lists that need Windows. The truth is the Windows CI.
- `main` accepts a pull request only with the checks `boundaries` and `enforce` green. `enforce` runs the whole Python suite and two secret scans, and only on pull
  requests into `main`: it was red on #370 since November (rule catalog test) and had never run on this branch. Repaired here: catalog test follows constants (139 rules,
  139 contracts), the two new workflows are named in both README files, test passwords use the form that the scanner accepts, five old lines are listed by fingerprint.
- `Dependency audit` is red because of npm lock files of other projects; red on main too since 2026-12-14. Not part of this work.

## Owner items still open (list with steps: `W/docs/vanzare/LISTA_DE_LANSARE.md`, `DE_COMPLETAT_DE_FURNIZOR.md`)
Signed waiver or real-corpus run for 1.0.0; support contact; code-signing certificate and the protected environment; edition policy key; QuestPDF commercial
licence; jurist review of the EULA; trademark check; acceptance of the known limits; merge of PR #446 and closing of #370; visibility of the repository.

## Next
1. Read the Windows CI and the customer run of the last commit; packages for the owner come from that build run (artifacts `LogAnalyzer-<edition>-1.0.0-win-x64`).
2. The owner's answers (list above). Nothing else blocks 1.0.0.
3. Version 1.1 is written apart, locally (branch `team/v11-main`, not pushed: the owner was asked on a card where it should go). Its nine additions are joined and
   compile: computers reached from the station, the volume log of NTFS disks, driver prints of LOLDrivers, names of LOLRMM, two tables of counts, SRUM per program and
   day, Recall and accreditation date, deletion counts, traces remade by a Windows update, screens and camera history. Still to do: independent review, documents.
4. Kept out of both: stopping an import while the rules run, PDF/A, a qualified time stamp, MPLog, STIG V2R9, a high-contrast theme, sorting of 200,000 rows off the
   window thread.

## Key files
`W/SECURITY_AUDIT.md`, `W/release-gate/findings-register.json`, `W/CHANGELOG.md`, `W/docs/dfir/RELEASE_GATE.md`, `W/eng/e2e/Invoke-CustomerRun.ps1`,
`.github/workflows/loganalyzer-*.yml`.
