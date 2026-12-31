# Usage: M5 statement of a tenure (step 5.3)

Record for the pull request from `feat/R-0014-tenure-statement` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0014, R-0006, R-0004 / M5 step 5.3, statement of a tenure · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6: read the plan and the prototypes, write the statement, its texts and files, replace the renderer, test on both engines; no subagents
  Size changes: none
  Tokens: input 807,588 (cache writes 807,433) · output 98,511 · cached 13,758,845 · Source: tool (up to the last test runs, before the pull request)
  Cost: unknown · Duration: 2026-12-31 06:49 to 09:23 UTC as the tool reports it, waits for tests and for the shared CPU queue included
  Rework: texts not found because their resource was named after another type; wrong expectations in new integration tests, corrected in several runs; brackets in Persian notes on English pages, found while reviewing the images; review rounds: 0 · Outcome: open
```

- Requests: 72 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
