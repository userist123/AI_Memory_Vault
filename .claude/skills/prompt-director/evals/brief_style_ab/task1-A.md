# TASK PROMPT

**Objective**: Add a word-frequency helper to the project so the report script can use it.

**Context**: Python 3 project in the current directory. Only touch the files named below.

**Verified state**: The directory is empty except for this brief's inputs. No `textstats.py` exists yet.

**Steps**
1. Create `textstats.py` with a function `word_freq(text)` that returns a dict mapping each word to how many times it appears. Words should be compared in lowercase and punctuation should be ignored, and apostrophes inside words (like "don't") should be kept as part of the word. An empty text gives an empty dict.
2. Create `test_textstats.py` with at least three tests for it, including the empty case and the apostrophe case, and make sure they pass with `python -m pytest`.
   Acceptance: `python -m pytest test_textstats.py` exits 0.

**Output format**: Reply with one line saying it is done.
