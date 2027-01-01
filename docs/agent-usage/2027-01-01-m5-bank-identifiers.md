# Usage: M5 bank identifiers of people (step 5.7)

Record for the pull request from `feat/R-0020-bank-identifiers` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0020 / M5 step 5.7, bank identifiers of people and their import · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6: read the plan, requirement, prototypes and neighbouring code, write the server side with tests and documents, run the gate on both engines; no subagents
  Size changes: none
  Tokens: input 668,397 (cache writes 668,319) · output 82,317 · cached 8,834,036 · Source: tool (up to the last checks, before the pull request)
  Cost: unknown · Duration: 2027-01-01 06:46 to 09:46 UTC as the tool reports it, waits for tests included
  Rework: texts for the codes of imported rows and the isolation test for endpoints that take a form, both found by the gate; the gate was stopped once for low memory and run again in groups; review rounds: 0 · Outcome: open
```

- Requests: 36 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
