# Usage: M5 periods and ledger reports (step 5.1)

Record for the pull request from `feat/R-0014-ledger-reports` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0014, R-0012, R-0004, R-0019 / M5 step 5.1, periods and ledger reports · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6: read the plan and the ledger, write the period calendar, the reports and their endpoints, test them on both engines, measure them under load; no subagents
  Size changes: none
  Tokens: input 565,902 (cache writes 565,792) · output 111,153 · cached 11,138,198 · Source: tool (up to the last test runs, before committing)
  Cost: unknown · Duration: 2026-12-29 19:49 to 22:17 UTC as the tool reports it, waits for tests included
  Rework: order of a past manager's terms, found in the self-review; the load model and the isolation of the load test; review rounds: 0 · Outcome: open
```

- Requests: 57 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
