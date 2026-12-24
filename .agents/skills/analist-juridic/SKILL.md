---
name: analist-juridic
description: "Analiză juridică RO/UE pe texte oficiale - „e legal să”, „ce spune legea”, „are dreptul”, „forma în vigoare”, decizie CCR, hotărâre CJUE, RIL, GDPR, conformitate cu legea, link legislatie.just.ro sau EUR-Lex; și întrebări de viață - concediere, amendă, chirie, moștenire, datorii, executare silită, retur, produs defect, primărie care nu răspunde, pensie, abonament scumpit. Nu pentru simpla căutare pe internet fără întrebare juridică (surse-web), nu pentru redactarea unui document (document-uman). Lucrează doar pe texte oficiale deschise în sesiune (legislatie.just.ro, ccr.ro, iccj.ro, EUR-Lex/Cellar, jurisprudența CJUE) sau pe copii locale cu hash SHA-256, niciodată din memorie; sursă ilizibilă = pistă neverificată, nu citare. Răspuns scurt cu termenul și data sigură sau Legal Memo cu registru de citări, grade A-D și argument contrar; scripturi testate de captură pe dată, căutare de acte și decizii, calcul de termene și validare."
---

<!-- generated-by: 30_SCRIPTS/skills/build_skill_pointers.py; do not edit. source-sha256: 6fcfd2ee89d2a6c7069b6a67839ee2f2d800eec5f1c6cc9970eaedc4fe1b7952 -->

# analist-juridic (pointer)

Source of truth: `.claude/skills/analist-juridic/SKILL.md`, read it before acting. This file only points to it.

Paths are relative to the repository root, and the files that skill mentions (references, scripts, data)
are under `.claude/skills/analist-juridic/`. If the source is not there, say the skill is unavailable instead of
working from this summary.

## Tool names used in that file

| It says | Here |
|---|---|
| Skill tool, `/name` | open that skill's SKILL.md and follow it |
| `Read`, `Grep`, `Glob` | your file reading and search tools |
| `Write`, `Edit` | your file editing or patch tool |
| `Bash`, `PowerShell` | your shell tool |
| `Agent` or `Task` tool, subagent | your helper agent tool, when you have one |
| `WebSearch`, `WebFetch` | your web tools |
| `AskUserQuestion` | ask the owner in the chat |
| `TodoWrite`, `TaskCreate` | your plan or to-do list |
| `mcp__server__tool`, `ToolSearch` | that tool of the MCP server `server`, if it is connected |

## Not available on this runtime

- Claude Code hooks do not run from this pointer: what a hook would do there, do by instruction.
- Claude subagent names (`vault-worker`, `vault-reviewer`, `Explore`) and model names (`opus`, `sonnet`, `haiku`, `fable`) are not yours: use your own helper agent and model tiers. Without a helper agent, do the step yourself and say it had no independent review.
- Needs network access to the official legal sites, or local copies of the acts.
- Some folders it names exist on one PC only.
