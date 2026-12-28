# Usage: M4 step 4.5, moved debts

Record for the pull request from `feat/R-0011-move-debts` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0011, R-0004 / M4 step 4.5, moved debts and the other side's debt status · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6, for all of it: domain, use cases, API, migrations on both engines, tests, requirements, plan, docs; no subagents
  Size changes: none
  Tokens: input 661,237 (cache writes 661,146) · output 102,352 · cached 7,893,579 · Source: tool (up to the end of the checks, before opening the pull request)
  Cost: unknown · Duration: 2026-12-28 06:11 to 09:09 UTC as the tool reports it, waits included
  Rework: review rounds: 0 · Outcome: open
```

- Requests: 48 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
