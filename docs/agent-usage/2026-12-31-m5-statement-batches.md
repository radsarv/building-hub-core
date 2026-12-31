# Usage: M5 statements of all tenures (step 5.4)

Record for the pull request from `feat/R-0014-statement-batches` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0014, R-0022 / M5 step 5.4, statements of all tenures · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6: read the plan and the prototype, write the batches, their jobs and downloads, test on both engines; no subagents
  Size changes: none
  Tokens: input 617,944 (cache writes 617,872) · output 84,822 · cached 7,018,177 · Source: tool (up to the last test runs, before the pull request)
  Cost: unknown · Duration: 2026-12-31 13:55 to 16:00 UTC as the tool reports it, waits for tests and for the shared CPU queue included
  Rework: the zip wrote synchronously to the response, found by the tests; one wrong expectation in a new test; a measurement started with wrong options; review rounds: 0 · Outcome: open
```

- Requests: 36 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
