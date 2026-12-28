# Usage: M4 step 4.4, balances left behind

Record for the pull request from `feat/R-0011-balances-left-behind` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0011 / M4 step 4.4, balances left behind · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6, for all of it: domain, use cases, API, migrations on both engines, tests, requirements, plan, docs; no subagents
  Size changes: none
  Tokens: input 503,785 (cache writes 503,696) · output 87,855 · cached 7,903,008 · Source: tool (up to the end of the checks, before opening the pull request)
  Cost: unknown · Duration: 2026-12-28 01:53 to 04:25 UTC as the tool reports it, waits included
  Rework: review rounds: 0 · Outcome: open
```

- Requests: 46 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
