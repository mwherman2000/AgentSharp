# AgentSharp

**AgentSharp** is a terminal-based AI coding agent for .NET, built around the same core architectural patterns as Claude Code: an agentic think → decide → execute → observe loop, a self-discovering tool registry, tiered safety/approval gates, project-context awareness, streaming LLM responses, and persistent memory/session state.

Point it at a project directory, give it a task in plain English, and it reads, edits, and runs commands in your codebase — asking for confirmation before anything destructive.

## Features

- **Multi-provider LLM support** — Anthropic (native API with prompt caching), OpenAI, xAI (Grok), Google Gemini, local Ollama models, and any OpenAI-compatible endpoint via `--base-url`.
- **Self-discovering tool registry** — file read/write/edit, directory listing, grep, shell execution, web fetch, sub-agent delegation, and memory tools all register themselves and declare a risk level.
- **Tiered safety model** — read-only tools run automatically, write tools run and log, and destructive operations (`rm -rf`, `sudo`, force pushes, etc., detected by a shell command classifier) always prompt for approval.
- **SSRF-hardened web fetch** — the web fetch tool blocks requests to private/internal network addresses.
- **Multi-agent orchestration** — the primary agent can delegate sub-tasks to sub-agents via a dedicated orchestrator and tool.
- **Persistent memory & sessions** — a per-project `MEMORY.md` shared by all personas, plus a `memory/<persona>/MEMORY.md` for each, carries facts and preferences across runs (the newest 20,000 characters of each go into the prompt); conversations can be saved and reloaded by session ID.
- **Streaming by default** — token-by-token streaming responses, with a `/sync` toggle to fall back to non-streaming request/response for debugging or comparison.
- **Interactive REPL or one-shot mode** — drive it conversationally or fire a single prompt and exit, ideal for scripting.

## Requirements

