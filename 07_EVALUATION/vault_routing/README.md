# Vault routing — direct-route resolution, measured

Produced by `python 30_SCRIPTS/routing/measure_route_resolution.py --out 07_EVALUATION/vault_routing/route_resolution.json`
on the commit in the JSON (branch of PR #447), as the owner so policy hides nothing. The run takes about ten minutes.
The table is of 2026-12-23. The work questions below it were measured on 2026-10-30 and not since.

| Measure | Value |
|---|---:|
| Routes (files reachable by `vault://`) | 4960 |
| Domains (`04_CONFIG/vault_domains.yaml`, `expand: subdirs` included) | 130 (`expand: subdirs` adds one domain per sub-directory). `VAULT_STATE.md` states the current count and a test checks it |
| `vault_resolve(uri)` returns that route | 4960 / 4960 |
| `vault_resolve(<last slug segment>)` returns that route | 4413 / 4960 (89.0%) |
| … returns AMBIGUOUS (name shared by several files) | 547 (readme 137, agent 22, current 11, …); the requested file is among the top 5 candidates for 388 |
| … RESOLVED to a different file | **0** |

What this does and does not show:

- Every routed file has a direct route, and a name never silently resolves to the wrong file: shared names
  (README, CURRENT, AGENT) come back AMBIGUOUS with candidates, and the full URI always resolves.
- It does not measure topical questions. `vault_resolve` matches names, titles, aliases, headings and domain
  keywords; it does not read note bodies. Put through `vault_resolve`, the 20 work questions in
  `07_EVALUATION/memory_usage/work_queries.json` returned their `source_file` 0/20 times, at top-1 and in the top 5.
  Those questions are about topics, and the file a task is listed in is not where its answer lives.
  Content questions remain `memory_search` / `vault_search`, whose measured quality is in `VAULT_STATE.md` §5.
- Ambiguous names with the requested file outside the top 5 candidates: 159 (mostly `readme`).
  `vault_list(<domain>)` or the full URI reaches them.
