# Usage: M4B step B.4, owners and residents in the bot

Record for the pull request from `feat/R-0021-bot-residents` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the whole Claude Code session, less the part recorded in `2026-12-29-readme-and-client-caching.md`.

```text
Usage:
  Task: R-0021 / M4B step B.4, owner and resident flows in the bot · Type: feature · Size: not planned → L
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6; no subagents
  Size changes: none
  Tokens: input 1,027,079 (cache writes 1,026,951) · output 128,057 · cached 16,377,380 · Source: tool (without this record and opening the pull request)
  Cost: unknown · Duration: 2026-12-29 03:04 to 05:18 UTC, the other pull request and waits for the integration suites included
  Rework: review rounds: 0 · Outcome: open
```

- Requests: 67 model responses, a few of them for checking and opening the other pull request.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
