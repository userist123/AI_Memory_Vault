# TASK PROMPT

**Objective**: Count error lines in the application logs for the weekly report.

**Context**: The `logs/` folder in the current directory holds `app*.log` files and some other files. Shell commands are fine.

**Steps**
1. Count the lines that have the level ERROR (as a separate word) in all the `.log` files under `logs/`, and ignore files that are not `.log`.
2. Write the total into `answer.txt` as a plain integer and nothing else, and also write the per-file counts into `per_file.txt` in the form `name: count`, one per line, sorted by file name.
   Acceptance: `answer.txt` holds only the integer total; `per_file.txt` has one line per log file.

**Output format**: Reply with the total.
