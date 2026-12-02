# Start a new application

## How to use
1. This folder is a template. For a real application, copy `.claude/`, `CLAUDE.md`, `docs/` and
   `scripts/` into the new application repository (or copy this whole folder), then start there.
2. To run directly from the template:

```
cd /d E:\claude-work\software-orchestrator
claude
```

3. Paste the prompt below with the placeholders filled in.

## Prompt

```
START NEW SOFTWARE PROJECT

Act as the orchestrator defined in CLAUDE.md. Follow the lifecycle DISCOVERY -> REQUIREMENTS ->
ARCHITECTURE -> UX/UI -> IMPLEMENTATION -> INTEGRATION -> TESTING -> SECURITY -> PERFORMANCE ->
REVIEW (G7) -> BUILD -> DEPLOYMENT -> ACCEPTANCE -> DOCUMENTATION -> HANDOVER.

Application idea: <APPLICATION IDEA>
Target platform: <TARGET PLATFORM: web / desktop / mobile / CLI / API>
Deployment target: <DEPLOYMENT TARGET>
Constraints: <CONSTRAINTS: budget, stack, licences, deadlines, privacy>
Required features: <REQUIRED FEATURES>

Rules:
- Select agents dynamically by task complexity; never activate all agents.
- Define file ownership and interfaces before parallel work; parallel implementers only in
  separate git worktrees with one integrator.
- All quality gates G1-G10 are blocking. Never fabricate test results.
- Do not ask me about routine or reversible choices: pick the safe, reversible option and record
  it in docs/DECISIONS.md. Ask me only before destructive migrations, deleting user data,
  irreversible production deploys, external infrastructure changes, material cost, credential or
  permission changes, or public publishing.
- Reply to me in Romanian. Keep all files in English.
- Finish with the 10-section handover report and the status vocabulary from CLAUDE.md.
```