- [.NET 8 SDK](https://dotnet.microsoft.com/download)
- An API key for at least one supported provider (or a local [Ollama](https://ollama.com) install, which needs no key)

## Build

```bash
git clone https://github.com/mwherman2000/AgentSharp.git
cd AgentSharp
dotnet build
```

## Run

```bash
dotnet run --project AgentSharpApp
```

Or publish and install it as a `agentsharp` executable on your `PATH`:

```bash
dotnet publish AgentSharpApp -c Release -o ./publish
```

## Configuration

AgentSharp resolves configuration in this order: CLI flags → environment variables → `~/.agentsharp/config.json` → built-in defaults.

### Environment variables

| Variable | Purpose |
|---|---|
| `ANTHROPIC_API_KEY` | API key for Anthropic (Claude) |
| `OPENAI_API_KEY` | API key for OpenAI |
| `XAI_API_KEY` | API key for xAI (Grok) |
| `GEMINI_API_KEY` | API key for Google (Gemini) |
| `OLLAMA_API_KEY` | Optional, Ollama only: key for ollama.com's web search, used by the `ask_answer_engine` tool (Andy, Claudai, Connie, Fed and fr-chow) (the query is sent to ollama.com) |
| `AGENT_PROVIDER` | Default provider (`anthropic`, `openai`, `grok`, `gemini`, `ollama`) |
| `AGENT_MODEL` | Default model |
| `AGENT_API_KEY` | Generic API key (any provider) |
| `AGENT_BASE_URL` | Custom API base URL for OpenAI-compatible providers |
| `AGENT_ENABLE_OTEL` | Emit OpenTelemetry traces (turn/LLM-call/tool-call spans) via the console exporter (default: off) |

Ollama needs no API key — just run `ollama serve` locally (default `http://localhost:11434/v1`).

The `ask_answer_engine` tool, available to Andy, Claudai, Connie, Fed and fr-chow, puts any question or prompt to the configured provider in a fresh context, with live web search on Anthropic, OpenAI, xAI, Gemini and (with `OLLAMA_API_KEY`) Ollama. Custom endpoints answer from model knowledge only, and the result says so. You approve every call. While it runs you see progress, and on Anthropic each search, its results and the answer as it is written (behind a `|` bar).

How many searches `ask_answer_engine` runs, and so how many sets of results you get:

| Provider | Searches | Results per search |
|----------|----------|--------------------|
| Anthropic | The model decides, up to 5 per request (`MaxWebSearches`). A paused request that is resumed sends the cap again, so the total can exceed 5 | Set by Anthropic, usually up to about 10 |
| OpenAI, xAI, Gemini | The provider and model decide; no limit is set here | Set by the provider |
| Ollama | One, using the query as written | At most 5 |

To steer it, say so in the query ("search several different ways", "do one search only"). The model usually follows that, within the cap. More searches cost more and take longer.

The `github_post_issue` tool, available to `uu3c`, posts one issue to a GitHub repository (`owner/name`) as the account you name. The first line of the text is the title and the rest is the body; an optional `parent_issue` makes it a sub-issue. You see the account, repository, title and whole body and approve every call. It needs the [GitHub CLI](https://cli.github.com) with that account signed in (`gh auth login`), adds an AI-assistance declaration and an italic byline to the end of the body, and does not post a title the repository already has.

### CLI flags

```
agentsharp                          Start interactive REPL
agentsharp "fix the bug in main.cs"  One-shot mode
agentsharp --prompt "explain this"   One-shot mode (explicit)

-p, --provider <name>    LLM provider: anthropic, openai, grok, gemini, ollama
-m, --model <name>       Model identifier (e.g., claude-sonnet-5, gpt-4o)
-k, --api-key <key>      API key (or set via environment variable)
    --base-url <url>     Custom API base URL for compatible providers
    --timeout <minutes>  Request timeout (default 60)
    --max-tokens <n>     Max output tokens per request (default 128000)
    --max-iterations <n> Max LLM/tool round-trips per turn (default 100)
    --max-repeat <n>     Most times /repeat may run a prompt or command (default 25)
    --memory-dir <path>  Folder for the memory files (default: in the session folder; see below)
    --dir <path>         Project directory to run in (default: current directory)
    --Superprompt <name> Persona to start as (default: andy; see "Personas" below)
    --prompt <text>      One-shot mode (a bare first argument does the same)
-h, --help               Show help
-v, --version            Show version
```

Settings come from `~/.agentsharp/config.json`, then the `AGENT_*` variables, then these flags. The
Lucy app (`AgentLucyApp`) takes the same flags and has the same commands; it starts as `lucy` and keeps
its saved sessions in `~/.agentsharp/lucy`. `--help` in either app prints the full lists.

### Example

```bash
export ANTHROPIC_API_KEY=sk-ant-...
dotnet run --project AgentSharpApp
```

## REPL commands

| Command | Description |
|---|---|
| `/help` | Show commands |
| `/? <query>` | Ask the answer engine: sends the prompt `ask_answer_engine <query>` |
| `/exit` | Do a `/save` (checkpoint turn, session and .docx transcript), then exit. The files are always new, named `<persona>-exit-<time>` (a `/save` without an id is `<persona>-saved-<time>`), even straight after a `/save` (the checkpoint turn is then skipped, since nothing was added); `/exit` never rewrites an earlier save. `/load` and a console close or shutdown (SIGHUP/SIGTERM) save a fresh session and transcript the same way. If the session was not saved (Ctrl+C during the checkpoint, a write error) it does not exit: `/exit` again to retry, or Ctrl+C at the prompt to quit without saving. Skips the save if the conversation is empty |
| `/clear [persona]` | Start a new conversation, optionally as another persona |
| `/personas [n] [filter]` | List the personas with their roles; created ones are tagged `[user]` or `[project]`. With a filter, those whose full name, nickname, an alias, superprompt or role contains it (case ignored), with a `*` after the nickname and a snippet where only the superprompt or role matched; with n, only the first n results (`/personas 3 canada`). The most used come first: each prompt a Pando Intellectual answers is counted, and the tally in `~/.agentsharp/persona-usage.json` is written on `/save` or an autosave |
| `/handoff <persona> [prompt]` | Hand the conversation, with its history, to another persona, then submit the optional prompt to it |
| `/repeat [n] <prompt \| /call ...>` | Run the prompt or `/call` command n times (default 2; at most 25 unless the app was started with `--max-repeat <n>`, or `AGENT_MAX_REPEAT` / `max_repeat` in `config.json` is set), one after another, each shown on the console and recorded in the transcript as if typed; the `/repeat` line itself is recorded ahead of the runs with a prompt number of its own (as `/clear`, `/memory clear` and `/sync` are; none of these is sent to the model), and listed in the transcript's Question List. Ctrl+C or a failed run stops the rest. No other command can be repeated yet |
| `/return [reason]` | Hand it back to the persona that handed it over |
| `/trim -N \| +N \| N` | Drop the oldest turns (`-N` drops N%, `+N` keeps N%); saves before and after |
| `/save [id]` | Save session (with a `.docx` transcript) |
| `/load <id|n>` | Load a session, by id or by its number in the last `/sessions` list |
| `/sessions [n] [query]` | List saved sessions, or those whose id contains the query (case ignored); with n, only the n most recent of them (`/sessions 10 steve`) |
| `/status` | Agent status, including the available superprompts |
| `/model` | Show the current provider and model |
| `/memory [clear [shared]]` | View memory; delete this persona's, or the shared one |
| `/transcribe [name] [Qn] [--tools] [--thinking|--no-thinking] [--chain] [--memory] [--nohandoff]` | Write a Q&A transcript. `Qn` (or `Cn`, `Sn`...) begins it at that prompt; `En`, `Mn`, `Hn` and `Tn` begin at that record. Memories (recalled and saved) are left out unless you give `--memory`; thoughts are included (`--thinking`, the default) unless you give `--no-thinking`. `--chain` puts back the turns `/trim` dropped, from the sessions saved before each trim, and says if any can no longer be recovered. `--nohandoff` leaves out the `Handoff:` and `Return:` entries (heading and text; called conversations stay indented) and reduces runs of blank lines to one, and adds `-handoff` to the file name (`ray-transcript-handoff-<time>.docx`; `notes.md` becomes `notes-handoff.md`) |
| `/request` | Toggle request trace |
| `/history` | Toggle history trace |
| `/tools` | Toggle tools trace |
| `/sync` | Toggle non-streaming vs streaming responses |
| `/debug --autosave [n]` | The debugger-attached autosave: while a debugger is attached, a `<persona>-debugging-<time>` session file is rewritten if the history changed (off by default; every minute once on; `/load` never turns it on). With no `n` it toggles; `n <= 0` stops it; `n > 0` turns it on with an `n`-minute interval (decimals allowed, `0.5` is 30 seconds; checked once a second) |
| `/heartbeat` | Toggle last-data and ping details on the "Waiting for model" line (streaming only; on by default) |
| `/jaeger [endpoint]` | Switch OTel export to Jaeger (OTLP, default `http://localhost:4317`) |

## Personas (superprompts)

Each persona is one Markdown file: a short header, then the prompt. The 26 built-in ones are in
`AgentSharpLib/Superprompts/` (andy, angie, connie, donald, fed, jeff, lucy, raquel, ray, jeff-ray,
rosie, code, alchemist) and are compiled into the library. At startup the apps also read:

| Folder | Can |
|---|---|
| `~/.agentsharp/superprompts/` | add personas, or replace a built-in one |
| `.agentsharp/superprompts/` in the working directory | add personas only (a cloned repo cannot rewrite a persona you trust) |

```
---
name: Tess Pando
id: tess
aliases: tea
role: tea expert who recommends teas
handoff: false
order: 200
---
You are Tess Pando, a tea expert. ...
```

The file name (lower case letters, digits, `-`, `_`) is the persona's nickname. `id` is its permanent, unique identifier: what the application
stores and compares (in saved histories, memory file names and save names); it defaults to the nickname, and `name` is only what people see. A file watcher reloads
the folders whenever a file is added, changed or deleted; an invalid file is skipped with a warning and
the last good version of a persona stays in use. `handoff: true` lets the other personas, and the
model's `handoff` tool, hand conversations to it. Personas made with `create_digital` are targets by default.
Optional `tools:` (an allow-list) and `deny:` header lines, such as `tools: read_file, grep`, limit which tools
a persona may use; with neither it has them all. `create_digital` itself is available to the alchemist only. See [docs/ALCHEMISTDESIGN.md](docs/ALCHEMISTDESIGN.md) for the format and rules.

### Where memory is kept

Each conversation has its own memory, in its session folder:

```
c:\Pando\andy-session-...-v0.1\
  memory\MEMORY.md          shared: every Pando Intellectual reads it
  memory\andy\MEMORY.md     Andy's own
  memory\ray\MEMORY.md      Ray's own, whether Ray is in charge or was called
```

A new session, including after `/clear`, starts with none. The shared file is created when the conversation starts, and a persona's when it first takes part. `/load` copies the session folder into its next version, memory included, so the loaded version stays as it was.

`--memory-dir <folder>` (or `AGENT_MEMORY_DIR`, or `memory_dir` in `config.json`) keeps memory in that folder instead, as `MEMORY.md` and
`memory/<id>/MEMORY.md`, shared by every session that uses it; `--memory-dir .` is the working directory. `--memory-dir pando` is the default.
`/status` shows the files in use.

All `/call` options, common combinations and a worked example are in [docs/CALL.md](docs/CALL.md).

Ctrl+C during a `/call` keeps the answers that had finished, records the call as interrupted, saves it, and names the personas that did not answer. `/call --resume` asks them with the same prompt and options, from the conversation as it was when the call began, so they do not see the kept answers; it works after `/load` too. A `/call` line is also printed, to ask them as a new call that does. If no one had finished, nothing is kept: run the call again.

In a `/call`, `--nomemory` keeps the earlier memories out of a persona's system prompt; it can still save new ones with `remember`. An answer asked for without memory or history also cannot read them with its tools: the output root (`c:\Pando`), `~/.agentsharp` and the `--memory-dir` memory files are withheld from `read_file`, `list_files`, `grep` and `edit_file`, except its own output folder, and it has no `run_shell`. Tools from MCP servers are not covered.

`/call --privatememory` (off by default) keeps private memory private: each persona may read shared memory and its own, not another persona's. Its copy of the conversation has other `remember` entries saved with scope persona blanked, the saved histories and transcripts are withheld, and it has no `run_shell`. A `remember` with no scope saves privately under it. It applies to the personas called, not to the one in charge. What personas said in their answers is still part of the conversation.

In a called persona's copy of the conversation, each earlier answer starts with a `[Written by ...]` line, marked `(you)` for its own. Your history and transcripts are unchanged. If a persona copies the line onto its reply, it is removed.

### When the system prompt is loaded

A prompt you type does not re-read anything from disk: it reuses the system prompt built earlier. That
prompt is rebuilt when the session starts, on `/clear`, when a saved session is loaded, and when the
conversation is handed off or returned.

- **Built-in personas** are compiled in. An edit to `AgentSharpLib/Superprompts/<name>.md` takes effect
  only after a rebuild and restart.
- **User and project persona files** are reloaded into memory when they change. A running conversation
  gets the new text at its next rebuild, such as `/clear`. Changes to `tools:` and `deny:` apply at once.

To try changes to a built-in persona without rebuilding, copy its file to `~/.agentsharp/superprompts/`
under the same name, edit the copy, then `/clear`. `/personas` marks it `[user]`. Merge your changes back
and delete the copy when done: while it exists, it hides later changes to the built-in.

The **alchemist** persona designs a new persona with you and creates it with the `create_digital`
tool, which is a Destructive tool: you are shown the whole persona and approve it every time ("always
allow" does not apply to it). Debugging and a demo script are in
[docs/DEBUGALCHEMIST.md](docs/DEBUGALCHEMIST.md).

The `write_file` and `edit_file` tools also ask before changing a persona file: anything in an
`.agentsharp/superprompts` folder, or a `.md` file in `AgentSharpLib/Superprompts` (the built-in personas).

## Memory

The `remember` tool saves entries to plain Markdown files in the working directory. Run from another folder
(or with another `--dir`) and you get a different memory.

| File | Who sees it | `remember` scope |
|---|---|---|
| `MEMORY.md` | every persona | `shared` (default), for facts about you or the project |
| `memory/<persona>/MEMORY.md`, such as `memory/andy/MEMORY.md` | that persona only | `persona`, for how it does its own work |

The model chooses the scope; say "remember this for everyone" or "just for you" to steer it.

- **What reaches the model.** Up to 20,000 characters of each file: the newest entries that fit, each one
  whole (a newest entry bigger than that on its own is cut short). Older entries stay in the file, and the
  prompt gives its path so the model can read it. Both files full is about 40,000 characters, roughly
  10,000 tokens, sent with every request.
- **Conflicts.** The shared entries come first, then the persona's own, each oldest first. The prompt tells the
  model that its own memory overrides shared memory and a newer entry overrides an older one. This is an
  instruction to the model; nothing in the code merges or removes entries.
- **When it is read.** Memory is part of the system prompt, so a new entry is seen when that is next rebuilt
  (see [When the system prompt is loaded](#when-the-system-prompt-is-loaded)).
- **Handoffs.** The persona taking over gets its own memory and the shared one.
- **Sub-agents** are given the shared memory only. What one saves with `persona` scope goes to the persona
  in charge.
- **Custom system prompt.** There is no persona, so everything is shared.
- **Commands.** `/memory` shows the shared file and the current persona's. `/memory clear` deletes the current
  persona's; `/memory clear shared` deletes `MEMORY.md`. Under a custom system prompt both delete `MEMORY.md`.

**Upgrading.** An existing `MEMORY.md` is now the shared memory, so every persona still sees its newest
entries. Before this change `/memory clear` deleted that file; it now takes `/memory clear shared`. Earlier
versions sent only the first 2,000 characters, which left out nearly every entry once the file grew.
A persona's memory used to be `<id>/memory/MEMORY.md` in a session folder and `MEMORY.<id>.md` in a `--memory-dir`
folder. Neither is read now: move it to `memory/<id>/MEMORY.md` in the same folder.

The files are not covered by this repository's `.gitignore`, so check before committing if you run the agent
in a source folder.

## Project structure

```
AgentSharpLib/     Reusable agent library
  Agent/          Agent loop, multi-agent orchestration
  Context/        Project context scanning, system prompt building, persona catalog, registry and file watcher
  Superprompts/   One Markdown file per built-in persona (embedded in the assembly)
  CommandLineParser.cs  Flags, environment and config file, shared by both apps
  Llm/            LLM clients (Anthropic, OpenAI-compatible)
  Memory/         Persistent memory and session management
  Output/         IAgentOutput -- host-rendered progress/status events
  Safety/         Approval gate and shell command risk classification
  Telemetry/      OpenTelemetry tracing
  Tools/          Tool registry and built-in tool implementations
  Transcripts/    Markdown / .docx transcript rendering
AgentSharpApp/     Interactive chat CLI (entry point)
  Ui/             REPL host, command parsing, Spectre renderer, approval prompt
  *_prompts/      Prompt source material (GTM, Lucy, O*NET)
AgentLucyApp/      Plain-text chat that starts as Lucy -- same flags and commands as the main app, a small AgentSharpLib sample
DigitomicEvolutionLib/  Library for digitomic evolution (new, empty)
DigitomicEvolutionLib.Tests/  xUnit tests for DigitomicEvolutionLib (new, empty)
AgentSharp.Tests/  xUnit test suite, mirrors the source layout
docs/              Design notes (e.g. streaming vs. sync)
```

## Using the library

Reference `AgentSharpLib` and build an agent with `AgentBuilder`:

```csharp
using AgentSharpLib;

var agent = await new AgentBuilder()
    .WithOptions(new AgentOptions { Provider = "anthropic", ApiKey = apiKey })
    .WithSuperPrompt("lucy")          // optional persona (see "Personas" above)
    .BuildAsync();

var answer = await agent.SendAsync("Summarize this repository.");
```

By default the agent gets all built-in tools, sub-agents, project memory (`MEMORY.md` and one file per persona), and a
system prompt built from the persona plus a scan of the current directory. Output is discarded
and Destructive tools (e.g. `run_shell`) are denied unless you plug in your own:

- `WithOutput(IAgentOutput)` — receive streamed text and status events (the CLI's is `SpectreAgentOutput`)
- `WithApprovalPrompt(IApprovalPrompt)` — decide on Destructive tool calls (the CLI's is `ConsoleApprovalPrompt`)
- `WithTool`, `WithSystemPrompt`, `WithLlmClient`, `WithoutBuiltInTools`, `WithoutSubAgents`, `WithoutMemory`, `WithoutProjectScan`

`AgentSession.Reset(persona?)` starts a new conversation and `Restore(history)` resumes a saved one.
The library never changes the process working directory; tools resolve paths against it.

## Testing

```bash
dotnet test
```

## Safety model

Every tool declares a `ToolRiskLevel`:

- **ReadOnly** — runs automatically (e.g. reading a file, listing a directory)
- **Write** — runs automatically and is logged (e.g. editing a file)
- **Destructive** — always prompts for approval before running, with the shell command classifier explaining *why* a command is considered risky (e.g. `rm -rf`, `sudo`, `git push --force`)

### The shell tool (`run_shell`)

`run_shell` is always Destructive, so every call asks for approval. It takes:

| Input | Meaning |
|---|---|
| `command` | The command to run (required). |
| `shell` | Optional: `bash` (the default) or `powershell`. |
| `working_directory` | Optional; default is the current directory. |
| `timeout_ms` | Optional; default 30000. |

By default the command runs in **bash** (Git Bash on Windows, so use Unix syntax and forward slashes in paths; `cmd.exe` is never used). An unquoted backslash is eaten by bash:
`pwsh -File .\x.ps1` reaches `pwsh` as `.x.ps1` and fails with "not recognized as the name of a script file", so write `./x.ps1`. Likewise run Python as `python`, not `python3`: on Windows `python3` is usually the Microsoft Store stub, which exits with code 49 ("Python was not found").
Bash looks at the command before anything it starts does, and it expands `$` inside double quotes. So this fails, because bash replaces `$b` with
nothing and PowerShell receives `[0..3]`:

```bash
pwsh -NoProfile -Command "$b = [byte[]](1,2,3,4); $b[0..3]"
```

Set `shell` to `powershell` to avoid that. The command is then run by `pwsh` (PowerShell 7, found on the `PATH`, else Windows PowerShell,
`powershell.exe`) exactly as written: it is passed with `-EncodedCommand` (Base64 of the UTF-16 text), so no quoting, in bash or anywhere else, can change it:

```json
{ "command": "$b = [byte[]](1,2,3,4); $b[0..1]", "shell": "powershell" }
```

PowerShell is started with `-NoLogo -NoProfile -NonInteractive`. If neither `pwsh` nor `powershell.exe` is installed the call fails with that message.
The approval prompt and the tool line say which shell a call uses (`Run (PowerShell): ...` and `Shell: PowerShell (<path>)`; bash shows `Run: ...` and `Shell: Git Bash (<path>)`).
The "why is this risky" line in the approval prompt comes from a classifier that knows bash patterns (`rm -rf`, `sudo`, `git push --force`); a PowerShell command is still
always asked about, but is not checked against PowerShell-specific patterns such as `Remove-Item -Recurse -Force`.

With `shell` set to `powershell`, the command is already PowerShell: wrapping it in another `powershell -Command "..."` brings the same quoting problem back one level in (the outer PowerShell expands
`$` inside double quotes, and `\"` is not an escape in PowerShell), so run a script with `pwsh -File ./x.ps1` or `& ./x.ps1` instead.

Two differences between PowerShell 7 and the older Windows PowerShell 5.1 (`powershell`, not `pwsh`) catch scripts out, so the tool's description tells the model to start scripts with `pwsh`:
`$PSScriptRoot` is empty in a `param()` default in 5.1 when the script has `[CmdletBinding()]` (set the default after the `param()` block instead), and a `[bool]` parameter cannot be given
through `-File` in 5.1 (use a `[switch]`).

The tool's description tells the model both which shell it gets and the `shell` option, so a persona that works in PowerShell (Pope PowerShell VII, for example) can choose it.
A persona's `tools:` and `deny:` header lines still decide whether it may use `run_shell` at all.

## License

Released under the [MIT License](LICENSE.md).
