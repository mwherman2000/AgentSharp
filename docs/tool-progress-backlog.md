# Backlog: progress while a tool is running

Recorded 2026-12-03. Not started.

## Problem

A running tool shows nothing until it returns. `ask_answer_engine` is the main case: its web search
requests are not streamed, so a working request looks the same as a stalled one. For Claude, the
search call's time limit is the non-streaming one, 100 minutes with default settings.

The status line (`ToolInputStatusLine`) already covers waiting for the model and composing a tool
call, but not a tool that is running.

## Step 1: elapsed time and a shorter limit (small)

- Show `Running <tool>... 1m 12s` for any tool, from `AgentLoop.ExecuteToolCallsAsync`.
  - Start it after approval, so it never overwrites the prompt or counts the time spent deciding.
  - Stop it in a `finally`.
  - Leave it off for the sub-agent tool, which prints while it runs and can raise approval prompts.
- Give the `ask_answer_engine` search calls a shorter limit (perhaps 5 minutes), so a stalled call
  fails and the persona can carry on.

## Step 2: real progress from the provider (much larger)

Stream the search calls and show what is happening, such as the search query being run and the
size of the answer so far. Each provider needs its own parsing; check its search events against its
documentation first. Ollama already has two separate steps (search, then the local model's answer)
that could be reported without streaming.

# Backlog: `ask_answer_engine` realism and speed

Recorded 2026-12-03. Not started.

## Send only the query (realism, small)

Each request carries the fixed system prompt `Answer the user's question.` An everyday user types no
such line. Leave the system field out for every provider, including both Ollama paths. It is only a
few tokens, so this is not a speed change.

For reference, no persona prompt, conversation history, app tool list or project context is sent. The
query is written by the persona, which is the one way its knowledge can get into the test; the user
sees each query at the approval prompt.

## Speed options (each can change what the test finds)

No real call has been timed; measure first.

| Change | Trade-off |
|---|---|
| Lower Claude's search limit from 5 to 2 or 3 | Fewer sources, so a company might not surface |
| Lower the answer limit from 8,192 tokens | Long answers could be cut off, losing names near the end |
| Use a faster model | The test would be of a different model from the configured one |
