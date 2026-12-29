# Usage: no-cache for index.html, demo menu in the plan

Record for the pull request from `fix/R-0019-index-no-cache-demo-plan` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0019 / no-cache for index.html; demo menu planned in M7 · Type: fix and docs · Size: not planned → S
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6; no subagents
  Size changes: none
  Tokens: input 128,972 (cache writes 128,927) · output 16,984 · cached 2,540,574 · Source: tool (from the request to this record, without the rest of the checks and opening the pull request)
  Cost: unknown · Duration: 2026-12-29 07:21 to 2026-12-29 08:32 UTC, 1 h 10 min (session time, waits included)
  Rework: review rounds: 0 · Outcome: open
```

- Requests: 22 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
