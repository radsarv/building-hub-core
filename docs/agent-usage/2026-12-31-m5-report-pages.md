# Usage: M5 pages of the reports and statements (step 5.5)

Record for the pull request from `feat/R-0014-reports-pages` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0014, R-0028 / M5 step 5.5, pages of the reports and statements · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6: read the plan and the prototypes, write the pages and their tests, check them in a headless browser, run the gate on both engines; no subagents
  Size changes: none
  Tokens: input 1,400,786 (cache writes 1,400,657) · output 177,872 · cached 16,593,813 · Source: tool (up to the last test runs, before the pull request)
  Cost: unknown · Duration: 2026-12-31 17:54 to 21:29 UTC as the tool reports it, waits for tests and for the shared CPU queue included
  Rework: tables were printed as on a phone, found in the browser check; the PostgreSQL suite lost its database during the first run, and its failed classes were run again; the timed PDF test failed next to the other tests and now runs alone; review rounds: 0 · Outcome: open
```

- Requests: 69 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
