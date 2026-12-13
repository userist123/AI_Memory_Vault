# TASK PROMPT

**Objective**: `inventory.py` has bugs that make the stock report wrong. Fix them.

**Context**: Python 3, one file: `inventory.py`. Do not rename functions or change signatures. Edit no other file.

**Steps**
1. Open `inventory.py`.
2. For each function, compare its code with its docstring.
3. If the code does not do what the docstring says, change the code. Keep the change small.
4. Check that `total_value([{"price": 2.0, "qty": 3}])` returns 6.0.
5. Reply with a list of the functions you changed and what was wrong in each.

**Acceptance**: all 3 functions behave as their docstrings say.
