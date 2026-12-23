# TASK PROMPT

**Objective**: `inventory.py` has bugs that make the stock report wrong. Fix them.

**Context**: Python 3, single file `inventory.py` in the current directory. Do not rename functions or change signatures. Do not edit anything else.

**Verified state**: Each function has a docstring that says what it should do. At least one of them does not do that at the moment.

**Steps**
1. Read `inventory.py` and compare each function with its docstring.
2. Fix every function that does not do what its docstring says, keeping the changes small.
   Acceptance: all three functions behave exactly as documented, for example `total_value([{"price": 2.0, "qty": 3}])` gives 6.0.

**Output format**: Reply with a short list of what you changed.
