# TASK PROMPT

**Objective**: Count error lines in the application logs for the weekly report.

**Context**: The folder `logs/` holds `app*.log` files and other files. Shell commands are fine.

**Steps**
1. List the files in `logs/` whose name ends in `.log`. Ignore every other file.
2. For each file in the list, count the lines that contain the word ERROR.
3. Write each count to `per_file.txt` as `name: count` (for example `app1.log: 9`), one line per file, sorted by file name.
4. Add up all the counts.
5. Write the sum to `answer.txt` as a plain integer, with no other text.
6. Check that `answer.txt` holds only the integer.

**Output format**: Reply with the sum.
