# Backlog: block other personas' private memory

**Done for called personas:** `/call --privatememory` (off by default). Left: the persona in charge and its sub-agents, whether it
should be the default, and MCP tools.

A persona's private memory is `<session>\memory\<id>\MEMORY.md` (the same layout in `--memory-dir`). It is not put in any other
persona's prompt, but another persona can open the file with `read_file`, `grep` or `run_shell`.

Only an answer asked for without memory or history is stopped (`ToolWorkingDirectory.Withhold`). With `/call --blind_first`, later
rounds are unrestricted, so a called persona can read a colleague's private memory there.

Wanted: in every answer, a persona may read shared memory and its own private memory, and no other persona's.

To settle:
- Whether this also applies to the persona in charge, and to its sub-agents.
- Earlier sessions' folders and `~/.agentsharp`, which hold private memory too.
- `run_shell`: it can read any file, so it must be withheld, or the gap accepted and documented.
- MCP tools that read files are not covered.
