# Backlog: `/load` switching the provider and model without a restart

| | |
|---|---|
| Status | **Backlogged.** Not designed or built. |
| Date | 2026-12-09 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/AgentSession.cs` (`Llm`, `MaxTokens`, `MaxIterations` are get-only), `AgentSharpLib/AgentBuilder.cs`, `AgentSharpLib/Memory/SessionEnvironment.cs`, `AgentSharpApp/Ui/ReplHost.cs` (`/load`), `README.md` |

## What exists today

Every save records a `SessionEnvironment`: provider, model, max tokens, max iterations, both timeouts, the working directory, the tool list, and the REPL switches (sync mode, heartbeat, the three traces, debug autosave).

`/load` puts the switches back. When the saved provider or model differs from the running one, it asks whether to load anyway and carry on with the running ones (default No). The other fixed settings that differ are reported, not changed. To run under the saved provider and model, the user restarts with `--provider` and `--model`.

## The idea

Let `/load` switch to the saved provider and model itself, so a session resumes under the environment it was saved in without a restart.

## Why it is not simple

The provider client, model, max tokens, max iterations and timeouts are fixed when the process starts (`AgentSession.Llm`, `MaxTokens` and `MaxIterations` have no setters). Switching means rebuilding the session around a new client: the tools, approval gate, memory, usage totals, event wiring and the REPL's hooks all hold references to the current one.

## Questions to settle first

* Should it switch silently, or prompt (the owner was unsure about switching on its own)?
* The API key and base URL are not saved with a session (and should not be). Where do they come from for the other provider?
* What if the saved model no longer exists, or the other provider has no key configured?
* Does `/status`, the transcript and the token count carry on across the switch (`SessionUsage` spans providers)?
