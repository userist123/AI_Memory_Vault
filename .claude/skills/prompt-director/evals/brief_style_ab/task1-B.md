# TASK PROMPT

**Objective**: Add a word-frequency helper to the project so the report script can use it.

**Context**: Python 3 project in the current directory. Touch only `textstats.py` and `test_textstats.py`.

**Steps**
1. Create `textstats.py`. Define `word_freq(text)` in it.
2. Make `word_freq(text)` return a dict that maps each word to its count.
3. Convert each word to lowercase before you count it.
4. Remove punctuation from each word, but keep an apostrophe inside a word ("don't" stays "don't").
5. If `text` is empty, return `{}`.
6. Create `test_textstats.py` with at least 3 tests: one empty text, one apostrophe word, one mixed-case sentence.
7. Run `python -m pytest test_textstats.py`. Expected: exit code 0.

**Output format**: Reply with one line saying it is done.
