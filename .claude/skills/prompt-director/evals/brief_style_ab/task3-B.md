# TASK PROMPT

**Objective**: Summarise `sales.csv` as JSON for the dashboard.

**Context**: The current directory has `sales.csv` with columns region, product, units, unit_price.

**Steps**
1. Read `sales.csv`.
2. Compute revenue for each row as units times unit_price.
3. Sum the revenue of all rows into total_revenue. Round it to 2 decimals.
4. Sum the revenue of each region into by_region. Round each value to 2 decimals.
5. Count the data rows (not the header) into row_count.
6. Find the region with the highest revenue and name it top_region.
7. Write `summary.json` with exactly 4 keys: `total_revenue`, `row_count`, `by_region`, `top_region`.
8. Check that `summary.json` parses as JSON.

**Output format**: Reply with the path of `summary.json`.
