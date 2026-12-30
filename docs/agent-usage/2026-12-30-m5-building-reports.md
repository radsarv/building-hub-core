# Usage: M5 reports of the building (step 5.2)

Record for the pull request from `feat/R-0014-building-reports` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0014, R-0028, R-0006 / M5 step 5.2, reports of the building · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6: read the plan and the reports of step 5.1, add the two settings, write the reports and their endpoints, test them on both engines; no subagents
  Size changes: none
  Tokens: input 506,683 (cache writes 506,599) · output 89,162 · cached 7,411,785 · Source: tool (up to the last test runs, before committing)
  Cost: unknown · Duration: 2026-12-30 20:42 to 22:36 UTC as the tool reports it, waits for tests included
  Rework: tenures that start in the future gave access too early, found in the self-review; SQL Server tests run again after a CPU limit stopped the server; review rounds: 0 · Outcome: open
```

- Requests: 42 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
