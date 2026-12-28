# Usage: M4B step B.2, the rest of the messaging core

Record for the pull request from `feat/R-0021-messaging-core` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work and its one subagent.

```text
Usage:
  Task: R-0021 / M4B step B.2, messaging core and operations alerts · Type: feature · Size: not planned → M
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6, for all of it; one claude-haiku-5-5 subagent read Bale's reference
  Size changes: none
  Tokens: input 360,059 (cache writes 359,990) · output 71,054 · cached 7,083,371 · Source: tool (up to the finished test suites, before the last push and opening the pull request)
  Cost: unknown · Duration: 2026-12-28 18:39 to 19:52 UTC, waits for the integration suites included
  Rework: review rounds: 0 · Outcome: open
```

- Requests: 35 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
