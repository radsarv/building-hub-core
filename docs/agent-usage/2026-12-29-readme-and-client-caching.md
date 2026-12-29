# Usage: README for the first release, cache rule of the nginx example

Record for the pull request from `docs/R-0019-readme-and-client-caching` (handbook AGT-15, `agents.accounting`).
Measured with `build/tools/TokenUsage.cs` over the part of a Claude Code session that did the work; the session also worked on M4B step B.4, which is not counted here.

```text
Usage:
  Task: R-0019 / README and nginx example before v0.1.0 · Type: docs and fix · Size: not planned → S
  Planned with: claude-opus-5-6, effort not recorded
  Steps: part of one session, claude-opus-5-6; no subagents
  Size changes: none
  Tokens: input 79,354 (cache writes 79,334) · output 18,094 · cached 3,410,113 · Source: tool (from the request to the commit, without the wait for the full gate, this record and opening the pull request)
  Cost: unknown · Duration: 2026-12-29 03:11 to 03:16 UTC
  Rework: review rounds: 0 · Outcome: open
```

- Requests: 11 model responses.
- "input" is input the model processed anew (uncached input and prompt-cache writes); "cached" is prompt-cache reads.
