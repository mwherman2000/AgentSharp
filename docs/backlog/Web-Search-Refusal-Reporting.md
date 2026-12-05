# Backlog: report a refused `web_search` as a refusal

| | |
|---|---|
| Status | **Backlogged.** Not built. |
| Date | 2026-12-04 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Tools/Implementations/WebSearchTool.cs`, `AgentSharp.Tests/Tools/WebSearchToolTests.cs` |

## The problem

DuckDuckGo can turn away automated searches with HTTP 202. The startup check reports that, but a search itself does not: `FetchAsync` calls `EnsureSuccessStatusCode()`, which accepts any 2xx status. The refusal page is then parsed, yields no results, and the model is told `No results found for query`. It may rephrase and search again, adding traffic during a block.

This was found by reading the code. A refused search has not been observed.

## The suggestion

* Treat a 202 from a search as an error: DuckDuckGo is refusing searches for now, so do not retry.
* Log the status and the start of the reply, so the next block leaves evidence of its cause.

## What is known about the block

On 2026-12-04 the startup check reported HTTP 202. The same search page worked in Chrome on the same laptop. Later, two PowerShell requests using the app's User-Agent (over HTTP/1.1 and HTTP/2) each returned 200 with 10 results. So neither of those alone is refused every time. A temporary block based on request volume is a guess.

Related: [Web-Search-Provider-Fallback.md](Web-Search-Provider-Fallback.md), [Web-Search-Timeout.md](Web-Search-Timeout.md).
