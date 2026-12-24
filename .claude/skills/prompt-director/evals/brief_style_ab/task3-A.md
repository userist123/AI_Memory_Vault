# TASK PROMPT

**Objective**: Summarise `sales.csv` as JSON for the dashboard.

**Context**: Current directory contains `sales.csv` with columns region, product, units, unit_price. Any tool may be used.

**Steps**
1. Read `sales.csv` and compute the revenue (units times unit_price) per region, and the overall total revenue and the number of rows.
2. Write the result to `summary.json` as an object with exactly these keys: `total_revenue` (number, rounded to 2 decimals), `row_count` (integer), `by_region` (object mapping region name to revenue rounded to 2 decimals), and `top_region` (the region name with the highest revenue).
   Acceptance: `summary.json` parses as JSON and has exactly those four keys.

**Output format**: Reply with the path of the file.
