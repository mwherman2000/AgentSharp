# Benchmark: the Dan Martell GTM report runs

Andy Pando, outside-in GTM report for Martell Growth Solutions Inc. (DBA Dan Martell, danmartell.com).
Runs on 2026-12-18, model `claude-sonnet-5`, AgentSharp at commits `b76b40a` to `62e7a26`.

## 1. Purpose and scope

The same task was run twice: build a Comprehensive Outside-In GTM Perspective from web research and browser-saved pages (4 in the first run, 17 sources by the end of the second), using the ABSEZ report and script as the template, plus Appendix A (Backgrounder) and Appendix B (AI Discoverability).

The first run overflowed its context and produced no report. Between the runs, the reading and searching tools were reworked. This document measures what changed in cost, size, time and evidence completeness. It does **not** grade the report's content: nobody has compared the two reports' findings, and the first run never produced one.

## 2. The runs

| | Run 1 (baseline) | Run 2, leg A | Run 2, leg B |
|---|---|---|---|
| When | ended 00:58 (start not recorded) | 01:54-02:38 | 02:46-03:14 |
| What | research, then overflow | research and build the report | add 17 more sources, rebuild |
| Result | **failed**, no report | report built (.docx, .pdf, script) | report extended to 41 sources |
| Final context | about 1.1M tokens (overflow) | 308,286 (30%) | 546,491 (54%) |
| Count source | provider's error message | provider's count | provider's count |
| Messages / turns | 51 / 4 | 71 / 2 at save | 215 / 7 at save |
| Elapsed | not recorded | 44m 35s | 28m 11s |

Run 1 has no recorded token usage: the session files from before 2026-12-18 02:38 carry no provider count, and the session counters were not saved. Its only hard figure is the provider's overflow message (1,098,554 tokens against a 1,000,000 limit). Its saved list entry (912,623 tokens, 91%) is an estimate and was about 20% low.

## 3. Results

### 3.1 Context footprint

