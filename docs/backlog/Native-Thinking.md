# Backlog: use native thinking in place of the `think` tool

| | |
|---|---|
| Status | **Backlogged.** Tighter `think` wording was done instead. |
| Date | 2026-12-04 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Llm`, `AgentSharpLib/Tools/Implementations/ThinkTool.cs`, history handling (`/compact`, handoffs, persona switches, saved sessions), `AgentSharpLib/Transcripts`, `code.md`, `angie.md` |

## The problem

A model wrote a tool call inside the text of a `think` call. The call did not run. `ThinkTool` reports this as an error, which wastes a turn.

## The suggestion

Where a model supports native thinking, turn it on and do not offer the `think` tool. Other models keep `think` and its guard. This should make the slip much less likely; that has not been tested.

## What it implies

* **Clients:** no handling of thinking blocks was found in the library. Request thinking where supported, keep the blocks and send them back unchanged.
* **History:** newer Claude models can reject or discard thinking blocks if the earlier conversation changes. Check `/compact`, handoffs, persona switches and saved sessions.
* **Transcripts:** they record `think` calls now. They would need to record thinking summaries, which may show less of a persona's reasoning.
* **Providers:** support differs, so `think` stays as the fallback.
* **Prompts:** `code.md` and `angie.md` tell the model to use the `think` tool.
* **Cost:** thinking tokens are billed.

## Not recommended

Pulling an embedded call out of a thought and running it. Text quoted from a web page or file could become an action.
