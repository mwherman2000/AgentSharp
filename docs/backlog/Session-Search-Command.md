# Backlog: a `/search` or `/find` command for saved sessions

| | |
|---|---|
| Status | **Backlogged.** Not designed or built. |
| Date | 2026-12-07 |
| Raised by | Michael W. Herman |
| Affects (when taken up) | `AgentSharpLib/Memory/SessionManager.cs`, `AgentSharpApp/Ui` (command parser, `ReplHost`, help), `AgentLucyApp`, `README.md` |

## The idea

A `/search` or `/find` command to look for text in conversations.

## Searching one persona's history

`/search <persona> <query>` searches the conversation history chain for that persona. If the first word is not a recognized persona nickname, it is treated as the first word of the query.

A recognized nickname in first place always names the persona: `/search ray tracing` searches Ray's chain for "tracing". Quoting is supported as an option for a query that starts with a nickname: `/search "ray tracing"` searches for "ray tracing" and names no persona.

When no persona is named, the current persona is searched. That covers an unrecognized first word (which stays part of the query) and a quoted query.

**Feedback.** Every search first says what it is doing: `Searching <persona> for <query>`. This shows how the command was read, including when the current persona was assumed.

## Why the compaction chain may help

Since `/compact` began chaining saved sessions, a compacted conversation records `previous_session_id`, the session saved before its latest compact, and that session records the one before it (see "Automatic saves" in [HANDOFFDESIGN.md](../HANDOFFDESIGN.md)). A search could follow the chain to:

* find text in turns that `/compact` has removed from the current conversation;
* limit a search to one conversation's own history instead of every saved session;
* report one match once, although several saved sessions repeat the same turns.

## To decide

* **Name:** `/search`, `/find` or both.
* **Scope:** the default is the current persona. Whether there is also a way to search all saved sessions.
* **A persona's chain:** which sessions belong to a persona. A handed-off conversation holds replies from several personas, and a session's name carries only the one in charge when it was saved. There may also be several separate chains for one persona.
* **Aliases:** whether a persona's aliases count as well as its nickname.
* **Results:** what to show for a match, and how to open it (for example, with `/load <id>`).
* **Broken chains:** a deleted or renamed session file ends the chain there, and sessions compacted before the chaining have no pointer.