| Source of the context | Run 1 | Run 2, leg A (at save) | Run 2, leg B (at save) |
|---|---|---|---|
| Tool results | 98% | 79% | 78% |
| Biggest single result | grep, 1,701,693 chars (77% of the context) | read_file, 47,300 chars (7%) | read_file, 58,177 chars (5%) |
| Tool calls (the assistant's own inputs) | 0% | 21% | 21% |

The first run's context was one grep result. That single call returned 1.7M characters because it printed whole lines of minified CSS from a raw LinkedIn HTML file; 95% of that file sits in 45 lines. In run 2 the largest result is a converted page and no tool call returns more than 6% of the context.

### 3.2 Tokens and cache

| | Leg A (whole run) | Leg B (since restart) |
|---|---|---|
| Uncached input | 66 | 136 |
| Cache written | 1,029,860 | 539,031 |
| Cache read | 4,874,047 | 30,255,238 |
| Output | 137,672 | 118,090 |
| Cache hit rate | 83% | 98% |
| Session total | 6,412,673 | 30,912,495 |
| Model requests | not counted | 68 |

Leg A's session total is 371,028 tokens above the sum of the main loop's four counters (6,041,645). The likely source is the three `ask_answer_engine` calls, each of which runs its own search conversation. Leg B made no such call, and its two totals match exactly, which supports that reading. The breakdown by call was not measured.

**Price-weighted size.** If cache writes cost 1.25 times and cache reads 0.1 times the base input rate, and output 5 times (typical ratios for this provider; confirm for the model and plan in use), the runs weigh in input-token equivalents as follows:

| | Input side | Output side | Total |
|---|---|---|---|
| Leg A | 1,774,796 | 688,360 | about 2.46M |
| Leg B | 3,699,449 | 590,450 | about 4.29M |

Without the caching, leg B's 30.8M input tokens would have been billed at the full rate. At these ratios, caching cut its input side by about 88%.

### 3.3 Time

Leg B, 68 model requests and 85 tool calls over 27 minutes:

| Where the time went | Time | Share |
|---|---|---|
| Waiting for the model to start answering | 16m 58s | 63% |
| Tools | 37s | 2% |
| Everything else (streaming the answer, the user, rendering) | about 9m | 35% |

The longest single model wait was 1m 33s, with the context at about 450K tokens. Average time to first token was about 15 seconds. The run is bound by the model, not the tools. No tool averaged over 1 second (slowest single call: `run_shell`, 4s).

### 3.4 What each saved page costs

Measured with the current `read_file` on the 13 saved pages used in leg B. Tokens are the characters divided by 2.5, the estimator's rule for tool content; the provider's count ran 1.07 to 1.10 times higher.

| Page | Raw HTML | Converted | Tokens |
|---|---|---|---|
| Winning by Design | 396 KB | 58,177 chars | 23,300 |
| Sam Gaudet (LinkedIn) | 3.9 MB | 42,195 | 16,900 |
| SaaS Academy Reviews | 896 KB | 39,790 | 15,900 |
| Dan Martell (LinkedIn) | 2.9 MB | 39,186 | 15,700 |
| AAE Speakers Bureau | 91 KB | 37,821 | 15,100 |
| Renée Warren (LinkedIn) | 3.9 MB | 34,765 | 13,900 |
| LeadIQ | 111 KB | 21,719 | 8,700 |
| Glassdoor | 887 KB | 18,223 | 7,300 |
| Martell Media (LinkedIn) | 2.6 MB | 15,625 | 6,300 |
| Moira McFarlane (LinkedIn) | 3.6 MB | 13,517 | 5,400 |
| Tod Melnyk (LinkedIn) | 3.6 MB | 12,104 | 4,800 |
| Ann Hinrichs (LinkedIn) | 3.6 MB | 11,038 | 4,400 |
| Martell Advisory | 261 KB | 4,407 | 1,800 |
| **Total** | **28 MB** | **348,567** | **about 140,000** |

All 13 converted without errors. Raw size says little about cost: the 4 MB LinkedIn pages cost 5K to 17K tokens, the 91 KB speakers-bureau page costs 15K. Nine of the 13 pages were new in leg B; they come to about 92K tokens (about 100K corrected) of the 235K growth between the two `/status` snapshots (311,617 to 546,491). The rest is web fetches and the assistant's own edits and rebuilds. Which of the 13 were already in the loaded history was not checked, so the nine-page figure is approximate.

### 3.5 Evidence completeness

What the tools said they could not cover, counted from the results still in the context:

| | Run 1 | Leg A (at save) | Leg B (at save) |
|---|---|---|---|
| Images not captured | not tracked | 66 | 123 |
| Frames omitted (ads, tracking, hidden) | not tracked | 20 | 61 |
| Content frames not captured | not tracked | 0 | 1 |
| Failed tool calls | 3 (web_fetch) | 4 (web_fetch 3, think 1) | 6 (web_fetch 5, think 1) |
| Grep results not fully searched | not tracked | 0 | 0 |

The tools in run 1 did not report these gaps at all; in run 2 every omission is listed in the result. Most of the 123 images are LinkedIn profile photos. Whether the report states that images, logos and infographics were not read has not been checked.

## 4. What changed between the runs

| Change | Effect measured |
|---|---|
| `read_file` converts saved HTML to Markdown, with image links, iframe splicing and markup cleanup | Page conversions: LinkedIn about 40K to 9.8K tokens, Glassdoor 8.6K to 4.4K, Trustpilot 24.5K to 9.8K (during development). Word-coverage check: 0 visible words missing on three pages; LinkedIn's gaps were all hidden interface text. |
| `grep` returns complete, bounded, resumable results with a status line | 22 of 22 matching lines found in 24 pages, the largest 18.9K characters, against one 1.7M-character result before |
| Session files record the provider's token count | Session list now shows exact counts (310,908 for the 02:38 session) instead of estimates 20% low |
| `/status` shows context by source, largest results, tool and wait statistics, evidence gaps | Used for everything in this report |

Test suite: 800 tests, all passing.

## 5. Problems found

1. **A cold restart re-wrote the whole cache.** After the second `/load`, a new process read only 6,630 tokens from the cache and re-wrote 305,014, against 0 and 311,024 on the first load. The likely cause: the system prompt contains the current date and time to the minute (`SystemPromptBuilder.cs`, line 154), and the system prompt comes before the messages in the cache key. Within one process the prompt is stable (98% hit rate). Not confirmed by an experiment. Fixed after the benchmark: the prompt now carries the date only. The fix still needs a real restart-and-reload to show the cache hit.
2. **The "Last saved" row compares unrelated conversations.** After `/load` it reports the autosave of the conversation that was left, and the loaded conversation's messages count as "added since". Fixed after the benchmark: `/load` now records the loaded session as the last save (test added).
3. **The 03:14 save has a scaled token count, not an exact one** (`calibrated_tokens: 546,588`), although an exact count (546,491) had been taken a moment earlier. The likely cause: the provider's token-count request had a 10-second limit and a conversation this size probably exceeded it, so the failure was silent and the scaled count stayed. Not confirmed. After the benchmark the limit was raised to 60 seconds and `/save` and `/load` now say when the count is not exact.
4. **The context grows about 118K tokens per ingest prompt** in leg B. At that rate about four more such prompts fill the 1M window. No compaction was needed, but the margin is not large.

## 6. Limits of this comparison

- Not a controlled experiment. The tool code, the prompts and the task all changed between runs, and run 1 ended early.
- Run 1 has no token usage record, only the provider's overflow count and estimates.
- The two legs of run 2 are different workloads (build, then extend), so they should not be compared with each other.
- The price weights in section 3.2 are assumed, not read from a bill.
- The report content, its citations and its accuracy were not reviewed here.
- Page costs are from the current converter, not the exact build that ran each time.

## 7. Recommendations

1. Done after the benchmark, to verify: the date-only system prompt (a restart or `/load` within the same day should keep the cache), the "Last saved" fix, and the longer token-count limit with a visible warning.
2. Verify them in the next run: after a restart and `/load`, the first request's cache read should be close to the conversation size, not 6,630 tokens.
3. For large pages, read them in a `sub_agent` and return findings only, to keep the main context near 300K. Winning by Design alone is 23K tokens and the Renée Warren page (14K) was treated as out of scope after being read.
4. Warn when one converted page exceeds a set size, so the agent can choose between reading it fully and searching it.
5. Check that the report discloses the unread images and the frame that was not captured.
6. Repeat the benchmark with the same sources on a fixed build, recording `/status` at the start, after each prompt and at the end, so the runs can be compared like for like.

## Appendix: data sources

- Session files in `~/.agentsharp/sessions`: `andy-saved-2026-12-18_00-23-22-ADT`, `andy-shutdown-SIGHUP-2026-12-18_00-58-22-ADT` (run 1); `andy-saved-2026-12-18_02-38-09-ADT` (leg A); `andy-saved-2026-12-18_03-14-05-ADT` (leg B).
- `/status` output pasted after leg A, and the three `/status` records inside the leg B transcript (T1, T3, T6, in `andy-saved-2026-12-18_03-14-05-ADT.docx`).
- Context-by-source and evidence-gap figures for the saved sessions recomputed with the new analysis code on the saved messages (they are estimates from text, like the live rows).
- Per-page costs: the current `read_file` run over `AgentSharpApp/bin/Debug/net8.0/danmartell/*.html`.
- Report files: `DanMartell_Comprehensive_Outside-In_GTM_Perspective.docx` (254,407 bytes), `.pdf` (442,222), `build_report_danmartell.py` (126,974), as of 03:12.
