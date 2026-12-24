# Who is "Spawning sub-agent: fart-sound-coder #29f56a6b"?

It is not one of the Pando Intellectuals. It is a temporary helper that a persona created with the `sub_agent` tool.

## Reading the line

- `fart-sound-coder` is a label the calling model made up for the job (the tool's optional `name` input).
- `#29f56a6b` is an ID for that one run, to tell it apart from other sub-agents.

## What a sub-agent gets

- A blank conversation, with the task it was handed. It sees none of the caller's history.
- Only the tools the delegating persona is allowed to use.
- No `sub_agent` tool (so it cannot spawn helpers of its own) and no `handoff` tool.
- A system prompt that is built once at startup from the persona the app started with, without that persona's own memory.
  A custom system prompt, if one was given, is used instead. A short section naming the sub-agent and its task is added.

So after a handoff, a sub-agent can be running on a different persona's prompt from that of the persona that spawned it.

## Its files

A conversation has a session folder, `<persona>-session-<time>-v0.1`, in `c:\Pando` (change it with `--output-root` or `AGENT_OUTPUT_ROOT`). Each persona has a folder beneath it, those it

`/load` makes the next version of the loaded session's folder (`-v0.2`, `-v0.3`, ...): a copy of its persona folders, where the resumed conversation works and writes its new history and transcripts. The loaded version is left as it was.
calls (or that are delegated to) nest beneath the caller's or referrer's, and a sub-agent nests beneath the persona that spawned it:
`<session folder>/andy/maxine/fart-sound-coder/`. Relative paths are written there and shell commands start there. An absolute path still goes where it says.
For the persona you are chatting with, writing to a file the project already has changes that file rather than making a copy.

The session folder also holds the transcripts of the conversation and, in `history`, its saved history files. `/load`, `/find` and transcript
chains read the history folders of all the session folders. A compacted conversation links to its predecessor by that file's full path.

## Who spawned it

The line does not say. Look at the output just above it to see who was speaking.

## Source

- `AgentSharpLib/Tools/Implementations/SubAgentTool.cs`: the tool and its inputs
- `AgentSharpLib/Agent/MultiAgent/SubAgent.cs`: the isolated loop, its prompt section and the removed tools
- `AgentSharpLib/Agent/MultiAgent/AgentOrchestrator.cs`: IDs and tool filtering
- `AgentSharpLib/AgentBuilder.cs`: the sub-agent system prompt
