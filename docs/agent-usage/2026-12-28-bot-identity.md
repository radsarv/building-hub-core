# Usage: M4B step B.3, identity in the bot

Record for the pull request from `feat/R-0021-bot-identity` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0021 / M4B step B.3, identity in the bot · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6, for all of it; no subagents
  Size changes: none
  Tokens: input 632,450 (cache writes 632,350) · output 121,540 · cached 11,821,937 · Source: tool (up to the finished test suites, before the last push and opening the pull request)
  Cost: unknown · Duration: 2026-12-28 20:01 to 21:43 UTC, waits for the integration suites included
  Rework: review rounds: 0 · Outcome: open
```

- Requests: 53 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
