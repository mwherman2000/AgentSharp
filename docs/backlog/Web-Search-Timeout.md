# Backlog: longer `web_search` timeout

| | |
|---|---|
| Status | **Backlogged.** Retry-once and a limit on concurrent searches were built instead. |
| Date | 2026-12-04 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Tools/Implementations/WebSearchTool.cs` |

## The idea

Raise the `web_search` request timeout from 15 seconds to 30.

## Why it waits

It is a simple change, but it only helps if DuckDuckGo is slow to respond. The timeouts seen so far may be throttling (not confirmed), which is addressed by:

* retrying a timed-out search once, after a random delay of 1 to 3 seconds;
* running at most 3 searches at once across all agents.

## When to take it up

If searches still often report `Request timed out (15s), twice.` with those two changes in place.
