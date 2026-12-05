# Backlog: follow up on failed tool calls

| | |
|---|---|
| Status | **Backlogged.** The clearer out-of-credit and refused-key messages were built; these were not. |
| Date | 2026-12-04 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Agent/AgentLoop.cs`, both apps' command handling and tool output, `andy.md` |

## Background

An `ask_answer_engine` call failed for lack of API credit. After `resume`, the model called the tool again with a different question and did not mention that the first one was never answered.

## Suggestions

1. **Persona rule:** have Andy rerun every failed test with the same inputs, or report it as not run.
2. **`/resume-failed` command:** ask the model to rerun the listed failed calls with the same inputs, or say why not. It would still go through approvals. Wait to see whether naming the failures is enough. Note that `/resume` already means `/load` in AgentLucyApp. A prompt the app generates needs a `PromptKind`.
3. **Shorter tool error line:** `Error: Tool 'ask_answer_engine' failed: {...JSON...}` still prints the raw provider error above the new message. Show one readable line there; keep the full error in the history.
4. **One-shot runs:** with `--prompt` there is no prompt to type `resume` into, so the message should not say to.

## Not recommended

A `/retry` that resends the last prompt: it would likely restart the whole task and repeat work already paid for.
