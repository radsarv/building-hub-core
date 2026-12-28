# Usage: M4B step B.1, spike on callbacks, edits, files and rate limits of Bale

Record for the pull request from `docs/R-0021-bale-spike-callbacks-files` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the Claude Code session that did the work.

```text
Usage:
  Task: R-0021 / M4B step B.1, spike with a live Bale test bot · Type: research · Size: not planned → S
  Planned with: claude-opus-5-6, effort not recorded
  Steps: one session, claude-opus-5-6, for all of it: reference, probe, two live runs with the owner, findings, plan; no subagents
  Size changes: none
  Tokens: input 224,298 (cache writes 224,255) · output 25,642 · cached 2,111,443 · Source: tool (up to the findings, before the last push and opening the pull request)
  Cost: unknown · Duration: 2026-12-28 12:51 to 18:18 UTC, waits for the test bot included
  Rework: review rounds: 0 · Outcome: open
```

- Requests: 21 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
